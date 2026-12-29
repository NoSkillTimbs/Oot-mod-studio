using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Physics;

/// The skirts, dresses and long coats of an import: what hangs round the hips on bones of its own. Told by the bones, the
/// weights and the shape, never by a name (a robe's bones can be called "haori", a dress's "Ph_Skirt" or anything).
/// Such a garment is a row of columns: chains of bones the fit gave to no joint, side by side round the body, the fabric
/// running on from one to the next. That sets it apart from what else hangs there: a tail or a sash is one chain alone, a
/// muscle's helper bones lie in a leg, wide trousers are a row round one leg only, a belt ends over the hips.
public sealed class ClothesParts
{
    /// One garment, or several layers of one (a skirt with its underskirt): they are over the same legs.
    /// <param name="Bones">all its bones in the file, the holders its columns hang from too</param>
    /// <param name="Columns">how many columns of bones it has, helper copies counted in</param>
    /// <param name="Name">its first bone's, for a note</param>
    public sealed record Garment(HashSet<int> Bones, int Columns, string Name, float Top, float Hem)
    {
        public float Length => Top - Hem;
    }

    /// Fewer columns than this make no garment; with this many a column may be a single bone.
    const int FewColumns = 3, ManyColumns = 5;

    /// The garment round the hips of a fitted import; null without one.
    /// <param name="taken">bones that hair or a tail already has</param>
    /// <param name="joints">the built skeleton</param>
    public static Garment? Find(SourceModel src, RigMapping map, IReadOnlyList<MeshData> fitted, PreviewModel target, SkeletonMerge joints, IReadOnlyCollection<int> taken)
    {
        int n = src.Bones.Count; if (n == 0 || src.AutoRigged || src.FromN64) return null;
        float Y(string joint) => joints.Index(joint) is >= 0 and var i ? joints.Bones[i].BindWorld.Translation.Y : float.NaN;
        float hips = Y("Leg_1_L"), knees = Y("Leg_2_L"), waist = Y("Waist"); if (!(hips > knees)) return null;
        var column = Columns(src, map, target, taken, out int count); if (count < FewColumns) return null;

        // what each column draws, and which run on into one another
        var pairs = HairStrands.Pairs(src, fitted).ToList(); var low = Enumerable.Repeat(float.MaxValue, count).ToArray(); var high = Enumerable.Repeat(float.MinValue, count).ToArray(); var sum = new Vector3[count]; var corners = new int[count];
        var next = new Dictionary<(int, int), int>();
        foreach (var (s, f) in pairs)
        {
            var of = Enumerable.Range(0, s.VertexCount).Select(v => Most(s, v, column)).ToArray();
            for (int v = 0; v < of.Length; v++)
                if (of[v] is >= 0 and var c) { var p = f.Positions[v]; low[c] = MathF.Min(low[c], p.Y); high[c] = MathF.Max(high[c], p.Y); sum[c] += p; corners[c]++; }
            for (int t = 0; t + 2 < s.Indices.Length; t += 3)
                for (int k = 0; k < 3; k++)
                    if (of[s.Indices[t + k]] is >= 0 and var a && of[s.Indices[t + (k + 1) % 3]] is >= 0 and var b && a != b) next[(Math.Min(a, b), Math.Max(a, b))] = next.GetValueOrDefault((Math.Min(a, b), Math.Max(a, b))) + 1;
        }
        var group = Enumerable.Range(0, count).ToArray(); int Root(int c) => group[c] == c ? c : group[c] = Root(group[c]);
        foreach (var ((a, b), times) in next) if (times >= 2) group[Root(a)] = Root(b);

        var bones = new HashSet<int>(); int columns = 0; float top = float.MinValue, hem = float.MaxValue; string? name = null;
        // two halves mirrored in the file share no corner: columns that hang from the same bone, as many deep and as low, are one garment
        var hang = new int[count]; Array.Fill(hang, -1); var deep = new int[count]; for (int b = 0; b < n; b++) if (column[b] is >= 0 and var c) { deep[c]++; if (hang[c] < 0) hang[c] = src.Bones[b].Parent; }
        var size = Enumerable.Range(0, count).Where(c => corners[c] > 0).GroupBy(Root).SelectMany(g => g.Select(c => (c, g.Count()))).ToDictionary(x => x.c, x => x.Item2);
        for (int a = 0; a < count; a++) for (int b = 0; b < a; b++) if (corners[a] > 0 && corners[b] > 0 && size[a] >= FewColumns && size[b] >= FewColumns && hang[a] == hang[b] && deep[a] == deep[b] && MathF.Abs(low[a] - low[b]) < 0.15f * (hips - knees)) group[Root(a)] = Root(b);
        foreach (var all in Enumerable.Range(0, count).Where(c => corners[c] > 0).GroupBy(Root))
        {
            // a single bone among chains is a helper of the body under the garment (a hip's or a belly's), not one of its columns
            int usual = all.Select(c => deep[c]).Order().ElementAt(all.Count() / 2); var g = all.Where(c => 2 * deep[c] > usual || usual == 1).ToList();
            if (g.Count == 0) continue; var mine = g.ToHashSet(); var own = Enumerable.Range(0, n).Where(b => column[b] >= 0 && mine.Contains(column[b])).ToList();
            float up = g.Max(c => high[c]), down = g.Min(c => low[c]); var middle = g.Select(c => sum[c] / corners[c]).ToList();
            if (g.Count < FewColumns || g.Count < ManyColumns && own.Count < 2 * g.Count) continue;
            // over both legs, from about the waist to well below the hips
            if (middle.Max(p => p.X) < 0.03f || middle.Min(p => p.X) > -0.03f || down > hips - 0.12f * (hips - knees) || up < hips - 0.4f * (hips - knees) || up - down < 0.3f * (hips - knees)) continue;
            // a coat that starts at the chest hangs from there, and nothing here holds that part
            if (g.Average(c => high[c]) > waist + 0.75f * (hips - knees)) continue;
            bones.UnionWith(own); columns += g.Count; top = MathF.Max(top, up); hem = MathF.Min(hem, down); name ??= src.Bones[own[0]].Name;
        }
        if (name == null) return null;
        // the holders the columns hang from draw the garment's upper end
        for (int b = 0; b < n; b++) if (column[b] == Holder && Under(src, b, bones)) bones.Add(b);
        return new(bones, columns, name, top, hem);
    }

