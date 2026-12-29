using System.Numerics;
using OotModStudio.Import.Mesh;

namespace OotModStudio.Import.Materials;

/// Is a part laid out as the made-from character's, so that her pictures land where they belong? An export of the game's
/// model that was edited, sculpted or cut keeps the edges of her layout; one meshed anew lies on her surface with her UVs
/// there. Another model that only borrows from her has neither, whatever its materials are called.
public static class MadeFromLayout
{
    /// The share of a part's edges that must be edges of hers in the picture.
    /// (Measured per part: exports of five characters 100 %, meshed anew 100 % in place; other models 1 % and 3 % at most.)
    public const double Edges = 0.3;
    /// Or the share of its corners that must lie on her with her UVs there.
    public const double Places = 0.5;

    const int Grid = 1024;
    const float Near = 0.005f, NearUv = 0.02f;   // half a centimetre off: smoothed

    /// The names of the parts that aren't laid out as hers. <paramref name="hers"/>: her game parts with their materials.
    public static HashSet<string> Differs(SourceModel src, FittedModel fit, IReadOnlyList<GameMaterial> madeFrom, IReadOnlyList<(string Material, MeshData Mesh)> hers)
    {
        var res = new HashSet<string>(StringComparer.Ordinal); var by = new Dictionary<string, Hers>(StringComparer.Ordinal);
        foreach (var m in fit.Meshes)
        {
            if (fit.Materials.Count == 0) break;
            var sm = fit.Materials[Math.Clamp(m.Material, 0, fit.Materials.Count - 1)];
            if (MaterialResolver.MatchMadeFrom(sm.Name, [m.Name], madeFrom, sm.FileTransparency).Material is not { } made) continue;
            // every part of hers painted with that picture: her upper lid has a material of its own on the face's
            if (!by.TryGetValue(made.Name, out var her))
                by[made.Name] = her = new Hers([.. hers.Where(h => h.Material == made.Name || made.Albedo != null && madeFrom.FirstOrDefault(x => x.Name == h.Material)?.Albedo == made.Albedo).Select(h => h.Mesh)]);
            // where the file has it: the fit moved the part to another body
            var at = src.Meshes.FirstOrDefault(s => s.Name == m.Name && s.VertexCount == m.VertexCount) ?? m;
            if (!her.Has(m, at.Positions)) res.Add(m.Name);
        }
        return res;
    }

    /// The same for one part.
    public static bool Same(MeshData part, IReadOnlyList<MeshData> hers) => new Hers(hers).Has(part, part.Positions);

    /// (edges, places) as shares, for one part.
    internal static (double Edges, double Places) Measure(MeshData part, IReadOnlyList<MeshData> hers) { var h = new Hers(hers); return (h.EdgeShare(part), h.PlaceShare(part, part.Positions)); }

    sealed class Hers
    {
        readonly HashSet<long> _edges = []; readonly UvTransfer.TriangleGrid? _near;

        public Hers(IReadOnlyList<MeshData> meshes)
        {
            var laid = meshes.Where(m => m.VertexCount > 0 && m.Uv0.Length == m.VertexCount).ToList();
            foreach (var m in laid) foreach (var (a, b) in EdgesOf(m)) { var (x, y) = (Cell(m.Uv0[a]), Cell(m.Uv0[b])); _edges.Add(Key(x, y)); _edges.Add(Key(y, x)); }
            if (laid.Count > 0) _near = new UvTransfer.TriangleGrid(laid);
        }

        public bool Has(MeshData part, Vector3[] at) => _near != null && part.Uv0.Length == part.VertexCount && part.VertexCount > 0 && (EdgeShare(part) >= Edges || PlaceShare(part, at) >= Places);

        public double EdgeShare(MeshData part)
        {
            if (part.Uv0.Length != part.VertexCount) return 0;
            int all = 0, same = 0;
            foreach (var (a, b) in EdgesOf(part))
            {
                all++; bool hit = false;
                // a rounded UV may fall into the cell beside hers
                foreach (var x in Around(part.Uv0[a])) { foreach (var y in Around(part.Uv0[b])) if (_edges.Contains(Key(x, y))) { hit = true; break; } if (hit) break; }
                if (hit) same++;
            }
            return all == 0 ? 0 : same / (double)all;
        }

        public double PlaceShare(MeshData part, Vector3[] at)
        {
            if (_near == null || part.Uv0.Length != at.Length) return 0;
            int all = 0, same = 0;
            for (int v = 0; v < at.Length; v += Math.Max(1, at.Length / 1000))
            {
                all++;
                if (_near.Nearest(at[v], part.Uv0[v], Near) is { } h && Vector2.Distance(h.Uv, part.Uv0[v]) <= NearUv) same++;
            }
            return all == 0 ? 0 : same / (double)all;
        }

        /// The part's edges; one whose ends share a cell says nothing.
        static IEnumerable<(uint A, uint B)> EdgesOf(MeshData m)
        {
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
                for (int e = 0; e < 3; e++)
                {
                    uint a = m.Indices[t + e], b = m.Indices[t + (e + 1) % 3];
                    if (Cell(m.Uv0[a]) != Cell(m.Uv0[b])) yield return (a, b);
                }
        }

        // a picture repeats: a UV beyond its edge is the one inside
        static int Of(float f) => (int)MathF.Floor((f - MathF.Floor(f)) * Grid) & (Grid - 1);
        static int Cell(Vector2 u) => Of(u.X) * Grid + Of(u.Y);
        static long Key(int a, int b) => (long)a << 32 | (uint)b;
        /// The cells within half a cell of the UV: one, two or four.
        static IEnumerable<int> Around(Vector2 u)
        {
            const float h = 0.5f / Grid; int x0 = Of(u.X - h), x1 = Of(u.X + h), y0 = Of(u.Y - h), y1 = Of(u.Y + h);
            yield return x0 * Grid + y0; if (y1 != y0) yield return x0 * Grid + y1;
            if (x1 != x0) { yield return x1 * Grid + y0; if (y1 != y0) yield return x1 * Grid + y1; }
        }
    }
}
