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
            for (int i = 0; i < materials.Materials.Count; i++)
            {
                var r = materials.Materials[i];
                var mat = new PreviewMaterial
                {
                    Name = r.Name, AlphaTest = r.Transparency == Transparency.CutOut, AlphaRef = r.Cutoff, Translucent = r.Transparency == Transparency.SeeThrough,
                };
                if (r.ShowsBaseColour) mat.Textures["_a0"] = TextureName(i, generation);
                mat.ConstantAlbedo = r.ConstantColour;   // a shader that takes its colour from a parameter shows that, as the built file does
                pm.Materials.Add(mat);
            }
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
        int colon = textureName.IndexOf(':');
        if (!int.TryParse(textureName.AsSpan(colon + 1), out int i) || i < 0 || i >= materials.Materials.Count) return null;
        var img = materials.Materials[i].BaseColour;
        return new DecodedTexture(textureName, img.W, img.H, img.Rgba, true, "RGBA8");
    }
}
