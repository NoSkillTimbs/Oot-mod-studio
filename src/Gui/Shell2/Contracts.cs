namespace OotModStudio.Gui.Shell2;

// OWNER: P0 (shared by parts A–E; change only through the integration step, UI-PROTOTYPE-SPEC.md section 7)
//
// The types the new shell's parts pass to each other. Each part builds against these in its own copy, so a change
// here breaks the others' merge: ask the orchestrator first.

/// How a toast, a result card, a log line or a pill reads: its tone bar and its colour (Theme.ToneColor, part A).
public enum Tone { Info, Good, Warn, Bad }

/// One row of the readiness checklist (part C), and what OpenSetup / NeedSetup point at.
public enum SetupItem
{
    GameDump,    // required: the game dump (.nup or romfs)
    SizeTable,   // required: the size-table (RESTBL) data folder
    Library,     // required: the mod library folder
    Emulator,    // required: somewhere to install (an emulator, or the sandbox "Test folder (safe)")
    Toolbox,     // optional: Switch Toolbox
    GameUpdate,  // conditional: a game update was found (opens GameUpdateDialog)
}

/// What the Install button shows (UI-PROTOTYPE-SPEC.md section 2, InstallStatus table).
public enum InstallState
{
    NoTarget,     // "⚠ Add your emulator": click opens Setup › Emulator
    Checking,     // "Checking…": the first install plan is being worked out
    UpToDate,     // "✓ Up to date": click opens the menu
    Waiting,      // "Install · n": click installs
    Installing,   // "Installing…" with a MagicMeter: click opens the menu
    Failed,       // "✕ Install failed · Retry": click retries
    SwitchOn,     // "⚠ Switch on Lichii to install": a target is there but off (the startup look adds them off); click switches it on and installs
}

/// The install pill's state. A pure value: <see cref="From"/> (part C, InstallStatus.cs) works it out from the
/// facts MainForm knows; part D feeds it through MainForm.SetInstallStatus.
/// <param name="Changes">the number of changes waiting (Waiting)</param>
/// <param name="Detail">the switched-off target's name (SwitchOn), or what went wrong (Failed)</param>
public sealed partial record InstallStatus(InstallState State, int Changes = 0, string? Detail = null)
{
    // public static InstallStatus From(int targetsOn, int waiting, bool installing, bool lastFailed,
    //                                  string? planError, bool firstPlanPending, string? switchedOff)   -> InstallStatus.cs (C)
}

/// A link on a toast ("Undo", "View", "Set it up", "Details", "Change mod"). Run is called at most once.
public sealed record ToastAction(string Text, Action Run);

/// What a result-card button does. The host (MainForm.ShowResult, part B) wires the standard verbs to the app;
/// <see cref="ResultVerb.Custom"/> runs <see cref="ResultAction.Run"/>.
public enum ResultVerb
{
    TurnOnAndInstall,  // "Turn on & install" (the mod is off)
    OpenMod,           // "Open mod": the mod on the Mods tab
    Details,           // "Details": Activity, at this job's lines
    TryAgain,          // "Try again" (a failed job; Run repeats it)
    Custom,            // a context action ("Swap another", …): Run
}

/// A result-card button. Pure builders (ResultCards.ForSwap…, part B) give the standard verbs with no Run; a
/// context action carries its own.
public sealed record ResultAction(string Text, ResultVerb Verb, Func<Task>? Run = null);

/// A finished job's result card (UI-PROTOTYPE-SPEC.md section 2, ResultCard).
/// <param name="Key">the job's key (the same as its Activity lines and its "View" toast)</param>
/// <param name="ModName">the library mod it wrote into (LibraryMod.Name), or null</param>
/// <param name="ModOn">whether that mod is on</param>
public sealed record JobResult(string Key, Tone Tone, string Title, string Summary, string? ModName, bool ModOn,
                               IReadOnlyList<string> Problems, IReadOnlyList<ResultAction> Actions);

/// Whether a gated control can be used, and if not, why and how to fix it (shown by its WhyLine, part B).
public readonly record struct GateState(bool Open, string? Why = null, string? FixText = null, Action? Fix = null)
{
    public static GateState Ready => new(true);
    public static GateState Closed(string why, string? fixText = null, Action? fix = null) => new(false, why, fixText, fix);
}
