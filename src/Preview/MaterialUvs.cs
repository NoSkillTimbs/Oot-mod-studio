using System.Numerics;
using Syroot.NintenTools.NSW.Bfres;
using Syroot.NintenTools.NSW.Bfres.GFX;

namespace OotModStudio.Preview;

/// How a texture goes on past its edges.
public enum TextureEdge { Repeat, Mirror, Clamp }

/// Where a game material reads each of its textures: which of the file's UV sets, moved by which texture matrix, and what
/// happens past the picture's edges. The shader has numbered textures (ns_texture<N>_*), each with a sampler and a
/// coordinate; a coordinate is a UV set (ns_texcoord<K>_mapping) and, when it names one, a matrix (ns_texcoord<K>_srt ->
/// ns_tex_mtx<S>).
public sealed class MaterialUvs
{
    /// <see cref="Set"/>: 0 = _u0, 1 = _u1. <see cref="Move"/>: null when the file gives one that isn't understood.
    public readonly record struct Layout(int Coordinate, int Set, Matrix3x2? Move)
    {
        public static readonly Layout Plain = new(0, 0, Matrix3x2.Identity);
        /// Both are read at the same place on every point of a part.
        public bool SameAs(Layout o) => Coordinate == o.Coordinate || Set == o.Set && Move != null && Move == o.Move;
    }

    // the shader's samplers by number
    static readonly string[] Samplers = ["_a0", "_n0", "_r0", "_m0", "_ao0", "_s0", "_a1", "_n1"];

    readonly Dictionary<string, Layout> _layouts = new(StringComparer.Ordinal);
    readonly Dictionary<string, (TextureEdge U, TextureEdge V)> _edges = new(StringComparer.Ordinal);

    /// The layout of the material's own sampler; the first UVs as they are when the shader doesn't read it.
    public Layout Of(string sampler) => _layouts.GetValueOrDefault(sampler, Layout.Plain);
    /// The sampler's edges across and down.
    public (TextureEdge U, TextureEdge V) EdgesOf(string sampler) => _edges.GetValueOrDefault(sampler);

    /// The edges alone, every texture read on the first UVs as they are: an import's preview draws the file's own UVs
    /// under the borrowed material's textures, so only what happens past a picture's edges carries over.
    public MaterialUvs EdgesOnly()
    {
        var res = new MaterialUvs();
        foreach (var (s, e) in _edges) res._edges[s] = e;
        return res;
    }

    public static MaterialUvs Read(Material m)
    {
        var res = new MaterialUvs();
        for (int i = 0; i < (m.Samplers?.Count ?? 0) && i < (m.SamplerDict?.Count ?? 0); i++)
            res._edges[m.SamplerDict!.GetKey(i)] = (Edge(m.Samplers![i].WrapModeU), Edge(m.Samplers[i].WrapModeV));
        if (m.ShaderAssign is not { } sa) return res;
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < sa.ShaderOptions.Count; i++) options[sa.ShaderOptionDict.GetKey(i)] = sa.ShaderOptions[i];
        var own = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < sa.SamplerAssigns.Count; i++) own[sa.SamplerAssignDict.GetKey(i)] = sa.SamplerAssigns[i] ?? "";
        int Option(string name, int none) => int.TryParse(options.GetValueOrDefault(name), out int v) ? v : none;

        for (int n = 0; n < Samplers.Length; n++)
        {
            int s = Option($"ns_texture{n}_sampler", n);
            if (s < 0 || s >= Samplers.Length || own.GetValueOrDefault(Samplers[s]) is not { Length: > 0 } sampler) continue;
            int coord = Option($"ns_texture{n}_texcoord", 0), matrix = Option($"ns_texcoord{coord}_srt", -1);
            res._layouts.TryAdd(sampler, new Layout(coord, Option($"ns_texcoord{coord}_mapping", 0), matrix < 0 ? Matrix3x2.Identity : Matrix(m, $"ns_tex_mtx{matrix}")));
        }
        return res;
    }

    static TextureEdge Edge(TexClamp c) => c switch { TexClamp.Repeat => TextureEdge.Repeat, TexClamp.Mirror => TextureEdge.Mirror, _ => TextureEdge.Clamp };

    /// A texture matrix parameter (mode, scale, rotation, translation) in Maya's order (mode 0). Null for a turned one or
    /// another mode.
    static Matrix3x2? Matrix(Material m, string name)
    {
        if (m.ShaderParams?.FirstOrDefault(p => p.Name == name) is not { } q || m.ShaderParamData is not { } d || q.DataOffset + 24 > d.Length) return null;
        float F(int i) => BitConverter.ToSingle(d, q.DataOffset + i * 4);
        if (BitConverter.ToInt32(d, q.DataOffset) != 0 || F(3) != 0) return null;
        float sx = F(1), sy = F(2);
        return new Matrix3x2(sx, 0, 0, sy, -sx * F(4), sy * F(5) + 1 - sy);
    }
}
