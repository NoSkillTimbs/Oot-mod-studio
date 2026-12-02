namespace OotModStudio.Gui.Shell2;

/// The window's synchronization context: where the rest of an <c>await</c> that started on the UI thread goes. It
/// posts through WinForms' own (which is sealed, so it is wrapped), with one difference: once the window it belongs to
/// has closed (<see cref="Close"/>), or its thread has ended, what is posted to it is dropped without a word.
/// WinForms keeps it as the thread's context (it only installs its own over none or the plain base class).
///
/// WinForms' context throws "Invoke or BeginInvoke cannot be called on a control until the window handle has been
/// created" from a pool thread when work started by a window (the catalog, the install check, the update check…)
/// finishes after that window's thread has gone, and an exception there ends the process. That is what crashed the
/// test host after GUI test classes (each runs its window on a thread of its own, which ends when the test does).
public sealed class UiContext : SynchronizationContext
{
    // made on the UI thread: it posts through that thread's marshaling window. Never disposed: that window is the
    // thread's, shared with every other WinForms context there.
    readonly WindowsFormsSynchronizationContext _winForms = new();
    volatile bool _closed;

    /// Set once the window is gone: posts are dropped from then on.
    public bool IsClosed => _closed;

    /// Posts made from now on are dropped (the window has closed).
    public void Close() => _closed = true;

    public override void Post(SendOrPostCallback d, object? state)
    {
        if (_closed) return;
        // the thread (and with it the marshaling window) is gone: nothing is left to run this on
        try { _winForms.Post(d, state); }
        catch (InvalidOperationException) { _closed = true; }   // (ObjectDisposedException is one too)
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (_closed) return;
        _winForms.Send(d, state);   // a caller waits for this one: a failure is the caller's to see
    }

    /// The same context (its "closed" is shared): the base class would make a plain one, which runs on the pool.
    public override SynchronizationContext CreateCopy() => this;

    /// Makes a new context the current one on this (UI) thread and returns it, with the one it replaced.
    /// WinForms keeps it (it only replaces no context or the plain base one).
    public static (UiContext Installed, SynchronizationContext? Was) Install()
    {
        var was = Current;
        var ctx = new UiContext();
        SetSynchronizationContext(ctx);
        return (ctx, was);
    }

    /// Closes <paramref name="ctx"/>; when it is still the thread's context, puts back <paramref name="was"/>.
    public static void Uninstall(UiContext ctx, SynchronizationContext? was)
    {
        ctx.Close();
        if (ReferenceEquals(Current, ctx)) SetSynchronizationContext(was is UiContext { IsClosed: true } ? null : was);
    }
}
