using System.Numerics;
using OotModStudio.Import.Materials;
using OotModStudio.Preview;

namespace OotModStudio.Import.Mesh;

/// Cards stored twice, back to back. A game that draws only the front of a triangle keeps each hair card twice in exactly one
/// place: once facing out, once facing in, in one part or shared between two. This game's hair and cut-out materials draw both
/// sides and its own hair holds each card once, so the two fought for the same pixels, one lit and one dark: specks all over the
/// hair. One of the two goes. A part whose material draws the front alone keeps both: its inner side is the lining one sees.
public static class BackCopies
{
    /// How far apart (of the parts' height) two corners are still the same place.
    const float Near = 2e-5f;
    /// The same place on the picture, the same colour, the same weights: more than this apart, the two are two different things.
    const float SameUv = 0.002f, SameColour = 0.02f, SameWeight = 0.05f;

    /// What was taken: the parts, in their order (one that lost nothing is itself), and how many triangles.
    public sealed record Result(IReadOnlyList<MeshData> Parts, int Taken, IReadOnlyList<string> From)
    {
        internal IReadOnlyList<bool[]?> Gone { get; init; } = [];
        /// The same in short, for the import window.
        public string? Words => Taken == 0 ? null : $"Surfaces stored twice in one place, now drawn once: {Taken} triangles.";
        /// One line for the log.
        public string? Said => Taken == 0 ? null : $"stored twice: {Taken:N0} triangles lay back to back with another in the same place on {string.Join(", ", From)}; the ones facing out stay, their material draws both sides";
        /// Other parts with the same corners and triangles, without what these lost.
        internal List<MeshData> Same(IReadOnlyList<MeshData> parts) => [.. parts.Select((m, i) => Gone.ElementAtOrDefault(i) is { } g ? Without(m, g) : m)];
    }

    /// A plan's parts, <paramref name="built"/> on the way or as fitted, with each such card once. Two copies move alike in the
    /// file; a step on the way (a stray weight mended on one of them, hair on its strands) may part them a little, so alike as fitted or as built will do. Only where the written material shows both sides of a cut-out or see-through
    /// part; between two parts only when both wear the same picture on the same material. Not from a part that is left out, nor
    /// for one, and not where the user has chosen the surface.
    public static Result Of(ImportPlan plan, PreviewModel skeleton, IReadOnlyList<MeshData>? built = null)
    {
        IReadOnlyList<MeshData> parts = plan.Fitted.Meshes; if (built != null && !built.Select(m => (m.VertexCount, m.Indices.Length)).SequenceEqual(parts.Select(m => (m.VertexCount, m.Indices.Length)))) parts = built;
        var none = new Result(built ?? parts, 0, []); if (Rig.RigFitter.IsGameModel(plan.Source)) return none;
        var groups = new Dictionary<(string, Transparency, float, string), int>(); var look = new int[parts.Count]; var strands = new bool[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            look[i] = -1; if (i >= plan.Materials.PartMaterial.Length || !plan.Included(plan.Fitted.Meshes[i]) || plan.Chosen([parts[i].Name])) continue;
            var r = plan.Materials.For(i); if (r.Transparency == Transparency.Solid || plan.TargetMaterials.FirstOrDefault(t => t.Name == r.Borrowed)?.Faces != DrawnFaces.Both) continue;
            var key = (r.Borrowed, r.Transparency, r.Cutoff, r.BaseColour.Hash); if (!groups.TryGetValue(key, out int g)) groups[key] = g = groups.Count;
            look[i] = g; strands[i] = r.Strands || ImportPipeline.IsHair(parts[i].Name, r.Borrowed);
        }
        var once = groups.Count == 0 ? none : Once(parts, look, Inside(skeleton, strands), built);
        return once.Taken == 0 ? none : built == null ? once : once with { Parts = once.Same(built) };
    }

