using System.Numerics;

namespace OotModStudio.Import.Mesh;

/// Parts that are the same surface twice, in one place: a download may hold a bare arm and a bandaged one, both ticked. Every edge of
/// theirs belongs to four triangles then, so the reducer takes none away, and the clothes paid for them until their linings showed.
/// One of them is reduced; the others get its levels.
public static class Twins
{
    /// Fewer triangles than this cost the other parts nothing worth mentioning.
    const int Least = 500;

    /// For each part (their places on the pictures may differ) the earlier one it is the same surface as, or -1.
    public static int[] Of(IReadOnlyList<MeshData> parts)
    {
        var of = new int[parts.Count];
        for (int i = 0; i < of.Length; i++)
        {
            of[i] = -1;
            for (int j = 0; j < i && of[i] < 0; j++) if (of[j] < 0 && parts[i].TriangleCount >= Least && Same(parts[i], parts[j])) of[i] = j;
        }
        return of;
    }

    static bool Same(MeshData a, MeshData b) =>
        a.Positions.AsSpan().SequenceEqual(b.Positions) && a.Indices.AsSpan().SequenceEqual(b.Indices) && a.Normals.AsSpan().SequenceEqual(b.Normals)
        && a.BoneIndices.AsSpan().SequenceEqual(b.BoneIndices) && a.Weights.AsSpan().SequenceEqual(b.Weights) && a.Uv0.Length == b.Uv0.Length;

    /// The levels of all <paramref name="parts"/>, in their order, from those of the parts without an earlier twin.
    public static List<LodMesh> Back(IReadOnlyList<MeshData> parts, int[] of, IReadOnlyList<LodMesh> lods)
    {
        var all = new LodMesh[parts.Count]; int next = 0;
        for (int i = 0; i < all.Length; i++)
        {
            if (of[i] < 0) { all[i] = lods[next++]; continue; }
            // a reduced corner is one of the file's: the twin's has the same number, and its own place on the picture
            MeshData one = parts[of[i]], own = parts[i]; var from = all[of[i]]; var at = new Dictionary<(Vector3, Vector3, Vector2), int>();
            Vector2 Uv(MeshData m, int v) => v < m.Uv0.Length ? m.Uv0[v] : default;
            for (int v = 0; v < one.VertexCount; v++) at.TryAdd((one.Positions[v], one.Normals[v], Uv(one, v)), v);
            var mesh = from.Mesh.Shallow(); (mesh.Name, mesh.Material) = (own.Name, own.Material);
            // the normals may have been turned since: by place alone then
            var place = new Dictionary<(Vector3, Vector2), int>();
            for (int v = 0; v < one.VertexCount; v++) place.TryAdd((one.Positions[v], Uv(one, v)), v);
            int[] source = [.. Enumerable.Range(0, mesh.VertexCount).Select(v => at.TryGetValue((mesh.Positions[v], mesh.Normals[v], Uv(mesh, v)), out int k) ? k : place[(mesh.Positions[v], Uv(mesh, v))])];
            mesh.Positions = [.. mesh.Positions]; mesh.Normals = [.. mesh.Normals];
            if (own.Uv0.Length == own.VertexCount) mesh.Uv0 = [.. source.Select(v => own.Uv0[v])];
            if (own.Tangents?.Length == own.VertexCount) mesh.Tangents = [.. source.Select(v => own.Tangents[v])];
            (mesh.Uv1, mesh.Colors) = (null, null); mesh.CopyOptionalFrom(own, source);
            all[i] = new LodMesh { Mesh = mesh }; all[i].Lods.AddRange(from.Lods.Select(l => (uint[])l.Clone())); all[i].Ranges.AddRange(from.Ranges);
        }
        return [.. all];
    }
}
