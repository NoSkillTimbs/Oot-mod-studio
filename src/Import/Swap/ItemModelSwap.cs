using System.Globalization;
using OotModStudio.Catalog;
using OotModStudio.Containers;
using OotModStudio.Mods;
using OotModStudio.Schedule;
using static OotModStudio.Catalog.ActorPacks;   // pack editing: Doc, Merged, Put, Clone

namespace OotModStudio.Import.Swap;

/// The item swap (Items › Swap model): another item's own game model on an item (the Kokiri Sword with the Master
/// Sword's model), the way the character swap does it, for items only.
///
/// The character swap (<see cref="ModelSwap"/>) already works on item actors: it gives every actor showing the
/// target's model a new model in the source's own model project (its textures and colours load as they are), points
/// the actor's pack ModelInfo at it, copies the target's animation sets and retargets them onto it, and takes the
/// source's cloth. So the swap itself is ModelSwap's, run with the options that keep an item as it is (no size scale,
/// no bone-axis turns). What items need on top, made here:
///  * <b>who</b>: the source actor is the one that holds the item the way the target is held (its WeaponParam,
///    ShieldParam, BowParam or SheathParam), not the plain character a character swap looks for.
///  * <b>bones</b>: the game's code finds an item's bones by name (the hookshot's tip and claws, the slingshot's seed,
///    the shield's arm strap); every bone of the target's model the new one lacks is added, unskinned, where the
///    target has it (<see cref="AddTargetBones"/>), so nothing the code looks up is missing.
///  * <b>where it sits</b>: the item keeps the source's own look and size; only its attach offsets change. The
///    source's Draw/Sheath/Ride offsets (and the bow and shield nudges) are put in the target's WeaponParam /
///    ShieldParam / BowParam / SheathParam, so the new model sits in the hand and on the back as the source does
///    (<see cref="FitAttachments"/>). An item's drawn offsets are zero (its model's origin is the grip); the stowed
///    ones differ with its length.
///  * <b>pairs</b>: a sword is stowed inside its sheath (WeaponParam.SheathName); when both swords have one, the
///    target's sheath gets the source's sheath too, so the blade fits its scabbard (<see cref="Resolve"/>).
public static class ItemModelSwap
{
    /// The catalog kinds the item swap works on (the Items tab's).
    public static readonly CatalogKind[] Kinds = [CatalogKind.Item, CatalogKind.Weapon, CatalogKind.Equipment];

    public static bool IsItem(CatalogEntry e) => Array.IndexOf(Kinds, e.Kind) >= 0;

    /// The swap's options for items: the item keeps its own size (no RetargetScale: that is for characters' bodies)
    /// and its bones keep their own axes (a rigid model has no body to line up). Cutscene clips are retargeted.
    public static SwapOptions Options(bool cutscenes = true) => new() { Cutscenes = cutscenes, MatchSize = false, FixAxes = false, TuneDresses = false };

    // ================================================================== the sources (pure rules)

    /// One item that can be put on the target.
    /// <param name="SameKind">a sword for a sword, a shield for a shield, a held item for a held item: listed first</param>
    /// <param name="FitLine">line 2 of its row</param>
    /// <param name="Unusable">why it can't be swapped in (null: it can)</param>
    public sealed record Candidate(CatalogEntry Entry, bool SameKind, string FitLine, string? Unusable);

