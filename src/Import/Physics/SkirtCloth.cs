using System.Buffers.Binary;
using System.Numerics;
using OotModStudio.Import.Check;
using OotModStudio.Import.Swap;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Physics;

/// A skirt or dress of an import that moves: the player's own skirt cloth laid on its shape. His file simulates a skirt no
/// import draws; it keeps its particles, links and bones, so nothing about the file's layout or the actor pack changes, and
/// only places and lengths become the garment's:
///  * a particle is told by its direction from the hips and its row, and put at the same direction and share of the way down
///    the garment (<see cref="SkirtShape"/>);
///  * where the garment is open the links across do nothing, so its edges are free;
///  * each corner follows the two columns and two rows of bones about it. The bones rest where they are put, so the garment
///    rests exactly as it was drawn, and layers keep their distance;
///  * the numbers are those that keep a long dress on the player in hand (<see cref="PlayerDress"/>), not his short skirt's.
/// A tail has the back of the same cloth (<see cref="HairStrands"/>): then the skirt stays still.
public sealed class SkirtCloth
{
    /// How the cloth is held.
    /// <param name="Range">how far a point may leave the place its skin gives it: a share of the garment's length, and at most <paramref name="Most"/> (m)</param>
    /// <param name="Thigh">how far the skin goes with the thighs at the knees, in front; behind only <paramref name="Back"/> of that: there a leg swings away from the fabric</param>
    /// <param name="Split">how soon beside the middle the skin goes with one leg alone</param>
    /// <param name="Passes">how often a frame the links are gone over, with a look at the legs after each</param>
    public sealed record Hold(float Thigh = 0.6f, float Range = 0.12f, float Most = 0.08f, float Back = 0.4f, float Split = 2, int Passes = 10, float Damp = 0.95f, float Density = 5, float Link = 1);

    /// From the most cover for the legs to the least pull on the fabric. Which one a garment needs hangs on how wide it is: <see cref="Fit"/> measures.
    /// A short skirt's hem has to go with the thighs long before the knees (over 1), and some let a leg out behind unless they go with it there too.
    static readonly Hold[] Ladder = [.. new[] { 2.5f, 1.5f, 0.9f, 0.75f, 0.6f, 0.45f, 0.3f }.SelectMany(t => new[] { new Hold(t, Back: 1), new Hold(t) })];

    public required ClothesParts.Garment Garment { get; init; }
    public required IReadOnlyDictionary<string, Matrix4x4> Binds { get; init; }
    /// The bones the player's clips and helper-bone document must leave alone.
    public required IReadOnlyCollection<string> Still { get; init; }
    public Hold How { get; private set; } = new();
    /// What <see cref="Fit"/> measured with the hold it chose, move by move.
    public IReadOnlyList<ClothesCheck.Numbers> Measured { get; private set; } = [];
    public string Mesh => _old.Name;
    public string RomfsPath { get; private init; } = "";
    public SkirtShape Shape { get; private init; } = null!;
    byte[] _file = []; GameCloth.Mesh _old = null!; (float Turn, float Share)[] _at = []; Column[] _columns = []; Vector3[] _lift = [];

    /// A column of the cloth's bones that lies on fabric all the way: direction, and each bone's share of the way down.
    sealed record Column(float Turn, (float Share, string Bone)[] Bones);

    internal const string Tail = "the tail has the cloth", Chosen = "kept so by choice";

