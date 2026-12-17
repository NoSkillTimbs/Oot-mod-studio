using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// The install check's part for the PC recomps (Hookshot, Longshot), which are rebuilt and updated by their own
/// launchers:
/// - a saved target follows its recomp's build in use (<see cref="RecompTargets.NewerBuildFor"/>): a new version, a
///   rebuild beside the old one, or a build whose folder is gone. The old build's mods folder is left as it is.
/// - code patches (exefs IPS) can't load in a recomp, which is compiled ahead of time: they have to
///   be built into it. When the build in use lacks the switched-on mods' patches (a launcher update or rebuild starts
///   again from the game's own code), the check offers a Rebuild (<see cref="RecompCodePatches.PlanFor"/>), which
///   bakes them into a new folder beside the build. It never starts by itself.
public sealed partial class MainForm
{
    internal sealed record RecompCheck(List<(DeployTarget Saved, DeployTarget Now)> Moves, List<RecompCodePatches.Plan> Rebuilds, List<string> Notes)
    {
        public static readonly RecompCheck None = new([], [], []);
    }

    // PlanFor reads the build's whole main (about 80 MB) to tell whether the patches are in it: worked out again only
    // when that file or a switched-on mod's patches changed. Used from the install check's one background run at a time.
    readonly Dictionary<string, (string Key, RecompCodePatches.Plan? Plan, string? Reason)> _recompPlans = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _recompOffered = new(StringComparer.OrdinalIgnoreCase), _recompNoted = new(StringComparer.Ordinal);
    readonly HashSet<string> _recompRebuilding = new(StringComparer.OrdinalIgnoreCase);

