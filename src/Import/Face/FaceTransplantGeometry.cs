using System.Numerics;

namespace OotModStudio.Import.Face;

/// A vertex of one part in a set of parts: (part index, vertex index).
public readonly record struct PartVertex(int Part, int Vertex);

/// Geometry over several parts at once (the face transplant's import head, donor face): vertices welded by position
/// across parts (a face part and a head part that meet along a seam are one surface), connected pieces, open borders
/// as ordered loops, normals. The parts are read, never changed here.
public sealed class FaceSurface
{
    public readonly IReadOnlyList<MeshData> Parts;
    /// Per part, per vertex: the welded id (vertices at the same spot, within <see cref="Eps"/>, share one).
    public readonly int[][] Id;
    /// Per welded id: its position and one of the vertices it stands for.
    public readonly List<Vector3> Pos = [];
    public readonly List<PartVertex> Rep = [];
    public const float Eps = 1e-4f;

    public FaceSurface(IReadOnlyList<MeshData> parts)
    {
        Parts = parts;
        Id = new int[parts.Count][];
        // a grid of cells Eps wide: a vertex joins any welded vertex within Eps in its cell or the 26 around it
        // (parts exported separately - a face and the head it sits in - meet within a tenth of a millimetre, not exactly)
        var map = new Dictionary<(long, long, long), List<int>>();
        for (int p = 0; p < parts.Count; p++)
        {
            var m = parts[p]; Id[p] = new int[m.VertexCount];
            for (int v = 0; v < m.VertexCount; v++)
            {
                var q = m.Positions[v];
                long cx = (long)MathF.Floor(q.X / Eps), cy = (long)MathF.Floor(q.Y / Eps), cz = (long)MathF.Floor(q.Z / Eps);
                int id = -1;
                for (long x = cx - 1; x <= cx + 1 && id < 0; x++)
                    for (long y = cy - 1; y <= cy + 1 && id < 0; y++)
                        for (long z = cz - 1; z <= cz + 1 && id < 0; z++)
                            if (map.TryGetValue((x, y, z), out var l))
                                foreach (int c in l) if (Vector3.DistanceSquared(Pos[c], q) <= Eps * Eps) { id = c; break; }
                if (id < 0)
                {
                    id = Pos.Count; Pos.Add(q); Rep.Add(new PartVertex(p, v));
                    if (!map.TryGetValue((cx, cy, cz), out var l)) map[(cx, cy, cz)] = l = [];
                    l.Add(id);
                }
                Id[p][v] = id;
            }
        }
    }

    /// A triangle as (part, triangle index).
    public IEnumerable<(int Part, int Tri)> Triangles(Func<int, int, bool>? keep = null)
    {
        for (int p = 0; p < Parts.Count; p++)
            for (int t = 0; t < Parts[p].TriangleCount; t++)
                if (keep == null || keep(p, t)) yield return (p, t);
    }

    public (int A, int B, int C) Welded(int p, int t)
    {
        var ix = Parts[p].Indices;
        return (Id[p][ix[t * 3]], Id[p][ix[t * 3 + 1]], Id[p][ix[t * 3 + 2]]);
    }

    /// Connected pieces over welded vertices: a piece id per welded vertex (-1 for one no kept triangle uses).
    public int[] Pieces(IEnumerable<(int Part, int Tri)> tris, out int count)
    {
        var uf = Enumerable.Range(0, Pos.Count).ToArray();
        var used = new bool[Pos.Count];
        int Find(int x) { while (uf[x] != x) { uf[x] = uf[uf[x]]; x = uf[x]; } return x; }
        foreach (var (p, t) in tris)
        {
            var (a, b, c) = Welded(p, t);
            used[a] = used[b] = used[c] = true;
            uf[Find(b)] = Find(a); uf[Find(c)] = Find(a);
        }
        var piece = new int[Pos.Count]; var ids = new Dictionary<int, int>();
        for (int i = 0; i < Pos.Count; i++)
        {
            if (!used[i]) { piece[i] = -1; continue; }
            int r = Find(i);
            if (!ids.TryGetValue(r, out int k)) { k = ids.Count; ids[r] = k; }
            piece[i] = k;
        }
        count = ids.Count;
        return piece;
    }

