using System.Numerics;
using OotModStudio.Import;
using OotModStudio.Preview;

namespace OotModStudio.Games;

/// Shows a model of any mode in the app's viewer: a SourceModel (an N64 file read back, a 3DS CMB) as a PreviewModel
/// with its embedded images served as textures.
public static class ModePreview
{
    public sealed class EmbeddedTextures : ITextureSource
    {
        readonly Dictionary<string, DecodedTexture> _tex = new(StringComparer.Ordinal);
        public void Add(string name, int w, int h, byte[] rgba) => _tex[name] = new DecodedTexture(name, w, h, rgba, true, "RGBA8");
        public DecodedTexture? Get(string textureName) => _tex.GetValueOrDefault(textureName);
        public int Count => _tex.Count;
    }

    public static (PreviewModel Model, EmbeddedTextures Textures) Build(SourceModel src, string name)
    {
        var pm = new PreviewModel { Name = name };
        var tex = new EmbeddedTextures();
        for (int i = 0; i < src.Bones.Count; i++)
        {
            var b = src.Bones[i];
            var local = b.Parent >= 0 && Matrix4x4.Invert(src.Bones[b.Parent].BindWorld, out var ip) ? b.BindWorld * ip : b.BindWorld;
            Matrix4x4.Decompose(local, out var s, out var r, out var t);
            string n = b.Name;
            for (int k = 2; pm.BoneIndex.ContainsKey(n); k++) n = $"{b.Name}_{k}";
            pm.Bones.Add(new PreviewBone { Name = n, Parent = b.Parent, Scale = Vector3.One, Rotation = r, Translation = t, BindWorld = b.BindWorld,
                                           InverseBind = Matrix4x4.Invert(b.BindWorld, out var inv) ? inv : Matrix4x4.Identity });
            pm.BoneIndex[n] = i;
        }
        if (pm.Bones.Count == 0)
        {
            pm.Bones.Add(new PreviewBone { Name = "Root", Parent = -1, Scale = Vector3.One, Rotation = Quaternion.Identity, Translation = Vector3.Zero, BindWorld = Matrix4x4.Identity, InverseBind = Matrix4x4.Identity });
            pm.BoneIndex["Root"] = 0;
        }
        for (int i = 0; i < src.Materials.Count; i++)
        {
            var m = src.Materials[i];
            var pmat = new PreviewMaterial { Name = m.Name, AlphaTest = m.FileTransparency == Transparency.CutOut, AlphaRef = m.FileCutoff ?? 0.5f, Translucent = m.FileTransparency == Transparency.SeeThrough };
            if (m.EmbeddedAlbedo is { } e) { string tn = $"mode:{name}:{i}"; tex.Add(tn, e.W, e.H, e.Rgba); pmat.Textures["_a0"] = tn; }
            else pmat.ConstantAlbedo = new Vector3(m.BaseColor.X, m.BaseColor.Y, m.BaseColor.Z);
            pm.Materials.Add(pmat);
        }
        if (pm.Materials.Count == 0) pm.Materials.Add(new PreviewMaterial { Name = "default" });
        const int K = MeshData.MaxInfluences;
        foreach (var m in src.Meshes)
        {
            int n = m.VertexCount, used = 1;
            for (int v = 0; v < n; v++) for (int k = used; k < K; k++) if (m.Weights.Length > v * K + k && m.Weights[v * K + k] > 0) used = k + 1;
            var bones = new int[n * used]; var w = new float[n * used];
            for (int v = 0; v < n; v++)
                for (int k = 0; k < used; k++)
                {
                    int s = v * K + k;
                    bones[v * used + k] = s < m.BoneIndices.Length ? Math.Clamp(m.BoneIndices[s], 0, pm.Bones.Count - 1) : 0;
                    w[v * used + k] = s < m.Weights.Length ? m.Weights[s] : k == 0 ? 1 : 0;
                }
            pm.Meshes.Add(new PreviewMesh
            {
                Name = m.Name, Material = Math.Clamp(m.Material, 0, pm.Materials.Count - 1), Positions = m.Positions,
                Normals = m.Normals.Length == n ? m.Normals : new Vector3[n], Uv0 = m.Uv0.Length == n ? m.Uv0 : new Vector2[n],
                Indices = m.Indices, Influences = used, Bones = bones, Weights = w,
            });
        }
        return (pm, tex);
    }
}
