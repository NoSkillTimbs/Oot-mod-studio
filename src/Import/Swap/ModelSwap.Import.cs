using OotModStudio.Catalog;
using OotModStudio.Containers;
using OotModStudio.Mods;
using static OotModStudio.Catalog.ActorPacks;   // pack editing: Doc, Merged, Put, Clone

namespace OotModStudio.Import.Swap;

/// An import onto the player written like a player swap.
/// An import that keeps its own skeleton (ImportPipeline's own-shape fit) can't play the player's animation sets as
/// stored: every one of their 3,102 clips stores a translation for every bone, Link's lengths, which would pull the
/// model's own joints back to his (measured: the forearm 19.4 -> 24.5 cm, the soles 5.7 cm into the floor). A player
/// swap has the answer: its model under a name of its own, and the player's sets as renamed copies, here baked
/// onto the model's own bones and played as stored (<see cref="AsStored"/>).
///
/// This is the swap's ADAPTER for an import source (a model the import built, not a game character's): it calls the
/// swap's own set planning (<see cref="PlanAnimSets"/>: which sets are copied, their names, their skeletons and events),
/// its size step (<see cref="PlanSize"/>: no RetargetScale on the player, the pause-menu player the same), its file
/// maker (renamed archives with tracks left out) and its cutscene re-fit (<see cref="CutsceneRetarget"/>),
/// and differs only where an import differs from a game character:
///  * the model: the import's built file under <see cref="ImportFmdb"/> in the player's own project (its textures are
///    written under the player's names, so they load as Link's do); no source actor, no added bones, no axes to turn
///    (the import's bones rest as Link's: only its joints moved), no face clips;
///  * the player's pack: only ModelInfo and AnimationParam are new (named after the model), the rest of the pack is
///    the import's (its ControllerSet, cloth and EquipmentUserParam: the import's own finish edits those);
///  * the inventory player (PouchPlayer_*): the same model and set entries, the swap's size step.
/// Stage-1 seam: a later clean-up should give the swap's PlanPlayerPack and this one shared member-writing (the
/// ModelInfo / AnimationParam / pouch part of PlanPlayerPack is the same rule written twice).
public static partial class ModelSwap
{
    /// The name an import's set copies and model take: Import__Adult_01_Animation, Player_Import_Adult.
    public const string ImportName = "Import";

    /// The import's model name on the player (its fmdb): Player_Import_Adult / Player_Import_Child.
    public static string ImportFmdb(string player) => $"Player_{ImportName}_{(player == "Player_Adult" ? "Adult" : "Child")}";

    /// The import's model file on the player: Model/Player_Adult.Player_Import_Adult.bfres.zs.
    public static string ImportModelPath(string player) => ResourcePaths.Model(player, ImportFmdb(player));

    /// The choices of an import written like a swap (the swap's own: <see cref="SwapOptions.Cutscenes"/>, its filter).
    public sealed record ImportSwapOptions
    {
        /// Re-fit Link's cutscene clip archives onto the model offline (the game doesn't retarget them).
        public bool Cutscenes { get; init; } = true;
        /// Only the cutscene archives this accepts (romfs path); null: all of them.
        public Func<string, bool>? CutsceneFilter { get; init; }
        /// The model shown at Link's size in the re-fitted cutscenes (<see cref="SwapOptions.CutsceneSize"/>).
        public bool CutsceneSize { get; init; } = true;
        /// The bones that carry the model's own hair and tail (<see cref="Physics.HairStrands.Bones"/>): the helper-bone
        /// document holds them where the model has them.
        public IReadOnlyCollection<string> Strands { get; init; } = [];
    }

