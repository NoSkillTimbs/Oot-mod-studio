using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Preview;

namespace OotModStudio.Import.Rig;

/// What kind of body a model has.
public enum BodyKind { Person, Legless, Round, Creature, Other }

/// The first look at an imported model, before any bone is matched: what kind of body it is and where, going by its shape
/// alone, its joints must be. The bone names come second: where they say nothing, or the file has no bone for a joint, the
/// key points decide (<see cref="Fill"/>, <see cref="Place"/>). The model is only looked at, never changed.
public sealed class ShapeReview
{
    public BodyKind Kind { get; private set; } = BodyKind.Other;

    /// The joints by the game's bone names, in the file's own space; empty when the shape doesn't show two arms.
    public IReadOnlyDictionary<string, Vector3> Points { get; private init; } = new Dictionary<string, Vector3>();

    public float Height { get; private init; }

    /// One line for the import screen and the log.
    public string Summary => Kind switch
    {
        BodyKind.Round => "shape: a round body with short arms and feet",
        BodyKind.Legless => "shape: a figure with two arms and no legs; it floats",
        BodyKind.Creature => "shape: a creature, not built like a person; it can't move like one",
        BodyKind.Person => "shape: a person with two arms and two legs" + (Points.Count > 0 ? $"; {Points.Count} key points found on it" : "; its clothes or pose hide the joints, so its bones decide"),
        _ => "shape: not built like a person (no two arms and two legs were found); it can only follow the character's body and head as a whole",
    };

    static readonly (string Own, string Game)[] Names =
    [
        ("Hips", "Waist"), ("Spine", "Spine_1"), ("Chest", "Spine_2"), ("Neck", "Neck"), ("Head", "Head"),
        ("LeftArm", "Arm_1_L"), ("LeftForeArm", "Arm_2_L"), ("LeftHand", "Wrist_L"), ("LeftUpLeg", "Leg_1_L"), ("LeftLeg", "Leg_2_L"), ("LeftFoot", "Ankle_L"),
        ("RightArm", "Arm_1_R"), ("RightForeArm", "Arm_2_R"), ("RightHand", "Wrist_R"), ("RightUpLeg", "Leg_1_R"), ("RightLeg", "Leg_2_R"), ("RightFoot", "Ankle_R"),
    ];

    static readonly string[][] Limbs = [["Arm_1", "Arm_2", "Wrist"], ["Leg_1", "Leg_2", "Ankle"]];

