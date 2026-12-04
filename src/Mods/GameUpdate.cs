using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OotModStudio.Nup;
using OotModStudio.Restbl;

namespace OotModStudio.Mods;

// ------------------------------------------------------------------ one game version's files

/// One file of one game version. <see cref="Extent"/> is the file's place in the dump (two records with the same
/// extent in one dump are the same bytes, so they are never read); <see cref="Sha256"/> comes from the dump's TOC,
/// or is worked out (and kept) when a folder's file has to be compared.
public sealed class GameUpdateFile
{
    public required string Path { get; init; }
    public long Size { get; init; }
    public long Extent { get; init; } = -1;
    public int Index { get; init; } = -1;     // NUP file index
    public string? Full { get; init; }        // file on disk (folder sets)
    public byte[]? Sha256 { get; set; }
}

/// Every file of one game version (romfs paths as mods use them, exefs files as "exefs/&lt;name&gt;").
public abstract class GameFileSet : IDisposable
{
    public int Version { get; protected init; }
    public abstract string Description { get; }
    /// The same for the same files (a dump: its path, size and TOC hash plus the package; a folder: path and contents' sizes).
    public abstract string Identity { get; }
    /// Extents are only comparable between two sets of the same dump.
    public abstract string ExtentScope { get; }
    public abstract GameSource Source { get; }
    public IReadOnlyDictionary<string, GameUpdateFile> Files => _files;
    protected readonly Dictionary<string, GameUpdateFile> _files = new(StringComparer.Ordinal);

    public abstract byte[] Read(GameUpdateFile f);
    public byte[]? Read(string path) => _files.TryGetValue(path, out var f) ? Read(f) : null;
    public abstract byte[] Hash(GameUpdateFile f);
    public virtual void Dispose() { }

    /// The first bytes of a file (its zstd frame header), without reading the rest.
    public byte[]? Head(string path, int count = 32)
    {
        if (!_files.TryGetValue(path, out var f) || f.Size < 8) return null;
        using var s = OpenRead(f);
        var b = new byte[Math.Min(count, f.Size)];
        s.ReadExactly(b);
        return b;
    }

    protected abstract Stream OpenRead(GameUpdateFile f);

    public const string ExefsPrefix = "exefs/";

    /// The version a RESTBL file name carries ("System/Resource/ResourceSizeTable.Product.120.….rsizetable.zs" → 120).
    public static int? RestblVersion(IEnumerable<string> paths)
    {
        int? best = null;
        foreach (var p in paths)
        {
            if (!p.StartsWith("System/Resource/ResourceSizeTable.Product.", StringComparison.OrdinalIgnoreCase)) continue;
            var m = Regex.Match(p, @"ResourceSizeTable\.Product\.(\d+)\.", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out var v) && v > (best ?? -1)) best = v;
        }
        return best;
    }
}

/// Where a file set came from, enough to open it again (stored in the scan report).
public sealed record GameSource(string Kind, string Path, int Version, int Package = -1)
{
    public override string ToString() => Kind == "nup" ? $"{System.IO.Path.GetFileName(Path)} (package {Package})" : Path;
}

/// One version of the game inside a .nup dump: the base package, or an update package (a complete romfs in these
/// dumps; a partial one is laid over the base and the versions before it).
public sealed class NupFileSet : GameFileSet
{
    readonly GameDump _dump;
    public NupPackage Package { get; }
    public override string Description => $"{GameData.VersionName(Version)} ({Package.KindName} {Package.TitleIdHex}, {System.IO.Path.GetFileName(_dump.Path)})";
    public override string Identity => $"{_dump.Identity}|pkg{Package.Index}";
    public override string ExtentScope => _dump.Identity;
    public override GameSource Source => new("nup", _dump.Path, Version, Package.Index);

    internal NupFileSet(GameDump dump, NupPackage package, int version, IEnumerable<NupPackage> layers)
    {
        _dump = dump;
        Package = package;
        Version = version;
        var r = dump.Reader;
        foreach (var p in layers)
        {
            if (p.HasRomFs) foreach (var (i, rel) in r.GatherFiles(p.RomFsDir)) Add(rel, i);
            if (p.HasExeFs) foreach (var (i, rel) in r.GatherFiles(p.ExeFsDir)) Add(ExefsPrefix + rel, i);
        }

        void Add(string path, int i)
        {
            var f = r.Files[i];
            _files[path] = new GameUpdateFile { Path = path, Size = (long)f.Size, Extent = (long)f.ExtentOffset, Index = i, Sha256 = f.Sha256 };
        }
    }

