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

/// What is chosen for a fit: the target character's model, the made-from character's (null = made from scratch),
/// whether the file's vertex colours are kept, and the per-part "flat detail maps" switches; for an own-shape fit, what
/// its one uniform scale matches (<see cref="Rig.SizeRule"/>; null: <see cref="Rig.ImportFit.DefaultSize"/>; the import
/// screen offers no choice yet, the plumbing is ready for one).
public sealed record FitChoices(string TargetRomfs, string? MadeFrom = null, bool KeepFileColours = false, IReadOnlyDictionary<string, bool>? FlatDetail = null, bool PlayAsColours = false, float? N64Proportions = null, Rig.SizeRule? Size = null);

/// One import, from the file to the mod, apart from any window: read → fit → the built model → checks → build.
/// The import screen is a view of this; tests and tools can drive it without one.
///
/// It owns the state those steps share (the source as read, the plan, the built model, which parts are left out,
/// the check results) and the guards between them: of two fits, built models or checks running at once only the
/// newest is applied (the others return null), a build runs alone, and nothing is rebuilt against a plan that has
/// been replaced. Methods are called from one thread (the window's); the slow work runs on the thread pool.
public sealed class ImportSession
{
    /// The slow steps. The app's are <see cref="GameStages"/>; tests wrap them to control timing.
    public interface IStages
    {
        SourceModel Read(string file, IProgress<(double, string)>? progress);
        ImportPlan Fit(SourceModel source, string sourceFile, FitChoices choices, IProgress<(double, string)>? progress);
        BuiltModel Make(ImportPlan plan, bool gameWeights);
        ImportOutput Build(ImportPlan plan, BuiltModel? built, int triangles, string modRomfs, bool keepGameHead, bool gameWeights, IProgress<(double, string)>? progress);
    }

    public sealed class GameStages(Studio studio) : IStages
    {
        public SourceModel Read(string file, IProgress<(double, string)>? progress) =>
            ModelImporter.Load(file, progress == null ? null : new SyncProgress<(double frac, string step)>(p => progress.Report((p.frac, p.step))));
        public ImportPlan Fit(SourceModel source, string sourceFile, FitChoices c, IProgress<(double, string)>? progress) =>
            ImportPipeline.Prepare(studio, source, sourceFile, c.TargetRomfs, progress, c.MadeFrom, c.KeepFileColours, c.FlatDetail, playAsColours: c.PlayAsColours, n64Proportions: c.N64Proportions, size: c.Size);
        public BuiltModel Make(ImportPlan plan, bool gameWeights) => BuiltModel.Make(studio, plan, physics: true, gameWeights: gameWeights);
        public ImportOutput Build(ImportPlan plan, BuiltModel? built, int triangles, string modRomfs, bool keepGameHead, bool gameWeights, IProgress<(double, string)>? progress) =>
            ImportPipeline.Build(studio, plan, triangles, modRomfs, keepGameHead, progress, gameWeights, built: built);
    }

    readonly IStages _stages;
    readonly Latest _fits = new(), _builts = new(), _checks = new();
    int _previewGeneration;
    bool _reloading;
    CancellationTokenSource? _checkCts;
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
    public FitChoices? Choices { get; private set; }
    /// The built model (GLOSSARY) of <see cref="Plan"/>: what the preview, the checks and Build all use.
    public BuiltModel? Built { get; private set; }
    public PreviewModel? Preview { get; private set; }
    /// The user's ticks in the Parts list, by object; untouched parts follow the file (hidden ones start left out).
    public Dictionary<string, bool> PartChoice { get; } = new(StringComparer.Ordinal);
    /// The bones the user picked for body parts the mapping found none for: game bone → the file's bone.
    public Dictionary<string, string> BoneChoice { get; } = new(StringComparer.Ordinal);
    public bool Building { get; private set; }
    public bool Reloading => _reloading;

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
    /// (its result is the one that counts). Throws what the fit throws. The built model is not made here:
    /// call <see cref="Rebuild"/>.
    public async Task<ImportPlan?> Fit(FitChoices choices, IProgress<(double, string)>? progress = null)
    {
        int ticket = _fits.Begin();
        var source = Source;
        source.BoneChoice = new Dictionary<string, string>(BoneChoice, StringComparer.Ordinal);   // a copy: the fit reads it on another thread
        var plan = await Task.Run(() => _stages.Fit(source, SourceFile, choices, progress));
        if (!_fits.IsCurrent(ticket)) return null;
        _builts.Drop(); _checks.Drop(); _checkCts?.Cancel();   // what was being made for the old plan is not wanted
        Plan = plan; Choices = choices;
        Built = null; Preview = null;
        Subject = null; Result = null;
        UndoJoints = null;   // a new plan starts without corrections
        SyncLeftOut();
        ApplyHand();         // the joints moved by hand stay moved: the same offsets from the new fit's joints
        return plan;
    }

