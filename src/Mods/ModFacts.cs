using System.Collections.Concurrent;
using OotModStudio.Import;

namespace OotModStudio.Mods;

/// What the Mods tab shows about a library mod, read from its folder in one walk: its game files, its code patches,
/// every file's size and time (for the install plan's key) and its model builds made by an older importer.
public sealed class ModFacts
{
    /// romfs-relative paths of every file the mod ships (per-mod RESTBLs and junk excluded), sorted ordinally.
    public required IReadOnlyList<(string RomfsPath, string FullPath)> Files { get; init; }
    /// Files under exefs/ (code patches).
    public required int CodePatchCount { get; init; }
    /// Every file under romfs/ and exefs/ with its size and time, sorted by full path (case ignored).
    public required IReadOnlyList<(string FullPath, long Length, long Ticks)> Entries { get; init; }
    /// The mod's model builds made with an older importer (or before importer versions were recorded).
    public required IReadOnlyList<(string Target, BuildSettings? Settings)> OlderBuilds { get; init; }

    /// How many of the mod's models were made here (imports and swaps) and can be made again.
    public int MadeHere { get; init; }

    /// Reads the folder (one walk of romfs/ and one of exefs/).
    public static ModFacts Scan(string modFolder)
    {
        Interlocked.Increment(ref _scans);
        if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(modFolder))) is { } parent) _scansUnder.AddOrUpdate(parent, 1, (_, n) => n + 1);
        var files = new List<(string, string)>();
        var entries = new List<(string, long, long)>();
        int patches = 0;
        string romfs = Path.Combine(modFolder, "romfs");
        if (Directory.Exists(romfs))
            foreach (var f in new DirectoryInfo(romfs).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                entries.Add((f.FullName, f.Length, f.LastWriteTimeUtc.Ticks));
                var rel = Path.GetRelativePath(romfs, f.FullName).Replace('\\', '/');
                if (!ModLibrary.IsIgnored(rel)) files.Add((rel, f.FullName));
            }
        string exefs = Path.Combine(modFolder, "exefs");
        if (Directory.Exists(exefs))
            foreach (var f in new DirectoryInfo(exefs).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                entries.Add((f.FullName, f.Length, f.LastWriteTimeUtc.Ticks));
                patches++;
            }
        files.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
        entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Item1, b.Item1));
        List<(string, BuildSettings?)> older;
        try { older = OlderBuildsOf(modFolder); }
        catch (Exception) { older = []; }
        int made;
        try { made = ReimportPlan.Models(modFolder).Count(); } catch (Exception) { made = 0; }
        return new ModFacts { MadeHere = made, Files = files, CodePatchCount = patches, Entries = entries, OlderBuilds = older };
    }

    /// The mod's model builds the importer made with an older version (or before versions were recorded): what the
    /// row's "made by an older importer" flag and its Rebuild link are for. A swap's record is never one:
    /// the importer doesn't make swaps, and the swap's own Rebuild (the Parts list) makes it again through the swap.
    public static List<(string Target, BuildSettings? Settings)> OlderBuildsOf(string modFolder) =>
        BuildRecords.ForMod(modFolder).Where(kv => kv.Key.StartsWith("Model/", StringComparison.Ordinal) && !Import.Swap.SwapBuild.IsSwap(kv.Value.Build)
                                                   && (kv.Value.Build == null || kv.Value.Build.Importer < ImportPipeline.ImporterVersion))
            .Select(kv => (kv.Key, kv.Value.Build)).ToList();

    static int _scans;
    static readonly ConcurrentDictionary<string, int> _scansUnder = new(StringComparer.OrdinalIgnoreCase);
    /// How many times the mods of one library folder were walked (tests and measurements).
    public static int ScansUnder(string libraryRoot) => _scansUnder.GetValueOrDefault(Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot)));
    /// How many times a mod folder was walked (tests and measurements).
    public static int Scans => Volatile.Read(ref _scans);

    // ------------------------------------------------------------------ the snapshot per mod

    sealed class Entry { public int Gen; public ModFacts? Facts; public int FactsGen = -1; }

    static readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    static readonly object _watchLock = new();

    /// Raised (on a watcher thread) when a mod folder whose facts are kept changed on disk: its full path.
    public static event Action<string>? Changed;

    static ModFacts() => ModWrites.Changed += w => Invalidate(w.Mod.Root);

    static string Key(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    /// The mod's facts: kept from the last walk until something in its romfs/, exefs/ or .imports.json changes
    /// (seen by a watcher on the library folder, or a write through <see cref="ModWrites"/>). Any thread.
    public static ModFacts Get(string modFolder)
    {
        string key = Key(modFolder);
        var e = _entries.GetOrAdd(key, _ => new Entry());
        bool watched = EnsureWatcher(Path.GetDirectoryName(key));
        int gen = Volatile.Read(ref e.Gen);
        lock (e) if (watched && e.Facts != null && e.FactsGen == gen) return e.Facts;
        var facts = Scan(key);
        lock (e) if (watched && Volatile.Read(ref e.Gen) == gen) { e.Facts = facts; e.FactsGen = gen; }
        return facts;
    }

    /// Stores a walk that was just made (<see cref="LibraryMod.Files"/> walks fresh every time).
    internal static void Store(string modFolder, ModFacts facts, int genBefore)
    {
        string key = Key(modFolder);
        if (!_entries.TryGetValue(key, out var e)) return;
        lock (e) if (Volatile.Read(ref e.Gen) == genBefore) { e.Facts = facts; e.FactsGen = genBefore; }
    }

    internal static int GenerationOf(string modFolder)
    {
        string key = Key(modFolder);
        var e = _entries.GetOrAdd(key, _ => new Entry());
        EnsureWatcher(Path.GetDirectoryName(key));
        return Volatile.Read(ref e.Gen);
    }

    /// A number that changes whenever something in the mod folder's romfs/, exefs/ or .imports.json changes (or a
    /// write through <see cref="ModWrites"/>); null when the folder can't be watched (then ask the disk). Any mod
    /// folder, in the library or not. Cheap: nothing is read.
    public static int? WatchedGeneration(string modFolder)
    {
        string key; try { key = Key(modFolder); } catch { return null; }
        var e = _entries.GetOrAdd(key, _ => new Entry());
        if (!EnsureWatcher(Path.GetDirectoryName(key))) return null;
        return Volatile.Read(ref e.Gen);
    }

    /// Forget a mod's facts: the next question walks its folder again.
    public static void Invalidate(string modFolder)
    {
        string key; try { key = Key(modFolder); } catch { return; }
        if (_entries.TryGetValue(key, out var e)) Interlocked.Increment(ref e.Gen);
    }

    static void InvalidateUnder(string root)
    {
        string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        foreach (var kv in _entries)
            if (kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { Interlocked.Increment(ref kv.Value.Gen); Changed?.Invoke(kv.Key); }
    }

    /// One watcher per library folder, made before the first walk under it. False when it can't be watched: then
    /// nothing is kept (every question walks, as before).
    static bool EnsureWatcher(string? root)
    {
        if (root == null) return false;
        if (_watchers.ContainsKey(root)) return true;
        lock (_watchLock)
        {
            if (_watchers.ContainsKey(root)) return true;
            if (!Directory.Exists(root)) return false;
            try
            {
                var w = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                };
                w.Changed += (_, a) => OnEvent(root, a.FullPath);
                w.Created += (_, a) => OnEvent(root, a.FullPath);
                w.Deleted += (_, a) => OnEvent(root, a.FullPath);
                w.Renamed += (_, a) => { OnEvent(root, a.OldFullPath); OnEvent(root, a.FullPath); };
                w.Error += (_, _) =>
                {
                    // overflow, or the folder went: forget everything under it and watch again on the next question
                    lock (_watchLock) { if (_watchers.TryRemove(root, out var gone)) gone.Dispose(); }
                    InvalidateUnder(root);
                };
                w.EnableRaisingEvents = true;
                _watchers[root] = w;
                return true;
            }
            catch (Exception) { return false; }
        }
    }

    static void OnEvent(string root, string path)
    {
        string rel;
        try { rel = Path.GetRelativePath(root, path); } catch { return; }
        if (rel.StartsWith("..", StringComparison.Ordinal)) return;
        int cut = rel.IndexOfAny(['\\', '/']);
        string mod = cut < 0 ? rel : rel[..cut];
        string rest = cut < 0 ? "" : rel[(cut + 1)..];
        // only what the facts are made from: romfs/, exefs/, .imports.json (or the mod folder itself)
        if (rest.Length > 0 && !(rest.StartsWith("romfs", StringComparison.OrdinalIgnoreCase) || rest.StartsWith("exefs", StringComparison.OrdinalIgnoreCase) || rest.Equals(".imports.json", StringComparison.OrdinalIgnoreCase))) return;
        string key = Path.Combine(root, mod);
        if (!_entries.TryGetValue(key, out var e)) return;   // not a mod anyone asked about (the studio's install folders)
        Interlocked.Increment(ref e.Gen);
        Changed?.Invoke(key);
    }
}
