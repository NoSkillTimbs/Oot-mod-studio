using OotModStudio.Import.Mesh;
using OotModStudio.Import.Rig;
using OotModStudio.Import.Source;
using OotModStudio.Import.Write;
using OotModStudio.Preview;

namespace OotModStudio.Import;

/// Everything known about one import before it is written: the source, the game character it replaces, the bone
/// mapping, the model fitted onto the game skeleton, and the game's budget for that character.
public sealed class ImportPlan
{
    public required string SourceFile { get; init; }
    public required string RomfsPath { get; init; }             // "Model/Player_Adult.Player_Adult.bfres.zs"
    public required string TargetName { get; init; }            // "Player_Adult"
    public required SourceModel Source { get; init; }
    public required PreviewModel Target { get; init; }
    public required byte[] TemplatePlain { get; init; }
    public required RigMapping Mapping { get; init; }
    public required FittedModel Fitted { get; init; }
    public required ModelBudget Budget { get; init; }
    public required ModelStats VanillaStats { get; init; }
    /// Joint positions (model space, by game bone name) chosen to correct stretch: the build moves those joints of the
    /// written skeleton there and refits the mesh around them. Empty = the fitted joints as they are.
    public Dictionary<string, System.Numerics.Vector3> JointOverrides { get; } = new(StringComparer.Ordinal);
    /// Joint positions (model space, by game bone name) the user dragged in the import preview (the skeleton editor):
    /// applied after <see cref="JointOverrides"/>, and the skin weights at each are worked out again (JointReweight).
    /// Placed from <see cref="HandOffsets"/> by ImportSession.PlaceHandJoints.
    public Dictionary<string, System.Numerics.Vector3> HandJoints { get; } = new(StringComparer.Ordinal);
    /// The hand moves as the user's choice: offsets from the fitted joints in the file's units (model-space offset ÷
    /// <see cref="FittedModel.Scale"/>), so they survive a re-fit and scale with the model ("Real height" and the
    /// other size rules change the fit's scale). Saved in the build record.
    public Dictionary<string, System.Numerics.Vector3> HandOffsets { get; } = new(StringComparer.Ordinal);
    /// Joints turned by hand in the import preview, about their own axes (by game bone name): every animation the build
    /// ships is written with them (<see cref="ClipsBaked"/>), a build that plays the game's own gets them in its shape at rest.
    public Dictionary<string, System.Numerics.Quaternion> HandTurns { get; } = new(StringComparer.Ordinal);
    /// The made-from character's model (romfs path), or null for "Nothing (made from scratch)". The one choice the
    /// material resolver and the voice swap read.
    public string? MadeFrom { get; init; }
    /// The user's (and the automatic fix's) choices for single parts.
    public IReadOnlyDictionary<string, Mesh.PartFix>? PartFixes { get; set; }
    /// The user chose a surface for one of these parts.
    internal bool Chosen(IEnumerable<string> parts) => parts.Any(p => (PartFixes?.GetValueOrDefault(p)?.Surface ?? Mesh.SurfaceMode.AsFile) != Mesh.SurfaceMode.AsFile);
    /// How many times the built model holds a part's vertices: 2 with a second side.
    public int Sides(string part) => PartFixes?.GetValueOrDefault(part)?.Surface == Mesh.SurfaceMode.BothSides || Doubled.Contains(part) ? 2 : 1;
    /// The target character's game materials (what parts can borrow).
    public required List<Materials.GameMaterial> TargetMaterials { get; init; }
    /// Every material decision of this import (src/Import/Materials): the preview and the build read only this.
    public required Materials.MaterialPlan Materials { get; set; }
    /// The parts that got their second side as triangles of their own.
    internal HashSet<string> Doubled { get; } = new(StringComparer.Ordinal);
    /// What this import was checked for, with what was put right and what to look at.
    public IReadOnlyList<Check.ImportCheck.Item> Checks { get; init; } = [];
    /// Objects of the file left out of the model (the import screen's Parts list; starts as the objects hidden in
    /// Blender). The preview, the checks and the build skip their meshes.
    public HashSet<string> LeftOut { get; } = new(StringComparer.Ordinal);
    public bool Included(MeshData m) => !LeftOut.Contains(Source.ObjectOf(m.Name));
    /// The file's objects in file order: name, triangles, hidden in the file.
    public IReadOnlyList<(string Object, int Triangles, bool StartsLeftOut)> Parts =>
        Fitted.Meshes.GroupBy(m => Source.ObjectOf(m.Name)).Select(g => (g.Key, g.Sum(m => m.TriangleCount), Source.WhyLeftOut(g.Key) != null)).ToList();
    /// What the face step did (face joints moved to the target's layout, eyes/mouth kept still); null = no face rig.
    public Face.FaceResult? Face { get; set; }
    /// The file's vertex colours were kept (an option of Prepare), saved with the build record.
    public bool KeepFileColours { get; init; }
    /// An N64 play-as model read with its mod's own tunic colours (<see cref="Source.N64.PlayAsMod.OptionWords"/>; off: the game's green, red, blue).
    public bool PlayAsColours { get; init; }
    /// An N64 play-as model: how far it was reshaped toward the target's proportions (<see cref="RigFitter.Options.MatchN64Proportions"/>)
    /// when the reshape was asked for (<see cref="ImportFit.Reshape"/>); null = not reshaped (the default: its own shape).
    public float? N64Proportions { get; init; }
    /// The model keeps its own shape and proportions (<see cref="ImportFit.OwnShape"/>): the game's joints moved to its
    /// own, nothing snapped or stretched. Onto the player such a build is written like a player swap (its own model
    /// name, the player's animation sets as retargeted copies: <c>ModelSwap.ImportAsSwap</c>).
    public bool OwnShape { get; init; }
    /// What the own-shape fit's one uniform scale matched (<see cref="SizeRule"/>); null for any other fit.
    public SizeRule? Size { get; init; }
    /// How an imported file's size and build compare with the character's (<see cref="Check.SizeFit"/>); null where the size isn't the user's choice.
    public Check.SizeFit.Reading? SizeReading { get; init; }
    /// Bands and tails of the file that stand straight out (<see cref="Rig.HangingParts"/>), and whether they were hung; null: none.
    public HangingParts.Found? Hanging { get; init; }
    /// The user keeps the model's skirt or dress stiff, as in the file (<see cref="ImportSettings.SkirtStill"/>).
    public bool SkirtStill { get; set; }
    /// A 3D file made into an item (Item.ItemImport): its placement and weighting, kept in the build record so a rebuild
    /// and the dialog repeat them; null for a character import.
    public Item.ItemPlacement? Item { get; init; }
    /// The first look at the model's shape (null: a game model or an item).
    public ShapeReview? Shape { get; init; }
    /// The own-shape fit's joint-by-joint report (<see cref="Rig.FitReport"/>); null for any other fit.
    public FitReport.Result? FitReport { get; init; }
    /// The build onto the player is written like a player swap: the model keeps its own skeleton.
    public bool WritesAsSwap => OwnShape && Swap.ModelSwap.IsPlayer(TargetName) && !RigFitter.IsGameModel(Source);
    public bool ClipsBaked => OwnShape && !RigFitter.IsGameModel(Source);   // the build ships its clips baked onto its own bones
    /// Re-runs the resolver (e.g. after a detail-map switch) without re-fitting.
    internal Func<IReadOnlyDictionary<string, bool>?, Materials.MaterialPlan>? Reresolve { get; init; }
    /// The parts whose material was chosen again because they bend as built (<see cref="Bend"/>).
    internal IReadOnlySet<string> Bending { get; set; } = new HashSet<string>();
    /// Decides the materials again with these parts bending, and gives them the shading data of the material they borrow then.
    internal Action<IReadOnlySet<string>>? Bend { get; set; }
    public int SourceTriangles => Fitted.Meshes.Where(Included).Sum(m => m.TriangleCount);
    public IReadOnlyList<(string Name, int Triangles, string Note)> Tiers => Mesh.Budget.Tiers(Budget, SourceTriangles, ImportPipeline.Figure(this));
}

public sealed class ImportOutput
{
    public required string ModelFile { get; init; }             // where the .bfres.zs was written
    public List<string> TextureFiles { get; } = [];
    /// The clip check's list and fix steps (an import onto the adult player), or null: not run.
    public Fit.ClipStep.Checked? Clips { get; init; }
    /// The Goron / Zora tunic files of an import onto the adult player (models, textures, packs).
    public List<string> TunicFiles { get; } = [];
    /// An import written like a player swap: the animation set copies, their retarget skeletons and events, and the
    /// re-fitted cutscene archives (Swap.ModelSwap.ImportFiles).
    public List<string> AnimationFiles { get; } = [];
    /// An import onto the player: the attach bones the equipment fit moved (bone -> metres in model space) and turned
    /// (degrees), Swap.PlayerFinish step 1. The written model has them; the built model (and so the preview) does not yet.
    public Dictionary<string, System.Numerics.Vector3> AttachMoves { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, System.Numerics.Vector3> AttachTurns { get; } = new(StringComparer.Ordinal);
    /// romfs paths of the previous build's files this build no longer needs (backed up, then removed).
    public List<string> Removed { get; } = [];
    public List<BudgetIssue> Issues { get; } = [];
    public List<string> Warnings { get; } = [];
    /// What the build did beyond the model and textures (the physics transplant), for the log.
    public List<string> Notes { get; } = [];
    /// The made-from character's cloth file written under the target's name, when her physics came along.
    public string? ClothFile { get; set; }
    public int Triangles { get; set; }
    public int Lods { get; set; }
    public long RequiredRestbl { get; set; }
}

/// A source the import can't make into a character (a ModLoader64 equipment object): trying again or another
/// target won't help. <see cref="Hint"/> says what to do instead (the import screen shows it under the message).
public sealed class ImportRefusedException(string message, string hint) : NotSupportedException(message)
{
    public string Hint { get; } = hint;
}

/// What <see cref="ImportPipeline.Finish"/> made: the final model and what goes with it, not yet written anywhere.
internal sealed class FinishedModel
{
    public required int Triangles { get; init; }
    public required OotModStudio.Import.Build.BuiltModel Built { get; init; }
    public required List<LodMesh> Lods { get; init; }
    public required SkeletonWriter.Report Skeleton { get; init; }
    public required BuildResult Result { get; init; }
    public required Dictionary<string, Swap.ImportTunics.Outfit> Outfits { get; init; }
    public required (byte[] Bphcl, string RomfsPath, List<string> Warnings, int Renamed)? Cloth { get; init; }
    public required OotModStudio.Import.Physics.ClothPack.Result? ClothPack { get; init; }
    public required string NoClothPack { get; init; }
    public required string? ClothRel { get; init; }
    public required byte[]? ClothBytes { get; init; }
    /// The player finish fitted this cloth: a build keeps the hair's own ranges then. Always for the character's cloth;
    /// for moving hair of its own only while the equipment feature looks after it.
    public required bool FinishCloth { get; init; }
    public required bool AsSwap { get; init; }
    public required string ModelRel { get; init; }
    public required string ModelRoot { get; init; }
    public required byte[] ModelPlain { get; init; }
    public required string PackRel { get; init; }
    public required byte[]? PackPlain { get; init; }
    /// The tunic files and the other packs.
    public required List<(string Rel, byte[] Plain)> Others { get; init; }
    public required Swap.PlayerFinish.Outcome? Player { get; init; }
    public required Swap.ModelSwap.ImportSwap? PlayerSwap { get; init; }
    public required IReadOnlyCollection<string> TurnedByHand { get; init; }
    public required Fit.ClipStep.Checked? Clips { get; init; }
    public required Fit.ImportAdjust.Record? Adjust { get; init; }
    public required string? AdjustProblem { get; init; }
    public required List<string> Notes { get; init; }
    public required List<string> Warnings { get; init; }
    public required List<string> NameNotes { get; init; }
}

/// Source file → game file, in steps that report progress (fraction, step) for the terminal bar.
public static class ImportPipeline
{
    /// Reads the source and fits it to the character at <paramref name="romfsPath"/>.
    public static ImportPlan Prepare(Studio studio, string sourceFile, string romfsPath, IProgress<(double, string)>? progress = null) =>
        Prepare(studio, null, sourceFile, romfsPath, progress);

    /// Version of the importer's output, stored with each build record. Builds with a lower number are flagged in the
    /// Mods tab ("built with an older importer"). 2 = the material resolver (made-from detail maps, own texture names).
    /// 3 = no material the game draws on one bone only under a part that bends (it glowed flat orange), and the size limits.
    public const int ImporterVersion = 3;

    /// The made-from character guessed from bone names: the candidate sharing the largest share of its bones with the
    /// file, when at least 60 % of them match by name (Q10); null = "Nothing (made from scratch)".
    public static (string Romfs, double Share)? GuessMadeFrom(SourceModel src, IEnumerable<(string Romfs, IReadOnlyCollection<string> Bones)> candidates)
    {
        var names = new HashSet<string>(src.Bones.Select(b => b.Name), StringComparer.Ordinal);
        var best = candidates.Where(c => c.Bones.Count > 0)
            .Select(c => (c.Romfs, Hit: c.Bones.Count(names.Contains), c.Bones.Count)).Select(c => (c.Romfs, c.Hit, Share: c.Hit / (double)c.Count, c.Count))
            .Where(x => x.Share >= 0.6 && x.Hit >= 0.25 * names.Count)   // a creature with five bones shares them all with any file: that says nothing
            .OrderByDescending(x => x.Share).ThenByDescending(x => x.Count).FirstOrDefault();
        return best.Romfs != null ? (best.Romfs, best.Share) : null;
    }

    /// The fit an imported file gets when nothing else is asked: it keeps its own shape (the game's joints move to the
    /// model's, one uniform scale), whatever the file and whatever the target. Snapping a file onto the game's joints
    /// shortened a tall model's torso to Link's and sank its eyes into the head; the round-5 reshape stays an option.
    public static RigFitter.Options DefaultFit(SourceModel src, string targetName, SizeRule? size = null) =>
        ImportFit.OwnShape(size ?? ImportFit.DefaultSize);

