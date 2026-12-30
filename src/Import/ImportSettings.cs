using System.Numerics;
using System.Text.Json;

namespace OotModStudio.Import;

/// What a changed choice makes out of date: nothing (the save reads it), the built skeleton and weights with the checks,
/// or the whole fit.
public enum Redo { Nothing, Skeleton, Fit }

/// How one import is made: every choice, in one place. The import window changes it, the fit and the save read it, the
/// mod's build record keeps it (<see cref="ToRecord"/>), and reopening the file or Rebuild starts from it again
/// (<see cref="FromRecord"/>). A new option is added here and in those two methods; ImportSettingsTests fails for one
/// that isn't kept.
public sealed record ImportSettings
{
    /// The character it replaces (its model's romfs path).
    public required string Target { get; init; }
    /// The made-from character's model; null = made from scratch.
    public string? MadeFrom { get; init; }
    /// Triangles at full detail; 0 = the game-like preset.
    public int Triangles { get; init; }
    /// The quality preset picked (<see cref="ImportPlan.Tiers"/>): it counts anew on another character or file. Null: <see cref="Triangles"/> as it is.
    public string? Quality { get; init; }

    /// The triangles these settings ask for on <paramref name="plan"/>.
    public int TrianglesFor(ImportPlan plan)
    {
        var tiers = plan.Tiers;
        if (Quality != null && tiers.FirstOrDefault(t => t.Name == Quality) is { Name: not null } tier) return tier.Triangles;
        if (Triangles > 0) return Math.Min(Triangles, Math.Max(1, plan.SourceTriangles));
        return tiers.FirstOrDefault().Triangles is > 0 and var first ? first : plan.Budget.RecommendedTriangles;
    }
    public bool KeepHead { get; init; }
    /// Null: follows the file (<see cref="ImportPipeline.LooksLikeGameEdit"/>).
    public bool? GameWeights { get; init; }
    public bool KeepColours { get; init; }
    public bool PlayAsColours { get; init; }
    public float? N64Proportions { get; init; }
    /// What an own-shape fit's one scale matches; null: <see cref="Rig.ImportFit.DefaultSize"/>.
    public Rig.SizeRule? Size { get; init; }
    /// The user set the size's switch themselves: only then a new import of the same file starts with it (<see cref="SizeAgain"/>).
    public bool SizeChosen { get; init; }
    /// Bands and tails that stand straight out (<see cref="Rig.HangingParts"/>): true hung down, false as in the file; null: hung where that is sure.
    public bool? Hang { get; init; }
    /// The model's own skirt or dress stays stiff, though it could move (<see cref="Physics.SkirtCloth"/>).
    public bool SkirtStill { get; init; }
    /// The ink lines, folds and roughness beside the file's colours are used (<see cref="Materials.FileShading"/>).
    public bool FileShading { get; init; } = true;
    /// Light turns to shade at a hard edge. Null: follows the file (<see cref="Materials.FileShading.IsCelShaded"/>).
    public bool? HardShadows { get; init; }
    /// The made-from character's cloth physics comes along.
    public bool Physics { get; init; } = true;
    /// Link's voice is replaced with the made-from character's.
    public bool Voice { get; init; } = true;
    /// Same-character edits: the per-part "flat detail maps" switches.
    public IReadOnlyDictionary<string, bool> FlatDetail { get; init; } = new Dictionary<string, bool>();
    /// Surface, transparency and borrowed material chosen for single parts (fitted mesh name); a part without one is automatic.
    public IReadOnlyDictionary<string, Mesh.PartFix> PartFixes { get; init; } = new Dictionary<string, Mesh.PartFix>();
    /// The user's ticks in the Parts list; a part without one follows the file (hidden ones start left out).
    public IReadOnlyDictionary<string, bool> Parts { get; init; } = new Dictionary<string, bool>();
    /// Bones the user picked for body parts: game bone → the file's bone.
    public IReadOnlyDictionary<string, string> Bones { get; init; } = new Dictionary<string, string>();
    /// Joints "Try to correct" placed (model space, by game bone).
    public IReadOnlyDictionary<string, Vector3> Corrections { get; init; } = new Dictionary<string, Vector3>();
    /// Joints dragged by hand: offsets from the fitted joint in the file's units.
    public IReadOnlyDictionary<string, Vector3> HandOffsets { get; init; } = new Dictionary<string, Vector3>();

    /// What a tunic shows instead of the model itself ("Goron", "Zora"; <see cref="Outfits"/>): an import onto the adult player.
    public IReadOnlyDictionary<string, TunicLook> Tunics { get; init; } = new Dictionary<string, TunicLook>();

    /// Joints turned by hand, about their own axes (by game bone).
    public IReadOnlyDictionary<string, Quaternion> HandTurns { get; init; } = new Dictionary<string, Quaternion>();

