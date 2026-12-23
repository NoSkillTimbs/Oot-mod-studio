using System.Numerics;
using System.Text;
using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

public enum PlayerKind { Child, Adult }

/// How a swap is made. A record, so another target of the same run is planned with the same choices
/// (<see cref="ForOtherTarget"/>), and a choice changed for one plan is a copy (<c>options with { … }</c>).
public sealed record SwapOptions
{
    /// The options for another target of the same run (characters showing one model, the NPCs showing Link): every
    /// choice the caller made, without the cutscenes (the first target retargets the archives they share) and without
    /// given attach offsets (those are for the first swap's model; every other target's come from the mod).
    public SwapOptions ForOtherTarget() => this with { Cutscenes = false, CutsceneFilter = null, AttachOffsets = null, AttachTurns = null };

    /// Retarget the target's cutscene clip archives onto the new model (<see cref="CutsceneRetarget"/>). They are
    /// many (Link has about 170) and big, so a quick try can leave them out: cutscenes then stretch the new model.
    public bool Cutscenes { get; init; } = true;
    /// Only the cutscene archives this accepts (romfs path); null = all of them.
    public Func<string, bool>? CutsceneFilter { get; init; }
    /// Scale the animations to the new model's size when its pelvis height differs from their skeleton's
    /// (<see cref="SwapSize"/>): the game's RetargetScale for its animation sets. Never written for the player (the
    /// game ignores it there).
    public bool MatchSize { get; init; } = true;
    /// Cutscenes show the new model at the size of the one they were made for (a uniform scale on Root, by the pelvis
    /// heights, when they differ by more than 10%), so the cutscene's camera frames it and it stands on the marks:
    /// shown at its own size, a short character dropped out of shot and a big one was pushed out of place
    /// (<see cref="CutsceneRetarget.Bake"/>). Gameplay
    /// size doesn't change. Off: the new model's own size in cutscenes, as before.
    public bool CutsceneSize { get; init; } = true;
    /// Give the new model's bones laid out with other axes than the target's rig, and its legs bound in another stance,
    /// the target's frames (<see cref="SwapAxes"/>; young Malon's Waist, adult characters' legs). Off: the model's bones
    /// as the source has them (what every swap wrote before), for comparing in game.
    public bool FixAxes { get; init; } = true;
    /// Long dresses that move like dresses: the player's copy of the cloth tuned for Link's motion (<see cref="PlayerDress"/>)
    /// and the target's own short-skirt tracks left out where the new model's garment is long (<see cref="SwapTracks.Garment"/>).
    /// Off: her NPC cloth as it is (calmed only when it swings past 0.6 m) and every target track kept, as before.
    public bool TuneDresses { get; init; } = true;
    /// Equipment attach bones moved in the new model (bone -> metres in the character's model space: X left/right,
    /// Y up/down, Z front/back), see <see cref="EquipmentOffsets"/>. Null: the ones the mod keeps for the target
    /// (none when it keeps none); empty: none. Given ones are kept in the mod when the swap is written.
    public IReadOnlyDictionary<string, Vector3>? AttachOffsets { get; init; }
    /// The turns given with <see cref="AttachOffsets"/> (bone -> degrees about the model's X, Y and Z, see
    /// <see cref="EquipmentOffsets.Point.Turn"/>). Read only when AttachOffsets is given; null then: none.
    public IReadOnlyDictionary<string, Vector3>? AttachTurns { get; init; }
    /// Player swaps: when no attach offsets are given and the mod keeps none for the swap, the equipment is fitted to
    /// the new model when it is made (<see cref="EquipmentFit"/>: the attach bones move just enough to take the sword,
    /// shield and sheath out of a bigger body, the grip into its own palm) and the moves are kept in the mod like
    /// hand-set ones, so the Position panel starts from them. Off: Link's placement, as before.
    public bool FitEquipment { get; init; } = true;
    /// Player swaps: long hair lies over the stowed shield, sheath and sword instead of through them
    /// (<see cref="HairOverEquipment"/>: the equipment added as collision shapes to the player's own copy of the hair
    /// cloth, under the names the game switches with the equipment). Characters whose hair cloth doesn't reach the
    /// back keep their cloth byte for byte. Off: the hair collides with the body only, as before.
    /// (A view of <see cref="Fit"/>: setting it sets the policy's switch.)
    public bool HairOverEquipment { get => Fit.HairOverEquipment; init => Fit = Fit with { HairOverEquipment = value }; }
    /// Player swaps: how the player's files are finished (<see cref="PlayerFinish"/>: hair over the equipment, arm
    /// covers), one value built once per operation from the settings and the command line (<see cref="FitPolicy.From"/>).
    /// Default: <see cref="FitPolicy.Default"/> (hair on, arm covers off).
    public FitPolicy Fit { get; init; } = FitPolicy.Default;
    /// Player swaps: the game's lines about Link call the player by the new character's name and pronouns, in the
    /// English text (<see cref="SwapText"/>). Off: the mod's text is left as it is.
    public bool Dialogue { get; init; } = true;
    /// The source's parts (mesh names with their material splits folded, as the Mods tab's Parts list names them:
    /// <see cref="SwapLeaveOut"/>) left out of the new model and every copy of it. Null: the ones the mod's build
    /// record of this swap leaves out (none when it has none), the way <see cref="AttachOffsets"/> reads the mod's
    /// points, so a Position-panel Save or an auto-fit keeps them out; empty: none.
    public IReadOnlyCollection<string>? LeftOutMeshes { get; init; }
    /// Player swaps (adult): what takes the Goron / Zora (and optionally Kokiri) tunic's colour (<see cref="TunicChoice"/>).
    /// Null: what the mod's build record of this swap keeps (<see cref="TunicChoice.Recorded"/>), else the default.
    public TunicChoice? Tunics { get; init; }

