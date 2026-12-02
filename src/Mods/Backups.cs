namespace OotModStudio.Mods;

public sealed record BackupVersion(string Stamp, DateTime When, string File, long Size);

/// Safety copies of mod files. Before a file inside &lt;mod&gt;/romfs is overwritten (Toolbox save, item swap, install,
/// recompression) its current bytes are copied to &lt;mod&gt;/.backups/&lt;yyyyMMdd-HHmmss&gt;/&lt;romfs path&gt;.
/// The folder sits outside romfs, so it is never installed into an emulator or exported in a mod zip.
public static class Backups
{
    public const string FolderName = ".backups";
    const int KeepPerFile = 20;

    /// The mod root for a file inside &lt;mod&gt;/romfs, or null.
    public static string? ModRootOf(string file)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(file))!);
        for (; dir != null; dir = dir.Parent)
            if (dir.Name.Equals("romfs", StringComparison.OrdinalIgnoreCase)) return dir.Parent?.FullName;
        return null;
    }

    static string Rel(string modRoot, string file) => Path.GetRelativePath(Path.Combine(modRoot, "romfs"), Path.GetFullPath(file));

    /// Copies the file's current contents into a new backup version. Does nothing if the file doesn't exist,
    /// isn't inside a mod's romfs, or is identical to the newest backup.
    public static string? Save(string file)
    {
        if (!File.Exists(file) || ModRootOf(file) is not { } root) return null;
        string rel = Rel(root, file);
        var latest = Versions(file).FirstOrDefault();
        if (latest != null && new FileInfo(latest.File).Length == new FileInfo(file).Length && File.ReadAllBytes(latest.File).AsSpan().SequenceEqual(File.ReadAllBytes(file))) return latest.File;
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string dest = Path.Combine(root, FolderName, stamp, rel);
        for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(root, FolderName, $"{stamp}-{i}", rel);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(file, dest);
        Prune(file);
        return dest;
    }

    /// Newest first.
    public static List<BackupVersion> Versions(string file)
    {
        var res = new List<BackupVersion>();
        if (ModRootOf(file) is not { } root) return res;
        string dir = Path.Combine(root, FolderName);
        if (!Directory.Exists(dir)) return res;
        string rel = Rel(root, file);
        foreach (var d in Directory.EnumerateDirectories(dir))
        {
            var f = Path.Combine(d, rel);
            if (File.Exists(f)) res.Add(new BackupVersion(Path.GetFileName(d), File.GetLastWriteTime(f) is var w && Directory.GetCreationTime(d) is var c ? c : w, f, new FileInfo(f).Length));
        }
        return res.OrderByDescending(v => v.Stamp, StringComparer.Ordinal).ToList();
    }

    static void Prune(string file)
    {
        // Keep the newest versions and always the very first one (the state before the mod ever changed it).
        var all = Versions(file).ToList();
        foreach (var old in all.Skip(KeepPerFile).Take(Math.Max(0, all.Count - KeepPerFile - 1)))
        {
            try
            {
                File.Delete(old.File);
                var d = Path.GetDirectoryName(old.File)!;
                while (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any() && !Path.GetFileName(d).Equals(FolderName, StringComparison.OrdinalIgnoreCase))
                { Directory.Delete(d); d = Path.GetDirectoryName(d)!; }
            }
            catch (IOException) { }
        }
    }
}
