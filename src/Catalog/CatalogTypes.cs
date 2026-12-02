using System.Numerics;
using System.Text.Json.Serialization;

namespace OotModStudio.Catalog;

public enum CatalogKind { Character, Item, Weapon, Equipment }

/// Where a piece of equipment goes on Link. Assigned from the actor packs (WeaponParam/ShieldParam/...) and the file name.
public enum EquipmentSlot
{
    None, Sword, Shield, Sheath, Bow, Slingshot, Hookshot, Boomerang, Hammer, Tool, Quiver,
    Tunic, Boots, Gauntlets, Head, Mask, Lens, Accessory,
}

/// One model the game can show (a character, item, weapon or armour piece).
public sealed class CatalogEntry
{
    /// Unique id: the model (FMDB) name, e.g. "Player_Adult", "Item_Hookshot_Body". Falls back to "Archive.Model" on a clash.
    public string Id { get; set; } = "";
    /// Model project / archive the file belongs to ("Item_Hookshot" for "Item_Hookshot.Item_Hookshot_Body.bfres.zs").
    public string Archive { get; set; } = "";
    public string ModelName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public CatalogKind Kind { get; set; }
    /// Player, Npc, Enemy, Boss, MiniBoss, Animal, Horse, Item, Sword, Shield, Sheath, Bow, Tunic, Boots, Mask, ...
    public string Category { get; set; } = "";
    /// Romfs paths of every file holding this model: the .bfres.zs and, when shipped, the .bfres.mc mesh-codec variant.
    public List<string> ModelPaths { get; set; } = [];
    public int Bones { get; set; }
    public int Shapes { get; set; }
    public int Materials { get; set; }
    [JsonIgnore] public bool Skinned => Bones > 1;
    /// 16 hex digits: FNV-1a over the ordered bone names. Models sharing a rig share the signature.
    public string SkeletonSignature { get; set; } = "";
    public string? RootBone { get; set; }
    /// Indices into <see cref="GameCatalog.Names"/>; ordered like the skeleton.
    public int[] BoneNameIds { get; set; } = [];
    public int[] MaterialNameIds { get; set; } = [];
    /// Animation archives tied to this model by file name (e.g. Player_Adult_01_Animation, Dm_*_Player_Adult).
    public List<string> LinkedArchives { get; set; } = [];
    /// Extra archives whose animated bones all exist in this skeleton (shared rigs, cutscene files named after another actor).
    public List<string> CompatibleArchives { get; set; } = [];
    /// Actor packs (Pack/Actor/*.pack.zs) whose ModelInfo points at this model.
    public List<string> Actors { get; set; } = [];
    public EquipmentSlot Slot { get; set; }
    /// Bind-pose model-space position of the "Head" bone, when the skeleton has one (for fitting masks/hats to heads).
    public float[]? HeadBindPosition { get; set; }
    public string? Error { get; set; }

    public override string ToString() => $"{DisplayName} [{Id}]";
}

/// One .anim.bfres archive.
public sealed class AnimArchive
{
    public string Name { get; set; } = "";           // "Player_Adult_01_Animation"
    public string Path { get; set; } = "";           // "Model/Player_Adult_01_Animation.anim.bfres.zs"
    public List<ClipInfo> Clips { get; set; } = [];
    public int MaterialAnims { get; set; }
    public int VisibilityAnims { get; set; }
    public int ShapeAnims { get; set; }
    public int SceneAnims { get; set; }
    public List<string> MaterialAnimNames { get; set; } = [];
    public List<string> VisibilityAnimNames { get; set; } = [];
    /// Bone set (index into <see cref="GameCatalog.BoneSets"/>) holding every bone any clip animates; -1 if none.
    public int UnionBoneSet { get; set; } = -1;
    /// Entry ids that own this archive by name convention.
    public List<string> Owners { get; set; } = [];
    /// Entry ids whose skeleton holds all animated bones (best matches first).
    public List<string> Compatible { get; set; } = [];
    /// For "Dm_&lt;Scene&gt;_&lt;Cut&gt;_&lt;Actor&gt;" cutscene files: the scene/cut part ("Kokiri_0050").
    public string? Cutscene { get; set; }
    public string? Error { get; set; }

    public override string ToString() => $"{Name} ({Clips.Count} clips)";
}

public sealed class ClipInfo
{
    public string Name { get; set; } = "";
    public int Frames { get; set; }
    public bool Loop { get; set; }
    public bool Baked { get; set; }
    public int BoneSet { get; set; } = -1;
}

public sealed record ClipRef(AnimArchive Archive, ClipInfo Clip)
{
    public override string ToString() => $"{Archive.Name}/{Clip.Name} ({Clip.Frames}f{(Clip.Loop ? ", loop" : "")})";
}

public enum BindState { Drawn, Sheathed, Ride, Worn, Held }

public enum BindMethod
{
    /// The equipment model's root follows one bone of the user's skeleton, with an offset (WeaponParam/ShieldParam/...).
    Bone,
    /// Every bone of the equipment model follows the user's bone with the same name (SameBoneModelBindParam; armour, masks).
    SameBone,
}

