using System.Collections.Concurrent;
using System.IO.Hashing;
using OotModStudio.Containers;
using OotModStudio.Mods;
using OotModStudio.Workspace;
using RestblCalculator.Core;
using RSTBSharp;

namespace OotModStudio.Restbl;

/// What the size-table work reads from the user's own game dump: the game's size table, the original files to compare
/// with, and what the size model learns from (<see cref="BgymlModel"/>). Kept under %LOCALAPPDATA%\OotModStudio\restbl.
internal sealed class DumpTables(VanillaStore dump)
{
    const string TablePrefix = "System/Resource/ResourceSizeTable.Product.";

    /// Where what is learned from dumps is kept (tests: a folder of their own).
    internal static string Folder { get; set; } = Path.Combine(StudioConfig.RunningUnderTests ? AppPaths.Temp : AppPaths.Local, "restbl");

    /// The newest size table's path and version; null: the dump has none (a Model-only folder).
    readonly Lazy<(string Path, int Version)?> _table = new(() => dump.Paths.Where(p => p.StartsWith(TablePrefix, StringComparison.Ordinal))
        .Select(p => (Path: p, Version: RestblGenerator.FileVersion(p) ?? 0)).OrderByDescending(p => p.Version).Cast<(string, int)?>().FirstOrDefault());

    byte[]? TableFile() => _table.Value is { } t ? dump.Read(t.Path) : null;

    string? _id;
    /// Names the dump by its size table; null: it has none.
    public string? Id => _id ??= TableFile() is { } b ? XxHash64.HashToUInt64(b).ToString("x16") : null;

    static ResourceSizeTable Read(byte[] file) => ResourceSizeTable.FromBinary(GameZstd.Dictionaryless.Decompress(file));

    // ------------------------------------------------------------------ a data folder made from the dump

    /// A data folder laid out like the RESTBL Calculator's, with this dump's table and dictionaries (made once).
    public string DataRoot()
    {
        var file = TableFile() ?? throw new InvalidOperationException("The game dump has no size table (System/Resource), so one can't be built for mods. Use a full dump of the game.");
        string root = Path.Combine(Folder, "dump-" + Id), dir = Path.Combine(root, Oot.OotId);
        int version = _table.Value!.Value.Version;
        if (File.Exists(TableData.PathFor(dir, version))) return root;
        Directory.CreateDirectory(dir);
        if (dump.Read(ZsDictionaries.RomfsPath) is { } pack) File.WriteAllBytes(Path.Combine(dir, ZsDictionaries.FileName), pack);
        string tmp = Path.Combine(root, "." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        TableData.Save(tmp, version, Read(file), level: 3);
        File.Move(TableData.PathFor(tmp, version), TableData.PathFor(dir, version), overwrite: true);   // last, whole: its being there means the folder is done
        Directory.Delete(tmp, recursive: true);
        return root;
    }

    // ------------------------------------------------------------------ the original files

    readonly ConcurrentDictionary<string, Lazy<Dictionary<string, ulong>?>> _hashes = new(StringComparer.Ordinal);

    /// The checksum of the game's own copy of a file, or of a pack's member ("&lt;pack&gt;/&lt;member&gt;"); null: it has none.
    public ulong? Hash(GameData game, string key)
    {
        if (dump.Exists(key)) return Of(key)?.GetValueOrDefault("");
        int at = key.IndexOf(".pack.zs/", StringComparison.Ordinal);
        if (at < 0) return null;
        string pack = key[..(at + 8)];
        return dump.Exists(pack) && Of(pack) is { } all && all.TryGetValue(key[(at + 9)..], out var h) ? h : null;

        Dictionary<string, ulong>? Of(string path) => _hashes.GetOrAdd(path, p => new(() =>
        {
            if (dump.Read(p) is not { } raw) return null;
            var plain = game.Decompress(raw, p);
            var res = new Dictionary<string, ulong>(StringComparer.Ordinal) { [""] = Checksums.Hash(plain) };
            if (game.Game.Opens(p, plain, 0)) foreach (var e in GameSarc.Open(plain).Entries) res[e.Name] = Checksums.Hash(game.Decompress(e.Data, e.Name));
            return res;
        })).Value;
    }

    // ------------------------------------------------------------------ the size model

    /// The sizes learned from this dump: the saved ones, or learned now (about a minute, once per game version) and saved.
    /// Null when the dump has no table or can't be read.
    public BgymlModel? Sizes(GameData game)
    {
        if (Id is not { } id) return null;
        if (BgymlModel.Saved(id, Folder) is { } saved) return saved;
        try
        {
            var model = BgymlModel.Learn(BgymlModel.Samples(game, dump, Read(TableFile()!)), id);
            if (model.Types.Count == 0) return null;
            try { model.Save(Folder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // learned again next time
            return model;
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { return null; }
    }
}
