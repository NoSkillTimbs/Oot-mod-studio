using OotModStudio.Import;
using OotModStudio.Import.Mesh;
using OotModStudio.Import.Rig;
using OotModStudio.Preview;

namespace OotModStudio.Export.N64;

/// Fits an imported model onto an N64 character's skeleton with the app's own bone mapper and fitter (Link's limbs
/// carry the Switch bone names, see <see cref="N64Character.Proxy"/>), then reduces it to the N64 polygon budget.
public static class N64Fit
{
    public sealed record Result(FittedModel Fitted, PreviewModel Proxy, RigMapping Mapping, int SourceTriangles, int Triangles, List<string> Notes);

    /// <param name="targetTriangles">0 = the default: no reduction for a source that is already an N64 model (a play-as
    /// .zobj, .pak or SoH pack works in the game as it is; reducing it to vanilla Link's count cut 82 such models and
    /// emptied Child_Present's gift box), else the character's recommended count; negative = no reduction.</param>
    public static Result Fit(SourceModel src, N64Character ch, int targetTriangles = 0, IProgress<(double, string)>? progress = null)
    {
        var notes = new List<string>();
        var proxy = ch.Proxy();
        progress?.Report((0.1, "mapping bones"));
        var map = BoneMapper.Map(src, proxy);
        notes.Add($"bones: {map.Matches.Count(m => m.TargetBone >= 0)} of {src.Bones.Count} mapped onto {ch.Name}'s limbs, body coverage {map.BodyCoverage:P0}");
        progress?.Report((0.25, "fitting to the skeleton"));
        // always scale to Link (a game model from the Switch is in metres at its own size, not the N64's)
        var fit = RigFitter.Fit(src, map, proxy, ch.Id.ToString(), new RigFitter.Options { MaxInfluences = 4, BlendRigidSeams = false });
        notes.AddRange(fit.Notes);
        int srcTris = fit.Meshes.Sum(m => m.TriangleCount);
        int target = targetTriangles != 0 ? targetTriangles : src.FromN64 ? -1 : ch.RecommendedTriangles;
        if (targetTriangles == 0 && src.FromN64) notes.Add($"already an N64 model: every triangle kept ({srcTris:N0}; ask for a count to reduce it)");
        if (target > 0 && srcTris > target)
        {
            progress?.Report((0.4, $"reducing {srcTris:N0} -> {target:N0} triangles"));
            // one piece per mesh and limb, reduced by the same fraction: at 1% of the source a global error order
            // otherwise spends everything on the head and flattens thin limbs (hands, forearms) away
            var visible = N64Decimate.RemoveHidden(fit.Meshes, 0.03f, out int hidden,
                m => m.Material < 0 || m.Material >= fit.Materials.Count || fit.Materials[m.Material].FileTransparency is null or Preview.Transparency.Solid);
            if (hidden > 0) notes.Add($"left out {hidden:N0} hidden triangles (covered by another part within 3% of the height: skin under clothes)");
            var pieces = SplitByLimb(visible);
            // each limb gets the share of the budget vanilla Link spends on it, split between the limb's pieces by
            // surface area; each piece is reduced on its own (a shared global budget empties thin limbs - hands,
            // forearms - at this ratio), and pieces the reducer can't bring near their share (hair cards) are clustered
            bool Card(MeshData m) => m.Material >= 0 && m.Material < fit.Materials.Count && fit.Materials[m.Material].FileTransparency is Preview.Transparency.CutOut or Preview.Transparency.SeeThrough;
            var share = Shares(pieces, target, Card);
            var reduced = new MeshData[pieces.Count];
            var clusteredNotes = new System.Collections.Concurrent.ConcurrentBag<string>();
            Parallel.For(0, pieces.Count, i =>
            {
                var p = pieces[i];
                if (p.TriangleCount <= share[i]) { reduced[i] = p; return; }
                var r = MeshReducer.Reduce(p, share[i], new ReduceOptions { Borders = BorderMode.Simplify });
                if (r.TriangleCount > share[i] * 1.5 + 8)
                {
                    var c = N64Decimate.ClusterTo(r, share[i], out float cell);
                    clusteredNotes.Add($"{p.Name} {r.TriangleCount} -> {c.TriangleCount}");
                    r = c;
                }
                reduced[i] = r;
            });
            if (Environment.GetEnvironmentVariable("OOT_N64_DEBUG") == "1")
                for (int i = 0; i < pieces.Count; i++) notes.Add($"  piece {pieces[i].Name}: {pieces[i].TriangleCount} -> {reduced[i].TriangleCount} (share {share[i]})");
            if (!clusteredNotes.IsEmpty) notes.Add("vertex clustering where the reducer stopped early: " + string.Join("; ", clusteredNotes.OrderBy(x => x)));
            fit.Meshes.Clear();
            fit.Meshes.AddRange(reduced.Where(m => m.TriangleCount > 0));
            string stats = $"{srcTris:N0} -> {fit.Meshes.Sum(m => m.TriangleCount):N0} triangles in {pieces.Count} pieces (one per part and limb, shares by surface area)";
            notes.Add($"reduced for the N64: {stats}");
        }
        int tris = fit.Meshes.Sum(m => m.TriangleCount);
        if (tris > ch.MaxTriangles) fit.Warnings.Add($"{tris:N0} triangles is far above vanilla Link (about {ch.RecommendedTriangles:N0}); the game may slow down or run out of display-list memory");
        return new Result(fit, proxy, map, srcTris, tris, notes);
    }

