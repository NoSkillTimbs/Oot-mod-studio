using System.Text.Json;
using OotModStudio.Mods;
using OotModStudio.Restbl;

namespace OotModStudio.Import.Swap;

public static partial class ModelColours
{
    /// "Restore the game's model": <paramref name="plan"/> with the colours of the character's models taken out too —
    /// their records in <see cref="FileName"/> and their texture copies; other characters' colours stay. A mod that
    /// changes the model by colours alone (no swap) is restored the same way. The restore and its Undo carry the added
    /// steps like any other.
    public static SwapRestore.RestorePlan Restoring(Studio? studio, SwapRestore.ModelChange change, SwapRestore.Target target, SwapRestore.RestorePlan plan)
    {
        var mod = change.Mod;
        var all = Load(mod.Root);
        var same = StringComparer.OrdinalIgnoreCase;
        var swapped = change.Entry is { } entry ? entry.Files.Keys.Concat(entry.Needs).ToHashSet(same) : new HashSet<string>(same);
        // a model another swap or import still uses keeps its colours
        var used = plan.Left.Where(s => s.Why?.StartsWith("still used by", StringComparison.Ordinal) == true).Select(s => s.Path).ToHashSet(same);
        var mine = all.Keys.Where(k => (target.Models.Contains(k, same) || swapped.Contains(k)) && !used.Contains(k)).ToList();
        if (mine.Count == 0) return plan;
        static IEnumerable<string> Models(string key, Record r) => r.Textures.Keys.Concat(r.Params.Keys).Select(k => k.Split('|')[0]).Append(key).Distinct();
        if (change.Kind == SwapRestore.ChangeKind.Unrecorded)
        {
            // only what the colours wrote: anything else was made by hand, and stays refused
            var coloured = mine.SelectMany(k => Models(k, all[k])).ToHashSet(same);
            if (!change.Files.All(coloured.Contains) || mine.Any(k => Trace(studio!, mod.Root, k, out _) == null)) return plan;
            plan = new SwapRestore.RestorePlan { Change = change with { Kind = SwapRestore.ChangeKind.Swap } };
        }
        var restored = plan.Changing.Select(s => s.Path).ToHashSet(same);
        void Step(string path, SwapRestore.StepKind kind, byte[]? bytes = null)
        {
            plan.Files.RemoveAll(s => same.Equals(s.Path, path));
            plan.Files.Add(new SwapRestore.Step(path, kind) { Bytes = bytes });
        }
        foreach (var key in mine)
        {
            var record = all[key];
            // the game's textures and numbers go back into a model the restore itself leaves in the mod
            bool native = studio != null && Trace(studio, mod.Root, key, out _) != null;
            foreach (var file in Models(key, record))
            {
                if (restored.Contains(file) || !File.Exists(mod.FileFor(file))) continue;
                if (record.Added && file == key) Step(file, SwapRestore.StepKind.TakeOut);
                else if (native)
                {
                    var plain = ModdedRomfs.Read(studio!, file, mod.Root)!.Plain;
                    var sheet = Read(plain, file, record, t => ModdedRomfs.Read(studio!, ResourcePaths.Texture(t), mod.Root)?.Plain);
                    var bytes = Apply(sheet, new Work([], [], []), new Record(), file);
                    if (!bytes.AsSpan().SequenceEqual(plain)) Step(file, SwapRestore.StepKind.PutBack, GameData.IsZstd(bytes) ? bytes : studio!.Game.Compress(bytes, file));
                }
            }
            foreach (var path in record.Copies.Select(ResourcePaths.Texture))
                if (!restored.Contains(path) && File.Exists(mod.FileFor(path))) Step(path, SwapRestore.StepKind.TakeOut);
            all.Remove(key);
        }
        plan.Sides.Add(new SwapRestore.Step(FileName, all.Count == 0 ? SwapRestore.StepKind.TakeOut : SwapRestore.StepKind.PutBack)
        { Bytes = all.Count == 0 ? null : JsonSerializer.SerializeToUtf8Bytes(all, Json) });
        return plan;
    }
}
