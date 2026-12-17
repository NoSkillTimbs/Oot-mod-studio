using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Schedule;
using static OotModStudio.Catalog.ActorPacks;   // pack editing: Doc, Merged, Put, Clone
using OotModStudio.Containers;

namespace OotModStudio.Import.Swap;

/// The Swap (GLOSSARY): any game character's own model on any other character, the player included, the way the
/// working community mods do it.
///  * The new model is the source's own game model under a new fmdb in the source's own model project, so its
///    materials, texture names, colour parameters and vertex colours are the game's and its textures load as they do
///    for the source. Only added: the bones the target's data and code name (unskinned), the hair material's name.
///  * The target's animation sets are copied under new names and played through the engine's retargeting from each
///    set's skeleton onto the new model (tracks of bones resting turned the other way left out).
///  * The target's ControllerSet takes the source's cloth and helper bones; its event switches point at the source's
///    cloth; its cutscene clips are retargeted onto the new model offline (<see cref="CutsceneRetarget"/>).
///  * Sizes are measured (<see cref="SwapSize"/>): NPC sets get the game's RetargetScale beyond 5%; the player none
///    (the game ignores it there).
///  * The player as the target is the player variant: Link's sets and actor stay, the source's face clips play in the
///    player's sequence files, the inventory player and (adult) the tunics show the new model, and the bones the
///    player's code looks up are added.
/// Every read goes through the swap baseline (<see cref="SwapBaseline"/>): what the swap rewrites starts from the
/// game's copy, everything else is the mod's. <see cref="Plan"/> works out every file and how it is made, writing
/// nothing; <see cref="Write"/> makes and writes them; <see cref="Verify"/> reads them back.
public static partial class ModelSwap
{
    public static bool IsPlayer(string actor) => actor is "Player_Child" or "Player_Adult";

    /// One Link's model on the other: Model/Player_Adult.Player_Link_Child, its tunic copies included. It is the
    /// game's own player model, made for Link's sets, cloth and equipment, so nothing is fitted to it.
    public static bool IsLinkOnLink(string modelPath) =>
        System.Text.RegularExpressions.Regex.IsMatch(modelPath.Replace('\\', '/'), @"^Model/Player_(Adult\.Player_Link_Child|Child\.Player_Link_Adult)[_.]");

    /// "Link" for the player, else <see cref="NameOf"/>.
    public static string SourceName(string actor) => actor.StartsWith("Player_", StringComparison.Ordinal) ? "Link" : NameOf(actor);

    /// The new model's fmdb on a character: one per target actor, so several characters showing the same source never
    /// share a file. (On the player: Player_&lt;Name&gt;_&lt;Kind&gt;.)
    public static string FmdbFor(string targetActor) => "Swap_" + targetActor;

    public static string AnimProjectFor(string targetSet, string sourceName) => $"{targetSet}_As_{sourceName}";

