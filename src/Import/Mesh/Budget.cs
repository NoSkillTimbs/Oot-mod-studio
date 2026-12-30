using OotModStudio.Preview;
using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Import.Mesh;

/// Limits measured on every character model of the game (OoT Switch 2, v1.1.1 dump: base + update layered, 326 files
/// whose names start with Player_/Npc_/Enemy_/Horse_/Armor_/Dm_/Animal_, 2,537 shapes; plus all 5,627 model files for
/// the index-format question). Regenerate with VanillaScan.Scan over the dump (harness "scan" command).
public static class VanillaLimits
{
    /// Largest LOD0 of any vanilla character: Enemy_DungeonBoss_Ganon (194,805), then Volvagia (185,897) and
    /// Barinade (169,356). Those are boss arenas with nothing else loaded; the player is 107,886 (adult) / 72,778 (child).
    public const int LargestCharacterTriangles = 194_805;
    public const int PlayerAdultTriangles = 107_886;
    /// Largest LOD0 of one vanilla character shape (Gohma's Armor_A_low).
    public const int LargestShapeTriangles = 76_374;
    /// Every character shape uses 16-bit indices. Indices are relative to the LOD's FirstVertex, so the limit is per LOD
    /// range, not per buffer (vanilla u16 buffers hold up to 382,998 vertices across their LODs). Largest character LOD
    /// range: 54,017 vertices. 32-bit index buffers do exist (30 environment shapes, up to 489,193 vertices), so the
    /// engine accepts them, but no character uses one.
    public const int MaxVerticesPerLodU16 = 65_535;
    /// Shape.VertexSkinCount runs 0..8 (80 character shapes use 8: _i0/_w0 + _i1/_w1, four each).
    public const int MaxInfluences = 8;
    /// Distinct bones the vertices of one shape reference: median 13, p95 76, p99 105, max 166 (Kotake's sideburn cloth).
    /// No per-shape palette exists: _i0/_i1 index the skeleton's smooth-matrix list directly. 8-bit index attributes
    /// (8_8_8_8_UInt, most shapes) therefore need matrix indices below 256; shapes that reach higher bones use
    /// 16_16_16_16_UInt (Ganon's skeleton has 757 bones).
    public const int MaxBonesReferencedPerShape = 166;
    /// LOD counts per character shape: 1..10 (10 is the most common, 1,164 of 2,537). Player models use 3 on every shape.
    public const int MaxLodCount = 10;
    /// Median triangle fraction of LODk vs LOD0 over character shapes with at least 500 triangles.
    public static readonly float[] LodCurve = [1f, 0.842f, 0.683f, 0.572f, 0.495f, 0.420f, 0.322f, 0.226f, 0.137f, 0.045f];
    /// The most one step of the reduction may cost at each level, as a share of the figure's diagonal (LodCeilingShares: the
    /// share of level 0's triangles the game has there). Set so that the surface ends up as near level 0's as in the game's own
    /// townspeople, whose surface strays (95 of 100 corners) by 0.1 0.4 0.65 0.95 1.4 1.8 2.6 4.5 9 thousandths at levels 1-9.
    /// The numbers aren't those: a cost holds skin weights and part sizes too, and near levels are held tighter, since a cloak
    /// and its lining lie closer together than the game's layers.
    public static readonly float[] LodCeiling = [0f, 0.002f, 0.0025f, 0.003f, 0.0035f, 0.0045f, 0.008f, 0.014f, 0.020f, 0.030f];
    public static readonly float[] LodCeilingShares = [1f, 0.89f, 0.79f, 0.68f, 0.58f, 0.48f, 0.38f, 0.28f, 0.18f, 0.08f];
    /// Largest vanilla character RESTBL entry (Barinade, 58,686,176 bytes for a 57,197,296-byte .bfres). Ganon: 47,042,472.
    public const long LargestCharacterRestbl = 58_686_176;
    /// RESTBL required size vs the decompressed .bfres (RstbSharp OotSizeCalculator, fitted on all 717 model files over 2 MB):
    /// required ~1.012 x plain + 232 KB (range +0.7% .. +47%; small files are dominated by the constant). zstd .zs ~0.31 x plain.
    public const double RestblSlope = 1.0121, RestblOffset = 232_563;
    /// Vertex layout of skinned vanilla shapes: _p0 32_32_32_Single, _n0/_t0 10_10_10_2_SNorm, _u0 16_16_UNorm,
    /// _i0 8_8_8_8_UInt, _w0 8_8_8_8_UNorm (+ _i1/_w1 above 4 influences): 32 bytes, 40 with 8 influences.
    public const int BytesPerVertex = 32, BytesPerVertex8 = 40;

