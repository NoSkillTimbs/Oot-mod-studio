using System.Runtime.CompilerServices;

namespace OotModStudio.Mods;

/// Write sessions (review 3, card 1): the one way into a mod. Before 1.5.3 each caller had to remember the window's
/// write gate, and some forgot or opened it late (X-C1, FIT-B1, AUD-B1), so an install could copy a mod half-written.
/// Now a writer opens a session, writes, and commits or fails it; the session holds its studio's gate for as long as
/// it is open, so the install countdown, the install itself and the install check all wait for it. The raw writes
/// (<see cref="Write"/>, <see cref="WriteRaw"/>, <see cref="Remove"/>) check that a session covers their mod.
public static partial class ModWrites
{
    // ------------------------------------------------------------------ the gate of each studio

    static readonly ConditionalWeakTable<Studio, ModWriteGate> Gates = new();

    /// The gate the sessions of <paramref name="studio"/> hold: the window's countdown, install and install check read it.
    public static ModWriteGate GateFor(Studio studio) => Gates.GetValue(studio, _ => new ModWriteGate());

    // ------------------------------------------------------------------ opening a session

    static readonly object OpenLock = new();
    static readonly List<ModWriteSession> OpenNow = [];

    /// Opens a write into <paramref name="mod"/> (null: a mod not known yet, such as the import screen that can make
    /// one; it covers every mod while it is open). Write through the session (or through the raw writes, which it
    /// covers), then <see cref="ModWriteSession.Commit"/>, or <see cref="ModWriteSession.Fail"/> when it went wrong part
    /// way. Disposing it without a Commit counts as failed: an install asked for meanwhile is not run.
    /// <paramref name="studio"/> null (a tool with no window): no gate is shared, the session still marks the write.
    public static ModWriteSession Open(Studio? studio, ModTarget? mod, string what) => Open(studio, mod, what, commitOnDispose: false);

    /// The older scope (<c>MainForm.BeginModWrite()</c>): a session whose Dispose commits unless Fail was called.
    internal static ModWriteSession OpenScope(Studio? studio, ModTarget? mod, string what) => Open(studio, mod, what, commitOnDispose: true);

    /// The session waits for an install that is copying the studio's mods now (WRITE-B1; the gate owns the rule, so
    /// no caller can skip it): a pool thread blocks until the copy has ended; the window's thread waits the window's
    /// way and throws <see cref="ModWriteRefusedException"/> when that wait is given up. Async callers on the window's
    /// thread use <see cref="OpenAsync"/>.
    static ModWriteSession Open(Studio? studio, ModTarget? mod, string what, bool commitOnDispose)
    {
        var gate = studio != null ? GateFor(studio) : new ModWriteGate();
        return Opened(new ModWriteSession(studio, mod, what, gate.Begin(Describe(mod, what)), commitOnDispose));
    }

    /// <see cref="Open(Studio?, ModTarget?, string)"/> for async callers: awaits an install that is copying the mods
    /// now instead of blocking the thread (the window's thread stays free).
    public static async Task<ModWriteSession> OpenAsync(Studio? studio, ModTarget? mod, string what, CancellationToken ct = default)
    {
        var gate = studio != null ? GateFor(studio) : new ModWriteGate();
        var scope = await gate.BeginAsync(Describe(mod, what), ct);
        return Opened(new ModWriteSession(studio, mod, what, scope, commitOnDispose: false));
    }

    static ModWriteSession Opened(ModWriteSession s)
    {
        lock (OpenLock) OpenNow.Add(s);
        return s;
    }

    static string Describe(ModTarget? mod, string what) => mod == null ? what : $"{what} ({mod.Name})";

    internal static void Closed(ModWriteSession s) { lock (OpenLock) OpenNow.Remove(s); }

    /// The sessions open now (every studio), oldest first.
    public static IReadOnlyList<ModWriteSession> Sessions { get { lock (OpenLock) return [.. OpenNow]; } }

    /// A session is open for <paramref name="modRoot"/> (or one for any mod).
    public static bool Writing(string modRoot)
    {
        string root = Root(modRoot);
        lock (OpenLock) return OpenNow.Any(s => s.Covers(root));
    }

    internal static string Root(string modRoot) => Path.GetFullPath(modRoot).TrimEnd('\\', '/');

    // ------------------------------------------------------------------ writes outside a session

    static readonly AsyncLocal<int> Strict = new();
    static readonly bool StrictFromEnvironment = Environment.GetEnvironmentVariable("OOTMS_STRICT_MOD_WRITES") == "1";

    /// For tests: until disposed, a write into a mod that no session covers throws (on this flow of work: the
    /// threads and awaits it starts follow it). OOTMS_STRICT_MOD_WRITES=1 makes every write strict.
    public static IDisposable RequireSessions()
    {
        Strict.Value++;
        return new StrictScope();
    }

    sealed class StrictScope : IDisposable
    {
        bool _done;
        public void Dispose() { if (_done) return; _done = true; Strict.Value--; }
    }

    static int _outside;

    /// Writes made with no session open for their mod since the app started (they didn't hold the install back).
    public static int OutsideCount => Volatile.Read(ref _outside);