    /// "Zelda" for Npc_Hylia_Zelda_Child, "Malon" for Npc_Hylia_Malon_Child, "Ruto_001" for Npc_Zora_Ruto_Child_001.
    public static string NameOf(string actor)
    {
        string[] drop = ["Npc", "Hylia", "Kokiri", "Goron", "Zora", "Gerudo", "Child", "Adult", "Scalable"];
        var parts = actor.Split('_', StringSplitOptions.RemoveEmptyEntries)
                         .Where(p => !drop.Contains(p, StringComparer.Ordinal) && !(p.Length <= 2 && p.All(char.IsUpper))).ToList();
        string n = parts.Count > 0 ? string.Join("_", parts) : actor;
        return new string(n.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
    }

    /// Whether the player gets a RetargetScale. Off: the game ignores one on the player (in game, a scale of 3 on
    /// adult Zelda as young Link changed nothing; see <see cref="SwapSize"/>).
    const bool PlayerScales = false;

    /// Bones the reference mod adds to the player that no data file names: the game's code looks them up (Link's cap
    /// chain, the shield strap, the ears, the adult sleeve). Player variant only.
    static readonly string[] CodeBones = ["Ear_L", "Ear_R", "Ph_Cap_1", "Ph_ArmStrap", "Ph_Sleeve_All_L"];

    public static SwapPlan Plan(Studio studio, string targetActor, string sourceActor, string? modRoot, SwapOptions? options = null) =>
        Plan(studio, new SwapBaseline(new StudioSwapFiles(studio, modRoot)), targetActor, sourceActor, modRoot, options);

    /// The plan, from the built-swap memory when the same plan was made and every file it read is as it was
    /// (<see cref="SwapMemory"/>); the attach points and the parts left out are worked out for each call.
    internal static SwapPlan Plan(Studio studio, SwapBaseline B, string targetActor, string sourceActor, string? modRoot, SwapOptions? options)
    {
        options ??= new SwapOptions();
        // the tunic colour choice: the caller's, else what the mod's record of this swap keeps (a re-swap keeps it)
        if (options.Tunics == null && TunicChoice.Recorded(modRoot, targetActor, sourceActor) is { } recordedTunics) options = options with { Tunics = recordedTunics };
        if (studio.Vanilla == null) throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        studio.EnsureExternalStrings();
        string? key = SwapMemory.PlanKey(B, targetActor, sourceActor, modRoot, options);
        if (key != null && SwapMemory.FindPlan(key, B) is { } kept)
        {
            var copy = SwapMemory.PlanCopy(kept, options, modRoot);
            copy.LeftOut = LeftOutFor(copy, options);
            return copy;
        }
        var rec = key != null && B.Files is StudioSwapFiles sf ? new SwapMemory.RecordingFiles(sf) : null;
        var marks = new int[6];
        var plan = PlanFresh(studio, rec != null ? new SwapBaseline(rec) : B, targetActor, sourceActor, modRoot, options, marks, out var sb, out var finalBones);
        plan.LeftOut = LeftOutFor(plan, options);
        if (key != null && rec != null)
            SwapMemory.KeepPlan(key, new SwapMemory.PlanCore
            {
                Plan = plan.CopyFor(options), Notes = [.. plan.Notes], Warnings = [.. plan.Warnings], Reads = new Dictionary<(char, string), string?>(rec.Recorder.Seen),
                SourceBones = sb, FinalBones = finalBones,
                NotesAt = marks[0], NotesN = marks[1], WarnAt = marks[2], WarnN = marks[3], TurnWarnAt = marks[4], TurnWarnN = marks[5],
            });
        return plan;
    }

    /// The parts the plan leaves out: the options' (<see cref="SwapOptions.LeftOutMeshes"/>), else the mod's build
    /// record of this swap's model (<see cref="SwapBuild"/>), else the weapon the source holds (<see cref="HeldWeapon"/>).
    static IReadOnlySet<string> LeftOutFor(SwapPlan plan, SwapOptions options) =>
        (options.LeftOutMeshes ?? (plan.ModRoot != null ? SwapBuild.LeftOutIn(plan.ModRoot, plan.NewModel, plan.SourceHolds.Count > 0) : null)
         ?? (plan.SourceHolds.Count > 0 ? [HeldWeapon.Part] : [])).ToHashSet(StringComparer.Ordinal);

    /// True for a character's model (an item's own model is not something it holds).
    internal static bool IsCharacter(string model) => Path.GetFileName(model) is var f && (f.StartsWith("Npc_", StringComparison.Ordinal) || f.StartsWith("Enemy_", StringComparison.Ordinal));

    /// The turned attach points the game's animations put Link's turn back over (only their move holds): a warning each.
    internal static void TurnedPointWarnings(SwapPlan plan)
    {
        if (!plan.IsPlayer) return;
        foreach (var b in plan.AttachTurns.Keys.Where(b => !EquipmentOffsets.TurnHeld.Contains(b)).Order(StringComparer.Ordinal))
            plan.Warnings.Add($"equipment: {EquipmentOffsets.PlainName(b)} is turned in the model, but Link's animations turn that bone themselves, so in game they put his turn back over it; its move holds");
    }

    /// <param name="marks">where the attach points' notes and warnings are (index, count: notes, warnings, then the
    /// turned points' warnings), for <see cref="SwapMemory.PlanCopy"/></param>
    static SwapPlan PlanFresh(Studio studio, SwapBaseline B, string targetActor, string sourceActor, string? modRoot, SwapOptions options, int[] marks,
                              out List<RawBone> sb, out HashSet<string> finalBones)
    {
        if (targetActor == sourceActor) throw new ArgumentException($"{targetActor} already shows its own model.");
        bool player = IsPlayer(targetActor);
        var notes0 = new List<string>();

        // ---- the source: the game's pack (an NPC swap in this mod may have pointed the mod's copy at another model)
        string sPackPath = ResourcePaths.ActorPack(sourceActor);
        var sPlain = B.Game(sPackPath) ?? throw new FileNotFoundException($"No actor pack {sPackPath}");
        if (player && B.InMod(sPackPath))
            notes0.Add($"The mod has its own {sPackPath}; the player is made from the game's (the character's own model, cloth and animations), so a swap of that character in this mod doesn't change who the player becomes.");
        var sFiles = GameSarc.Read(sPlain);
        var sInfo = ActorPacks.Read(sourceActor, sPackPath, sPlain, B.Exists) ?? throw new InvalidDataException($"{sPackPath} has no ActorParam for {sourceActor}");
        if (sInfo.ModelPath is not { } sourceModel || sInfo.ModelProjectName is not { Length: > 0 } sourceProject) throw new InvalidDataException($"{sourceActor} has no model (ModelInfo FmdbName/ModelProjectName)");
        var sComps = Components(sFiles, sourceActor) ?? sInfo.Components;

        // ---- the target: its pack (the mod's copy holds it; what the swap rewrites starts from the game's members)
        string tPackPath = ResourcePaths.ActorPack(targetActor);
        var tPack = B.Pack(tPackPath);
        var tActor = Merged(tPack.Game, ResourcePaths.ActorParamMember(targetActor)) ?? throw new InvalidDataException($"{tPackPath} has no ActorParam for {targetActor}");
        var tCompsRaw = tActor.GetValueOrDefault("Components") as Dictionary<string, object?> ?? throw new InvalidDataException($"{tPackPath}: {targetActor} has no components");
        var tComps = Components(tPack.Game, targetActor)!;
        string targetModel, targetProject;
        if (player) { targetModel = ResourcePaths.Model(targetActor, targetActor); targetProject = targetActor; }
        else
        {
            var tGame = ActorPacks.Read(targetActor, tPackPath, B.Game(tPackPath) ?? tPack.Plain, studio.Vanilla.Exists);
            if (tGame?.ModelPath is not { } tm || tGame.ModelProjectName is not { } tp) throw new InvalidDataException($"{targetActor} has no model of its own to replace");
            targetModel = tm; targetProject = tp;
        }
        PlayerKind? kind = player ? (targetActor == "Player_Adult" ? PlayerKind.Adult : PlayerKind.Child) : null;
        string name = SourceName(sourceActor);
        var plan = new SwapPlan
        {
            TargetActor = targetActor, SourceActor = sourceActor, ModRoot = modRoot, Options = options, Name = name, ModelProject = sourceProject,
            Fmdb = player ? $"Player_{name}_{kind}" : FmdbFor(targetActor), SourceModel = sourceModel, TargetModel = targetModel,
        };
        plan.Notes.AddRange(notes0);
        string F = plan.Fmdb;

        var sModelPlain = B.Current(sourceModel) ?? throw new FileNotFoundException(sourceModel);
        var tModelPlain = B.Game(targetModel) ?? throw new FileNotFoundException($"The target's model {targetModel}");
        sb = PlayerModel.Bones(sModelPlain);
        var tb = PlayerModel.Bones(tModelPlain);
        if (IsCharacter(sourceModel)) plan.SourceHolds = HeldWeapon.BonesOf(sModelPlain);
        if (!player && IsCharacter(targetModel)) plan.WeaponBones = HeldWeapon.BonesOf(tModelPlain);
        plan.WeaponMatrices = plan.WeaponBones.Except(sb.Where(b => b.Smooth >= 0).Select(b => b.Name)).Count();
        plan.SourceMatrices = sb.Count(b => b.Smooth >= 0) + sb.Count(b => b.Rigid >= 0);

        // the target's sequence file (AS/<stem>.root.asb): its bone masks, and the player's face nodes
        string? asStem = tComps.TryGetValue("ASRef", out var asRef) ? ResourcePaths.SequenceStem(asRef) : null;
        string? asPath = player ? ResourcePaths.Sequence(targetActor) : asStem != null ? ResourcePaths.Sequence(asStem) : null;
        var asGame = asPath != null ? B.Game(asPath) : null;

        // ---- bones the target's data and code name, the hair material's name
        PlanBones(plan, tPack.Game, asGame, tb, sb);
        finalBones = new HashSet<string>(sb.Select(b => b.Name).Concat(plan.AddedBones.Select(b => b.Bone)), StringComparer.Ordinal);
        marks[0] = plan.Notes.Count; marks[2] = plan.Warnings.Count;
        PlanAttachOffsets(plan, options, modRoot, sb, finalBones);
        marks[1] = plan.Notes.Count - marks[0]; marks[3] = plan.Warnings.Count - marks[2];
        var sourceMaterials = SwapMaterials.MaterialNames(sModelPlain);
        var targetMaterials = SwapMaterials.MaterialNames(tModelPlain);
        foreach (var (from, to) in SwapMaterials.HairRenames(sourceMaterials, targetMaterials)) plan.MaterialRenames[from] = to;
        // no hair material at all (adult Ruto): one of hers stands in for the player's Mt_Hairs, which the game's mask
        // code looks up (a mask on a player model without it crashed the game)
        if (player && SwapMaterials.HairStandIn(sModelPlain, targetMaterials) is var (standIn, why))
        {
            plan.MaterialRenames[standIn] = SwapMaterials.PlayerHair;
            plan.Notes.Add($"{plan.Name} has no hair material; {why} is named {SwapMaterials.PlayerHair} in the player models (body and tunic copies) so wearing a mask doesn't crash the game (the game looks the player's hair up by that name)");
        }

        // ---- player variant: the source's own sets and the face clips that play from them
        List<object?> ownEntries = player ? PlanFaceClips(B, plan, sFiles, sComps, asPath, asGame) : [];

        // ---- bone axes: source bones laid out with other axes than the target's rig get its axes (the game puts a
        //      clip's local rotations on the bones as they are; young Malon's Waist rests 120° from Link's)
        if (options.FixAxes) PlanAxes(plan, tModelPlain, sModelPlain);
        var sAxis = plan.AxisTurns.Count > 0 ? SwapAxes.Apply(sModelPlain, plan.AxisTurns, out _) : sModelPlain;

        // ---- tracks the copies leave out
        var turned = SwapTracks.Turned(tModelPlain, sAxis);
        if (turned.Count > 0)
            plan.Notes.Add(player ? $"Link's tracks for {string.Join(", ", turned)} are left out of the animation sets: the character's bone rests turned more than {SwapTracks.Limit:0}° from Link's, so the game would turn it around (her own cloth and helper bones move it instead)"
                                  : $"The target's tracks for {string.Join(", ", turned)} are left out of the animation set copies: the new model's bone rests turned more than {SwapTracks.Limit:0}° from the target's, so the game would turn it around");
        // the player's face is driven by her own face clips: Link's body clips would hold her face bones at Link's face
        // (his eyeballs, lids and brows sit elsewhere; Saria's eyes bulged), so those tracks are left out too
        var faceTracks = player && plan.FaceClips.Count > 0 ? SwapTracks.Face(tModelPlain, sAxis) : [];
        if (faceTracks.Count > 0) plan.Notes.Add($"Link's {faceTracks.Count} face-bone tracks are left out of the animation sets: her own face clips move her face, and Link's would hold it at his face's shape");
        // the target's own garment bones (Link's tunic skirt, Ph_Skirt_1_*) on the new model's long dress: the target's
        // clips flare his short tunic in every step and jump, and the game would put those turns on her dress's top ring
        var garment = options.TuneDresses ? SwapTracks.Garment(tModelPlain, sAxis) : [];
        if (garment.Count > 0) plan.Notes.Add($"{(player ? "Link's" : "The target's")} tracks for {string.Join(", ", garment.Take(6))}{(garment.Count > 6 ? $" and {garment.Count - 6} more" : "")} are left out of the animation sets: they flare {(player ? "his" : "its")} own short skirt, and on {(player ? "her" : "the new model's")} long dress the same turns throw the hem out (her own cloth and helper bones move those bones instead)");
        turned = turned.Concat(faceTracks).Concat(garment).Distinct().ToList();
        // the attach points a turn can hold on (EquipmentOffsets.TurnHeld: the mask's Head_2, the hip's Pod_B): Link's
        // clips would put his turn back over the model's, and they hardly turn them, so their tracks are left out
        // (1.5.4); any other turned point says that in game only its move holds
        if (player)
        {
            // only where the bone is unskinned (added from Link): a character's own skinned Head_2 carries her face,
            // and can't be turned anyway
            var sbl = sb;
            var held = EquipmentOffsets.TurnHeld.Where(finalBones.Contains).Where(b => !turned.Contains(b) && sbl.FirstOrDefault(x => x.Name == b) is not { Skinned: true })
                                                .Order(StringComparer.Ordinal).ToList();
            if (held.Count > 0)
            {
                plan.Notes.Add($"Link's tracks for {string.Join(", ", held)} are left out of the animation sets: they carry the mask and the hip pouch, which the equipment position may turn, and his clips would put his own turn back over it");
                turned = turned.Concat(held).ToList();
            }
        }
        // helper bones that follow another part of the body than the target's of the same name (SwapParents)
        if (options.Fit.FollowParents && SwapTracks.Reparented(tModelPlain, sAxis) is { Count: > 0 } reparented)
        {
            plan.Reparented.AddRange(reparented);
            var tracks = SwapParents.Tracks(sb, reparented);
            turned = turned.Concat(tracks).Distinct().ToList();
            plan.Notes.Add($"{string.Join(", ", reparented.Select(r => $"{r.Bone} follows {r.To} (was {r.From})"))}, as on the target: its bind pose is unchanged, and the target's tracks for {string.Join(", ", tracks)} are left out of the animation sets");
        }
        marks[4] = plan.Warnings.Count;
        TurnedPointWarnings(plan);
        marks[5] = plan.Warnings.Count - marks[4];

        // ---- the target's animation sets
        var setEntries = PlanAnimSets(studio, B, plan, tPack.Game, tComps, targetProject, targetModel, turned, out var allSets);
        if (player) setEntries.AddRange(ownEntries.Select(Clone));

        // ---- the target's sequence event files: their cloth switches (Q: point them at the new model's cloth)
        var eventFiles = new List<(string Path, byte[] Plain)>();
        {
            var paths = new List<string>();
            if (asStem != null) paths.Add(ResourcePaths.SequenceEvents(asStem));
            string token = player ? targetActor : NameOf(targetActor);
            paths.AddRange(B.Files.GamePaths.Where(x => x.StartsWith("AnimationEvent/AsNode/", StringComparison.Ordinal) && x.EndsWith(".root.baev.zs", StringComparison.Ordinal)
                                                     && Path.GetFileName(x).Contains(token, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x, StringComparer.Ordinal));
            foreach (var ev in paths.Distinct())
                if (B.Game(ev) is { } evPlain) eventFiles.Add((ev, evPlain));
        }
        var eventCloth = eventFiles.SelectMany(e => Words(e.Plain)).Where(w => w.StartsWith("SimulMesh", StringComparison.Ordinal) || w.StartsWith("SimulationMesh", StringComparison.Ordinal)).Distinct().ToList();

        // ---- the target's pack
        var sCs = CharacterControllerSet(sFiles, sComps, out string? csWhy);
        if (sCs != null && plan.Reparented.Count > 0)
        {
            sCs = Clone(sCs);
            int held = SwapParents.HoldHelpers(sCs, sFiles, sb, plan.Reparented, F);
            if (held > 0) plan.Notes.Add($"helper bones: {held} setting(s) that turned those bones after the joint they now hang from are held at rest");
        }
        if (player) PlanPlayerPack(studio, B, plan, tPack, tCompsRaw, setEntries, sCs, csWhy, sFiles, finalBones, tb, sb, eventCloth, sModelPlain, tModelPlain, sourceMaterials);
        else PlanTargetPack(studio, B, plan, tPack, tComps, setEntries, sCs, csWhy, sFiles, finalBones, tb, sb, eventCloth, sModelPlain, tModelPlain);

        // ---- the sequence event files: their cloth switches name the new model's cloth
        if (plan.EventNames.Count > 0)
        {
            foreach (var (ev, evPlain) in eventFiles)
            {
                var patched = SwapEvents.Rename(evPlain, plan.EventNames, out var renamed);
                if (renamed.Count == 0) continue;
                B.Owned(ev, plan.Notes);
                plan.Add(ev, $"sequence events: {string.Join(", ", renamed.Select(r => $"{r} -> {plan.EventNames[r]}"))} (the switches that turn cloth off in some poses)", false, new SwapSource.Built(patched));
            }
            plan.Notes.Add(player ? "Link's sequence events switch his cloth off in some poses; their names are pointed at her matching cloth."
                                  : "The target's sequence events switch its own cloth off in some poses; their names are pointed at the new model's matching cloth. The event files are shared by every character that plays the target's sequences, so swap those characters as well.");
        }

        // ---- the target's cutscene clips
        if (options.Cutscenes)
            foreach (var a in CutsceneRetarget.Archives(studio, targetProject, allSets).Where(a => options.CutsceneFilter?.Invoke(a) ?? true))
            {
                plan.Cutscenes.Add(a);
                plan.Add(a, player ? "Link's cutscene clips retargeted onto her skeleton" : "the target's cutscene clips retargeted onto the new model", false, new SwapSource.Cutscene(a));
            }
        if (!player && options.Cutscenes && plan.Cutscenes.Count > 0)
            plan.Notes.Add($"The {plan.Cutscenes.Count} cutscene archive(s) are made for {targetProject}'s model; any other character that shows that model in a cutscene plays them retargeted too, so swap those characters as well.");

        string renames = plan.MaterialRenames.Count > 0 ? ", " + string.Join(", ", plan.MaterialRenames.Select(r => $"{r.Key} renamed {r.Value}")) : "";
        plan.Files.Insert(0, new(plan.NewModel, $"the source's model {sourceModel} with {plan.AddedBones.Count} of the target's bones added (no skinning){renames}, renamed {F}", true) { Source = new SwapSource.NewModel() });
        if (player && B.InMod(targetModel))
            plan.Notes.Add($"The mod still has {targetModel} (an earlier swap onto Link's model). The player no longer uses it; remove it if nothing else should show it.");
        return plan;
    }

    // ------------------------------------------------------------------ bone axes

    /// The source's main-body bones whose axes are laid out differently from the target's rig (<see cref="SwapAxes"/>),
    /// and the frames the helper and cloth settings are re-expressed with.
    static void PlanAxes(SwapPlan plan, byte[] tModelPlain, byte[] sModelPlain)
    {
        Preview.PreviewModel sPrev, tPrev;
        try { sPrev = Preview.PreviewModelLoader.Load(sModelPlain); tPrev = Preview.PreviewModelLoader.Load(tModelPlain); }
        catch (Exception) { return; }   // a model the preview can't read (a few equipment models): nothing measured
        plan.SourcePreview = sPrev;
        var skipped = new List<string>();
        plan.AxisTurns.AddRange(SwapAxes.Applicable(sModelPlain, SwapAxes.Plan(tPrev, sPrev), skipped));
        foreach (var s in skipped) plan.Notes.Add($"bone axes: {s}; it keeps its own axes (the target's animations may turn it oddly)");
        if (plan.AxisTurns.Count == 0) return;
        plan.AxisFrames = SwapAxes.FramesFor(sPrev, plan.AxisTurns);
        string who = plan.IsPlayer ? "Link's" : "the target's";
        plan.Notes.Add($"bone axes: {string.Join(", ", plan.AxisTurns.Select(t => $"{t.Bone} ({t.Degrees:0}°)"))} given {who} axes: the game puts {who} clip rotations on the bones as they are, " +
                       "and these bones are laid out differently (her pelvis, dress and hips would turn with them). Joints and vertices stay where they are; the model's own helper bone and cloth settings follow.");
    }

    // ------------------------------------------------------------------ animation sets

    /// The target's sets as the new model gets them (one path for the player and every character): a set the game
    /// already retargets, one that only animates materials (face textures) or one the game lacks is kept as it is;
    /// every other is a renamed copy retargeted from the set's skeleton file, else the target's demo skeleton, else
    /// the target's model renamed. Returns the new AnimationResources entries; <paramref name="allSets"/> is every set
    /// the target names (for its cutscene archives).
    static List<object?> PlanAnimSets(Studio studio, SwapBaseline B, SwapPlan plan, Dictionary<string, byte[]> tGame, IReadOnlyDictionary<string, string> tComps,
                                      string targetProject, string targetModel, List<string> turned, out List<string> allSets)
    {
        allSets = [];
        var list = new List<object?>();
        if (!tComps.TryGetValue("AnimationRef", out var apKey) || Merged(tGame, apKey)?.GetValueOrDefault("AnimationResources") is not List<object?> entries)
        {
            plan.Warnings.Add($"{plan.TargetActor} has no AnimationParam: the new model plays no animations");
            return list;
        }
        var unbind = SwapTracks.Unbind(turned);
        bool floats = !plan.IsPlayer && Floats(B, plan);
        if (floats) plan.Notes.Add($"{plan.TargetActor} has wings and no limbs: {plan.SourceActor} floats in its place, as big as it is, with the arms and legs hanging and swaying");
        string demoSkeleton = ResourcePaths.Skeleton($"{targetProject}_Demo_Animation");
        string prefix = $"{plan.TargetActor}_";
        foreach (var e in entries)
        {
            if (e is not Dictionary<string, object?> d || d.GetValueOrDefault("ModelProjectName") is not string mp) { list.Add(Clone(e)); continue; }
            allSets.Add(mp);
            if (d.GetValueOrDefault("IsRetarget") is true) { plan.KeptSets.Add(mp); list.Add(Clone(d)); continue; }
            if (B.Game(ResourcePaths.AnimArchive(mp)) is not { } setPlain)
            { plan.Notes.Add($"{ResourcePaths.AnimArchive(mp)} isn't in the game: that entry is left as it is"); plan.KeptSets.Add(mp); list.Add(Clone(d)); continue; }
            bool skeletal;
            try { skeletal = Preview.ResLoader.Load(setPlain).SkeletalAnims.Count > 0; } catch { skeletal = true; }
            if (!skeletal) { plan.KeptSets.Add(mp + " (material animations only)"); list.Add(Clone(d)); continue; }

            string skel = B.GameHas(ResourcePaths.Skeleton(mp)) ? ResourcePaths.Skeleton(mp) : B.GameHas(demoSkeleton) ? demoSkeleton : targetModel;
            bool isModel = skel == targetModel;
            string project = plan.IsPlayer ? $"{plan.Name}__{plan.Kind}_{(mp.StartsWith(prefix, StringComparison.Ordinal) ? mp[prefix.Length..] : mp)}" : AnimProjectFor(mp, plan.Name);
            var s = new AnimSetCopy(mp, project, skel, isModel, B.Exists(ResourcePaths.AnimEvents(mp))) { DroppedTracks = turned };
            if (floats) { s = s with { SkeletonIsModel = false, DroppedTracks = [] }; }
            plan.AnimSets.Add(s);
            var ne = Clone(d);
            ne["IsRetarget"] = true; ne["ModelProjectName"] = s.Project; ne["RetargetModel"] = "Skeleton";
            list.Add(ne);
            if (floats)
            {
                // a person flies her clips on their own skeleton: nothing is left for the game to retarget (AsStored)
                AsStored(ne);
                plan.Add(s.Archive, $"{s.FromArchive} as the model flies it (arms and legs hanging, the head on the body)", true, new SwapSource.Flown(s.FromArchive, s.Project + ".anim"));
                if (s.HasEvents) plan.Add(s.Events, $"copy of {s.FromEvents}", true, new SwapSource.Copied(s.FromEvents, Needs: s.FromArchive));
                continue;
            }
            // the skeleton and events go with the archive: when the archive is missing the set is left out whole
            plan.Add(s.Archive, $"copy of {s.FromArchive}, archive renamed{(turned.Count > 0 ? $", tracks {string.Join(", ", turned.Take(6))}{(turned.Count > 6 ? "…" : "")} left out" : "")}", true,
                new SwapSource.Renamed(s.FromArchive, s.Project + ".anim", GameCopy: false, Missing: $"{s.FromArchive} not found; {s.Project} left out") { Unbind = unbind });
            if (isModel) plan.Add(s.Skeleton, $"retarget skeleton (the target's model {targetModel}: the game ships no skeleton file for {mp})", true, new SwapSource.ModelAsSkeleton(targetModel, s.Project + ".Skeleton"));
            else plan.Add(s.Skeleton, $"retarget skeleton (the game's {skel})", true,
                new SwapSource.Renamed(skel, s.Project + ".Skeleton", GameCopy: true, Missing: $"no {skel}: {s.Project} can't be retargeted", Needs: s.FromArchive));
            if (s.HasEvents) plan.Add(s.Events, $"copy of {s.FromEvents}", true, new SwapSource.Copied(s.FromEvents, Needs: s.FromArchive));
        }
        if (plan.AnimSets.Any(s => s.SkeletonIsModel))
            plan.Notes.Add("The game has no skeleton file for some of the target's animation sets, so the target's own model (renamed) is their retarget skeleton.");
        return list;
    }

    /// A person in a winged ball's place (<see cref="Floating"/>).
    static bool Floats(SwapBaseline B, SwapPlan plan)
    {
        try { return B.Game(plan.TargetModel) is { } t && B.Game(plan.SourceModel) is { } s && Floating.Suits(Preview.PreviewModelLoader.Load(t), Preview.PreviewModelLoader.Load(s)); }
        catch (Exception) { return false; }   // a model the preview can't read
    }

    // ------------------------------------------------------------------ the size scale

    /// The new model's pelvis against the skeleton each set is retargeted from, and the target's RetargetScale written
    /// or taken out (<see cref="SwapSize.Apply"/>). Returns the clips with their ratios (the inventory player reuses them).
    static List<(string Clip, double Ratio)> PlanSize(SwapBaseline B, SwapPlan plan, PackEdit pack, string actor, Dictionary<string, object?> components,
                                                      byte[] sModel, byte[] tModel, bool enabled, out float newPelvis, out float firstSkel, out double existingFactor)
    {
        newPelvis = SwapSize.PelvisHeight(sModel);
        float oldPelvis = SwapSize.PelvisHeight(tModel), first = 0;
        var clips = new List<(string Clip, double Ratio)>();
        var skelPelvis = new Dictionary<string, float>(StringComparer.Ordinal);
        float np = newPelvis;
        void AddSet(string archive, string skeleton)
        {
            if (!skelPelvis.TryGetValue(skeleton, out var sp))
                skelPelvis[skeleton] = sp = skeleton == plan.TargetModel ? oldPelvis : B.Game(skeleton) is { } k ? SwapSize.PelvisHeight(k) : 0;
            if (first == 0) first = sp;
            if (SwapSize.Ratio(np, sp) is not { } r || B.Game(archive) is not { } arc) return;
            foreach (var c in SwapSize.ClipNames(arc)) clips.Add((c, r));
        }
        foreach (var s in plan.AnimSets) AddSet(s.FromArchive, s.SkeletonFrom);
        // sets the game already retargets keep their skeleton file; one without a file can't be measured
        foreach (var mp in plan.KeptSets.Where(k => !k.Contains(' ') && B.GameHas(ResourcePaths.Skeleton(k))))
            AddSet(ResourcePaths.AnimArchive(mp), ResourcePaths.Skeleton(mp));
        firstSkel = first == 0 ? oldPelvis : first;
        existingFactor = SwapSize.Ratio(newPelvis, oldPelvis) ?? 1;
        var (gameRs, gameRsDoc) = GameRetargetScale(pack, actor);
        plan.Size = SwapSize.Apply(enabled, pack.Files, pack.Before, components, pack.Game, gameRs, clips, newPelvis, firstSkel, gameRsDoc, existingFactor, plan.Fmdb);
        return clips;
    }

    static (string? Ref, Dictionary<string, object?>? Doc) GameRetargetScale(PackEdit pack, string actor)
    {
        string? r = Merged(pack.Game, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") is Dictionary<string, object?> gc ? gc.GetValueOrDefault("RetargetScaleRef") as string : null;
        return (r, r != null ? Merged(pack.Game, ResourcePaths.Member(r)) : null);
    }

    // ------------------------------------------------------------------ a character's pack (not the player)

    /// The target edits its own members in place, each from the game's copy: ModelInfo -> the new model,
    /// AnimationParam -> the set copies, ControllerSet -> the source's cloth and helper bones (with the target's
    /// switches mapped onto them), ActorParam -> the size scale when one is needed.
    static void PlanTargetPack(Studio studio, SwapBaseline B, SwapPlan plan, PackEdit pack, IReadOnlyDictionary<string, string> tComps, List<object?> setEntries,
                               Dictionary<string, object?>? sCs, string? csWhy, Dictionary<string, byte[]> sFiles, HashSet<string> finalBones,
                               List<RawBone> tb, List<RawBone> sb, List<string> eventCloth, byte[] sModel, byte[] tModel)
    {
        var files = pack.Files;
        string Ref(string key) => tComps.TryGetValue(key, out var r) ? r : throw new InvalidDataException($"{plan.TargetActor} has no {key}");

        string miKey = Ref("ModelInfoRef");
        var mi = Clone(Doc(pack.Game, miKey) ?? throw new InvalidDataException($"{pack.RomfsPath} has no {miKey}"));
        mi["FmdbName"] = plan.Fmdb; mi["ModelProjectName"] = plan.ModelProject;
        Put(files, miKey, mi, pack.Before);

        if (tComps.TryGetValue("AnimationRef", out var apKey))
        {
            var ap = Clone(Doc(pack.Game, apKey) ?? new Dictionary<string, object?>(StringComparer.Ordinal));
            ap["AnimationResources"] = setEntries;
            Put(files, apKey, ap, pack.Before);
        }

        // size: the target's ActorParam (from the game's) gets or loses the RetargetScale
        string actorKey = ResourcePaths.ActorParamMember(plan.TargetActor);
        var actorDoc = Clone(Doc(pack.Game, actorKey) ?? Doc(files, actorKey) ?? new Dictionary<string, object?>(StringComparer.Ordinal));
        if (actorDoc.GetValueOrDefault("Components") is not Dictionary<string, object?> comps) actorDoc["Components"] = comps = new Dictionary<string, object?>(StringComparer.Ordinal);
        var before = BymlDoc.Signature(Doc(files, actorKey)?.GetValueOrDefault("Components"));
        PlanSize(B, plan, pack, plan.TargetActor, comps, sModel, tModel, plan.Options.MatchSize, out _, out _, out _);
        if (BymlDoc.Signature(comps) != before) Put(files, actorKey, actorDoc, pack.Before);
        if (plan.Size!.Scaled) plan.Notes.Add($"The new model's animations are scaled by {plan.Size.Ratio:0.00} to its size ({plan.Size.Clips} clips{(GameRetargetScale(pack, plan.TargetActor).Ref != null ? ", the target's own RetargetScale carried over" : "")}), as the game does for its bigger and smaller characters.");

        // ControllerSet -> the source's cloth and helper bones
        if (tComps.TryGetValue("PhysicsRef", out var phKey) && Merged(pack.Game, phKey)?.GetValueOrDefault("ControllerSetPath") is string csRef)
        {
            string csKey = ResourcePaths.Member(csRef);
            if (Doc(pack.Game, csKey) is { } csDoc0)
            {
                var csDoc = Clone(csDoc0);
                if (sCs == null) plan.Notes.Add($"The source has no cloth/helper-bone settings ({csWhy}); the target's are removed (they drive bones the new model may not have).");
                ApplyCharacterCloth(plan.Notes, plan.Warnings, csDoc, sCs, files, sFiles, finalBones, $"{plan.TargetActor}'s");
                OwnCloth(B, plan, csDoc, files, pack.Before, calm: false);
                if (Merged(pack.Game, csKey) is { } tCs) MapSwitches(plan, tCs, pack.Game, sCs, sFiles, csDoc, files, pack.Before, tb, sb, eventCloth);
                Put(files, csKey, csDoc, pack.Before);
            }
            else plan.Warnings.Add($"{csKey} isn't in {pack.RomfsPath}: the target keeps its cloth (it may pull at bones the new model lacks)");
        }
        else plan.Notes.Add($"{plan.TargetActor} has no ControllerSet: no cloth settings to change");

        plan.Add(pack.RomfsPath, $"{pack.Before.Count} members kept; {files.Count - pack.Before.Count} added (the source's cloth/helper members); ModelInfo, AnimationParam and ControllerSet edited", false,
            new SwapSource.Built(pack.Write()));
    }

    // ------------------------------------------------------------------ helpers

    /// An actor's components (its ActorParam with every $parent merged), as pack member names (ASRef as it is).
    static Dictionary<string, string>? Components(Dictionary<string, byte[]> files, string actor)
    {
        if (Merged(files, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") is not Dictionary<string, object?> c) return null;
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in c) if (v is string s && s.Length > 0) res[k] = k == "ASRef" ? s : ResourcePaths.Member(s);
        return res;
    }
}
