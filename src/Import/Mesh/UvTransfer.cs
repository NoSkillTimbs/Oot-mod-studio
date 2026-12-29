using System.Numerics;

namespace OotModStudio.Import.Mesh;

/// Puts back the made-from character's UVs on a part that is her game part re-meshed (a high-poly or subdivided
/// export) and still uses her own texture. Such parts lie exactly on her game part's surface, but some of their
/// vertices can carry UVs that point elsewhere in the texture (Malon_Body_HighPoly's face: 1 in 8 vertices off by
/// hundreds of texels), which shows as pale blotches. Each vertex takes the UV of the game surface it sits on, from
/// the UV island its own triangles lie in, so seams stay seams.
public static class UvTransfer
{
    /// A vertex this close to the game surface (metres) is on it.
    public const float OnSurface = 0.0005f;
    /// UVs closer than this (in UV units, about 3 texels of a 768 texture) are left as they are.
    public const float UvTolerance = 0.004f;
    /// The part must lie on the game surface for at least this share of its vertices, else it's a new shape.
    public const float MinCoincident = 0.6f;

    public sealed record Result(string Part, int Vertices, int OnGameSurface, int Fixed)
    {
        public bool Applied => Fixed > 0;
    }

    /// Corrects <paramref name="part"/>'s UV0 in place (positions in the same model space as <paramref name="game"/>).
    /// Returns null when the part isn't a re-mesh of those game parts.
    public static Result? Fix(MeshData part, IReadOnlyList<MeshData> game)
    {
        if (part.VertexCount == 0 || part.Uv0.Length != part.VertexCount || game.Count == 0) return null;
        var grid = new TriangleGrid(game);
        int n = part.VertexCount;

        // 1. the game triangle under each of the part's triangle centroids: unambiguous inside a UV island
        // (the searches only read: they run in parallel; the sums are then added up in triangle order, as before)
        int tris = part.Indices.Length / 3;
        var refUv = new Vector2[n]; var refCount = new int[n];
        var triHit = new Vector2?[tris];
        Parallel.For(0, tris, t =>
        {
            int a = (int)part.Indices[t * 3], b = (int)part.Indices[t * 3 + 1], c = (int)part.Indices[t * 3 + 2];
            var centroid = (part.Positions[a] + part.Positions[b] + part.Positions[c]) / 3;
            var ownUv = (part.Uv0[a] + part.Uv0[b] + part.Uv0[c]) / 3;
            if (grid.Nearest(centroid, ownUv, OnSurface * 2) is { } hit) triHit[t] = hit.Uv;
        });
        for (int t = 0; t < tris; t++)
        {
            if (triHit[t] is not { } uv) continue;
            int a = (int)part.Indices[t * 3], b = (int)part.Indices[t * 3 + 1], c = (int)part.Indices[t * 3 + 2];
            refUv[a] += uv; refCount[a]++;
            refUv[b] += uv; refCount[b]++;
            refUv[c] += uv; refCount[c]++;
        }

        // 2. each vertex: the game surface point it sits on, in its triangles' island
        var fixedUv = (Vector2[])part.Uv0.Clone();
        int on = 0, changed = 0;
        Parallel.For(0, n, v =>
        {
            var want = refCount[v] > 0 ? refUv[v] / refCount[v] : part.Uv0[v];
            if (grid.Nearest(part.Positions[v], want, OnSurface) is not { } hit) return;
            Interlocked.Increment(ref on);
            if (Vector2.Distance(hit.Uv, part.Uv0[v]) > UvTolerance) { fixedUv[v] = hit.Uv; Interlocked.Increment(ref changed); }
        });
        var result = new Result(part.Name, n, on, 0);
        if (on < n * MinCoincident) return result;          // reshaped: its own UVs are meant
        part.Uv0 = fixedUv;
        return result with { Fixed = changed };
    }

    /// Game triangles bucketed in a 1 cm grid.
    internal sealed class TriangleGrid
    {
        const float Cell = 0.01f;
        readonly List<(Vector3 A, Vector3 B, Vector3 C, Vector2 Ua, Vector2 Ub, Vector2 Uc)> _tris = [];
        readonly Dictionary<(int, int, int), List<int>> _cells = [];

        public TriangleGrid(IReadOnlyList<MeshData> meshes)
        {
            foreach (var m in meshes)
            {
                if (m.Uv0.Length != m.VertexCount) continue;
                for (int t = 0; t + 2 < m.Indices.Length; t += 3)
                {
                    int a = (int)m.Indices[t], b = (int)m.Indices[t + 1], c = (int)m.Indices[t + 2];
                    int id = _tris.Count;
                    _tris.Add((m.Positions[a], m.Positions[b], m.Positions[c], m.Uv0[a], m.Uv0[b], m.Uv0[c]));
                    var mn = Vector3.Min(Vector3.Min(m.Positions[a], m.Positions[b]), m.Positions[c]);
                    var mx = Vector3.Max(Vector3.Max(m.Positions[a], m.Positions[b]), m.Positions[c]);
                    var (x0, y0, z0) = Key(mn); var (x1, y1, z1) = Key(mx);
                    for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                    {
                        if (!_cells.TryGetValue((x, y, z), out var l)) _cells[(x, y, z)] = l = [];
                        l.Add(id);
                    }
                }
            }
        }

        static (int, int, int) Key(Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));

        /// Among game triangles within <paramref name="maxDistance"/> of <paramref name="p"/> (and no more than 0.5 mm
        /// further than the closest), the surface point whose UV is nearest <paramref name="island"/>.
        public (Vector2 Uv, float Distance)? Nearest(Vector3 p, Vector2 island, float maxDistance)
        {
            var (kx, ky, kz) = Key(p);
            var hits = new List<(float D, Vector2 Uv)>();
            float best = float.MaxValue;
            var seen = new HashSet<int>();
            for (int x = kx - 1; x <= kx + 1; x++) for (int y = ky - 1; y <= ky + 1; y++) for (int z = kz - 1; z <= kz + 1; z++)
            {
                if (!_cells.TryGetValue((x, y, z), out var l)) continue;
                foreach (int id in l)
                {
                    if (!seen.Add(id)) continue;
                    var t = _tris[id];
                    var (q, u, w) = Closest(p, t.A, t.B, t.C);
                    float d = Vector3.Distance(p, q);
                    if (d > maxDistance) continue;
                    best = Math.Min(best, d);
                    hits.Add((d, t.Ua * (1 - u - w) + t.Ub * u + t.Uc * w));
                }
            }
            if (hits.Count == 0) return null;
            var pick = hits.Where(h => h.D <= best + OnSurface).OrderBy(h => Vector2.DistanceSquared(h.Uv, island)).First();
            return (pick.Uv, pick.D);
        }
    }

    /// Closest point on triangle abc to p, with its barycentric weights for b (u) and c (w).
    internal static (Vector3 Point, float U, float W) Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a; var ac = c - a; var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return (a, 0, 0);
        var bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return (b, 1, 0);
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) { float t = d1 / (d1 - d3); return (a + t * ab, t, 0); }
        var cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return (c, 0, 1);
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) { float t = d2 / (d2 - d6); return (a + t * ac, 0, t); }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) { float t = (d4 - d3) / (d4 - d3 + d5 - d6); return (b + t * (c - b), 1 - t, t); }
        float den = 1 / (va + vb + vc); float vv = vb * den, ww = vc * den;
        return (a + ab * vv + ac * ww, vv, ww);
    }
}