    /// Raised after a write that no session covered (on the thread that did it), so it can be found and fixed.
    public static event Action<ModWrite>? OutsideSession;

    /// True when a session covers the write; under <see cref="RequireSessions"/> a write no session covers throws
    /// before anything is written.
    static bool Inside(ModTarget mod, string romfsPath)
    {
        if (Workspace.RomfsDump.At(mod.Romfs) != null) Workspace.RomfsDump.Refuse(mod.Romfs);
        if (Writing(mod.Root)) return true;
        if (Strict.Value > 0 || StrictFromEnvironment)
            throw new InvalidOperationException($"{romfsPath} was written into “{mod.Name}” with no write session open (ModWrites.Open): an install could copy the mod half-written.");
        return false;
    }

    static void Wrote(ModWrite w, bool inside)
    {
        if (!inside)
        {
            Interlocked.Increment(ref _outside);
            System.Diagnostics.Debug.WriteLine($"ModWrites: {w.RomfsPath} written into {w.Mod.Name} outside a write session");
            try { OutsideSession?.Invoke(w); } catch { }
        }
        else foreach (var s in Sessions) if (s.Covers(Root(w.Mod.Root))) s.Saw(w);
        Changed?.Invoke(w);
    }
}

/// One write into a mod, from open to commit: <c>using var s = ModWrites.Open(studio, mod, "the swap"); … s.Write(…);
/// s.Commit();</c>. While it is open its studio's gate is held: the install countdown stands still, an install asked
/// for waits, and the install check waits. Commit ends it (a waiting install runs); Fail ends it as failed (the
/// waiting install is dropped and the state is checked). Disposing an open session ends it as failed, unless it was
/// opened as an older scope (<c>BeginModWrite()</c>), where Dispose commits unless Fail was called. Ending it more
/// than once counts once. Thread-safe: it may be opened on the window's thread and written on a pool thread.
public sealed partial class ModWriteSession : IDisposable
{
    readonly ModWriteGate.Scope _scope;
    readonly bool _commitOnDispose;
    readonly string? _root;
    readonly object _lock = new();
    readonly List<ModWrite> _written = [];
    int _state;   // 0 open, 1 committed, 2 failed

    internal ModWriteSession(Studio? studio, ModTarget? mod, string what, ModWriteGate.Scope scope, bool commitOnDispose)
    {
        Studio = studio; Mod = mod; What = what;
        _scope = scope; _commitOnDispose = commitOnDispose;
        _root = mod == null ? null : ModWrites.Root(mod.Root);
    }

    public Studio? Studio { get; }

    /// The mod written into; null: any mod (the import screen, which can make one; an older scope).
    public ModTarget? Mod { get; }

    /// What is being written ("the swap", "equipment position"): the countdown and the log say it.
    public string What { get; }

    /// Ended (committed or failed).
    public bool Ended => Volatile.Read(ref _state) != 0;
    public bool Committed => Volatile.Read(ref _state) == 1;
    public bool Failed => Volatile.Read(ref _state) == 2;

    /// The files written or removed in the mod while the session was open (through it or the raw writes).
    public IReadOnlyList<ModWrite> Written { get { lock (_lock) return [.. _written]; } }

    /// The session covers writes into <paramref name="modRoot"/> (a full path without the trailing separator).
    internal bool Covers(string modRoot) => !Ended && (_root == null || _root.Equals(modRoot, StringComparison.OrdinalIgnoreCase));

    internal void Saw(ModWrite w) { lock (_lock) _written.Add(w); }

    ModTarget Target => Mod ?? throw new InvalidOperationException($"{What}: this session isn't for one mod; write through ModWrites with the mod.");

    void Open()
    {
        if (Ended) throw new InvalidOperationException($"{What}: the write session has ended; open a new one to write again.");
    }

    /// Writes a file (unpacked content; a ".zs" path is packed) into the session's mod, its old copy backed up.
    public ModWrite Write(string romfsPath, byte[] plain)
    {
        Open();
        return ModWrites.Write(Studio ?? throw new InvalidOperationException("Packing a file needs the studio."), Target, romfsPath, plain);
    }

    /// Writes bytes as they are into the session's mod.
    public ModWrite WriteRaw(string romfsPath, byte[] bytes)
    {
        Open();
        return ModWrites.WriteRaw(Target, romfsPath, bytes);
    }

    /// Removes the mod's copy of a file (backed up first); null when it had none.
    public ModWrite? Remove(string romfsPath)
    {
        Open();
        return ModWrites.Remove(Target, romfsPath);
    }

    /// The write is whole: the session ends, and an install asked for meanwhile runs.
    public void Commit() => End(1);

    /// The write failed or stopped part way: the session ends, and an install asked for meanwhile is not run.
    public void Fail() => End(2);

    void End(int how)
    {
        if (Interlocked.CompareExchange(ref _state, how, 0) != 0) return;
        ModWrites.Closed(this);
        if (how == 2) _scope.Fail();
        _scope.Dispose();
    }

    public void Dispose() => End(_commitOnDispose ? 1 : 2);
}
