using System.Numerics;

namespace OotModStudio.Import.Source.N64;

public sealed class N64Limb
{
    public string Name = "";
    public Vector3 JointPos;            // N64 units, in the parent's (rotated) frame; the root's is its model-space position
    public int Child = 0xFF, Sibling = 0xFF;
    public uint Dl, DlFar;              // segmented display list addresses (object files); 0 = none
    public string? DlPath, DlFarPath;   // SoH resource paths
    public Vector3 RestRotation;        // radians, applied X then Y then Z (OoT's Matrix_TranslateRotateZYX order)
    public bool HasDl => Dl != 0 || !string.IsNullOrEmpty(DlPath);
}

/// An OoT skeleton (SkeletonHeader / FlexSkeletonHeader over StandardLimb or LodLimb): limbs with joint offsets,
/// child and sibling links, and a display list each, drawn in that limb's space.
public sealed class N64Skeleton
{
    public List<N64Limb> Limbs { get; } = [];
    public bool LodLimbs { get; set; }
    public string Source { get; set; } = "";
    /// Link's skeleton (21 limbs, the player's layout): named after the player limbs and posed standing.
    public LinkAge? Link { get; set; }

    public int[] Parents()
    {
        var p = Enumerable.Repeat(-1, Limbs.Count).ToArray();
        foreach (int i in DrawOrder())
        {
            int c = Limbs[i].Child;
            while (c != 0xFF && c < Limbs.Count && p[c] == -1 && c != 0) { p[c] = i; c = Limbs[c].Sibling; }
        }
        return p;
    }

    /// Depth-first from limb 0: the limb, its children, then its siblings (the order the game draws and fills
    /// matrix slots in).
    public List<int> DrawOrder()
    {
        var order = new List<int>();
        var seen = new HashSet<int>();
        void Visit(int i, int depth)
        {
            while (i != 0xFF && i < Limbs.Count && seen.Add(i) && depth < 256)
            {
                order.Add(i);
                Visit(Limbs[i].Child, depth + 1);
                i = Limbs[i].Sibling;
            }
        }
        if (Limbs.Count > 0) Visit(0, 0);
        return order;
    }

    /// Segment 0x0D matrix slot -> limb: one slot per limb with a display list, in draw order (SkelAnime_DrawFlex*).
    public int[] MatrixSlots() => DrawOrder().Where(i => Limbs[i].HasDl).ToArray();

    /// Rest-pose model-space matrices (row vectors, N64 units): world = R(rest) * T(joint) * parentWorld.
    public Matrix4x4[] RestWorld()
    {
        var par = Parents();
        var w = new Matrix4x4[Limbs.Count];
        var done = new bool[Limbs.Count];
        foreach (int i in DrawOrder().Concat(Enumerable.Range(0, Limbs.Count)))
        {
            if (done[i]) continue;
            var l = Limbs[i];
            var local = Matrix4x4.CreateRotationX(l.RestRotation.X) * Matrix4x4.CreateRotationY(l.RestRotation.Y)
                      * Matrix4x4.CreateRotationZ(l.RestRotation.Z) * Matrix4x4.CreateTranslation(l.JointPos);
            w[i] = par[i] >= 0 && done[par[i]] ? local * w[par[i]] : local;
            done[i] = true;
        }
        return w;
    }

    // ====================================================================== reading from an object file

