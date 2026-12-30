using System.Numerics;
using OotModStudio.Import.Physics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// Cloth bands and tails a file stores as a straight, level row of bones, because its own game hangs them when it runs.
/// Here nothing would, and they'd stand out from the body like a pole. And the other way round: a tail that is drawn falling
/// straight down lies along the legs, where a real one is carried a little way off them. Told by bones, shape and weights,
/// never by a name, but for one: hair laid out level looks like an antenna, so on the head it must be drawn or named as hair.
public static class HangingParts
{
    public enum Look { Nothing, Unsure, Sure }

    /// A row of bones that draws something of its own, with what tells it from a horn, a wing or a sleeve. Lengths are
    /// shares of the body's height, angles are degrees.
    /// <param name="Bones">from the body outward, one after the other</param>
    /// <param name="Line">their places in the file, and where the row's corners end</param>
    /// <param name="On">the game's joint it hangs from</param>
    /// <param name="Bent">the most its joints lie off the straight line, as a share of its length</param>
    /// <param name="Slope">over the horizon; below 0 it goes down</param>
    /// <param name="Aside">how far its first bone is from the body's middle</param>
    /// <param name="Back">1 straight back, 0 sideways, -1 forward</param>
    /// <param name="Out">how far it reaches past the body</param>
    /// <param name="Flat">0 round, 1 a sheet, whichever way it is turned</param>
    /// <param name="Shape">as a tail's; in the file's units</param>
    public sealed record Row(string Name, int[] Bones, Vector3[] Line, string On, float Length, float Bent, float Slope, float Aside, float Back, float Out, float At, float Flat, TailShape Shape, float Height)
    {
        /// Cloth is flat: a tail is about as thick as it is wide.
        public bool Cloth => Flat > 0.6f && !Hair;
        public bool OnArm => Limb(On);
        public bool OnHead => On is "Head" or "Neck";
        /// On the head, and drawn with the hair's material or named for hair.
        public bool Hair { get; init; }
        /// Laid out by a tool: all its bones on one line, that line level.
        public bool Level => Bones.Length >= 4 && Bent < 0.03f && MathF.Abs(Slope) < 5 && Length > 0.25f;
        /// And straight back.
        public bool Rod => Level && Back > 0.98f;
        /// The file's bones of the arms: they lie stretched out in many files, and hair at the side of the head falls past them.
        public IReadOnlySet<int> Arms { get; init; } = new HashSet<int>();
        /// How far the shoulders reach to a side, from the body's middle.
        public float Broad { get; init; }
        /// The middle of the hips.
        public Vector3 Middle { get; init; }
        /// Straight behind the body.
        public Vector3 Behind { get; init; }
        /// How far behind the middle of the hips it starts.
        public float Rear { get; init; }
        /// How much of its outer half follows this row alone, 0 to 1: a sash does, a skirt's panel is sewn to the next one.
        public float Alone { get; init; }
        /// The way the arm it hangs on goes, to the hand.
        public Vector3 Arm { get; init; }
        /// A tail that falls from the hips closer to straight down than one is carried (<see cref="HangingPose.Carried"/>). It is
        /// round and closed where the panels of a skirt or a coat are flat or open.
        public bool Falls => Flat < 0.45f && Shape.Loose < 0.3f && On == "Waist" && Aside < 0.02f && Rear > 0 && Bones.Length >= 4 && Length > 0.25f && Slope < HangingPose.Carried + 3 - 90;
        /// A band on a sleeve that goes the arm's way, a little off it: it hangs when the arm does, once it lies along it.
        public bool AlongArm => Arm != default && Vector3.Dot(Vector3.Normalize(Line[^1] - Line[0]), Arm) > 0.6f;
        /// A long flat band with both edges free that is stretched out like a board, on its own game's way to falling: a sash's
        /// end, a cape, a sleeve's ribbon. A wing stands off the back to a side, a skirt's panels are sewn together.
        public bool Spread => Flat > 0.8f && Alone > 0.8f && Bent < 0.1f && Bones.Length >= 3 && Out > 0.3f && Slope is > -65 and < 45 && Shape.Slim < Thin
            && (On.StartsWith("Arm_1", StringComparison.Ordinal) || !Limb(On) && On is not ("" or "Head" or "Neck") && (Back > 0.7f || Slope < -30));
    }

    /// Shorter than this it isn't seen to stand out, thicker than this it couldn't hang.
    const float Long = 0.18f, Thin = 0.12f;

