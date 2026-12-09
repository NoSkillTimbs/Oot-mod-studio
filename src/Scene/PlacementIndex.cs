namespace OotModStudio.Scene;

/// Where the scene files on disk place characters: the seam <see cref="PlacementIndex"/> reads through. The app's
/// adapter is <see cref="NpcPlacesSource"/> (the scene files, with NpcPlaces' per-file cache); tests give placements
/// made in memory, so no game dump is needed.
public interface IPlacementSource
{
    /// Every listed placement (characters, cows and cuccos: <see cref="NpcPlaces.IsListed"/>) as a mod has the scenes
    /// (its copies, else the game's); <paramref name="modRoot"/> null: the game's own files. By actor, each actor's
    /// list in scene then instance order. May be called on any thread.
    IReadOnlyDictionary<string, List<NpcPlaces.Placed>> Read(string? modRoot);

    /// The placements of one parsed scene document (a staged copy edited but not written).
    List<NpcPlaces.Placed> FromDoc(string scene, Dictionary<string, object?> doc);
}

/// The scene files through <see cref="NpcPlaces.ScanAll"/>: about 159 files, a few seconds the first time; a file is
/// parsed again only when its bytes changed (NpcPlaces' cache, in memory).
public sealed class NpcPlacesSource(Studio studio) : IPlacementSource
{
    public IReadOnlyDictionary<string, List<NpcPlaces.Placed>> Read(string? modRoot) => NpcPlaces.ScanAll(studio, modRoot, animals: true);
    public List<NpcPlaces.Placed> FromDoc(string scene, Dictionary<string, object?> doc) => NpcPlaces.FromDoc(scene, doc, NpcPlaces.IsListed);
}

/// Where everyone is placed, as one answer (D2): the placements now (the mod chosen for edits' scenes, with the
/// session's staged copies on top), the game's own (where each character's home is), animals' spots included.
/// Every view of the Schedules tab and every placement edit asks it, instead of scanning the scenes itself.
///
/// <para><b>One read per input.</b> The files on disk are read once per mod (and once for the game), off the UI
/// thread (<see cref="LoadAsync"/>). Staged scene documents are put on top when asked: only those few documents are
/// parsed, and only again after <see cref="StagedChanged"/> (the session calls it whenever it announces a change).
/// So an edit, an undo or a typing pause costs no scan of the scenes at all.</para>
/// <para><b>Invalidation.</b> <see cref="StagedChanged"/>: the staged documents may differ (edit, undo, redo, write,
/// mod change). <see cref="FilesChanged"/>: files on disk were written (a write into a mod): reads of other mods are
/// dropped, and the current one is checked again in the background. <see cref="RecheckAsync"/>: a file may have
/// changed outside the app; the read is replaced (and <see cref="Replaced"/> raised) only when the answer differs.</para>
/// <para>Thread use: <see cref="Get"/> and <see cref="Peek"/> are called on the session's thread (they read the
/// staged documents); the reads of the files run on the thread pool. <see cref="Replaced"/> is raised on the thread
/// pool: a view marshals it to its own thread.</para>
public sealed class PlacementIndex
{
    readonly IPlacementSource _source;
    readonly Func<string?> _modRoot;
    readonly Func<IReadOnlyDictionary<string, Dictionary<string, object?>>> _staged;
    readonly object _lock = new();
    /// Reads of the files, by mod root ("" = the game's own), each a task: one read per root, joined by every caller.
    readonly Dictionary<string, Task<Base>> _reads = new(StringComparer.OrdinalIgnoreCase);
    int _stagedGeneration;
    PlacementSnapshot? _snapshot;
    (string Root, int Generation, Base Now, Base Game)? _snapshotFor;
    /// Staged scenes parsed, by scene: the document object it was parsed from and the generation.
    readonly Dictionary<string, (object Doc, int Generation, List<NpcPlaces.Placed> List)> _overlay = new(StringComparer.Ordinal);
    Task<bool>? _recheck;

    /// How many times the files were read (tests: one move reads nothing; one show reads once per mod).
    public int FileReads { get; private set; }

    /// <paramref name="modRoot"/>: the mod chosen for edits (null: none, the game's files). <paramref name="staged"/>:
    /// the session's staged scene documents (by scene), read on the session's thread.
    public PlacementIndex(IPlacementSource source, Func<string?> modRoot, Func<IReadOnlyDictionary<string, Dictionary<string, object?>>> staged)
    {
        _source = source; _modRoot = modRoot; _staged = staged;
    }

    /// One read of the files: by actor, and by scene (to put staged copies in place of their scene).
    sealed class Base(IReadOnlyDictionary<string, List<NpcPlaces.Placed>> byActor)
    {
        public readonly IReadOnlyDictionary<string, List<NpcPlaces.Placed>> ByActor = byActor;
        public readonly IReadOnlyDictionary<string, List<NpcPlaces.Placed>> ByScene = byActor.Values.SelectMany(l => l).GroupBy(p => p.Scene, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
    }

    static string Key(string? root) => string.IsNullOrWhiteSpace(root) ? "" : Path.GetFullPath(root);
    string Root => Key(_modRoot());

