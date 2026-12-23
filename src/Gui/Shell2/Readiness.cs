using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui.Shell2;

// OWNER: C
/// One row of the readiness checklist. <paramref name="Found"/>: a suggestion from the main app's config
/// ("Found in OoT Mod Studio: …"), read only.
public sealed record ReadinessRow(SetupItem Item, bool Done, bool Optional, string Title, string Detail, string? Found = null)
{
    /// The engine term behind the plain name, for the row's tooltip ("RESTBL" for the size table).
    public string? Tip => Item switch
    {
        SetupItem.GameDump => "Your own dump of the game: its extracted romfs folder (a .nup file works too). Every original file is read from it, and it is never changed.",
        SetupItem.SizeTable => "RESTBL Calculator data: the game's resource size tables, checksums and zstd dictionaries.",
        SetupItem.Library => "The folder that holds every mod you make or import, one folder each.",
        SetupItem.Emulator => "Where installing copies the mods that are on (the emulator's load\\" + DeployTarget.TitleId + " folder).",
        SetupItem.Toolbox => "Switch Toolbox: the model editor opened by \"Edit in Switch Toolbox\".",
        SetupItem.GameUpdate => "The game dump is newer than the size-table data: mods may need fixing for the new version.",
        _ => null,
    };
}

/// What a checklist button does (SetupActions.Run carries it out).
public enum ReadinessVerb
{
    UseFound,         // [Use]: take the main app's value (Found)
    ChooseDump,       // "Choose .nup…": sets it (the catalog starts); the checklist doesn't open it
    ChooseRomfs,      // "Choose romfs…": an extracted romfs as the game dump
    InstallTool,      // "Install": download the size-table data / Switch Toolbox
    ChooseSizeTable,  // "Choose folder…" (the RESTBL Calculator's Data folder)
    UseLibrary,       // "Use this": the suggested library folder
    ChooseLibrary,    // "Change…" (with the emulator-folder check)
    SwitchOn,         // "Switch on Lichii": a target in Settings › Mods that is off (found by the startup look) (Arg: its folder)
    OtherFolder,      // "Other folder…": an emulator folder picked by hand
    ChooseToolbox,    // "Choose…" (Toolbox.exe)
    OpenGameUpdate,   // "Check my mods…": the Game update window
    ShowSetting,      // "Show the setting": its box further down in Settings (the Setup card there)
}

/// A checklist button. <paramref name="Arg"/>: the folder (UseLibrary, SwitchOn).
public sealed record ReadinessAction(string Text, ReadinessVerb Verb, string? Arg = null);

/// What is set up and what isn't (UI-PROTOTYPE-SPEC.md section 2, Readiness). Pure: it only looks at the disk to
/// see whether the paths the config names are there.
public static class Readiness
{
    /// <param name="detected">emulators found by name (DeployTarget.Detect)</param>
    /// <param name="mainAppCfg">the main app's config (read only), for "Found:"; null when there is none</param>
    public static IReadOnlyList<ReadinessRow> Compute(StudioConfig cfg, IReadOnlyList<DeployTarget> detected, StudioConfig? mainAppCfg) =>
        Compute(cfg, detected, mainAppCfg, null);

    /// <param name="gameUpdate">the newer game version a check found (e.g. "1.2.0"), or null: the Game update row
    /// is there only then</param>
    public static IReadOnlyList<ReadinessRow> Compute(StudioConfig cfg, IReadOnlyList<DeployTarget> detected, StudioConfig? mainAppCfg, string? gameUpdate)
    {
        var rows = new List<ReadinessRow>();
        string? Found(bool done, string? value, Func<string, bool> ok) =>
            done || mainAppCfg == null || string.IsNullOrWhiteSpace(value) || !Safe(ok, value) ? null : "Found in OoT Mod Studio: " + value;

        // the game dump
        var files = GameFiles.Of(cfg);
        bool dump = files != null;
        string? wrong = null;
        if (!dump && !string.IsNullOrWhiteSpace(cfg.GameRomfs) && RomfsDump.At(cfg.GameRomfs, out wrong) == null) wrong ??= $"Not found at {cfg.GameRomfs}";
        rows.Add(new(SetupItem.GameDump, dump, false, "Game dump",
            files?.Name ?? wrong ?? (!string.IsNullOrWhiteSpace(cfg.GameNup) ? $"Not found at {cfg.GameNup}" : "The romfs folder of your own dump of the game."),
            Found(dump, mainAppCfg?.GameNup, IsFile)));

        // the size-table data
        bool data = IsDataRoot(cfg.DataRoot);
        rows.Add(new(SetupItem.SizeTable, data, false, "Size-table data",
            data ? cfg.DataRoot! : !string.IsNullOrWhiteSpace(cfg.DataRoot) ? $"Not found at {cfg.DataRoot}" : "The RESTBL Calculator's Data folder (a required download). Install it, or choose the folder you have.",
            Found(data, mainAppCfg?.DataRoot, IsDataRoot)));

        // the library
        bool lib = IsDir(cfg.ModLibrary);
        rows.Add(new(SetupItem.Library, lib, false, "Mod library",
            lib ? cfg.ModLibrary! : $"Where your mods are kept. Suggested: {SuggestedLibrary}",
            Found(lib, mainAppCfg?.ModLibrary, IsDir)));

        // somewhere to install. The startup look adds every emulator and recomp it finds switched off, so "there are
        // targets but none is on" is the usual first state: the row names them and says to switch one on.
        var on = cfg.Targets.Where(t => t.Enabled && !string.IsNullOrWhiteSpace(t.Path)).ToList();
        var off = cfg.Targets.Where(t => !t.Enabled && !string.IsNullOrWhiteSpace(t.Path)).ToList();
        var notAdded = MainForm.NotYetAdded(cfg, detected);
        string emuDetail = on.Count > 0 ? "Installs to " + string.Join(", ", on.Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase))
            : off.Count > 0 ? $"In Settings › Mods but switched off: {string.Join(", ", off.Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase))}. Switch on the one you play on to install there."
            : notAdded.Count > 0 ? $"Found on this PC: {string.Join(", ", notAdded.Select(d => d.Name))}. The look adds each to Settings › Mods switched off; then switch on the one you play on."
            : "Where mods are installed: add your emulator's mod folder (emulators and PC recomps are looked for each time the studio opens).";
        rows.Add(new(SetupItem.Emulator, on.Count > 0, false, "Emulator", emuDetail));

