namespace OotModStudio.Workspace;

/// What the user has asked the window's life to do. It only goes up (None → close when free → stop and close → close
/// now), and only <see cref="WindowLifetime.KeepEditing"/> puts it back to None.
public enum CloseIntent { None, CloseWhenFree, StopAndClose, CloseNow }

/// Who asked for a close. Window: the user closing it on screen (its X, Alt+F4, the taskbar's Close; also the
/// window's own Close() calls, which report the same). Other: an owner or MDI parent closing it, or no reason given
/// (held by writes like a Window close, never hidden). System: Windows shutting down, the task manager,
/// Application.Exit (never held by writes, never hidden).
public enum CloseSource { Window, Other, System }

/// What a close is waiting for.
public enum LifetimeWait { Nothing, Writes, Install }

/// What the window (the adapter) does next.
/// Stay: nothing (the close is called off, or kept as it is). Hide: hide to the tray. Show: bring the window forward.
/// Continue: let the closing handlers run, then ask <see cref="WindowLifetime.Proceed"/>. Wait: cancel this close and
/// look again on every tick. AskStop: ask "Stop … and close / Keep waiting". AskUnsaved: ask about unsaved edits.
/// Close: the window closes (inside a closing: let it through; anywhere else: call Close()).
public enum LifetimeAct { Stay, Hide, Show, Continue, Wait, AskStop, AskUnsaved, Close }

/// One action. <paramref name="What"/> names what a wait is for ("the swap (Alpha)"); <paramref name="Started"/> is
/// true the first time a wait of this kind begins (say it, once); <paramref name="GaveUp"/>: a stop ran out of grace
/// and the window closes with <paramref name="What"/> still open.
public readonly record struct LifetimeAction(LifetimeAct Do, LifetimeWait For = LifetimeWait.Nothing, string? What = null, bool Started = false, bool GaveUp = false)
{
    public static readonly LifetimeAction Stay = new(LifetimeAct.Stay);
    public override string ToString() => For == LifetimeWait.Nothing ? Do.ToString() : $"{Do}({For}{(What != null ? ": " + What : "")})";
}

/// The window's lifetime in one place (architecture review D5; fixes B1): whether a close hides to the tray, waits
/// for a write or an install, asks, or closes. It holds the user's intent, so a close the window carries out later
/// (after a wait) is never mistaken for a new X press and hidden to the tray. It is told about events (closes asked,
/// writes and installs starting and ending, unsaved edits, the tray switch, the window shown or hidden, a second
/// start) and returns one action; MainForm is the adapter that carries it out and holds none of the state.
/// No WinForms types and no clock of its own (times are passed in): tests drive every sequence without a window.
/// Single-threaded: the window calls it on its own thread.
public sealed class WindowLifetime
{
    public CloseIntent Intent { get; private set; }
    public LifetimeWait WaitingFor { get; private set; }

    /// Settings › App › "Close to the system tray" (as it applies to this run).
    public bool TrayOn { get; private set; }
    /// The window is on screen (not hidden in the tray).
    public bool Visible { get; private set; } = true;
    /// What is being written into a mod now; null when nothing is.
    public string? Writing { get; private set; }
    public bool Installing { get; private set; }
    /// Unsaved edits the user hasn't answered for yet.
    public bool EditsPending { get; private set; }

    /// A stop ran out of grace: writes don't hold this close any longer.
    public bool DespiteWrites { get; private set; }
    /// When a "Stop … and close" gives up waiting (ms, on the caller's clock).
    public long StopBy { get; private set; }
    /// The "Stop … and close" question is open.
    public bool AskingStop { get; private set; }
    /// The window was let close.
    public bool Closed { get; private set; }

    /// "Stop … and close" was chosen: the status says "Stopping …".
    public bool Stopping => Intent == CloseIntent.StopAndClose;

    // ------------------------------------------------------------------ facts

    public void TraySwitched(bool on) => TrayOn = on;
    public void Shown() => Visible = true;
    public void Hidden() => Visible = false;
    public void WriteStarted(string what) => Writing = what;
    public void WritesEnded() => Writing = null;
    public void InstallStarted() => Installing = true;
    public void InstallEnded() => Installing = false;
    public void UnsavedEdits(bool pending) => EditsPending = pending;

    // ------------------------------------------------------------------ requests

    /// Whether a close from <paramref name="source"/> would hide the window now (asks nothing, changes nothing).
    public bool WouldHide(CloseSource source) =>
        !Closed && Intent == CloseIntent.None && source == CloseSource.Window && TrayOn && Visible;