    /// Reads the skeleton header at <paramref name="header"/> (segmented). Null when it doesn't hold together.
    public static N64Skeleton? Read(IN64Memory mem, uint header, int fileLength)
    {
        if (mem.Segmented(header) is not { } h) return null;
        uint table = h.U32(0);
        int count = h.U8(4);
        if (count == 0 || count > 127) return null;
        if (mem.Segmented(table) is not { } tp) return null;
        var limbAddr = new uint[count];
        for (int i = 0; i < count; i++)
        {
            limbAddr[i] = tp.U32(i * 4);
            if (limbAddr[i] >> 24 != (header >> 24) || mem.Segmented(limbAddr[i]) == null || (limbAddr[i] & 3) != 0) return null;
        }
        // LodLimb (0x10: two display lists) or StandardLimb (0x0C)
        bool lod;
        var gaps = limbAddr.Zip(limbAddr.Skip(1), (a, b) => (long)b - a).Distinct().ToList();
        if (gaps.Count == 1 && gaps[0] == 0x10) lod = true;
        else if (gaps.Count == 1 && gaps[0] == 0x0C) lod = false;
        else lod = limbAddr.All(a => mem.Segmented(a) is { } lp && DlOk(mem, lp.U32(8), header) && DlOk(mem, lp.U32(12), header));
        var sk = new N64Skeleton { LodLimbs = lod, Source = $"skeleton at {mem.Describe(header)}" };
        for (int i = 0; i < count; i++)
        {
            var lp = mem.Segmented(limbAddr[i])!.Value;
            var l = new N64Limb
            {
                JointPos = new Vector3(lp.S16(0), lp.S16(2), lp.S16(4)), Child = lp.U8(6), Sibling = lp.U8(7),
                Dl = lp.U32(8), DlFar = lod ? lp.U32(12) : 0, Name = $"Limb_{i:00}",
            };
            if (l.Child != 0xFF && l.Child >= count || l.Sibling != 0xFF && l.Sibling >= count) return null;
            if (!DlOk(mem, l.Dl, header)) return null;
            if (lod && !DlOk(mem, l.DlFar, header)) l.DlFar = 0;
            sk.Limbs.Add(l);
        }
        // every limb reachable from the root exactly once
        if (sk.DrawOrder().Count != count) return null;
        return sk;
    }

    static bool DlOk(IN64Memory mem, uint dl, uint header) =>
        dl == 0 || (dl & 7) == 0 && (dl >> 24 != (header >> 24) || mem.Segmented(dl) != null) && dl >> 24 is >= 1 and <= 0x0F;

    /// Every place in the object that reads as a skeleton header (limb table of in-file limbs, a tree from limb 0),
    /// largest first.
    public static List<(uint Header, N64Skeleton Skeleton)> Scan(byte[] data, IN64Memory mem, int segment = 6)
    {
        var found = new List<(uint, N64Skeleton)>();
        for (int off = 0; off + 12 <= data.Length; off += 4)
        {
            if (data[off] != segment || data[off + 5] != 0 || data[off + 6] != 0 || data[off + 7] != 0) continue;
            int count = data[off + 4];
            if (count is 0 or > 127) continue;
            int table = data[off + 1] << 16 | data[off + 2] << 8 | data[off + 3];
            if (table + count * 4 > data.Length || (table & 3) != 0) continue;
            uint hdr = (uint)(segment << 24 | off);
            if (Read(mem, hdr, data.Length) is { } sk) found.Add((hdr, sk));
        }
        // a limb table shared by a SkeletonHeader and a FlexSkeletonHeader (or by copies): keep one
        return found.GroupBy(f => mem.Segmented(f.Item1)!.Value.U32()).Select(g => g.First())
                    .OrderByDescending(f => f.Item2.Limbs.Count).ThenByDescending(f => f.Item2.Limbs.Count(l => l.HasDl)).ToList();
    }

    // ====================================================================== Link

    public enum LinkAge { Adult, Child }

    /// Player limbs (z64player.h PLAYER_LIMB_*, in limb-table order), worded so the bone mapper reads them: the decomp's
    /// L/R_SHOULDER is the upper arm, UPPER (the upper-body control joint) the spine and TORSO the chest drawn at it.
    /// The decomp's names are in <see cref="LinkDecompNames"/>.
    public static readonly string[] LinkLimbNames =
    [
        "Root", "Waist", "LowerControl", "Thigh_R", "Shin_R", "Foot_R", "Thigh_L", "Shin_L", "Foot_L",
        "Spine_UpperControl", "Head", "Hat", "Collar", "UpperArm_L", "Forearm_L", "Hand_L", "UpperArm_R", "Forearm_R", "Hand_R",
        "Sheath", "Body",
    ];

    public static readonly string[] LinkDecompNames =
    [
        "ROOT", "WAIST", "LOWER", "R_THIGH", "R_SHIN", "R_FOOT", "L_THIGH", "L_SHIN", "L_FOOT", "UPPER", "HEAD", "HAT", "COLLAR",
        "L_SHOULDER", "L_FOREARM", "L_HAND", "R_SHOULDER", "R_FOREARM", "R_HAND", "SHEATH", "TORSO",
    ];

