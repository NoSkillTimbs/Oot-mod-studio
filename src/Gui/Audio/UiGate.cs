using System.Runtime.CompilerServices;

namespace OotModStudio.Gui.Audio;

/// The audio glue's way back to the window's thread after work on a pool thread, and its "the window has closed".
/// <c>await gate.Hop()</c> after <c>await Task.Run(…).ConfigureAwait(false)</c>: the rest of the method runs on the
/// window's thread (posted through a context made there; at once when already there). Once the window is gone the
/// rest of the method is dropped, never run on the pool thread (review GUI-B4: the old awaiter took a closed window
/// for "already there" and ran on, playing sounds and touching disposed controls); <see cref="Closed"/> is cancelled
/// then too, for work that can stop early. Made on the window's thread.
internal sealed class UiGate
{
    readonly Control _owner;
    readonly int _thread = Environment.CurrentManagedThreadId;
    // made on the window's thread: posts back to it (never disposed: it shares the thread's marshaling window)
    readonly SynchronizationContext _context = new WindowsFormsSynchronizationContext();
    readonly CancellationTokenSource _closed = new();

    public UiGate(Control owner)
    {
        _owner = owner;
        owner.Disposed += (_, _) => { try { _closed.Cancel(); } catch (ObjectDisposedException) { } };
        if (owner.IsDisposed) _closed.Cancel();
    }

    /// Cancelled when the window has gone.
    public CancellationToken Closed => _closed.Token;

    public bool IsClosed => _closed.IsCancellationRequested || _owner.IsDisposed;

    /// True on the window's thread (the one the gate was made on).
    public bool OnUiThread => Environment.CurrentManagedThreadId == _thread;

    public Awaiter Hop() => new(this);

    internal readonly struct Awaiter(UiGate gate) : INotifyCompletion
    {
        public Awaiter GetAwaiter() => this;
        /// Already there: on the window's thread with the window still open. A closed window is never "there".
        public bool IsCompleted => !gate.IsClosed && gate.OnUiThread;
        public void OnCompleted(Action next)
        {
            if (gate.IsClosed) return;   // the window closed meanwhile: the rest of the method is dropped
            var g = gate;
            try { g._context.Post(_ => { if (!g.IsClosed) next(); }, null); }
            catch (InvalidOperationException) { }   // the window's thread is gone (ObjectDisposedException is one too)
        }
        public void GetResult() { }
    }
}

/// Which of the Audio tab's pending steps is still wanted (review GUI-B1). Picking a sound starts a selection (its
/// animations are read); Play starts a load (its sound decoded for the bar). They used to share one counter, so Next
/// while playing (a selection, then a load) left the selection stale and the Animation box on "Looking for its
/// animations…". A load makes only an older load stale; a new selection makes both stale.
internal sealed class AudioTurns
{
    int _select, _load, _row;

    /// A new sound is picked: pending selections and loads are stale.
    public int Select() { _load++; return ++_select; }

    /// The bar loads a sound: a pending load is stale (a selection is not).
    public int Load() { _row++; return ++_load; }

    /// A row's ▶ plays: a row or bar sound still loading is stale (a selection is not).
    public int Row() { _load++; return ++_row; }
    public bool RowIsCurrent(int turn) => turn == _row;

    public bool SelectIsCurrent(int turn) => turn == _select;
    public bool LoadIsCurrent(int turn) => turn == _load;
}
