using System.Numerics;

namespace OotModStudio.Import.Materials;

/// Shading colours that suit a part's own colour.
///
/// The game's hair and skin shaders take more colour than the base colour texture: a hair shader tints its highlights
/// with a hair colour LUT (CmnTex_Chara_Hair_LUT_A..Z) and its transmitted and scattered light with two colour
/// parameters; a skin shader scatters light through a skin LUT (CmnTex_Chara_Skin_LUT_A/B/C) and transmits a colour
/// parameter. The game's artists set all of these per character to match the hair or skin colour: Link's hair has the
/// golden LUT A with orange-brown scatter, Malon's red hair LUT D with red scatter, Saria's green hair LUT G with
/// green scatter; human skin LUT A with red transmission, a Zora's blue skin LUT B with blue transmission.
///
/// A borrowed material kept Link's values, so every import's hair took Link's golden highlights and orange glow (red
/// hair turned tan, green hair yellow) and every skin Link's red-orange scatter (a Zora's cyan skin turned grey-pink).
/// Here a part instead takes the values of the game material ("donor") whose base colour is nearest its own, from
/// every hair and skin material of the game's characters (read from the game files; the table lists them).
public static class ShadingMatch
{
    public enum Kind { Hair, Skin }

    /// A game material's base colour (linear mean of its opaque texels) and the colour values its artist gave it.
    public sealed record Donor(string From, Vector3 Albedo, string Lut, Vector3 Transmission, Vector3 Scatter)
    {
        /// <see cref="Albedo"/> in CIELAB, worked out once (every material's match compares it with all ~150 donors).
        public Vector3 AlbedoLab { get; } = Lab(Albedo);
        /// The LUT texture's name in the game (Tex/&lt;name&gt;.bntx.zs).
        public string LutTexture(Kind kind) => "CmnTex_Chara_" + Lut + (kind == Kind.Hair ? "_Gn0" : "_Slt");
    }

    static Vector3 V(double x, double y, double z) => new((float)x, (float)y, (float)z);

    /// The kind of colour-tuned shader a game material is, or null.
    public static Kind? KindOf(GameMaterial m) => m.IsHairShader ? Kind.Hair : m.IsSkinShader ? Kind.Skin : null;

    /// The sampler holding the material's colour LUT: the hair LUT (_gn0, Young Link's is a copy named
    /// Player_Child_Hairs_Gn0) or the skin LUT (_slt0).
    public static string? LutSampler(GameMaterial m, Kind kind)
    {
        if (kind == Kind.Skin) return m.Texture("_slt0") != null ? "_slt0" : null;
        var named = m.Slots.FirstOrDefault(s => s.Texture.Contains("Hair_LUT", StringComparison.Ordinal)).Sampler;
        return named ?? (m.Texture("_gn0") != null ? "_gn0" : null);
    }

    /// The game's choice for a base colour: the <see cref="Neighbours"/> nearest donors (CIELAB, lightness at half
    /// weight: the hue decides the LUT more than how light the hair is) vote for the LUT, weighted by nearness, and
    /// the colours are the weighted mean of the voters for that LUT. One artist's odd value (a pink transmission on one
    /// villager's skin) doesn't decide alone.
    public static Donor Nearest(Kind kind, Vector3 albedoLinear)
    {
        var list = kind == Kind.Hair ? Hair : Skin;
        var lab = Lab(albedoLinear);
        var near = list.Select(d => (Donor: d, Weight: 1 / (1 + Distance(lab, d.AlbedoLab)))).OrderByDescending(x => x.Weight).Take(Neighbours).ToList();
        string lut = near.GroupBy(x => x.Donor.Lut).OrderByDescending(g => g.Sum(x => x.Weight)).First().Key;
        var voters = near.Where(x => x.Donor.Lut == lut).ToList();
        double w = voters.Sum(x => x.Weight);
        Vector3 Mean(Func<Donor, Vector3> f) => voters.Aggregate(Vector3.Zero, (a, x) => a + f(x.Donor) * (float)(x.Weight / w));
        return new Donor(voters[0].Donor.From, Mean(d => d.Albedo), lut, Mean(d => d.Transmission), Mean(d => d.Scatter));
    }

    /// How many of the nearest game materials decide.
    public const int Neighbours = 5;

    /// How far a colour is from the nearest skin of the game's characters (the same distance as <see cref="Nearest"/>).
    /// Measured: human skin textures 0-4, Princess Ruto's cyan Zora skin 5, white and grey cloth about 13; a green
    /// tunic 33, an imported orange gi 32, navy 26, pink 25, a red dress 26, purple 57.
    public static double SkinDistance(Vector3 albedoLinear)
    {
        var lab = Lab(albedoLinear);
        double best = double.MaxValue;
        foreach (var d in Skin) best = Math.Min(best, Distance(lab, d.AlbedoLab));
        return best;
    }

    /// CIELAB distance with lightness at half weight (the hue decides more than how light a colour is).
    static double Distance(Vector3 lab, Vector3 o)
    {
        double dl = 0.5 * (lab.X - o.X), da = lab.Y - o.Y, db = lab.Z - o.Z;
        return Math.Sqrt(dl * dl + da * da + db * db);
    }

    /// Beyond this <see cref="SkinDistance"/> an image is no skin colour the game has.
    public const double SkinColourLimit = 20;

