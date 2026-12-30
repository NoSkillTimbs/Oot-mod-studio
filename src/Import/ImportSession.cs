using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Import.Build;
using OotModStudio.Import.Check;
using OotModStudio.Import.Source;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import;

/// "Only the newest counts": a step that takes a while takes a ticket when it starts and applies its result only
/// when no newer step of the same kind has started since.
public sealed class Latest
{
    int _ticket;
    public int Begin() => Interlocked.Increment(ref _ticket);
    public bool IsCurrent(int ticket) => ticket == Volatile.Read(ref _ticket);
    /// Whatever is running is no longer wanted.
    public void Drop() => Interlocked.Increment(ref _ticket);
}

/// One import, from the file to the mod, apart from any window: read → fit → the built model → checks → build.
/// The import screen is a view of this; tests and tools can drive it without one.
///
/// It owns the state those steps share (the source as read, the plan, the built model, which parts are left out,
/// the check results) and the guards between them: of two fits, built models or checks running at once only the
/// newest is applied (the others return null), a build runs alone, and nothing is rebuilt against a plan that has
/// been replaced. Methods are called from one thread (the window's); the slow work runs on the thread pool.
///
/// It also owns how the import is made (<see cref="Settings"/>), whether that is saved yet (<see cref="Unsaved"/>), and
/// the save itself (<see cref="Save"/>): while one runs every change is refused, it can be cancelled, and it lasts one
/// write session. A window, a test or a tool only asks for changes and reads the result.
public sealed class ImportSession
{
    /// The slow steps. The app's are <see cref="GameStages"/>; tests wrap them to control timing.
    public interface IStages
    {
        SourceModel Read(string file, IProgress<(double, string)>? progress);
        ImportPlan Fit(SourceModel source, string sourceFile, ImportSettings settings, IProgress<(double, string)>? progress);
        BuiltModel Make(ImportPlan plan, bool gameWeights);
        ImportOutput Build(ImportPlan plan, BuiltModel? built, ImportSettings settings, string modRomfs, IProgress<(double, string)>? progress, CancellationToken cancel = default);
        /// The body an animation set was made on, for the character of <paramref name="model"/> (romfs path); null: that model.
        PreviewModel? Skeleton(string set, string model) => null;
        /// The model as <see cref="Build"/> would write it, writing nothing; null: only the quick preview.
        FinishedPreview? Finish(ImportPlan plan, BuiltModel? built, ImportSettings settings, string modRomfs, Action<string> log, CancellationToken cancel) => null;
    }

    public sealed class GameStages(Studio studio) : IStages
    {
        public SourceModel Read(string file, IProgress<(double, string)>? progress) =>
            ModelImporter.Load(file, progress == null ? null : new SyncProgress<(double frac, string step)>(p => progress.Report((p.frac, p.step))));
        public ImportPlan Fit(SourceModel source, string sourceFile, ImportSettings settings, IProgress<(double, string)>? progress) =>
            ImportPipeline.Prepare(studio, source, sourceFile, settings, progress);
        public BuiltModel Make(ImportPlan plan, bool gameWeights) => BuiltModel.Make(studio, plan, physics: true, gameWeights: gameWeights);
        public ImportOutput Build(ImportPlan plan, BuiltModel? built, ImportSettings settings, string modRomfs, IProgress<(double, string)>? progress, CancellationToken cancel = default) =>
            ImportPipeline.Build(studio, plan, settings, modRomfs, progress, built, cancel: cancel);
        public PreviewModel? Skeleton(string set, string model) => SkeletonOf(studio, set, model);
        public FinishedPreview? Finish(ImportPlan plan, BuiltModel? built, ImportSettings settings, string modRomfs, Action<string> log, CancellationToken cancel) =>
            FinishedPreview.Make(studio, plan, settings, modRomfs, built, log, cancel);

        /// The body an animation set's clips are fitted from (<see cref="Swap.ClipBody"/>), as the build does it; null: the
        /// character's own <paramref name="model"/>. Without a model: the game's skeleton file of the set, if it has one.
        public static PreviewModel? SkeletonOf(Studio studio, string set, string? model = null)
        {
            string p = model == null ? Mods.ResourcePaths.Skeleton(set) : Swap.ClipBody.Of(studio, Mods.ResourcePaths.AnimArchive(set), model);
            return p == model ? null : studio.Vanilla?.Read(p) is { } zs ? PreviewModelLoader.Load(studio.Game.Decompress(zs, p)) : null;
        }
    }

