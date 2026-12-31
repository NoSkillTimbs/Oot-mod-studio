using OotModStudio.Gui.Shell2;
using OotModStudio.Import;
using OotModStudio.Import.Source;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// Makes one model build of a mod again (the Parts list's Rebuild, and ↻: MainForm.Reimport.cs): it
/// rebuilds from the saved source copy with the saved Made-from choice. Never automatic.
public sealed partial class MainForm
{
    /// Rebuilds one model build of a mod from its saved source and saved choices; <paramref name="leftOut"/>, when
    /// given, replaces the parts left out. A swap's record is made again through the swap (the same swap without the
    /// left-out parts, recorded for "Restore the game's model"), never through the importer (<see cref="RebuildRoute"/>).
    /// False when it couldn't (logged).
    async Task<bool> RebuildModel(LibraryMod m, string target, BuildSettings? s, IReadOnlyCollection<string>? leftOut, SourceFinder.Found? found = null, ICollection<string>? made = null)
    {
        bool swap = RebuildRoute.ThroughSwap(s);
        string? source = s?.Source;
        if (!swap)
        {
            if (!SourceFinder.FromGame(s))
            {
                found ??= await Task.Run(() => FindSource(m, s));
                if (found.File == null) { Log($"Can't rebuild {target} in {m.Name}: {(source == null ? "its source" : Path.GetFileName(source))} wasn't found{(found.Choices.Count > 1 ? $" for certain ({found.Choices.Count} different files have that name)" : "")}. Click ↻ on the mod to say where it is.", Tone.Warn); return false; }
                try
                {
                    var keep = found; string? said = null; source = await Task.Run(() => SourceFinder.Keep(m.Folder, keep, out said));
                    if (said != null) Log($"  {m.Name}: {said}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log($"Can't rebuild {target} in {m.Name}: {e.Message}", Tone.Warn); return false; }
                if (s != null) s.Source = source;
            }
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
                var built = await Task.Run(() => RebuildRoute.Run(_studio, m.Folder, target, s, source, leftOut, GuessMadeFromCatalog, job.AsProgress()));
                job.Report(1, "done");
                Log("  " + built.Said);
                foreach (var nt in built.Notes) Log("  " + nt);
                foreach (var w in built.Warnings.Distinct()) Log("  warning: " + w);
                foreach (var f in built.Files) made?.Add(f);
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

    /// Where the file of an import is now (<see cref="SourceFinder"/>: never a guess).
    SourceFinder.Found FindSource(LibraryMod m, BuildSettings? s) => SourceFinder.Find(m.Folder, s, [.. _cfg.SourceFolders, .. _cfg.ModelSources], _studio.Library.Root);

    /// The made-from character guessed from bone names (60 % rule), or null.
    string? GuessMadeFromCatalog(SourceModel src)
    {
        if (_catalog == null) return null;
        var chars = _catalog.Entries.Where(e => e.Kind == Catalog.CatalogKind.Character && e.Skinned && e.ModelPaths.Any(p => p.EndsWith(".zs")));
        return ImportPipeline.GuessMadeFrom(src, chars.Select(e => (e.ModelPaths.First(p => p.EndsWith(".zs")), (IReadOnlyCollection<string>)e.BoneNameIds.Select(i => _catalog.Names[i]).ToList())))?.Romfs;
    }
}
