using System.Numerics;
using System.Text.RegularExpressions;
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
        return changed + Steps(src);
    }

    static readonly Regex FaceJoint = new("eye|lid|mouth|lip|cheek|nose|jaw|brow|mabuta|futae|mayu|kuchi", RegexOptions.IgnoreCase), HeadJoint = new("head(?!gear|band|dress|phone|wear)|kao|^face", RegexOptions.IgnoreCase), NotSkin = new("hair|hat|ear|glass|mask|teeth|tooth|tongue|pupil|iris", RegexOptions.IgnoreCase);

    /// Guilty Gear Strive's faces are made of steps: the side of the nose has one normal all over, the band over the lids
    /// another, the triangle under the eye a third, so its two-tone light switches each on or off as a whole. The search above
    /// misses them because the side of the nose looks about where its surface does (it is the skin round it that doesn't), the
    /// band is a hundred points and the step under the eye is small. Here a step is known by itself: one normal over a surface
    /// that bends, on the skin of the face, ending in a jump where the surface goes on smoothly. A flat side of something
    /// has one normal as well, but doesn't bend. Points at a fold (lips, nostrils, the lids' edges) keep theirs.
    static int Steps(SourceModel src)
    {
        bool[] face = [.. src.Bones.Select(b => FaceJoint.IsMatch(b.Name) && !NotSkin.IsMatch(b.Name))], skin = [.. src.Bones.Select((b, i) => face[i] || HeadJoint.IsMatch(b.Name) && !NotSkin.IsMatch(b.Name))];
        var at = src.Bones.Where((_, i) => face[i]).Select(b => b.BindWorld.Translation).ToList(); if (at.Count < 4) return 0;
        Vector3 lo = at.Aggregate(Vector3.Min), hi = at.Aggregate(Vector3.Max), more = new(0.25f * (hi - lo).Length()); lo -= more; hi += more;
        return src.Meshes.Sum(m => Steps(m, skin, lo, hi));
    }

    static int Steps(MeshData m, bool[] skin, Vector3 lo, Vector3 hi)
    {
        const int K = MeshData.MaxInfluences, Most = 150; const float Same = 0.998f, Step = 0.97f, Bends = 0.97f;
        int n = m.VertexCount; if (n == 0 || m.Normals.Length != n || m.TriangleCount < 50 || m.Weights.Length < n * K) return 0;
        bool In(Vector3 p) => p.X >= lo.X && p.Y >= lo.Y && p.Z >= lo.Z && p.X <= hi.X && p.Y <= hi.Y && p.Z <= hi.Z;
        var id = new Dictionary<Vector3, int>(); var point = new int[n]; for (int v = 0; v < n; v++) { if (!id.TryGetValue(m.Positions[v], out int p)) id[m.Positions[v]] = p = id.Count; point[v] = p; }
        int np = id.Count; var shape = new Vector3[np]; var near = new HashSet<int>[np]; var edges = new Dictionary<(int, int), List<(int T, Vector3 Face)>>();
        // a corner is a place with one normal; those of a triangle whose normals agree are of one step
        var corner = new Dictionary<(int, Vector3), int>(); var of = new int[n]; for (int v = 0; v < n; v++) { var k = (point[v], m.Normals[v]); if (!corner.TryGetValue(k, out int c)) corner[k] = c = corner.Count; of[v] = c; }
        var up = Enumerable.Range(0, corner.Count).ToArray(); int Root(int x) { while (up[x] != x) x = up[x] = up[up[x]]; return x; }
        for (int t = 0; t < m.TriangleCount; t++)
        {
            int[] v = [(int)m.Indices[t * 3], (int)m.Indices[t * 3 + 1], (int)m.Indices[t * 3 + 2]]; if (!v.Any(x => In(m.Positions[x]))) continue;
            var f = Vector3.Cross(m.Positions[v[1]] - m.Positions[v[0]], m.Positions[v[2]] - m.Positions[v[0]]); if (f.LengthSquared() < 1e-20f) continue; foreach (int x in v) shape[point[x]] += f; f = Vector3.Normalize(f);
            for (int k = 0; k < 3; k++)
            {
                int a = v[k], b = v[(k + 1) % 3], p = point[a], q = point[b]; if (p == q) continue; (near[p] ??= []).Add(q); (near[q] ??= []).Add(p);
                var key = p < q ? (p, q) : (q, p); if (!edges.TryGetValue(key, out var l)) edges[key] = l = []; l.Add((t, f));
                if (Vector3.Dot(m.Normals[a], m.Normals[b]) > Same) up[Root(of[a])] = Root(of[b]);
            }
        }
        var fold = new bool[np]; foreach (var ((p, q), l) in edges) if (l.Count != 2 || Vector3.Dot(l[0].Face, l[1].Face) < 0.7f) fold[p] = fold[q] = true;
        // where a step ends: beside a corner of another normal, over a surface that goes straight on
        var ends = new Dictionary<int, HashSet<(int, int)>>();
        foreach (var (e, l) in edges)
        {
            if (l.Count != 2 || Vector3.Dot(l[0].Face, l[1].Face) < Flat || fold[e.Item1] || fold[e.Item2]) continue;
            var c = l.SelectMany(x => Enumerable.Range(0, 3).Select(k => (int)m.Indices[x.T * 3 + k])).Where(v => point[v] == e.Item1 || point[v] == e.Item2).Distinct().ToList();
            foreach (int a in c) if (c.Any(b => Vector3.Dot(m.Normals[a], m.Normals[b]) < Step)) { int r = Root(of[a]); if (!ends.TryGetValue(r, out var s)) ends[r] = s = []; s.Add(e); }
        }
        if (ends.Count == 0) return 0;
        bool Skin(int v) { float on = 0, all = 0; for (int k = 0; k < K; k++) { float w = m.Weights[v * K + k]; all += w; if (m.BoneIndices[v * K + k] is >= 0 and var b && b < skin.Length && skin[b]) on += w; } return on > 0.5f * all; }
        var todo = new Dictionary<int, Vector3>();   // with the normal of the step
        foreach (var g in Enumerable.Range(0, n).GroupBy(v => Root(of[v])).Where(g => ends.TryGetValue(g.Key, out var s) && s.Count >= 6))
        {
            var at = g.Select(v => point[v]).Distinct().ToList(); if (at.Count > Most || at.Count < 3 || ends[g.Key].Count < 0.4f * at.Count || g.Count(Skin) < 0.8f * g.Count() || !g.All(v => In(m.Positions[v]))) continue;
            var one = Vector3.Normalize(g.Aggregate(Vector3.Zero, (a, v) => a + m.Normals[v])); if (g.Any(v => Vector3.Dot(m.Normals[v], one) < 0.995f)) continue;
            if (at.Count(p => shape[p].LengthSquared() > 1e-20f && Vector3.Dot(Vector3.Normalize(shape[p]), one) < Bends) < 0.33f * at.Count) continue;
            foreach (int p in at) if (!fold[p]) todo[p] = one;
        }
        if (todo.Count == 0) return 0;
        var now = new Vector3[np]; for (int v = 0; v < n; v++) now[point[v]] += m.Normals[v];
        for (int p = 0; p < np; p++) now[p] = todo.ContainsKey(p) || now[p].LengthSquared() < 1e-12f ? Vector3.Zero : Vector3.Normalize(now[p]);
        for (int round = 0; round < 80; round++)
            // drawn a little to the step's own normal: it fades towards its rim instead of going, or a nose had no sides
            foreach (var (p, own) in todo) { var s = Vector3.Zero; int by = 0; foreach (int q in near[p]) if (!fold[q] && now[q] != Vector3.Zero) { s += now[q]; by++; } if (by > 0 && (s += own * (0.12f * by)).LengthSquared() > 1e-12f) now[p] = Vector3.Normalize(s); }
        int changed = 0; for (int v = 0; v < n; v++) if (todo.ContainsKey(point[v]) && now[point[v]] != Vector3.Zero) { m.Normals[v] = now[point[v]]; changed++; }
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