    /// The garment on the player's skirt; null when there is none, or nothing free to move it (<paramref name="why"/> then says so).
    public static SkirtCloth? Plan(Studio studio, ImportPlan plan, SkeletonMerge skeleton, HairStrands? hair, out string? why)
    {
        why = null; if (!ModelSwap.IsPlayer(plan.TargetName) || plan.Item != null || plan.Fitted.Whole) return null;
        var taken = hair?.Strands.SelectMany(s => s.Of.Keys).ToHashSet() ?? [];
        if (ClothesParts.Find(plan.Source, plan.Mapping, plan.Fitted.Meshes.Where(plan.Included).ToList(), plan.Target, skeleton, taken) is not { } garment) return null;
        if (plan.SkirtStill) { why = Chosen; return null; }
        if (LowDetail.Why(plan) is { } coarse) { why = coarse; return null; }
        string path = ClothTransplant.RomfsPath(plan.RomfsPath); if (studio.Vanilla?.Read(path) is not { } raw) { why = "no cloth file"; return null; }
        var bytes = studio.Game.Decompress(raw, path); var cloth = new ClothFile(bytes);
        if (new GameCloth(cloth).Meshes.FirstOrDefault(m => m.Name.EndsWith("Skirt", StringComparison.Ordinal)) is not { } old) { why = "no skirt cloth"; return null; }
        if (hair?.Taken.Any(t => t.Mesh == old.Name) == true) { why = Tail; return null; }
        if (ClothSkin.Read(cloth, cloth.Meshes.First(m => m.Name == old.Name)) == null) { why = "a skin this app can't write"; return null; }

        Vector3 At(string b) => skeleton.Index(b) is >= 0 and var i ? skeleton.Bones[i].BindWorld.Translation : default; var middle = (At("Leg_1_L") + At("Leg_1_R")) / 2;
        var fabric = SkirtShape.Spread(HairStrands.Pairs(plan.Source, plan.Fitted.Meshes).Where(p => plan.Included(p.Fit)).Select(p => (p.Fit, (Func<int, bool>)(v => Of(p.Src, v, garment.Bones) > 0.5f))), 0.015f);
        if (fabric.Count < 50) { why = "too little fabric"; return null; }
        var shape = new SkirtShape(fabric, middle); if (shape.Length < 0.06f) { why = "too short"; return null; }

        // his skirt, point by point: its direction from the hips and its row
        var his = plan.Target; var hipsWere = (his.Bones[his.Bone("Leg_1_L")].BindWorld.Translation + his.Bones[his.Bone("Leg_1_R")].BindWorld.Translation) / 2; var ring = old.Rest.Where((_, i) => old.Fixed[i]).ToList(); var was = new Vector3(hipsWere.X, 0, (ring.Min(p => p.Z) + ring.Max(p => p.Z)) / 2);
        var row = Rows(old); int last = row.Max(); var at = new (float Turn, float Share)[old.Rest.Length]; float Dir(Vector3 p) { float t = MathF.Atan2(p.X - was.X, p.Z - was.Z); return t < 0 ? t + MathF.Tau : t; }
        for (int i = 0; i < at.Length; i++)
        {
            float turn = Dir(old.Rest[i]); int inRow = row.Count(r => r == row[i]);
            // the point nearest an opening goes to its edge: the fabric ends there
            if (shape.Open(turn) && shape.Nearest(turn) is var edge && MathF.Abs(SkirtShape.Apart(turn, edge)) <= 0.51f * MathF.Tau / inRow) turn = edge;
            at[i] = (turn, row[i] / (float)last);
        }
        var columns = new Dictionary<int, List<(float Turn, float Share, string Bone, bool Free)>>(); var driven = old.BoneTriangles.Select(b => b.Bone).ToHashSet(StringComparer.Ordinal);
        foreach (var (bone, a, b, c) in old.BoneTriangles)
        {
            if (his.Bone(bone) is not (>= 0 and var i)) continue; int first = i; while (his.Bones[first].Parent is >= 0 and var up && driven.Contains(his.Bones[up].Name)) first = up;
            var (u, v, w) = Weights(his.Bones[i].BindWorld.Translation, old.Rest[a], old.Rest[b], old.Rest[c]);
            float turn = at[a].Turn + v * SkirtShape.Apart(at[a].Turn, at[b].Turn) + w * SkirtShape.Apart(at[a].Turn, at[c].Turn);
            bool free = shape.Open(at[a].Turn) || shape.Open(at[b].Turn) || shape.Open(at[c].Turn) || shape.Parted(at[a].Turn, at[b].Turn) || shape.Parted(at[b].Turn, at[c].Turn) || shape.Parted(at[a].Turn, at[c].Turn);
            if (!columns.TryGetValue(first, out var list)) columns[first] = list = []; list.Add(((turn + MathF.Tau) % MathF.Tau, u * at[a].Share + v * at[b].Share + w * at[c].Share, bone, free));
        }
        var usable = columns.Values.Where(l => l.All(x => !x.Free)).Select(l => new Column(Mean(l.Select(x => x.Turn)), [.. l.OrderBy(x => x.Share).Select(x => (x.Share, x.Bone))])).OrderBy(c => c.Turn).ToArray();
        if (usable.Length < 3) { why = "too narrow for the cloth"; return null; }
        var binds = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        foreach (var (turn, share, bone, _) in columns.Values.SelectMany(l => l)) { var m = his.Bones[his.Bone(bone)].BindWorld; m.Translation = shape.Point(turn, share); binds[bone] = m; }
        return new() { Garment = garment, Binds = binds, Still = HairStrands.StillOf(his, binds.Keys), RomfsPath = path, Shape = shape, _file = bytes, _old = old, _at = at, _columns = usable };
    }

