namespace OotModStudio.Workspace;

/// A job that runs once at a time. Asked for while it runs, it runs once more after: what changed meanwhile (the game
/// dump picked in Settings while the catalog of the one before was being read) is never missed. One thread (the window's).
public sealed class OneAtATime(Func<Task> job)
{
    Task? _running;
    bool _again;
    public bool Running => _running is { IsCompleted: false };

    /// Runs the job, or joins the run that is on and the one after it. Done when nothing is left to run; throws what the job throws.
    public Task Run()
    {
        if (_running is { IsCompleted: false } on) { _again = true; return on; }
        return _running = Go();
    }

    async Task Go()
    {
        do { _again = false; await job(); } while (_again);
    }
}
