using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Mesh;

/// What is done to a part's surface: as the file has it, every triangle turned over, only the triangles and connected pieces
/// that face the wrong way turned over, or a second side added. AsFile is no choice: the import closes what the game would
/// leave open (<see cref="OpenSurfaces"/>); Keep is the user's word that the part stays as the file has it.
public enum SurfaceMode { AsFile, Flip, TurnOut, BothSides, Keep }

/// One part's choices in the import window; a null field stays automatic.
public sealed record PartFix(string? Material = null, Transparency? Transparency = null, float? Cutoff = null, SurfaceMode Surface = SurfaceMode.AsFile)
{
    /// Nothing chosen: the same as no entry at all.
    public bool IsAutomatic => Material == null && Transparency == null && Cutoff == null && Surface == SurfaceMode.AsFile;
}

/// Turns a part's surface the right way for a game that draws one side of it. Positions, UVs, weights and vertex colours
/// stay as they are; only the order of triangle corners and the direction of normals change.
public static class SurfaceFix
{
    /// The part with the choice applied (the part itself when there is nothing to do).
    public static MeshData Apply(MeshData m, SurfaceMode mode)
    {
        if (mode is SurfaceMode.AsFile or SurfaceMode.Keep || m.Indices.Length == 0) return m;
        int n = m.VertexCount;
        if (mode == SurfaceMode.BothSides)
        {
            const int K = MeshData.MaxInfluences;
            var twice = Enumerable.Range(0, n * 2).Select(i => i % n).ToArray();
            var indices = new uint[m.Indices.Length * 2];
            m.Indices.CopyTo(indices, 0);
            for (int i = 0; i + 2 < m.Indices.Length; i += 3)
            {
                int at = m.Indices.Length + i;
                indices[at] = m.Indices[i] + (uint)n; indices[at + 1] = m.Indices[i + 2] + (uint)n; indices[at + 2] = m.Indices[i + 1] + (uint)n;
            }
            var both = Copy(m, indices);
            both.Positions = Pick(m.Positions, twice);
            both.Normals = Pick(m.Normals, twice);
            for (int v = n; v < both.Normals.Length; v++) both.Normals[v] = -both.Normals[v];
            both.Uv0 = m.Uv0.Length == n ? Pick(m.Uv0, twice) : m.Uv0;
            if (m.Tangents?.Length == n)
            {
                both.Tangents = Pick(m.Tangents, twice);
                for (int v = n; v < n * 2; v++) both.Tangents[v].W = -both.Tangents[v].W;
            }
            if (m.BoneIndices.Length == n * K) { both.BoneIndices = [.. m.BoneIndices, .. m.BoneIndices]; both.Weights = [.. m.Weights, .. m.Weights]; }
            both.CopyOptionalFrom(m, twice);
            return both;
        }

        var turn = mode == SurfaceMode.Flip ? null : FacingWrong(m.Positions, m.Normals, m.Indices);
        var order = Turned(m.Indices, turn);
        var fixedUp = Copy(m, order);
        if (m.Normals.Length != n) return fixedUp;
        // a normal that now points away from its triangles' new front is turned with them
        var front = new Vector3[n];
        for (int i = 0; i + 2 < order.Length; i += 3)
        {
            if (turn != null && !turn[i / 3]) continue;
            int a = (int)order[i], b = (int)order[i + 1], c = (int)order[i + 2];
            var g = Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]);
            front[a] += g; front[b] += g; front[c] += g;
        }
        fixedUp.Normals = [.. m.Normals];
        var tangents = m.Tangents?.Length == n ? (Vector4[])m.Tangents.Clone() : null;
        for (int v = 0; v < n; v++)
        {
            if (Vector3.Dot(front[v], m.Normals[v]) >= 0) continue;
            fixedUp.Normals[v] = -m.Normals[v];
            if (tangents != null) tangents[v].W = -tangents[v].W;
        }
        if (tangents != null) fixedUp.Tangents = tangents;
        return fixedUp;
    }

    /// The part with the triangles that wind against their own normals turned, and nothing else changed (the part itself: none do).
    public static MeshData AlongNormals(MeshData m)
    {
        if (m.Normals.Length != m.VertexCount) return m;
        var against = new bool[m.TriangleCount];
        for (int t = 0; t < against.Length; t++)
        {
            int a = (int)m.Indices[t * 3], b = (int)m.Indices[t * 3 + 1], c = (int)m.Indices[t * 3 + 2];
            against[t] = Vector3.Dot(Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]), m.Normals[a] + m.Normals[b] + m.Normals[c]) < 0;
        }
        return against.Any(x => x) ? Copy(m, Turned(m.Indices, against)) : m;
    }

    /// The part with a second side for these triangles only.
    public static MeshData AddBacks(MeshData m, IReadOnlySet<int> triangles)
    {
        var both = Apply(m, SurfaceMode.BothSides);
        if (ReferenceEquals(both, m)) return m;
        both.Indices = [.. m.Indices, .. both.Indices.Skip(m.Indices.Length).Where((_, i) => triangles.Contains(i / 3))];
        return both;
    }

    /// The part with a second side at every level of detail, for each triangle that hasn't one yet: a level may hold backs from before
    /// it was reduced, and two layers in one place may only face opposite ways. Each level's new corners follow its own.
    /// Null: a level would have more corners than the game can index.
    public static LodMesh? AddBacks(LodMesh part)
    {
        var m = part.Mesh; int n = m.VertexCount;
        var both = Apply(m, SurfaceMode.BothSides);
        var order = new List<int>(); var levels = new List<uint[]>(); var ranges = new List<(int First, int Count)>();
        foreach (var level in part.Lods)
        {
            // a triangle by its places, from its lowest corner on: the same turning the same way round
            (Vector3, Vector3, Vector3) At(int t, bool back)
            {
                Vector3 a = m.Positions[level[t]], b = m.Positions[level[t + (back ? 2 : 1)]], c = m.Positions[level[t + (back ? 1 : 2)]];
                static bool Less(Vector3 x, Vector3 y) => (x.X, x.Y, x.Z).CompareTo((y.X, y.Y, y.Z)) < 0;
                return Less(b, a) && !Less(c, b) ? (b, c, a) : Less(c, a) ? (c, a, b) : (a, b, c);
            }
            var there = Enumerable.Range(0, level.Length / 3).Select(t => At(t * 3, false)).ToHashSet();
            var all = new List<uint>(level);
            for (int t = 0; t + 2 < level.Length; t += 3)
                if (there.Add(At(t, true))) all.AddRange([level[t] + (uint)n, level[t + 2] + (uint)n, level[t + 1] + (uint)n]);
            var place = new Dictionary<uint, uint>(); int first = order.Count;
            foreach (uint v in all.Distinct().Order()) { place[v] = (uint)order.Count; order.Add((int)v); }
            if (order.Count - first > ushort.MaxValue) return null;
            levels.Add([.. all.Select(v => place[v])]); ranges.Add((first, order.Count - first));
        }
        var o = new LodMesh { Mesh = MeshReducer.Subset(both, [.. order], [.. levels.SelectMany(l => l)]) };
        o.Lods.AddRange(levels); o.Ranges.AddRange(ranges);
        return o;
    }

    static T[] Pick<T>(T[] a, int[] from)
    {
        var o = new T[from.Length];
        for (int i = 0; i < o.Length; i++) o[i] = a[from[i]];
        return o;
    }

    static MeshData Copy(MeshData m, uint[] indices)
    {
        var c = new MeshData
        {
            Name = m.Name, Material = m.Material, Positions = m.Positions, Normals = m.Normals, Tangents = m.Tangents, Uv0 = m.Uv0, Uv1 = m.Uv1,
            Colors = m.Colors, Indices = indices, BoneIndices = m.BoneIndices, Weights = m.Weights,
        };
        foreach (var (k, v) in m.Extra) c.Extra[k] = v;
        foreach (var (k, v) in m.Origins) c.Origins[k] = v;
        return c;
    }

    /// The indices with the marked triangles (all of them for null) turned over.
    static uint[] Turned(uint[] indices, bool[]? which)
    {
        var o = (uint[])indices.Clone();
        for (int i = 0; i + 2 < o.Length; i += 3)
            if (which == null || which[i / 3]) (o[i + 1], o[i + 2]) = (o[i + 2], o[i + 1]);
        return o;
    }

    /// Per triangle: whether it faces the wrong way, that is, it winds against its own normals, or its connected piece
    /// (corners in the same place) as a whole faces in toward its own middle.
    internal static bool[] FacingWrong(Vector3[] positions, Vector3[] normals, uint[] indices)
    {
        var place = new Dictionary<(int, int, int), int>();
        var at = new int[positions.Length];
        for (int v = 0; v < positions.Length; v++)
        {
            var p = positions[v];
            var key = ((int)MathF.Round(p.X * 20000), (int)MathF.Round(p.Y * 20000), (int)MathF.Round(p.Z * 20000));
            if (!place.TryGetValue(key, out at[v])) place[key] = at[v] = place.Count;
        }
        var parent = Enumerable.Range(0, place.Count).ToArray();
        int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        int tris = indices.Length / 3;
        for (int t = 0; t < tris; t++)
        {
            int a = Root(at[indices[t * 3]]);
            parent[Root(at[indices[t * 3 + 1]])] = a;
            parent[Root(at[indices[t * 3 + 2]])] = a;
        }
        var piece = new int[tris];
        var against = new bool[tris];
        var faces = new (Vector3 G, Vector3 Centre)[tris];
        var middle = new Dictionary<int, (Vector3 Sum, float Area)>();
        for (int t = 0; t < tris; t++)
        {
            int a = (int)indices[t * 3], b = (int)indices[t * 3 + 1], c = (int)indices[t * 3 + 2];
            var g = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            var centre = (positions[a] + positions[b] + positions[c]) / 3;
            against[t] = normals.Length == positions.Length && Vector3.Dot(g, normals[a] + normals[b] + normals[c]) < 0;
            faces[t] = (g, centre);
            piece[t] = Root(at[a]);
            var had = middle.GetValueOrDefault(piece[t]);
            middle[piece[t]] = (had.Sum + centre * g.Length(), had.Area + g.Length());
        }
        // inward as a whole: judged on the triangles their normals agree with
        var outward = new Dictionary<int, float>();
        for (int t = 0; t < tris; t++)
        {
            var (sum, area) = middle[piece[t]];
            if (area > 0 && !against[t]) outward[piece[t]] = outward.GetValueOrDefault(piece[t]) + Vector3.Dot(faces[t].G, faces[t].Centre - sum / area);
        }
        return [.. Enumerable.Range(0, tris).Select(t => against[t] || outward.GetValueOrDefault(piece[t]) < 0)];
    }
}
