using System.Numerics;
using System.Text.RegularExpressions;

namespace OotModStudio.Import.Rig;

/// A skeleton for a posed figure of separate stiff pieces that its file names by the body ("thigh_A", "upperarm_L"): the
/// names say which piece is what, the pieces where the joints are, so any pose will do. Every piece follows one bone.
static class NamedRig
{
    const int K = MeshData.MaxInfluences;
    enum Is { None, Head, Torso, Pelvis, Shoulder, UpperArm, ForeArm, Hand, Thigh, Knee, Shin, Foot, Toe }

    // the first that fits: "upperarm" before "arm", "lowerleg" before "leg"
    static readonly (Is Part, Regex Name)[] Words =
    [
        .. new (Is, string)[]
        {
            (Is.Shoulder, "shoulder"), (Is.UpperArm, "upper_?arm|up_?arm|biceps?"), (Is.ForeArm, "fore_?arm|lower_?arm|elbow"), (Is.Hand, "hand(?!le)|fist|palm|glove|finger"), (Is.UpperArm, "(?<![a-z])arm(?![a-z])"),
            (Is.Thigh, "thigh|upper_?leg|up_?leg"), (Is.Knee, "knee"), (Is.Shin, "shin|calf|lower_?leg"), (Is.Toe, "(?<![a-z])toes?(?![a-z])"), (Is.Foot, "foot|feet|boot|shoe|ankle"), (Is.Thigh, "(?<![a-z])leg(?![a-z])"),
            (Is.Head, "head|helmet|(?<![a-z])face|(?<![a-z])hair"), (Is.Torso, "torso|chest|(?<![a-z])body(?![a-z])"), (Is.Pelvis, "pelvis|(?<![a-z])hips?(?![a-z])|waist"),
        }.Select(w => (w.Item1, new Regex(w.Item2, RegexOptions.IgnoreCase))),
    ];
    static readonly Regex Letter = new("(?<![a-z])(left|right|[lrab])(?![a-z])", RegexOptions.IgnoreCase), Number = new(@"[_\-. ]*\d+", RegexOptions.None);

    /// The pieces of one name ("shin_A"): what they are, and on which side (1 left, -1 right, 0 the middle).
    sealed class Group { public required string Name; public required List<MeshData> Meshes; public required Vector3[] At { get; set; } public Is Part; public int Side; public Vector3 Mid => (At.Aggregate(Vector3.Min) + At.Aggregate(Vector3.Max)) / 2; }

    static bool Arm(Is p) => p is Is.Shoulder or Is.UpperArm or Is.ForeArm or Is.Hand;
    static bool Leg(Is p) => p is Is.Thigh or Is.Knee or Is.Shin or Is.Foot or Is.Toe;