    public override byte[] Read(GameUpdateFile f) => _dump.Reader.ReadFile(f.Index);
    protected override Stream OpenRead(GameUpdateFile f) => _dump.Reader.OpenFile(f.Index);
    public override byte[] Hash(GameUpdateFile f) => f.Sha256!;
}

/// A game version as a folder: an extracted romfs (or a folder holding romfs/ and exefs/). Hashes are worked out
/// only for files whose sizes match their counterpart.
public sealed class FolderFileSet : GameFileSet
{
    readonly string _root;
    readonly string _identity;
    public override string Description => $"{GameData.VersionName(Version)} ({_root})";
    public override string Identity => _identity;
    public override string ExtentScope => "folder:" + _root;
    public override GameSource Source => new("folder", _root, Version);

    /// <param name="update">a partial update's folder, laid over the first</param>
    public FolderFileSet(string root, int? version = null, string? update = null)
    {
        _root = System.IO.Path.GetFullPath(root);
        long total = 0;
        foreach (var r in new[] { _root, update }.OfType<string>()) total += Take(System.IO.Path.GetFullPath(r));
        Version = version ?? RestblVersion(_files.Keys) ?? throw new InvalidDataException($"No ResourceSizeTable under {_root}, so the game version isn't known: give it with --from/--to.");
        _identity = $"folder:{_root}|{_files.Count}|{total}";
    }

    long Take(string root)
    {
        string romfs = Directory.Exists(System.IO.Path.Combine(root, "romfs")) ? System.IO.Path.Combine(root, "romfs") : root;
        string exefs = System.IO.Path.Combine(root, "exefs");
        long total = 0;
        foreach (var f in Directory.EnumerateFiles(romfs, "*", SearchOption.AllDirectories))
        {
            var rel = System.IO.Path.GetRelativePath(romfs, f).Replace('\\', '/');
            if (rel.StartsWith("exefs/", StringComparison.OrdinalIgnoreCase)) continue;
            long len = new FileInfo(f).Length;
            total += len;
            _files[rel] = new GameUpdateFile { Path = rel, Size = len, Full = f };
        }
        if (romfs != root && Directory.Exists(exefs))
            foreach (var f in Directory.EnumerateFiles(exefs, "*", SearchOption.AllDirectories))
            {
                var rel = ExefsPrefix + System.IO.Path.GetRelativePath(exefs, f).Replace('\\', '/');
                long len = new FileInfo(f).Length;
                total += len;
                _files[rel] = new GameUpdateFile { Path = rel, Size = len, Full = f };
            }
        return total;
    }

    public override byte[] Read(GameUpdateFile f) => File.ReadAllBytes(f.Full!);
    protected override Stream OpenRead(GameUpdateFile f) => File.OpenRead(f.Full!);

    public override byte[] Hash(GameUpdateFile f)
    {
        if (f.Sha256 != null) return f.Sha256;
        using var s = new FileStream(f.Full!, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 17, FileOptions.SequentialScan);
        return f.Sha256 = SHA256.HashData(s);
    }
}

/// A game version found in a dump.
public sealed record DumpVersion(int Version, int Package, string Kind, string TitleId, uint TitleVersion, int Files)
{
    public string Name => GameData.VersionName(Version);
    public override string ToString() => Package < 0 ? $"{Name} (romfs folder)" : $"{Name} ({Kind} {TitleId}, title version {TitleVersion}, {Files:N0} files)";
}

/// A game dump opened for update scans: which game versions it holds, and each version's files. Of a .nup only the
/// TOC is read (the per-file SHA-256 and extents are in it); file contents are read one at a time when needed. An
/// extracted romfs holds its own version, and those of the base and update folders beside it.
public sealed class GameDump : IDisposable
{
    readonly NupReader? _reader;
    readonly List<Workspace.RomfsDump> _romfs = [];
    public NupReader Reader => _reader!;
    public string Path { get; }
    public string Identity { get; }
    public List<DumpVersion> Versions { get; } = [];
    readonly Dictionary<int, NupPackage> _packageFor = [];

