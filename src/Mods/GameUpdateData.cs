using System.Collections.Concurrent;
using System.Security.Cryptography;
using OotModStudio.Restbl;
using RestblCalculator.Core;
using RSTBSharp;
using ZsDicSharp;
using OotModStudio.Containers;

namespace OotModStudio.Mods;

public sealed record VersionDataResult(int Version, string Folder, int TableEntries, int Checksums, bool DictionaryPack, List<string> Warnings)
{
    public string Summary => $"{GameData.VersionName(Version)} data in {Folder}: {TableEntries:N0} size-table entries (the game's own table), {Checksums:N0} new checksums" +
                             (DictionaryPack ? ", the update's zstd dictionary pack" : "") + (Warnings.Count > 0 ? $"; {Warnings.Count} warning(s)" : "");
}

/// Builds what the RESTBL work needs for a game version the RESTBL Calculator's data doesn't have, into the
/// app-owned data folder <see cref="GameData"/> also reads (&lt;root&gt;/oot): the vanilla size table (the game's own
/// System/Resource table, read from the dump), checksums of every file the update changed or added (and of the files
/// inside its packs) under "&lt;path&gt;#&lt;version&gt;" keys like the Calculator's importer writes, and the zstd dictionary
/// pack when the update changed it. Unchanged files keep the older version's checksums (they are looked up newest first).
public static class GameUpdateData
{
    public static string GameDir(string extraRoot) => Path.Combine(extraRoot, Oot.OotId);

    /// <paramref name="only"/>: limit the checksums to these paths (tests; null = every changed and added file).
    public static VersionDataResult Build(GameUpdateReport report, GameFileSet to, GameData game, string extraRoot,
        IProgress<UpdateProgress>? progress = null, CancellationToken ct = default, Func<string, bool>? only = null)
    {
        string dir = GameDir(extraRoot);
        Directory.CreateDirectory(dir);
        var warnings = new List<string>();
        int version = to.Version;

        // 1. the vanilla size table: the game's own
        string tableName = game.Game.TableName(version);
        string tablePath = "System/Resource/" + tableName;
        var tableRaw = to.Read(tablePath) ?? throw new FileNotFoundException($"{to.Description} has no {tablePath}");
        var table = ResourceSizeTable.FromBinary(game.Decompress(tableRaw, tableName));
        int entries = table.Hashes.Count + table.Names.Count;
        progress?.Report(new UpdateProgress($"Read the {GameData.VersionName(version)} size table: {entries:N0} entries"));

        // 2. the dictionary pack, when the update brought a new one
        bool newPack = false;
        GameZstd? pack = null;
        if (to.Read(GameUpdateScanner.ZsDicPath) is { } packRaw)
        {
            string calcPack = Path.Combine(game.Game.DataDir, "ZsDic.pack.zs");
            if (!File.Exists(calcPack) || !SHA256.HashData(packRaw).AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(calcPack))))
            {
                newPack = true;
                pack = new GameZstd(packRaw);
                File.WriteAllBytes(Path.Combine(dir, "ZsDic.pack.zs"), packRaw);
                progress?.Report(new UpdateProgress("The update has its own zstd dictionary pack: kept for this version"));
            }
        }

        // 3. checksums for what changed (the older versions' checksums answer for everything else)
        var existing = Checksums.Load(game.Game.DataDir);
        int[] older = game.Versions.Where(v => v < version).ToArray();
        var paths = report.Changes.Where(c => c.Kind is ChangeKind.Changed or ChangeKind.Added || c.Kind == ChangeKind.Renamed)
            .Select(c => c.Kind == ChangeKind.Renamed ? c.NewPath! : c.Path)
            .Where(p => !p.StartsWith(GameFileSet.ExefsPrefix, StringComparison.Ordinal) && (only == null || only(p))).Distinct().ToList();
        var added = new ConcurrentDictionary<ulong, ulong>();
        var failures = new ConcurrentBag<string>();
        int done = 0;
        Parallel.ForEach(paths, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount), CancellationToken = ct }, p =>
        {
            try { if (to.Read(p) is { } raw) Add(p, p, raw, 0); }
            catch (Exception e) { failures.Add($"{p}: {e.Message}"); }
            int n = Interlocked.Increment(ref done);
            if (n % 64 == 0 || n == paths.Count) progress?.Report(new UpdateProgress($"Checksums: {p}", n, paths.Count));
        });
        if (!failures.IsEmpty) warnings.Add($"{failures.Count} file(s) couldn't be read for checksums, such as {failures.Order(StringComparer.Ordinal).First()}");

        var sums = Checksums.Load(dir);   // keep other versions built before
        foreach (var (k, v) in added) sums[k] = v;
        Checksums.Save(dir, sums);
        TableData.Save(dir, version, table);
        return new VersionDataResult(version, dir, entries, added.Count, newPack, warnings);

        void Add(string key, string path, byte[] raw, int depth)
        {
            byte[] plain = GameZstd.IsZstd(raw) ? pack?.Decompress(raw, path) ?? game.Decompress(raw, path) : raw;
            ulong h = Checksums.Hash(plain);
            if (older.Length == 0) added[Checksums.Key(key)] = h;
            else if (Checksums.Find(existing, key, version - 1, older) != h) added[Checksums.Key($"{key}#{version}")] = h;
            if (!game.Game.Opens(path, plain, depth)) return;
            foreach (var e in GameSarc.Open(plain).Entries) Add(key + "/" + e.Name, e.Name, e.Data, depth + 1);
        }
    }

    // helpers with plain types (tests can't reference the RESTBL engine's assemblies)
    internal static byte[] TableBinary(string dataRoot, int version) => TableData.Load(new Oot(dataRoot), version).ToBinary();
    internal static Dictionary<ulong, ulong> LoadChecksums(string dir) => Checksums.Load(dir);
    internal static string TableName(GameData game, int version) => game.Game.TableName(version);

    /// A compressed size-table file: <paramref name="baseVersion"/>'s vanilla table with some sizes set.
    internal static byte[] TableFile(GameData game, int baseVersion, IReadOnlyDictionary<string, uint>? sizes = null)
    {
        var t = ResourceSizeTable.FromBinary(game.Table(baseVersion).ToBinary());
        foreach (var (n, v) in sizes ?? new Dictionary<string, uint>()) t.SetSize(n, v);
        return game.Game.CompressTable(t.ToBinary());
    }
}
