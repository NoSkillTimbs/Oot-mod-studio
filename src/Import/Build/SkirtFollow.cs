using System.Collections.Concurrent;
using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Import.Check;
using OotModStudio.Import.Physics;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Build;

/// The skirt or dress of an import that no cloth moves. In the file it hangs on bones of its own, which the game's skeleton hasn't, so
/// all of it went to the waist and the thighs came out through it at every step. The game's own townspeople have such bones, and their
/// clips turn them with the thighs: in front as far as the thigh goes, all the way down (their cloth only adds the swing). Here the
/// fabric's weights do that: each corner goes with the leg it lies over as far as the leg's own skin does at that height, and between
/// the legs with both, the wider the fabric the softer, so it stays one piece. No corner moves at rest.
/// The player's can be simulated instead (<see cref="SkirtCloth"/>); without that it goes by its weights too. The yardstick is the one of
/// the game's own characters as the player (<see cref="DressChoice.Worse"/>, <see cref="DressCheck.Say"/>).
internal static class SkirtFollow
{
    const int K = MeshData.MaxInfluences;
    /// Legs that come through less than this, on average over the poses and in the worst of them, are no fault: such a skirt stays as it is.
    const float Fine = 0.01f, FineMost = 0.1f;
    /// A skirt is changed only when it takes at least this share off what comes through.
    const float Worth = 0.4f;
    /// How the fabric goes with the legs.
    /// <param name="Soft">how soft the change from one leg to the other is, by the fabric's distance from the legs at that height</param>
    /// <param name="Shin">how far fabric below the knee goes with the shin; the rest goes on with the thigh</param>
    internal readonly record struct Hold(float Soft, float Shin);
    internal static readonly Hold[] Ladder = [.. new[] { 1.2f, 0.8f, 0.5f }.SelectMany(soft => new[] { 0.5f, 1f }.Select(shin => new Hold(soft, shin)))];

    /// How much of the leg that the fabric covers at rest is out through it: on average over the poses, and in the worst (0-1).
    /// <param name="Pull">how much longer the fabric's edges get, on average over the poses and by their length</param>
    /// <param name="Worst">the furthest any edge is pulled (m)</param>
    /// <param name="Moves">the same by move, in per cent as <see cref="DressCheck"/> has it</param>
    public sealed record Reading(int Points, float Mean, float Most, float Pull, float Worst, IReadOnlyList<DressCheck.Shown> Moves) { public float Score => Mean + 0.1f * Most + 0.4f * Pull; }

    /// One way the legs are held: each leg bone's turn by name, and the move it is from where that is one of <see cref="DressCheck.Moves"/>.
    public sealed record Step(Dictionary<string, Quaternion> Turn, DressCheck.Move? Move = null);
    static readonly DressCheck.Move Other = new("other", "", 0, "moving");

    static readonly string[] Sides = ["L", "R"];
    static bool HasLegs(PreviewModel m) => m.Bone("Waist") >= 0 && Sides.All(s => m.Bone("Leg_1_" + s) >= 0 && m.Bone("Leg_2_" + s) >= 0 && m.Bone("Ankle_" + s) >= 0);
    static Vector3 At(PreviewModel m, string bone) => m.Bones[m.Bone(bone)].BindWorld.Translation;

    /// Which leg a bone is of (0 left, 1 right, -1 none), the thigh's helpers and all below it.
    static int[] LegOf(PreviewModel m)
    {
        var r = new int[m.Bones.Count]; Array.Fill(r, -1);
        for (int b = 0; b < r.Length; b++) for (int p = b, n = 0; p >= 0 && n++ < r.Length; p = m.Bones[p].Parent) { if (m.Bones[p].Name == "Leg_1_L") { r[b] = 0; break; } if (m.Bones[p].Name == "Leg_1_R") { r[b] = 1; break; } }
        return r;
    }

    /// The different ways the character's clips hold the legs: at most forty, far from each other; the player's from every move <see cref="DressCheck"/> plays, each as often. Read once per character.
    public static IReadOnlyList<Step> Poses(Studio studio, string modelRomfs, PreviewModel own) => Known.GetOrAdd(modelRomfs, _ =>
    {
        const int Most = 40; const float Apart = 12; var res = new List<Step>(); if (studio.Vanilla is not { } van) return res;
        var leg = LegOf(own); var bones = Enumerable.Range(0, leg.Length).Where(b => leg[b] >= 0 && own.Bones[b].Name.StartsWith("Leg_", StringComparison.Ordinal)).ToArray(); if (bones.Length == 0) return res;
        Step Held(Pose p, DressCheck.Move? move) => new(bones.ToDictionary(b => own.Bones[b].Name, b => p.Rotation[b]), move);
        if (DressCheck.Player(modelRomfs) is { } player)
        {
            var clips = DressCheck.Clips(player, p => van.Exists(p) ? studio.Game.Decompress(van.Read(p)!, p) : null); int each = Most / Math.Max(1, clips.Count);
            foreach (var (move, clip) in clips)
            {
                var bound = ClipBinding.Same(clip, own); float last = MathF.Min(move.Seconds * 30, clip.FrameCount - 1);
                for (int i = 0; i < each; i++) { var p = Pose.Bind(own); clip.Sample(last * i / each, p, bound); res.Add(Held(p, move)); }
            }
            return res;
        }
        var (mine, shared) = Swap.NpcAnimBake.Sets(modelRomfs, ActorIndex.For(studio));
        // one archive at a time: together they are gigabytes
        foreach (var path in mine.Concat(shared).Select(ResourcePaths.AnimArchive).Where(van.Exists))
            foreach (var clip in AnimationArchive.Load(studio.Game.Decompress(van.Read(path)!, path)).Skeletal.Where(c => !c.Name.StartsWith("Face", StringComparison.Ordinal) && !c.Name.StartsWith("Eye", StringComparison.Ordinal)))
            {
                var bound = ClipBinding.Same(clip, own); var move = DressCheck.Moves.FirstOrDefault(m => m.Clip.Split('|').Any(n => clip.Name.Contains(n, StringComparison.Ordinal)));
                for (int i = 0; i < 8; i++)
                {
                    var p = Pose.Bind(own); clip.Sample(clip.FrameCount * i / 8, p, bound);
                    if (res.All(r => bones.Any(b => Swap.SwapAxes.Angle(r.Turn[own.Bones[b].Name], p.Rotation[b]) > Apart))) res.Add(Held(p, move));
                }
            }
        // evenly over all of them: a skirt is judged by what it is seen doing, not by the widest stride alone
        return res.Count <= Most ? res : [.. Enumerable.Range(0, Most).Select(i => res[i * res.Count / Most])];
    });
    static readonly ConcurrentDictionary<string, List<Step>> Known = new(StringComparer.OrdinalIgnoreCase);