    /// The pure part. <paramref name="look"/>: parts of the same number wear the same (-1: not touched); <paramref name="inside"/>: for a part
    /// and a place, what lies behind it, seen from outside (null: either copy may stay); <paramref name="later"/>: the same parts with the weights of a later step.
    internal static Result Once(IReadOnlyList<MeshData> parts, int[] look, Func<int, Vector3, Vector3>? inside, IReadOnlyList<MeshData>? later = null)
    {
        var none = new Result(parts, 0, []);
        float lo = float.MaxValue, hi = float.MinValue; foreach (var m in parts) foreach (var p in m.Positions) { lo = Math.Min(lo, p.Y); hi = Math.Max(hi, p.Y); }
        float near = Near * (hi - lo); if (!(near > 0) || !float.IsFinite(near)) return none;

        // 1. corners in the same place get the same number, whatever part they are of
        // (the very same place first: in a mesh finer than the tolerance the nearest one may be a neighbour)
        var place = new int[parts.Count][]; var exact = new Dictionary<Vector3, int>(); var spots = new List<Vector3>(); var cells = new Dictionary<(int, int, int), int>(); var nextAt = new List<int>();
        (int X, int Y, int Z) Cell(Vector3 p) => ((int)MathF.Floor(p.X / (2 * near)), (int)MathF.Floor(p.Y / (2 * near)), (int)MathF.Floor(p.Z / (2 * near)));
        for (int i = 0; i < parts.Count; i++)
        {
            var m = parts[i]; if (look[i] < 0 || m.Uv0.Length != m.VertexCount) { place[i] = []; continue; }
            var of = place[i] = new int[m.VertexCount];
            for (int v = 0; v < of.Length; v++)
            {
                var p = m.Positions[v]; if (exact.TryGetValue(p, out of[v])) continue; var (a, b) = (Cell(p - new Vector3(near)), Cell(p + new Vector3(near))); int at = -1;
                for (int x = a.X; x <= b.X && at < 0; x++) for (int y = a.Y; y <= b.Y && at < 0; y++) for (int z = a.Z; z <= b.Z && at < 0; z++)
                    for (int s = cells.GetValueOrDefault((x, y, z), -1); s >= 0 && at < 0; s = nextAt[s]) if (Vector3.DistanceSquared(spots[s], p) <= near * near) at = s;
                if (at < 0) { at = spots.Count; spots.Add(p); var c = Cell(p); nextAt.Add(cells.GetValueOrDefault(c, -1)); cells[c] = at; }
                exact[p] = of[v] = at;
            }
        }

        // 2. triangles on the same three places, by which way round they go: each with one that goes the other way
        var tris = new List<Tri>(); var last = new Dictionary<(int, int, int), int>(); var before = new List<int>(); var mate = new List<int>();
        for (int i = 0; i < parts.Count; i++)
        {
            if (place[i].Length == 0) continue; var m = parts[i];
            for (int t = 0; t < m.TriangleCount; t++)
            {
                var (key, first, even) = Order(place[i][m.Indices[3 * t]], place[i][m.Indices[3 * t + 1]], place[i][m.Indices[3 * t + 2]]);
                if (key.A == key.B || key.B == key.C) continue;
                var tri = new Tri(i, t, key.A, key.B, key.C, first, even); int me = tris.Count, with = -1, head = last.GetValueOrDefault(key, -1);
                for (int o = head; o >= 0 && with < 0; o = before[o]) if (mate[o] < 0 && tris[o].Even != even && look[tris[o].Part] == look[i] && Alike(parts, tri, tris[o]) && (Moves(parts, tri, tris[o]) || later != null && Moves(later, tri, tris[o]))) with = o;
                tris.Add(tri); before.Add(head); mate.Add(with); last[key] = me; if (with >= 0) mate[with] = me;
            }
        }
        // a card: the pair's two triangles, the even one first; a triangle without a copy is one too, with only one side
        var cards = new List<(int Even, int Odd)>(); int pairs = 0;
        for (int t = 0; t < tris.Count; t++) if (mate[t] > t) { cards.Add(tris[t].Even ? (t, mate[t]) : (mate[t], t)); pairs++; }
        if (pairs == 0) return none;
        for (int t = 0; t < tris.Count; t++) if (mate[t] < 0) cards.Add(tris[t].Even ? (t, -1) : (-1, t));

        // 3. cards that share an edge are one sheet and turn the same way: which of the two that is, is asked of the whole sheet
        var up = Enumerable.Range(0, pairs).ToArray(); var turned = new bool[pairs];   // (turned: against the one it hangs on)
        (int Root, bool Turned) Root(int c)
        {
            int r = c; bool t = false; while (up[r] != r) { t ^= turned[r]; r = up[r]; }
            for (bool left = t; up[c] != c && up[c] != r;) { int n = up[c]; bool was = turned[c]; (up[c], turned[c]) = (r, left); left ^= was; c = n; }
            return (r, t);
        }
        void Tie(int p, int q, bool same) { var (a, b) = (Root(p), Root(q)); if (a.Root != b.Root) { up[b.Root] = a.Root; turned[b.Root] = a.Turned ^ b.Turned ^ !same; } }
        // a card stored four times is two pairs in one place: were one to keep its front and the other its back, they would fight again
        var there = new Dictionary<(int, int, int), int>(); for (int c = 0; c < pairs; c++) { var t = tris[cards[c].Even]; if (!there.TryAdd((t.A, t.B, t.C), c)) Tie(there[(t.A, t.B, t.C)], c, true); }
        var edges = new Dictionary<(int, int), List<(int Card, bool Up)>>();
        for (int c = 0; c < cards.Count; c++)
        {
            var t = tris[cards[c].Even >= 0 ? cards[c].Even : cards[c].Odd];
            // the even one goes from the lowest place to the next and on: up, up, and down again
            foreach (var (a, b, rises) in new[] { (t.A, t.B, true), (t.B, t.C, true), (t.A, t.C, false) }) { if (!edges.TryGetValue((a, b), out var l)) edges[(a, b)] = l = new(2); l.Add((c, rises)); }
        }
        var beside = new List<(int Card, bool Even)>();
        foreach (var (edge, l) in edges)
        {
            for (int x = 0; x < l.Count; x++) for (int y = x + 1; y < l.Count; y++)
            {
                // more than two meet there: only those that share the file's own corners belong together
                if (l.Count > 2 && !Joined(l[x].Card, l[y].Card, edge)) continue;
                bool same = l[x].Up != l[y].Up; int p = l[x].Card, q = l[y].Card;   // neighbours run along their edge opposite ways
                if (p < pairs && q < pairs) Tie(p, q, same);
                else if (p < pairs || q < pairs) { if (p >= pairs) (p, q) = (q, p); beside.Add((p, cards[q].Even >= 0 == same)); }
            }
        }
        bool Joined(int p, int q, (int A, int B) edge)
        {
            foreach (int s in new[] { cards[p].Even, cards[p].Odd }) foreach (int t in new[] { cards[q].Even, cards[q].Odd })
                if (s >= 0 && t >= 0 && tris[s].Part == tris[t].Part && Corner(s, edge.A) == Corner(t, edge.A) && Corner(s, edge.B) == Corner(t, edge.B)) return true;
            return false;
        }
        uint Corner(int t, int at) { var m = parts[tris[t].Part]; for (int k = 0; k < 2; k++) if (place[tris[t].Part][m.Indices[3 * tris[t].Index + k]] == at) return m.Indices[3 * tris[t].Index + k]; return m.Indices[3 * tris[t].Index + 2]; }

        // a sheet that goes on without copies turns as that rest does; any other looks away from what lies behind it
        var rest = new int[pairs]; foreach (var (c, even) in beside) { var (r, t) = Root(c); rest[r] += even ^ t ? 1 : -1; }
        var outward = new double[pairs];
        if (inside != null)
            for (int c = 0; c < pairs; c++)
            {
                var (r, t) = Root(c); var (e, o) = (tris[cards[c].Even], tris[cards[c].Odd]); var (a, b, d) = (spots[e.A], spots[e.B], spots[e.C]);
                var face = Vector3.Cross(b - a, d - a); float area = face.Length(); if (!(area > 0)) continue;
                // what is lit is the normals: they say which way a copy looks, its winding only where they don't
                var look1 = Look(e) - Look(o); if (look1.Length() < 0.2f) look1 = face / area;
                var mid = (a + b + d) / 3; var away = mid - inside(e.Part, mid); float far = away.Length(); if (!(far > 0)) continue;
                double s = area * Vector3.Dot(Vector3.Normalize(look1), away / far); if (double.IsFinite(s)) outward[r] += t ? -s : s;
            }
        Vector3 Look(Tri t) { var m = parts[t.Part]; if (m.Normals.Length != m.VertexCount) return default; var n = m.Normals[m.Indices[3 * t.Index]] + m.Normals[m.Indices[3 * t.Index + 1]] + m.Normals[m.Indices[3 * t.Index + 2]]; return n.Length() is > 0.01f and var l ? n / l : default; }

        var gone = new bool[]?[parts.Count];
        for (int c = 0; c < pairs; c++)
        {
            var (r, t) = Root(c); bool even = (rest[r] != 0 ? rest[r] > 0 : outward[r] >= 0) ^ t; var off = tris[even ? cards[c].Odd : cards[c].Even];
            (gone[off.Part] ??= new bool[parts[off.Part].TriangleCount])[off.Index] = true;
        }
        var touched = cards.Take(pairs).SelectMany(c => new[] { tris[c.Even].Part, tris[c.Odd].Part }).Distinct().Order().Select(i => parts[i].Name).ToList();
        return new([.. parts.Select((m, i) => gone[i] is { } g ? Without(m, g) : m)], pairs, touched) { Gone = gone };
    }

