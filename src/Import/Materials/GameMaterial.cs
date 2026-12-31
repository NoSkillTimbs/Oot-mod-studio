using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Materials;

/// A game material as the resolver sees it: its texture slots in file order, transparency, constant colours and the
/// raw values of its colour parameters.
public sealed class GameMaterial
{
    public required string Name { get; init; }
    /// Sampler ("_a0", "_n0", …) and texture name, in the material's texture order.
    public List<(string Sampler, string Texture)> Slots { get; } = [];
    public Transparency Transparency { get; set; }
    public float Cutoff { get; set; } = 0.5f;
    /// The material as the preview reads it (maps, wrapping, shader settings).
    public PreviewMaterial? Look { get; set; }
    /// The sides the game draws with this material's render settings.
    public Preview.DrawnFaces Faces { get; set; } = Preview.DrawnFaces.Both;
    public Vector3? ConstantAlbedo { get; set; }
    /// The colour parameter the shader takes its albedo from (ns_albedo_select 110..115 → ns_param_color0..5), if any.
    public string? AlbedoParam { get; set; }
    public Vector3? ParamColor0 { get; set; }
    /// The shader's cut-off parameter (gsys_alpha_test_ref_value) as raw bytes, when the material has one.
    public byte[]? AlphaRefParam { get; set; }
    public const string AlphaRefParamName = "gsys_alpha_test_ref_value";
    /// Colour shader parameters (ns_param_color0..5 and other *color* float3/float4 values): name → raw bytes.
    public Dictionary<string, byte[]> ColourParams { get; } = new(StringComparer.Ordinal);
    /// Texture transforms (ns_tex_mtx0..5, TexSrt: mode, scale x/y, rotation, translation x/y): Link's tunic tiles its
    /// cloth texture 7x through ns_tex_mtx0, his hair 10x through ns_tex_mtx1.
    public Dictionary<string, byte[]> TexSrtParams { get; } = new(StringComparer.Ordinal);
    /// The shader options set on the material (name → value; options left at their default are not listed).
    public Dictionary<string, string> Options { get; } = new(StringComparer.Ordinal);
    /// The shader takes its colour plainly from the picture (ns_albedo_select left at its default). The game's lashes and brows
    /// (204, 206) and teeth (202) reckon theirs from it: a light picture comes out near black on a lash.
    public bool PlainColour => !Options.ContainsKey("ns_albedo_select");
    /// The shader reads the base colour picture through the second UVs (Young Link's and the Kokiri's tunic cloth: a small
    /// tile there, their masks on the first ones). Another model's picture is laid out for its own first UVs.
    public bool PictureOnSecondUvs => PreviewMaterial.OnSecondUvs(Options.GetValueOrDefault("ns_texture0_texcoord"), Options.GetValueOrDefault("ns_texcoord1_mapping"));
    /// The shader reads the vertex colour attribute _c0 (<see cref="PreviewMaterial.VertexColours"/>).
    public bool ReadsVertexColours { get; set; }

    /// How many bones move a vertex on the parts the game draws with it. The game ships a material's shader for these
    /// counts only. Null: not known.
    public IReadOnlyList<int>? SkinCounts { get; init; }
    /// Another character's material, lent to one that has no such thing: that character's model and the name it has there.
    public (byte[] Model, string Name)? Lent { get; init; }
    /// The name a lent cut-out cloth goes under: what the game calls such a cloth itself.
    public const string LentCloth = "Mt_Cloth_Alpha";

    /// A cut-out cloth for a character whose only cut-out materials are lashes, brows or for single bones: Twinrova's skirt (four
    /// bones, both sides, its colour plainly from the picture). Null when the character has one, or its file can't take this one.
    public static GameMaterial? LendCloth(IReadOnlyList<GameMaterial> own, byte[] target, Func<string, byte[]?> game)
    {
        const string who = "Enemy_DungeonBoss_Twinrova", what = "Mt_BodyBottom";
        if (own.Any(t => t.Name == LentCloth || t.Transparency == Transparency.CutOut && t.PlainColour && !t.OneBoneOnly)) return null;
        if (game($"Model/{who}.{who}.bfres.zs") is not { } model || !Write.BfresBuilder.Takes(target, model, what)) return null;
        return Read(model, m => m == what ? LentCloth : m, (model, what)).First(m => m.Name == LentCloth);
    }