    readonly IStages _stages;
    readonly Latest _fits = new(), _builts = new(), _checks = new();
    int _previewGeneration;
    bool _reloading;
    CancellationTokenSource? _checkCts, _fitCts, _saveCts;
    string? _checkClipsFor;

    /// <param name="sourceFile">The file that is read and recorded with the build (for a dropped file, the copy
    /// the mod keeps under its source folder); for a game model swapped in, its name.</param>
    /// <param name="source">The file as read.</param>
    /// <param name="watchFile">The user's own file when <paramref name="sourceFile"/> is a copy of it: that one
    /// is watched, and the copy refreshed from it on <see cref="Reload"/>.</param>
    /// <param name="fromFile">False for a source that isn't a file (a game model): nothing to watch or reload.</param>
    public ImportSession(IStages stages, string sourceFile, SourceModel source, string? watchFile = null, bool fromFile = true)
    {
        _stages = stages; SourceFile = sourceFile; Source = source;
        FromFile = fromFile && File.Exists(sourceFile);
        WatchFile = !FromFile ? null
            : watchFile != null && File.Exists(watchFile) && !Workspace.PathsEqual.Same(watchFile, sourceFile) ? Path.GetFullPath(watchFile) : Path.GetFullPath(sourceFile);
    }

    /// Reads a model file and starts a session on it.
    public static ImportSession Open(IStages stages, string sourceFile, string? watchFile = null, IProgress<(double, string)>? progress = null) =>
        new(stages, sourceFile, stages.Read(sourceFile, progress), watchFile);

    // ------------------------------------------------------------------ state

    public string SourceFile { get; }
    public bool FromFile { get; }
    /// The file to watch for saves: the user's own (not the mod's copy of it); null when there is none.
    public string? WatchFile { get; }
    /// True when <see cref="SourceFile"/> is the app's copy of <see cref="WatchFile"/>.
    public bool IsCopy => WatchFile != null && !Workspace.PathsEqual.Same(WatchFile, SourceFile);
    public SourceModel Source { get; private set; }
    public ImportPlan? Plan { get; private set; }
    /// The built model (GLOSSARY) of <see cref="Plan"/>: what the preview, the checks and Build all use.
    public BuiltModel? Built { get; private set; }
    /// What the preview shows and the checks look at: the finished model once it is there, else the quick one.
    public PreviewModel? Preview => Finished?.Model ?? _quick;
    PreviewModel? _quick;
    /// The model as it will be saved (<see cref="MakeFinished"/>); null while only the quick preview is there.
    public FinishedPreview? Finished { get; private set; }
    /// Goes up with every change that makes a finished preview out of date.
    public int Changes { get; private set; }
    CancellationTokenSource? _finishCts;
    // one finished preview or save at a time: both run the build on this plan
    readonly SemaphoreSlim _finishing = new(1, 1);
    // fits and rebuilds under way: no finished preview starts beside one
    int _remaking;

    /// Stops a finished preview and waits, without holding up the UI thread, until it has let go of the plan.
    async Task FinishStopped()
    {
        _finishCts?.Cancel();
        await _finishing.WaitAsync();
        _finishing.Release();
    }

    /// Something changed: what was made as it will be saved, or is being made, no longer is.
    void DropFinished() { Changes++; _finishCts?.Cancel(); Finished = null; }

    /// Back to the quick preview (a joint being dragged).
    public void ShowQuick() => DropFinished();

