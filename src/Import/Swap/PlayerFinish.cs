using System.Numerics;
using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// FINISH THE PLAYER MODEL: the one module every path that makes or changes a playable character's files goes
/// through (imports candidate 1 "one readiness module for the player", bugs review
/// D2). Its interface is one call, <see cref="Run"/>: the player's files (main model, tunic variants, cloth, pack),
/// the equipment placement, the kept side-file record (the hair cloth's own ranges) and one <see cref="FitPolicy"/>
/// in; the files to write and what to keep out. The callers are adapters that differ only in where the bytes come
/// from and where they go:
///  * a swap's write and the Position panel's save (<see cref="ModelSwap"/> Write / WriteModel: the plan's files);
///  * a mod package's import (<see cref="PlayerFit.ForVariant"/>: the package's files, ModInspector writes);
///  * a 3D import onto the player (<see cref="ImportPipeline"/>.Build: the model just built, the cloth transplanted);
///  * the library mod's fix (<see cref="HairOverEquipment.ApplyToMod"/>: the GUI's "Fit long hair over equipment"
///    and the command line's hair-fit: the mod's files, written in place).
///
/// THE ORDER (fixed; each step starts from the previous step's output, so a later step never throws away an
/// earlier one's change, bug B13):
///  0. (before this module, in the build) detail levels and skin weights are made with the model: the import's
///     reducer and BuiltModel, a swap's source model as it is;
///  1. equipment placement: an import's attach points fitted to the model (<see cref="EquipmentFit"/>, the bones
///     moved with <see cref="PlayerModel.MoveBones"/>: IMP-ATTACH). A swap's model arrives with its placement made
///     (the swap fits while making the model, measured before the body fit: FIT-C2), so for a swap this is a no-op;
///  2. tunic variants and hide groups: an import's Goron / Zora tunics (<see cref="ImportTunics"/>: IMP-TUNIC),
///     made from the placed model and given the same placement; a swap's come with the plan;
///  2b. the clip check (<see cref="Fit.ClipStep"/>): the body against the worn gauntlets, boots, tunics, head gear,
///     back items and its own covers in seven poses; on an import the safe fixes (faces wholly under the gauntlets /
///     boots into the game's hide groups, skin pulled in up to 6 mm), else the list only (policy: ClipCheck/Hide/Pull);
///  3. the body fit (<see cref="PlayerFit"/>: detail-level cap, legwear, seat; arm covers when the policy says);
///  4. long hair over the equipment (<see cref="HairOverEquipment"/>), from the CURRENT cloth and the fitted model,
///     the shapes hung where the equipment now is;
///  5. the player pack's cloth list (the shapes listed in ClothParam).
///
/// Depth: the steps' own rules stay in their modules (EquipmentFit, ImportTunics, PlayerFit, HairOverEquipment); this
/// module holds only their order, what each starts from, and the rule for what is kept, so locality for those
/// rules is one file and every path gets each fix at once (leverage).
public static class PlayerFinish
{
    /// Where the hair cloth comes from, which decides what the side-file keeps: the swap's own copy of the
    /// character's cloth (made again from the plan each time) or a cloth of the mod's own (fitted in place).
    public enum ClothOrigin { PlanCopy, ModsOwn }

    /// The cloth the hair fit is for: its romfs path, where it comes from, and its own ranges kept from an earlier
    /// fit (the side-file record, <see cref="HairFitStore"/>; null: the file's ranges are its own).
    public sealed record HairCloth(string Path, ClothOrigin Origin, IReadOnlyDictionary<string, float[]>? Own = null, IReadOnlySet<string>? Meshes = null);

    /// Where the equipment is: the back attach point's turn (degrees; taken out again for the hair, the game drops
    /// it: <see cref="HairOverEquipment.AsTheGameDrawsIt"/>), and whether the model's attach points are still to be
    /// fitted here (an import; a swap fits them while making the model). <see cref="Kept"/> are moves and turns the
    /// mod keeps for the model (they are applied and not fitted).
    public sealed record Placement
    {
        public Vector3 BackTurn { get; init; }
        public bool FitEquipment { get; init; }
        public IReadOnlyDictionary<string, EquipmentOffsets.Point>? Kept { get; init; }
        /// The sizes the mod keeps for an import under its own name: the pieces on its back are sized to its build. Null: no sizing.
        public EquipmentOffsets.SizeSet? Sizes { get; init; }
        /// An import's bones that swing (its moving hair, its tail): the pieces needn't clear them.
        public IReadOnlyCollection<string>? Loose { get; init; }
    }

