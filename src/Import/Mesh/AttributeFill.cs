using System.Numerics;
using OotModStudio.Import.Write;

namespace OotModStudio.Import.Mesh;

/// Fills the per-vertex data an imported part lacks (second UV set, colour masks, bake data) from the game: the
/// nearest vertex of the game parts that use the material the part borrows in the build. Runs once per part, right
/// after fitting and before any reduction, so every later step sees complete data.
public static class AttributeFill
{
    /// Distance above which a copied value is reported as a poor match (metres).
    public const float FarDistance = 0.03f;

    public sealed record Report(string Mesh, int Filled, int Far, float MaxDistance, IReadOnlyList<string> Attributes);

    /// Fills what <paramref name="m"/> lacks from <paramref name="parts"/> (the game parts of its borrowed material);
    /// falls back to <paramref name="allParts"/> when those have none of the needed data. Attributes that already exist
    /// (from the file, or the source character's own game data) are never overwritten. Returns null when nothing was needed.
    /// <param name="nearFor">optional: the search over a list of game parts, built once and shared between parts
    /// that borrow the same material (it is given the list this call searches)</param>
    /// <param name="pictureOnSecond">the borrowed material reads its picture through the second UVs
    /// (<see cref="Materials.GameMaterial.PictureOnSecondUvs"/>): the part's own first ones go there too</param>
    public static Report? FillFromGame(MeshData m, IReadOnlyList<MeshData> parts, IReadOnlyList<MeshData> allParts,
                                       Func<IReadOnlyList<MeshData>, NearestVertex>? nearFor = null, bool pictureOnSecond = false)
    {
        if (pictureOnSecond && m.Uv0.Length == m.VertexCount) { m.Uv1 = [.. m.Uv0]; m.Origins["_u1"] = AttributeOrigin.Source; }
        var src = parts.Count > 0 ? parts : allParts;
        bool needU1 = m.Uv1 == null && src.Any(p => p.Uv1 != null);
        bool needC = m.Colors == null && src.Any(p => p.Colors != null);
        var needX = src.SelectMany(p => p.Extra.Keys).Distinct(StringComparer.Ordinal).Where(k => !m.Extra.ContainsKey(k)).ToList();
        if (!needU1 && !needC && needX.Count == 0) return null;

        var near = nearFor?.Invoke(src) ?? new NearestVertex(src);
        int n = m.VertexCount;
        var u1 = needU1 ? new Vector2[n] : null;
        var c0 = needC ? new Vector4[n] : null;
        var xs = needX.ToDictionary(k => k, _ => new Vector4[n], StringComparer.Ordinal);
        var xList = xs.ToList();
        // each vertex is independent (the search only reads): split over the cores; the count and the maximum don't
        // depend on the order the vertices are done in
        int far = 0; float maxD = 0;
        var gate = new object();
        var pos = m.Positions;
        Parallel.For(0, n, () => (Far: 0, Max: 0f), (v, _, acc) =>
        {
            var (pm, i, d2) = near.Find(pos[v]);
            if (i < 0) return acc;
            float d = MathF.Sqrt(d2);
            if (d > FarDistance) acc.Far++;
            if (d > acc.Max) acc.Max = d;
            if (u1 != null) u1[v] = pm!.Uv1 is { } pu ? pu[i] : pm.Uv0.Length > i ? pm.Uv0[i] : default;
            if (c0 != null) c0[v] = pm!.Colors is { } pc ? pc[i] : Vector4.One;
            foreach (var (k, arr) in xList) arr[v] = pm!.Extra.TryGetValue(k, out var a) && a.Length > i ? a[i] : Vector4.Zero;
            return acc;
        }, acc => { lock (gate) { far += acc.Far; if (acc.Max > maxD) maxD = acc.Max; } });
        var filled = new List<string>();
        if (u1 != null) { m.Uv1 = u1; m.Origins["_u1"] = AttributeOrigin.Game; filled.Add("second UVs"); }
        if (c0 != null) { m.Colors = c0; m.Origins["_c0"] = AttributeOrigin.Game; filled.Add("colour masks"); }
        foreach (var (k, arr) in xs) { m.Extra[k] = arr; m.Origins[k] = AttributeOrigin.Game; filled.Add(k); }
        return new Report(m.Name, n, far, maxD, filled);
    }

    /// Nearest vertex among several meshes: a uniform grid searched in growing rings (up to 12 cells out), then, when
    /// nothing is that close, the whole set, so it always returns a vertex whenever the meshes have any.
    /// Ties go to the vertex met first: rings outward, cells in x/y/z order, vertices in mesh order; past the rings, the
    /// first vertex in mesh order. Thread-safe once built (Find only reads).
    ///
    /// (The cells are a dense array over the vertices' bounds and only the cells of each ring's shell are visited; the
    /// whole-set search is a k-d tree. Both give exactly the vertex the plain ring-by-ring cube scan and the plain
    /// full scan gave; ImportSpeedTests compares them on game models.)
    public sealed class NearestVertex
    {
        const float Cell = 0.02f;
        const int Rings = 12;
        const long MaxDenseCells = 16_000_000;