    public static long EstimateRestbl(long plainBytes) => (long)(plainBytes * RestblSlope + RestblOffset);
}

public enum BudgetSeverity { Info, Warning, Problem }

public sealed record BudgetIssue(BudgetSeverity Severity, string Message)
{
    public override string ToString() => $"[{Severity}] {Message}";
}

/// A figure's triangles by what they are for: small face details (<paramref name="HeadDetails"/> of them on the head), the
/// head without its hair, hair, and the rest.
public sealed record FigureParts(int Details, int HeadDetails, int Head, int Hair, int Rest)
{
    public int Total => Details + Head + Hair + Rest;
    /// The least share of its triangles the rest keeps in a game-like model (0: only what the replaced character's count gives).
    public float LeastRest { get; init; }
}

public static class Budget
{
    /// The triangles a head keeps, eyes and lashes counted in. The game's own face has about 4,500 with eyes, lashes and teeth
    /// on top; a face reduced like the clothes breaks up into patches, and it is what one looks at.
    public const int HeadTriangles = 12_000;
    /// The share of its triangles hair keeps where the total has room: strands thinned further come apart.
    public const float HairShare = 0.6f;

    /// The least share the clothes and body keep on a figure whose file keeps its holes apart: made of 100,000 triangles and more
    /// beside the hair, legs and armour fell to shards at the tenth an even share left them.
    public const float DenseRest = 0.3f;
    /// And the least count with it: at 10,000 of 30,000 layers of armour cut through each other; from 18,000 on they stay whole.
    public const int DenseRestTriangles = 18_000;

    static double HeadDue(FigureParts p) => Math.Min(p.Head, HeadTriangles - Math.Min(p.HeadDetails, HeadTriangles / 2));

    /// The rest's due at an even share: also the quarter of the head's triangles that went to it while both were reduced together
    /// (ReduceOptions.BalancedFloor), or clothes would come out coarser for the head's sake.
    static double RestDue(FigureParts p, double even) => Math.Min(p.Rest, Math.Max(p.LeastRest > 0 ? Math.Max(p.Rest * p.LeastRest, DenseRestTriangles) : 0, (p.Rest + 0.25 * p.Head) * even));

    /// The share of its triangles a part has when a figure of <paramref name="p"/> is reduced evenly to <paramref name="total"/>.
    static double Even(FigureParts p, int total) => Math.Clamp((total - p.Details) / (double)Math.Max(1, p.Total - p.Details), 0, 1);

    /// The game-like total: the clothes and body get what the replaced character's count gives them, and what the head and the
    /// hair keep beyond that comes on top, up to twice the count (the "High" preset), three times with a least share for the rest.
    public static int GameLike(ModelBudget b, FigureParts p)
    {
        int even = Math.Min(p.Total, b.RecommendedTriangles);
        if (even >= p.Total) return p.Total;
        double r = Even(p, even), total = p.Details + Math.Max(p.Head * r, HeadDue(p)) + p.Hair * Math.Max(r, HairShare) + RestDue(p, r);
        return Math.Min(p.Total, Math.Clamp((int)Math.Ceiling(total), even, Math.Max(even, Math.Min(b.HardMaxTriangles, b.RecommendedTriangles * (p.LeastRest > 0 ? 3 : 2)))));
    }