    /// A standing rest pose for Link's limbs (Euler XYZ radians per limb): fast64's "Adult/Child Link" rest pose
    /// (fast64_internal/z64/skeleton/constants.py), the same for both ages. Without it the limbs' rest frames
    /// (bones along +X, the animation supplies every rotation) leave the body folded up.
    static readonly float[][] LinkRestPose =
    [
        [0f, 0f, 0f],
        [-1.5708922147750854f, 0f, -1.5707963705062866f],
        [0f, 0f, 0f],
        [0f, 0.05235987901687622f, 0f],
        [0f, 0f, 0f],
        [0f, 0f, -1.5707964897155762f],
        [0f, -0.05235987901687622f, 0f],
        [0f, 0f, 0f],
        [0f, 0f, -1.5707964897155762f],
        [1.5707963705062866f, 0f, 1.5707963705062866f],
        [0f, 0f, 1.4546878337860107f],
        [0f, 0f, 1.9080803394317627f],
        [0f, 0f, 0f],
        [0f, -0.6981316804885864f, -3.141592502593994f],
        [0f, 0f, 0f],
        [0f, 0f, -1.5707964897155762f],
        [0f, 0.6981316804885864f, -3.141592502593994f],
        [0f, 0f, 0f],
        [0f, 0f, -1.5707964897155762f],
        [-1.5707963705062866f, 2.611602306365967f, -0.08726644515991211f],
        [0f, 0f, 0f],
    ];

    /// Vanilla joint offsets (OoT Randomizer's Models.py adultSkeleton / childSkeleton).
    public static readonly short[][] AdultJoints =
    [
        [-57, 3377, 0], [0, 0, 0], [945, 0, 0], [-399, 69, -249], [1306, 0, 0], [1256, 5, 11], [-396, 76, 264], [1304, 0, 0],
        [1257, 6, 3], [0, 21, -7], [1392, -259, 0], [-298, -700, 0], [0, 0, 0], [1039, -172, 680], [919, 0, 0], [754, 0, 0],
        [1039, -173, -680], [919, 0, 0], [754, 0, 0], [978, -692, 342], [0, 0, 0],
    ];
    public static readonly short[][] ChildJoints =
    [
        [0, 2376, 0], [-4, -104, 0], [607, 0, 0], [-172, 50, -190], [697, 0, 0], [825, 5, 11], [-170, 57, 192], [695, 0, 0],
        [817, 8, 4], [0, -103, -7], [996, -201, -1], [-365, -670, 0], [0, 0, 0], [696, -175, 466], [581, 0, 0], [514, 0, 0],
        [696, -175, -466], [577, 0, 0], [525, 0, 0], [657, -523, 367], [0, 0, 0],
    ];

    /// Link's limb tree (child, sibling per limb), as in gLinkAdultSkel / gLinkChildSkel.
    public static readonly (int Child, int Sibling)[] LinkTree =
    [
        (1, 0xFF), (2, 9), (3, 0xFF), (4, 6), (5, 0xFF), (0xFF, 0xFF), (7, 0xFF), (8, 0xFF), (0xFF, 0xFF), (10, 0xFF),
        (11, 12), (0xFF, 0xFF), (0xFF, 13), (14, 16), (15, 0xFF), (0xFF, 0xFF), (17, 19), (18, 0xFF), (0xFF, 0xFF), (0xFF, 20), (0xFF, 0xFF),
    ];

    /// The vanilla limbs' near display lists (SoH resource names in objects/object_link_boy or object_link_child).
    public static readonly string?[] AdultLimbDls =
    [
        null, "gLinkAdultWaistNearDL", null, "gLinkAdultRightThighNearDL", "gLinkAdultRightLegNearDL", "gLinkAdultRightFootNearDL",
        "gLinkAdultLeftThighNearDL", "gLinkAdultLeftLegNearDL", "gLinkAdultLeftFootNearDL", null, "gLinkAdultHeadNearDL", "gLinkAdultHatNearDL",
        "gLinkAdultCollarNearDL", "gLinkAdultLeftShoulderNearDL", "gLinkAdultLeftArmNearDL", "gLinkAdultLeftHandNearDL",
        "gLinkAdultRightShoulderNearDL", "gLinkAdultRightArmNearDL", "gLinkAdultRightHandNearDL", "gLinkAdultMasterSwordAndSheathNearDL", "gLinkAdultTorsoNearDL",
    ];
    public static readonly string?[] ChildLimbDls =
    [
        null, "gLinkChildWaistNearDL", null, "gLinkChildRightThighNearDL", "gLinkChildRightShinNearDL", "gLinkChildRightFootNearDL",
        "gLinkChildLeftThighNearDL", "gLinkChildLeftShinNearDL", "gLinkChildLeftFootNearDL", null, "gLinkChildHeadNearDL", "gLinkChildHatNearDL",
        "gLinkChildCollarNearDL", "gLinkChildLeftShoulderNearDL", "gLinkChildLeftForearmNearDL", "gLinkChildLeftHandNearDL",
        "gLinkChildRightShoulderNearDL", "gLinkChildRightForearmNearDL", "gLinkChildRightHandNearDL", "gLinkChildSwordAndSheathNearDL", "gLinkChildTorsoNearDL",
    ];

