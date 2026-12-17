using OotModStudio.Mods;
using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Import.Write;

/// Checks a character or item model (a custom skin, an import, a file saved by another tool) for what is known to
/// break it in game, against the game's own model of the same path. Every check comes from a problem seen in game:
///  * **Weight counts**: a material drawn with a bone-weight count its game model never uses for it (Malon's Mt_Skin
///    is only ever 5; an imported 4-weight body under a copy of it glowed white). Rebuilding the model in the game's
///    layout (<see cref="BfresRelayout"/> + <see cref="BfresBuilder"/>) gives each part a count the game uses.
///  * **Detail levels**: a part that keeps a quarter or less of its triangles in its first distant LOD collapses at
///    a distance (Malon's hair folded into a few sheets and vanished a few metres away); one that hardly reduces
///    stays heavy far away.
///  * **Materials the game doesn't ship**: copies the importer makes (Mt_Skin_Imp0) are listed, so a look that only
///    breaks on them can be traced.
public static class ModelHealth
{
    public sealed record Finding(SwapSeverity Severity, string Text, bool FixedByRebuild = false);

    /// The findings for <paramref name="modelPlain"/> (decompressed), compared with the game's own
    /// <paramref name="gamePlain"/> when given. Never throws: an unreadable file is a finding.
    public static List<Finding> Check(byte[] modelPlain, byte[]? gamePlain = null)
    {
        var res = new List<Finding>();
        ResFile f;
        try { f = Preview.ResLoader.Load(modelPlain); } catch (Exception e) { res.Add(new(SwapSeverity.Problem, "The model can't be read: " + e.Message)); return res; }
        if (f.Models.Count == 0) return res;
        var m = f.Models[0];
        Model? g = null;
        try { if (gamePlain != null) g = Preview.ResLoader.Load(gamePlain).Models.FirstOrDefault(); } catch { }

        // ---- a material drawn with a skin weight count the game's model never uses for it. The game ships shader
        // variants only for its own combinations; an imported 4-weight body under a copy of Malon's Mt_Skin (only ever
        // 5 in her model) glowed bright white. Copies the importer made (Mt_Skin_Imp0) count as their game material.
        // (Shapes that don't store every input their material reads are normal: the game's own Ganondorf, Nabooru,
        // Gorons and Dark Link have them.)
        if (g != null)
        {
            var gameCounts = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            foreach (var s in g.Shapes)
                if (s.MaterialIndex < g.Materials.Count)
                    (gameCounts.TryGetValue(g.Materials[s.MaterialIndex].Name, out var set) ? set : gameCounts[g.Materials[s.MaterialIndex].Name] = []).Add(s.VertexSkinCount);
            var odd = new List<string>(); var wrong = new List<string>();
            foreach (var sh in m.Shapes)
            {
                if (sh.VertexSkinCount < 2 || sh.MaterialIndex >= m.Materials.Count) continue;
                string mat = m.Materials[sh.MaterialIndex].Name;
                string baseMat = System.Text.RegularExpressions.Regex.Match(mat, @"^(.+)_Imp\d+$") is { Success: true } x ? x.Groups[1].Value : mat;
                if (gameCounts.TryGetValue(baseMat, out var counts) && !counts.Contains(sh.VertexSkinCount))
                {
                    // one the game draws on single bones only has no count a rewrite could give it: it needs another material
                    if (counts.All(c => c < 2)) wrong.Add($"{sh.Name} ({baseMat})");
                    else odd.Add($"{sh.Name} ({sh.VertexSkinCount} weights; the game draws {baseMat} with {string.Join("/", counts.OrderBy(c => c))})");
                }
            }
            if (wrong.Count > 0)
                res.Add(new(SwapSeverity.Problem, $"{wrong.Count} part(s) that bend use a material the game only draws on a single bone: {string.Join("; ", wrong.Take(4))}{(wrong.Count > 4 ? "; …" : "")}. " +
                                                  "The game shows them as a flat glowing orange. Import the model again (or use Rebuild in the Mods tab): it gets a material that works."));
            if (odd.Count > 0)
                res.Add(new(SwapSeverity.Problem, $"{odd.Count} part(s) use a material with a bone-weight count the game's own model never draws it with: {string.Join("; ", odd.Take(4))}{(odd.Count > 4 ? "; …" : "")}. " +
                                                  "The game can draw such parts wrong (an imported body glowed bright white). Rebuilding the model in the game's layout gives them a count the game uses.", FixedByRebuild: true));
        }

        // ---- detail levels
        // the share a game part of the same name (else the same material) keeps at its first distance step: the game
        // itself reduces some parts hard (eyes keep about 8%), so only a part reduced much harder than that is flagged
        double? GameKeeps(string shape, string material)
        {
            if (g == null) return null;
            static double Keep(Shape s) => s.Meshes.Count < 2 || s.Meshes[0].IndexCount == 0 ? 1 : s.Meshes[1].IndexCount / (double)s.Meshes[0].IndexCount;
            if (g.Shapes.FirstOrDefault(s => s.Name == shape) is { } same) return Keep(same);
            var byMat = g.Shapes.Where(s => s.MaterialIndex < g.Materials.Count && g.Materials[s.MaterialIndex].Name == material).ToList();
            return byMat.Count > 0 ? byMat.Max(Keep) : null;
        }
        var collapsing = new List<string>(); var stuck = new List<string>();
        foreach (var sh in m.Shapes)
        {
            if (sh.Meshes.Count < 2) continue;
            long l0 = sh.Meshes[0].IndexCount / 3, l1 = sh.Meshes[1].IndexCount / 3, last = sh.Meshes[^1].IndexCount / 3;
            string matName = sh.MaterialIndex < m.Materials.Count ? m.Materials[sh.MaterialIndex].Name : "";
            string baseMat = System.Text.RegularExpressions.Regex.Match(matName, @"^(.+)_Imp\d+$") is { Success: true } bm ? bm.Groups[1].Value : matName;
            double keeps = l0 == 0 ? 1 : l1 / (double)l0;
            if (l0 >= 1500 && keeps <= 0.25 && (GameKeeps(sh.Name, baseMat) is not { } gk || keeps < gk / 2)) collapsing.Add($"{sh.Name} ({l0:N0} -> {l1:N0})");
            if (l0 >= 20000 && last * 100 >= l0 * 85) stuck.Add($"{sh.Name} ({l0:N0} -> {last:N0})");
        }
        if (collapsing.Count > 0)
            res.Add(new(SwapSeverity.Warning, $"{collapsing.Count} part(s) lose three quarters or more of their triangles at the first distance step, so they can collapse or vanish a few metres away: {string.Join(", ", collapsing.Take(4))}. Rebuild with the current import (hair and face details keep their own detail levels)."));
        if (stuck.Count > 0)
            res.Add(new(SwapSeverity.Info, $"{stuck.Count} large part(s) barely get lighter at a distance: {string.Join(", ", stuck.Take(4))}. Fine on an emulator; a lower triangle setting makes distant views cheaper."));

        // ---- materials and size against the game's model
        if (g != null)
        {
            var known = g.Materials.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
            var unknown = m.Materials.Select(x => x.Name).Where(n => !known.Contains(n)).ToList();
            if (unknown.Count > 0)
                res.Add(new(SwapSeverity.Info, $"{unknown.Count} material(s) the game's model doesn't have: {string.Join(", ", unknown.Take(6))}. Copies of game materials normally draw like the original."));
            long gl0 = g.Shapes.Sum(s => s.Meshes.Count > 0 ? (long)s.Meshes[0].IndexCount / 3 : 0), ml0 = m.Shapes.Sum(s => s.Meshes.Count > 0 ? (long)s.Meshes[0].IndexCount / 3 : 0);
            if (gl0 > 0 && ml0 > gl0 * 3)
                res.Add(new(SwapSeverity.Info, $"{ml0:N0} triangles up close, {ml0 / (double)gl0:0.#} times the game's model ({gl0:N0})."));
        }
        return res;
    }

    /// True when a rebuild in the game's layout would fix something <see cref="Check"/> found.
    public static bool NeedsRebuild(byte[] modelPlain, byte[]? gamePlain) => Check(modelPlain, gamePlain).Any(x => x.FixedByRebuild);
}
