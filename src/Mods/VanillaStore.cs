using OotModStudio.Models;
using OotModStudio.Nup;

namespace OotModStudio.Mods;

/// Read access to the vanilla game files (base + newest update) for pack merging and path checks.
/// Backed by the .nup dump (layered, read in place) or by an extracted romfs folder.
public sealed class VanillaStore : IDisposable
{
    readonly NupShare.Lease? _lease;   // the one parsed copy of the dump, shared with the catalog and the Workshop
    NupSource? _nup => _lease?.Source;
    readonly string? _romfs;
    readonly IReadOnlyDictionary<string, ModelEntry>? _index;
    readonly HashSet<string>? _folderPaths;

    public string Description { get; }

    VanillaStore(NupShare.Lease lease)
    {
        _lease = lease;
        _index = lease.Index;
        Description = lease.Source.Description;
    }

    VanillaStore(string romfs)
    {
        _romfs = romfs;
        _folderPaths = Directory.EnumerateFiles(romfs, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(romfs, f).Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
        Description = romfs;
    }

    public static VanillaStore? Open(string? nupPath, string? romfs)
    {
        if (!string.IsNullOrEmpty(nupPath) && File.Exists(nupPath)) return new VanillaStore(NupShare.Acquire(nupPath));
        if (!string.IsNullOrEmpty(romfs) && Directory.Exists(romfs)) return new VanillaStore(romfs);
        return null;
    }

    public int Count => _index?.Count ?? _folderPaths!.Count;

    /// Every romfs path in the game files.
    public IEnumerable<string> Paths => _index?.Keys ?? (IEnumerable<string>)_folderPaths!;

    public bool Exists(string romfsPath) => _index?.ContainsKey(romfsPath) ?? _folderPaths!.Contains(romfsPath);

    public byte[]? Read(string romfsPath)
    {
        if (_index != null) return _index.TryGetValue(romfsPath, out var e) ? _nup!.Read(e) : null;
        var p = Path.Combine(_romfs!, romfsPath);
        return File.Exists(p) ? File.ReadAllBytes(p) : null;
    }

    /// The first <paramref name="count"/> bytes of a game file (all of it when it is shorter), without reading the
    /// rest: a zstd frame header says which dictionary the file is packed with. Null when the game has no such file.
    public byte[]? ReadHead(string romfsPath, int count)
    {
        if (_index != null)
        {
            if (!_index.TryGetValue(romfsPath, out var e)) return null;
            if (e.NupFileIndex < 0 || _nup == null) { var all = _nup?.Read(e) ?? e.Source.Read(e); return all.Length > count ? all[..count] : all; }
            using var s = _nup.Reader.OpenFile(e.NupFileIndex);
            var buf = new byte[(int)Math.Min(count, e.StoredSize > 0 ? e.StoredSize : count)];
            int n = s.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
            return n == buf.Length ? buf : buf[..n];
        }
        var p = Path.Combine(_romfs!, romfsPath);
        if (!File.Exists(p)) return null;
        using var fs = File.OpenRead(p);
        var b = new byte[(int)Math.Min(count, fs.Length)];
        int got = fs.ReadAtLeast(b, b.Length, throwOnEndOfStream: false);
        return got == b.Length ? b : b[..got];
    }

    /// The game's path for <paramref name="romfsPath"/>: itself when the game has it; else the one game file it names
    /// with another case, without its ".zs", or without the doubled model name ("Link.bfres" -> "Model/Link.Link.bfres.zs").
    /// Null when there is none, or more than one (an ambiguous name is never guessed).
    public string? Resolve(string romfsPath)
    {
        if (Exists(romfsPath)) return romfsPath;
        var keys = (IEnumerable<string>?)_index?.Keys ?? _folderPaths!;
        string dir = romfsPath.Contains('/') ? romfsPath[..(romfsPath.LastIndexOf('/') + 1)] : "";
        string name = romfsPath[dir.Length..];
        var names = new List<string> { name };
        if (!name.EndsWith(".zs", StringComparison.OrdinalIgnoreCase)) names.Add(name + ".zs");
        int dot = name.IndexOf('.');
        if (dot > 0) { string d = name[..dot] + "." + name; names.Add(d); if (!d.EndsWith(".zs", StringComparison.OrdinalIgnoreCase)) names.Add(d + ".zs"); }
        foreach (var n in names)
        {
            var hits = keys.Where(k => k.Length == dir.Length + n.Length && k.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && k.EndsWith(n, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (hits.Count == 1) return hits[0];
            if (hits.Count > 1) return null;
        }
        return null;
    }

    /// Nearest vanilla folder that exists, to suggest where a misplaced file probably belongs.
    public string? SuggestPath(string romfsPath)
    {
        string name = Path.GetFileName(romfsPath);
        var keys = (IEnumerable<string>?)_index?.Keys ?? _folderPaths!;
        // compared as spans: the file name of every game path used to be cut out as a new string, for each question
        // (a mod with 150 new sound files made 1.6 GB of them)
        string? exact = keys.FirstOrDefault(k => Path.GetFileName(k.AsSpan()).Equals(name, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        // Model files carry "<Archive>.<Model>" names; try the doubled form ("X.bfres.zs" -> "X.X.bfres.zs").
        int dot = name.IndexOf('.');
        if (dot > 0)
        {
            string doubled = name[..dot] + "." + name;
            exact = keys.FirstOrDefault(k => Path.GetFileName(k.AsSpan()).Equals(doubled, StringComparison.OrdinalIgnoreCase));
        }
        return exact;
    }

    public void Dispose() => _lease?.Dispose();
}