    /// Every choice that changes the plan, as text (the built-swap memory's key, <see cref="SwapMemory"/>): null when
    /// a choice can't be told as text (a cutscene filter). The attach offsets and turns and the parts left out are not
    /// in it: no other part of the plan depends on them, so the plan is kept without them and they are given to each
    /// copy (<see cref="SwapMemory.PlanCopy"/>); the model made from them has its own key (<see cref="SwapMemory"/>).
    public string? MemoryKey => CutsceneFilter != null ? null :
        $"cut {Cutscenes}{(CutsceneSize ? "" : " own-size")}; size {MatchSize}; axes {FixAxes}; dress {TuneDresses}; equip {FitEquipment}; {Fit.CacheKey}; text {Dialogue}{(Tunics is { IsDefault: false } t ? "; tunics " + t.Text : "")}";
}

/// One file a swap writes, and how <see cref="ModelSwap.Write"/> makes it.
public sealed record PlannedFile(string RomfsPath, string What, bool New)
{
    internal SwapSource? Source { get; init; }
}

/// How a planned file is made when the swap is written. Everything a swap writes is one of these, so the plan says
/// all of it and <see cref="ModelSwap.Write"/> only carries it out.
internal abstract record SwapSource
{
    /// Made while planning (packs, sequence and event files, calmer cloth), unpacked.
    public sealed record Built(byte[] Plain) : SwapSource;
    /// A file copied as it is: the mod's copy when it has one, else the game's. Left out when there is none, or when
    /// <paramref name="Needs"/> (the file it goes with) is missing.
    public sealed record Copied(string From, string? Needs = null) : SwapSource;
    /// A BFRES copied under a new file name (<see cref="BfresNames.Rename"/>): from the game's own copy when
    /// <paramref name="GameCopy"/>, else from the mod's. <paramref name="Missing"/> is the warning when there is none.
    public sealed record Renamed(string From, string NewName, bool GameCopy, string Missing, string? Needs = null) : SwapSource
    {
        /// Animation tracks to leave unbound in the copy (<see cref="SwapTracks"/>).
        public IReadOnlyDictionary<string, string>? Unbind { get; init; }
    }
    /// The new model: the source's model with the target's bones added (<see cref="PlayerModel.Build"/>).
    public sealed record NewModel : SwapSource;
    /// One of the source's clothing textures recoloured for a tunic (player variant, adult).
    public sealed record TunicTexture(PlayerTunics.Tunic Tunic, string From, string To) : SwapSource;
    /// The new model under a tunic's name, its clothes pointing at the recoloured textures the mod has.
    public sealed record TunicModel(PlayerTunics.Tunic Tunic) : SwapSource;
    /// A cutscene clip archive (the game's copy) retargeted onto the new model (<see cref="CutsceneRetarget"/>).
    public sealed record Cutscene(string From) : SwapSource;
    /// An animation set of a winged ball's (Navi) as a person flies it (<see cref="Floating"/>), under a new name.
    public sealed record Flown(string From, string NewName) : SwapSource;
    /// The new model as the skeleton of a set made for it.
    public sealed record NewModelAsSkeleton(string NewFileName) : SwapSource;
    /// A model (the game's copy) under a new file name and model name: a retarget skeleton for an animation set the
    /// game ships without one.
    public sealed record ModelAsSkeleton(string From, string NewFileName) : SwapSource;
}

