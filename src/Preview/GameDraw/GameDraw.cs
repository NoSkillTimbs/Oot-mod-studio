using OotModStudio.Catalog;
using OotModStudio.Containers;
using OotModStudio.Mods;

namespace OotModStudio.Preview.GameDraw;

// "What the game will draw": one module the preview asks instead of assuming "LOD0 of one model". Given an actor (the
// player, an NPC) as a mod over the game has it, and a state (worn tunic, gauntlets, boots, detail level), it answers
// which model files are drawn, which of their materials the game hides (hide groups), which detail level, and which
// bone rule moves the helper bones. Interface: GameDrawModel.Resolve(IActorDocs, actor, GameDrawState) -> GameDrawPlan.
// The seam is IActorDocs: PackActorDocs is the adapter over real packs (a mod's romfs over the game); tests pass fakes.
//
// The game's rules, as read from its packs (Player_Adult, Armor_Adult_*;):
//  * a worn tunic, gauntlet or boot is its own actor (Armor_Adult_Goron / _Zora / _Gauntlet_Silver / _Gauntlet_Gold /
//    _HeavyBoot / _HoverBoot) whose ModelInfo names its model, bound bone for bone to the wearer by bone name
//    (SameBoneModelBindParam, BindType RotTrans; the tunics add IsWorldMtxBind);
//  * the wearer's EquipmentUserParam.HiddenMaterialGroupList and each armour's ArmorParam.HiddenMaterialGroupList name
//    groups of their OWN model's materials (G_Body = Mt_Inner on Link; G_Goron_Glove = the Goron tunic's Mt_Glove);
//  * each worn armour's ArmorParam.HideMaterialGroupNameList hides groups by name, wherever they are defined (the Goron
//    tunic hides G_Body, G_Angin, G_Angin_Acs, G_Vest, G_Leater_Upper, G_Feather; gauntlets hide G_Glove, G_Goron_Glove,
//    G_Zora_Glove; boots hide G_Boots, G_Goron_Boots, G_Zora_Boots);
//  * a worn Goron / Zora tunic hides its own G_<Tunic>_Glove / _Boots: the wearer draws the hands and feet (the game's
//    G_Body is Mt_Inner alone; in game);
//  * the Kokiri tunic: Armor_Adult_Normal's model is a two-triangle dummy and its hide list names no group the player
//    defines, so it is left out (inferred: drawing it or not gives the same picture);
//  * helper bones: the actor's Physics -> ControllerSet -> HelperBoneList[0] document (HelperBones runs it).
//  * detail levels: every model file holds its own levels (Link 3, the armour 3 to 10). Which level the game picks at
//    which distance is not in the files read here (LODParam is the actor's update schedule, not mesh distances), so
//    the state picks a level index (Near 0, Middle 1, Far 2); a model with fewer levels draws its last.

public enum Tunic { Kokiri, Goron, Zora }
public enum Gauntlets { None, Silver, Golden }
public enum Boots { None, Iron, Hover }
public enum DetailLevel { Near = 0, Middle = 1, Far = 2 }

/// What the wearer has on and how far the camera is (as a detail level). The default is the preview as it always was:
/// the model file alone, nearest level.
public sealed record GameDrawState(Tunic Tunic = Tunic.Kokiri, Gauntlets Gauntlets = Gauntlets.None, Boots Boots = Boots.None, DetailLevel Detail = DetailLevel.Near)
{
    public static readonly GameDrawState Default = new();
    public bool WearsArmour => Tunic != Tunic.Kokiri || Gauntlets != Gauntlets.None || Boots != Boots.None;
}

public enum DrawRole { Wearer, Tunic, Gauntlets, Boots }

/// One model the game draws. <see cref="HiddenMaterials"/>: its materials the worn armour hides.
/// <see cref="BoundByBoneName"/>: posed by copying the wearer's bones of the same names (armour); false for the wearer.
public sealed record DrawnModel(string Actor, DrawRole Role, string RomfsPath, IReadOnlySet<string> HiddenMaterials, bool BoundByBoneName, bool WorldBind);