    /// Vanilla Link's triangles per display-list limb, as fractions (head and hair the most, hands more than forearms).
    static readonly Dictionary<int, double> LimbBudget = new()
    {
        [1] = 0.09, [3] = 0.035, [4] = 0.03, [5] = 0.03, [6] = 0.035, [7] = 0.03, [8] = 0.03, [10] = 0.30, [11] = 0.04, [12] = 0.03,
        [13] = 0.035, [14] = 0.025, [15] = 0.035, [16] = 0.035, [17] = 0.025, [18] = 0.035, [19] = 0.01, [20] = 0.12,
    };

    /// Triangle share per piece: its limb's fraction (re-normalised over the limbs that have geometry), split between the
    /// limb's pieces by the geometric mean of their area and triangle-count fractions.
    static int[] Shares(List<MeshData> pieces, int target, Func<MeshData, bool> card)
    {
        var limb = pieces.Select(p => p.Name.LastIndexOf('@') is int at and >= 0 && int.TryParse(p.Name[(at + 1)..], out int l) ? l : DominantLimb(p)).ToArray();
        var area = pieces.Select(N64Decimate.Area).ToArray();
        var limbs = limb.Distinct().ToList();
        double frac = limbs.Sum(l => LimbBudget.GetValueOrDefault(l, 0.02));
        var share = new int[pieces.Count];
        foreach (var l in limbs)
        {
            double budget = target * LimbBudget.GetValueOrDefault(l, 0.02) / frac;
            var idx = Enumerable.Range(0, pieces.Count).Where(i => limb[i] == l).ToList();
            // within a limb: by the source's own triangle counts (where the artist spent detail: a face over hair cards),
            // balanced with surface area so large plain parts aren't starved; cut-out cards (hair, lace) count a third,
            // so a face isn't traded for hair strands
            double la = Math.Max(1e-12, idx.Sum(i => area[i])), lt = Math.Max(1, idx.Sum(i => (double)pieces[i].TriangleCount));
            var w = idx.ToDictionary(i => i, i => Math.Sqrt(area[i] / la * (pieces[i].TriangleCount / lt)) * (card(pieces[i]) ? 0.35 : 1));
            double ws = Math.Max(1e-12, w.Values.Sum());
            foreach (int i in idx) share[i] = Math.Max(8, (int)Math.Round(budget * w[i] / ws));
        }
        return share;
    }

    static int DominantLimb(MeshData m)
    {
        const int K = MeshData.MaxInfluences;
        var count = new Dictionary<int, int>();
        for (int v = 0; v < m.VertexCount; v++)
        {
            int best = 0; float bw = -1;
            for (int k = 0; k < K && v * K + k < m.Weights.Length; k++) if (m.Weights[v * K + k] > bw) { bw = m.Weights[v * K + k]; best = m.BoneIndices[v * K + k]; }
            int l = N64Character.DlLimb(Math.Clamp(best, 0, N64Character.LimbCount - 1));
            count[l] = count.GetValueOrDefault(l) + 1;
        }
        return count.Count == 0 ? 1 : count.MaxBy(kv => kv.Value).Key;
    }

    /// Splits meshes into one part per display-list limb (by the limb most of a triangle's vertices follow).
    public static List<MeshData> SplitByLimb(IReadOnlyList<MeshData> meshes)
    {
        const int K = MeshData.MaxInfluences;
        var result = new List<MeshData>();
        foreach (var m in meshes)
        {
            var dom = new int[m.VertexCount];
            for (int v = 0; v < m.VertexCount; v++)
            {
                int best = 0; float bw = -1;
                for (int k = 0; k < K && v * K + k < m.Weights.Length; k++) if (m.Weights[v * K + k] > bw) { bw = m.Weights[v * K + k]; best = m.BoneIndices[v * K + k]; }
                dom[v] = N64Character.DlLimb(Math.Clamp(best, 0, N64Character.LimbCount - 1));
            }
            var byLimb = new Dictionary<int, List<uint>>();
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                int a = dom[m.Indices[t]], b = dom[m.Indices[t + 1]], c = dom[m.Indices[t + 2]];
                int owner = a == b || a == c ? a : b == c ? b : a;
                if (!byLimb.TryGetValue(owner, out var l)) byLimb[owner] = l = [];
                l.Add(m.Indices[t]); l.Add(m.Indices[t + 1]); l.Add(m.Indices[t + 2]);
            }
            if (byLimb.Count <= 1) { result.Add(m); continue; }
            foreach (var (limb, idx) in byLimb)
            {
                var used = idx.Distinct().OrderBy(x => x).ToArray();
                var map = new Dictionary<uint, uint>(used.Length);
                for (int i = 0; i < used.Length; i++) map[used[i]] = (uint)i;
                var verts = used.Select(u => (int)u).ToArray();
                T[] Pick<T>(T[] arr, int stride = 1)
                {
                    var r = new T[verts.Length * stride];
                    if (arr.Length < m.VertexCount * stride) return r;
                    for (int i = 0; i < verts.Length; i++) Array.Copy(arr, verts[i] * stride, r, i * stride, stride);
                    return r;
                }
                var part = new MeshData
                {
                    Name = $"{m.Name}@{limb}", Material = m.Material, Positions = Pick(m.Positions), Normals = Pick(m.Normals), Uv0 = Pick(m.Uv0),
                    Indices = idx.Select(i => map[i]).ToArray(), BoneIndices = Pick(m.BoneIndices, K), Weights = Pick(m.Weights, K),
                };
                part.CopyOptionalFrom(m, verts);
                if (m.Tangents?.Length == m.VertexCount) part.Tangents = Pick(m.Tangents);
                result.Add(part);
            }
        }
        return result;
    }
}
