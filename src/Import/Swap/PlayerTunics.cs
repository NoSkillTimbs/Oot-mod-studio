using System.Text.RegularExpressions;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Preview.Textures;

namespace OotModStudio.Import.Swap;

/// The Goron and Zora tunics for a character on the adult player: copies of her player model whose clothes use
/// recoloured copies of her clothing textures, the way the Playable Malon mod makes them
/// (Player_Malon_Adult_Goron: Mt_Cloth_..._Alb -> Mt_Cloth_..._Goron_Alb, every other texture shared).
///
/// The colour: each clothing texture's hues gather around the hue of Link's own tunic
/// (Tex/Mt_Angin_Armor_Adult_&lt;Tunic&gt;_Alb): her main cloth colour becomes the tunic's and her other colours keep
/// <see cref="Spread"/> of their distance from it, so the whole outfit reads as that tunic while trims and patterns
/// stay apart. Lightness and saturation are kept; greys stay grey.
public static class PlayerTunics
{
    /// How much of each colour's distance from her main cloth colour is kept (0: one colour, 1: a plain hue turn).
    public const double Spread = 0.15;

    public sealed record Tunic(string Armor, string Variant, string Fmdb, Dictionary<string, string> Textures);

    /// Materials that are skin, face, hair, eyes or teeth (never recoloured).
    static readonly Regex BodyMaterial = new("Eye|Face|Skin|Hair|Teeth|Brow|Lash|Mouth|Tongue|Nail", RegexOptions.IgnoreCase);

    /// The albedo textures her clothes use (and nothing of her body does), by the names the model gives.
    public static List<string> ClothingAlbedos(byte[] plainModel)
    {
        var mats = Preview.ResLoader.Load(plainModel).Models[0].Materials;
        static bool Alb(string t) => t.EndsWith("_Alb", StringComparison.Ordinal) && !t.Contains("CmnTex", StringComparison.Ordinal);
        var body = mats.Where(m => BodyMaterial.IsMatch(m.Name)).SelectMany(m => m.TextureRefs).ToHashSet(StringComparer.Ordinal);
        return mats.Where(m => !BodyMaterial.IsMatch(m.Name)).SelectMany(m => m.TextureRefs).Where(Alb).Where(t => !body.Contains(t)).Distinct().ToList();
    }

    /// Each material's texture names, in order (model name first).
    public static (string Model, List<(string Material, List<string> Textures)> Materials) MaterialTextures(byte[] plainModel)
    {
        var m = Preview.ResLoader.Load(plainModel).Models[0];
        return (m.Name, m.Materials.Select(x => (x.Name, x.TextureRefs.ToList())).ToList());
    }

    /// A texture file's name and its first image as RGBA.
    public static (string Name, byte[] Rgba) Image(byte[] plainBntx)
    {
        var tex = TextureDecoder.ParseBntx(plainBntx).Textures[0];
        return (tex.Name, TextureDecoder.Decode(tex)!.Rgba);
    }

    /// The tunics to make: one per armour, each with its texture renames (old name -> new name).
    public static List<Tunic> Plan(string fmdb, IEnumerable<string> albedos, IEnumerable<string> armors)
    {
        var alb = albedos.ToList();
        return armors.Select(a =>
        {
            string v = a[(a.LastIndexOf('_') + 1)..];   // Armor_Adult_Goron -> Goron
            return new Tunic(a, v, $"{fmdb}_{v}", alb.ToDictionary(t => t, t => t[..^"_Alb".Length] + $"_{v}_Alb", StringComparer.Ordinal));
        }).ToList();
    }

