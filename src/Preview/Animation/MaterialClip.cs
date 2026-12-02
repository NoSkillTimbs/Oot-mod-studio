using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Preview.Animation;

/// UI grouping of animated material channels so eyes / mouth / face swaps can be toggled separately.
[Flags]
public enum MaterialChannelCategory
{
    None = 0,
    Eyes = 1,
    Mouth = 2,
    Face = 4,
    Other = 8,
    All = Eyes | Mouth | Face | Other,
}

/// A texture-pattern channel: one sampler of one material switching between textures of the clip's texture list.
public sealed class TexturePatternChannel
{
    public required string Material { get; init; }
    public required string Sampler { get; init; }
    public required MaterialChannelCategory Category { get; init; }
    /// Constant texture index (when the channel has no curve).
    public int? ConstantIndex { get; init; }
    public CurveTrack? Curve { get; init; }
    /// Every texture name the channel can select (for preloading).
    public required IReadOnlyList<string> Textures { get; init; }

    internal IReadOnlyList<string> AllNames = [];

    public int IndexAt(float frame) => Curve != null ? (int)MathF.Round(Curve.Evaluate(frame)) : ConstantIndex ?? -1;

    public string? TextureAt(float frame)
    {
        int i = IndexAt(frame);
        return i >= 0 && i < AllNames.Count ? AllNames[i] : null;
    }
}

/// A shader parameter channel (colours, scalars, texture matrices) of one material.
public sealed class ShaderParamChannel
{
    public required string Material { get; init; }
    public required string Param { get; init; }
    public required MaterialChannelCategory Category { get; init; }
    /// Component curves keyed by byte offset into the parameter (offset / 4 = component index).
    public required IReadOnlyDictionary<uint, CurveTrack> Curves { get; init; }
    public required IReadOnlyDictionary<uint, float> Constants { get; init; }
}

/// A material animation (FMAA): texture-pattern swaps (eyes, mouths, whole face textures), shader parameter curves
/// and per-material visibility.
public sealed class MaterialClip
{
    readonly MaterialAnim _anim;
    readonly RawCurveReader? _raw;
    List<TexturePatternChannel>? _patterns;
    List<ShaderParamChannel>? _params;
    List<(string Material, CurveTrack? Curve, bool Constant)>? _vis;

    public string Name { get; }
    public int FrameCount { get; }
    public bool Loop { get; }
    public IReadOnlyList<string> TextureNames { get; }
    public IReadOnlyList<string> MaterialNames { get; }
    public bool HasTexturePatterns { get; }
    public bool HasShaderParams { get; }
    /// Union of the categories of all channels (cheap, from names only).
    public MaterialChannelCategory Categories { get; }

    public MaterialClip(MaterialAnim anim, RawCurveReader? raw = null)
    {
        _anim = anim; _raw = raw;
        Name = anim.Name ?? "";
        FrameCount = anim.FrameCount;
        Loop = anim.Loop;
        TextureNames = anim.TextureNames?.ToArray() ?? [];
        var data = anim.MaterialAnimDataList ?? [];
        MaterialNames = data.Select(d => d.Name ?? "").ToArray();
        HasTexturePatterns = data.Any(d => d.TexturePatternAnimInfos?.Count > 0);
        HasShaderParams = data.Any(d => d.ParamAnimInfos?.Count > 0);
        var cats = MaterialChannelCategory.None;
        foreach (var d in data)
        {
            foreach (var t in d.TexturePatternAnimInfos ?? []) cats |= Classify(d.Name ?? "", t.Name ?? "", TextureNames);
            foreach (var p in d.ParamAnimInfos ?? []) cats |= Classify(d.Name ?? "", p.Name ?? "", []);
        }
        Categories = cats;
    }

    public float WrapFrame(float frame)
    {
        if (float.IsNaN(frame) || FrameCount <= 0) return 0;
        if (Loop) { float r = frame % FrameCount; return r < 0 ? r + FrameCount : r; }
        return Math.Clamp(frame, 0, FrameCount);
    }

    public IReadOnlyList<TexturePatternChannel> TexturePatterns { get { Build(); return _patterns!; } }
    public IReadOnlyList<ShaderParamChannel> ShaderParams { get { Build(); return _params!; } }

