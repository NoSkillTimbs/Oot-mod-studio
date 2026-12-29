using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// The clear skin of an eye: its game draws only the shine on it, a file without that shader says plain black, and the
/// painted eye under it was hidden. It is black and wraps a piece of the same shape that has one. A black
/// eye drawn on a face, or a pupil on a white eyeball, has nothing its own size under it and stays.
static class EyeShells
{
    sealed record Piece(HashSet<int> Tris, List<Vector3> At, Vector3 Lo, Vector3 Hi) { public float Size => (Hi - Lo).Length(); }

    /// The triangles that are such a skin, by mesh.
    public static List<(int Mesh, HashSet<int> Tris)> Of(SourceModel src)
    {
        // in a glTF the colour tints the picture, so black stays black under one the loader found beside the file; other
        // formats often write black where a picture goes
        bool tints = Path.GetExtension(src.File).ToLowerInvariant() is ".glb" or ".gltf"; var r = new List<(int, HashSet<int>)>(); var black = Enumerable.Range(0, src.Meshes.Count).Where(i => Look(src, i) is { } l && Black(l, tints)).ToList(); if (black.Count == 0) return r;
        var all = src.Meshes.SelectMany(m => m.Positions).ToList(); float most = 0.25f * (all.Max(p => p.Y) - all.Min(p => p.Y));
        var painted = Enumerable.Range(0, src.Meshes.Count).Where(i => Look(src, i) is { } l && Pictured(l) && !Black(l, tints)).SelectMany(i => Pieces(src.Meshes[i])).Where(p => p.Size < 1.2f * most).ToList();
        foreach (int i in black)
            if (Pieces(src.Meshes[i]).Where(s => s.Size > 0 && s.Size < most && painted.Any(p => Wraps(s, p))).SelectMany(s => s.Tris).ToHashSet() is { Count: > 0 } tris) r.Add((i, tris));
        return r;
    }

    static SourceMaterial? Look(SourceModel src, int mesh) => src.Meshes[mesh] is { TriangleCount: > 0 } m && m.Material >= 0 && m.Material < src.Materials.Count ? src.Materials[m.Material] : null;

    static bool Pictured(SourceMaterial m) => m.AlbedoFile != null || m.EmbeddedAlbedo != null || m.GameTexture != null;

    /// Black and solid. One the file makes see-through needs no help.
    static bool Black(SourceMaterial m, bool tints) => (tints || !Pictured(m)) && !m.Glows && m.BaseColor is { X: < 0.02f, Y: < 0.02f, Z: < 0.02f, W: > 0.9f } && m.FileTransparency is null or Transparency.Solid;

    /// The mesh by what hangs together; corners at the same spot are one.
    static List<Piece> Pieces(MeshData m)
    {
        var spot = new Dictionary<Vector3, int>(); var up = new List<int>();
        int Top(int a) { while (up[a] != a) a = up[a] = up[up[a]]; return a; }
        int At(int t, int c) { var p = m.Positions[m.Indices[t * 3 + c]]; if (!spot.TryGetValue(p, out int s)) { spot[p] = s = up.Count; up.Add(s); } return s; }
        for (int t = 0; t < m.TriangleCount; t++) { int a = Top(At(t, 0)); up[Top(At(t, 1))] = a; up[Top(At(t, 2))] = Top(a); }
        var at = spot.GroupBy(x => Top(x.Value)).ToDictionary(g => g.Key, g => g.Select(x => x.Key).ToList());
        return [.. Enumerable.Range(0, m.TriangleCount).GroupBy(t => Top(At(t, 0))).Select(g => new Piece([.. g], at[g.Key], at[g.Key].Aggregate(Vector3.Min), at[g.Key].Aggregate(Vector3.Max)))];
    }

    /// The same box within a tenth, and the painted piece close under the skin everywhere.
    static bool Wraps(Piece skin, Piece eye)
    {
        float near = 0.1f * skin.Size; if (Vector3.Distance(skin.Lo, eye.Lo) > near || Vector3.Distance(skin.Hi, eye.Hi) > near) return false;
        int step = eye.At.Count / 200 + 1; var some = eye.At.Where((_, i) => i % step == 0).ToList();
        return some.Count(p => skin.At.Min(q => Vector3.Distance(p, q)) < near) > 0.9f * some.Count;
    }
}
