using OotModStudio.Mods;
using RestblCalculator.Core;
using RSTBSharp;
using SarcSharp;
using OotModStudio.Workspace;

namespace OotModStudio.Restbl;

/// The walk over a mod's files follows the RESTBL Calculator's RestblGenerator (BladesawStudios/RSTBTool, AGPL-3.0);
/// the calculator itself (the user's download) decompresses, compares and sizes every file.
/// What <see cref="RestblGenerator.Generate"/> gives (write: false) for one installed mod folder, with
/// what each file adds remembered across sessions (keyed by the file's path, size and time, the game data, the
/// version and the app build: <see cref="InstallMemory"/>): an install that changed one file reads that file again,
/// not all 800, and the first install of a session reads none it knew. Every step is the generator's own, in its order, through the same public calls
/// (<see cref="Game.Decompress"/>, <see cref="Checksums"/>, <see cref="Game.Size"/>, <see cref="Game.EntryNames"/>,
/// <see cref="Game.Opens"/>), so the entries and warnings are the ones it gives; RestblScanTests holds the two to the
/// same result. Its "This looks like a ... mod" check is left out (the install drops that warning) and the files are
/// read on <see cref="Options"/> threads below the window's priority (the generator used every core at full priority, each holding a decompressed file).
internal static class RestblScan
{
    /// What one file adds to the table: (entry, size) pairs, the warnings it gave, and whether it differs from vanilla.
    internal sealed record FileResult(long Length, long Ticks, (string Name, uint Size)[] Sizes, string[] Failures, bool Modified)
    {
        /// The file couldn't be opened (a passing state, not its content): not remembered.
        internal bool Passing { get; init; }

        internal InstallMemory.RestblRow ToRow() => new(Length, Ticks, [.. Sizes.Select(s => s.Name)], [.. Sizes.Select(s => s.Size)], Failures, Modified);
        internal static FileResult Of(InstallMemory.RestblRow r) => new(r.L, r.T, [.. r.N.Zip(r.S)], r.F, r.M);
    }

    /// <inheritdoc cref="Generate(GameData, int, string)"/> <paramref name="filesRead"/>: how many files were read
    /// (the others were known).
    public static RestblResult Generate(GameData game, int version, string modFolder, out int filesRead) =>
        Generate(game, version, modFolder, InstallMemory.Shared, out filesRead);

    /// <inheritdoc cref="Generate(GameData, int, string, out int)"/> With a given memory (tests).
    /// (null: none, every file is read).
    internal static RestblResult Generate(GameData game, int version, string modFolder, InstallMemory? memory, out int filesRead, IProgress<(int Done, int Total)>? progress = null)
    {
        var g = game.Game;
        if (!game.Versions.Contains(version)) throw new InvalidOperationException($"No vanilla RESTBL for {g.Name} {RestblGenerator.VersionName(version)}.");
        var roots = g.FindRoots(modFolder);
        var array = Enumerate(roots.Main, "").Concat(roots.Dlc != null ? Enumerate(roots.Dlc, "Aoc/0010/") : []).OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        var warnings = new List<string>();
        var vanilla = game.Table(version);
        // a file named for another version is read when this version's own table lists it: the game loads it (the RESTBL
        // Calculator's rule, 1.0.2 included; its first builds skipped every one)
        var visit = array.Where(f => RestblGenerator.FileVersion(f.Path) is not { } v || v == version || vanilla.Contains(g.CanonicalName(f.Path))).ToArray();
        foreach (var item in array.Except(visit).Where(f => !Path.GetFileName(f.Path).StartsWith("ResourceSizeTable.", StringComparison.OrdinalIgnoreCase)).GroupBy(f => RestblGenerator.FileVersion(f.Path)!.Value, f => f.Path))
            warnings.Add($"Skipped {item.Count()} file{(item.Count() == 1 ? "" : "s")} named for {RestblGenerator.VersionName(item.Key)} ({string.Join(", ", item.Take(3))}{(item.Count() > 3 ? ", ..." : "")}), which the {RestblGenerator.VersionName(version)} table has never listed. If the mod is for a newer version, pick that version.");

        var shelf = memory?.Restbl(Key(game), version);
        var results = new FileResult[visit.Length];
        int read = 0;
        Parallel.For(0, visit.Length, Options(), i =>
        {
            using var below = Throttle.Lowered();
            var (path, full, length, ticks) = visit[i];
            if (shelf != null && shelf.TryGet(full, length, ticks, out var known)) { results[i] = FileResult.Of(known); return; }
            results[i] = Read(game, version, vanilla, path, full, length, ticks);
            int n = Interlocked.Increment(ref read);
            progress?.Report((n, visit.Length));
            if (!results[i].Passing) shelf?.Put(full, results[i].ToRow());
        });

        var sizes = new Dictionary<string, uint>(StringComparer.Ordinal);
        var failures = new List<string>();
        int modified = 0;
        foreach (var r in results)
        {
            foreach (var (name, size) in r.Sizes) sizes[name] = sizes.TryGetValue(name, out var other) ? Math.Max(other, size) : size;
            failures.AddRange(r.Failures);
            if (r.Modified) modified++;
        }
        warnings.AddRange(failures.Order(StringComparer.Ordinal));
        var entries = new List<RestblEntry>();
        foreach (var (name, num2) in sizes.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            uint? van = vanilla.TryGetSize(name, out var size) ? size : null;
            if (num2 == 0)
            {
                if (van.HasValue) entries.Add(new RestblEntry(name, van, 0u, 0u));
                continue;
            }
            entries.Add(new RestblEntry(name, van, num2, Math.Max(num2, van.GetValueOrDefault())));
        }
        filesRead = read;
        return new RestblResult(version, roots.Main, null, entries, warnings, array.Length, modified);
    }