    /// Makes the finished preview of the current choices, off the UI thread. Null when there is nothing to make, or
    /// something changed meanwhile. Throws what the build throws; the quick preview stays.
    public async Task<FinishedPreview?> MakeFinished(string modRomfs, Action<string> log)
    {
        var plan = Plan; var built = Built;
        if (plan == null || built == null || !ReferenceEquals(built.Plan, plan) || Building || _remaking > 0) return null;
        if (_builtChanges != _changes || _builtWeights != GameWeights) return null;   // its rebuild hasn't happened (or failed)
        _finishCts?.Cancel();
        var cts = _finishCts = new CancellationTokenSource();
        int at = Changes;
        var settings = Settings with { };
        settings = settings with { Triangles = settings.TrianglesFor(plan) };
        try
        {
            await _finishing.WaitAsync(cts.Token);
            FinishedPreview? made;
            try { made = await Task.Run(() => _stages.Finish(plan, built, settings, modRomfs, log, cts.Token)); }
            finally { _finishing.Release(); }
            if (at != Changes || cts.IsCancellationRequested || !ReferenceEquals(Plan, plan) || !ReferenceEquals(Built, built)) return null;
            return Finished = made;
        }
        catch (Exception) when (cts.IsCancellationRequested) { return null; }   // a change came: whatever became of this one
    }
    // Two counts. Changes (above): is the finished preview still of the current choices. _changes: is Built still of the
    // plan, which parts and joints change in place; a save and the finished preview use Built only while it is.
    int _changes, _builtChanges = -1;
    bool _builtWeights;   // the game-weights choice Built was asked with (Built.GameWeights says what it could use)
    internal void KeepBuiltForTests(BuiltModel b) { Built = b; _builtChanges = _changes; }
    public bool Building { get; private set; }
    public bool Reloading => _reloading;

    // ------------------------------------------------------------------ the choices

    ImportSettings _settings = new() { Target = "" };
    Dictionary<string, Vector3>? _keptCorrections;   // recalled corrections, for the first fit

    /// How this import is made now, corrections and hand-moved joints included. Change it with <see cref="Change"/>.
    public ImportSettings Settings => _settings with
    {
        Corrections = Plan != null ? ImportPipeline.UserCorrections(Plan) : _keptCorrections ?? [],
        HandOffsets = new Dictionary<string, Vector3>(_hand, StringComparer.Ordinal),
        HandTurns = new Dictionary<string, Quaternion>(_turns, StringComparer.Ordinal),
    };

    /// Something the user chose isn't in a mod yet.
    public bool Unsaved { get; private set; }

    /// Changes a choice. False while a save runs: it reads the plan and the settings on another thread.
    /// <paramref name="byUser"/> false: the program sets it (detection), which leaves nothing to save.
    public bool Change(Func<ImportSettings, ImportSettings> edit, bool byUser = true)
    {
        if (Building) return false;
        DropFinished();
        if (byUser) { Remember(); Unsaved = true; }
        _settings = edit(_settings);
        return true;
    }

    // every change the user made, the newest last: how things were before it
    readonly List<ImportSettings> _undo = [];
    void Remember() { DropFinished(); _undo.Add(Settings); if (_undo.Count > 100) _undo.RemoveAt(0); }
    public bool CanUndo => _undo.Count > 0 && !Building;

    /// Takes back the user's last change, whatever it was (a choice, a correction, a joint). Says what has to be made again.
    public Redo Undo()
    {
        if (!CanUndo) return Redo.Nothing;
        var now = Settings; var was = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        DropFinished();
        _settings = was; Unsaved = true;
        HandAs(was);
        var redo = ImportSettings.Needed(now, was);
        if (redo != Redo.Nothing) _changes++;   // nothing is made again for those, so Built stays
        if (redo == Redo.Fit || Plan is not { } p) { _keptCorrections = new(was.Corrections, StringComparer.Ordinal); _keptFor = was; return redo; }
        foreach (var bone in now.Corrections.Keys) p.JointOverrides.Remove(bone);
        foreach (var (bone, pos) in was.Corrections) p.JointOverrides[bone] = pos;
        _settings.ApplyParts(p);
        ApplyHand();
        return redo;
    }

    /// Starts from the settings of an earlier save (the file's, or the mod's record): before the first fit.
    public void Recall(ImportSettings was)
    {
        if (Building) return;
        _settings = was;
        _keptCorrections = new(was.Corrections, StringComparer.Ordinal); _keptFor = was;
        HandAs(was);
    }
    ImportSettings? _keptFor;

    // ------------------------------------------------------------------ read

