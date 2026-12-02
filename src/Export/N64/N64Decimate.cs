using System.Numerics;
using OotModStudio.Import;

namespace OotModStudio.Export.N64;

/// Last-resort reduction for the N64 budget when the quadric reducer stops early (dense UV seams, many small parts):
/// vertex clustering on a grid (Rossignac-Borrel). Vertices of one mesh in the same cell and facing the same way are
/// merged into the original vertex nearest their centre (so every kept vertex keeps its exact UV, normal and weights);
/// triangles that collapse are dropped. The cell size is searched so the model lands at or under the target.
public static class N64Decimate
{

    public static double Area(MeshData m)
    {
        double a = 0;
        for (int t = 0; t + 2 < m.Indices.Length; t += 3)
        {
            var p0 = m.Positions[m.Indices[t]]; var p1 = m.Positions[m.Indices[t + 1]]; var p2 = m.Positions[m.Indices[t + 2]];
            a += Vector3.Cross(p1 - p0, p2 - p0).Length() * 0.5;
        }
        return a;
    }

    /// One mesh clustered to at most <paramref name="target"/> triangles (cell size searched on its own bounds).
    public static MeshData ClusterTo(MeshData m, int target, out float cellFraction)
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var p in m.Positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        float diag = Math.Max(1e-6f, Vector3.Distance(min, max));
        float lo = 0.0005f, hi = 1.0f;
        MeshData best = ClusterMesh(m, hi * diag, min);   // the coarsest, in case nothing reaches the target
        cellFraction = hi;
        if (best.TriangleCount > target) return best;
        for (int it = 0; it < 20; it++)
        {
            float mid = MathF.Sqrt(lo * hi);
            var r = ClusterMesh(m, mid * diag, min);
            if (r.TriangleCount <= target) { best = r; cellFraction = mid; hi = mid; }
            else lo = mid;
            if (hi / lo < 1.03f) break;
        }
        return best;
    }

    /// Drops triangles covered by another part a short way out along their normal (body skin under clothes, the
    /// inner layer of a sleeve): invisible in the source, they poke through once both layers are reduced to N64
    /// density. A triangle goes when rays from its centre and two inner points all hit another part facing the same
    /// way within <paramref name="distFraction"/> of the model's height. Only parts <paramref name="canCover"/> accepts
    /// hide others (cut-out hair cards and lace have gaps: the face under a fringe must stay).
    public static List<MeshData> RemoveHidden(IReadOnlyList<MeshData> meshes, float distFraction, out int removed, Func<MeshData, bool>? canCover = null)
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var m in meshes) foreach (var p in m.Positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        float height = Math.Max(1e-6f, max.Y - min.Y), dist = distFraction * height;
        float cell = Math.Max(dist, Vector3.Distance(min, max) / 160);
        // every triangle in a uniform grid
        var covers = meshes.Select(m => canCover?.Invoke(m) ?? true).ToArray();
        var tris = new List<(int Mesh, Vector3 A, Vector3 B, Vector3 C, Vector3 N)>();
        foreach (var (m, mi) in meshes.Select((m, i) => (m, i)))
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                var a = m.Positions[m.Indices[t]]; var b = m.Positions[m.Indices[t + 1]]; var c = m.Positions[m.Indices[t + 2]];
                var n = Vector3.Cross(b - a, c - a);
                tris.Add((mi, a, b, c, n.LengthSquared() > 1e-30f ? Vector3.Normalize(n) : Vector3.Zero));
            }
        var grid = new Dictionary<(int, int, int), List<int>>();
        (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor((p.X - min.X) / cell), (int)MathF.Floor((p.Y - min.Y) / cell), (int)MathF.Floor((p.Z - min.Z) / cell));
        for (int i = 0; i < tris.Count; i++)
        {
            var (_, a, b, c, _) = tris[i];
            var lo = Cell(Vector3.Min(a, Vector3.Min(b, c))); var hi = Cell(Vector3.Max(a, Vector3.Max(b, c)));
            for (int x = lo.Item1; x <= hi.Item1; x++) for (int y = lo.Item2; y <= hi.Item2; y++) for (int z = lo.Item3; z <= hi.Item3; z++)
            {
                if (!grid.TryGetValue((x, y, z), out var l)) grid[(x, y, z)] = l = [];
                l.Add(i);
            }
        }
        bool Hit(Vector3 o, Vector3 dir, int mesh)
        {
            var end = o + dir * dist;
            var lo = Cell(Vector3.Min(o, end)); var hi = Cell(Vector3.Max(o, end));
            for (int x = lo.Item1; x <= hi.Item1; x++) for (int y = lo.Item2; y <= hi.Item2; y++) for (int z = lo.Item3; z <= hi.Item3; z++)
            {
                if (!grid.TryGetValue((x, y, z), out var l)) continue;
                foreach (int j in l)
                {
                    var (mj, a, b, c, n) = tris[j];
                    if (mj == mesh || !covers[mj] || Vector3.Dot(n, dir) < 0.3f) continue;
                    if (Ray(o, dir, a, b, c) is float t && t > dist * 0.01f && t < dist) return true;
                }
            }
            return false;
        }
        var hidden = new bool[tris.Count];
        Parallel.For(0, tris.Count, i =>
        {
            var (mi, a, b, c, n) = tris[i];
            if (n == Vector3.Zero) return;
            var ctr = (a + b + c) / 3;
            hidden[i] = Hit(ctr, n, mi) && Hit(Vector3.Lerp(ctr, a, 0.7f), n, mi) && Hit(Vector3.Lerp(ctr, b, 0.7f), n, mi) && Hit(Vector3.Lerp(ctr, c, 0.7f), n, mi);
        });
        removed = hidden.Count(h => h);
        var result = new List<MeshData>();
        int k = 0;
        foreach (var m in meshes)
        {
            var idx = new List<uint>(m.Indices.Length);
            for (int t = 0; t + 2 < m.Indices.Length; t += 3, k++)
                if (!hidden[k]) { idx.Add(m.Indices[t]); idx.Add(m.Indices[t + 1]); idx.Add(m.Indices[t + 2]); }
            if (idx.Count == m.Indices.Length) { result.Add(m); continue; }
            if (idx.Count == 0) continue;
            var copy = Subset(m, idx);
            result.Add(copy);
        }
        return result;
    }

    static float? Ray(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
    {
        var e1 = b - a; var e2 = c - a;
        var p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-12f) return null;
        float inv = 1 / det;
        var s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return null;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < 0 || u + v > 1) return null;
        return Vector3.Dot(e2, q) * inv;
    }

    /// The mesh with only the given triangles (index list), its vertices compacted.
    static MeshData Subset(MeshData m, List<uint> idx)
    {
        var used = idx.Distinct().OrderBy(x => x).Select(x => (int)x).ToArray();
        var map = new Dictionary<int, uint>(used.Length);
        for (int i = 0; i < used.Length; i++) map[used[i]] = (uint)i;
        const int K = MeshData.MaxInfluences;
        int n = m.VertexCount;
        T[] Pick<T>(T[] a, int stride = 1)
        {
            var r = new T[used.Length * stride];
            if (a.Length < n * stride) return r;
            for (int i = 0; i < used.Length; i++) Array.Copy(a, used[i] * stride, r, i * stride, stride);
            return r;
        }
        var o = new MeshData
        {
            Name = m.Name, Material = m.Material, Positions = Pick(m.Positions), Normals = Pick(m.Normals), Uv0 = Pick(m.Uv0),
            Indices = idx.Select(i => map[(int)i]).ToArray(), BoneIndices = Pick(m.BoneIndices, K), Weights = Pick(m.Weights, K),
        };
        o.CopyOptionalFrom(m, used);
        if (m.Tangents?.Length == n) o.Tangents = Pick(m.Tangents);
        return o;
    }

    static MeshData ClusterMesh(MeshData m, float cell, Vector3 origin)
    {
        int n = m.VertexCount;
        var key = new (int, int, int, int)[n];
        var groups = new Dictionary<(int, int, int, int), List<int>>();
        for (int v = 0; v < n; v++)
        {
            var q = (m.Positions[v] - origin) / cell;
            var nn = v < m.Normals.Length ? m.Normals[v] : Vector3.UnitY;
            int oct = (nn.X >= 0 ? 1 : 0) | (nn.Y >= 0 ? 2 : 0) | (nn.Z >= 0 ? 4 : 0);
            key[v] = ((int)MathF.Floor(q.X), (int)MathF.Floor(q.Y), (int)MathF.Floor(q.Z), oct);
            if (!groups.TryGetValue(key[v], out var l)) groups[key[v]] = l = [];
            l.Add(v);
        }
        var rep = new int[n];
        foreach (var g in groups.Values)
        {
            var c = Vector3.Zero;
            foreach (int v in g) c += m.Positions[v];
            c /= g.Count;
            int best = g[0]; float bd = float.MaxValue;
            foreach (int v in g) { float d = Vector3.DistanceSquared(m.Positions[v], c); if (d < bd) { bd = d; best = v; } }
            foreach (int v in g) rep[v] = best;
        }
        var tris = new HashSet<(int, int, int)>();
        var idx = new List<int>();
        for (int t = 0; t + 2 < m.Indices.Length; t += 3)
        {
            int a = rep[m.Indices[t]], b = rep[m.Indices[t + 1]], c = rep[m.Indices[t + 2]];
            if (a == b || b == c || a == c) continue;
            // same triangle in any rotation counts once
            var k = a < b && a < c ? (a, b, c) : b < a && b < c ? (b, c, a) : (c, a, b);
            if (!tris.Add(k)) continue;
            idx.Add(a); idx.Add(b); idx.Add(c);
        }
        // compact
        var used = idx.Distinct().OrderBy(x => x).ToArray();
        var map = new Dictionary<int, uint>(used.Length);
        for (int i = 0; i < used.Length; i++) map[used[i]] = (uint)i;
        const int K = MeshData.MaxInfluences;
        T[] Pick<T>(T[] a, int stride = 1)
        {
            var r = new T[used.Length * stride];
            if (a.Length < n * stride) return r;
            for (int i = 0; i < used.Length; i++) Array.Copy(a, used[i] * stride, r, i * stride, stride);
            return r;
        }
        var o = new MeshData
        {
            Name = m.Name, Material = m.Material, Positions = Pick(m.Positions), Normals = Pick(m.Normals), Uv0 = Pick(m.Uv0),
            Indices = idx.Select(i => map[i]).ToArray(), BoneIndices = Pick(m.BoneIndices, K), Weights = Pick(m.Weights, K),
        };
        o.CopyOptionalFrom(m, used);
        if (m.Tangents?.Length == n) o.Tangents = Pick(m.Tangents);
        return o;
    }
}
