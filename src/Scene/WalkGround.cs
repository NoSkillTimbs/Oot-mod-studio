using System.Runtime.CompilerServices;
using OotModStudio.Mods;
using OotModStudio.Import.Physics;
using OotModStudio.Workspace;

namespace OotModStudio.Scene;

/// A spot a character can stand on. <paramref name="Island"/>: which connected piece of ground it is on (-1: not
/// known); a character walks from one spot to another only on the same piece.
public sealed record WalkSpot(float X, float Y, float Z, int Island);

/// The ground of an area the game lets characters walk on (its navigation mesh, Phive/NavMesh/&lt;area&gt;; the big
/// fields are cut into tiles, Phive/StitchedNavMesh/&lt;area&gt;/X?_Z?). It is what tells a height for a point picked on
/// a map seen from above, and whether a way leads there.
public sealed class WalkGround
{
    const float Cell = 4;
    const string Ending = ".Nin_Ounce_NVN2.bphnm.zs";

    readonly record struct Triangle(float Ax, float Ay, float Az, float Bx, float By, float Bz, float Cx, float Cy, float Cz, int Island);

    readonly List<Triangle> _triangles = [];
    readonly Dictionary<(int, int), List<int>> _cells = [];

    static readonly ConditionalWeakTable<VanillaStore, Dictionary<string, WeakReference<WalkGround>>> _read = [];

    /// The ground of a scene's area; null when the game has none for it. Read once while something holds it (the big
    /// fields take a second): not for the window's own thread.
    public static WalkGround? Of(Studio studio, string scene)
    {
        if (studio.Vanilla is not { } game) return null;
        string area = AreaMaps.AreaOf(scene);
        var known = _read.GetOrCreateValue(game);
        lock (known)
        {
            if (known.TryGetValue(area, out var w) && w.TryGetTarget(out var have)) return have;
            var ground = new WalkGround();
            if (game.Read($"Phive/NavMesh/{area}{Ending}") is { } whole) ground.Add(new PhiveFile(studio.Game.Decompress(whole, "")), true);
            else
                foreach (var tile in Tiles(game, area))
                    if (game.Read(tile) is { } part) ground.Add(new PhiveFile(studio.Game.Decompress(part, "")), false);
            if (ground._triangles.Count == 0) return null;
            known[area] = new(ground);
            return ground;
        }
    }

    static IEnumerable<string> Tiles(VanillaStore game, string area) => game.Paths.Where(p => p.StartsWith($"Phive/StitchedNavMesh/{area}/", StringComparison.Ordinal) && p.EndsWith(Ending, StringComparison.Ordinal));

    void Add(PhiveFile file, bool islands)
    {
        var t = file.Tag;
        // after the mesh: its number, then where it lies in the area as a 3x4 matrix (only ever a shift; tiles are 250 m)
        bool placed = file.Tail.Length >= 52;
        float shiftX = placed ? BitConverter.ToSingle(file.Tail, 16) : 0, shiftY = placed ? BitConverter.ToSingle(file.Tail, 32) : 0, shiftZ = placed ? BitConverter.ToSingle(file.Tail, 48) : 0;
        int Item(string type) => t.Items.FindIndex(i => t.TypeName(i.Type) == type);
        int fi = Item("hkaiNavMesh::Face"), ei = Item("hkaiNavMesh::Edge"), vi = Item("hkVector4");
        if (fi < 0 || ei < 0 || vi < 0) return;
        var d = t.Data;
        int faces = t.Items[fi].Offset, count = t.Items[fi].Count, faceSize = t.SizeOf(t.Items[fi].Type);
        int edges = t.Items[ei].Offset, edgeSize = t.SizeOf(t.Items[ei].Type), vertices = t.Items[vi].Offset;
        int I(int o) => BitConverter.ToInt32(d, o);
        float F(int o) => BitConverter.ToSingle(d, o);
        var piece = new int[count];
        for (int i = 0; i < count; i++) piece[i] = i;
        int Root(int i) { while (piece[i] != i) i = piece[i] = piece[piece[i]]; return i; }
        (int First, int Count) EdgesOf(int f) => (I(faces + f * faceSize), BitConverter.ToInt16(d, faces + f * faceSize + 8));
        if (islands)
            for (int f = 0; f < count; f++)
            {
                var (first, n) = EdgesOf(f);
                for (int k = 0; k < n; k++)
                    if (I(edges + (first + k) * edgeSize + 16) is >= 0 and var other && other < count) piece[Root(f)] = Root(other);
            }
        for (int f = 0; f < count; f++)
        {
            var (first, n) = EdgesOf(f);
            (float X, float Y, float Z) Corner(int k) { int v = vertices + I(edges + (first + k) * edgeSize) * 16; return (F(v) + shiftX, F(v + 4) + shiftY, F(v + 8) + shiftZ); }
            for (int k = 1; k + 1 < n; k++)
            {
                var (a, b, c) = (Corner(0), Corner(k), Corner(k + 1));
                int at = _triangles.Count;
                _triangles.Add(new(a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z, islands ? Root(f) : -1));
                for (int x = Bin(Math.Min(a.X, Math.Min(b.X, c.X))); x <= Bin(Math.Max(a.X, Math.Max(b.X, c.X))); x++)
                    for (int z = Bin(Math.Min(a.Z, Math.Min(b.Z, c.Z))); z <= Bin(Math.Max(a.Z, Math.Max(b.Z, c.Z))); z++)
                    {
                        if (!_cells.TryGetValue((x, z), out var l)) _cells[(x, z)] = l = [];
                        l.Add(at);
                    }
            }
        }
    }

