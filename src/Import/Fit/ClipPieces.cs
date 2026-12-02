using System.Numerics;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.GameDraw;

namespace OotModStudio.Import.Fit;

/// What the clip check checks a body against, asked of the "what the game will draw" model (GameDrawModel: the worn
/// armour's models, how each is bound, what each hides), never derived again here:
///  * the Silver and Golden Gauntlets, the Iron and Hover Boots, the Goron and Zora tunics (each worn alone, in the
///    state the game draws it: the body's materials it hides left out of the check);
///  * a tunic whose model is the wearer's own copy (an import's or a swap's Goron / Zora tunic: the body is hidden
///    whole under it, G_Body) is not checked: it can't clip with itself;
///  * head gear: the Bunny Hood on Head_2 (as the hood test hangs it); back items: the stowed sword, sheath and shield
///    at the attach points as the model has them (EquipmentFit's pieces); the mod's own arm covers (PlayerFit's).
public static class ClipPieces
{
    public sealed class Set
    {
        public List<WornPiece> Pieces { get; } = [];
        public HelperBones? Helper { get; set; }
        public string? HelperSource { get; set; }
        public List<string> Notes { get; } = [];
        /// The wearer's model path as ModelInfo names it.
        public string? WearerPath { get; set; }
    }

    public static readonly (Gauntlets G, string Words)[] GauntletStates = [(Gauntlets.Silver, "Silver Gauntlets"), (Gauntlets.Golden, "Golden Gauntlets")];
    public static readonly (Boots B, string Words)[] BootStates = [(Boots.Iron, "Iron Boots"), (Boots.Hover, "Hover Boots")];
    public static readonly (Tunic T, string Words)[] TunicStates = [(Tunic.Goron, "Goron Tunic"), (Tunic.Zora, "Zora Tunic")];