    static float Mean(IEnumerable<float> turns) { float s = 0, c = 0; foreach (float t in turns) { s += MathF.Sin(t); c += MathF.Cos(t); } float r = MathF.Atan2(s, c); return r < 0 ? r + MathF.Tau : r; }

    /// How many links each point is from a fixed one.
    static int[] Rows(GameCloth.Mesh m)
    {
        var row = m.Fixed.Select(f => f ? 0 : int.MaxValue).ToArray();
        for (bool again = true; again;) { again = false; for (int t = 0; t + 2 < m.Triangles.Length; t += 3) { int least = Math.Min(row[m.Triangles[t]], Math.Min(row[m.Triangles[t + 1]], row[m.Triangles[t + 2]])); if (least == int.MaxValue) continue; for (int k = 0; k < 3; k++) if (row[m.Triangles[t + k]] > least + 1) { row[m.Triangles[t + k]] = least + 1; again = true; } } }
        int far = row.Where(r => r != int.MaxValue).Max(); return [.. row.Select(r => Math.Min(r, far))];
    }

    static (float U, float V, float W) Weights(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 x = b - a, y = c - a, q = p - a; float xx = x.LengthSquared(), xy = Vector3.Dot(x, y), yy = y.LengthSquared(), d = xx * yy - xy * xy; if (d < 1e-14f) return (1, 0, 0);
        float v = Math.Clamp((yy * Vector3.Dot(q, x) - xy * Vector3.Dot(q, y)) / d, 0, 1), w = Math.Clamp((xx * Vector3.Dot(q, y) - xy * Vector3.Dot(q, x)) / d, 0, 1); if (v + w > 1) (v, w) = (v / (v + w), w / (v + w)); return (1 - v - w, v, w);
    }

    static float Of(MeshData m, int v, HashSet<int> bones) { const int K = MeshData.MaxInfluences; float s = 0; for (int k = 0; k < K; k++) if (m.Weights[v * K + k] > 0 && bones.Contains(m.BoneIndices[v * K + k])) s += m.Weights[v * K + k]; return MathF.Min(s, 1); }