/// How a piece of equipment is attached to a user (Player_Adult / Player_Child), as read from the actor packs.
public sealed class EquipmentBinding
{
    public string EquipmentActor { get; set; } = "";     // "Weapon_Sword_Kokiri"
    public string? EquipmentId { get; set; }             // catalog entry id of the model, e.g. "Weapon_Sword_Kokiri"
    public string User { get; set; } = "";               // "Player_Adult"
    public EquipmentSlot Slot { get; set; }
    public BindState State { get; set; }
    public BindMethod Method { get; set; }
    /// Bone of the user's skeleton the equipment root follows (Bone method), or the equipment's root bone (SameBone).
    public string? TargetBone { get; set; }
    /// "Left"/"Right" for hand bones (Weapon_L / Weapon_R), "Back" for Pod_A/Pod_B, null otherwise.
    public string? Hand { get; set; }
    /// Translation in metres, applied in the target bone's space.
    public float[] Translate { get; set; } = [0, 0, 0];
    /// Euler rotation in degrees (X, Y, Z), the way the BYML stores it.
    public float[] RotateDeg { get; set; } = [0, 0, 0];
    public float Scale { get; set; } = 1;
    /// For SameBone binds: "RotTrans" (copy rotation+translation) and whether the world matrix is copied.
    public string? SameBoneType { get; set; }
    public bool WorldMatrix { get; set; }
    /// Where the values come from: pack file + BYML keys.
    public string Source { get; set; } = "";
    public string? Notes { get; set; }

    /// Offset as a row-vector matrix (v' = v * M): scale, then rotation X, Y, Z (intrinsic, degrees), then translation.
    [JsonIgnore]
    public Matrix4x4 Offset
    {
        get
        {
            const float d = MathF.PI / 180f;
            return Matrix4x4.CreateScale(Scale)
                 * Matrix4x4.CreateRotationX(RotateDeg[0] * d) * Matrix4x4.CreateRotationY(RotateDeg[1] * d) * Matrix4x4.CreateRotationZ(RotateDeg[2] * d)
                 * Matrix4x4.CreateTranslation(Translate[0], Translate[1], Translate[2]);
        }
    }

    public override string ToString() =>
        $"{EquipmentActor} -> {User}:{TargetBone} [{State}/{Method}] T=({Translate[0]:0.###},{Translate[1]:0.###},{Translate[2]:0.###}) R=({RotateDeg[0]:0.#},{RotateDeg[1]:0.#},{RotateDeg[2]:0.#}) S={Scale:0.##}";
}

/// A mask (Armor_Child_Mask_*) and how it sits on a head, for fitting masks to replacement heads.
public sealed class MaskFit
{
    public string EquipmentId { get; set; } = "";       // "Armor_Child_Mask_Keaton"
    public string DisplayName { get; set; } = "";
    /// "Worn" (on Link), "Shop" (shelf display model) or "NPC" (worn by NPCs, e.g. the Happy Mask customers).
    public string Variant { get; set; } = "Worn";
    public string User { get; set; } = "Player_Child";
    /// The user bone the mask follows (SameBone bind: every mask bone copies the user's same-named bone; the mesh is skinned to it).
    public string AnchorBone { get; set; } = "Head";
    public string BindType { get; set; } = "RotTrans";
    public List<string> MaskBones { get; set; } = [];
    /// Head bone position in the mask file's own bind pose, and in the user's bind pose (metres, model space).
    public float[]? MaskHeadBind { get; set; }
    public float[]? UserHeadBind { get; set; }
    /// MaskHeadBind - UserHeadBind: how far the authored mask head differs from the user's (≈0 = authored on that rig).
    public float[]? HeadDelta { get; set; }
    /// MaskParam.HandIKOffsetForAdult/Child (hand target when Link puts the mask on/off).
    public float[]? HandIKOffsetChild { get; set; }
    public float[]? HandIKOffsetAdult { get; set; }
    public string? Actor { get; set; }
    public string Source { get; set; } = "";
    public string? Notes { get; set; }

    public override string ToString() => $"{DisplayName} [{EquipmentId}] {Variant} -> {User}:{AnchorBone} ({BindType})";
}

/// What one actor pack says about its model and attachment (flattened BYML facts kept for display/evidence).
public sealed class ActorInfo
{
    public string Name { get; set; } = "";
    public string PackPath { get; set; } = "";
    public string? FmdbName { get; set; }
    public string? ModelProjectName { get; set; }
    /// Romfs path the ModelInfo resolves to ("Model/&lt;ModelProjectName&gt;.&lt;FmdbName&gt;.bfres.zs"), if that file exists.
    public string? ModelPath { get; set; }
    public List<string> AnimationResources { get; set; } = [];
    /// Component name -> referenced pack file (e.g. "WeaponRef" -> "Component/WeaponParam/Weapon_Sword_Kokiri.game__component__WeaponParam.bgyml").
    public Dictionary<string, string> Components { get; set; } = new(StringComparer.Ordinal);
    /// "WeaponRef.SheathTransOffset" -> "0.11, -0.01, 0.075" for bone names, offsets, scales and actor links (after $parent merging).
    public Dictionary<string, string> Facts { get; set; } = new(StringComparer.Ordinal);
}
