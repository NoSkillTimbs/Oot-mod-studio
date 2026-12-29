using System.Numerics;
using OotModStudio.Import.Physics;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// Equipment positions on an import. A character swap is made again from the game's files to
/// move its attach bones; an import would need its whole build again, so its points are kept as moves and turns from where
/// the import put them, and its model is edited in place: the points it already has are taken back out, the new ones put in.
/// Its animation sets hold every joint's place, so they are fitted to the moved points again.
/// A rebuild puts the kept points on again (<see cref="OnRebuild"/>).
public static class ImportEquipment
{
    /// <paramref name="model"/> (plain) with the points <paramref name="had"/> replaced by <paramref name="next"/>. The face
    /// point (masks) is never put into the model: the game puts that joint back in play and the face goes with it, so the
    /// masks themselves are moved (<see cref="MaskSeat"/>). A model an older version moved it in gets it taken back out.
    public static byte[] Move(byte[] model, IReadOnlyDictionary<string, EquipmentOffsets.Point> had, IReadOnlyDictionary<string, EquipmentOffsets.Point> next, PlayerModel.Report? report = null)
    {
        next = Without(next);
        if (had.ContainsKey(EquipmentFit.FaceBone) && MaskSeat.AtHead(PreviewModelLoader.Load(model))) had = Without(had);
        return PlayerModel.MoveBones(model, EquipmentOffsets.Moves(next), report, EquipmentOffsets.Turns(next), had, holdDrawn: true);
    }

    static Dictionary<string, EquipmentOffsets.Point> Without(IReadOnlyDictionary<string, EquipmentOffsets.Point> points) =>
        points.Where(p => p.Key != EquipmentFit.FaceBone).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    static readonly Dictionary<string, EquipmentOffsets.Point> None = new(StringComparer.Ordinal);

    /// The import's model as its build left it: the mod's copy without the kept points.
    public static byte[] AsBuilt(Studio studio, string modRoot, SwappedPlayer import)
    {
        studio.EnsureExternalStrings();
        var plain = ModdedRomfs.Read(studio, import.NewModel, modRoot)?.Plain ?? throw new FileNotFoundException($"{import.NewModel} isn't in the mod.");
        return Move(plain, EquipmentOffsets.Points(modRoot, import.Fmdb), None);
    }

    /// The points auto-fit moves: all but the hand grips.
    internal static List<string> Fitted(EquipmentFit.Gear gear) => [.. EquipmentFit.Points(gear).Where(b => !PlayerFinish.IsHandGrip(b))];

    public static EquipmentFit.Result AutoFit(Studio studio, ModTarget target, SwappedPlayer import, CancellationToken cancel)
    {
        // the back starts from Link's place again, as at the build: what the build moved and turned is taken out and given back below
        var built = EquipmentOffsets.LoadSizes(target.Root, import.Fmdb).Back;
        var plain = AsBuilt(studio, target.Root, import);
        if (built is { } b0) plain = PlayerModel.MoveBones(plain, None0, null, None0, new Dictionary<string, EquipmentOffsets.Point> { ["Pod_A"] = b0 }, holdDrawn: true);
        var model = PreviewModelLoader.Load(plain);
        var gear = EquipmentFit.Load(import.Player, p => ModdedRomfs.Read(studio, p, target.Root)?.Plain, p => ModdedRomfs.ReadGame(studio, p)?.Plain)
                   ?? throw new InvalidOperationException("The game's equipment or Link's model isn't in the game dump.");
        // the hand grips stay at Link's place, as an import's build leaves them (PlayerFinish)
        var fit = EquipmentFit.Fit(model, gear, null, Fitted(gear), cancel, import: true, loose: Loose(studio, target.Root, import.Player, model));
        if (built is { } at)
        {
            var move = fit.Offsets.GetValueOrDefault("Pod_A") - at.Offset; var turn = fit.Turns.GetValueOrDefault("Pod_A") - at.Turn;   // both only about X
            fit.Offsets.Remove("Pod_A"); fit.Turns.Remove("Pod_A");
            if (move.Length() >= 0.0005f) fit.Offsets["Pod_A"] = move;
            if (MathF.Abs(turn.X) >= 0.05f) fit.Turns["Pod_A"] = turn;
        }
        // the masks find their own place (MaskSeat); the face point's position only adds to it
        fit.Offsets.Remove(EquipmentFit.FaceBone); fit.Turns.Remove(EquipmentFit.FaceBone);
        return fit;
    }

    static readonly Dictionary<string, Vector3> None0 = new(StringComparer.Ordinal);

