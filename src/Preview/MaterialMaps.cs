using System.Text.RegularExpressions;

namespace OotModStudio.Preview;

/// Which of a game material's textures are its normal, ambient occlusion, roughness and metal maps. The sampler says
/// which kind (_n0, _ao0, _rgh0, _mt0; they hold plain values, measured on the dump). Some materials have two of a kind:
/// a pattern repeated over the part or a shared skin grain, and the part's own map. The part's own is the one to show.
public static class MaterialMaps
{
    public static string? Normal(PreviewMaterial m) => Pick(m, "n");
    public static string? Occlusion(PreviewMaterial m) => Pick(m, "ao");
    public static string? Roughness(PreviewMaterial m) => Pick(m, "rgh");
    public static string? Metal(PreviewMaterial m) => Pick(m, "mt");

    static string? Pick(PreviewMaterial m, string kind)
    {
        var all = m.Textures.Where(t => Regex.IsMatch(t.Key, $"^_{kind}[0-9]+$")).OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => t.Value).ToList();
        return all.Find(t => !Repeated(t)) ?? all.FirstOrDefault();
    }

    static bool Repeated(string texture) => texture.Contains("_Tile_", StringComparison.Ordinal) || texture.Contains("Detail", StringComparison.Ordinal);
}