    /// Fits the source to the settings' character, with its parts, corrections and hand-moved joints as chosen.
    public static ImportPlan Prepare(Studio studio, SourceModel? source, string sourceFile, ImportSettings s, IProgress<(double, string)>? progress = null,
                                     bool keepProportions = false, RigFitter.Options? fitOptions = null, ImportPlan? like = null)
    {
        if (source != null) source.BoneChoice = s.Bones;
        var plan = Prepare(studio, source, sourceFile, s.Target, progress, s.MadeFrom, s.KeepColours, s.FlatDetail.Count > 0 ? s.FlatDetail : null, keepProportions, s.PlayAsColours, fitOptions, s.N64Proportions, s.Size, like: like, partFixes: s.PartFixes.Count > 0 ? s.PartFixes : null, hang: s.Hang, fileShading: s.FileShading, hardShadows: s.HardShadows);
        s.ApplyTo(plan);
        return plan;
    }

    /// Same, reusing an already-read source (switching the target character doesn't re-read the file).
    /// <param name="madeFrom">the made-from character's model (romfs path), or null for made from scratch</param>
    /// <param name="flatDetail">same-character edits: the per-part "flat detail maps" switches (missing = default)</param>
    /// <param name="n64Proportions">an N64 play-as model: how far it is reshaped toward the target's proportions (0..1; null = the default)</param>
    /// <param name="fitOptions">the fit's options for an imported file (null: the defaults); e.g. how far an N64 play-as model is
    /// reshaped toward the game character's proportions (<see cref="RigFitter.Options.MatchN64Proportions"/>)</param>
    /// <param name="keepProportions">fit an imported file keeping its own proportions (<see cref="ImportFit.OwnShape"/>:
    /// the game's joints move to the model's, nothing is stretched to fit Link), whatever the file. The default for an
    /// N64 model onto the player: such a build is written like a player swap, so the
    /// game retargets the player's clips onto the model's own joints.</param>
    /// <param name="n64Proportions">above 0: the round-5 reshape at that strength (<see cref="ImportFit.Reshape"/>:
    /// joints snapped to the game's, limbs stretched, N64 parts reshaped), the off-by-default option; 0 or null: the
    /// default fit</param>
    /// <param name="size">an own-shape fit: what its one uniform scale matches (null: <see cref="ImportFit.DefaultSize"/>)</param>
    public static ImportPlan Prepare(Studio studio, SourceModel? loaded, string sourceFile, string romfsPath, IProgress<(double, string)>? progress = null,
                                     string? madeFrom = null, bool keepFileColors = false, IReadOnlyDictionary<string, bool>? flatDetail = null, bool keepProportions = false, bool playAsColours = false, RigFitter.Options? fitOptions = null, float? n64Proportions = null,
                                     SizeRule? size = null, Func<SourceModel, PreviewModel, byte[], FittedModel>? rigidFit = null, Item.ItemPlacement? item = null, ImportPlan? like = null,
                                     IReadOnlyDictionary<string, Mesh.PartFix>? partFixes = null, bool? hang = null, bool fileShading = true, bool? hardShadows = null)
    {
        // rigidFit: an item (Item.ItemImport) - the meshes placed and weighted rigidly on the item's own skeleton; no
        // character mapper, no rig fitter, no face step. The colours, materials and shading data go as for a character.
        // a ModLoader64 weapon (a single sword or spear reads as a model) would be written as the character's whole
        // body: refused before anything else is read, for the import screen and the CLI alike
        if (OotModStudio.Import.Source.N64.ZobjReader.EquipmentRefusal(loaded?.File ?? sourceFile) is { } equipment)
            throw new ImportRefusedException(equipment, "This is gear from an N64 mod (a sword, shield or similar), not a character, and N64 gear can't be brought in yet. Import the mod's play-as character model instead (.zobj or .pak).");
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Set the game dump in Settings first; game model names live there.");
        var tTarget = ImportTimer.Time("fit/target model read");
        var raw = studio.Vanilla?.Read(romfsPath) ?? throw new FileNotFoundException($"{romfsPath} isn't in the game dump.");
        var plain = studio.Game.Decompress(raw, romfsPath);
        string targetName = System.IO.Path.GetFileName(romfsPath).Split('.')[0];
        var target = PreviewModelLoader.Load(plain, targetName);
        var targetMats = Materials.GameMaterial.Read(plain);
        tTarget.Dispose();

        var picked = loaded?.BoneChoice;

        // an N64 model read with the default tunic colour is read again when the mod's own colours are asked for
        if (loaded is { FromN64: true } && playAsColours && File.Exists(loaded.File)) loaded = null;
        var src = loaded ?? ModelImporter.Load(sourceFile, Sub(progress, 0, 0.6), playAsColours);
        // (never for a swap: it keeps the materials it always had; nor for an item, whose parts hang on one bone)
        if (item == null && !RigFitter.IsGameModel(src))
        {
            byte[]? Game(string p) => studio.Vanilla?.Read(p) is { } raw ? studio.Game.Decompress(raw, p) : null;
            if (Materials.GameMaterial.LendCloth(targetMats, plain, Game) is { } cloth) targetMats.Add(cloth);
            if (Materials.GameMaterial.LendHair(targetMats, plain, Game) is { } lentHair) targetMats.Add(lentHair);
        }
        if (picked != null) src.BoneChoice = picked;
        progress?.Report((0.6, "reading the made-from character's materials"));
        bool same = madeFrom != null && string.Equals(madeFrom, romfsPath, StringComparison.OrdinalIgnoreCase);
        List<Materials.GameMaterial>? madeMats = null; var madePlain = same ? plain : null;
        if (madeFrom != null)
        {
            if (same) madeMats = targetMats;
            else if (studio.Vanilla?.Read(madeFrom) is { } mraw) madeMats = Materials.GameMaterial.Read(madePlain = studio.Game.Decompress(mraw, madeFrom));
            else throw new FileNotFoundException($"The made-from character {madeFrom} isn't in the game dump.");
        }
        Materials.TextureOwners owners;
        using (ImportTimer.Time("fit/texture owners")) owners = Materials.TextureOwners.For(studio, Sub(progress, 0.6, 0.62));
        progress?.Report((0.62, "mapping bones"));
        RigMapping map;
        FittedModel fit;
        RigFitter.Options? opt = null;
        List<string> moved = [];
        // the shape first: what the model is and where its joints must be; the bones are matched to that
        ShapeReview? shape = null; HangingParts.Found? hanging = null;
        if (rigidFit == null && !RigFitter.IsGameModel(src)) ShapeReview.DropHeapedSkeleton(src);
        if (rigidFit == null && src.Bones.Count == 0 && !src.FromN64) PropParts.Wielded(src);
        if (rigidFit == null && !RigFitter.IsGameModel(src) && !src.FromN64)
            using (ImportTimer.Time("fit/shape review"))
            {
                if (src.Bones.Count == 0) src.Warnings.AddRange(PropParts.OneExpression(src));   // spare faces and poses say nothing about the body
                shape = ShapeReview.Of(src);
            }
        if (rigidFit != null)
        {
            map = new RigMapping { SourceToTarget = new int[src.Bones.Count] };
            progress?.Report((0.70, "placing the model on the item"));
            fit = rigidFit(src, target, plain);
        }
        else if (RoundBody.Suits(target) && (!RigFitter.IsGameModel(src) || src.Bones.All(b => b.Name != "Wing_Up_1_L")))
        {
            progress?.Report((0.70, "fitting to the body and its wings"));
            fit = RoundBody.Fit(src, target, targetName, out map);
            opt = ImportFit.OwnShape(SizeRule.StandingHeight);   // its own joints, as any own-shape import
        }
        else if (RoundBody.Carries(target) && !RigFitter.IsGameModel(src) && !src.FromN64 && (src.Bones.Count == 0 || shape is { Kind: not BodyKind.Other }))
        {
            progress?.Report((0.70, "placing the figure on its body"));
            fit = RoundBody.Fit(src, target, targetName, out map, size);
            opt = ImportFit.OwnShape(size ?? SizeRule.StandingHeight);
        }
        else
        {
        // a ball with stubs: one piece with four swinging ends, whatever its file's bones are
        bool ball = shape?.Kind == BodyKind.Round && target.Bone("Arm_1_L") >= 0 && target.Bone("Leg_1_L") >= 0 && src.BoneChoice.Count == 0 && !RigFitter.IsGameModel(src) && RoundBody.AsBall(src);
        // a figure without a skeleton gets one, for a character with arms and legs to move it by
        if (src.Bones.Count == 0 && target.Bone("Arm_1_L") >= 0 && target.Bone("Leg_1_L") >= 0)
            using (ImportTimer.Time("fit/auto rig")) AutoRig.Apply(src);
        using (ImportTimer.Time("fit/bone map")) map = BoneMapper.Map(src, target, ball ? null : shape);
        // laid over the character: joints of the file that can't be right are moved to where its limbs really bend
        if (!ball && !RigFitter.IsGameModel(src) && !src.FromN64 && !src.AutoRigged)
            using (ImportTimer.Time("fit/articulation")) moved = Articulation.Read(src, map, target, shape).Correct(src, map, target);
        if (!ball) shape?.Settle(src, map, target);
        // a beast on a person's skeleton is torn in every animation: refused, whatever its joints are named
        if (shape?.Kind == BodyKind.Creature && target.Bone("Arm_1_L") >= 0) throw new ImportRefusedException(ShapeReview.CreatureRefusal, ShapeReview.CreatureHint);
        // what isn't the body's (a guitar at its feet, a basket in its hand): rides where it sits, or starts left out
        List<string> props = [];
        if (!RigFitter.IsGameModel(src) && !src.FromN64)
            using (ImportTimer.Time("fit/props"))
                props = PropParts.Settle(src, map, target, Swap.ModelSwap.IsPlayer(targetName) || targetName.StartsWith("Enemy_", StringComparison.Ordinal));
        // a band or a tail its own game hangs is hung before anything is measured or fitted
        if (!ball && !RigFitter.IsGameModel(src) && !src.FromN64)
            using (ImportTimer.Time("fit/hanging parts")) (src, hanging) = HangingParts.Settle(src, map, target, hang, gear: HangingPose.Gear(targetName));
        progress?.Report((0.70, "fitting to the game skeleton"));
        // a game character's model keeps its own size and joints (a swap); an imported file keeps its own shape when
        // asked or by default (an N64 model onto the player: the game's joints move to it, nothing stretched to fit Link,
        // one uniform scale), else it is fitted onto the game's skeleton; the round-5 reshape only when asked for
        // an N64 model's units aren't a real size, and its strides are the clips' own: both choices of the window are hip height
        if (size is SizeRule.RealHeight or SizeRule.ExactHeight && src.FromN64) size = SizeRule.HipHeight;
        opt = RigFitter.IsGameModel(src) ? null
            : keepProportions ? ImportFit.OwnShape(size ?? ImportFit.DefaultSize)
            : fitOptions ?? (n64Proportions is float np and > 0 ? ImportFit.Reshape(np)
                           : src.FromN64 && Swap.ModelSwap.IsPlayer(targetName) ? DefaultFit(src, targetName, size)
                           : n64Proportions is { } np0 ? new RigFitter.Options { MatchN64Proportions = np0 } : DefaultFit(src, targetName, size));
        using (ImportTimer.Time("fit/rig fit"))
            fit = RigFitter.Fit(src, map, target, targetName, opt, ball ? null : shape);
        if (hanging is { Hung: true }) HangingPose.LetGo(src, fit, target, hanging.Down);
        if (opt is { SnapJoints: false, KeepSourceSize: false } && Check.ShapeKept.Of(src, fit).Warning is { } changed) fit.Warnings.Add(changed);
        if (like != null && RigFitter.SizeLike(fit, src, like, target) is { } sameSize) fit.Notes.Add(sameSize);   // an outfit of that model: a hat or a hood is no other height
        fit.Warnings.AddRange(props);
        fit.Notes.AddRange(moved);
        if (target.Bone("Arm_1_L") >= 0 && !src.FromN64 && shape?.Kind == BodyKind.Round && !fit.Whole) fit.Warnings.Insert(0, RoundBody.Advice);
        }
        if (shape != null) { fit.Notes.Insert(0, shape.Summary); if (shape.Kind == BodyKind.Other && target.Bone("Arm_1_L") >= 0) fit.Warnings.Insert(0, shape.Summary); }
        bool ownShape = opt is { SnapJoints: false, KeepSourceSize: false };
        FitReport.Result? report = null;
        if (ownShape)
        {
            report = FitReport.Make(fit, target);
            if (report.Summary.Length > 0) fit.Notes.Add(report.Summary);
            fit.Warnings.AddRange(report.Warnings);
        }
        var tRepair = ImportTimer.Time("fit/weight repair");
        // stray skin weights (a vertex following a bone none of its neighbours follow) take their neighbours' weights
        // (an item's are rigid by construction: nothing to repair)
        if (!RigFitter.IsGameModel(src) && rigidFit == null)
        {
            int repaired = 0;
            foreach (var m in fit.Meshes)
            {
                var r = Mesh.WeightRepair.Repair(m);
                repaired += r.Repaired;
                if (r.Repaired > 0) fit.Notes.Add($"{m.Name}: {r.Repaired:N0} vertices had stray skin weights (a bone none of their neighbours follow); they now follow their neighbours");
            }
            if (repaired > 0) fit.Warnings.Add($"{repaired:N0} vertices had stray skin weights and were repaired (they would have pulled away from the body when animated)");
        }
        tRepair.Dispose();
        // what earlier models went wrong in, looked for in this one
        var checks = src.Checks.ToList();
        if (!RigFitter.IsGameModel(src) && rigidFit == null)
            using (ImportTimer.Time("fit/checks"))
            {
                var onIt = Check.ImportCheck.Fit(src, map, fit, target, moved); checks.AddRange(onIt);
                fit.Warnings.AddRange(onIt.Where(c => c.Text != null && c.State == Check.ImportCheck.State.Look && !fit.Warnings.Contains(c.Text)).Select(c => c.Text!));
                fit.Notes.AddRange(onIt.Where(c => c.Text != null && c.State == Check.ImportCheck.State.Fixed && !c.Name.StartsWith("elbows", StringComparison.Ordinal)).Select(c => c.Text!));
            }

        // Vertex colours in this game are shading masks (skin, face, hair), not paint. A file's own colours (Blender
        // adds plain white to everything) are dropped unless asked for, so the game's masks are used instead. Dropping
        // colours that aren't plain white is said in plain words (Write.VertexColourCheck)
        var lost = fit.Meshes.Where(m => m.Colors != null && m.Origins.TryGetValue("_c0", out var o) && o == AttributeOrigin.Source && Write.VertexColourCheck.NotWhite(m.Colors)).Select(m => m.Name).ToList();
        if (!keepFileColors && Write.VertexColourCheck.Dropped(lost) is { } droppedColours) fit.Warnings.Add(droppedColours);
        if (!keepFileColors)
            foreach (var m in fit.Meshes)
                if (m.Colors != null && m.Origins.TryGetValue("_c0", out var o) && o == AttributeOrigin.Source) { m.Colors = null; m.Origins.Remove("_c0"); }

        // Every material decision, once (src/Import/Materials): borrowed material, base colour image, transparency,
        // detail maps, colour parameters. The preview and the build only read the result.
        progress?.Report((0.76, "deciding materials"));
        var tShapes = ImportTimer.Time("fit/template shapes + game textures");
        var tplShapes = BfresBuilder.ReadShapes(plain);
        var gameTex = GameModelSource.GameTextures(studio);
        tShapes.Dispose();
        var imageCache = new System.Collections.Concurrent.ConcurrentDictionary<string, Materials.RgbaImage?>(StringComparer.Ordinal);
        IReadOnlySet<string> bending = new HashSet<string>(); IReadOnlyDictionary<string, bool>? flatNow = null;
        // is it made from her, or does it only borrow from her? (a swap is her)
        IReadOnlySet<string> ownLayout = new HashSet<string>();
        if (madePlain != null && !(RigFitter.IsGameModel(src) && string.Equals(src.File, madeFrom, StringComparison.OrdinalIgnoreCase)))
            using (ImportTimer.Time("fit/made-from layout"))
                ownLayout = Materials.MadeFromLayout.Differs(src, fit, madeMats!, (same ? tplShapes : BfresBuilder.ReadShapes(madePlain)).Where(t => t.Mesh.Lods.Count > 0).Select(t => (t.Material, t.Mesh.Mesh)).ToList());
        // read now, once: the parts take the game's second UVs below. An edit of the same character keeps the game's maps
        var shading = fileShading && (!same || ownLayout.Count > 0) ? Materials.FileShading.Read(fit.Materials, fit.Meshes) : null;
        bool cel = !same && Materials.FileShading.IsCelShaded(fit.Materials, src.File), hard = !same && (hardShadows ?? cel);
        Materials.MaterialPlan Resolve(IReadOnlyDictionary<string, bool>? flat) => Materials.MaterialResolver.Resolve(new Materials.ResolveInput
        {
            Bending = bending, HardShadows = hard, CelShaded = cel, OnHead = OnHead(target),
            Materials = fit.Materials, Parts = fit.Meshes, Target = targetMats, MadeFrom = madeMats, MadeFromName = madeFrom == null ? null : System.IO.Path.GetFileName(madeFrom).Split('.')[0],
            SameCharacter = same, OwnLayout = ownLayout,
            GameImage = n => imageCache.GetOrAdd(n, k => gameTex.Get(k) is { } d ? new Materials.RgbaImage(d.Width, d.Height, d.Rgba) : null),
            GameHas = n => studio.Vanilla?.Exists("Tex/" + n + ".bntx.zs") == true,
            IsCommon = t => owners.IsCommon(t, targetName),
            GameParts = same ? tplShapes.Where(t => t.Mesh.Lods.Count > 0).Select(t => (t.Material, t.Mesh.Mesh)).ToList() : [],
            FlatDetail = flat,
            // materials a face transplant added since carry the game's pictures, which have none of the file's shading
            PartFixes = partFixes, Shading = shading == null ? null : [.. shading, .. Enumerable.Repeat<Materials.FileShading?>(null, Math.Max(0, fit.Materials.Count - shading.Count))],
        });
        Materials.MaterialPlan materials;
        using (ImportTimer.Time("fit/material resolve")) materials = Resolve(flatNow = flatDetail);
        fit.Warnings.AddRange(materials.Warnings);

        // A part that is the made-from character's game part re-meshed (high-poly export) and still uses her own
        // texture gets her UVs back where its own point elsewhere in that texture (pale blotches on the face).
        if (madeFrom != null && !same && !RigFitter.IsGameModel(src))
        {
            progress?.Report((0.78, "checking UVs against the made-from character"));
            try { FixMadeFromUvs(studio, madeFrom, src, fit, materials); }
            catch (Exception e) { fit.Warnings.Add($"UV check against the made-from character skipped: {e.Message}"); }
        }

        // Fill what each part lacks (second UVs, colour masks, bake data) from the game parts that use the material it
        // borrows in the build, per part and before any reduction, so every later step sees complete data.
        progress?.Report((0.80, "copying the game's shading data"));
        var tFill = ImportTimer.Time("fit/attribute fill");
        var allParts = tplShapes.Where(t => t.Mesh.Lods.Count > 0).Select(t => t.Mesh.Mesh).ToList();
        int filledParts = 0; List<MeshData>? lentParts = null;
        // parts borrowing the same material search the same game parts: one search for each
        var nearByMaterial = new Dictionary<string, AttributeFill.NearestVertex>(StringComparer.Ordinal);
        // a part on a one-bone material as it came, in case it bends as built and borrows another one
        var unfilled = new Dictionary<string, MeshData>(StringComparer.Ordinal);
        for (int pi = 0; pi < fit.Meshes.Count; pi++)
        {
            if (targetMats.FirstOrDefault(t => t.Name == materials.For(pi).Borrowed)?.OneBoneOnly == true)
                (unfilled[fit.Meshes[pi].Name] = new MeshData { Name = fit.Meshes[pi].Name, Positions = fit.Meshes[pi].Positions }).CopyOptionalFrom(fit.Meshes[pi]);
            Fill(fit.Meshes[pi], materials.For(pi));
        }
        void Fill(MeshData m, Materials.ResolvedMaterial resolved)
        {
            string tmat = resolved.Borrowed;
            // a file's own picture under a material that reads it through the second UVs; a game model keeps its own sets
            bool second = !RigFitter.IsGameModel(src) && resolved.BaseFrom != Materials.BaseColourSource.Game && targetMats.FirstOrDefault(t => t.Name == tmat)?.PictureOnSecondUvs == true;
            var parts = tplShapes.Where(t => t.Material == tmat && t.Mesh.Lods.Count > 0).Select(t => t.Mesh.Mesh).ToList();
            if (parts.Count == 0) parts = LentParts(tmat);
            var r = AttributeFill.FillFromGame(m, parts, allParts, list =>
            {
                string key = ReferenceEquals(list, allParts) ? " all parts" : tmat;
                if (!nearByMaterial.TryGetValue(key, out var nv)) nearByMaterial[key] = nv = new AttributeFill.NearestVertex(list);
                return nv;
            }, second);
            if (r == null) return;
            filledParts++;
            if (r.Far > r.Filled * 0.05)
                fit.Warnings.Add($"{m.Name}: {r.Far:N0} of {r.Filled:N0} vertices are more than {AttributeFill.FarDistance * 100:F0} cm from any game part using {tmat} (up to {r.MaxDistance * 100:F0} cm); their shading masks are a rough match.");
        }
        // lent hair reads masks only hair has: from the character's own hair (one bone or not), else from the hair it is lent from.
        // (Skin and cloth have none, and the shader would read white)
        List<MeshData> LentParts(string material)
        {
            if (targetMats.FirstOrDefault(t => t.Name == material) is not { Lent: { } from, IsHairShader: true }) return [];
            if (lentParts != null) return lentParts;
            var hair = targetMats.Where(t => t.Lent == null && t.IsHairShader && Materials.MaterialResolver.RoleOf(t.Name) == Materials.MaterialResolver.Role.Hair).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
            lentParts = [.. tplShapes.Where(t => hair.Contains(t.Material) && t.Mesh.Lods.Count > 0).Select(t => t.Mesh.Mesh)];
            if (lentParts.Count == 0) lentParts = [.. BfresBuilder.ReadShapes(from.Model).Where(t => t.Material == from.Name && t.Mesh.Lods.Count > 0).Select(t => t.Mesh.Mesh)];
            return lentParts;
        }
        if (filledParts > 0) fit.Notes.Add($"{filledParts} part(s) took second UVs / colour masks / bake data from the game's own parts");
        tFill.Dispose();
        progress?.Report((0.90, "reading the game's limits"));
        var stats = VanillaScan.Scan(ResLoader.Load(plain), romfsPath, countBones: false);
        var budget = Mesh.Budget.For(stats);
        // the one size the user chooses between: as tall as the character, or the file's own
        var sizeReading = ownShape && !src.FromN64 && !RigFitter.IsGameModel(src) && opt!.Size is SizeRule.ExactHeight or SizeRule.RealHeight ? Check.SizeFit.Of(src, fit, target) : null;
        var plan = new ImportPlan
        {
            SourceFile = sourceFile, RomfsPath = romfsPath, TargetName = targetName, Source = src, Target = target, TemplatePlain = plain,
            Checks = checks, Mapping = map, Fitted = fit, Budget = budget, VanillaStats = stats,
            MadeFrom = madeFrom, TargetMaterials = targetMats, Materials = materials, KeepFileColours = keepFileColors, PlayAsColours = playAsColours,
            // the reshape's strength only when the fit snapped an N64 model and reshaped it (a rebuild then asks for it again)
            N64Proportions = opt is { SnapJoints: true, MatchN64Proportions: > 0 } && src.FromN64 && (fitOptions != null || n64Proportions is > 0) ? opt.MatchN64Proportions : opt is { SnapJoints: true } && n64Proportions is { } given ? given : null,
            OwnShape = ownShape, Size = ownShape ? opt!.Size ?? SizeRule.OotRelative : null, SizeReading = sizeReading, Hanging = hanging, FitReport = report,
            Reresolve = f => Resolve(flatNow = f), Item = item, Shape = shape,
        };
        plan.Bend = parts =>
        {
            plan.Bending = bending = parts; plan.Materials = Resolve(flatNow);
            for (int i = 0; i < fit.Meshes.Count; i++)
                if (unfilled.TryGetValue(fit.Meshes[i].Name, out var was) && was.VertexCount == fit.Meshes[i].VertexCount)
                {
                    fit.Meshes[i].Uv1 = null; fit.Meshes[i].Colors = null; fit.Meshes[i].CopyOptionalFrom(was);
                    Fill(fit.Meshes[i], plan.Materials.For(i));
                }
        };
        foreach (var h in src.HiddenInFile.Concat(src.LooseParts.Keys))   // hidden in Blender, or a prop: left out unless ticked
            if (src.Meshes.Any(m => src.ObjectOf(m.Name) == h)) plan.LeftOut.Add(h);
        // the face: her face joints in the target's face layout, then eyes/mouth that still can't follow kept still
        progress?.Report((0.95, "fitting the face to the target's expressions"));
        try { if (rigidFit == null) using (ImportTimer.Time("fit/face")) plan.Face = Face.FaceStep.Apply(studio, plan); }
        catch (Exception e) { fit.Warnings.Add($"face check skipped: {e.Message}"); }
        // and the mouth: teeth, tongue, chin and lips together, tried in the character's own face clips
        try { if (rigidFit == null) using (ImportTimer.Time("fit/mouth")) MouthFit.Apply(studio, plan); }
        catch (Exception e) { fit.Warnings.Add($"mouth check skipped: {e.Message}"); }
        // the chosen surfaces, after the steps that match parts to the game by their vertices. Turning leaves the vertices
        // as they are; a second side doubles them, which later steps match to the file by count: BuiltModel.Make adds it
        plan.PartFixes = partFixes;
        if (partFixes != null)
            for (int i = 0; i < fit.Meshes.Count; i++)
                if (partFixes.TryGetValue(fit.Meshes[i].Name, out var fix) && fix.Surface != Mesh.SurfaceMode.BothSides) fit.Meshes[i] = Mesh.SurfaceFix.Apply(fit.Meshes[i], fix.Surface);
        progress?.Report((1, "ready"));
        return plan;
    }