    /// Reads the file again after it was saved (the mod's copy is refreshed from the user's file first).
    /// False when a reload is already running or there is no file. The plan is kept until the next <see cref="Fit"/>.
    public async Task<bool> Reload(IProgress<(double, string)>? progress = null)
    {
        if (_reloading || !FromFile) return false;
        _reloading = true;
        try
        {
            Source = await Task.Run(() =>
            {
                if (IsCopy) SourceCopy.Refresh(WatchFile!, SourceFile);
                return _stages.Read(SourceFile, progress);
            });
            return true;
        }
        finally { _reloading = false; }
    }

    // ------------------------------------------------------------------ fit

    /// Fits the source to a target character. Returns the new plan, or null when a newer fit started meanwhile
    /// (its result is the one that counts; the older fit stops at its next step). Throws what the fit throws. The built
    /// model is not made here: call <see cref="Rebuild"/>. Null and no fit while a save runs.
    public async Task<ImportPlan?> Fit(IProgress<(double, string)>? progress = null)
    {
        if (Building) return null;
        int ticket = _fits.Begin();
        _fitCts?.Cancel();
        var cts = _fitCts = new CancellationTokenSource();
        var source = Source; var settings = _settings;
        ImportPlan plan;
        _remaking++;
        try
        {
            await FinishStopped();
            if (!_fits.IsCurrent(ticket)) return null;
            plan = await Task.Run(() => _stages.Fit(source, SourceFile, settings with { Corrections = new Dictionary<string, Vector3>(), HandOffsets = new Dictionary<string, Vector3>(), HandTurns = new Dictionary<string, Quaternion>() }, CancelProgress.Over(progress, cts.Token)));
        }
        catch (Exception) when (!_fits.IsCurrent(ticket)) { return null; }   // a newer fit counts, whatever became of this one
        finally { _remaking--; }
        if (!_fits.IsCurrent(ticket)) return null;
        // corrections are places on the fitted skeleton: they stay when the new fit has the same joints
        var kept = _keptCorrections ?? (Plan != null ? ImportPipeline.UserCorrections(Plan) : null);
        bool keep = kept is { Count: > 0 } && _keptFor is { } then && then.SameJoints(settings) && (_fittedSource == null || SameBones(_fittedSource, source));
        _builts.Drop(); _checks.Drop(); _checkCts?.Cancel();   // what was being made for the old plan is not wanted
        Plan = plan; _keptFor = settings; _fittedSource = source; _keptCorrections = null;
        Built = null; _quick = null; DropFinished();
        Subject = null; Result = null; Holes = [];
        if (keep) foreach (var (bone, pos) in kept!) plan.JointOverrides[bone] = pos;
        _settings.ApplyParts(plan);
        ApplyHand();         // the joints moved by hand stay moved: the same offsets from the new fit's joints
        return plan;
    }
    SourceModel? _fittedSource;

    /// The same skeleton in the same rest pose (a file saved again after its mesh or colours changed).
    static bool SameBones(SourceModel a, SourceModel b) =>
        ReferenceEquals(a, b) || a.Bones.Count == b.Bones.Count && a.Bones.Zip(b.Bones).All(x => x.First.Name == x.Second.Name && x.First.Parent == x.Second.Parent
            && Vector3.Distance(x.First.BindWorld.Translation, x.Second.BindWorld.Translation) < 1e-4f);

    /// Fits with these settings (tests and tools; the window changes them one by one).
    public Task<ImportPlan?> Fit(ImportSettings settings, IProgress<(double, string)>? progress = null)
    {
        Change(_ => settings, byUser: false);
        return Fit(progress);
    }

    /// Ticks or unticks a part and applies it to the plan.
    public bool SetPart(string obj, bool included)
    {
        if (!Change(s => s with { Parts = new Dictionary<string, bool>(s.Parts, StringComparer.Ordinal) { [obj] = included } })) return false;
        _changes++;
        if (Plan is { } p) _settings.ApplyParts(p);
        return true;
    }

    /// Picks the file's bone for a body part (null: none); the next <see cref="Fit(IProgress{ValueTuple{double, string}})"/> uses it.
    public bool SetBone(string gameBone, string? bone) => Change(s =>
    {
        var d = new Dictionary<string, string>(s.Bones, StringComparer.Ordinal);
        if (bone != null) d[gameBone] = bone; else d.Remove(gameBone);
        return s with { Bones = d };
    });

