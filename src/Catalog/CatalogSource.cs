using System.Security.Cryptography;
using System.Text;
using OotModStudio.Models;

namespace OotModStudio.Catalog;

/// What the catalog reads: Model/ files through an <see cref="IModelSource"/>, plus other romfs files
/// (Pack/ZsDic.pack.zs, Shader/ExternalBinaryString.bfres.zs, Pack/Actor/*.pack.zs) through <see cref="ReadRomfs"/>.
public sealed class CatalogSource : IDisposable
{
    IModelSource? _models;
    Func<string, byte[]?>? _readRomfs;
    IReadOnlyCollection<string>? _romfsPaths;
    // a dump opened only when something is read from it: a catalog found in the cache never opens it
    readonly Lazy<NupShare.Lease>? _dump;

    public required IModelSource Models { get => _models ?? _dump!.Value.Source; init => _models = value; }
    /// Reads any romfs file ("Pack/Actor/Player_Adult.pack.zs"); null when missing.
    public required Func<string, byte[]?> ReadRomfs { get => _readRomfs ?? ReadDump; init => _readRomfs = value; }
    /// Every romfs path, when the source can list them (used to find actor packs). Null = probe names derived from models.
    public IReadOnlyCollection<string>? RomfsPaths { get => _romfsPaths ?? (_dump is { } d ? (d.Value.Index.Keys as IReadOnlyCollection<string> ?? d.Value.Index.Keys.ToList()) : null); init => _romfsPaths = value; }

    byte[]? ReadDump(string p) => _dump!.Value.Index.TryGetValue(p, out var e) ? _dump.Value.Source.Read(e) : null;
    /// Identifies the data for the cache file name (path + size + timestamp).
    public required string CacheKey { get; init; }
    /// Fallback zstd dictionary pack (e.g. RestblCalculator's Data/oot/ZsDic.pack.zs) when the romfs has none.
    public string? ZsDicPackPath { get; init; }
    public string Description => _dump != null ? _description! : Models.Description;
    readonly string? _description;

    public CatalogSource() { }

    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    CatalogSource(string nupPath, string cacheKey, string? zsDicFallback, string? update = null)
    {
        _description = Path.GetFullPath(nupPath);
        _dump = new Lazy<NupShare.Lease>(() => NupShare.Acquire(nupPath, update), LazyThreadSafetyMode.ExecutionAndPublication);
        CacheKey = cacheKey;
        ZsDicPackPath = zsDicFallback;
    }

    /// Whether the dump has been opened (a catalog loaded from the cache never opens it).
    public bool Opened => _dump is { IsValueCreated: true } || _models != null;

    /// The whole layered romfs (base + update) of a .nup dump, read in place. Nothing is read from the dump until
    /// the catalog has to be built: the cache key needs only the file's path, size and time (the cache hit used to
    /// parse the whole dump first, 0.8–1.6 s, for nothing). The dump is the app's one shared copy (<see cref="NupShare"/>).
    public static CatalogSource FromNup(string nupPath, string? zsDicFallback = null)
    {
        var fi = new FileInfo(nupPath);
        if (!fi.Exists) throw new FileNotFoundException("The game dump isn't there.", nupPath);
        return new CatalogSource(nupPath, $"nup|{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}", zsDicFallback);
    }

    /// The game dump in use, a .nup or a romfs folder.
    public static CatalogSource For(Workspace.GameFiles files, string? zsDicFallback = null) =>
        files.Romfs is { } r ? new CatalogSource(r.Folder, r.FilesKey(), zsDicFallback, r.Update) : FromNup(files.Path, zsDicFallback);

    /// A folder of Model files plus (optionally) an extracted romfs for packs/dictionaries.
    public static CatalogSource FromFolders(string modelFolder, string? romfsFolder, string? zsDicFallback = null)
    {
        var models = new FolderSource(modelFolder);
        HashSet<string>? paths = null;
        if (romfsFolder != null && Directory.Exists(romfsFolder))
        {
            paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sub in new[] { "Pack", "Shader" })
            {
                var d = Path.Combine(romfsFolder, sub);
                if (Directory.Exists(d))
                    foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                        paths.Add(Path.GetRelativePath(romfsFolder, f).Replace('\\', '/'));
            }
        }
        long total = models.Entries.Sum(e => e.StoredSize);
        string key = $"folder|{models.Root.ToLowerInvariant()}|{models.Entries.Count}|{total}|{romfsFolder?.ToLowerInvariant()}|{paths?.Count}";
        return new CatalogSource
        {
            Models = models,
            ReadRomfs = p =>
            {
                if (romfsFolder != null) { var f = Path.Combine(romfsFolder, p); if (File.Exists(f)) return File.ReadAllBytes(f); }
                var e = models.Entries.FirstOrDefault(x => x.RomfsPath == p);
                return e?.ReadRaw();
            },
            RomfsPaths = paths,
            CacheKey = key,
            ZsDicPackPath = zsDicFallback,
        };
    }

    /// Short stable hash of <see cref="CacheKey"/> (16 hex digits).
    public string KeyHash => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(CacheKey + "|v" + GameCatalog.SchemaVersion)))[..16].ToLowerInvariant();

    public void Dispose() { if (_dump is { IsValueCreated: true } d) d.Value.Dispose(); }
}