    /// See <see cref="Mesh.UvTransfer"/>: parts whose base colour is the made-from character's own texture.
    static void FixMadeFromUvs(Studio studio, string madeFrom, SourceModel src, FittedModel fit, Materials.MaterialPlan materials)
    {
        SourceModel? made = null;
        for (int k = 0; k < fit.Meshes.Count && k < materials.PartMaterial.Length; k++)
        {
            var r = materials.Materials[materials.PartMaterial[k]];
            if (r.BaseFrom != Materials.BaseColourSource.FileImage || r.BaseColourGameTexture == null || r.MadeFromMaterial == null) continue;
            var fm = fit.Meshes[k];
            var sm = src.Meshes.FirstOrDefault(m => m.Name == fm.Name && m.VertexCount == fm.VertexCount);
            if (sm == null) continue;
            using (ImportTimer.Time("fit/uv check: load made-from")) made ??= GameModelSource.Load(studio, madeFrom);
            // every game part painted with the same texture (Malon's upper lid is Eyelid_Down, material Mt_Face_Eyelid,
            // on the face texture), else the parts of the matched material
            bool SameTexture(MeshData m) => m.Material >= 0 && m.Material < made!.Materials.Count && made.Materials[m.Material].GameTexture == r.BaseColourGameTexture;
            var parts = made.Meshes.Where(SameTexture).ToList();
            if (parts.Count == 0) parts = made.Meshes.Where(m => m.Material >= 0 && m.Material < made.Materials.Count && made.Materials[m.Material].Name == r.MadeFromMaterial).ToList();
            Mesh.UvTransfer.Result? res;
            using (ImportTimer.Time("fit/uv check: transfer")) res = Mesh.UvTransfer.Fix(sm, parts);
            if (res is not { Applied: true }) continue;
            fm.Uv0 = sm.Uv0;
            fit.Notes.Add($"{fm.Name}: {res.Fixed:N0} of {res.Vertices:N0} vertices had UVs that miss {r.MadeFromMaterial}'s texture; took the made-from character's UVs there");
        }
    }