    Task<Base> ReadTask(string root)
    {
        lock (_lock)
        {
            if (_reads.TryGetValue(root, out var t) && !t.IsFaulted && !t.IsCanceled) return t;
            var read = Task.Run(() =>
            {
                var b = new Base(_source.Read(root.Length == 0 ? null : root));
                lock (_lock) FileReads++;
                return b;
            });
            _reads[root] = read;
            return read;
        }
    }

    /// Reads the files for the mod chosen for edits and for the game, in the background (joined when already under
    /// way or done); the answer with the staged documents on top is then ready for <see cref="Peek"/>.
    public async Task LoadAsync()
    {
        string root = Root;
        var now = ReadTask(root);
        var game = root.Length == 0 ? now : ReadTask("");
        await Task.WhenAll(now, game).ConfigureAwait(false);
    }

    /// True once the files for the mod chosen for edits (and the game's) were read.
    public bool Ready
    {
        get
        {
            string root = Root;
            lock (_lock) return Done(root) && Done("");
        }
    }

    bool Done(string root) => _reads.TryGetValue(root, out var t) && t.IsCompletedSuccessfully;

    /// The answer now, without waiting: null while the files are still being read (see <see cref="LoadAsync"/>).
    public PlacementSnapshot? Peek() => Ready ? Get() : null;

    /// The answer now. When the files were not read yet they are read first, on this thread (or a read under way
    /// is waited for): placement edits need an answer to work on. Throws what the read threw.
    public PlacementSnapshot Get()
    {
        string root = Root;
        var nowTask = ReadTask(root);
        var gameTask = root.Length == 0 ? nowTask : ReadTask("");
        var now = nowTask.GetAwaiter().GetResult();
        var game = gameTask.GetAwaiter().GetResult();
        int gen = _stagedGeneration;
        if (_snapshot != null && _snapshotFor is { } f && f.Root == root && f.Generation == gen && ReferenceEquals(f.Now, now) && ReferenceEquals(f.Game, game)) return _snapshot;
        _snapshot = Build(now, game, gen);
        _snapshotFor = (root, gen, now, game);
        return _snapshot;
    }

    PlacementSnapshot Build(Base now, Base game, int gen)
    {
        var staged = _staged();
        // the scenes the session staged: their placements are the staged document's, not the file's
        var swapped = new Dictionary<string, List<NpcPlaces.Placed>>(StringComparer.Ordinal);
        foreach (var (scene, doc) in staged)
        {
            if (_overlay.TryGetValue(scene, out var o) && ReferenceEquals(o.Doc, doc) && o.Generation == gen) { swapped[scene] = o.List; continue; }
            List<NpcPlaces.Placed> list;
            try { list = _source.FromDoc(scene, doc); }
            catch { list = now.ByScene.GetValueOrDefault(scene) ?? []; }
            _overlay[scene] = (doc, gen, list);
            swapped[scene] = list;
        }
        foreach (var gone in _overlay.Keys.Where(k => !staged.ContainsKey(k)).ToList()) _overlay.Remove(gone);
        Dictionary<string, List<NpcPlaces.Placed>> byActor;
        if (swapped.Count == 0) byActor = now.ByActor.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        else
        {
            byActor = new Dictionary<string, List<NpcPlaces.Placed>>(StringComparer.Ordinal);
            foreach (var (actor, list) in now.ByActor)
            {
                var keep = list.Where(p => !swapped.ContainsKey(p.Scene)).ToList();
                if (keep.Count > 0) byActor[actor] = keep;
            }
            foreach (var p in swapped.Values.SelectMany(l => l))
            {
                if (!byActor.TryGetValue(p.Actor, out var l)) byActor[p.Actor] = l = [];
                l.Add(p);
            }
            foreach (var (actor, list) in byActor.ToList())
                byActor[actor] = list.OrderBy(x => x.Scene, StringComparer.Ordinal).ThenBy(x => x.Hash).ToList();
        }
        return new PlacementSnapshot(byActor, game.ByActor.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal), swapped.Keys.ToHashSet(StringComparer.Ordinal));
    }

    /// The staged scene documents may have changed (an edit, undo, redo, write, a mod change): the next answer puts
    /// them on top again. Nothing is read from disk.
    public void StagedChanged() { _stagedGeneration++; _snapshot = null; }

    /// Files were written into a mod (<paramref name="modRoot"/>; null: not known which): reads of other mods are
    /// dropped (read again when next asked for), and the mod chosen for edits is checked again in the background.
    /// The game's own read stays.
    public void FilesChanged(string? modRoot = null)
    {
        string root = Root;
        lock (_lock)
            foreach (var k in _reads.Keys.Where(k => k.Length > 0 && k != root).ToList()) _reads.Remove(k);
        _snapshot = null;
        _ = RecheckAsync();
    }