    /// What the install check does about the recomp targets among <paramref name="targets"/> (background thread).
    internal static RecompCheck CheckRecomps(IReadOnlyList<DeployTarget> targets, IReadOnlyList<LibraryMod> enabled, IReadOnlyList<DeployTarget> detected,
                                             Dictionary<string, (string Key, RecompCodePatches.Plan? Plan, string? Reason)> cache)
    {
        if (!targets.Any(t => RecompTargets.RecompOf(t) != null)) return RecompCheck.None;
        var check = new RecompCheck([], [], []);
        string patchKey = PatchKey(enabled);
        foreach (var t in targets)
        {
            if (RecompTargets.RecompOf(t) is null) continue;
            var now = t;
            // follow the build in use. When that build is a target of its own already, both stay as the user set them,
            // and this older one is not offered a rebuild (its build in use is checked through its own target).
            if (RecompTargets.NewerBuildFor(t, detected) is { } newer)
            {
                if (targets.Any(o => PathsEqual.Same(o.Path, newer.Path))) continue;
                check.Moves.Add((t, newer));
                now = newer;
            }
            string build = RecompTargets.BuildOf(now);
            string key = patchKey + "¦" + MainStamp(build);
            if (!cache.TryGetValue(build, out var known) || known.Key != key)
            {
                RecompCodePatches.Plan? plan = null; string? reason;
                try { plan = RecompCodePatches.PlanFor(now, enabled, out var no); reason = no.Reason; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { reason = $"{now.Name}'s code patches can't be checked: {e.Message}"; }
                cache[build] = known = (key, plan, reason);
            }
            if (known.Plan is { } p && !check.Rebuilds.Any(r => PathsEqual.Same(r.Build, p.Build))) check.Rebuilds.Add(p);
            else if (known.Reason is { } why) check.Notes.Add($"{now.Name}: {why}");
        }
        return check;
    }

    /// The switched-on mods' exefs files as a key (name, size, time): a patch added, changed or switched off.
    static string PatchKey(IEnumerable<LibraryMod> enabled)
    {
        var parts = new List<string>();
        foreach (var m in enabled)
        {
            string exefs = Path.Combine(m.Folder, "exefs");
            try
            {
                if (!Directory.Exists(exefs)) continue;
                foreach (var f in Directory.EnumerateFiles(exefs, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
                {
                    var i = new FileInfo(f);
                    parts.Add($"{f}|{i.Length}|{i.LastWriteTimeUtc.Ticks}");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { parts.Add(exefs + "|?"); }
        }
        return string.Join(";", parts);
    }

    /// The build's kept main (size, time), so a rebuild in place is noticed.
    static string MainStamp(string build)
    {
        try
        {
            if (RecompCodePatches.ExefsOf(build) is not { } ex) return build + "|none";
            var i = new FileInfo(Path.Combine(ex, "main"));
            return $"{build}|{i.Length}|{i.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return build + "|?"; }
    }

    /// The install check's result for the recomps, on the UI thread. True when a target moved (the install check has to
    /// compare again, against the new folder).
    bool ApplyRecompCheck(RecompCheck check)
    {
        bool moved = false;
        foreach (var (saved, now) in check.Moves)
        {
            if (PathsEqual.Same(saved.Path, now.Path) || Repair.RepairLog.WasUndone("target:" + saved.Path, saved.Path + ">" + now.Path)) continue;
            string from = saved.Path;
            Log($"{RecompTargets.NewBuildNote(now)} (was {RecompTargets.BuildOf(saved)}; its mods folder is left as it is)", Tone.Info);
            saved.Path = now.Path;
            Repair.TargetRepair.NoteMove(saved, from);
            moved = true;
        }
        if (moved) { _cfg.Save(); RefreshTargets(); }
        foreach (var plan in check.Rebuilds)
        {
            string key = plan.Build + "¦" + string.Join(",", plan.Patches.Select(p => p.Name));
            if (_recompRebuilding.Contains(plan.Build) || !_recompOffered.Add(key)) continue;   // offered once per build and set of patches
            Log(plan.Note, Tone.Warn);
            Toast(Tone.Warn, $"{plan.Recomp} doesn't have the code of {string.Join(", ", plan.Patches.Select(p => Path.GetFileNameWithoutExtension(p.Source)).Distinct())}, " +
                             $"so those code patches don't work in it (a {plan.Recomp} update or rebuild drops them). Rebuild puts them back.",
                new ToastAction("Rebuild…", () => _ = RebuildRecomp(plan)));
        }
        foreach (var note in check.Notes)
            if (_recompNoted.Add(note)) Log(note, Tone.Warn);
        return moved;
    }

    /// The Rebuild the install check offers: asks first (it takes most of an hour), then bakes the patches into a
    /// copy of the game's main and runs the build's own builder into a new folder, with its progress on the Activity
    /// bar. When it has built, the recomps are looked for again: the new build is then the one in use, and the
    /// install check moves the target there.
    internal async Task RebuildRecomp(RecompCodePatches.Plan plan)
    {
        string mins = plan.Estimate is { } e ? $"about {Math.Max(1, (int)Math.Round(e.TotalMinutes))} minutes" : "a while (often 50 minutes to 2 hours)";
        string ask = $"Rebuild {plan.Recomp} with the code of {string.Join(", ", plan.Patches.Select(p => p.Name).Distinct())}?\n\n" +
                     $"From: {plan.Build}\nInto a new folder: {plan.Out}\n\nIt takes {mins} and uses the CPU heavily. " +
                     $"The build you have now isn't changed. When it's done, your mods are installed into the new build.";
        if (MessageBox.Show(this, ask, $"Rebuild {plan.Recomp}", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        if (!_recompRebuilding.Add(plan.Build)) return;
        Log($"Rebuilding {plan.Recomp}: {plan.CommandLine}", Tone.Info);
        int code = -1;
        try
        {
            var outcome = await _jobs.Run("recomp-rebuild:" + plan.Build, $"Rebuild {plan.Recomp} with code patches", async j =>
            {
                j.Report(0, "baking the code patches");
                await Task.Run(() => RecompCodePatches.Prepare(plan), j.Token);
                code = await RecompCodePatches.Run(plan, new SyncProgress<RecompCodePatches.Progress>(p => j.Report(p.Fraction, p.ToString())), j.Token);
                if (code != 0) throw new InvalidOperationException($"{plan.Recomp}'s builder stopped with code {code}. Its log: {plan.Log}");
            }, new JobOptions(Terminal: true, Cancellable: true));
            if (outcome != JobOutcome.Done || IsDisposed || Life.IsCancellationRequested) return;
            Log($"{plan.Recomp} rebuilt with code patches into {plan.Out}.", Tone.Good);
            await RecompTargets.Rescan();
            if (IsDisposed || Life.IsCancellationRequested) return;
            UI(() => { _detectStale = true; RefreshTargets(); RefreshInstallState(); });
        }
        finally { _recompRebuilding.Remove(plan.Build); }
    }
}
