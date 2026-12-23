using System.Collections.Concurrent;
using OotModStudio.Mods;

namespace OotModStudio.Catalog;

/// The game's actors, read once from every actor pack (Pack/Actor/&lt;Actor&gt;.pack.zs, through
/// <see cref="ActorPacks.Read"/>) and looked up both ways: an actor's <see cref="ActorInfo"/> (its model path and
/// model project, animation sets, components such as PhysicsRef/ClothRef/ASRef, and the bind facts), and every actor
/// that shows a model, with the plain character among them for a swap onto Young or Adult Link.
///
/// One index per game dump: <see cref="For"/> / <see cref="ForAsync"/> build it in the background from the game's
/// own copies and share it between every Studio on the same dump (<see cref="Studio.DumpKey"/>); a build that could
/// not read the packs is never kept. <see cref="Read"/> answers for one actor as a mod changes it. The catalog keeps
/// the actors of its characters and gear in its cache file and indexes them with <see cref="From"/>.
public sealed class ActorIndex
{
    readonly Dictionary<string, ActorInfo> _byName;
    readonly Dictionary<string, List<string>> _byModel;

    ActorIndex(IEnumerable<ActorInfo> actors, IReadOnlyList<string> failures, int packs)
    {
        _byName = new(StringComparer.Ordinal);
        foreach (var a in actors.OrderBy(a => a.Name, StringComparer.Ordinal)) _byName.TryAdd(a.Name, a);
        _byModel = _byName.Values.Where(a => a.ModelPath != null)
            .GroupBy(a => a.ModelPath!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(a => a.Name).ToList(), StringComparer.OrdinalIgnoreCase);
        Failures = failures;
        Packs = packs;
    }

    /// An empty index.
    public static readonly ActorIndex Empty = new([], [], 0);

    /// Every actor read, by name (ordinal).
    public IReadOnlyDictionary<string, ActorInfo> Actors => _byName;
    /// Packs that could not be read ("Pack/Actor/X.pack.zs: why").
    public IReadOnlyList<string> Failures { get; }
    /// How many packs were looked at.
    public int Packs { get; }

    public ActorInfo? Actor(string name) => _byName.GetValueOrDefault(name);

    /// Every actor whose model is <paramref name="modelRomfs"/> ("Model/X.Y.bfres.zs"), by name; empty when none.
    public IReadOnlyList<string> ActorsUsingModel(string modelRomfs) => _byModel.TryGetValue(modelRomfs, out var l) ? l : [];

    /// Every model a game actor shows -> its actors (by name).
    public IReadOnlyDictionary<string, List<string>> Models => _byModel;

    /// The plain character actor that shows a model, for the player of that age (see <see cref="PlainCharacter"/>).
    public string? CharacterFor(string modelRomfs, bool adult) => PlainCharacter(ActorsUsingModel(modelRomfs), adult);

