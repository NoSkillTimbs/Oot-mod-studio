using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Import.Source;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// The things a model brings that aren't its body: a guitar parked at its feet, a book on the floor, a sword beside it, a
/// basket on its hand. They have bones of their own that the game's skeleton lacks, so they'd fly along with the hips or
/// a leg. Found after the bones are mapped and before the fit, on every import:
///  * on a bone that hangs from nothing of the body, yet touching the body (a hat, a badge): the bone is hung from the
///    body part it touches, and the thing rides there;
///  * the same, parked on the floor or away from the body: left out;
///  * on no useful bone and not touching the body: left out;
///  * thin pieces that stand beside the head, which its own game slides in for some camera angles: left out;
///  * held in a hand, when the game puts its own things there (Link, an enemy), or as long as a blade or a pole is: left out.
/// What is left out keeps its line in the Parts list with the reason (<see cref="SourceModel.LooseParts"/>); a tick brings it back.
public static class PropParts
{
    public const string SecondHands = "a second pair of hands beside the arms, for one move of its own game";
    public const string EyeShell = "the clear skin of an eye: black in this file, it would hide the painted eye under it";
    public const string EyeCover = "a piece of skin over the eyes, which its own game shows in some expressions only";
    public const string Marks = "a layer of marks (dirt, damage) whose texture isn't in the download";
    public const string Shine = "a layer of shine over the same surface (black and white), which the game draws itself";
    public const string Shut = "eyelids made shut, covering the eyes";
    public const string Double = "a crude copy of the whole body (for its shadow), not a part to see";
    public const string Veil = "a plain shell over the face (its game's shadow or outline), which would hide it";
    public const string Effect = "an effect (a glow, sparks), not part of the body";
    public const string Spare = "a spare piece the model was made with, not meant to be seen";
    public const string Slid = "spare pieces the original game slides in";
    public const string Parked = "not attached to the body", Floating = "floats beside the body", Held = "held in the hand", Card = "a flat card (a shadow or an effect), not part of the body", Variant = "another expression or pose of a part that is there";
    static readonly Regex Expression = new(@"_VIS|(eye|mouth|face|lip|brow)s?_?\d|blink|normal|nomal|neutral|damage|kusen|talk|ouch|smile|angry|anger|laugh|wink|closed?|lip_?sync|ripsink|expression|nigiri|fist|(^|_)(gu|pa|fun)(_|$)", RegexOptions.IgnoreCase);
    static readonly Regex Plain = new(@"normal|nomal|neutral|default|FaceN(_|$)|(^|_)pa(_|$)|open|idle|wait", RegexOptions.IgnoreCase);

    /// How long (in heights of the body) a thing in the hand is that nobody carries about.
    const float Long = 0.6f;

    /// Shown for a moment only: a blink, a blow, a special move.
    static readonly Regex Passing = new(@"blink|close|ouch|damage|attack|capture|furafura|steppose|sorori|pattern|bodybig|wink|^stone_|^inhale_", RegexOptions.IgnoreCase);
    static readonly Regex State = new(@"^(stone|inhale)_", RegexOptions.IgnoreCase);
    static readonly Regex Carried = new("weapon|wpn|prop(?!eller)|morning_?star|sensu|parasol|purse|handbag|(?<![a-z])(bags?|fans?|mace|club|cane|wand|kasa)(?![a-z])|sword|shield|rifle|gun|axe|spear|staff|umbrella|knife|hammer|bow(?!l)|lance|dagger|item", RegexOptions.IgnoreCase);
    static readonly Regex Weapon = new("weapon|wpn|morning_?star|umbrella|parasol|sword|shotgun|rifle|pistol|dagger|spear|(^|_)(gun|axe|knife|shield)(_|\\d|$)|(^|_)(?-i:Gun|Axe|Knife|Shield)(?-i:[A-Z])", RegexOptions.IgnoreCase);
    static readonly Regex EyeName = new("(?<![a-z])eye(?!lid|brow|lash|_?shadow|_?line)", RegexOptions.IgnoreCase);
    /// The left one of a pair: "eye_L", "L_eye", "LeftEye", "eyeL".
    static readonly Regex Side = new("(?<![A-Za-z])[Ll](?![A-Za-z])|(?<=[a-z])L(?![A-Za-z])|(?<![A-Za-z])L(?=[A-Z])|[Ll]eft");
    static readonly Regex Unseen = new("(^|[^a-z])invisible([^a-z]|$)", RegexOptions.IgnoreCase);
    static readonly Regex Worn = new("sleeve|cuff|glove|hand|finger|thumb|nail|ring|brace|bangle|cloth|ribbon|band|wrist|arm|fur|lace|frill", RegexOptions.IgnoreCase);

