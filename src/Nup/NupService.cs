using System.Security.Cryptography;
using System.Text;
using OotModStudio.Workspace;

namespace OotModStudio.Nup;

public sealed record NupPackageInfo(NupPackage Package, string? Title, string? Publisher, string? DisplayVersion, string? BuildId,
    string? SourceDump, byte[]? Icon, int FileCount, ulong UncompressedBytes, ulong StoredBytes);

public sealed record NupProgress(int Done, int Total, string Current, ulong Bytes, ulong TotalBytes);

/// The NUP_Extractor features (inspect, browse, search, extract, verify) as plain functions.
public static class NupService
{
    // TLV keys inside each package's metadata block.
    const ushort TlvIcon = 3, TlvDisplayVersion = 4, TlvTitleName = 5, TlvPublisher = 6, TlvBuildId = 7, TlvSourceDump = 8;

    public static List<NupPackageInfo> Describe(NupReader r) => r.Packages.Select(p =>
    {
        var m = r.GetPackageMetadata(p);
        string? S(ushort k) => m.TryGetValue(k, out var v) ? Encoding.UTF8.GetString(v) : null;
        var files = r.GatherFiles(p.RootDir);
        ulong un = 0, st = 0;
        foreach (var (i, _) in files) { un += r.Files[i].Size; st += r.Files[i].ExtentSize; }
        return new NupPackageInfo(p, S(TlvTitleName), S(TlvPublisher), S(TlvDisplayVersion),
            m.TryGetValue(TlvBuildId, out var b) ? Convert.ToHexString(b) : null, S(TlvSourceDump),
            m.TryGetValue(TlvIcon, out var ic) && ic.Length > 0 ? ic : null, files.Count, un, st);
    }).ToList();

    /// The package whose romfs a mod targets: the base game, or the newest update when one is present
    /// (updates in a NUP are full romfs layers, so the newest one is what the game actually loads).
    public static NupPackage? MainRomfsPackage(NupReader r) =>
        r.Packages.Where(p => p.HasRomFs && p.Kind is 0 or 1).OrderByDescending(p => p.Kind).ThenByDescending(p => p.Version).FirstOrDefault();

    public static string DefaultExtractDir(NupReader r)
    {
        var title = Describe(r).FirstOrDefault(d => d.Package.Kind == 0)?.Title ?? Path.GetFileNameWithoutExtension(r.FilePath);
        foreach (var c in Path.GetInvalidFileNameChars()) title = title.Replace(c, '_');
        return Path.Combine(Path.GetDirectoryName(r.FilePath)!, title + "_extracted");
    }

    /// Mirrors NupEngine.Extract: "all" lays out base/updates/dlc folders when there is more than one package,
    /// "package" extracts one package root, "subtree" extracts one folder of one package.
    public static string Extract(NupReader r, string destDir, string mode = "all", int package = 0, string? subtree = null,
        IProgress<NupProgress>? progress = null, CancellationToken ct = default)
    {
        RefuseInto(r, destDir);
        Directory.CreateDirectory(destDir);
        var list = new List<(int, string)>();
        switch (mode)
        {
            case "package":
            case "subtree":
                if (package < 0 || package >= r.Packages.Count) throw new ArgumentException($"Invalid package index {package}");
                var pk = r.Packages[package];
                uint dir = pk.RootDir;
                if (mode == "subtree" && !string.IsNullOrEmpty(subtree))
                    dir = r.ResolveDir(pk.RootDir, subtree) ?? throw new DirectoryNotFoundException($"'{subtree}' is not in package {package}");
                list = r.GatherFiles(dir);
                break;
            default:
                bool single = r.Packages.Count == 1;
                foreach (var p in r.Packages)
                {
                    string prefix = single ? "" : p.Kind switch
                    {
                        0 => "base",
                        1 => "updates/" + p.Version,
                        2 or 3 => $"dlc/{p.TitleIdHex.ToLowerInvariant()}/{p.Index}",
                        _ => $"pkg_{p.Index}_{p.KindName}",
                    };
                    list.AddRange(r.GatherFiles(p.RootDir, prefix));
                }
                break;
        }
        ulong total = 0, done = 0;
        foreach (var (i, _) in list) total += r.Files[i].Size;
        var lastReport = DateTime.MinValue;
        for (int k = 0; k < list.Count; k++)
        {
            ct.ThrowIfCancellationRequested();
            var (idx, rel) = list[k];
            string dest = Path.Combine(destDir, Sanitize(rel));
            if (r.Files[idx].OnDisk is { } from && PathsEqual.Same(from, dest)) RefuseInto(r, r.FilePath);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using (var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 17))
                r.ExtractTo(idx, fs);
            done += r.Files[idx].Size;
            if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 50 || k == list.Count - 1)
            {
                lastReport = DateTime.UtcNow;
                progress?.Report(new NupProgress(k + 1, list.Count, rel, done, total));
            }
        }
        return destDir;
    }

    public static void ExtractSingle(NupReader r, int fileIndex, string destFile)
    {
        RefuseInto(r, Path.GetDirectoryName(Path.GetFullPath(destFile))!);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destFile))!);
        using var fs = new FileStream(destFile, FileMode.Create, FileAccess.Write);
        r.ExtractTo(fileIndex, fs);
    }

    /// A romfs folder being browsed is never written into.
    static void RefuseInto(NupReader r, string dest)
    {
        if (r.IsFolder && RomfsDump.Holding(dest) is { } dump) throw new InvalidOperationException($"{dump} is your game dump, which is never changed. Choose another folder.");
    }

    /// TOC integrity is always checked when the reader opens. Deep mode also re-hashes every file's contents.
    public static List<string> Verify(NupReader r, bool deep, IProgress<NupProgress>? progress = null, CancellationToken ct = default)
    {
        var problems = new List<string>();
        if (!deep) return problems;
        var lastReport = DateTime.MinValue;
        for (int i = 0; i < r.Files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var f = r.Files[i];
            try
            {
                using var s = r.OpenFile(i);
                if (!SHA256.HashData(s).AsSpan().SequenceEqual(f.Sha256)) problems.Add($"#{i} {f.Name}: SHA-256 mismatch");
            }
            catch (Exception e) { problems.Add($"#{i} {f.Name}: {e.Message}"); }
            if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 50 || i == r.Files.Count - 1)
            {
                lastReport = DateTime.UtcNow;
                progress?.Report(new NupProgress(i + 1, r.Files.Count, f.Name, 0, 0));
            }
        }
        return problems;
    }

    public static List<(int FileIndex, string Path)> Search(NupReader r, string query, int limit = 500)
    {
        var res = new List<(int, string)>();
        foreach (var p in r.Packages)
            foreach (var (i, rel) in r.GatherFiles(p.RootDir, $"[{p.Index}:{p.KindName}]"))
                if (rel.Contains(query, StringComparison.OrdinalIgnoreCase)) { res.Add((i, rel)); if (res.Count >= limit) return res; }
        return res;
    }

    static string Sanitize(string rel)
    {
        var bad = Path.GetInvalidFileNameChars();
        return Path.Combine(rel.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s == ".." ? "__" : new string(s.Select(c => Array.IndexOf(bad, c) >= 0 ? '_' : c).ToArray())).ToArray());
    }

    public static string FormatBytes(ulong n) => n switch
    {
        >= 1UL << 30 => $"{n / (double)(1UL << 30):F2} GB",
        >= 1UL << 20 => $"{n / (double)(1UL << 20):F2} MB",
        >= 1UL << 10 => $"{n / 1024.0:F2} KB",
        _ => $"{n} B",
    };
}
