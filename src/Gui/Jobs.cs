namespace OotModStudio.Gui;

public enum JobOutcome
{
    Done,
    Failed,     // the work threw; the view was told why
    Cancelled,
    Refused,    // not started: the same job (or another exclusive one) was already running
}

public enum WhenBusy
{
    Refuse,     // say so and don't start
    Queue,      // start when what is in the way has ended; any number of requests meanwhile make one run
}

/// How a job runs and is shown.
/// <param name="Exclusive">Only one exclusive job runs at a time (installs, extractions, checks that use the same files).</param>
/// <param name="Terminal">Its progress is a bar on the terminal's last line as well as on the status strip.</param>
/// <param name="ErrorDialog">A failure is also shown in a message box (for jobs the user started with a click).</param>
/// <param name="Quiet">Starting, finishing and cancelling leave no line behind (background upkeep).</param>
public sealed record JobOptions(bool Exclusive = false, bool Terminal = false, bool ErrorDialog = false, bool Quiet = false,
                                WhenBusy WhenBusy = WhenBusy.Refuse, bool Cancellable = true);

/// One piece of long work while it runs. The work reports through it from any thread; the view reads it on a timer.
public sealed class Job
{
    readonly CancellationTokenSource _cts = new();
    readonly object _lock = new();
    double? _fraction;
    (int Done, int Total)? _counts;
    string _text = "";
    long _lastReport = Environment.TickCount64;

    internal Job(string key, string title, JobOptions options) { Key = key; Title = title; Options = options; }

    public string Key { get; }
    public string Title { get; }
    public JobOptions Options { get; }
    public CancellationToken Token => _cts.Token;
    /// Set when the job has ended.
    public JobOutcome? Outcome { get; internal set; }
    internal TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// Progress as a share of the whole (0..1) and what is being worked on.
    public void Report(double fraction, string text = "")
    {
        lock (_lock) { _fraction = Math.Clamp(fraction, 0, 1); _counts = null; _text = text; _lastReport = Environment.TickCount64; }
    }

    /// Progress as a count.
    public void Report(int done, int total, string text = "")
    {
        lock (_lock) { _counts = (done, total); _fraction = total > 0 ? Math.Clamp(done / (double)total, 0, 1) : null; _text = text; _lastReport = Environment.TickCount64; }
    }

    /// What is being worked on, without a share (the bar is not shown).
    public void Report(string text) { lock (_lock) { _text = text; _lastReport = Environment.TickCount64; } }

    public IProgress<(double Fraction, string Text)> AsProgress() => new SyncProgress<(double, string)>(p => Report(p.Item1, p.Item2));

    public (double? Fraction, (int Done, int Total)? Counts, string Text) Progress { get { lock (_lock) return (_fraction, _counts, _text); } }

    /// Milliseconds since the work last reported.
    public long IdleMs { get { lock (_lock) return Environment.TickCount64 - _lastReport; } }

    /// The progress in words, as the status strip shows it: "Install mods: 3/10 Malon" or "Upload: 45% model.fbx".
    public string Describe()
    {
        var (frac, counts, text) = Progress;
        string amount = counts is { } c ? $"{c.Done:N0}/{c.Total:N0}" : frac is { } f ? f.ToString("P0") : "";
        string tail = string.Join(" ", new[] { amount, text }.Where(s => s.Length > 0));
        return tail.Length > 0 ? $"{Title}: {tail}" : Title + "…";
    }

    internal void Cancel() { try { _cts.Cancel(); } catch (ObjectDisposedException) { } }
    internal void Dispose() => _cts.Dispose();
}

/// What shows jobs to the user. All calls arrive on the thread that started the job (the UI thread in the app).
public interface IJobView
{
    /// A job started or ended: the set of running jobs changed.
    void JobsChanged();
    void JobEnded(Job job, JobOutcome outcome, Exception? error);
    /// A request was not started (<paramref name="queued"/>: it will run when <paramref name="inTheWay"/> ends).
    void JobRefused(string title, Job inTheWay, bool queued);
}