    /// How a total is given out (the details keep all theirs): the head first, up to half of a small total; then the rest keeps
    /// what it has in a game-like model, and hair gets its share as far as there is room. What a larger total has beyond the
    /// game-like one goes to all three alike, by what each still lacks.
    public static (int Head, int Hair, int Others) Share(ModelBudget b, FigureParts p, int total)
    {
        if (total >= p.Total) return (p.Head, p.Hair, p.Rest);
        int game = GameLike(b, p);
        if (total > game)
        {
            var s = Share(b, p, game); double more = (total - game) / (double)(p.Total - game);
            int h = s.Head + (int)((p.Head - s.Head) * more), w = s.Hair + (int)((p.Hair - s.Hair) * more);
            return (h, w, Math.Clamp(total - p.Details - h - w, 0, p.Rest));
        }
        double free = Math.Max(1, total - p.Details), like = Even(p, Math.Min(total, b.RecommendedTriangles)), rest = RestDue(p, like);
        double head = Math.Max(p.Head * like, Math.Min(HeadDue(p), Math.Max(free / 2, free - p.Hair * like - rest)));
        double left = Math.Max(0, free - head);
        double hair = Math.Max(Math.Min(p.Hair * like, left * p.Hair / Math.Max(1, p.Hair + p.Rest)), Math.Min(p.Hair * HairShare, left - rest));
        return ((int)head, (int)hair, Math.Max(0, (int)(free - (int)head - (int)hair)));
    }

    public static ModelBudget For(ModelStats target)
    {
        int vanilla = target.Lod0Triangles;
        int lods = target.MaxLodCount;
        return Make(target.Model, vanilla, lods);
    }

    static ModelBudget Make(string name, int vanilla, int lods)
    {
        // Recommended = about the replaced character's LOD0, rounded up to 1,000, but never below 10,000 so a detailed model
        // replacing a tiny one (a 3,000-triangle horse prop) isn't crushed.
        int rec = Math.Max(10_000, RoundUp(vanilla, 1000));
        // Hard warning: the largest vanilla character (Ganon, 194,805, only ever loaded alone in his arena), rounded to 200k.
        // A character that is already near that keeps 25% headroom.
        int hard = Math.Max(200_000, RoundUp((int)(vanilla * 1.25), 10_000));
        return new ModelBudget(name, vanilla, rec, hard, VanillaLimits.MaxVerticesPerLodU16, VanillaLimits.MaxInfluences,
            MaxBonesPerShape: 0, VanillaLodCount: Math.Max(1, lods));
    }

    /// The target's own LOD spacing (median LODk/LOD0 over its shapes with at least 500 triangles); falls back to the
    /// game-wide curve. Feed it to MeshReducer.BuildLods so the new model switches detail at the distances the game expects.
    public static float[] LodRatios(ModelStats target)
    {
        int n = Math.Max(1, target.MaxLodCount);
        var r = new float[n];
        r[0] = 1;
        for (int k = 1; k < n; k++)
        {
            var xs = target.Shapes.Where(s => s.LodCount > k && s.Lod0Triangles >= 500).Select(s => (float)s.Lods[k].Triangles / s.Lod0Triangles).OrderBy(x => x).ToList();
            r[k] = xs.Count > 0 ? xs[xs.Count / 2] : VanillaLimits.LodCurve[Math.Min(k, VanillaLimits.LodCurve.Length - 1)];
            r[k] = Math.Min(r[k], r[k - 1]);
        }
        return r;
    }

    /// <see cref="LodRatios(ModelStats)"/> for a new model of <paramref name="lod0Triangles"/>: a distant level is only
    /// reduced as far as the target's own model is at that level, so a model already lighter than the target's distant
    /// levels keeps all its triangles there. A low-poly model (an N64 play-as model: 1,264 triangles against Link's
    /// 107,886) reduced by the target's spacing lost a third to half of each part at LOD1 - the face collapsed (eyes
    /// slanted and low, mouth smeared) and the hands turned to blocks wherever the game draws the player from a few
    /// metres, while the close-up pause menu (LOD0) looked right.
    public static float[] LodRatios(ModelStats target, int lod0Triangles)
    {
        var r = LodRatios(target);
        if (lod0Triangles <= 0) return r;
        for (int k = 1; k < r.Length; k++)
        {
            long own = target.Shapes.Sum(s => (long)(s.LodCount == 0 ? s.Lod0Triangles : s.Lods[Math.Min(k, s.LodCount - 1)].Triangles));
            r[k] = Math.Clamp(Math.Max(r[k], own / (float)lod0Triangles), 0, 1);
            r[k] = Math.Min(r[k], r[k - 1]);
        }
        return r;
    }

