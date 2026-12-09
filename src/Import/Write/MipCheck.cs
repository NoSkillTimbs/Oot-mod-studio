using System.Numerics;
using OotModStudio.Import.Materials;

namespace OotModStudio.Import.Write;

/// The mod check's detector for colour-wrong mips (COL-MIPS, colour review 11-27): a colour texture whose smaller
/// levels are darker than its full-size level, or a cut-out whose smaller levels show fewer texels, looks right up close
/// and dark or thin at a distance. Textures made before the colour pipeline (the encoder averaged in gamma space,
/// without alpha weighting) show it; so can mods made with other tools. A pure function of the .bntx bytes.
///
/// The measure: a box-filtered mip keeps the full-size level's mean colour in linear light (alpha-weighted where there
/// is alpha), so the level's mean luminance, against the full-size one, in sRGB levels; for a cut-out (some texels
/// clear, some solid) the share of texels at or above the cut-off, against the full-size share. Measured 11-27: the
/// game's own mips keep the full-size mean in linear light (within 0.2 levels on mips 1-4 of 60 character base colours:
/// Nintendo's tools made them gamma-correct), old-path textures sit at -3 to -60 levels and down to 29 % coverage, the
/// colour pipeline's within ±2.5 levels and 98-100 %.
public static class MipCheck
{
    /// Darker than this many sRGB levels (mean luminance) at some level is reported.
    public const double DarkerLimit = 4;
    /// A cut-out keeping less than this share of its full-size coverage at some level is reported.
    public const double CoverageLimit = 0.9;
    /// Levels smaller than this are not judged: the game's own ASTC textures swing ±10 levels there from compression
    /// alone (measured 11-27 on 60 character base colours), while their mips 1-5 keep the mean within 2.2 levels.
    public const int MinTexels = 256;

    public sealed record Finding(string Texture, int Level, double LevelsDarker, double CoverageKept, string Text);

    /// The worst problem of one texture (plain .bntx), or null when its mips are fine, it has none, or it isn't a
    /// colour (sRGB) texture.
    public static Finding? Check(byte[] plainBntx, float cutoff = 0.5f, string? name = null)
    {
        TextureLevels.Levels lv;
        try { lv = TextureLevels.Decode(plainBntx); }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException) { return null; }
        if (!lv.Srgb || lv.Images.Count < 2) return null;
        // which stored channel is alpha (the selector of the A output), if the texture has one
        int ac = lv.Channels[3] is >= BntxBuilder.R and <= BntxBuilder.A ? lv.Channels[3] - BntxBuilder.R : -1;
        var top = lv.Images[0];
        var (y0, cov0, clear0) = Measure(top, ac, cutoff);
        bool cutOut = ac >= 0 && cov0 > 0.02 && clear0 > 0.02;
        Finding? worst = null; double worstScore = 0;
        for (int m = 1; m < lv.Images.Count; m++)
        {
            var img = lv.Images[m];
            if (img.W * img.H < MinTexels) break;
            var (y, cov, _) = Measure(img, ac, cutoff);
            double darker = (ColourMath.ToSrgb(y0) - ColourMath.ToSrgb(y)) * 255;
            double kept = cutOut && cov0 > 0 ? cov / cov0 : 1;
            double score = Math.Max(darker / DarkerLimit, cutOut ? (1 - kept) / (1 - CoverageLimit) : 0);
            if (score > 1 && score > worstScore) { worstScore = score; worst = new Finding(name ?? lv.Name, m, darker, kept, ""); }
        }
        if (worst == null) return null;
        string what = worst.LevelsDarker > DarkerLimit && (!cutOut || worst.CoverageKept >= CoverageLimit)
            ? $"its smaller versions (mips) are darker than the full-size picture ({worst.LevelsDarker:0} levels at mip {worst.Level})"
            : $"its smaller versions (mips) lose {1 - worst.CoverageKept:P0} of the cut-out's visible area (mip {worst.Level}){(worst.LevelsDarker > DarkerLimit ? $" and are {worst.LevelsDarker:0} levels darker" : "")}";
        return worst with { Text = $"{worst.Texture}: {what}, so it looks darker or thinner at a distance. Rebuild the mod (import again) to make them in linear light." };
    }

    /// Mean luminance (linear, alpha-weighted when there is alpha), and the shares of texels at/above the cut-off and clear.
    static (float Y, double Coverage, double Clear) Measure(RgbaImage img, int alphaChannel, float cutoff)
    {
        var lut = ColourMath.LinearLut;
        int lim = (int)MathF.Ceiling(cutoff * 255 - 1e-3f);
        double sy = 0, sa = 0; int pass = 0, clear = 0, n = img.W * img.H;
        for (int i = 0; i < n; i++)
        {
            int k = i * 4;
            float a = alphaChannel >= 0 ? img.Rgba[k + alphaChannel] / 255f : 1;
            float y = 0.2126f * lut[img.Rgba[k]] + 0.7152f * lut[img.Rgba[k + 1]] + 0.0722f * lut[img.Rgba[k + 2]];
            sy += y * a; sa += a;
            if (alphaChannel >= 0) { if (img.Rgba[k + alphaChannel] >= lim) pass++; if (img.Rgba[k + alphaChannel] < 8) clear++; }
        }
        return (sa > 0 ? (float)(sy / sa) : 0, pass / (double)n, clear / (double)n);
    }
}
