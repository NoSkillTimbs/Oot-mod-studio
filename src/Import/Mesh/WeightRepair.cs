using System.Numerics;

namespace OotModStudio.Import.Mesh;

/// Repairs stray skin weights: a vertex that follows a bone none of the vertices around it follow (a sculpt or
/// subdivision leftover, or a stray weight-paint stroke) is pulled off the body when that bone moves - the spikes on
/// Malon_Body_HighPoly's arms and shoulders. Such a vertex takes the weights of its neighbours. A real boundary
/// between two bones is left alone: there, many neighbours share the vertex's bone.
public static class WeightRepair
{
    /// A vertex is stray when its neighbours give its main bone less than this share of their weight.
    public const float StrayShare = 0.08f;

    public sealed record Result(string Mesh, int Vertices, int Repaired);

    /// Repairs <paramref name="m"/>'s weights in place (several passes, so small clumps of stray vertices heal too).
    public static Result Repair(MeshData m, int passes = 3)
    {
        const int K = MeshData.MaxInfluences;
        int n = m.VertexCount;
        if (n == 0 || m.BoneIndices.Length != n * K || m.Weights.Length != n * K) return new Result(m.Name, n, 0);
        var neighbours = Neighbours(m);
        var fixedVerts = new HashSet<int>();
        for (int pass = 0; pass < passes; pass++)
        {
            var changes = new List<(int V, List<(int Bone, float W)> Weights)>();
            for (int v = 0; v < n; v++)
            {
                var nb = neighbours[v];
                if (nb.Count < 3) continue;
                int main = -1; float mw = 0;
                for (int k = 0; k < K; k++) if (m.Weights[v * K + k] > mw) { mw = m.Weights[v * K + k]; main = m.BoneIndices[v * K + k]; }
                if (main < 0 || mw < 0.5f) continue;   // blended vertices are never strays
                var avg = new Dictionary<int, float>();
                foreach (int u in nb)
                    for (int k = 0; k < K; k++)
                    {
                        float w = m.Weights[u * K + k];
                        if (w > 0) avg[m.BoneIndices[u * K + k]] = avg.GetValueOrDefault(m.BoneIndices[u * K + k]) + w / nb.Count;
                    }
                if (avg.GetValueOrDefault(main) >= StrayShare) continue;
                var top = avg.OrderByDescending(x => x.Value).Take(K).Select(x => (x.Key, x.Value)).ToList();
                float s = top.Sum(x => x.Value);
                if (s <= 0) continue;
                changes.Add((v, top.Select(x => (x.Key, x.Value / s)).ToList()));
            }
            if (changes.Count == 0) break;
            foreach (var (v, ws) in changes)
            {
                for (int k = 0; k < K; k++) { m.BoneIndices[v * K + k] = k < ws.Count ? ws[k].Bone : 0; m.Weights[v * K + k] = k < ws.Count ? ws[k].W : 0; }
                fixedVerts.Add(v);
            }
        }
        return new Result(m.Name, n, fixedVerts.Count);
    }

    /// Each vertex's neighbours: the vertices it shares a triangle with, plus those of every vertex at the same
    /// position (UV seams split a surface point into several vertices).
    static List<int>[] Neighbours(MeshData m)
    {
        int n = m.VertexCount;
        var sets = new HashSet<int>[n];
        for (int i = 0; i < n; i++) sets[i] = [];
        for (int t = 0; t + 2 < m.Indices.Length; t += 3)
        {
            int a = (int)m.Indices[t], b = (int)m.Indices[t + 1], c = (int)m.Indices[t + 2];
            sets[a].Add(b); sets[a].Add(c); sets[b].Add(a); sets[b].Add(c); sets[c].Add(a); sets[c].Add(b);
        }
        // weld by position
        var byPos = new Dictionary<(int, int, int), List<int>>();
        for (int v = 0; v < n; v++)
        {
            var p = m.Positions[v];
            var key = ((int)MathF.Round(p.X * 1e4f), (int)MathF.Round(p.Y * 1e4f), (int)MathF.Round(p.Z * 1e4f));
            if (!byPos.TryGetValue(key, out var l)) byPos[key] = l = [];
            l.Add(v);
        }
        foreach (var group in byPos.Values.Where(g => g.Count > 1))
        {
            var union = new HashSet<int>(group.SelectMany(v => sets[v]));
            foreach (int v in group) { sets[v].UnionWith(union); sets[v].ExceptWith(group); }
        }
        return sets.Select(s => s.ToList()).ToArray();
    }
}
