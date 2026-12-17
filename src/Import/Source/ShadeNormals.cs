using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Source;

/// Models made for cel shading carry shadows in their normals: a patch on a smooth cheek whose normals point elsewhere, so
/// that the game's two-tone light leaves it lit (triangles under the eyes). Under this game's
/// smooth light they show as pale flat patches. Found as a jump between the normals of neighbouring corners where the
/// surface itself doesn't bend, and filled in from the normals around them; everything else keeps the file's normals.
public static class ShadeNormals
{
    /// How far (as a cosine) neighbouring normals may turn over a surface flatter than <see cref="Flat"/>.
    const float Jump = 0.92f, Flat = 0.96f;

    /// Evens the patches out; returns how many corners changed, over all meshes.
    public static int Apply(SourceModel src)
    {
        int changed = 0;
        foreach (var m in src.Meshes) changed += Apply(m);
        return changed;
    }

    static int Apply(MeshData m)
    {
        int n = m.VertexCount; if (n == 0 || m.Normals.Length != n || m.TriangleCount < 50) return 0;
        // corners at one place are one point of the surface
        var at = new Dictionary<Vector3, int>(); var point = new int[n]; for (int v = 0; v < n; v++) { if (!at.TryGetValue(m.Positions[v], out int p)) at[m.Positions[v]] = p = at.Count; point[v] = p; }
        int np = at.Count; var edges = new Dictionary<(int, int), List<(Vector3 Face, Vector3 A, Vector3 B)>>(); var near = new HashSet<int>[np]; var shape = new Vector3[np];
        for (int t = 0; t < m.TriangleCount; t++)
        {
            int a = (int)m.Indices[t * 3], b = (int)m.Indices[t * 3 + 1], c = (int)m.Indices[t * 3 + 2];
            var f = Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]); if (f.LengthSquared() < 1e-20f) continue; foreach (int x in new[] { a, b, c }) shape[point[x]] += f; f = Vector3.Normalize(f);
            foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) })
            {
                int p = point[u], q = point[v]; if (p == q) continue;
                (near[p] ??= []).Add(q); (near[q] ??= []).Add(p);
                var key = p < q ? (p, q) : (q, p); if (!edges.TryGetValue(key, out var l)) edges[key] = l = [];
                l.Add(p < q ? (f, m.Normals[u], m.Normals[v]) : (f, m.Normals[v], m.Normals[u]));
            }
        }
        // points with a fold of the surface at them are left alone: lips, lids, clothes' edges, hard edges
        var fold = new bool[np]; foreach (var ((p, q), l) in edges) if (l.Count != 2 || Vector3.Dot(l[0].Face, l[1].Face) < 0.7f) fold[p] = fold[q] = true;
        var odd = new bool[np]; int found = 0;
        foreach (var ((p, q), l) in edges)
        {
            if (l.Count != 2 || Vector3.Dot(l[0].Face, l[1].Face) < Flat || fold[p] || fold[q]) continue;
            if (Vector3.Dot(l[0].A, l[1].A) < Jump || Vector3.Dot(l[0].B, l[1].B) < Jump || Vector3.Dot(l[0].A, l[0].B) < Jump) { odd[p] = odd[q] = true; found++; }
        }
        if (found < 3) return 0;
        // a whole mesh that jumps everywhere is flat shaded on purpose
        if (odd.Count(x => x) > 0.3f * np) return 0;
        // the patch is the side of each jump whose normals leave the surface's own direction, with all that joins it
        var now = new Vector3[np]; for (int v = 0; v < n; v++) now[point[v]] += m.Normals[v];
        bool Off(int p) => now[p].LengthSquared() > 1e-12f && shape[p].LengthSquared() > 1e-20f && Vector3.Dot(Vector3.Normalize(now[p]), Vector3.Normalize(shape[p])) < 0.93f;
        var queue = new Queue<int>(); for (int p = 0; p < np; p++) if (odd[p]) { if (Off(p)) queue.Enqueue(p); else odd[p] = false; }
        while (queue.Count > 0) foreach (int q in near[queue.Dequeue()]) if (!odd[q] && Off(q) && !fold[q]) { odd[q] = true; queue.Enqueue(q); }
        // a small patch whose normals all look one way; a face shaded smoothly by rounded normals is left alone
        var group = new int[np];
        for (int s = 0, g = 0; s < np; s++)
        {
            if (!odd[s] || group[s] != 0) continue;
            g++; group[s] = g; var part = new List<int> { s };
            for (int i = 0; i < part.Count; i++) foreach (int q in near[part[i]]) if (odd[q] && group[q] == 0) { group[q] = g; part.Add(q); }
            if (part.Count > 60 || part.Aggregate(Vector3.Zero, (a, p) => a + Vector3.Normalize(now[p])).Length() < 0.94f * part.Count) foreach (int p in part) odd[p] = false;
        }
        var todo = Enumerable.Range(0, np).Where(p => odd[p]).ToList(); foreach (int p in todo) now[p] = Vector3.Zero;
        for (int p = 0; p < np; p++) if (now[p].LengthSquared() > 1e-12f) now[p] = Vector3.Normalize(now[p]);
        for (int round = 0; round < 40; round++)
            foreach (int p in todo) { var s = now[p] * 0.01f; foreach (int q in near[p]) if (!fold[q]) s += now[q]; if (s.LengthSquared() > 1e-12f) now[p] = Vector3.Normalize(s); }
        int changed = 0;
        for (int v = 0; v < n; v++) if (odd[point[v]] && now[point[v]] != Vector3.Zero) { m.Normals[v] = now[point[v]]; changed++; }
        return changed;
    }
}