    /// What a row is. A row its own game hangs is laid out by a tool: all bones on one line, that line level and straight
    /// back. What is drawn as it should look has a curve or a slope, or points to a side as a wing or a sleeve does.
    public static Look Judge(Row r)
    {
        // as thin as a cord it may be one: a sash's end, a strap
        if (r.Falls && r.Shape.Slim < Thin) return r.Shape.Slim > 0.04f ? Look.Sure : Look.Unsure;
        if (r.Spread) return Look.Sure;
        if (r.Bones.Length < 2 || r.Length < Long || r.Shape.Slim > Thin || MathF.Abs(r.Slope) > 20 || r.Out < 0.5f * Long || r.On == "") return Look.Nothing;
        // horns, ears, quills and antennae grow as they are drawn: with a slope, a curve or thick. What is a rod and not said to be hair is only asked about
        // (hair may also be tied at the sides, and lie out to there or aslant)
        if (r.OnHead) return r.Hair && r.Level && r.Back > -0.3f ? Look.Sure : r.Rod ? Look.Unsure : Look.Nothing;
        // hair falls and a board stands, as they are drawn
        if (!r.Cloth && TailMove.Of(r.Shape, r.Height).Kind is TailKind.Hair or TailKind.Stiff) return Look.Nothing;
        // from the lower arm or a leg it could be held, or stand off a boot; the upper arm carries sleeves and their bands
        bool far = Limb(r.On) && !r.On.StartsWith("Arm_1", StringComparison.Ordinal) && !r.On.StartsWith("Clavicle", StringComparison.Ordinal);
        if (!far && r.Rod) return Look.Sure;
        return !far && r.Bones.Length >= 3 && r.Bent < 0.05f && r.Back > 0.7f ? Look.Unsure : Look.Nothing;
    }

    /// The rows of a model that stand out, and whether they were hung.
    public sealed record Found(IReadOnlyList<Row> Rows, bool Sure, bool Hung)
    {
        /// The rows that were hung, with the lines they hang in: only the sure ones, unless it was asked for.
        public IReadOnlyList<Row> Down { get; init; } = [];
        /// What was asked for (<see cref="ImportSettings.Hang"/>).
        public bool? Asked { get; init; }
    }

    /// Looks for rows that stand out and hangs them. <paramref name="hang"/>: true all of them, false none, null those that are sure.
    /// Nothing found or nothing hung: <paramref name="src"/> comes back itself.
    /// <param name="gear">what the character carries on the back, which hair hangs clear of (<see cref="HangingPose.Gear"/>)</param>
    public static (SourceModel Model, Found? Found) Settle(SourceModel src, RigMapping map, PreviewModel target, bool? hang, (float Out, float Top) gear = default)
    {
        var rows = Rows(src, map, target).Where(r => Judge(r) != Look.Nothing).ToList(); if (rows.Count == 0) return (src, null);
        var down = hang == false ? [] : hang == true ? rows : rows.Where(r => Judge(r) == Look.Sure).ToList(); bool sure = rows.Any(r => Judge(r) == Look.Sure);
        return down.Count == 0 ? (src, new(rows, sure, false) { Asked = hang }) : (HangingPose.Hung(src, down, out var lies, gear), new(rows, sure, true) { Down = lies, Asked = hang });
    }

    /// What was found, in a sentence.
    public static string Text(Found f) => f.Rows switch
    {
        [{ Falls: true }] => "This model has a tail that hangs straight down.",
        [{ OnHead: true }] => "This model has parts that stick straight out.",
        [{ Cloth: true }] => "This model has a cloth band that sticks straight out.",
        [_] => "This model has a tail that sticks straight out.",
        _ => "This model has parts that stick straight out.",
    };

    static bool Limb(string joint) => joint.StartsWith("Arm", StringComparison.Ordinal) || joint.StartsWith("Leg", StringComparison.Ordinal) || joint.StartsWith("Clavicle", StringComparison.Ordinal)
        || joint.StartsWith("Wrist", StringComparison.Ordinal) || joint.StartsWith("Ankle", StringComparison.Ordinal) || joint.StartsWith("Toe", StringComparison.Ordinal) || joint.StartsWith("Finger", StringComparison.Ordinal) || joint.StartsWith("Thumb", StringComparison.Ordinal);

