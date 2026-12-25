namespace OotModStudio.Preview;

/// How the preview draws one of the game's eye layers (preview only: nothing here is written into mods); when
/// each is drawn: <see cref="EyeLayers.Passes"/>.
public enum EyeLayer
{
    /// Not an eye overlay: drawn as every other material (the iris Mt_Eye_Inner is one of these).
    None,
    /// The lid's shadow (Mt_EyeShadow / Mt_Eye_Shadow): its albedo is a red-channel MASK, not a colour. Drawn as a
    /// near-black overlay whose opacity is the mask's red x <see cref="EyeLayers.ShadowStrength"/>.
    Shadow,
    /// The clear cornea shell (Mt_Eye_Outer) with no colour texture: drawn see-through with a small glossy rim.
    Cornea,
    /// A lid shadow whose mask the game doesn't have (a dozen townspeople's): there is nothing to draw. As a plain
    /// surface it would lie over the eye as a white sheet.
    Nothing,
}

/// The game's eyes are three layers its shader composes (iris, clear cornea shell, lid-shadow mask). Drawn as plain
/// colours they cover the iris with a red sheet (the mask) or a flat cap (the shell). The rule is the VideoMocap
/// project's blender_charlib.fix_eye_materials, keyed on the eye-layer names AND what the material is:
/// the shadow needs an albedo whose green and blue are (near) zero across the image; the cornea needs no albedo.
public static class EyeLayers
{
    /// The drawing passes in their order: the layer drawn in each, and what the shader's uEyeLayer is then. A layer without
    /// a pass (<see cref="EyeLayer.Nothing"/>) isn't drawn.
    public static readonly (EyeLayer Layer, int Shader)[] Passes = [(EyeLayer.None, 0), (EyeLayer.Shadow, 1), (EyeLayer.Cornea, 2)];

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

    /// The images the game's eyeball is made of (nearly every character's Mt_Eye_Inner): the iris (_a0), the white
    /// (_a1) and the mask that says where the iris is (_gn3); null for an eye drawn with one image, or not an eye.
    public static (string Iris, string White, string Mask)? Eyeball(string name, Func<string, string?> texture) =>
        IsEyeName(name) && !IsShadowName(name) && !IsCorneaName(name)
        && texture("_a0") is { } iris && texture("_a1") is { } white && texture("_gn3") is { } mask ? (iris, white, mask) : null;

    /// The material parameters that make a character's eyes theirs: most share one blue iris texture. LookParam turns its
    /// hue (x) and scales its saturation (y) and brightness (z), 0.5 leaving each as it is; TintParam is the colour of the
    /// extra light on the ring around the pupil; the larger PupilParam, the smaller the pupil; the larger SizeParam, the
    /// smaller the iris (0: no white at all, as the Zora have). Read off the game's 88 eye materials and measured in its
    /// official screenshots (adult and child Link, Zelda, Saria and Darunia, whose numbers differ most, come out within a
    /// tenth; colours with the scene's light taken out): an estimate, not the game's shader.
    public const string LookParam = "ns_param_color2", TintParam = "ns_param_color1", PupilParam = "ns_param_scalar2", SizeParam = "ns_param_scalar3";

    /// An eyeball's own colours and sizes: the parameters above.
    public sealed record EyeLook(System.Numerics.Vector4 Iris, System.Numerics.Vector3 Tint, float Pupil = 1, float Size = 1)
    {
        /// The iris image as it is, over the whole eyeball: what a picture of the finished eye needs.
        public static readonly EyeLook Plain = new(new(0.5f, 0.5f, 0.5f, 1), System.Numerics.Vector3.One);
        /// The parameter's four numbers, as the game's file holds them.
        public static byte[] Bytes(System.Numerics.Vector4 v) => System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>([v.X, v.Y, v.Z, v.W]).ToArray();
        /// From a material's parameters by name; null without them.
        public static EyeLook? From(Func<string, byte[]?> param)
        {
            static System.Numerics.Vector4? V(byte[]? b) => b is { Length: >= 16 } ? new(BitConverter.ToSingle(b, 0), BitConverter.ToSingle(b, 4), BitConverter.ToSingle(b, 8), BitConverter.ToSingle(b, 12)) : null;
            static float F(byte[]? b) => b is { Length: >= 4 } ? BitConverter.ToSingle(b, 0) : 1;
            return V(param(LookParam)) is { } look
                ? new(look, V(param(TintParam)) is { } t ? new(t.X, t.Y, t.Z) : System.Numerics.Vector3.One, F(param(PupilParam)), F(param(SizeParam))) : null;
        }
    }

    /// Distances from the eyeball's middle, in widths of its picture. In the iris picture: where the pupil and the iris
    /// end; on the eyeball: the pupil's and the iris's edge where their parameter is 1.
    const float PicturePupil = 0.18f, PictureIris = 0.33f, PupilAtOne = 0.053f, IrisAtOne = 0.235f;
    /// The mask is half grey this far out.
    const float MaskHalf = 0.27f;

    /// How much further out (or in) than <paramref name="r"/> the iris picture is read, for a pupil and iris that large.
    static float PictureScale(float r, float pupil, float iris) =>
        r <= pupil ? PicturePupil / pupil
        : r <= iris ? (PicturePupil + (r - pupil) / (iris - pupil) * (PictureIris - PicturePupil)) / r
        : PictureIris / r;