    /// Planned before the player's finish: the packs (the player's and the inventory player's) with the model and set
    /// entries, and the sets to copy.
    public sealed class ImportSwap
    {
        public required string Player { get; init; }
        public required string ModelPath { get; init; }
        public required string Fmdb { get; init; }
        internal SwapPlan Plan { get; init; } = null!;
        internal SwapBaseline Baseline { get; init; } = null!;
        internal List<string> AllSets { get; init; } = [];
        public ImportSwapOptions Options { get; init; } = new();
        /// romfs path -> plain: the player's pack and the inventory player's, as this step leaves them.
        public Dictionary<string, byte[]> Packs { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// The renamed set copies the packs name (the game's set -> the copy's project).
        public IReadOnlyList<AnimSetCopy> Sets => Plan.AnimSets;
        public List<string> Notes { get; } = [];
        public List<string> Warnings { get; } = [];
        /// The cutscene archives the set-up re-fits (romfs paths, sorted; filled by <see cref="ImportFiles"/>).
        public List<string> CutsceneArchives { get; } = [];
    }

    /// Plans the import as a player swap: the model's name, the set copies, and the player's and inventory player's
    /// packs pointing at both. <paramref name="playerPack"/> is the player's pack as the import's build has it so far
    /// (its cloth list, say), or null for the mod's else the game's; <paramref name="model"/> the built model (plain,
    /// already named <see cref="ImportFmdb"/>), measured for the size step.
    public static ImportSwap PlanImport(Studio studio, string player, string modRoot, byte[] model, byte[]? playerPack, ImportSwapOptions? options = null)
    {
        if (!IsPlayer(player)) throw new ArgumentException($"{player} isn't the player");
        if (studio.Vanilla == null) throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        options ??= new ImportSwapOptions();
        var B = new SwapBaseline(new StudioSwapFiles(studio, modRoot));
        string F = ImportFmdb(player), targetModel = ResourcePaths.Model(player, player);
        var plan = new SwapPlan
        {
            TargetActor = player, SourceActor = ImportName, ModRoot = modRoot, Options = new SwapOptions { Cutscenes = options.Cutscenes, CutsceneFilter = options.CutsceneFilter, CutsceneSize = options.CutsceneSize },
            Name = ImportName, ModelProject = player, Fmdb = F, SourceModel = ResourcePaths.Model(player, F), TargetModel = targetModel,
        };

        // the player's pack: the import's container (its other edits kept), the game's documents for what is rewritten
        string packPath = ResourcePaths.ActorPack(player);
        var gamePlain = B.Game(packPath) ?? throw new FileNotFoundException($"No actor pack {packPath}");
        var current = playerPack ?? B.Current(packPath)!;
        var pack = new PackEdit(packPath, current, GameSarc.Read(current), GameSarc.Read(gamePlain));
        var gameComps = (Dictionary<string, object?>)(Merged(pack.Game, ResourcePaths.ActorParamMember(player))?["Components"] ?? throw new InvalidDataException($"{packPath} has no ActorParam for {player}"));
        var tComps = Components(pack.Game, player)!;

        // the sets: the swap's own rule (nothing left out here; a turned attach point's tracks are left out when the
        // copies are made, see ImportFiles)
        var entries = PlanAnimSets(B, plan, pack.Game, tComps, player, targetModel, [], out var allSets);
        foreach (var e in entries.OfType<Dictionary<string, object?>>().Where(e => plan.AnimSets.Any(s => s.Project == e.GetValueOrDefault("ModelProjectName") as string))) AsStored(e);
        var res = new ImportSwap { Player = player, ModelPath = plan.NewModel, Fmdb = F, Plan = plan, Baseline = B, AllSets = allSets, Options = options };

        string Ref(Dictionary<string, object?> comps, string key) => ResourcePaths.Member((string)comps[key]!);
        string mi = $"Component/ModelInfo/{F}.engine__component__ModelInfo.bgyml", ap = $"Component/AnimationParam/{F}.engine__component__AnimationParam.bgyml";
        var miDoc = Clone(Doc(pack.Game, Ref(gameComps, "ModelInfoRef"))!);
        miDoc["FmdbName"] = F; miDoc["ModelProjectName"] = player;
        var apDoc = Clone(Doc(pack.Game, Ref(gameComps, "AnimationRef"))!);
        apDoc["AnimationResources"] = entries;
        var files = pack.Files;
        string actorKey = ResourcePaths.ActorParamMember(player);
        var actorDoc = Clone(Doc(pack.Before, actorKey) ?? Doc(pack.Game, actorKey) ?? throw new InvalidDataException($"{packPath} has no {actorKey}"));
        if (actorDoc.GetValueOrDefault("Components") is not Dictionary<string, object?> comps) actorDoc["Components"] = comps = new Dictionary<string, object?>(StringComparer.Ordinal);
        Put(files, mi, miDoc, pack.Before); Put(files, ap, apDoc, pack.Before);
        comps["ModelInfoRef"] = ResourcePaths.PackRef(mi); comps["AnimationRef"] = ResourcePaths.PackRef(ap);
        // size: measured; the player gets no RetargetScale (the game fits the clips to the model's height itself)
        var sizeClips = PlanSize(B, plan, pack, player, comps, model, B.Game(targetModel)!, PlayerScales, out float ownPelvis, out float linkPelvis, out double factor);
        // the helper bones: the game puts each one at its document's place in its base bone every frame, so the
        // document follows the model's own joints (Build.JointHelperSeat.ReExpress), on both players
        var linkModel = Preview.PreviewModelLoader.Load(B.Game(targetModel)!);
        var builtModel = Preview.PreviewModelLoader.Load(model);
        if (OwnHelpers(pack, comps, gameComps, F, linkModel, builtModel, options.Strands) is { } helperNote) res.Notes.Add(helperNote);
        Put(files, actorKey, actorDoc, pack.Before);
        res.Packs[packPath] = pack.Write();
        res.Notes.Add($"written like a player swap: the model is {plan.NewModel}; the player plays {plan.AnimSets.Count} of Link's animation sets as renamed copies fitted to the model's own joints ({string.Join(", ", plan.AnimSets.Select(s => s.Project))}){(plan.KeptSets.Count > 0 ? $"; kept as they are: {string.Join(", ", plan.KeptSets)}" : "")}");
        if (plan.Size is { } z) res.Notes.Add(SwapSize.DescribePlayer("The model", z.Model, z.Skeleton, z.Ratio));

        // the inventory player: the same model and sets, the same size step
        string pouch = plan.Pouch!, pouchPath = ResourcePaths.ActorPack(pouch);
        if (B.Exists(pouchPath))
        {
            var pp = B.Pack(pouchPath);
            var pActorKey = ResourcePaths.ActorParamMember(pouch);
            var pActor = Clone(Doc(pp.Before, pActorKey) ?? Doc(pp.Game, pActorKey)!);
            if (pActor.GetValueOrDefault("Components") is not Dictionary<string, object?> pComps) pActor["Components"] = pComps = new Dictionary<string, object?>(StringComparer.Ordinal);
            var gpComps = (Dictionary<string, object?>)Merged(pp.Game, pActorKey)!["Components"]!;
            var pMi = Clone(Doc(pp.Game, Ref(gpComps, "ModelInfoRef")) ?? miDoc);
            pMi["FmdbName"] = F; pMi["ModelProjectName"] = player;
            Put(pp.Files, mi, pMi, pp.Before); Put(pp.Files, ap, apDoc, pp.Before);
            pComps["ModelInfoRef"] = ResourcePaths.PackRef(mi); pComps["AnimationRef"] = ResourcePaths.PackRef(ap);
            var (gpRs, gpRsDoc) = GameRetargetScale(pp, pouch);
            SwapSize.Apply(PlayerScales, pp.Files, pp.Before, pComps, pp.Game, gpRs, sizeClips, ownPelvis, linkPelvis, gpRsDoc, factor, F);
            OwnHelpers(pp, pComps, gpComps, F, linkModel, builtModel, options.Strands);
            Put(pp.Files, pActorKey, pActor, pp.Before);
            res.Packs[pouchPath] = pp.Write();
            res.Notes.Add($"the inventory player ({pouch}) shows {plan.NewModel} with the same fitted sets");
        }
        else res.Warnings.Add($"No {pouchPath}: the inventory screen keeps showing Link.");
        res.Notes.AddRange(plan.Notes);
        res.Warnings.AddRange(plan.Warnings);
        return res;
    }

