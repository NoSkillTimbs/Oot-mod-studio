using System.Numerics;
using OotModStudio.Import.Source.N64;
using OotModStudio.Preview;

namespace OotModStudio.Export.N64;

public enum N64Game { OcarinaOfTime, MajorasMask }

public enum N64CharacterId { OotAdultLink, OotChildLink, MmHumanLink }

/// A playable N64 character the exporter can build: Link's 21-limb skeleton for one game and age, its vanilla joint
/// offsets, which limbs carry display lists, the playas layout, and the resource names Ship of Harkinian / 2 Ship 2
/// Harkinian use for it.
public sealed class N64Character
{
    public required N64CharacterId Id { get; init; }
    public required string Name { get; init; }
    public required N64Game Game { get; init; }
    public required N64Skeleton.LinkAge Age { get; init; }
    /// Triangles the vanilla model has (about), and a soft maximum for the whole model.
    public required int RecommendedTriangles { get; init; }
    public required int MaxTriangles { get; init; }
    /// SoH / 2Ship resource folder of the player object ("objects/object_link_boy").
    public required string ResourceObject { get; init; }
    /// The vanilla limb display-list resource names per limb (null: the limb has no display list), near then far LOD.
    public required string?[][] LimbDlNames { get; init; }
    /// Other named player display lists that draw a hand or arm on its own (not holding an item), by limb.
    public required (string Name, int Limb)[] HandDls { get; init; }
    /// Named display lists of hands holding an item (the item is part of the vanilla list; replacing them hides the item).
    public required (string Name, int Limb)[] HeldItemHandDls { get; init; }

    public string LimbName(int i) => N64Skeleton.LinkLimbNames[i];

    public const int LimbCount = 21;
    /// Limbs without a display list in Link's skeleton (root, lower and upper control): their weights move to these.
    public static int DlLimb(int limb) => limb switch { 0 or 2 => 1, 9 => 20, _ => limb };
    public static bool HasDl(int limb) => limb is not (0 or 2 or 9);
    /// Segment 0x0D matrix slot per limb (one per limb with a display list, in draw order), -1 for none.
    public static readonly int[] MatrixSlot = BuildSlots();
    static int[] BuildSlots()
    {
        var s = new int[LimbCount]; int n = 0;
        for (int i = 0; i < LimbCount; i++) s[i] = HasDl(i) ? n++ : -1;
        return s;
    }
    public static int DlCount => MatrixSlot.Count(x => x >= 0);

    /// The vanilla skeleton (joint offsets of the player object; the root's is overridden by the animation).
    public N64Skeleton Skeleton() => N64Skeleton.VanillaLink(Age);

    /// Rest-pose model-space matrices of the limbs in N64 units (the standing pose the import's preview uses).
    public Matrix4x4[] RestWorld() => Skeleton().RestWorld();

    /// Switch-style bone names for the limbs, so the app's bone mapper and fitter work on Link's N64 skeleton unchanged.
    static readonly string[] ProxyNames =
    [
        "Skl_Root", "Waist", "LowerControl", "Leg_1_R", "Leg_2_R", "Ankle_R", "Leg_1_L", "Leg_2_L", "Ankle_L",
        "UpperControl", "Head", "Hat", "Neck", "Arm_1_L", "Arm_2_L", "Wrist_L", "Arm_1_R", "Arm_2_R", "Wrist_R", "Sheath", "Spine_1",
    ];

    /// The skeleton as a preview model (metres, the import's 1/4000 scale): the target the fitter fits imports onto.
    public PreviewModel Proxy()
    {
        var w = RestWorld();
        var sk = Skeleton();
        var par = sk.Parents();
        var pm = new PreviewModel { Name = Name };
        var world = new Matrix4x4[LimbCount];
        for (int i = 0; i < LimbCount; i++)
        {
            var m = Import.Source.ModelImporter.Rigid(w[i]);
            m.Translation *= N64ModelBuilder.UnitScale;
            world[i] = m;
        }
        for (int i = 0; i < LimbCount; i++)
        {
            var local = par[i] >= 0 && Matrix4x4.Invert(world[par[i]], out var ip) ? world[i] * ip : world[i];
            Matrix4x4.Decompose(local, out var s, out var r, out var t);
            pm.Bones.Add(new PreviewBone
            {
                Name = ProxyNames[i], Parent = par[i], Scale = Vector3.One, Rotation = r, Translation = t,
                BindWorld = world[i], InverseBind = Matrix4x4.Invert(world[i], out var inv) ? inv : Matrix4x4.Identity,
            });
            pm.BoneIndex[ProxyNames[i]] = i;
        }
        return pm;
    }

