using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Repair;

/// What an update of an emulator or a recomp does to the place the app installs into: the program moved (its old folder
/// is gone), its mod folder was cleared, its settings file can't be read any more, Longshot's profile forgot the mods.
/// Compared with what was there at the last check (targets-seen.json, by the target's path). Works beside
/// <see cref="EmulatorUpdates"/> (a moved load folder) and <see cref="RecompTargets"/> (a newer recomp build).
/// Only the app's own mod folders are written, and (after a backup) Longshot's list of them.
public static class TargetRepair
{
    /// What was seen last. <paramref name="Folders"/>: the app's mod folders that were there; <paramref name="Settings"/>:
    /// the emulator's settings file was understood; <paramref name="Listed"/>: the folders on in Longshot's profile;
    /// <paramref name="Installed"/>: when the app last installed (ticks).
    public sealed record Seen(string Name, string? Version, string? Stamp, List<string> Folders, bool Settings, List<string> Listed, long Installed);

    /// <paramref name="Moves"/>: targets whose program is somewhere else now. <paramref name="Reinstall"/>: the mod
    /// folder was cleared by an update and can be filled again.
    public sealed record Result(List<(DeployTarget Target, string To)> Moves, List<DeployTarget> Reinstall)
    {
        public static Result Nothing => new([], []);
    }

    static string? StoreFile => RepairPaths.In("targets-seen.json");
    static readonly object Gate = new();

    static Dictionary<string, Seen> Load() =>
        new(StoreFile is { } f ? SmallJson.Load<Dictionary<string, Seen>>(f) ?? [] : [], StringComparer.OrdinalIgnoreCase);

    static void Edit(Action<Dictionary<string, Seen>> change)
    {
        if (StoreFile is not { } f) return;
        lock (Gate) { var all = Load(); change(all); SmallJson.Save(f, all); }
    }

    // ------------------------------------------------------------------ the program of a target