    public sealed class Inputs
    {
        /// Player_Adult or Player_Child.
        public required string Player { get; init; }
        /// Which file is which (main model, tunic variants, cloth files).
        public required PlayerFit.Character Character { get; init; }
        /// The character's files as this operation starts from (romfs path -> plain): the main model, its tunic
        /// variants, its cloth; the hair cloth's entry is the cloth the hair fit starts from.
        public required IReadOnlyDictionary<string, byte[]> Files { get; init; }
        /// The hair cloth to lay over the equipment, or null.
        public HairCloth? Hair { get; init; }
        /// The player's actor pack (plain) as this operation starts from, or null (no ClothParam to list in).
        public byte[]? Pack { get; init; }
        public Placement Placement { get; init; } = new();
        /// Step 2 for an import: the tunic files made from the placed main model (romfs path -> plain; a model under
        /// Model/ is a tunic variant), reading the player's pack through the function it is given. Null: none here.
        public Func<byte[], Func<string, byte[]?>, ImportTunics.Output>? Tunics { get; init; }
        /// A romfs file as the operation sees it (the mod's, else the game's) and the game's own: the equipment.
        public required Func<string, byte[]?> Current { get; init; }
        public required Func<string, byte[]?> Game { get; init; }
        public required FitPolicy Policy { get; init; }
        public HairOverEquipment.Settings? HairSettings { get; init; }
        public PlayerFit.Settings? BodySettings { get; init; }
        /// Step 3 runs (the body fit). False: the library mod's "Fit long hair over equipment" (<see
        /// cref="HairOverEquipment.ApplyToMod"/>), which changes the hair only (its cloth, the pack's cloth list and the
        /// side-file), never the mod's models: the hair is fitted on the mod's model as the mod has it (as before),
        /// and a body with no long hair is left byte for byte.
        public bool BodyFit { get; init; } = true;
        /// The mod's kept adjustments for this model (<see cref="Fit.ImportAdjust"/>: steps the user removed, fixes
        /// approved, clips ignored), or null: none.
        public Fit.ImportAdjust.Record? Adjust { get; init; }
        /// The clip step fixes (hide, gear fit) as well as checks: true for a player swap of a game character (the
        /// swap's write); null: an import fixes (it fits its equipment here), a mod package is checked only.
        public bool? FixClips { get; init; }
        /// A file this operation itself makes (a swap's planned packs), before <see cref="Current"/>: the clip fix
        /// adds its hide groups to the pack the swap writes, not to the mod's older copy. Null: none.
        public Func<string, byte[]?>? Planned { get; init; }
        public CancellationToken Cancel { get; init; }
        public string PackPath => ResourcePaths.ActorPack(Player);
    }