    /// The corrections are places on one fit's skeleton: they hold for another fit only when that one places the joints the same way.
    public bool SameJoints(ImportSettings o) =>
        Target == o.Target && N64Proportions == o.N64Proportions && Size == o.Size && PlayAsColours == o.PlayAsColours && MadeFrom == o.MadeFrom
        && Bones.Count == o.Bones.Count && Bones.All(kv => o.Bones.TryGetValue(kv.Key, out var v) && v == kv.Value);

    static bool Same<T>(IReadOnlyDictionary<string, T> a, IReadOnlyDictionary<string, T> b) => a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && EqualityComparer<T>.Default.Equals(v, kv.Value));

    /// What has to be made again to go from <paramref name="a"/> to <paramref name="b"/>: the one rule for it, so no choice
    /// can leave the preview or the checks behind.
    public static Redo Needed(ImportSettings a, ImportSettings b) =>
        a.Target != b.Target || a.MadeFrom != b.MadeFrom || a.KeepColours != b.KeepColours || a.PlayAsColours != b.PlayAsColours
        || a.N64Proportions != b.N64Proportions || a.Size != b.Size || a.Hang != b.Hang || a.SkirtStill != b.SkirtStill || a.FileShading != b.FileShading || a.HardShadows != b.HardShadows || !Same(a.Bones, b.Bones) || !Same(a.FlatDetail, b.FlatDetail) || !Same(a.PartFixes, b.PartFixes) ? Redo.Fit
        : a.GameWeights != b.GameWeights || a.Physics != b.Physics || !Same(a.Parts, b.Parts) || !Same(a.Corrections, b.Corrections) || !Same(a.HandOffsets, b.HandOffsets) || !Same(a.HandTurns, b.HandTurns) ? Redo.Skeleton
        : Redo.Nothing;

    /// Puts the choices that change a fitted plan on it: the parts left out, the corrections and the joints moved by hand.
    public void ApplyTo(ImportPlan plan)
    {
        ApplyParts(plan); plan.SkirtStill = SkirtStill;
        foreach (var (bone, pos) in Corrections) plan.JointOverrides[bone] = pos;
        ImportSession.PlaceHandJoints(plan, HandOffsets, HandTurns);
    }

    internal void ApplyParts(ImportPlan plan)
    {
        plan.LeftOut.Clear();
        foreach (var (obj, _, hidden) in plan.Parts)
            if (!(Parts.TryGetValue(obj, out bool inc) ? inc : !hidden)) plan.LeftOut.Add(obj);
    }

    // ------------------------------------------------------------------ the build record

    static Dictionary<string, float[]>? Points(IReadOnlyDictionary<string, Vector3> d) =>
        d.Count > 0 ? d.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.X, kv.Value.Y, kv.Value.Z }) : null;
    static Dictionary<string, Vector3> Points(Dictionary<string, float[]>? d) =>
        d == null ? [] : d.Where(kv => kv.Value is { Length: 3 }).ToDictionary(kv => kv.Key, kv => new Vector3(kv.Value[0], kv.Value[1], kv.Value[2]), StringComparer.Ordinal);

    static Dictionary<string, float[]>? Turns(IReadOnlyDictionary<string, Quaternion> d) =>
        d.Count > 0 ? d.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.X, kv.Value.Y, kv.Value.Z, kv.Value.W }) : null;
    static Dictionary<string, Quaternion> Turns(Dictionary<string, float[]>? d) =>
        d == null ? [] : d.Where(kv => kv.Value is { Length: 4 }).ToDictionary(kv => kv.Key, kv => new Quaternion(kv.Value[0], kv.Value[1], kv.Value[2], kv.Value[3]), StringComparer.Ordinal);

    /// The joints a recorded build has turned by hand.
    public static IReadOnlyDictionary<string, Quaternion> HandTurnsOf(BuildSettings? s) => Turns(s?.HandJointTurns);

    /// The record of a build made with these settings. What the fit settled itself (the size it matched, whether the
    /// game's weights were used, the parts left out) is taken from the plan and the built model.
    public BuildSettings ToRecord(ImportPlan plan, bool gameWeights) => new()
    {
        Importer = ImportPipeline.ImporterVersion,
        Source = plan.Item != null ? plan.SourceFile : plan.Source.File,   // the file read (a mod's source copy), or a game model's romfs path; an item: the file given
        MadeFrom = MadeFrom, Nothing = MadeFrom == null, Triangles = Triangles, Quality = Quality, KeepHead = KeepHead,
        GameWeights = gameWeights, WeightsFollowFile = GameWeights == null ? true : null,
        KeepColours = KeepColours, PlayAsColours = PlayAsColours ? true : null, N64Proportions = plan.N64Proportions,
        FlatDetail = plan.Materials.SameCharacter ? plan.Materials.DetailSwitches.ToDictionary(kv => kv.Key, kv => kv.Value.Flat) : FlatDetail.Count > 0 ? new(FlatDetail) : null,
        LeftOut = plan.LeftOut.Count > 0 ? plan.LeftOut.OrderBy(x => x, StringComparer.Ordinal).ToList() : null,
        Parts = plan.Parts.Select(p => p.Object).ToList(), PartTicks = Parts.Count > 0 ? new(Parts) : null,
        Physics = Physics, Voice = Voice ? null : false,
        BoneChoice = Bones.Count > 0 ? new(Bones) : null,
        JointOverrides = Points(Corrections), HandJointOffsets = Points(HandOffsets), HandJointTurns = Turns(HandTurns),
        Fit = plan.Item != null ? OotModStudio.Import.Item.ItemImport.FitWord : Rig.RigFitter.IsGameModel(plan.Source) ? null : plan.OwnShape ? "own shape" : "onto the game's joints",
        Item = plan.Item?.Clone(),
        PartFixes = PartFixes.Count > 0 ? new(PartFixes) : null,
        Tunics = Tunics.Count > 0 ? new(Tunics) : null,
        Size = plan.Size is { } sz ? Rig.ImportFit.Word(sz) : null, SizeChosen = SizeChosen ? true : null,
        FileShading = FileShading ? null : false, HardShadows = HardShadows ?? (plan.Materials.CelShaded ? plan.Materials.HardShadows : null),
        SkirtStill = SkirtStill ? true : Physics && OotModStudio.Import.Physics.HairStrands.On ? false : null, Hang = Hang, Hung = plan.Hanging is { Hung: true } ? true : null,
    };

    /// These settings, remembered from the file's last save, with the size to start from. A model already in the mod keeps
    /// the size it has there; else the user's own choice; else a new import's (before the switch was off by default, "its own
    /// height" was saved without anybody having asked for it, so an unmarked size says nothing).
    /// <param name="inMod">the mod's record of this file on this character, if it has one</param>
    public ImportSettings SizeAgain(BuildSettings? inMod) =>
        inMod != null ? this with { Hang = HangAgain(inMod), Size = Rig.ImportFit.Parse(inMod.Size) ?? Rig.SizeRule.RealHeight, SizeChosen = inMod.SizeChosen == true }
        : SizeChosen && Size != null ? this : this with { Size = Rig.ImportFit.NewImport, SizeChosen = false };

    /// A model already in a mod stands there as it does until the user chooses again, also from before there was a choice.
    internal static bool? HangAgain(BuildSettings inMod) => inMod.Hang ?? inMod.Hung ?? false;

    /// The settings a record was made with, for <paramref name="target"/>.
    public static ImportSettings FromRecord(string target, BuildSettings s) => new()
    {
        Target = target, MadeFrom = s.Nothing ? null : s.MadeFrom, Triangles = s.Triangles, Quality = s.Quality, KeepHead = s.KeepHead,
        GameWeights = s.WeightsFollowFile == true ? null : s.GameWeights,
        KeepColours = s.KeepColours, PlayAsColours = s.PlayAsColours ?? false, N64Proportions = s.N64Proportions, Size = Rig.ImportFit.Parse(s.Size), SizeChosen = s.SizeChosen == true, Hang = s.Hang, SkirtStill = s.SkirtStill == true, FileShading = s.FileShading ?? true, HardShadows = s.HardShadows,
        Physics = s.Physics ?? true, Voice = s.Voice ?? true,
        FlatDetail = s.FlatDetail ?? [],
        // the window's own ticks; a record without them: what was left out, and what wasn't
        Parts = s.PartTicks ?? (s.LeftOut ?? []).ToDictionary(p => p, _ => false, StringComparer.Ordinal),
        Bones = s.BoneChoice ?? [],
        Corrections = Points(s.JointOverrides), HandOffsets = Points(s.HandJointOffsets), HandTurns = Turns(s.HandJointTurns),
        Tunics = s.Tunics ?? [],
        PartFixes = s.PartFixes ?? [],
    };
}

