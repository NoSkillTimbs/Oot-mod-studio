using System.Collections.Concurrent;
using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Build;

/// Wide trouser legs that are pulled apart when the character's own clips walk. Such a leg has bones for its fabric in the file, which
/// the game's skeleton hasn't: their weights went to the thigh and the shin they hang from, whole, so fabric a hand's breadth from
/// the leg changes from one leg to the other, and from thigh to shin, within a single fold. The weights are shared softer over the
/// fabric there (<see cref="HandBorders.Share"/>); trousers close to the leg are left alone. No vertex moves.
internal static class WideTrousers
{
    const int K = MeshData.MaxInfluences;
    /// Fabric is wide when a tenth of it below the knee is farther than this from the shin, by the shin's length and by the model's height:
    /// close trousers and boots are at 0.1 to 0.2 of the shin, a short-legged figure's thick legs are small beside its height.
    const float ByShin = 0.27f, ByHeight = 0.06f;
    /// Fewer points below the knee say nothing.
    const int Few = 30;
    /// Up to here fabric is left alone, whatever the game's own does (m); and so much more than the game's, by the legs' length, is no fault.
    const float Fine = 0.06f, Allowed = 1.5f;
    const int Rounds = 80, Patience = 6;
    const float Fade = 0.75f;
    /// So much more of the legs may come through on average, five times as much in the worst pose: below that it isn't seen.
    const float Out = 0.01f;

    static readonly string[] Sides = ["L", "R"];

    /// The bones of the legs down to the ankles: a shoe is no fabric.
    static bool[] Legs(PreviewModel m)
    {
        var r = new bool[m.Bones.Count];
        for (int b = 0; b < r.Length; b++) for (int p = b, n = 0; p >= 0 && n++ < r.Length; p = m.Bones[p].Parent) { if (m.Bones[p].Name is "Ankle_L" or "Ankle_R") break; if (m.Bones[p].Name is "Leg_1_L" or "Leg_1_R") { r[b] = true; break; } }
        return r;
    }

    static Vector3 At(PreviewModel m, string bone) => m.Bones[m.Bone(bone)].BindWorld.Translation;
    static bool HasLegs(PreviewModel m) => Sides.All(s => m.Bone("Leg_1_" + s) >= 0 && m.Bone("Leg_2_" + s) >= 0 && m.Bone("Ankle_" + s) >= 0);
    static float Length(PreviewModel m) => Vector3.Distance(At(m, "Leg_1_L"), At(m, "Leg_2_L")) + Vector3.Distance(At(m, "Leg_2_L"), At(m, "Ankle_L"));

    /// The different ways the character's clips hold the legs: each leg bone's turn by name, at most forty, far from each other. Read once per character.
    public static IReadOnlyList<Dictionary<string, Quaternion>> Poses(Studio studio, string modelRomfs, PreviewModel own) => Known.GetOrAdd(modelRomfs, _ =>
    {
        const int Most = 40; const float Apart = 15; var res = new List<Dictionary<string, Quaternion>>(); if (studio.Vanilla is not { } van) return res;
        var leg = Legs(own); var bones = Enumerable.Range(0, leg.Length).Where(b => leg[b]).ToArray(); if (bones.Length == 0) return res;
        var (mine, shared) = Swap.NpcAnimBake.Sets(modelRomfs, ActorIndex.For(studio));
        // one archive at a time: together they are gigabytes
        foreach (var path in mine.Concat(shared).Select(ResourcePaths.AnimArchive).Where(van.Exists))
        {
            var clips = AnimationArchive.Load(studio.Game.Decompress(van.Read(path)!, path)).Skeletal.Where(c => !c.Name.StartsWith("Face", StringComparison.Ordinal) && !c.Name.StartsWith("Eye", StringComparison.Ordinal));
            foreach (var clip in clips)
            {
                var bound = ClipBinding.Same(clip, own);
                for (int i = 0; i < 8; i++)
                {
                    var p = Pose.Bind(own); clip.Sample(clip.FrameCount * i / 8, p, bound);
                    if (res.All(r => bones.Any(b => Swap.SwapAxes.Angle(r[own.Bones[b].Name], p.Rotation[b]) > Apart))) res.Add(bones.ToDictionary(b => own.Bones[b].Name, b => p.Rotation[b]));
                }
            }
            if (res.Count >= Most) break;
        }
        if (res.Count <= Most) return res;
        // the ones furthest from each other, from the widest on: the longest strides are among them
        float Far(Dictionary<string, Quaternion> a, Func<string, Quaternion> b) => bones.Max(x => Swap.SwapAxes.Angle(a[own.Bones[x].Name], b(own.Bones[x].Name)));
        var bind = Pose.Bind(own); var near = res.Select(p => Far(p, n => bind.Rotation[own.Bone(n)])).ToArray(); var few = new List<Dictionary<string, Quaternion>>();
        while (few.Count < Most) { int at = Array.IndexOf(near, near.Max()); few.Add(res[at]); for (int i = 0; i < near.Length; i++) near[i] = MathF.Min(near[i], Far(res[i], n => res[at][n])); }
        return few;
    });
    static readonly ConcurrentDictionary<string, List<Dictionary<string, Quaternion>>> Known = new(StringComparer.OrdinalIgnoreCase);