    const int None = -1, Holder = -2;

    /// Which column each bone is in; <see cref="Holder"/> for one that several hang from.
    static int[] Columns(SourceModel src, RigMapping map, PreviewModel target, IReadOnlyCollection<int> taken, out int count)
    {
        const int K = MeshData.MaxInfluences; int n = src.Bones.Count, found = 0; var res = Enumerable.Repeat(None, n).ToArray(); var kids = Enumerable.Range(0, n).ToLookup(i => src.Bones[i].Parent);
        var own = new float[n];
        foreach (var m in src.Meshes.Where(m => m.BoneIndices.Length == m.VertexCount * K)) for (int k = 0; k < m.Weights.Length; k++) if (m.Weights[k] > 0.01f && m.BoneIndices[k] is >= 0 and var b && b < n) own[b] += m.Weights[k];
        var held = new float?[n]; float Held(int b) { if (held[b] is { } h) return h; held[b] = 0; return (held[b] = own[b] + kids[b].Sum(Held)).Value; }
        var carries = new bool?[n]; bool Carries(int b) { if (carries[b] is { } c) return c; carries[b] = false; return (carries[b] = map.SourceToTarget[b] >= 0 || taken.Contains(b) || kids[b].Any(Carries)).Value; }
        bool Free(int b) => !Carries(b) && Held(b) > 0;
        string On(int b) { for (int c = 0; b >= 0 && c++ <= n; b = src.Bones[b].Parent) if (map.SourceToTarget[b] is >= 0 and var t) return target.Bones[t].Name; return ""; }
        void Walk(int b, int column)
        {
            var live = kids[b].Where(Free).ToList();
            // a side bone with next to nothing on it (a helper) doesn't end the column
            var big = live.Where(k => Held(k) >= 0.2f * live.Max(Held)).ToList();
            if (big.Count > 1) { res[b] = column >= 0 && own[b] > 0 ? column : Holder; foreach (int k in live) Walk(k, found++); return; }
            if (column < 0) column = found++;
            res[b] = column; foreach (int k in live) Walk(k, column);
        }
        for (int b = 0; b < n; b++)
            if (Free(b) && !(src.Bones[b].Parent is >= 0 and var up && Free(up)) && On(b) is "Waist" or "Spine_1" or "Skl_Root") Walk(b, None);
        count = found; return res;
    }

    static bool Under(SourceModel src, int holder, HashSet<int> bones) =>
        bones.Any(b => { int up = b; for (int i = 0; i < src.Bones.Count && up >= 0; i++) { if (up == holder) return true; up = src.Bones[up].Parent; } return false; });

    /// The column that has most of a corner, when columns have at least half of it.
    static int Most(MeshData m, int v, int[] column)
    {
        const int K = MeshData.MaxInfluences; float all = 0, best = 0; int res = None;
        for (int k = 0; k < K; k++)
            if (m.Weights[v * K + k] is > 0 and var w && m.BoneIndices[v * K + k] is >= 0 and var b && b < column.Length && column[b] >= 0) { all += w; if (w > best) (best, res) = (w, column[b]); }
        return all >= 0.5f ? res : None;
    }
}
