using System.Numerics;
using System.Text.RegularExpressions;

namespace OotModStudio.Preview;

/// Which of a game material's textures are its normal, ambient occlusion, roughness and metal maps. The sampler says
/// which kind (_n0, _ao0, _rgh0, _mt0; they hold plain values, measured on the dump). Some materials have two of a kind:
/// a pattern repeated over the part or a shared skin grain, and the part's own map. The part's own is the one to show.
public static class MaterialMaps
{
    public static string? Normal(PreviewMaterial m) => Texture(m, Sampler(m, "n"));
    public static string? Occlusion(PreviewMaterial m) => Texture(m, Sampler(m, "ao"));
    public static string? Roughness(PreviewMaterial m) => Texture(m, Sampler(m, "rgh"));
    public static string? Metal(PreviewMaterial m) => Texture(m, Sampler(m, "mt"));

    /// The sampler is one of a map.
    public static bool IsMap(string sampler) => Regex.IsMatch(sampler, "^_(n|ao|rgh|mt)[0-9]+$");

    static string? Texture(PreviewMaterial m, string? sampler) => sampler != null ? m.Textures[sampler] : null;

    /// The material's sampler for a kind of map ("n", "ao", "rgh", "mt").
    public static string? Sampler(PreviewMaterial m, string kind)
    {
        var all = m.Textures.Keys.Where(s => Regex.IsMatch(s, $"^_{kind}[0-9]+$")).Order(StringComparer.Ordinal).ToList();
        return all.Find(s => !Repeated(m.Textures[s])) ?? all.FirstOrDefault();
    }

    /// The material as the preview can light it: it draws every texture where the picture is, so a map the shader reads
    /// elsewhere (the tunic cloth's weave is tiled over the second UVs, its folds are on the first) is left out rather
    /// than drawn in the wrong place, and the other map of its kind is taken when that one is read with the picture.
    public static PreviewMaterial WithThePicture(PreviewMaterial m) => Lit.GetValue(m, KeptWithThePicture);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PreviewMaterial, PreviewMaterial> Lit = new();

    static PreviewMaterial KeptWithThePicture(PreviewMaterial m)
    {
        if (m.Uvs is not { } uvs) return m;
        var picture = uvs.Of(PictureSampler(m));
        var apart = m.Textures.Keys.Where(s => IsMap(s) && !uvs.Of(s).SameAs(picture)).ToList();
        if (apart.Count == 0) return m;
        var res = new PreviewMaterial { Name = m.Name, Uvs = m.Uvs };
        foreach (var (s, t) in m.Textures) if (!apart.Contains(s)) res.Textures[s] = t;
        return res;
    }

    /// How the material moves its picture over the part (its tiling): none when it isn't understood, or the picture is on
    /// a UV set that isn't the one drawn with.
    public static Matrix3x2 PictureMove(PreviewMaterial? m, bool onSecondUvs) =>
        m?.Uvs?.Of(PictureSampler(m)) is { } l && l.Set == (onSecondUvs ? 1 : 0) && l.Move is { } move ? move : Matrix3x2.Identity;

    /// The sampler of the colour picture.
    public static string PictureSampler(PreviewMaterial m) =>
        m.Textures.ContainsKey("_a0") || m.Albedo is not { } picture ? "_a0" : m.Textures.First(t => t.Value == picture).Key;

    /// The three in one picture as glTF keeps them: occlusion in red, roughness in green, metal in blue (a missing one:
    /// white, white and black); null without any.
    public static DecodedTexture? Together(DecodedTexture? occlusion, DecodedTexture? roughness, DecodedTexture? metal)
    {
        DecodedTexture?[] from = [occlusion, roughness, metal];
        if (from.All(t => t == null)) return null;
        int w = from.Max(t => t?.Width ?? 0), h = from.Max(t => t?.Height ?? 0);
        var px = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                for (int c = 0; c < 3; c++) px[o + c] = from[c] is { } t ? (byte)MathF.Round(EyeLayers.Sample((t.Width, t.Height, t.Rgba), x, y, w, h, 0)) : c == 2 ? (byte)0 : (byte)255;
                px[o + 3] = 255;
            }
        });
        return new DecodedTexture("", w, h, px, false, "");
    }

    static bool Repeated(string texture) => texture.Contains("_Tile_", StringComparison.Ordinal) || texture.Contains("Detail", StringComparison.Ordinal);
}
