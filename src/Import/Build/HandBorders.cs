using System.Collections.Concurrent;
using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Build;

/// How far a hand's skin is pulled apart when the character's own clips close it, against the game's own hand in the same
/// poses; and softer weights for a hand that is pulled much further. A file whose palm follows the hand alone and whose
/// fingers follow theirs alone, with nothing between, tears at the knuckles once the hand makes a fist.
internal static class HandBorders
{
    const int K = MeshData.MaxInfluences;
    /// An edge counts from twice its length and this much longer (m).
    const float Least = 0.02f;
    /// Up to here a hand is left alone, whatever the game's does (m): a finger's breadth.
    const float Fine = 0.035f;
    /// So much more than the game's own hand, by the palm's size, is still no fault.
    const float Allowed = 1.5f;

    /// One pose's hand: the edges pulled too far, the worst of them and the furthest any edge is pulled (m).
    public readonly record struct Pull(int Edges, float Worst, float Any);
    /// <param name="Poses">each pose's hand</param>
    /// <param name="Over">one of them is over what the game's own hand allows</param>
    public sealed record Reading(IReadOnlyList<Pull> Poses, bool Over) { public float Worst => Poses.Count == 0 ? 0 : Poses.Max(p => p.Worst); public float Edges => Poses.Count == 0 ? 0 : (float)Poses.Average(p => p.Edges); }

    /// A mesh as both models have it, with its own number of weights a vertex.
    internal readonly record struct Skin(Vector3[] At, uint[] Indices, int[] Bones, float[] Weights, int Per);

    internal static Skin Of(MeshData m) => new(m.Positions, m.Indices, m.BoneIndices, m.Weights, K);
    internal static Skin Of(PreviewMesh m) => new(m.Positions, m.Indices, m.Bones, m.Weights, m.Influences);

    /// The hand's bones (a wrist and all below it).
    static bool[] Hands(PreviewModel m)
    {
        var r = new bool[m.Bones.Count];
        for (int b = 0; b < r.Length; b++) for (int p = b, n = 0; p >= 0 && n++ < r.Length; p = m.Bones[p].Parent) if (m.Bones[p].Name is "Wrist_L" or "Wrist_R") { r[b] = true; break; }
        return r;
    }

    static float Palm(PreviewModel m) => m.Bone("Wrist_L") is >= 0 and var w && m.Bone("Finger_C_1_L") is >= 0 and var k ? Vector3.Distance(m.Bones[w].BindWorld.Translation, m.Bones[k].BindWorld.Translation) : 0;

    /// The different ways the character's clips hold the fingers: each bone's turn by name. Read once per character.
    public static IReadOnlyList<Dictionary<string, Quaternion>> Poses(Studio studio, string modelRomfs, PreviewModel own) => Known.GetOrAdd(modelRomfs, _ =>
    {
        const int Most = 40; const float Apart = 15; var res = new List<Dictionary<string, Quaternion>>();
        if (studio.Vanilla is not { } van) return res;
        var hand = Hands(own); var fingers = Enumerable.Range(0, hand.Length).Where(b => hand[b] && own.Bones[b].Name.Contains("Finger", StringComparison.Ordinal)).ToArray(); if (fingers.Length == 0) return res;
        var index = ActorIndex.For(studio); var (mine, shared) = Swap.NpcAnimBake.Sets(modelRomfs, index);
        foreach (var path in mine.Concat(shared).Select(ResourcePaths.AnimArchive).Where(van.Exists))
        {
            foreach (var clip in AnimationArchive.Load(studio.Game.Decompress(van.Read(path)!, path)).Skeletal.Where(c => !c.Name.StartsWith("Face", StringComparison.Ordinal) && !c.Name.StartsWith("Eye", StringComparison.Ordinal)))
            {
                var bound = ClipBinding.Same(clip, own);
                for (int i = 0; i < 5 && res.Count < Most; i++)
                {
                    var p = Pose.Bind(own); clip.Sample(clip.FrameCount * i / 5, p, bound);
                    if (res.All(r => fingers.Any(b => Swap.SwapAxes.Angle(r[own.Bones[b].Name], p.Rotation[b]) > Apart))) res.Add(fingers.ToDictionary(b => own.Bones[b].Name, b => p.Rotation[b]));
                }
            }
            if (res.Count >= Most) break;
        }
        return res;
    });
    static readonly ConcurrentDictionary<string, List<Dictionary<string, Quaternion>>> Known = new(StringComparer.OrdinalIgnoreCase);

    /// The skeleton's skinning matrices in each pose.
    internal static Matrix4x4[][] Posed(PreviewModel m, IReadOnlyList<Dictionary<string, Quaternion>> poses)
    {
        var back = m.World(Pose.Bind(m)).Select(w => Matrix4x4.Invert(w, out var i) ? i : Matrix4x4.Identity).ToArray();
        return [.. poses.Select(p => { var q = Pose.Bind(m); foreach (var (n, r) in p) if (m.Bone(n) is >= 0 and var b) q.Rotation[b] = r; return m.World(q).Select((w, i) => back[i] * w).ToArray(); })];
    }