    /// The eyeball as one image: the iris, in the character's colour and size, on the white where the mask is white.
    /// (The game also moves the iris with the view, for depth; that can't be in an image.)
    public static (int W, int H, byte[] Rgba) ComposeEyeball((int W, int H, byte[] Rgba) iris, (int W, int H, byte[] Rgba) white, (int W, int H, byte[] Rgba) mask, EyeLook? look)
    {
        var l = (look ?? EyeLook.Plain).Iris;
        bool own = look != null && look != EyeLook.Plain;
        // the iris ends at the eyeball's rim at the latest, and is wider than its pupil
        float wide = look is { Size: > 0.01f } ? Math.Min(0.5f, IrisAtOne / look.Size) : 0.5f, masked = own ? Math.Max(0, look!.Size) * MaskHalf / IrisAtOne : 1;
        float pupil = Math.Min(PupilAtOne / Math.Max(0.01f, Math.Abs(look?.Pupil ?? 1)), wide * 0.9f);
        if (own) iris = (iris.W, iris.H, Recoloured(iris, l.X - 0.5f, l.Y * 2, l.Z * 2, look!.Tint));
        int w = Math.Max(iris.W, Math.Max(white.W, mask.W)), h = Math.Max(iris.H, Math.Max(white.H, mask.H));
        var px = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            float v = (y + 0.5f) / h - 0.5f;
            for (int x = 0; x < w; x++)
            {
                int at = (y * w + x) * 4;
                float u = (x + 0.5f) / w - 0.5f;
                float k = SampleAt(mask, u * masked + 0.5f, v * masked + 0.5f, 0) / 255f;
                if (own) k = Math.Clamp(k * 2 - 0.5f, 0, 1);   // a firmer edge than the mask's
                float s = own && k > 0 ? PictureScale(Math.Max(1e-4f, MathF.Sqrt(u * u + v * v)), pupil, wide) : 1;
                for (int c = 0; c < 3; c++) px[at + c] = (byte)MathF.Round(Sample(white, x, y, w, h, c) * (1 - k) + (k > 0 ? SampleAt(iris, u * s + 0.5f, v * s + 0.5f, c) * k : 0));
                px[at + 3] = 255;
            }
        });
        return (w, h, px);
    }

    /// A channel of <paramref name="t"/> where pixel x, y of a w by h image falls, blended between its pixels.
    internal static float Sample((int W, int H, byte[] Rgba) t, int x, int y, int w, int h, int c)
    {
        if (t.W == w && t.H == h) return t.Rgba[(y * w + x) * 4 + c];
        return SampleAt(t, (x + 0.5f) / w, (y + 0.5f) / h, c);
    }

    static float SampleAt((int W, int H, byte[] Rgba) t, float atU, float atV, int c)
    {
        float u = Math.Clamp(atU * t.W - 0.5f, 0, t.W - 1), v = Math.Clamp(atV * t.H - 0.5f, 0, t.H - 1);
        int x0 = (int)u, y0 = (int)v, x1 = Math.Min(x0 + 1, t.W - 1), y1 = Math.Min(y0 + 1, t.H - 1);
        float fx = u - x0, fy = v - y0;
        float P(int i, int j) => t.Rgba[(j * t.W + i) * 4 + c];
        return (P(x0, y0) * (1 - fx) + P(x1, y0) * fx) * (1 - fy) + (P(x0, y1) * (1 - fx) + P(x1, y1) * fx) * fy;
    }

    static float Linear(float s) => s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
    static byte Srgb(float l) => (byte)MathF.Round(255 * Math.Clamp(l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1 / 2.4f) - 0.055f, 0, 1));

    /// The picture with its hue turned (1 = all the way round), its saturation and brightness scaled, then the extra light (linear) on
    /// the ring: none on the pupil, full from a fifth of the picture out.
    static byte[] Recoloured((int W, int H, byte[] Rgba) iris, float turn, float saturation, float brightness, System.Numerics.Vector3 tint)
    {
        var px = (byte[])iris.Rgba.Clone();
        Parallel.For(0, iris.W * iris.H, i =>
        {
            float fx = (i % iris.W + 0.5f) / iris.W - 0.5f, fy = (i / iris.W + 0.5f) / iris.H - 0.5f;
            float ring = Math.Clamp((MathF.Sqrt(fx * fx + fy * fy) - 0.1f) / 0.1f, 0, 1);
            float r = px[i * 4] / 255f, g = px[i * 4 + 1] / 255f, b = px[i * 4 + 2] / 255f;
            float max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
            float hue = d <= 0 ? 0 : max == r ? (g - b) / d : max == g ? 2 + (b - r) / d : 4 + (r - g) / d;
            float s = Math.Clamp((max <= 0 ? 0 : d / max) * saturation, 0, 1), v = Math.Clamp(max * brightness, 0, 1);
            hue = (hue / 6 + turn) % 1; if (hue < 0) hue++;
            float Channel(float n) { float k = (n + hue * 6) % 6; return v - v * s * Math.Max(0, Math.Min(k, Math.Min(4 - k, 1))); }
            px[i * 4] = Srgb(Linear(Channel(5)) * (1 + ring * tint.X)); px[i * 4 + 1] = Srgb(Linear(Channel(3)) * (1 + ring * tint.Y)); px[i * 4 + 2] = Srgb(Linear(Channel(1)) * (1 + ring * tint.Z));
        });
        return px;
    }

    /// The lid's shadow as an image: near black, as see-through as the preview draws it.
    public static byte[] ShadowImage(byte[] mask)
    {
        byte r = Srgb(ShadowColour.X), g = Srgb(ShadowColour.Y), b = Srgb(ShadowColour.Z);
        var px = new byte[mask.Length];
        for (int i = 0; i + 3 < px.Length; i += 4) { px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = (byte)MathF.Round(mask[i] * ShadowStrength); }
        return px;
    }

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