    /// The name lent hair goes under. No game model has a material of this name, and as it says hair, all that asks what is hair
    /// (<see cref="ImportPipeline.IsHair"/>: its own share of the triangles, its cut, its movement) takes the part for it.
    public const string LentHair = "Mt_Hair_Alpha";

    /// Hair for a character without any of its own that bends and shows its picture (none at all, or made for single bones: long hair
    /// went under metal and shared the head's triangles). A villager's: four bones, both sides, the settings most hair of the game has;
    /// its colours are matched to the part as for any other. A file whose shader table knows no hair can't hold that one: it gets the lent
    /// cloth's under this name, without the shine, but still as hair. Null when the character has its own, or its file takes neither.
    public static GameMaterial? LendHair(IReadOnlyList<GameMaterial> own, byte[] target, Func<string, byte[]?> game)
    {
        if (own.Any(t => t.Name == LentHair || t.Lent == null && t.Transparency == Transparency.CutOut && t.PlainColour && !t.OneBoneOnly && MaterialResolver.RoleOf(t.Name) == MaterialResolver.Role.Hair)) return null;
        foreach (var (who, what) in new[] { ("Npc_Hylia_MX_002", "Mt_Hair"), ("Enemy_DungeonBoss_Twinrova", "Mt_BodyBottom") })
            if (game($"Model/{who}.{who}.bfres.zs") is { } model && Write.BfresBuilder.Takes(target, model, what))
                return Read(model, m => m == what ? LentHair : m, (model, what)).First(m => m.Name == LentHair);
        return null;
    }

    /// The game draws it only on parts that hang on one bone (a headband, an eye).
    public bool OneBoneOnly => SkinCounts is { Count: > 0 } c && c.All(n => n < 2);

    /// The colour parameter a shader option selects (110..115 → ns_param_color0..5), or null (a texture, a LUT, unset).
    public string? SelectedColourParam(string option) =>
        Options.TryGetValue(option, out var v) && int.TryParse(v, out int sel) && sel is >= 110 and <= 115 ? $"ns_param_color{sel - 110}" : null;

    /// A hair shader: anisotropic highlights coloured by a hair colour LUT (CmnTex_Chara_Hair_LUT_*), with
    /// transmission and scatter colours from its colour parameters. All three are tuned to the character's hair colour
    /// (Link's: a golden LUT and orange-brown scatter).
    public bool IsHairShader => Options.TryGetValue("o_enable_aniso_specular_color_lut", out var v) && v == "True";

    /// A skin shader: soft diffuse scatter coloured by a skin LUT (CmnTex_Chara_Skin_LUT_*, slot _slt0) and a
    /// transmission colour parameter, tuned to the skin's colour (human skin: LUT A and red; Zora: LUT B and blue).
    public bool IsSkinShader => Options.TryGetValue("ns_soft_diffuse_scatter_color_select", out var v) && v == "1500" && Texture("_slt0") != null;

    /// The base colour slot: sampler "_a0", else the first "*_Alb" texture, else none.
    public string? AlbedoSampler =>
        Slots.Any(s => s.Sampler == "_a0") ? "_a0" : Slots.FirstOrDefault(s => s.Texture.EndsWith("_Alb", StringComparison.Ordinal)).Sampler;
    public string? Albedo => AlbedoSampler is { } a ? Slots.First(s => s.Sampler == a).Texture : null;
    public string? Texture(string sampler) => Slots.FirstOrDefault(s => s.Sampler == sampler).Texture;