    /// The edges of the hands: both ends mostly on a hand's bones.
    internal static (int A, int B)[] Edges(Skin s, bool[] hand)
    {
        bool In(int v) { float w = 0; for (int k = v * s.Per; k < (v + 1) * s.Per; k++) if (s.Weights[k] > 0 && s.Bones[k] >= 0 && s.Bones[k] < hand.Length && hand[s.Bones[k]]) w += s.Weights[k]; return w > 0.5f; }
        if (s.Per == 0 || s.Weights.Length < s.At.Length * s.Per) return [];
        var inside = Enumerable.Range(0, s.At.Length).Select(In).ToArray(); var r = new HashSet<(int, int)>();
        for (int t = 0; t + 2 < s.Indices.Length; t += 3)
            for (int e = 0; e < 3; e++) { int a = (int)s.Indices[t + e], b = (int)s.Indices[t + (e + 1) % 3]; if (inside[a] && inside[b]) r.Add((Math.Min(a, b), Math.Max(a, b))); }
        return [.. r];
    }

    internal static Pull[] Pulls(IReadOnlyList<Skin> skins, IReadOnlyList<(int A, int B)[]> edges, Matrix4x4[][] posed, Action<int, int, int>? torn = null)
    {
        // the poses side by side; what is torn is told afterwards, in their order
        var res = new Pull[posed.Length]; var told = new List<(int, int, int)>[posed.Length];
        Parallel.For(0, posed.Length, p =>
        {
            int n = 0; float worst = 0, any = 0; var mine = told[p] = []; var pose = posed[p];
            for (int m = 0; m < skins.Count; m++)
            {
                if (edges[m].Length == 0) continue;
                var s = skins[m]; var at = new Vector3[s.At.Length]; var known = new bool[s.At.Length];
                Vector3 At(int v)
                {
                    if (known[v]) return at[v]; Vector3 x = default;
                    for (int k = v * s.Per; k < (v + 1) * s.Per; k++) if (s.Weights[k] > 0 && s.Bones[k] >= 0) x += s.Weights[k] * Vector3.Transform(s.At[v], pose[s.Bones[k]]);
                    known[v] = true; return at[v] = x;
                }
                foreach (var (a, b) in edges[m])
                {
                    float was = Vector3.Distance(s.At[a], s.At[b]), more = Vector3.Distance(At(a), At(b)) - was; any = MathF.Max(any, more);
                    if (more > was && more > Least) { n++; worst = MathF.Max(worst, more); if (torn != null) mine.Add((m, a, b)); }
                }
            }
            res[p] = new(n, worst, any);
        });
        if (torn != null) foreach (var l in told) foreach (var (m, a, b) in l) torn(m, a, b);
        return res;
    }

    static bool Over(Pull[] now, Pull[] game, float size) => now.Where((p, i) => p.Worst > MathF.Max(Fine, Allowed * game[i].Any * size)).Any();

    /// The hands of <paramref name="parts"/> on <paramref name="skeleton"/> in the poses, against the game's own model.
    public static Reading Measure(IReadOnlyList<MeshData> parts, PreviewModel skeleton, PreviewModel game, IReadOnlyList<Dictionary<string, Quaternion>> poses)
    {
        var skins = parts.Select(Of).ToList(); var hand = Hands(skeleton); var now = Pulls(skins, [.. skins.Select(s => Edges(s, hand))], Posed(skeleton, poses));
        return new(now, Over(now, Game(game, poses), Size(skeleton, game)));
    }

    static float Size(PreviewModel skeleton, PreviewModel game) => Palm(game) is > 1e-3f and var g && Palm(skeleton) is > 1e-3f and var s ? s / g : 1;

    static Pull[] Game(PreviewModel game, IReadOnlyList<Dictionary<string, Quaternion>> poses)
    {
        var skins = game.Meshes.Select(Of).ToList(); var hand = Hands(game); return Pulls(skins, [.. skins.Select(s => Edges(s, hand))], Posed(game, poses));
    }

    /// The parts with the weights shared across the places a closing hand pulls apart, over the surface, a few rounds; null when
    /// the hands are within the limit already or a few rounds don't take a third off the worst. No vertex moves.
    public static (List<MeshData> Parts, Reading Before, Reading After)? Soften(IReadOnlyList<MeshData> parts, PreviewModel skeleton, PreviewModel game, IReadOnlyList<Dictionary<string, Quaternion>> poses, int rounds = 12)
    {
        if (poses.Count == 0) return null;
        var before = Measure(parts, skeleton, game, poses); if (!before.Over) return null;
        var hand = Hands(skeleton);
        if (Share(parts, (_, s) => Edges(s, hand), Posed(skeleton, poses), before.Worst, rounds) is not { } b) return null;
        return (b.Parts, before, new(b.Pulls, Over(b.Pulls, Game(game, poses), Size(skeleton, game))));
    }

