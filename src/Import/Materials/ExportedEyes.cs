using System.Numerics;
using OotModStudio.Import.Source;
using OotModStudio.Preview;
using OotModStudio.Preview.Export;

namespace OotModStudio.Import.Materials;

/// "Export to Blender" puts a character's eyes together the way the game draws them (EyeLayers): the eyeball is the iris
/// on the white, the lid's shadow a dark see-through picture, the cornea nearly clear. None of those is a game texture,
/// so when the file comes back they are recognised here and the game's own layers stay; only an eye that was painted on
/// counts as the file's.
public static class ExportedEyes
{
    const double Same = 3;   // mean difference (0..255): Blender's PNGs come back exact, a JPEG export within about 2

    /// True when <paramref name="sm"/> is <paramref name="made"/> as exported. <paramref name="own"/>: the game texture's
    /// picture to go on with (null: the material has no colour texture).
    public static bool Unchanged(SourceMaterial sm, RgbaImage? file, GameMaterial made, Func<string, RgbaImage?> game, out RgbaImage? own)
    {
        own = null;
        if (!EyeLayers.IsEyeName(made.Name)) return false;
        if (file == null)
            return EyeLayers.IsCorneaName(made.Name) && made.ConstantAlbedo is { } c && c.Length() < 0.02f
                && sm.BaseColor is { X: < 0.02f, Y: < 0.02f, Z: < 0.02f } b && Math.Abs(b.W - GltfExporter.CorneaAlpha) < 0.02f;
        if (EyeLayers.Eyeball(made.Name, made.Texture) is { } eye)
        {
            if (game(eye.Iris) is not { } iris || game(eye.White) is not { } white || game(eye.Mask) is not { } mask) return false;
            var (w, h, px) = EyeLayers.ComposeEyeball((iris.W, iris.H, iris.Rgba), (white.W, white.H, white.Rgba), (mask.W, mask.H, mask.Rgba), EyeLayers.EyeLook.From(n => made.ColourParams.GetValueOrDefault(n)));
            if (ColourMath.Difference(file, new RgbaImage(w, h, px)) >= Same) return false;
            own = iris;
            return true;
        }
        if (!EyeLayers.IsShadowName(made.Name)) return false;
        foreach (var (_, texture) in made.Slots)
            if (game(texture) is { } m)
            {
                var shadow = new RgbaImage(m.W, m.H, EyeLayers.ShadowImage(m.Rgba));
                if (ColourMath.Difference(Alpha(file), Alpha(shadow)) >= Same) continue;
                own = made.Albedo is { } a ? game(a) : null;
                return true;
            }
        return false;
    }

    /// The material without the colour and transparency the export gave it.
    public static SourceMaterial AsGame(SourceMaterial sm) =>
        new() { Name = sm.Name, EmissiveColor = sm.EmissiveColor, EmissiveFile = sm.EmissiveFile, EmbeddedEmissive = sm.EmbeddedEmissive };

    /// The picture's opacity as grey (the shadow's colour is the same everywhere).
    static RgbaImage Alpha(RgbaImage i)
    {
        var px = new byte[i.Rgba.Length];
        for (int k = 0; k + 3 < px.Length; k += 4) { px[k] = px[k + 1] = px[k + 2] = i.Rgba[k + 3]; px[k + 3] = 255; }
        return new RgbaImage(i.W, i.H, px);
    }
}