        // Switch Toolbox: a required download (the studio reads and writes models and textures with its libraries)
        bool tb = IsFile(cfg.ToolboxExe);
        rows.Add(new(SetupItem.Toolbox, tb, false, "Switch Toolbox",
            tb ? cfg.ToolboxExe! : "Required: the studio reads and writes models and textures with its libraries.",
            Found(tb, mainAppCfg?.ToolboxExe, IsFile)));

        // conditional: a game update
        if (!string.IsNullOrWhiteSpace(gameUpdate))
            rows.Add(new(SetupItem.GameUpdate, false, true, "Game update",
                $"Your game dump has version {gameUpdate}, newer than the size-table data. Check your mods for it."));
        return rows;
    }

    /// The library folder "Use this" suggests: a folder in Documents.
    public static string SuggestedLibrary => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OoT Mod Studio", "Mods");

    /// The required rows done, of the required rows.
    public static (int Done, int Of) Count(IReadOnlyList<ReadinessRow> rows) => (rows.Count(r => !r.Optional && r.Done), rows.Count(r => !r.Optional));

    /// The required rows are done (the optional ones never hold it back).
    public static bool IsReady(IReadOnlyList<ReadinessRow> rows) => rows.Count > 0 && rows.Where(r => !r.Optional).All(r => r.Done);

    /// The readiness pill: "Setup 2/4 ▾", or "✓ Ready".
    public static string PillText(IReadOnlyList<ReadinessRow> rows)
    {
        if (IsReady(rows)) return "✓ Ready";
        var (done, of) = Count(rows);
        return $"Setup {done}/{of} ▾";
    }

    /// A row's buttons, the most likely first: [Use] when the main app has it.
    /// <param name="detected">emulators found and not yet a target. Not offered as buttons since review 3 (SCAN-UI3):
    /// the startup look adds every one it finds, switched off, and the row then offers "Switch on X"</param>
    /// <param name="off">targets in the settings that are switched off ("Switch on Lichii", first: they are there already)</param>
    public static IReadOnlyList<ReadinessAction> ActionsFor(ReadinessRow row, IReadOnlyList<DeployTarget> detected, IReadOnlyList<DeployTarget>? off = null)
    {
        var a = new List<ReadinessAction>();
        if (row.Found != null) a.Add(new("Use", ReadinessVerb.UseFound));
        switch (row.Item)
        {
            case SetupItem.GameDump:
                a.Add(new("Choose romfs…", ReadinessVerb.ChooseRomfs));
                a.Add(new("Choose .nup…", ReadinessVerb.ChooseDump));
                break;
            case SetupItem.SizeTable:
                if (!row.Done) a.Add(new("Install", ReadinessVerb.InstallTool));
                a.Add(new(row.Done ? "Change…" : "Choose folder…", ReadinessVerb.ChooseSizeTable));
                break;
            case SetupItem.Library:
                if (!row.Done) a.Add(new("Use this", ReadinessVerb.UseLibrary, SuggestedLibrary));
                a.Add(new("Change…", ReadinessVerb.ChooseLibrary));
                break;
            case SetupItem.Emulator:
                if (!row.Done)
                    foreach (var t in (off ?? []).Where(t => !t.Enabled && !string.IsNullOrWhiteSpace(t.Path)).DistinctBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Take(4))
                        a.Add(new($"Switch on {t.Name}", ReadinessVerb.SwitchOn, t.Path));
                a.Add(new("Other folder…", ReadinessVerb.OtherFolder));
                break;
            case SetupItem.Toolbox:
                if (!row.Done) a.Add(new("Install", ReadinessVerb.InstallTool));
                a.Add(new(row.Done ? "Change…" : "Choose…", ReadinessVerb.ChooseToolbox));
                break;
            case SetupItem.GameUpdate:
                a.Add(new("Check my mods…", ReadinessVerb.OpenGameUpdate));
                break;
        }
        return a;
    }

    /// The Setup card's own buttons, in Settings: what is set and has a box of its own there is changed in that box, so its
    /// row only leads to it.
    public static IReadOnlyList<ReadinessAction> InSettings(ReadinessRow row, IReadOnlyList<ReadinessAction> actions) =>
        row is { Done: true, Found: null, Item: SetupItem.GameDump or SetupItem.SizeTable or SetupItem.Library or SetupItem.Toolbox } ? [new("Show the setting", ReadinessVerb.ShowSetting)] : actions;

    internal static bool IsFile(string? p) => !string.IsNullOrWhiteSpace(p) && Safe(File.Exists, p);
    internal static bool IsDir(string? p) => !string.IsNullOrWhiteSpace(p) && Safe(Directory.Exists, p);
    /// The RESTBL Calculator's Data folder (it has oot\). Not GameData.FindDataRoot: that also looks around the exe,
    /// which would call an empty setting done.
    internal static bool IsDataRoot(string? p) => IsDir(p) && Safe(Directory.Exists, Path.Combine(p!, "oot"));

    static bool Safe(Func<string, bool> test, string p) { try { return test(p); } catch { return false; } }
}