    /// Link's tunic colour (hue in degrees, mean saturation) from the game's tunic albedo, or a fixed one when the
    /// game has none.
    public static (double Hue, double Saturation) TunicColour(Studio studio, string variant)
    {
        var tex = ModdedRomfs.ReadGame(studio, ResourcePaths.Texture($"Mt_Angin_Armor_Adult_{variant}_Alb"))?.Plain;
        if (tex != null)
            try { var d = TextureDecoder.DecodeBntx(tex)[0]; if (MainHue(d.Rgba) is { } h) return (h, MeanSaturation(d.Rgba)); } catch { }
        return variant == "Zora" ? (210, 0.6) : (0, 0.7);
    }

    /// A clothing texture recoloured for a tunic, as a new texture file named <paramref name="newName"/>.
    /// Her colours also get the tunic's strength: saturation scales so her mean matches Link's tunic (within
    /// 0.8x..1.8x), the way the reference mod's red is stronger than her browns.
    public static byte[] Recolour(byte[] plainBntx, string newName, double targetHue, double targetSaturation)
    {
        var d = TextureDecoder.DecodeBntx(plainBntx)[0];
        var rgba = d.Rgba.ToArray();
        double main = MainHue(rgba) ?? targetHue;
        double mean = MeanSaturation(rgba), k = mean > 0.01 ? Math.Clamp(targetSaturation / mean, 0.8, 1.8) : 1;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            ToHsv(rgba[i], rgba[i + 1], rgba[i + 2], out double h, out double s, out double v);
            if (s < 0.04) continue;                                       // greys stay grey
            double off = (h - main + 540) % 360 - 180;                    // -180..180 from her main colour
            FromHsv((targetHue + off * Spread + 720) % 360, Math.Min(1, s * k), v, out rgba[i], out rgba[i + 1], out rgba[i + 2]);
        }
        return BntxBuilder.Build(newName, d.Width, d.Height, rgba);
    }

    /// The mean saturation of the image's visible, not-dark pixels.
    public static double MeanSaturation(byte[] rgba)
    {
        double sum = 0; int n = 0;
        for (int i = 0; i + 3 < rgba.Length; i += 4)
        {
            if (rgba[i + 3] < 16) continue;
            ToHsv(rgba[i], rgba[i + 1], rgba[i + 2], out _, out double s, out double v);
            if (v < 0.1) continue;
            sum += s; n++;
        }
        return n > 0 ? sum / n : 0;
    }

    /// The saturation-weighted mean hue of an image (null for a grey one).
    public static double? MainHue(byte[] rgba)
    {
        double x = 0, y = 0;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            if (rgba[i + 3] < 16) continue;
            ToHsv(rgba[i], rgba[i + 1], rgba[i + 2], out double h, out double s, out double v);
            double w = s * v;
            x += w * Math.Cos(h * Math.PI / 180); y += w * Math.Sin(h * Math.PI / 180);
        }
        if (Math.Abs(x) + Math.Abs(y) < 1e-6) return null;
        return (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
    }

    static void ToHsv(byte r8, byte g8, byte b8, out double h, out double s, out double v)
    {
        double r = r8 / 255.0, g = g8 / 255.0, b = b8 / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), c = max - min;
        v = max; s = max <= 0 ? 0 : c / max;
        if (c <= 0) h = 0;
        else if (max == r) h = 60 * (((g - b) / c + 6) % 6);
        else if (max == g) h = 60 * ((b - r) / c + 2);
        else h = 60 * ((r - g) / c + 4);
    }

    static void FromHsv(double h, double s, double v, out byte r, out byte g, out byte b)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r1, double g1, double b1) = (h / 60) switch
        {
            < 1 => (c, x, 0d), < 2 => (x, c, 0d), < 3 => (0d, c, x), < 4 => (0d, x, c), < 5 => (x, 0d, c), _ => (c, 0d, x),
        };
        r = (byte)Math.Clamp(Math.Round((r1 + m) * 255), 0, 255);
        g = (byte)Math.Clamp(Math.Round((g1 + m) * 255), 0, 255);
        b = (byte)Math.Clamp(Math.Round((b1 + m) * 255), 0, 255);
    }
}