    /// The parts with the garment's weights on the cloth's bones; what a corner has on the body stays there.
    public List<MeshData> Weigh(IReadOnlyList<MeshData> parts, SourceModel src, SkeletonMerge skeleton, out int corners)
    {
        const int K = MeshData.MaxInfluences; corners = 0; var res = new List<MeshData>(); var mix = new Dictionary<int, float>(); void Add(int b, float w) { if (w > 0 && b >= 0) mix[b] = mix.GetValueOrDefault(b) + w; }
        foreach (var f in parts)
        {
            var s = src.Meshes.FirstOrDefault(m => m.Name == f.Name && m.VertexCount == f.VertexCount && m.BoneIndices.Length == m.VertexCount * K); if (s == null || f.BoneIndices.Length != f.VertexCount * K) { res.Add(f); continue; }
            int[]? bi = null; float[]? bw = null;
            for (int v = 0; v < f.VertexCount; v++)
            {
                float mine = Of(s, v, Garment.Bones); if (mine <= 0.01f) continue; mix.Clear(); var p = f.Positions[v]; float rest = 1 - mine;
                foreach (var (column, part) in Beside(Shape.Turn(p))) rest += Down(column, Shape.Along(p), mine * part, (b, w) => Add(skeleton.Index(b), w));
                for (int k = 0; k < K; k++) if (f.Weights[v * K + k] is > 0 and var w) Add(f.BoneIndices[v * K + k], w * rest);
                var top = mix.Where(x => x.Value > 1e-3f).OrderByDescending(x => x.Value).Take(K).ToList(); float sum = top.Sum(x => x.Value); if (sum <= 0) continue;
                bi ??= (int[])f.BoneIndices.Clone(); bw ??= (float[])f.Weights.Clone(); corners++;
                for (int k = 0; k < K; k++) { bi[v * K + k] = k < top.Count ? top[k].Key : 0; bw[v * K + k] = k < top.Count ? top[k].Value / sum : 0; }
            }
            res.Add(bi == null ? f : Build.BuiltModel.WithWeights(f, bi, bw!));
        }
        return res;
    }

    /// The columns to the two sides of a direction with their shares; one alone where the garment is open between them.
    IEnumerable<(Column Column, float Part)> Beside(float turn)
    {
        turn = Shape.Nearest(turn); int n = _columns.Length, r = Array.FindIndex(_columns, c => c.Turn > turn); if (r < 0) r = 0; var (left, right) = (_columns[(r + n - 1) % n], _columns[r]);
        float a = MathF.Abs(SkirtShape.Apart(left.Turn, turn)), b = MathF.Abs(SkirtShape.Apart(turn, right.Turn)); bool l = !Shape.Parted(left.Turn, turn), d = !Shape.Parted(turn, right.Turn);
        if (l && d) { float x = a / MathF.Max(a + b, 1e-4f); return [(left, 1 - x), (right, x)]; }
        return [(l || !d && a < b ? left : right, 1)];
    }

    /// A share of a corner's weight down one column; returns what stays with the body, over the column's first bone.
    static float Down(Column c, float share, float weight, Action<string, float> add)
    {
        int i = Array.FindLastIndex(c.Bones, b => b.Share <= share);
        if (i < 0) { float t = Math.Clamp(share / MathF.Max(c.Bones[0].Share, 1e-3f), 0, 1); add(c.Bones[0].Bone, weight * t); return weight * (1 - t); }
        if (i == c.Bones.Length - 1) { add(c.Bones[i].Bone, weight); return 0; }
        float u = (share - c.Bones[i].Share) / MathF.Max(c.Bones[i + 1].Share - c.Bones[i].Share, 1e-4f); add(c.Bones[i].Bone, weight * (1 - u)); add(c.Bones[i + 1].Bone, weight * u); return 0;
    }

    /// The bones of a saved import's skirt, from its mod's cloth file; none when the skirt in it is the player's own. The file says it
    /// itself: only this looks at the legs more than once a frame (<see cref="More"/>).
    public static List<string> BonesOf(byte[]? cloth) =>
        cloth == null ? [] : [.. new GameCloth(cloth).Meshes.Where(m => m.Name.EndsWith("Skirt", StringComparison.Ordinal) && m.Execution.Count(p => p == GameCloth.Pass.Collide) > 1).SelectMany(m => m.BoneTriangles.Select(b => b.Bone)).Distinct()];