    public static ShapeReview Of(SourceModel src)
    {
        var copy = new SourceModel { File = src.File };
        foreach (var m in src.Meshes)
            if (!src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) && !src.HiddenInFile.Contains(src.ObjectOf(m.Name)))
                copy.Meshes.Add(new MeshData { Name = m.Name, Positions = m.Positions, Indices = m.Indices });
        var pts = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        if (AutoRig.Apply(copy, jointsOnly: true))
            foreach (var (own, game) in Names) if (copy.Bones.Find(b => b.Name == own) is { } b) pts[game] = b.BindWorld.Translation;
        float lo = float.MaxValue, hi = float.MinValue; foreach (var m in copy.Meshes) foreach (var p in m.Positions) { lo = MathF.Min(lo, p.Y); hi = MathF.Max(hi, p.Y); }
        return new ShapeReview { Points = pts, Height = MathF.Max(0, hi - lo), Kind = RoundBody.IsRound(src) ? BodyKind.Round : pts.Count > 0 ? BodyKind.Person : BodyKind.Other };
    }

    /// The file's skeleton lies in a heap below the body it should move (an automatic rig that failed: shoulders and head at
    /// ankle height), so every turn would throw the body about: the joints that carry skin span next to nothing of it, and
    /// most of the skin is far above all of them.
    public static bool HeapedSkeleton(SourceModel src)
    {
        if (src.Bones.Count < 8 || src.FromN64 || src.AutoRigged) return false;
        float lo = float.MaxValue, hi = float.MinValue; foreach (var m in src.Meshes) foreach (var p in m.Positions) { lo = MathF.Min(lo, p.Y); hi = MathF.Max(hi, p.Y); }
        float tall = hi - lo; if (!(tall > 1e-6f)) return false;
        const int K = MeshData.MaxInfluences; var skin = new HashSet<int>(); int all = 0;
        foreach (var m in src.Meshes) { all += m.VertexCount; for (int i = 0; i < m.Weights.Length && i < m.VertexCount * K; i++) if (m.Weights[i] > 0.05f && m.BoneIndices[i] is >= 0 and var b && b < src.Bones.Count) skin.Add(b); }
        if (skin.Count < 6 || all == 0) return false;
        var ys = skin.Select(b => src.Bones[b].BindWorld.Translation.Y).ToList(); float top = ys.Max();
        if (top - ys.Min() > 0.3f * tall) return false;
        return src.Meshes.Sum(m => m.Positions.Count(p => p.Y > top + 0.15f * tall)) > 0.5f * all;
    }

    /// Takes such a skeleton off, so the body gets one made from its shape (<see cref="AutoRig"/>).
    public static void DropHeapedSkeleton(SourceModel src)
    {
        if (!HeapedSkeleton(src)) return;
        src.Bones.Clear();
        foreach (var m in src.Meshes) { Array.Clear(m.BoneIndices); Array.Clear(m.Weights); }
        src.Warnings.RemoveAll(w => w.StartsWith("No skin weights:", StringComparison.Ordinal));
        src.Warnings.Add("the file's skeleton lies in a heap at the model's feet and would tear it apart, so it isn't used");
    }

    static readonly Regex Trim = new(@"hair|skirt|skt|skart|cloth|cape|mant|mnt|coat|tail|ribbon|prop|weapon|sword|shield|ear|wing|sleeve|sode|acc|helper|twist|roll|ik|end$|nub", RegexOptions.IgnoreCase);

    /// Gives the arms and legs the names left without a bone the source bones that sit at the shape's joints: only bones
    /// that carry skin, in line with what is matched already. <paramref name="guessed"/>: a match made without a name.
    internal void Fill(SourceModel src, int[] s2t, PreviewModel target, Func<int, bool> guessed, Action<int, int, string> set)
    {
        if (Points.Count == 0 || src.Bones.Count == 0) return;
        int n = src.Bones.Count; var live = new bool[n];
        foreach (var m in src.Meshes) for (int k = 0; k < m.BoneIndices.Length; k++) if (m.Weights[k] > 0 && m.BoneIndices[k] is >= 0 and var b && b < n) live[b] = true;
        bool Under(int b, int a) { for (int c = 0; b >= 0 && c <= n; b = src.Bones[b].Parent, c++) if (b == a) return true; return false; }
        int At(string g) => target.Bone(g) is >= 0 and var t ? Array.IndexOf(s2t, t) : -1;
        Vector3 P(int b) => src.Bones[b].BindWorld.Translation;
        int head = At("Head");
        // what the head or both sides hang from is the trunk, never a limb
        var carries = new bool[n]; var below = new int[n];
        for (int i = n - 1; i >= 0; i--)
        {
            int l = i, c = 0; while (c++ <= n && src.Bones[l].Parent >= 0) { l = src.Bones[l].Parent; if (i == head) carries[l] = true; else below[l] |= SideOf(P(i)); }
        }
        for (int i = 0; i < n; i++) carries[i] |= below[i] == 3;
        int SideOf(Vector3 p) { float x = p.X - Points["Waist"].X; return MathF.Abs(x) < 0.03f * Height ? 0 : x > 0 ? 1 : 2; }
        // the trunk of a body without legs, which the hips are found by: from its lowest bone to the one the arms hang from
        if (At("Waist") < 0 && head >= 0 && At("Arm_1_L") is >= 0 and var al && At("Arm_1_R") is >= 0 and var ar)
        {
            int chest = al; while (chest >= 0 && !(chest != al && Under(ar, chest))) chest = src.Bones[chest].Parent;
            int low = chest; while (low >= 0 && src.Bones[low].Parent is >= 0 and var q && s2t[q] < 0 && P(q).Y > Points["Waist"].Y - 0.25f * Height && P(q).Y < P(chest).Y) low = q;
            if (low >= 0 && s2t[low] < 0) { set(low, target.Bone("Waist"), "the lowest bone of the trunk"); if (chest != low && s2t[chest] < 0 && At("Spine_2") < 0) set(chest, target.Bone("Spine_2"), "the arms hang from it"); }
        }
        // the bones' left is the shape's left, or the shape was read facing the other way
        float turned = new[] { "Arm_1", "Arm_2", "Wrist", "Leg_1", "Leg_2", "Ankle" }.Sum(g => At(g + "_L") is >= 0 and var l && At(g + "_R") is >= 0 and var r ? MathF.Sign((P(l).X - P(r).X) * (Points[g + "_L"].X - Points[g + "_R"].X)) : 0);
        foreach (var chain in Limbs)
            foreach (var side in new[] { "_L", "_R" })
            {
                string from = turned < 0 ? side == "_L" ? "_R" : "_L" : side;
                // a match by the bones' order alone that sits at another joint of the limb (an arm's last bone at its elbow,
                // taken for the hand): let go, so the shape says which it is
                foreach (var g in chain)
                    if (At(g + side) is >= 0 and var b && guessed(b) && chain.Any(c => c != g && At(c + side) < 0 && Vector3.Distance(P(b), Points[c + from]) < 0.6f * Vector3.Distance(P(b), Points[g + from]) && Vector3.Distance(P(b), Points[c + from]) < 0.09f * Height))
                        set(b, -1, "");
                for (int k = 0; k < chain.Length; k++)
                {
                    int t = target.Bone(chain[k] + side); if (t < 0 || At(chain[k] + side) >= 0) continue;
                    var at = Points[chain[k] + from]; int up = -1, down = -1;
                    for (int q = k - 1; q >= 0 && up < 0; q--) up = At(chain[q] + side);
                    for (int q = k + 1; q < chain.Length && down < 0; q++) down = At(chain[q] + side);
                    int best = -1; float bd = 0.09f * Height;
                    for (int i = 0; i < n; i++)
                    {
                        if (s2t[i] >= 0 || carries[i] || !live[i] || Trim.IsMatch(src.Bones[i].Name) || head >= 0 && Under(i, head)) continue;
                        if (up >= 0 && (i == up || !Under(i, up)) || down >= 0 && (i == down || !Under(down, i))) continue;
                        // nearer to another joint of the limb: that one's
                        float d = Vector3.Distance(P(i), at);
                        if (d < bd && !chain.Any(c => c != chain[k] && At(c + side) < 0 && Vector3.Distance(P(i), Points[c + from]) < d)) { bd = d; best = i; }
                    }
                    if (best >= 0) set(best, t, $"sits where the shape bends ({chain[k].Replace('_', ' ')}, {bd / Height:P0} of the height off)");
                }
            }
    }

    /// Puts the arm and leg joints the file has no bone for where the shape bends (Link's own distances would put a short
    /// figure's knee under the floor). <paramref name="toGame"/> takes a point of the file, moved with the given source bone.
    internal int Place(int[] s2t, SourceModel src, PreviewModel target, Dictionary<string, Vector3> joints, Func<Vector3, int, Vector3> toGame)
    {
        if (Points.Count == 0) return 0;
        int put = 0;
        int At(string g) => target.Bone(g) is >= 0 and var t ? Array.IndexOf(s2t, t) : -1;
        foreach (var chain in Limbs)
        {
            // which way the shape was read: by the limb's first matched pair
            bool turned = At(chain[0] + "_L") is >= 0 and var l && At(chain[0] + "_R") is >= 0 and var r
                && (src.Bones[l].BindWorld.Translation.X - src.Bones[r].BindWorld.Translation.X) * (Points[chain[0] + "_L"].X - Points[chain[0] + "_R"].X) < 0;
            foreach (var side in new[] { "_L", "_R" })
            {
                int on = At(chain[0] + side); if (on < 0) continue;
                string from = turned ? side == "_L" ? "_R" : "_L" : side;
                for (int k = 1; k < chain.Length; k++)
                {
                    int own = At(chain[k] + side); if (own >= 0) { on = own; continue; }
                    if (target.Bone(chain[k] + side) >= 0 && joints.TryAdd(chain[k] + side, toGame(Points[chain[k] + from], on))) put++;
                }
            }
        }
        return put;
    }

    internal const string CreatureRefusal = "This model is a creature, not a person, so it can't be put on a character with arms and legs.";
    internal const string CreatureHint = "Its body isn't built like a person's, and a person's animations would tear it apart. Choose an animal, or another model for this character.";

    /// A beast whose joints carry a person's names: its head is in front of its hips, not over them, or its body is more than
    /// twice as long as high and nearly all of it far from any limb. Measured: people have the head 0.19-0.40 of their
    /// height over the hips, and even one with a long tail or a cape is 1.1 times as long as high.
    internal static bool IsCreature(SourceModel src, RigMapping map, PreviewModel target)
    {
        Vector3? At(string g) => target.Bone(g) is >= 0 and var t && Array.IndexOf(map.SourceToTarget, t) is >= 0 and var b ? src.Bones[b].BindWorld.Translation : null;
        var body = src.Meshes.Where(m => !src.LooseParts.ContainsKey(src.ObjectOf(m.Name)) && !src.HiddenInFile.Contains(src.ObjectOf(m.Name))).ToList();
        var y = body.SelectMany(m => m.Positions).Select(p => p.Y).Order().ToList(); var z = body.SelectMany(m => m.Positions).Select(p => p.Z).Order().ToList(); if (y.Count < 8) return false;
        float Reach(List<float> v) => v[^(v.Count / 200 + 1)] - v[v.Count / 200]; float h = Reach(y); if (!(h > 1e-4f)) return false;
        if (At("Waist") is { } hips && At("Head") is { } head && head.Y - hips.Y < 0.1f * h && new Vector2(head.X - hips.X, head.Z - hips.Z).Length() > 0.2f * h) return true;
        if (Reach(z) < 2 * h) return false;
        var limbs = new List<(Vector3 A, Vector3 B)>(); void Limb(string a, string b) { if (At(a) is { } p && At(b) is { } q) limbs.Add((p, q)); }
        foreach (var s in new[] { "_L", "_R" }) { Limb("Arm_1" + s, "Arm_2" + s); Limb("Arm_2" + s, "Wrist" + s); Limb("Leg_1" + s, "Leg_2" + s); Limb("Leg_2" + s, "Ankle" + s); }
        Limb("Waist", "Spine_2"); Limb("Waist", "Neck"); Limb("Waist", "Head"); if (limbs.Count == 0) return false;
        bool Far(Vector3 p) => limbs.All(l => { var v = l.B - l.A; float t = v.LengthSquared() < 1e-9f ? 0 : Math.Clamp(Vector3.Dot(p - l.A, v) / v.LengthSquared(), 0, 1); return Vector3.Distance(p, l.A + v * t) > 0.15f * h; });
        double far = 0, all = 0;
        foreach (var m in body)
            for (int t = 0; t < m.TriangleCount; t++)
            {
                Vector3 a = m.Positions[m.Indices[t * 3]], b = m.Positions[m.Indices[t * 3 + 1]], c = m.Positions[m.Indices[t * 3 + 2]];
                double size = Vector3.Cross(b - a, c - a).Length(); all += size; if (Far((a + b + c) / 3)) far += size;
            }
        return far > 0.7 * all;
    }

    /// What the matched bones add: a figure whose clothes hide its shape is a person by its bones; arms without legs float.
    internal void Settle(SourceModel src, RigMapping map, PreviewModel target)
    {
        if (Kind == BodyKind.Round) return;
        if (IsCreature(src, map, target)) { Kind = BodyKind.Creature; return; }
        bool Has(string g) => target.Bone(g) is >= 0 and var t && Array.IndexOf(map.SourceToTarget, t) >= 0;
        bool arms = Has("Arm_1_L") && Has("Arm_1_R"), legs = Has("Leg_1_L") && Has("Leg_1_R");
        if (arms && legs) Kind = BodyKind.Person;
        else if (arms && Has("Head") && !Has("Leg_1_L") && !Has("Leg_1_R") && target.Bone("Leg_1_L") >= 0) Kind = BodyKind.Legless;
        else if (map.SourceToTarget.Length > 0 && !arms) Kind = BodyKind.Other;
    }
}