    /// A pink or magenta: red first and blue at least 12% over green (linear). No game skin is (human, Zora, Goron all
    /// have green over blue or blue first): a cartoon pink (blue 18% over green) passed <see cref="SkinColourLimit"/>
    /// at 14.9 and the skin shader glowed it blood red. Dark skin (2%) stays skin.
    public static bool IsPink(Vector3 albedoLinear) => albedoLinear.X > albedoLinear.Z && albedoLinear.Z > albedoLinear.Y * 1.12f;

    /// A colour people's skin has, pale to dark: orange in hue, neither grey nor vivid. <see cref="SkinDistance"/> takes white
    /// and grey cloth for skin as well.
    public static bool IsSkinTone(Vector3 albedoLinear)
    {
        var lab = Lab(albedoLinear); double chroma = Math.Sqrt(lab.Y * lab.Y + lab.Z * lab.Z), hue = Math.Atan2(lab.Z, lab.Y) * 180 / Math.PI;
        return lab.X > 12 && chroma is > 7 and < 55 && hue is > 20 and < 85 && SkinDistance(albedoLinear) <= SkinColourLimit;
    }

    /// The mean linear colour of an image's opaque texels (all texels when none is opaque).
    public static Vector3 MeanLinear(RgbaImage img)
    {
        double r = 0, g = 0, b = 0; int n = 0;
        var lut = ColourMath.LinearLut;
        for (int pass = 0; pass < 2 && n == 0; pass++)
            for (int i = 0; i + 3 < img.Rgba.Length; i += 4)
            {
                if (pass == 0 && img.Rgba[i + 3] < 128) continue;
                r += lut[img.Rgba[i]]; g += lut[img.Rgba[i + 1]]; b += lut[img.Rgba[i + 2]]; n++;
            }
        return n == 0 ? Vector3.Zero : new Vector3((float)(r / n), (float)(g / n), (float)(b / n));
    }

    /// CIELAB (D65) of a linear sRGB colour: (L, a, b).
    public static Vector3 Lab(Vector3 c)
    {
        double x = (0.4124 * c.X + 0.3576 * c.Y + 0.1805 * c.Z) / 0.95047, y = 0.2126 * c.X + 0.7152 * c.Y + 0.0722 * c.Z, z = (0.0193 * c.X + 0.1192 * c.Y + 0.9505 * c.Z) / 1.08883;
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
        double fx = F(x), fy = F(y), fz = F(z);
        return new Vector3((float)(116 * fy - 16), (float)(500 * (fx - fy)), (float)(200 * (fy - fz)));
    }

    /// How far a tint's hue is from a part's colour: both scaled to full brightness (a tint multiplies light, so
    /// only its hue and saturation matter), then the CIELAB distance. 0 = the same hue; Link's golden hair LUT against
    /// red hair is about 40, against green hair about 60.
    public static double TintDifference(Vector3 tintLinear, Vector3 partLinear)
    {
        static Vector3 Full(Vector3 v) { float m = MathF.Max(v.X, MathF.Max(v.Y, v.Z)); return m > 1e-5f ? v / m : Vector3.One; }
        var a = Lab(Full(tintLinear)); var b = Lab(Full(partLinear));
        return Vector3.Distance(a, b);
    }

