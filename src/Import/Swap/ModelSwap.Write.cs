using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Schedule;
using OotModStudio.Containers;

namespace OotModStudio.Import.Swap;

/// Writing a planned swap, and reading it back.
public static partial class ModelSwap
{
    /// Makes and writes every file of the plan (<see cref="PlannedFile.Source"/>), in the plan's order. A file the mod
    /// already has byte for byte (an animation set copy shared by several swapped actors, a swap made again) is left
    /// alone. A plan made for another mod folder is made again for this one first.
    /// <param name="progress">fraction done and the file being made (cutscene archives take a few seconds each)</param>
    /// <param name="cancel">checked before each file: a file being made is finished and written whole (with its
    /// backup, through ModWrites), and nothing after it is made. A cancelled write keeps what it wrote, says so in
    /// <see cref="SwapResult.Warnings"/> (<see cref="WasCancelled"/>), and leaves the text-box names alone.</param>
    /// A write that fails (a file held by another program, a full disk) leaves the mod as it was, its records too.
    public static SwapResult Write(Studio studio, SwapPlan plan, ModTarget target, IProgress<(double Fraction, string File)>? progress = null, CancellationToken cancel = default) =>
        ModWrites.AsOne(target, SwapRestore.SideFiles, () => WriteFiles(studio, plan, target, progress, cancel));

    static SwapResult WriteFiles(Studio studio, SwapPlan plan, ModTarget target, IProgress<(double Fraction, string File)>? progress, CancellationToken cancel)
    {
        using var working = Preview.MemoryTidy.Working();
        if (!SameRoot(plan.ModRoot, target.Root)) plan = Plan(studio, plan.TargetActor, plan.SourceActor, target.Root, plan.Options);
        // the animations changed by hand are carried over from it: one that can't be read would lose them
        if (Anim.ClipSwap.ReadRecord(target.Root) is { Unreadable: true } clips) throw new Workspace.LibraryFileUnreadableException(clips);
        var B = new SwapBaseline(new StudioSwapFiles(studio, target.Root));
        var res = new SwapResult();
        res.Notes.AddRange(plan.Notes); res.Warnings.AddRange(plan.Warnings);
        var maker = new Maker(studio, B, plan, res, cancel);
        var fitted = FitForPlayer(plan, B, maker, plan.Files, res);
        // the meter: the files fill it up to where the text pass starts (a player swap with the dialogue switch on),
        // and the text pass fills the rest, so it never runs backwards (TXT-B6)
        bool textFollows = plan.IsPlayer && plan.Options.Dialogue;
        double filesShare = textFollows ? SwapText.TextShareFrom : 1.0;
        for (int i = 0; i < plan.Files.Count; i++)
        {
            if (cancel.IsCancellationRequested)
            {
                if (maker.MadeModel) KeepOffsets(plan, target, res);
                CancelledWrites.AddOrUpdate(res, res);
                res.Warnings.Add($"Cancelled after {i} of {plan.Files.Count} planned files: {Count(res.Written.Count, "file was", "files were")} written, each whole with its backup, " +
                                 "and the rest weren't made. The text boxes keep their names. Swap again to finish it.");
                return res;
            }
            var f = plan.Files[i];
            progress?.Report((filesShare * i / plan.Files.Count, f.RomfsPath));
            if (f.Source == null || fitted.Made(f, maker) is not { } plain) continue;
            plain = CarryClipSwaps(f, plain, B, target.Root, res);
            plain = Coloured(studio, target, plan, f, plain, res);
            if (B.Files.Mod(f.RomfsPath) is { } have && have.AsSpan().SequenceEqual(plain)) { res.Unchanged.Add(f.RomfsPath); continue; }
            res.Written.Add(ModWrites.Write(studio, target, f.RomfsPath, plain));
        }
        // the player fit's files the plan doesn't make (the gear fit's armour copies and their armour packs): written
        // too, through the same session, so "Restore the game's model" takes them back with the rest
        foreach (var (path, plain) in fitted.Others(plan.Files))
        {
            if (B.Files.Mod(path) is { } have && have.AsSpan().SequenceEqual(plain)) { res.Unchanged.Add(path); continue; }
            if (B.Files.Mod(path) == null && B.Game(path) is { } g && g.AsSpan().SequenceEqual(plain)) continue;   // the game's own: nothing to write
            res.Written.Add(ModWrites.Write(studio, target, path, plain));
        }
        if (plan.TargetActor == MaskSeat.Player) res.Written.AddRange(MaskSeat.TakeOut(studio, target));   // moved for an import this swap covers
        KeepOffsets(plan, target, res);
        fitted.KeepHair(target.Root, res);
        fitted.KeepClipSteps(target.Root, plan.NewModel, res);
        // the build record (.imports.json): the Mods tab's Parts list ticks the swapped-in body's parts from it, and a
        // rebuild makes this swap again (SwapBuild)
        SwapBuild.Record(target, plan, B.Current(plan.SourceModel), res);
        progress?.Report((filesShare, ""));
        // the name plates and the text pass each read the mod's message archives: unpacked once for both (DLG-P1)
        using var keptText = Dialogue.DialogueStore.KeepModArchives();
        // the swapped character's text boxes say the name of the character it now shows (a no-op when they already do)
        try
        {
            var renamed = Dialogue.SwapNames.Changes(studio, target.Root);
            var names = Dialogue.SwapNames.Apply(studio, target);
            res.Written.AddRange(names);
            foreach (var (who, from, to) in renamed) res.Notes.Add($"{who}'s text boxes say \"{to}\" instead of \"{from}\" (ActorMsg/Npc, every language).");
        }
        catch (Exception e) { res.Warnings.Add("The name on the text boxes couldn't be changed: " + e.Message); }
        // the player's lines about Link take the new character's name and pronouns (SwapText), the meter showing the
        // text archives as they are written; with the switch off the text is left alone, and the result says when an
        // earlier swap's text is still there (DLG-C4)
        if (textFollows) SwapText.Write(studio, plan, target, res, SwapText.SubRange(progress, filesShare, 1.0));
        else if (plan.IsPlayer) SwapText.NoteWhenOff(plan, target, res);
        progress?.Report((1, ""));
        return res;
    }