    /// The rounds themselves, for any place skin is pulled apart: the parts with the least worst edge (null when that isn't a third
    /// below <paramref name="was"/>) and what is left.
    /// <param name="edges">the edges looked at, by the part's place in the list and its skin now</param>
    /// <param name="fade">how much of the softening goes on to the neighbours of a torn place, and to theirs</param>
    /// <param name="patience">after so many rounds in a row that don't better the worst edge it is over</param>
    internal static (List<MeshData> Parts, Pull[] Pulls)? Share(IReadOnlyList<MeshData> parts, Func<int, Skin, (int A, int B)[]> edges, Matrix4x4[][] posed, float was, int rounds, float fade = 0.5f, int patience = int.MaxValue)
    {
        var use = Enumerable.Range(0, parts.Count).Where(i => parts[i].Weights.Length == parts[i].VertexCount * K && edges(i, Of(parts[i])).Length > 0).ToList();
        var list = parts.ToList(); foreach (int i in use) { var c = list[i].Shallow(); c.BoneIndices = [.. c.BoneIndices]; c.Weights = [.. c.Weights]; list[i] = c; }
        // vertices at one place are one point, across the seams of the texture and of the materials: they keep alike weights
        var ids = new Dictionary<(int, int, int), int>(); var points = new List<List<(int Part, int V)>>(); var pointOf = new Dictionary<(int, int), int>(); var beside = new List<HashSet<int>>();
        int Point(int part, int v)
        {
            if (pointOf.TryGetValue((part, v), out int id)) return id;
            var p = list[part].Positions[v] * 5000; var key = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z));
            if (!ids.TryGetValue(key, out id)) { ids[key] = id = points.Count; points.Add([]); beside.Add([]); }
            points[id].Add((part, v)); return pointOf[(part, v)] = id;
        }
        foreach (int i in use)
            for (int t = 0; t + 2 < list[i].Indices.Length; t += 3)
                for (int e = 0; e < 3; e++) { int a = Point(i, (int)list[i].Indices[t + e]), b = Point(i, (int)list[i].Indices[t + (e + 1) % 3]); if (a != b) { beside[a].Add(b); beside[b].Add(a); } }
        var mix = points.Select(vs => { var d = new Dictionary<int, float>(); var (part, v) = vs[0]; for (int k = v * K; k < (v + 1) * K; k++) if (list[part].Weights[k] > 0) d[list[part].BoneIndices[k]] = d.GetValueOrDefault(list[part].BoneIndices[k]) + list[part].Weights[k]; return d; }).ToArray();
        var place = points.Select(vs => list[vs[0].Part].Positions[vs[0].V]).ToArray();
        (List<MeshData> Parts, Pull[] Pulls)? best = null; float least = was; int since = 0; var soft = new float[points.Count];
        for (int r = 0; r <= rounds; r++)
        {
            var torn = new HashSet<int>(); var skins = use.Select(i => Of(list[i])).ToList();
            var now = Pulls(skins, [.. skins.Select((s, i) => edges(use[i], s))], posed, (m, a, b) => { torn.Add(pointOf[(use[m], a)]); torn.Add(pointOf[(use[m], b)]); });
            if (now.Max(p => p.Worst) is var worst && worst < least) { least = worst; since = 0; best = (list.Select((m, i) => use.Contains(i) ? Copy(m) : m).ToList(), now); }
            else if (++since >= patience) break;
            if (torn.Count == 0 || r == rounds) break;   // on past the limit: a hand just inside it still shows its tears
            // the torn places whole, their neighbours less and less
            foreach (int p in torn) soft[p] = 1;
            for (int ring = 0; ring < 2; ring++) { var last = soft.ToArray(); for (int p = 0; p < soft.Length; p++) if (last[p] > 0) foreach (int q in beside[p]) soft[q] = MathF.Max(soft[q], last[p] * fade); }
            var next = mix.ToArray();
            Parallel.For(0, mix.Length, p =>
            {
                if (soft[p] < 0.2f || beside[p].Count == 0) return;
                var d = new Dictionary<int, float>(); float all = 0, share = 0.5f * soft[p]; foreach (int q in beside[p]) all += Near(p, q);
                foreach (var (b, w) in mix[p]) d[b] = w * (1 - share);
                foreach (int q in beside[p]) foreach (var (b, w) in mix[q]) d[b] = d.GetValueOrDefault(b) + share * w * Near(p, q) / all;
                // as many as the game draws; the strongest
                var top = d.OrderByDescending(x => x.Value).ThenBy(x => x.Key).Take(4).ToList(); float sum = top.Sum(x => x.Value); next[p] = top.ToDictionary(x => x.Key, x => x.Value / sum);
                foreach (var (part, v) in points[p]) for (int k = 0; k < K; k++) { list[part].BoneIndices[v * K + k] = k < top.Count ? top[k].Key : 0; list[part].Weights[v * K + k] = k < top.Count ? top[k].Value / sum : 0; }
            });
            mix = next;
        }
        return least > was * 2 / 3 ? null : best;

        float Near(int p, int q) => 1 / MathF.Max(Vector3.Distance(place[p], place[q]), 1e-3f);
        static MeshData Copy(MeshData m) { var c = m.Shallow(); c.BoneIndices = [.. m.BoneIndices]; c.Weights = [.. m.Weights]; return c; }
    }
}