    /// Texture overrides at a frame: material name → (sampler → texture name), for the enabled categories.
    public Dictionary<string, Dictionary<string, string>> Sample(float frame, MaterialChannelCategory categories = MaterialChannelCategory.All)
    {
        float f = WrapFrame(frame);
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var ch in TexturePatterns)
        {
            if ((ch.Category & categories) == 0) continue;
            var tex = ch.TextureAt(f);
            if (tex == null) continue;
            if (!result.TryGetValue(ch.Material, out var m)) result[ch.Material] = m = new Dictionary<string, string>(StringComparer.Ordinal);
            m[ch.Sampler] = tex;
        }
        return result;
    }

    /// Albedo sampler names (texture-pattern channels on these samplers feed <see cref="AlbedoOverride"/>).
    public static readonly string[] AlbedoSamplers = ["_a0"];

    /// A ready-made ModelViewport.TextureOverride for one frame: material name → albedo texture name or null.
    /// Evaluates once; the returned delegate is a dictionary lookup (cheap to call per material per frame).
    public Func<string, string?> AlbedoOverride(float frame, MaterialChannelCategory categories = MaterialChannelCategory.All)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (mat, samplers) in Sample(frame, categories))
            foreach (var s in AlbedoSamplers)
                if (samplers.TryGetValue(s, out var tex)) { map[mat] = tex; break; }
        return m => map.TryGetValue(m, out var t) ? t : null;
    }

    void Build()
    {
        if (_patterns != null) return;
        var patterns = new List<TexturePatternChannel>();
        var pars = new List<ShaderParamChannel>();
        var vis = new List<(string, CurveTrack?, bool)>();
        foreach (var d in _anim.MaterialAnimDataList ?? [])
        {
            string mat = d.Name ?? "";
            var curves = d.Curves ?? [];
            var consts = d.Constants ?? [];
            foreach (var t in d.TexturePatternAnimInfos ?? [])
            {
                CurveTrack? curve = t.CurveIndex != ushort.MaxValue && t.CurveIndex < curves.Count ? CurveTrack.FromCurve(curves[t.CurveIndex], _raw) : null;
                int? constant = curve == null && t.BeginConstant != ushort.MaxValue && t.BeginConstant < consts.Count ? consts[t.BeginConstant].Value.Int32 : null;
                var used = new SortedSet<int>();
                if (constant is int ci) used.Add(ci);
                if (curve != null) for (int k = 0; k < curve.KeyCount; k++) used.Add((int)MathF.Round(curve.Evaluate(curve.Frames[k])));
                var texList = used.Where(i => i >= 0 && i < TextureNames.Count).Select(i => TextureNames[i]).ToArray();
                patterns.Add(new TexturePatternChannel
                {
                    Material = mat, Sampler = t.Name ?? "", ConstantIndex = constant, Curve = curve, Textures = texList,
                    Category = Classify(mat, t.Name ?? "", texList), AllNames = TextureNames,
                });
            }
            foreach (var p in d.ParamAnimInfos ?? [])
            {
                var cs = new Dictionary<uint, CurveTrack>();
                var ks = new Dictionary<uint, float>();
                for (int i = 0; i < p.FloatCurveCount + p.IntCurveCount; i++)
                {
                    int ci = p.BeginCurve + i;
                    if (ci < curves.Count) cs[curves[ci].AnimDataOffset] = CurveTrack.FromCurve(curves[ci], _raw);
                }
                for (int i = 0; i < p.ConstantCount; i++)
                {
                    int ci = p.BeginConstant + i;
                    if (ci < consts.Count) ks[consts[ci].AnimDataOffset] = consts[ci].Value.Single;
                }
                pars.Add(new ShaderParamChannel { Material = mat, Param = p.Name ?? "", Category = Classify(mat, p.Name ?? "", []), Curves = cs, Constants = ks });
            }
            // Material visibility: a bool curve (VisalCurveIndex) or a constant (VisualConstantIndex).
            if (d.VisalCurveIndex != ushort.MaxValue && d.VisalCurveIndex >= 0 && d.VisalCurveIndex < curves.Count)
                vis.Add((mat, CurveTrack.FromCurve(curves[d.VisalCurveIndex], _raw), true));
            else if (d.VisualConstantIndex != ushort.MaxValue && d.VisualConstantIndex >= 0 && d.VisualConstantIndex < consts.Count)
                vis.Add((mat, null, consts[d.VisualConstantIndex].Value.Int32 != 0));
        }
        _patterns = patterns; _params = pars; _vis = vis;
    }

    /// Classifies a channel by material, sampler/param and texture names.
    public static MaterialChannelCategory Classify(string material, string channel, IEnumerable<string> textures)
    {
        static MaterialChannelCategory Of(string s)
        {
            if (Has(s, "Mouth") || Has(s, "Teeth") || Has(s, "Tongue") || Has(s, "Lips")) return MaterialChannelCategory.Mouth;
            if (Has(s, "Eye") || Has(s, "Pupil") || Has(s, "Iris")) return MaterialChannelCategory.Eyes;
            if (Has(s, "Face") || Has(s, "Facial") || Has(s, "Cheek")) return MaterialChannelCategory.Face;
            return MaterialChannelCategory.None;
        }
        var c = Of(material);
        if (c == MaterialChannelCategory.None) c = Of(channel);
        if (c == MaterialChannelCategory.None) foreach (var t in textures) if ((c = Of(t)) != MaterialChannelCategory.None) break;
        return c == MaterialChannelCategory.None ? MaterialChannelCategory.Other : c;
    }

    static bool Has(string s, string word) => s.Contains(word, StringComparison.OrdinalIgnoreCase);
}
