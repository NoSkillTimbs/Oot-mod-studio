using OotModStudio.Import.Source;

namespace OotModStudio.Import;

/// Rebuilds one model of a mod from its build record (.imports.json): the saved source (or the mod's source copy),
/// made-from choice, triangles, parts left out, detail switches, joint corrections, game-weights and physics
/// choices. The Mods tab's Rebuild buttons and the `rebuild-mod` command both use it, so they build the same thing.
public static class RebuildFromRecord
{
    /// <param name="sourceCopy">the mod's own copy of the source file, used when the saved path is gone</param>
    /// <param name="guessMadeFrom">for records written before the made-from choice was saved</param>
    /// <param name="leftOut">replaces the saved parts left out when given</param>
    /// <param name="cutsceneFilter">an own-shape build onto the player: only the cutscene archives this accepts are
    /// re-fitted (null: all of them, as the import does)</param>
    /// The fit and size the record keeps (<see cref="BuildSettings.Fit"/>, <see cref="BuildSettings.Size"/>) are asked
    /// for again: an own-shape build keeps its size choice, a build onto the game's joints stays one (an N64 model
    /// onto the player would otherwise get today's default, the own-shape fit).
    public static ImportOutput Run(Studio studio, string modRomfs, string target, BuildSettings? s, string? sourceCopy,
                                   IReadOnlyCollection<string>? leftOut = null, Func<SourceModel, string?>? guessMadeFrom = null,
                                   IProgress<(double, string)>? progress = null, Func<string, bool>? cutsceneFilter = null)
    {
        string? source = s?.Source;
        bool game = source != null && source.StartsWith("Model/", StringComparison.Ordinal) && !File.Exists(source);
        if (!game && (source == null || !File.Exists(source))) source = sourceCopy;
        if (source == null) throw new FileNotFoundException($"the source of {target} wasn't found (neither the saved path nor a copy in the mod's source folder)");
        // a 3D file made into an item: the item importer again, with the recorded placement
        if (s?.Item is { } item) return Item.ItemImport.Build(studio, ModelImporter.Load(source), source, target, item, s.KeepColours, modRomfs, progress).Output;
        var half = progress == null ? null : new SyncProgress<(double, string)>(p => progress.Report((p.Item1 * 0.5, p.Item2)));
        SourceModel src = game ? GameModelSource.Load(studio, source) : ModelImporter.Load(source);
        if (s?.BoneChoice is { } picks) src.BoneChoice = picks;
        string? madeFrom = s is { Nothing: true } ? null : s?.MadeFrom ?? (game ? source : guessMadeFrom?.Invoke(src));
        var (keepOwn, fitOptions) = RecordedFit(s, src, target);
        var plan = ImportPipeline.Prepare(studio, src, source, target, half, madeFrom, s?.KeepColours ?? false, s?.FlatDetail, keepProportions: keepOwn, playAsColours: s?.PlayAsColours ?? false,
                                          fitOptions: fitOptions, n64Proportions: s?.N64Proportions, size: Rig.ImportFit.Parse(s?.Size));
        // the parts left out last time (or as just chosen); a record without the list left nothing out
        plan.LeftOut.Clear();
        foreach (var o in leftOut ?? (IReadOnlyCollection<string>?)s?.LeftOut ?? []) plan.LeftOut.Add(o);
        if (s?.JointOverrides is { } jo) foreach (var (bone, p) in jo) if (p.Length == 3) plan.JointOverrides[bone] = new System.Numerics.Vector3(p[0], p[1], p[2]);
        if (s?.HandJointOffsets is { } hj)
            ImportSession.PlaceHandJoints(plan, hj.Where(kv => kv.Value.Length == 3).ToDictionary(kv => kv.Key, kv => new System.Numerics.Vector3(kv.Value[0], kv.Value[1], kv.Value[2])));
        int tris = s is { Triangles: > 0 } ? s.Triangles : plan.Tiers.FirstOrDefault().Triangles;
        if (tris <= 0) tris = plan.Budget.RecommendedTriangles;
        var rest = progress == null ? null : new SyncProgress<(double, string)>(p => progress.Report((0.5 + p.Item1 * 0.5, p.Item2)));
        return ImportPipeline.Build(studio, plan, tris, modRomfs, s?.KeepHead ?? false, rest,
            s?.GameWeights ?? ImportPipeline.LooksLikeGameEdit(plan), physics: s?.Physics ?? true, cutsceneFilter: cutsceneFilter);
    }

    /// The fit a record asks for again: "own shape" keeps the model's own shape (at the recorded size); "onto the game's
    /// joints" for an N64 model onto the player asks for the snapped fit at the recorded reshape strength (0: rounds 3/4,
    /// snapped and stretched but not reshaped); anything else (no word: records from, game models)
    /// takes the default.
    internal static (bool KeepOwnShape, Rig.RigFitter.Options? FitOptions) RecordedFit(BuildSettings? s, SourceModel src, string target) => s?.Fit switch
    {
        "own shape" => (true, null),
        "onto the game's joints" when src.FromN64 && Swap.ModelSwap.IsPlayer(Path.GetFileName(target).Split('.')[0]) => (false, Rig.ImportFit.Reshape(s.N64Proportions ?? 0)),
        _ => (false, null),
    };
}