    /// A set whose clips are already fitted to the model plays as stored, as the game's own sets do. Retargeted a second
    /// time, from the model onto itself, the body came out right but the clips that hold only a face (Face_Default, the
    /// blinks) pushed lips, lids and nose out to Link's distances: the gameplay face, right only in the ocarina's
    /// full-body clips. Zelda's and Ganondorf's fitted sets never had it and their faces were right.
    internal static void AsStored(Dictionary<string, object?> entry) { entry.Remove("IsRetarget"); entry.Remove("RetargetModel"); }

    /// The import's own helper-bone document in <paramref name="pack"/>: its ControllerSet's helper documents re-expressed
    /// for the built model's joints (<see cref="Build.JointHelperSeat.ReExpress"/>) under the model's name, and the
    /// ControllerSet pointing at them; nothing when no helper moved. The plain-words note, or null.
    static string? OwnHelpers(PackEdit pack, Dictionary<string, object?> comps, Dictionary<string, object?> gameComps, string fmdb, Preview.PreviewModel character, Preview.PreviewModel built, IReadOnlyCollection<string> strands)
    {
        string? phRef = comps.GetValueOrDefault("PhysicsRef") as string ?? gameComps.GetValueOrDefault("PhysicsRef") as string;
        if (phRef == null || Merged(pack.Files, ResourcePaths.Member(phRef))?.GetValueOrDefault("ControllerSetPath") is not string csRef) return null;
        string csKey = ResourcePaths.Member(csRef);
        if ((Doc(pack.Files, csKey) ?? Doc(pack.Game, csKey)) is not { } cs0) return null;
        var cs = Clone(cs0);
        if (cs.GetValueOrDefault("HelperBoneList") is not List<object?> helpers) return null;   // the player's ControllerSet names its own
        var hs = helpers.OfType<Dictionary<string, object?>>().Where(e => e.GetValueOrDefault("FilePath") is string).ToList();
        // a document an earlier build of this mod wrote is moved already: moved again each time, the helpers crept away from
        // the joints (6 builds put the hip's 46 cm off). Those start over from the game's own.
        var games = GameHelpers(pack, gameComps);
        string own = $"Phive/HelperBoneParam/{fmdb}"; bool restored = false;
        for (int i = 0; i < hs.Count && i < games.Count; i++)
        {
            string was = ResourcePaths.Member((string)hs[i]["FilePath"]!);
            if (was != $"{own}.phive__HelperBoneParam.bgyml" && was != $"{own}_{i}.phive__HelperBoneParam.bgyml") continue;
            hs[i]["FilePath"] = games[i]; restored = true;
        }
        var moved = new SortedSet<string>(StringComparer.Ordinal); var written = new List<string>();
        for (int i = 0; i < hs.Count; i++)
        {
            string member = ResourcePaths.Member((string)hs[i]["FilePath"]!);
            if (Merged(pack.Files, member) is not { } doc || Build.JointHelperSeat.ReExpress(doc, character, built, out var changed, strands) is not { } d) continue;
            string name = $"{own}{(hs.Count > 1 ? $"_{i}" : "")}.phive__HelperBoneParam.bgyml";
            Put(pack.Files, name, d, pack.Before);
            hs[i]["FilePath"] = ResourcePaths.WorkRef(name);
            moved.UnionWith(changed); written.Add(name);
        }
        if (written.Count == 0 && !restored) return null;
        Put(pack.Files, csKey, cs, pack.Before);
        if (written.Count == 0) return null;
        return $"helper bones: {string.Join(", ", written)} places {string.Join(", ", moved)} at the model's own joints (the game puts them where the document says every frame)";
    }

