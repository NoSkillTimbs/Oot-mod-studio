using OotModStudio.Preview.Textures;

namespace OotModStudio.Preview;

/// What the 3D preview shows of a model's textures.
public enum PreviewMaps
{
    /// Lit with its normal, occlusion, roughness and metal maps.
    All,
    /// Lit, with the colours alone (as older previews were).
    None,
    /// One of them by itself, as it is in its file: the colours, or the part's own map.
    Colour, Normal, Roughness, Metal, Occlusion,
}

/// The pictures the preview makes of a material's textures before it draws them: the eyeball in one picture, and the
/// occlusion, roughness and metal maps in one. No side longer than <see cref="Largest"/>: a preview needs no more, and a
/// character has about forty maps. Any thread.
public static class PreviewPictures
{
    public const int Largest = 1024;

    /// The textures a material's colours are drawn with (an eyeball has three).
    public static IEnumerable<string> Colours(PreviewMaterial m)
    {
        if (m.Albedo is { } a) yield return a;
        if (Eyeball(m) is { } e) { yield return e.Iris; yield return e.White; yield return e.Mask; }
    }

    /// The maps it is lit with.
    public static IEnumerable<string> Maps(PreviewMaterial material) => MaterialMaps.WithThePicture(material) is var m ?
        new[] { MaterialMaps.Normal(m), MaterialMaps.Occlusion(m), MaterialMaps.Roughness(m), MaterialMaps.Metal(m) }.OfType<string>() : [];

    public static (string Iris, string White, string Mask)? Eyeball(PreviewMaterial m) => EyeLayers.Eyeball(m.RuleName, s => m.Textures.GetValueOrDefault(s));

    /// The eyeball as the game shows it; null when one of its textures can't be had.
    public static DecodedTexture? Eye((string Iris, string White, string Mask) eye, EyeLayers.EyeLook? look, ITextureSource from)
    {
        if (Get(from, eye.Iris) is not { } iris || Get(from, eye.White) is not { } white || Get(from, eye.Mask) is not { } mask) return null;
        static (int, int, byte[]) Px(DecodedTexture d) => (d.Width, d.Height, d.Rgba);
        var (w, h, px) = EyeLayers.ComposeEyeball(Px(iris), Px(white), Px(mask), look);
        return new DecodedTexture(eye.Iris, w, h, px, iris.Srgb, "");
    }

    public static DecodedTexture? Normal(string name, ITextureSource from) => Get(from, name);

    /// Occlusion in red, roughness in green, metal in blue; null when the material has none that can be had.
    public static DecodedTexture? Surface(string? occlusion, string? roughness, string? metal, ITextureSource from) =>
        MaterialMaps.Together(Get(from, occlusion), Get(from, roughness), Get(from, metal));

    static DecodedTexture? Get(ITextureSource from, string? name) =>
        name != null && from.Get(name) is { Width: > 0, Height: > 0 } t && t.Rgba.Length >= t.Width * t.Height * 4 ? TextureLibrary.Fit(t, Largest) : null;
}