/// One of the target's animation sets as the new model gets it: a renamed copy played through the engine's
/// retargeting (IsRetarget + RetargetModel Skeleton) from the set's skeleton onto the new model.
/// <param name="From">the target's set (Player_Child_01_Animation, Npc_Hylia_WC_Malon_Child_Animation)</param>
/// <param name="SkeletonFrom">the skeleton file it is played from: the set's own, else the target's demo skeleton,
/// else (<paramref name="SkeletonIsModel"/>) the target's model renamed</param>
public sealed record AnimSetCopy(string From, string Project, string SkeletonFrom, bool SkeletonIsModel, bool HasEvents)
{
    /// Tracks left unbound in the copy: bones the new model rests turned far from the target's (<see cref="SwapTracks"/>),
    /// and for the player the face rig when her own face clips drive her face.
    public IReadOnlyList<string> DroppedTracks { get; init; } = [];
    public string Archive => ResourcePaths.AnimArchive(Project);
    public string Skeleton => ResourcePaths.Skeleton(Project);
    public string Events => ResourcePaths.AnimEvents(Project);
    public string FromArchive => ResourcePaths.AnimArchive(From);
    public string FromEvents => ResourcePaths.AnimEvents(From);
}

public sealed record AddedBone(string Bone, string Parent, string Why);

/// Everything a swap writes (GLOSSARY: Swap). The target keeps its actor, AI, schedules and sequences; it shows the
/// source's own model with the target's animations. The player (Player_Child / Player_Adult) as the target is the
/// player variant: Link's sets, the inventory player, face clips, tunics and the bones the player's code looks up.
public sealed class SwapPlan
{
    /// The actor that changes model (Player_Child, Npc_Hylia_Malon_Child).
    public required string TargetActor { get; init; }
    /// The actor whose model it shows (Npc_Kokiri_Saria_Child; Player_Child for Link).
    public required string SourceActor { get; init; }
    public required string? ModRoot { get; init; }
    public required SwapOptions Options { get; init; }
    /// "Saria", "Link", "Ruto_001": used in the new file and set names.
    public required string Name { get; init; }
    /// The source's model project: the new model lives there so its textures load as they do for the source.
    public required string ModelProject { get; init; }
    public required string Fmdb { get; init; }
    /// The source's model (romfs path) the new one is made from.
    public required string SourceModel { get; init; }
    /// The target's own model (romfs path): the skeleton its animations were made for (Link's for the player).
    public required string TargetModel { get; init; }

    public bool IsPlayer => ModelSwap.IsPlayer(TargetActor);
    /// The player's age (player variant), else null.
    public PlayerKind? Kind => !IsPlayer ? null : TargetActor == "Player_Adult" ? PlayerKind.Adult : PlayerKind.Child;
    /// One Link's model on the other (<see cref="ModelSwap.IsLinkOnLink"/>).
    public bool LinkOnLink => IsPlayer && ModelSwap.IsPlayer(SourceActor);
    /// Player_Child / Player_Adult for the player variant, else null.
    public string? Player => IsPlayer ? TargetActor : null;
    public string? Pouch => IsPlayer ? $"PouchPlayer_{Kind}" : null;
    public string PouchSequenceName => $"Player_Pouch_{Name}_{Kind}";
    public string NewModel => ResourcePaths.Model(ModelProject, Fmdb);