    /// Shared game textures that are one flat value (the common flat eye normal, say): a flat map the build can
    /// reference instead of spending one of the character's scarce texture names on it.
    static Dictionary<Materials.NeutralMap, string> FlatGameTextures(ITextureSource tex, IEnumerable<string> names)
    {
        var r = new Dictionary<Materials.NeutralMap, string>();
        foreach (var n in names.OrderBy(x => x, StringComparer.Ordinal))
        {
            var d = tex.Get(n);
            if (d == null || d.Srgb) continue;   // an sRGB grey isn't a linear 0.5
            int[] lo = [255, 255, 255], hi = [0, 0, 0];
            int step = Math.Max(1, d.Width * d.Height / 4096);
            for (int p = 0; p < d.Width * d.Height; p += step)
                for (int c = 0; c < 3; c++) { int v = d.Rgba[p * 4 + c]; lo[c] = Math.Min(lo[c], v); hi[c] = Math.Max(hi[c], v); }
            bool In(int c, int a, int b) => lo[c] >= a && hi[c] <= b;
            Materials.NeutralMap? kind = In(0, 120, 136) && In(1, 120, 136) && In(2, 240, 255) ? Materials.NeutralMap.FlatNormal
                : In(0, 250, 255) && In(1, 250, 255) && In(2, 250, 255) ? Materials.NeutralMap.White
                : In(0, 0, 5) && In(1, 0, 5) && In(2, 0, 5) ? Materials.NeutralMap.Black
                : In(0, 120, 136) && In(1, 120, 136) && In(2, 120, 136) ? Materials.NeutralMap.Grey : null;
            if (kind is { } k) r.TryAdd(k, n);
        }
        return r;
    }

