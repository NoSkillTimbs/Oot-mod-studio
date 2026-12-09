namespace OotModStudio.Mods;

/// A write into a mod that didn't start: an install was copying the mods and the wait for it was given up (the
/// window's thread never blocks; see <see cref="ModWriteGate.NeverBlock"/>). Nothing was written. An IOException, so
/// the writers' own "Couldn't …" lines say it.
public sealed class ModWriteRefusedException(string message) : IOException(message);

/// The one gate between writes into the mods and the install that copies them (review 4, candidate 1; WRITE-B1).
/// One gate per studio, which is one per mod library, not one per mod: an install reads every switched-on mod and
/// merges them (load order, merged archives, the size table), and a session opened for "whichever mod" covers them
/// all, so a per-mod gate would have to be taken for every mod by both sides anyway.
///
/// Two sides, like a reader/writer lock with the roles named for what they do to the mod folders:
///  - the write side: a <see cref="ModWriteSession"/> (<see cref="ModWrites.Open"/>) holds it for as long as it is
///    open. Any number at once (a swap with the voice inside it). It is only given while no install is copying:
///    <see cref="Begin"/> waits for the copy to end, so no writer can skip the rule (before, the caller had to pick
///    <c>OpenModWriteAsync</c>).
///  - the read side: the install holds it for the length of its copy (<see cref="TryEnterInstall"/> /
///    <see cref="EnterInstall"/>). It is only given while no write is open; an install asked for during a write is
///    deferred and runs once when the last write ends (X-C1), and is dropped when any of those writes failed (X-B2).
///
/// Who waits how: a pool thread blocks in <see cref="Begin"/>; an async caller awaits <see cref="BeginAsync"/>; the
/// window's thread (<see cref="NeverBlock"/>) never blocks: it waits in the window's own way (a small dialog that
/// keeps the messages running) or refuses with <see cref="ModWriteRefusedException"/>. The install never waits for a
/// write in the window (<see cref="TryEnterInstall"/> defers instead), so nothing the install needs can be stuck
/// behind it. The install's own flow of work may open a write without waiting for itself.
/// Thread-safe: a session may end on a pool thread; <see cref="Released"/> is raised on the thread that ended the last
/// write (the window posts it to its own thread).
public sealed class ModWriteGate
{
    readonly object _lock = new();
    readonly List<string> _what = [];
    readonly List<TaskCompletionSource> _waitingForInstall = [];
    int _open, _installing;
    bool _install, _check, _failed;
    Thread? _freeThread;
    Func<string, Func<bool>, bool>? _freeWait;

    /// Above 0 on the install's own flow of work (its thread, and the tasks it starts).
    static readonly AsyncLocal<int> InInstall = new();

    /// What happens when the last write has ended.
    /// <param name="Install">run the install that was asked for meanwhile</param>
    /// <param name="Check">work out the install state again</param>
    /// <param name="InstallDropped">an install was asked for, but a write failed, so it doesn't run</param>
    public readonly record struct Outcome(bool Install, bool Check, bool InstallDropped);

    /// Raised when the last open write has ended.
    public event Action<Outcome>? Released;

    /// Raised when a write has to wait for the install that is copying now (on the thread that waits), with what is
    /// to be written ("the schedules (Malon swap)").
    public event Action<string>? HeldByInstall;

    /// A write is under way.
    public bool Writing { get { lock (_lock) return _open > 0; } }

    /// An install is copying the mods now (it holds the read side).
    public bool Installing { get { lock (_lock) return _installing > 0; } }

    /// An install is waiting for the writes to end.
    public bool InstallWaiting { get { lock (_lock) return _install; } }

    /// What is being written now ("Ruto as Malon: the swap"), oldest first; empty when nothing is.
    public IReadOnlyList<string> Under { get { lock (_lock) return [.. _what]; } }

    /// The thread that must never block for an install (the window's), and how it waits instead:
    /// <paramref name="wait"/> gets what is to be written and a function that says whether the install has ended; it
    /// returns once the install has ended (true), or false when the wait was given up (the write is refused). It must
    /// keep the thread's messages running. Null, null: no such thread any more.
    public void NeverBlock(Thread? thread, Func<string, Func<bool>, bool>? wait)
    {
        lock (_lock) { _freeThread = thread; _freeWait = wait; }
    }

    static string Refusal(string what) => $"Nothing was written: an install was still copying the mods. Write {what} again when it has finished.";

    /// A write may begin: no install is copying (or this is the install's own flow of work). Read under the lock.
    bool FreeToWrite => _installing == 0 || InInstall.Value > 0;

    Scope Entered(string what)
    {
        _open++; _what.Add(what);
        return new Scope(this, what);
    }

