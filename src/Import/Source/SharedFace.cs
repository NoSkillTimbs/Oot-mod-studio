using System.Numerics;
using System.Text.RegularExpressions;

namespace OotModStudio.Import.Source;

/// Face parts whose pictures all characters of a game share, so a rip of one character doesn't have them: eyes, lashes,
/// teeth, and the see-through layers over the eye (wet edge, shade, a drawn highlight). In plain grey they made blind eyes
/// behind a grey shell. The solid ones get a plain look of their own, the layers are left out.
static partial class SharedFace
{
    [GeneratedRegex(@"tear|namida|wet|eye_?(ao|shadow|shade|occlusion)|high_?light", RegexOptions.IgnoreCase)] private static partial Regex Layer();
    [GeneratedRegex(@"lash|matsuge|brow|mayu", RegexOptions.IgnoreCase)] private static partial Regex Hairs();
    [GeneratedRegex(@"lash|matsuge", RegexOptions.IgnoreCase)] private static partial Regex Lash();
    [GeneratedRegex(@"teeth|tooth", RegexOptions.IgnoreCase)] private static partial Regex Teeth();
    [GeneratedRegex(@"mouth|tongue|gum", RegexOptions.IgnoreCase)] private static partial Regex Mouth();
    [GeneratedRegex(@"(^|_)eyes?(ball)?(_?\d*)$", RegexOptions.IgnoreCase)] private static partial Regex Eye();

    /// A see-through layer over the eye: without a picture it is left out, so none is looked for.
    public static bool LeftOut(string name) => Layer().IsMatch(name);

    /// A look for a material that names no picture there is; one that isn't of the face stays as it is.
    public static void Fill(SourceMaterial m, string name)
    {
        if (Layer().IsMatch(name)) { m.NoSheet = true; return; }
        Vector3? plain = Hairs().IsMatch(name) ? Dark : Teeth().IsMatch(name) ? new(0.72f, 0.69f, 0.62f) : Mouth().IsMatch(name) ? new(0.30f, 0.09f, 0.08f) : null;
        if (plain is { } c) m.BaseColor = new Vector4(c, 1);
        else if (Eye().IsMatch(name)) { m.EmbeddedAlbedo = Eyeball(); m.BaseColor = Vector4.One; }
        else return;
        m.FileTransparency = Preview.Transparency.Solid; m.FileCutoff = null;
    }

    static readonly Vector3 Dark = new(0.012f, 0.009f, 0.008f);

    /// Lashes that are cards painted with hairs: without the picture a card is a black patch on the lid. They get hairs drawn
    /// where the cards are laid out for them: both rows rooted in a gap across the middle of the picture, the tips at its upper and
    /// lower edge. Lashes laid out in any other way, modelled ones too, stay as they are.
    public static void DrawLashes(IReadOnlyList<SourceMaterial> materials, IReadOnlyList<MeshData> parts)
    {
        for (int i = 0; i < materials.Count; i++)
        {
            var m = materials[i]; if (m.AlbedoFile != null || m.EmbeddedAlbedo != null || m.BaseColor != new Vector4(Dark, 1) || !Lash().IsMatch(m.Name)) continue;
            var v = parts.Where(p => p.Material == i && p.Uv0.Length == p.VertexCount).SelectMany(p => p.Uv0).Select(t => t.Y - MathF.Floor(t.Y)).ToList();
            if (v.Count == 0 || v.Any(y => y is > UpperRoot + 0.02f and < LowerRoot - 0.02f) || !v.Any(y => MathF.Abs(y - UpperRoot) < 0.02f) || !v.Any(y => MathF.Abs(y - LowerRoot) < 0.02f)) continue;
            m.EmbeddedAlbedo = Lashes(); m.BaseColor = Vector4.One; m.FileTransparency = Preview.Transparency.CutOut; m.FileCutoff = 0.5f;
        }
    }

    const float UpperRoot = 0.46f, LowerRoot = 0.53f;

    static (int W, int H, byte[] Rgba) Lashes()
    {
        const int W = 1024, H = 512; var px = new byte[W * H * 4]; var chance = new Random(1);
        for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 1], px[i + 2]) = (30, 25, 23);
        void Row(int hairs, float root, float tip, float wide)
        {
            for (int h = 0; h < hairs; h++)
            {
                float at = (h + 0.5f + (chance.NextSingle() - 0.5f) * 0.7f) / hairs, length = 0.62f + 0.3f * chance.NextSingle(), lean = (at - 0.45f) * 0.07f + (chance.NextSingle() - 0.5f) * 0.025f;
                for (int s = 0; s <= 300; s++)
                {
                    float t = s / 300f, x = (at + lean * t * t) * W, y = (root + (tip - root) * length * t) * H, r = wide * (1 - 0.8f * t);
                    for (int py = Math.Max(0, (int)(y - r - 1)); py <= Math.Min(H - 1, y + r + 1); py++)
                        for (int qx = (int)(x - r - 1); qx <= x + r + 1; qx++)
                        {
                            if (qx is < 0 or >= W) continue;
                            byte a = (byte)(255 * Math.Clamp(r + 0.5f - MathF.Sqrt((qx + 0.5f - x) * (qx + 0.5f - x) + (py + 0.5f - y) * (py + 0.5f - y)), 0, 1)); int p = (py * W + qx) * 4 + 3; if (a > px[p]) px[p] = a;
                        }
                }
            }
        }
        Row(52, UpperRoot, 0, 4.5f); Row(34, LowerRoot, 0.85f, 3);
        return (W, H, px);
    }

    /// How far the iris reaches from the middle of the picture, as eyeballs that look out of the picture's middle have it.
    const float Iris = 0.15f, Pupil = 0.055f;

    static (int W, int H, byte[] Rgba) Eyeball()
    {
        const int N = 256; var px = new byte[N * N * 4];
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float u = (x + 0.5f) / N - 0.5f, v = (y + 0.5f) / N - 0.5f, r = MathF.Sqrt(u * u + v * v);
                static float Step(float a, float b, float t) { t = Math.Clamp((t - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
                // light toward the pupil, fine streaks, a dark ring at the edge
                float streak = 0.92f + 0.08f * MathF.Sin(MathF.Atan2(v, u) * 23) * MathF.Sin(MathF.Atan2(v, u) * 7 + 1);
                var iris = Vector3.Lerp(new(0.50f, 0.33f, 0.19f), new(0.20f, 0.12f, 0.07f), Step(Pupil, Iris, r)) * streak;
                var c = Vector3.Lerp(iris, new(0.90f, 0.88f, 0.86f), Step(Iris - 0.008f, Iris + 0.008f, r));
                c = Vector3.Lerp(new(0.02f, 0.02f, 0.02f), c, Step(Pupil - 0.006f, Pupil + 0.006f, r));
                int p = (y * N + x) * 4; (px[p], px[p + 1], px[p + 2], px[p + 3]) = ((byte)(c.X * 255), (byte)(c.Y * 255), (byte)(c.Z * 255), 255);
            }
        return (N, N, px);
    }
}
