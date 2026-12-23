using OotModStudio.Mods;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Anim;

/// A mod's copy of one of the game's animation sets that differs from the game's: animations were imported into
/// it. <see cref="Added"/> are the clips the game's set doesn't have; <see cref="Replaced"/> is true when it also
/// differs in the clips the game does have (an import that replaced one). <see cref="Fitted"/>: the set also holds the
/// game's animations fitted to an imported model, which clearing leaves in place.
public sealed record ImportedSet(string Mod, string ModRoot, string RomfsPath, string File, IReadOnlyList<string> Added, bool Replaced, bool Fitted = false)
{
    public string Describe() => $"{Mod}: {Path.GetFileName(RomfsPath).Split('.')[0]} — " +
        (Added.Count > 0 ? $"{Added.Count} imported animation{(Added.Count == 1 ? "" : "s")}" : "changed animations") + (Replaced && Added.Count > 0 ? ", and changed ones" : "");
}

/// Finding and clearing imported animations. An import writes the mod's own copy of a game animation set
/// (Model/&lt;set&gt;.anim.bfres.zs) with the new clip in it; clearing removes that copy, so the game's set is used
/// again. Every removed file is backed up first (&lt;mod&gt;/.backups), so a clear can be taken back from the mod's
/// backups.
public static class AnimImports
{
    const string Suffix = ".anim.bfres.zs";

    /// The mods imports can live in: the library's, and the Workshop mod when it is outside the library
    /// (<see cref="ModWrites.Targets"/>, as name and folder).
    public static List<(string Name, string Root)> Mods(Studio studio) => ModWrites.Targets(studio).Select(m => (m.Name, m.Root)).ToList();

    /// The sets with imports in the given mods; <paramref name="onlySets"/> (romfs paths) limits it to one
    /// character's sets. Sets the game doesn't have at all are left alone: they aren't imports into a game set.
    public static List<ImportedSet> Find(Studio studio, IEnumerable<(string Name, string Root)> mods, IEnumerable<string>? onlySets = null)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed to tell imported animations from the game's.");
        var only = onlySets?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var res = new List<ImportedSet>();
        foreach (var (name, root) in mods)
        {
            string dir = Path.Combine(root, "romfs", "Model");
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*" + Suffix).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string romfs = "Model/" + Path.GetFileName(file);
                if (only != null && !only.Contains(romfs)) continue;
                if (van.Read(romfs) is not { } vanilla) continue;
                var bytes = System.IO.File.ReadAllBytes(file);
                if (bytes.AsSpan().SequenceEqual(vanilla)) continue;
                try
                {
                    var mine = Clips(studio, bytes, romfs);
                    var theirs = Clips(studio, vanilla, romfs);
                    var added = mine.Keys.Where(k => !theirs.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
                    bool replaced = theirs.Any(kv => !mine.TryGetValue(kv.Key, out var m) || m != kv.Value);
                    if (added.Count == 0 && !replaced) continue;
                    // an imported model's set differs in every clip (fitted to it): only what was put in since is an import
                    bool fitted = ShownModel.FittedSet(studio, romfs, root) != null;
                    if (fitted) replaced = ClipSwap.Recorded(root).GetValueOrDefault(romfs)?.Keys.Any(theirs.ContainsKey) == true;   // added ones are recorded too
                    if (added.Count > 0 || replaced) res.Add(new ImportedSet(name, root, romfs, file, added, replaced, fitted));
                }
                catch { res.Add(new ImportedSet(name, root, romfs, file, [], true)); }   // unreadable: it is not the game's, so it counts
            }
        }
        return res;
    }

    /// Clip name -> (frames, loop, bones): enough to see that a game clip was replaced.
    static Dictionary<string, (int, bool, int)> Clips(Studio studio, byte[] raw, string romfs)
    {
        var plain = Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, romfs) : raw;
        var res = new Dictionary<string, (int, bool, int)>(StringComparer.Ordinal);
        foreach (var c in AnimationArchive.Load(plain, Path.GetFileName(romfs)).Skeletal) res[c.Name] = (c.FrameCount, c.Loop, c.BoneNames.Count);
        return res;
    }

    /// The question asked before clearing: each mod and set, how many animations go, and where the backups are.
    public static string ClearPrompt(string whose, IReadOnlyList<ImportedSet> found)
    {
        int clips = found.Sum(f => f.Added.Count);
        var lines = found.Take(12).Select(f => "  • " + f.Describe()).ToList();
        if (found.Count > 12) lines.Add($"  … and {found.Count - 12} more");
        return $"Clear the imported animations of {whose}?\r\n\r\n" + string.Join("\r\n", lines) +
            $"\r\n\r\n{(clips > 0 ? $"{clips} imported animation{(clips == 1 ? "" : "s")} will" : "These changed sets will")} be removed from {found.Select(f => f.Mod).Distinct().Count()} mod(s), and {(found.Count == 1 ? "this set goes" : "these sets go")} back to the game's own animations" +
            (found.Any(f => f.Replaced) ? " — including game animations an import replaced" : "") +
            ".\r\n\r\nEach removed file is first copied to its mod's .backups folder, so it can be put back from there.";
    }

    public sealed record Cleared(ImportedSet Set, string? Backup);

    /// Removes the mods' copies of these sets (each backed up first). Sets that couldn't be removed are returned
    /// in <paramref name="failed"/> with the reason.
    /// An imported model's set is made again from the game's, fitted to the model, instead of removed.
    public static List<Cleared> Clear(Studio studio, IEnumerable<ImportedSet> sets, out List<(ImportedSet Set, string Why)> failed)
    {
        var done = new List<Cleared>();
        failed = [];
        foreach (var s in sets)
        {
            try
            {
                // through ModWrites: backed up first (left in place when that fails), and announced
                var root = Path.GetFullPath(s.ModRoot);
                if (s.Fitted && ShownModel.FittedSet(studio, s.RomfsPath, root) is { } fit)
                {
                    var mod = new ModTarget(s.Mod, root);
                    var w = ModWrites.Write(studio, mod, s.RomfsPath, ShownModel.GameSetFitted(studio, s.RomfsPath, fit.Game, fit.Fitted, root));
                    foreach (var clip in ClipSwap.Recorded(root).GetValueOrDefault(s.RomfsPath)?.Keys.ToList() ?? []) ClipSwap.Forget(root, s.RomfsPath, clip);
                    done.Add(new Cleared(s, w.Backup));
                    continue;
                }
                if (ModWrites.Remove(new ModTarget(s.Mod, root), s.RomfsPath) is { } removed) done.Add(new Cleared(s, removed.Backup));
            }
            catch (Exception e) { failed.Add((s, e.Message)); }
        }
        return done;
    }
}