    /// The fabric of a skirt or dress: how much of each corner hangs on its bones, by part. Null when the import has none that is closed
    /// round both legs: a coat is open in front and swings clear of them, trousers and tight clothes close under the hips.
    /// <param name="why">why something that looked like one isn't taken</param>
    public static float[]?[]? Fabric(ImportPlan plan, SkeletonMerge merge, IReadOnlyCollection<int> taken, IReadOnlyList<MeshData> parts, out string? why)
    {
        why = null; var src = plan.Source;
        if (ClothesParts.Find(src, plan.Mapping, plan.Fitted.Meshes.Where(plan.Included).ToList(), plan.Target, merge, taken) is not { } garment) return null;
        // single bones beside chains are the body's own helpers (a hip's, a thigh's, the chest's), and so is one that carries several chains
        var chain = garment.Bones.Where(b => garment.Bones.Contains(src.Bones[b].Parent) || garment.Bones.Any(c => src.Bones[c].Parent == b)).ToHashSet();
        chain.RemoveWhere(b => !garment.Bones.Contains(src.Bones[b].Parent) && garment.Bones.Count(c => src.Bones[c].Parent == b) > 1);
        var bones = chain.Count(b => !chain.Contains(src.Bones[b].Parent)) >= 3 ? chain : garment.Bones;
        var res = new float[]?[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            var m = parts[i]; if (!plan.Included(plan.Fitted.Meshes[i]) || src.Meshes.FirstOrDefault(s => s.Name == m.Name && s.VertexCount == m.VertexCount && s.BoneIndices.Length == m.VertexCount * K) is not { } file || m.BoneIndices.Length != m.VertexCount * K) continue;
            var on = new float[m.VertexCount]; for (int k = 0; k < file.Weights.Length; k++) if (file.Weights[k] > 0 && bones.Contains(file.BoneIndices[k])) on[k / K] += file.Weights[k];
            if (on.Any(w => w > 0.01f)) res[i] = on;
        }
        var skeleton = merge.ToPreview(plan.TargetName); if (!HasLegs(skeleton)) return null; var hips = (At(skeleton, "Leg_1_L") + At(skeleton, "Leg_1_R")) / 2;
        float apart = MathF.Abs(At(skeleton, "Leg_1_L").X - hips.X); why = NoSkirt(parts, res, hips, apart); if (why != null) return null;
        var whole = Whole(parts, res, LegOf(skeleton), hips.Y + 0.15f * (hips.Y - At(skeleton, "Leg_2_L").Y)); return NoSkirt(parts, whole, hips, apart) == null ? whole : res;
    }

    /// Which piece of a part each corner is in: one surface, across the seams of the texture.
    static int[] Pieces(MeshData m)
    {
        var up = new int[m.VertexCount]; var first = new Dictionary<Vector3, int>(); for (int v = 0; v < up.Length; v++) up[v] = first.TryGetValue(m.Positions[v], out int f) ? f : first[m.Positions[v]] = v;
        int Root(int v) { while (up[v] != v) v = up[v] = up[up[v]]; return v; }
        for (int t = 0; t + 2 < m.Indices.Length; t += 3) for (int e = 1; e < 3; e++) up[Root((int)m.Indices[t + e])] = Root((int)m.Indices[t]);
        return [.. Enumerable.Range(0, up.Length).Select(Root)];
    }

    static float OnLeg(MeshData m, int v, int[] leg) { float w = 0; for (int k = v * K; k < (v + 1) * K; k++) if (m.Weights[k] > 0 && m.BoneIndices[k] >= 0 && m.BoneIndices[k] < leg.Length && leg[m.BoneIndices[k]] >= 0) w += m.Weights[k]; return w; }