        readonly MeshData[] _meshOf;      // by vertex in mesh order
        readonly int[] _indexOf;
        readonly Vector3[] _posOf;
        // the grid: vertices sorted by cell (mesh order within a cell); a cell's vertices are _cellStart[c].._cellStart[c+1]
        readonly int _x0, _y0, _z0, _nx, _ny, _nz;
        readonly int[]? _cellStart;
        readonly Dictionary<(int, int, int), (int Start, int Count)>? _sparse;   // when the bounds are too big for an array
        readonly int[] _byCell;           // vertex numbers (mesh order) in cell order
        readonly Vector3[] _byCellPos;
        // the k-d tree over all vertices (built on first use: only far-away queries need it)
        KdNode[]? _kd;
        int[]? _kdOrder;
        readonly object _kdGate = new();

        public NearestVertex(IReadOnlyList<MeshData> meshes)
        {
            int total = 0;
            foreach (var md in meshes) total += md.VertexCount;
            _meshOf = new MeshData[total]; _indexOf = new int[total]; _posOf = new Vector3[total];
            var keys = new (int X, int Y, int Z)[total];
            int t = 0;
            int x0 = int.MaxValue, y0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue, z1 = int.MinValue;
            foreach (var md in meshes)
                for (int i = 0; i < md.VertexCount; i++, t++)
                {
                    var p = md.Positions[i];
                    _meshOf[t] = md; _indexOf[t] = i; _posOf[t] = p;
                    var k = keys[t] = Key(p);
                    if (k.X < x0) x0 = k.X; if (k.Y < y0) y0 = k.Y; if (k.Z < z0) z0 = k.Z;
                    if (k.X > x1) x1 = k.X; if (k.Y > y1) y1 = k.Y; if (k.Z > z1) z1 = k.Z;
                }
            _byCell = new int[total]; _byCellPos = new Vector3[total];
            if (total == 0) { _cellStart = [0]; return; }
            long cells = (long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1);
            _x0 = x0; _y0 = y0; _z0 = z0; _nx = x1 - x0 + 1; _ny = y1 - y0 + 1; _nz = z1 - z0 + 1;
            if (cells <= MaxDenseCells && (long)x1 - x0 < int.MaxValue / 4)
            {
                // counting sort by cell: stable, so a cell keeps its vertices in mesh order
                var start = new int[cells + 1];
                var cellOf = new int[total];
                for (int v = 0; v < total; v++) { int c = cellOf[v] = Flat(keys[v].X, keys[v].Y, keys[v].Z); start[c + 1]++; }
                for (long c = 0; c < cells; c++) start[c + 1] += start[c];
                var fill = new int[cells];
                for (int v = 0; v < total; v++) { int c = cellOf[v]; int at = start[c] + fill[c]++; _byCell[at] = v; _byCellPos[at] = _posOf[v]; }
                _cellStart = start;
            }
            else
            {
                var lists = new Dictionary<(int, int, int), List<int>>();
                for (int v = 0; v < total; v++)
                {
                    if (!lists.TryGetValue(keys[v], out var l)) lists[keys[v]] = l = [];
                    l.Add(v);
                }
                _sparse = new(lists.Count);
                int at = 0;
                foreach (var (k, l) in lists)
                {
                    _sparse[k] = (at, l.Count);
                    foreach (int v in l) { _byCell[at] = v; _byCellPos[at] = _posOf[v]; at++; }
                }
            }
        }

        public int Count => _posOf.Length;
        static (int X, int Y, int Z) Key(Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));
        int Flat(int x, int y, int z) => ((x - _x0) * _ny + (y - _y0)) * _nz + (z - _z0);

