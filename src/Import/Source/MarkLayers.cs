using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Import.Materials;

namespace OotModStudio.Import.Source;

/// Layers of small patches laid over a model's skin to draw marks on it (wrinkles, scars, dots on a
/// forehead; another for dirt and damage). Their texture is a sheet of its own ("..._decal") in which one plain grey
/// means nothing is drawn. Given the body's sheet they cover the face in coloured squares. The layer the sheet belongs to
/// gets it, with the plain grey see-through; a layer whose sheet isn't there is left out (<see cref="SourceMaterial.NoSheet"/>).
static class MarkLayers
{
    const int K = MeshData.MaxInfluences;
    /// Wrinkles the game of origin draws only with its own expressions.
    static readonly Regex Wrinkle = new("frown|siwa|miken|shock", RegexOptions.IgnoreCase);

    /// The file says it is the layer the sheet belongs to ("MI_MAIN_DECAL", not the damage's).
    static bool Named(SourceMaterial m) => Regex.IsMatch(m.Name, "(?<![a-z])decals?(?![a-z])", RegexOptions.IgnoreCase) && !Regex.IsMatch(m.Name, "damage|dmg", RegexOptions.IgnoreCase);

    /// <param name="stoodIn">the materials whose texture isn't their own: the body's sheet was taken for them</param>
    public static void Apply(SourceModel src, string? sheet, ISet<int> stoodIn)
    {
        if (src.Meshes.Count < 2 || stoodIn.Count == 0) return;
        int most = src.Meshes.Max(m => m.TriangleCount);
        var layers = src.Meshes.Where(m => stoodIn.Contains(m.Material) && m.TriangleCount > 0 && m.TriangleCount < most / 4).Select(m => (Mesh: m, Of: Islands(m))).Where(x => Named(src.Materials[x.Mesh.Material]) || x.Of.Count >= 6 && x.Of.Max(i => i.Count) <= 400).ToList();
        if (layers.Count == 0) return;
        var img = sheet == null ? null : ImageFiles.Load(sheet, out _);
        (MeshData Mesh, List<List<int>> Of)? drawn = null;
        if (img != null)
        {
            var plain = Plain(img); float Marks(MeshData m) { int hit = 0, all = 0; for (int t = 0; t < m.TriangleCount; t++) foreach (var (a, b) in Spots) { all++; if (Off(img, Uv(m, t, a, b), plain) > 0.12f) hit++; } return hit / (float)all; }
            // a mark sits whole in its patch; on a patch of another sheet it is cut off at the edge (a dirt layer
            // showed pieces of the Red Ribbon logo on his forehead)
            float Cuts(MeshData m, List<int> tris)
            {
                var edge = new Dictionary<(Vector2, Vector2), int>(); int hit = 0, all = 0;
                foreach (int t in tris) for (int z = 0; z < 3; z++) { var a = m.Uv0[m.Indices[3 * t + z]]; var b = m.Uv0[m.Indices[3 * t + (z + 1) % 3]]; var k = a.X < b.X || a.X == b.X && a.Y < b.Y ? (a, b) : (b, a); edge[k] = edge.GetValueOrDefault(k) + 1; }
                foreach (var ((a, b), c) in edge) if (c == 1) for (int i = 0; i < 8; i++) { all++; if (Off(img, Vector2.Lerp(a, b, (i + .5f) / 8), plain) > 0.12f) hit++; }
                return all == 0 ? 0 : hit / (float)all;
            }
            var best = layers.Where(l => l.Mesh.Uv0.Length == l.Mesh.VertexCount).Select(l => (l, Part: Marks(l.Mesh), Cut: l.Of.Average(i => Cuts(l.Mesh, i)), Own: Named(src.Materials[l.Mesh.Material]))).Where(x => x.Part > 0 && x.Own || x.Part > 0.05f && x.Cut < 0.12f).OrderByDescending(x => x.Own).ThenByDescending(x => x.Part * (1 - x.Cut)).FirstOrDefault();
            if (best.Part > 0)
            {
                drawn = best.l; var m = best.l.Mesh; var from = src.Materials[m.Material];
                src.Materials.Add(new SourceMaterial { Name = from.Name + "_marks", EmbeddedAlbedo = Cut(img, plain), FileTransparency = Preview.Transparency.CutOut, FileCutoff = 0.5f }); m.Material = src.Materials.Count - 1;
                var off = new HashSet<int>(best.l.Of.Where(i => OnWrinkles(src, m, i) || !best.Own && Cuts(m, i) > 0.3f).SelectMany(i => i));
                if (off.Count > 0 && off.Count < m.TriangleCount) m.Indices = [.. Enumerable.Range(0, m.TriangleCount).Where(t => !off.Contains(t)).SelectMany(t => new[] { m.Indices[3 * t], m.Indices[3 * t + 1], m.Indices[3 * t + 2] })];
            }
        }
        foreach (var (m, _) in layers.Where(l => l.Mesh != drawn?.Mesh))
        {
            var from = src.Materials[m.Material];
            src.Materials.Add(new SourceMaterial { Name = from.Name + "_nosheet", AlbedoFile = from.AlbedoFile, OpacityFile = from.OpacityFile, FileTransparency = from.FileTransparency, NoSheet = true }); m.Material = src.Materials.Count - 1;
        }
    }