    /// Threads for reading files to size them: <see cref="Throttle.Cpu"/>, but two on a 2-core PC (where Cpu leaves
    /// one), since each runs below the window's priority: a first install there took 8.5 s on one thread against 5 s
    /// with the generator's two. Never more than the PC has.
    internal static ParallelOptions Options() => new() { MaxDegreeOfParallelism = Math.Max(Throttle.Cpu, Math.Min(2, Throttle.Processors)) };

    /// Forgets what is known of these files (they were just written or removed).
    /// (Every version's rows of this game data: a file written for one version is written for all.)
    public static void Forget(GameData game, IEnumerable<string> files) => Forget(game, files, InstallMemory.Shared);

    internal static void Forget(GameData game, IEnumerable<string> files, InstallMemory memory)
    {
        var list = files as ICollection<string> ?? files.ToList();
        if (list.Count == 0) return;
        string key = Key(game);
        foreach (int v in game.Versions) memory.Restbl(key, v).Forget(list);
    }

    /// What a remembered size depends on besides the file: the game data and the RESTBL Calculator build.
    static string Key(GameData game) => InstallMemory.GameKey(game) + "|" + GameData.SizesKey;

    /// One file, as the generator's Visit reads it (its catch for the whole file included).
    static FileResult Read(GameData game, int version, ResourceSizeTable vanilla, string path, string full, long length, long ticks)
    {
        var sizes = new List<(string, uint)>();
        var failures = new List<string>();
        bool modified = false;
        byte[] raw;
        // a file that can't be opened now (the emulator or a sync tool holds it) says so as the generator does, but
        // isn't remembered: it is read again next time, not skipped for as long as its size and time stay
        try { raw = File.ReadAllBytes(full); }
        catch (Exception ex) { return new FileResult(length, ticks, [], [path + " was skipped: " + ex.Message], false) { Passing = true }; }
        try
        {
            if (Visit(game, version, vanilla, sizes, failures, path, path, raw, false, 0)) modified = true;
        }
        catch (Exception ex) { failures.Add(path + " was skipped: " + ex.Message); }
        return new FileResult(length, ticks, [.. sizes], [.. failures], modified);
    }

    static bool Visit(GameData game, int version, ResourceSizeTable vanilla,
                      List<(string, uint)> sizes, List<string> failures, string key, string path, byte[] raw, bool inDlcPack, int depth)
    {
        var g = game.Game;
        string text = g.CanonicalName(path);
        if (text.EndsWith(".rsizetable", StringComparison.Ordinal) || Path.GetFileName(path).StartsWith("ResourceSizeTable.", StringComparison.OrdinalIgnoreCase)) return false;
        byte[] array = g.Decompress(raw, path);
        if (Checksums.Find(game.VanillaChecksums, key, version, game.Versions) == Checksums.Hash(array)) return false;
        if (g.Size(path, raw, array) is { } size)
            foreach (string name in g.EntryNames(text, inDlcPack, vanilla)) sizes.Add((name, size));
        if (!g.Opens(path, array, depth)) return true;
        bool inDlcPack2 = depth == 0 && key.StartsWith("Aoc/0010/", StringComparison.Ordinal) && text.EndsWith(".pack", StringComparison.Ordinal);
        foreach (SarcEntry entry in SarcFile.FromBinary(array).Entries)
        {
            try { Visit(game, version, vanilla, sizes, failures, key + "/" + entry.Name, entry.Name, entry.Data, inDlcPack2, depth + 1); }
            catch (Exception ex) { failures.Add($"{key}/{entry.Name} was skipped: {ex.Message}"); }
        }
        return true;
    }

    /// The generator's file list: everything under the root but desktop.ini, Thumbs.db, rules.txt and dot files, with
    /// each file's size and time from the same walk (no file is opened to learn them).
    static IEnumerable<(string Path, string Full, long Length, long Ticks)> Enumerate(string root, string prefix)
    {
        if (!Directory.Exists(root)) return [];
        return new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(f => f.Name is not ("desktop.ini" or "Thumbs.db" or "rules.txt") && !f.Name.StartsWith('.'))
            .Select(f => (prefix + Path.GetRelativePath(root, f.FullName).Replace('\\', '/'), f.FullName, f.Length, f.LastWriteTimeUtc.Ticks));
    }
}