    /// The game's skin weights are used: what the user set, else what the file looks like.
    public bool HardShadows => _settings.HardShadows ?? Plan?.Materials.HardShadows == true;
    public bool GameWeights => _settings.GameWeights ?? (Plan is { } p && ImportPipeline.LooksLikeGameEdit(p));

    // ------------------------------------------------------------------ the built model

    /// Makes the built model of the current plan again (after a choice changed: parts, corrections, game weights).
    /// Returns it, or null when a newer one started or the plan was replaced meanwhile. Throws what making it throws.
    public async Task<BuiltModel?> Rebuild()
    {
        if (Plan is not { } plan || Building) return null;
        bool gameWeights = GameWeights;
        int ticket = _builts.Begin(), changes;
        BuiltModel built;
        _remaking++;
        try
        {
            // the plan is not read and written by two at once
            await FinishStopped();
            if (!_builts.IsCurrent(ticket) || !ReferenceEquals(Plan, plan) || Building) return null;
            changes = _changes;
            built = await Task.Run(() => _stages.Make(plan, gameWeights));
        }
        finally { _remaking--; }
        if (!_builts.IsCurrent(ticket) || !ReferenceEquals(Plan, plan)) return null;
        Built = built; _builtChanges = changes; _builtWeights = gameWeights;
        _quick = built.Preview(++_previewGeneration);
        DropFinished();
        return built;
    }

    // ------------------------------------------------------------------ checks

    public IReadOnlyList<ICheckClip>? CheckClips { get; private set; }

    /// A clip of one of the target's sets as the saved import plays it in game: what the preview shows.
    public GameCheckClip AsInGame(SkeletalClip clip, string set)
    {
        if (Plan is not { ClipsBaked: true } plan) return new(clip, set);
        if (!_skeletons.TryGetValue((set, plan.RomfsPath), out var made)) _skeletons[(set, plan.RomfsPath)] = made = _stages.Skeleton(set, plan.RomfsPath);
        return InGame(clip, set, plan, made, () => Built);
    }

    /// The same for a plan whose clips ship baked. The game's clips turn Link's sword belt; an import's tail hangs on a strap of
    /// it, and the save leaves those tracks out (<see cref="HairStrands.Still"/>).
    internal static GameCheckClip InGame(SkeletalClip clip, string set, ImportPlan plan, PreviewModel? skeleton, Func<BuiltModel?> built) =>
        new(clip, set, plan.Target, skeleton) { Still = () => built()?.OwnStill };
    readonly Dictionary<(string Set, string Model), PreviewModel?> _skeletons = new();

    /// The cloth files the model in the preview would have in the game, for its hair (<see cref="GameClothPlayer"/>); the call
    /// reads them (not for the window's thread). The finished preview's are those a save writes, with the hair laid over the
    /// equipment; the quick one's are the built model's; without any it moves with the character's own. Null: its hair stands.
    /// <param name="actors">the target's actors, whose packs name the files</param>
    /// <param name="game">a game file (plain) by romfs path</param>
    public Func<(List<byte[]> Files, IReadOnlySet<string>? Hair)>? ClothOf(PreviewModel shown, IReadOnlyList<string> actors, Func<string, byte[]?> game)
    {
        if (ReferenceEquals(shown, Plan?.Target)) return () => (GameClothPlayer.Files(actors, game), null);
        if (!ReferenceEquals(shown, Preview) || Built is not { } built) return null;
        var hair = Settings.Physics && built.OwnMoves ? (built.Hair?.Taken.Select(t => t.Mesh) ?? []).Concat(built.Skirt is { } skirt ? [skirt.Mesh] : []).ToHashSet(StringComparer.Ordinal) : null;   // a tail's strand too: it is the import's own
        if (Finished is { } done) return () => (GameClothPlayer.Files(actors, p => done.Files.GetValueOrDefault(p) ?? game(p)), hair);
        // the quick model hangs on the cloth's bones with physics off too; it is saved without
        if (!Settings.Physics && (built.HasCloth || built.OwnMoves)) return null;
        return () =>
        {
            var files = GameClothPlayer.Files(actors, game);
            if (built.WriteCloth() is not { } made) return (files, hair);
            // its own hair hangs on helper bones too: from the document the save writes
            var rule = built.OwnMoves && files.Rule is { } doc ? JointHelperSeat.ReExpress(doc, built.Plan.Target, built.Skeleton, out _, [.. built.OwnBones]) ?? doc : null;
            return (new GameClothPlayer.Cloth([made.Bphcl]) { Rule = rule }, hair);
        };
    }
    public CheckSubject? Subject { get; private set; }
    public CheckResult? Result { get; private set; }
    /// The parts the game will show holes in (one-sided surfaces facing inward), found by the last check.
    public IReadOnlyList<SeeThroughPart> Holes { get; private set; } = [];