    /// Edges used by exactly one of the triangles (welded ids, a &lt; b), with the direction the triangle runs them.
    public static List<(int From, int To)> OpenEdges(IEnumerable<(int A, int B, int C)> tris)
    {
        var count = new Dictionary<(int, int), (int N, int From, int To)>();
        void Add(int x, int y)
        {
            if (x == y) return;
            var k = x < y ? (x, y) : (y, x);
            count[k] = count.TryGetValue(k, out var e) ? (e.N + 1, e.From, e.To) : (1, x, y);
        }
        foreach (var (a, b, c) in tris) { Add(a, b); Add(b, c); Add(c, a); }
        return count.Values.Where(e => e.N == 1).Select(e => (e.From, e.To)).ToList();
    }

    /// The open edges chained into loops. Chained without regard to the way the triangles run them (imported skin
    /// is not always wound one way: one imported face broke into short chains); a chain that can't close (a non-manifold
    /// spot) ends where it breaks. Which way a loop runs is decided by whoever uses it.
    public static List<List<int>> Loops(List<(int From, int To)> open)
    {
        var adj = new Dictionary<int, List<int>>();
        for (int e = 0; e < open.Count; e++)
            foreach (int v in new[] { open[e].From, open[e].To }) { if (!adj.TryGetValue(v, out var l)) adj[v] = l = []; l.Add(e); }
        var used = new bool[open.Count];
        var loops = new List<List<int>>();
        for (int e0 = 0; e0 < open.Count; e0++)
        {
            if (used[e0]) continue;
            used[e0] = true;
            var loop = new List<int> { open[e0].From };
            int start = open[e0].From, cur = open[e0].To;
            while (cur != start && loop.Count < 100000)
            {
                loop.Add(cur);
                int nx = -1;
                foreach (int e in adj[cur]) if (!used[e]) { nx = e; break; }
                if (nx < 0) break;
                used[nx] = true;
                cur = open[nx].From == cur ? open[nx].To : open[nx].From;
            }
            loops.Add(loop);
        }
        return loops;
    }

    public static float Length(IReadOnlyList<Vector3> pos, List<int> loop)
    {
        float s = 0;
        for (int i = 0; i < loop.Count; i++) s += Vector3.Distance(pos[loop[i]], pos[loop[(i + 1) % loop.Count]]);
        return s;
    }

    /// Area-weighted vertex normals over welded positions (smooth across part seams and the new weld).
    public static Vector3[] Normals(int count, IReadOnlyList<Vector3> pos, IEnumerable<(int A, int B, int C)> tris)
    {
        var n = new Vector3[count];
        foreach (var (a, b, c) in tris)
        {
            var f = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
            n[a] += f; n[b] += f; n[c] += f;
        }
        for (int i = 0; i < count; i++) n[i] = n[i].LengthSquared() > 1e-20f ? Vector3.Normalize(n[i]) : Vector3.UnitZ;
        return n;
    }
}

/// A thin-plate (biharmonic, kernel r) landmark warp in 3D with an affine part: maps each source landmark onto its
/// target landmark (exactly, or nearly with <see cref="Smoothing"/>) and bends space smoothly between them, so a whole
/// face, its eyes, teeth and the bones inside it move together.
public sealed class ThinPlateWarp
{
    readonly Vector3[] _src;
    readonly double[,] _w;   // (n + 4) x 3
    public float Smoothing { get; }