    /// The items that can give <paramref name="target"/> their model: every other item with a model file (never a
    /// character, never the target or another entry of the same model), the same kind first, then by name.
    public static List<Candidate> Candidates(GameCatalog catalog, CatalogEntry target)
    {
        string? tm = ModelOf(target);
        var tBones = catalog.BoneNames(target);
        return catalog.Entries
            .Where(e => IsItem(e) && e != target && e.Id != target.Id && ModelOf(e) is { } m && m != tm)
            .Select(e =>
            {
                bool same = SameKind(e, target);
                return new Candidate(e, same, FitLine(e, target, same), Unusable(e, target, catalog.BoneNames(e), tBones));
            })
            .OrderBy(c => c.SameKind ? 0 : 1).ThenBy(c => c.Unusable == null ? 0 : 1)
            .ThenBy(c => c.Entry.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Entry.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// The model file the game loads for an entry (.bfres.zs).
    public static string? ModelOf(CatalogEntry e) => e.ModelPaths.FirstOrDefault(p => p.EndsWith(".bfres.zs", StringComparison.Ordinal));

    /// The kind an item is, in a word, by how it is carried: "sword" (the Deku Stick too), "shield", "sheath",
    /// "quiver", "held item" (bows, the slingshot, the hookshot, the hammer, the boomerang and other tools), "mask" (and
    /// the head gear, the lens), "tunic", "boots", "gauntlets", "accessory"; for the rest its group ("item",
    /// "NPC gear").
    public static string KindOf(CatalogEntry e) => e.Slot switch
    {
        EquipmentSlot.None => e.Category.Length > 0 ? (e.Category == GameCatalog.NpcGearCategory ? "NPC gear" : e.Category.ToLowerInvariant()) : e.Kind.ToString().ToLowerInvariant(),
        EquipmentSlot.Bow or EquipmentSlot.Slingshot or EquipmentSlot.Hookshot or EquipmentSlot.Boomerang or EquipmentSlot.Hammer or EquipmentSlot.Tool => "held item",
        EquipmentSlot.Head or EquipmentSlot.Mask or EquipmentSlot.Lens => "mask",
        var s => s.ToString().ToLowerInvariant(),
    };

    /// The same kind (<see cref="KindOf"/>): a sword for a sword, a shield for a shield, a held item for a held item.
    public static bool SameKind(CatalogEntry a, CatalogEntry b) => KindOf(a) == KindOf(b) && (a.Slot != EquipmentSlot.None) == (b.Slot != EquipmentSlot.None);

    /// Line 2 of a source row: "Same kind · sword", or "Another kind (shield): it may not sit right".
    public static string FitLine(CatalogEntry source, CatalogEntry target, bool sameKind) =>
        sameKind ? $"Same kind · {KindOf(source)}" : $"Another kind ({KindOf(source)}): it may not sit right on the {KindOf(target)}'s place";

    /// A model worn on the body (a mask, a tunic, boots): its bones follow Link's bones of the same name.
    public static bool IsWorn(IReadOnlyCollection<string> bones) => bones.Contains("Spine_1") || bones.Contains("Waist");

    /// "Adult" / "Child" in an id (Armor_Adult_Zora, Armor_Child_Mask_Bunny), else null.
    static string? AgeOf(string id) => id.Contains("_Adult", StringComparison.Ordinal) ? "Adult" : id.Contains("_Child", StringComparison.Ordinal) ? "Child" : null;

    /// Why <paramref name="source"/> can't give <paramref name="target"/> its model; null when it can.
    ///  * no model file, or no game actor shows it (the broken-pieces models: the swap takes the source's setup from
    ///    the actor that shows it);
    ///  * a worn target (its bones follow Link's by name) from a model that isn't worn, or worn by the other age.
    public static string? Unusable(CatalogEntry source, CatalogEntry target, IReadOnlyCollection<string> sourceBones, IReadOnlyCollection<string> targetBones)
    {
        if (ModelOf(source) == null) return "It has no model file to swap in";
        if (source.Actors.Count == 0) return "No game actor shows this model (a spare or broken-pieces model), so there's no setup to take from it";
        if (IsWorn(targetBones))
        {
            if (!IsWorn(sourceBones)) return $"The {target.DisplayName} is worn and follows Link's bones; this model isn't made to be worn";
            if (AgeOf(source.Id) is { } sa && AgeOf(target.Id) is { } ta && sa != ta)
                return $"Made for {(sa == "Adult" ? "Adult" : "Young")} Link's body; the {target.DisplayName} is worn by {(ta == "Adult" ? "Adult" : "Young")} Link";
        }
        return null;
    }

    // ================================================================== resolving

    /// One swap the item swap makes: <paramref name="SourceActor"/>'s model onto every actor in <paramref name="Targets"/>.
    /// <param name="What">"the item", or "its sheath" for the pair</param>
    public sealed record Pair(string What, string SourceModel, string TargetModel, string SourceActor, IReadOnlyList<string> Targets);

    /// What the swap of one source onto one target makes; <see cref="WhyNot"/> when it can't.
    public sealed record Request(IReadOnlyList<Pair> Pairs, string? WhyNot)
    {
        public bool CanSwap => WhyNot == null && Pairs.Count > 0 && Pairs[0].Targets.Count > 0;
        public int TargetCount => Pairs.Sum(p => p.Targets.Count);
        /// The sheath pair, when the swap makes one.
        public Pair? Sheath => Pairs.Skip(1).FirstOrDefault();
    }

    /// The parameters that place an item on its user (the source's offsets go into the target's).
    static readonly string[] PlaceTypes = ["WeaponParam", "ShieldParam", "BowParam", "HookshotParam", "SheathParam"];

    static bool HasType(ActorInfo a, string type) => a.Components.Values.Any(v => ComponentType(v) == type);

    /// The types of placing parameter an actor has.
    static IEnumerable<string> PlaceTypesOf(ActorInfo a) => PlaceTypes.Where(t => HasType(a, t));

    /// Works out the swap of the item showing <paramref name="sourceModel"/> onto every actor showing
    /// <paramref name="targetModel"/>, and its sheath pair. Never the player's own actors.
    public static Request Resolve(ActorIndex index, string sourceModel, string targetModel, string sourceName = "the source", string targetName = "the target")
    {
        if (sourceModel == targetModel) return new([], $"{sourceName} already shows that model");
        var targets = Shown(index, targetModel).Where(a => !index.ActorsUsingModel(sourceModel).Contains(a)).ToList();
        if (targets.Count == 0) return new([], $"No game actor shows {targetName}'s model through its pack, so there is nothing to point at another model");
        var source = SourceActorFor(index, sourceModel, targets);
        if (source == null) return new([], $"No game actor shows {sourceName}'s model, so there's no setup to take from it");
        var pairs = new List<Pair> { new("the item", sourceModel, targetModel, source, targets) };
        // the sheath pair: the target's sword is stowed in one, and so is the source's
        if (targets.Select(t => SheathOf(index.Actor(t))).FirstOrDefault(s => s != null) is { } tSheath && SheathOf(index.Actor(source)) is { } sSheath
            && index.Actor(tSheath)?.ModelPath is { } tsm && index.Actor(sSheath)?.ModelPath is { } ssm && tsm != ssm)
        {
            var sheathTargets = Shown(index, tsm).Where(a => a != sSheath).ToList();
            if (sheathTargets.Count > 0) pairs.Add(new("its sheath", ssm, tsm, sSheath, sheathTargets));
        }
        return new(pairs, null);
    }

    /// The actors showing a model, the player's own left out, by name.
    static List<string> Shown(ActorIndex index, string model) =>
        index.ActorsUsingModel(model).Where(a => !a.StartsWith("Player_", StringComparison.Ordinal) && !a.StartsWith("PouchPlayer_", StringComparison.Ordinal))
             .Order(StringComparer.Ordinal).ToList();

    /// The actor the swap takes the source's model and setup from: the one held as the targets are held (the same
    /// WeaponParam / ShieldParam / BowParam / SheathParam), then the equipped one (Weapon_), the item (Item_, Obj_),
    /// never a cutscene copy (Dm_) before them, then the shortest name. Null when no actor shows the model.
    public static string? SourceActorFor(ActorIndex index, string sourceModel, IReadOnlyList<string> targets)
    {
        var wanted = targets.Select(index.Actor).OfType<ActorInfo>().SelectMany(PlaceTypesOf).ToHashSet(StringComparer.Ordinal);
        return Shown(index, sourceModel)
            .OrderBy(a => index.Actor(a) is { } info && PlaceTypesOf(info).Any(wanted.Contains) ? 0 : 1)
            .ThenBy(a => a.StartsWith("Weapon_", StringComparison.Ordinal) ? 0 : a.StartsWith("Item_", StringComparison.Ordinal) || a.StartsWith("Obj_", StringComparison.Ordinal) ? 1 : a.StartsWith("Dm_", StringComparison.Ordinal) ? 3 : 2)
            .ThenBy(a => a.Length).ThenBy(a => a, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// The sheath actor a weapon is stowed in (its WeaponParam.SheathName), or null.
    public static string? SheathOf(ActorInfo? weapon) =>
        weapon?.Facts.GetValueOrDefault("WeaponParam.SheathName") is { Length: > 0 } r ? Path.GetFileName(Normalize(r)).Split('.')[0] : null;

    // ================================================================== running

    /// Plans, writes and reads back each pair onto each of its targets (the first target of each pair retargets its
    /// cutscene clips; the others share them). Returns one <see cref="ModelSwap.Done"/> per target written. A Cancel
    /// stops after the file being made, as the character swap does; the list then ends at the stopped target.
    public static List<ModelSwap.Done> Run(Studio studio, Request req, ModTarget into, SwapOptions? options = null,
                                           IProgress<(double Fraction, string File)>? progress = null, CancellationToken cancel = default)
    {
        if (!req.CanSwap) throw new InvalidOperationException(req.WhyNot ?? "Nothing to swap.");
        options ??= Options();
        var done = new List<ModelSwap.Done>();
        int total = req.TargetCount, k = 0;
        foreach (var pair in req.Pairs)
        {
            for (int i = 0; i < pair.Targets.Count; i++, k++)
            {
                if (cancel.IsCancellationRequested) return done;
                string target = pair.Targets[i];
                int at = k;
                var o = i == 0 ? options : options.ForOtherTarget();
                var plan = ModelSwap.Plan(studio, target, pair.SourceActor, into.Root, o);
                ItemPlans.AddOrUpdate(plan, pair.What);   // its build record says it is an item's (SwapBuild rebuilds it through here)
                var step = progress == null ? null : new SyncProgress<(double Fraction, string File)>(x => progress.Report(((at + x.Fraction) / total, $"{target}: {Path.GetFileName(x.File)}")));
                var res = ModelSwap.Write(studio, plan, into, step, cancel);
                if (ModelSwap.WasCancelled(res)) { done.Add(new ModelSwap.Done(plan, res, [])); return done; }
                List<string> inPlace = [];
                try
                {
                    AddTargetBones(studio, plan, into, res);
                    inPlace = FitAttachments(studio, plan, pair, into, res);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
                {
                    res.Warnings.Add($"{target}: the item's bones or attach offsets couldn't be fitted ({e.Message}); it shows the new model at the target's own offsets");
                }
                ItemWords(plan, res);
                // the members changed in place hold a node type the character swap's read-back can't read: Check reads them
                string pack = ResourcePaths.ActorPack(target);
                var problems = ModelSwap.Verify(studio, plan, into.Root)
                    .Where(x => !inPlace.Any(m => x.StartsWith($"{pack}:{m}: Unsupported BYML node type", StringComparison.Ordinal))).ToList();
                problems.AddRange(Check(studio, plan, pair, into.Root));
                done.Add(new ModelSwap.Done(plan, res, problems));
            }
        }
        progress?.Report((1, ""));
        return done;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SwapPlan, string> ItemPlans = new();

    /// The plan is one of an item swap's (made by <see cref="Run"/>).
    internal static bool IsItemPlan(SwapPlan plan) => ItemPlans.TryGetValue(plan, out _);
    /// The pair an item swap's plan was made for ("the item", "its sheath"), or null.
    internal static string? ItemWhat(SwapPlan plan) => ItemPlans.TryGetValue(plan, out var w) ? w : null;

    /// The character swap's words that don't fit an item: an item with no AnimationParam is normal (a sheath, a pouch
    /// icon), so it is a note, not a warning.
    static void ItemWords(SwapPlan plan, SwapResult res)
    {
        string noAnims = $"{plan.TargetActor} has no AnimationParam";
        foreach (var w in res.Warnings.Where(w => w.StartsWith(noAnims, StringComparison.Ordinal)).ToList())
        {
            res.Warnings.Remove(w);
            res.Notes.Add($"{plan.TargetActor} has no animations of its own (normal for this item): the new model is shown still.");
        }
    }

    // ------------------------------------------------------------------ bones

    /// Adds every bone of the target's model the new model lacks (unskinned, the target's own placement), parents
    /// first, so a bone the game's code finds by name (the hookshot's tip, the slingshot's seed) is there. Writes the
    /// model again only when it lacked one.
    internal static void AddTargetBones(Studio studio, SwapPlan plan, ModTarget into, SwapResult res)
    {
        if (ModdedRomfs.Read(studio, plan.NewModel, into.Root) is not { FromMod: true } made) return;
        if (ModdedRomfs.ReadGame(studio, plan.TargetModel) is not { } target) return;
        var add = MissingBones(PlayerModel.Bones(made.Plain), PlayerModel.Bones(target.Plain), out var skipped);
        foreach (var s in skipped) res.Notes.Add($"{plan.TargetActor}: bone {s} of the target isn't added (its parent isn't in the new model)");
        if (add.Count == 0) return;
        var bytes = PlayerModel.Build(made.Plain, target.Plain, add, [], plan.ModelProject, plan.Fmdb, out var rep);
        res.Written.Add(ModWrites.Write(studio, into, plan.NewModel, bytes));
        res.Notes.Add($"model: {add.Count} bone(s) of the target added so the game finds them ({string.Join(", ", add.Take(8))}{(add.Count > 8 ? "…" : "")}); {rep.BonesBefore} -> {rep.BonesAfter} bones, the mesh unchanged");
    }

    /// The target's bones the new model lacks, parents first (each parent is the new model's or added before it);
    /// <paramref name="skipped"/>: the ones whose parent can't be found.
    public static List<string> MissingBones(IReadOnlyList<RawBone> have, IReadOnlyList<RawBone> target, out List<string> skipped)
    {
        var names = have.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        var add = new List<string>();
        skipped = [];
        foreach (var b in target)
        {
            if (names.Contains(b.Name)) continue;
            string parent = b.Parent >= 0 && b.Parent < target.Count ? target[b.Parent].Name : "";
            if (parent.Length == 0 || !names.Contains(parent)) { skipped.Add(b.Name); continue; }
            add.Add(b.Name);
            names.Add(b.Name);
        }
        return add;
    }

    // ------------------------------------------------------------------ attach offsets

    /// A parameter key that places the item: DrawTransOffset, SheathRotateOffset, RideTransOffset,
    /// TransOffsetAffectToBow…
    public static bool IsPlacingKey(string key) => key.Contains("TransOffset", StringComparison.Ordinal) || key.Contains("RotateOffset", StringComparison.Ordinal);

    /// One offset the target takes from the source: a placing key and its X, Y, Z.
    public sealed record Offset(string Key, float[] Value);

    /// Puts the source's attach offsets in the target's placing parameters (WeaponParam, ShieldParam, BowParam,
    /// HookshotParam, SheathParam), each document started from the game's copy (a swap made again with another source
    /// is redone, not built upon). Every other value (its scale on the player, its bones, its sounds) stays the
    /// target's. Writes the pack again only when something changed.
    /// Returns the members changed in place (<see cref="BymlVectorPatch"/>): the type-preserving reader can't read
    /// them, so the character swap's read-back can't either (<see cref="Check"/> reads them instead).
    internal static List<string> FitAttachments(Studio studio, SwapPlan plan, Pair pair, ModTarget into, SwapResult res)
    {
        var inPlace = new List<string>();
        string packPath = ResourcePaths.ActorPack(plan.TargetActor);
        if (ModdedRomfs.Read(studio, packPath, into.Root) is not { FromMod: true } mine || ModdedRomfs.ReadGame(studio, packPath) is not { } game) return inPlace;
        var members = GameSarc.Read(mine.Plain);
        var gameMembers = GameSarc.Read(game.Plain);
        bool changed = false;
        foreach (var (member, offsets, line) in Offsets(studio, plan.TargetActor, gameMembers, pair))
        {
            if (!gameMembers.TryGetValue(member, out var gameBytes)) continue;
            List<string> leftOut = [];
            var bytes = offsets.Count == 0 ? gameBytes : SetOffsets(gameBytes, offsets, out leftOut);
            if (offsets.Count > 0 && !Readable(gameBytes)) inPlace.Add(member);
            if (line != null) res.Notes.Add(line);
            foreach (var k in leftOut) res.Warnings.Add($"{plan.TargetActor}: {k} couldn't be set in {member} (the game's document doesn't hold it in a form that can be changed in place); it stays the target's");
            if (!members.TryGetValue(member, out var before) || !before.AsSpan().SequenceEqual(bytes)) { members[member] = bytes; changed = true; }
        }
        if (DestructionMember(gameMembers, plan.TargetActor) is { } dm && gameMembers.ContainsKey(dm))
            res.Notes.Add($"{plan.TargetActor}: when it breaks or burns, its pieces are still the game's own (its DestructionParam is left as it is).");
        if (changed) res.Written.Add(ModWrites.Write(studio, into, packPath, WriteSarc(mine.Plain, members)));
        return inPlace;
    }

    /// The type-preserving reader reads every node of the document.
    static bool Readable(byte[] doc)
    {
        try { BymlDoc.Parse(doc); return true; }
        catch (InvalidDataException) { return false; }
    }

    /// The target's placing documents (pack member) and the source's offsets each takes (none: the game's copy as it
    /// is), from the game's copies; the line says what moved, for the log.
    internal static List<(string Member, List<Offset> Offsets, string? Line)> Offsets(Studio studio, string targetActor, Dictionary<string, byte[]> gameMembers, Pair pair)
    {
        var res = new List<(string, List<Offset>, string?)>();
        if (PlainMerged(gameMembers, ResourcePaths.ActorParamMember(targetActor))?.GetValueOrDefault("Components") is not Dictionary<string, object?> comps) return res;
        foreach (var (_, v) in comps)
        {
            if (v is not string r || r.Length == 0) continue;
            string member = Normalize(r), type = ComponentType(member);
            if (Array.IndexOf(PlaceTypes, type) < 0 || PlainMerged(gameMembers, member) is not { } mergedTarget) continue;
            var offsets = new List<Offset>();
            string? line = null;
            if (SourceParam(studio, pair, type) is { } source)
            {
                var moved = new List<string>();
                foreach (var (k, sv) in source.Doc.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    if (!IsPlacingKey(k) || Byml.Vec3(sv) is not { } vec) continue;
                    if (Byml.Vec3(mergedTarget.GetValueOrDefault(k)) is { } tv && tv.SequenceEqual(vec)) continue;
                    offsets.Add(new Offset(k, vec));
                    moved.Add($"{k} {Byml.Format(mergedTarget.GetValueOrDefault(k))} -> {Byml.Format(sv)}");
                }
                if (moved.Count > 0) line = $"{targetActor}: {type} offsets as {source.Actor} has them ({string.Join("; ", moved)}), so the new model sits as the source's does";
            }
            res.Add((member, offsets, line));
        }
        return res;
    }

    /// The source's own placing document of a type (merged), from the game's pack of the first actor showing the
    /// source's model that has one (the pair's source actor first).
    static (string Actor, Dictionary<string, object?> Doc)? SourceParam(Studio studio, Pair pair, string type)
    {
        var index = ActorIndex.For(studio);
        foreach (var a in new[] { pair.SourceActor }.Concat(Shown(index, pair.SourceModel)).Distinct())
        {
            if (index.Actor(a) is not { } info || info.Components.Values.FirstOrDefault(c => ComponentType(c) == type) is not { } member) continue;
            if (ModdedRomfs.ReadGame(studio, ResourcePaths.ActorPack(a)) is not { } p) continue;
            if (PlainMerged(GameSarc.Read(p.Plain), member) is { } d) return (a, d);
        }
        return null;
    }

    /// A member as read (every node type, read only) with its $parent chain merged in.
    static Dictionary<string, object?>? PlainMerged(IReadOnlyDictionary<string, byte[]> files, string member, int depth = 0)
    {
        if (!files.TryGetValue(Normalize(member), out var b) || !Containers.GameByml.IsByml(b) || Byml.AsDict(Containers.GameByml.ParsePlain(b)) is not { } d) return null;
        if (depth < 16 && d.GetValueOrDefault("$parent") is string { Length: > 0 } p && PlainMerged(files, p, depth + 1) is { } pd) d = Byml.Merge(pd, d);
        return d;
    }

    static string? DestructionMember(Dictionary<string, byte[]> members, string actor) =>
        PlainMerged(members, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") is Dictionary<string, object?> c && c.GetValueOrDefault("DestructionRef") is string { Length: > 0 } r ? Normalize(r) : null;

    /// The document with the offsets set. Written again by the type-preserving writer when it reads every node of
    /// the document (a key the document lacks is added); else (a ShieldParam holds a node type the writer doesn't
    /// know) each offset's X, Y and Z are changed in place, when the document holds that key as a vector of its own
    /// (not shared with another key). <paramref name="leftOut"/>: the keys that couldn't be set.
    public static byte[] SetOffsets(byte[] doc, IReadOnlyList<Offset> offsets, out List<string> leftOut)
    {
        leftOut = [];
        Dictionary<string, object?>? tree;
        try { tree = BymlDoc.Parse(doc) as Dictionary<string, object?>; }
        catch (InvalidDataException) { tree = null; }
        if (tree != null)
        {
            foreach (var o in offsets) tree[o.Key] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["X"] = o.Value[0], ["Y"] = o.Value[1], ["Z"] = o.Value[2] };
            return BymlDoc.Write(tree, (ushort)(doc[2] | doc[3] << 8));
        }
        var res = doc.ToArray();
        foreach (var o in offsets) if (!BymlVectorPatch.Set(res, o.Key, o.Value)) leftOut.Add(o.Key);
        return res;
    }

    // ------------------------------------------------------------------ reading back

    /// What the item swap adds to the character swap's read-back: the target's pack points at the new model in the
    /// source's model project (as the game and the preview read it, <see cref="ModModels.RedirectedModel"/>), the new
    /// model has every bone of the target's, and the placing offsets are the source's.
    public static List<string> Check(Studio studio, SwapPlan plan, Pair pair, string modRoot)
    {
        var problems = new List<string>();
        string t = plan.TargetActor;
        var shown = ModModels.RedirectedModel(studio, t, modRoot);
        if (shown != plan.NewModel) problems.Add($"{t}: its pack shows {shown ?? "the game's own model"}, expected {plan.NewModel}");
        try
        {
            if (ModdedRomfs.Read(studio, plan.NewModel, modRoot) is { FromMod: true } made && ModdedRomfs.ReadGame(studio, plan.TargetModel) is { } target)
            {
                var missing = MissingBones(PlayerModel.Bones(made.Plain), PlayerModel.Bones(target.Plain), out _);
                if (missing.Count > 0) problems.Add($"{t}: the new model lacks {missing.Count} of the target's bones ({string.Join(", ", missing.Take(5))})");
            }
            string packPath = ResourcePaths.ActorPack(t);
            if (ModdedRomfs.Read(studio, packPath, modRoot) is { FromMod: true } mine && ModdedRomfs.ReadGame(studio, packPath) is { } game)
            {
                var members = GameSarc.Read(mine.Plain);
                foreach (var (member, want, _) in Offsets(studio, t, GameSarc.Read(game.Plain), pair))
                {
                    var have = PlainMerged(members, member);
                    foreach (var o in want)
                        if (Byml.Vec3(have?.GetValueOrDefault(o.Key)) is not { } hv || !hv.SequenceEqual(o.Value))
                            problems.Add($"{t}: {member} {o.Key} is {Byml.Format(have?.GetValueOrDefault(o.Key))}, expected {string.Join(", ", o.Value.Select(x => x.ToString("0.####", CultureInfo.InvariantCulture)))}");
                }
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { problems.Add($"{t}: {e.Message}"); }
        return problems;
    }

    /// The model the mod at <paramref name="modRoot"/> makes the item draw (the first of its actors whose pack the mod
    /// points at another model, as the game reads it), whether the mod is on or not; null when the mod leaves it as
    /// the game has it. The Items preview shows this after a swap.
    public static string? ShownModel(Studio studio, CatalogEntry item, string modRoot)
    {
        foreach (var actor in item.Actors)
            if (ModdedRomfs.Override(modRoot, ResourcePaths.ActorPack(actor)) != null && ModModels.RedirectedModel(studio, actor, modRoot) is { } m) return m;
        return null;
    }

    // ------------------------------------------------------------------ words

    /// What a request makes, a line per pair ("Kokiri Sword: 2 actor(s) (Item_Sword_Kokiri, Weapon_Sword_Kokiri) show
    /// Weapon_Sword_Master.Weapon_Sword_Master.bfres.zs from Weapon_Sword_Master").
    public static string Describe(Request req, string target)
    {
        if (!req.CanSwap) return $"can't swap: {req.WhyNot}\n";
        var sb = new System.Text.StringBuilder();
        foreach (var p in req.Pairs)
            sb.Append(CultureInfo.InvariantCulture, $"{(p.What == "the item" ? target : target + "'s sheath")}: {p.Targets.Count} actor(s) ({string.Join(", ", p.Targets)}) show {Path.GetFileName(p.SourceModel)} from {p.SourceActor}\n");
        return sb.ToString();
    }
}

/// item-swap &lt;target item&gt; &lt;source item&gt; &lt;mod folder&gt; [--plan] [--no-cutscenes]: an item given another item's
/// model (<see cref="ItemModelSwap"/>). An item is a model path (Model/Weapon_Sword_Kokiri.Weapon_Sword_Kokiri.bfres.zs),
/// a model name whose project is its own (Weapon_Sword_Kokiri), or an actor that shows it (Item_Sword_Kokiri).
/// Not hooked into the app's command line yet (Cli.cs: case "item-swap": return ItemSwapCli.Run(studio, args);).
public static class ItemSwapCli
{
    public const string Usage = "item-swap <target item, e.g. Weapon_Sword_Kokiri> <source item, e.g. Weapon_Sword_Master> <mod folder> [--plan] [--no-cutscenes]";

    public static int Run(Studio studio, List<string> args, TextWriter? output = null)
    {
        var o = output ?? Console.Out;
        bool planOnly = args.Remove("--plan"), cutscenes = !args.Remove("--no-cutscenes");
        if (args.Count < 3) { o.WriteLine(Usage); return 1; }
        if (studio.Vanilla == null) throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        var index = ActorIndex.For(studio);
        string target = ModelFor(studio, index, args[0]), source = ModelFor(studio, index, args[1]);
        var req = ItemModelSwap.Resolve(index, source, target, args[1], args[0]);
        o.Write(ItemModelSwap.Describe(req, args[0]));
        if (!req.CanSwap) return 1;
        if (planOnly) return 0;
        string mod = Path.GetFullPath(args[2]);
        var into = ModWrites.For(studio, mod);
        List<ModelSwap.Done> done;
        using (var writing = ModWrites.Open(studio, into, "the item swap"))
        {
            var point = SwapRestore.Begin(into);   // for "Restore the game's model", as the window's swap
            done = ItemModelSwap.Run(studio, req, into, ItemModelSwap.Options(cutscenes));
            writing.Commit();
            if (!done.Any(d => d.Cancelled))
            {
                SwapRestore.Record(into, point, done.Select(d => d.Plan).ToList(), writing.Written, args[1], out var problem);
                if (problem != null) o.WriteLine("warning: " + problem);
            }
        }
        int problems = 0;
        foreach (var d in done)
        {
            o.WriteLine($"{d.Plan.TargetActor}: {d.Result.Written.Count} file(s) written{(d.Result.Unchanged.Count > 0 ? $", {d.Result.Unchanged.Count} already as they should be" : "")}");
            foreach (var w in d.Result.Written) o.WriteLine($"  wrote {w.RomfsPath}{(w.Backup != null ? " (previous copy backed up)" : "")}");
            foreach (var n in d.Result.Notes) o.WriteLine("  note: " + n);
            foreach (var w in d.Result.Warnings) o.WriteLine("  warning: " + w);
            foreach (var p in d.Problems) o.WriteLine("  problem: " + p);
            problems += d.Problems.Count;
        }
        o.WriteLine(problems == 0 ? "check: every written file reads back; each target's pack shows the new model, with the source's attach offsets" : $"check FAILED: {problems} problem(s)");
        return problems == 0 ? 0 : 1;
    }

    /// The model an argument names: a model path, a model whose project is its own name, or an actor's model.
    public static string ModelFor(Studio studio, ActorIndex index, string what)
    {
        if (what.StartsWith("Model/", StringComparison.Ordinal)) return what;
        string own = ResourcePaths.Model(what, what);
        if (index.ActorsUsingModel(own).Count > 0 || (studio.Vanilla?.Exists(own) ?? false)) return own;
        if (index.Actor(what)?.ModelPath is { } m) return m;
        throw new ArgumentException($"{what} is neither a model nor an actor with a model");
    }
}

/// Changes a vector's X, Y and Z in a BYML document in place (for documents the type-preserving writer can't write
/// back: a node type it doesn't know). Only a key of the root dictionary whose value is a dictionary of three floats
/// X, Y, Z of its own is changed: a container whose offset is found anywhere else in the file (another value might
/// share it) is left alone.
public static class BymlVectorPatch
{
    static uint U32(byte[] b, int o) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));

    static string[] Keys(byte[] b)
    {
        int o = (int)U32(b, 4);
        if (o <= 0 || o + 4 > b.Length || b[o] != 0xC2) return [];
        int n = (int)(U32(b, o) >> 8);
        var res = new string[n];
        for (int i = 0; i < n; i++)
        {
            int s = o + (int)U32(b, o + 4 + 4 * i);
            int z = Array.IndexOf(b, (byte)0, s);
            if (s <= 0 || z < s) return [];
            res[i] = System.Text.Encoding.UTF8.GetString(b, s, z - s);
        }
        return res;
    }

    /// True when <paramref name="key"/>'s X, Y and Z are now <paramref name="xyz"/>.
    public static bool Set(byte[] b, string key, float[] xyz)
    {
        if (b.Length < 16 || b[0] != (byte)'Y' || b[1] != (byte)'B') return false;
        var keys = Keys(b);
        int k = Array.IndexOf(keys, key), kx = Array.IndexOf(keys, "X"), ky = Array.IndexOf(keys, "Y"), kz = Array.IndexOf(keys, "Z");
        if (k < 0 || kx < 0 || ky < 0 || kz < 0) return false;
        int root = (int)U32(b, 12);
        if (root <= 0 || root + 4 > b.Length || b[root] != 0xC1) return false;
        int n = (int)(U32(b, root) >> 8), vec = -1;
        for (int i = 0; i < n; i++)
        {
            int e = root + 4 + 8 * i;
            if ((int)(U32(b, e) & 0xFFFFFF) != k) continue;
            if (b[e + 3] != 0xC1) return false;
            vec = (int)U32(b, e + 4);
        }
        if (vec <= 0 || vec + 4 > b.Length || b[vec] != 0xC1) return false;
        // its offset once in the file (the root's entry): no other value shares the container
        int seen = 0;
        for (int o = 0; o + 4 <= b.Length; o += 4) if (U32(b, o) == (uint)vec && ++seen > 1) return false;
        int m = (int)(U32(b, vec) >> 8);
        if (m != 3) return false;
        var at = new Dictionary<int, int>();
        for (int i = 0; i < m; i++)
        {
            int e = vec + 4 + 8 * i;
            if (b[e + 3] != 0xD2) return false;
            at[(int)(U32(b, e) & 0xFFFFFF)] = e + 4;
        }
        if (!at.ContainsKey(kx) || !at.ContainsKey(ky) || !at.ContainsKey(kz)) return false;
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(at[kx]), xyz[0]);
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(at[ky]), xyz[1]);
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(at[kz]), xyz[2]);
        return true;
    }
}
