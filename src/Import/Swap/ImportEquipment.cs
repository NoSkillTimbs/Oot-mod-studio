using System.Numerics;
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

    public static EquipmentFit.Result AutoFit(Studio studio, ModTarget target, SwappedPlayer import, CancellationToken cancel)
    {
        var model = PreviewModelLoader.Load(AsBuilt(studio, target.Root, import));
        var gear = EquipmentFit.Load(import.Player, p => ModdedRomfs.Read(studio, p, target.Root)?.Plain, p => ModdedRomfs.ReadGame(studio, p)?.Plain)
                   ?? throw new InvalidOperationException("The game's equipment or Link's model isn't in the game dump.");
        var fit = EquipmentFit.Fit(model, gear, null, cancel: cancel);
        // the masks find their own place (MaskSeat); the face point's position only adds to it
        fit.Offsets.Remove(EquipmentFit.FaceBone); fit.Turns.Remove(EquipmentFit.FaceBone);
        return fit;
    }

    /// Writes the model (and its tunic copies) with the points and the animation sets fitted to it, and keeps the points.
    public static SwapResult Apply(Studio studio, ModTarget target, SwappedPlayer import, IReadOnlyDictionary<string, EquipmentOffsets.Point> points)
    {
        var had = EquipmentOffsets.Points(target.Root, import.Fmdb);
        var res = new SwapResult(); var made = new List<(string Path, byte[] Plain)>(); var report = new PlayerModel.Report();
        foreach (var path in Models(target.Root, import))
        {
            var have = ModdedRomfs.Read(studio, path, target.Root)?.Plain ?? throw new FileNotFoundException($"{path} isn't in the mod.");
            made.Add((path, Move(have, had, points, path == import.NewModel ? report : null)));
        }
        var plan = ModelSwap.PlanImport(studio, import.Player, target.Root, made[0].Plain, null, new ModelSwap.ImportSwapOptions { CutsceneFilter = a => ModdedRomfs.Override(target.Root, a) != null });
        plan.Plan.Ocarina = points.GetValueOrDefault(OcarinaHold.Point);
        var held = Held(points);
        var turns = ImportSettings.HandTurnsOf(BuildRecords.ForMod(target.Root).GetValueOrDefault(ResourcePaths.Model(import.Player, import.Player))?.Build);
        foreach (var (path, plain) in ModelSwap.ImportFiles(studio, plan, made[0].Plain, held, turns: turns))
            made.Add((path, Anim.PlayedSets.KeepChanged(target.Root, path, plain, p => ModdedRomfs.Read(studio, p, target.Root) is { FromMod: true } f ? f.Plain : null, res.Notes)));
        res.Warnings.AddRange(plan.Warnings);
        if (MaskSeat.For(import.Player))
        {
            var leave = MaskSeat.TheUsers(target.Root, import.Player);
            EquipmentOffsets.Point? kept = points.TryGetValue(EquipmentFit.FaceBone, out var fp) ? fp : null;
            var masks = MaskSeat.Make(studio, PreviewModelLoader.Load(made[0].Plain), kept, leave, res.Notes, res.Warnings);
            made.AddRange(masks);
            // one moved before that needs no move now: the game's own again
            foreach (var rel in MaskSeat.Worn(studio.Vanilla?.Paths ?? []))
                if (!masks.Any(m => m.Rel == rel) && ModdedRomfs.Override(target.Root, rel) != null && !leave(rel) && ModdedRomfs.ReadGame(studio, rel) is { } own) made.Add((rel, own.Plain));
        }
        // a mod from before the sets played as stored: its packs still asked the game to fit them a second time
        foreach (var (path, plain) in plan.Packs) made.Add((path, plain));
        var packed = new (string, byte[])[made.Count];
        Parallel.For(0, packed.Length, Workspace.Throttle.CpuOptions(), i => packed[i] = (made[i].Path, studio.Game.Compress(made[i].Plain, made[i].Path)));
        res.Written.AddRange(ModWrites.WriteAll(target, packed));
        foreach (var n in report.NotMoved) res.Warnings.Add($"equipment offset for {n}");
        foreach (var b in EquipmentOffsets.Turns(points).Keys.Where(b => !EquipmentOffsets.TurnHeld.Contains(b)))
            res.Warnings.Add($"equipment: the turn of {EquipmentOffsets.PlainName(b)} shows here, but the game's animations turn it back");
        // a point that couldn't be moved isn't kept as moved: the next save would take the move back out
        var left = report.NotMoved.Select(n => n.Split(':')[0]).ToHashSet(StringComparer.Ordinal);
        EquipmentOffsets.SavePoints(target.Root, import.Fmdb, points.Where(p => !left.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal));
        return res;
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