    /// A gun blade or a club in the hand of a figure without bones: a part out by one hand, reaching far ahead or behind as
    /// no arm does, with nothing like it on the other side. Found by shape, before the figure gets its bones.
    public static void Wielded(SourceModel src)
    {
        // mesh by mesh: an .obj keeps the blade and the body as one object of many materials
        var parts = src.Meshes.Where(m => !src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) && !src.HiddenInFile.Contains(src.ObjectOf(m.Name)) && m.VertexCount > 0).Select(m =>
            (m.Name, Lo: m.Positions.Aggregate(Vector3.Min), Hi: m.Positions.Aggregate(Vector3.Max), Tris: m.TriangleCount)).ToList();
        if (parts.Count < 3) return; int all = parts.Sum(p => p.Tris);
        foreach (var p in parts.OrderByDescending(p => p.Hi.Z - p.Lo.Z).Take(2))
        {
            var rest = parts.Where(q => q.Name != p.Name && !src.LooseParts.ContainsKey(src.ObjectOf(q.Name))).ToList(); if (rest.Count < 2) return;
            Vector3 lo = rest.Aggregate(new Vector3(float.MaxValue), (a, q) => Vector3.Min(a, q.Lo)), hi = rest.Aggregate(new Vector3(float.MinValue), (a, q) => Vector3.Max(a, q.Hi));
            float tall = hi.Y - lo.Y, cx = (lo.X + hi.X) / 2, half = (hi.X - lo.X) / 2, deep = p.Hi.Z - p.Lo.Z, x = (p.Lo.X + p.Hi.X) / 2 - cx;
            if (!(tall > 0) || p.Tris > 0.35f * all || MathF.Abs(x) < 0.3f * half || deep < 0.3f * tall || deep < 1.3f * (hi.Z - lo.Z)) continue;
            bool twin = rest.Any(q => MathF.Abs((q.Lo.X + q.Hi.X) / 2 - cx + x) < 0.1f * tall && q.Hi.Z - q.Lo.Z > 0.6f * deep); if (!twin) { int at = src.Meshes.FindIndex(m => m.Name == p.Name); src.LooseParts[OwnPart(src, at, [.. Enumerable.Range(0, p.Tris)])] = Held; }
        }
    }

    /// A big cloth spread out behind the body on joints of its own that hang from the hips: made for one move (a kite, a
    /// flag), and out of sight till then. A cape hangs from the shoulders; a skirt or a tail stays below them.
    static void Banners(SourceModel src, Func<int, bool> hips, Func<int, bool> body, float tall)
    {
        const int K = MeshData.MaxInfluences; if (!(tall > 0)) return;
        float floor = src.Meshes.SelectMany(m => m.Positions).Min(p => p.Y); int total = src.TriangleCount;
        foreach (var o in src.Meshes.GroupBy(m => src.ObjectOf(m.Name)).Where(o => !src.LooseParts.ContainsKey(o.Key)).ToList())
        {
            var at = o.SelectMany(m => m.Positions).ToList(); if (at.Count == 0 || o.Sum(m => m.TriangleCount) > 0.2f * total) continue;
            Vector3 a = at.Aggregate(Vector3.Min), b = at.Aggregate(Vector3.Max), d = (b - a) / tall;
            if (d.X < 0.4f || d.Y < 0.4f || d.Z > 0.25f || b.Y - floor < 0.75f * tall) continue;
            float all = 0, own = 0;
            foreach (var m in o) for (int i = 0; i < m.Weights.Length && i < m.VertexCount * K; i++)
                if (m.Weights[i] > 0 && m.BoneIndices[i] is >= 0 and var j && j < src.Bones.Count) { all += m.Weights[i]; if (!body(j) && hips(j)) own += m.Weights[i]; }
            if (all > 0 && own > 0.9f * all) src.LooseParts[o.Key] = Spare;
        }
    }

    /// Floating pieces without those that are a limb or its armour (a skeleton knight's shins, held by nothing): along an
    /// upper or lower arm or leg, round its line, and no longer than it.
    static IEnumerable<FloatingParts.Piece> NoLimbs(SourceModel src, List<FloatingParts.Piece> pieces, Func<int, string?> to)
    {
        if (pieces.Count == 0) return pieces;
        var joint = new Dictionary<string, Vector3>();
        for (int b = 0; b < src.Bones.Count; b++) if (to(b) is { } t && !(src.Bones[b].Parent is >= 0 and var up && to(up) == t)) joint.TryAdd(t, src.Bones[b].BindWorld.Translation);
        var limbs = new List<(Vector3 A, Vector3 B)>();
        foreach (var s in new[] { "_L", "_R" })
            foreach (var (a, b) in new[] { ("Leg_1", "Leg_2"), ("Leg_2", "Ankle"), ("Arm_1", "Arm_2"), ("Arm_2", "Wrist") })
                if (joint.TryGetValue(a + s, out var p) && joint.TryGetValue(b + s, out var q) && Vector3.Distance(p, q) > 1e-5f) limbs.Add((p, q));
        if (limbs.Count == 0) return pieces;
        var own = new HashSet<int>(); float centre = joint.TryGetValue("Waist", out var hip) ? hip.X : limbs.Average(l => l.A.X);
        foreach (var g in pieces.GroupBy(p => p.Group))
        {
            var at = g.SelectMany(p => p.Triangles.SelectMany(t => Enumerable.Range(0, 3).Select(c => src.Meshes[p.Mesh].Positions[src.Meshes[p.Mesh].Indices[t * 3 + c]]))).ToList();
            // both shins in one piece (their toes touch): each side by itself
            var sides = at.GroupBy(p => p.X > centre).Where(s => s.Count() > 0.1f * at.Count).Select(s => s.ToList()).ToList();
            if (sides.All(s => limbs.Any(l => Along(s, l.A, l.B)))) own.Add(g.Key);
        }
        bool Along(List<Vector3> at, Vector3 a, Vector3 b)
        {
            if (a.X > centre != at.Average(p => p.X) > centre) return false;
            float len = Vector3.Distance(a, b); var d = (b - a) / len; var along = at.Select(p => Vector3.Dot(p - a, d)).ToList(); float lo = along.Min(), hi = along.Max();
            var mid = at.Aggregate(Vector3.Zero, (x, y) => x + y) / at.Count - a; float off = (mid - d * Vector3.Dot(mid, d)).Length();
            return MathF.Min(hi, len) - MathF.Max(lo, 0) > 0.4f * len && hi - lo < 1.6f * len && off < 0.2f * len;
        }
        return pieces.Where(p => !own.Contains(p.Group));
    }

    /// Sorts the model's props out; returns what was done, one line each. The same model fitted again gives the same.
    public static List<string> Settle(SourceModel src, RigMapping map, PreviewModel target, bool handsTaken)
    {
        var notes = new List<string>();
        src.LooseParts.Clear();
        if (src.AutoRigged || src.Bones.Count == 0) Wielded(src);
        int total = src.TriangleCount;
        if (total == 0) return notes;
        const int K = MeshData.MaxInfluences;
        int n = src.Bones.Count; var s2t = map.SourceToTarget;
        string? To(int b) => b >= 0 && b < s2t.Length && s2t[b] >= 0 ? target.Bones[s2t[b]].Name : null;
        bool Body(int b) => To(b) is { } t && t is not ("Root" or "Skl_Root");
        // 0 = of the body, 1 = above it (the scene's origin), 2 = on a branch of its own, 3 = on a hand
        var kind = new int[n]; var above = new bool[n];
        int roots = 0;
        for (int i = 0; i < n; i++)
            if (Body(i))
            {
                bool first = true;
                for (int p = src.Bones[i].Parent, c = 0; p >= 0 && c++ < n; p = src.Bones[p].Parent) { above[p] = true; first &= !Body(p); }
                if (first && To(i) is not ("Eyeball_L" or "Eyeball_R")) roots++;   // an eye off the head is no second body
            }
        for (int i = 0; i < n; i++)
        {
            int p = i; for (int c = 0; p >= 0 && !Body(p) && c++ < n;) p = src.Bones[p].Parent;
            kind[i] = Body(i) ? 0 : p < 0 ? above[i] ? 1 : 2 : To(p) is "Wrist_L" or "Wrist_R" ? 3 : 0;
        }
        // a rig without a hierarchy (every bone on its own), or one whose body wasn't recognised, says nothing about what hangs where
        bool knows = n > 0 && map.BodyCoverage >= 0.6f && roots <= 2;

        var floats = new Lazy<Dictionary<(int, int), (float Gap, int Group)>>(() =>
            NoLimbs(src, FloatingParts.Find(src), To).SelectMany(p => p.Triangles.Select(t => (Key: (p.Mesh, t), Val: (p.Gap, p.Group)))).ToDictionary(x => x.Key, x => x.Val));
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var m in src.Meshes) foreach (var p in m.Positions) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        // these cut parts out of the meshes: before anything below counts a mesh's triangles
        Variants(src, notes, hi.Y - lo.Y);
        OtherForm(src, s2t); OtherHair(src); Shines(src); ShutLids(src);
        Cards(src);
        Veils(src, hi.Y - lo.Y);
        if (knows) SlidIn(src, b => { while (b >= 0 && !Body(b)) b = src.Bones[b].Parent; return b >= 0 && To(b) == "Head"; }, hi.Y - lo.Y);
        Banners(src, b => { while (b >= 0 && !Body(b)) b = src.Bones[b].Parent; return b >= 0 && To(b) == "Waist"; }, Body, hi.Y - lo.Y);
        var body = new List<(Vector3 P, int Bone)>();   // the body's own corners, with the bone they follow

        // how far off the body a piece on such a bone hangs in the air: spare hair (a second hairdo) is never off the head
        float Loose(int b) => src.AutoRigged ? 0.05f : Regex.IsMatch(src.Bones[b].Name, "hair|kami|(^|_)hir", RegexOptions.IgnoreCase) ? 0.012f : 0.05f;

        // spare hair found in the air, by bone, and the rest of the hair by bone: the same strand on the other side goes too
        var spare = new Dictionary<int, (int Mesh, int Top)>(); var strands = new Dictionary<int, List<(int Mesh, int Tri)>>();

        // the triangles that are 90 % on a prop's bones, by the bone
        var found = new Dictionary<(int Mesh, int Kind, int Bone), List<int>>();
        for (int mi = 0; mi < src.Meshes.Count; mi++)
        {
            var m = src.Meshes[mi]; if (src.LooseParts.ContainsKey(src.ObjectOf(m.Name))) continue; bool skinned = n > 0 && m.Weights.Length >= m.VertexCount * K;
            for (int t = 0; t < m.TriangleCount; t++)
            {
                var w = new float[4]; float all = 0; int bone = -1; float bw = 0;
                for (int c = 0; skinned && c < 3; c++)
                    for (int k = 0; k < K; k++)
                    {
                        int v = (int)m.Indices[t * 3 + c], b = m.BoneIndices[v * K + k]; float x = m.Weights[v * K + k];
                        if (x <= 0 || b < 0 || b >= n) continue;
                        w[kind[b]] += x; all += x; if (x > bw) { bw = x; bone = b; }
                    }
                float loose = 0.04f;
                int kd = all <= 0 ? 1 : knows && w[2] >= 0.9f * all ? 2 : knows && w[3] >= 0.9f * all ? 3 : w[1] + w[2] >= 0.9f * all ? 1 : 0;
                // on a bone of its own below the body's, or rigged by the app, and nowhere near the body (a bag at the hip that hangs in the air)
                if (kd == 0 && bone >= 0 && (src.AutoRigged || s2t[bone] < 0) && floats.Value.TryGetValue((mi, t), out var off) && off.Gap >= Loose(bone)) { kd = 1; loose = Loose(bone); if (loose < 0.05f) spare.TryAdd(bone, (mi, -2 - off.Group)); bone = -1; }
                // a part named as a weapon, even skinned to the arm itself
                if (kd <= 1 && bone >= 0 && handsTaken && Weapon.IsMatch(src.ObjectOf(m.Name)) && src.Meshes.Any(o => !Weapon.IsMatch(src.ObjectOf(o.Name)))) kd = 3;
                // carried, by its own name, anywhere on the body
                if (kd == 0 && bone >= 0 && s2t[bone] < 0 && handsTaken)
                {
                    if (Carried.IsMatch(src.ObjectOf(m.Name)) && !Expression.IsMatch(m.Name)) { var v0 = bone; while (src.Bones[v0].Parent is >= 0 and var q && !Body(q)) v0 = q; kd = 3; }
                    int p0 = bone; while (p0 >= 0 && !Body(p0) && !Carried.IsMatch(src.Bones[p0].Name)) p0 = src.Bones[p0].Parent;
                    if (p0 >= 0 && !Body(p0)) kd = 3;
                }
                if (kd == 0) { var v = (int)m.Indices[t * 3]; body.Add((m.Positions[v], bone)); if (bone >= 0 && s2t[bone] < 0 && Loose(bone) < 0.05f) { if (!strands.TryGetValue(bone, out var sl)) strands[bone] = sl = []; sl.Add((mi, t)); } continue; }
                // a little box on the origin's own bone, on the floor between the feet: a mark the model was made with
                if (kd == 1 && w[1] >= 0.99f * all && all > 0 && Enumerable.Range(0, 3).All(c => m.Positions[m.Indices[t * 3 + c]] is var q && q.Y < lo.Y + 0.06f * (hi.Y - lo.Y) && MathF.Abs(q.X) < 0.05f * (hi.Y - lo.Y) && MathF.Abs(q.Z) < 0.05f * (hi.Y - lo.Y)))
                { if (!found.TryGetValue((mi, 1, -1), out var mark)) found[(mi, 1, -1)] = mark = []; mark.Add(t); continue; }
                int top = bone;
                if (kd == 2) while (src.Bones[top].Parent is >= 0 and var p && !above[p]) top = p;
                if (kd == 3) while (src.Bones[top].Parent is >= 0 and var p && !Body(p)) top = p;
                if (kd == 1) { if (!floats.Value.TryGetValue((mi, t), out var f) || f.Gap < MathF.Min(0.04f, loose)) continue; top = -2 - f.Group; }
                if (!found.TryGetValue((mi, kd, top), out var l)) found[(mi, kd, top)] = l = [];
                l.Add(t);
            }
        }
        foreach (var (b, at) in spare)
        {
            string name = src.Bones[b].Name, other = Regex.Replace(name, "(?<=[_.])([LR])(?=[\\d_.]|$)", x => x.Value == "L" ? "R" : "L");
            int twin = other == name ? -1 : src.Bones.FindIndex(x => x.Name == other);
            if (twin >= 0 && strands.Remove(twin, out var l))
                foreach (var g in l.GroupBy(x => x.Mesh)) { var key = (g.Key, 1, at.Top); if (!found.TryGetValue(key, out var f)) found[key] = f = []; f.AddRange(g.Select(x => x.Tri)); }
        }
        if (found.Count == 0) return Said(src, notes);
        float height = body.Count > 0 ? body.Max(p => p.P.Y) - body.Min(p => p.P.Y) : hi.Y - lo.Y;
        float floor = body.Count > 0 ? body.Min(p => p.P.Y) : lo.Y;
        if (height <= 1e-6f) return Said(src, notes);
        // never most of the model: then the mapping is what is wrong, not the parts
        if (found.Sum(x => x.Value.Count) > 0.4f * total) return Said(src, notes);

        var drop = new List<(int Mesh, List<int> Tris, string Why)>(); var ride = new List<string>();
        foreach (var g in found.GroupBy(x => (x.Key.Kind, x.Key.Bone)).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Bone))
        {
            var pts = g.SelectMany(x => x.Value.SelectMany(t => Enumerable.Range(0, 3).Select(c => src.Meshes[x.Key.Mesh].Positions[src.Meshes[x.Key.Mesh].Indices[t * 3 + c]]))).ToList();
            Vector3 a = pts.Aggregate(Vector3.Min), b = pts.Aggregate(Vector3.Max), mid = (a + b) / 2;
            float size = MathF.Max(b.X - a.X, MathF.Max(b.Y - a.Y, b.Z - a.Z)) / height;
            string names = string.Join(", ", g.Select(x => src.ObjectOf(src.Meshes[x.Key.Mesh].Name)).Distinct());
            switch (g.Key.Kind)
            {
                case 1: drop.AddRange(g.Select(x => (x.Key.Mesh, x.Value, Floating))); break;
                case 2:
                    var some = pts.Count > 300 ? pts.Where((_, i) => i % (pts.Count / 300 + 1) == 0).ToList() : pts;
                    var near = body.Where(p => p.Bone >= 0).Select(p => (D: some.Min(q => Vector3.DistanceSquared(p.P, q)), p.Bone)).DefaultIfEmpty((D: float.MaxValue, Bone: -1)).Min();
                    // a piece on the floor is parked there, whatever it touches: the feet are in its way, not under it
                    bool parked = a.Y - floor < 0.03f * height || MathF.Sqrt(near.D) > 0.04f * height || near.Bone < 0;
                    if (parked) { drop.AddRange(g.Select(x => (x.Key.Mesh, x.Value, Parked))); break; }
                    int on = near.Bone; while (on >= 0 && !Body(on)) on = src.Bones[on].Parent;
                    if (on < 0) { drop.AddRange(g.Select(x => (x.Key.Mesh, x.Value, Parked))); break; }
                    src.Bones[g.Key.Bone].Parent = on;
                    ride.Add($"{names} on the {src.Bones[on].Name} bone");
                    break;
                case 3:
                    // small, and in the air away from the body: what hung on something held (a charm on a sword's chain)
                    if (handsTaken && size < 0.15f && body.Count > 0 && MathF.Sqrt(body.Min(p => pts.Min(q => Vector3.DistanceSquared(p.P, q)))) > 0.08f * height) { drop.AddRange(g.Select(x => (x.Key.Mesh, x.Value, Held))); break; }
                    // a townsperson keeps what it carries (a basket, a cup), but no blade or pole: made for its own game's fighting
                    // stance, it would stick to the hand through every gesture (a gunblade, a winged sword)
                    if (!handsTaken && size < Long || size < 0.15f || g.All(x => src.ObjectOf(src.Meshes[x.Key.Mesh].Name) is var o && Worn.IsMatch(o) && !Weapon.IsMatch(o)) || Worn.IsMatch(src.Bones[g.Key.Bone].Name) && !g.All(x => Weapon.IsMatch(src.ObjectOf(src.Meshes[x.Key.Mesh].Name)))) break;
                    foreach (var x in g) { var off = OffHand(src, x.Key.Mesh, x.Value, 0.16f * height); if (off.Count > 0) drop.Add((x.Key.Mesh, off, Held)); }
                    break;
            }
        }
        if (ride.Count > 0) notes.Add("had a bone of its own, off the body; now rides where it sits: " + string.Join("; ", ride));
        foreach (var g in drop.GroupBy(d => d.Mesh).OrderByDescending(g => g.Key).ToList())
            foreach (var y in g.GroupBy(d => d.Why))
                src.LooseParts[OwnPart(src, g.Key, y.SelectMany(d => d.Tris).ToHashSet())] = y.Key;
        return Said(src, notes);
    }

    /// "Hair_Add_bigL1_", "add_hair_base": "add" as a word of its own ("hair_FaddA1_" is a lock worn on the forehead).
    static readonly Regex Added = new("(?<![A-Za-z])(?i:add|spare)(?![a-z])");

    /// Strands and dashes that stand in the air beside the head, which Guilty Gear Strive moves onto it for some camera angles.
    /// They are pieces of the head's own mesh, and the shoulders or a hat may touch them, so they aren't found as floating.
    /// Two ways to know them, and what fits neither stays:
    ///  * hung on a joint named "add" or "spare", and clear of all else on the head; the same strand made a size bigger goes
    ///    along though a hat cuts through it. An added lock that is worn touches the head;
    ///  * without such a name: thin, clear of the whole model, further out than anything the head wears, and with its mirror
    ///    image on the other side. Ear-rings hang close, tails and ribbons touch or are the widest thing there, a halo is one.
    static void SlidIn(SourceModel src, Func<int, bool> head, float tall)
    {
        const int K = MeshData.MaxInfluences; if (!(tall > 0)) return;
        float near = 0.008f * tall, far = 0.02f * tall, step = 0.005f * tall;
        bool[] onHead = [.. src.Bones.Select((_, b) => head(b))]; if (!onHead.Contains(true)) return;
        string? Stem(int b) { for (int c = 0; b >= 0 && onHead[b] && c++ < 64; b = src.Bones[b].Parent) if (Added.Match(src.Bones[b].Name) is { Success: true } a) return src.Bones[b].Name[..(a.Index + a.Length)]; return null; }
        string?[] stem = [.. src.Bones.Select((_, b) => Stem(b))];
        var all = new List<(int Mesh, List<int> Tris, string? Stem, Vector3 Lo, Vector3 Hi, List<Vector3> At)>(); var rest = new List<Vector3>();
        for (int i = 0; i < src.Meshes.Count; i++)
        {
            var m = src.Meshes[i]; if (src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) || src.HiddenInFile.Contains(src.ObjectOf(m.Name))) continue;
            bool skinned = m.Weights.Length >= m.VertexCount * K;
            foreach (var p in Islands(m))
            {
                float sum = 0, on = 0; var by = new Dictionary<string, float>();
                if (skinned) foreach (int t in p) for (int c = 0; c < 3; c++) for (int k = 0; k < K; k++)
                {
                    long v = m.Indices[t * 3 + c] * (long)K + k; float w = m.Weights[v]; int b = m.BoneIndices[v]; if (w <= 0 || b < 0 || b >= onHead.Length) continue;
                    sum += w; if (onHead[b]) on += w; if (stem[b] is { } s) by[s] = by.GetValueOrDefault(s) + w;
                }
                var at = p.SelectMany(t => Over(m, t)).ToList();
                if (!(sum > 0) || on < 0.9f * sum) { rest.AddRange(at); continue; }
                all.Add((i, p, by.Where(x => x.Value > 0.9f * sum).Select(x => x.Key).FirstOrDefault(), at.Aggregate(Vector3.Min), at.Aggregate(Vector3.Max), at));
            }
        }
        // points all over a triangle: a hat's are big
        IEnumerable<Vector3> Over(MeshData m, int t)
        {
            Vector3 a = m.Positions[m.Indices[t * 3]], b = m.Positions[m.Indices[t * 3 + 1]] - a, c = m.Positions[m.Indices[t * 3 + 2]] - a;
            int n = Math.Clamp((int)MathF.Ceiling(MathF.Max(b.Length(), MathF.Max(c.Length(), (b - c).Length())) / step), 1, 40);
            for (int u = 0; u <= n; u++) for (int v = 0; u + v <= n; v++) yield return a + b * ((float)u / n) + c * ((float)v / n);
        }
        bool Clear(int i, IEnumerable<Vector3> of, float gap)
        {
            Vector3 g = new(gap), lo = all[i].Lo - g, hi = all[i].Hi + g; var by = of.Where(q => q.X >= lo.X && q.Y >= lo.Y && q.Z >= lo.Z && q.X <= hi.X && q.Y <= hi.Y && q.Z <= hi.Z).ToList();
            return by.Count == 0 || !all[i].At.Any(p => by.Any(q => Vector3.DistanceSquared(p, q) < gap * gap));
        }
        var ids = Enumerable.Range(0, all.Count).ToList(); var named = ids.Where(i => all[i].Stem != null).ToList(); var worn = ids.Except(named).ToList(); if (worn.Count == 0) return;
        var wornAt = worn.SelectMany(i => all[i].At).ToList(); var off = named.Where(i => Clear(i, wornAt, near)).ToHashSet();
        foreach (int i in named.Where(i => !off.Contains(i)).ToList())
            if (off.Any(o => all[o].Stem == all[i].Stem && all[o].Tris.Count == all[i].Tris.Count && MathF.Abs(all[o].Lo.Y + all[o].Hi.Y - all[i].Lo.Y - all[i].Hi.Y) < far)) off.Add(i);

        float mid = src.Bones.Select((b, i) => (b, i)).First(x => onHead[x.i]).b.BindWorld.Translation.X;
        bool Thin(int i) { var d = all[i].Hi - all[i].Lo; float[] s = [d.X, d.Y, d.Z]; Array.Sort(s); return s[2] < 0.2f * tall && s[1] < 0.25f * s[2]; }
        bool Twins(int i, int o) => i != o && Math.Abs(all[i].Tris.Count - all[o].Tris.Count) <= 0.1f * all[i].Tris.Count && Vector3.Distance(all[i].Lo, new(2 * mid - all[o].Hi.X, all[o].Lo.Y, all[o].Lo.Z)) < near && Vector3.Distance(all[i].Hi, new(2 * mid - all[o].Lo.X, all[o].Hi.Y, all[o].Hi.Z)) < near;
        var thin = worn.Where(Thin).ToList(); var maybe = thin.Where(i => thin.Any(o => Twins(i, o))).ToHashSet();
        for (bool more = maybe.Count > 0; more && maybe.Count > 0;)
        {
            var kept = ids.Where(i => !maybe.Contains(i) && !off.Contains(i)).SelectMany(i => all[i].At).ToList(); if (kept.Count == 0) { maybe.Clear(); break; }
            float wide = kept.Max(p => MathF.Abs(p.X - mid)); var on = maybe.Where(i => MathF.Max(all[i].Lo.X - mid, mid - all[i].Hi.X) < wide || !Clear(i, kept, far) || !Clear(i, rest, far)).ToList();
            on.AddRange(maybe.Except(on).Where(i => !maybe.Except(on).Any(o => Twins(i, o))).ToList()); maybe.ExceptWith(on); more = on.Count > 0;
        }
        off.UnionWith(maybe); if (off.Count == 0) return;
        // one line in the Parts list, whatever meshes they were in
        var cut = off.GroupBy(i => all[i].Mesh).OrderBy(g => g.Key).Select(g => (Mesh: g.Key, Tris: g.SelectMany(i => all[i].Tris).ToHashSet())).ToList(); string? part = null;
        foreach (var o in cut.GroupBy(c => src.ObjectOf(src.Meshes[c.Mesh].Name)).ToList())
            if (o.Sum(c => c.Tris.Count) == src.Meshes.Where(m => src.ObjectOf(m.Name) == o.Key).Sum(m => m.TriangleCount)) { part ??= o.Key; foreach (var (mesh, _) in o) src.PartObject[src.Meshes[mesh].Name] = part; }
            else foreach (var (mesh, tris) in o)
            {
                string own = OwnPart(src, mesh, tris); part ??= own;
                foreach (var m in src.Meshes.Where(m => src.ObjectOf(m.Name) == own).ToList()) src.PartObject[m.Name] = part;
            }
        src.LooseParts[part!] = Slid;
    }

    /// A part with the whole body's outline and under a quarter of its triangles, lying on it all over: the shape a game
    /// casts its shadow with. Drawn, it hides the model.
    static void Doubles(SourceModel src)
    {
        bool Marked(string part) => src.Meshes.Where(m => src.ObjectOf(m.Name) == part).All(m => Layer(src, m, "decals?"));
        var parts = src.Meshes.GroupBy(m => src.ObjectOf(m.Name)).Where(o => !src.LooseParts.ContainsKey(o.Key) && !src.HiddenInFile.Contains(o.Key))
            .Select(o => (Name: o.Key, Tris: o.Sum(m => m.TriangleCount), Pts: o.SelectMany(m => m.Positions).ToList())).Where(o => o.Pts.Count > 0)
            .Select(o => (o.Name, o.Tris, o.Pts, Lo: o.Pts.Aggregate(Vector3.Min), Hi: o.Pts.Aggregate(Vector3.Max))).OrderByDescending(o => o.Tris).ToList();
        if (parts.Count < 2) return;
        var big = parts[0]; var d = big.Hi - big.Lo; float near = 0.03f * d.Length(); if (!(near > 0)) return;
        (int, int, int) At(Vector3 p) => ((int)MathF.Floor(p.X / near), (int)MathF.Floor(p.Y / near), (int)MathF.Floor(p.Z / near));
        HashSet<(int, int, int)>? cells = null; int all = parts.Sum(o => o.Tris); bool Blank(string part) => src.Meshes.Where(m => src.ObjectOf(m.Name) == part).All(Unpainted) && src.Meshes.Any(m => src.ObjectOf(m.Name) == big.Name && !Unpainted(m));
        foreach (var o in parts.Skip(1))
        {
            if (o.Tris > big.Tris / 4 || o.Tris < 100 || Marked(o.Name) || !Copy(o)) continue;
            // a layer of marks lies all over the body too: beside a fuller copy of it, that one is the shadow's shape
            var fuller = parts.Skip(1).FirstOrDefault(x => x.Tris > big.Tris / 4 && x.Tris <= (all - x.Tris) / 4 && x.Tris >= 10 * o.Tris && Copy(x));
            src.LooseParts[fuller.Name ?? o.Name] = Double;
        }
        bool Copy((string Name, int Tris, List<Vector3> Pts, Vector3 Lo, Vector3 Hi) o)
        {
            var off = Vector3.Abs(o.Lo - big.Lo) + Vector3.Abs(o.Hi - big.Hi);
            // the top may be lower: the shape leaves tall hair out; much lower only when it follows all below it
            float short_ = MathF.Abs(o.Hi.Y - big.Hi.Y) / d.Y;
            if (off.X > 0.1f * d.X || MathF.Abs(o.Lo.Y - big.Lo.Y) > 0.05f * d.Y || short_ > 0.35f || off.Z > (Blank(o.Name) ? 0.7f : 0.4f) * d.Z) return false;
            if (short_ > 0.15f && Along([.. big.Pts.Where(p => p.Y < o.Hi.Y)], o.Pts, near) < (Blank(o.Name) ? 0.6f : 0.85f)) return false;
            cells ??= big.Pts.Select(At).ToHashSet();
            int on = o.Pts.Count(p => { var (x, y, z) = At(p); for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++) for (int c = -1; c <= 1; c++) if (cells.Contains((x + a, y + b, z + c))) return true; return false; });
            return on > (Blank(o.Name) ? 0.85f : 0.95f) * o.Pts.Count;
        }
    }

    /// Its material says what the layer is ("MI_MAIN_Shadow"): the word whole.
    static bool Layer(SourceModel src, MeshData m, string word) => m.Material >= 0 && m.Material < src.Materials.Count && Regex.IsMatch(src.Materials[m.Material].Name, $"(?<![a-z]){word}(?![a-z])", RegexOptions.IgnoreCase);

    /// Layers left out by their name: the shape for the shadow, when it has a finer part's size and lies along it all over (the
    /// shade over an eye or under the hair doesn't), and the box that stands for the outline (drawn lines, a face's, stay).
    static void Named(SourceModel src)
    {
        static Vector3 Size(MeshData m) => m.Positions.Aggregate(Vector3.Max) - m.Positions.Aggregate(Vector3.Min);
        var parts = src.Meshes.Where(m => m.TriangleCount > 0 && !src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) && !src.HiddenInFile.Contains(src.ObjectOf(m.Name))).ToList();
        foreach (var m in parts)
        {
            bool shade = Layer(src, m, "shadow"); if (!shade && !(m.TriangleCount <= 12 && Layer(src, m, "outline") && src.TriangleCount > 2000)) continue;
            if (shade && !parts.Any(x =>
            {
                if (x.TriangleCount <= m.TriangleCount || Layer(src, x, "shadow")) return false; Vector3 a = Size(m), b = Size(x);
                return a.X > 0.4f * b.X && a.Y > 0.7f * b.Y && a.Z > 0.7f * b.Z && Along([.. m.Positions], [.. x.Positions], 0.05f * b.Length()) > 0.85f;
            })) continue;
            src.LooseParts[OwnPart(src, src.Meshes.IndexOf(m), [.. Enumerable.Range(0, m.TriangleCount)])] = shade ? Double : Spare;
        }
    }

    /// A shell over the face alone, for its shadow or outline: before both eyes and the mouth, with the painted face close behind
    /// it, and crude beside it. A material that says it is a shade isn't enough: it must also have no picture, wear one spot of
    /// it, or wear the face's own. Without such a name only a solid closed all round, with no picture, counts: a visor or a
    /// helmet is open somewhere. A mask with a picture stays, and so does a head with nothing under it.
    internal static void Veils(SourceModel src, float tall)
    {
        if (!(tall > 0)) return;
        // the joints of the eyes: a pair by its names, the plainest of several ("eye_L" before "eyebase_L")
        var by = src.Bones.GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First().BindWorld.Translation); var pair = by.Keys.Where(b => EyeName.IsMatch(b) && Side.IsMatch(b)).OrderBy(b => b.Length).ThenBy(b => b, StringComparer.Ordinal)
            .Select(b => (L: by[b], R: by.TryGetValue(Side.Replace(b, x => x.Value is "L" ? "R" : x.Value is "l" ? "r" : x.Value is "Left" ? "Right" : "right"), out var o) ? o : by[b]))
            .FirstOrDefault(p => MathF.Abs(p.L.X - p.R.X) is var d && d > 0.01f * tall && d < 0.15f * tall && MathF.Abs(p.L.Y - p.R.Y) < 0.005f * tall);
        var (l, r) = pair; float apart = MathF.Abs(l.X - r.X), near = 0.017f * tall; if (!(apart > 0)) return;
        var seen = src.Meshes.Where(m => m.TriangleCount > 0 && !src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) && !src.HiddenInFile.Contains(src.ObjectOf(m.Name))).ToList();
        // from above the eyes to the chin
        Vector3 mid = (l + r) / 2; var spots = new List<Vector2>(); for (int y = 0; y <= 6; y++) for (int x = -3; x <= 3; x++) spots.Add(new(mid.X + x * apart / 4.5f, mid.Y + (1 - y) * apart / 4));
        bool Bare(MeshData m) => m.Material < 0 || m.Material >= src.Materials.Count || src.Materials[m.Material] is { AlbedoFile: null, EmbeddedAlbedo: null, GameTexture: null } x && Materials.ColourMath.IsUnset(x.BaseColor);
        // (one spot of a picture may be a plain mask's own colour: that counts only under the name of a layer)
        bool Own(MeshData m, MeshData f) => !Bare(m) && !Unpainted(m) && !(src.Materials[m.Material] is var x && f.Material >= 0 && src.Materials[f.Material] is var y
            && (x.AlbedoFile != null ? string.Equals(x.AlbedoFile, y.AlbedoFile, StringComparison.OrdinalIgnoreCase) : x.EmbeddedAlbedo != null && ReferenceEquals(x.EmbeddedAlbedo, y.EmbeddedAlbedo)));
        bool Solid(MeshData m) => Bare(m) && !(m.Material >= 0 && m.Material < src.Materials.Count && src.Materials[m.Material] is { FileTransparency: not (null or Preview.Transparency.Solid) } or { BaseColor.W: < 0.99f }) && Closed(m, 2e-5f * tall);
        bool Painted(MeshData m) => !Bare(m) && !Unpainted(m) && !Layer(src, m, "shadow|outline");
        var at = new Dictionary<MeshData, List<float>[]>(); List<float>[] Depths(MeshData m) => at.TryGetValue(m, out var d) ? d : at[m] = [.. spots.Select(s => Through(m, s, mid.Z - near))];
        foreach (var m in seen.Where(m => Layer(src, m, "shadow|outline") || Solid(m)).ToList())
            if (seen.Any(f => f != m && f.TriangleCount >= 4 * m.TriangleCount && Painted(f) && !Own(m, f)
                && Enumerable.Range(0, spots.Count).Count(i => Depths(m)[i].Any(z => Depths(f)[i].Any(q => q <= z && q > z - near))) > 0.7f * spots.Count))
                src.LooseParts[OwnPart(src, src.Meshes.IndexOf(m), [.. Enumerable.Range(0, m.TriangleCount)])] = Veil;
    }

    /// Whether no edge of the surface lies open, its corners told by their places.
    static bool Closed(MeshData m, float cell)
    {
        if (m.TriangleCount < 4) return false; var id = new Dictionary<(int, int, int), int>(); var edges = new Dictionary<(int, int), int>();
        int Id(uint i) { var p = m.Positions[i] / cell; var k = ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z)); return id.TryGetValue(k, out int n) ? n : id[k] = id.Count; }
        for (int t = 0; t < m.TriangleCount; t++)
        {
            int a = Id(m.Indices[t * 3]), b = Id(m.Indices[t * 3 + 1]), c = Id(m.Indices[t * 3 + 2]); if (a == b || b == c || c == a) continue;
            foreach (var (i, j) in new[] { (a, b), (b, c), (c, a) }) { var k = (Math.Min(i, j), Math.Max(i, j)); edges[k] = edges.GetValueOrDefault(k) + 1; }
        }
        return edges.Count > 0 && !edges.ContainsValue(1);
    }

    /// How far forward a mesh is at a place seen from the front, every layer of it before <paramref name="from"/>.
    static List<float> Through(MeshData m, Vector2 at, float from)
    {
        var res = new List<float>();
        for (int t = 0; t < m.TriangleCount; t++)
        {
            Vector3 p = m.Positions[m.Indices[t * 3]], q = m.Positions[m.Indices[t * 3 + 1]], r = m.Positions[m.Indices[t * 3 + 2]]; float d = (q.X - p.X) * (r.Y - p.Y) - (r.X - p.X) * (q.Y - p.Y); if (MathF.Abs(d) < 1e-12f) continue;
            float u = ((at.X - p.X) * (r.Y - p.Y) - (r.X - p.X) * (at.Y - p.Y)) / d, v = ((q.X - p.X) * (at.Y - p.Y) - (at.X - p.X) * (q.Y - p.Y)) / d;
            if (u >= 0 && v >= 0 && u + v <= 1 && p.Z + (q.Z - p.Z) * u + (r.Z - p.Z) * v is var z && z > from) res.Add(z);
        }
        return res;
    }

    /// The same inside one part: a file that names the body and its crude copy alike, told apart by the material only. Skin
    /// or a coat over a whole figure lies along it too, so here the copy must also follow nearly all of the rest.
    static void DoublesInside(SourceModel src)
    {
        var seen = src.Meshes.Where(m => !src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) && !src.HiddenInFile.Contains(src.ObjectOf(m.Name)) && m.TriangleCount > 0).ToList();
        foreach (var m in seen.Where(m => m.TriangleCount >= 100 && !Layer(src, m, "decals?") && src.Meshes.Count(x => src.ObjectOf(x.Name) == src.ObjectOf(m.Name)) > 1).ToList())
        {
            // of the corners the triangles use: a mesh may keep the whole part's
            static List<Vector3> Used(MeshData x) => [.. x.Indices.Distinct().Select(i => x.Positions[i])];
            var others = seen.Where(x => x != m && !src.LooseParts.ContainsKey(src.ObjectOf(x.Name))).ToList(); if (others.Sum(x => x.TriangleCount) < 4 * m.TriangleCount) continue;
            var own = Used(m); var rest = others.SelectMany(Used).ToList();
            Vector3 lo = rest.Aggregate(Vector3.Min), hi = rest.Aggregate(Vector3.Max), d = hi - lo, a = own.Aggregate(Vector3.Min), b = own.Aggregate(Vector3.Max), off = Vector3.Abs(a - lo) + Vector3.Abs(b - hi);
            if (off.X > 0.1f * d.X || MathF.Abs(a.Y - lo.Y) > 0.05f * d.Y || MathF.Abs(b.Y - hi.Y) > 0.35f * d.Y) continue;
            float near = 0.03f * d.Length(); bool blank = Unpainted(m) && !others.All(Unpainted); if (!(near > 0) || off.Z > (blank ? 0.7f : 0.4f) * d.Z || Along(own, rest, near) < (blank ? 0.85f : 0.95f) || Along([.. rest.Where(p => p.Y < b.Y)], own, near) < (blank ? 0.6f : 0.85f)) continue;
            src.LooseParts[OwnPart(src, src.Meshes.IndexOf(m), [.. Enumerable.Range(0, m.TriangleCount)])] = Double;
        }
    }

    /// All of it on one spot of the picture: a shape nobody was meant to see in colour, when the rest of the model is painted.
    static bool Unpainted(MeshData m)
    {
        if (m.Uv0.Length < m.VertexCount || m.Indices.Length == 0) return true;
        Vector2 a = new(float.MaxValue), b = new(float.MinValue); foreach (var i in m.Indices) { a = Vector2.Min(a, m.Uv0[i]); b = Vector2.Max(b, m.Uv0[i]); }
        return b.X - a.X < 0.01f && b.Y - a.Y < 0.01f;
    }

    /// The share of <paramref name="pts"/> with a point of <paramref name="of"/> about <paramref name="near"/> away.
    static float Along(List<Vector3> pts, List<Vector3> of, float near)
    {
        (int, int, int) At(Vector3 p) => ((int)MathF.Floor(p.X / near), (int)MathF.Floor(p.Y / near), (int)MathF.Floor(p.Z / near));
        var cells = of.Select(At).ToHashSet();
        return pts.Count(p => { var (x, y, z) = At(p); for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++) for (int c = -1; c <= 1; c++) if (cells.Contains((x + a, y + b, z + c))) return true; return false; }) / (float)Math.Max(1, pts.Count);
    }

    /// A mesh's triangles, piece by piece: those that share a corner's place.
    internal static List<List<int>> Islands(MeshData m)
    {
        var id = new Dictionary<Vector3, int>(); int Id(uint v) => id.TryGetValue(m.Positions[v], out int i) ? i : id[m.Positions[v]] = id.Count;
        var ids = m.Indices.Select(Id).ToArray(); var up = Enumerable.Range(0, id.Count).ToArray(); int Root(int a) { while (up[a] != a) a = up[a] = up[up[a]]; return a; }
        for (int t = 0; t < m.TriangleCount; t++) { up[Root(ids[t * 3 + 1])] = Root(ids[t * 3]); up[Root(ids[t * 3 + 2])] = Root(ids[t * 3]); }
        return [.. Enumerable.Range(0, m.TriangleCount).GroupBy(t => Root(ids[t * 3])).Select(g => g.ToList())];
    }

    /// Eyelids that are a part of their own and lie shut over open eyes in the file (some files): its own game turns
    /// them up, this one's blinks start from open eyes, so the cat slept through everything.
    static void ShutLids(SourceModel src)
    {
        const int K = MeshData.MaxInfluences; bool[] lid = [.. src.Bones.Select(b => Regex.IsMatch(b.Name, "(?<![a-z])eld|eyelid|mabuta", RegexOptions.IgnoreCase))]; if (!lid.Contains(true)) return;
        float On(MeshData m, uint v, bool[] of) { float s = 0; for (int k = 0; k < K; k++) if (m.BoneIndices[v * K + k] is >= 0 and var b && b < of.Length && of[b]) s += m.Weights[v * K + k]; return s; }
        bool[] eye = [.. src.Bones.Select((b, i) => !lid[i] && !Enumerable.Range(0, lid.Length).Any(j => lid[j] && src.Bones[j].Parent == i) && Regex.IsMatch(b.Name, "(?<![a-z])eye(?!lid|brow|lash)", RegexOptions.IgnoreCase))];
        var eyes = new List<Vector3>(); var ball = new List<Vector3>();   // the front of the eyes: its triangles' middles, its corners
        foreach (var m in src.Meshes.Where(m => m.Weights.Length >= m.VertexCount * K))
            for (int t = 0; t < m.TriangleCount; t++)
            {
                uint a = m.Indices[t * 3], b = m.Indices[t * 3 + 1], c = m.Indices[t * 3 + 2]; Vector3 p = m.Positions[a], q = m.Positions[b], r = m.Positions[c];
                if (On(m, a, eye) + On(m, b, eye) + On(m, c, eye) > 1.5f && Vector3.Cross(q - p, r - p).Z > 0) { eyes.Add((p + q + r) / 3); ball.AddRange([p, q, r]); }
            }
        // eyes that hang on the head itself: the parts named so ("chr_eyeL"), none of them on the lids' joints
        if (eyes.Count < 4)
            foreach (var m in src.Meshes.Where(m => m.Weights.Length >= m.VertexCount * K && (EyeName.IsMatch(src.ObjectOf(m.Name)) || m.Material >= 0 && m.Material < src.Materials.Count && EyeName.IsMatch(src.Materials[m.Material].Name)) && !m.Indices.Any(v => On(m, v, lid) > 0)))
                for (int t = 0; t < m.TriangleCount; t++)
                {
                    Vector3 p = m.Positions[m.Indices[t * 3]], q = m.Positions[m.Indices[t * 3 + 1]], r = m.Positions[m.Indices[t * 3 + 2]];
                    if (Vector3.Cross(q - p, r - p).Z > 0) { eyes.Add((p + q + r) / 3); ball.AddRange([p, q, r]); }
                }
        if (eyes.Count < 4) return;
        bool IsEye(MeshData m) => EyeName.IsMatch(src.ObjectOf(m.Name)) || m.Material >= 0 && m.Material < src.Materials.Count && EyeName.IsMatch(src.Materials[m.Material].Name) || m.Weights.Length >= m.VertexCount * K && m.VertexCount > 0 && Enumerable.Range(0, m.VertexCount).Average(v => On(m, (uint)v, eye)) > 0.5f;
        Vector3 lo = eyes.Aggregate(Vector3.Min), hi = eyes.Aggregate(Vector3.Max);
        bool Near(MeshData m, int t)
        {
            Vector3 p = m.Positions[m.Indices[t * 3]], q = m.Positions[m.Indices[t * 3 + 1]], r = m.Positions[m.Indices[t * 3 + 2]], a = Vector3.Min(p, Vector3.Min(q, r)), b = Vector3.Max(p, Vector3.Max(q, r));
            return a.X <= hi.X && b.X >= lo.X && a.Y <= hi.Y && b.Y >= lo.Y && b.Z >= lo.Z;
        }
        for (int i = 0, n = src.Meshes.Count; i < n; i++)
        {
            var m = src.Meshes[i]; if (m.Weights.Length < m.VertexCount * K || src.LooseParts.ContainsKey(src.ObjectOf(m.Name))) continue;
            var all = Enumerable.Range(0, m.TriangleCount).Where(t => Enumerable.Range(0, 3).All(c => On(m, m.Indices[t * 3 + c], lid) > 0.9f)).ToList(); var own = all.Count == 0 ? all : OffHand(src, i, all, 0);
            // a mesh of its own for the lids, its rim on the head
            if (own.Count < m.TriangleCount && m.TriangleCount < 0.2f * src.TriangleCount && m.Indices.Distinct().ToList() is var at && at.Average(v => On(m, v, lid)) > 0.4f && at.Average(v => On(m, v, eye)) < 0.05f) all = own = [.. Enumerable.Range(0, m.TriangleCount)];
            // the same as a loose piece of a bigger part
            if (own.Count == 0 || own.Count < all.Count)
                if (Islands(m).Where(p => p.Count < 0.2f * src.TriangleCount && p.SelectMany(t => Enumerable.Range(0, 3).Select(c => m.Indices[t * 3 + c])).Distinct().ToList() is var at && at.Average(v => On(m, v, lid)) > 0.4f && at.Average(v => On(m, v, eye)) < 0.05f).ToList() is { Count: > 0 } lids)
                    all = own = [.. lids.SelectMany(p => p)];
            if (own.Count == 0 || own.Count < all.Count) continue;   // sewn to the face: lids like a person's
            bool Over(MeshData m, IEnumerable<int> of, Vector3 e)
            {
                foreach (int t in of)
                {
                    Vector3 p = m.Positions[m.Indices[t * 3]], q = m.Positions[m.Indices[t * 3 + 1]], r = m.Positions[m.Indices[t * 3 + 2]]; float d = (q.X - p.X) * (r.Y - p.Y) - (r.X - p.X) * (q.Y - p.Y); if (MathF.Abs(d) < 1e-12f) continue;
                    float u = ((e.X - p.X) * (r.Y - p.Y) - (r.X - p.X) * (e.Y - p.Y)) / d, v = ((q.X - p.X) * (e.Y - p.Y) - (e.X - p.X) * (q.Y - p.Y)) / d;
                    if (u >= 0 && v >= 0 && u + v <= 1 && p.Z + (q.Z - p.Z) * u + (r.Z - p.Z) * v > e.Z) return true;
                }
                return false;
            }
            var bare = eyes.Where(e => !Over(m, own, e)).ToList(); int under = eyes.Count - bare.Count;
            // an eyeball reaches back into the head: what other parts hide of it needs no lid
            if (under >= Math.Max(4, 0.2f * eyes.Count) && under <= 0.85f * eyes.Count)
            {
                var lids = own.ToHashSet(); var rest = src.Meshes.Where(x => !IsEye(x)).Select(x => (x, Of: Enumerable.Range(0, x.TriangleCount).Where(t => !(x == m && lids.Contains(t)) && Near(x, t)).ToList())).Where(x => x.Of.Count > 0).ToList();
                bare.RemoveAll(e => rest.Any(x => Over(x.x, x.Of, e)));
            }
            if (under > 0.85f * (under + bare.Count) && !Raise(m, own)) src.LooseParts[OwnPart(src, i, [.. own])] = Shut;

            // eyeballs that end below the skin's opening: without the lids a hole shows over them, so the lids slide up
            // along their own surface until the eyes look out
            bool Raise(MeshData m, List<int> of)
            {
                var lids = of.ToHashSet(); bool any = false;
                foreach (var piece in Islands(m).Where(p => p.All(lids.Contains)))
                {
                    var at = piece.SelectMany(t => Enumerable.Range(0, 3).Select(c => (int)m.Indices[t * 3 + c])).Distinct().ToList(); float left = at.Min(v => m.Positions[v].X), right = at.Max(v => m.Positions[v].X), low = at.Min(v => m.Positions[v].Y), top = at.Max(v => m.Positions[v].Y);
                    var under = ball.Where(p => p.X >= left && p.X <= right).ToList(); if (under.Count == 0) continue;
                    float end = under.Max(p => p.Y), tall = end - under.Min(p => p.Y), l = under.Min(p => p.X), r = under.Max(p => p.X); if (!(tall > 0) || top - low < 0.5f * tall) continue;
                    float z = under.Where(p => p.Y > end - 0.1f * tall).Average(p => p.Z); int hole = 0; const int Steps = 9;
                    for (int s = 1; s <= Steps; s++)
                    {
                        var e = new Vector3(l + (r - l) * s / (Steps + 1), end + 0.12f * tall, z); if (!Over(m, piece, e)) continue;
                        if (!src.Meshes.Any(x => !IsEye(x) && Over(x, Enumerable.Range(0, x.TriangleCount).Where(t => !(x == m && lids.Contains(t))), e))) hole++;
                    }
                    float edge = end - 0.2f * tall; if (hole < 3 || edge <= low) continue;
                    float k = (top - edge) / (top - low); var old = (Vector3[])m.Positions.Clone();
                    float? Front(float x, float y)
                    {
                        float? best = null;
                        foreach (int t in piece)
                        {
                            Vector3 a = old[m.Indices[t * 3]], b = old[m.Indices[t * 3 + 1]], c = old[m.Indices[t * 3 + 2]]; float d = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y); if (MathF.Abs(d) < 1e-12f) continue;
                            float u = ((x - a.X) * (c.Y - a.Y) - (c.X - a.X) * (y - a.Y)) / d, v = ((b.X - a.X) * (y - a.Y) - (x - a.X) * (b.Y - a.Y)) / d; if (u < -1e-3f || v < -1e-3f || u + v > 1.001f) continue;
                            float f = a.Z + (b.Z - a.Z) * u + (c.Z - a.Z) * v; if (!(best >= f)) best = f;
                        }
                        return best;
                    }
                    float mid = (l + r) / 2; var on = at.Where(v => old[v].X >= l && old[v].X <= r).ToList(); if (on.Count == 0) on = at;
                    foreach (int v in on)
                    {
                        var p = old[v]; float y = top - (top - p.Y) * k, x = p.X; float? was = Front(x, p.Y), now = Front(x, y);
                        for (int s = 0; now == null && s < 20; s++) now = Front(x += (mid - x) * 0.1f, y);   // past the lid's round outline: as deep as the lid beside it
                        m.Positions[v] = new(p.X, y, now is { } n && was is { } w ? p.Z + n - w : p.Z);
                    }
                    // lashes that stand out beside the eye go along with the lid's edge, in their own shape
                    foreach (int v in at.Except(on)) { int by = on.MinBy(o => Vector3.DistanceSquared(old[o], old[v])); m.Positions[v] = old[v] + m.Positions[by] - old[by]; }
                    any = true;
                }
                return any;
            }
        }
    }

    /// A part drawn over another one's very surface with a black and white picture: how an older game added shine.
    /// Drawn as any other part it hides the colours under it.
    static void Shines(SourceModel src)
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue); foreach (var m in src.Meshes) foreach (var p in m.Positions) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        float cell = 0.002f * (hi.Y - lo.Y); if (!(cell > 0) || src.Meshes.Count < 2) return;
        (int, int, int) At(Vector3 p) => ((int)MathF.Round(p.X / cell), (int)MathF.Round(p.Y / cell), (int)MathF.Round(p.Z / cell));
        var by = new Dictionary<(int, int, int), List<int>>(); var sets = new List<HashSet<(int, int, int)>>();
        for (int i = 0; i < src.Meshes.Count; i++) { var s = src.Meshes[i].Positions.Select(At).ToHashSet(); sets.Add(s); foreach (var k in s) { if (!by.TryGetValue(k, out var l)) by[k] = l = []; l.Add(i); } }
        var grey = new Dictionary<int, bool?>();
        bool? Grey(int mat)
        {
            if (grey.TryGetValue(mat, out var g)) return g; g = null;
            if (mat >= 0 && mat < src.Materials.Count && src.Materials[mat] is var sm && (sm.EmbeddedAlbedo is { } e ? e.Rgba : sm.AlbedoFile != null ? Materials.ImageFiles.Load(sm.AlbedoFile, out _)?.Rgba : null) is { } d)
            {
                long sat = 0, n = 0; int low = 255, top = 0; for (int p = 0; p + 3 < d.Length; p += 4 * 7) { int a = Math.Max(d[p], Math.Max(d[p + 1], d[p + 2])), b = Math.Min(d[p], Math.Min(d[p + 1], d[p + 2])); sat += a - b; n++; low = Math.Min(low, a); top = Math.Max(top, a); }
                g = n > 0 && sat < 4 * n && top - low > 100;
            }
            return grey[mat] = g;
        }
        var off = new List<int>(); int total = src.TriangleCount;
        for (int i = 0; i < src.Meshes.Count; i++)
        {
            if (sets[i].Count < 4 || src.LooseParts.ContainsKey(src.ObjectOf(src.Meshes[i].Name))) continue;
            var over = sets[i].SelectMany(k => by[k]).Where(j => j != i && src.Meshes[j].Material != src.Meshes[i].Material).GroupBy(j => j).Where(g => g.Count() > 0.9f * sets[i].Count).Select(g => g.Key).ToList();
            if (over.Count > 0 && Grey(src.Meshes[i].Material) == true && over.Any(j => Grey(src.Meshes[j].Material) == false)) off.Add(i);
        }
        if (off.Sum(i => src.Meshes[i].TriangleCount) > 0.5f * total) return;
        foreach (int i in off) src.LooseParts[OwnPart(src, i, [.. Enumerable.Range(0, src.Meshes[i].TriangleCount)])] = Shine;
    }

    /// The triangles on <paramref name="bones"/> alone start left out.
    static void LeaveOut(SourceModel src, bool[] bones, string why)
    {
        const int K = MeshData.MaxInfluences; if (!bones.Contains(true)) return;
        for (int i = 0, n = src.Meshes.Count; i < n; i++)
        {
            var m = src.Meshes[i]; if (m.Weights.Length < m.VertexCount * K || src.LooseParts.ContainsKey(src.ObjectOf(m.Name))) continue;
            bool On(uint v) { float on = 0, all = 0; for (int k = 0; k < K; k++) { float w = m.Weights[v * K + k]; all += w; if (m.BoneIndices[v * K + k] is >= 0 and var b && b < bones.Length && bones[b]) on += w; } return all > 0 && on > 0.9f * all; }
            var tris = Enumerable.Range(0, m.TriangleCount).Where(t => On(m.Indices[t * 3]) && On(m.Indices[t * 3 + 1]) && On(m.Indices[t * 3 + 2])).ToHashSet();
            if (tris.Count > 0) src.LooseParts[OwnPart(src, i, tris)] = why;
        }
    }

    static IEnumerable<Vector3> Corners(MeshData m) => m.Indices.Select(v => m.Positions[v]);

    /// A plain box about the very origin, where a maker's marker stands: between the feet, whatever it is weighted to
    /// (one held on to the root by 39 % and to both feet by the rest, and stretched between them).
    static bool Marker(List<Vector3> at)
    {
        if (at.Count == 0) return false;
        Vector3 a = at.Aggregate(Vector3.Min), b = at.Aggregate(Vector3.Max); return ((a + b) / 2).Length() < 0.1f * (b - a).Length() && at.Distinct().Count() == 8;
    }

    /// What hangs on bones the game's effects move (FX_Tube_L1_), and the pieces Dragon Ball FighterZ's models keep for
    /// their makers (GDU_BAKE_foot3_B, inside the hips; a small box on the root, between the feet).
    static void Effects(SourceModel src)
    {
        LeaveOut(src, src.Bones.Select(b => Regex.IsMatch(b.Name, "(^|_)BAKE_", RegexOptions.IgnoreCase)).ToArray(), Spare);
        // a material the game never draws ("CMN_Invisible")
        foreach (var o in src.Meshes.GroupBy(m => src.ObjectOf(m.Name)).Where(o => o.All(m => m.Material >= 0 && m.Material < src.Materials.Count && Unseen.IsMatch(src.Materials[m.Material].Name))).ToList())
            if (src.Meshes.Any(m => src.ObjectOf(m.Name) != o.Key)) src.LooseParts[o.Key] = Spare;
        const int K = MeshData.MaxInfluences; int total = src.TriangleCount;
        bool Top(int b) => b >= 0 && b < src.Bones.Count && (src.Bones[b].Parent is var p && (p < 0 || src.Bones[p].Parent < 0)) && src.Bones.Count > 20;
        foreach (var o in src.Meshes.GroupBy(m => src.ObjectOf(m.Name)).Where(o => !src.LooseParts.ContainsKey(o.Key) && o.Sum(m => m.TriangleCount) <= 12 && total > 2000))
        {
            float on = 0, all = 0; foreach (var m in o) for (int k = 0; k < m.Weights.Length && k < m.VertexCount * K; k++) { all += m.Weights[k]; if (Top(m.BoneIndices[k])) on += m.Weights[k]; }
            if (all > 0 && on >= 0.4f * all || Marker([.. o.SelectMany(Corners)])) src.LooseParts[o.Key] = Spare;
        }
        // the same box inside the body's own part, by its material (a closed box all on the root, or right at the origin)
        foreach (var m in src.Meshes.Where(m => m.TriangleCount <= 12 && total > 2000 && !src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) && src.Meshes.Any(x => x != m && src.ObjectOf(x.Name) == src.ObjectOf(m.Name))).ToList())
        {
            float on = 0, all = 0; foreach (var v in m.Indices.Distinct()) for (int k = 0; k < K && v * K + k < m.Weights.Length; k++) { all += m.Weights[v * K + k]; if (Top(m.BoneIndices[v * K + k])) on += m.Weights[v * K + k]; }
            if (all > 0 && on >= 0.4f * all || Marker([.. Corners(m)])) src.LooseParts[OwnPart(src, src.Meshes.IndexOf(m), [.. Enumerable.Range(0, m.TriangleCount)])] = Spare;
        }
        // "FX_Tube", and a star between the feet (c_st1) and a shadow over the eyes (_10_kage1)
        var fx = src.Bones.Select(b => Regex.IsMatch(b.Name, "^((FX|EFF|VFX)_|c_st\\d+$)", RegexOptions.IgnoreCase)).ToArray();
        foreach (var o in src.Meshes.Select(m => src.ObjectOf(m.Name)).Distinct().Where(o => Regex.IsMatch(o, @"(?<![a-z])kage(?![a-z])", RegexOptions.IgnoreCase)).ToList()) if (src.Meshes.Any(m => src.ObjectOf(m.Name) != o)) src.LooseParts[o] = Effect;
        LeaveOut(src, fx, Effect);
    }

    /// A card of a few triangles bigger than all the rest: a shadow or a glow.
    static void Cards(SourceModel src)
    {
        Named(src); Doubles(src); DoublesInside(src);
        Effects(src); LeaveOut(src, BoneMapper.SecondHands(src, [.. src.Bones.Select(b => NameClassifier.Classify(b.Name))]), SecondHands);
        foreach (var o in src.Meshes.GroupBy(m => src.ObjectOf(m.Name)))
            if (o.All(m => m.Material >= 0 && m.Material < src.Materials.Count && src.Materials[m.Material].NoSheet)) src.LooseParts[o.Key] = o.All(m => Layer(src, m, "glow")) ? Effect : Marks;
            // the layer goes by the body's name, only its material is its own
            else foreach (var m in o.Where(m => m.Material >= 0 && m.Material < src.Materials.Count && src.Materials[m.Material].NoSheet).ToList())
                src.LooseParts[OwnPart(src, src.Meshes.IndexOf(m), [.. Enumerable.Range(0, m.TriangleCount)])] = Marks;
        foreach (var (i, tris) in EyeShells.Of(src)) if (!src.LooseParts.ContainsKey(src.ObjectOf(src.Meshes[i].Name))) src.LooseParts[OwnPart(src, i, tris)] = EyeShell;
        foreach (var (i, tris) in EyeCovers.Of(src)) src.LooseParts[OwnPart(src, i, tris)] = EyeCover;
        static Vector3 Span(IEnumerable<MeshData> l) { Vector3 a = new(float.MaxValue), b = new(float.MinValue); foreach (var m in l) foreach (var p in m.Positions) { a = Vector3.Min(a, p); b = Vector3.Max(b, p); } return b - a; }
        foreach (var o in src.Meshes.GroupBy(m => src.ObjectOf(m.Name)).Where(o => !src.LooseParts.ContainsKey(o.Key)).ToList())
            if (o.Sum(m => m.TriangleCount) <= 4 && src.Meshes.Any(m => m.TriangleCount > 4) && Span(o).Length() > Span(src.Meshes.Where(m => src.ObjectOf(m.Name) != o.Key)).Length())
                src.LooseParts[o.Key] = Card;
    }

    /// Only the expressions: for a body whose parts may well float (a round character's hands and feet).
    public static List<string> OneExpression(SourceModel src)
    {
        src.LooseParts.Clear(); var notes = new List<string>();
        if (src.AutoRigged || src.Bones.Count == 0) Wielded(src);   // found before: with a rod in its hand the figure isn't read as one
        float lo = float.MaxValue, hi = float.MinValue; foreach (var m in src.Meshes) foreach (var p in m.Positions) { lo = MathF.Min(lo, p.Y); hi = MathF.Max(hi, p.Y); }
        if (hi > lo) Variants(src, notes, hi - lo);
        Cards(src);
        const int K = MeshData.MaxInfluences;
        foreach (var o in src.Meshes.GroupBy(m => src.ObjectOf(m.Name)).Where(o => !src.LooseParts.ContainsKey(o.Key)).ToList())
        {
            // a part on bones named as something carried (an umbrella on r_prop1)
            float all = 0, carried = 0;
            foreach (var m in o)
                for (int i = 0; i < m.Weights.Length && i < m.VertexCount * K; i++)
                {
                    float w = m.Weights[i]; if (w <= 0) continue;
                    all += w; for (int b = m.BoneIndices[i], n = 0; b >= 0 && b < src.Bones.Count && n++ < 64; b = src.Bones[b].Parent) if (Carried.IsMatch(src.Bones[b].Name)) { carried += w; break; }
                }
            if (all > 0 && carried > 0.9f * all && o.Sum(m => m.TriangleCount) < 0.5f * src.TriangleCount) src.LooseParts[o.Key] = Held;
        }
        return Said(src, notes);
    }

    /// A second body in the file (the character curled up in its shell): many parts, all on one bone the skeleton has no use for,
    /// about as tall as the trunk they lie over.
    static void OtherForm(SourceModel src, int[] s2t)
    {
        const int K = MeshData.MaxInfluences; int total = src.TriangleCount; var by = new Dictionary<int, List<MeshData>>();
        foreach (var m in src.Meshes)
        {
            if (m.Weights.Length < m.VertexCount * K || src.LooseParts.ContainsKey(src.ObjectOf(m.Name))) continue;
            int one = -2; for (int i = 0; i < m.VertexCount * K && one != -1; i++) if (m.Weights[i] > 0.01f) one = one == -2 || one == m.BoneIndices[i] ? m.BoneIndices[i] : -1;
            if (one >= 0 && one < s2t.Length && s2t[one] < 0 && src.Bones.All(b => b.Parent != one)) { if (!by.TryGetValue(one, out var l)) by[one] = l = []; l.Add(m); }
        }
        static (Vector3 Lo, Vector3 Hi) Box(IEnumerable<MeshData> l) { Vector3 a = new(float.MaxValue), b = new(float.MinValue); foreach (var m in l) foreach (var p in m.Positions) { a = Vector3.Min(a, p); b = Vector3.Max(b, p); } return (a, b); }
        foreach (var (_, l) in by)
        {
            int tris = l.Sum(m => m.TriangleCount); if (l.Count < 6 || tris < 0.08f * total || tris > 0.5f * total) continue;
            var (a, b) = Box(l); var (c, d) = Box(src.Meshes.Except(l)); if (b.Y - a.Y < 0.4f * (d.Y - c.Y)) continue;
            foreach (var m in l) src.LooseParts[src.ObjectOf(m.Name)] = Variant;
        }
    }

    /// The triangles of something held, without those sewn to the rest of their mesh: that is the hand itself, on bones of
    /// its own (a right hand whose grip bone carries the weapon). So is a piece no bigger than a hand with its
    /// like on the other side: a hand that is a piece of its own.
    static List<int> OffHand(SourceModel src, int mesh, List<int> tris, float hand)
    {
        var m = src.Meshes[mesh]; if (tris.Count == m.TriangleCount || Carried.IsMatch(m.Name)) return tris;
        var on = tris.ToHashSet(); (int, int, int) At(uint v) { var p = m.Positions[v]; return ((int)MathF.Round(p.X * 1e4f), (int)MathF.Round(p.Y * 1e4f), (int)MathF.Round(p.Z * 1e4f)); }
        var id = new Dictionary<(int, int, int), int>(); int Id(uint v) { var k = At(v); return id.TryGetValue(k, out int i) ? i : id[k] = id.Count; }
        var ids = m.Indices.Select(Id).ToArray(); var up = Enumerable.Range(0, id.Count).ToArray(); int Root(int a) { while (up[a] != a) a = up[a] = up[up[a]]; return a; }
        for (int t = 0; t < m.TriangleCount; t++) { up[Root(ids[t * 3 + 1])] = Root(ids[t * 3]); up[Root(ids[t * 3 + 2])] = Root(ids[t * 3]); }
        var pieces = Enumerable.Range(0, m.TriangleCount).GroupBy(t => Root(ids[t * 3])).Select(g => { var p = g.SelectMany(t => Enumerable.Range(0, 3).Select(c => m.Positions[m.Indices[t * 3 + c]])).ToList(); return (Tris: g.ToList(), Lo: p.Aggregate(Vector3.Min), Hi: p.Aggregate(Vector3.Max)); }).ToList();
        float cx = (src.Meshes.Min(x => x.Positions.Length == 0 ? 0 : x.Positions.Min(p => p.X)) + src.Meshes.Max(x => x.Positions.Length == 0 ? 0 : x.Positions.Max(p => p.X))) / 2, near = 0.1f * hand;
        foreach (var p in pieces.Where(p => p.Tris.All(on.Contains) && (p.Hi - p.Lo) is var d && MathF.Max(d.X, MathF.Max(d.Y, d.Z)) < hand && p.Tris.Count >= 20))
            if (pieces.Any(q => !on.Contains(q.Tris[0]) && Math.Abs(q.Tris.Count - p.Tris.Count) <= 0.1f * p.Tris.Count && MathF.Abs(2 * cx - q.Lo.X - p.Hi.X) < near && MathF.Abs(2 * cx - q.Hi.X - p.Lo.X) < near && MathF.Abs(q.Lo.Y - p.Lo.Y) < near && MathF.Abs(q.Hi.Z - p.Hi.Z) < near)) on.ExceptWith(p.Tris);
        var sewn = new HashSet<(int, int, int)>(); for (int t = 0; t < m.TriangleCount; t++) if (!on.Contains(t)) for (int c = 0; c < 3; c++) sewn.Add(At(m.Indices[t * 3 + c]));
        for (bool more = true; more;)
        {
            more = false;
            foreach (int t in on.ToList())
                if (Enumerable.Range(0, 3).Any(c => sewn.Contains(At(m.Indices[t * 3 + c])))) { on.Remove(t); for (int c = 0; c < 3; c++) sewn.Add(At(m.Indices[t * 3 + c])); more = true; }
        }
        return [.. on];
    }

    static List<string> Said(SourceModel src, List<string> notes)
    {
        foreach (var y in src.LooseParts.GroupBy(x => x.Value))
            notes.Add($"left out, {y.Key}: {string.Join(", ", y.Select(x => x.Key).Order(StringComparer.Ordinal))} (tick it in the Parts list to keep it)");
        return notes;
    }

    /// Faces, mouths and hands a game shows one at a time, all in the file at once: the plain one stays. Three or more parts
    /// in one place, named like expressions; the layers of an eye aren't.
    static void Variants(SourceModel src, List<string> notes, float height)
    {
        var parts = src.Meshes.Select(m => src.ObjectOf(m.Name)).Distinct().Where(o => !src.HiddenInFile.Contains(o) && !src.LooseParts.ContainsKey(o)).Select(o =>
        {
            var p = src.Meshes.Where(m => src.ObjectOf(m.Name) == o).SelectMany(m => m.Positions).ToList();
            return (Name: o, Lo: p.Aggregate(new Vector3(float.MaxValue), Vector3.Min), Hi: p.Aggregate(new Vector3(float.MinValue), Vector3.Max));
        }).ToList();
        if (parts.Count < 3 || !parts.Any(p => Expression.IsMatch(p.Name) || State.IsMatch(p.Name))) return;
        static float Vol(Vector3 d, float e) => d.X < -e || d.Y < -e || d.Z < -e ? 0 : MathF.Max(d.X, e) * MathF.Max(d.Y, e) * MathF.Max(d.Z, e);
        float e0 = 0.004f * height;
        var groups = new List<List<(string Name, Vector3 Lo, Vector3 Hi)>>();
        foreach (var p in parts.Where(p => Expression.IsMatch(p.Name) || p.Name.Contains("hand", StringComparison.OrdinalIgnoreCase) || parts.Count(q => Expression.IsMatch(q.Name)) >= 3))
        {
            var g = groups.FirstOrDefault(g => { var q = g[0]; float both = Vol(Vector3.Min(p.Hi, q.Hi) - Vector3.Max(p.Lo, q.Lo), e0); return both > 0.45f * (Vol(p.Hi - p.Lo, e0) + Vol(q.Hi - q.Lo, e0) - both); });
            if (g == null) groups.Add([p]); else g.Add(p);
        }
        foreach (var g in groups.Where(g => g.Count >= 3 && g.Count(p => Expression.IsMatch(p.Name)) >= 2))
        {
            var keep = g.OrderByDescending(p => Plain.IsMatch(p.Name)).ThenBy(p => Passing.IsMatch(p.Name)).ThenBy(p => p.Name, StringComparer.Ordinal).First();
            foreach (var p in g.Where(p => p.Name != keep.Name)) src.LooseParts[p.Name] = Variant;
        }
        // Smash names every part by the state it shows in: those of a blow or a special move, when the plain ones are there
        var states = parts.Where(p => !src.LooseParts.ContainsKey(p.Name) && (p.Name.Contains("_VIS", StringComparison.Ordinal) || State.IsMatch(p.Name)) && Passing.IsMatch(p.Name)).ToList();
        if (states.Count < parts.Count(p => !src.LooseParts.ContainsKey(p.Name)))
            foreach (var p in states) src.LooseParts[p.Name] = Variant;
    }

    static readonly Regex Changed = new(@"^(.*hair.*?)_?(evil|dark|awak\w*|rage|burst|berserk)$", RegexOptions.IgnoreCase);

    /// Two heads of hair on one head: "HairEvil" is for a special move, where the plain "Hair" is there as well.
    static void OtherHair(SourceModel src)
    {
        string Of(MeshData m) => Regex.Replace(src.Materials[m.Material].Name, @" \(\d+\)$", "");
        var plain = src.Meshes.Where(m => !src.HiddenInFile.Contains(src.ObjectOf(m.Name))).Select(Of).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var m in src.Meshes.Where(m => Changed.Match(Of(m)) is { Success: true } c && plain.Contains(c.Groups[1].Value)).ToList()) src.LooseParts.TryAdd(src.ObjectOf(m.Name), Variant);
    }

    /// Makes the triangles of a mesh a part of their own (the whole mesh when they are all of it); returns the part's name.
    static string OwnPart(SourceModel src, int mesh, HashSet<int> tris)
    {
        var m = src.Meshes[mesh]; string obj = src.ObjectOf(m.Name);
        bool alone = src.Meshes.Count(x => src.ObjectOf(x.Name) == obj) == 1;
        if (tris.Count == m.TriangleCount)
        {
            if (alone) return obj;
            src.PartObject[m.Name] = m.Name == obj ? Free(src, obj + " (loose)") : m.Name;
            return src.PartObject[m.Name];
        }
        string name = Free(src, obj + " (loose)");
        src.Meshes.Add(Cut(m, tris.Contains, name));
        src.Meshes[mesh] = Cut(m, t => !tris.Contains(t), m.Name);
        return name;
    }

    static string Free(SourceModel src, string name)
    {
        string s = name; for (int i = 2; src.Meshes.Any(m => m.Name == s || src.ObjectOf(m.Name) == s); i++) s = $"{name} {i}";
        return s;
    }

    static MeshData Cut(MeshData m, Func<int, bool> keep, string name)
    {
        const int K = MeshData.MaxInfluences;
        var at = new Dictionary<uint, uint>(); var verts = new List<int>(); var idx = new List<uint>();
        for (int t = 0; t < m.TriangleCount; t++)
            if (keep(t)) for (int c = 0; c < 3; c++)
            {
                uint v = m.Indices[t * 3 + c];
                if (!at.TryGetValue(v, out uint o)) { at[v] = o = (uint)verts.Count; verts.Add((int)v); }
                idx.Add(o);
            }
        var vs = verts.ToArray();
        T[] Pick<T>(T[] a) => a.Length == m.VertexCount ? Array.ConvertAll(vs, v => a[v]) : a;
        T[] PickK<T>(T[] a) { if (a.Length < m.VertexCount * K) return a; var r = new T[vs.Length * K]; for (int i = 0; i < vs.Length; i++) Array.Copy(a, vs[i] * K, r, i * K, K); return r; }
        var d = new MeshData
        {
            Name = name, Material = m.Material, Positions = Pick(m.Positions), Normals = Pick(m.Normals), Tangents = m.Tangents is { } tg ? Pick(tg) : null, Uv0 = Pick(m.Uv0),
            Indices = [.. idx], BoneIndices = PickK(m.BoneIndices), Weights = PickK(m.Weights),
        };
        d.CopyOptionalFrom(m, vs);
        return d;
    }
}