    /// A triangle by the numbers of its places, in rising order; Even: it goes round that way.
    readonly record struct Tri(int Part, int Index, int A, int B, int C, int First, bool Even);

    /// The three places in rising order, which corner has the lowest, and whether the triangle goes round in that order.
    static ((int A, int B, int C) Key, int First, bool Even) Order(int a, int b, int c)
    {
        int first = a <= b && a <= c ? 0 : b <= c ? 1 : 2; var (x, y, z) = first == 0 ? (a, b, c) : first == 1 ? (b, c, a) : (c, a, b);
        return y <= z ? ((x, y, z), first, true) : ((x, z, y), first, false);
    }

    /// Two copies that show the same.
    static bool Alike(IReadOnlyList<MeshData> parts, Tri s, Tri t)
    {
        var (m, n) = (parts[s.Part], parts[t.Part]);
        for (int k = 0; k < 3; k++)
        {
            // from the lowest place on, one goes round against the other
            uint u = m.Indices[3 * s.Index + (s.First + k) % 3], v = n.Indices[3 * t.Index + (t.First + 3 - k) % 3];
            var d = m.Uv0[u] - n.Uv0[v]; if (!(MathF.Abs(d.X) <= SameUv && MathF.Abs(d.Y) <= SameUv)) return false;
            if (m.Colors?.Length == m.VertexCount && n.Colors?.Length == n.VertexCount) { var c = Vector4.Abs(m.Colors[u] - n.Colors[v]); if (!(MathF.Max(MathF.Max(c.X, c.Y), MathF.Max(c.Z, c.W)) <= SameColour)) return false; }
        }
        return true;
    }