    /// The joint corrections the user chose (the face step's joints are worked out again on every Prepare).
    internal static Dictionary<string, System.Numerics.Vector3> UserCorrections(ImportPlan plan)
    {
        var face = plan.Face != null ? Face.FaceFix.TargetLayoutJoints(plan.Target, Check.SwapCheck.BuildJoints(plan)) : null;
        return plan.JointOverrides.Where(kv => face == null || !face.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    static readonly System.Text.RegularExpressions.Regex FaceDetailName = new(@"Eyelash|Eyebrow|Eye_Inner|Eye_Outer|Eye_Shadow|EyeShadow|Eyelid_Down|Teeth|Tongue|lash|brow", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// Parts kept at full detail in LOD0: named face details, or any small cut-out part (alpha cards).
    static bool IsFaceDetail(MeshData m, Materials.MaterialPlan materials)
    {
        if (m.TriangleCount > 6000) return false;
        if (FaceDetailName.IsMatch(m.Name)) return true;
        return m.TriangleCount <= 3000 && m.Material >= 0 && m.Material < materials.Materials.Count && materials.Materials[m.Material].Transparency == Transparency.CutOut;
    }

    /// A part with another material index (the resolved one), sharing every array.
    static MeshData WithMaterial(MeshData m, int material)
    {
        var c = new MeshData
        {
            Name = m.Name, Material = material, Positions = m.Positions, Normals = m.Normals, Tangents = m.Tangents, Uv0 = m.Uv0, Uv1 = m.Uv1,
            Colors = m.Colors, Indices = m.Indices, BoneIndices = m.BoneIndices, Weights = m.Weights,
        };
        foreach (var (k, v) in m.Extra) c.Extra[k] = v;
        foreach (var (k, v) in m.Origins) c.Origins[k] = v;
        return c;
    }

    /// The choices a plan was made with, read back from it, with the ones only the save takes. For a plan made without
    /// an <see cref="ImportSettings"/> (the command line, an item).
    static ImportSettings Chosen(ImportPlan plan, int triangles, bool keepHead, bool gameWeights, bool physics) => new()
    {
        Target = plan.RomfsPath, MadeFrom = plan.MadeFrom, Triangles = triangles, KeepHead = keepHead, GameWeights = gameWeights, Physics = physics,
        KeepColours = plan.KeepFileColours, PlayAsColours = plan.PlayAsColours, N64Proportions = plan.N64Proportions, Size = plan.Size, Hang = plan.Hanging?.Asked,
        Bones = new Dictionary<string, string>(plan.Source.BoneChoice), Corrections = UserCorrections(plan), HandOffsets = new Dictionary<string, System.Numerics.Vector3>(plan.HandOffsets), HandTurns = new Dictionary<string, System.Numerics.Quaternion>(plan.HandTurns),
    };

    public static ImportOutput Build(Studio studio, ImportPlan plan, int triangles, string modRomfs, bool keepGameHead = false,
                                     IProgress<(double, string)>? progress = null, bool gameWeights = false, bool physics = true, OotModStudio.Import.Build.BuiltModel? built = null,
                                     Swap.FitPolicy? policy = null, bool cutscenes = true, Func<string, bool>? cutsceneFilter = null, IReadOnlyDictionary<string, TunicLook>? tunics = null) =>
        Build(studio, plan, Chosen(plan, triangles, keepGameHead, gameWeights, physics) with { Tunics = tunics ?? new Dictionary<string, TunicLook>() }, modRomfs, progress, built, policy, cutscenes, cutsceneFilter);

    /// Reduces to the settings' triangles (LOD0), builds the LOD chain like the character's own, and writes the game file,
    /// its textures and everything that goes with it into <paramref name="modRomfs"/> as one change: what it replaces is
    /// backed up, and a build that fails or is cancelled leaves the mod as it was.
    public static ImportOutput Build(Studio studio, ImportPlan plan, ImportSettings chosen, string modRomfs, IProgress<(double, string)>? progress = null,
                                     OotModStudio.Import.Build.BuiltModel? built = null, Swap.FitPolicy? policy = null, bool cutscenes = true,
                                     Func<string, bool>? cutsceneFilter = null, CancellationToken cancel = default)
    {
        using var working = MemoryTidy.Working();
        var told = progress;
        progress = CancelProgress.Over(progress, cancel);   // stops at the next step it reports; once files are written it runs to the end
        // a record that can't be read stops the build before anything is written
        if (BuildRecords.Read(BuildRecords.PathFor(modRomfs)) is { Unreadable: true } unreadable) throw new Workspace.LibraryFileUnreadableException(unreadable);
        // an own-shape import onto the player: its cutscene re-fit (all of Link's cutscene archives by default)
        var swapOptions = new Swap.ModelSwap.ImportSwapOptions { Cutscenes = cutscenes, CutsceneFilter = cutsceneFilter };
        // 0-3) the model itself (Finish): nothing is written yet
        var f = Finish(studio, plan, chosen, modRomfs, progress, built, policy, swapOptions);
        int triangles = f.Triangles;
        chosen = chosen with { Triangles = triangles };
        built = f.Built;
        var (lods, skelReport, result, outfits) = (f.Lods, f.Skeleton, f.Result, f.Outfits);
        var (clothMade, clothPack, noPack, clothRel, clothBytes) = (f.Cloth, f.ClothPack, f.NoClothPack, f.ClothRel, f.ClothBytes);
        var (asSwap, modelRel, modelRoot, modelPlain, packRel, packPlain) = (f.AsSwap, f.ModelRel, f.ModelRoot, f.ModelPlain, f.PackRel, f.PackPlain);
        var (finishedOthers, finished, asPlayerSwap, turnedByHand, clipsChecked) = (f.Others, f.Player, f.PlayerSwap, f.TurnedByHand, f.Clips);
        var (physicsNotes, physicsWarnings, nameNotes) = (f.Notes, f.Warnings, f.NameNotes);
        var beside = new List<Action>();   // what is kept beside romfs, written with the files (a build that stops keeps none of it)
        byte[]? InMod(string p) => ModFile(studio, modRomfs, p);
        byte[]? InGame(string p) => GameFile(studio, p);
        var swapFiles = new List<(string Rel, byte[] Plain)>();        // the animation set copies, their skeletons, the cutscenes
        List<string> cutArchives = []; string? cutKey = null, cutHash = null;   // the cutscene re-fit's key; the kept files' hash
        // the fix steps made are kept beside the mod
        if (finished != null && f.Adjust is { } adjust)
        {
            var done = finished; var adjustProblem = f.AdjustProblem;
            if (done.Clips is { } clips && (clips.Steps.Any() || adjust.Steps.Count > 0) && adjustProblem == null)
                beside.Add(() => { if (!Fit.ImportAdjust.SaveSteps(modelRoot, plan.RomfsPath, clips.Steps.ToList(), out var saveProblem)) physicsWarnings.Add($"clip fixes: the steps couldn't be kept beside the mod ({saveProblem}); a rebuild makes them again the same way"); });
        }
        if (Swap.ModelSwap.IsPlayer(plan.TargetName))
        {
            if (asPlayerSwap != null)
            {
                var leaveOut = Swap.EquipmentOffsets.TurnHeld.Where(b => finished!.Turns.ContainsKey(b) || turnedByHand.Contains(b)).Concat(built.OwnStill ?? []).Distinct().Order(StringComparer.Ordinal).ToList();
                // the cutscene re-fit (+30 s for Link's 96 archives) is skipped when everything it is made from is what
                // the previous build of this model had and its files are still there as written (CutsceneKey)
                cutArchives = Swap.ModelSwap.ImportCutscenes(studio, asPlayerSwap);
                if (cutArchives.Count > 0)
                {
                    cutKey = Swap.ModelSwap.CutsceneKey(studio, cutArchives, modelPlain, asPlayerSwap.Options.CutsceneSize, plan.HandTurns);
                    cutHash = KeptCutscenes(modelRoot, modRomfs, plan.RomfsPath, cutKey, cutArchives);
                }
                using (ImportTimer.Time("build/player swap: animation sets + cutscenes"))
                    swapFiles.AddRange(Swap.ModelSwap.ImportFiles(studio, asPlayerSwap, modelPlain, leaveOut, Sub(progress, 0.72, 0.84), keepCutscenes: cutHash != null, turns: plan.HandTurns));
                physicsNotes.AddRange(asPlayerSwap.Notes);
                physicsWarnings.AddRange(asPlayerSwap.Warnings);
                if (Swap.MaskSeat.For(plan.TargetName))
                    using (ImportTimer.Time("build/masks on the model's own head"))
                    {
                        Swap.EquipmentOffsets.Point? at = Swap.EquipmentOffsets.Points(modelRoot, asPlayerSwap.Fmdb).TryGetValue(Swap.EquipmentFit.FaceBone, out var fp) ? fp : null;
                        finishedOthers.AddRange(Swap.MaskSeat.Make(studio, PreviewModelLoader.Load(modelPlain, plan.TargetName), at, Swap.MaskSeat.TheUsers(modelRoot, plan.TargetName), physicsNotes, physicsWarnings, cancel));
                    }
            }
            if (finished is { } done)
            {
                physicsNotes.AddRange(done.BodyNotes());
                physicsNotes.AddRange(done.Notes);
                physicsWarnings.AddRange(done.Warnings);
                if (done.Sizes is { } sized && asPlayerSwap != null) beside.Add(() =>
                {
                    try { Swap.EquipmentOffsets.SaveSizes(modelRoot, asPlayerSwap.Fmdb, sized); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { physicsWarnings.Add($"equipment size: the sizes couldn't be kept in the mod ({e.Message}); the Size sliders show 100 %"); }
                });
                // B6: the hair's own ranges are kept beside the mod, as every other path keeps them; the cloth is made again
                // from the made-from character by every build, so it counts as a plan's own copy (a rebuild starts afresh)
                if (done.Kept is { } kept && clothRel != null && f.FinishCloth) beside.Add(() =>
                {
                    try { Swap.PlayerFinish.Keep(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(modRomfs).TrimEnd('\\', '/'))!, kept); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { physicsWarnings.Add($"hair over the equipment: the hair's own ranges couldn't be kept in the mod ({e.Message}); a later fit starts from the ranges in the file"); }
                });
            }
        }

        else if (!RigFitter.IsGameModel(plan.Source))
        {
            // another character (Zelda, Ganondorf...): its own sets and every cutscene made for it fitted to the model
            // offline, as the player's are (the game plays their clips with the old skeleton's bone lengths)
            using (ImportTimer.Time("build/character: animation sets + cutscenes"))
            {
                var npc = Swap.NpcAnimBake.Make(studio, modelRel, modelPlain, swapOptions.Cutscenes, Sub(progress, 0.72, 0.84),
                                                packOf: PackSoFar, turns: plan.HandTurns, still: built.OwnStill, ownFace: plan.Source.Bones.All(b => b.Name != "Face_Root"));
                // a pack an earlier build of this mod left names that build's cloth
                byte[]? PackSoFar(string p) => (p.Equals(packRel, StringComparison.OrdinalIgnoreCase) ? packPlain : null) ?? finishedOthers.FirstOrDefault(o => o.Rel.Equals(p, StringComparison.OrdinalIgnoreCase)).Plain
                    ?? (InMod(p) is { } left ? clothPack == null && InGame(p) is { } game ? OotModStudio.Import.Physics.ClothPack.WithGameCloth(left, game, plan.TargetName) : left : InGame(p));
                swapFiles.AddRange(npc.Files);
                foreach (var (p, b) in npc.Packs)
                    if (p.Equals(packRel, StringComparison.OrdinalIgnoreCase)) packPlain = b; else swapFiles.Add((p, b));
                physicsNotes.AddRange(npc.Notes);
                physicsWarnings.AddRange(npc.Warnings);
            }
        }

        // the animations changed by hand since the last build stay (swapped, imported, joints edited)
        (PreviewModel, List<PreviewModel>)? keptFor = null;
        (PreviewModel, List<PreviewModel>)? KeptFor() => keptFor ??= (PreviewModelLoader.Load(modelPlain),
            [.. new[] { InMod(modelRel), InGame(plan.RomfsPath) }.OfType<byte[]>().Select(b => PreviewModelLoader.Load(b))]);
        for (int i = 0; i < swapFiles.Count; i++)
            swapFiles[i] = (swapFiles[i].Rel, Anim.PlayedSets.KeepChanged(modelRoot, swapFiles[i].Rel, swapFiles[i].Plain, InMod, physicsNotes, KeptFor));

        // 4) into the mod, compressed with the game's dictionary
        progress?.Report((0.85, "compressing"));
        // every file's bytes are made first (the model check runs meanwhile), then all of them are written as one change
        // (ModWrites.WriteAll): a build that fails or is cancelled leaves the mod as it was
        var into = new Mods.ModTarget(System.IO.Path.GetFileName(modelRoot), modelRoot);
        string modelFile = into.FileFor(modelRel);
        var files = new List<(string Rel, Task<byte[]> Bytes)>();
        string Add(string rel, Task<byte[]> bytes)
        {
            files.RemoveAll(f => f.Rel.Equals(rel, StringComparison.OrdinalIgnoreCase));   // the later one counts
            files.Add((rel, bytes));
            return into.FileFor(rel);
        }
        var tZs = ImportTimer.Time("build/compress (model + textures, parallel)");
        // as many at once as the PC has cores to spare: a player's build has over a hundred files
        using var packing = new SemaphoreSlim(Workspace.Throttle.Cpu);
        Task<byte[]> Pack(byte[] plain, string rel) => Task.Run(async () =>
        {
            await packing.WaitAsync(cancel);
            try { return studio.Game.Compress(plain, rel); } finally { packing.Release(); }
        }, cancel);
        Add(modelRel, Pack(modelPlain, modelRel));
        var output = new ImportOutput { ModelFile = modelFile, Clips = clipsChecked };
        if (finished != null) { foreach (var (k, v) in finished.Moves) output.AttachMoves[k] = v; foreach (var (k, v) in finished.Turns) output.AttachTurns[k] = v; }
        // the built file against what is known to break a model in game (it should come out clean: say so when not)
        using (ImportTimer.Time("build/model health check"))
            foreach (var h in ModelHealth.Check(modelPlain, plan.TemplatePlain).Where(h => h.Severity != Mods.SwapSeverity.Info))
                physicsWarnings.Add("model check: " + h.Text);
        foreach (var (rel, plainTex) in result.Textures) output.TextureFiles.Add(Add(rel, Pack(plainTex, rel)));
        tZs.Dispose();
        var keptFiles = new List<string>();   // files of the previous build that are this one's too
        if (clothMade is { } cloth)
        {
            // her cloth file under the target's name (raw .bphcl, as the game ships them); the previous copy is backed up
            output.ClothFile = Add(cloth.RomfsPath, Task.FromResult(clothBytes ?? cloth.Bphcl));   // raw, as its name says (never compressed)
            if (!built.OwnMoves) physicsNotes.Add($"physics: her cloth file installed as {cloth.RomfsPath}{(cloth.Renamed > 0 ? $" ({cloth.Renamed} of her bones renamed ..._MF where {plan.TargetName} uses the name)" : "")}");
            physicsWarnings.AddRange(cloth.Warnings);
            if (skelReport.Smooth > 281) physicsWarnings.Add($"physics: the model uses {skelReport.Smooth} skinning matrices, more than any game model checked (about 281); if the game shows it broken, build with the physics transplant off.");
            // the actor pack names the cloth meshes the game simulates: without hers listed, her hair stays solid
            if (clothPack != null)
            {
                physicsNotes.AddRange(clothPack.Notes);
                physicsWarnings.AddRange(clothPack.Warnings);
            }
            else if (!built.OwnMoves) physicsWarnings.Add($"physics: {plan.TargetName}'s actor pack still lists his own cloth meshes ({noPack}); her hair and cloth may not move in game.");
        }
        // the player's pack once, as every step left it (the cloth list, the hair's shapes, the tunics' G_Body)
        if (packPlain != null)
        {
            string pf = Add(packRel, Pack(packPlain, packRel));
            if (finishedOthers.Count > 0) output.TunicFiles.Add(pf);
        }
        foreach (var (rel, plainFile) in finishedOthers) output.TunicFiles.Add(Add(rel, Pack(plainFile, rel)));
        foreach (var (rel, plainFile) in swapFiles) output.AnimationFiles.Add(Add(rel, Pack(plainFile, rel)));
        List<(string RomfsPath, byte[] Bytes)> ready;
        using (ImportTimer.Time("build/compress every file"))
        {
            try { Task.WhenAll(files.Select(f => f.Bytes)).GetAwaiter().GetResult(); } catch (OperationCanceledException) { cancel.ThrowIfCancellationRequested(); throw; }
            ready = files.Select(f => (f.Rel, f.Bytes.Result)).ToList();
        }
        var cutWritten = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        if (cutKey != null) foreach (var (rel, b) in ready) if (cutArchives.Contains(rel)) cutWritten[rel] = b;
        // the kept cutscene files are this build's too (the record lists them; nothing removes them)
        if (cutHash != null)
            foreach (var rel in cutArchives)
            {
                string file = System.IO.Path.Combine(modRomfs, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
                output.AnimationFiles.Add(file);
                keptFiles.Add(file);
            }
        else if (cutKey != null) cutHash = cutWritten.Count == cutArchives.Count ? HashOf(cutWritten.Values) : null;
        output.Notes.AddRange(physicsNotes);
        var settings = chosen.ToRecord(plan, built.GameWeights);
        settings.Model = asSwap ? modelRel : null;
        if (Swap.MaskSeat.For(plan.TargetName)) settings.Masks = Swap.MaskSeat.Record(ready);
        settings.CutsceneKey = cutHash != null ? cutKey : null; settings.CutsceneHash = cutHash;
        // what the fit did, where the import screen and the command line print a build's notes
        output.Notes.AddRange(plan.Fitted.Notes.Where(n => n.StartsWith("size:", StringComparison.Ordinal) || n.StartsWith("mouth: ", StringComparison.Ordinal) || n.StartsWith("fit report", StringComparison.Ordinal) || n.StartsWith("N64 model reshaped", StringComparison.Ordinal)));
        output.Notes.AddRange(plan.Materials.Notes);
        if (plan.LeftOut.Count > 0) output.Notes.Add($"left out: {string.Join(", ", plan.LeftOut.OrderBy(x => x, StringComparer.Ordinal))}");
        cancel.ThrowIfCancellationRequested();
        progress = told;
        progress?.Report((0.95, "writing into the mod"));
        using (ImportTimer.Time("build/write + record + previous build"))
        {
            Action? outfitsBack = null;
            // the files, the records beside them and the outfits' copies: all of it, or the mod as it was
            try
            {
                Mods.ModWrites.AsOne(into, [Fit.ImportAdjust.FileName, Swap.HairFitStore.FileName, System.IO.Path.GetFileName(BuildRecords.PathFor(modRomfs))], () =>
                {
                    if (chosen.Tunics.Count > 0) settings.Tunics = Outfits.Keep(chosen.Tunics.Where(t => outfits.ContainsKey(t.Key)).ToDictionary(), modelRoot, out outfitsBack);   // the mod has their files for a rebuild
                    var writes = Mods.ModWrites.WriteAll(into, ready);
                    foreach (var keep in beside) keep();
                    output.Removed.AddRange(ReplacePreviousBuild(modRomfs, plan, writes.Select(w => w.File).Concat(keptFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), settings));
                    return true;
                });
            }
            catch { outfitsBack?.Invoke(); throw; }
        }
        output.Warnings.AddRange(physicsWarnings);
        output.Warnings.AddRange(plan.Fitted.Warnings);
        output.Notes.AddRange(nameNotes);
        output.Warnings.AddRange(result.Warnings);
        output.Notes.AddRange(result.Notes);   // per new texture: the use it was written as, how its mips were made (ColourPipeline)
        output.Triangles = lods.Sum(l => l.Lods.Count > 0 ? l.Lods[0].Length / 3 : 0);
        output.Lods = lods.Count > 0 ? lods.Max(l => l.Lods.Count) : 0;
        var tRestbl = ImportTimer.Time("build/RESTBL size + budget check");
        try { output.RequiredRestbl = studio.Game.RequiredSize(modelRel, modelPlain); } catch { output.RequiredRestbl = VanillaLimits.EstimateRestbl(modelPlain.Length); }
        output.Issues.AddRange(Mesh.Budget.Check(plan.Budget, lods, plan.VanillaStats, output.RequiredRestbl));
        tRestbl.Dispose();
        progress?.Report((1, "done"));
        return output;
    }

    /// Everything a build decides about the model itself, up to the final file's bytes, its textures, cloth and pack.
    /// Writes nothing to the mod (only reads it). <see cref="Build(Studio, ImportPlan, ImportSettings, string, IProgress{ValueTuple{double, string}}?, OotModStudio.Import.Build.BuiltModel?, Swap.FitPolicy?, bool, Func{string, bool}?, CancellationToken)"/>
    /// and the finished preview both run this, so a new step that changes the model belongs here.
    internal static FinishedModel Finish(Studio studio, ImportPlan plan, ImportSettings chosen, string modRomfs, IProgress<(double, string)>? progress = null,
                                         OotModStudio.Import.Build.BuiltModel? built = null, Swap.FitPolicy? policy = null, Swap.ModelSwap.ImportSwapOptions? swapOptions = null)
    {
        using var working = MemoryTidy.Working();   // the finished preview runs this on its own
        int triangles = chosen.Triangles > 0 ? chosen.Triangles : plan.Tiers.FirstOrDefault().Triangles is > 0 and var t ? t : plan.Budget.RecommendedTriangles;
        bool keepGameHead = chosen.KeepHead, gameWeights = chosen.GameWeights ?? LooksLikeGameEdit(plan), physics = chosen.Physics;
        chosen = chosen with { Triangles = triangles };
        swapOptions ??= new Swap.ModelSwap.ImportSwapOptions { Cutscenes = false };
        // 0) the built model (GLOSSARY): the skeleton and weights the game file gets - the same result the preview and the
        // checks showed (the import screen passes its own; the CLI and Mods-tab Rebuild make it here)
        progress?.Report((0.01, "building the skeleton and skin weights"));
        using (ImportTimer.Time("build/built model")) built ??= OotModStudio.Import.Build.BuiltModel.Make(studio, plan, physics, gameWeights);
        if (built.OwnMoves) swapOptions = swapOptions with { Strands = [.. built.OwnBones] };
        var physicsNotes = new List<string>(built.Notes);
        var physicsWarnings = new List<string>(built.Warnings);
        var nameNotes = new List<string>();
        var (req, lods, skelReport, planMaterials) = Request(studio, plan, built, triangles, keepGameHead, physicsNotes, nameNotes, progress);

        // the outfits picked for the Goron and Zora tunics, each a model of its own
        var outfits = new Dictionary<string, Swap.ImportTunics.Outfit>(StringComparer.Ordinal);
        if (plan.TargetName == "Player_Adult" && chosen.Tunics.Count > 0)
            using (ImportTimer.Time("build/outfits")) outfits = DressTunics(studio, plan, chosen, System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(modRomfs).TrimEnd('\\', '/'))!, physicsWarnings, progress);
        progress?.Report((0.70, "writing the game model"));
        BuildResult result;
        try
        {
            using (ImportTimer.Time("build/bfres writer (incl. textures)")) result = new BfresBuilder().Build(req);
            // the written file is looked at as the game reads it: fewer triangles can open a part that was whole before
            if (!RigFitter.IsGameModel(plan.Source))
                using (ImportTimer.Time("build/surfaces of the written file"))
                {
                    var ours = req.Meshes.Take(lods.Count).Select(l => l.Mesh).ToList();
                    MeshData? Part(string shape) => ours.FirstOrDefault(m => shape == m.Name) ?? ours.Where(m => shape.StartsWith(m.Name, StringComparison.Ordinal)).MaxBy(m => m.Name.Length);
                    bool Free(string shape) => Part(shape) is { } m && !plan.Materials.Materials[m.Material].UseGameMaterial && !plan.Chosen(plan.Materials.Materials[m.Material].Parts);
                    var lost = Mesh.OpenSurfaces.Lost(result.Bfres, plan.TargetName, Free);
                    var mend = lost.Where(l => l.Helps).Select(l => l.Lost.Part).Distinct().ToList();
                    if (mend.Count > 0)
                    {
                        // triangles, at every level: a material keeps the settings the game's shaders were made for
                        int[] Levels() => [.. Enumerable.Range(0, lods.Max(l => l.Lods.Count)).Select(k => lods.Sum(l => l.Lods.Count == 0 ? 0 : l.Lods[Math.Min(k, l.Lods.Count - 1)].Length / 3))];
                        var added = new List<string>();
                        foreach (var g in mend.GroupBy(p => ours.IndexOf(Part(p)!)))
                            if (Mesh.SurfaceFix.AddBacks(lods[g.Key]) is { } closed) { req.Meshes[g.Key] = lods[g.Key] = closed; added.AddRange(g); }
                        if (added.Count > 0) result = new BfresBuilder().Build(req);
                        if (added.Count > 0) physicsNotes.Add($"surfaces: a second side added in the written model on {string.Join(", ", added)}; triangles by level now {string.Join(" / ", Levels().Select(n => n.ToString("N0")))}");
                        lost = Mesh.OpenSurfaces.Lost(result.Bfres, plan.TargetName, Free);
                    }
                    // far away a coat over its lining may stay open: both sides would show the lining through it from near
                    var left = lost.GroupBy(l => l.Lost.Part).Select(g => g.First().Lost).ToList();
                    if (left.Count > 0) (left.Any(l => l.Level == 0) ? physicsWarnings : physicsNotes).Add($"surfaces: small pieces are missing from some sides of {string.Join(", ", left)}; \"Both sides\" for the part in the import's Parts list draws them");
                }
        }
        finally { if (plan.Materials.Materials.Count > planMaterials) plan.Materials.Materials.RemoveRange(planMaterials, plan.Materials.Materials.Count - planMaterials); }

        // 3) an import onto the player is finished as a swap's model is (Swap.PlayerFinish, the one module for every
        // path: the attach points fitted to the model, the Goron / Zora tunics and G_Body, the body fit, the long hair
        // over the equipment from the cloth just transplanted, the shapes listed in the pack), before anything is written
        var tCloth = ImportTimer.Time("build/player finish + cloth + pack");
        // moving hair of its own: the equipment feature decides how it meets the stowed pieces, unless it is switched off
        if (built.Hair != null) built.Hair.GearToFeature = (policy ?? Swap.FitPolicy.From(studio.Config)).HairOverEquipment;
        var movingHair = built.Hair is { GearToFeature: true } moving ? moving.HairMeshes.ToHashSet(StringComparer.Ordinal) : null;
        bool finishCloth = !built.OwnMoves || movingHair != null;
        var clothMade = built.WriteCloth();
        string? clothRel = clothMade?.RomfsPath;
        string noPack = "";
        var clothPack = clothMade != null ? built.WriteClothPack(studio, out noPack) : null;
        byte[]? InMod(string p) => ModFile(studio, modRomfs, p);
        byte[]? InGame(string p) => GameFile(studio, p);
        // an import that keeps its own skeleton onto the player is written like a player swap (design decision 2): the
        // model under its own name, the player's and the inventory player's packs pointing at it and at renamed,
        // retargeted copies of the player's animation sets (Swap.ModelSwap.ImportAsSwap), so no clip pulls the model's
        // joints to Link's lengths; the cutscene clips re-fitted onto it offline
        bool asSwap = plan.WritesAsSwap;
        string modelRel = asSwap ? Swap.ModelSwap.ImportModelPath(plan.TargetName) : plan.RomfsPath;
        string modelRoot = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(modRomfs).TrimEnd('\\', '/'))!;
        byte[] bfres = result.Bfres;
        if (plan.HandTurns.Count > 0 && !plan.ClipsBaked)
        {
            // the game's own animations play on this build, so the hand turns go into the model's shape at rest
            var own = PreviewModelLoader.Load(bfres, plan.TargetName);
            var turns = new Preview.Render.JointOffsets();
            foreach (var (name, turn) in plan.HandTurns) if (own.Bone(name) is var b and >= 0) turns.Turn(b, turn, null);
            var said = new List<string>();
            if (!turns.IsEmpty) bfres = JointModelBake.Bake(bfres, own, turns, said) ?? bfres;
            physicsNotes.AddRange(said.Select(n => "joints turned by hand: " + n));
        }
        byte[] modelPlain = asSwap ? Swap.BfresNames.Rename(bfres, $"{plan.TargetName}.{Swap.ModelSwap.ImportFmdb(plan.TargetName)}", Swap.ModelSwap.ImportFmdb(plan.TargetName)) : bfres;
        byte[]? clothBytes = clothMade?.Bphcl;
        string packRel = clothPack?.PackRomfsPath ?? Mods.ResourcePaths.ActorPack(plan.TargetName);
        byte[]? packPlain = clothPack?.PlainPack;
        var finishedOthers = new List<(string Rel, byte[] Plain)>();   // the tunic files (models, textures, packs)
        Swap.PlayerFinish.Outcome? finished = null;
        IReadOnlyCollection<string> turnedByHand = [];
        Fit.ImportAdjust.Record? adjustMade = null; string? adjustWhy = null;
        Fit.ClipStep.Checked? clipsChecked = null;   // the clip check's list (Fit.ClipStep), for the import screen
        Swap.ModelSwap.ImportSwap? asPlayerSwap = null;
        if (Swap.ModelSwap.IsPlayer(plan.TargetName))
        {
            var extra = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            if (asSwap)
            {
                using (ImportTimer.Time("build/player swap: packs"))
                    asPlayerSwap = Swap.ModelSwap.PlanImport(studio, plan.TargetName, modelRoot, modelPlain, packPlain ?? InMod(packRel) ?? InGame(packRel), swapOptions);
                packPlain = asPlayerSwap.Packs.GetValueOrDefault(packRel) ?? packPlain;
                foreach (var (p, b) in asPlayerSwap.Packs) if (!p.Equals(packRel, StringComparison.OrdinalIgnoreCase)) extra[p] = b;
            }
            // the mod's kept adjustments (Fit.ImportAdjust: steps removed, fixes approved, clips ignored), replayed
            var adjust = Fit.ImportAdjust.For(modelRoot, plan.RomfsPath, out var adjustProblem);
            if (adjustProblem != null) physicsWarnings.Add($"clip fixes: {Fit.ImportAdjust.FileName} couldn't be read ({adjustProblem}); the automatic fixes are made as for a new import");
            adjustMade = adjust; adjustWhy = adjustProblem;
            var done = FinishPlayer(plan, req, modelRel, modelPlain, finishCloth ? clothRel : null, finishCloth ? clothBytes : null, packPlain ?? InMod(packRel) ?? InGame(packRel), p => InMod(p) ?? InGame(p), InGame, policy ?? Swap.FitPolicy.From(studio.Config), extra, adjust, outfits, movingHair,
                asSwap ? Swap.EquipmentOffsets.LoadSizes(modelRoot, Swap.ModelSwap.ImportFmdb(plan.TargetName)) : null, built.OwnMoves ? [.. built.OwnBones] : null);
            finished = done;
            clipsChecked = done.Clips;
            modelPlain = done.Final(modelRel) ?? modelPlain;
            // the import's own eyes kept off the game's eye-look controllers (after the finish: the mask fit reads Eyeball_L/R)
            if (!RigFitter.IsGameModel(plan.Source) && Swap.NpcAnimBake.EyesOffLookControl(modelPlain) is { } eyesOff)
            { modelPlain = eyesOff; physicsNotes.Add("eyes: the model's eyeball bones (Eyeball_Q/W) and the eyelid helpers its own lids hang under (Ph_Eyelid_*_Q/W) renamed, so the game's eye-look control and lid helpers don't turn its own eyes and lids"); }
            if (clothRel != null && finishCloth) clothBytes = done.Final(clothRel);
            if (clothPack != null || asSwap || done.Produced.Contains(packRel, StringComparer.OrdinalIgnoreCase)) packPlain = done.Final(packRel);
            foreach (var p in done.Produced.Where(p => !p.Equals(modelRel, StringComparison.OrdinalIgnoreCase) && !p.Equals(clothRel, StringComparison.OrdinalIgnoreCase) && !p.Equals(packRel, StringComparison.OrdinalIgnoreCase)))
                finishedOthers.Add((p, done.Final(p)!));
            // the inventory player's pack as this build made it, when the finish didn't change it again
            foreach (var p in extra.Keys.Where(p => !done.Produced.Contains(p, StringComparer.OrdinalIgnoreCase)))
                finishedOthers.Add((p, done.Final(p)!));
            if (asPlayerSwap != null)
                // a turned attach point's tracks are left out of the set copies (its turn holds in game)
                (modelPlain, turnedByHand) = Swap.ImportEquipment.OnRebuild(modelPlain, modelRoot, asPlayerSwap.Fmdb);
        }

        else if (!RigFitter.IsGameModel(plan.Source))
        {
            foreach (var other in built.LentToOthers) finishedOthers.Add((other.PackRomfsPath, other.PlainPack));
            // another character: its eyes are kept off the game's eye-look control too
            if (Swap.NpcAnimBake.EyesOffLookControl(modelPlain) is { } eyesOff)
            { modelPlain = eyesOff; physicsNotes.Add("eyes: the model's eyeball bones (Eyeball_Q/W) and the eyelid helpers its own lids hang under (Ph_Eyelid_*_Q/W) renamed, so the game's eye-look control and lid helpers don't turn its own eyes and lids"); }
        }
        tCloth.Dispose();
        return new FinishedModel
        {
            Triangles = triangles, Built = built, Lods = lods, Skeleton = skelReport, Result = result, Outfits = outfits, Cloth = clothMade, ClothPack = clothPack, NoClothPack = noPack,
            ClothRel = clothRel, ClothBytes = clothBytes, FinishCloth = finishCloth, AsSwap = asSwap, ModelRel = modelRel, ModelRoot = modelRoot, ModelPlain = modelPlain, PackRel = packRel, PackPlain = packPlain,
            Others = finishedOthers, Player = finished, PlayerSwap = asPlayerSwap, TurnedByHand = turnedByHand, Clips = clipsChecked, Adjust = adjustMade, AdjustProblem = adjustWhy,
            Notes = physicsNotes, Warnings = physicsWarnings, NameNotes = nameNotes,
        };
    }

    static byte[]? ModFile(Studio studio, string modRomfs, string p)
    {
        string f = System.IO.Path.Combine(modRomfs, p.Replace('/', System.IO.Path.DirectorySeparatorChar));
        if (!File.Exists(f)) return null;
        var raw = File.ReadAllBytes(f);
        return Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, p) : raw;
    }

    static byte[]? GameFile(Studio studio, string p) => studio.Vanilla?.Read(p) is { } raw ? studio.Game.Decompress(raw, p) : null;

    /// The outfits picked for the tunics (<see cref="ImportSettings.Tunics"/>) as game models: each file read, fitted like the
    /// model itself at its size, and written with pictures of its own. One that can't be read is a warning, and its tunic
    /// shows the model itself.
    static Dictionary<string, Swap.ImportTunics.Outfit> DressTunics(Studio studio, ImportPlan plan, ImportSettings chosen, string modRoot, List<string> warnings, IProgress<(double, string)>? progress)
    {
        var res = new Dictionary<string, Swap.ImportTunics.Outfit>(StringComparer.Ordinal);
        var made = new Dictionary<TunicLook, Swap.ImportTunics.Outfit>();
        foreach (var (tunic, look) in chosen.Tunics.Where(t => Outfits.Tunics.Contains(t.Key)).OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            string name = look.File.Length == 0 ? look.Colours ?? "the model itself" : System.IO.Path.GetFileName(look.File) + (look.Colours != null ? $", {look.Colours}" : "");
            try
            {
                progress?.Report((0.66, $"the {tunic} tunic's outfit ({name})"));
                if (!made.TryGetValue(look, out var outfit))
                {
                    var (p, built) = Dress(studio, plan, chosen, look, modRoot);
                    var said = new List<string>();
                    int triangles = look.File.Length == 0 ? chosen.TrianglesFor(plan) : Math.Min(chosen.Triangles, Math.Max(1, p.SourceTriangles));
                    var (req, _, _, own) = Request(studio, p, built, triangles, chosen.KeepHead, said, said, null, $"{plan.TargetName}_{tunic}");
                    var r = new BfresBuilder().Build(req);
                    if (p.Materials.Materials.Count > own) p.Materials.Materials.RemoveRange(own, p.Materials.Materials.Count - own);
                    var bfres = RigFitter.IsGameModel(p.Source) ? r.Bfres : Swap.NpcAnimBake.EyesOffLookControl(r.Bfres) ?? r.Bfres;
                    made[look] = outfit = new(tunic, name, bfres, r.Textures);
                    warnings.AddRange(p.Source.Warnings.Concat(p.Fitted.Warnings).Concat(r.Warnings).Distinct().Where(w => !plan.Source.Warnings.Contains(w) && !plan.Fitted.Warnings.Contains(w)).Take(4).Select(w => $"{tunic} tunic: {w}"));
                }
                res[tunic] = outfit;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or NotSupportedException or ArgumentException or UnauthorizedAccessException)
            { warnings.Add($"{tunic} tunic: {name} couldn't be used ({e.Message}); it shows the model itself"); }
        }
        return res;
    }

    /// An outfit fitted as the model it belongs to is: the same settings and size, its own bones, parts and materials.
    public static (ImportPlan Plan, OotModStudio.Import.Build.BuiltModel Built) Dress(Studio studio, ImportPlan plan, ImportSettings chosen, TunicLook look, string modRoot, IProgress<(double, string)>? progress = null)
    {
        var whole = Outfits.In(look, modRoot, plan.Source.File);
        var src = Outfits.Read(whole);
        // joints moved by hand are moved on the same skeleton only; a bone picked is one the file has
        var has = src.Bones.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        bool same = look.File.Length == 0 || plan.Source.Bones.Count > 0 && plan.Source.Bones.Count(b => has.Contains(b.Name)) >= 0.8f * plan.Source.Bones.Count;
        var none = new Dictionary<string, System.Numerics.Vector3>();
        var s = chosen with
        {
            Size = plan.Size ?? chosen.Size, Bones = chosen.Bones.Where(b => has.Contains(b.Value)).ToDictionary(StringComparer.Ordinal),
            PartFixes = look.File.Length == 0 ? chosen.PartFixes : new Dictionary<string, Mesh.PartFix>(),
            Corrections = look.File.Length == 0 ? chosen.Corrections : none, HandOffsets = same ? chosen.HandOffsets : none, HandTurns = same ? chosen.HandTurns : new Dictionary<string, System.Numerics.Quaternion>(),
        };
        var p = Prepare(studio, src, whole.File, s, progress, plan.OwnShape && !src.FromN64, like: plan);
        return (p, OotModStudio.Import.Build.BuiltModel.Make(studio, p, chosen.Physics, chosen.GameWeights ?? LooksLikeGameEdit(p)));
    }

    /// Takes out the parts with nothing to draw (every triangle a line or a point): the game's file can't hold an empty
    /// part, and one of them made the whole import fail.
    internal static void LeaveOutEmpty(List<MeshData> meshes, List<string> notes)
    {
        foreach (var m in meshes.Where(m => m.TriangleCount == 0)) notes.Add($"{m.Name}: left out, it has no surface to draw");
        meshes.RemoveAll(m => m.TriangleCount == 0);
    }

    /// A built model as the game file's writer takes it: its parts reduced to <paramref name="triangles"/> with their LODs,
    /// the game's own parts that stay, and every texture under a name (of its own with <paramref name="textureLabel"/>:
    /// a tunic's outfit, written beside the model). Materials added for kept game parts are the plan's after
    /// PlanMaterials: the caller takes them off again.
    static (BuildRequest Req, List<LodMesh> Lods, SkeletonWriter.Report Skeleton, int PlanMaterials) Request(Studio studio, ImportPlan plan, OotModStudio.Import.Build.BuiltModel built,
        int triangles, bool keepGameHead, List<string> physicsNotes, List<string> nameNotes, IProgress<(double, string)>? progress, string? textureLabel = null)
    {
        IReadOnlyList<MeshData> parts = built.Parts;

        // 1) meshes the game can index (16-bit per LOD range), then reduce + LODs
        progress?.Report((0.02, "preparing meshes"));
        // each part carries its resolved material's index from here on (split and LOD steps keep it)
        // keeping the game's head: the file's own face parts (face skin, eyes, brows, lashes, eyelids, teeth) give way to
        // the game's; its hair stays (the game's hair shapes are dropped instead, see below)
        // (the parts' bone indices are the built skeleton's: with physics it has the made-from's cloth bones after the
        // target's own, so the target's skeleton alone is too short for them)
        var headBone = built.Skeleton.Bone("Head");
        bool FileHeadPart(MeshData m, int i) => keepGameHead && headBone >= 0 && !IsHair(m.Name, plan.Materials.For(i).Borrowed) && MostlyUnder(built.Skeleton, m, headBone);
        var tPrep = ImportTimer.Time("build/clean + split");
        // wide trousers are reduced by the weights the file gave them: a jacket in one part with them would lose other corners than without
        var trousers = built.Trousers;
        var meshes = parts.Select((m, i) => (m, i)).Where(x => plan.Included(x.m) && !FileHeadPart(x.m, x.i)).Select(x => WithMaterial(trousers?.Firm(x.m) ?? x.m, plan.Materials.PartMaterial[x.i]))
                                       .SelectMany(m => MeshReducer.Split(MeshReducer.Clean(m))).ToList();
        LeaveOutEmpty(meshes, nameNotes);
        tPrep.Dispose();
        int target = Math.Min(triangles, meshes.Sum(m => m.TriangleCount));
        // distant levels reduced only as far as the target's own (a low-poly model keeps its triangles: Budget.LodRatios)
        var ratios = Mesh.Budget.LodRatios(plan.VanillaStats, target);
        var onHead = OnHead(built.Skeleton);
        var (body, hair, details, figure) = Grouped(meshes, plan.Materials, onHead, target);
        int detailTris = figure.Details, rest = Math.Max(1, target - detailTris);
        var due = Mesh.Budget.Share(plan.Budget, figure, target);
        int hairTarget = hair.Count == 0 ? 0 : Math.Clamp(due.Hair, 1, Math.Max(1, rest - 1));
        int bodyTarget = Math.Max(1, rest - hairTarget);
        var tReduce = ImportTimer.Time("build/reduce + LODs");
        // the distant levels may move the surface by a share of the whole figure's size, and an error on the head (the face:
        // nose, mouth, eyes) counts more there than one on the clothes, also when the figure is one mesh; hair is left out
        var plain = new ReduceOptions { FigureSize = MeshReducer.Diagonal(meshes) };
        // a skirt that goes with the legs changes its weights all over, and evenly: no joint to keep corners for, and its lining lost others than the cloth
        if (built.LegSkirt is { } skirt) plain.Bends = (m, v) => skirt.Contains(m.Positions[v]) ? 0 : 1;
        var faceFirst = plain.With(x => x.Importance = (m, v) => HeadShare(m, v, onHead) > 0.5f ? HeadCounts : 1);
        // the three groups are reduced independently (nothing shared): at the same time, kept in body, hair, details order
        var hairLods = hair.Count > 0 ? Task.Run(() => MeshReducer.BuildModelLods(hair, hairTarget, ratios, plain)) : null;
        var detailLods = details.Count > 0 ? Task.Run(() => MeshReducer.BuildModelLods(details, detailTris, ratios, faceFirst)) : null;
        // a face's skin also keeps the edges of its lips and nostrils: the inside lies a hair's breadth behind the outside there,
        // by distance alone nothing is lost when they are joined, and the inside shows through in shreds
        // a surface that is there twice is reduced once
        var twins = Mesh.Twins.Of(body); var whole = body; int twice = body.Where((_, i) => twins[i] >= 0).Sum(m => m.TriangleCount);
        if (twice > 0)
        {
            body = [.. body.Where((_, i) => twins[i] < 0)];
            bodyTarget = Math.Max(1, bodyTarget - (int)((long)twice * Math.Max(0, bodyTarget - due.Head) / Math.Max(1, figure.Rest)));
        }
        var skin = body.Select(m => plan.Materials.Materials.ElementAtOrDefault(m.Material)?.Borrowed is { } b && Materials.MaterialResolver.RoleOf(b) is Materials.MaterialResolver.Role.Skin or Materials.MaterialResolver.Role.Face).ToArray();
        // what the head wears counts as much (a headband that loses more than the forehead lets it through); lash cards and
        // the inside of the mouth give way
        var worn = body.Select(m => plan.Materials.Materials.ElementAtOrDefault(m.Material) is { Transparency: Transparency.Solid } r && !FaceDetailName.IsMatch(r.Name)
                                    && Materials.MaterialResolver.RoleOf(r.Name) is not (Materials.MaterialResolver.Role.Mouth or Materials.MaterialResolver.Role.Teeth)).ToArray();
        var bodyFirst = faceFirst.With(x => { x.Head = (m, t) => HeadTriangle(m, t, onHead); x.HeadTriangles = due.Head; if (skin.Contains(true)) x.Rims = (m, v, of) => (skin[of] || worn[of]) && HeadShare(m, v, onHead) > 0.5f ? (FaceCounts, skin[of] ? FaceTurns : 0) : (1, 0); });
        var lods = MeshReducer.BuildModelLods(body, bodyTarget, ratios, bodyFirst, new SyncProgress<double>(f => progress?.Report((0.05 + 0.6 * f, $"reducing to {target:N0} triangles + {ratios.Length - 1} LODs"))));
        // a hem's rim outlives the row beside it, and its corners shaded whole panels
        if (!RigFitter.IsGameModel(plan.Source) && Mesh.TurnedNormals.Mend(body, lods, (m, v) => HeadShare(m, v, onHead) > 0.5f) is > 0 and var turned) nameNotes.Add($"shading: {turned:N0} corners of the reduced levels look where their surface does again");
        if (twice > 0) (lods, body) = (Mesh.Twins.Back(whole, twins, lods), whole);
        if (hairLods != null) lods.AddRange(hairLods.GetAwaiter().GetResult());
        if (detailLods != null) lods.AddRange(detailLods.GetAwaiter().GetResult());
        trousers?.Soften(lods.Select(l => l.Mesh).Concat(body).Concat(hair).Concat(details));
        tReduce.Dispose();
        // each layer of clothes lost other corners: a lower one that now comes through the upper is pressed back
        if (!RigFitter.IsGameModel(plan.Source))
            using (ImportTimer.Time("build/layers kept in order"))
            {
                List<MeshData> all = [.. body, .. hair, .. details];
                string? Of(int i) => plan.Materials.Materials[all[i].Material].Borrowed;
                bool Strands(int i) => i >= body.Count && i < body.Count + hair.Count || IsHair(all[i].Name, Of(i));
                // clothes only: skin, hair and all a face has stay as they are (hair on cards often goes by a lash's material)
                bool Cloth(int i) => i < body.Count && !Strands(i) && (Of(i) is not { } of || Materials.MaterialResolver.RoleOf(of) is Materials.MaterialResolver.Role.None or Materials.MaterialResolver.Role.Cloth
                                         or Materials.MaterialResolver.Role.Leather or Materials.MaterialResolver.Role.Metal);
                var (crossed, still) = Mesh.LayerOrder.Keep(all, lods, Strands, i => !Cloth(i), Mesh.LayerOrder.Bent(built.Skeleton));
                if (crossed.Count > 0) nameNotes.Add($"layers: {crossed.Select(c => c.Part).Distinct().Count()} part(s) came through the cloth over them ({crossed.MaxBy(c => c.Share)}) and were pressed back" + (still.Count > 0 ? $"; left: {still.MaxBy(c => c.Share)}" : ""));
            }
        int At(IEnumerable<LodMesh> of, int k) => of.Sum(l => l.Lods.Count == 0 ? 0 : l.Lods[Math.Min(k, l.Lods.Count - 1)].Length / 3);
        int headNow = lods.Take(body.Count).Sum(l => Enumerable.Range(0, l.Lods.Count == 0 ? 0 : l.Lods[0].Length / 3).Count(t => HeadTriangle(l.Mesh, t, onHead)));
        nameNotes.Add($"triangles by level: {string.Join(" / ", Enumerable.Range(0, ratios.Length).Select(k => At(lods, k).ToString("N0")))}; at full detail the head has {headNow:N0} of its {figure.Head:N0}, hair {At(lods.Skip(body.Count).Take(hair.Count), 0):N0} of {figure.Hair:N0}, face details {detailTris:N0}, the rest {At(lods.Take(body.Count), 0) - headNow:N0} of {figure.Rest:N0}");

        // 2) which game parts go: everything, or everything but the head (face, eyes, teeth) when asked to keep it
        var tTpl = ImportTimer.Time("build/skeleton template + shapes");
        var template = built.WriteTemplate(out var skelReport);
        physicsNotes.Add($"skeleton: {skelReport}");
        var req = new BuildRequest { TemplateBfres = template, RomfsPath = plan.RomfsPath };
        var head = plan.Target.Bone("Head");
        var tplShapes = BfresBuilder.ReadShapes(plan.TemplatePlain);
        tTpl.Dispose();
        foreach (var s in tplShapes)
        {
            bool isHead = keepGameHead && head >= 0 && !IsHair(s.Name, s.Material) && MostlyUnder(plan.Target, s.Mesh.Mesh, head);
            if (!isHead) req.DropTemplateShapes.Add(s.Name);
        }
        // (second UVs, colour masks and bake data were filled per part in Prepare; weights are the built model's)
        req.Meshes.AddRange(lods);
        req.Materials = plan.Materials;
        foreach (var m in plan.TargetMaterials) if (m.Lent is { } from) req.Lent[m.Name] = from;
        // kept game parts whose 8-bit rigid bone indices couldn't take the added skinning slots (e.g. the game's eyes
        // kept with "Keep the game's head" on a physics swap): written again by the writer, which uses wide indices,
        // with their own game material unchanged (the extra materials are removed from the plan after the build)
        int planMaterials = plan.Materials.Materials.Count;
        foreach (var s in tplShapes.Where(s => skelReport.RigidOverflow.Contains(s.ShapeIndex) && !req.DropTemplateShapes.Contains(s.Name) && s.Mesh.Lods.Count > 0))
        {
            int mi = plan.Materials.Materials.FindIndex(planMaterials, r => r.UseGameMaterial && r.Borrowed == s.Material);
            if (mi < 0)
            {
                mi = plan.Materials.Materials.Count;
                plan.Materials.Materials.Add(new Materials.ResolvedMaterial { Name = s.Material, Borrowed = s.Material, BaseColour = Materials.RgbaImage.Solid(128, 128, 128), UseGameMaterial = true, BaseFrom = Materials.BaseColourSource.Game });
            }
            req.DropTemplateShapes.Add(s.Name);
            s.Mesh.Mesh.Name = s.Name;
            s.Mesh.Mesh.Material = mi;
            req.Meshes.Add(s.Mesh);
            physicsNotes.Add($"kept game part {s.Name}: written again with wide bone indices (its 8-bit ones couldn't take the added skinning slots)");
        }
        // a Moblin's spear, a Stalfos's sword and shield: the old character's weapon stays, in the new model's hand
        if (plan.Item == null && !Swap.ModelSwap.IsPlayer(plan.TargetName)) Swap.HeldWeapon.Onto(req, plan.TemplatePlain, physicsNotes);
        if (studio.Vanilla is { } van)
        {
            // texture names (Q9): the target's own names no other game model uses and nothing unchanged still references
            progress?.Report((0.69, "choosing texture names"));
            var tNames = ImportTimer.Time("build/texture names");
            var owners = Materials.TextureOwners.For(studio);
            const string pre = "Tex/", suf = ".bntx.zs";
            var gameTex = van.Paths.Where(p => p.StartsWith(pre, StringComparison.Ordinal) && p.EndsWith(suf, StringComparison.Ordinal))
                                   .Select(p => p[pre.Length..^suf.Length]).ToHashSet(StringComparer.Ordinal);
            // (a lent material's pictures are another character's: never written over)
            var ownMats = plan.TargetMaterials.Where(m => m.Lent == null).ToList();
            var targetRefs = new HashSet<string>(ownMats.SelectMany(m => m.Slots.Select(s => s.Texture)), StringComparer.Ordinal);
            var stillUsed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in tplShapes.Where(s => !req.DropTemplateShapes.Contains(s.Name)))
                if (plan.TargetMaterials.FirstOrDefault(m => m.Name == s.Material) is { } km) stillUsed.UnionWith(km.Slots.Select(x => x.Texture));
            foreach (var r in plan.Materials.Materials.Where(r => r.UseGameMaterial))
                if (plan.TargetMaterials.FirstOrDefault(m => m.Name == r.Borrowed) is { } gm) stillUsed.UnionWith(gm.Slots.Select(x => x.Texture));
            // candidates: the names its materials reference, then its other textures in the game files that nothing references
            var candidates = ownMats.SelectMany(m => m.Slots.Select(s => s.Texture))
                .Concat(gameTex.Where(t => t.Contains(plan.TargetName, StringComparison.Ordinal) && owners.UsersOf(t).Count == 0).OrderBy(t => t, StringComparer.Ordinal));
            // an outfit's pictures go under names of their own: the model beside it has the character's
            var pool = new Materials.TextureNamePool(textureLabel == null ? candidates : [], gameTex.Contains, owners, plan.RomfsPath, stillUsed, textureLabel ?? plan.TargetName);
            var tFlat = ImportTimer.Time("build/flat game textures");
            var neutral = FlatGameTextures(GameModelSource.GameTextures(studio), targetRefs.Where(t => owners.IsCommon(t, plan.TargetName) && gameTex.Contains(t)));
            tFlat.Dispose();
            req.TextureWrites.AddRange(Materials.TextureNaming.Assign(plan.Materials, plan.TargetMaterials, pool, targetRefs, nameNotes, n => neutral.GetValueOrDefault(n)));
            tNames.Dispose();
            req.ReadGameTexture = n => van.Read(pre + n + suf) is { } raw ? studio.Game.Decompress(raw, pre + n + suf) : null;
        }
        else throw new InvalidOperationException("Set the game dump in Settings first.");
        return (req, lods, skelReport, planMaterials);
    }

    /// The previous build's re-fitted cutscene files can be kept: its record (for <paramref name="target"/>) has the same
    /// <paramref name="key"/>, lists every archive, and the files are there with the hash it recorded. Returns that hash,
    /// else null (re-fit them).
    static string? KeptCutscenes(string modRoot, string modRomfs, string target, string key, IReadOnlyList<string> archives)
    {
        try
        {
            if (!BuildRecords.ForMod(modRoot).TryGetValue(target, out var e) || e.Build is not { CutsceneKey: { } k, CutsceneHash: { } hash } || k != key) return null;
            var files = new List<byte[]>();
            foreach (var rel in archives.Order(StringComparer.Ordinal))
            {
                if (!e.Files.Contains(rel, StringComparer.OrdinalIgnoreCase)) return null;
                string f = System.IO.Path.Combine(modRomfs, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
                if (!File.Exists(f)) return null;
                files.Add(File.ReadAllBytes(f));
            }
            return HashOf(files) == hash ? hash : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    internal static string HashOf(IEnumerable<byte[]> files)
    {
        using var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var f in files) { h.AppendData(BitConverter.GetBytes(f.Length)); h.AppendData(f); }
        return Convert.ToHexString(h.GetHashAndReset());
    }

    /// A build replaces the previous build for the same character completely: files that build wrote (recorded in
    /// &lt;mod&gt;/.imports.json with how it was made) and this one didn't are backed up and removed. Builds from before
    /// the record existed are recognised by the texture names they used (Tex/Mt_ImpN_&lt;Character&gt;_Alb).
    static List<string> ReplacePreviousBuild(string modRomfs, ImportPlan plan, IReadOnlyList<string> written, BuildSettings settings)
    {
        string Rel(string full) => System.IO.Path.GetRelativePath(modRomfs, full).Replace('\\', '/');
        var legacy = new List<string>();
        string texDir = System.IO.Path.Combine(modRomfs, "Tex");
        if (Directory.Exists(texDir))
            foreach (var f in Directory.EnumerateFiles(texDir, $"Mt_Imp*_{plan.TargetName}_Alb.bntx.zs")) legacy.Add(Rel(f));
        // a mask somebody changed after the previous build moved it isn't that build's any more
        string root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(modRomfs).TrimEnd('\\', '/'))!;
        var masks = Swap.MaskSeat.For(plan.TargetName) ? Swap.MaskSeat.TheUsers(root, plan.TargetName) : null;
        return BuildRecords.Replace(modRomfs, plan.RomfsPath, written.Select(Rel).ToList(), settings, legacy, masks == null ? null : rel => Swap.MaskSeat.Worn([rel]).Count > 0 && masks(rel));
    }

    /// The 3D import's adapter of <see cref="Swap.PlayerFinish"/>: the model just built (Link's placement), the cloth
    /// just transplanted (null: none) and the player's pack as the build leaves it in; the steps are the module's, in
    /// its order. Its equipment step fits the model's attach points (an import keeps Link's skeleton and placement
    /// otherwise: the Bunny Hood floated over an N64 head, the ocarina sat off the hand: IMP-ATTACH); for the adult
    /// player the tunic step makes the Goron / Zora tunics (<see cref="Swap.ImportTunics"/>: IMP-TUNIC); the body fit
    /// (IMP-PLAYERFIT) and the hair follow. The cloth is made again from the made-from character by every build, so it
    /// counts as a plan's own copy.
    /// An own-shape import (written like a player swap) comes with its model under its own name (<paramref name="modelPath"/>)
    /// and the inventory player's pack in <paramref name="extra"/> (so the tunic step's G_Body lands on it).
    static Swap.PlayerFinish.Outcome FinishPlayer(ImportPlan plan, BuildRequest req, string modelPath, byte[] modelBytes, string? clothPath, byte[]? clothBytes, byte[]? pack,
                                                  Func<string, byte[]?> current, Func<string, byte[]?> game, Swap.FitPolicy policy, IReadOnlyDictionary<string, byte[]>? extra = null, Fit.ImportAdjust.Record? adjust = null,
                                                  IReadOnlyDictionary<string, Swap.ImportTunics.Outfit>? outfits = null, IReadOnlySet<string>? hairMeshes = null,
                                                  Swap.EquipmentOffsets.SizeSet? sizes = null, IReadOnlyCollection<string>? loose = null)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [modelPath] = modelBytes };
        if (clothPath != null && clothBytes != null) files[clothPath] = clothBytes;
        foreach (var (p, b) in extra ?? new Dictionary<string, byte[]>()) files.TryAdd(p, b);
        string? ownModel = modelPath.Equals(plan.RomfsPath, StringComparison.OrdinalIgnoreCase) ? null : modelPath;
        Func<byte[], Func<string, byte[]?>, Swap.ImportTunics.Output>? tunics = null;
        if (plan.TargetName == "Player_Adult")
            tunics = (model, read) =>
            {
                try
                {
                    var mod = Source.N64.PlayAsMod.Read(plan.Source.File);
                    var (_, goron, zora) = Source.N64.PlayAsMod.Tunics(mod, plan.PlayAsColours);
                    // the writer again, with the outfit's base colour textures under the tunic's names (the same meshes and LODs)
                    (byte[], IReadOnlyDictionary<string, byte[]>) Rebuild(IReadOnlyDictionary<string, string> renames, List<Materials.TextureWrite> writes)
                    {
                        var slots = plan.Materials.Materials.SelectMany(r => r.Slots).Where(s => s.TextureName != null && renames.ContainsKey(s.TextureName)).Select(s => (S: s, Old: s.TextureName!)).ToList();
                        var keep = req.TextureWrites.ToList();
                        try
                        {
                            foreach (var (s, old) in slots) s.TextureName = renames[old];
                            req.TextureWrites.Clear(); req.TextureWrites.AddRange(writes);
                            var again = new BfresBuilder().Build(req);
                            return (again.Bfres, again.Textures);
                        }
                        finally
                        {
                            foreach (var (s, old) in slots) s.TextureName = old;
                            req.TextureWrites.Clear(); req.TextureWrites.AddRange(keep);
                        }
                    }
                    return Swap.ImportTunics.Make(plan, model, read, Swap.ImportTunics.N64Variants(plan), (goron, zora), Rebuild, ownModel, outfits);
                }
                catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or InvalidOperationException or NullReferenceException or KeyNotFoundException)
                {
                    var none = new Swap.ImportTunics.Output();
                    none.Warnings.Add($"Goron / Zora tunics: not written ({e.Message}); the game's tunic models draw over the imported body");
                    return none;
                }
            };
        return Swap.PlayerFinish.Run(new Swap.PlayerFinish.Inputs
        {
            Player = plan.TargetName,
            Character = new Swap.PlayerFit.Character(modelPath, [], clothPath == null || hairMeshes != null ? [] : [clothPath]),
            Files = files,
            Hair = clothPath == null ? null : new Swap.PlayerFinish.HairCloth(clothPath, Swap.PlayerFinish.ClothOrigin.PlanCopy, Meshes: hairMeshes),
            Pack = pack,
            Placement = new Swap.PlayerFinish.Placement { FitEquipment = true, Sizes = sizes, Loose = loose },
            Tunics = tunics, Current = current, Game = game, Policy = policy, Adjust = adjust,
        });
    }