    /// <param name="docs">the actor documents as the operation sees them (the mod's packs over the game's)</param>
    /// <param name="body">the wearer's model (the one ModelInfo names)</param>
    /// <param name="read">a romfs file (plain) as the operation sees it</param>
    /// <param name="game">a game file (plain)</param>
    /// <param name="bodyPlain">the wearer's model bytes (for the mod's own covers), or null</param>
    public static Set For(IActorDocs docs, string actor, PreviewModel body, Func<string, byte[]?> read, Func<string, byte[]?> game, byte[]? bodyPlain = null, bool items = true)
    {
        var set = new Set();
        var cache = new Dictionary<string, PreviewModel?>(StringComparer.OrdinalIgnoreCase);
        PreviewModel? Load(string rel)
        {
            if (cache.TryGetValue(rel, out var m)) return m;
            // a gear fit's copy of an armour model: the piece is the game's meshes in it, never the body's slimmer copy
            try { m = read(rel) is { } b ? PreviewModelLoader.Load(b, Path.GetFileName(rel)) : null; m?.Meshes.RemoveAll(x => ClipShrink.IsCopyShape(x.Name)); }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException) { m = null; }
            return cache[rel] = m;
        }
        GameDrawPlan? Plan(GameDrawState s)
        {
            try { return GameDrawModel.Resolve(docs, actor, s); }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or KeyNotFoundException or InvalidCastException) { set.Notes.Add($"clip check: what the game draws couldn't be read ({e.Message})"); return null; }
        }
        var basePlan = Plan(GameDrawState.Default);
        if (basePlan == null) return set;
        set.WearerPath = basePlan.Wearer.RomfsPath;
        try { if (basePlan.HelperDoc != null) { set.Helper = HelperBones.From(basePlan.HelperDoc, body); set.HelperSource = basePlan.HelperSource; } }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or KeyNotFoundException or InvalidCastException or NullReferenceException) { set.Notes.Add($"clip check: the helper-bone rule couldn't be read ({e.Message}); the clips' stored helper tracks play"); }
        if (!GameDrawModel.WearsArmourActors(actor)) return set;
        string wearerProject = Path.GetFileName(basePlan.Wearer.RomfsPath).Split('.')[0];

        void Add(GameDrawState s, DrawRole role, string words, PieceKind kind, string group)
        {
            if (Plan(s) is not { } plan) return;
            var d = plan.Models.FirstOrDefault(x => x.Role == role);
            if (d == null) { set.Notes.Add($"clip check: {words}: not drawn ({string.Join("; ", plan.Notes)})"); return; }
            if (kind == PieceKind.Tunic && Path.GetFileName(d.RomfsPath).Split('.')[0] == wearerProject)
            {
                set.Notes.Add($"clip check: {words}: the model's own copy ({d.RomfsPath}) is drawn and the body is hidden under it, so there is nothing to clip");
                return;
            }
            if (Load(d.RomfsPath) is not { } m) { set.Notes.Add($"clip check: {words}: {d.RomfsPath} couldn't be read; not checked"); return; }
            set.Pieces.Add(new WornPiece
            {
                Name = words, Kind = kind, Model = m, Hidden = d.HiddenMaterials, BodyHidden = plan.Wearer.HiddenMaterials,
                BoundByBoneName = d.BoundByBoneName, HideGroup = group,
            });
        }
        foreach (var (g, w) in GauntletStates) Add(new GameDrawState(Gauntlets: g), DrawRole.Gauntlets, w, PieceKind.Gauntlets, "G_Glove");
        foreach (var (b, w) in BootStates) Add(new GameDrawState(Boots: b), DrawRole.Boots, w, PieceKind.Boots, "G_Boots");
        // the tunics: a middle layer. The game draws the wearer's gloves, boots, hair and face over a worn tunic by design
        // (its hide list hides only the body under it), so what shows outside a tunic is meant to; and an import's or a
        // swap's tunic is its own copy, the body hidden whole under it. Neither is a clip to find: not checked.
        foreach (var (t, w) in TunicStates)
            if (Plan(new GameDrawState(Tunic: t)) is { } tp && tp.Models.FirstOrDefault(x => x.Role == DrawRole.Tunic) is { } td)
                set.Notes.Add(Path.GetFileName(td.RomfsPath).Split('.')[0] == wearerProject
                    ? $"clip check: {w}: the model's own copy is drawn and the body is hidden under it, so there is nothing to clip"
                    : $"clip check: {w}: not checked (a middle layer: the game draws the gloves, boots, hair and face over it by design)");
        if (!items) return set;

        // head gear: the Bunny Hood, hung on Head_2 by its own Head_2 (as the hood test hangs it)
        const string hoodPath = "Model/Armor_Child_Mask_Bunny.Armor_Child_Mask_Bunny.bfres.zs";
        try
        {
            if (body.Bone("Head_2") >= 0 && game(hoodPath) is { } hb)
            {
                var hood = PreviewModelLoader.Load(hb, "Armor_Child_Mask_Bunny");
                int h = hood.Bone("Head_2");
                if (h >= 0) set.Pieces.Add(new WornPiece { Name = "Bunny Hood", Kind = PieceKind.HeadGear, Model = hood, BoundByBoneName = false, AttachBone = "Head_2", AttachOffset = hood.Bones[h].InverseBind });
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException) { set.Notes.Add($"clip check: the Bunny Hood couldn't be read ({e.Message})"); }

        // back items, stowed, at the attach points the model has
        try
        {
            if (EquipmentFit.Load(actor, read, game, poses: false) is { } gear)
                foreach (var it in gear.Items.Where(i => i.Key is "sword_back" or "sheath" or "shield_back"))
                    if (body.Bone(it.Bone) >= 0)
                        set.Pieces.Add(new WornPiece { Name = it.Words, Kind = PieceKind.BackItem, Model = it.Model, BoundByBoneName = false, AttachBone = it.Bone, AttachOffset = it.Offset });
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or NullReferenceException or KeyNotFoundException) { set.Notes.Add($"clip check: the back items couldn't be read ({e.Message})"); }

        // the mod's own arm covers (PlayerFit's: a sleeve, a glove) over its arm skin
        if (bodyPlain != null)
            try
            {
                var raw = new PlayerFit.RawModel(bodyPlain);
                if (PlayerFit.ArmCoverFit.Skin(raw) is { } skin)
                {
                    var covers = new PlayerFit.ArmCoverFit(raw, skin).Covers(raw).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
                    var own = Enumerable.Range(0, body.Meshes.Count).Where(k => covers.Contains(body.Meshes[k].Name)).ToHashSet();
                    var inner = Enumerable.Range(0, body.Meshes.Count).Where(k => body.Meshes[k].Name == skin.Name).ToHashSet();
                    if (own.Count > 0 && inner.Count > 0)
                        set.Pieces.Add(new WornPiece { Name = "model's own arm covers", Kind = PieceKind.ModCover, Model = body, OwnMeshes = own, InnerMeshes = inner });
                }
            }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or NullReferenceException) { set.Notes.Add($"clip check: the model's own covers couldn't be read ({e.Message})"); }
        return set;
    }
}