    /// And that move the same.
    static bool Moves(IReadOnlyList<MeshData> parts, Tri s, Tri t)
    {
        var (m, n) = (parts[s.Part], parts[t.Part]); if (m.Weights.Length != m.VertexCount * K || n.Weights.Length != n.VertexCount * K) return true;
        for (int k = 0; k < 3; k++) if (!(Apart(m, m.Indices[3 * s.Index + (s.First + k) % 3], n, n.Indices[3 * t.Index + (t.First + 3 - k) % 3]) <= SameWeight)) return false;
        return true;
    }

    const int K = MeshData.MaxInfluences;
    static float Apart(MeshData m, uint u, MeshData n, uint v)
    {
        float apart = 0;
        for (int k = 0; k < K; k++) { if (m.Weights[u * K + k] is > 0 and var w) apart += MathF.Max(0, w - Of(n, v, m.BoneIndices[u * K + k])); if (n.Weights[v * K + k] is > 0 and var x) apart += MathF.Max(0, x - Of(m, u, n.BoneIndices[v * K + k])); }
        return apart;
        static float Of(MeshData m, uint v, int bone) { float w = 0; for (int k = 0; k < K; k++) if (m.BoneIndices[v * K + k] == bone) w += m.Weights[v * K + k]; return w; }
    }

