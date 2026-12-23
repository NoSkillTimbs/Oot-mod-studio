using OpenTK.Graphics.OpenGL4;

namespace OotModStudio.Preview.Render;

/// What a texture does past its edges is the material's choice, not the texture's (one texture can be clamped on one
/// part and repeated on another), so it is set where the texture is bound. Uploaded textures repeat; the other ways are
/// GL sampler objects, one for each pair of edges.
public partial class ModelViewport
{
    readonly Dictionary<(TextureEdge, TextureEdge), int> _edgeSamplers = [];

    /// Sets the edges of the texture bound to <paramref name="unit"/> as the material's sampler has them.
    void BindEdges(int unit, PreviewMaterial? m, string? sampler)
    {
        var edges = sampler != null && m?.Uvs is { } uvs ? uvs.EdgesOf(sampler) : default;
        GL.BindSampler(unit, edges == default ? 0 : EdgeSampler(edges));
    }

    int EdgeSampler((TextureEdge U, TextureEdge V) e)
    {
        if (_edgeSamplers.TryGetValue(e, out int s)) return s;
        static int Wrap(TextureEdge x) => (int)(x switch { TextureEdge.Mirror => TextureWrapMode.MirroredRepeat, TextureEdge.Clamp => TextureWrapMode.ClampToEdge, _ => TextureWrapMode.Repeat });
        s = GL.GenSampler();
        GL.SamplerParameter(s, SamplerParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.SamplerParameter(s, SamplerParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.SamplerParameter(s, SamplerParameterName.TextureWrapS, Wrap(e.U));
        GL.SamplerParameter(s, SamplerParameterName.TextureWrapT, Wrap(e.V));
        if (_maxAniso > 1) GL.SamplerParameter(s, (SamplerParameterName)0x84FE, MathF.Min(8f, _maxAniso));
        return _edgeSamplers[e] = s;
    }

    void ReleaseEdges()
    {
        foreach (int s in _edgeSamplers.Values) GL.DeleteSampler(s);
        _edgeSamplers.Clear();
    }
}
