namespace OotModStudio.Import;

/// Cancelling a step that reports its progress: the next report after the cancel throws, so a long step stops at its
/// next stage without every stage taking a token.
public static class CancelProgress
{
    /// <paramref name="progress"/> with the cancel checked at every report; itself when <paramref name="cancel"/> can't be cancelled.
    public static IProgress<(double, string)>? Over(IProgress<(double, string)>? progress, CancellationToken cancel) =>
        !cancel.CanBeCanceled ? progress : new SyncProgress<(double, string)>(p => { cancel.ThrowIfCancellationRequested(); progress?.Report(p); });
}