    /// The plain character among the actors that share a model (Saria's model is shown by Npc_Kokiri_Saria_Child,
    /// _Adult, _Child_OcarinaHolder, Dm_Saria …): never the player's own actors; Npc_ first, cutscene (Dm_) copies
    /// last, a name with the player's age (_Child / _Adult) before one without, then the shortest name. Null when none.
    public static string? PlainCharacter(IEnumerable<string> actors, bool adult)
    {
        string age = adult ? "_Adult" : "_Child";
        return actors
            .Where(a => !a.StartsWith("Player_", StringComparison.Ordinal) && !a.StartsWith("PouchPlayer_", StringComparison.Ordinal))
            .OrderBy(a => a.StartsWith("Npc_", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(a => a.StartsWith("Dm_", StringComparison.Ordinal) ? 1 : 0)
            .ThenBy(a => a.Contains(age + "_", StringComparison.Ordinal) || a.EndsWith(age, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(a => a.Length).ThenBy(a => a, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    // ------------------------------------------------------------------ building

    const string PackDir = "Pack/Actor/", PackExt = ".pack.zs";

    /// "Pack/Actor/&lt;actor&gt;.pack.zs" (<see cref="ResourcePaths.ActorPack"/>).
    public static string PackPath(string actor) => ResourcePaths.ActorPack(actor);

    /// The actor names of the packs among <paramref name="romfsPaths"/> (directly under Pack/Actor), sorted.
    public static List<string> PackNames(IEnumerable<string> romfsPaths) =>
        romfsPaths.Where(p => p.StartsWith(PackDir, StringComparison.Ordinal) && p.EndsWith(PackExt, StringComparison.Ordinal) && p.IndexOf('/', PackDir.Length) < 0)
                  .Select(p => p[PackDir.Length..^PackExt.Length]).Distinct().Order(StringComparer.Ordinal).ToList();

    /// An index of actors read before (the catalog's cache file).
    public static ActorIndex From(IEnumerable<ActorInfo> actors) => new(actors, [], 0);

    /// Reads the packs of <paramref name="actors"/> in parallel. <paramref name="readPlainPack"/> gets a pack's romfs
    /// path and returns it unpacked (null: no such pack); <paramref name="modelExists"/> says whether a model path
    /// exists (an actor whose model file is missing gets no <see cref="ActorInfo.ModelPath"/>). The names come from the
    /// game's own list, so a pack that isn't there now (a folder or drive away for a moment) is a failed read, not an
    /// actor less: failed packs are read once more at the end, and those that still fail are listed in
    /// <see cref="Failures"/>; cancelling throws.
    public static ActorIndex Build(IReadOnlyCollection<string> actors, Func<string, byte[]?> readPlainPack, Func<string, bool>? modelExists,
                                   ParallelOptions? options = null, Action<string>? onRead = null)
    {
        var found = new ConcurrentBag<ActorInfo>();
        var failures = new ConcurrentBag<string>();
        var again = new ConcurrentBag<string>();
        options ??= Workspace.Throttle.CpuOptions();
        Parallel.ForEach(actors, options, name =>
        {
            if (TryRead(name) != null) again.Add(name);
            onRead?.Invoke(name);
        });
        options.CancellationToken.ThrowIfCancellationRequested();
        Parallel.ForEach(again, options, name => { if (TryRead(name) is { } why) failures.Add($"{PackPath(name)}: {why}"); });
        options.CancellationToken.ThrowIfCancellationRequested();
        return new ActorIndex(found, failures.Order(StringComparer.Ordinal).ToList(), actors.Count);

        // null: read (or a pack without an actor of its name); else why not
        string? TryRead(string name)
        {
            string path = PackPath(name);
            try
            {
                if (readPlainPack(path) is not { } plain) return "not found (it is in the game's file list)";
                if (ActorPacks.Read(name, path, plain, modelExists) is { } info) found.Add(info);
                return null;
            }
            catch (Exception e) { return e.Message; }
        }
    }

    // ------------------------------------------------------------------ one per game dump

    static readonly object Gate = new();
    /// Builds by <see cref="Studio.DumpKey"/>: running or done. A failed or cancelled one is dropped.
    static readonly Dictionary<string, Task<ActorIndex>> Builds = new(StringComparer.Ordinal);

    /// The index of the Studio's game dump, built once per dump (a few seconds) and shared; throws when there is no
    /// dump or its packs can't be read (then the next call tries again).
    public static ActorIndex For(Studio studio) => ForAsync(studio).GetAwaiter().GetResult();

    /// Starts (or joins) the background build for the Studio's game dump.
    public static Task<ActorIndex> ForAsync(Studio studio)
    {
        string key = studio.DumpKey;
        if (key.Length == 0) return Task.FromException<ActorIndex>(new InvalidOperationException("The game dump is needed (set it in Settings)."));
        lock (Gate)
        {
            if (Builds.TryGetValue(key, out var running) && !running.IsFaulted && !running.IsCanceled) return running;
            // one dump at a time is what an app works on: an index of another dump is let go
            foreach (var k in Builds.Keys.Where(k => k != key && Builds[k].IsCompleted).ToList()) Builds.Remove(k);
            var task = Task.Run(() => BuildFromGame(studio));
            Builds[key] = task;
            task.ContinueWith(t => { lock (Gate) if (Builds.TryGetValue(key, out var cur) && cur == t) Builds.Remove(key); },
                CancellationToken.None, TaskContinuationOptions.NotOnRanToCompletion, TaskScheduler.Default);
            return task;
        }
    }

    /// The index of the Studio's game dump when it is already built; null otherwise (nothing is started).
    public static ActorIndex? Ready(Studio studio)
    {
        string key = studio.DumpKey;
        lock (Gate) return key.Length > 0 && Builds.TryGetValue(key, out var t) && t.IsCompletedSuccessfully ? t.Result : null;
    }

    /// The index as kept on disk (<see cref="DumpCache"/>): every actor, the packs that couldn't be read, how many.
    internal sealed record Kept(List<ActorInfo> Actors, List<string> Failures, int Packs);
    internal const int CacheSchema = 2;   // 2: lists kept before could lack actors whose packs were away while they were read

    static ActorIndex BuildFromGame(Studio studio)
    {
        // read before (this dump, this data folder): 8,373 packs not unpacked again (0.85–7 s every session)
        string? key = DumpCache.KeyFor(studio);
        if (DumpCache.Load<Kept>("actors", key, CacheSchema) is { Actors.Count: > 0 } kept) return new ActorIndex(kept.Actors, kept.Failures, kept.Packs);
        var van = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        var names = PackNames(van.Paths);
        ActorIndex ix;
        using (Workspace.Throttle.Lowered()) ix = Build(names, p => ModdedRomfs.ReadGame(studio, p)?.Plain, van.Exists);
        // the packs could not be unpacked (no game data folder, the dump went away): not an index, not kept
        if (ix.Packs > 0 && ix.Failures.Count * 2 > ix.Packs)
            throw new InvalidDataException($"{ix.Failures.Count} of {ix.Packs} actor packs couldn't be read (first: {ix.Failures[0]})");
        // a dump closed or changed while it was read leaves packs out: used now, read again next time
        if (ix.Failures.Count == 0) DumpCache.Save("actors", key, CacheSchema, new Kept([.. ix._byName.Values], [.. ix.Failures], ix.Packs));
        return ix;
    }

    /// One actor as the mod <paramref name="modRoot"/> has it (its own copy of the pack, whose model may be one the
    /// mod adds), else as the game has it; null when there is no such actor. Uses the built index when it is ready
    /// and the mod leaves the pack alone; otherwise reads that one pack.
    public static ActorInfo? Read(Studio studio, string actor, string? modRoot = null)
    {
        string pack = PackPath(actor);
        bool modded = ModdedRomfs.Override(modRoot, pack) != null;
        // a pack the index couldn't read isn't an actor the game lacks: it is read now
        if (!modded && Ready(studio) is { } ix && (ix.Actor(actor) is not null || !ix.Failures.Any(f => f.StartsWith(pack + ":", StringComparison.Ordinal)))) return ix.Actor(actor);
        if (ModdedRomfs.Read(studio, pack, modded ? modRoot : null) is not { } f) return null;
        bool Exists(string rel) => (modded && ModdedRomfs.Override(modRoot, rel) != null) || (studio.Vanilla?.Exists(rel) ?? false);
        return ActorPacks.Read(actor, pack, f.Plain, Exists);
    }
}
