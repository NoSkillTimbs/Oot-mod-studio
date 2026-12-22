using System.Numerics;

namespace OotModStudio.Import.Source;

/// A toon face is lit evenly because its normals were all turned to the front, whatever its shape. A small patch of it
/// left with the shape's own normals (under the lip) then always catches a shadow in its own game. In this game's
/// lighting that patch is a dark dot, on the chin like a second mouth: it gets the normals of the skin around it.
/// Hard-edged parts of ordinary models are left alone: around them the normals follow the shape.
public static class ShadowPatches
{
    const int Fewest = 6, Most = 80;
    const float Across = 0.02f, SameUv = 0.004f, Turned = 0.906f;   // of the model's height; of the texture; 25 degrees

    /// Returns how many patches were laid flat.
    public static int Flatten(SourceModel src)
    {
        var full = src.Meshes.Where(m => m.VertexCount > 0).ToList();
        if (full.Count == 0 || src.FromN64) return 0;
        float tall = full.Max(m => m.Positions.Max(p => p.Y)) - full.Min(m => m.Positions.Min(p => p.Y));
        return tall > 0 ? full.Sum(m => Flatten(m, tall)) : 0;
    }

    static int Flatten(MeshData m, float tall)
    {
        int n = m.VertexCount;
        if (n < 100 || m.Normals.Length != n || m.Uv0.Length != n) return 0;
        var up = Enumerable.Range(0, n).ToArray(); var shape = new Vector3[n];
        int Root(int x) { while (up[x] != x) x = up[x] = up[up[x]]; return x; }
        for (int t = 0; t + 2 < m.Indices.Length; t += 3)
        {
            int a = (int)m.Indices[t], b = (int)m.Indices[t + 1], c = (int)m.Indices[t + 2];
            up[Root(a)] = Root(b); up[Root(b)] = Root(c);
            var f = Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]); shape[a] += f; shape[b] += f; shape[c] += f;
        }
        var small = Enumerable.Range(0, n).GroupBy(Root).Where(g => g.Count() is >= Fewest and <= Most).Select(g => g.ToList()).Where(p => Size(m, p) < Across * tall).ToList();
        if (small.Count == 0) return 0;
        var at = Enumerable.Range(0, n).ToLookup(v => m.Positions[v]);
        int done = 0;
        foreach (var p in small)
        {
            var own = p.ToHashSet();
            // the skin it was cut from: the same corners with the same place in the texture
            var seam = p.Select(v => (V: v, On: at[m.Positions[v]].Where(o => !own.Contains(o) && Vector2.Distance(m.Uv0[o], m.Uv0[v]) < SameUv).ToList())).Where(s => s.On.Count > 0).ToList();
            if (seam.Count < 4) continue;
            var rim = seam.SelectMany(s => s.On).Distinct().ToList();
            // the skin next to the seam (the seam's own corners were averaged with the patch)
            var rimSet = rim.ToHashSet(); var near = new Dictionary<int, Vector3>();
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
                for (int k = 0; k < 3; k++)
                    if (rimSet.Contains((int)m.Indices[t + k]))
                        for (int j = 1; j < 3; j++) { int o = (int)m.Indices[t + (k + j) % 3]; if (!rimSet.Contains(o)) near[o] = m.Normals[o]; }
            if (near.Count < 4) continue;
            var skin = Mean(near.Values); var patch = Mean(p.Select(v => m.Normals[v]));
            if (!(Vector3.Dot(patch, skin) < Turned) || near.Values.Any(x => Vector3.Dot(x, skin) < Turned)) continue;
            // flattened skin around a patch that follows the shape: not the other way round, and not a plain hard edge
            var real = Mean(near.Keys.Select(v => shape[v] == default ? m.Normals[v] : Vector3.Normalize(shape[v])));
            float off = near.Keys.Average(v => shape[v] == default ? 1 : Vector3.Dot(Vector3.Normalize(shape[v]), m.Normals[v]));
            float follows = p.Average(v => shape[v] == default ? 1 : Vector3.Dot(Vector3.Normalize(shape[v]), m.Normals[v]));
            if (!(follows > Turned && off < 0.97f) || !float.IsFinite(real.X)) continue;
            foreach (int v in p.Concat(rim))
                m.Normals[v] = Mean(near.Select(s => s.Value / MathF.Max(1e-8f, Vector3.DistanceSquared(m.Positions[s.Key], m.Positions[v]))));
            done++;
        }
        return done;
    }

    static Vector3 Mean(IEnumerable<Vector3> n) => Vector3.Normalize(n.Aggregate(Vector3.Zero, (a, b) => a + b));

    static float Size(MeshData m, List<int> p) => Vector3.Distance(p.Select(v => m.Positions[v]).Aggregate(Vector3.Min), p.Select(v => m.Positions[v]).Aggregate(Vector3.Max));
}