    /// Plays the target's own animations on the built model and lists what stretches, clips or hangs loose.
    /// Null when there is nothing to check yet, or a newer check (or fit) replaced this one.
    public async Task<CheckResult?> Check(GameCatalog catalog, CatalogEntry target, Func<AnimArchive, Task<AnimationArchive?>> loadSet, IProgress<(double, string)>? progress = null)
    {
        var plan = Plan; var preview = Preview;
        if (plan == null || preview == null) return null;
        int ticket = _checks.Begin();
        _checkCts?.Cancel();
        var cts = _checkCts = new CancellationTokenSource();
        try
        {
            string clipsFor = target.Id + (plan.ClipsBaked ? " baked" : "");   // the binding follows how the build is written
            if (_checkClipsFor != clipsFor || CheckClips == null)
            {
                var refs = SwapCheck.PickClips(catalog, target);
                var sets = new Dictionary<string, AnimationArchive?>(StringComparer.Ordinal);
                foreach (var a in refs.Select(r => r.Archive).DistinctBy(a => a.Path))
                {
                    progress?.Report((0.05, $"loading {a.Name}"));
                    sets[a.Path] = await loadSet(a);
                    if (!_checks.IsCurrent(ticket)) return null;
                }
                var skeleton = plan.Target;
                bool baked = plan.ClipsBaked;
                var clips = await Task.Run(() => SwapCheck.Bind(refs, a => sets.GetValueOrDefault(a.Path), skeleton, baked, a => _stages.Skeleton(a.Name, plan.RomfsPath)));
                if (!_checks.IsCurrent(ticket)) return null;
                CheckClips = clips; _checkClipsFor = clipsFor;
            }
            var subject = CheckSubject.For(plan, preview);
            var turns = new Dictionary<string, Quaternion>(_turns, StringComparer.Ordinal);
            var bound = turns.Count == 0 ? CheckClips : CheckClips.Select(c => (ICheckClip)new TurnedCheckClip(c, plan.Target, turns)).ToList();
            var result = await Task.Run(() => SwapCheck.Run(subject, bound, null,
                progress == null ? null : new SyncProgress<(double, string)>(p => progress.Report((0.1 + 0.9 * p.Item1, p.Item2))), cts.Token), cts.Token);
            var holes = await Task.Run(() => SeeThrough.Flagged(SeeThrough.Measure(preview)));
            if (!_checks.IsCurrent(ticket) || !ReferenceEquals(Plan, plan)) return null;
            Subject = subject; Result = result; Holes = holes;
            return result;
        }
        catch (OperationCanceledException) { return null; }
    }

    /// As <c>Correct(CheckFinding)</c> for several findings at once (the import screen's Correct all): the
    /// correctable ones among them are corrected together, and one Undo puts them all back.
    public async Task<(IReadOnlyDictionary<string, Vector3> Joints, float Moved)?> Correct(IReadOnlyList<CheckFinding> findings)
    {
        var plan = Plan; var subject = Subject; var clips = CheckClips;
        var todo = findings.Where(f => f.CanCorrect).ToList();
        if (plan == null || subject == null || clips == null || todo.Count == 0 || Building) return null;
        var fix = await Task.Run(() => SwapCheck.Correct(subject, clips, todo));
        if (fix.Count == 0 || !ReferenceEquals(Plan, plan) || Building) return null;
        Remember(); Unsaved = true; _changes++;
        foreach (var (bone, pos) in fix) plan.JointOverrides[bone] = pos;
        ApplyHand();
        float moved = fix.Max(kv => Vector3.Distance(kv.Value, subject.Model.Bones[subject.Model.Bone(kv.Key)].BindWorld.Translation));
        return (fix, moved);
    }