    /// How far a distant level may move the surface (VanillaLimits.LodCeiling): the level's own ceiling, or the one of the
    /// share of triangles it asks for when that is further. A player model has 3 levels, and its level 2 is as light as a
    /// townsperson's level 6 or 7.
    public static float SurfaceCeiling(int level, float share)
    {
        float[] c = VanillaLimits.LodCeiling, s = VanillaLimits.LodCeilingShares;
        int k = 1;
        while (k < s.Length - 1 && s[k] > share) k++;
        float byShare = c[k - 1] + (c[k] - c[k - 1]) * Math.Clamp((s[k - 1] - share) / (s[k - 1] - s[k]), 0, 1);
        return Math.Max(c[Math.Clamp(level, 0, c.Length - 1)], byShare);
    }

    /// Slider presets. Each is capped by the source (nothing is ever subdivided).
    /// With <paramref name="figure"/> the first one has the head's and hair's own detail in it (<see cref="GameLike"/>).
    public static IReadOnlyList<(string Name, int Triangles, string Note)> Tiers(ModelBudget b, int sourceTriangles, FigureParts? figure = null)
    {
        int src = Math.Max(1, sourceTriangles);
        int even = Math.Min(src, b.RecommendedTriangles), game = figure == null ? even : Math.Clamp(GameLike(b, figure), even, src);
        int high = Math.Max(game, Math.Min(src, Math.Min(b.HardMaxTriangles, b.RecommendedTriangles * 2)));
        int ultra = Math.Min(src, b.HardMaxTriangles);
        string Pct(int t) => src > t ? $"{100.0 * t / src:F0}% of the source" : "the full source";
        return
        [
            ("Game-like", game, $"About the vanilla {b.TargetModel} ({b.VanillaTriangles:N0} triangles){(game > even ? $", with {game - even:N0} more for the head and hair" : "")}; {Pct(game)}. Safest for performance and memory."),
            ("High", high, $"{(high > b.RecommendedTriangles * 2 ? 3 : 2)}x vanilla; {Pct(high)}. Fine for one character on screen."),
            ("Ultra", ultra, $"Up to {b.HardMaxTriangles:N0}, the size of the game's largest character (Ganon, {VanillaLimits.LargestCharacterTriangles:N0}); {Pct(ultra)}. " +
                             "Expect slowdowns where many characters are loaded."),
            ("Original", src, src > b.HardMaxTriangles
                ? $"No reduction: {src:N0} triangles is {src / (double)b.HardMaxTriangles:F1}x the largest vanilla character. Likely to stutter or run out of memory."
                : "No reduction: the source already fits the budget."),
        ];
    }