    /// Ticks or unticks a part and applies it to the plan.
    public void SetPart(string obj, bool included) { PartChoice[obj] = included; SyncLeftOut(); }

    void SyncLeftOut()
    {
        if (Plan is not { } p) return;
        p.LeftOut.Clear();
        foreach (var (obj, _, hidden) in p.Parts)
            if (!(PartChoice.TryGetValue(obj, out bool inc) ? inc : !hidden)) p.LeftOut.Add(obj);
    }

    // ------------------------------------------------------------------ the built model

    /// Makes the built model of the current plan again (after a choice changed: parts, corrections, game weights).
    /// Returns it, or null when a newer one started or the plan was replaced meanwhile. Throws what making it throws.
    public async Task<BuiltModel?> Rebuild(bool gameWeights)
    {
        if (Plan is not { } plan) return null;
        int ticket = _builts.Begin();
        var built = await Task.Run(() => _stages.Make(plan, gameWeights));
        if (!_builts.IsCurrent(ticket) || !ReferenceEquals(Plan, plan)) return null;
        Built = built;
        Preview = built.Preview(++_previewGeneration);
        return built;
    }

    // ------------------------------------------------------------------ checks

    public IReadOnlyList<ICheckClip>? CheckClips { get; private set; }
    public CheckSubject? Subject { get; private set; }
    public CheckResult? Result { get; private set; }
    /// The joint corrections before the last one (for Undo); null = nothing to undo.
    public Dictionary<string, Vector3>? UndoJoints { get; private set; }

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
                bool baked = plan.ClipsBaked, player = Swap.ModelSwap.IsPlayer(plan.TargetName);
                var clips = await Task.Run(() => SwapCheck.Bind(refs, a => sets.GetValueOrDefault(a.Path), skeleton, baked, player));
                if (!_checks.IsCurrent(ticket)) return null;
                CheckClips = clips; _checkClipsFor = clipsFor;
            }
            var subject = CheckSubject.For(plan, preview);
            var bound = CheckClips;
            var result = await Task.Run(() => SwapCheck.Run(subject, bound, null,
                progress == null ? null : new SyncProgress<(double, string)>(p => progress.Report((0.1 + 0.9 * p.Item1, p.Item2))), cts.Token), cts.Token);
            if (!_checks.IsCurrent(ticket) || !ReferenceEquals(Plan, plan)) return null;
            Subject = subject; Result = result;
            return result;
        }
        catch (OperationCanceledException) { return null; }
    }

    /// As <see cref="Correct(CheckFinding)"/> for several findings at once (the import screen's Correct all): the
    /// correctable ones among them are corrected together, and one Undo puts them all back.
    public async Task<(IReadOnlyDictionary<string, Vector3> Joints, float Moved)?> Correct(IReadOnlyList<CheckFinding> findings)
    {
        var plan = Plan; var subject = Subject; var clips = CheckClips;
        var todo = findings.Where(f => f.CanCorrect).ToList();
        if (plan == null || subject == null || clips == null || todo.Count == 0) return null;
        var fix = await Task.Run(() => SwapCheck.Correct(subject, clips, todo));
        if (fix.Count == 0 || !ReferenceEquals(Plan, plan)) return null;
        UndoJoints ??= new Dictionary<string, Vector3>(plan.JointOverrides, StringComparer.Ordinal);
        foreach (var (bone, pos) in fix) plan.JointOverrides[bone] = pos;
        ApplyHand();
        float moved = fix.Max(kv => Vector3.Distance(kv.Value, subject.Model.Bones[subject.Model.Bone(kv.Key)].BindWorld.Translation));
        return (fix, moved);
    }

    /// Puts the joints back as they were before the corrections. False when there was nothing to undo.
    public bool UndoCorrection()
    {
        if (Plan is not { } plan || UndoJoints == null) return false;
        plan.JointOverrides.Clear();
        foreach (var (bone, pos) in UndoJoints) plan.JointOverrides[bone] = pos;
        UndoJoints = null;
        ApplyHand();
        return true;
    }

    // ------------------------------------------------------------------ joints moved by hand (the skeleton editor)

    readonly Dictionary<string, Vector3> _hand = new(StringComparer.Ordinal);   // in the file's units (ImportPlan.HandOffsets)
    readonly Stack<Dictionary<string, Vector3>> _handUndo = new();
    /// The joints dragged in the preview: offsets from where the fit (and corrections) put them, in the file's units.
    public IReadOnlyDictionary<string, Vector3> HandOffsets => _hand;
    public bool CanUndoHand => _handUndo.Count > 0;

    /// Moves joints of the built skeleton by hand (model-space rest offsets, by bone name; one undo step). Call
    /// <see cref="Rebuild"/> after it.
    public void MoveJoints(IReadOnlyDictionary<string, Vector3> restDelta)
    {
        if (restDelta.Count == 0) return;
        float scale = Plan?.Fitted is { Scale: > 1e-6f } f ? f.Scale : 1;
        _handUndo.Push(new Dictionary<string, Vector3>(_hand, StringComparer.Ordinal));
        foreach (var (bone, d) in restDelta) _hand[bone] = _hand.GetValueOrDefault(bone) + d / scale;
        ApplyHand();
    }

    /// Puts back the last hand move (or Reset). False when there was nothing to undo.
    public bool UndoHand()
    {
        if (_handUndo.Count == 0) return false;
        _hand.Clear();
        foreach (var (k, v) in _handUndo.Pop()) _hand[k] = v;
        ApplyHand();
        return true;
    }

    /// Puts every joint moved by hand back where the fit put it (one undo step). False when none was moved.
    public bool ResetHand()
    {
        if (_hand.Count == 0) return false;
        _handUndo.Push(new Dictionary<string, Vector3>(_hand, StringComparer.Ordinal));
        _hand.Clear();
        ApplyHand();
        return true;
    }

    void ApplyHand() { if (Plan is { } p) PlaceHandJoints(p, _hand); }

    /// Sets the plan's hand moves (<see cref="ImportPlan.HandOffsets"/>, the file's units) and places them:
    /// <see cref="ImportPlan.HandJoints"/> = the fitted joint (corrections included) + offset × the fit's scale. A bone
    /// the target lacks keeps its offset for a later fit but isn't placed. Also used by a rebuild from the record.
    public static void PlaceHandJoints(ImportPlan p, IReadOnlyDictionary<string, Vector3> offsets)
    {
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
    public void Close() { _fits.Drop(); _builts.Drop(); _checks.Drop(); _checkCts?.Cancel(); }

    // ------------------------------------------------------------------ build

    /// Builds the game file into a mod's romfs folder. One build at a time: while it runs the plan must not be
    /// changed (the screen locks its choices), and a second call throws.
    public async Task<ImportOutput> Build(int triangles, string modRomfs, bool keepGameHead, bool gameWeights, IProgress<(double, string)>? progress = null)
    {
        var plan = Plan ?? throw new InvalidOperationException("Fit the model to a character before building.");
        if (Building) throw new InvalidOperationException("This model is already being built.");
        Building = true;
        try
        {
            var built = ReferenceEquals(Built?.Plan, plan) ? Built : null;   // the one the preview showed, when it is of this plan
            return await Task.Run(() => _stages.Build(plan, built, triangles, modRomfs, keepGameHead, gameWeights, progress));
        }
        finally { Building = false; }
    }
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
