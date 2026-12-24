using System.Numerics;
using OotModStudio.Import.Check;
using OotModStudio.Preview;

namespace OotModStudio.Import.Mesh;

/// What is done to a part's surface: as the file has it, every triangle turned over, only the triangles and connected pieces
/// that face the wrong way turned over, or a second side added.
public enum SurfaceMode { AsFile, Flip, TurnOut, BothSides }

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
        if (mode == SurfaceMode.AsFile || m.Indices.Length == 0) return m;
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

    /// Turns or doubles the parts of the session's preview that the game would show holes in: one change that Undo takes
    /// back. Parts in <paramref name="tried"/> have had their go (what the user undoes is not put back). Returns what
    /// was done in plain words (a new fit is needed then), null when nothing was.
    public static async Task<string?> FixSession(ImportSession session, ISet<string> tried)
    {
        var plan = session.Plan; var model = session.Preview; int at = session.Changes;
        if (plan == null || model == null || session.Finished != null || session.Building) return null;
        if (model.Meshes.Any(m => m.Indices.Any(i => i >= m.Positions.Length))) return null;   // nothing to measure
        var skip = tried.Concat(session.Settings.PartFixes.Where(f => f.Value.Surface != SurfaceMode.AsFile).Select(f => f.Key)).ToHashSet(StringComparer.Ordinal);
        var (fixes, said) = await Task.Run(() => ForHoles(model, skip));
        if (fixes.Count == 0 || at != session.Changes || !ReferenceEquals(session.Plan, plan) || session.Building) return null;
        tried.UnionWith(fixes.Keys);
        var chosen = new Dictionary<string, PartFix>(session.Settings.PartFixes, StringComparer.Ordinal);
        foreach (var (part, mode) in fixes) chosen[part] = chosen.GetValueOrDefault(part, new PartFix()) with { Surface = mode };
        session.Change(s => s with { PartFixes = chosen });
        return string.Join(" ", said);
    }

    /// The fix for the parts the game would show holes in: their wrongly facing pieces turned over when that closes the
    /// holes without opening others, else a second side. <paramref name="model"/>: the preview of the plan as it is.
    /// Returns the choice per part and what was done in plain words.
    public static (Dictionary<string, SurfaceMode> Fixes, List<string> Said) ForHoles(PreviewModel model, IReadOnlyCollection<string> skip)
    {
        var fixes = new Dictionary<string, SurfaceMode>(StringComparer.Ordinal);
        var said = new List<string>();
        var now = SeeThrough.Measure(model);
        foreach (var part in SeeThrough.Flagged(now).Where(p => !skip.Contains(p.Name)))
        {
            var mesh = model.Meshes[part.Mesh];
            var wrong = FacingWrong(mesh.Positions, mesh.Normals, mesh.Indices);
            var mode = SurfaceMode.BothSides;
            if (wrong.Any(w => w))
            {
                var after = SeeThrough.Measure(With(model, part.Mesh, Turned(mesh.Indices, wrong)));
                bool closed = !SeeThrough.Flagged(after).Any(p => p.Mesh == part.Mesh);
                bool noWorse = SeeThrough.Flagged(after).All(p => now.FirstOrDefault(q => q.Mesh == p.Mesh) is { } was && p.HolePixels <= was.HolePixels);
                if (closed && noWorse) mode = SurfaceMode.TurnOut;
            }
            fixes[part.Name] = mode;
            string where = part.Where.Length > 0 ? $"of the {part.Where}" : $"(\u201c{part.Name}\u201d)";
            said.Add(mode == SurfaceMode.TurnOut ? $"Turned 1 part {where} to face outward." : $"Gave 1 part {where} a second side so it isn't see-through.");
        }
        return (fixes, said);
    }

    /// The model with one part's triangles in another order, for measuring.
    static PreviewModel With(PreviewModel model, int mesh, uint[] indices)
    {
        var copy = new PreviewModel { Name = model.Name };
        copy.Materials.AddRange(model.Materials);
        copy.Bones.AddRange(model.Bones);
        for (int i = 0; i < model.Meshes.Count; i++)
        {
            var m = model.Meshes[i];
            copy.Meshes.Add(i != mesh ? m : new PreviewMesh
            {
                Name = m.Name, Material = m.Material, Positions = m.Positions, Normals = m.Normals, Uv0 = m.Uv0, Indices = indices,
                Influences = m.Influences, Bones = m.Bones, Weights = m.Weights,
            });
        }
        return copy;
    }
}