/// The settings of each file's last save, so opening the same file again starts there: one small json file, the newest
/// 100, each entry a build record and the character it went onto.
public static class ImportMemory
{
    const int Keep = 100;

    sealed class Entry
    {
        public DateTime When { get; set; }
        public string? Target { get; set; }
        public BuildSettings? Settings { get; set; }
    }

    static Dictionary<string, Entry> Read(string store)
    {
        try
        {
            if (File.Exists(store) && JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(store)) is { } d)
                return new(d, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    public static ImportSettings? Load(string store, string file) =>
        Read(store).GetValueOrDefault(Path.GetFullPath(file)) is { Target: { } target, Settings: { } s } ? ImportSettings.FromRecord(target, s) : null;

    /// Only a convenience: a store that can't be written is logged, never an error of the save.
    public static void Save(string store, string file, string target, BuildSettings settings, Action<string>? log = null)
    {
        try
        {
            var all = Read(store);
            all[Path.GetFullPath(file)] = new Entry { When = DateTime.UtcNow, Target = target, Settings = settings };
            foreach (var old in all.OrderByDescending(x => x.Value.When).Skip(Keep).Select(x => x.Key).ToList()) all.Remove(old);
            Directory.CreateDirectory(Path.GetDirectoryName(store)!);
            string tmp = store + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all));
            File.Move(tmp, store, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke($"Couldn't remember the import settings: {ex.Message}"); }
    }
}