        public (MeshData? Mesh, int Index, float DistanceSquared) Find(Vector3 p)
        {
            if (_posOf.Length == 0) return (null, -1, float.MaxValue);
            var (x, y, z) = Key(p);
            int bv = -1; float bd = float.MaxValue;
            int x1 = _x0 + _nx - 1, y1 = _y0 + _ny - 1, z1 = _z0 + _nz - 1;
            for (int r = 0; r <= Rings; r++)
            {
                // the shell of ring r in x, then y, then z order; cells outside the bounds are empty and skipped
                int dxa = Math.Max(-r, _x0 - x), dxb = Math.Min(r, x1 - x);
                int dya = Math.Max(-r, _y0 - y), dyb = Math.Min(r, y1 - y);
                int dza = Math.Max(-r, _z0 - z), dzb = Math.Min(r, z1 - z);
                for (int dx = dxa; dx <= dxb; dx++)
                    for (int dy = dya; dy <= dyb; dy++)
                    {
                        if (dx == -r || dx == r || dy == -r || dy == r)
                            for (int dz = dza; dz <= dzb; dz++) Scan(x + dx, y + dy, z + dz, p, ref bv, ref bd);
                        else
                        {
                            if (dza == -r && dza <= dzb) Scan(x + dx, y + dy, z - r, p, ref bv, ref bd);
                            if (r != 0 && dzb == r && dza <= dzb) Scan(x + dx, y + dy, z + r, p, ref bv, ref bd);
                        }
                    }
                // a hit in ring r is exact once the next ring can't be closer
                if (bv >= 0 && MathF.Sqrt(bd) <= r * Cell) return (_meshOf[bv], _indexOf[bv], bd);
            }
            if (bv >= 0) return (_meshOf[bv], _indexOf[bv], bd);
            var (v, d) = NearestOfAll(p);
            return v < 0 ? (null, -1, float.MaxValue) : (_meshOf[v], _indexOf[v], d);
        }

        void Scan(int cx, int cy, int cz, Vector3 p, ref int bv, ref float bd)
        {
            int s, e;
            if (_cellStart != null) { int c = Flat(cx, cy, cz); s = _cellStart[c]; e = _cellStart[c + 1]; }
            else if (_sparse!.TryGetValue((cx, cy, cz), out var se)) { s = se.Start; e = se.Start + se.Count; }
            else return;
            for (int j = s; j < e; j++)
            {
                float d = Vector3.DistanceSquared(p, _byCellPos[j]);
                if (d < bd) { bd = d; bv = _byCell[j]; }
            }
        }

        // ------------------------------------------------------------------ the whole set: a k-d tree

        struct KdNode { public int Start, End, Axis, Left, Right; public float Split; }
        const int LeafSize = 16;

        /// The nearest vertex of all, ties to the first in mesh order: what scanning every vertex in order, keeping
        /// only strictly closer ones, returns.
        (int Vertex, float D2) NearestOfAll(Vector3 p)
        {
            if (_kd == null) lock (_kdGate) if (_kd == null) BuildKd();
            int bv = -1; float bd = float.MaxValue;
            Search(0, p, ref bv, ref bd);
            return (bv, bd);
        }

        void BuildKd()
        {
            var order = Enumerable.Range(0, _posOf.Length).ToArray();
            var nodes = new List<KdNode>();
            Build(order, 0, order.Length, nodes);
            _kdOrder = order;
            _kd = nodes.ToArray();
        }

        int Build(int[] order, int s, int e, List<KdNode> nodes)
        {
            int me = nodes.Count;
            nodes.Add(default);
            if (e - s <= LeafSize) { nodes[me] = new KdNode { Start = s, End = e, Axis = -1, Left = -1, Right = -1 }; return me; }
            var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
            for (int j = s; j < e; j++) { lo = Vector3.Min(lo, _posOf[order[j]]); hi = Vector3.Max(hi, _posOf[order[j]]); }
            var ext = hi - lo;
            int axis = ext.X >= ext.Y && ext.X >= ext.Z ? 0 : ext.Y >= ext.Z ? 1 : 2;
            Array.Sort(order, s, e - s, Comparer<int>.Create((a, b) => Axis(_posOf[a], axis).CompareTo(Axis(_posOf[b], axis))));
            int mid = (s + e) / 2;
            float split = Axis(_posOf[order[mid]], axis);
            // left: [s, mid) all <= split; right: [mid, e) all >= split
            int left = Build(order, s, mid, nodes), right = Build(order, mid, e, nodes);
            nodes[me] = new KdNode { Start = s, End = e, Axis = axis, Split = split, Left = left, Right = right };
            return me;
        }

        static float Axis(Vector3 v, int a) => a == 0 ? v.X : a == 1 ? v.Y : v.Z;

        void Search(int ni, Vector3 p, ref int bv, ref float bd)
        {
            var node = _kd![ni];
            if (node.Axis < 0)
            {
                for (int j = node.Start; j < node.End; j++)
                {
                    int v = _kdOrder![j];
                    float d = Vector3.DistanceSquared(p, _posOf[v]);
                    if (d < bd || (d == bd && v < bv)) { bd = d; bv = v; }
                }
                return;
            }
            float diff = Axis(p, node.Axis) - node.Split;
            int near = diff <= 0 ? node.Left : node.Right, far = diff <= 0 ? node.Right : node.Left;
            Search(near, p, ref bv, ref bd);
            // the far side's vertices are at least |diff| away along the axis; equal distances still count (ties)
            if (diff * diff <= bd) Search(far, p, ref bv, ref bd);
        }
    }
}