    /// A swapped model with the colours the mod keeps for it (<see cref="ModelColours"/>): a swap made again, or a
    /// position saved, keeps them. Every other file, and a model with none kept, as it came.
    static byte[] Coloured(Studio studio, ModTarget target, SwapPlan plan, PlannedFile f, byte[] plain, SwapResult res)
    {
        if (f.Source is not (SwapSource.NewModel or SwapSource.TunicModel)) return plain;
        try { return ModelColours.Repaint(studio, target, plan.NewModel, plan.SourceModel, f.RomfsPath, plain, res.Written); }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            res.Warnings.Add($"The colours kept for this character couldn't be painted on {f.RomfsPath}: {e.Message}");
            return plain;
        }
    }

    /// The new model's bytes as the swap makes them, before the player fit (<see cref="PlayerFit"/>, which the write
    /// applies to a player swap's model); nothing is written.
    public static byte[] NewModel(Studio studio, SwapPlan plan, out List<string> notes)
    {
        var res = new SwapResult();
        var bytes = new Maker(studio, new SwapBaseline(new StudioSwapFiles(studio, plan.ModRoot)), plan, res).Model();
        notes = res.Notes;
        return bytes;
    }

    /// Writes only the model files of the plan: the new model and (adult player) its tunic copies. For a change that
    /// only moves bones in the model (equipment attach points), a few seconds instead of the whole swap.
    /// The swap's animation set copies written again (the renamed archives with their tracks left out), nothing else:
    /// for a mod made before a track was left out that a turned equipment point needs left out
    /// (<see cref="EquipmentOffsets.TurnHeld"/>, 1.5.4). An archive the mod already has as made is left as it is.
    public static SwapResult WriteAnimSets(Studio studio, SwapPlan plan, ModTarget target) => ModWrites.AsOne(target, SwapRestore.SideFiles, () => AnimSetFiles(studio, plan, target));

    static SwapResult AnimSetFiles(Studio studio, SwapPlan plan, ModTarget target)
    {
        if (!SameRoot(plan.ModRoot, target.Root)) plan = Plan(studio, plan.TargetActor, plan.SourceActor, target.Root, plan.Options);
        var B = new SwapBaseline(new StudioSwapFiles(studio, target.Root));
        var res = new SwapResult();
        var maker = new Maker(studio, B, plan, res);
        var archives = plan.AnimSets.Select(s => s.Archive).ToHashSet(StringComparer.Ordinal);
        foreach (var f in plan.Files.Where(f => archives.Contains(f.RomfsPath) && f.Source != null))
        {
            if (maker.Make(f.Source!) is not { } plain) continue;
            plain = CarryClipSwaps(f, plain, B, target.Root, res);
            if (B.Files.Mod(f.RomfsPath) is { } have && have.AsSpan().SequenceEqual(plain)) { res.Unchanged.Add(f.RomfsPath); continue; }
            res.Written.Add(ModWrites.Write(studio, target, f.RomfsPath, plain));
        }
        return res;
    }

    public static SwapResult WriteModel(Studio studio, SwapPlan plan, ModTarget target) => ModWrites.AsOne(target, SwapRestore.SideFiles, () => ModelFiles(studio, plan, target));

    static SwapResult ModelFiles(Studio studio, SwapPlan plan, ModTarget target)
    {
        if (!SameRoot(plan.ModRoot, target.Root)) plan = Plan(studio, plan.TargetActor, plan.SourceActor, target.Root, plan.Options);
        var B = new SwapBaseline(new StudioSwapFiles(studio, target.Root));
        var res = new SwapResult();
        var maker = new Maker(studio, B, plan, res);
        var models = plan.Files.Where(f => f.Source is SwapSource.NewModel or SwapSource.TunicModel).ToList();
        var fitted = FitForPlayer(plan, B, maker, models, res);
        foreach (var f in models)
        {
            if (fitted.Made(f, maker) is not { } plain) continue;
            plain = Coloured(studio, target, plan, f, plain, res);
            if (B.Files.Mod(f.RomfsPath) is { } have && have.AsSpan().SequenceEqual(plain)) { res.Unchanged.Add(f.RomfsPath); continue; }
            res.Written.Add(ModWrites.Write(studio, target, f.RomfsPath, plain));
        }
        // the player fit may also change files this doesn't make (the cloth, fitted from the mod's copy), as it does
        // after a whole swap: those are written too, so the model and its cloth stay fitted together
        foreach (var (path, plain) in fitted.Others(models))
        {
            if (B.Files.Mod(path) is { } have && have.AsSpan().SequenceEqual(plain)) { res.Unchanged.Add(path); continue; }
            res.Written.Add(ModWrites.Write(studio, target, path, plain));
        }
        KeepOffsets(plan, target, res);
        fitted.KeepHair(target.Root, res);
        return res;
    }

    /// A player swap's files as the player finish (<see cref="PlayerFinish"/>: the body fit, the hair over the
    /// equipment, the pack's cloth list) leaves them: the new model, its tunic copies and the plan's cloth, fitted in
    /// memory before they are written, so each file is written once, already fitted (the unfitted copy and its backup
    /// never reach the mod). The files this write makes are made here once and reused by the write; the others in the
    /// fit (WriteModel: the cloth) come from the mod's copy.
    sealed class PlayerFitted
    {
        readonly Dictionary<string, byte[]?> _made = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, byte[]> _fitted = new(StringComparer.OrdinalIgnoreCase);

        /// The bytes to write for a planned file: fitted, else made (once).
        public byte[]? Made(PlannedFile f, Maker maker)
        {
            if (_fitted.TryGetValue(f.RomfsPath, out var fit)) return fit;
            if (_made.TryGetValue(f.RomfsPath, out var made)) return made;
            return f.Source == null ? null : maker.Make(f.Source);
        }

        /// Files the fit changed that are not among <paramref name="written"/>.
        public IEnumerable<(string Path, byte[] Plain)> Others(IEnumerable<PlannedFile> written)
        {
            var mine = written.Select(f => f.RomfsPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return _fitted.Where(kv => !mine.Contains(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value));
        }

        internal void Keep(string path, byte[]? made) => _made[path] = made;
        internal void Fit(string path, byte[] plain) => _fitted[path] = plain;

        /// What the hair fit asks to be kept beside the mod once its cloth is there (<see cref="PlayerFinish.Outcome.Kept"/>).
        internal HairOverEquipment.Kept? Hair { get; set; }

        /// The clip fix's steps for the mod's .import-adjust.json (null: the check didn't run).
        internal List<OotModStudio.Import.Fit.ImportAdjust.Step>? ClipSteps { get; set; }

        /// Keeps the clip fix's steps beside the mod (as an import does), so the list shows them and a rebuild
        /// replays the user's choices. Nothing is written when there are none and the mod has no record.
        public void KeepClipSteps(string modRoot, string model, SwapResult res)
        {
            if (ClipSteps == null) return;
            if (ClipSteps.Count == 0 && !File.Exists(OotModStudio.Import.Fit.ImportAdjust.PathFor(modRoot))) return;
            if (!OotModStudio.Import.Fit.ImportAdjust.SaveSteps(modRoot, model, ClipSteps, out var problem) && problem != null)
                res.Warnings.Add($"clip fix: its steps couldn't be kept beside the mod ({problem}); the list won't show them");
        }

        /// Keeps the hair cloth's own ranges in the mod (<see cref="HairFitStore"/>) when this write left the cloth
        /// there (written, or already the same): a write cancelled before its cloth keeps nothing.
        public void KeepHair(string modRoot, SwapResult res)
        {
            if (Hair is not { } h || !(res.Written.Any(w => string.Equals(w.RomfsPath, h.ClothPath, StringComparison.OrdinalIgnoreCase)) || res.Unchanged.Contains(h.ClothPath, StringComparer.OrdinalIgnoreCase))) return;
            try { PlayerFinish.Keep(modRoot, h); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { res.Warnings.Add($"hair over the equipment: the hair's own ranges couldn't be kept in the mod ({e.Message}); a later fit starts from the ranges in the file"); }
        }
    }

    /// The cloth files a player fit takes (Phive/Cloth/&lt;name&gt;.….bphcl).
    static bool IsPlayerFitCloth(string romfsPath) =>
        System.Text.RegularExpressions.Regex.IsMatch(romfsPath.Replace('\\', '/'), @"^Phive/Cloth/[^/.]+\.[^/]*bphcl$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// The swap's adapter of <see cref="PlayerFinish"/> (a whole swap's write, and the Position panel's model write):
    /// the plan's files in (made once here, reused by the write; the files this write doesn't make, from the mod),
    /// every file a step put out kept for the write, which compares each with the mod's copy. The policy is the plan's
    /// (<see cref="SwapOptions.Fit"/>). The equipment placement is already in the model (Maker.Model fits it while
    /// making it, before the body fit: FIT-C2), so PlayerFinish's placement step has nothing to do here.
    static PlayerFitted FitForPlayer(SwapPlan plan, SwapBaseline B, Maker maker, IEnumerable<PlannedFile> making, SwapResult res)
    {
        var r = new PlayerFitted();
        if (plan.Player is not { } player || plan.LinkOnLink) return r;   // the game's own Link is used as he is
        try
        {
            var mine = making.GroupBy(f => f.RomfsPath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var tunics = plan.Files.Where(f => f.Source is SwapSource.TunicModel).Select(f => f.RomfsPath).ToList();
            var cloth = plan.Files.Select(f => f.RomfsPath).Where(IsPlayerFitCloth).ToList();
            byte[]? Made(string p)
            {
                byte[]? bytes = null;
                if (mine.TryGetValue(p, out var f) && f.Source != null) { bytes = maker.Make(f.Source); r.Keep(p, bytes); }
                return bytes ?? B.Files.Mod(p);
            }
            var madeOnce = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in new[] { plan.NewModel }.Concat(tunics).Concat(cloth).Distinct(StringComparer.OrdinalIgnoreCase))
                if (Made(p) is { } bytes) files[p] = bytes;
            // the hair: from the plan's own cloth copy when this write makes the cloth (a whole swap) or the mod's cloth
            // is that copy; from the mod's own cloth (a mod author's) when it isn't (HairOverEquipment.SwapCloth)
            var hair = HairOverEquipment.SwapCloth(plan, B, makesCloth: HairOverEquipment.PlayerCloth(plan) is { } hairCloth && mine.ContainsKey(hairCloth), res, out var start);
            if (hair != null && start != null) files[hair.Path] = start;
            string pack = ResourcePaths.ActorPack(player);
            var done = PlayerFinish.Run(new PlayerFinish.Inputs
            {
                Player = player, Character = new PlayerFit.Character(plan.NewModel, tunics, cloth), Files = files, Hair = hair,
                Pack = hair == null ? null : mine.TryGetValue(pack, out var pf) && pf.Source != null ? maker.Make(pf.Source) : B.Files.Mod(pack),
                Placement = new PlayerFinish.Placement { BackTurn = plan.AttachTurns.GetValueOrDefault("Pod_A") },
                Current = B.Current, Game = B.Game, Policy = plan.Options.Fit,
                // a planned file (the player's packs the clip fix adds its hide groups to) as this write makes it
                Planned = p => mine.TryGetValue(p, out var pf2) && pf2.Source != null ? (madeOnce.TryGetValue(p, out var mo) ? mo : madeOnce[p] = Made(p)) : null,
                // the clip fix and the gear fit only when the gear fit is asked for (--clip-shrink; off by default since
                // an in-game test failed): else check-only, as before the gear fit
                FixClips = plan.Options.Fit.ClipShrink ? true : null, Adjust = OotModStudio.Import.Fit.ImportAdjust.For(plan.ModRoot, plan.NewModel),
            });
            r.ClipSteps = plan.Options.Fit.ClipShrink ? done.Clips?.Steps.ToList() : null;   // kept only when the fit ran
            foreach (var p in done.Produced) r.Fit(p, done.Final(p)!);
            res.Notes.AddRange(done.BodyNotes());
            res.Notes.AddRange(done.Notes);
            res.Warnings.AddRange(done.Warnings);
            r.Hair = done.Kept;
        }
        catch (Exception e) { res.Warnings.Add(PlayerFit.NotFitted(plan.NewModel, e.Message, "written") + " Swap again to retry."); }
        return r;
    }

    /// Offsets given for the swap (not read from the mod), and the ones the equipment fit found, are kept in the mod
    /// with their states, so making the swap again keeps them (and the Position panel starts from them):
    /// <see cref="EquipmentOffsets.TryKeep"/>. When they couldn't be kept (the mod's offsets file can't be read) the
    /// reason goes into the swap's result: the plan's warnings were copied into it before this runs, so one added
    /// to the plan now would never reach the user.
    static void KeepOffsets(SwapPlan plan, ModTarget target, SwapResult res)
    {
        if (!EquipmentOffsets.TryKeep(target.Root, plan, out var p) && p != null) res.Warnings.Add(p);
    }

    /// A renamed animation set copy made again (a re-swap, the Position panel's re-copy of the swap's sets) keeps the
    /// clip swaps recorded for it (Anim.ClipSwap's .animation-swaps.json): the recorded clips the mod's previous copy
    /// has are carried into the new copy (<see cref="Anim.PlayedSets.CarryOver"/>, B2), before the "unchanged" compare.
    static byte[] CarryClipSwaps(PlannedFile f, byte[] plain, SwapBaseline B, string modRoot, SwapResult res)
    {
        if (f.Source is not SwapSource.Renamed || !f.RomfsPath.EndsWith(".anim.bfres.zs", StringComparison.OrdinalIgnoreCase)) return plain;
        return Anim.PlayedSets.KeepChanged(modRoot, f.RomfsPath, plain, B.Files.Mod, res.Notes);
    }
    /// The write stopped at a Cancel before the end of its plan (its Warnings say how far it got).
    public static bool WasCancelled(SwapResult result) => CancelledWrites.TryGetValue(result, out _);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SwapResult, SwapResult> CancelledWrites = new();

    static string Count(int n, string one, string many) => n == 1 ? "1 " + one : $"{n} {many}";

    /// Makes the bytes of each planned file through the swap baseline of the mod being written.
    sealed class Maker(Studio studio, SwapBaseline B, SwapPlan plan, SwapResult res, CancellationToken cancel = default)
    {
        byte[]? _model;
        /// The new model has been made (and so has its attach offsets).
        public bool MadeModel => _model != null;
        Preview.PreviewModel? _from, _to;
        readonly Dictionary<string, (double Hue, double Saturation)> _colours = new(StringComparer.Ordinal);

        public byte[]? Make(SwapSource source) => source switch
        {
            SwapSource.Built b => b.Plain.ToArray(),   // a copy: the plan may be the built-swap memory's, and a step may patch what it gets
            SwapSource.Copied c => c.Needs != null && !B.Exists(c.Needs) ? null : B.Current(c.From),
            SwapSource.Renamed r => Renamed(r),
            // the Kokiri tint: the player model's textures pointed at their Kokiri copies (PlayerTunics); the tunic copies are made from the untinted model
            SwapSource.NewModel => plan.KokiriLook is { } kokiri ? PlayerTunics.ModelCopy(Model(), plan.ModelProject, kokiri, _ => true, out _) : Model(),
            SwapSource.ModelAsSkeleton m => B.Game(m.From) is { } g ? BfresNames.Rename(g, m.NewFileName, "Skeleton") : Missing($"{m.From} not found: its animation set can't be retargeted"),
            SwapSource.TunicTexture t => TunicTexture(t),
            SwapSource.TunicModel t => TunicModel(t),
            SwapSource.Cutscene c => Cutscene(c),
            SwapSource.Flown f => Flown(f),
            SwapSource.NewModelAsSkeleton m => BfresNames.Rename(Model(), m.NewFileName, "Skeleton"),
            _ => throw new NotSupportedException(source.GetType().Name),
        };

        byte[]? Missing(string warning) { lock (res) res.Warnings.Add(warning); return null; }

        byte[] Ocarina(byte[] archive) => plan.Ocarina is { } at && plan.Player is { } player ? OcarinaHold.Nudge(archive, player, at, B.Game) : archive;

        byte[]? Renamed(SwapSource.Renamed r)
        {
            if (r.Needs != null && !B.Exists(r.Needs)) return null;
            var src = r.GameCopy ? B.Game(r.From) : B.Current(r.From);
            return src == null ? Missing(r.Missing) : Ocarina(SwapTracks.RenameArchive(src, r.NewName, r.Unbind));
        }

        public byte[] Model()
        {
            if (_model != null) return _model;
            if (plan.FitsEquipment && plan.EquipmentFitted == null && plan.Player is { } player)
            {
                // the equipment fit: the model made with Link's placement, the equipment hung on it in Link's poses,
                // then the model made again with the attach bones moved (EquipmentFit). Only the attach points the mod
                // has never set are fitted: what it keeps (fitted before, set by hand, reset) stays (FIT-C1). It
                // measures the model before the player fit (PlayerFit); see EquipmentFit (FIT-C2).
                var kept = new Dictionary<string, System.Numerics.Vector3>(plan.AttachOffsets, StringComparer.Ordinal);   // the kept moves, as planned (bones the model has)
                var keptTurns = new Dictionary<string, System.Numerics.Vector3>(plan.AttachTurns, StringComparer.Ordinal);
                byte[]? plain = null;
                try
                {
                    // the equipment and the fit from the built-swap memory when their inputs are as they were (SwapMemory)
                    var (gear0, gearId) = SwapMemory.Gear(player, B);
                    var gear = gear0 ?? throw new FileNotFoundException("the game's equipment or Link's model");
                    var open = EquipmentFit.Points(gear).Where(b => !plan.KeptAttach.ContainsKey(b)).ToList();
                    if (open.Count == 0) plan.EquipmentFitted = new EquipmentFit.Result();   // every point is kept: nothing to fit
                    else
                    {
                        plain = Build(new Dictionary<string, System.Numerics.Vector3>(), new Dictionary<string, System.Numerics.Vector3>());
                        var model = Preview.PreviewModelLoader.Load(plain);
                        var dropped = plan.AnimSets.SelectMany(s => s.DroppedTracks).ToHashSet(StringComparer.Ordinal);
                        string fitKey = new SwapMemory.Key().Add("fit").Add(plain).Add(gearId.ToString()).Add(dropped.Order(StringComparer.Ordinal)).Add(open).ToString();
                        var fit = SwapMemory.Fit(fitKey, () => EquipmentFit.Fit(model, gear, dropped, open, cancel));
                        plan.EquipmentFitted = fit;
                        plan.AttachOffsets.Clear();
                        foreach (var (bone, d) in kept) plan.AttachOffsets[bone] = d;
                        plan.AttachTurns.Clear();
                        foreach (var (bone, r) in keptTurns) plan.AttachTurns[bone] = r;
                        foreach (var bone in fit.Looked) plan.FittedAttach[bone] = System.Numerics.Vector3.Zero;
                        foreach (var (bone, d) in fit.Offsets)
                            if (EquipmentFit.Skinned(model, bone)) res.Notes.Add($"equipment fit: {bone} left as it is: it has skinned vertices, so moving it would move the mesh");
                            else plan.AttachOffsets[bone] = plan.FittedAttach[bone] = d;
                        // the face point's turn (masks): a skinned bone was said above, or has no move and is said here
                        foreach (var (bone, r) in fit.Turns)
                            if (EquipmentFit.Skinned(model, bone)) { if (!fit.Offsets.ContainsKey(bone)) res.Notes.Add($"equipment fit: {bone} left as it is: it has skinned vertices, so turning it would move the mesh"); }
                            else { plan.AttachTurns[bone] = plan.FittedTurns[bone] = r; plan.FittedAttach.TryAdd(bone, System.Numerics.Vector3.Zero); }
                        foreach (var n in fit.Notes) res.Notes.Add(n);
                        if (plan.KeptAttach.Count > 0)
                            res.Notes.Add($"equipment fit: kept as the mod has them: {string.Join(", ", plan.KeptAttach.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{EquipmentOffsets.PlainName(k.Key)} {EquipmentOffsets.Words(k.Value.State).ToLowerInvariant()}"))}");
                        res.Notes.Add(fit.Offsets.Count == 0
                            ? "equipment fit: the equipment sits on the new model as on Link (nothing moved)"
                            : $"equipment fit: deepest into the body {fit.WorstBeforeCm:0.0} cm past Link's own before the fit, {Math.Max(0, fit.WorstAfterCm):0.0} cm after");
                    }
                }
                catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or NullReferenceException or OperationCanceledException)
                {
                    plan.EquipmentFitted = new EquipmentFit.Result();
                    plan.FittedAttach.Clear();
                    plan.FittedTurns.Clear();
                    plan.AttachOffsets.Clear();
                    foreach (var (bone, d) in kept) plan.AttachOffsets[bone] = d;
                    plan.AttachTurns.Clear();
                    foreach (var (bone, r) in keptTurns) plan.AttachTurns[bone] = r;
                    res.Warnings.Add(e is OperationCanceledException
                        ? "The equipment fit was cancelled: the attach points the mod didn't keep have Link's placement."
                        : $"The equipment couldn't be fitted to the new model ({e.Message}); it keeps Link's placement.");
                }
                if (plan.AttachOffsets.Count == 0 && plan.AttachTurns.Count == 0 && plain != null) return _model = plain;
            }
            return _model = Build(plan.AttachOffsets, plan.AttachTurns);
        }

        /// The new model with these attach moves and turns: from the built-swap memory when every input (the source
        /// model's and the donor's bytes, the bones, renames, moves, turns, axis turns and parts left out) is the same
        /// (<see cref="SwapMemory.ModelBytes"/>), else made (and its notes said either way).
        byte[] Build(IReadOnlyDictionary<string, System.Numerics.Vector3> offsets, IReadOnlyDictionary<string, System.Numerics.Vector3> turns)
        {
            var source = B.Current(plan.SourceModel) ?? throw new FileNotFoundException(plan.SourceModel);
            var donor = B.Game(plan.TargetModel) ?? throw new FileNotFoundException(plan.TargetModel);
            var added = plan.AddedBones.Select(b => b.Bone).ToList();
            // a bone the source's weapon is still on (kept in the Parts list) stays where it is
            bool unarmed = plan.LeftOut.Contains(HeldWeapon.Part);
            var placed = plan.PlacedBones.Select(b => b.Bone).Where(b => unarmed || !plan.SourceHolds.Contains(b)).ToList();
            string key = new SwapMemory.Key().Add("model").Add(source).Add(donor).Add(added).Add(placed).Add(plan.ModelProject).Add(plan.Fmdb).Add(plan.NewModel)
                .Add(plan.MaterialRenames).Add(offsets).Add(turns).Add(plan.AxisTurns.Select(t => t.ToString())).Add(plan.LeftOut.Order(StringComparer.Ordinal)).Add(plan.Reparented.Select(r => r.ToString())).ToString();
            return SwapMemory.ModelBytes(key, notes =>
            {
                // the parts left out go first, from the source model: every copy made from the new model lacks them
                var from = SwapLeaveOut.Apply(source, plan.NewModel, plan.LeftOut, notes);
                var model = PlayerModel.Build(from, donor, added, placed, plan.ModelProject, plan.Fmdb, out var rep, plan.MaterialRenames, offsets, turns);
                notes.Add($"model: {rep.BonesBefore} -> {rep.BonesAfter} bones, {rep.Smooth} smooth + {rep.Rigid} rigid matrices (unchanged)");
                if (plan.AxisTurns.Count > 0)
                {
                    var keep = added.Concat(placed).ToHashSet(StringComparer.Ordinal);
                    model = SwapAxes.Apply(model, plan.AxisTurns, out var ar, keep);
                    notes.Add($"model: {string.Join(", ", ar.Turned)} given the target's axes ({ar.Locals} bone transforms, {ar.InverseBinds} inverse binds rewritten; every vertex unchanged)");
                }
                // last: the bones' places are read from the model as it now is
                model = SwapParents.Apply(model, plan.Reparented);
                if (rep.Moved.Count > 0) notes.Add($"model: equipment attach bone(s) moved: {string.Join("; ", rep.Moved.Select(b => $"{b} {EquipmentOffsets.Cm(offsets.GetValueOrDefault(b))}{(turns.TryGetValue(b, out var r) ? " turned " + EquipmentOffsets.Deg(r) : "")}"))}");
                foreach (var n in rep.NotMoved) notes.Add("model: equipment offset left out: " + n);
                return plan.WeaponBones.Count > 0 ? HeldWeapon.Give(model, donor, plan.NewModel, notes) : model;
            }, res.Notes);
        }

        byte[]? Flown(SwapSource.Flown f)
        {
            if (B.Game(f.From) is not { } src) return Missing($"{f.From} not found: the model plays none of its clips");
            _from ??= Preview.PreviewModelLoader.Load(B.Game(plan.TargetModel)!);
            _to ??= Preview.PreviewModelLoader.Load(Model());
            return Ocarina(CutsceneRetarget.Bake(BfresNames.Rename(src, f.NewName), _from, _to, out _));
        }

        byte[]? Cutscene(SwapSource.Cutscene c)
        {
            if (B.Game(c.From) is not { } src) return Missing($"{c.From} not found: left as it is");
            _from ??= Preview.PreviewModelLoader.Load(B.Game(plan.TargetModel)!);
            _to ??= Preview.PreviewModelLoader.Load(Model());
            try
            {
                var baked = CutsceneRetarget.Bake(src, _from, _to, out var report, plan.Options.CutsceneSize);
                foreach (var k in report.Kept) res.Notes.Add($"{c.From}: {k} (kept as it is)");
                return Ocarina(baked);
            }
            catch (Exception e) { return Missing($"{c.From}: couldn't be retargeted ({e.Message}); the game's clips play as they are"); }
        }

        (double Hue, double Saturation) Colour(string variant)
        {
            if (!_colours.TryGetValue(variant, out var c)) _colours[variant] = c = PlayerTunics.TunicColour(studio, variant);
            return c;
        }

        byte[]? TunicTexture(SwapSource.TunicTexture t)
        {
            string from = ResourcePaths.Texture(t.From);
            if (B.Current(from) is not { } src) return Missing($"{from} not found: the {t.Tunic.Variant} tunic keeps that texture's colours");
            return PlayerTunics.Make(src, t.Tunic, t.From, t.To, Colour(t.Tunic.Variant));   // clothing, accent or iris (PlayerTunics)
        }

        /// The player model under the tunic's name; its clothes point at the recoloured copies of the textures the
        /// mod has (a missing one keeps its colours, see <see cref="TunicTexture"/>).
        byte[] TunicModel(SwapSource.TunicModel tm)
        {
            var t = tm.Tunic;
            var bytes = PlayerTunics.ModelCopy(Model(), plan.ModelProject, t, n => B.Exists(ResourcePaths.Texture(n)), out int have);
            res.Notes.Add($"{t.Variant} tunic: {t.Fmdb}, {have} texture(s) turned to hue {t.Hue ?? Colour(t.Variant).Hue:0} degrees");
            return bytes;
        }
    }

    /// Reads back everything the swap wrote and checks it: every file is in the mod and loads (models, skeletons,
    /// archives, sequence files), packs parse and keep every member the game's had, the new model keeps the source's
    /// skinning matrices, is named as its ModelInfo says and has its renamed materials, every retargeted set has a
    /// skeleton named Skeleton, and the model check (<c>ModelHealth</c>) finds no problem.
    public static List<string> Verify(Studio studio, SwapPlan plan, string modRoot)
    {
        var files = new StudioSwapFiles(studio, modRoot);
        var problems = new List<string>();
        foreach (var f in plan.Files)
        {
            if (files.Mod(f.RomfsPath) is not { } plain) { problems.Add($"{f.RomfsPath}: not in the mod"); continue; }
            try
            {
                if (f.RomfsPath.EndsWith(".anim.bfres.zs", StringComparison.Ordinal)) { if (Preview.Animation.AnimationArchive.Load(plain).Skeletal.Count == 0) problems.Add($"{f.RomfsPath}: empty"); }
                else if (f.RomfsPath.Contains(".bfres")) { var r = Preview.ResLoader.Load(plain); if (r.Models.Count == 0 && r.SkeletalAnims.Count == 0) problems.Add($"{f.RomfsPath}: empty"); }
                else if (f.RomfsPath.EndsWith(".pack.zs", StringComparison.Ordinal))
                {
                    var members = GameSarc.Read(plain);
                    var game = files.Game(f.RomfsPath) is { } v ? GameSarc.Read(v) : new Dictionary<string, byte[]>();
                    // documents the swap wrote or copied in (unchanged game members are left alone: a few use node types the reader doesn't know)
                    foreach (var (n, b) in members)
                        if (Containers.GameByml.IsByml(b) && !(game.TryGetValue(n, out var gb) && gb.AsSpan().SequenceEqual(b)))
                            try { BymlDoc.Parse(b); } catch (Exception e) { problems.Add($"{f.RomfsPath}:{n}: {e.Message}"); }
                    foreach (var m in game.Keys) if (!members.ContainsKey(m)) problems.Add($"{f.RomfsPath}: lost member {m}");
                    // the helper bone settings re-expressed for the turned bone axes (SwapAxes.Helper) are there
                    if (f.Source is SwapSource.Built built)
                        foreach (var n in SwapFrames.MissingHelpers(plan, built.Plain, members))
                            problems.Add($"{f.RomfsPath}: no {n} (the helper bone settings for the turned bone axes); the mod's helper bones measure in other frames than its model");
                }
                else if (f.RomfsPath.EndsWith(".asb.zs", StringComparison.Ordinal)) AsbFile.Parse(plain);
            }
            catch (Exception e) { problems.Add($"{f.RomfsPath}: {e.Message}"); }
        }
        try
        {
            var plain = files.Mod(plan.NewModel)!;
            var m = Preview.ResLoader.Load(plain).Models[0];
            int mats = m.Skeleton.Bones.Count(b => b.SmoothMatrixIndex >= 0) + m.Skeleton.Bones.Count(b => b.RigidMatrixIndex >= 0);
            if (mats != plan.SourceMatrices + plan.WeaponMatrices) problems.Add($"model: {mats} skinning matrices, the source has {plan.SourceMatrices}");
            if (m.Name != plan.Fmdb) problems.Add($"model: named {m.Name}, expected {plan.Fmdb}");
            foreach (var (_, to) in plan.MaterialRenames) if (!m.Materials.Any(x => x.Name == to)) problems.Add($"model: no material {to}");
            foreach (var h in OotModStudio.Import.Write.ModelHealth.Check(plain, files.Game(plan.SourceModel)).Where(h => h.Severity == SwapSeverity.Problem))
                problems.Add($"model check: {h.Text}");
            // its frames are the plan's: bones the plan turns rest in the target's axes (SwapFrames)
            if (SwapFrames.ModelLayout(plan, plain, out var own) is SwapFrames.Layout.OwnAxes or SwapFrames.Layout.Mixed)
                problems.Add($"model: {string.Join(", ", own)} rest in the source's own axes, but the plan gives them the target's (the mod was made before the bone axis fix or with --keep-axes): plan it with FixAxes off, or make the swap again");
        }
        catch (Exception e) { problems.Add($"model: {e.Message}"); }
        foreach (var s in plan.AnimSets)
        {
            if (files.Mod(s.Skeleton) is not { } sk) { problems.Add($"{s.Project}: no retarget skeleton"); continue; }
            try { if (Preview.ResLoader.Load(sk).Models.FirstOrDefault()?.Name != "Skeleton") problems.Add($"{s.Skeleton}: its model isn't named Skeleton"); }
            catch (Exception e) { problems.Add($"{s.Skeleton}: {e.Message}"); }
        }
        return problems;
    }

    static bool SameRoot(string? a, string b) => a != null && Path.GetFullPath(a).TrimEnd('\\', '/').Equals(Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
