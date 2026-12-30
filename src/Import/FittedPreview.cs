using System.Numerics;
using OotModStudio.Import.Materials;
using OotModStudio.Preview;

namespace OotModStudio.Import;

/// Turns an imported model (fitted to a game skeleton) into a PreviewModel, so the viewport can show it — textured,
/// and playing the game's animations — before anything is written to a mod. With a <see cref="MaterialPlan"/> it
/// shows exactly what the build writes: each part's resolved base colour image and transparency.
public static class FittedPreview
{
    /// Texture names used for resolved materials (served by <see cref="ImportTextures"/>).
    public static string TextureName(int material, int generation = 0) => $"import{generation}:{material}";

    /// A part's material as the build writes it: every texture slot of the game material it borrows, filled the way the
    /// resolver decided, with that material's render and shader settings.
    static PreviewMaterial Material(MaterialPlan plan, int i, int generation)
    {
        var r = plan.Materials[i];
        var look = plan.Games.GetValueOrDefault(r.Borrowed)?.Look;
        var shading = look?.Shading ?? new PreviewShading();
        if (r.Params.Count > 0)   // colours taken from the made-from character
        {
            var colours = (Vector3?[])shading.ParamColours.Clone();
            for (int c = 0; c < colours.Length; c++)
                if (r.Params.TryGetValue($"ns_param_color{c}", out var v) && v.Length >= 12)
                    colours[c] = new Vector3(BitConverter.ToSingle(v, 0), BitConverter.ToSingle(v, 4), BitConverter.ToSingle(v, 8));
            shading = shading with { ParamColours = colours };
        }
        if (r.Slots.Any(s => s.Ramp?.IsStepped == true)) shading = shading with { Hard = true, TransmissionParam = -1 };
        var mat = new PreviewMaterial
        {
            Name = r.Name, Borrowed = r.Borrowed, AlphaTest = r.Transparency == Transparency.CutOut, AlphaRef = r.Cutoff, Translucent = r.Transparency == Transparency.SeeThrough,
            Faces = r.BothSides ? DrawnFaces.Both : look?.Faces ?? DrawnFaces.Both, Shading = shading, VertexColours = look?.VertexColours ?? false,
            Uvs = look?.Uvs?.EdgesOnly(),
        };
        foreach (var s in r.Slots)
        {
            string? name = s.Source switch
            {
                SlotSource.Keep or SlotSource.MadeFrom => s.GameTexture,
                SlotSource.Neutral => SlotName(i, generation, s.Sampler),
                SlotSource.Normal => r.Normal != null ? SlotName(i, generation, s.Sampler) : null,
                SlotSource.Shading => s.Picture != null ? SlotName(i, generation, s.Sampler) : null,
                SlotSource.Ramp => s.Ramp != null ? SlotName(i, generation, s.Sampler) : null,
                SlotSource.Emissive => r.Emissive != null ? SlotName(i, generation, s.Sampler) : null,
                _ => r.ShowsBaseColour ? TextureName(i, generation) : null,
            };
            if (name != null) mat.Textures[s.Sampler] = name;
        }
        if (r.ShowsBaseColour) mat.Textures["_a0"] = TextureName(i, generation);
        mat.ConstantAlbedo = r.ConstantColour;   // a shader that takes its colour from a parameter shows that, as the built file does
        return mat;
    }

    static string SlotName(int material, int generation, string sampler) => TextureName(material, generation) + ":" + sampler;