    /// A close was asked (the window's closing). Returns Hide, Wait(Writes), AskStop, or Continue (run the closing
    /// handlers, then <see cref="Proceed"/>).
    public LifetimeAction CloseAsked(CloseSource source)
    {
        if (Closed) return new(LifetimeAct.Continue);
        if (WouldHide(source)) return new(LifetimeAct.Hide);
        Raise(source == CloseSource.System ? CloseIntent.CloseNow : CloseIntent.CloseWhenFree);
        if (HeldByWrites && Writing is { } what)
        {
            if (WaitingFor == LifetimeWait.Writes)
                return Stopping || AskingStop ? new(LifetimeAct.Wait, LifetimeWait.Writes, what) : new(LifetimeAct.AskStop, LifetimeWait.Writes, what);
            WaitingFor = LifetimeWait.Writes;
            return new(LifetimeAct.Wait, LifetimeWait.Writes, what, Started: true);
        }
        return new(LifetimeAct.Continue);
    }

    /// The closing handlers' part, after Continue: unsaved edits are asked about, a running install is waited for,
    /// else the window closes.
    public LifetimeAction Proceed()
    {
        if (Closed) return new(LifetimeAct.Close);
        Raise(CloseIntent.CloseWhenFree);
        if (EditsPending) return new(LifetimeAct.AskUnsaved);
        if (Installing)
        {
            bool fresh = WaitingFor != LifetimeWait.Install;
            WaitingFor = LifetimeWait.Install;
            return new(LifetimeAct.Wait, LifetimeWait.Install, Started: fresh);
        }
        WaitingFor = LifetimeWait.Nothing;
        Closed = true;
        return new(LifetimeAct.Close);
    }

    /// Tray › Exit (and the palette's Exit): the real close. Close: show the window if it is hidden (anything the
    /// close asks is asked where it can be seen), then close it.
    public LifetimeAction ExitAsked()
    {
        if (Closed) return LifetimeAction.Stay;
        Raise(CloseIntent.CloseWhenFree);
        return new(LifetimeAct.Close);
    }

    /// The unsaved-edits question was answered: true lets the close go on, false is "Keep editing".
    public LifetimeAction EditsAnswered(bool letClose)
    {
        if (!letClose) return KeepEditing();
        EditsPending = false;
        return Proceed();
    }

    /// "Keep editing" (or "Keep the window open"): the close is called off; the next X hides or closes as if none
    /// had been asked. The only way the intent goes back to None.
    public LifetimeAction KeepEditing()
    {
        Intent = CloseIntent.None;
        WaitingFor = LifetimeWait.Nothing;
        DespiteWrites = false;
        StopBy = 0;
        return LifetimeAction.Stay;
    }

    /// May "Stop … and close / Keep waiting" be asked now? True opens it (answer with <see cref="StopAnswered"/>).
    public bool BeginAskStop()
    {
        if (Closed || Stopping || AskingStop || Writing == null) return false;
        AskingStop = true;
        return true;
    }

    /// The stop question was answered. Keep waiting: Stay. Stop: Wait(Writes) as a stop that gives up at
    /// <paramref name="nowMs"/> + <paramref name="graceMs"/> (the adapter cancels the running jobs, not the install).
    public LifetimeAction StopAnswered(bool stop, long nowMs, int graceMs)
    {
        AskingStop = false;
        if (!stop || Closed) return LifetimeAction.Stay;
        Raise(CloseIntent.StopAndClose);
        StopBy = nowMs + graceMs;
        bool fresh = WaitingFor != LifetimeWait.Writes;
        WaitingFor = LifetimeWait.Writes;
        return new(LifetimeAct.Wait, LifetimeWait.Writes, Writing ?? "the write", Started: fresh);
    }

    /// A look while a close waits (the adapter's one timer). Wait: still waiting (What may have changed). Close: the
    /// wait is over; the adapter calls Close() again, and the intent decides it (never a hide). Stay: nothing waits.
    public LifetimeAction Tick(long nowMs)
    {
        switch (WaitingFor)
        {
            case LifetimeWait.Writes:
            {
                bool giveUp = Stopping && nowMs >= StopBy;
                if (Writing is { } still && !giveUp && HeldByWrites) return new(LifetimeAct.Wait, LifetimeWait.Writes, still);
                WaitingFor = LifetimeWait.Nothing;
                bool gaveUp = giveUp && Writing != null;
                if (gaveUp) DespiteWrites = true;   // it didn't stop in time: the window is not held any longer
                return new(LifetimeAct.Close, LifetimeWait.Writes, Writing, GaveUp: gaveUp);
            }
            case LifetimeWait.Install:
                if (Installing) return new(LifetimeAct.Wait, LifetimeWait.Install);
                WaitingFor = LifetimeWait.Nothing;
                return new(LifetimeAct.Close, LifetimeWait.Install);
            default:
                return LifetimeAction.Stay;
        }
    }

    /// A second start of this copy asked for the window: it comes forward, whether it is in the tray or not and
    /// whatever the tray switch says (two windows would each write library.json). A close already asked for stands.
    public LifetimeAction SecondStart() => Closed ? LifetimeAction.Stay : new(LifetimeAct.Show);

    // ------------------------------------------------------------------

    bool HeldByWrites => Intent != CloseIntent.CloseNow && !DespiteWrites;

    void Raise(CloseIntent to) { if (to > Intent) Intent = to; }
}