/// The one way long work runs in the window. A job has a key: asking for a key that is already running is refused,
/// or queued, and either way the view says so. Jobs marked exclusive also wait for (or are refused by) each other.
/// Progress goes to one place (<see cref="Job.Report(double, string)"/>), every job can be cancelled, and other
/// code can ask what is running (<see cref="Busy"/>, <see cref="IsRunning"/>).
/// Call it from one thread (the UI thread); only <see cref="Job"/>'s Report methods are for other threads.
public sealed class Jobs(IJobView? view = null)
{
    readonly List<Job> _running = [];
    readonly Dictionary<string, Task<JobOutcome>> _queued = new(StringComparer.Ordinal);
    readonly object _lock = new();

    /// The jobs running now, oldest first.
    public IReadOnlyList<Job> Running { get { lock (_lock) return _running.ToList(); } }

    /// True while an exclusive job runs: a second one would be refused or queued.
    public bool Busy { get { lock (_lock) return _running.Any(j => j.Options.Exclusive); } }

    public bool IsRunning(string key) { lock (_lock) return _running.Any(j => j.Key == key); }

    /// True while a request for this key waits its turn.
    public bool IsQueued(string key) { lock (_lock) return _queued.ContainsKey(key); }

    Job? InTheWay(string key, JobOptions o)
    {
        lock (_lock) return _running.FirstOrDefault(j => j.Key == key) ?? (o.Exclusive ? _running.FirstOrDefault(j => j.Options.Exclusive) : null);
    }

    /// Runs <paramref name="work"/> as the job <paramref name="key"/> and returns how it ended. Never throws for
    /// what the work throws: a failure is given to the view and returned as <see cref="JobOutcome.Failed"/>.
    public Task<JobOutcome> Run(string key, string title, Func<Job, Task> work, JobOptions? options = null)
    {
        var o = options ?? new JobOptions();
        if (InTheWay(key, o) is not { } blocker) return Start(key, title, work, o);
        if (o.WhenBusy == WhenBusy.Refuse)
        {
            view?.JobRefused(title, blocker, queued: false);
            return Task.FromResult(JobOutcome.Refused);
        }
        lock (_lock)
            if (_queued.TryGetValue(key, out var waiting)) return waiting;   // already waiting: that run serves this request too
        view?.JobRefused(title, blocker, queued: true);
        var queued = RunWhenFree(key, title, work, o);
        lock (_lock) if (!queued.IsCompleted) _queued[key] = queued;
        return queued;
    }

    async Task<JobOutcome> RunWhenFree(string key, string title, Func<Job, Task> work, JobOptions o)
    {
        await Task.Yield();   // the caller records the queued run before it can start
        while (InTheWay(key, o) is { } blocker) await blocker.Ended.Task;
        lock (_lock) _queued.Remove(key);
        return await Start(key, title, work, o);
    }

    async Task<JobOutcome> Start(string key, string title, Func<Job, Task> work, JobOptions o)
    {
        var job = Begin(key, title, o);
        JobOutcome outcome; Exception? error = null;
        try { await work(job); outcome = JobOutcome.Done; }
        catch (OperationCanceledException) { outcome = JobOutcome.Cancelled; }
        catch (Exception e) { outcome = JobOutcome.Failed; error = e; }
        End(job, outcome, error);
        return outcome;
    }

    /// Starts a job whose end the caller reports with <see cref="End"/> (for work that isn't one awaitable call).
    public Job Begin(string key, string title, JobOptions? options = null)
    {
        var job = new Job(key, title, options ?? new JobOptions());
        lock (_lock) _running.Add(job);
        view?.JobsChanged();
        return job;
    }

    public void End(Job job, JobOutcome outcome, Exception? error = null)
    {
        lock (_lock) { if (!_running.Remove(job)) return; }
        job.Outcome = outcome;
        try { view?.JobEnded(job, outcome, error); view?.JobsChanged(); }
        finally { job.Ended.TrySetResult(); job.Dispose(); }
    }

    /// Asks the job with this key to stop (it ends as Cancelled once its work notices).
    public void Cancel(string key) { foreach (var j in Running.Where(j => j.Key == key)) j.Cancel(); }

    /// Asks every running job that can be cancelled to stop.
    public void CancelAll() { foreach (var j in Running.Where(j => j.Options.Cancellable)) j.Cancel(); }

    /// Completes when no job with this key is running.
    public async Task WhenEnded(string key)
    {
        while (true)
        {
            Job? j;
            lock (_lock) j = _running.FirstOrDefault(x => x.Key == key);
            if (j == null) return;
            await j.Ended.Task;
        }
    }
}