    /// The hair materials of the game's characters (Npc_*, Enemy_*, Player_*; eyelashes and fur left out): model/material,
    /// base colour (linear), hair LUT, transmission colour, scatter colour.
    public static readonly IReadOnlyList<Donor> Hair =
    [
        new("Enemy_DungeonBoss_Kotake/Mt_Hair", V(0.534, 0.485, 0.409), "Hair_LUT_B", V(1, 1, 1), V(1, 1, 1)),
        new("Enemy_DungeonBoss_Twinrova/Mt_Hair", V(0.558, 0.511, 0.433), "Hair_LUT_B", V(1, 1, 1), V(1, 1, 1)),
        new("Enemy_MiddleBoss_IronKnuckle_Nabooru/Mt_Hair", V(0.379, 0.014, 0.02), "Hair_LUT_A", V(1, 1, 1), V(1, 1, 1)),
        new("Enemy_Moblin_Club/Mt_Hair", V(0.187, 0.139, 0.657), "Hair_LUT_F", V(1, 1, 1), V(1, 1, 1)),
        new("Enemy_Poe_Flat/Mt_Hair", V(0.578, 0.356, 0.136), "Hair_LUT_B", V(0.92, 0.67, 0.19), V(1, 0.73, 0.26)),
        new("Enemy_Stalfos/Mt_Hair", V(0.244, 0.033, 0.008), "Hair_LUT_D", V(0.604, 0.114, 0.012), V(0.871, 0.284, 0.071)),
        new("Npc_DungeonBoss_PhantomGanon/Mt_Hair", V(0.331, 0.017, 0.005), "Hair_LUT_C", V(1, 0.047, 0.008), V(0.408, 0.204, 0.119)),
        new("Npc_Gerudo_GEN_001/Mt_Hair", V(0.25, 0.018, 0.003), "Hair_LUT_C", V(0.61, 0.07, 0.017), V(0.81, 0.09, 0.14)),
        new("Npc_Gerudo_GEN_002/Mt_Hair", V(0.25, 0.018, 0.003), "Hair_LUT_C", V(0.612, 0.071, 0.016), V(0.812, 0.09, 0.149)),
        new("Npc_Gerudo_GEN_003/Mt_Hair", V(0.233, 0.014, 0.002), "Hair_LUT_C", V(0.61, 0.07, 0.017), V(0.81, 0.09, 0.14)),
        new("Npc_Gerudo_GEN_004/Mt_Hair", V(0.3, 0.021, 0.007), "Hair_LUT_C", V(0.61, 0.07, 0.017), V(0.81, 0.09, 0.14)),
        new("Npc_Gerudo_GEN_011/Mt_Hair", V(0.242, 0.016, 0.003), "Hair_LUT_C", V(0.6, 0.07, 0.02), V(0.8, 0.1, 0.15)),
        new("Npc_Gerudo_GEU_Ganondorf_Adult/Mt_Hair", V(0.342, 0.018, 0.006), "Hair_LUT_C", V(1, 0.047, 0.008), V(0.408, 0.204, 0.118)),
        new("Npc_Gerudo_GEU_Ganondorf_Child/Mt_Hair", V(0.331, 0.017, 0.005), "Hair_LUT_C", V(1, 0.046, 0.008), V(0.408, 0.204, 0.119)),
        new("Npc_Gerudo_GEU_Nabooru/Mt_Hair", V(0.297, 0.01, 0.013), "Hair_LUT_C", V(0.72, 0.06, 0.02), V(0.69, 0.09, 0.17)),
        new("Npc_Goron_GON_001/Mt_Hair", V(0.582, 0.499, 0.369), "Hair_LUT_A", V(0.96, 0.71, 0.63), V(0.98, 0.71, 0.72)),
        new("Npc_Goron_GOU_Biggoron/Mt_Hair", V(0.579, 0.494, 0.364), "Hair_LUT_A", V(0.96, 0.71, 0.63), V(0.98, 0.71, 0.72)),
        new("Npc_Goron_GOU_Darunia/Mt_Hair", V(0.562, 0.447, 0.277), "Hair_LUT_A", V(0.96, 0.71, 0.63), V(0.98, 0.71, 0.72)),
        new("Npc_Hylia_MF_001/Mt_Hair", V(0.072, 0.032, 0.017), "Hair_LUT_B", V(0.18, 0.13, 0.14), V(0.16, 0.16, 0.16)),
        new("Npc_Hylia_MF_005/Mt_Hair", V(0.415, 0.362, 0.274), "Hair_LUT_A", V(0.522, 0.396, 0.255), V(0.306, 0.22, 0.129)),
        new("Npc_Hylia_ML_001/Mt_Hair", V(0.056, 0.036, 0.029), "Hair_LUT_B", V(0.242, 0.061, 0.061), V(1, 0.319, 0.076)),
        new("Npc_Hylia_ML_002/Mt_Hair", V(0.171, 0.026, 0.004), "Hair_LUT_A", V(0.242, 0.061, 0.061), V(1, 0.319, 0.076)),
        new("Npc_Hylia_ML_003/Mt_Hair", V(0.054, 0.02, 0.007), "Hair_LUT_A", V(0.198, 0.127, 0.095), V(0.434, 0.27, 0.249)),
        new("Npc_Hylia_ML_004/Mt_Hair", V(0.066, 0.021, 0.016), "Hair_LUT_A", V(0.159, 0.045, 0.014), V(0.34, 0.14, 0.12)),
        new("Npc_Hylia_MM_001/Mt_Hair", V(0.064, 0.034, 0.021), "Hair_LUT_B", V(1, 1, 1), V(1, 1, 1)),
        new("Npc_Hylia_MM_002/Mt_Hair", V(0.143, 0.067, 0.033), "Hair_LUT_B", V(0.271, 0.043, 0.043), V(0.192, 0.082, 0.082)),
        new("Npc_Hylia_MM_003/Mt_Hair", V(0.133, 0.057, 0), "Hair_LUT_A", V(0.25, 0.06, 0.06), V(1, 0.32, 0.075)),
        new("Npc_Hylia_MM_004/Mt_Hair", V(0.078, 0.021, 0.018), "Hair_LUT_B", V(0.463, 0.122, 0.122), V(0.612, 0.173, 0.047)),
        new("Npc_Hylia_MM_006/Mt_Hair", V(0.078, 0.021, 0.018), "Hair_LUT_B", V(0.463, 0.161, 0.122), V(0.612, 0.173, 0.047)),
        new("Npc_Hylia_MN_001/Mt_Hair", V(0.064, 0.014, 0.005), "Hair_LUT_B", V(0.242, 0.061, 0.061), V(1, 0.319, 0.076)),
        new("Npc_Hylia_MN_003/Mt_Hair", V(0.17, 0.042, 0.003), "Hair_LUT_A", V(0.53, 0.19, 0), V(0.38, 0.12, 0)),
        new("Npc_Hylia_MN_004/Mt_Hair", V(0.04, 0.02, 0.014), "Hair_LUT_B", V(1, 1, 1), V(1, 1, 1)),
        new("Npc_Hylia_MN_005/Mt_Hair", V(0.061, 0.023, 0.006), "Hair_LUT_B", V(0.242, 0.061, 0.061), V(1, 0.319, 0.076)),
        new("Npc_Hylia_MN_006/Mt_Hair", V(0.175, 0.041, 0.019), "Hair_LUT_D", V(0.282, 0.008, 0.012), V(0.322, 0.549, 0.047)),
        new("Npc_Hylia_MN_007/Mt_Hair", V(0.137, 0.049, 0.038), "Hair_LUT_D", V(0.243, 0.063, 0.063), V(1, 0.318, 0.075)),
        new("Npc_Hylia_MN_008/Mt_Hair", V(0.104, 0.031, 0.016), "Hair_LUT_B", V(0.157, 0.043, 0.02), V(0.345, 0.141, 0.125)),
        new("Npc_Hylia_MN_103/Mt_Hair", V(0.425, 0.066, 0.002), "Hair_LUT_A", V(1, 0.333, 0), V(0.722, 0.239, 0)),
        new("Npc_Hylia_MN_104/Mt_Hair", V(0.07, 0.022, 0.01), "Hair_LUT_B", V(0.463, 0.122, 0.122), V(0.612, 0.173, 0.047)),
        new("Npc_Hylia_MO_002/Mt_Hair", V(0.216, 0.213, 0.24), "Hair_LUT_F", V(0.18, 0.23, 0.28), V(0.53, 0.56, 0.77)),
        new("Npc_Hylia_MSP_001/Mt_Hair", V(0.221, 0.045, 0.016), "Hair_LUT_A", V(0.242, 0.061, 0.061), V(1, 0.319, 0.076)),
        new("Npc_Hylia_MSP_002/Mt_Hair", V(0.182, 0.031, 0.009), "Hair_LUT_A", V(0.243, 0.063, 0.063), V(1, 0.306, 0.075)),
        new("Npc_Hylia_MS_001/Mt_Hair", V(0.356, 0.028, 0.011), "Hair_LUT_C", V(0.502, 0.27, 0.176), V(0.369, 0.369, 0.369)),
        new("Npc_Hylia_MU_001/Mt_Hair", V(0.437, 0.238, 0.158), "Hair_LUT_B", V(0.11, 0.071, 0.078), V(0.061, 0.029, 0.029)),
        new("Npc_Hylia_MU_004/Mt_Hair", V(0.45, 0.436, 0.406), "Hair_LUT_A", V(0.716, 0.638, 0.612), V(0.838, 0.78, 0.745)),
        new("Npc_Hylia_MU_Dampe/Mt_Hair", V(0.675, 0.578, 0.468), "Hair_LUT_A", V(0.345, 0.29, 0.267), V(0.412, 0.369, 0.329)),
        new("Npc_Hylia_MU_Ingo_Adult/Mt_Hair", V(0.09, 0.038, 0.01), "Hair_LUT_A", V(0.4, 0.16, 0.07), V(0.47, 0.14, 0.13)),
        new("Npc_Hylia_MU_Ingo_Child/Mt_Hair", V(0.09, 0.038, 0.01), "Hair_LUT_B", V(0.4, 0.16, 0.07), V(0.47, 0.14, 0.13)),
        new("Npc_Hylia_MU_Rauru/Mt_Hair", V(0.692, 0.595, 0.479), "Hair_LUT_A", V(0.424, 0.388, 0.333), V(0.859, 0.725, 0.631)),
        new("Npc_Hylia_MU_Talon/Mt_Hair", V(0.094, 0.046, 0.025), "Hair_LUT_B", V(0.58, 0.11, 0.07), V(0.47, 0.14, 0.13)),
        new("Npc_Hylia_MX_001/Mt_Hair", V(0.06, 0.026, 0.015), "Hair_LUT_B", V(0.35, 0.11, 0.04), V(0.34, 0.14, 0.12)),
        new("Npc_Hylia_MX_002/Mt_Hair", V(0.04, 0.019, 0.012), "Hair_LUT_A", V(0.159, 0.045, 0.014), V(0.34, 0.14, 0.12)),
        new("Npc_Hylia_WC_Malon_Child/Mt_Hair", V(0.472, 0.105, 0.022), "Hair_LUT_D", V(0.69, 0.24, 0.16), V(0.65, 0.26, 0.17)),
        new("Npc_Hylia_WF_001/Mt_Hair", V(0.034, 0.025, 0.005), "Hair_LUT_A", V(0.454, 0.638, 0.27), V(1, 0.651, 0.238)),
        new("Npc_Hylia_WF_002/Mt_Hair", V(0.07, 0.031, 0.016), "Hair_LUT_A", V(0.039, 0.016, 0.016), V(0.043, 0.024, 0.024)),
        new("Npc_Hylia_WF_003/Mt_Hair", V(0.037, 0.026, 0.005), "Hair_LUT_A", V(0.638, 0.27, 0.27), V(1, 0.651, 0.238)),
        new("Npc_Hylia_WF_004/Mt_Hair", V(0.334, 0.176, 0.047), "Hair_LUT_A", V(0.041, 0.017, 0.017), V(0.042, 0.022, 0.022)),
        new("Npc_Hylia_WF_005/Mt_Hair", V(0.165, 0.048, 0.011), "Hair_LUT_A", V(0.564, 0.197, 0.197), V(0.645, 0.148, 0.027)),
        new("Npc_Hylia_WF_006/Mt_Hair", V(0.037, 0.026, 0.005), "Hair_LUT_A", V(0.45, 0.64, 0.27), V(1, 0.65, 0.24)),
        new("Npc_Hylia_WN_001/Mt_Hair", V(0.162, 0.013, 0.005), "Hair_LUT_C", V(0.35, 0.13, 0.06), V(0.694, 0.389, 0.389)),
        new("Npc_Hylia_WN_002/Mt_Hair", V(0.159, 0.049, 0.015), "Hair_LUT_B", V(1, 0.078, 0.031), V(1, 0.153, 0.075)),
        new("Npc_Hylia_WN_003/Mt_Hair", V(0.284, 0.127, 0.029), "Hair_LUT_A", V(0.522, 0.396, 0.255), V(0.306, 0.22, 0.129)),
        new("Npc_Hylia_WN_004/Mt_Hair", V(0.186, 0.107, 0.018), "Hair_LUT_A", V(0.888, 0.621, 0.052), V(1, 0.69, 0.333)),
        new("Npc_Hylia_WN_005/Mt_Hair", V(0.06, 0.038, 0.017), "Hair_LUT_B", V(0.329, 0.235, 0.11), V(0.408, 0.325, 0.255)),
        new("Npc_Hylia_WN_006/Mt_Hair", V(0.113, 0.04, 0.007), "Hair_LUT_D", V(0.384, 0.173, 0.086), V(0.337, 0.153, 0.039)),
        new("Npc_Hylia_WN_007/Mt_Hair", V(0.075, 0.023, 0.018), "Hair_LUT_C", V(0.333, 0.078, 0.039), V(0.671, 0.298, 0.255)),
        new("Npc_Hylia_WN_008/Mt_Hair", V(0.069, 0.033, 0.175), "Hair_LUT_C", V(0.35, 0.13, 0.06), V(0.694, 0.389, 0.389)),
        new("Npc_Hylia_WN_Malon_Adult/Mt_Hair", V(0.501, 0.126, 0.023), "Hair_LUT_D", V(0.799, 0.175, 0.11), V(0.759, 0.304, 0.226)),
        new("Npc_Hylia_WO_001/Mt_Hair", V(0.327, 0.292, 0.272), "Hair_LUT_G", V(0.521, 0.396, 0.253), V(0.305, 0.218, 0.129)),
        new("Npc_Hylia_WU_001/Mt_Hair", V(0.138, 0.11, 0.069), "Hair_LUT_B", V(0.58, 0.69, 0.54), V(0.59, 0.72, 0.52)),
        new("Npc_Hylia_WU_002/Mt_Hair", V(0.091, 0.047, 0.029), "Hair_LUT_A", V(0.49, 0.045, 0.045), V(0.201, 0.065, 0.065)),
        new("Npc_Hylia_WU_Impa/Mt_Hair", V(0.3, 0.307, 0.366), "Hair_LUT_F", V(0.449, 0.795, 0.871), V(0.554, 0.665, 1)),
        new("Npc_Hylia_WU_Sheik/Mt_Hair", V(0.349, 0.277, 0.082), "Hair_LUT_E", V(0.61, 0.42, 0.1), V(1, 0.36, 0)),
        new("Npc_Hylia_WU_Zelda_Adult/Mt_Hair", V(0.567, 0.389, 0.072), "Hair_LUT_E", V(1, 0.392, 0), V(0.791, 0.312, 0)),
        new("Npc_Hylia_WU_Zelda_Child/Mt_Hairs", V(0.423, 0.231, 0.05), "Hair_LUT_A", V(0.5, 0.169, 0.017), V(0.402, 0.156, 0.027)),
        new("Npc_Hylia_WX_001/Mt_Hair", V(0.062, 0.027, 0.016), "Hair_LUT_B", V(0.21, 0.15, 0.087), V(0.62, 0.67, 0.038)),
        new("Npc_Hylia_WX_002/Mt_Hair", V(0.079, 0.022, 0.007), "Hair_LUT_B", V(0.463, 0.122, 0.122), V(0.612, 0.173, 0.047)),
        new("Npc_Kokiri_MC_001/Mt_Hair", V(0.511, 0.089, 0.001), "Hair_LUT_D", V(0.69, 0.24, 0.16), V(0.65, 0.26, 0.17)),
        new("Npc_Kokiri_MC_002/Mt_Hair", V(0.462, 0.079, 0.002), "Hair_LUT_A", V(0.69, 0.24, 0.16), V(0.65, 0.26, 0.17)),
        new("Npc_Kokiri_MC_003/Mt_Hair", V(0.412, 0.207, 0.051), "Hair_LUT_A", V(0.791, 0.349, 0.043), V(0.832, 0.097, 0.058)),
        new("Npc_Kokiri_MC_004/Mt_Hair", V(0.138, 0.155, 0.056), "Hair_LUT_D", V(0.135, 0.162, 0.095), V(0.102, 0.159, 0.072)),
        new("Npc_Kokiri_MC_Mido/Mt_Hair", V(0.532, 0.102, 0.002), "Hair_LUT_D", V(0.69, 0.24, 0.16), V(0.65, 0.26, 0.17)),
        new("Npc_Kokiri_WC_001/Mt_Hair", V(0.367, 0.077, 0.003), "Hair_LUT_D", V(0.69, 0.24, 0.16), V(0.65, 0.26, 0.17)),
        new("Npc_Kokiri_WC_002/Mt_Hair", V(0.391, 0.235, 0.017), "Hair_LUT_A", V(0.69, 0.24, 0.16), V(0.65, 0.26, 0.17)),
        new("Npc_Kokiri_WC_Fado/Mt_Hair", V(0.249, 0.214, 0.023), "Hair_LUT_B", V(0.89, 0.89, 0.146), V(0.787, 0.65, 0.081)),
        new("Npc_Kokiri_WC_Saria/Mt_Hair", V(0.179, 0.225, 0.012), "Hair_LUT_G", V(0.464, 0.631, 0.098), V(0.457, 0.658, 0.034)),
        new("Npc_U_GreatFairy/Mt_Hair", V(0.441, 0.018, 0.07), "Hair_LUT_C", V(1, 0.074, 0.074), V(0.665, 0.041, 0.018)),
        new("Player_Adult/Mt_Hairs", V(0.314, 0.171, 0.035), "Hair_LUT_A", V(0.5, 0.169, 0.017), V(0.402, 0.156, 0.027)),
    ];