    /// Checks a planned model (all its meshes, with LODs) against the budget. <paramref name="requiredRestbl"/>: the exact
    /// value from GameData.RequiredSize once the .bfres is built; otherwise it is estimated from the geometry.
    public static List<BudgetIssue> Check(ModelBudget b, IReadOnlyList<LodMesh> meshes, ModelStats? vanilla = null, long? requiredRestbl = null)
    {
        var issues = new List<BudgetIssue>();
        int tris = meshes.Sum(m => m.Lods.Count > 0 ? m.Lods[0].Length / 3 : m.Mesh.TriangleCount);
        if (tris > b.HardMaxTriangles)
            issues.Add(new(BudgetSeverity.Warning, $"{tris:N0} triangles at full detail: more than the hard limit of {b.HardMaxTriangles:N0} (the largest vanilla character, Ganon, has {VanillaLimits.LargestCharacterTriangles:N0}). Expect slowdowns or crashes; reduce it."));
        else if (tris > b.RecommendedTriangles * 2)
            issues.Add(new(BudgetSeverity.Info, $"{tris:N0} triangles: {tris / (double)Math.Max(1, b.VanillaTriangles):F1}x the vanilla {b.TargetModel} ({b.VanillaTriangles:N0}). Fine alone on screen, heavier in crowded scenes."));

        long geom = 0;
        foreach (var lm in meshes)
        {
            var m = lm.Mesh;
            string name = m.Name;
            int infl = MaxInfluencesUsed(m);
            geom += (long)m.VertexCount * (infl > 4 ? VanillaLimits.BytesPerVertex8 : VanillaLimits.BytesPerVertex) + lm.Lods.Sum(l => (long)l.Length) * 2;
            var ranges = lm.Ranges.Count > 0 ? lm.Ranges.ToList() : [(0, m.VertexCount)];
            int worst = ranges.Max(r => r.Count);
            if (worst > b.MaxVerticesPerShape)
                issues.Add(new(BudgetSeverity.Problem, $"{name}: {worst:N0} vertices in one LOD; 16-bit indices allow {b.MaxVerticesPerShape:N0} (every vanilla character shape is 16-bit). Split it (MeshReducer.Split) or reduce it."));
            if (lm.Lods.Count > 0 && lm.Lods[0].Length / 3 > VanillaLimits.LargestShapeTriangles)
                issues.Add(new(BudgetSeverity.Info, $"{name}: {lm.Lods[0].Length / 3:N0} triangles in one shape (largest vanilla character shape: {VanillaLimits.LargestShapeTriangles:N0})."));
            if (infl > b.MaxInfluences)
                issues.Add(new(BudgetSeverity.Warning, $"{name}: up to {infl} bone weights per vertex; the game takes {b.MaxInfluences}. The smallest are dropped and the rest renormalised."));
            if (m.Weights.Length == m.VertexCount * MeshData.MaxInfluences && m.VertexCount > 0)
            {
                int bad = 0, unweighted = 0;
                for (int v = 0; v < m.VertexCount; v++)
                {
                    float s = 0;
                    for (int k = 0; k < MeshData.MaxInfluences; k++) s += m.Weights[v * MeshData.MaxInfluences + k];
                    if (s <= 0) unweighted++; else if (Math.Abs(s - 1) > 0.01f) bad++;
                }
                if (unweighted > 0) issues.Add(new(BudgetSeverity.Problem, $"{name}: {unweighted:N0} vertices have no bone weights and would not follow the skeleton."));
                if (bad > 0) issues.Add(new(BudgetSeverity.Info, $"{name}: {bad:N0} vertices' weights don't sum to 1; they will be normalised."));
                var bones = new HashSet<int>();
                for (int i = 0; i < m.BoneIndices.Length; i++)
                    if (m.Weights[i] > 0) bones.Add(m.BoneIndices[i]);
                if (b.MaxBonesPerShape > 0 && bones.Count > b.MaxBonesPerShape)
                    issues.Add(new(BudgetSeverity.Problem, $"{name}: {bones.Count} bones in one shape; the limit is {b.MaxBonesPerShape}."));
                else if (bones.Count > VanillaLimits.MaxBonesReferencedPerShape)
                    issues.Add(new(BudgetSeverity.Info, $"{name}: {bones.Count} bones in one shape (vanilla max {VanillaLimits.MaxBonesReferencedPerShape}). Allowed, but more than the game ever does."));
            }
            if (b.VanillaLodCount > 1 && lm.Lods.Count < b.VanillaLodCount)
                issues.Add(new(BudgetSeverity.Info, $"{name}: {lm.Lods.Count} LOD(s); the vanilla model uses {b.VanillaLodCount}. Missing LODs keep full detail at a distance."));
        }

        long? restbl = requiredRestbl;
        string how = "required";
        if (restbl == null && vanilla != null && vanilla.PlainSize > 0)
        {
            long vanGeom = vanilla.Shapes.Sum(s => (long)s.Vertices * (s.SkinCount > 4 ? VanillaLimits.BytesPerVertex8 : VanillaLimits.BytesPerVertex) + s.Lods.Sum(l => (long)l.Triangles * 6));
            restbl = VanillaLimits.EstimateRestbl(Math.Max(0, vanilla.PlainSize - vanGeom) + geom);
            how = "estimated";
        }
        if (restbl != null)
        {
            if (restbl > VanillaLimits.LargestCharacterRestbl)
                issues.Add(new(BudgetSeverity.Warning, $"RESTBL entry {how} at {restbl / 1048576.0:F1} MB: larger than any vanilla character ({VanillaLimits.LargestCharacterRestbl / 1048576.0:F1} MB, Barinade). The game may fail to load it."));
            else if (vanilla?.RequiredRestbl > 0 && restbl > vanilla.RequiredRestbl * 2)
                issues.Add(new(BudgetSeverity.Info, $"RESTBL entry {how} at {restbl / 1048576.0:F1} MB, {restbl / (double)vanilla.RequiredRestbl:F1}x vanilla; the mod's RESTBL will grow it."));
        }
        return issues;
    }