    /// The part without these triangles, nor the corners only they had.
    static MeshData Without(MeshData m, bool[] gone)
    {
        var at = new int[m.VertexCount]; Array.Fill(at, -1); var keep = new List<int>(); var indices = new List<uint>(m.Indices.Length);
        // (corners stay in the file's order)
        var used = new bool[m.VertexCount]; for (int t = 0; t < gone.Length; t++) if (!gone[t]) for (int k = 0; k < 3; k++) used[m.Indices[3 * t + k]] = true;
        for (int v = 0; v < used.Length; v++) if (used[v]) { at[v] = keep.Count; keep.Add(v); }
        for (int t = 0; t < gone.Length; t++) if (!gone[t]) for (int k = 0; k < 3; k++) indices.Add((uint)at[m.Indices[3 * t + k]]);
        int[] from = [.. keep]; int n = m.VertexCount; var r = m.Shallow();
        r.Indices = [.. indices]; r.Positions = [.. from.Select(v => m.Positions[v])];
        if (m.Normals.Length == n) r.Normals = [.. from.Select(v => m.Normals[v])];
        if (m.Uv0.Length == n) r.Uv0 = [.. from.Select(v => m.Uv0[v])];
        if (m.Tangents?.Length == n) r.Tangents = [.. from.Select(v => m.Tangents[v])];
        if (m.BoneIndices.Length == n * K) { r.BoneIndices = [.. from.SelectMany(v => m.BoneIndices.Skip(v * K).Take(K))]; r.Weights = [.. from.SelectMany(v => m.Weights.Skip(v * K).Take(K))]; }
        (r.Uv1, r.Colors, r.Extra, r.Origins) = (null, null, new(StringComparer.Ordinal), new(StringComparer.Ordinal)); r.CopyOptionalFrom(m, from);
        return r;
    }

    /// What lies behind a place: for hair the line from the hips up into the head, so that a lock in front of the shoulder looks to the
    /// front; for the rest the nearest of trunk, arms and legs.
    internal static Func<int, Vector3, Vector3> Inside(PreviewModel skeleton, IReadOnlyList<bool> hair)
    {
        Vector3? At(string bone) => skeleton.Bone(bone) is >= 0 and var b ? skeleton.Bones[b].BindWorld.Translation : null;
        var ys = skeleton.Bones.Select(b => b.BindWorld.Translation).ToList(); var mid = ys.Count == 0 ? default : ys.Aggregate(Vector3.Zero, (a, b) => a + b) / ys.Count;
        var hips = At("Waist") ?? mid; var head = At("Head") ?? hips; float tall = Math.Max(0, head.Y - (At("Ankle_L")?.Y ?? hips.Y)); head += new Vector3(0, 0.05f * tall, 0);   // the joint lies at the skull's foot
        var lines = new List<(Vector3 A, Vector3 B)> { (hips, head) };
        foreach (var limb in new[] { new[] { "Arm_1_", "Arm_2_", "Wrist_" }, ["Leg_1_", "Leg_2_", "Ankle_"] }) foreach (var side in "LR") for (int k = 0; k + 1 < limb.Length; k++) if (At(limb[k] + side) is { } a && At(limb[k + 1] + side) is { } b) lines.Add((a, b));
        return (part, p) =>
        {
            var best = Closest(p, lines[0].A, lines[0].B); if (part < hair.Count && hair[part]) return best;
            foreach (var (a, b) in lines) { var q = Closest(p, a, b); if (Vector3.DistanceSquared(q, p) < Vector3.DistanceSquared(best, p)) best = q; }
            return best;
        };
        static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b) { var d = b - a; float l = d.LengthSquared(); return l > 0 ? a + d * Math.Clamp(Vector3.Dot(p - a, d) / l, 0, 1) : a; }
    }
}
