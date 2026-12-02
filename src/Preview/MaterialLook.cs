using System.Numerics;

namespace OotModStudio.Preview;

/// How a part's alpha is used (see GLOSSARY: Transparency).
public enum Transparency { Solid, CutOut, SeeThrough }

/// One rule for a game material's effective base colour and transparency, read by the viewer (ModelViewport), the
/// glTF exporter and the import's material resolver, so the three can't drift apart.
public static class MaterialLook
{
    /// Solid, cut-out (alpha test) or see-through (translucent render state).
    public static Transparency TransparencyOf(PreviewMaterial m) =>
        m.AlphaTest ? Transparency.CutOut : m.Translucent ? Transparency.SeeThrough : Transparency.Solid;

    /// Alpha below which a texel is dropped when drawing: the cut-out threshold; almost-empty texels for see-through
    /// parts (eye shadow, glass); never for solid parts (Zora skin keeps other data in alpha).
    public static float DiscardBelow(PreviewMaterial? m) => m == null ? 0.5f : TransparencyOf(m) switch
    {
        Transparency.CutOut => m.AlphaRef,
        Transparency.SeeThrough => 0.1f,
        _ => 0f,
    };

    /// The material's base colour as a constant (linear RGB), or null when its base colour texture gives it.
    /// A shader that takes its albedo from a constant (ns_albedo_select 110..115) always uses that constant. Otherwise
    /// the texture is used; only when it is referenced but can't be had (Young Link's hair names a texture the game never
    /// shipped) does ns_param_color0 stand in. Without any albedo reference ns_param_color0 is not a base colour
    /// (on skin it's the scatter colour, red), so nothing is returned.
    public static Vector3? ConstantColour(PreviewMaterial m, bool textureAvailable)
    {
        if (m.ConstantAlbedo is { } c) return c;
        if (textureAvailable) return null;
        return m.Albedo != null ? m.ParamColor0 : null;
    }

    /// True when the base colour comes from the texture (not overridden by a constant).
    public static bool UsesTexture(PreviewMaterial m) => m.ConstantAlbedo == null;

    /// glTF alphaMode / alphaCutoff for the material, given whether its image has any transparent texels.
    public static (string Mode, float? Cutoff) Gltf(PreviewMaterial m, bool imageHasAlpha) =>
        !imageHasAlpha ? ("OPAQUE", null) : TransparencyOf(m) switch
        {
            Transparency.CutOut => ("MASK", m.AlphaRef),
            Transparency.SeeThrough => ("BLEND", null),
            _ => ("OPAQUE", null),
        };
}
