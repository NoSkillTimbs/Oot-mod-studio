using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace OotModStudio.Import;

/// How a model build was made, saved with its build record so rebuilds (rebuild-on-save, the Mods tab's Rebuild)
/// use the same choices.
public sealed class BuildSettings
{
    /// ImportPipeline.ImporterVersion at build time; 0 = a build from before versions were recorded.
    public int Importer { get; set; }
    /// The source file the build was made from (a mod's own copy under &lt;mod&gt;/source when there is one), or a game
    /// model's romfs path for a swap.
    public string? Source { get; set; }
    /// The made-from character (romfs path); null with <see cref="Nothing"/> = made from scratch.
    public string? MadeFrom { get; set; }
    public bool Nothing { get; set; }
    public int Triangles { get; set; }
    /// The quality preset <see cref="Triangles"/> came from; null: an exact number, or an older build.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Quality { get; set; }
    public bool KeepHead { get; set; }
    public bool GameWeights { get; set; }
    /// The game's weights were used (or not) because of what the file is, not because the user set the switch. Null: the user's, or an older build.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? WeightsFollowFile { get; set; }
    /// False: the import was asked to leave Link's voice alone. Null: not said.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Voice { get; set; }
    /// The user's own ticks in the Parts list (the other parts followed the file). Null: none, or an older build.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, bool>? PartTicks { get; set; }
    public bool KeepColours { get; set; }
    /// An N64 play-as model built with its mod's own tunic colours (null/false: the game's green, red, blue).
    public bool? PlayAsColours { get; set; }
    /// An N64 play-as model: how far it was reshaped toward the game character's proportions when the reshape was asked
    /// for (0..1); null = not asked (the model keeps its own shape).
    public float? N64Proportions { get; set; }
    /// The fit the build had: "own shape" (the model's own joints, one uniform scale) or "onto the game's joints"
    /// (snapped, stretched; reshaped for an N64 model when <see cref="N64Proportions"/> says so). Null: older builds.
    public string? Fit { get; set; }
    /// An own-shape build: what its one uniform scale matched ("hip", "height", "exact"...: Rig.ImportFit.Word); a rebuild
    /// repeats it. Null: older builds, or another fit.
    public string? Size { get; set; }
    /// The user set the size's switch themselves. Null: it was the default.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? SizeChosen { get; set; }
    /// Bands and tails that stand straight out: what the user chose (true hung down, false as in the file). Null: nothing.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Hang { get; set; }
    /// The model's skirt was kept stiff (false: it moves where it can; null: an older build, or one without moving parts, whose rebuild leaves it stiff).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? SkirtStill { get; set; }
    /// False: the file's shading pictures (<see cref="Materials.FileShading"/>) were turned off. Null: used where there are some.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? FileShading { get; set; }
    /// Hard shadows were on or off in this build. Null: nobody asked and the file doesn't say, or an older build.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? HardShadows { get; set; }
    /// They were hung in this build. Null: they weren't, there were none, or an older build.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Hung { get; set; }
    /// The model file the build wrote when it isn't the record's key (an import onto the player written like a player
    /// swap: Model/Player_Adult.Player_Import_Adult.bfres.zs under the key Model/Player_Adult.Player_Adult.bfres.zs).
    public string? Model { get; set; }
    /// An import written like a player swap: what its re-fitted cutscene archives were made from
    /// (Swap.ModelSwap.CutsceneKey), and the SHA-256 of those files as written (sorted by path). A rebuild with the same
    /// key whose files are still there and unchanged keeps them instead of re-fitting all of them again. Null: none.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? CutsceneKey { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? CutsceneHash { get; set; }
    /// Same-character edits: the per-part "flat detail maps" switches.
    public Dictionary<string, bool>? FlatDetail { get; set; }
    /// The file's objects left out of the model (Parts list); null = none (older builds, or everything kept).
    public List<string>? LeftOut { get; set; }
    /// Every object of the file at build time, kept or left out (the Mods tab's Parts list).
    public List<string>? Parts { get; set; }
    /// The made-from character's cloth physics was brought over (null = older build: on).
    public bool? Physics { get; set; }
    /// Bones the user picked for body parts (SourceModel.BoneChoice): game bone → the file's bone. Null: none.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, string>? BoneChoice { get; set; }
    /// Joint positions chosen in the import screen ("Try to correct"): bone name -> model-space x, y, z.
    public Dictionary<string, float[]>? JointOverrides { get; set; }
    /// Joints dragged by hand in the import preview (ImportPlan.HandOffsets): bone name -> x, y, z offset from the
    /// fitted joint in the file's units, so a rebuild with another size or a changed file places them again.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, float[]>? HandJointOffsets { get; set; }
    /// Joints turned by hand in the import preview (ImportPlan.HandTurns): bone name -> x, y, z, w about its own axes.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, float[]>? HandJointTurns { get; set; }
    /// The masks this import moved onto the model's own head (<see cref="Swap.MaskSeat"/>): path -> SHA-256 of the file as
    /// written. A mask in the mod that differs is somebody else's and is left alone. Null: none, or an older build.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, string>? Masks { get; set; }
    /// Choices for single parts (<see cref="Mesh.PartFix"/>), by part name. Null: none, or an older build.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, Mesh.PartFix>? PartFixes { get; set; }
    /// What the tunics show instead of the model itself (<see cref="Outfits"/>), their files inside the mod. Null: none.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, TunicLook>? Tunics { get; set; }
    /// A swap's choices (<see cref="Swap.SwapBuild"/>: <see cref="Fit"/> is "swap"), so the Mods tab's Rebuild makes
    /// the same swap again. Null: an import, or a swap recorded before this section (its choices are
    /// in <see cref="FlatDetail"/> under "swap:" names, still read).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SwapChoices? Swap { get; set; }
    /// A 3D file made into an item (<see cref="Item.ItemImport"/>: <see cref="Fit"/> is "item"): its placement and
    /// weighting, so Rebuild repeats it and the dialog reopens with it. Null: anything else.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Item.ItemPlacement? Item { get; set; }
}