    /// <param name="generation">Bump it when the source is reloaded, so the viewport doesn't reuse the old images.</param>
    /// <param name="materials">the resolver's plan (ImportPlan.Materials); null shows plain materials (geometry checks)</param>
    /// <param name="include">parts to draw; others stay in the list (indices match the fitted parts) but empty</param>
    /// <param name="parts">the built model's parts (same order as the fitted ones) to draw instead of the fitted ones</param>
    public static PreviewModel Build(FittedModel fit, PreviewModel targetSkeleton, string name = "Imported", int generation = 0, MaterialPlan? materials = null,
                                     Func<MeshData, bool>? include = null, IReadOnlyList<MeshData>? parts = null)
    {
        var pm = new PreviewModel { Name = name };
        foreach (var b in targetSkeleton.Bones)
            pm.Bones.Add(new PreviewBone
            {
                Name = b.Name, Parent = b.Parent, Scale = b.Scale, Rotation = b.Rotation, Translation = b.Translation,
                BindWorld = b.BindWorld, InverseBind = b.InverseBind, Visible = b.Visible,
            });
        for (int i = 0; i < pm.Bones.Count; i++) pm.BoneIndex[pm.Bones[i].Name] = i;

        if (materials != null)
            for (int i = 0; i < materials.Materials.Count; i++) pm.Materials.Add(Material(materials, i, generation));
        else
            foreach (var sm in fit.Materials) pm.Materials.Add(new PreviewMaterial { Name = sm.Name, AlphaTest = sm.FileTransparency == Transparency.CutOut, AlphaRef = sm.FileCutoff ?? 0.5f });

        for (int pi = 0; pi < fit.Meshes.Count; pi++)
        {
            var m = parts != null && pi < parts.Count ? parts[pi] : fit.Meshes[pi];   // the built model's weights when given
            if (include != null && !include(m))
            {
                pm.Meshes.Add(new PreviewMesh { Name = m.Name, Material = 0, Positions = [], Normals = [], Uv0 = [], Indices = [], Influences = 1, Bones = [], Weights = [] });
                continue;
            }
            const int K = MeshData.MaxInfluences;
            int n = m.VertexCount;
            // the renderer takes a fixed influence count per mesh: use the largest actually used (1..8)
            int used = 1;
            for (int v = 0; v < n; v++) for (int k = used; k < K; k++) if (m.Weights.Length > v * K + k && m.Weights[v * K + k] > 0) used = k + 1;
            var bones = new int[n * used]; var weights = new float[n * used];
            for (int v = 0; v < n; v++)
                for (int k = 0; k < used; k++)
                {
                    int src = v * K + k;
                    bones[v * used + k] = src < m.BoneIndices.Length ? Math.Max(0, m.BoneIndices[src]) : 0;
                    weights[v * used + k] = src < m.Weights.Length ? m.Weights[src] : 0;
                }
            int material = materials != null && pi < materials.PartMaterial.Length ? materials.PartMaterial[pi] : m.Material;
            pm.Meshes.Add(new PreviewMesh
            {
                Name = m.Name, Material = Math.Clamp(material, 0, Math.Max(0, pm.Materials.Count - 1)),
                Positions = m.Positions,
                Normals = m.Normals.Length == n ? m.Normals : new Vector3[n],
                Uv0 = m.Uv0.Length == n ? m.Uv0 : new Vector2[n],
                Indices = m.Indices, Influences = used, Bones = bones, Weights = weights,
            });
        }
        if (pm.Materials.Count == 0) pm.Materials.Add(new PreviewMaterial { Name = "default" });
        return pm;
    }
}

/// Serves the resolved base colour images by <see cref="FittedPreview.TextureName"/>, falling back to another source
/// (e.g. the game's textures) for everything else.
public sealed class ImportTextures(MaterialPlan materials, ITextureSource? fallback = null) : ITextureSource
{
    public DecodedTexture? Get(string textureName)
    {
        if (!textureName.StartsWith("import", StringComparison.Ordinal) || !textureName.Contains(':')) return fallback?.Get(textureName);
        var parts = textureName.Split(':');
        if (!int.TryParse(parts[1], out int i) || i < 0 || i >= materials.Materials.Count) return null;
        var r = materials.Materials[i];
        if (parts.Length == 2) return Picture(r.BaseColour, true);
        var slot = r.Slots.FirstOrDefault(s => s.Sampler == parts[2]);
        if (slot?.Source == SlotSource.Emissive) return r.Emissive is { } glow ? Picture(glow, true) : null;
        if (slot?.Source == SlotSource.Normal) return r.Normal is { } slopes ? Picture(slopes, false) : null;
        if (slot?.Source == SlotSource.Shading) return slot.Picture is { } shade ? Picture(shade, false) : null;
        if (slot?.Ramp is { } ramp) return new DecodedTexture(textureName, LightRamp.W, LightRamp.H, ramp.Pixels(), false, "RGBA8");
        if (slot?.Source != SlotSource.Neutral) return null;
        var (red, green, blue, alpha) = slot.Flat ?? MaterialResolver.NeutralPixel(slot.Neutral);
        var px = new byte[4 * 4 * 4];
        for (int k = 0; k < px.Length; k += 4) (px[k], px[k + 1], px[k + 2], px[k + 3]) = (red, green, blue, alpha);
        return new DecodedTexture(textureName, 4, 4, px, false, "RGBA8");

        DecodedTexture Picture(RgbaImage img, bool srgb) => new(textureName, img.W, img.H, img.Rgba, srgb, "RGBA8");
    }
}
