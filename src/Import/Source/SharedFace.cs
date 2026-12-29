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
    [GeneratedRegex(@"teeth|tooth", RegexOptions.IgnoreCase)] private static partial Regex Teeth();
    [GeneratedRegex(@"mouth|tongue|gum", RegexOptions.IgnoreCase)] private static partial Regex Mouth();
    [GeneratedRegex(@"(^|_)eyes?(ball)?(_?\d*)$", RegexOptions.IgnoreCase)] private static partial Regex Eye();

    /// A see-through layer over the eye: without a picture it is left out, so none is looked for.
    public static bool LeftOut(string name) => Layer().IsMatch(name);

    /// A look for a material that names no picture there is; one that isn't of the face stays as it is.
    public static void Fill(SourceMaterial m, string name)
    {
        if (Layer().IsMatch(name)) { m.NoSheet = true; return; }
        Vector3? plain = Hairs().IsMatch(name) ? new(0.012f, 0.009f, 0.008f) : Teeth().IsMatch(name) ? new(0.72f, 0.69f, 0.62f) : Mouth().IsMatch(name) ? new(0.30f, 0.09f, 0.08f) : null;
        if (plain is { } c) m.BaseColor = new Vector4(c, 1);
        else if (Eye().IsMatch(name)) { m.EmbeddedAlbedo = Eyeball(); m.BaseColor = Vector4.One; }
        else return;
        m.FileTransparency = Preview.Transparency.Solid; m.FileCutoff = null;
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