    /// The folder that is there as long as the target's program is: an emulator's user folder, a recomp's build or
    /// profile. Null: a folder of the user's own choice, of which nothing is known.
    internal static string? HomeOf(DeployTarget t)
    {
        if (RecompTargets.RecompOf(t) != null) return RecompTargets.BuildOf(t);
        if (EmulatorUpdates.EmulatorFor(t) is not { } emu) return null;
        string[] tail = emu.Layout == TargetLayout.Ryujinx ? ["contents", "mods"] : ["load"];
        string? at = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(t.Path));
        foreach (var part in tail)
        {
            if (at == null || !Path.GetFileName(at).Equals(part, StringComparison.OrdinalIgnoreCase)) return null;
            at = Path.GetDirectoryName(at);
        }
        return at;
    }

    static string? VersionOf(DeployTarget t, string home) =>
        RecompTargets.RecompOf(t) != null ? RecompTargets.VersionOf(t) : EmulatorUpdates.Read(home).Version;

    /// The program file beside the mods (a recomp's, a portable emulator's): its size and time change with any update.
    static string? StampOf(DeployTarget t, string home)
    {
        IEnumerable<string> files = RecompTargets.RecompOf(t) is { } r ? [Path.Combine(home, r.Exe), Path.Combine(home, "bin", r.Exe)]
            : Path.GetDirectoryName(home) is { } beside ? (EmulatorUpdates.EmulatorFor(t)?.Exes ?? []).Select(x => Path.Combine(beside, x)) : [];
        return files.Select(KnownGood.StampOf).FirstOrDefault(s => s != null);
    }

    /// Why nothing may be installed into a target: its program was there before and is gone. Null: it can be. (Making
    /// the folder again would install where nothing reads it, and report it done.)
    internal static string? Gone(DeployTarget t)
    {
        if (HomeOf(t) is not { } home || Directory.Exists(home)) return null;
        return Load().ContainsKey(t.Path) ? home : null;
    }

    // ------------------------------------------------------------------ the check

    /// Compares each target with what was seen last, repairs or reports what an update did, and remembers what is there
    /// now. Background thread. Moves and re-installs are only returned (<see cref="Apply"/>, an install).
    /// <paramref name="found"/>: the installs the drive scan knows. <paramref name="appData"/>: tests.
    public static Result Check(IReadOnlyList<DeployTarget> targets, IReadOnlyList<LibraryMod> enabled, IReadOnlyList<DeployTarget> found, string? appData = null)
    {
        if (RepairPaths.Folder == null) return Result.Nothing;
        var res = new Result([], []);
        var all = Load();
        var now = new Dictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in targets)
        {
            if (HomeOf(t) is not { } home) continue;
            string key = "target:" + t.Path;
            all.TryGetValue(t.Path, out var was);
            if (!Directory.Exists(home))
            {
                if (was != null) Moved(t, home, key, targets, found, appData, res);
                continue;   // what was seen stays: the next check compares with it too
            }
            RepairLog.Solved(key);
            string? version = VersionOf(t, home) ?? was?.Version, stamp = StampOf(t, home);
            bool updated = was != null && (was.Version != null && version != was.Version || was.Stamp != null && stamp != null && stamp != was.Stamp);
            var here = Deployer.InstalledFolders(t);
            bool cleared = Cleared(t, was, enabled, updated, version, here, res);
            bool settings = Settings(t, home, was);
            var listed = Listed(t, was, here);
            if (updated) CodeMods(t, enabled, was!.Version, version, stamp);
            // a cleared folder stays "cleared by this update" until it is installed into again (Remember)
            now[t.Path] = cleared ? was! with { Settings = settings, Listed = listed }
                                  : new Seen(t.Name, version, stamp, here, settings, listed, was?.Installed ?? 0);
        }
        Edit(store => { foreach (var (k, v) in now) store[k] = v; });
        return res;
    }

    /// The program's folder is gone: the same program somewhere near, or where it is usually, is where the mods go now.
    static void Moved(DeployTarget t, string home, string key, IReadOnlyList<DeployTarget> targets, IReadOnlyList<DeployTarget> found, string? appData, Result res)
    {
        if (TargetAutoscan.Unplugged(home))
        {
            RepairLog.Report(key, "drive|" + home, $"{t.Name} is on a drive that isn't connected ({home}).", "Your mods aren't installed there until it is back.", "Connect the drive, then install again.");
            return;
        }
        var places = Candidates(t, home, found, appData).Where(c => !PathsEqual.Same(c.Path, t.Path) && HomeOf(c) is { } h && Directory.Exists(h))
                                                        .DistinctBy(c => Path.TrimEndingDirectorySeparator(c.Path).ToLowerInvariant()).ToList();
        if (RecompTargets.RecompOf(t) != null && places.Count > 1) places = RecompTargets.Current(places);
        // one the user set up as a target of its own is already installed into; one the scan added by itself isn't
        bool Taken(DeployTarget c) => targets.Any(o => PathsEqual.Same(o.Path, c.Path) && !(o.AutoAdded && !o.Enabled));
        if (places.Count == 1 && !Taken(places[0]) && !RepairLog.WasUndone(key, t.Path + ">" + places[0].Path))
        {
            res.Moves.Add((t, places[0].Path));
            return;
        }
        bool undone = places.Count == 1 && !Taken(places[0]);
        string why = undone ? $"There is one at {HomeOf(places[0])}, which you chose not to use." : places.Count > 1 ? $"More than one {t.Name} was found ({string.Join(", ", places.Select(p => HomeOf(p)))}), so none was picked."
            : places.Count == 1 ? $"The one at {HomeOf(places[0])} is a target of its own." : "It wasn't found anywhere near.";
        RepairLog.Report(key, "gone|" + home + "|" + why, $"{t.Name} isn't at {home} any more. {why}", "Your mods aren't installed there.",
                         "Add it again, or remove it, in Settings › Mods › Emulator targets.");
    }

    static IEnumerable<DeployTarget> Candidates(DeployTarget t, string home, IReadOnlyList<DeployTarget> found, string? appData)
    {
        if (RecompTargets.RecompOf(t) is { } r)
        {
            // beside the old build, one folder up (Longshot\v3.1 → Longshot\v3.2; Hookshot moved to another folder of the same parent)
            var near = RecompTargets.FoundIn([.. Beside(home), .. Beside(Path.GetDirectoryName(home))]);
            return near.Concat(found).Where(c => RecompTargets.RecompOf(c) == r);
        }
        var emu = EmulatorUpdates.EmulatorFor(t);
        var portable = Beside(Path.GetDirectoryName(home)).Select(DeployTarget.DetectPortable).OfType<DeployTarget>();
        return portable.Concat(DeployTarget.Detect(appData)).Concat(found).Where(c => EmulatorUpdates.EmulatorFor(c) == emu);
    }

    /// The folders beside <paramref name="dir"/> (which may be gone itself).
    static List<string> Beside(string? dir)
    {
        try { return Path.GetDirectoryName(dir) is { } up && Directory.Exists(up) ? [.. Directory.EnumerateDirectories(up).Take(500)] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    static string ClearedKey(DeployTarget t) => "cleared:" + t.Path;

    /// None of the mods the app installed is there any more.
    static bool Cleared(DeployTarget t, Seen? was, IReadOnlyList<LibraryMod> enabled, bool updated, string? version, List<string> here, Result res)
    {
        if (was is not { Folders.Count: > 0 } || here.Count > 0 || was.Folders.Any(f => Directory.Exists(Path.Combine(t.Path, f)))) { RepairLog.Solved(ClearedKey(t)); return false; }
        bool running = Deployer.RunningEmulators([t]).Count > 0;
        // by itself only when an install puts back what was there: mods switched since then wait for the user's own install
        bool same = enabled.Select(Deployer.FolderName).ToHashSet(StringComparer.OrdinalIgnoreCase)
                           .SetEquals(was.Folders.Where(f => f is not (Deployer.MergedFolder or Deployer.RestblFolder)));
        if (updated && same && !running) { res.Reinstall.Add(t); return true; }
        RepairLog.Report(ClearedKey(t), $"{was.Installed}|{version}|{running}", $"The mods the app installed into {t.Name} aren't in its mod folder any more ({t.Path}{(updated ? "; it was updated" : "")}).",
                         "The game runs without them.", running ? $"Close {t.Name}, then install again." : "Install again to put them back.", "install");
        return true;
    }

    /// The emulator's own settings file was understood before and isn't now (an update may have changed its layout).
    static bool Settings(DeployTarget t, string home, Seen? was)
    {
        if (RecompTargets.RecompOf(t) != null || EmulatorUpdates.EmulatorFor(t)?.Layout != TargetLayout.Eden) return false;
        string key = "settings:" + t.Path;
        bool ok = EmulatorUpdates.Read(home).SettingsRead;
        if (ok) RepairLog.Solved(key);
        else if (was is { Settings: true })
            RepairLog.Report(key, home, $"{t.Name}'s settings file can't be read any more ({Path.Combine(home, "config", "qt-config.ini")} is gone or has changed).",
                             "The app can't tell whether the emulator reads mods from another folder now; it keeps installing where it did.",
                             $"Start the game once. If the mods don't show, check the mod folder in {t.Name}'s settings and add that folder in Settings › Mods.");
        return ok || was is { Settings: true };
    }

    /// Longshot 4: the mods are in the profile's folder, but an update made its list anew, so they don't load. Their
    /// entries are put back (one the player switched off stays off), after a backup.
    static List<string> Listed(DeployTarget t, Seen? was, List<string> here)
    {
        if (!LongshotProfiles.IsProfile(t)) return [];
        string key = "profile:" + t.Path, file = Path.Combine(RecompTargets.BuildOf(t), "profile.json");
        if (LongshotProfiles.Listed(file) is not { } ids)
        {
            if (was is { Listed.Count: > 0 })
                RepairLog.Report(key, KnownGood.StampOf(file) ?? "gone", $"Longshot's mod list can't be read any more ({file}).", "The app can't switch your mods on there.",
                                 "Switch them on in the Longshot launcher, and look for an app update.");
            return was?.Listed ?? [];
        }
        var mine = here.Where(ids.Contains).ToList();
        var lost = (was?.Listed ?? []).Where(f => here.Contains(f) && !ids.Contains(f)).ToList();
        if (lost.Count == 0) { RepairLog.Solved(key); return mine; }
        var sync = LongshotProfiles.SyncList(t, here, [], switchOn: false);
        if (!sync.Changed)
        {
            RepairLog.Report(key, "busy|" + string.Join("|", lost), $"Longshot's mod list doesn't have {string.Join(", ", lost)} any more.", "Those mods don't load.", "Close Longshot, then install again.", "install");
            return was!.Listed;
        }
        RepairUndo[] undo = sync.Backup is { } b ? [new("file", file, b, RepairLog.HashOf(file))] : [];
        RepairLog.Repaired(key, "", $"Longshot's mod list had lost {string.Join(", ", lost)}; they are in it again.", undo);
        return here;
    }

    static void CodeMods(DeployTarget t, IReadOnlyList<LibraryMod> enabled, string? from, string? to, string? stamp)
    {
        if (RecompTargets.RecompOf(t) != null) return;   // its code patches are followed by the rebuild offer
        var mods = enabled.Where(m => Directory.Exists(Path.Combine(m.Folder, "exefs"))).Select(m => m.Name).ToList();
        if (mods.Count == 0) return;
        RepairLog.Report("codemods:" + t.Path, $"{to}|{stamp}|{string.Join("|", mods)}", $"{t.Name} was updated{(from != to ? $" ({from ?? "?"} → {to ?? "?"})" : "")} while code mods are on: {string.Join(", ", mods)}.",
                         "An emulator update can change how code mods load.", "Start the game once. If it crashes or they don't work, switch them off first.");
    }

    // ------------------------------------------------------------------ applying it

    /// Points the targets at their programs' new places, saves, and notes each as a repair. A target the scan had added
    /// by itself for that place (switched off) goes: it would be there twice.
    public static bool Apply(StudioConfig cfg, Result res)
    {
        bool any = false;
        foreach (var (t, to) in res.Moves)
        {
            string from = t.Path;
            if (PathsEqual.Same(from, to) || !cfg.Targets.Contains(t)) continue;
            // a new list, not a removal: the window may be going through the old one
            cfg.Targets = [.. cfg.Targets.Where(o => ReferenceEquals(o, t) || !PathsEqual.Same(o.Path, to))];
            t.Path = to;
            NoteMove(t, from);
            any = true;
        }
        if (any) cfg.Save();
        return any;
    }

    /// A target that now points at another folder (moved here, by a new load folder or to a newer recomp build).
    public static void NoteMove(DeployTarget t, string from)
    {
        Edit(store => { if (store.Remove(from, out var was)) store[t.Path] = was with { Folders = [], Listed = [], Stamp = null }; });
        RepairLog.Solved("target:" + from);
        RepairLog.Repaired("target:" + from, from + ">" + t.Path, $"{t.Name} reads its mods from {t.Path} now (it was {from}). Your mods are installed there from now on; the old folder is left as it is.",
                           new RepairUndo("target", t.Name, from, t.Path));
    }

    /// After an install: what is in each target now, and the repair it made of a folder an update had cleared.
    public static void Remember(IEnumerable<DeployTarget> installed)
    {
        if (RepairPaths.Folder == null) return;
        var before = Load();
        var now = new Dictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in installed)
        {
            if (HomeOf(t) is not { } home || !Directory.Exists(home)) continue;
            before.TryGetValue(t.Path, out var was);
            var here = Deployer.InstalledFolders(t);
            string? version = VersionOf(t, home) ?? was?.Version, stamp = StampOf(t, home);
            string profile = Path.Combine(RecompTargets.BuildOf(t), "profile.json");
            var listed = LongshotProfiles.IsProfile(t) && LongshotProfiles.Listed(profile) is { } ids ? here.Where(ids.Contains).ToList() : [];
            now[t.Path] = new Seen(t.Name, version, stamp, here, was?.Settings ?? EmulatorUpdates.Read(home).SettingsRead, listed, DateTime.UtcNow.Ticks);
            RepairLog.Solved(ClearedKey(t));
        }
        Edit(store => { foreach (var (k, v) in now) store[k] = v; });
    }

    /// The targets among <paramref name="targets"/> whose installed mods have all gone since the last look (asked before an install).
    public static List<DeployTarget> EmptiedNow(IEnumerable<DeployTarget> targets)
    {
        if (RepairPaths.Folder == null) return [];
        var all = Load();
        return [.. targets.Where(t => all.TryGetValue(t.Path, out var was) && was.Folders.Count > 0 && HomeOf(t) is { } home && Directory.Exists(home)
                                      && !was.Folders.Any(f => Directory.Exists(Path.Combine(t.Path, f))))];
    }

    /// Notes that an install filled emptied mod folders again.
    public static void NoteRefilled(IEnumerable<DeployTarget> emptied)
    {
        foreach (var t in emptied)
            if (Deployer.InstalledFolders(t).Count > 0)
                RepairLog.Repaired(ClearedKey(t), DateTime.UtcNow.Ticks.ToString(), $"{t.Name}'s mod folder had been emptied (an update can do that). Your mods were installed into it again.",
                                   new RepairUndo("install", t.Path, null, null));
    }
}