    /// True when the source is an edit of the game's own model for this character (same bone names, same size):
    /// then its skin weights should match the game's, because the game's cloth/hair physics drives those bones.
    public static bool LooksLikeGameEdit(ImportPlan p) =>
        p.Mapping.BodyCoverage >= 0.99f && MathF.Abs(p.Fitted.Scale - 1) < 0.03f &&
        p.Mapping.Matches.Count(m => m.TargetName != null && m.SourceName == m.TargetName) >= p.Target.Bones.Count * 0.8;

    /// Hair (a mesh or material named Hair: Mt_Hair, Mt_HairLong, Mt_Hairs) - not part of "the head" the game keeps.
    internal static bool IsHair(string name, string? material) =>
        name.Contains("Hair", StringComparison.OrdinalIgnoreCase) || (material?.Contains("Hair", StringComparison.OrdinalIgnoreCase) ?? false);

    /// How many times an error on the head counts at the distant levels: at 1 a face of a few hundred triangles caved in at the far ones.
    const float HeadCounts = 2;
    /// <see cref="ReduceOptions.Rims"/> on a head: how much more an error counts there (tried 1, 10 and 50: the skin stops gaining at 10).
    const float FaceCounts = 10;
    /// The same, for a turn of the skin: tried 0.1 to 16 on three faces at 12,000 triangles for the head;
    /// only at 16 were the lips whole and the nostrils' rims closed on all three.
    const float FaceTurns = 16;