    /// The helper documents the game's own ControllerSet names, in its order.
    static List<string> GameHelpers(PackEdit pack, Dictionary<string, object?> gameComps) =>
        gameComps.GetValueOrDefault("PhysicsRef") is string ph && Merged(pack.Game, ResourcePaths.Member(ph))?.GetValueOrDefault("ControllerSetPath") is string cs
            && Merged(pack.Game, ResourcePaths.Member(cs))?.GetValueOrDefault("HelperBoneList") is List<object?> list
            ? [.. list.OfType<Dictionary<string, object?>>().Select(e => e.GetValueOrDefault("FilePath")).OfType<string>()] : [];

    /// The cutscene archives the import re-fits (romfs paths, sorted): Link's, through the options' filter; none when
    /// the cutscenes are left out.
    public static List<string> ImportCutscenes(Studio studio, ImportSwap s) =>
        s.Plan.Options.Cutscenes ? CutsceneRetarget.Archives(studio, s.Plan.ModelProject, s.AllSets).Where(a => s.Plan.Options.CutsceneFilter?.Invoke(a) ?? true).Order(StringComparer.Ordinal).ToList() : [];

    /// Everything the re-fitted cutscene archives are made from, as one key: <see cref="CutsceneRetarget.Bake"/> reads
    /// each archive and Link's model from the game, and the finished model's skeleton (bone names, parents and rest
    /// transforms: it reads no mesh); the app's own build (its module id, so a changed re-fit never reuses files made
    /// by another build of the app) and the archive list. The game is told apart by its dump (<see cref="Studio.DumpKey"/>; a nup's size and time too).
    /// A rebuild whose key matches the record's keeps the files (ImportPipeline.Build).
    public static string CutsceneKey(Studio studio, IReadOnlyList<string> archives, byte[] model, bool sized = true, IReadOnlyDictionary<string, System.Numerics.Quaternion>? turns = null)
    {
        using var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        void S(string x) { var b = System.Text.Encoding.UTF8.GetBytes(x); h.AppendData(BitConverter.GetBytes(b.Length)); h.AppendData(b); }
        void F(float x) => h.AppendData(BitConverter.GetBytes(x));
        S("cutscene-key 2");
        S(sized ? "sized" : "own size");
        S(typeof(CutsceneRetarget).Assembly.ManifestModule.ModuleVersionId.ToString());
        S(studio.DumpKey);
        if (studio.Config.GameNup is { } nup && File.Exists(nup))   // a nup replaced at the same path
        {
            var fi = new FileInfo(nup);
            S($"{fi.Length}|{fi.LastWriteTimeUtc.Ticks}");
        }
        S(string.Join("\n", archives));
        foreach (var (name, q) in (turns ?? new Dictionary<string, System.Numerics.Quaternion>()).OrderBy(x => x.Key, StringComparer.Ordinal)) { S(name); F(q.X); F(q.Y); F(q.Z); F(q.W); }
        var m = Preview.PreviewModelLoader.Load(model);
        foreach (var b in m.Bones)
        {
            S(b.Name); h.AppendData(BitConverter.GetBytes(b.Parent));
            F(b.Scale.X); F(b.Scale.Y); F(b.Scale.Z);
            F(b.Rotation.X); F(b.Rotation.Y); F(b.Rotation.Z); F(b.Rotation.W);
            F(b.Translation.X); F(b.Translation.Y); F(b.Translation.Z);
        }
        return Convert.ToHexString(h.GetHashAndReset());
    }