public sealed class GameDrawPlan
{
    public required string Actor { get; init; }
    /// [0] is the wearer; then the worn armour in the order tunic, gauntlets, boots.
    public List<DrawnModel> Models { get; } = [];
    public required int DetailLevel { get; init; }
    /// The helper-bone document (HelperBoneParam, merged) the game drives the wrists, elbows and cuffs with; null: none
    /// found, the clip's stored helper tracks play.
    public Dictionary<string, object?>? HelperDoc { get; set; }
    public string? HelperSource { get; set; }
    /// Plain-words notes: what was left out and why.
    public List<string> Notes { get; } = [];
    public DrawnModel Wearer => Models[0];
}

/// The seam: an actor's documents as the game would read them.
public interface IActorDocs
{
    /// The merged document the actor's ActorParam component <paramref name="componentKey"/> (e.g. "ModelInfoRef") points at.
    Dictionary<string, object?>? Component(string actor, string componentKey);
    /// A merged member of the actor's pack by its member path or reference.
    Dictionary<string, object?>? Member(string actor, string member);
}

/// Adapter over the real actor packs: <c>Pack/Actor/&lt;actor&gt;.pack.zs</c> read (plain) through the given reader, which
/// returns the mod's copy when it has one, else the game's.
public sealed class PackActorDocs(Func<string, byte[]?> readPlain) : IActorDocs
{
    readonly Dictionary<string, IReadOnlyDictionary<string, byte[]>?> _packs = new(StringComparer.Ordinal);

    /// A mod folder (holding romfs/) over the game; null: the game alone.
    public static PackActorDocs For(Studio studio, string? modRoot) => new(rel => ModdedRomfs.Read(studio, rel, modRoot)?.Plain);

    IReadOnlyDictionary<string, byte[]>? Pack(string actor)
    {
        if (_packs.TryGetValue(actor, out var p)) return p;
        IReadOnlyDictionary<string, byte[]>? files = null;
        try { if (readPlain(ResourcePaths.ActorPack(actor)) is { } plain) files = GameSarc.Read(plain); } catch (InvalidDataException) { }
        return _packs[actor] = files;
    }

    public Dictionary<string, object?>? Component(string actor, string componentKey)
    {
        if (Pack(actor) is not { } files) return null;
        var comps = ActorPacks.Merged(files, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") as Dictionary<string, object?>;
        return comps?.GetValueOrDefault(componentKey) is string r ? ActorPacks.Merged(files, ResourcePaths.Member(r)) : null;
    }

    public Dictionary<string, object?>? Member(string actor, string member) =>
        Pack(actor) is { } files ? ActorPacks.Merged(files, ResourcePaths.Member(member)) : null;
}

public static class GameDrawModel
{
    /// The adult player actors that wear the game's armour actors.
    public static bool WearsArmourActors(string actor) => actor is "Player_Adult" or "PouchPlayer_Adult";

    public static bool IsPlayer(string actor) => actor is "Player_Adult" or "PouchPlayer_Adult" or "Player_Child" or "PouchPlayer_Child";

    public static string? TunicActor(Tunic t) => t switch { Tunic.Goron => "Armor_Adult_Goron", Tunic.Zora => "Armor_Adult_Zora", _ => null };
    public static string? GauntletActor(Gauntlets g) => g switch { Gauntlets.Silver => "Armor_Adult_Gauntlet_Silver", Gauntlets.Golden => "Armor_Adult_Gauntlet_Gold", _ => null };
    public static string? BootActor(Boots b) => b switch { Boots.Iron => "Armor_Adult_HeavyBoot", Boots.Hover => "Armor_Adult_HoverBoot", _ => null };

    /// The model file an actor's ModelInfo names, or null.
    public static string? ModelOf(IActorDocs docs, string actor) =>
        docs.Component(actor, "ModelInfoRef") is { } mi && mi.GetValueOrDefault("ModelProjectName") is string p && mi.GetValueOrDefault("FmdbName") is string f
            ? ResourcePaths.Model(p, f) : null;

