namespace OotModStudio.Mods;

/// How the last install ended. The install works it out once; the pill, the toast and the cards all show this one.
/// <param name="Whole">every emulator took every file</param>
/// <param name="Why">what is missing, in one sentence; null when it is whole</param>
public sealed record InstallOutcome(bool Whole, string? Why = null)
{
    /// <param name="ran">the install ran to its end (false: it stopped with an error)</param>
    public static InstallOutcome Of(bool ran, IEnumerable<DeployReport> reports) =>
        !ran ? new(false, "the game may still have the old mods")
        : DeployReport.Unfinished(reports) is { } missing ? new(false, missing) : new(true);
}