    public List<AddedBone> AddedBones { get; } = [];
    /// Player variant: unskinned attach bones given Link's placement (the sword hand).
    public List<(string Bone, string Why)> PlacedBones { get; } = [];
    public Dictionary<string, string> MaterialRenames { get; } = new(StringComparer.Ordinal);
    /// Equipment attach bones the new model moves (bone -> metres in its model space), see <see cref="SwapOptions.AttachOffsets"/>.
    public Dictionary<string, Vector3> AttachOffsets { get; } = new(StringComparer.Ordinal);
    /// Equipment attach bones the new model turns (bone -> degrees, <see cref="EquipmentOffsets.Point.Turn"/>).
    public Dictionary<string, Vector3> AttachTurns { get; } = new(StringComparer.Ordinal);
    /// The user's place for the ocarina while it is played (<see cref="OcarinaHold.Nudge"/>); null: not looked up.
    public EquipmentOffsets.Point? Ocarina { get; set; }
    /// The equipment is fitted when the new model is made (<see cref="SwapOptions.FitEquipment"/>); its moves then
    /// fill <see cref="AttachOffsets"/> and <see cref="EquipmentFitted"/> says what the fit found.
    public bool FitsEquipment { get; internal set; }
    public EquipmentFit.Result? EquipmentFitted { get; internal set; }
    /// The attach points the mod keeps for this swap, with their states (<see cref="EquipmentOffsets.Points"/>): the
    /// fit leaves these alone and fills only the others (FIT-C1).
    public Dictionary<string, EquipmentOffsets.Point> KeptAttach { get; internal set; } = new(StringComparer.Ordinal);
    /// The attach points the fit filled (never set before), each with its move (zero: left where it was).
    public Dictionary<string, Vector3> FittedAttach { get; } = new(StringComparer.Ordinal);
    /// The turns the fit gave the points it filled (the face point for masks).
    public Dictionary<string, Vector3> FittedTurns { get; } = new(StringComparer.Ordinal);
    public List<AnimSetCopy> AnimSets { get; } = [];
    /// The target's sets kept as they are (already retargeted by the game, material animations only, missing).
    public List<string> KeptSets { get; } = [];
    /// Player variant: the source's own animation sets, played after Link's (her face clips come from these).
    public List<string> OwnAnimations { get; } = [];
    /// Player variant: Link's face clips in the player's sequence files -> the source's.
    public Dictionary<string, string> FaceClips { get; } = new(StringComparer.Ordinal);
    /// Player variant (adult): the Goron and Zora tunic copies of the model.
    public List<PlayerTunics.Tunic> Tunics { get; } = [];
    /// Player variant (adult), the Kokiri tint option only: the player model's own textures that take the Kokiri
    /// tunic's colour (renamed in the model, written as new textures); null: her own look in the Kokiri tunic.
    public PlayerTunics.Tunic? KokiriLook { get; internal set; }
    /// The target's helper-bone groups its events switch off, kept under their names but holding the new model's
    /// bones in the same body region (Pants_Off_Ch -> Malon's skirt bones).
    public Dictionary<string, List<string>> HelperGroupAliases { get; } = new(StringComparer.Ordinal);
    /// The target's cloth names in its sequence event files -> the new model's cloth they now switch.
    public Dictionary<string, string> EventNames { get; } = new(StringComparer.Ordinal);
    public List<string> Cutscenes { get; } = [];
    /// The source's main-body bones laid out with other axes than the target's rig, given its axes in the new model
    /// (<see cref="SwapAxes"/>: young Malon's Waist on young Link); her helper bone settings and cloth follow.
    public List<SwapAxes.Turn> AxisTurns { get; } = [];
    /// The source model's frames before and after <see cref="AxisTurns"/> (null when there are none).
    internal SwapAxes.Frames? AxisFrames { get; set; }
    /// The source's game model as the preview reads it (its bind pose: what her cloth file was made against).
    internal Preview.PreviewModel? SourcePreview { get; set; }
    /// Helper bones hung from the body part they follow on the target (<see cref="SwapParents"/>; only with
    /// <see cref="FitPolicy.FollowParents"/>).
    public List<ReparentedBone> Reparented { get; } = [];
    /// The source's skinning matrices (the new model keeps exactly these).
    public int SourceMatrices { get; set; }
    /// The source's bones its own weapon is skinned to (<see cref="HeldWeapon"/>); empty: it holds nothing. That weapon
    /// is left out unless the Parts list keeps it, and its bones are then free to take the player's equipment.
    public IReadOnlySet<string> SourceHolds { get; internal set; } = new HashSet<string>(StringComparer.Ordinal);
    /// The target's bones its weapon is skinned to, when it isn't the player and holds one: the new model gets the weapon.
    /// (<see cref="WeaponMatrices"/>: the skinning matrices that adds.)
    public int WeaponMatrices { get; internal set; }
    public IReadOnlySet<string> WeaponBones { get; internal set; } = new HashSet<string>(StringComparer.Ordinal);
    /// The new model's size against the target's animation skeleton (<see cref="SwapSize"/>).
    public SwapSize.Check? Size { get; set; }
    public List<PlannedFile> Files { get; } = [];
    public List<string> Notes { get; } = [];
    public List<string> Warnings { get; } = [];
    /// The source's parts the new model and its copies leave out (<see cref="SwapOptions.LeftOutMeshes"/>, the mod's
    /// build record when that is null); empty: every part kept.
    public IReadOnlySet<string> LeftOut { get; internal set; } = new HashSet<string>(StringComparer.Ordinal);