    /// What the import screen says about a model's skirt. <param name="Why">what keeps it still, for the log; null when it moves or the user keeps it so</param>
    public sealed record News(bool Moves, bool Asked, bool ForTail, string? Why)
    {
        public string Text => Moves ? "This model's skirt moves." : Asked ? "This model's skirt stays still." : ForTail ? "This model's skirt stays still, because its tail moves." : "This model's skirt stays still, because it wouldn't move well.";
    }

    // ------------------------------------------------------------------ the cloth file

    /// The cloth file with the skirt on the garment. <paramref name="hair"/>: the file as the model's hair left it (null: the player's own).
    public byte[] Write(SkeletonMerge skeleton, byte[]? hair = null)
    {
        var c = new ClothFile(hair ?? _file); var t = c.Tag; var mesh = c.Meshes.First(m => m.Name == Mesh); var sk = mesh.Skeleton!; var old = new GameCloth(c).Meshes.First(m => m.Name == Mesh); var was = c.PoseWorld(sk);
        var bind = skeleton.Bones.GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First().BindWorld, StringComparer.Ordinal); Matrix4x4 Now(int i) => bind.TryGetValue(sk.Bones[i].Name, out var w) ? w : was[i];
        var rest = _at.Select(x => Shape.Point(x.Turn, x.Share)).ToArray(); int At(ClothFile.Obj o, string f) => o.Offset + c.Fld(o, f).Offset;

        var deform = c.ItemObj(mesh.Operators.First(o => o.Class == "hclSimpleMeshBoneDeformOperator").Item); var (local, nl, _) = c.Arr(deform, "localBoneTransforms");
        for (int i = 0; i < nl && i < old.BoneTriangles.Count; i++) { var (bone, p, q, r) = old.BoneTriangles[i]; if (Matrix4x4.Invert(HairStrands.Triangle(rest[p], rest[q], rest[r]), out var it)) c.SetMatrix(c.Elem(local, i).Offset, Now(sk.Index(bone)) * it); }
        var sim = c.ItemObj(mesh.SimCloths[0]); var (poses, np, _) = c.Arr(sim, "simClothPoses");
        for (int i = 0; i < np; i++) { var (pos, n, _) = c.Arr(c.ItemObj(t.SlotItem(c.Elem(poses, i).Offset)), "positions"); for (int k = 0; k < n && k < rest.Length; k++) c.SetV4(c.Elem(pos, k).Offset, new Vector4(rest[k], c.F32(c.Elem(pos, k).Offset + 12))); }
        foreach (var list in new[] { "staticConstraintSets", "antiPinchConstraintSets" }) { var (sets, ns, _) = c.Arr(sim, list); for (int i = 0; i < ns; i++) HairStrands.Set(c, c.ItemObj(t.SlotItem(c.Elem(sets, i).Offset)), old.Rest, rest, _ => 1); }

        float Free(int p) => old.Fixed[p] ? 0 : old.InvMass[p];
        for (int k = 0; k < old.Links.Count; k++)
        {
            var l = old.Links[k]; float w = Free(l.A) + Free(l.B); if (w <= 0) continue;
            c.SetF32(old.LinkStiffnessOffsets[k], Shape.Parted(_at[l.A].Turn, _at[l.B].Turn) ? 0 : MathF.Max(l.Stiffness, How.Link / w));
        }
        foreach (var l in old.Locals) { if (old.Fixed[l.Particle]) continue; c.SetF32(l.MaxOffset, Room(_at[l.Particle].Share)); if (l.StiffnessOffset >= 0) c.SetF32(l.StiffnessOffset, 1); }
        foreach (int o in old.SetStiffnessOffsets) c.SetF32(o, 1);
        c.SetF32(old.DampingOffset, MathF.Max(old.Damping, How.Damp)); if (old.SurfaceDensityOffset >= 0) c.SetF32(old.SurfaceDensityOffset, MathF.Max(old.SurfaceDensity, How.Density));