    static readonly (float, float)[] Spots = [(1 / 3f, 1 / 3f), (.6f, .2f), (.2f, .6f), (.2f, .2f), (.45f, .45f), (.05f, .45f), (.45f, .05f)];

    static Vector2 Uv(MeshData m, int t, float a, float b) => m.Uv0.Length == 0 ? default : m.Uv0[m.Indices[3 * t]] * (1 - a - b) + m.Uv0[m.Indices[3 * t + 1]] * a + m.Uv0[m.Indices[3 * t + 2]] * b;

    static float Off(RgbaImage i, Vector2 uv, Vector3 plain)
    {
        int x = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * i.W), 0, i.W - 1), y = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * i.H), 0, i.H - 1), p = 4 * (y * i.W + x);
        return Apart(i.Rgba, p, plain);
    }

    static float Apart(byte[] d, int p, Vector3 plain) => MathF.Max(MathF.Abs(d[p] / 255f - plain.X), MathF.Max(MathF.Abs(d[p + 1] / 255f - plain.Y), MathF.Abs(d[p + 2] / 255f - plain.Z)));

    /// The colour most of the sheet has.
    static Vector3 Plain(RgbaImage i)
    {
        var n = new Dictionary<int, int>(); for (int p = 0; p + 3 < i.Rgba.Length; p += 4 * 37) { int c = i.Rgba[p] << 16 | i.Rgba[p + 1] << 8 | i.Rgba[p + 2]; n[c] = n.GetValueOrDefault(c) + 1; }
        int top = n.MaxBy(x => x.Value).Key; return new Vector3(top >> 16 & 255, top >> 8 & 255, top & 255) / 255f;
    }

    /// The sheet as it looks on skin: it multiplies what is under it, its plain colour leaving that as it is.
    static (int, int, byte[]) Cut(RgbaImage i, Vector3 plain)
    {
        var d = new byte[i.Rgba.Length]; Vector3 skin = new(.95f, .82f, .72f); var by = skin / Vector3.Max(plain, new(.1f));
        for (int p = 0; p + 3 < d.Length; p += 4)
        {
            d[p] = (byte)Math.Clamp(i.Rgba[p] * by.X, 0, 255); d[p + 1] = (byte)Math.Clamp(i.Rgba[p + 1] * by.Y, 0, 255); d[p + 2] = (byte)Math.Clamp(i.Rgba[p + 2] * by.Z, 0, 255);
            d[p + 3] = (byte)Math.Clamp(Apart(i.Rgba, p, plain) * 4 * 255, 0, 255);
        }
        return (i.W, i.H, d);
    }

    static bool OnWrinkles(SourceModel src, MeshData m, List<int> tris)
    {
        float all = 0, on = 0;
        foreach (int t in tris) for (int z = 0; z < 3; z++) for (int k = 0; k < K; k++) { int p = (int)m.Indices[3 * t + z] * K + k; if (p >= m.Weights.Length || m.Weights[p] <= 0) continue; all += m.Weights[p]; if (m.BoneIndices[p] is >= 0 and var b && b < src.Bones.Count && Wrinkle.IsMatch(src.Bones[b].Name)) on += m.Weights[p]; }
        return all > 0 && on > 0.9f * all;
    }

    /// The triangles of each piece of the mesh that hangs together.
    internal static List<List<int>> Islands(MeshData m)
    {
        var at = new Dictionary<Vector3, int>(); var id = m.Positions.Select(p => at.TryGetValue(p, out int i) ? i : at[p] = at.Count).ToArray();
        var up = Enumerable.Range(0, at.Count).ToArray(); int Root(int a) { while (up[a] != a) a = up[a] = up[up[a]]; return a; }
        for (int t = 0; t < m.TriangleCount; t++) { int a = Root(id[m.Indices[3 * t]]); for (int z = 1; z < 3; z++) { int b = Root(id[m.Indices[3 * t + z]]); if (a != b) up[b] = a; } }
        return Enumerable.Range(0, m.TriangleCount).GroupBy(t => Root(id[m.Indices[3 * t]])).Select(g => g.ToList()).ToList();
    }
}