    /// The skin and face materials of the game's characters that scatter through a skin LUT: model/material, base
    /// colour (linear), skin LUT, transmission colour (their scatter colour is the LUT).
    public static readonly IReadOnlyList<Donor> Skin =
    [
        new("Enemy_DungeonBoss_Kotake/Mt_Face", V(0.301, 0.216, 0.049), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Enemy_DungeonBoss_Twinrova/Mt_Face", V(0.304, 0.234, 0.077), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Enemy_DungeonBoss_Twinrova/Mt_Skin", V(0.288, 0.234, 0.063), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Gerudo_GEN_004/Mt_Face", V(0.246, 0.078, 0.026), "Skin_LUT_A", V(0.91, 0.48, 0.05), V(1, 1, 1)),
        new("Npc_Gerudo_GEN_004/Mt_Skin", V(0.286, 0.132, 0.041), "Skin_LUT_A", V(0.91, 0.48, 0.05), V(1, 1, 1)),
        new("Npc_Gerudo_GEU_Ganondorf_Adult/Mt_Face", V(0.133, 0.059, 0.02), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Gerudo_GEU_Ganondorf_Child/Mt_Face", V(0.19, 0.102, 0.033), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Gerudo_GEU_Nabooru/Mt_Face", V(0.243, 0.07, 0.023), "Skin_LUT_A", V(1, 0.533, 0), V(1, 1, 1)),
        new("Npc_Gerudo_GEU_Nabooru/Mt_Skin_Body", V(0.279, 0.116, 0.049), "Skin_LUT_A", V(1, 0.533, 0), V(1, 1, 1)),
        new("Npc_Goron_GON_001/Mt_Face", V(0.389, 0.235, 0.067), "Skin_LUT_C", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Goron_GON_001/Mt_Skin", V(0.391, 0.197, 0.036), "Skin_LUT_C", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Goron_GOU_Darunia/Mt_Body", V(0.447, 0.227, 0.047), "Skin_LUT_C", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Goron_GOU_Darunia/Mt_Face", V(0.334, 0.188, 0.054), "Skin_LUT_C", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MF_001/Mt_Face", V(0.364, 0.207, 0.102), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MF_001/Mt_Skin", V(0.434, 0.265, 0.136), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MF_005/Mt_Face", V(0.45, 0.268, 0.134), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MF_005/Mt_Skin", V(0.452, 0.278, 0.141), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_ML_001/Mt_Face", V(0.35, 0.217, 0.116), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_ML_001/Mt_Skin", V(0.431, 0.256, 0.128), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_ML_002/Mt_Face", V(0.41, 0.218, 0.12), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_ML_002/Mt_Skin", V(0.467, 0.275, 0.151), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_ML_003/Mt_Face", V(0.257, 0.137, 0.072), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_ML_004/Mt_Face", V(0.316, 0.176, 0.091), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MM_001/Mt_Face", V(0.304, 0.165, 0.076), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MM_001/Mt_Skin", V(0.358, 0.195, 0.089), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MM_002/Mt_Face", V(0.397, 0.213, 0.094), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MM_002/Mt_Skin", V(0.525, 0.293, 0.13), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MM_003/Mt_Face", V(0.279, 0.139, 0.057), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MM_003/Mt_Skin", V(0.43, 0.238, 0.11), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MM_004/Mt_Face", V(0.232, 0.117, 0.058), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MM_004/Mt_Skin", V(0.423, 0.24, 0.113), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MM_006/Mt_Face", V(0.313, 0.154, 0.054), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_001/Mt_Face", V(0.328, 0.17, 0.095), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_001/Mt_Skin_Body", V(0.429, 0.253, 0.141), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_003/Mt_Face", V(0.386, 0.192, 0.072), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_003/Mt_Skin", V(0.518, 0.326, 0.138), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_004/Mt_Face", V(0.356, 0.227, 0.109), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_004/Mt_Skin", V(0.556, 0.378, 0.182), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_005/Mt_Face", V(0.31, 0.241, 0.088), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_006/Mt_Face", V(0.279, 0.189, 0.097), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_006/Mt_Skin", V(0.424, 0.347, 0.191), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_007/Mt_Face", V(0.32, 0.146, 0.088), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_007/Mt_Skin_Body", V(0.429, 0.252, 0.141), "Skin_LUT_A", V(1, 0.029, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_008/Mt_Skin_Body", V(0.429, 0.253, 0.141), "Skin_LUT_A", V(1, 0.029, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_014/Mt_Skin_Body", V(0.436, 0.265, 0.129), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_101/Mt_Face", V(0.343, 0.27, 0.19), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_101/Mt_Skin", V(0.331, 0.261, 0.184), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_102/Mt_Face", V(0.421, 0.272, 0.177), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_102/Mt_Skin", V(0.419, 0.264, 0.172), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_103/Mt_Face", V(0.344, 0.187, 0.088), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_103/Mt_Skin", V(0.444, 0.297, 0.15), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_104/Mt_Face", V(0.331, 0.129, 0.042), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MN_104/Mt_Skin_Body", V(0.457, 0.192, 0.062), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MO_001/Mt_Face", V(0.477, 0.272, 0.156), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MO_001/Mt_Skin", V(0.459, 0.264, 0.154), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MO_002/Mt_Face", V(0.379, 0.214, 0.151), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MS_001/Mt_Face", V(0.395, 0.208, 0.098), "Skin_LUT_A", V(0.474, 0.036, 0), V(1, 1, 1)),
        new("Npc_Hylia_MS_001/Mt_Skin", V(0.369, 0.218, 0.118), "Skin_LUT_A", V(0.474, 0.036, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_001/Mt_Face", V(0.505, 0.316, 0.191), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_001/Mt_Skin", V(0.563, 0.387, 0.236), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_003/Mt_Face", V(0.411, 0.212, 0.098), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_003/Mt_Skin", V(0.387, 0.211, 0.098), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_004/Mt_Face", V(0.237, 0.189, 0.103), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_004/Mt_Skin", V(0.252, 0.202, 0.104), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_005/Mt_Skin", V(0.209, 0.221, 0.114), "Skin_LUT_A", V(1, 0.029, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_Dampe/Mt_Body", V(0.294, 0.186, 0.098), "Skin_LUT_A", V(0.709, 0.367, 0.004), V(1, 1, 1)),
        new("Npc_Hylia_MU_Dampe/Mt_Face", V(0.333, 0.222, 0.116), "Skin_LUT_A", V(0.709, 0.17, 0.004), V(1, 1, 1)),
        new("Npc_Hylia_MU_Ingo_Adult/Mt_Face", V(0.302, 0.167, 0.067), "Skin_LUT_A", V(0.86, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_Ingo_Adult/Mt_Skin", V(0.447, 0.294, 0.127), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_Ingo_Child/Mt_Face", V(0.298, 0.165, 0.066), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_Ingo_Child/Mt_Skin", V(0.442, 0.286, 0.123), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_Rauru/Mt_Face", V(0.487, 0.317, 0.164), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_Rauru/Mt_Skin", V(0.473, 0.311, 0.157), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_Talon/Mt_Face", V(0.335, 0.172, 0.089), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MU_Talon/Mt_Skin", V(0.418, 0.232, 0.128), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MX_001/Mt_Face", V(0.401, 0.214, 0.118), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MX_001/Mt_Skin", V(0.418, 0.234, 0.13), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MX_002/Mt_Face", V(0.286, 0.143, 0.079), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MX_003/Mt_Face", V(0.438, 0.241, 0.132), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_MX_003/Mt_Skin", V(0.402, 0.222, 0.123), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WC_Malon_Child/Mt_Face", V(0.474, 0.244, 0.122), "Skin_LUT_A", V(1, 0.349, 0.361), V(1, 1, 1)),
        new("Npc_Hylia_WC_Malon_Child/Mt_Skin", V(0.517, 0.292, 0.147), "Skin_LUT_A", V(1, 0.349, 0.361), V(1, 1, 1)),
        new("Npc_Hylia_WF_001/Mt_Face", V(0.361, 0.234, 0.133), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WF_001/Mt_Skin_Body", V(0.461, 0.307, 0.17), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WF_002/Mt_Face", V(0.361, 0.215, 0.113), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WF_002/Mt_Skin_Body", V(0.505, 0.336, 0.184), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WF_004/Mt_Face", V(0.422, 0.259, 0.106), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WF_004/Mt_Skin_Body", V(0.461, 0.317, 0.144), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WF_005/Mt_Face", V(0.372, 0.218, 0.1), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WF_006/Mt_Face", V(0.366, 0.226, 0.121), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WN_001/Mt_Face", V(0.504, 0.26, 0.132), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WN_001/Mt_Skin", V(0.646, 0.388, 0.194), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WN_002/Mt_Face", V(0.458, 0.25, 0.124), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WN_002/Mt_Skin", V(0.644, 0.389, 0.194), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WN_003/Mt_Face", V(0.517, 0.283, 0.124), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WN_005/Mt_Face", V(0.466, 0.263, 0.127), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WN_005/Mt_Skin", V(0.659, 0.399, 0.187), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WN_006/Mt_Face", V(0.484, 0.262, 0.121), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WN_007/Mt_Face", V(0.328, 0.168, 0.089), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WN_007/Mt_Skin", V(0.434, 0.26, 0.136), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WN_Malon_Adult/Mt_Face", V(0.48, 0.222, 0.111), "Skin_LUT_A", V(1, 0.035, 0.036), V(1, 1, 1)),
        new("Npc_Hylia_WN_Malon_Adult/Mt_Skin", V(0.467, 0.232, 0.102), "Skin_LUT_A", V(1, 0.035, 0.036), V(1, 1, 1)),
        new("Npc_Hylia_WO_001/Mt_Face", V(0.331, 0.219, 0.112), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WO_001/Mt_Skin", V(0.436, 0.292, 0.106), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WU_001/Mt_Face", V(0.336, 0.236, 0.117), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WU_001/Mt_Skin", V(0.426, 0.322, 0.17), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WU_002/Mt_Face", V(0.369, 0.209, 0.122), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WU_002/Mt_Skin", V(0.516, 0.323, 0.19), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WU_Impa/Mt_Face", V(0.286, 0.212, 0.152), "Skin_LUT_A", V(0.94, 0.74, 0), V(1, 1, 1)),
        new("Npc_Hylia_WU_Impa/Mt_Skin", V(0.235, 0.135, 0.054), "Skin_LUT_A", V(0.94, 0.74, 0), V(1, 1, 1)),
        new("Npc_Hylia_WU_Sheik/Mt_Face", V(0.396, 0.249, 0.155), "Skin_LUT_A", V(0.55, 0.5, 0.51), V(1, 1, 1)),
        new("Npc_Hylia_WU_Sheik/Mt_Skin", V(0.433, 0.253, 0.142), "Skin_LUT_A", V(0.94, 0.22, 0.12), V(1, 1, 1)),
        new("Npc_Hylia_WU_Zelda_Adult/Mt_Face", V(0.496, 0.288, 0.155), "Skin_LUT_A", V(0.55, 0.5, 0.51), V(1, 1, 1)),
        new("Npc_Hylia_WU_Zelda_Adult/Mt_Skin", V(0.594, 0.397, 0.279), "Skin_LUT_A", V(0.549, 0.502, 0.51), V(1, 1, 1)),
        new("Npc_Hylia_WU_Zelda_Child/Mt_Face", V(0.489, 0.291, 0.168), "Skin_LUT_A", V(1, 0.35, 0.36), V(1, 1, 1)),
        new("Npc_Hylia_WU_Zelda_Child/Mt_Skin", V(0.581, 0.383, 0.264), "Skin_LUT_A", V(1, 0.35, 0.36), V(1, 1, 1)),
        new("Npc_Hylia_WX_001/Mt_Face", V(0.314, 0.15, 0.102), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WX_001/Mt_Skin", V(0.479, 0.28, 0.187), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WX_002/Mt_Face", V(0.32, 0.156, 0.105), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Hylia_WX_002/Mt_Skin", V(0.49, 0.274, 0.18), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_MC_001/Mt_Face", V(0.458, 0.206, 0.097), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_MC_001/Mt_Skin", V(0.376, 0.213, 0.116), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_MC_002/Mt_Face", V(0.409, 0.149, 0.067), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_MC_002/Mt_Skin", V(0.377, 0.214, 0.117), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_MC_003/Mt_Face", V(0.421, 0.208, 0.078), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_MC_004/Mt_Face", V(0.265, 0.156, 0.079), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_MC_Mido/Mt_Face", V(0.472, 0.243, 0.129), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_MC_Mido/Mt_Skin", V(0.391, 0.246, 0.141), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_WC_001/Mt_Face", V(0.476, 0.212, 0.089), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_WC_001/Mt_Skin", V(0.491, 0.326, 0.163), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_WC_002/Mt_Face", V(0.398, 0.238, 0.084), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_WC_Fado/Mt_Face", V(0.404, 0.266, 0.101), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_WC_Fado/Mt_Skin", V(0.491, 0.327, 0.163), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_WC_Saria/Mt_Face", V(0.34, 0.222, 0.084), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_Kokiri_WC_Saria/Mt_Skin", V(0.477, 0.304, 0.15), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Npc_U_JabuJabu/Mt_Skin", V(0.147, 0.104, 0.066), "Skin_LUT_A", V(0.2, 0.17, 0.13), V(1, 1, 1)),
        new("Npc_Zora_ZN_001/Mt_Face", V(0.146, 0.261, 0.234), "Skin_LUT_B", V(0.076, 0.624, 1), V(1, 1, 1)),
        new("Npc_Zora_ZN_001/Mt_Skin", V(0.126, 0.251, 0.214), "Skin_LUT_B", V(0.076, 0.624, 1), V(1, 1, 1)),
        new("Npc_Zora_ZU_KingZora/Mt_Body", V(0.109, 0.256, 0.221), "Skin_LUT_B", V(0.07, 0.61, 1), V(1, 1, 1)),
        new("Npc_Zora_ZU_KingZora/Mt_Face", V(0.11, 0.245, 0.222), "Skin_LUT_B", V(0.07, 0.61, 1), V(1, 1, 1)),
        new("Npc_Zora_ZU_Ruto_Adult/Mt_Face", V(0.01, 0.072, 0.086), "Skin_LUT_B", V(0.34, 0.41, 0.75), V(1, 1, 1)),
        new("Npc_Zora_ZU_Ruto_Adult/Mt_Skin_Body", V(0.153, 0.247, 0.239), "Skin_LUT_B", V(0.29, 0.66, 0.83), V(1, 1, 1)),
        new("Npc_Zora_ZU_Ruto_Adult/Mt_Skin_Fin", V(0.279, 0.468, 0.485), "Skin_LUT_B", V(0.17, 1, 0.88), V(1, 1, 1)),
        new("Npc_Zora_ZU_Ruto_Child/Mt_Face", V(0.041, 0.142, 0.132), "Skin_LUT_B", V(0.341, 0.412, 0.749), V(1, 1, 1)),
        new("Npc_Zora_ZU_Ruto_Child/Mt_Skin", V(0.119, 0.361, 0.339), "Skin_LUT_B", V(0.29, 0.659, 0.831), V(1, 1, 1)),
        new("Player_Adult/Mt_Face", V(0.308, 0.158, 0.075), "Skin_LUT_A", V(1, 0.03, 0), V(1, 1, 1)),
        new("Player_Child/Mt_Face", V(0.395, 0.219, 0.107), "Skin_LUT_A", V(1, 0.029, 0), V(1, 1, 1)),
        new("Player_Child/Mt_Skin", V(0.406, 0.252, 0.133), "Skin_LUT_A", V(1, 0.029, 0), V(1, 1, 1)),
    ];
}