/// What a swap was made with (the swap's options that can be written down; a cutscene filter can't be, so a
/// rebuild makes every cutscene the options ask for), and what it was: an item's swap (its sheath, or the item)
/// and the character or item shown.
public sealed class SwapChoices
{
    public bool Cutscenes { get; set; } = true;
    public bool MatchSize { get; set; } = true;
    public bool CutsceneSize { get; set; } = true;
    public bool FixAxes { get; set; } = true;
    public bool TuneDresses { get; set; } = true;
    public bool FitEquipment { get; set; } = true;
    public bool Dialogue { get; set; } = true;
    public bool HairOverEquipment { get; set; } = true;
    public bool ArmCovers { get; set; }
    /// An item's swap (<see cref="Swap.ItemModelSwap"/>), and whether it was the item's sheath.
    public bool Item { get; set; }
    public bool Sheath { get; set; }
    /// The actor whose model the swap shows (null: found again from the source model).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? SourceActor { get; set; }
    /// The player swap's tunic colour choice (<see cref="Swap.TunicChoice.Text"/>; null: the default).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Tunics { get; set; }
}

/// One entry of &lt;mod&gt;/.imports.json: the files a build (a model import for "Model/X.X.bfres.zs", or a voice swap
/// for "voice:&lt;Target&gt;") wrote, and for model builds how it was made.
public sealed class BuildEntry
{
    public List<string> Files { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public BuildSettings? Build { get; set; }
}

/// &lt;mod&gt;/.imports.json. The old format (key → list of files) is read and migrated to key → { files, build }.
public static class BuildRecords
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string PathFor(string modRomfs) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(modRomfs).TrimEnd('\\', '/'))!, ".imports.json");

    /// The record as <see cref="Workspace.LibraryFile"/> reads it: Missing, Found, or
    /// Unreadable (locked by a sync tool, or not valid JSON: a copy is kept beside it as .imports.json.unreadable).
    /// An Unreadable record is never taken for "no imports": <see cref="Replace"/> and <see cref="Save"/> refuse it.
    public static Workspace.LibraryRead<Dictionary<string, BuildEntry>> Read(string recordFile) =>
        Workspace.LibraryFile.Read(recordFile, Parse, d => d.Count == 0);

    static Dictionary<string, BuildEntry> Parse(string text)
    {
        var r = new Dictionary<string, BuildEntry>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text)) return r;
        if (JsonNode.Parse(text) is not JsonObject root) throw new InvalidDataException("the record isn't a list of builds");
        foreach (var (key, node) in root)
        {
            if (node is JsonArray arr) r[key] = new BuildEntry { Files = arr.Select(x => x?.GetValue<string>()).OfType<string>().ToList() };   // old format
            else if (node is JsonObject) r[key] = node.Deserialize<BuildEntry>(Options) ?? new BuildEntry();
            else throw new InvalidDataException($"the build \"{key}\" isn't a list of files");
        }
        return r;
    }

    /// The record for showing (lists, the Parts list, older builds): empty when there is none, and also when it
    /// can't be read (<see cref="Read"/> tells those apart; a write never goes through this).
    public static Dictionary<string, BuildEntry> Load(string recordFile) => Read(recordFile).ValueOr(new Dictionary<string, BuildEntry>(StringComparer.Ordinal));

    /// Writes the record atomically (a temp file moved over it). Throws <see cref="Workspace.LibraryFileUnreadableException"/>
    /// (an IOException with a plain sentence), writing nothing, when the file there can't be read: what it holds
    /// isn't known, so it isn't written over.
    public static void Save(string recordFile, Dictionary<string, BuildEntry> builds) => Save(Read(recordFile), builds);

    static void Save(Workspace.LibraryRead read, Dictionary<string, BuildEntry> builds) =>
        Workspace.LibraryFile.Save(read, JsonSerializer.Serialize(builds, Options));

    /// The record of a mod folder (&lt;mod&gt;/.imports.json).
    public static Dictionary<string, BuildEntry> ForMod(string modFolder) => Load(Path.Combine(modFolder, ".imports.json"));

    /// Changes one build's entry after a later step wrote or removed files of it (<see cref="Replace"/> is a whole new
    /// build). Nothing happens when the mod has no such build. Throws when the record can't be read or written.
    public static void Amend(string modFolder, string key, Action<BuildEntry> change)
    {
        var read = Read(Path.Combine(modFolder, ".imports.json"));
        if (read.Unreadable) throw new Workspace.LibraryFileUnreadableException(read);
        if (!read.Found || !read.Value!.TryGetValue(key, out var e)) return;
        change(e);
        e.Files = e.Files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Save(read, read.Value);
    }

    /// Records that <paramref name="key"/>'s build now consists of <paramref name="writtenRel"/> (romfs-relative):
    /// files the previous build of the same key wrote and this one didn't are backed up and removed, unless another
    /// key still claims them or <paramref name="notOurs"/> says somebody changed them since. Returns the removed files.
    public static List<string> Replace(string modRomfs, string key, IReadOnlyCollection<string> writtenRel, BuildSettings? settings, IEnumerable<string>? alsoBefore = null, Func<string, bool>? notOurs = null)
    {
        string record = PathFor(modRomfs);
        // a record that can't be read stops the change before any file is removed: the files the previous build
        // wrote aren't known, and the record isn't written over (the build itself is already written)
        var read = Read(record);
        if (read.Unreadable) throw new Workspace.LibraryFileUnreadableException(read);
        var builds = read.ValueOr(new Dictionary<string, BuildEntry>(StringComparer.Ordinal));
        var now = writtenRel.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var before = (builds.TryGetValue(key, out var e) ? e.Files : []).Concat(alsoBefore ?? []).ToList();
        var removed = new List<string>();
        var gone = new List<Mods.ModWrite>();
        var mod = new Mods.ModTarget(Path.GetFileName(Path.GetDirectoryName(record)!), Path.GetDirectoryName(record)!);
        try
        {
        foreach (var rel in before.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (now.Contains(rel) || notOurs?.Invoke(rel) == true) continue;
            if (builds.Any(kv => kv.Key != key && kv.Value.Files.Contains(rel, StringComparer.OrdinalIgnoreCase))) continue;
            if (Mods.ModWrites.Remove(mod, rel) is not { } w) continue;
            gone.Add(w);
            removed.Add(rel);
        }
        if (now.Count > 0) builds[key] = new BuildEntry { Files = now.OrderBy(x => x, StringComparer.Ordinal).ToList(), Build = settings };
        else builds.Remove(key);
        if (builds.Count > 0 || File.Exists(record)) Save(read, builds);
        }
        catch { Mods.ModWrites.UndoAll(gone); throw; }   // what was removed goes back: the record still lists it
        return removed;
    }
}