    /// Every row of bones of a model with a body, whatever it is.
    public static List<Row> Rows(SourceModel src, RigMapping map, PreviewModel target)
    {
        const int K = MeshData.MaxInfluences; int n = src.Bones.Count; var res = new List<Row>();
        int At(string g) => target.Bone(g) is >= 0 and var t ? Array.IndexOf(map.SourceToTarget, t) : -1;
        int legL = At("Leg_1_L"), legR = At("Leg_1_R"), head = At("Head");
        if (n == 0 || src.AutoRigged || src.FromN64 || legL < 0 || legR < 0 || head < 0) return res;
        Vector3 P(int b) => src.Bones[b].BindWorld.Translation;
        var side = P(legL) - P(legR); side.Y = 0; if (side.Length() < 1e-6f) return res; side = Vector3.Normalize(side); var back = Vector3.Cross(Vector3.UnitY, side);   // the left is at +X, the front at +Z
        var kids = Enumerable.Range(0, n).ToLookup(i => src.Bones[i].Parent); var own = new float[n]; float floor = float.MaxValue;
        foreach (var m in src.Meshes.Where(m => m.BoneIndices.Length == m.VertexCount * K && src.WhyLeftOut(src.ObjectOf(m.Name)) == null))
            for (int v = 0; v < m.VertexCount; v++) { floor = MathF.Min(floor, m.Positions[v].Y); for (int k = 0; k < K; k++) if (m.Weights[v * K + k] is > 0 and var w && m.BoneIndices[v * K + k] is >= 0 and var b && b < n) own[b] += w; }
        float height = (P(head).Y - floor) * 1.15f; if (!(height > 0)) return res;
        var held = new float?[n]; float Held(int b) { if (held[b] is { } h) return h; held[b] = 0; return (held[b] = own[b] + kids[b].Sum(Held)).Value; }
        bool Free(int b) => map.SourceToTarget[b] < 0 && Held(b) > 0 && !Carries(b);
        var carries = new bool?[n]; bool Carries(int b) { if (carries[b] is { } c) return c; carries[b] = false; return (carries[b] = map.SourceToTarget[b] >= 0 || kids[b].Any(Carries)).Value; }
        string On(int b) { for (int c = 0; b >= 0 && c++ <= n; b = src.Bones[b].Parent) if (map.SourceToTarget[b] is >= 0 and var t) return target.Bones[t].Name; return ""; }
        bool OnArm(string j) => new[] { "Arm", "Wrist", "Finger", "Thumb" }.Any(w => j.StartsWith(w, StringComparison.Ordinal)); var arms = Enumerable.Range(0, n).Where(b => OnArm(On(b))).ToHashSet();
        // the next bone of a row: the only one that draws anything, or the one that has nearly all of it (a fin or a ring beside it)
        int Next(int b) { var live = kids[b].Where(Free).OrderByDescending(Held).ToList(); return live.Count > 0 && Held(live[0]) >= 0.8f * live.Sum(Held) ? live[0] : -1; }
        for (int top = 0; top < n; top++)
        {
            if (!Free(top) || src.Bones[top].Parent is >= 0 and var up && Free(up) && Next(up) == top) continue;
            var row = new List<int>(); for (int b = top; b >= 0 && row.Count < 64; b = Next(b)) row.Add(b);
            while (row.Count > 0 && own[row[0]] <= 0) row.RemoveAt(0);          // a holder bone
            if (row.Count < 2) continue;
            var mine = new bool[n]; void Mark(int b) { if (mine[b] || map.SourceToTarget[b] >= 0) return; mine[b] = true; foreach (int k in kids[b]) Mark(k); } Mark(row[0]);
            var root = P(row[0]); var tips = new List<Vector3>(); float reach = 0; var reached = new List<(float Far, bool Alone)>();
            foreach (var m in src.Meshes.Where(m => m.BoneIndices.Length == m.VertexCount * K))
                for (int v = 0; v < m.VertexCount; v++)
                {
                    float w = 0; for (int k = 0; k < K; k++) if (m.Weights[v * K + k] is > 0 and var x && m.BoneIndices[v * K + k] is >= 0 and var b && b < n && mine[b]) w += x;
                    if (w > 0.5f) { tips.Add(m.Positions[v]); reach = MathF.Max(reach, Vector3.Distance(m.Positions[v], root)); }
                    if (w > 0.05f) reached.Add((Vector3.Distance(m.Positions[v], root), w > 0.9f));
                }
            if (reach < 0.12f * height) continue;
            var line = row.Select(P).ToList(); for (int i = line.Count - 1; i > 0; i--) if (Vector3.Distance(line[i], line[i - 1]) < 0.002f * height) line.RemoveAt(i);
            // on to where its corners end: the middle of the furthest ones
            var end = tips.Where(p => Vector3.Distance(p, root) > 0.94f * reach).ToList(); var tip = end.Aggregate(Vector3.Add) / end.Count; if (Vector3.Distance(tip, line[^1]) > 0.01f * height && Vector3.Distance(tip, root) > Vector3.Distance(line[^1], root)) line.Add(tip);
            if (line.Count < 2) continue;
            var to = line[^1] - root; float length = to.Length(); var dir = to / length;
            float bent = line.Max(p => (p - root - dir * Vector3.Dot(p - root, dir)).Length()) / length;
            // how far the body itself reaches that way, at the height it lies at
            float body = 0;
            foreach (var m in src.Meshes.Where(m => m.BoneIndices.Length == m.VertexCount * K))
                for (int v = 0; v < m.VertexCount; v++)
                    if (MathF.Abs(m.Positions[v].Y - root.Y) < 0.1f * height && Vector3.Dot(m.Positions[v] - root, dir) is var d && d > body)
                    { int b = m.BoneIndices[v * K + Heaviest(m, v)]; if (b >= 0 && b < n && !mine[b] && !Limb(On(b))) body = d; }
            var strand = new HairStrands.Strand { Name = src.Bones[row[0]].Name, Points = [.. line], Of = Enumerable.Range(0, n).Where(b => mine[b]).ToDictionary(b => b, _ => 0), Lines = [[.. line]], Tail = true };
            var shape = TailShape.Of(src, src.Meshes, strand, [], (P(legL) + P(legR)) / 2) with { Joints = row.Count };
            var outer = reached.Where(x => x.Far > reach / 2).ToList();
            res.Add(new(src.Bones[row[0]].Name, [.. row], [.. line], On(row[0]), length / height, bent, MathF.Asin(Math.Clamp(dir.Y, -1, 1)) * 180 / MathF.PI,
                MathF.Abs(Vector3.Dot(root - (P(legL) + P(legR)) / 2, side)) / height, Vector3.Dot(dir, back), (length - body) / height, (root.Y - floor) / height, FlatOf(src, mine, root, dir, length), shape, height) { Behind = back, Rear = Vector3.Dot(root - (P(legL) + P(legR)) / 2, back) / height,
                Alone = outer.Count > 0 ? (float)outer.Count(x => x.Alone) / outer.Count : 0, Arm = ArmOf(On(row[0]), At, P),
                Hair = On(row[0]) is "Head" or "Neck" && (shape.Hair > 0.5f || row.Any(b => HairStrands.IsHair(src.Bones[b].Name))), Middle = (P(legL) + P(legR)) / 2, Arms = arms,
                Broad = At("Arm_1_L") is >= 0 and var al && At("Arm_1_R") is >= 0 and var ar ? MathF.Abs(Vector3.Dot(P(al) - P(ar), side)) / 2 + 0.05f * height : float.MaxValue });
        }
        return res;
    }