    public ThinPlateWarp(IReadOnlyList<Vector3> src, IReadOnlyList<Vector3> dst, float smoothing = 0)
    {
        int n = src.Count;
        _src = src.ToArray(); Smoothing = smoothing;
        int m = n + 4;
        var a = new double[m, m]; var b = new double[m, 3];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++) a[i, j] = Vector3.Distance(src[i], src[j]) + (i == j ? smoothing : 0);
            a[i, n] = 1; a[i, n + 1] = src[i].X; a[i, n + 2] = src[i].Y; a[i, n + 3] = src[i].Z;
            a[n, i] = 1; a[n + 1, i] = src[i].X; a[n + 2, i] = src[i].Y; a[n + 3, i] = src[i].Z;
            b[i, 0] = dst[i].X; b[i, 1] = dst[i].Y; b[i, 2] = dst[i].Z;
        }
        _w = Solve(a, b);
    }

    public Vector3 Apply(Vector3 p)
    {
        int n = _src.Length;
        double x = _w[n, 0] + _w[n + 1, 0] * p.X + _w[n + 2, 0] * p.Y + _w[n + 3, 0] * p.Z;
        double y = _w[n, 1] + _w[n + 1, 1] * p.X + _w[n + 2, 1] * p.Y + _w[n + 3, 1] * p.Z;
        double z = _w[n, 2] + _w[n + 1, 2] * p.X + _w[n + 2, 2] * p.Y + _w[n + 3, 2] * p.Z;
        for (int i = 0; i < n; i++)
        {
            double r = Vector3.Distance(p, _src[i]);
            x += _w[i, 0] * r; y += _w[i, 1] * r; z += _w[i, 2] * r;
        }
        return new Vector3((float)x, (float)y, (float)z);
    }

    /// Gaussian elimination with partial pivoting (the systems are small: a few dozen landmarks).
    static double[,] Solve(double[,] a, double[,] b)
    {
        int n = a.GetLength(0), k = b.GetLength(1);
        for (int c = 0; c < n; c++)
        {
            int piv = c;
            for (int r = c + 1; r < n; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[piv, c])) piv = r;
            if (Math.Abs(a[piv, c]) < 1e-14) continue;
            if (piv != c)
            {
                for (int j = 0; j < n; j++) (a[c, j], a[piv, j]) = (a[piv, j], a[c, j]);
                for (int j = 0; j < k; j++) (b[c, j], b[piv, j]) = (b[piv, j], b[c, j]);
            }
            for (int r = 0; r < n; r++)
            {
                if (r == c) continue;
                double f = a[r, c] / a[c, c];
                if (f == 0) continue;
                for (int j = c; j < n; j++) a[r, j] -= f * a[c, j];
                for (int j = 0; j < k; j++) b[r, j] -= f * b[c, j];
            }
        }
        var x = new double[n, k];
        for (int r = 0; r < n; r++) for (int j = 0; j < k; j++) x[r, j] = Math.Abs(a[r, r]) < 1e-14 ? 0 : b[r, j] / a[r, r];
        return x;
    }
}

/// Closest points on a fixed set of triangles (the import's face as it was before the cut), by brute force over the
/// triangles near the query: a face has a few thousand.
public sealed class ClosestSurface
{
    readonly Vector3[] _a, _b, _c;
    readonly Vector3[] _lo, _hi;

    public ClosestSurface(IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> tris)
    {
        var l = tris.ToList();
        _a = l.Select(t => t.A).ToArray(); _b = l.Select(t => t.B).ToArray(); _c = l.Select(t => t.C).ToArray();
        _lo = l.Select(t => Vector3.Min(t.A, Vector3.Min(t.B, t.C))).ToArray();
        _hi = l.Select(t => Vector3.Max(t.A, Vector3.Max(t.B, t.C))).ToArray();
    }

    public int Count => _a.Length;

    public Vector3? Closest(Vector3 p, float maxDist)
    {
        float best = maxDist * maxDist; Vector3? hit = null;
        for (int i = 0; i < _a.Length; i++)
        {
            var d = Vector3.Max(Vector3.Zero, Vector3.Max(_lo[i] - p, p - _hi[i]));
            if (d.LengthSquared() >= best) continue;
            var q = Mesh.UvTransfer.Closest(p, _a[i], _b[i], _c[i]).Point;
            float e = Vector3.DistanceSquared(p, q);
            if (e < best) { best = e; hit = q; }
        }
        return hit;
    }
}