    /// Is this the player's skeleton? By the age a playas header names, else by the joint offsets (custom models keep
    /// the vanilla ones within a small tolerance, OoT Randomizer checks the same way), else by Link's limb tree limb
    /// for limb (play-as models built taller or shorter move the joints far from vanilla; the age is then the nearer
    /// body size).
    public LinkAge? DetectLink(LinkAge? declared)
    {
        if (Limbs.Count != 21) return null;
        if (declared != null) return declared;
        int Close(short[][] t) => Enumerable.Range(1, 20).Count(i =>
            MathF.Abs(Limbs[i].JointPos.X - t[i][0]) <= 0x100 && MathF.Abs(Limbs[i].JointPos.Y - t[i][1]) <= 0x100 && MathF.Abs(Limbs[i].JointPos.Z - t[i][2]) <= 0x100);
        int a = Close(AdultJoints), c = Close(ChildJoints);
        if (Math.Max(a, c) >= 16) return a >= c ? LinkAge.Adult : LinkAge.Child;
        if (!HasLinkTree()) return null;
        // the limbs below the waist (the root and waist are placed by the animation and the model's body raise)
        float Size(Func<int, Vector3> joint) => Enumerable.Range(2, 19).Sum(i => joint(i).Length());
        float own = Size(i => Limbs[i].JointPos);
        float adult = Size(i => new Vector3(AdultJoints[i][0], AdultJoints[i][1], AdultJoints[i][2]));
        float child = Size(i => new Vector3(ChildJoints[i][0], ChildJoints[i][1], ChildJoints[i][2]));
        if (own <= 0) return null;
        return MathF.Abs(MathF.Log(own / adult)) <= MathF.Abs(MathF.Log(own / child)) ? LinkAge.Adult : LinkAge.Child;
    }

    /// A model read from an N64 Link skeleton (a play-as .zobj or a SoH pack): its bones are the player's limbs, named
    /// as <see cref="LinkLimbNames"/>. Its "Head" bone is OoT's HEAD limb, which pivots at the base of the neck (the
    /// rig fit pairs it with the game's Neck joint, not the higher Head joint).
    public static bool IsLinkBoneSet(IReadOnlyList<string> boneNames) =>
        boneNames.Count == LinkLimbNames.Length && boneNames.SequenceEqual(LinkLimbNames, StringComparer.Ordinal);

    /// The limbs link up as Link's do (<see cref="LinkTree"/>: each limb's child and sibling).
    public bool HasLinkTree() =>
        Limbs.Count == LinkTree.Length && Enumerable.Range(0, Limbs.Count).All(i => Limbs[i].Child == LinkTree[i].Child && Limbs[i].Sibling == LinkTree[i].Sibling);

    /// Names Link's limbs and gives them the standing rest pose.
    public void ApplyLink(LinkAge age)
    {
        Link = age;
        for (int i = 0; i < Limbs.Count && i < 21; i++)
        {
            Limbs[i].Name = LinkLimbNames[i];
            Limbs[i].RestRotation = new Vector3(LinkRestPose[i][0], LinkRestPose[i][1], LinkRestPose[i][2]);
        }
    }

    /// The vanilla player skeleton (for SoH packs that replace only Link's display lists).
    public static N64Skeleton VanillaLink(LinkAge age)
    {
        var sk = new N64Skeleton { LodLimbs = true, Source = $"vanilla {age.ToString().ToLowerInvariant()} Link skeleton (built in)" };
        var j = age == LinkAge.Adult ? AdultJoints : ChildJoints;
        var dls = age == LinkAge.Adult ? AdultLimbDls : ChildLimbDls;
        string folder = age == LinkAge.Adult ? "objects/object_link_boy/" : "objects/object_link_child/";
        for (int i = 0; i < 21; i++)
            sk.Limbs.Add(new N64Limb
            {
                JointPos = new Vector3(j[i][0], j[i][1], j[i][2]), Child = LinkTree[i].Child, Sibling = LinkTree[i].Sibling,
                DlPath = dls[i] != null ? folder + dls[i] : null,
            });
        sk.ApplyLink(age);
        return sk;
    }
}