    /// The edges of the wide fabric on the legs, by part; none when all of it is close to the leg. A piece is one surface, across the
    /// seams of the texture and of the materials: the legs inside wide trousers are a piece of their own and keep their weights.
    public static (int A, int B)[][] Fabric(IReadOnlyList<MeshData> parts, PreviewModel skeleton) => Fabric(parts, skeleton, null);

    /// One surface below the knee: how far the middle one and the outer tenth of its points are from the shin, by the shin's length, and how many of them are between the shins.
    internal readonly record struct Piece(string Part, int Points, float Middle, float Outer, int Inner, bool Wide);

    internal static (int A, int B)[][] Fabric(IReadOnlyList<MeshData> parts, PreviewModel skeleton, List<Piece>? seen)
    {
        var res = parts.Select(_ => Array.Empty<(int, int)>()).ToArray(); if (!HasLegs(skeleton)) return res;
        var leg = Legs(skeleton); var ids = new Dictionary<(int, int, int), int>(); var up = new List<int>(); var point = parts.Select(m => m.Weights.Length == m.VertexCount * K ? new int[m.VertexCount] : []).ToArray();
        int Root(int p) { while (up[p] != p) p = up[p] = up[up[p]]; return p; }
        float On(MeshData m, int v) { float w = 0; for (int k = v * K; k < (v + 1) * K; k++) if (m.Weights[k] > 0 && m.BoneIndices[k] >= 0 && m.BoneIndices[k] < leg.Length && leg[m.BoneIndices[k]]) w += m.Weights[k]; return w; }
        for (int i = 0; i < parts.Count; i++)
        {
            for (int v = 0; v < point[i].Length; v++)
            {
                var p = parts[i].Positions[v] * 5000; var key = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z));
                if (!ids.TryGetValue(key, out int id)) { ids[key] = id = up.Count; up.Add(id); } point[i][v] = id;
            }
            if (point[i].Length > 0) for (int t = 0; t + 2 < parts[i].Indices.Length; t += 3) for (int e = 1; e < 3; e++) up[Root(point[i][parts[i].Indices[t + e]])] = Root(point[i][parts[i].Indices[t]]);
        }
        var shin = Sides.Select(s => (Knee: At(skeleton, "Leg_2_" + s), Ankle: At(skeleton, "Ankle_" + s))).ToArray(); float length = Vector3.Distance(shin[0].Knee, shin[0].Ankle), tall = parts.Where(m => m.VertexCount > 0).Select(m => m.Positions.Max(p => p.Y)).DefaultIfEmpty(0).Max();
        var away = new Dictionary<int, List<float>>();
        for (int i = 0; i < parts.Count; i++)
            for (int v = 0; v < point[i].Length; v++)
            {
                var p = parts[i].Positions[v]; if (p.Y > shin[0].Knee.Y || p.Y < shin[0].Ankle.Y || On(parts[i], v) <= 0.5f) continue;
                int r = Root(point[i][v]); if (!away.TryGetValue(r, out var l)) away[r] = l = []; l.Add(shin.Min(s => Off(p, s.Knee, s.Ankle)));
            }
        var wide = new HashSet<int>();
        foreach (var (r, l) in away)
        {
            if (l.Count < Few) continue; l.Sort(); float far = l[l.Count * 9 / 10]; bool broad = far > ByShin * length && far > ByHeight * tall; if (!broad && seen == null) continue;
            // the inside of a leg: between the shins, looking from one to the other. A skirt, a dress or a coat has nothing there, and goes by its own rule (SkirtFollow)
            int inner = 0;
            for (int i = 0; i < parts.Count; i++) for (int v = 0; v < point[i].Length; v++) if (Root(point[i][v]) == r && parts[i].Positions[v] is var p && p.Y < shin[0].Knee.Y && p.Y > shin[0].Ankle.Y)
            {
                float t = (shin[0].Knee.Y - p.Y) / (shin[0].Knee.Y - shin[0].Ankle.Y); var a = Vector3.Lerp(shin[0].Knee, shin[0].Ankle, t); var b = Vector3.Lerp(shin[1].Knee, shin[1].Ankle, t);
                float f = (p.X - a.X) / (b.X - a.X); if (f <= 0 || f >= 1) continue; float z = MathF.Abs(p.Z - (a.Z + (b.Z - a.Z) * f)), x = MathF.Min(MathF.Abs(p.X - a.X), MathF.Abs(p.X - b.X)); if (z < 0.6f * x) inner++;
            }
            bool legs = broad && inner >= Few; if (legs) wide.Add(r);
            seen?.Add(new(parts[Enumerable.Range(0, parts.Count).First(i => point[i].Any(q => Root(q) == r))].Name, l.Count, l[l.Count / 2] / length, far / length, inner, legs));
        }
        if (wide.Count == 0) return res;
        for (int i = 0; i < parts.Count; i++)
        {
            if (point[i].Length == 0) continue; var on = Enumerable.Range(0, point[i].Length).Select(v => wide.Contains(Root(point[i][v])) && On(parts[i], v) > 0.3f).ToArray(); var set = new HashSet<(int, int)>();
            for (int t = 0; t + 2 < parts[i].Indices.Length; t += 3) for (int e = 0; e < 3; e++) { int a = (int)parts[i].Indices[t + e], b = (int)parts[i].Indices[t + (e + 1) % 3]; if (on[a] && on[b]) set.Add((Math.Min(a, b), Math.Max(a, b))); }
            res[i] = [.. set];
        }
        return res;
    }

    /// How the fabric hangs before its tears are softened, after the game's own widest trousers (Nabooru's): cloth clear of the leg goes
    /// over from the thigh to the shin in a bow, and the waist holds a part of the cloth between the thighs.
    /// <param name="Bow">how much of that bow, 0 for the file's own knee</param>
    /// <param name="Waist">the waist's part right under the hips; it runs out at the knee</param>
    internal readonly record struct Hang(float Bow, float Waist);
    internal static readonly Hang[] Ladder = [new(0.5f, 0.5f), new(0, 0)];

    static List<MeshData> Hung(IReadOnlyList<MeshData> parts, float[]?[] on, PreviewModel skeleton, Hang how)
    {
        if (how == default) return [.. parts]; int waist = skeleton.Bone("Waist"); int[] thigh = [.. Sides.Select(s => skeleton.Bone("Leg_1_" + s))], shin = [.. Sides.Select(s => skeleton.Bone("Leg_2_" + s))];
        Vector3[][] joint = [.. Sides.Select(s => new[] { At(skeleton, "Leg_1_" + s), At(skeleton, "Leg_2_" + s), At(skeleton, "Ankle_" + s) })]; float hip = joint[0][0].Y, length = hip - joint[0][1].Y, middle = (joint[0][0].X + joint[1][0].X) / 2, apart = MathF.Abs(joint[0][0].X - middle);
        static float Smooth(float x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
        var mix = new Dictionary<int, float>(); void Add(int b, float w) { if (w > 1e-4f) mix[b] = mix.GetValueOrDefault(b) + w; }
        return [.. parts.Select((m, i) =>
        {
            if (on[i] is not { } o) return m; var bi = (int[])m.BoneIndices.Clone(); var bw = (float[])m.Weights.Clone();
            for (int v = 0; v < m.VertexCount; v++)
            {
                if (o[v] <= 0) continue; var p = m.Positions[v]; float d = (hip - p.Y) / length; mix.Clear();
                float hold = waist < 0 ? 0 : how.Waist * Smooth(1.6f - MathF.Abs(p.X - middle) / apart * 2) * Smooth(1 - d);
                for (int side = 0; side < 2; side++)
                {
                    float up = 0, low = 0; for (int k = v * K; k < (v + 1) * K; k++) if (m.Weights[k] > 0) { if (m.BoneIndices[k] == thigh[side]) up += m.Weights[k]; else if (m.BoneIndices[k] == shin[side]) low += m.Weights[k]; }
                    float all = up + low; if (all <= 0) continue; float off = MathF.Min(Off(p, joint[side][0], joint[side][1]), Off(p, joint[side][1], joint[side][2])), bow = how.Bow * Math.Clamp((off / length - 0.1f) / 0.12f, 0, 1);
                    float share = low / all; share += (Smooth((d - 0.5f) / 1.1f) - share) * bow; Add(thigh[side], all * (1 - share) * (1 - hold)); Add(shin[side], all * share * (1 - hold)); Add(waist, all * hold);
                }
                for (int k = v * K; k < (v + 1) * K; k++) if (m.Weights[k] > 0 && !thigh.Contains(m.BoneIndices[k]) && !shin.Contains(m.BoneIndices[k])) Add(m.BoneIndices[k], m.Weights[k]);
                var top = mix.OrderByDescending(x => x.Value).ThenBy(x => x.Key).Take(4).ToList(); float sum = top.Sum(x => x.Value); if (sum <= 0) continue;
                for (int k = 0; k < K; k++) { bi[v * K + k] = k < top.Count ? top[k].Key : 0; bw[v * K + k] = k < top.Count ? top[k].Value / sum : 0; }
            }
            return BuiltModel.WithWeights(m, bi, bw);
        })];
    }

    /// The parts with softer weights where wide trousers tear, and the worst edge before and after (m); null when there are none, when they are within what the game's own model does in the same poses, when nothing takes a
    /// third off the worst, or when all that does lets more of the legs out.
    public static (List<MeshData> Parts, float Before, float After)? Soften(IReadOnlyList<MeshData> parts, PreviewModel skeleton, PreviewModel game, Func<IReadOnlyList<Dictionary<string, Quaternion>>> poses)
    {
        if (!HasLegs(game)) return null; var edges = Fabric(parts, skeleton); if (edges.All(e => e.Length == 0) || poses() is not { Count: > 0 } ways) return null;
        var posed = HandBorders.Posed(skeleton, ways); var before = HandBorders.Pulls([.. parts.Select(HandBorders.Of)], edges, posed);
        var leg = Legs(game); var skins = game.Meshes.Select(HandBorders.Of).ToList(); var own = HandBorders.Pulls(skins, [.. skins.Select(s => HandBorders.Edges(s, leg))], HandBorders.Posed(game, ways)); float size = Length(skeleton) / MathF.Max(Length(game), 1e-3f);
        if (!before.Where((p, i) => p.Worst > MathF.Max(Fine, Allowed * own[i].Any * size)).Any()) return null;
        float worst = before.Max(p => p.Worst); var on = edges.Select((e, i) => { if (e.Length == 0) return null; var o = new float[parts[i].VertexCount]; foreach (var (a, b) in e) o[a] = o[b] = 1; return o; }).ToArray();
        var look = new SkirtFollow.Look(parts, on, skeleton, [.. ways.Select(w => new SkirtFollow.Step(w))]); var was = look.At(parts);
        (List<MeshData> Parts, float After, SkirtFollow.Reading Is)? best = null;
        foreach (var how in Ladder)
        {
            if (HandBorders.Share(Hung(parts, on, skeleton, how), (i, _) => edges[i], posed, worst, Rounds, Fade, Patience) is not { } s) continue;
            var r = look.At(s.Parts); float after = s.Pulls.Max(p => p.Worst);
            if (r.Mean > was.Mean + Out || r.Most > was.Most + 5 * Out) continue; if (best is not { } b || r.Score < b.Is.Score) best = (s.Parts, after, r);
        }
        return best is { } x ? (x.Parts, worst, x.After) : null;
    }

    /// The soft weights beside the file's own: the triangles are reduced by the file's, and what is left of them takes the soft ones.
    /// A point is found by its part's name, its place and its weights: until then parts are doubled, closed and split.
    internal sealed class Weights
    {
        readonly record struct Pair(MeshData Firm, MeshData Soft, int V);
        readonly Dictionary<(string Part, Vector3 At), List<Pair>> _at = [];

        /// Both lists hold the same parts with the same points; parts whose weights are the same are left out.
        public Weights(IReadOnlyList<MeshData> firm, IReadOnlyList<MeshData> soft)
        {
            for (int i = 0; i < soft.Count; i++)
                for (int v = 0; v < soft[i].VertexCount && soft[i].Weights.Length == soft[i].VertexCount * K; v++)
                    if (firm[i].Weights != soft[i].Weights) { if (!_at.TryGetValue((soft[i].Name, soft[i].Positions[v]), out var l)) _at[(soft[i].Name, soft[i].Positions[v])] = l = []; l.Add(new(firm[i], soft[i], v)); }
        }

        /// The part with the file's weights again; null when it has no others.
        public MeshData? Firm(MeshData part) { var c = part.Shallow(); return Change(c, p => p.Soft, p => p.Firm) ? c : null; }

        /// Gives what is left of the parts the soft weights.
        public void Soften(IEnumerable<MeshData> meshes) { foreach (var m in meshes.Distinct()) Change(m, p => p.Firm, p => p.Soft); }

        bool Change(MeshData m, Func<Pair, MeshData> from, Func<Pair, MeshData> to)
        {
            if (m.Weights.Length != m.VertexCount * K) return false;
            int[]? bi = null; float[]? bw = null;
            for (int v = 0; v < m.VertexCount; v++)
            {
                if (!_at.TryGetValue((m.Name, m.Positions[v]), out var l)) continue;
                // points at one place share one soft weight, but not always one of the file's: the texture's place tells them apart
                int n = l.FindIndex(p => Same(m, v, from(p), p.V) && Uv(m, v) == Uv(p.Soft, p.V));
                if (n < 0) n = l.FindIndex(p => Same(m, v, from(p), p.V));
                if (n < 0) continue;
                bi ??= [.. m.BoneIndices]; bw ??= [.. m.Weights]; var t = to(l[n]);
                Array.Copy(t.BoneIndices, l[n].V * K, bi, v * K, K); Array.Copy(t.Weights, l[n].V * K, bw, v * K, K);
            }
            if (bi != null) (m.BoneIndices, m.Weights) = (bi, bw!);
            return bi != null;
        }

        static Vector2 Uv(MeshData m, int v) => v < m.Uv0.Length ? m.Uv0[v] : default;
        static bool Same(MeshData a, int v, MeshData b, int w) => Within(a, v, b, w) && Within(b, w, a, v);
        static bool Within(MeshData a, int v, MeshData b, int w)
        {
            for (int i = v * K; i < (v + 1) * K; i++)
            {
                if (a.Weights[i] <= 0) continue;
                float o = 0; for (int j = w * K; j < (w + 1) * K; j++) if (b.Weights[j] > 0 && b.BoneIndices[j] == a.BoneIndices[i]) o += b.Weights[j];
                if (MathF.Abs(o - a.Weights[i]) > 1e-4f) return false;
            }
            return true;
        }
    }

    static float Off(Vector3 p, Vector3 a, Vector3 b) { var d = b - a; return Vector3.Distance(p, a + Math.Clamp(Vector3.Dot(p - a, d) / MathF.Max(d.LengthSquared(), 1e-9f), 0, 1) * d); }
}