    public static List<BudgetIssue> Check(ModelBudget b, IReadOnlyList<MeshData> meshes, ModelStats? vanilla = null, long? requiredRestbl = null) =>
        Check(b, meshes.Select(m => { var l = new LodMesh { Mesh = m }; l.Lods.Add(m.Indices); return l; }).ToList(), vanilla, requiredRestbl);

    static int MaxInfluencesUsed(MeshData m)
    {
        const int K = MeshData.MaxInfluences;
        if (m.Weights.Length != m.VertexCount * K) return m.BoneIndices.Length > 0 ? 1 : 0;
        int mx = 0;
        for (int v = 0; v < m.VertexCount; v++)
        {
            int c = 0;
            for (int k = 0; k < K; k++) if (m.Weights[v * K + k] > 0) c++;
            mx = Math.Max(mx, c);
        }
        return mx;
    }

    static int RoundUp(int x, int step) => (x + step - 1) / step * step;

    /// Human-readable summary of a budget (CLI "budget", GUI tooltip).
    public static IEnumerable<string> Describe(ModelBudget b, ModelStats? s = null)
    {
        yield return $"{b.TargetModel}: vanilla LOD0 {b.VanillaTriangles:N0} triangles, {b.VanillaLodCount} LOD(s)";
        yield return $"  recommended {b.RecommendedTriangles:N0}, hard warning above {b.HardMaxTriangles:N0} (largest vanilla character: Ganon {VanillaLimits.LargestCharacterTriangles:N0}; player {VanillaLimits.PlayerAdultTriangles:N0})";
        yield return $"  per shape: <= {b.MaxVerticesPerShape:N0} vertices per LOD (16-bit indices), <= {b.MaxInfluences} weights per vertex, bones per shape: no palette limit (vanilla max {VanillaLimits.MaxBonesReferencedPerShape})";
        if (s == null) yield break;
        yield return $"  file: {s.StoredSize:N0} bytes stored, {s.PlainSize:N0} plain, RESTBL needs {s.RequiredRestbl:N0} ({(s.PlainSize > 0 ? s.RequiredRestbl / (double)s.PlainSize : 0):F3}x plain)";
        yield return $"  {s.Shapes.Count} shapes, {s.Bones} bones, {s.Vertices:N0} vertices in all LODs";
        yield return "  LOD ratios: " + string.Join(" ", LodRatios(s).Select(x => x.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)));
        foreach (var sh in s.Shapes.OrderByDescending(x => x.Lod0Triangles))
            yield return $"    {sh.Name,-48} {sh.Lod0Triangles,7:N0} tris  {sh.Vertices,7:N0} verts  skin {sh.SkinCount}  bones {sh.BonesReferenced,3}  LODs {string.Join("/", sh.Lods.Select(l => l.Triangles))}  {string.Join("/", sh.Lods.Select(l => l.IndexFormat).Distinct())}";
    }
}