    /// A copy of this plan for <paramref name="options"/> (the built-swap memory hands one out per call, so a caller
    /// that changes its plan, as the write does with the attach points, never changes the kept one). Every list is
    /// its own; the records and bytes in them are shared (nothing changes those). The attach points, the equipment
    /// fit's results and the notes are the caller's to fill (<see cref="SwapMemory.PlanCopy"/>).
    internal SwapPlan CopyFor(SwapOptions options)
    {
        var p = new SwapPlan
        {
            TargetActor = TargetActor, SourceActor = SourceActor, ModRoot = ModRoot, Options = options, Name = Name, ModelProject = ModelProject,
            Fmdb = Fmdb, SourceModel = SourceModel, TargetModel = TargetModel,
            AxisFrames = AxisFrames, SourcePreview = SourcePreview, SourceMatrices = SourceMatrices, Size = Size, LeftOut = LeftOut,
            SourceHolds = SourceHolds, WeaponBones = WeaponBones, WeaponMatrices = WeaponMatrices,
        };
        p.AddedBones.AddRange(AddedBones);
        p.PlacedBones.AddRange(PlacedBones);
        foreach (var (k, v) in MaterialRenames) p.MaterialRenames[k] = v;
        p.AnimSets.AddRange(AnimSets);
        p.KeptSets.AddRange(KeptSets);
        p.OwnAnimations.AddRange(OwnAnimations);
        foreach (var (k, v) in FaceClips) p.FaceClips[k] = v;
        p.Tunics.AddRange(Tunics);
        p.KokiriLook = KokiriLook;
        foreach (var (k, v) in HelperGroupAliases) p.HelperGroupAliases[k] = [.. v];
        foreach (var (k, v) in EventNames) p.EventNames[k] = v;
        p.Cutscenes.AddRange(Cutscenes);
        p.AxisTurns.AddRange(AxisTurns);
        p.Reparented.AddRange(Reparented);
        p.Files.AddRange(Files);
        return p;
    }

    internal void Add(string romfsPath, string what, bool isNew, SwapSource source) => Files.Add(new(romfsPath, what, isNew) { Source = source });

