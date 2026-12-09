using OotModStudio.Import;
using OotModStudio.Import.Source;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// Q13: model builds made by an older importer are flagged on their mod's row with a one-click Rebuild, which
/// rebuilds from the saved source copy with the saved Made-from choice. Never automatic.
public sealed partial class MainForm
{
    /// The model builds of a mod made with an older importer (or before importer versions were recorded); a swap's
    /// record is never one (<see cref="ModFacts.OlderBuildsOf"/>).
    static List<(string Target, BuildSettings? Settings)> OlderBuilds(LibraryMod m) => ModFacts.OlderBuildsOf(m.Folder);

    /// Rebuilds every older model build of the mod from its saved source copy and saved choices.
    async Task RebuildOlderBuilds(LibraryMod m)
    {
        if (_rebuilding.Contains(m.Folder)) { Say($"{m.Name} is already being rebuilt."); return; }
        var older = OlderBuilds(m);
        foreach (var (target, s) in older) await RebuildModel(m, target, s, null);
        RefreshMods();
        if (m.Enabled && older.Count > 0) Log("  the mod is on: install it (Ctrl+I) to try the rebuilt model.");
    }

    /// Rebuilds one model build of a mod from its saved source and saved choices; <paramref name="leftOut"/>, when
    /// given, replaces the parts left out. A swap's record is made again through the swap (the same swap without the
    /// left-out parts, recorded for "Restore the game's model"), never through the importer (<see cref="RebuildRoute"/>).
    /// False when it couldn't (logged).
    async Task<bool> RebuildModel(LibraryMod m, string target, BuildSettings? s, IReadOnlyCollection<string>? leftOut)
    {
        bool swap = RebuildRoute.ThroughSwap(s);
        string? source = s?.Source;
        if (!swap)
        {
            bool game = source != null && source.StartsWith("Model/", StringComparison.Ordinal) && !File.Exists(source);
            if (!game && (source == null || !File.Exists(source))) source = FindSourceCopy(m);
            if (source == null) { Log($"Can't rebuild {target} in {m.Name}: its source copy (in {Path.Combine(m.Folder, "source")}) wasn't found. Import the file again."); return false; }
        }
        // one rebuild of a model at a time: the same key is refused while it runs (a double click, the Parts
        // list's Rebuild while the row's link is still going)
        string key = $"rebuild:{Path.GetFullPath(m.Folder)}|{target}".ToLowerInvariant();
        if (_jobs.IsRunning(key)) { Say($"{target} in {m.Name} is already being rebuilt."); return false; }
        Log(swap ? $"Rebuilding {target} in {m.Name}: the swap of {source} made again" : $"Rebuilding {target} in {m.Name} from {source}");
        _rebuilding.Add(m.Folder);
        // the model, its textures and packs are rewritten: installs and the install check wait for them
        using var writing = await OpenModWriteAsync(ModWrites.For(_studio, m.Folder), $"the rebuild of {target}");
        try
        {
            var outcome = await _jobs.Run(key, "Rebuild", async job =>
            {
                var made = await Task.Run(() => RebuildRoute.Run(_studio, m.Folder, target, s, source, leftOut, GuessMadeFromCatalog, job.AsProgress()));
                job.Report(1, "done");
                Log("  " + made.Said);
                foreach (var nt in made.Notes) Log("  " + nt);
                foreach (var w in made.Warnings.Take(8)) Log("  warning: " + w);
            }, new JobOptions(Terminal: true, Cancellable: false));
            // done: a waiting install runs and the state is checked (the mod's model file changed); otherwise the
            // build may have stopped part way, so a waiting install is dropped
            if (outcome == JobOutcome.Done) { writing.Commit(); RefreshInstallState(); }
            else writing.Fail();
            return outcome == JobOutcome.Done;
        }
        finally { _rebuilding.Remove(m.Folder); }   // the session, left open by a throw, ends failed when disposed
    }

    readonly HashSet<string> _rebuilding = new(StringComparer.OrdinalIgnoreCase);

    /// The model file in the mod's own source copy (&lt;mod&gt;/source/…), or null.
    static string? FindSourceCopy(LibraryMod m)
    {
        return FileIdentification.FindSourceModel(Path.Combine(m.Folder, "source"));
    }

    /// The made-from character guessed from bone names (60 % rule), or null.
    string? GuessMadeFromCatalog(SourceModel src)
    {
        if (_catalog == null) return null;
        var chars = _catalog.Entries.Where(e => e.Kind == Catalog.CatalogKind.Character && e.Skinned && e.ModelPaths.Any(p => p.EndsWith(".zs")));
        return ImportPipeline.GuessMadeFrom(src, chars.Select(e => (e.ModelPaths.First(p => p.EndsWith(".zs")), (IReadOnlyCollection<string>)e.BoneNameIds.Select(i => _catalog.Names[i]).ToList())))?.Romfs;
    }
}