    static int Bin(float v) => (int)MathF.Floor(v / Cell);

    /// The ground nearest to a point, at most <paramref name="within"/> metres aside. With ground at several heights
    /// there (a bridge, a roof), the piece <paramref name="island"/> comes first, then the height nearest to
    /// <paramref name="y"/>.
    public WalkSpot? Near(float x, float z, float y, int island = -1, float within = 3)
    {
        WalkSpot? best = null;
        float bestCost = float.MaxValue;
        int reach = (int)MathF.Ceiling(within / Cell);
        for (int cx = Bin(x) - reach; cx <= Bin(x) + reach; cx++)
            for (int cz = Bin(z) - reach; cz <= Bin(z) + reach; cz++)
            {
                if (!_cells.TryGetValue((cx, cz), out var l)) continue;
                foreach (int i in l)
                {
                    var t = _triangles[i];
                    var (px, pz) = Closest(t, x, z);
                    float aside = MathF.Sqrt((px - x) * (px - x) + (pz - z) * (pz - z));
                    if (aside > within) continue;
                    float py = Height(t, px, pz);
                    float cost = (island >= 0 && t.Island != island ? 1000 : 0) + aside * 20 + MathF.Abs(py - y);
                    if (cost < bestCost) { bestCost = cost; best = new(px, py, pz, t.Island); }
                }
            }
        return best;
    }

    static float Height(in Triangle t, float x, float z)
    {
        float den = (t.Bz - t.Cz) * (t.Ax - t.Cx) + (t.Cx - t.Bx) * (t.Az - t.Cz);
        if (MathF.Abs(den) < 1e-9f) return (t.Ay + t.By + t.Cy) / 3;
        float a = ((t.Bz - t.Cz) * (x - t.Cx) + (t.Cx - t.Bx) * (z - t.Cz)) / den, b = ((t.Cz - t.Az) * (x - t.Cx) + (t.Ax - t.Cx) * (z - t.Cz)) / den;
        return a * t.Ay + b * t.By + (1 - a - b) * t.Cy;
    }

    /// The point of the triangle, seen from above, nearest to a point.
    static (float X, float Z) Closest(in Triangle t, float x, float z)
    {
        float s1 = Side(t.Ax, t.Az, t.Bx, t.Bz, x, z), s2 = Side(t.Bx, t.Bz, t.Cx, t.Cz, x, z), s3 = Side(t.Cx, t.Cz, t.Ax, t.Az, x, z);
        if (s1 >= 0 && s2 >= 0 && s3 >= 0 || s1 <= 0 && s2 <= 0 && s3 <= 0) return (x, z);
        var (best, far) = ((x, z), float.MaxValue);
        void Try(float ax, float az, float bx, float bz)
        {
            float dx = bx - ax, dz = bz - az, len = dx * dx + dz * dz;
            float k = len < 1e-12f ? 0 : Math.Clamp(((x - ax) * dx + (z - az) * dz) / len, 0, 1);
            float px = ax + dx * k, pz = az + dz * k, off = (px - x) * (px - x) + (pz - z) * (pz - z);
            if (off < far) { far = off; best = (px, pz); }
        }
        Try(t.Ax, t.Az, t.Bx, t.Bz); Try(t.Bx, t.Bz, t.Cx, t.Cz); Try(t.Cx, t.Cz, t.Ax, t.Az);
        return best;
    }

    static float Side(float ax, float az, float bx, float bz, float x, float z) => (bx - ax) * (z - az) - (bz - az) * (x - ax);
}