    // ------------------------------------------------------------------ joints moved by hand (the skeleton editor)

    readonly Dictionary<string, Vector3> _hand = new(StringComparer.Ordinal);   // in the file's units (ImportPlan.HandOffsets)
    /// The joints dragged in the preview: offsets from where the fit (and corrections) put them, in the file's units.
    public IReadOnlyDictionary<string, Vector3> HandOffsets => _hand;
    readonly Dictionary<string, Quaternion> _turns = new(StringComparer.Ordinal);
    /// The joints turned in the preview, about their own axes (<see cref="ImportPlan.HandTurns"/>).
    public IReadOnlyDictionary<string, Quaternion> HandTurns => _turns;

    void HandAs(ImportSettings s)
    {
        _hand.Clear(); foreach (var (k, v) in s.HandOffsets) _hand[k] = v;
        _turns.Clear(); foreach (var (k, v) in s.HandTurns) _turns[k] = v;
    }

    /// Moves joints of the built skeleton by hand (model-space rest offsets, by bone name) and turns them (about their own
    /// axes, after the turn they have); one undo step. A move needs a <see cref="Rebuild"/> after it, a turn alone
    /// doesn't: it's no part of the built model. False while a save runs.
    public bool MoveJoints(IReadOnlyDictionary<string, Vector3> restDelta, IReadOnlyDictionary<string, Quaternion>? turns = null)
    {
        if (restDelta.Count + (turns?.Count ?? 0) == 0 || Building) return false;
        Remember(); Unsaved = true;
        if (restDelta.Count > 0) _changes++;
        float scale = Plan?.Fitted is { Scale: > 1e-6f } f ? f.Scale : 1;
        foreach (var (bone, d) in restDelta) _hand[bone] = _hand.GetValueOrDefault(bone) + d / scale;
        foreach (var (bone, q) in turns ?? new Dictionary<string, Quaternion>())
        {
            var now = Quaternion.Normalize(_turns.GetValueOrDefault(bone, Quaternion.Identity) * q);
            if (MathF.Abs(now.W) < 1 - 1e-9f) _turns[bone] = now; else _turns.Remove(bone);
        }
        ApplyHand();
        return true;
    }

    /// Puts the joints moved or turned by hand back as the fit has them (one undo step): all of them, or only
    /// <paramref name="bones"/>. False when none was.
    public bool ResetHand(IReadOnlyCollection<string>? bones = null)
    {
        var back = _hand.Keys.Concat(_turns.Keys).Where(b => bones == null || bones.Contains(b)).ToList();
        if (back.Count == 0 || Building) return false;
        Remember(); Unsaved = true; _changes++;
        foreach (var b in back) { _hand.Remove(b); _turns.Remove(b); }
        ApplyHand();
        return true;
    }

    void ApplyHand() { if (Plan is { } p) PlaceHandJoints(p, _hand, _turns); }

    /// Sets the plan's hand moves (<see cref="ImportPlan.HandOffsets"/>, the file's units) and places them:
    /// <see cref="ImportPlan.HandJoints"/> = the fitted joint (corrections included) + offset × the fit's scale. A bone
    /// the target lacks keeps its offset for a later fit but isn't placed. Also used by a rebuild from the record.
    public static void PlaceHandJoints(ImportPlan p, IReadOnlyDictionary<string, Vector3> offsets, IReadOnlyDictionary<string, Quaternion>? turns = null)
    {
        if (turns != null) { p.HandTurns.Clear(); foreach (var (k, v) in turns) p.HandTurns[k] = v; }
        var keep = new Dictionary<string, Vector3>(offsets, StringComparer.Ordinal);
        p.HandOffsets.Clear(); p.HandJoints.Clear();
        foreach (var (k, v) in keep) p.HandOffsets[k] = v;
        if (keep.Count == 0 || p.Target == null) return;
        float scale = p.Fitted is { Scale: > 1e-6f } f ? f.Scale : 1;
        var fitted = SwapCheck.BuildJoints(p);   // without the hand moves (cleared above)
        foreach (var (bone, d) in keep)
        {
            int i = p.Target.Bone(bone);
            if (i < 0) continue;
            p.HandJoints[bone] = (fitted.TryGetValue(bone, out var at) ? at : p.Target.Bones[i].BindWorld.Translation) + d * scale;
        }
    }