    /// The fabric with what the file hangs on the hips alone though it belongs to it, below <paramref name="top"/>: corners the cloth
    /// runs on through, and pieces that lie on it all over (a pocket, a seam, a badge), which would stay behind.
    static float[]?[] Whole(IReadOnlyList<MeshData> parts, float[]?[] on, int[] leg, float top)
    {
        var res = on.Select(o => (float[]?)o?.Clone()).ToArray(); const float Lies = 0.02f, Cell = 0.02f;
        for (int i = 0; i < parts.Count; i++)
        {
            if (res[i] is not { } o) continue; var m = parts[i]; var first = new Dictionary<Vector3, int>(); var same = new int[m.VertexCount]; for (int v = 0; v < same.Length; v++) same[v] = first.TryGetValue(m.Positions[v], out int f) ? f : first[m.Positions[v]] = v;
            var beside = new List<int>?[m.VertexCount]; void Tie(int a, int b) => (beside[a] ??= []).Add(b); var most = new float[m.VertexCount]; var free = new bool[m.VertexCount]; Array.Fill(free, true);
            for (int t = 0; t + 2 < m.Indices.Length; t += 3) for (int e = 0; e < 3; e++) { int a = same[m.Indices[t + e]], b = same[m.Indices[t + (e + 1) % 3]]; Tie(a, b); Tie(b, a); }
            for (int v = 0; v < same.Length; v++) { most[same[v]] = MathF.Max(most[same[v]], o[v]); if (m.Positions[v].Y > top || OnLeg(m, v, leg) > 0.1f) free[same[v]] = false; }
            var queue = new Queue<int>(Enumerable.Range(0, same.Length).Where(v => same[v] == v && most[v] > 0.5f)); var got = queue.ToHashSet();
            while (queue.TryDequeue(out int v)) foreach (int n in beside[v] ?? []) if (free[n] && got.Add(n)) queue.Enqueue(n);
            for (int v = 0; v < same.Length; v++) if (got.Contains(same[v]) && free[same[v]]) o[v] = MathF.Max(o[v], 1);
        }
        static (int, int, int) At(Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));
        var cloth = Spread(parts, res).ToLookup(At);
        bool On(Vector3 p) { var (x, y, z) = At(p); for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++) for (int c = -1; c <= 1; c++) foreach (var q in cloth[(x + a, y + b, z + c)]) if (Vector3.DistanceSquared(p, q) < Lies * Lies) return true; return false; }
        for (int i = 0; i < parts.Count; i++)
        {
            var m = parts[i]; if (m.BoneIndices.Length != m.VertexCount * K || !m.Positions.Any(On)) continue;
            foreach (var piece in Pieces(m).Select((r, v) => (r, v)).GroupBy(x => x.r, x => x.v))
                if (piece.All(v => (res[i] is not { } o || o[v] <= 0.01f) && m.Positions[v].Y < top && OnLeg(m, v, leg) < 0.1f && On(m.Positions[v]))) { res[i] ??= new float[m.VertexCount]; foreach (int v in piece) res[i]![v] = 1; }
        }
        return res;
    }

    static List<Vector3> Spread(IReadOnlyList<MeshData> parts, float[]?[] on) => SkirtShape.Spread(parts.Select((m, i) => (m, i)).Where(p => on[p.i] != null).Select(p => (p.m, (Func<int, bool>)(v => on[p.i]![v] > 0.5f))), 0.015f);

    /// Why this fabric is no skirt; null when it is one.
    internal static string? NoSkirt(IReadOnlyList<MeshData> parts, float[]?[] on, Vector3 hips, float apart)
    {
        var points = Spread(parts, on); if (points.Count < 50) return "too little fabric";
        // under the hips a skirt is open; trousers, a leotard and the body itself close there. A hook or a seam inside a long dress is no crotch
        int below = points.Count(p => p.Y < hips.Y && MathF.Abs(p.X - hips.X) < 0.35f * apart && MathF.Abs(p.Z - hips.Z) < 0.35f * apart); if (below > Math.Max(6, points.Count / 500)) return "it closes between the legs";
        // slit at the sides, or no more than a panel in front and one behind, it lies on the thighs all the same; a coat is open in front and swings clear of them
        var shape = new SkirtShape([.. points.Where(p => p.Y < hips.Y + apart)], hips); if (shape.Closed < 0.35f) return "it is open";
        const int Front = 8; int gap = Enumerable.Range(-Front / 2, Front).Count(t => shape.Open(((t + 0.5f) / 48 * MathF.Tau + MathF.Tau) % MathF.Tau)); return gap > 0 ? "it is open in front" : null;
    }

    /// The parts with the skirt's weights on the legs (null: nothing mends it, it stays as it is), and what comes through before and
    /// after; null when there is no skirt or no fault.
    public static (List<MeshData>? Parts, Reading Before, Reading After)? Follow(IReadOnlyList<MeshData> parts, float[]?[] on, PreviewModel skeleton, IReadOnlyList<Step> poses)
    {
        if (poses.Count == 0 || !HasLegs(skeleton)) return null;
        var look = new Look(parts, on, skeleton, poses); var before = look.At(parts); if (before.Points < 20 || before.Mean < Fine && before.Most < FineMost) return null;
        (List<MeshData> Parts, Reading After)? best = null;
        var over = Lying(parts, on, (At(skeleton, "Leg_1_L") + At(skeleton, "Leg_1_R")) / 2); foreach (var how in Ladder) { var now = Weigh(parts, on, skeleton, how, over); var r = look.At(now); if (DressChoice.Worse(r.Moves, before.Moves)) continue; if (best is not { } b || r.Score < b.After.Score) best = (now, r); }
        return best is { } x && x.After.Mean <= (1 - Worth) * before.Mean ? (x.Parts, before, x.After) : (null, before, before);
    }

    /// How far the skin of the legs goes with the thigh and the shin at each height: from a fifth of the thigh over the hips down to the ankles.
    sealed class Skin
    {
        const int Bins = 44; const float From = -0.4f, To = 1.8f;
        readonly float[] _leg = new float[Bins], _shin = new float[Bins];
        public static float Smooth(float x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
        /// <param name="points">height in thighs below the hip, share on the leg's bones, share on the shin's</param>
        public Skin(IEnumerable<(float Down, float Leg, float Shin)> points)
        {
            var at = new List<(float Leg, float Shin)>[Bins]; for (int i = 0; i < Bins; i++) at[i] = [];
            foreach (var (d, l, s) in points) if ((int)((d - From) / (To - From) * Bins) is >= 0 and var i && i < Bins) at[i].Add((l, s));
            for (int i = 0; i < Bins; i++)
            {
                // legs the file leaves out under a long dress go as legs do
                float d = From + (i + 0.5f) * (To - From) / Bins; bool few = at[i].Count < 8;
                _leg[i] = few ? Smooth((d + 0.2f) / 0.6f) : at[i].Average(x => x.Leg); _shin[i] = few ? Smooth((d - 0.85f) / 0.3f) : at[i].Average(x => x.Shin);
                if (i > 0) { _leg[i] = MathF.Max(_leg[i], _leg[i - 1]); _shin[i] = MathF.Max(_shin[i], _shin[i - 1]); }
            }
        }
        static float Between(float[] v, float d) { float x = Math.Clamp((d - From) / (To - From) * Bins - 0.5f, 0, Bins - 1.001f); int i = (int)x; return v[i] + (v[i + 1] - v[i]) * (x - i); }
        public float Leg(float d) => d < From ? 0 : Between(_leg, d);
        public float Shin(float d) => MathF.Min(Between(_shin, d), Leg(d));
    }

    /// A corner of a piece that lies over the skirt, and the place of the skirt under it.
    internal readonly record struct Over(int Part, int V, int Under, int A, int B, int C, Vector3 Share);

    /// The pieces of the fabric that hang over a bigger one: a bow's ribbon, a lining, a sash. Further from the leg than the cloth under
    /// them they read other shares off it, and sink into that cloth at the first step; so they take the cloth's own. A piece that hangs
    /// free of it (a panel in front, one behind) goes by itself.
    /// The lining of the cloth itself does too: a finger's breadth nearer to the leg, it came through in the fold between the legs.
    /// <param name="middle">between the hips: what looks towards it is a lining</param>
    internal static List<Over> Lying(IReadOnlyList<MeshData> parts, float[]?[] on, Vector3 middle)
    {
        const float Far = 0.07f, Thick = 0.025f, Cell = 0.035f; var res = new List<Over>(); var pieces = new List<(int Part, int[] Corners, List<int> Tris, float Area)>(); var alone = new List<int>();
        for (int i = 0; i < parts.Count; i++)
        {
            if (on[i] is not { } o) continue; var m = parts[i]; var of = Pieces(m); var tris = Enumerable.Range(0, m.Indices.Length / 3).ToLookup(t => of[(int)m.Indices[t * 3]]);
            foreach (var g in Enumerable.Range(0, of.Length).GroupBy(v => of[v]))
                if (g.Count(v => o[v] > 0.5f) * 2 > g.Count() && tris[g.Key].ToList() is { Count: > 0 } mine) pieces.Add((i, [.. g], mine, mine.Sum(t => Face(m, t).Length())));
        }
        static Vector3 Face(MeshData m, int t) => Vector3.Cross(m.Positions[m.Indices[t * 3 + 1]] - m.Positions[m.Indices[t * 3]], m.Positions[m.Indices[t * 3 + 2]] - m.Positions[m.Indices[t * 3]]);
        float Out(Vector3 p, Vector3 look) => look.X * (p.X - middle.X) + look.Z * (p.Z - middle.Z);
        static int At(float x) => (int)MathF.Floor(x / Cell); var near = new Dictionary<(int, int, int), List<(int Part, int T)>>();
        Over? Nearest(int part, int v, float far, int reach, Func<MeshData, int, bool>? which = null)
        {
            var p = parts[part].Positions[v]; float best = far * far; Over? found = null; int x = At(p.X), y = At(p.Y), z = At(p.Z);
            for (int a = -reach; a <= reach; a++) for (int b = -reach; b <= reach; b++) for (int c = -reach; c <= reach; c++)
                if (near.TryGetValue((x + a, y + b, z + c), out var list)) foreach (var (of, t) in list)
                {
                    var n = parts[of]; if (which?.Invoke(n, t) == false) continue; int i = (int)n.Indices[t * 3], j = (int)n.Indices[t * 3 + 1], k = (int)n.Indices[t * 3 + 2]; var share = Mesh.MeshReducer.Nearest(p, n.Positions[i], n.Positions[j], n.Positions[k]);
                    float d = Vector3.DistanceSquared(p, n.Positions[i] * share.X + n.Positions[j] * share.Y + n.Positions[k] * share.Z); if (d < best) (best, found) = (d, new(part, v, of, i, j, k, share));
                }
            return found;
        }
        for (int n = 0; n < pieces.Count; n++)
        {
            if (n == 0) pieces = [.. pieces.OrderByDescending(p => p.Area)];
            var piece = pieces[n]; var m = parts[piece.Part]; var mine = new List<Over>(); int lost = 0;
            foreach (int v in piece.Corners) if (Nearest(piece.Part, v, Far, 2) is { } f) mine.Add(f); else if (++lost * 20 > piece.Corners.Length) break;
            if (lost * 20 <= piece.Corners.Length && mine.Count > 0) { res.AddRange(mine); continue; }
            alone.Add(n);
            foreach (int t in piece.Tris)
            {
                Vector3 a = m.Positions[m.Indices[t * 3]], b = m.Positions[m.Indices[t * 3 + 1]], c = m.Positions[m.Indices[t * 3 + 2]]; var low = Vector3.Min(a, Vector3.Min(b, c)); var high = Vector3.Max(a, Vector3.Max(b, c));
                for (int x = At(low.X); x <= At(high.X); x++) for (int y = At(low.Y); y <= At(high.Y); y++) for (int z = At(low.Z); z <= At(high.Z); z++) { if (!near.TryGetValue((x, y, z), out var list)) near[(x, y, z)] = list = []; list.Add((piece.Part, t)); }
            }
        }
        // the linings come first: what lies over the cloth takes what they have by then
        var lining = new List<Over>();
        foreach (int n in alone)
        {
            var piece = pieces[n]; var m = parts[piece.Part]; if (m.Normals.Length != m.VertexCount) continue;
            foreach (int v in piece.Corners)
                if (m.Normals[v] is var look && Out(m.Positions[v], look) < 0 && Nearest(piece.Part, v, Thick, 1, (q, t) => Face(q, t) is var face && Vector3.Dot(face, look) < -0.5f * face.Length() && Out(q.Positions[q.Indices[t * 3]], face) > 0) is { } f
                    && new[] { f.A, f.B, f.C }.All(c => Out(parts[f.Under].Positions[c], parts[f.Under].Normals[c]) >= 0)) lining.Add(f);
        }
        return [.. lining, .. res];
    }

    internal static List<MeshData> Weigh(IReadOnlyList<MeshData> parts, float[]?[] on, PreviewModel skeleton, Hold how, IReadOnlyList<Over>? over = null)
    {
        var leg = LegOf(skeleton); int[] thigh = [.. Sides.Select(s => skeleton.Bone("Leg_1_" + s))], shin = [.. Sides.Select(s => skeleton.Bone("Leg_2_" + s))]; var under = new bool[leg.Length];
        for (int b = 0; b < under.Length; b++) for (int p = b, n = 0; p >= 0 && n++ < under.Length; p = skeleton.Bones[p].Parent) if (shin.Contains(p)) { under[b] = true; break; }
        Vector3[][] joint = [.. Sides.Select(s => new[] { At(skeleton, "Leg_1_" + s), At(skeleton, "Leg_2_" + s), At(skeleton, "Ankle_" + s) })]; float hip = (joint[0][0].Y + joint[1][0].Y) / 2, length = hip - (joint[0][1].Y + joint[1][1].Y) / 2;
        float Off(Vector3 p, int side) => MathF.Min(Away(p, joint[side][0], joint[side][1]), Away(p, joint[side][1], joint[side][2]));
        // the skin of the legs: what is near the bones and no fabric of the skirt
        IEnumerable<(Vector3 At, float Down, float Leg, float Shin)> Points()
        {
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i].Weights.Length != parts[i].VertexCount * K) continue; var piece = Pieces(parts[i]); var legs = Enumerable.Range(0, piece.Length).Where(v => OnLeg(parts[i], v, leg) > 0.5f).Select(v => piece[v]).ToHashSet();
                for (int v = 0; v < piece.Length; v++)
                {
                    // a belt or a bag has no part on a leg
                    if (!legs.Contains(piece[v]) || on[i] is { } o && o[v] > 0.01f) continue; var p = parts[i].Positions[v]; float d = (hip - p.Y) / length; if (d is < -0.4f or > 1.8f || MathF.Min(Off(p, 0), Off(p, 1)) > 0.3f * length) continue;
                    float l = 0, s = 0; for (int k = v * K; k < (v + 1) * K; k++) if (parts[i].Weights[k] is > 0 and var w && parts[i].BoneIndices[k] is >= 0 and var b && b < leg.Length && leg[b] >= 0) { l += w; if (under[b]) s += w; }
                    yield return (p, d, l, s);
                }
            }
        }
        var points = Points().ToList(); var skin = new Skin(points.Select(p => (p.Down, p.Leg, p.Shin))); const float Cell = 0.02f;
        // the skin as a few hundred places, each the middle of 2 cm of it
        var places = points.GroupBy(p => ((int)MathF.Floor(p.At.X / Cell), (int)MathF.Floor(p.At.Y / Cell), (int)MathF.Floor(p.At.Z / Cell))).Select(g => (At: g.Aggregate(Vector3.Zero, (a, p) => a + p.At) / g.Count(), Leg: g.Average(p => p.Leg), Shin: g.Average(p => p.Shin))).OrderBy(p => p.At.Y).ToArray();
        // the skin under a place, the nearest counting most, the wider the further off; and how much it says: all up to 5 cm, nothing from 12 cm on
        (float Leg, float Shin, float Say, float Loose) Under(Vector3 p)
        {
            float near = float.MaxValue; foreach (var q in places) near = MathF.Min(near, Vector3.DistanceSquared(p, q.At)); float off = MathF.Sqrt(near); if (off > 0.12f) return (0, 0, 0, 1);
            float wide = 0.01f + 0.4f * off, sum = 0, l = 0, s = 0; foreach (var q in places) if ((Vector3.DistanceSquared(p, q.At) - near) / (2 * wide * wide) is < 8 and var e) { float w = MathF.Exp(-e); sum += w; l += w * q.Leg; s += w * q.Shin; }
            return (l / sum, s / sum, Math.Clamp((0.12f - off) / 0.07f, 0, 1), Math.Clamp((off - 0.03f) / 0.05f, 0, 1));
        }
        // how far the cloth is from the legs at each height, all round: were the change from leg to leg softer where it is further, cloth
        // behind a leg would be drawn past the cloth beside it at every step, and tear at the seam between them
        const int Rings = 24; var ring = new (float Sum, int Of)[Rings]; static int Band(float d) => Math.Clamp((int)((d + 0.4f) / 2.6f * Rings), 0, Rings - 1);
        for (int i = 0; i < parts.Count; i++) if (on[i] is { } o) for (int v = 0; v < o.Length; v++) if (o[v] > 0.01f) { var p = parts[i].Positions[v]; ref var x = ref ring[Band((hip - p.Y) / length)]; x = (x.Sum + MathF.Min(Off(p, 0), Off(p, 1)), x.Of + 1); }
        float Ring(float d) { float sum = 0, all = 0; for (int i = 0; i < Rings; i++) if (ring[i].Of > 0) { float e = (d + 0.4f) / 2.6f * Rings - 0.5f - i, w = ring[i].Of * MathF.Exp(-e * e / 8) + 1e-9f; sum += w * ring[i].Sum / ring[i].Of; all += w; } return sum / all; }
        var res = new List<MeshData>(); var mix = new Dictionary<int, float>(); void Add(int b, float w) { if (w > 0 && b >= 0) mix[b] = mix.GetValueOrDefault(b) + w; }
        void Put(int[] bi, float[] bw, int v)
        {
            var top = mix.Where(x => x.Value > 1e-3f).OrderByDescending(x => x.Value).ThenBy(x => x.Key).Take(K).ToList(); float sum = top.Sum(x => x.Value);
            for (int k = 0; k < K; k++) { bi[v * K + k] = k < top.Count ? top[k].Key : 0; bw[v * K + k] = k < top.Count ? top[k].Value / sum : 0; }
        }
        for (int i = 0; i < parts.Count; i++)
        {
            var m = parts[i]; if (on[i] is not { } o) { res.Add(m); continue; } var bi = (int[])m.BoneIndices.Clone(); var bw = (float[])m.Weights.Clone();
            for (int v = 0; v < m.VertexCount; v++)
            {
                if (o[v] <= 0.01f) continue; var p = m.Positions[v]; float d = (hip - p.Y) / length, share = skin.Leg(d), low = skin.Shin(d);
                float a = Off(p, 0), b = Off(p, 1), wide = MathF.Max(0.02f, how.Soft * Ring(d)), left = 1 / (1 + MathF.Exp(Math.Clamp((a * a - b * b) / (2 * wide * wide), -30, 30)));
                var u = Under(p); share += (u.Leg - share) * u.Say; low += (u.Shin - low) * u.Say;
                // cloth that hangs clear of the leg has no knee: it goes over from thigh to shin in a wide bow, not in a fold
                low += (MathF.Min(Skin.Smooth((d - 0.5f) / 1.1f), share) - low) * u.Loose;
                // what the file hangs on the skirt's bones by half is the skirt, whole: else its upper part stays behind the thigh
                float mine = Math.Clamp(2 * o[v], 0, 1) * share; if (mine <= 1e-3f) continue; low = Math.Clamp(low / share, 0, 1) * how.Shin;
                mix.Clear(); for (int k = v * K; k < (v + 1) * K; k++) Add(m.BoneIndices[k], m.Weights[k] * (1 - mine));
                Add(thigh[0], mine * left * (1 - low)); Add(thigh[1], mine * (1 - left) * (1 - low)); Add(shin[0], mine * left * low); Add(shin[1], mine * (1 - left) * low);
                Put(bi, bw, v);
            }
            res.Add(BuiltModel.WithWeights(m, bi, bw));
        }
        foreach (var x in over ?? [])
        {
            var (m, n) = (res[x.Part], res[x.Under]); mix.Clear();
            for (int k = 0; k < K; k++) { Add(n.BoneIndices[x.A * K + k], n.Weights[x.A * K + k] * x.Share.X); Add(n.BoneIndices[x.B * K + k], n.Weights[x.B * K + k] * x.Share.Y); Add(n.BoneIndices[x.C * K + k], n.Weights[x.C * K + k] * x.Share.Z); }
            Put(m.BoneIndices, m.Weights, x.V);
        }
        return res;
    }

    static float Away(Vector3 p, Vector3 a, Vector3 b) => Vector3.Distance(p, On(p, a, b));
    static Vector3 On(Vector3 p, Vector3 a, Vector3 b) { var d = b - a; return a + Math.Clamp(Vector3.Dot(p - a, d) / MathF.Max(d.LengthSquared(), 1e-9f), 0, 1) * d; }

    /// Looks from inside each leg outward, in every pose: where the skirt lay over the skin at rest and now lies under it, the leg is out.
    /// Told apart from a leg that steps out under the hem: there the fabric that lay over the place is still further out.
    internal sealed class Look
    {
        const int Most = 1600; const float Reach = 0.4f, Deep = 0.002f;
        /// A place on the leg's skin: part and triangle, how much of each corner, which bone it is round, and what lay over it at rest.
        readonly record struct Place(int Part, int A, int B, int C, Vector3 Share, int Side, int Low, int Over, Vector3 OverShare);
        readonly List<Place> _places = []; readonly (int Part, int V)[] _fabric; readonly int[] _tris; readonly (int A, int B)[] _edges; readonly Matrix4x4[][] _posed; readonly DressCheck.Move[] _moves; readonly Vector3[][][] _joints; readonly Vector3[] _rest;

        public Look(IReadOnlyList<MeshData> parts, float[]?[] on, PreviewModel skeleton, IReadOnlyList<Step> poses)
        {
            _moves = [.. poses.Select(p => p.Move ?? Other)];
            var back = skeleton.World(Pose.Bind(skeleton)).Select(w => Matrix4x4.Invert(w, out var i) ? i : Matrix4x4.Identity).ToArray(); var leg = LegOf(skeleton);
            string[][] names = [.. Sides.Select(s => new[] { "Leg_1_" + s, "Leg_2_" + s, "Ankle_" + s })]; var posed = new List<Matrix4x4[]>(); var joints = new List<Vector3[][]>();
            void Put(Pose q) { var w = skeleton.World(q); posed.Add([.. w.Select((x, i) => back[i] * x)]); joints.Add([.. names.Select(n => n.Select(b => w[skeleton.Bone(b)].Translation).ToArray())]); }
            Put(Pose.Bind(skeleton)); foreach (var p in poses) { var q = Pose.Bind(skeleton); foreach (var (n, r) in p.Turn) if (skeleton.Bone(n) is >= 0 and var b) q.Rotation[b] = r; Put(q); }
            _posed = [.. posed]; _joints = [.. joints];

            var fabric = new List<(int, int)>(); var tris = new List<int>(); var edges = new HashSet<(int, int)>(); var skin = new List<(int Part, int A, int B, int C, Vector3 Share, int Side, int Low, Vector3 P)>(); var rest = _joints[0];
            for (int i = 0; i < parts.Count; i++)
            {
                var m = parts[i]; if (m.BoneIndices.Length != m.VertexCount * K) continue; var slot = new Dictionary<int, int>(); var o = on[i];
                int Slot(int v) { if (!slot.TryGetValue(v, out int at)) { slot[v] = at = fabric.Count; fabric.Add((i, v)); } return at; }
                float OnLeg(int v) { float w = 0; for (int k = v * K; k < (v + 1) * K; k++) if (m.Weights[k] > 0 && m.BoneIndices[k] >= 0 && m.BoneIndices[k] < leg.Length && leg[m.BoneIndices[k]] >= 0) w += m.Weights[k]; return w; }
                for (int t = 0; t + 2 < m.Indices.Length; t += 3)
                {
                    int a = (int)m.Indices[t], b = (int)m.Indices[t + 1], c = (int)m.Indices[t + 2]; if (a == b || b == c || a == c) continue;
                    if (o != null && o[a] > 0.5f && o[b] > 0.5f && o[c] > 0.5f) { int x = Slot(a), y = Slot(b), z = Slot(c); tris.AddRange([x, y, z]); foreach (var (e, f) in new[] { (x, y), (y, z), (z, x) }) edges.Add((Math.Min(e, f), Math.Max(e, f))); continue; }
                    if (o != null && (o[a] > 0.01f || o[b] > 0.01f || o[c] > 0.01f) || OnLeg(a) < 0.4f || OnLeg(b) < 0.4f || OnLeg(c) < 0.4f) continue;
                    // a point for every square centimetre and a half: a thigh in the file can have few corners
                    Vector3 pa = m.Positions[a], pb = m.Positions[b], pc = m.Positions[c]; int n = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(Vector3.Cross(pb - pa, pc - pa).Length() / 2 / 0.00015f)), 1, 12);
                    for (int u = 0; u < n; u++) for (int w = 0; w < n - u; w++)
                    {
                        var s = new Vector3((u + 1 / 3f) / n, (w + 1 / 3f) / n, 0); s.Z = 1 - s.X - s.Y; var p = pa * s.X + pb * s.Y + pc * s.Z; int side = Away(p, rest[0][0], rest[0][1]) + Away(p, rest[0][1], rest[0][2]) <= Away(p, rest[1][0], rest[1][1]) + Away(p, rest[1][1], rest[1][2]) ? 0 : 1;
                        if (p.Y < rest[side][2].Y + 0.02f) continue; skin.Add((i, a, b, c, s, side, p.Y >= rest[side][1].Y ? 0 : 1, p));
                    }
                }
            }
            _fabric = [.. fabric]; _tris = [.. tris]; _edges = [.. edges]; _rest = [.. _fabric.Select(f => parts[f.Part].Positions[f.V])]; if (_fabric.Length == 0) return;
            float hem = _rest.Min(p => p.Y); var near = Sort(_rest, rest); var found = new List<Place>();
            foreach (var p in skin.Where(p => p.P.Y > hem - 0.05f))
            {
                var q = On(p.P, rest[p.Side][p.Low], rest[p.Side][p.Low + 1]); float far = Vector3.Distance(q, p.P); if (far < 1e-3f) continue; var dir = (p.P - q) / far;
                if (Outmost(_rest, near[p.Side][p.Low], rest[p.Side], p.Low, q, dir, out int over, out var share) is { } out_ && out_ > far - Deep) found.Add(new(p.Part, p.A, p.B, p.C, p.Share, p.Side, p.Low, over, share));
            }
            int step = Math.Max(1, (found.Count + Most - 1) / Most); _places = [.. found.Where((_, i) => i % step == 0)];
        }

        const int Slices = 24;
        /// The fabric's triangles by leg, by half of it and by slice along that half, a slice more at each end.
        List<int>[][][] Sort(Vector3[] at, Vector3[][] joints)
        {
            var r = joints.Select(j => Enumerable.Range(0, 2).Select(_ => Enumerable.Range(0, Slices).Select(_ => new List<int>()).ToArray()).ToArray()).ToArray();
            for (int s = 0; s < 2; s++) for (int h = 0; h < 2; h++)
            {
                var a = joints[s][h]; var d = joints[s][h + 1] - a; float l = MathF.Max(d.LengthSquared(), 1e-9f); float Along(Vector3 p) => Vector3.Dot(p - a, d) / l * Slices;
                for (int t = 0; t < _tris.Length; t += 3)
                {
                    Vector3 x = at[_tris[t]], y = at[_tris[t + 1]], z = at[_tris[t + 2]]; float i = Along(x), j = Along(y), k = Along(z);
                    // looking square to the bone, but at its ends the other way too: those go to the end slices
                    int from = Math.Clamp((int)MathF.Floor(MathF.Min(i, MathF.Min(j, k))), 0, Slices - 1), to = Math.Clamp((int)MathF.Floor(MathF.Max(i, MathF.Max(j, k))), 0, Slices - 1);
                    for (int n = from; n <= to; n++) r[s][h][n].Add(t);
                }
            }
            return r;
        }

        float? Outmost(Vector3[] at, List<int>[] slices, Vector3[] joint, int half, Vector3 q, Vector3 dir, out int over, out Vector3 share)
        {
            over = -1; share = default; float best = -1; var d = joint[half + 1] - joint[half]; int slice = Math.Clamp((int)(Vector3.Dot(q - joint[half], d) / MathF.Max(d.LengthSquared(), 1e-9f) * Slices), 0, Slices - 1);
            foreach (int t in slices[slice])
                if (Hit(q, dir, at[_tris[t]], at[_tris[t + 1]], at[_tris[t + 2]], out var s) is { } x && x < Reach && x > best) (best, over, share) = (x, t, s);
            return best < 0 ? null : best;
        }

        static float? Hit(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out Vector3 share)
        {
            share = default; var e1 = b - a; var e2 = c - a; var p = Vector3.Cross(d, e2); float det = Vector3.Dot(e1, p); if (MathF.Abs(det) < 1e-12f) return null;
            float inv = 1 / det; var s = o - a; float u = Vector3.Dot(s, p) * inv; if (u < 0 || u > 1) return null; var q = Vector3.Cross(s, e1); float v = Vector3.Dot(d, q) * inv; if (v < 0 || u + v > 1) return null;
            float t = Vector3.Dot(e2, q) * inv; if (t < 0) return null; share = new(1 - u - v, u, v); return t;
        }

        static Vector3 Now(MeshData m, int v, Matrix4x4[] posed) { Vector3 x = default; for (int k = v * K; k < (v + 1) * K; k++) if (m.Weights[k] > 0) x += m.Weights[k] * Vector3.Transform(m.Positions[v], posed[m.BoneIndices[k]]); return x; }

        /// The parts as they are weighted now, over all poses.
        public Reading At(IReadOnlyList<MeshData> parts)
        {
            if (_places.Count == 0) return new(0, 0, 0, 0, 0, []);
            var each = new (float Out, float Pull, float Worst)[_posed.Length - 1]; Parallel.For(0, each.Length, i => each[i] = In(parts, _posed[i + 1], _joints[i + 1]));
            return new(_places.Count, each.Average(e => e.Out), each.Max(e => e.Out), each.Average(e => e.Pull), each.Max(e => e.Worst),
                [.. each.Zip(_moves).GroupBy(x => x.Second, x => x.First.Out * 100.0).Select(g => new DressCheck.Shown(g.Key, g.Max(), g.Average()))]);
        }

        (float Out, float Pull, float Worst) In(IReadOnlyList<MeshData> parts, Matrix4x4[] posed, Vector3[][] joint)
        {
            var at = new Vector3[_fabric.Length]; for (int i = 0; i < at.Length; i++) at[i] = Now(parts[_fabric[i].Part], _fabric[i].V, posed);
            var near = Sort(at, joint); int n = 0;
            foreach (var p in _places)
            {
                var m = parts[p.Part]; var x = Now(m, p.A, posed) * p.Share.X + Now(m, p.B, posed) * p.Share.Y + Now(m, p.C, posed) * p.Share.Z; var q = On(x, joint[p.Side][p.Low], joint[p.Side][p.Low + 1]); float far = Vector3.Distance(q, x); if (far < 1e-3f) continue; var dir = (x - q) / far;
                var outmost = Outmost(at, near[p.Side][p.Low], joint[p.Side], p.Low, q, dir, out _, out _); if (outmost > far - Deep) continue;
                if (outmost != null || Vector3.Dot(at[_tris[p.Over]] * p.OverShare.X + at[_tris[p.Over + 1]] * p.OverShare.Y + at[_tris[p.Over + 2]] * p.OverShare.Z - x, dir) < -Deep) n++;
            }
            double sum = 0, more = 0; float worst = 0; foreach (var (a, b) in _edges) { float was = Vector3.Distance(_rest[a], _rest[b]), d = Vector3.Distance(at[a], at[b]) - was; sum += was; if (d > 0) more += d; worst = MathF.Max(worst, d); }
            return (n / (float)_places.Count, (float)(more / Math.Max(sum, 1e-6)), worst);
        }
    }
}