    public string Describe()
    {
        var sb = new StringBuilder();
        sb.AppendLine(IsPlayer ? $"{SourceActor} as {TargetActor}: model {SourceModel} -> {NewModel}" : $"{TargetActor} shows {SourceActor}'s model: {SourceModel} -> {NewModel}");
        if (Size is { } z) sb.AppendLine("  " + (IsPlayer ? SwapSize.DescribePlayer(Name, z.Model, z.Skeleton, z.Ratio) : SwapSize.Describe(Name, z.Model, TargetActor, z.Skeleton, z.Ratio, z.Scaled) + (z.Scaled ? $" ({z.Clips} clips)" : "")));
        sb.AppendLine($"  bones: the source's own skeleton, {SourceMatrices} skinning matrices kept; {AddedBones.Count} of the target's bones added without skinning:");
        foreach (var b in AddedBones) sb.AppendLine($"    + {b.Bone} (under {b.Parent}): {b.Why}");
        foreach (var r in Reparented) sb.AppendLine($"    ~ {r.Bone}: follows {r.To} as on the target (was {r.From})");
        foreach (var (b, why) in PlacedBones) sb.AppendLine($"    ~ {b}: {why}");
        foreach (var (from, to) in MaterialRenames) sb.AppendLine($"  material {from} renamed {to} (the target's name for it)");
        foreach (var (b, d) in AttachOffsets) sb.AppendLine($"  equipment: attach bone {EquipmentOffsets.PlainName(b)} moved {EquipmentOffsets.Cm(d)} (the new model's own axes: x left/right, y up/down, z front/back)");
        foreach (var (b, r) in AttachTurns) sb.AppendLine($"  equipment: attach bone {EquipmentOffsets.PlainName(b)} turned {EquipmentOffsets.Deg(r)} (about the model's own axes, X then Y then Z)");
        if (FitsEquipment && EquipmentFitted == null)
            sb.AppendLine(KeptAttach.Count == 0 ? "  equipment: fitted to the new model when it is made (the sword, shield and sheath kept out of the body, the grip in its palm)"
                : $"  equipment: the attach points the mod hasn't set are fitted to the new model when it is made; kept: {string.Join(", ", KeptAttach.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{EquipmentOffsets.PlainName(k.Key)} ({EquipmentOffsets.Words(k.Value.State).ToLowerInvariant()})"))}");
        if (LeftOut.Count > 0) sb.AppendLine($"  parts left out of the new model and its copies: {string.Join(", ", LeftOut.Order(StringComparer.Ordinal))} (each keeps its name as an empty stand-in, as the game shows and hides parts by name)");
        sb.AppendLine($"  textures and colours: the source's own (its materials, texture names, colour parameters and vertex colours are not changed)");
        foreach (var s in AnimSets) sb.AppendLine($"  animations: {s.From} -> {s.Project}, retargeted from {(s.SkeletonIsModel ? "the target's model skeleton" : s.SkeletonFrom)}");
        foreach (var s in KeptSets) sb.AppendLine($"  animations: {s} (kept as it is)");
        if (OwnAnimations.Count > 0) sb.AppendLine($"  animations: then the source's own ({string.Join(", ", OwnAnimations)})");
        if (FaceClips.Count > 0) sb.AppendLine($"  face: {FaceClips.Count} of Link's face clips play the source's ({string.Join(", ", FaceClips.Values.Distinct())})");
        if (Cutscenes.Count > 0) sb.AppendLine($"  cutscenes: {Cutscenes.Count} clip archive(s) retargeted onto the new model");
        if (IsPlayer && Options.Dialogue) sb.AppendLine($"  dialogue: the English lines about Link take {SourceActor}'s name and pronouns where the game has them (Mals, USen/EUen; merged with the mod's own text)");
        foreach (var (g, bones) in HelperGroupAliases) sb.AppendLine($"  helper switch {g}: the new model's {string.Join(", ", bones)}");
        foreach (var (from, to) in EventNames) sb.AppendLine($"  cloth switch {from} -> {to}");
        sb.AppendLine($"  files ({Files.Count}):");
        foreach (var f in Files) sb.AppendLine($"    {(f.New ? "new " : "edit")} {f.RomfsPath}: {f.What}");
        foreach (var n in Notes) sb.AppendLine("  note: " + n);
        foreach (var w in Warnings) sb.AppendLine("  warning: " + w);
        return sb.ToString();
    }
}

public sealed class SwapResult
{
    public List<ModWrite> Written { get; } = [];
    /// Planned files the mod already had exactly as they would be written (left alone, no backup).
    public List<string> Unchanged { get; } = [];
    public List<string> Notes { get; } = [];
    public List<string> Warnings { get; } = [];
}