    /// A file may have changed outside the app: the files of the mod chosen for edits are read again in the
    /// background. When the answer differs from the one held, it replaces it and <see cref="Replaced"/> is raised;
    /// true then. A check under way is joined. Nothing happens before the first read.
    public Task<bool> RecheckAsync()
    {
        string root = Root;
        Task<Base>? held;
        lock (_lock)
        {
            if (_recheck is { IsCompleted: false } running) return running;
            if (!_reads.TryGetValue(root, out held) || !held.IsCompletedSuccessfully) return Task.FromResult(false);
        }
        var was = held.Result;
        return _recheck = Task.Run(() =>
        {
            var fresh = new Base(_source.Read(root.Length == 0 ? null : root));
            lock (_lock)
            {
                FileReads++;
                if (SamePlaces(was.ByActor, fresh.ByActor)) return false;
                if (!_reads.TryGetValue(root, out var still) || !ReferenceEquals(still, held)) return false;   // read again meanwhile
                _reads[root] = Task.FromResult(fresh);
            }
            Replaced?.Invoke();
            return true;
        });
    }

    /// The files' answer was replaced (a file changed outside the app, or after a write): raised on the thread pool.
    public event Action? Replaced;

    /// The same placements, actor by actor, in the same order.
    public static bool SamePlaces(IReadOnlyDictionary<string, List<NpcPlaces.Placed>>? a, IReadOnlyDictionary<string, List<NpcPlaces.Placed>> b)
    {
        if (a == null || a.Count != b.Count) return false;
        foreach (var (actor, list) in a)
        {
            if (!b.TryGetValue(actor, out var other) || other.Count != list.Count) return false;
            for (int i = 0; i < list.Count; i++)
            {
                var (x, y) = (list[i], other[i]);
                // unchanged scenes come back as the very same objects (NpcPlaces' cache); staged ones are read anew
                if (ReferenceEquals(x, y)) continue;
                if (x.Scene != y.Scene || x.Hash != y.Hash || x.Actor != y.Actor || x.InstanceName != y.InstanceName || x.X != y.X || x.Y != y.Y || x.Z != y.Z
                    || x.RotY != y.RotY || x.MoveRadius != y.MoveRadius || !Equals(x.Gate, y.Gate) || x.Links.Count != y.Links.Count
                    || x.LinkedFrom.Count != y.LinkedFrom.Count || !x.AiLogic.SequenceEqual(y.AiLogic)) return false;
            }
        }
        return true;
    }
}

/// One answer of the <see cref="PlacementIndex"/>: where everyone is placed now (staged edits included) and where the
/// game's own files place them. Never changes once made.
public sealed class PlacementSnapshot
{
    internal PlacementSnapshot(Dictionary<string, List<NpcPlaces.Placed>> now, Dictionary<string, List<NpcPlaces.Placed>> game, IReadOnlySet<string> stagedScenes)
    {
        NowWithAnimals = now;
        GameWithAnimals = game;
        Now = now.Where(kv => NpcPlaces.IsCharacter(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        Game = game.Where(kv => NpcPlaces.IsCharacter(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        StagedScenes = stagedScenes;
    }

    /// Characters' placements now (no animals: lists of characters don't get cows), by actor.
    public IReadOnlyDictionary<string, List<NpcPlaces.Placed>> Now { get; }
    /// The same with cows' and cuccos' spots (the Places page offers them).
    public IReadOnlyDictionary<string, List<NpcPlaces.Placed>> NowWithAnimals { get; }
    /// Where the game's own files place each character (its home, however it is moved).
    public IReadOnlyDictionary<string, List<NpcPlaces.Placed>> Game { get; }
    public IReadOnlyDictionary<string, List<NpcPlaces.Placed>> GameWithAnimals { get; }
    /// The scenes whose placements came from staged documents.
    public IReadOnlySet<string> StagedScenes { get; }

    /// An actor's placements now (an animal's too).
    public IReadOnlyList<NpcPlaces.Placed> Of(string actor) => NowWithAnimals.GetValueOrDefault(actor) ?? [];
    /// An actor's placements in the game's own files.
    public IReadOnlyList<NpcPlaces.Placed> GameOf(string actor) => GameWithAnimals.GetValueOrDefault(actor) ?? [];

    /// The game's placements of these characters as the schedules' places (anchors with their positions), for
    /// "Show places" (what <see cref="Schedule.ScheduleReader.Places"/> reads by its own scan).
    public Dictionary<string, List<Schedule.Placement>> SchedulePlaces(IEnumerable<string> characters)
    {
        var res = new Dictionary<string, List<Schedule.Placement>>(StringComparer.Ordinal);
        foreach (var c in characters.Distinct())
        {
            var list = GameOf(c);
            if (list.Count == 0) continue;
            res[c] = list.Select(p => new Schedule.Placement(p.Scene, p.X, p.Y, p.Z, p.MoveRadius,
                p.Links.Where(l => l.Actor.StartsWith("Anchor", StringComparison.Ordinal)).Select(l => new Schedule.Anchor(l.Actor, l.X, l.Y, l.Z, l.RotY)).OrderBy(a => a.Name, StringComparer.Ordinal).ToList()))
                .OrderBy(p => p.Scene, StringComparer.Ordinal).ToList();
        }
        return res;
    }
}