    /// A window that closes stops what is still running for it.
    public void Close() { DropFinished(); _fits.Drop(); _builts.Drop(); _checks.Drop(); _checkCts?.Cancel(); _fitCts?.Cancel(); _saveCts?.Cancel(); }

    // ------------------------------------------------------------------ save

    /// A file saved while a save ran: read it again when the save is done.
    public bool ReadAgain { get; set; }

    /// Saves the model into a mod: one write session for as long as the save runs (<paramref name="open"/> opens it), one
    /// change in the mod (a save that fails or is cancelled leaves the mod as it was). One at a time; while it runs the
    /// choices, the joints and the parts don't change. <paramref name="after"/> runs inside the same session once the
    /// model is written (the voice). Throws what the save throws, OperationCanceledException after <see cref="CancelSave"/>.
    public async Task<ImportOutput> Save(Mods.ModTarget mod, Func<Task<Mods.ModWriteSession>> open, IProgress<(double, string)>? progress = null, Func<ImportOutput, CancellationToken, Task>? after = null)
    {
        var plan = Plan ?? throw new InvalidOperationException("Fit the model to a character before saving.");
        if (Building) throw new InvalidOperationException("This model is already being saved.");
        Building = true;
        using var cts = _saveCts = new CancellationTokenSource();
        _finishCts?.Cancel();
        bool waited = false;
        try
        {
            await _finishing.WaitAsync(cts.Token); waited = true;   // a finished preview still running stops first
            var settings = Settings with { };
            settings = settings with { Triangles = settings.TrianglesFor(plan) };
            // the one the preview showed, when it is of this plan as it is now (a change's rebuild may still be running)
            var built = Built is { } b && ReferenceEquals(b.Plan, plan) && _builtChanges == _changes && b.GameWeights == GameWeights ? b : null;
            using var writing = await open();   // not committed: ended as failed
            cts.Token.ThrowIfCancellationRequested();
            var output = await Task.Run(() => _stages.Build(plan, built, settings, mod.Romfs, progress, cts.Token));
            Saved = settings.ToRecord(plan, built?.GameWeights ?? GameWeights);
            Unsaved = false;
            if (after != null) await after(output, cts.Token);
            writing.Commit();
            return output;
        }
        finally { Building = false; _saveCts = null; if (waited) _finishing.Release(); }
    }

    /// The record of the last save made here; null: none yet.
    public BuildSettings? Saved { get; private set; }

    /// Stops the save at its next step. Nothing happens once it is writing the files (that takes a moment and is whole).
    public void CancelSave() => _saveCts?.Cancel();
}

/// The copy of a source model a mod keeps (&lt;mod&gt;/source/…) and the user's own file it was copied from.
public static class SourceCopy
{
    /// Brings the copy up to date with the user's file after a save: the model file itself, and the files next
    /// to it that the copy also has (textures, a glTF's .bin) when the user's are newer. Returns the files copied.
    public static List<string> Refresh(string original, string copy)
    {
        var done = new List<string>();
        string from = Path.GetDirectoryName(Path.GetFullPath(original))!, to = Path.GetDirectoryName(Path.GetFullPath(copy))!;
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return done;
        void Bring(string src, string dst)
        {
            var a = new FileInfo(src); var b = new FileInfo(dst);
            if (!a.Exists || (b.Exists && a.LastWriteTimeUtc <= b.LastWriteTimeUtc && a.Length == b.Length)) return;
            File.Copy(src, dst, overwrite: true);
            done.Add(dst);
        }
        Bring(original, copy);
        foreach (var f in Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories))
        {
            if (string.Equals(f, Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase)) continue;
            string twin = Path.Combine(from, Path.GetRelativePath(to, f));
            if (File.Exists(twin)) Bring(twin, f);
        }
        return done;
    }
}