    public GameDump(string nupPath)
    {
        if (Directory.Exists(nupPath))
        {
            _romfs = (Workspace.RomfsDump.Find(nupPath, out var why) ?? throw new InvalidDataException(why)).Versions();
            Path = _romfs[^1].Folder;
            Identity = "folder:" + Path;
            Versions.AddRange(_romfs.Select(r => new DumpVersion(r.Version, -1, "romfs", r.Folder, 0, 0)));
            return;
        }
        _reader = new NupReader(nupPath);
        Path = Reader.FilePath;
        Identity = $"nup:{Reader.FilePath}|{Reader.Super.FileSize}|{Convert.ToHexString(Reader.Super.TocSha256)[..16]}";
        foreach (var p in Reader.Packages.Where(p => p.HasRomFs && p.Kind is 0 or 1).OrderBy(p => p.Kind).ThenBy(p => p.Version))
        {
            var files = Reader.GatherFiles(p.RomFsDir);
            int? v = Reader.ResolveDir(p.RomFsDir, "System/Resource") is { } res
                ? GameFileSet.RestblVersion(Reader.GetChildren(res).Where(c => !c.IsDir).Select(c => "System/Resource/" + c.Name))
                : null;
            // no size table: number it after the title version (1.0.0 → 100 for a base without a table)
            int version = v ?? (int)((p.Version >> 16) * 100 + ((p.Version >> 8) & 0xFF) * 10 + (p.Version & 0xFF));
            if (_packageFor.ContainsKey(version)) continue;
            _packageFor[version] = p;
            Versions.Add(new DumpVersion(version, p.Index, p.KindName, p.TitleIdHex, p.Version, files.Count));
        }
        Versions.Sort((a, b) => a.Version.CompareTo(b.Version));
        if (Versions.Count == 0) { Reader.Dispose(); throw new InvalidDataException($"{nupPath} holds no game romfs"); }
    }

    public DumpVersion Highest => Versions[^1];

    public bool Has(int version) => Versions.Any(v => v.Version == version);

    /// The files of one version. An update package with far fewer files than the base is a partial layer: the base
    /// and older updates are laid under it (newest wins).
    public GameFileSet FilesFor(int version)
    {
        if (_romfs.Count > 0)
        {
            var r = _romfs.FirstOrDefault(r => r.Version == version) ?? throw new ArgumentException($"{Path} is {Highest.Name}, not {GameData.VersionName(version)}");
            // with the exefs beside it, when there is one
            static string Root(string romfs) => System.IO.Path.GetFileName(romfs).Equals("romfs", StringComparison.OrdinalIgnoreCase)
                && System.IO.Path.GetDirectoryName(romfs) is { } up && Directory.Exists(System.IO.Path.Combine(up, "exefs")) ? up : romfs;
            return new FolderFileSet(Root(r.Folder), version, r.Update == null ? null : Root(r.Update));
        }
        if (!_packageFor.TryGetValue(version, out var pkg)) throw new ArgumentException($"{System.IO.Path.GetFileName(Path)} has no package for {GameData.VersionName(version)} (it has {string.Join(", ", Versions.Select(v => v.Name))})");
        var layers = new List<NupPackage>();
        var basePkg = _packageFor.Values.FirstOrDefault(p => p.Kind == 0);
        bool partial = pkg.Kind == 1 && basePkg != null && Versions.First(v => v.Package == pkg.Index).Files < Versions.First(v => v.Package == basePkg.Index).Files / 2;
        if (partial)
            layers.AddRange(_packageFor.OrderBy(k => k.Key).Where(k => k.Key < version).Select(k => k.Value));
        layers.Add(pkg);
        return new NupFileSet(this, pkg, version, layers);
    }

    public void Dispose() => _reader?.Dispose();
}

// ------------------------------------------------------------------ what changed

public enum ChangeKind { Changed, Added, Removed, Renamed }

public sealed class FileChange
{
    public ChangeKind Kind { get; set; }
    /// The path in the old version (Removed, Changed, Renamed) or the new one (Added).
    public string Path { get; set; } = "";
    /// Renamed: the new path.
    public string? NewPath { get; set; }
    public long OldSize { get; set; }
    public long NewSize { get; set; }
    /// Renamed: the contents changed too (a ".Product.100." → ".Product.110." rename with new contents).
    public bool ContentChanged { get; set; }

    [JsonIgnore] public string Folder => GameUpdateReport.FolderOf(Path);
    [JsonIgnore] public string Shown => Kind == ChangeKind.Renamed ? $"{Path} → {NewPath}" : Path;
    public override string ToString() => $"{Kind,-8} {Shown}";
}

public sealed record FolderSummary(string Folder, int Changed, int Added, int Removed, int Renamed)
{
    public int Total => Changed + Added + Removed + Renamed;
}

