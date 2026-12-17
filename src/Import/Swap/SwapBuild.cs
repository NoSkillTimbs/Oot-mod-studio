using OotModStudio.Catalog;
using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// A swap's build record (&lt;mod&gt;/.imports.json, <see cref="BuildRecords"/>), so the Mods tab's Parts list can tick a
/// swapped-in body's parts and rebuild it without the unticked ones (<see cref="Rebuild"/>).
///
/// The record is the existing one, written with <see cref="BuildRecords.Replace"/> under the new model's romfs path:
///  * <see cref="BuildSettings.Source"/> = the source's model (a "Model/…" game path, so the Parts list treats it as
///    rebuildable), <see cref="BuildSettings.MadeFrom"/> = the target's own model (the skeleton its animations were
///    made for), <see cref="BuildSettings.Parts"/> = the source's parts, <see cref="BuildSettings.LeftOut"/> = the parts
///    left out (null: none), <see cref="BuildSettings.Importer"/> = the importer version now (so the "made by an older
///    importer" flag doesn't fire for it), <see cref="BuildSettings.Fit"/> = <see cref="FitWord"/>: the mark that
///    the build is a swap, which a rebuild must make through the swap, never the importer.
///  * The swap's choices go in <see cref="BuildSettings.Swap"/> (<see cref="Section"/>).
///    Records written earlier keep them in <see cref="BuildSettings.FlatDetail"/> under "swap:"
///    names (<see cref="Choices"/>); those are still read.
///    A separate record of its own beside the mod was tried on paper and refused: "Restore the game's model" puts the
///    mod back byte for byte from the side files it knows (<see cref="SwapRestore.SideFiles"/>), and .imports.json is
///    one of them; a new file would be left behind by every restore.
///  * The source actor is not in it: "Restore the game's model"'s record (<see cref="SwapRestore"/>, which every swap
///    entry point now writes) has it, else it is found from the source's model.
public static class SwapBuild
{
    /// <see cref="BuildSettings.Fit"/> of a swap's record.
    public const string FitWord = "swap";
    const string P = "swap:";

