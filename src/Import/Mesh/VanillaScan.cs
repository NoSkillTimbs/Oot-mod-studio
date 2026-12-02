using Syroot.NintenTools.NSW.Bfres;
using Syroot.NintenTools.NSW.Bfres.Helpers;

namespace OotModStudio.Import.Mesh;

/// One LOD (Syroot <see cref="Mesh"/>) of a vanilla shape.
public sealed record LodStats(int Triangles, uint FirstVertex, int MinIndex, int MaxIndex, string IndexFormat, int SubMeshes);

/// Geometry facts about one vanilla shape, read straight from Syroot (PreviewModel only keeps LOD0).
public sealed record ShapeStats(
    string Name, int Material, int Vertices, int SkinCount, int SkinBoneIndices, int BonesReferenced,
    int MaxInfluencesUsed, IReadOnlyList<LodStats> Lods, IReadOnlyDictionary<string, string> Attributes)
{
    public int Lod0Triangles => Lods.Count > 0 ? Lods[0].Triangles : 0;
    public int LodCount => Lods.Count;
}

/// Facts about one vanilla model file (first model of the BFRES).
public sealed class ModelStats
{
    public required string File { get; init; }
    public required string Model { get; init; }
    public int Bones { get; init; }
    public List<ShapeStats> Shapes { get; } = [];
    public long StoredSize { get; set; }
    public long PlainSize { get; set; }
    public long RequiredRestbl { get; set; }
    public int Lod0Triangles => Shapes.Sum(s => s.Lod0Triangles);
    public int Vertices => Shapes.Sum(s => s.Vertices);
    public int MaxLodCount => Shapes.Count == 0 ? 0 : Shapes.Max(s => s.LodCount);
}

/// Reads the per-shape facts the budget is built from: LOD chain, index format, vertex/skin counts, bones referenced.
public static class VanillaScan
{
    /// <param name="countBones">Decode the _i0/_i1 attributes to count the distinct bones the vertices really use (slower).</param>
    public static ModelStats Scan(ResFile res, string file, bool countBones = true)
    {
        if (res.Models.Count == 0) throw new InvalidDataException("No model in " + file);
        var mdl = res.Models[0];
        var st = new ModelStats { File = file, Model = mdl.Name ?? file, Bones = mdl.Skeleton?.Bones.Count ?? 0 };
        foreach (var sh in mdl.Shapes)
        {
            var vb = mdl.VertexBuffers[sh.VertexBufferIndex];
            var attrs = vb.Attributes.ToDictionary(a => a.Name ?? "?", a => a.Format.ToString().Replace("Format_", ""), StringComparer.Ordinal);
            var lods = new List<LodStats>();
            foreach (var m in sh.Meshes)
            {
                var idx = m.GetIndices().ToArray();
                int min = idx.Length > 0 ? (int)idx.Min() : 0, max = idx.Length > 0 ? (int)idx.Max() : 0;
                lods.Add(new LodStats((int)(m.IndexCount / 3), m.FirstVertex, min, max, m.IndexFormat.ToString(), m.SubMeshes?.Count ?? 0));
            }
            int referenced = sh.VertexSkinCount == 0 ? 1 : 0, maxUsed = sh.VertexSkinCount;
            if (countBones && sh.VertexSkinCount >= 1)
            {
                var helper = new VertexBufferHelper(vb, Syroot.BinaryData.ByteOrder.LittleEndian);
                var i0 = helper.Attributes.FirstOrDefault(a => a.Name == "_i0")?.Data; var i1 = helper.Attributes.FirstOrDefault(a => a.Name == "_i1")?.Data;
                var w0 = helper.Attributes.FirstOrDefault(a => a.Name == "_w0")?.Data; var w1 = helper.Attributes.FirstOrDefault(a => a.Name == "_w1")?.Data;
                var set = new HashSet<int>();
                maxUsed = 0;
                int n = (int)vb.VertexCount;
                for (int v = 0; v < n; v++)
                {
                    int used = 0;
                    for (int k = 0; k < sh.VertexSkinCount; k++)
                    {
                        var iv = k < 4 ? i0 : i1; var wv = k < 4 ? w0 : w1;
                        if (iv == null || v >= iv.Length) continue;
                        float w = sh.VertexSkinCount == 1 ? 1 : wv != null && v < wv.Length ? C(wv[v], k & 3) : 0;
                        if (w <= 0) continue;
                        used++;
                        set.Add((int)C(iv[v], k & 3));
                    }
                    maxUsed = Math.Max(maxUsed, used);
                }
                referenced = set.Count;
            }
            st.Shapes.Add(new ShapeStats(sh.Name ?? "shape", sh.MaterialIndex, (int)vb.VertexCount, sh.VertexSkinCount, sh.SkinBoneIndices?.Count ?? 0,
                referenced, maxUsed, lods, attrs));
        }
        return st;

        static float C(Syroot.Maths.Vector4F v, int c) => c switch { 0 => v.X, 1 => v.Y, 2 => v.Z, _ => v.W };
    }
}