    /// The bones of a saved import that swing, as its build knew them: its own hair's and tail's.
    static List<string>? Loose(Studio studio, string modRoot, string player, PreviewModel model) =>
        BuildRecords.ForMod(modRoot).GetValueOrDefault(ResourcePaths.Model(player, player))?.Build is { MadeFrom: null } && ModdedRomfs.Override(modRoot, ResourcePaths.Cloth(player)) != null
        && ModdedRomfs.ReadGame(studio, ResourcePaths.Model(player, player))?.Plain is { } his && ModdedRomfs.ReadGame(studio, ResourcePaths.Cloth(player))?.Plain is { } cloth
            ? [.. HairStrands.BonesOf(PreviewModelLoader.Load(his), model, cloth).Union(SkirtCloth.BonesOf(ModdedRomfs.Read(studio, ResourcePaths.Cloth(player), modRoot)?.Plain))] : null;

    /// Writes the model (and its tunic copies) with the points and the animation sets fitted to it, and keeps the points.
    public static SwapResult Apply(Studio studio, ModTarget target, SwappedPlayer import, IReadOnlyDictionary<string, EquipmentOffsets.Point> points)
    {
        var had = EquipmentOffsets.Points(target.Root, import.Fmdb); string key = ResourcePaths.Model(import.Player, import.Player);
        // what this can't read it would lose: nothing is written then
        if (BuildRecords.Read(Path.Combine(target.Root, ".imports.json")) is { Unreadable: true } builds) throw new Workspace.LibraryFileUnreadableException(builds);
        if (Anim.ClipSwap.ReadRecord(target.Root) is { Unreadable: true } clips) throw new Workspace.LibraryFileUnreadableException(clips);
        var res = new SwapResult(); var made = new List<(string Path, byte[] Plain)>(); var report = new PlayerModel.Report();
        foreach (var path in Models(target.Root, import))
        {
            var have = ModdedRomfs.Read(studio, path, target.Root)?.Plain ?? throw new FileNotFoundException($"{path} isn't in the mod.");
            if (path == import.NewModel && MaskSeat.For(import.Player) && OnlyTheMasks(had, points) && MaskSeat.AtHead(PreviewModelLoader.Load(have)))
            {
                // the masks move by themselves: the model, its sets and its cutscenes stay as they are
                EquipmentOffsets.Point? at = points.TryGetValue(EquipmentFit.FaceBone, out var hand) ? hand : null;
                Finish(MaskSeat.Make(studio, PreviewModelLoader.Load(have), at, MaskSeat.TheUsers(target.Root, import.Player), res.Notes, res.Warnings), [], null);
                return res;
            }
            made.Add((path, Move(have, had, points, path == import.NewModel ? report : null)));
        }
        var build = BuildRecords.ForMod(target.Root).GetValueOrDefault(key)?.Build; var strands = new List<string>(); var still = new List<string>();
        // its own hair and tail keep their place: Link's clips and helper bones would turn them back to his cap and belt
        if (build is { MadeFrom: null } && ModdedRomfs.Override(target.Root, ResourcePaths.Cloth(import.Player)) != null
            && ModdedRomfs.ReadGame(studio, key)?.Plain is { } his && ModdedRomfs.ReadGame(studio, ResourcePaths.Cloth(import.Player))?.Plain is { } cloth)
        {
            var player = PreviewModelLoader.Load(his);
            strands = [.. HairStrands.BonesOf(player, PreviewModelLoader.Load(made[0].Plain), cloth).Union(SkirtCloth.BonesOf(ModdedRomfs.Read(studio, ResourcePaths.Cloth(import.Player), target.Root)?.Plain))]; still = HairStrands.StillOf(player, strands);
        }
        var plan = ModelSwap.PlanImport(studio, import.Player, target.Root, made[0].Plain, null, new ModelSwap.ImportSwapOptions { CutsceneFilter = a => ModdedRomfs.Override(target.Root, a) != null, Strands = strands });
        plan.Plan.Ocarina = points.GetValueOrDefault(OcarinaHold.Point);
        List<string> held = [.. Held(points).Union(still)];
        var turns = ImportSettings.HandTurnsOf(build);
        foreach (var (path, plain) in ModelSwap.ImportFiles(studio, plan, made[0].Plain, held, turns: turns))
            made.Add((path, Anim.PlayedSets.KeepChanged(target.Root, path, plain, p => ModdedRomfs.Read(studio, p, target.Root) is { FromMod: true } f ? f.Plain : null, res.Notes)));
        res.Warnings.AddRange(plan.Warnings);
        if (MaskSeat.For(import.Player))
        {
            var leave = MaskSeat.TheUsers(target.Root, import.Player);
            EquipmentOffsets.Point? kept = points.TryGetValue(EquipmentFit.FaceBone, out var fp) ? fp : null;
            made.AddRange(MaskSeat.Make(studio, PreviewModelLoader.Load(made[0].Plain), kept, leave, res.Notes, res.Warnings));
        }
        // a mod from before the sets played as stored: its packs still asked the game to fit them a second time
        foreach (var (path, plain) in plan.Packs) made.Add((path, plain));
        Finish(made, plan.CutsceneArchives, plan.CutsceneArchives.Count == 0 ? null : ModelSwap.CutsceneKey(studio, plan.CutsceneArchives, made[0].Plain, plan.Options.CutsceneSize, turns));
        return res;

        // everything written as one change with the import's record: the files, the masks as moved, its cutscenes as they are now
        void Finish(List<(string Path, byte[] Plain)> made, List<string> scenes, string? cutscenes)
        {
        var packed = new (string Rel, byte[] File)[made.Count];
        Parallel.For(0, packed.Length, Workspace.Throttle.CpuOptions(), i => packed[i] = (made[i].Path, studio.Game.Compress(made[i].Plain, made[i].Path)));
        var changed = new List<ModWrite>();
        try
        {
            var gone = MaskSeat.For(import.Player) ? MaskSeat.TakeOut(studio, target, packed.Select(p => p.Rel)) : [];   // moved before, needs no move now: the game's own again
            changed.AddRange(gone);
            var writes = ModWrites.WriteAll(target, packed); changed.AddRange(writes); res.Written.AddRange(writes);
            BuildRecords.Amend(target.Root, key, e =>
            {
                e.Files = [.. e.Files.Except(gone.Select(g => g.RomfsPath), StringComparer.OrdinalIgnoreCase), .. packed.Select(p => p.Rel)];
                if (e.Build is not { } b) return;
                if (MaskSeat.For(import.Player)) b.Masks = MaskSeat.Record(packed);
                if (cutscenes == null) return;
                b.CutsceneKey = cutscenes; b.CutsceneHash = ImportPipeline.HashOf(packed.Where(p => scenes.Contains(p.Rel)).OrderBy(p => p.Rel, StringComparer.Ordinal).Select(p => p.File));
            });
        }
        catch { ModWrites.UndoAll(changed); throw; }
        foreach (var n in report.NotMoved) res.Warnings.Add($"equipment offset for {n}");
        foreach (var b in EquipmentOffsets.Turns(points).Keys.Where(b => b != "Pod_A" && !EquipmentOffsets.TurnHeld.Contains(b)))   // the back's turn is baked into the import's own sets
            res.Warnings.Add($"equipment: the turn of {EquipmentOffsets.PlainName(b)} shows here, but the game's animations turn it back");
        // a point that couldn't be moved isn't kept as moved: the next save would take the move back out
        var left = report.NotMoved.Select(n => n.Split(':')[0]).ToHashSet(StringComparer.Ordinal);
        EquipmentOffsets.SavePoints(target.Root, import.Fmdb, points.Where(p => !left.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal));
        }
    }

