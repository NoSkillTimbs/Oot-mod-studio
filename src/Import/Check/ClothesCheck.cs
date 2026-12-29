using System.Numerics;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Check;

/// How a garment moves on the player's own moves, by the simulator: whether it rests as it was drawn, how much of its
/// fabric is pulled long or crushed, how much is in a leg, how soon it is calm. The same measures go for a character of the
/// game in the same moves, whose skirt sets the bar. The simulator is a likeness (no wind, and for skirts no better than at
/// rest against the running game), so this finds what goes wrong in kind: a torn, crushed or restless garment.
public static class ClothesCheck
{
    public static readonly string[] Moves = ["idle", "walk", "run", "stop", "turn", "jump"];

    /// What the game's own skirts do in the same moves by the same measure: the fabric pulled or crushed at most as much as Link's own skirt
    /// is, and no more of the covered legs showing through than with Malon or the townswoman WN_003, whichever shows less.
    internal static readonly Dictionary<string, (float Off, float Shows, float Flare)> Bar = new() { ["idle"] = (2.8f, 0, 1.35f), ["walk"] = (4.1f, 0, 1.35f), ["run"] = (12.7f, 19.9f, 1.35f), ["stop"] = (12.7f, 18.6f, 1.35f), ["turn"] = (14.8f, 21, 1.35f), ["jump"] = (15.7f, 18.9f, 1.45f) };
    /// From rest at most this far off (cm), calm this soon (s), no more restless than this (mm).
    const float Rest = 1, Soon = 1, Restless = 7;

    /// Why a garment must not move this way; null when it keeps to the bar.
    public static string? Why(float rest, IEnumerable<Numbers> moves)
    {
        if (rest > Rest) return FormattableString.Invariant($"at rest it would stand {rest:0.0} cm off");
        foreach (var n in moves)
        {
            var (off, shows, flare) = Bar[n.Move]; const float Round = 0.05f;
            if (n.Off > off + Round) return FormattableString.Invariant($"{n.Move}: {n.Off:0.0} % of the fabric is pulled out of shape, {off:0.0} % at most");
            if (n.Shows > shows + Round) return FormattableString.Invariant($"{n.Move}: {n.Shows:0.0} % of the covered legs come through it, {shows:0.0} % at most");
            if (n.Flare > flare) return FormattableString.Invariant($"{n.Move}: it flies out to {n.Flare:0.00} times its width, {flare:0.00} at most");
            if (n.Flutter > Restless) return FormattableString.Invariant($"{n.Move}: it flutters by {n.Flutter:0.0} mm, {Restless:0} at most");
            if (n.Move is "stop" or "turn" or "jump" && n.Calm > Soon) return FormattableString.Invariant($"{n.Move}: it is still after {n.Calm:0.0} s, {Soon:0.0} at most");
        }
        return null;
    }

    /// How far the moves are over the bar, all together.
    public static float Over(IEnumerable<Numbers> moves) => moves.Sum(n => MathF.Max(0, n.Off - Bar[n.Move].Off) + MathF.Max(0, n.Shows - Bar[n.Move].Shows));

    /// The corners a cloth moves, with their weights, and the edges between them.
    public sealed record Drawn(Vector3[] At, int[] Bones, float[] Weights, int Influences, (int A, int B, float Long)[] Edges);

    /// <param name="Long">edges over 1.3 times their length in the worst frame, %</param><param name="Short">edges under 0.7 times</param>
    /// <param name="InLeg">fabric inside a leg's shape in the worst frame, %</param><param name="InLegMean">the same on average</param>
    /// <param name="Lag">how far the hem is from where a stiff skirt's would be, degrees, the most and on average</param>
    /// <param name="Calm">seconds after a stop, a turn or a landing until the hem is still; below 0: it goes on (or the move does)</param>
    /// <param name="Flutter">how far the hem jumps to and fro from frame to frame at the move's end, mm</param>
    /// <param name="Flare">how wide the hem gets, against its width at rest</param>
    public sealed record Numbers(string Move, float Long, float Short, float InLeg, float InLegMean, float Lag, float LagMean, float Calm, float Flutter, float Flare, float Off = 0, float Worst = 1, float Shows = 0, float ShowsMean = 0, float Front = 0)
    {
        public override string ToString() => $"{Move,-5} long {Long:0.0} % short {Short:0.0} %, in leg {InLeg:0.0}/{InLegMean:0.0} %, lag {Lag:0}/{LagMean:0} deg, {(Calm < 0 ? "goes on" : $"calm {Calm:0.0} s")}, flutter {Flutter:0.0} mm, flare {Flare:0.00}, off {Off:0.0} % worst x{Worst:0.0}, legs show {Shows:0.0}/{ShowsMean:0.0} % front {Front:0.0} %";
    }