    /// The files of the swap besides the model and the packs, made for the finished <paramref name="model"/> (plain,
    /// after the player's finish moved its attach points): each set copy (the archive renamed, with the tracks of
    /// <paramref name="leaveOut"/> unbound) and its events, and Link's cutscene archives re-fitted onto the model (at their own paths, as a swap writes them).
    /// <param name="progress">fraction done and the file being made (each cutscene archive takes a few seconds)</param>
    /// <param name="keepCutscenes">the previous build's re-fitted cutscene archives are kept as they are in the mod (the caller
    /// proved their inputs unchanged: <see cref="CutsceneKey"/>): none is made again or returned</param>
    public static List<(string RomfsPath, byte[] Plain)> ImportFiles(Studio studio, ImportSwap s, byte[] model, IReadOnlyCollection<string> leaveOut, IProgress<(double, string)>? progress = null, CancellationToken cancel = default, bool keepCutscenes = false,
        IReadOnlyDictionary<string, System.Numerics.Quaternion>? turns = null)
    {
        var plan = s.Plan; var B = s.Baseline;
        var res = new SwapResult();
        var maker = new Maker(studio, B, plan, res, cancel);
        var unbind = leaveOut.Count > 0 ? SwapTracks.Unbind(leaveOut) : null;
        var outFiles = new List<(string, byte[])>();
        var made = new List<PlannedFile>();
        // the game plays the sets as stored (AsStored), so each copy is baked onto the model
        var bakeFrom = new Dictionary<string, string>(StringComparer.Ordinal);   // set archive -> the skeleton its clips were made for
        foreach (var set in plan.AnimSets)
        {
            made.Add(new PlannedFile(set.Archive, "", true) { Source = new SwapSource.Renamed(set.FromArchive, set.Project + ".anim", GameCopy: false, Missing: $"{set.FromArchive} not found; {set.Project} left out") { Unbind = unbind } });
            bakeFrom[set.Archive] = set.SkeletonIsModel ? plan.TargetModel : set.SkeletonFrom;
            if (set.HasEvents) made.Add(new PlannedFile(set.Events, "", true) { Source = new SwapSource.Copied(set.FromEvents, Needs: set.FromArchive) });
        }
        var cutscenes = ImportCutscenes(studio, s);
        s.CutsceneArchives.Clear(); s.CutsceneArchives.AddRange(cutscenes);
        if (keepCutscenes && cutscenes.Count > 0)
        {
            s.Notes.Add($"cutscenes: the previous build's {cutscenes.Count} re-fitted cutscene clip archive(s) kept (the same skeleton, the same game archives, the same app)");
            cutscenes = [];
        }
        int total = made.Count + cutscenes.Count, done = 0;
        var toBake = new List<(string Path, byte[] Plain)>();
        // each is read and renamed on its own (Maker.Make on these two kinds keeps nothing but its warnings), listed in their order
        var plains = new byte[]?[made.Count];
        Parallel.For(0, made.Count, Workspace.Throttle.CpuOptions(cancel), i =>
        {
            plains[i] = maker.Make(made[i].Source!);
            lock (plains) progress?.Report((done++ / (double)Math.Max(1, total), made[i].RomfsPath));
        });
        for (int i = 0; i < made.Count; i++)
        {
            var f = made[i];
            if (plains[i] is not { } plain) continue;
            plains[i] = null;
            if (bakeFrom.ContainsKey(f.RomfsPath)) toBake.Add((f.RomfsPath, plain));
            else outFiles.Add((f.RomfsPath, plain));
        }
        if (toBake.Count > 0)
        {
            var skeletons = bakeFrom.Values.Distinct(StringComparer.Ordinal).ToDictionary(p => p, p => B.Game(p), StringComparer.Ordinal);
            var setsBaked = new (string, byte[])[toBake.Count];
            var setWarn = new System.Collections.Concurrent.ConcurrentBag<string>();
            Preview.Animation.ParsedArchives.Clear();   // the finish's fits are done with them; the sets are unpacked again here
            // each thread its own copies of the models, read once and not for every set
            using var loaded = new ThreadLocal<Dictionary<string, Preview.PreviewModel>>(() => new(StringComparer.Ordinal));
            Preview.PreviewModel Once(string name, byte[] bytes) => loaded.Value!.TryGetValue(name, out var m) ? m : loaded.Value[name] = Preview.PreviewModelLoader.Load(bytes);
            var tooBig = new System.Collections.Concurrent.ConcurrentBag<int>();   // no memory left beside the others
            void BakeSet(int i, bool alone)
            {
                var (path, plain) = toBake[i];
                toBake[i] = (path, null!);   // the copy is released once baked
                setsBaked[i] = (path, plain);
                if (skeletons[bakeFrom[path]] is not { } fromPlain) { setWarn.Add($"{path}: no {bakeFrom[path]} to bake from; its clips pull the model to that skeleton's lengths"); return; }
                try { setsBaked[i] = (path, CutsceneRetarget.Bake(plain, Once(bakeFrom[path], fromPlain), Once("", model), out _, false, importedFace: true, turns: turns)); }
                catch (Exception e) when (!alone && (e is OutOfMemoryException || e is AggregateException a && a.Flatten().InnerExceptions.Any(x => x is OutOfMemoryException))) { toBake[i] = (path, plain); tooBig.Add(i); }
                catch (Exception e) when (e is not OperationCanceledException) { setWarn.Add($"{path}: couldn't be baked onto the model ({e.Message}); its clips pull the model to {bakeFrom[path]}'s lengths"); }
            }
            Parallel.For(0, toBake.Count, Workspace.Throttle.HeavyOptions(cancel), i => BakeSet(i, alone: false));
            foreach (int i in tooBig.Order()) { cancel.ThrowIfCancellationRequested(); GC.Collect(); BakeSet(i, alone: true); }
            outFiles.AddRange(setsBaked);
            res.Warnings.AddRange(setWarn.Order(StringComparer.Ordinal));
            s.Notes.Add($"animations: {toBake.Count - setWarn.Count} of {toBake.Count} set copies baked onto the model's own bones; the game plays them as stored");
        }
        // the cutscenes: Link's clips re-fitted onto the model offline (the game plays them as stored), in parallel
        if (cutscenes.Count > 0)
        {
            var linkPlain = B.Game(plan.TargetModel)!;
            // the model's own hair rests where the model has it in cutscenes too
            var still = SwapTracks.Unbind(leaveOut.Where(b => b.StartsWith("Ph_", StringComparison.Ordinal)));
            // each thread its own copies of the two models (the bake reads them; nothing shared between threads)
            using var models = new ThreadLocal<(Preview.PreviewModel From, Preview.PreviewModel To)>(() => (Preview.PreviewModelLoader.Load(linkPlain), Preview.PreviewModelLoader.Load(model)));
            var baked = new (string, byte[]?)[cutscenes.Count];
            var warn = new System.Collections.Concurrent.ConcurrentBag<string>();
            Parallel.For(0, cutscenes.Count, Workspace.Throttle.CpuOptions(cancel), i =>
                {
                    string a = cutscenes[i];
                    byte[]? src;
                    lock (warn) src = B.Game(a);   // the game dump is read one file at a time
                    if (src == null) { warn.Add($"{a} not found: left as it is"); return; }
                    var (from, to) = models.Value;
                    try { baked[i] = (a, CutsceneRetarget.Bake(src, from, to, out _, plan.Options.CutsceneSize, importedFace: true, turns: turns)); if (still.Count > 0) baked[i] = (a, SwapTracks.RenameArchive(baked[i].Item2!, Path.GetFileName(a).Replace(".bfres.zs", ""), still)); }
                    catch (Exception e) when (e is not OperationCanceledException) { warn.Add($"{a}: couldn't be retargeted ({e.Message}); the game's clips play as they are"); }
                    lock (baked) progress?.Report((++done / (double)Math.Max(1, total), a));
                });
            foreach (var (a, b) in baked) if (b != null) outFiles.Add((a, b));
            res.Warnings.AddRange(warn.Order(StringComparer.Ordinal));
            s.Notes.Add($"cutscenes: {outFiles.Count(x => cutscenes.Contains(x.Item1))} of Link's {cutscenes.Count} cutscene clip archive(s) re-fitted onto the model (the game plays cutscene clips as stored)");
        }
        else if (!plan.Options.Cutscenes) s.Warnings.Add("cutscenes: left out (asked): Link's cutscene clips will pull the model's joints to his lengths in cutscenes");
        if (leaveOut.Count > 0) s.Notes.Add($"Link's tracks for {string.Join(", ", leaveOut)} are left out of the set copies: those attach points are turned in the model, and his clips would put his own turn back over it");
        s.Notes.AddRange(res.Notes); s.Warnings.AddRange(res.Warnings);
        // the ocarina at the user's own place (the equipment editor), over the one the bake gave it
        var ocarina = plan.Ocarina ?? EquipmentOffsets.Points(plan.ModRoot, plan.Fmdb).GetValueOrDefault(OcarinaHold.Point);
        if (ocarina.State == EquipmentOffsets.State.HandSet)
            for (int i = 0; i < outFiles.Count; i++) outFiles[i] = (outFiles[i].Item1, OcarinaHold.Nudge(outFiles[i].Item2, plan.TargetActor, ocarina, B.Game));
        return outFiles;
    }
}