    public static GameDrawPlan Resolve(IActorDocs docs, string actor, GameDrawState state)
    {
        var plan = new GameDrawPlan { Actor = actor, DetailLevel = (int)state.Detail };
        string wearerModel = ModelOf(docs, actor) ?? throw new InvalidDataException($"{actor} has no ModelInfo the preview can read");

        // the worn armour, and each one's own groups and hide list
        var worn = new List<(string Actor, DrawRole Role)>();
        if (WearsArmourActors(actor))
        {
            if (TunicActor(state.Tunic) is { } t) worn.Add((t, DrawRole.Tunic));
            if (GauntletActor(state.Gauntlets) is { } g) worn.Add((g, DrawRole.Gauntlets));
            if (BootActor(state.Boots) is { } b) worn.Add((b, DrawRole.Boots));
        }
        else if (state.WearsArmour) plan.Notes.Add($"{actor} doesn't wear the game's tunics, gauntlets or boots: only the adult player does.");

        var hidden = new HashSet<string>(StringComparer.Ordinal);   // group names the worn armour hides
        var armour = new List<(string Actor, DrawRole Role, string Model, Dictionary<string, List<string>> Groups, bool World)>();
        foreach (var (a, role) in worn)
        {
            var ap = docs.Component(a, "ArmorRef");
            if (ModelOf(docs, a) is not { } model) { plan.Notes.Add($"{a}: no model found, not drawn."); continue; }
            foreach (var n in ap?.GetValueOrDefault("HideMaterialGroupNameList") as List<object?> ?? []) if (n is string s) hidden.Add(s);
            var bind = docs.Component(a, "SameBoneModelBindRef");
            armour.Add((a, role, model, Groups(ap), bind?.GetValueOrDefault("IsWorldMtxBind") is true));
        }

        var wearerGroups = Groups(docs.Component(actor, "EquipmentUserRef"));
        plan.Models.Add(new DrawnModel(actor, DrawRole.Wearer, wearerModel, HiddenBy(wearerGroups, hidden), false, false));
        foreach (var (a, role, model, groups, world) in armour)
        {
            // a worn tunic's own glove and boot groups (G_Goron_Glove, G_Zora_Boots ...) are hidden while it's worn: the
            // wearer draws its hands and feet (an import whose body hid them too lost its boots)
            var own = role == DrawRole.Tunic ? new HashSet<string>(hidden.Concat(groups.Keys.Where(k => k.EndsWith("_Glove", StringComparison.Ordinal) || k.EndsWith("_Boots", StringComparison.Ordinal))), StringComparer.Ordinal) : hidden;
            plan.Models.Add(new DrawnModel(a, role, model, HiddenBy(groups, own), true, world));
        }
        if (state.Tunic == Tunic.Kokiri && WearsArmourActors(actor) && state.WearsArmour)
            plan.Notes.Add("Kokiri tunic: the player's own model (the game's Armor_Adult_Normal is an empty stand-in).");

        // the helper-bone rule: Physics -> ControllerSet -> HelperBoneList[0]
        if (docs.Component(actor, "PhysicsRef")?.GetValueOrDefault("ControllerSetPath") is string csRef
            && docs.Member(actor, csRef) is { } cs
            && (cs.GetValueOrDefault("HelperBoneList") as List<object?>)?.OfType<Dictionary<string, object?>>().FirstOrDefault()?.GetValueOrDefault("FilePath") is string fp
            && docs.Member(actor, fp) is { } helper)
        {
            plan.HelperDoc = helper;
            plan.HelperSource = ResourcePaths.Member(fp);
        }
        else plan.Notes.Add("No helper-bone settings found: the wrists and elbows play the clip's stored helper tracks.");
        return plan;
    }

    /// A HiddenMaterialGroupList: group name -> its material names.
    static Dictionary<string, List<string>> Groups(Dictionary<string, object?>? doc)
    {
        var res = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var g in (doc?.GetValueOrDefault("HiddenMaterialGroupList") as List<object?> ?? []).OfType<Dictionary<string, object?>>())
            if (g.GetValueOrDefault("GroupName") is string name)
                res[name] = (g.GetValueOrDefault("MaterialNameList") as List<object?> ?? []).OfType<string>().ToList();
        return res;
    }

    static HashSet<string> HiddenBy(Dictionary<string, List<string>> groups, HashSet<string> hiddenGroups)
    {
        var res = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, mats) in groups) if (hiddenGroups.Contains(name)) res.UnionWith(mats);
        return res;
    }
}