    /// False when the names don't give a whole body (nothing is changed).
    public static bool Apply(SourceModel m)
    {
        if (m.Bones.Count > 0) return false;
        var all = m.Meshes.Where(x => x.VertexCount > 0 && !m.LooseParts.ContainsKey(m.ObjectOf(x.Name))).GroupBy(x => Number.Replace(x.Name, "")).Select(g => new Group { Name = g.Key, Meshes = [.. g], At = [.. g.SelectMany(x => x.Positions)], Part = Words.FirstOrDefault(w => w.Name.IsMatch(g.Key)).Part }).ToList();
        if (all.Count < 8 || !Sides(all)) return false;
        Extend(all);
        Vector3[] Of(Is p, int side = 0) => [.. all.Where(g => g.Part == p && g.Side == side).SelectMany(g => g.At)];
        foreach (int s in new[] { 1, -1 }) if (Of(Is.UpperArm, s).Length == 0 || Of(Is.Hand, s).Length == 0 || Of(Is.Thigh, s).Length == 0 || Of(Is.Foot, s).Length == 0) return false;
        if (Of(Is.Head).Length == 0 || Of(Is.Torso).Length == 0 || Of(Is.Pelvis).Length == 0) return false;

        Untwist(all);
        float h = all.Max(g => g.At.Max(p => p.Y)) - all.Min(g => g.At.Min(p => p.Y)); if (!(h > 1e-6f)) return false;
        void Bone(string name, string? parent, Vector3 p) => m.Bones.Add(new SourceBone { Name = name, Parent = parent == null ? -1 : m.Bones.FindIndex(b => b.Name == parent), BindWorld = Matrix4x4.CreateTranslation(p) });
        Vector3 hips = Middle(Of(Is.Pelvis)), neck = End(Of(Is.Torso), p => p.Y);
        Bone("Hips", null, hips); Bone("Spine", "Hips", Vector3.Lerp(hips, neck, 0.3f)); Bone("Chest", "Spine", Vector3.Lerp(hips, neck, 0.62f)); Bone("Neck", "Chest", neck); Bone("Head", "Neck", neck + new Vector3(0, 0.035f * h, 0));
        foreach (int s in new[] { 1, -1 })
        {
            string n = s > 0 ? "Left" : "Right"; Vector3[] upper = Of(Is.UpperArm, s), fore = Of(Is.ForeArm, s), hand = Of(Is.Hand, s), thigh = Of(Is.Thigh, s), shin = Of(Is.Shin, s), knees = Of(Is.Knee, s), foot = Of(Is.Foot, s), toes = Of(Is.Toe, s);
            var shoulder = Of(Is.Shoulder, s) is { Length: > 0 } cap ? Middle(cap) : End(upper, p => -Vector3.Distance(p, neck));
            var elbow = End(upper, p => Vector3.Distance(p, shoulder)); var wrist = fore.Length > 0 ? End(fore, p => Vector3.Distance(p, elbow)) : Vector3.Lerp(elbow, Middle(hand), 0.35f);
            Bone(n + "Shoulder", "Chest", Vector3.Lerp(neck, shoulder, 0.25f)); Bone(n + "Arm", n + "Shoulder", shoulder); Bone(n + "ForeArm", n + "Arm", elbow); Bone(n + "Hand", n + "ForeArm", wrist);
            Vector3 hip = End(thigh, p => p.Y), knee = knees.Length > 0 ? Middle(knees) : End(thigh, p => -p.Y), sole = Middle(foot), over = shin.Length > 0 ? End(shin, p => -p.Y) : sole;
            var ankle = new Vector3(over.X, sole.Y, over.Z); var toe = toes.Length > 0 ? End(toes, p => -Vector3.Distance(p, ankle)) : End(foot, p => p.Z);   // where the toes meet the foot
            Bone(n + "UpLeg", "Hips", hip); Bone(n + "Leg", n + "UpLeg", knee); Bone(n + "Foot", n + "Leg", ankle); Bone(n + "ToeBase", n + "Foot", toe with { Y = foot.Min(p => p.Y) + 0.02f * h });
        }
        Bind(m, all);
        return true;
    }

    /// A stance with the shoulders or hips turned against the head: they are brought square to the front again, or the fit,
    /// which lines a body up by them, would leave the head and feet looking aside. The pieces are stiff, so each keeps its shape.
    static void Untwist(List<Group> all)
    {
        Vector3 Joint(Is outer, Is inner, int side) => Middle([.. (all.Any(g => g.Part == outer && g.Side == side) ? all.Where(g => g.Part == outer && g.Side == side) : all.Where(g => g.Part == inner && g.Side == side)).SelectMany(g => g.At)]);
        static float Off(Vector3 right, Vector3 left) => MathF.Atan2(left.Z - right.Z, left.X - right.X);
        static Matrix4x4 About(Vector3 p, float turn) => Matrix4x4.CreateTranslation(-p) * Matrix4x4.CreateRotationY(turn) * Matrix4x4.CreateTranslation(p);
        void Move(IEnumerable<Group> l, Matrix4x4 by)
        {
            foreach (var g in l.ToList())
            {
                foreach (var x in g.Meshes) { for (int i = 0; i < x.Positions.Length; i++) x.Positions[i] = Vector3.Transform(x.Positions[i], by); for (int i = 0; i < x.Normals.Length; i++) x.Normals[i] = Vector3.TransformNormal(x.Normals[i], by); }
                g.At = [.. g.Meshes.SelectMany(x => x.Positions)];
            }
        }
        float chest = Off(Joint(Is.Shoulder, Is.UpperArm, -1), Joint(Is.Shoulder, Is.UpperArm, 1)), hips = Off(End([.. all.Where(g => g.Part == Is.Thigh && g.Side < 0).SelectMany(g => g.At)], p => p.Y), End([.. all.Where(g => g.Part == Is.Thigh && g.Side > 0).SelectMany(g => g.At)], p => p.Y));
        if (MathF.Abs(chest) > Square) Move(all.Where(g => g.Part == Is.Torso || Arm(g.Part)), About(Middle([.. all.Where(g => g.Part == Is.Torso).SelectMany(g => g.At)]), chest));
        if (MathF.Abs(hips) <= Square) return;
        var turn = About(Middle([.. all.Where(g => g.Part == Is.Pelvis).SelectMany(g => g.At)]), hips); Move(all.Where(g => g.Part == Is.Pelvis), turn);
        // the legs go along with their hip, but keep looking the way they do
        foreach (int s in new[] { 1, -1 }) { var hip = End([.. all.Where(g => g.Part == Is.Thigh && g.Side == s).SelectMany(g => g.At)], p => p.Y); Move(all.Where(g => Leg(g.Part) && g.Side == s), Matrix4x4.CreateTranslation(Vector3.Transform(hip, turn) - hip)); }
    }

