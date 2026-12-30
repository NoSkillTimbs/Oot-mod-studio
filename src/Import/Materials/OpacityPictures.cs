using System.Numerics;
using System.Text.RegularExpressions;

namespace OotModStudio.Import.Materials;

/// Some games keep the holes of a picture in a second, grey one beside it ("X_Hair_A" for the colours "X_Hair_C"), and the
/// colours are solid everywhere: hair is then a stack of blunt cards, and a brow a bar. The grey picture becomes the colours'
/// alpha before anything is decided by it.
public static class OpacityPictures
{
    /// The colours' own word and the holes'. Only pairs seen in a download, where the material's file names the second one.
    static readonly (string Colours, string Holes)[] Words = [("c", "a"), ("abd", "alp")];
    /// Less of the surface than this hidden: the part wears the sheet where it is solid.
    const float Least = 0.005f;
    /// Where such a picture is cut; hair of many layers has its own (<see cref="StrandCut"/>). The engine these come from cuts at a
    /// third where a material says nothing: at half, the thin ends of the strands are gone.
    public const float Cut = 1 / 3f;

    /// What a picture of holes does to the parts that wear it. <paramref name="Seen"/>: some of it lies on them.
    public readonly record struct Use(string File, bool Seen);

    static (string Stem, string Word) Split(string name) => Regex.Match(name, @"^(.+)_([A-Za-z]+)$") is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Value.ToLowerInvariant()) : (name, "");
    static bool Pair(string colours, string holes) => Words.Contains((colours, holes));

    /// The picture <paramref name="holes"/> goes with these colours (names without extension): the same piece of the figure. An outfit
    /// that repaints a piece keeps the first one's holes, so its numbers may differ ("X_04_Coat_C", "X_00_Coat_A").
    public static bool Belongs(string colours, string holes)
    {
        var (a, b) = (Split(colours), Split(holes)); static string Piece(string s) => Regex.Replace(s, @"\d+", "#");
        return Pair(a.Word, b.Word) && Piece(a.Stem).Equals(Piece(b.Stem), StringComparison.OrdinalIgnoreCase);
    }

    /// The picture of holes that lies beside the colours under the same name.
    public static string? Beside(string colours)
    {
        var (stem, word) = Split(Path.GetFileNameWithoutExtension(colours));
        foreach (var w in Words.Where(w => w.Colours == word))
            foreach (var f in new[] { w.Holes.ToUpperInvariant(), w.Holes }.OrderBy(h => char.IsUpper(h[0]) != char.IsUpper(Path.GetFileNameWithoutExtension(colours)[stem.Length + 1])).SelectMany(h => ImageFiles.Extensions.Prepend(Path.GetExtension(colours)).Select(e => Path.Combine(Path.GetDirectoryName(colours)!, $"{stem}_{h}{e}")))) if (File.Exists(f)) return f;
        return null;
    }

    /// A picture of a family that keeps its holes apart, packed in the format that turns black texels clear (DXT1): those are
    /// no holes. Read as such, seams and dark folds of the clothes were cut away.
    public static bool PackedSolid(string colours)
    {
        if (Split(Path.GetFileNameWithoutExtension(colours)).Word != Words[0].Colours || !File.Exists(colours)) return false;
        try { using var f = File.OpenRead(colours); var head = new byte[148]; int n = f.ReadAtLeast(head, head.Length, false); return ImageFiles.DdsColourSpace(head[..n])?.Format is "DXT1" or "DXGI 71" or "DXGI 72"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// The colours with the holes as their alpha, as sharp as the finer of the two. <paramref name="holes"/> must be what its name says: grey,
    /// of the same shape, and with something left of the parts; else the colours stay as they are, and the reason is given.
    public static (RgbaImage Colours, Use? Use, string? Not) Apply(RgbaImage colours, string file, RgbaImage? holes, IReadOnlyList<MeshData> parts)
    {
        string name = Path.GetFileName(file); (RgbaImage, Use?, string?) Not(string why) => (colours, null, $"{name} isn't used as its transparency ({why})");
        if (holes == null) return Not("it couldn't be read");
        if ((long)colours.W * holes.H != (long)colours.H * holes.W) return Not("it has another shape than the colours");
        int tinted = 0; for (int i = 0; i + 3 < holes.Rgba.Length; i += 4) if (Math.Abs(holes.Rgba[i] - holes.Rgba[i + 1]) > 12 || Math.Abs(holes.Rgba[i] - holes.Rgba[i + 2]) > 12) tinted++;
        if (tinted > holes.W * holes.H / 100) return Not("it has colours");
        var (w, h) = holes.W > colours.W ? (holes.W, holes.H) : (colours.W, colours.H); var o = new byte[w * h * 4]; bool same = holes.W == colours.W;
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                if (same) { for (int c = 0; c < 3; c++) o[i + c] = colours.Rgba[i + c]; o[i + 3] = holes.Rgba[i]; continue; }
                float u = (x + 0.5f) / w, v = (y + 0.5f) / h; for (int c = 0; c < 3; c++) o[i + c] = (byte)MathF.Round(FileShading.At(colours, u, v, c)); o[i + 3] = (byte)MathF.Round(FileShading.At(holes, u, v, 0));
            }
        });
        var clear = new RgbaImage(w, h, o); float gone = Hidden(holes, parts);
        if (gone > 0.98f) return Not("nothing of the part would be left");
        return gone < Least ? (colours, new Use(name, false), null) : (clear, new Use(name, true), null);
    }

    /// The share of the parts' surface under the clear places. Looked at closely: a brow is cards with one thin hair on each, and
    /// a few places per triangle all miss it.
    static float Hidden(RgbaImage holes, IReadOnlyList<MeshData> parts)
    {
        const int K = 12; double gone = 0, all = 0;
        foreach (var m in parts.Where(m => m.Uv0.Length == m.VertexCount))
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                uint a = m.Indices[t], b = m.Indices[t + 1], c = m.Indices[t + 2]; float area = Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]).Length(); int clear = 0, n = 0;
                for (int i = 0; i < K; i++)
                    for (int j = 0; j < K - i; j++, n++)
                    {
                        float u = (i + 1 / 3f) / K, v = (j + 1 / 3f) / K; var uv = m.Uv0[a] * (1 - u - v) + m.Uv0[b] * u + m.Uv0[c] * v; if (!float.IsFinite(uv.X + uv.Y)) continue;
                        if (holes.Rgba[StrandCut.Texel(holes, uv)] < 255 * Cut) clear++;
                    }
                gone += (double)area * clear / n; all += area;
            }
        return all > 0 ? (float)(gone / all) : 0;
    }
}