/// The difference between two game versions, as a scan found it. Saved to
/// %LOCALAPPDATA%\OotModStudio\GameUpdates\&lt;from&gt;-&lt;to&gt;.json and used again while both sources are the same.
public sealed class GameUpdateReport
{
    public int From { get; set; }
    public int To { get; set; }
    public GameSource? FromSource { get; set; }
    public GameSource? ToSource { get; set; }
    public string FromIdentity { get; set; } = "";
    public string ToIdentity { get; set; } = "";
    public DateTime Made { get; set; }
    public int FromFiles { get; set; }
    public int ToFiles { get; set; }
    public List<FileChange> Changes { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    /// The vanilla size table / checksums the RESTBL work needs for <see cref="To"/>: where they came from.
    public string? DataBuilt { get; set; }

    [JsonIgnore] public string FromName => GameData.VersionName(From);
    [JsonIgnore] public string ToName => GameData.VersionName(To);
    [JsonIgnore] public bool ZsDicChanged => Changes.Any(c => c.Path.Equals(GameUpdateScanner.ZsDicPath, StringComparison.OrdinalIgnoreCase) && (c.Kind == ChangeKind.Changed || c.Kind == ChangeKind.Removed));
    [JsonIgnore] public bool ExefsChanged => Changes.Any(c => c.Path == GameFileSet.ExefsPrefix + "main");
    public int Count(ChangeKind k) => Changes.Count(c => c.Kind == k);

    public static string FolderOf(string path)
    {
        int slash = path.IndexOf('/');
        return slash < 0 ? "(root)" : path[..slash];
    }

    public List<FolderSummary> Folders() => Changes.GroupBy(c => c.Folder, StringComparer.OrdinalIgnoreCase)
        .Select(g => new FolderSummary(g.Key, g.Count(c => c.Kind == ChangeKind.Changed), g.Count(c => c.Kind == ChangeKind.Added),
            g.Count(c => c.Kind == ChangeKind.Removed), g.Count(c => c.Kind == ChangeKind.Renamed)))
        .OrderByDescending(f => f.Total).ThenBy(f => f.Folder, StringComparer.OrdinalIgnoreCase).ToList();

    /// Changes by the old version's path (Added: by the new path).
    public Dictionary<string, FileChange> ByOldPath() => Changes.Where(c => c.Kind != ChangeKind.Added).GroupBy(c => c.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    public HashSet<string> AddedPaths() => Changes.Where(c => c.Kind == ChangeKind.Added).Select(c => c.Path).ToHashSet(StringComparer.Ordinal);

    public string Summary => $"{FromName} → {ToName}: {Count(ChangeKind.Changed):N0} changed, {Count(ChangeKind.Added):N0} added, {Count(ChangeKind.Removed):N0} removed, {Count(ChangeKind.Renamed):N0} renamed";
}

public sealed record UpdateProgress(string Text, int Done = 0, int Total = 0);

/// Compares two game versions file by file without reading them where it can: a dump's TOC already has every
/// file's size, extent and SHA-256, so two versions in one dump (or two dumps) are compared from the TOC alone.
/// Folders are compared by size first and hashed only where sizes match.
public static class GameUpdateScanner
{
    public const string ZsDicPath = "Pack/ZsDic.pack.zs";
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() } };
    static readonly Regex Product = new(@"\.Product\.\d+\.", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static GameUpdateReport Diff(GameFileSet from, GameFileSet to, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        var r = new GameUpdateReport
        {
            From = from.Version, To = to.Version, FromSource = from.Source, ToSource = to.Source,
            FromIdentity = from.Identity, ToIdentity = to.Identity, Made = DateTime.Now,
            FromFiles = from.Files.Count, ToFiles = to.Files.Count,
        };
        bool sameDump = from.ExtentScope == to.ExtentScope;
        var removed = new List<GameUpdateFile>();
        int done = 0, total = from.Files.Count;
        foreach (var (path, a) in from.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (++done % 4096 == 0) progress?.Report(new UpdateProgress($"Comparing {path}", done, total));
            if (!to.Files.TryGetValue(path, out var b)) { removed.Add(a); continue; }
            if (sameDump && a.Extent >= 0 && a.Extent == b.Extent && a.Size == b.Size) continue;   // shared bytes
            if (a.Size != b.Size || !from.Hash(a).AsSpan().SequenceEqual(to.Hash(b)))
                r.Changes.Add(new FileChange { Kind = ChangeKind.Changed, Path = path, OldSize = a.Size, NewSize = b.Size });
        }
        var added = to.Files.Values.Where(b => !from.Files.ContainsKey(b.Path)).ToList();

        // renames: the same name with another version number in it (".Product.100." → ".Product.110."), then the same contents
        var addedLeft = added.ToDictionary(a => a.Path, StringComparer.Ordinal);
        var removedLeft = new List<GameUpdateFile>();
        var byProduct = added.Where(a => Product.IsMatch(a.Path)).GroupBy(a => Product.Replace(a.Path, ".Product.#."), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var removedProduct = removed.Where(x => Product.IsMatch(x.Path)).GroupBy(x => Product.Replace(x.Path, ".Product.#."), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var x in removed)
        {
            string key = Product.IsMatch(x.Path) ? Product.Replace(x.Path, ".Product.#.") : "";
            if (key.Length > 0 && removedProduct.Contains(key) && byProduct.TryGetValue(key, out var y) && addedLeft.Remove(y.Path))
            {
                bool same = x.Size == y.Size && from.Hash(x).AsSpan().SequenceEqual(to.Hash(y));
                r.Changes.Add(new FileChange { Kind = ChangeKind.Renamed, Path = x.Path, NewPath = y.Path, OldSize = x.Size, NewSize = y.Size, ContentChanged = !same });
            }
            else removedLeft.Add(x);
        }
        // same contents under a new path (same file type, by size first; a same-named file is preferred)
        var bySize = addedLeft.Values.GroupBy(a => (a.Size, Ext(a.Path))).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var x in removedLeft)
        {
            ct.ThrowIfCancellationRequested();
            GameUpdateFile? hit = null;
            if (x.Size > 0 && bySize.TryGetValue((x.Size, Ext(x.Path)), out var cands))
            {
                var h = from.Hash(x);
                foreach (var c in cands.OrderByDescending(c => System.IO.Path.GetFileName(c.Path).Equals(System.IO.Path.GetFileName(x.Path), StringComparison.OrdinalIgnoreCase)))
                    if (addedLeft.ContainsKey(c.Path) && to.Hash(c).AsSpan().SequenceEqual(h)) { hit = c; break; }
            }
            if (hit != null)
            {
                addedLeft.Remove(hit.Path);
                r.Changes.Add(new FileChange { Kind = ChangeKind.Renamed, Path = x.Path, NewPath = hit.Path, OldSize = x.Size, NewSize = hit.Size });
            }
            else r.Changes.Add(new FileChange { Kind = ChangeKind.Removed, Path = x.Path, OldSize = x.Size });
        }
        foreach (var a in addedLeft.Values) r.Changes.Add(new FileChange { Kind = ChangeKind.Added, Path = a.Path, NewSize = a.Size });
        r.Changes.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        progress?.Report(new UpdateProgress(r.Summary, total, total));
        return r;
    }

    /// "x.bfres.zs" → ".bfres.zs": renames are only matched between files of one type.
    static string Ext(string path)
    {
        var name = System.IO.Path.GetFileName(path);
        int dot = name.IndexOf('.');
        return dot < 0 ? "" : name[dot..].ToLowerInvariant();
    }

    // ------------------------------------------------------------------ cache

    public static string CacheFile(string cacheDir, int from, int to) => System.IO.Path.Combine(cacheDir, $"{from}-{to}.json");
    static string LastFile(string cacheDir) => System.IO.Path.Combine(cacheDir, "last-scan.json");

    public static void Save(string cacheDir, GameUpdateReport r)
    {
        Directory.CreateDirectory(cacheDir);
        string file = CacheFile(cacheDir, r.From, r.To);
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(r, Json));
        File.Move(tmp, file, overwrite: true);
        File.WriteAllText(LastFile(cacheDir), JsonSerializer.Serialize(new { From = r.From, To = r.To }, Json));
    }

    /// A saved scan for these two versions, when it was made from the same files.
    public static GameUpdateReport? Load(string cacheDir, int from, int to, string? fromIdentity = null, string? toIdentity = null)
    {
        try
        {
            string file = CacheFile(cacheDir, from, to);
            if (!File.Exists(file)) return null;
            var r = JsonSerializer.Deserialize<GameUpdateReport>(File.ReadAllText(file), Json);
            if (r == null) return null;
            if (fromIdentity != null && r.FromIdentity != fromIdentity) return null;
            if (toIdentity != null && r.ToIdentity != toIdentity) return null;
            return r;
        }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    /// The most recent scan (what `game-update plan` and `apply` work from).
    public static GameUpdateReport? LoadLast(string cacheDir)
    {
        try
        {
            if (!File.Exists(LastFile(cacheDir))) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(LastFile(cacheDir)));
            return Load(cacheDir, doc.RootElement.GetProperty("From").GetInt32(), doc.RootElement.GetProperty("To").GetInt32());
        }
        catch (Exception e) when (e is JsonException or IOException or KeyNotFoundException or InvalidOperationException) { return null; }
    }
}
