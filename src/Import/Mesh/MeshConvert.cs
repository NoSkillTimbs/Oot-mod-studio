using System.Globalization;
using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Mesh;

/// Conversions used by tests, the CLI and previews: vanilla PreviewMesh ⇄ MeshData, and a minimal OBJ reader.
public static class MeshConvert
{
    public static MeshData FromPreview(PreviewMesh p)
    {
        int n = p.Positions.Length, inf = Math.Max(1, p.Influences);
        const int K = MeshData.MaxInfluences;
        var m = new MeshData
        {
            Name = p.Name, Material = p.Material, Positions = (Vector3[])p.Positions.Clone(), Normals = (Vector3[])p.Normals.Clone(),
            Uv0 = (Vector2[])p.Uv0.Clone(), Indices = (uint[])p.Indices.Clone(), BoneIndices = new int[n * K], Weights = new float[n * K],
        };
        for (int v = 0; v < n; v++)
            for (int k = 0; k < Math.Min(inf, K); k++)
            {
                m.BoneIndices[v * K + k] = p.Bones[v * inf + k];
                m.Weights[v * K + k] = p.Weights[v * inf + k];
            }
        return m;
    }

    /// <param name="rigid">Ignore the skin (one bone, index 0): for previews of source meshes without the game skeleton.</param>
    public static PreviewMesh ToPreview(MeshData m, uint[]? indices = null, bool rigid = false)
    {
        const int K = MeshData.MaxInfluences;
        int n = m.VertexCount;
        bool skin = !rigid && m.Weights.Length == n * K && m.BoneIndices.Length == n * K;
        return new PreviewMesh
        {
            Name = m.Name, Material = m.Material, Positions = m.Positions,
            Normals = m.Normals.Length == n ? m.Normals : Enumerable.Repeat(Vector3.UnitY, n).ToArray(),
            Uv0 = m.Uv0.Length == n ? m.Uv0 : new Vector2[n], Indices = indices ?? m.Indices,
            Influences = skin ? K : 1, Bones = skin ? m.BoneIndices : new int[n], Weights = skin ? m.Weights : Enumerable.Repeat(1f, n).ToArray(),
        };
    }

    /// A copy of a vanilla preview model with every mesh replaced (same skeleton and materials), for before/after renders.
    public static PreviewModel WithMeshes(PreviewModel src, IEnumerable<PreviewMesh> meshes, string? name = null)
    {
        var pm = new PreviewModel { Name = name ?? src.Name };
        pm.Bones.AddRange(src.Bones);
        foreach (var kv in src.BoneIndex) pm.BoneIndex[kv.Key] = kv.Value;
        pm.Materials.AddRange(src.Materials);
        pm.Meshes.AddRange(meshes);
        return pm;
    }

    /// A dense synthetic test mesh: a UV sphere with a seam, an open neck-like border at the top, and two-bone skinning
    /// along Y. About 2 × <paramref name="rings"/> × <paramref name="segments"/> triangles.
    public static MeshData Sphere(int rings, int segments)
    {
        var P = new List<Vector3>(); var N = new List<Vector3>(); var U = new List<Vector2>(); var B = new List<int>(); var W = new List<float>();
        const int K = MeshData.MaxInfluences;
        int ringStart = 2;   // skip the top cap -> open border
        for (int r = ringStart; r <= rings; r++)
        {
            float th = MathF.PI * r / rings;
            for (int s = 0; s <= segments; s++)   // s == segments duplicates s == 0 with u = 1: a UV seam
            {
                float ph = 2 * MathF.PI * s / segments;
                var n = new Vector3(MathF.Sin(th) * MathF.Cos(ph), MathF.Cos(th), MathF.Sin(th) * MathF.Sin(ph));
                P.Add(n); N.Add(n); U.Add(new Vector2((float)s / segments, (float)r / rings));
                float w = Math.Clamp((n.Y + 0.3f) / 0.6f, 0, 1);
                for (int k = 0; k < K; k++) { B.Add(k == 0 ? 0 : k == 1 ? 1 : 0); W.Add(k == 0 ? w : k == 1 ? 1 - w : 0); }
            }
        }
        var I = new List<uint>();
        int row = segments + 1;
        for (int r = 0; r < rings - ringStart; r++)
            for (int s = 0; s < segments; s++)
            {
                uint a = (uint)(r * row + s), b = a + 1, c = (uint)((r + 1) * row + s), d = c + 1;
                I.Add(a); I.Add(b); I.Add(c); I.Add(b); I.Add(d); I.Add(c);
            }
        return new MeshData { Name = "sphere", Positions = P.ToArray(), Normals = N.ToArray(), Uv0 = U.ToArray(), Indices = I.ToArray(), BoneIndices = B.ToArray(), Weights = W.ToArray() };
    }
}
