using System.Numerics;

namespace OotModStudio.Import.Mesh;

/// Cloth in a file is as thick as cloth: a hem or a pleat rolls over a narrow rim, whose outermost corners look sideways or back.
/// Those are the corners a reduced level keeps, for the rim is a border, while the row beside them goes. The large triangles that
/// are left then shade from the rim's direction across the whole panel: dark and bright bands along every edge, on a flat skirt.
/// Here a corner whose own surface it no longer fits looks where that surface does. Nothing moves, and no other corner is touched.
public static class TurnedNormals
{
    /// So far from its own triangles (degrees) a corner is turned away, when in the full model it was nearer to them by so much. Half a
    /// round strap of three or four sides, cut at the picture's seam, is still nearer.
    const float Off = 65, Worse = 25;
    /// Triangles that look so differently that they have no direction together (their mean's length) say nothing: a thin sheet's rim.
    const float Agree = 0.5f;

    /// A part with fewer of them than this share of its corners shows nothing of it: it is written as before.
    const float Few = 0.01f;

    /// Sets such corners right in every level. <paramref name="file"/>: the parts at full detail, in the order of <paramref name="lods"/>.
    /// <paramref name="leave"/>: corners that stay whatever they are (a face, whose rims are kept on purpose). Returns how many.
    public static int Mend(IReadOnlyList<MeshData> file, IReadOnlyList<LodMesh> lods, Func<MeshData, int, bool> leave)
    {
        var count = new int[Math.Min(file.Count, lods.Count)]; Parallel.For(0, count.Length, i => count[i] = Mend(file[i], lods[i], leave)); return count.Sum();
    }

    static int Mend(MeshData full, LodMesh lod, Func<MeshData, int, bool> leave)
    {
        var m = lod.Mesh; int n = m.VertexCount; if (m.Normals.Length != n || full.Normals.Length != full.VertexCount || lod.Lods.Count == 0) return 0;
        // how far each of the file's corners was from its triangles; several at one place with one direction: the nearest of them
        var was = new Dictionary<(Vector3, Vector3), float>(); var look = Surface(full, full.Indices);
        for (int v = 0; v < look.Length; v++) if (Angle(full.Normals[v], look[v]) is { } a) { var key = (full.Positions[v], full.Normals[v]); was[key] = was.TryGetValue(key, out float o) ? MathF.Min(o, a) : a; }
        var done = new bool[n]; int mended = 0; Vector3[]? normals = null; Vector4[]? tangents = null;
        foreach (var level in lod.Lods)
        {
            var now = Surface(m, level);
            foreach (uint c in level)
            {
                int v = (int)c; if (done[v]) continue; done[v] = true;
                if (Angle(m.Normals[v], now[v]) is not { } a || a < Off || !was.TryGetValue((m.Positions[v], m.Normals[v]), out float before) || a < before + Worse || leave(m, v)) continue;
                normals ??= (Vector3[])m.Normals.Clone(); var to = normals[v] = Vector3.Normalize(now[v]); mended++;
                if (m.Tangents?.Length != n) continue;
                tangents ??= (Vector4[])m.Tangents.Clone(); var t = tangents[v]; var along = new Vector3(t.X, t.Y, t.Z); along -= Vector3.Dot(along, to) * to;
                if (along.LengthSquared() > 1e-6f) tangents[v] = new(Vector3.Normalize(along), t.W);
            }
        }
        if (mended < Few * done.Count(d => d)) return 0;
        if (normals != null) m.Normals = normals; if (tangents != null) m.Tangents = tangents; return mended;
    }

    /// Where the triangles at each corner look together, each counting by its angle there; its length says how well they agree.
    static Vector3[] Surface(MeshData m, uint[] triangles)
    {
        var sum = new Vector3[m.VertexCount]; var all = new float[sum.Length];
        for (int t = 0; t + 2 < triangles.Length; t += 3)
        {
            int[] c = [(int)triangles[t], (int)triangles[t + 1], (int)triangles[t + 2]]; var face = Vector3.Cross(m.Positions[c[1]] - m.Positions[c[0]], m.Positions[c[2]] - m.Positions[c[0]]); if (face.LengthSquared() < 1e-16f) continue; face = Vector3.Normalize(face);
            for (int k = 0; k < 3; k++)
            {
                Vector3 a = m.Positions[c[(k + 1) % 3]] - m.Positions[c[k]], b = m.Positions[c[(k + 2) % 3]] - m.Positions[c[k]];
                float w = MathF.Acos(Math.Clamp(Vector3.Dot(a, b) / MathF.Max(a.Length() * b.Length(), 1e-12f), -1, 1)); sum[c[k]] += face * w; all[c[k]] += w;
            }
        }
        for (int v = 0; v < sum.Length; v++) if (all[v] > 0) sum[v] /= all[v]; return sum;
    }

    static float? Angle(Vector3 normal, Vector3 surface) => surface.Length() is var l && l >= Agree && normal.LengthSquared() > 0.25f ? MathF.Acos(Math.Clamp(Vector3.Dot(normal, surface) / (l * normal.Length()), -1, 1)) * 180 / MathF.PI : null;
}