    static bool OnlyTheMasks(IReadOnlyDictionary<string, EquipmentOffsets.Point> had, IReadOnlyDictionary<string, EquipmentOffsets.Point> next)
    {
        var a = Without(had); var b = Without(next);
        return a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var q) && q == p.Value);
    }

    /// A rebuilt import's model with the points the mod keeps for it, and the tracks its turns need left out.
    public static (byte[] Model, List<string> LeaveOut) OnRebuild(byte[] model, string modRoot, string fmdb)
    {
        var points = EquipmentOffsets.Points(modRoot, fmdb);
        return (Move(model, None, points), Held(points));
    }

    static List<string> Held(IReadOnlyDictionary<string, EquipmentOffsets.Point> points) =>
        EquipmentOffsets.Turns(points).Keys.Where(b => b != EquipmentFit.FaceBone && EquipmentOffsets.TurnHeld.Contains(b)).ToList();

    static IEnumerable<string> Models(string modRoot, SwappedPlayer import) =>
        Files(modRoot, $"{import.Player}.{import.Fmdb}*.bfres.zs").Where(p => !p.Contains(import.Fmdb + "_Gear", StringComparison.Ordinal))   // the fitted and sized gear is not the body
           .Prepend(import.NewModel).Distinct(StringComparer.OrdinalIgnoreCase);

    static List<string> Files(string modRoot, string pattern)
    {
        string dir = Path.Combine(modRoot, "romfs", "Model");
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, pattern).Select(f => "Model/" + Path.GetFileName(f)).Order(StringComparer.Ordinal).ToList() : [];
    }
}
