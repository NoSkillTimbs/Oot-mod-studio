namespace OotModStudio.Gui.Shell2;

/// The install pill's state from what MainForm knows. Pure.
public sealed partial record InstallStatus
{
    /// <param name="targetsOn">install targets switched on</param>
    /// <param name="waiting">changes waiting to be installed</param>
    /// <param name="installing">an install is running</param>
    /// <param name="lastFailed">the last install failed</param>
    /// <param name="planError">working out what to install failed (why), or null</param>
    /// <param name="firstPlanPending">the first plan since start-up isn't worked out yet</param>
    /// <param name="switchedOff">with no target on, the name of one that is there but switched off (the startup look
    /// adds what it finds off), or null: the pill says to switch it on rather than add one. An emulator found but not
    /// added yet (before the look has run) isn't offered: the look adds it, switched off</param>
    /// The order matters: a running install is shown whatever else is true; with nowhere to install, that comes before
    /// an old failure (the fix is the same: add an emulator); then a failure, then "still working it out", then the
    /// count of changes.
    /// <param name="behind">with changes waiting: the targets that are behind ("Eden"), when not every target on is,
    /// so the tip names them; null: all of them (or one target)</param>
    public static InstallStatus From(int targetsOn, int waiting, bool installing, bool lastFailed, string? planError, bool firstPlanPending, string? switchedOff = null, string? behind = null)
    {
        if (installing) return new(InstallState.Installing, waiting);
        if (targetsOn <= 0)
            return !string.IsNullOrWhiteSpace(switchedOff) ? new(InstallState.SwitchOn, 0, switchedOff) : new(InstallState.NoTarget);
        // no install ran: working out what to install failed. Said as that, not as a failed install
        if (planError != null) return new(InstallState.Failed, waiting, planError) { CheckFailed = !lastFailed };
        if (lastFailed) return new(InstallState.Failed, waiting);
        if (firstPlanPending) return new(InstallState.Checking);
        return waiting > 0 ? new(InstallState.Waiting, waiting, behind) : new(InstallState.UpToDate);
    }

    /// ": why." (a full stop after the why: "…: the game may still have the old mods Click to try again" ran on), or ".".
    static string Said(string? why) => why == null ? "." : ": " + why.TrimEnd() + (why.TrimEnd().EndsWith('.') || why.TrimEnd().EndsWith('!') || why.TrimEnd().EndsWith('?') ? "" : ".");

    /// Failed because the check (what to install) failed, not an install.
    public bool CheckFailed { get; init; }

    /// What the pill says.
    public string PillText => State switch
    {
        InstallState.NoTarget => "⚠ Add your emulator",
        InstallState.SwitchOn => $"⚠ Switch on {Detail ?? "your emulator"} to install",
        InstallState.Checking => "Checking…",
        InstallState.UpToDate => "✓ Up to date",
        InstallState.Waiting => $"● Install {Changes} change{(Changes == 1 ? "" : "s")}",
        InstallState.Installing => "Installing…",
        InstallState.Failed => CheckFailed ? "✕ Couldn't check · Retry" : "✕ Install failed · Retry",
        _ => "",
    };

    /// The pill's colour.
    public Tone PillTone => State switch
    {
        InstallState.NoTarget or InstallState.SwitchOn or InstallState.Waiting => Tone.Warn,
        InstallState.UpToDate => Tone.Good,
        InstallState.Failed => Tone.Bad,
        _ => Tone.Info,
    };

    /// A click installs (changes waiting) or retries (failed).
    public bool ClickInstalls => State is InstallState.Waiting or InstallState.Failed;

    /// A click opens the menu (Installs to, Install again, Open install folder, Emulators…).
    public bool ClickOpensMenu => State is InstallState.UpToDate or InstallState.Installing;

    /// The pill's tooltip: what the state means, and the "Waiting:" list when there is one.
    public string Tip(IReadOnlyList<string>? waiting)
    {
        string head = State switch
        {
            InstallState.NoTarget => "Nothing is installed yet: there's no emulator to install to. Click to set one up.",
            InstallState.SwitchOn => $"{Detail} is in Settings › Mods but switched off, like everything found on this PC. Click to switch it on and install your mods into it.",
            InstallState.Checking => "Working out what your emulator needs…",
            InstallState.UpToDate => "Your emulator has every mod that is on. Click for more.",
            InstallState.Waiting => Detail != null
                ? $"{Detail} {(Detail.Contains(',') ? "are" : "is")} behind your library (the other emulators are up to date). Click (or Ctrl+I) to install."
                : "Your emulator is behind your library. Click (or Ctrl+I) to install.",
            InstallState.Installing => "Installing your mods into the emulator…",
            InstallState.Failed => CheckFailed
                ? "Working out what to install didn't finish" + Said(Detail) + " Nothing was installed or changed. Click to check and install again."
                : "The last install didn't finish" + Said(Detail) + " Click to try again.",
            _ => "",
        };
        if (waiting is not { Count: > 0 } w) return head;
        return head + "\r\n\r\nWaiting:\r\n" + string.Join("\r\n", w.Take(14).Select(x => "• " + x)) + (w.Count > 14 ? $"\r\n… and {w.Count - 14} more" : "");
    }
}