    public sealed class Outcome
    {
        readonly Dictionary<string, byte[]> _now;
        internal Outcome(Inputs i)
        {
            Inputs = i;
            _now = new Dictionary<string, byte[]>(i.Files, StringComparer.OrdinalIgnoreCase);
            if (i.Pack != null) _now[i.PackPath] = i.Pack;
        }
        public Inputs Inputs { get; }
        /// Every file whose bytes differ from what the operation started with (romfs path -> plain): what to write.
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// Every file a step put out, changed or not, in step order: a swap writes these against the mod's copy
        /// (its cloth starts from the plan's copy, so "unchanged from the input" can still differ from the mod).
        public List<string> Produced { get; } = [];
        /// The file as it stands after every step (the input when nothing changed it), or null.
        public byte[]? Final(string path) => _now.GetValueOrDefault(path);
        /// What the body fit changed (one line per file and rule) and what the hair and pack steps changed.
        public List<PlayerFit.Change> BodyChanges { get; } = [];
        public List<PlayerFit.Change> HairChanges { get; } = [];
        public List<string> Notes { get; } = [];
        public List<string> Warnings { get; } = [];
        /// The hair fit (null: not run: switched off, no hair cloth, or it failed with a warning).
        public HairOverEquipment.Result? HairFit { get; internal set; }
        /// The cloth the hair fit started from (after the body fit: B13).
        public byte[]? HairStart { get; internal set; }
        /// What to keep beside the mod once the cloth is written (<see cref="Keep"/>), or null.
        public HairOverEquipment.Kept? Kept { get; internal set; }
        /// The equipment fit an import got (step 1), or null.
        public EquipmentFit.Result? Equipment { get; internal set; }
        /// The sizes the import's pieces are drawn at and where its back's attach point was put, to keep beside the mod (null: not sized here).
        public EquipmentOffsets.SizeSet? Sizes { get; internal set; }
        /// The moves and turns step 1 gave the model's attach bones (an import), to keep or show.
        public Dictionary<string, Vector3> Moves { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Vector3> Turns { get; } = new(StringComparer.Ordinal);
        /// The clip check (step 2b): the list, and on an import the steps its fix made (null: not run).
        public Fit.ClipStep.Checked? Clips { get; internal set; }

        /// "fitted for the player: file: what; what" per file the body fit changed (a swap's and an import's notes).
        public IEnumerable<string> BodyNotes() =>
            BodyChanges.GroupBy(c => c.File).Select(g => $"fitted for the player: {g.Key}: {string.Join("; ", g.Select(c => c.What))}");

        /// The files as they stand, to go <see cref="Back"/> to when a step fails part way.
        internal (Dictionary<string, byte[]> Now, Dictionary<string, byte[]> Files, List<string> Produced) Mark() =>
            (new(_now, StringComparer.OrdinalIgnoreCase), new(Files, StringComparer.OrdinalIgnoreCase), [.. Produced]);

        internal void Back((Dictionary<string, byte[]> Now, Dictionary<string, byte[]> Files, List<string> Produced) mark)
        {
            _now.Clear(); foreach (var (p, b) in mark.Now) _now[p] = b;
            Files.Clear(); foreach (var (p, b) in mark.Files) Files[p] = b;
            Produced.Clear(); Produced.AddRange(mark.Produced);
        }

        internal void Set(string path, byte[] bytes)
        {
            _now[path] = bytes;
            Produced.Remove(path); Produced.Add(path);
            bool same = (path.Equals(Inputs.PackPath, StringComparison.OrdinalIgnoreCase) ? Inputs.Pack : Inputs.Files.GetValueOrDefault(path)) is { } was && was.AsSpan().SequenceEqual(bytes);
            if (same) Files.Remove(path); else Files[path] = bytes;
        }
    }

    /// Runs the steps in order (see the type's notes). Never throws for a step that fails on the model's data: the
    /// step is left out and a warning says what that means (each step's own wording).
    public static Outcome Run(Inputs i)
    {
        var o = new Outcome(i);
        var ch = i.Character;
        if (o.Final(ch.Model) == null || ModelSwap.IsLinkOnLink(ch.Model)) return o;   // the game's own Link: used as he is

        // 1) equipment placement (an import: fitted here; a swap: made with the model)
        if (i.Placement.FitEquipment) using (ImportTimer.Time("finish/equipment")) PlaceEquipment(i, o);

        // 2) tunic variants and hide groups (an import's; a swap's come with the plan)
        var tunics = ch.Tunics.ToList();
        if (i.Tunics != null)
        {
            using var timed = ImportTimer.Time("finish/tunics");
            var t = i.Tunics(o.Final(ch.Model)!, p => o.Final(p) ?? i.Current(p));
            foreach (var (path, plain) in t.Files)
            {
                bool tunicModel = path.StartsWith("Model/", StringComparison.Ordinal) && path.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase);
                var bytes = tunicModel && (o.Moves.Count > 0 || o.Turns.Count > 0) ? PlayerModel.MoveBones(plain, o.Moves, null, o.Turns) : plain;
                o.Set(path, bytes);
                if (tunicModel && !tunics.Contains(path, StringComparer.OrdinalIgnoreCase)) tunics.Add(path);
            }
            o.Notes.AddRange(t.Notes); o.Warnings.AddRange(t.Warnings);
        }

        // 2b) the clip check against everything the game draws over the body (Fit.ClipStep): an import's model (its
        // attach points placed, its tunic copies made) and a player swap of a game character (FixClips) get the safe
        // fixes and the gear fit; a mod package is only checked.
        // Skipped for the library's hair-only fix (BodyFit off: it never changes the mod's models)
        if (i.BodyFit) using (ImportTimer.Time("finish/clip check")) Fit.ClipStep.Run(i, o, tunics, fix: i.FixClips ?? i.Placement.FitEquipment);

        // 3) the body fit, from the placed model and the tunic variants as they are now
        var body = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in new[] { ch.Model }.Concat(tunics).Concat(ch.Cloth).Distinct(StringComparer.OrdinalIgnoreCase))
            if (o.Final(p) is { } b) body[p] = b;
        var fit = i.BodyFit ? PlayerFit.Fit(body, [ch with { Tunics = tunics }], i.Policy.Player(i.BodySettings)) : new PlayerFit.Result();
        foreach (var (p, plain) in fit.Files) o.Set(p, plain);
        o.BodyChanges.AddRange(fit.Changes);

