namespace OotModStudio.Preview;

/// How the preview draws one of the game's eye layers (preview only: nothing here is written into mods).
public enum EyeLayer
{
    /// Not an eye overlay: drawn as every other material (the iris Mt_Eye_Inner is one of these).
    None,
    /// The lid's shadow (Mt_EyeShadow / Mt_Eye_Shadow): its albedo is a red-channel MASK, not a colour. Drawn as a
    /// near-black overlay whose opacity is the mask's red x <see cref="EyeLayers.ShadowStrength"/>.
    Shadow,
    /// The clear cornea shell (Mt_Eye_Outer) with no colour texture: drawn see-through with a small glossy rim.
    Cornea,
}

/// The game's eyes are three layers its shader composes (iris, clear cornea shell, lid-shadow mask). Drawn as plain
/// colours they cover the iris with a red sheet (the mask) or a flat cap (the shell). The rule is the VideoMocap
/// project's blender_charlib.fix_eye_materials (2026-11-26), keyed on the eye-layer names AND what the material is:
/// the shadow needs an albedo whose green and blue are (near) zero across the image; the cornea needs no albedo.
public static class EyeLayers
{
    /// Opacity of the shadow where its mask is full (VideoMocap's strength).
    public const float ShadowStrength = 0.6f;
    /// The shadow's colour (linear RGB; VideoMocap's diffuse 0.02, 0.02, 0.03).
    public static readonly System.Numerics.Vector3 ShadowColour = new(0.02f, 0.02f, 0.03f);

    /// Lower-case name without underscores ("Mt_Eye_Shadow" -> "mteyeshadow").
    static string Key(string name) => name.ToLowerInvariant().Replace("_", "");

    /// An eye material by name (not lashes or brows).
    public static bool IsEyeName(string name) { var n = Key(name); return n.Contains("eye") && !n.Contains("lash") && !n.Contains("brow"); }
    public static bool IsShadowName(string name) => IsEyeName(name) && Key(name).Contains("shadow");
    public static bool IsCorneaName(string name) { var n = Key(name); return IsEyeName(name) && (n.Contains("eyeouter") || n.Contains("cornea")); }

    /// Mean R, G, B, A (0..1) over up to ~4096 sampled texels.
    public static (double R, double G, double B, double A) ChannelMeans(DecodedTexture t)
    {
        int n = Math.Min(t.Width * t.Height, t.Rgba.Length / 4);
        if (n <= 0) return default;
        int step = Math.Max(1, n / 4096);
        double r = 0, g = 0, b = 0, a = 0; int k = 0;
        for (int i = 0; i < n; i += step, k++) { int o = i * 4; r += t.Rgba[o]; g += t.Rgba[o + 1]; b += t.Rgba[o + 2]; a += t.Rgba[o + 3]; }
        double s = 255.0 * Math.Max(1, k);
        return (r / s, g / s, b / s, a / s);
    }

    /// A red-channel mask: some red, and green + blue together under a tenth of it across the image (VideoMocap's _is_mask).
    public static bool IsRedMask(DecodedTexture? t)
    {
        if (t == null) return false;
        var (r, g, b, _) = ChannelMeans(t);
        return r > 0 && g + b < 0.1 * r;
    }

    /// The texture an eye-shadow layer masks with: the one the shader's albedo sampler reads, else the albedo.
    public static string? MaskTexture(PreviewMaterial m) => m.AlbedoSlotTexture ?? m.Albedo;

    /// Which eye layer <paramref name="m"/> is. <paramref name="mask"/>: the decoded <see cref="MaskTexture"/> (null when
    /// there is none or it can't be had).
    /// Shadow: an eye-shadow-named, blended (translucent render state) material whose albedo-slot texture is a red mask
    /// (green and blue near zero: Ruto, the Zoras, Malon), or whose shader takes its alpha from that texture's red
    /// channel (ns_alpha_select 200 / ns_alpha_channel 0: Link's greyscale Mt_Player_Adult_Eyeshadow_Gn3).
    /// Cornea: an eye-outer/cornea-named, blended material with no albedo texture whose albedo, if a constant, is black
    /// (the game's Mt_Eye_Outer: ns_albedo_select 110 = ns_param_color0 = 0,0,0, added with ONE/ONE blending).
    public static EyeLayer Of(PreviewMaterial m, DecodedTexture? mask) => Of(m, mask != null, IsRedMask(mask));

    /// <see cref="Of(PreviewMaterial, DecodedTexture?)"/> with the mask texture's presence and <see cref="IsRedMask"/> known.
    public static EyeLayer Of(PreviewMaterial m, bool hasMask, bool maskIsRed)
    {
        if (!IsEyeName(m.Name) || !m.Translucent) return EyeLayer.None;
        if (IsShadowName(m.Name) && hasMask && (maskIsRed || m.AlphaChannel == 0)) return EyeLayer.Shadow;
        if (IsCorneaName(m.Name) && m.Albedo == null && (m.ConstantAlbedo is not { } c || c.Length() < 0.02f)) return EyeLayer.Cornea;
        return EyeLayer.None;
    }
}