    /// Starts a write; dispose the scope when it has ended (call <see cref="Scope.Fail"/> first when it failed).
    /// Waits for an install that is copying now: blocks on a pool thread; on the window's thread
    /// (<see cref="NeverBlock"/>) it waits the window's way, and throws <see cref="ModWriteRefusedException"/> when
    /// that wait is given up. Internal: writers open a <see cref="ModWriteSession"/>, which holds a scope (tests use
    /// it directly).
    internal Scope Begin(string? what = null)
    {
        string w = what ?? "a write into a mod";
        bool said = false;
        while (true)
        {
            Func<string, Func<bool>, bool>? wait = null;
            bool window;
            lock (_lock)
            {
                if (FreeToWrite) return Entered(w);
                window = Thread.CurrentThread == _freeThread;
                if (window) wait = _freeWait;
                else if (said) { Monitor.Wait(_lock, 250); continue; }
            }
            if (!said) { said = true; Held(w); if (!window) continue; }
            // the window's thread: blocking here would freeze the window, and the install's lines are shown by it
            if (wait == null || !wait(w, () => !Installing)) throw new ModWriteRefusedException(Refusal(w));
        }
    }

    /// <see cref="Begin"/> for async callers: awaits the install that is copying now, never blocks a thread.
    internal async Task<Scope> BeginAsync(string? what = null, CancellationToken ct = default)
    {
        string w = what ?? "a write into a mod";
        bool said = false;
        while (true)
        {
            Task ended;
            lock (_lock)
            {
                if (FreeToWrite) return Entered(w);
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waitingForInstall.Add(tcs);
                ended = tcs.Task;
            }
            if (!said) { said = true; Held(w); }
            await ended.WaitAsync(ct).ConfigureAwait(true);
        }
    }

    void Held(string what) { try { HeldByInstall?.Invoke(what); } catch { } }

    /// Asks for an install: false when nothing is being written (run it now); true when it waits for the writes.
    public bool DeferInstall()
    {
        lock (_lock)
        {
            if (_open == 0) return false;
            _install = true;
            return true;
        }
    }

    /// Asks for the install check: false when nothing is being written (check now); true when it waits.
    public bool DeferCheck()
    {
        lock (_lock)
        {
            if (_open == 0) return false;
            _check = true;
            return true;
        }
    }

    /// The install takes the read side for the length of its copy: dispose the lease when the copy has ended (in a
    /// using, so a throw ends it too). Null when a write is open: the install is then deferred, exactly as
    /// <see cref="DeferInstall"/> does (it runs when the last write ends), and the caller copies nothing now. Never
    /// waits, so the window's install job can't be stuck behind a write that waits for the window.
    public InstallLease? TryEnterInstall()
    {
        lock (_lock)
        {
            if (_open > 0) { _install = true; return null; }
            _installing++;
        }
        InInstall.Value++;
        return new InstallLease(this);
    }

    /// <see cref="TryEnterInstall"/> for an install with no window to defer to (the command line, the install after
    /// a Switch Toolbox save): waits until no write is open, then takes the read side. Not for the window's thread.
    public InstallLease EnterInstall(CancellationToken ct = default)
    {
        lock (_lock)
        {
            while (_open > 0 && InInstall.Value == 0)
            {
                ct.ThrowIfCancellationRequested();
                Monitor.Wait(_lock, 250);
            }
            _installing++;
        }
        InInstall.Value++;
        return new InstallLease(this);
    }

    void InstallEnded()
    {
        List<TaskCompletionSource> waiting;
        lock (_lock)
        {
            if (_installing > 0) _installing--;
            if (_installing > 0) return;
            waiting = [.. _waitingForInstall];
            _waitingForInstall.Clear();
            Monitor.PulseAll(_lock);
        }
        foreach (var w in waiting) w.TrySetResult();
    }

    void End(bool failed, string what)
    {
        Outcome outcome;
        lock (_lock)
        {
            if (failed) _failed = true;
            if (_open > 0) _open--;
            _what.Remove(what);
            if (_open > 0) return;
            Monitor.PulseAll(_lock);   // an install waiting in EnterInstall
            bool anyFailed = _failed, install = _install, check = _check;
            _failed = _install = _check = false;
            // after a failed write the files on disk are whatever got written: the state is checked, never installed
            outcome = new Outcome(install && !anyFailed, check || anyFailed || install, install && anyFailed);
        }
        Released?.Invoke(outcome);
    }

    /// One write under way. Disposing it more than once counts once.
    public sealed class Scope : IDisposable
    {
        readonly ModWriteGate _gate;
        readonly string _what;
        int _ended;
        volatile bool _failed;
        internal Scope(ModWriteGate gate, string what) { _gate = gate; _what = what; }

        /// The write failed (or was stopped part way): nothing asked for meanwhile is installed.
        public void Fail() => _failed = true;

        public bool Ended => Volatile.Read(ref _ended) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) != 0) return;
            _gate.End(_failed, _what);
        }
    }

    /// The install's hold on the read side: writes that start meanwhile wait until it is disposed. Disposing it more
    /// than once counts once.
    public sealed class InstallLease : IDisposable
    {
        readonly ModWriteGate _gate;
        int _ended;
        internal InstallLease(ModWriteGate gate) => _gate = gate;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) != 0) return;
            if (InInstall.Value > 0) InInstall.Value--;
            _gate.InstallEnded();
        }
    }
}