    /// Bone <paramref name="b"/> is <paramref name="ancestor"/> or hangs from it.
    static bool Under(PreviewModel m, int b, int ancestor)
    {
        for (; b >= 0 && b < m.Bones.Count; b = m.Bones[b].Parent) if (b == ancestor) return true;
        return false;
    }

    /// How much of a vertex's skin weight lies on the marked bones.
    static float HeadShare(MeshData m, int v, bool[] marked)
    {
        const int K = MeshData.MaxInfluences; float on = 0;
        for (int i = v * K; i < (v + 1) * K && i < m.Weights.Length && i < m.BoneIndices.Length; i++) if (m.BoneIndices[i] is var b && b >= 0 && b < marked.Length && marked[b]) on += m.Weights[i];
        return on;
    }

    /// The bones of the head: Head and all that hangs from it.
    static bool[] OnHead(PreviewModel m) { int head = m.Bone("Head"); return m.Bones.Select((_, b) => head >= 0 && Under(m, b, head)).ToArray(); }

    /// At least half of a triangle's skin weight lies on the head.
    static bool HeadTriangle(MeshData m, int t, bool[] onHead) =>
        HeadShare(m, (int)m.Indices[t * 3], onHead) + HeadShare(m, (int)m.Indices[t * 3 + 1], onHead) + HeadShare(m, (int)m.Indices[t * 3 + 2], onHead) >= 1.5f;

