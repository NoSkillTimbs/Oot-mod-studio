using System.Collections.Concurrent;

namespace OotModStudio.Server.Services;

public sealed class JobSnapshot
{
    public required string JobId { get; init; }
    public required string Key { get; init; }
    public required string Title { get; init; }
    public double? Fraction { get; set; }
    public string Detail { get; set; } = "";
    public bool Cancellable { get; init; } = true;
    public bool Terminal { get; set; }
    public string Outcome { get; set; } = "running"; // running | done | cancelled | failed
    public string? Error { get; set; }
    public object? ResultCard { get; set; }
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndedAt { get; set; }
}

/// Manages long-running background jobs (install, catalog build, mod import) with live SSE progress and cancellation.
public sealed class JobManager(EventBus bus)
{
    sealed record RunningJob(JobSnapshot Snapshot, CancellationTokenSource Cts);

    readonly ConcurrentDictionary<string, RunningJob> _jobs = new(StringComparer.Ordinal);

    public JobSnapshot Start(
        string key,
        string title,
        Func<Action<double?, string>, CancellationToken, Task<object?>> work,
        bool cancellable = true)
    {
        string id = Guid.NewGuid().ToString("N")[..12];
        var snap = new JobSnapshot
        {
            JobId = id,
            Key = key,
            Title = title,
            Cancellable = cancellable,
        };
        var cts = new CancellationTokenSource();
        var running = new RunningJob(snap, cts);
        _jobs[id] = running;

        bus.Publish("job.started", snap);

        _ = Task.Run(async () =>
        {
            void Report(double? fraction, string detail)
            {
                snap.Fraction = fraction is { } f ? Math.Clamp(f, 0, 1) : null;
                snap.Detail = detail;
                bus.Publish("job.progress", new
                {
                    jobId = snap.JobId,
                    key = snap.Key,
                    title = snap.Title,
                    fraction = snap.Fraction,
                    detail = snap.Detail,
                    cancellable = snap.Cancellable,
                    terminal = false,
                });
            }

            try
            {
                var resultCard = await work(Report, cts.Token);
                snap.Fraction = 1.0;
                snap.Terminal = true;
                snap.Outcome = "done";
                snap.ResultCard = resultCard;
                snap.EndedAt = DateTimeOffset.UtcNow;
            }
            catch (OperationCanceledException)
            {
                snap.Terminal = true;
                snap.Outcome = "cancelled";
                snap.Detail = "Cancelled";
                snap.EndedAt = DateTimeOffset.UtcNow;
            }
            catch (Exception ex)
            {
                snap.Terminal = true;
                snap.Outcome = "failed";
                snap.Error = ex.Message;
                snap.Detail = ex.Message;
                snap.EndedAt = DateTimeOffset.UtcNow;
            }
            finally
            {
                bus.Publish("job.ended", new
                {
                    jobId = snap.JobId,
                    key = snap.Key,
                    title = snap.Title,
                    outcome = snap.Outcome,
                    error = snap.Error,
                    resultCard = snap.ResultCard,
                    terminal = true,
                });
            }
        });

        return snap;
    }

    public JobSnapshot? Get(string jobId) => _jobs.TryGetValue(jobId, out var r) ? r.Snapshot : null;

    public IReadOnlyList<JobSnapshot> List() => _jobs.Values.Select(v => v.Snapshot).OrderByDescending(s => s.StartedAt).ToList();

    public bool Cancel(string jobId)
    {
        if (!_jobs.TryGetValue(jobId, out var r) || r.Snapshot.Terminal || !r.Snapshot.Cancellable)
            return false;
        r.Cts.Cancel();
        return true;
    }
}
