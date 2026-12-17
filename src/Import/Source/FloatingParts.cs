using System.Numerics;

namespace OotModStudio.Import.Source;

/// Pieces of a model that touch nothing of its body: a sword laid beside it, a spare hand at its feet, an effect sheet.
/// On a game character they'd fly along with whatever bone they were weighted to.
public static class FloatingParts
{
    /// Pieces this close (of the model's height) count as touching: eyes in their sockets, a hat on hair, a strap on cloth.
    public const float Touching = 0.015f;

    /// <param name="Mesh">index into the model's meshes</param>
    /// <param name="Triangles">the triangles (not vertices) of the mesh that are the piece</param>
    /// <param name="Gap">the distance to the body, of the model's height</param>
    /// <param name="Size">the piece's longest side, of the model's height</param>
    /// <param name="Bone">the bone most of it follows (-1: none)</param>
    public sealed record Piece(int Mesh, int[] Triangles, float Gap, float Size, int Bone, int Group);

    /// The pieces not joined to the body, the model's largest joined mass. Pieces in one <see cref="Piece.Group"/> touch each other.
    public static List<Piece> Find(SourceModel m)
    {
        var all = m.Meshes.SelectMany(x => x.Positions).ToList();
        if (all.Count == 0) return [];
        Vector3 lo = all.Aggregate(Vector3.Min), hi = all.Aggregate(Vector3.Max);
        // the tallest joined mass isn't known yet: a far-off prop must not set the scale, so the height is the middle 98 %
        float H(Func<Vector3, float> axis) { var s = all.Select(axis).Order().ToList(); return s[(int)(s.Count * 0.99f)] - s[(int)(s.Count * 0.01f)]; }
        float height = MathF.Max(H(p => p.X), MathF.Max(H(p => p.Y), H(p => p.Z)));
        if (!(height > 1e-6f)) return [];
        float g = height * Touching;

        // 1. islands: triangles sharing a corner position, within a mesh
        var start = new int[m.Meshes.Count + 1];
        for (int i = 0; i < m.Meshes.Count; i++) start[i + 1] = start[i] + m.Meshes[i].TriangleCount;
        var up = Enumerable.Range(0, start[^1]).ToArray();
        int Root(int x) { while (up[x] != x) x = up[x] = up[up[x]]; return x; }
        void Join(int a, int b) { a = Root(a); b = Root(b); if (a != b) up[a] = b; }
        float weld = height * 1e-5f;
        (long, long, long) Cell(Vector3 p, float size) => ((long)MathF.Floor((p.X - lo.X) / size), (long)MathF.Floor((p.Y - lo.Y) / size), (long)MathF.Floor((p.Z - lo.Z) / size));
        for (int i = 0; i < m.Meshes.Count; i++)
        {
            var seen = new Dictionary<(long, long, long), int>(); var me = m.Meshes[i];
            for (int t = 0; t < me.TriangleCount; t++)
                for (int k = 0; k < 3; k++)
                    if (!seen.TryAdd(Cell(me.Positions[me.Indices[t * 3 + k]], weld), start[i] + t)) Join(seen[Cell(me.Positions[me.Indices[t * 3 + k]], weld)], start[i] + t);
        }

        // 2. islands that come within the gap of each other are one mass: points over every triangle, in a grid that size
        var grid = new Dictionary<(long, long, long), List<(Vector3 P, int Island)>>();
        var points = new Dictionary<int, List<Vector3>>(); var area = new Dictionary<int, float>();
        for (int i = 0; i < m.Meshes.Count; i++)
            for (int t = 0; t < m.Meshes[i].TriangleCount; t++)
            {
                var me = m.Meshes[i]; int isl = Root(start[i] + t);
                Vector3 a = me.Positions[me.Indices[t * 3]], b = me.Positions[me.Indices[t * 3 + 1]], c = me.Positions[me.Indices[t * 3 + 2]];
                area[isl] = area.GetValueOrDefault(isl) + Vector3.Cross(b - a, c - a).Length() / 2;
                float longest = MathF.Max(Vector3.Distance(a, b), MathF.Max(Vector3.Distance(b, c), Vector3.Distance(c, a)));
                int n = Math.Clamp((int)MathF.Ceiling(longest / g), 1, 40);
                for (int u = 0; u <= n; u++)
                    for (int v = 0; v + u <= n; v++)
                    {
                        var p = a + (b - a) * ((float)u / n) + (c - a) * ((float)v / n); var cell = Cell(p, g);
                        if (!grid.TryGetValue(cell, out var l)) grid[cell] = l = [];
                        if (l.Any(x => x.Island == isl)) continue;   // one point of an island in a cell is enough
                        l.Add((p, isl));
                        if (!points.TryGetValue(isl, out var pl)) points[isl] = pl = [];
                        pl.Add(p);
                    }
            }
        foreach (var ((x, y, z), l) in grid)
            for (long dx = -1; dx <= 1; dx++) for (long dy = -1; dy <= 1; dy++) for (long dz = -1; dz <= 1; dz++)
                if (grid.TryGetValue((x + dx, y + dy, z + dz), out var o))
                    foreach (var p in l) foreach (var q in o) if (p.Island != q.Island && Root(p.Island) != Root(q.Island) && Vector3.DistanceSquared(p.P, q.P) <= g * g) Join(p.Island, q.Island);

        // 3. the body is the mass with the largest surface; the rest floats
        var mass = new Dictionary<int, float>(); var of = new Dictionary<int, List<Vector3>>();
        foreach (var (isl, ar) in area) { int r = Root(isl); mass[r] = mass.GetValueOrDefault(r) + ar; if (!of.TryGetValue(r, out var l)) of[r] = l = []; if (points.TryGetValue(isl, out var p)) l.AddRange(p); }
        int body = mass.MaxBy(x => x.Value).Key;
        var found = new List<Piece>();
        var gap = new Dictionary<int, (float Gap, float Size)>();
        foreach (var (r, pts) in of)
        {
            if (r == body || pts.Count == 0) continue;
            float best = float.MaxValue;
            var some = pts.Count > 200 ? pts.Where((_, i) => i % (pts.Count / 200 + 1) == 0) : pts;
            foreach (var p in some) foreach (var q in of[body]) best = MathF.Min(best, Vector3.DistanceSquared(p, q));
            var d = pts.Aggregate(Vector3.Max) - pts.Aggregate(Vector3.Min);
            gap[r] = (MathF.Sqrt(best) / height, MathF.Max(d.X, MathF.Max(d.Y, d.Z)) / height);
        }
        for (int i = 0; i < m.Meshes.Count; i++)
            foreach (var part in Enumerable.Range(0, m.Meshes[i].TriangleCount).GroupBy(t => Root(start[i] + t)).Where(x => gap.ContainsKey(x.Key)))
                found.Add(new Piece(i, [.. part], gap[part.Key].Gap, gap[part.Key].Size, Follows(m.Meshes[i], part), part.Key));
        return found;
    }

    /// The bone with the most weight over the triangles' corners.
    static int Follows(MeshData me, IEnumerable<int> triangles)
    {
        var w = new Dictionary<int, float>(); const int K = MeshData.MaxInfluences;
        if (me.Weights.Length < me.VertexCount * K) return -1;
        foreach (int t in triangles) for (int c = 0; c < 3; c++) for (int k = 0; k < K; k++)
        {
            int v = (int)me.Indices[t * 3 + c]; float x = me.Weights[v * K + k];
            if (x > 0) w[me.BoneIndices[v * K + k]] = w.GetValueOrDefault(me.BoneIndices[v * K + k]) + x;
        }
        return w.Count == 0 ? -1 : w.MaxBy(x => x.Value).Key;
    }
}