    public sealed record Frame(int K, Pose Pose, Matrix4x4 Place);

    /// A move and what comes after it, at 30 frames a second. K counts from the event (the stop, the start of the turn, the landing).
    public static List<Frame> Drive(PreviewModel m, IReadOnlyDictionary<string, SkeletalClip> clips, string move, IReadOnlyCollection<string>? still)
    {
        // the clips carry the root ahead and back to the start where they begin again; how fast the player goes is said here
        var binds = new Dictionary<string, ClipBinding>(); int root = m.Bone("Root");
        Pose At(string clip, float f)
        {
            var c = clips[clip]; if (!binds.TryGetValue(clip, out var b)) binds[clip] = b = GamePlayback.Bind(c, m, BuildPlayback.Swapped, null, still);
            var p = Pose.Bind(m); b.ResetUnbound(p); c.Sample(clip == "jump" ? Math.Min(f, c.FrameCount - 1) : f % Math.Max(1, c.FrameCount - 1), p, b); if (root >= 0) p.Translation[root] = m.Bones[root].Translation; return p;
        }
        static Pose Mix(Pose a, Pose b, float u) { for (int i = 0; i < a.Rotation.Length; i++) { a.Rotation[i] = Quaternion.Slerp(a.Rotation[i], b.Rotation[i], u); a.Translation[i] = Vector3.Lerp(a.Translation[i], b.Translation[i], u); a.Scale[i] = Vector3.Lerp(a.Scale[i], b.Scale[i], u); } return a; }
        var res = new List<Frame>(); var at = Vector3.Zero; float yaw = 0; const float dt = 1 / 30f, run = 6;
        void Add(int k, Pose p) => res.Add(new(k, p, Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(at)));
        void Go(float speed) => at += Vector3.Transform(new Vector3(0, 0, speed * dt), Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
        switch (move)
        {
            case "idle" or "walk" or "run": for (int k = -60; k < 120; k++) { Go(move == "idle" ? 0 : move == "walk" ? 2.1f : run); Add(k, At(move, k + 60)); } break;
            case "stop": for (int k = -60; k < 180; k++) { Go(run * Math.Clamp(1 - k / 4f, 0, 1)); Add(k, k < 0 ? At("run", k + 60) : Mix(At("run", k + 60), At("idle", k), Math.Min(1, k / 6f))); } break;
            case "turn": for (int k = -60; k < 120; k++) { if (k is >= 0 and < 8) yaw += MathF.PI / 8; Go(run); Add(k, At("run", k + 60)); } break;
            default:
                float up = 2.6f, t = 0; for (int k = -30; k < 0; k++) { Go(3.5f); Add(k - 16, At("run", k + 30)); }
                for (int k = 0; k < 16; k++) { t += dt; Go(3.5f); at.Y = MathF.Max(0, up * t - 4.905f * t * t); Add(k - 16, At("jump", k)); }
                at.Y = 0; for (int k = 0; k < 120; k++) { Go(3.5f * Math.Clamp(1 - k / 4f, 0, 1)); Add(k, Mix(At("jump", 16), At("idle", k), Math.Min(1, k / 6f))); }
                break;
        }
        return res;
    }

    public static Dictionary<string, SkeletalClip> Clips(string player, Func<string, byte[]?> game) =>
        DressCheck.Clips(player, game).Where(c => c.Move.Name is "idle" or "walk" or "run" or "jump").ToDictionary(c => c.Move.Name, c => c.Clip);

    /// The corners of a model that hang on the bones a cloth writes, by at least a third.
    public static Drawn Of(PreviewModel m, GameCloth.Mesh cloth) => Of(m.Meshes.Select(x => (x.Positions, x.Bones, x.Weights, x.Influences, x.Indices)), cloth.BoneTriangles.Select(b => m.Bone(b.Bone)).ToHashSet());

    public static Cover CoverOf(PreviewModel m, IEnumerable<MeshData> parts, GameCloth.Mesh cloth, Drawn garment) =>
        CoverOf(m, parts.Where(p => p.BoneIndices.Length == p.VertexCount * MeshData.MaxInfluences).Select(p => (p.Positions, p.BoneIndices, p.Weights, MeshData.MaxInfluences)), cloth, garment);

    public static Cover CoverOf(PreviewModel m, GameCloth.Mesh cloth, Drawn garment) => CoverOf(m, m.Meshes.Select(x => (x.Positions, x.Bones, x.Weights, x.Influences)), cloth, garment);

    public static Drawn Of(IEnumerable<MeshData> parts, PreviewModel skeleton, GameCloth.Mesh cloth) =>
        Of(parts.Where(p => p.BoneIndices.Length == p.VertexCount * MeshData.MaxInfluences).Select(p => (p.Positions, p.BoneIndices, p.Weights, MeshData.MaxInfluences, p.Indices)), cloth.BoneTriangles.Select(b => skeleton.Bone(b.Bone)).ToHashSet());

    /// At most this many edges are looked at, spread evenly over the garment.
    const int ManyEdges = 6000;

    static Drawn Of(IEnumerable<(Vector3[] P, int[] B, float[] W, int K, uint[] I)> meshes, HashSet<int> on)
    {
        const int Most = 4; var p = new List<Vector3>(); var bones = new List<int>(); var weights = new List<float>(); var edges = new List<(int, int, float)>();
        foreach (var (P, B, W, K, I) in meshes)
        {
            var to = new int[P.Length];
            for (int v = 0; v < P.Length; v++)
            {
                float w = 0; for (int k = 0; k < K; k++) if (on.Contains(B[v * K + k])) w += W[v * K + k];
                to[v] = -1; if (w < 0.33f) continue; to[v] = p.Count; p.Add(P[v]);
                for (int k = 0; k < Most; k++) { bones.Add(k < K ? B[v * K + k] : 0); weights.Add(k < K ? W[v * K + k] : 0); }
            }
            var seen = new HashSet<(int, int)>();
            for (int t = 0; t + 2 < I.Length; t += 3)
                for (int k = 0; k < 3; k++) { int a = to[I[t + k]], b = to[I[t + (k + 1) % 3]]; if (a >= 0 && b >= 0 && a != b && seen.Add((Math.Min(a, b), Math.Max(a, b))) && Vector3.Distance(p[a], p[b]) is > 0.002f and var l) edges.Add((a, b, l)); }
        }
        int step = Math.Max(1, edges.Count / ManyEdges); return new([.. p], [.. bones], [.. weights], Most, [.. edges.Where((_, i) => i % step == 0)]);
    }

    /// Where the drawn corners are with the cloth as it stands.
    public static Vector3[] Place(Drawn d, PreviewModel m, Matrix4x4[] world)
    {
        var skin = new Matrix4x4[world.Length]; for (int i = 0; i < skin.Length; i++) skin[i] = m.Bones[i].InverseBind * world[i]; var res = new Vector3[d.At.Length];
        for (int v = 0; v < res.Length; v++) { Vector3 s = default; float t = 0; for (int k = v * d.Influences; k < (v + 1) * d.Influences; k++) if (d.Weights[k] > 0) { s += Vector3.Transform(d.At[v], skin[d.Bones[k]]) * d.Weights[k]; t += d.Weights[k]; } res[v] = t > 0 ? s / t : d.At[v]; }
        return res;
    }

    static GameCloth.Sim Start(PreviewModel m, GameCloth.Mesh cloth) => new(m, cloth) { FileOrder = true, Planes = true };

    /// How far the garment settles from where it was drawn, standing as the model is drawn (cm): on average and all but the worst 2 %.
    public static (float Mean, float Most) AtRest(PreviewModel m, GameCloth.Mesh cloth, Drawn d)
    {
        var sim = Start(m, cloth); var pose = Pose.Bind(m); var world = m.World(pose); for (int i = 0; i < 120; i++) sim.Step(world, 1 / 30f);
        var off = Place(d, m, DressCheck.WithCloth(m, pose, Matrix4x4.Identity, [sim])).Zip(d.At, Vector3.Distance).Order().ToList(); return off.Count == 0 ? default : (off.Average() * 100, off[(int)(0.98f * (off.Count - 1))] * 100);
    }

    /// The corners of the legs that a garment covers as drawn, and the garment as one plain surface: the cloth's own grid, moved
    /// as the drawn fabric is (a drawn mesh has layers and second sides, so which side of it a leg is on can't be told).
    public sealed record Cover(Drawn Grid, int[] Triangles, float Side, Drawn Legs, Vector3[] Out, int[] On);

    public static Cover CoverOf(PreviewModel m, IEnumerable<(Vector3[] P, int[] B, float[] W, int K)> parts, GameCloth.Mesh cloth, Drawn garment)
    {
        const int K = 4; var middle = m.Bones[m.Bone("Waist")].BindWorld.Translation; int n = cloth.Rest.Length; var gb = new int[n * K]; var gw = new float[n * K]; bool alike = garment.At.Length > 0;
        for (int p = 0; p < n && alike; p++) { int near = 0; float best = float.MaxValue; for (int v = 0; v < garment.At.Length; v++) { float d = Vector3.DistanceSquared(garment.At[v], cloth.Rest[p]); if (d < best) (best, near) = (d, v); } for (int k = 0; k < K; k++) (gb[p * K + k], gw[p * K + k]) = (garment.Bones[near * K + k], garment.Weights[near * K + k]); }
        float side = 0; var t = cloth.Triangles; for (int i = 0; i + 2 < t.Length; i += 3) { var a = cloth.Rest[t[i]]; var nrm = Vector3.Cross(cloth.Rest[t[i + 1]] - a, cloth.Rest[t[i + 2]] - a); var away = a - middle; away.Y = 0; side += Vector3.Dot(nrm, away); }
        var limb = new int[m.Bones.Count]; for (int b = 0; b < limb.Length; b++) { limb[b] = -1; for (int u = b; u >= 0; u = m.Bones[u].Parent) if (m.Bones[u].Name is "Leg_1_L" or "Leg_1_R" or "Leg_2_L" or "Leg_2_R") { limb[b] = u; break; } else if (m.Bones[u].Name.StartsWith("Ankle", StringComparison.Ordinal)) break; }
        var driven = cloth.BoneTriangles.Select(b => m.Bone(b.Bone)).ToHashSet(); var at = new List<Vector3>(); var bones = new List<int>(); var weights = new List<float>(); var outs = new List<Vector3>(); var on = new List<int>();
        foreach (var (P, B, W, I) in parts)
            for (int v = 0; v < P.Length; v++)
            {
                int most = 0; bool cloths = false; for (int k = 0; k < I; k++) { if (W[v * I + k] > W[v * I + most]) most = k; cloths |= W[v * I + k] > 0.01f && driven.Contains(B[v * I + k]); }
                int bone = limb[B[v * I + most]]; if (cloths || bone < 0) continue; string end = m.Bones[bone].Name.StartsWith("Leg_1", StringComparison.Ordinal) ? m.Bones[bone].Name.Replace("Leg_1", "Leg_2") : m.Bones[bone].Name.Replace("Leg_2", "Ankle"); if (m.Bone(end) is not (>= 0 and var e)) continue;
                Vector3 a = m.Bones[bone].BindWorld.Translation, d = m.Bones[e].BindWorld.Translation - a; var away = P[v] - (a + d * Math.Clamp(Vector3.Dot(P[v] - a, d) / d.LengthSquared(), 0, 1)); if (away.Length() < 0.01f) continue; away = Vector3.Normalize(away);
                if (Hit(cloth.Rest, t, P[v], away, 0.6f) is not { } h || Vector3.Dot(h.Normal * side, away) < 0) continue;   // not under it, or lying over it
                at.Add(P[v]); outs.Add(away); on.Add(bone); for (int k = 0; k < K; k++) { bones.Add(k < I ? B[v * I + k] : 0); weights.Add(k < I ? W[v * I + k] : 0); }
            }
        int step = Math.Max(1, at.Count / 500); var keep = Enumerable.Range(0, at.Count).Where(i => i % step == 0).ToArray();
        return new(new(cloth.Rest, gb, gw, K, []), t, MathF.Sign(side), new([.. keep.Select(i => at[i])], [.. keep.SelectMany(i => Enumerable.Range(i * K, K).Select(k => bones[k]))], [.. keep.SelectMany(i => Enumerable.Range(i * K, K).Select(k => weights[k]))], K, []), [.. keep.Select(i => outs[i])], [.. keep.Select(i => on[i])]);
    }

    /// The first triangle a ray meets.
    static (float Far, Vector3 Normal)? Hit(Vector3[] p, int[] t, Vector3 from, Vector3 to, float most)
    {
        (float, Vector3)? res = null;
        for (int i = 0; i + 2 < t.Length; i += 3)
        {
            Vector3 a = p[t[i]], x = p[t[i + 1]] - a, y = p[t[i + 2]] - a, q = Vector3.Cross(to, y); float det = Vector3.Dot(x, q); if (MathF.Abs(det) < 1e-10f) continue;
            var s = from - a; float u = Vector3.Dot(s, q) / det; if (u is < 0 or > 1) continue; var r = Vector3.Cross(s, x); float v = Vector3.Dot(to, r) / det; if (v < 0 || u + v > 1) continue;
            float far = Vector3.Dot(y, r) / det; if (far > 0 && far < most) { most = far; res = (far, Vector3.Cross(x, y)); }
        }
        return res;
    }

    /// The share of the covered leg corners that stand out through the fabric, and of those in front (%). One that comes out under a
    /// lifted hem doesn't: from there the way back into the leg meets no fabric from its outer side.
    static (float All, float Front) Showing(Cover c, PreviewModel m, Matrix4x4[] cloth, Matrix4x4 hips)
    {
        if (c.Legs.At.Length == 0) return default; var grid = Place(c.Grid, m, cloth); var legs = Place(c.Legs, m, cloth); int all = 0, front = 0; var ahead = Vector3.TransformNormal(Vector3.UnitZ, hips);
        for (int i = 0; i < legs.Length; i++)
        {
            var away = Vector3.Normalize(Vector3.TransformNormal(c.Out[i], m.Bones[c.On[i]].InverseBind * cloth[c.On[i]])); var from = legs[i] - away * 0.005f;
            if (Hit(grid, c.Triangles, from, away, 0.4f) != null || Hit(grid, c.Triangles, from, -away, 0.4f) is not { } h || Vector3.Dot(h.Normal * c.Side, away) <= 0) continue;
            all++; if (Vector3.Dot(away, ahead) > 0.3f) front++;
        }
        return (100f * all / legs.Length, 100f * front / legs.Length);
    }

    /// <param name="legs">the shapes of the legs, on the model's bones</param>
    public static Numbers Measure(PreviewModel m, GameCloth.Mesh cloth, Drawn d, IReadOnlyList<GameCloth.Collider> legs, string move, List<Frame> frames, Cover? cover = null)
    {
        int hips = m.Bone("Waist"); Matrix4x4.Invert(m.Bones[hips].BindWorld, out var back); float top = d.At.Max(p => p.Y), low = d.At.Min(p => p.Y), length = MathF.Max(top - low, 0.01f); var mid = m.Bones[hips].BindWorld.Translation;
        var every = Enumerable.Range(0, d.At.Length).Where(i => i % Math.Max(1, d.At.Length / 1500) == 0).ToArray(); var hem = Enumerable.Range(0, d.At.Length).Where(i => d.At[i].Y < low + 0.2f * length).ToArray(); hem = [.. hem.Where((_, i) => i % Math.Max(1, hem.Length / 300) == 0)];
        float wide = hem.Average(i => Flat(d.At[i] - mid)); var sim = Start(m, cloth); float longest = 0, shortest = 0, leg = 0, legAll = 0, lag = 0, lagAll = 0, flare = 0, offMost = 0, worst = 1, shows = 0, showsAll = 0, front = 0; int n = 0, first = -1; var seen = new List<Vector3[]>(); var stiff = new List<Vector3[]>();
        foreach (var f in frames)
        {
            var body = m.World(f.Pose); for (int i = 0; i < body.Length; i++) body[i] *= f.Place; sim.Step(body, 1 / 30f); if (f.K < -30) continue;
            var dressed = DressCheck.WithCloth(m, f.Pose, f.Place, [sim]); var now = Place(d, m, dressed); int over = 0, under = 0; n++;
            foreach (var (a, b, l) in d.Edges) { float x = Vector3.Distance(now[a], now[b]) / l; worst = MathF.Max(worst, x); if (x > 1.3f) over++; else if (x < 0.7f) under++; }
            longest = MathF.Max(longest, 100f * over / Math.Max(1, d.Edges.Length)); shortest = MathF.Max(shortest, 100f * under / Math.Max(1, d.Edges.Length));
            offMost = MathF.Max(offMost, 100f * (over + under) / Math.Max(1, d.Edges.Length));
            if (cover != null) { var (all, ahead) = Showing(cover, m, dressed, back * body[hips]); shows = MathF.Max(shows, all); showsAll += all; front = MathF.Max(front, ahead); }
            var shapes = legs.Where(c => m.Bone(c.Bone) >= 0).Select(c => { var w = c.Offset * body[m.Bone(c.Bone)]; return (S: Vector3.Transform(c.Start, w), E: Vector3.Transform(c.End, w), c.Radius); }).ToList();
            float inside = 100f * every.Count(i => shapes.Any(s => Physics.HairStrands.ToSegment(now[i], s.S, s.E) < s.Radius - 0.005f)) / every.Length; leg = MathF.Max(leg, inside); legAll += inside;
            var carry = back * body[hips]; Matrix4x4.Invert(f.Place, out var runner); var hang = hem.Select(i => Vector3.Transform(d.At[i], carry)).ToArray(); var from = Vector3.Transform(new Vector3(mid.X, top, mid.Z), carry);
            float turned = hem.Select((i, k) => Angle(now[i] - from, hang[k] - from)).Average(); lag = MathF.Max(lag, turned); lagAll += turned; flare = MathF.Max(flare, hem.Average(i => Flat(now[i] - body[hips].Translation)) / MathF.Max(wide, 0.01f));
            if (f.K == 0) first = seen.Count; seen.Add([.. hem.Select(i => Vector3.Transform(now[i], runner))]); stiff.Add([.. hang.Select(p => Vector3.Transform(p, runner))]);
        }
        var off = seen.Zip(stiff, (a, b) => a.Zip(b, (x, y) => x - y).ToArray()).ToList(); var end = Enumerable.Range(0, hem.Length).Select(i => off.TakeLast(20).Select(x => x[i]).Aggregate(Vector3.Add) / 20).ToArray();
        float Away(Vector3[] x) => x.Zip(end, Vector3.Distance).Average(); bool moving = off.TakeLast(20).Max(Away) > 0.03f * length; int calm = off.FindLastIndex(x => Away(x) > 0.03f * length) + 1;
        float flutter = seen.Count < 34 ? 0 : Enumerable.Range(seen.Count - 31, 28).Average(t => Enumerable.Range(0, hem.Length).Average(i => (seen[t - 1][i] - 3 * seen[t][i] + 3 * seen[t + 1][i] - seen[t + 2][i]).Length())) / 8 * 1000;
        return new(move, longest, shortest, leg, legAll / n, lag, lagAll / n, moving || first < 0 ? -1 : MathF.Max(0, calm - first) / 30f, flutter, flare, offMost, worst, shows, showsAll / n, front);
    }

    static float Flat(Vector3 v) => new Vector2(v.X, v.Z).Length();
    static float Angle(Vector3 a, Vector3 b) => a.Length() < 1e-6f || b.Length() < 1e-6f ? 0 : MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1, 1)) * 180 / MathF.PI;

    /// The shapes of the legs in a cloth file.
    public static List<GameCloth.Collider> Legs(byte[] cloth) => [.. new GameCloth(cloth).Meshes.SelectMany(m => m.Colliders).Where(c => c.Bone.StartsWith("Leg_", StringComparison.Ordinal)).DistinctBy(c => c.Name)];
}