    /// The same view of a preview material (no parameters), e.g. for tests.
    public static GameMaterial From(PreviewMaterial m, IReadOnlyList<int>? skinCounts = null, string? name = null, (byte[], string)? lent = null)
    {
        var g = new GameMaterial { Name = name ?? m.Name, Lent = lent, Transparency = MaterialLook.TransparencyOf(m), Cutoff = m.AlphaRef, Faces = m.Faces, Look = m, ConstantAlbedo = m.ConstantAlbedo, ParamColor0 = m.ParamColor0, ReadsVertexColours = m.VertexColours, SkinCounts = skinCounts };
        foreach (var kv in m.Textures) g.Slots.Add((kv.Key, kv.Value));
        return g;
    }

    /// The materials of a decompressed BFRES's model.
    public static List<GameMaterial> Read(byte[] plainBfres) => Read(plainBfres, n => n, null);

    static List<GameMaterial> Read(byte[] plainBfres, Func<string, string> named, (byte[], string)? lent)
    {
        var res = ResLoader.Load(plainBfres);
        var pm = PreviewModelLoader.FromRes(res);
        var list = new List<GameMaterial>();
        var mats = res.Models[0].Materials;
        for (int i = 0; i < mats.Count; i++)
        {
            int at = i;
            var g = From(pm.Materials[i], res.Models[0].Shapes.Where(s => s.MaterialIndex == at).Select(s => (int)s.VertexSkinCount).Distinct().Order().ToList(), named(pm.Materials[i].Name), lent);
            var m = mats[i];
            try
            {
                if (m.ShaderAssign is { } sa)
                    for (int q = 0; q < sa.ShaderOptions.Count; q++)
                    {
                        string key = sa.ShaderOptionDict.GetKey(q), val = sa.ShaderOptions[q];
                        if (key != null && val != null && !val.Contains("Default", StringComparison.Ordinal)) g.Options[key] = val;
                        if (key == "ns_albedo_select" && int.TryParse(val, out int sel) && sel is >= 110 and <= 115)
                            g.AlbedoParam = $"ns_param_color{sel - 110}";
                    }
                if (m.ShaderParams != null && m.ShaderParamData is { } pd)
                    foreach (var sp in m.ShaderParams)
                    {
                        if (sp.Name == AlphaRefParamName && sp.DataOffset + 4 <= pd.Length)
                        {
                            int sz = sp.Type.ToString() switch { "Float" => 4, "Float2" => 8, "Float3" => 12, _ => 16 };
                            if (sp.DataOffset + sz <= pd.Length) g.AlphaRefParam = pd.AsSpan(sp.DataOffset, sz).ToArray();
                            continue;
                        }
                        string type = sp.Type.ToString();
                        if (sp.Name != null && sp.Name.StartsWith("ns_tex_mtx", StringComparison.Ordinal) && type == "TexSrt" && sp.DataOffset + 24 <= pd.Length)
                        {
                            g.TexSrtParams[sp.Name] = pd.AsSpan(sp.DataOffset, 24).ToArray();
                            continue;
                        }
                        // an eye's pupil and iris size go with its colours
                        if (sp.Name is Preview.EyeLayers.PupilParam or Preview.EyeLayers.SizeParam && type == "Float" && Preview.EyeLayers.IsEyeName(g.Name) && sp.DataOffset + 4 <= pd.Length)
                            g.ColourParams[sp.Name] = pd.AsSpan(sp.DataOffset, 4).ToArray();
                        if (sp.Name == null || !sp.Name.Contains("color", StringComparison.OrdinalIgnoreCase)) continue;
                        if (type is not ("Float3" or "Float4")) continue;
                        int size = type == "Float3" ? 12 : 16;
                        if (sp.DataOffset + size <= pd.Length) g.ColourParams[sp.Name] = pd.AsSpan(sp.DataOffset, size).ToArray();
                    }
            }
            catch { }
            list.Add(g);
        }
        return list;
    }
}