    /// A model's parts by how they are reduced to <paramref name="target"/> triangles, and what each group has.
    /// Small face details (lashes, brows, eyes, teeth) keep every triangle in LOD0: they are thin alpha cards, and reducing
    /// them thins lashes and brows out; the rest of the model is reduced to the remaining budget.
    /// Hair gets its own detail levels too: reduced with the body, a body that hardly reduces (a dense imported body) made
    /// every distant level take the whole shortfall from the hair, which folded into a few sheets and vanished a few metres
    /// away (Malon's hair kept 6% at LOD1).
    static (List<MeshData> Body, List<MeshData> Hair, List<MeshData> Details, FigureParts Figure) Grouped(IReadOnlyList<MeshData> meshes, Materials.MaterialPlan materials, bool[] onHead, int target)
    {
        var details = meshes.Where(m => IsFaceDetail(m, materials)).ToList();
        if (details.Sum(m => m.TriangleCount) >= target / 2) details.Clear();
        var hair = meshes.Where(m => !details.Contains(m) && IsHair(m.Name, materials.Materials.ElementAtOrDefault(m.Material)?.Borrowed)).ToList();
        var body = meshes.Where(m => !details.Contains(m) && !hair.Contains(m)).ToList();
        if (body.Count == 0) { body = hair; hair = []; }
        int Head(List<MeshData> of) => of.Sum(m => Enumerable.Range(0, m.TriangleCount).Count(t => HeadTriangle(m, t, onHead)));
        int head = Head(body);
        return (body, hair, details, new(details.Sum(m => m.TriangleCount), Head(details), head, hair.Sum(m => m.TriangleCount), body.Sum(m => m.TriangleCount) - head) { LeastRest = materials.Materials.Any(m => m.HolesApart) ? Budget.DenseRest : 0 });
    }

    /// What a plan's triangles are for, read before the build: the presets' numbers come from it.
    /// Cards the build draws once count once (which of the two stays makes no difference to the number).
    internal static FigureParts Figure(ImportPlan plan) =>
        Grouped([.. BackCopies.Of(plan, plan.Target).Parts.Select((m, i) => (m, i)).Where(x => plan.Included(x.m)).Select(x => WithMaterial(x.m, plan.Materials.PartMaterial.ElementAtOrDefault(x.i)))],
                plan.Materials, OnHead(plan.Target), plan.Budget.RecommendedTriangles).Figure;

    static bool MostlyUnder(PreviewModel m, MeshData mesh, int ancestor)
    {
        int under = 0, total = 0;
        const int K = MeshData.MaxInfluences;
        for (int v = 0; v < mesh.VertexCount; v += 7)
        {
            int best = -1; float bw = 0;
            for (int k = 0; k < K && v * K + k < mesh.Weights.Length; k++) if (mesh.Weights[v * K + k] > bw) { bw = mesh.Weights[v * K + k]; best = mesh.BoneIndices[v * K + k]; }
            if (best < 0 || best >= m.Bones.Count) continue;
            total++;
            for (int b = best; b >= 0 && b < m.Bones.Count; b = m.Bones[b].Parent) if (b == ancestor) { under++; break; }
        }
        return total > 0 && under > total * 0.8;
    }

    static IProgress<(double, string)>? Sub(IProgress<(double, string)>? p, double a, double b) =>
        p == null ? null : new SyncProgress<(double, string)>(x => p.Report((a + (b - a) * x.Item1, x.Item2)));
}
