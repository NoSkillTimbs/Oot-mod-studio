namespace OotModStudio.Gui;

/// When the install check runs (MainForm.Mods.cs): one run at a time; a request while one runs makes exactly one more
/// run after it; and until the window has been idle once after startup, requests are only remembered (the check reads
/// every clashing file, which competed with the startup reads), then one run follows the release.
/// UI thread only. This used to be five loose fields of the window (step one of splitting MainForm's shared state).
internal sealed class InstallCheckRuns
{
    bool _running, _again, _wanted;

    /// Held until <see cref="Release"/>: startup.
    public bool Held { get; private set; } = true;

    public enum Answer { Start, Queued, Held }

    /// A run is asked for. Start: the caller runs it now (and calls <see cref="Ended"/> when done). Queued: one runs
    /// after the current one. Held: one runs when the hold is released.
    public Answer Request()
    {
        if (Held) { _wanted = true; return Answer.Held; }
        if (_running) { _again = true; return Answer.Queued; }
        _running = true;
        return Answer.Start;
    }

    /// At the top of each pass of a run: forget the requests made before it (this pass covers them).
    public void Begin() => _again = false;

    /// After a pass: whether another was asked for meanwhile (the run loops), or <see cref="Again"/> asked for one.
    public bool RunAgain => _again;

    /// The run itself wants another pass (a target moved to a newer build, so it compares again).
    public void Again() => _again = true;

    public void Ended() { _running = false; _again = false; }

    /// Lifts the startup hold. True when something asked for a run meanwhile (the caller requests it now).
    public bool Release()
    {
        if (!Held) return false;
        Held = false;
        bool wanted = _wanted;
        _wanted = false;
        return wanted;
    }
}