    /// The record of the model <paramref name="modelPath"/> in the mod when it is a swap's, else null.
    public static BuildSettings? Find(string modRoot, string modelPath)
    {
        try
        {
            return BuildRecords.ForMod(modRoot).FirstOrDefault(kv => string.Equals(kv.Key, modelPath, StringComparison.OrdinalIgnoreCase)).Value?.Build is { Fit: FitWord } s ? s : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// True when the build record is a swap's (route its rebuild here, not to the importer).
    public static bool IsSwap(BuildSettings? s) => s is { Fit: FitWord };

    /// The parts the mod's swap record of <paramref name="modelPath"/> leaves out; null when there is no such record.
    /// <param name="holds">the source holds a weapon: a record from before it was a part of its own leaves it out too</param>
    public static IReadOnlyCollection<string>? LeftOutIn(string modRoot, string modelPath, bool holds = false) => Find(modRoot, modelPath) is { } s ? LeftOutOf(s, holds) : null;

    static IReadOnlyCollection<string> LeftOutOf(BuildSettings s, bool holds) =>
        holds && s.Parts is { } p && !p.Contains(HeldWeapon.Part) ? [.. s.LeftOut ?? [], HeldWeapon.Part] : s.LeftOut ?? [];

    /// The parts a rebuild with nothing chosen leaves out: the record's, and what the source holds when the record is
    /// from before that was a part of its own (the spear a Moblin as Link wore on his arm).
    internal static IReadOnlyCollection<string> LeftOutOf(Studio studio, BuildSettings s) =>
        LeftOutOf(s, !IsItem(s) && s.Source is { } m && ModelSwap.IsCharacter(m) && Mods.ModdedRomfs.ReadGame(studio, m)?.Plain is { } plain && HeldWeapon.BonesOf(plain).Count > 0);

    /// The choices as records written before the Swap section kept them (FlatDetail under "swap:" names): kept to
    /// read those records (and for the tests that write one).
    public static Dictionary<string, bool> Choices(SwapOptions o, bool item, bool sheath) => new(StringComparer.Ordinal)
    {
        [P + "cutscenes"] = o.Cutscenes, [P + "cutsceneSize"] = o.CutsceneSize, [P + "matchSize"] = o.MatchSize, [P + "fixAxes"] = o.FixAxes, [P + "tuneDresses"] = o.TuneDresses,
        [P + "fitEquipment"] = o.FitEquipment, [P + "dialogue"] = o.Dialogue, [P + "hairOverEquipment"] = o.Fit.HairOverEquipment, [P + "armCovers"] = o.Fit.ArmCovers,
        [P + "item"] = item, [P + "sheath"] = sheath,
    };

    /// The record's Swap section for a swap made with <paramref name="o"/>.
    public static SwapChoices Section(SwapOptions o, bool item, bool sheath, string? sourceActor) => new()
    {
        Cutscenes = o.Cutscenes, CutsceneSize = o.CutsceneSize, MatchSize = o.MatchSize, FixAxes = o.FixAxes, TuneDresses = o.TuneDresses, FitEquipment = o.FitEquipment, Dialogue = o.Dialogue,
        HairOverEquipment = o.Fit.HairOverEquipment, ArmCovers = o.Fit.ArmCovers, Item = item, Sheath = sheath, SourceActor = sourceActor,
        Tunics = o.Tunics is { IsDefault: false } t ? t.Text : null,
    };

    /// The record's choices as "swap:" names: its Swap section, else (a record from before the section) its FlatDetail.
    static Dictionary<string, bool> ChoicesIn(BuildSettings s) => s.Swap is { } w
        ? Choices(new SwapOptions { Cutscenes = w.Cutscenes, CutsceneSize = w.CutsceneSize, MatchSize = w.MatchSize, FixAxes = w.FixAxes, TuneDresses = w.TuneDresses, FitEquipment = w.FitEquipment,
                                    Dialogue = w.Dialogue, Fit = new FitPolicy { HairOverEquipment = w.HairOverEquipment, ArmCovers = w.ArmCovers } }, w.Item, w.Sheath)
        : s.FlatDetail ?? [];

    /// The record is an item's swap (and whether of its sheath).
    public static bool IsItem(BuildSettings s) => ChoicesIn(s).GetValueOrDefault(P + "item");
    public static bool IsSheath(BuildSettings s) => ChoicesIn(s).GetValueOrDefault(P + "sheath");

    /// The options a record's choices give (a record without them: the defaults), with <paramref name="leftOut"/>.
    public static SwapOptions OptionsOf(BuildSettings s, IReadOnlyCollection<string> leftOut)
    {
        var c = ChoicesIn(s);
        bool B(string n, bool d) => c.TryGetValue(P + n, out var v) ? v : d;
        var item = B("item", false);
        var o = item ? ItemModelSwap.Options(B("cutscenes", true)) : new SwapOptions();
        return o with
        {
            Cutscenes = B("cutscenes", o.Cutscenes), CutsceneSize = B("cutsceneSize", o.CutsceneSize), MatchSize = B("matchSize", o.MatchSize), FixAxes = B("fixAxes", o.FixAxes), TuneDresses = B("tuneDresses", o.TuneDresses),
            FitEquipment = B("fitEquipment", o.FitEquipment), Dialogue = B("dialogue", o.Dialogue),
            Fit = new FitPolicy { HairOverEquipment = B("hairOverEquipment", true), ArmCovers = B("armCovers", false) },
            LeftOutMeshes = leftOut.ToList(),
            Tunics = s.Swap?.Tunics is { } tunics ? TunicChoice.Parse(tunics) : null,
        };
    }

    /// Writes the record of a swap just written (<see cref="ModelSwap.Write"/>): never throws; a record that couldn't
    /// be kept is a warning (the swap is written; its parts can't be ticked until it is made again).
    internal static void Record(ModTarget target, SwapPlan plan, byte[]? sourceModel, SwapResult res)
    {
        try
        {
            var models = plan.Files.Where(f => f.Source is SwapSource.NewModel or SwapSource.TunicModel).Select(f => f.RomfsPath)
                             .Where(p => File.Exists(target.FileFor(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (!models.Contains(plan.NewModel, StringComparer.OrdinalIgnoreCase) || sourceModel == null) return;
            bool item = ItemModelSwap.IsItemPlan(plan);
            var settings = new BuildSettings
            {
                Importer = ImportPipeline.ImporterVersion, Source = plan.SourceModel, MadeFrom = plan.TargetModel, Fit = FitWord, Physics = true,
                Parts = SwapLeaveOut.Parts(sourceModel),
                LeftOut = plan.LeftOut.Count > 0 ? plan.LeftOut.Order(StringComparer.Ordinal).ToList() : null,
                Swap = Section(plan.Options, item, ItemModelSwap.ItemWhat(plan) == "its sheath", plan.SourceActor),
            };
            BuildRecords.Replace(target.Romfs, plan.NewModel, models, settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            res.Warnings.Add($"The swap is written, but its build record couldn't be kept ({e.Message}): the Mods tab lists its parts without ticks until it is swapped again.");
        }
    }

    // ------------------------------------------------------------------ rebuilding

    /// The target actor of a swap's model: "…Player_&lt;Name&gt;_Adult" is Player_Adult, "…Swap_&lt;actor&gt;" is that actor.
    public static string? TargetOf(string modelPath)
    {
        var parts = Path.GetFileName(modelPath).Split('.');
        if (parts.Length < 3) return null;
        string fmdb = parts[1];
        if (fmdb.StartsWith("Swap_", StringComparison.Ordinal) && fmdb.Length > 5) return fmdb[5..];
        if (fmdb.StartsWith("Player_", StringComparison.Ordinal)) return fmdb.EndsWith("_Adult", StringComparison.Ordinal) ? "Player_Adult" : fmdb.EndsWith("_Child", StringComparison.Ordinal) ? "Player_Child" : null;
        return null;
    }

    /// The actor whose model the swap shows: "Restore the game's model"'s record of it, else the game character (or
    /// item) using the source model.
    public static string? SourceOf(Studio studio, string modRoot, string modelPath, BuildSettings s, string target)
    {
        string fmdb = Path.GetFileName(modelPath).Split('.')[1];
        if (SwapRestore.Load(modRoot).Swaps.LastOrDefault(e => e.Keys.Contains(fmdb, StringComparer.Ordinal)) is { Source.Length: > 0 } e) return e.Source;
        if (s.Swap?.SourceActor is { Length: > 0 } recorded) return recorded;
        if (s.Source is not { } model) return null;
        var index = ActorIndex.For(studio);
        if (IsItem(s)) return ItemModelSwap.SourceActorFor(index, model, [target]);
        return index.CharacterFor(model, adult: ModelSwap.IsPlayer(target) ? target == "Player_Adult" : model.Contains("Adult", StringComparison.Ordinal));
    }

    /// What a rebuild did.
    public sealed record Rebuilt(IReadOnlyList<ModelSwap.Done> Done, string Target, string Source)
    {
        public IEnumerable<ModWrite> Written => Done.SelectMany(d => d.Result.Written);
        public IEnumerable<string> Notes => Done.SelectMany(d => d.Result.Notes.Except(d.Plan.Notes));
        public IEnumerable<string> Warnings => Done.SelectMany(d => d.Result.Warnings.Concat(d.Problems));
    }

    /// The Mods tab's Rebuild of a swap's model (its Parts list): the SAME swap made again through the swap
    /// (<see cref="ModelSwap.Run"/>, or <see cref="ItemModelSwap.Run"/> for an item) with the record's choices and
    /// <paramref name="leftOut"/> (null: the record's), into <paramref name="into"/>, and recorded for "Restore the
    /// game's model" like any swap. Call it inside a write session for the mod (<see cref="ModWrites.Open"/>): it
    /// writes files and doesn't open one. The result is what a swap with that list makes (the same bytes).
    public static Rebuilt Rebuild(Studio studio, ModTarget into, string modelPath, BuildSettings s, IReadOnlyCollection<string>? leftOut,
                                  IProgress<(double Fraction, string File)>? progress = null, CancellationToken cancel = default)
    {
        if (!IsSwap(s)) throw new ArgumentException($"{modelPath}'s build record isn't a swap's: rebuild it from its source with the importer.");
        string target = TargetOf(modelPath) ?? throw new InvalidDataException($"{modelPath} isn't named as a swap's model (…Player_<Name>_<Age> or …Swap_<actor>).");
        string source = SourceOf(studio, into.Root, modelPath, s, target) ?? throw new InvalidDataException($"No game character or item uses {s.Source}, so the swap in “{into.Name}” can't be made again.");
        var options = OptionsOf(s, leftOut ?? LeftOutOf(studio, s));
        string fmdb = Path.GetFileName(modelPath).Split('.')[1];
        string? shownAs = SwapRestore.Load(into.Root).Swaps.LastOrDefault(e => e.Keys.Contains(fmdb, StringComparer.Ordinal))?.SourceName;
        var point = SwapRestore.Begin(into);
        List<ModelSwap.Done> done;
        if (IsItem(s))
        {
            bool sheath = IsSheath(s);
            var req = new ItemModelSwap.Request([new ItemModelSwap.Pair(sheath ? "its sheath" : "the item", s.Source!, s.MadeFrom!, source, [target])], null);
            done = ItemModelSwap.Run(studio, req, into, options, progress, cancel);
        }
        else done = ModelSwap.Run(studio, source, [target], into, options, progress, cancel);
        SwapRestore.Record(into, point, done.Select(d => d.Plan).ToList(), done.SelectMany(d => d.Result.Written), shownAs, out var problem);
        if (problem != null && done.Count > 0) done[0].Result.Warnings.Add(problem);
        return new Rebuilt(done, target, source);
    }
}