        // 4) long hair over the equipment, from the cloth as it is now (B13) and the fitted model; 5) the pack's list
        if (i.Policy.HairOverEquipment && i.Hair is { } h && o.Final(h.Path) is { } cloth)
        {
            // an import's sized pieces are this build's own files, not yet in the mod
            Func<string, byte[]?> now = o.Sizes == null ? i.Current : p => o.Final(p) ?? i.Current(p);
            var step = HairOverEquipment.Step(i.Player, cloth, h.Path, o.Final(ch.Model)!, o.Final(i.PackPath), now, i.Game, h.Own, i.HairSettings, i.Placement.BackTurn, o, h.Meshes);
            if (step is var (hairFit, newPack))
            {
                o.HairFit = hairFit; o.HairStart = cloth;
                o.Set(h.Path, hairFit.Cloth ?? cloth);
                o.Kept = new HairOverEquipment.Kept(h.Path, new Dictionary<string, float[]>(hairFit.OwnRanges, StringComparer.Ordinal), h.Origin == ClothOrigin.PlanCopy);
                if (hairFit.Cloth != null)
                    o.HairChanges.Add(new(h.Path, "long hair rests on the stowed shield, sheath and sword instead of passing through them (collision shapes the game switches with each piece" + (hairFit.Tied.Count > 0 ? "; the tied end follows the tail" : "") + ")"));
                if (hairFit.Meshes.Count > 0 && newPack != null)
                {
                    o.Set(i.PackPath, newPack);
                    o.HairChanges.Add(new(i.PackPath, "the hair's equipment shapes listed in the player's cloth settings, as Link's are"));
                }
                if (hairFit.Meshes.Count > 0 && hairFit.Cloth != null) o.Notes.Add(HairOverEquipment.Describe(hairFit, h.Path));
            }
        }
        o.Warnings.AddRange(fit.Warnings);
        // what is left of the legs showing through a long skirt, from the cloth and the model as they will be written
        if (i.BodyFit) using (ImportTimer.Time("finish/skirt check")) Check.DressCheck.Step(i, o);
        return o;
    }

    /// The hand attach points an import keeps at Link's own place (see <see cref="PlaceEquipment"/>).
    internal static bool IsHandGrip(string bone) => bone is "Weapon_L" or "Weapon_R";

    /// Step 1 for a model that still has Link's placement (an import): the attach points the mod doesn't keep are
    /// fitted (EquipmentFit, Link's own clips: the import keeps Link's animation sets, so no track is left out), the
    /// kept ones applied, and the bones moved (unskinned ones only, as the swap's fit: FIT-B2).
    static void PlaceEquipment(Inputs i, Outcome o)
    {
        var model = o.Final(i.Character.Model)!;
        var kept = i.Placement.Kept ?? new Dictionary<string, EquipmentOffsets.Point>(StringComparer.Ordinal);
        try
        {
            var pm = Preview.PreviewModelLoader.Load(model);
            if (i.Placement.Sizes is { Mode: GearSize.Mode.Repoint } sizes && ModelSwap.IsPlayer(i.Player) && i.Game(ResourcePaths.Model(i.Player, i.Player)) is { } linkBytes)
            {
                // the pieces it carries at its own build's size, so everything below fits and lays hair over what is drawn
                float s = EquipmentFit.SizeFor(pm, Preview.PreviewModelLoader.Load(linkBytes));
                var auto = GearSize.CarriedBy(i.Player).ToDictionary(a => a, _ => s, StringComparer.Ordinal);
                var made = GearSize.Files(i.Character.Model, sizes.Over(auto), p => o.Final(p) ?? i.Current(p), i.Game, o.Notes, out var drawn);
                foreach (var (p, b) in made) o.Set(p, b);
                o.Sizes = new EquipmentOffsets.SizeSet(sizes.Pieces.Where(p => !auto.ContainsKey(p.Key)).Concat(drawn).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal), sizes.Mode)
                    { Auto = GearSize.IsOne(s) && sizes.Auto.Count == 0 ? sizes.Auto : auto };
                if (!GearSize.IsOne(s)) o.Notes.Add($"equipment size: the {(i.Player == "Player_Child" ? "Kokiri Sword, its sheath and the Deku Shield" : "swords, sheaths and shields")} drawn at {GearSize.Percent(s)}, for shoulders and a back of this size (their hit shapes and reach stay the game's){(i.Player == "Player_Child" ? "; the Hylian Shield keeps its one size for both Links" : "")}");
            }
            var gear = EquipmentFit.Load(i.Player, o.Sizes == null ? i.Current : p => o.Final(p) ?? i.Current(p), i.Game) ?? throw new FileNotFoundException("the game's equipment or Link's model");
            // the hand grips (Weapon_L/R) keep Link's own place under the import's wrist: in game the sword sat off the
            // hand whenever the fit moved them (one import: 8 cm by the forearm rule on a wide coat sleeve; another: 3 cm by
            // the palm rule), and at Link's offset it sat in the hand (two variants). A point the mod keeps is still kept.
            var open = EquipmentFit.Points(gear).Where(b => !kept.ContainsKey(b) && !IsHandGrip(b)).ToList();
            var gripsKept = EquipmentFit.Points(gear).Where(IsHandGrip).Where(b => !kept.ContainsKey(b)).ToList();
            if (gripsKept.Count > 0) o.Notes.Add($"equipment fit: {string.Join(", ", gripsKept)} kept at Link's place on the wrist (the grip the game's clips hold)");
            foreach (var (bone, d) in EquipmentOffsets.Moves(kept)) o.Moves[bone] = d;
            foreach (var (bone, r) in EquipmentOffsets.Turns(kept)) o.Turns[bone] = r;
            if (open.Count > 0)
            {
                var fit = EquipmentFit.Fit(pm, gear, null, open, i.Cancel, import: true, loose: i.Placement.Loose);
                o.Equipment = fit;
                foreach (var (bone, d) in fit.Offsets)
                    if (EquipmentFit.Skinned(pm, bone)) o.Notes.Add($"equipment fit: {bone} left as it is: it has skinned vertices, so moving it would move the mesh");
                    else o.Moves[bone] = d;
                foreach (var (bone, r) in fit.Turns)
                    if (!EquipmentFit.Skinned(pm, bone)) o.Turns[bone] = r;
                o.Notes.AddRange(fit.Notes);
                o.Notes.Add(fit.Offsets.Count == 0
                    ? "equipment fit: the equipment sits on the new model as on Link (nothing moved)"
                    : $"equipment fit: deepest into the body {fit.WorstBeforeCm:0.0} cm past Link's own before the fit, {Math.Max(0, fit.WorstAfterCm):0.0} cm after");
            }
            if (o.Sizes is { } sized && (o.Moves.ContainsKey("Pod_A") || o.Turns.ContainsKey("Pod_A") || i.Placement.Sizes!.Back != null)) o.Sizes = sized with { Back = EquipmentOffsets.Point.Auto(o.Moves.GetValueOrDefault("Pod_A"), o.Turns.GetValueOrDefault("Pod_A")) };
            if (o.Moves.Count == 0 && o.Turns.Count == 0) return;
            var report = new PlayerModel.Report();
            o.Set(i.Character.Model, PlayerModel.MoveBones(model, o.Moves, report, o.Turns));
            if (report.Moved.Count > 0) o.Notes.Add($"model: equipment attach bone(s) moved: {string.Join("; ", report.Moved.Select(b => $"{b} {EquipmentOffsets.Cm(o.Moves.GetValueOrDefault(b))}{(o.Turns.TryGetValue(b, out var r) ? " turned " + EquipmentOffsets.Deg(r) : "")}"))}");
            foreach (var n in report.NotMoved) o.Notes.Add("model: equipment offset left out: " + n);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or NullReferenceException or OperationCanceledException)
        {
            o.Moves.Clear(); o.Turns.Clear();
            o.Warnings.Add(e is OperationCanceledException
                ? "The equipment fit was cancelled: the attach points have Link's placement."
                : $"The equipment couldn't be fitted to the new model ({e.Message}); it keeps Link's placement.");
        }
    }

    /// Keeps the hair cloth's own ranges beside the mod (<see cref="HairFitStore"/>), the one rule for every path:
    /// nothing fitted and the cloth is the swap's own copy: forget what was kept (the file is the character's own
    /// again); else keep the ranges, marking the swap's own copy as such (a mod's own cloth keeps its mark as is).
    public static void Keep(string modRoot, HairOverEquipment.Kept k)
    {
        if (k.Own.Count == 0) { if (k.FromSwap) HairFitStore.Forget(modRoot, k.ClothPath); }
        else HairFitStore.Save(modRoot, k.ClothPath, k.Own, k.FromSwap ? true : null);
    }
}