    /// The way the upper arm goes, for what hangs on it; nothing for anything else.
    static Vector3 ArmOf(string on, Func<string, int> at, Func<int, Vector3> place) =>
        on is "Arm_1_L" or "Arm_1_R" && at(on) is >= 0 and var a && at("Arm_2" + on[5..]) is >= 0 and var b && Vector3.Distance(place(a), place(b)) > 1e-5f ? Vector3.Normalize(place(b) - place(a)) : default;

    static int Heaviest(MeshData m, int v) { int best = 0; for (int k = 1; k < MeshData.MaxInfluences; k++) if (m.Weights[v * MeshData.MaxInfluences + k] > m.Weights[v * MeshData.MaxInfluences + best]) best = k; return best; }

    /// How flat a row is drawn: ring by ring along it, how far its corners spread the narrow way against the wide way.
    static float FlatOf(SourceModel src, bool[] mine, Vector3 root, Vector3 dir, float length)
    {
        const int K = MeshData.MaxInfluences, Rings = 12; var x = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)); var y = Vector3.Cross(dir, x);
        var ring = Enumerable.Range(0, Rings).Select(_ => new List<Vector2>()).ToArray();
        foreach (var m in src.Meshes.Where(m => m.BoneIndices.Length == m.VertexCount * K))
            for (int v = 0; v < m.VertexCount; v++)
                if (m.BoneIndices[v * K + Heaviest(m, v)] is >= 0 and var b && b < mine.Length && mine[b])
                { var d = m.Positions[v] - root; ring[Math.Clamp((int)(Vector3.Dot(d, dir) / length * Rings), 0, Rings - 1)].Add(new(Vector3.Dot(d, x), Vector3.Dot(d, y))); }
        float sum = 0; int n = 0;
        foreach (var r in ring.Where(r => r.Count >= 4))
        {
            var c = r.Aggregate(Vector2.Add) / r.Count; float xx = r.Average(p => (p.X - c.X) * (p.X - c.X)), yy = r.Average(p => (p.Y - c.Y) * (p.Y - c.Y)), xy = r.Average(p => (p.X - c.X) * (p.Y - c.Y));
            float mid = (xx + yy) / 2, off = MathF.Sqrt((xx - yy) * (xx - yy) / 4 + xy * xy); if (mid + off < 1e-12f) continue;
            sum += 1 - MathF.Sqrt(MathF.Max(0, mid - off) / (mid + off)); n++;
        }
        return n > 0 ? sum / n : 0;
    }
}