    /// Turned less than this (10 degrees) is a stance, not a twist.
    const float Square = 0.17f;

    /// Which side each arm and leg is on: by where its pieces are, all of one letter together (a leg set forward and across is
    /// still that leg). The letters themselves are no help: they may be the viewer's left.
    static bool Sides(List<Group> all)
    {
        var trunk = all.Where(g => g.Part is Is.Torso or Is.Pelvis).ToList(); if (trunk.Count == 0) return false; float cx = trunk.Average(g => g.Mid.X);
        foreach (var limb in new Func<Is, bool>[] { Arm, Leg })
        {
            var by = all.Where(g => limb(g.Part)).GroupBy(g => Letter.Match(g.Name).Value.ToLowerInvariant()).ToList(); if (by.Count != 2 || by.Any(g => g.Key == "")) return false;
            foreach (var g in by) { int side = g.Average(x => x.Mid.X) > cx ? 1 : -1; foreach (var x in g) x.Side = side; }
            if (by[0].First().Side == by[1].First().Side) return false;
        }
        return true;
    }

    /// A piece whose name says nothing goes with the one it touches; at the end of an arm without a hand it is the hand (a cannon).
    static void Extend(List<Group> all)
    {
        var known = all.Where(g => g.Part != Is.None).ToList();
        foreach (var g in all.Where(g => g.Part == Is.None))
        {
            var some = g.At.Where((_, i) => i % (g.At.Length / 60 + 1) == 0).ToList(); var by = known.MinBy(k => some.Min(p => k.At.Min(q => Vector3.DistanceSquared(p, q))))!;
            bool hand = by.Part is Is.UpperArm or Is.ForeArm && !known.Any(k => k.Part == Is.Hand && k.Side == by.Side);
            g.Part = hand ? Is.Hand : by.Part; g.Side = by.Side;
        }
    }

    static Vector3 Middle(Vector3[] p) => (p.Aggregate(Vector3.Min) + p.Aggregate(Vector3.Max)) / 2;

    /// The middle of the sixth of the points that is furthest the asked way.
    static Vector3 End(Vector3[] p, Func<Vector3, float> far) => Middle([.. p.OrderByDescending(far).Take(Math.Max(1, p.Length / 6))]);

    static void Bind(SourceModel m, List<Group> all)
    {
        var to = all.SelectMany(g => g.Meshes.Select(x => (x, Name: g.Part switch
        {
            Is.Head => "Head", Is.Torso => "Chest", Is.Pelvis => "Hips", Is.Shoulder or Is.UpperArm => "Arm", Is.ForeArm => "ForeArm", Is.Hand => "Hand", Is.Thigh => "UpLeg", Is.Knee or Is.Shin => "Leg", Is.Foot => "Foot", _ => "ToeBase",
        }, g.Side))).ToDictionary(x => x.x, x => x.Side == 0 ? x.Name : (x.Side > 0 ? "Left" : "Right") + x.Name);
        foreach (var x in m.Meshes)
        {
            int b = m.Bones.FindIndex(q => q.Name == to.GetValueOrDefault(x, "Hips")); x.BoneIndices = new int[x.VertexCount * K]; x.Weights = new float[x.VertexCount * K];
            for (int v = 0; v < x.VertexCount; v++) { x.BoneIndices[v * K] = b; x.Weights[v * K] = 1; }
        }
        m.AutoRigged = true;
        m.Warnings.RemoveAll(w => w.StartsWith("no armature", StringComparison.Ordinal));
        m.Warnings.Add("the file has no skeleton; one was made from its parts, named by the body, each following one bone (look at the joints in the preview, and drag any that are off)");
    }
}