        More(c, mesh, How.Passes);
        Bodies(c, sim, sk, old, old.Colliders, Now, rest);
        Skin(c, mesh, skeleton, old, Now, rest);
        for (int i = 0; i < sk.Bones.Count; i++)
        {
            var b = sk.Bones[i]; SkeletonMerge.Decompose(b.Parent >= 0 && Matrix4x4.Invert(Now(b.Parent), out var ip) ? Now(i) * ip : Now(i), out var s, out var r, out var tr);
            c.SetV4(b.Pose, new Vector4(tr, c.F32(b.Pose + 12))); c.SetV4(b.Pose + 16, new Vector4(r.X, r.Y, r.Z, r.W)); c.SetV4(b.Pose + 32, new Vector4(s, c.F32(b.Pose + 44)));
        }
        return c.Write();
    }

    /// Goes over the links this many times a frame and looks at the legs after each. His skirt goes over them twice, then lets a leg push
    /// one point out from between its neighbours: on a long garment that is a crease three times as wide as drawn. In turns, the push
    /// spreads to the sides. (The game's files go over the links up to three times; none looks at the body more than once.)
    static void More(ClothFile c, ClothFile.Mesh mesh, int passes)
    {
        foreach (var (item, cls) in mesh.Operators.Where(o => o.Class == "hclSimulateOperator").ToList())
        {
            var (configs, n, _) = c.Arr(c.ItemObj(item), "simulateOpConfigs"); if (n == 0) continue; var (order, k, _) = c.Arr(c.Elem(configs, 0), "constraintExecution");
            var sets = Enumerable.Range(0, k).Select(i => BinaryPrimitives.ReadInt32LittleEndian(c.Tag.Data.AsSpan(c.Elem(order, i).Offset))).ToList();
            // the entry that comes twice is the links'
            int links = sets.FindIndex(x => x >= 0 && sets.Count(y => y == x) > 1); if (links < 0) continue; int more = passes - sets.Count(x => x == sets[links]); if (more <= 0) continue;
            sets.InsertRange(links, Enumerable.Repeat(new[] { sets[links], -1 }, more).SelectMany(x => x)); var bytes = new byte[sets.Count * 4]; for (int i = 0; i < sets.Count; i++) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4 * i), sets[i]);
            c.Tag.ReplaceItem(order, bytes, sets.Count);
        }
    }

    /// Each point as thick as the cloth is coarse, and never pushed at rest by a shape of the body: it would stand off from where it was drawn.
    static void Bodies(ClothFile c, ClothFile.Obj sim, ClothFile.Skeleton sk, GameCloth.Mesh old, List<GameCloth.Collider> shapes, Func<int, Matrix4x4> now, Vector3[] rest)
    {
        var t = c.Tag; var (data, n, _) = c.Arr(sim, "particleDatas"); var (masks, nm, _) = c.Arr(sim, "staticCollisionMasks"); float gap = old.Links.Average(l => Vector3.Distance(rest[l.A], rest[l.B])), ball = Math.Clamp(0.4f * gap, 0.012f, 0.03f);
        for (int p = 0; p < n && p < rest.Length; p++)
        {
            var e = c.Elem(data, p); float r = ball; uint mask = p < nm ? BinaryPrimitives.ReadUInt32LittleEndian(t.Data.AsSpan(c.Elem(masks, p).Offset)) : 0;
            foreach (var col in shapes)
            {
                if (col.Index >= 32 || (mask >> col.Index & 1) == 0 || sk.Index(col.Bone) is not (>= 0 and var b)) continue; var w = col.Offset * now(b);
                if (col.Name.Contains("Saddle", StringComparison.Ordinal)) { mask &= ~(1u << col.Index); continue; }
                float room = HairStrands.ToSegment(rest[p], Vector3.Transform(col.Start, w), Vector3.Transform(col.End, w)) - col.Radius; if (room >= r) continue;
                if (room > 0.004f) r = room; else mask &= ~(1u << col.Index);
            }
            c.SetF32(e.Offset + c.Fld(e, "radius").Offset, r); if (p < nm) BinaryPrimitives.WriteUInt32LittleEndian(t.Data.AsSpan(c.Elem(masks, p).Offset), mask);
        }
        if (c.Has(sim, "maxParticleRadius")) c.SetF32(sim.Offset + c.Fld(sim, "maxParticleRadius").Offset, ball);
    }

    /// The hold that shows the least of the legs among those that keep to the game's own measure (<see cref="ClothesCheck.Why"/>).
    /// Says why when none does: then the garment must stay still.
    /// <param name="skeleton">the built skeleton with the bones at <see cref="Binds"/></param><param name="parts">the parts as <see cref="Weigh"/> made them</param>
    public string? Fit(Studio studio, string player, PreviewModel skeleton, SkeletonMerge merge, IReadOnlyList<MeshData> parts, byte[]? hair, IReadOnlyCollection<string> still)
    {
        if (player != "Player_Adult") return "it is measured for adult Link only";
        byte[]? Game(string p) => studio.Vanilla?.Read(p) is { } raw ? studio.Game.Decompress(raw, p) : null;
        var clips = ClothesCheck.Clips(player, Game); if (clips.Count < 4) return "the player's moves weren't found";
        var moves = ClothesCheck.Moves.Select(m => (Move: m, Frames: ClothesCheck.Drive(skeleton, clips, m, still))).ToList(); var legs = ClothesCheck.Legs(_file); var tried = new (SkirtCloth Cloth, string? Why)[Ladder.Length];
        Parallel.For(0, Ladder.Length, i =>
        {
            var one = (SkirtCloth)MemberwiseClone(); one.How = Ladder[i]; one.Settle(skeleton, merge, hair);
            var mesh = new GameCloth(one.Write(merge, hair)).Meshes.First(m => m.Name == Mesh); var drawn = ClothesCheck.Of(parts, skeleton, mesh); if (drawn.At.Length == 0) { tried[i] = (one, "nothing of it hangs"); return; }
            var cover = ClothesCheck.CoverOf(skeleton, parts, mesh, drawn); var got = new List<ClothesCheck.Numbers>(); one.Measured = got;
            var why = ClothesCheck.Why(ClothesCheck.AtRest(skeleton, mesh, drawn).Most, []);
            // one move over the bar is enough to pass a hold over
            foreach (var (move, frames) in moves) { if (why != null) break; got.Add(ClothesCheck.Measure(skeleton, mesh, drawn, legs, move, frames, cover)); why = ClothesCheck.Why(0, got); }
            tried[i] = (one, why);
        });
        var good = tried.Where(t => t.Why == null).OrderBy(t => t.Cloth.Measured.Sum(n => n.Shows)).ToList(); var best = good.Count > 0 ? good[0] : tried.OrderByDescending(t => t.Cloth.Measured.Count).ThenBy(t => ClothesCheck.Over(t.Cloth.Measured)).First();
        (How, _lift, Measured) = (best.Cloth.How, best.Cloth._lift, best.Cloth.Measured); return best.Why;
    }

    /// Nearer than this the skin's place counts as the point's own (<see cref="ClothSkin.Particles"/>), and what is held there can't be told from it.
    const float Least = 0.004f;

    /// How far a point may leave where its skin holds it: less near the waist.
    float Room(float share) => MathF.Min(How.Most, MathF.Max(0.02f, How.Range * Shape.Length)) * MathF.Min(1, 2 * share);

    /// Where the skin must hold each point so that it rests where the garment was drawn: its weight takes it to the edge of its room,
    /// and which way depends on all that holds it. Found by letting it hang and moving what holds it by what it is off, a few times over.
    public void Settle(PreviewModel skeleton, SkeletonMerge merge, byte[]? hair)
    {
        // held from right above by all its room, a point hangs where it was drawn, with nothing pulled or pushed: start there
        _lift = [.. _at.Select((x, i) => _old.Fixed[i] ? default : new Vector3(0, MathF.Max(Least, Room(x.Share)), 0))];
        var mesh = new GameCloth(Write(merge, hair)).Meshes.First(m => m.Name == Mesh); if (mesh.SkinRest is not { } held) return;
        var world = skeleton.World(Pose.Bind(skeleton));
        for (int round = 0; round < 8; round++)
        {
            var sim = new GameCloth.Sim(skeleton, mesh) { FileOrder = true, Planes = true }; for (int k = 0; k < 90; k++) sim.Step(world, 1 / 30f);
            for (int p = 0; p < _lift.Length; p++)
            {
                if (mesh.Fixed[p] || held[p] == null) continue; var to = _lift[p] + 0.7f * (mesh.Rest[p] - sim.P[p]); float most = MathF.Max(Least, Room(_at[p].Share)); if (to.Length() > most) to *= most / to.Length();
                _lift[p] = to.Length() < Least ? new(0, Least, 0) : to; held[p] = mesh.Rest[p] + _lift[p];
            }
        }
    }

    /// Where the skin holds each point: at the waist by the hips, further down with the thigh it is by, in the middle with both.
    void Skin(ClothFile c, ClothFile.Mesh mesh, SkeletonMerge skeleton, GameCloth.Mesh old, Func<int, Matrix4x4> now, Vector3[] rest)
    {
        var skin = ClothSkin.Read(c, mesh)!; var sk = mesh.Skeleton!; var toModel = skin.SkinToModel(c); var particle = skin.Particles(c, old.Rest); Vector3 At(string b) => skeleton.Bones[skeleton.Index(b)].BindWorld.Translation;
        float hips = (At("Leg_1_L").Y + At("Leg_1_R").Y) / 2, knees = (At("Leg_2_L").Y + At("Leg_2_R").Y) / 2;
        string[] on = ["Waist", "Leg_1_L", "Leg_1_R"]; var sub = on.Select(b => skin.SubsetOf(c, b)).ToArray();
        foreach (var (i, v) in skin.Vertices)
        {
            var x = Vector3.Transform(ClothSkin.Unpack(v.Packed), toModel); int p = particle.TryGetValue(i, out int q) ? q : Enumerable.Range(0, rest.Length).MinBy(k => Vector3.DistanceSquared(old.Rest[k], x));
            ClothSkin.Pack(rest[p] + (_lift.Length > p ? _lift[p] : default)).CopyTo(v.Packed, 0); float turn = _at[p].Turn, with = old.Fixed[p] ? 0 : MathF.Min(0.95f, How.Thigh * Math.Clamp((hips - rest[p].Y) / (hips - knees), 0, 1)) * float.Lerp(How.Back, 1, (1 + MathF.Cos(turn)) / 2), left = Math.Clamp(0.5f + MathF.Sin(turn) * How.Split / 2, 0, 1);
            int l = (int)MathF.Round(255 * with * left), r = (int)MathF.Round(255 * with * (1 - left)); v.Influences = [.. new[] { (sub[0], 255 - l - r), (sub[1], l), (sub[2], r) }.Where(y => y.Item2 > 0)];
        }
        var op = c.ItemObj(skin.Operator); var (from, _, _) = c.Arr(op, "boneFromSkinMeshTransforms");
        for (int k = 0; k < skin.Subset.Count; k++) c.SetMatrix(c.Elem(from, k).Offset, Matrix4x4.Invert(now(skin.Subset[k]), out var inv) ? inv : Matrix4x4.Identity);
        skin.Write(c); foreach (var b in on) ClothCollidables.MarkRead(c, mesh, sk.Index(b), "hclObjectSpaceSkinPOperator");
    }
}