    public static readonly N64Character OotAdult = new()
    {
        Id = N64CharacterId.OotAdultLink, Name = "Adult Link (Ocarina of Time)", Game = N64Game.OcarinaOfTime, Age = N64Skeleton.LinkAge.Adult,
        RecommendedTriangles = 1800, MaxTriangles = 3500, ResourceObject = "objects/object_link_boy",
        LimbDlNames = OotNames("gLinkAdult", "LeftLeg", "RightLeg", "LeftArm", "RightArm"),
        HandDls =
        [
            ("gLinkAdultLeftHandClosedNearDL", 15), ("gLinkAdultLeftHandClosedFarDL", 15), ("gLinkAdultLeftHandOutNearDL", 15),
            ("gLinkAdultRightHandClosedNearDL", 18), ("gLinkAdultRightHandClosedFarDL", 18), ("gLinkAdultRightHandOutNearDL", 18),
        ],
        HeldItemHandDls =
        [
            ("gLinkAdultLeftHandHoldingMasterSwordNearDL", 15), ("gLinkAdultLeftHandHoldingMasterSwordFarDL", 15),
            ("gLinkAdultLeftHandHoldingBgsNearDL", 15), ("gLinkAdultLeftHandHoldingBgsFarDL", 15),
            ("gLinkAdultLeftHandHoldingHammerNearDL", 15), ("gLinkAdultLeftHandHoldingHammerFarDL", 15),
            ("gLinkAdultHandHoldingBrokenGiantsKnifeDL", 15), ("gLinkAdultHandHoldingBrokenGiantsKnifeFarDL", 15),
            ("gLinkAdultRightHandHoldingHylianShieldNearDL", 18), ("gLinkAdultRightHandHoldingHylianShieldFarDL", 18),
            ("gLinkAdultRightHandHoldingMirrorShieldNearDL", 18), ("gLinkAdultRightHandHoldingMirrorShieldFarDL", 18),
            ("gLinkAdultRightHandHoldingBowNearDL", 18), ("gLinkAdultRightHandHoldingBowFarDL", 18),
            ("gLinkAdultRightHandHoldingHookshotNearDL", 18), ("gLinkAdultRightHandHoldingHookshotFarDL", 18),
            ("gLinkAdultRightHandHoldingOotNearDL", 18), ("gLinkAdultRightHandHoldingOotFarDL", 18),
        ],
    };

    public static readonly N64Character OotChild = new()
    {
        Id = N64CharacterId.OotChildLink, Name = "Young Link (Ocarina of Time)", Game = N64Game.OcarinaOfTime, Age = N64Skeleton.LinkAge.Child,
        RecommendedTriangles = 1400, MaxTriangles = 3000, ResourceObject = "objects/object_link_child",
        LimbDlNames = OotNames("gLinkChild", "LeftShin", "RightShin", "LeftForearm", "RightForearm"),
        HandDls =
        [
            ("gLinkChildLeftFistNearDL", 15), ("gLinkChildLeftFistFarDL", 15), ("gLinkChildLeftHandUpNearDL", 15), ("gLinkChildLeftHandUpFarDL", 15),
            ("gLinkChildRightHandClosedNearDL", 18), ("gLinkChildRightHandClosedFarDL", 18),
        ],
        HeldItemHandDls =
        [
            ("gLinkChildLeftFistAndKokiriSwordNearDL", 15), ("gLinkChildLeftFistAndKokiriSwordFarDL", 15),
            ("gLinkChildLeftFistAndBoomerangNearDL", 15), ("gLinkChildLeftFistAndBoomerangFarDL", 15),
            ("gLinkChildLeftHandHoldingMasterSwordDL", 15),
            ("gLinkChildRightFistAndDekuShieldNearDL", 18), ("gLinkChildRightFistAndDekuShieldFarDL", 18),
            ("gLinkChildRightHandHoldingFairyOcarinaNearDL", 18), ("gLinkChildRightHandHoldingFairyOcarinaFarDL", 18),
            ("gLinkChildRightHandAndOotNearDL", 18), ("gLinkChildRightHandHoldingOOTFarDL", 18),
            ("gLinkChildRightHandHoldingSlingshotNearDL", 18), ("gLinkChildRightHandHoldingSlingshotFarDL", 18),
        ],
    };

    public static readonly N64Character MmHuman = new()
    {
        Id = N64CharacterId.MmHumanLink, Name = "Link (Majora's Mask, human form)", Game = N64Game.MajorasMask, Age = N64Skeleton.LinkAge.Child,
        RecommendedTriangles = 1400, MaxTriangles = 3000, ResourceObject = "objects/object_link_child",
        LimbDlNames = MmNames(),
        HandDls =
        [
            ("gLinkHumanLeftHandClosedDL", 15), ("gLinkHumanRightHandClosedDL", 18),
        ],
        HeldItemHandDls =
        [
            ("gLinkHumanRightHandHoldingOcarinaDL", 18), ("gLinkHumanLeftHandHoldBottleDL", 15),
        ],
    };

    public static readonly N64Character[] All = [OotAdult, OotChild, MmHuman];

    /// "adult", "child", "mm" / "human" (CLI and settings).
    public static N64Character? Parse(string s) => s.ToLowerInvariant() switch
    {
        "adult" or "oot-adult" or "ootadult" or "ootadultlink" => OotAdult,
        "child" or "young" or "oot-child" or "ootchild" or "ootchildlink" => OotChild,
        "mm" or "human" or "mm-human" or "mmhuman" or "mmhumanlink" => MmHuman,
        _ => null,
    };

    static string?[][] OotNames(string p, string lShin, string rShin, string lForearm, string rForearm)
    {
        string[] Pair(string part) => [$"{p}{part}NearDL", $"{p}{part}FarDL"];
        return
        [
            [], Pair("Waist"), [], Pair("RightThigh"), Pair(rShin), Pair("RightFoot"), Pair("LeftThigh"), Pair(lShin), Pair("LeftFoot"),
            [], Pair("Head"), Pair("Hat"), Pair("Collar"), Pair("LeftShoulder"), Pair(lForearm), Pair("LeftHand"),
            Pair("RightShoulder"), Pair(rForearm), Pair("RightHand"), [], Pair("Torso"),
        ];
    }

    static string?[][] MmNames()
    {
        string[] One(string part) => [$"gLinkHuman{part}DL"];
        return
        [
            [], One("Waist"), [], One("RightThigh"), One("RightShin"), One("RightFoot"), One("LeftThigh"), One("LeftShin"), One("LeftFoot"),
            [], One("Head"), One("Hat"), One("Collar"), One("LeftShoulder"), One("LeftForearm"), One("LeftHandOpen"),
            One("RightShoulder"), One("RightForearm"), One("RightHandOpen"), [], One("Torso"),
        ];
    }
}
