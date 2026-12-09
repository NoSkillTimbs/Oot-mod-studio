using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui.Shell2;

// OWNER: C
/// What the checklist's buttons need from the window: pickers, a warning, and "this changed, re-read it". MainForm
/// is the real one; tests use a fake, so nothing here shows a window or saves the profile.
public interface ISetupHost
{
    StudioConfig Config { get; }
    /// A file picker (null: closed).
    string? PickFile(string title, string filter);
    /// A folder picker (null: closed).
    string? PickFolder(string title, string? start);
    /// A warning with one verb and Cancel; true when the verb was chosen.
    bool Confirm(string title, string text, string verb);
    /// The library folder may be used (not an emulator's install folder; says why when not).
    bool LibraryOk(string folder);
    /// A setting changed: save the config and re-read what is read from it.
    void Changed(SetupItem item);
    /// Opens the game dump in Files › Workshop.
    void OpenDump(string path);
    /// Downloads and sets up the size-table data or Switch Toolbox.
    void Install(SetupItem item);
    void OpenGameUpdate();
    void Say(Tone tone, string text);
}

/// Carries out a checklist button (UI-PROTOTYPE-SPEC.md section 2, Readiness: actions).
public static class SetupActions
{
    /// <param name="mainAppCfg">the main app's config, for [Use] (read only)</param>
    /// <param name="openDump">a dump set here is also opened in Files › Workshop. The window's checklists (the
    /// welcome card, the Setup card, the pill's drop-down) pass false: the dump is set and the catalog starts, and the
    /// user stays where they are (CHECK-REPORT-2 item 1). Only the Workshop's own buttons open the dump browser.</param>
    public static void Run(ReadinessAction action, ISetupHost host, StudioConfig? mainAppCfg = null, bool openDump = true)
    {
        var cfg = host.Config;
        switch (action.Verb)
        {
            case ReadinessVerb.ChooseDump:
                if (host.PickFile("Choose your game dump", "Game dumps (*.nup)|*.nup|All files|*.*") is { } nup) SetDump(host, nup, openDump);
                break;
            case ReadinessVerb.ChooseRomfs:
                if (host.PickFolder("Your dump's romfs folder", cfg.GameRomfs) is { } folder) SetRomfs(host, folder, openDump);
                break;
            case ReadinessVerb.ChooseSizeTable:
                if (host.PickFolder("The RESTBL Calculator's Data folder (it holds oot\\)", cfg.DataRoot) is { } data)
                {
                    string? root = Readiness.IsDataRoot(data) ? data : Readiness.IsDataRoot(Path.Combine(data, "Data")) ? Path.Combine(data, "Data") : null;
                    if (root == null) { host.Say(Tone.Warn, $"{data} isn't the size-table data: pick the RESTBL Calculator's Data folder (the one with oot inside)."); break; }
                    cfg.DataRoot = root;
                    host.Changed(SetupItem.SizeTable);
                }
                break;
            case ReadinessVerb.ChooseToolbox:
                if (host.PickFile("Choose Switch Toolbox", "Toolbox.exe|Toolbox.exe|Programs (*.exe)|*.exe") is { } exe) { cfg.ToolboxExe = exe; host.Changed(SetupItem.Toolbox); }
                break;
            case ReadinessVerb.InstallTool:
                break;   // handled by the row (size table or Toolbox): see below
            case ReadinessVerb.UseLibrary:
                if (action.Arg is { } suggested) SetLibrary(host, suggested, create: true);
                break;
            case ReadinessVerb.ChooseLibrary:
                if (host.PickFolder("Your mod library folder", cfg.ModLibrary) is { } lib) SetLibrary(host, lib, create: false);
                break;
            case ReadinessVerb.SwitchOn:
                if (cfg.Targets.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Path) && action.Arg != null && PathsEqual.Same(t.Path, action.Arg)) is not { } off)
                { host.Say(Tone.Warn, "That install folder isn't in Settings › Mods any more."); break; }
                // the user's switch: the target is theirs from now on, and later looks never move it (SCAN-B2)
                if (!off.Enabled || off.AutoAdded) { off.SwitchByUser(true); host.Changed(SetupItem.Emulator); }
                break;
            case ReadinessVerb.OtherFolder:
                if (host.PickFolder("The emulator's mod folder for this game (it usually ends in " + DeployTarget.TitleId + ")", null) is { } picked)
                {
                    // a recomp's folder (its build, bin or mods) is that recomp's <build>\mods, not an Eden load folder
                    var t = RecompTargets.FromPicked(picked)
                            ?? new DeployTarget { Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(picked)), Layout = TargetLayout.Eden, Path = DeployTarget.NormaliseGameFolder(TargetLayout.Eden, picked) };
                    AddTarget(host, t);
                }
                break;
            case ReadinessVerb.OpenGameUpdate:
                host.OpenGameUpdate();
                break;
            case ReadinessVerb.UseFound:
                if (mainAppCfg == null) break;
                UseFound(host, mainAppCfg, openDump: openDump);
                break;
        }
    }

    /// The Install button of a row (size-table data or Switch Toolbox).
    public static void Run(ReadinessRow row, ReadinessAction action, ISetupHost host, StudioConfig? mainAppCfg = null, bool openDump = true)
    {
        if (action.Verb == ReadinessVerb.InstallTool) { host.Install(row.Item); return; }
        if (action.Verb == ReadinessVerb.UseFound && mainAppCfg != null) { UseFound(host, mainAppCfg, row.Item, openDump); return; }
        Run(action, host, mainAppCfg, openDump);
    }

    /// Sets the dump; Changed has the window read it again (the catalog starts, with a meter in the row).
    /// <paramref name="open"/>: also open it in Files › Workshop, in one action (it used to take Open, then "Use as
    /// game dump"): the Workshop's "Choose romfs…", "Choose .nup…" and "Use the path above". A checklist passes false.
    public static void SetDump(ISetupHost host, string nup, bool open = true)
    {
        host.Config.GameNup = nup;
        host.Changed(SetupItem.GameDump);
        if (open) host.OpenDump(nup);
    }

    /// Sets an extracted romfs folder (or a folder holding it) as the game dump; says what is wrong when it isn't one.
    public static void SetRomfs(ISetupHost host, string folder, bool open = true)
    {
        if (RomfsDump.Find(folder, out var why) is not { } romfs) { host.Say(Tone.Warn, why!); return; }
        host.Config.GameRomfs = romfs.Folder;
        host.Changed(SetupItem.GameDump);
        if (RomfsNote(host.Config, romfs) is { } note) host.Say(Tone.Info, note);
        if (open) host.OpenDump(romfs.Newest().Folder);
    }

    /// What to know about the romfs folder that is set: why the .nup is read instead, or which other folder of the dump is. Null: nothing.
    internal static string? RomfsNote(StudioConfig cfg, RomfsDump romfs) =>
        GameFiles.Of(cfg)?.Why is { } why ? why
        : romfs.Newest() is { } newest && newest != romfs ? $"Version {newest.VersionName} is used, from {newest.Update ?? newest.Folder}."
        : null;

    static void UseFound(ISetupHost host, StudioConfig main, SetupItem? only = null, bool openDump = true)
    {
        var cfg = host.Config;
        if ((only is null or SetupItem.GameDump) && !Readiness.IsFile(cfg.GameNup) && Readiness.IsFile(main.GameNup)) { SetDump(host, main.GameNup!, openDump); if (only != null) return; }
        if ((only is null or SetupItem.SizeTable) && !Readiness.IsDataRoot(cfg.DataRoot) && Readiness.IsDataRoot(main.DataRoot)) { cfg.DataRoot = main.DataRoot; host.Changed(SetupItem.SizeTable); if (only != null) return; }
        if ((only is null or SetupItem.Toolbox) && !Readiness.IsFile(cfg.ToolboxExe) && Readiness.IsFile(main.ToolboxExe)) { cfg.ToolboxExe = main.ToolboxExe; host.Changed(SetupItem.Toolbox); }
    }

    static void SetLibrary(ISetupHost host, string folder, bool create)
    {
        if (!host.LibraryOk(folder)) return;
        if (create)
        {
            try { Directory.CreateDirectory(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { host.Say(Tone.Bad, $"Couldn't make {folder}: {e.Message}"); return; }
        }
        host.Config.ModLibrary = folder;
        host.Changed(SetupItem.Library);
    }

    /// Adds an install folder the user picked themselves ("Other folder…", Settings › Mods' "Add …" buttons) and
    /// switches it on; a folder that is already a target is switched back on. Added by hand, it is no longer on the
    /// removed list the startup look keeps. The rule (picked by the user: on; found by the studio: off) is
    /// <see cref="TargetAutoscan.AddTarget"/>'s, the one place targets are added (SCAN-UI3).
    public static void AddTarget(ISetupHost host, DeployTarget target)
    {
        if (TargetAutoscan.AddTarget(host.Config, target, pickedByUser: true).Changed) host.Changed(SetupItem.Emulator);
    }
}
