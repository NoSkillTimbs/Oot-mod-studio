using System.Numerics;
using OotModStudio.Import.Materials;

namespace OotModStudio.Import.Face;

/// The face transplant's colours: what the import's face looks like (skin, lips, iris, white of the eye, brows/hair),
/// sampled from its own images at its own UVs, and the donor's textures repainted toward those colours. A pixel is
/// moved by how near it is to each of the donor's reference colours (soft: a skin pixel takes the skin change, a lip
/// pixel the lip change, shading in between keeps its light and dark), so the donor's painted detail stays.
public static class FaceTransplantColour
{
    /// The image a material shows (its file image, its embedded image or its game texture), or null.
    public static RgbaImage? ImageOf(SourceMaterial m, Func<string, RgbaImage?> game)
    {
        if (m.EmbeddedAlbedo is { } e) return new RgbaImage(e.W, e.H, e.Rgba);
        if (m.GameTexture != null) return game(m.GameTexture);
        if (m.AlbedoFile != null) return ImageFiles.Load(m.AlbedoFile, out _);
        return null;
    }

    /// A pixel at a UV (repeating), 0..1 per channel; <paramref name="flipV"/>: V counts up from the image's bottom.
    public static Vector4 Texel(RgbaImage img, Vector2 uv, bool flipV)
    {
        float u = uv.X - MathF.Floor(uv.X), v = uv.Y - MathF.Floor(uv.Y);
        if (flipV) v = 1 - v;
        int x = Math.Clamp((int)(u * img.W), 0, img.W - 1), y = Math.Clamp((int)(v * img.H), 0, img.H - 1);
        int o = (y * img.W + x) * 4;
        return new Vector4(img.Rgba[o], img.Rgba[o + 1], img.Rgba[o + 2], img.Rgba[o + 3]) / 255f;
    }

    /// Colours of vertices (by part, vertex) through their parts' materials: the image times the base colour, or the
    /// base colour alone. Which way V runs isn't known for every file: the reading whose <paramref name="uniform"/>
    /// samples (a patch of cheek) vary least is used for all.
    public sealed class Sampler(IReadOnlyList<MeshData> parts, IReadOnlyList<SourceMaterial> materials, Func<string, RgbaImage?> game)
    {
        readonly Dictionary<int, RgbaImage?> _img = [];
        public bool FlipV;

        RgbaImage? Img(int mat) => mat < 0 || mat >= materials.Count ? null : _img.TryGetValue(mat, out var i) ? i : _img[mat] = ImageOf(materials[mat], game);

        public Vector3 At(PartVertex pv)
        {
            var m = parts[pv.Part];
            var tint = m.Material >= 0 && m.Material < materials.Count ? materials[m.Material].BaseColor : Vector4.One;
            var img = Img(m.Material);
            var c = img != null && pv.Vertex < m.Uv0.Length ? Texel(img, m.Uv0[pv.Vertex], FlipV) : Vector4.One;
            return new Vector3(c.X * tint.X, c.Y * tint.Y, c.Z * tint.Z);
        }

        public void ChooseV(IReadOnlyList<PartVertex> uniform)
        {
            if (uniform.Count < 4) return;
            FlipV = false; float a = Spread(uniform.Select(At));
            FlipV = true; float b = Spread(uniform.Select(At));
            FlipV = b < a;
        }
    }

    public static float Spread(IEnumerable<Vector3> cs)
    {
        var l = cs.ToList();
        if (l.Count == 0) return 0;
        var mean = l.Aggregate(Vector3.Zero, (a, c) => a + c) / l.Count;
        return l.Average(c => Vector3.DistanceSquared(c, mean));
    }

    public static Vector3? Median(IEnumerable<Vector3> cs)
    {
        var l = cs.ToList();
        if (l.Count == 0) return null;
        float M(Func<Vector3, float> f) { var s = l.Select(f).OrderBy(x => x).ToList(); return s[s.Count / 2]; }
        return new Vector3(M(c => c.X), M(c => c.Y), M(c => c.Z));
    }

    public static float Saturation(Vector3 c)
    {
        float mx = MathF.Max(c.X, MathF.Max(c.Y, c.Z)), mn = MathF.Min(c.X, MathF.Min(c.Y, c.Z));
        return mx <= 1e-4f ? 0 : (mx - mn) / mx;
    }

    /// The most coloured share of the samples (an iris among white and black), as one colour.
    public static Vector3? Vivid(IEnumerable<Vector3> cs, float share = 0.3f)
    {
        var l = cs.OrderByDescending(Saturation).ToList();
        return l.Count == 0 ? null : Median(l.Take(Math.Max(1, (int)(l.Count * share))));
    }

    /// The white of an eye: light, nearly grey samples (null: none).
    public static Vector3? Sclera(IEnumerable<Vector3> cs) => Median(cs.Where(c => Saturation(c) < 0.18f && MathF.Max(c.X, MathF.Max(c.Y, c.Z)) > 0.6f));

    /// Opaque pixels of an image, as one colour (a brow or lash card).
    public static Vector3? Opaque(RgbaImage img)
    {
        var l = new List<Vector3>();
        for (int i = 0; i < img.W * img.H; i += 7)
            if (img.Rgba[i * 4 + 3] > 160) l.Add(new Vector3(img.Rgba[i * 4], img.Rgba[i * 4 + 1], img.Rgba[i * 4 + 2]) / 255f);
        return Median(l);
    }

    /// Each pixel moved by the colour changes of the references it is near (soft by <paramref name="width"/>), as a
    /// per-channel ratio so its shading stays; alpha kept.
    public static RgbaImage Repaint(RgbaImage src, IReadOnlyList<(Vector3 From, Vector3 To)> refs, float width = 0.18f)
    {
        var o = (byte[])src.Rgba.Clone();
        // each reference colour goes exactly onto its target, the texture's detail around it kept as an offset (scaled
        // by the change of brightness, held to 0.5-1.5): a plain per-channel ratio burnt a dark donor's skin to white
        static float Lum(Vector3 c) => 0.3f * c.X + 0.59f * c.Y + 0.11f * c.Z;
        var gain = refs.Select(r => Math.Clamp(Lum(r.To) / Math.Max(0.03f, Lum(r.From)), 0.5f, 1.5f)).ToArray();
        float inv = 1 / (width * width);
        for (int i = 0; i < src.W * src.H; i++)
        {
            var c = new Vector3(src.Rgba[i * 4], src.Rgba[i * 4 + 1], src.Rgba[i * 4 + 2]) / 255f;
            float ws = 0; var f = Vector3.Zero;
            for (int k = 0; k < refs.Count; k++)
            {
                float w = MathF.Exp(-Vector3.DistanceSquared(c, refs[k].From) * inv) + 1e-6f;
                ws += w; f += w * (refs[k].To + (c - refs[k].From) * gain[k]);
            }
            var n = Vector3.Clamp(f / ws, Vector3.Zero, Vector3.One) * 255f;
            o[i * 4] = (byte)MathF.Round(n.X); o[i * 4 + 1] = (byte)MathF.Round(n.Y); o[i * 4 + 2] = (byte)MathF.Round(n.Z);
        }
        return new RgbaImage(src.W, src.H, o);
    }

    public static string Hex(Vector3? c) => c is { } v ? $"#{(int)(Math.Clamp(v.X, 0, 1) * 255):X2}{(int)(Math.Clamp(v.Y, 0, 1) * 255):X2}{(int)(Math.Clamp(v.Z, 0, 1) * 255):X2}" : "none";
}
