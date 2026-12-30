using System.Numerics;
using System.Security.Cryptography;

namespace OotModStudio.Import.Materials;

/// A colour ramp of an import's own, in the place of one of the game's (CmnTex_Chara_Skin_LUT_*, _Hair_LUT_*): what the
/// shader colours skin with from full light (first) to full shade, and a hair's shine. In half floats, for it may go
/// beyond white.
public sealed class LightRamp
{
    public const int W = 256, H = 4;
    /// Linear colours, light to shade.
    public Vector3[] Colours { get; }
    public string Hash { get; }
    readonly byte[] _texels;

    public LightRamp(Vector3[] colours)
    {
        Colours = colours; _texels = new byte[W * H * 8];
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
                for (int c = 0; c < 4; c++) BitConverter.TryWriteBytes(_texels.AsSpan((y * W + x) * 8 + c * 2), (Half)(c == 3 ? 1 : colours[x][c]));
        Hash = Convert.ToHexString(SHA1.HashData(_texels))[..8];
    }

    /// One of the game's ramps without its tint: as bright and as soft at every place.
    public static LightRamp GreyOf(RgbaImage ramp)
    {
        var lut = ColourMath.LinearLut; var grey = new float[ramp.W];
        for (int x = 0; x < ramp.W; x++)
            for (int y = 0; y < ramp.H; y++) { int i = (y * ramp.W + x) * 4; grey[x] += Light(new(lut[ramp.Rgba[i]], lut[ramp.Rgba[i + 1]], lut[ramp.Rgba[i + 2]])) / ramp.H; }
        return new([.. Enumerable.Range(0, W).Select(x =>
        {
            float at = Math.Clamp((x + 0.5f) / W * ramp.W - 0.5f, 0, ramp.W - 1); int a = (int)at, b = Math.Min(a + 1, ramp.W - 1);
            return new Vector3(grey[a] + (grey[b] - grey[a]) * (at - a));
        })]);
    }

    /// Light that turns to shade at one hard edge, as cel-shaded games draw it: just past where the light still reaches, soft
    /// only as far as a clean line needs. Neutral, so white stays white. For <see cref="Hard"/>, where the skin shader adds a
    /// third of this ramp to the light it would give, less a third of that light.
    public static LightRamp Stepped()
    {
        return new([.. Enumerable.Range(0, W).Select(x =>
        {
            float light = 1 - 2 * (x + 0.5f) / W, t = Math.Clamp((light - EdgeFrom) / (EdgeTo - EdgeFrom), 0, 1); t = t * t * (3 - 2 * t);
            return new Vector3(3 * (Shade + (Lit - Shade) * t) - 2 * light);
        })]) { IsStepped = true };
    }

    /// The edge lies between these two (the cosine between surface and light), with this much light on its two sides.
    public const float EdgeFrom = 0.04f, EdgeTo = 0.08f, Shade = 0.35f, Lit = 0.9f;
    public bool IsStepped { get; private init; }

    /// The skin shader's settings that go with <see cref="Stepped"/>: spread evenly over light and shade, nothing shining through.
    public static readonly IReadOnlyList<(string Name, float Value)> Hard = [("ns_soft_diffuse_scatter_distance", 2), ("ns_soft_diffuse_scatter_coeff", 1), ("ns_transmission_rate", 0)];

    /// How bright a linear colour is.
    public static float Light(Vector3 c) => Vector3.Dot(c, new(0.2126f, 0.7152f, 0.0722f));

    public byte[] Bntx(string name) => Write.BntxBuilder.BuildHalfFloats(name, W, H, _texels);

    /// For the preview, which shows no more than white.
    public byte[] Pixels()
    {
        var o = new byte[W * H * 4];
        for (int i = 0; i < o.Length; i++) o[i] = i % 4 == 3 ? (byte)255 : (byte)MathF.Round(255 * Math.Clamp(Colours[i / 4 % W][i % 4], 0, 1));
        return o;
    }
}
