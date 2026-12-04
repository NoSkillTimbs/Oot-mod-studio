using System.Security.Cryptography;
using System.Text;
using OotModStudio.Catalog;

namespace OotModStudio.Workspace;

/// Every file of an extracted romfs folder (186,000 for the game), with sizes and times. Listing the folder again means
/// reading all its directories, slow on a hard disk after a restart, so a game's list is kept on disk beside the dump
/// indexes and used while every directory still has the time it had. A file written over in place doesn't change its
/// directory's time: <see cref="Recheck"/> lists the folder again and finds those.
public sealed class RomfsListing
{
    public readonly record struct Dir(int Parent, string Name, long Ticks);
    public readonly record struct Item(int Dir, string Name, long Size, long Ticks);

    /// Only lists as long as a game's are kept on disk.
    internal static int KeepFrom = 20_000;
    const int Schema = 1, KeptLists = 3;

    public string Folder { get; }
    /// The folder itself first (parent -1), then every one below it, after its parent.
    public IReadOnlyList<Dir> Dirs { get; }
    public IReadOnlyList<Item> Files { get; }
    /// The same for the same files (names, sizes, times), and only for them.
    public string Stamp { get; }

    RomfsListing(string folder, List<Dir> dirs, List<Item> files, string stamp) { Folder = folder; Dirs = dirs; Files = files; Stamp = stamp; }

    static readonly object Gate = new();
    static readonly Dictionary<string, WeakReference<RomfsListing>> Read = new(StringComparer.OrdinalIgnoreCase);

    /// How many times a folder's directories were read through (tests).
    internal static int Listed;

    public static RomfsListing Of(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        lock (Gate)
        {
            if (Read.TryGetValue(folder, out var weak) && weak.TryGetTarget(out var had) && had.Files.Count >= KeepFrom && had.SameFolders()) return had;
            var now = Load(folder) is { } kept && kept.SameFolders() ? kept : List(folder, save: true);
            Read[folder] = new(now);
            return now;
        }
    }

    /// Lists the folder again; true when a file changed that <see cref="Of"/> couldn't notice.
    public static bool Recheck(string folder)
    {
        var had = Of(folder);
        var now = List(had.Folder, save: false);
        if (now.Stamp == had.Stamp) return false;
        lock (Gate) { now.Save(); Read[had.Folder] = new(now); }
        return true;
    }

    string PathOf(int dir) => Dirs[dir].Parent < 0 ? Folder : Path.Combine(PathOf(Dirs[dir].Parent), Dirs[dir].Name);

    /// The full path of every entry of <see cref="Dirs"/>.
    public string[] FullPaths()
    {
        var full = new string[Dirs.Count];
        for (int i = 0; i < full.Length; i++) full[i] = Dirs[i].Parent < 0 ? Folder : Path.Combine(full[Dirs[i].Parent], Dirs[i].Name);
        return full;
    }

    bool SameFolders()
    {
        var full = FullPaths();
        for (int i = 0; i < full.Length; i++) if (Directory.GetLastWriteTimeUtc(full[i]).Ticks != Dirs[i].Ticks) return false;
        return true;
    }

    static RomfsListing List(string folder, bool save)
    {
        Interlocked.Increment(ref Listed);
        var dirs = new List<Dir> { new(-1, "", Directory.GetLastWriteTimeUtc(folder).Ticks) };
        var files = new List<Item>();
        var full = new List<string> { folder };
        for (int d = 0; d < full.Count; d++)   // grows as folders are found
            foreach (var e in new DirectoryInfo(full[d]).EnumerateFileSystemInfos())
                if (e is FileInfo f) files.Add(new(d, f.Name, f.Length, f.LastWriteTimeUtc.Ticks));
                else { dirs.Add(new(d, e.Name, Directory.GetLastWriteTimeUtc(e.FullName).Ticks)); full.Add(e.FullName); }
        var list = new RomfsListing(folder, dirs, files, StampOf(dirs, files));
        if (save) list.Save();
        return list;
    }

    static string StampOf(List<Dir> dirs, List<Item> files)
    {
        using var hash = SHA256.Create();
        using (var w = new BinaryWriter(new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write)))
        {
            foreach (var d in dirs) { w.Write(d.Parent); w.Write(d.Name); }
            foreach (var f in files) Write(w, f);
        }
        return Convert.ToHexString(hash.Hash!)[..24];
    }

    static void Write(BinaryWriter w, Item f) { w.Write(f.Dir); w.Write(f.Name); w.Write(f.Size); w.Write(f.Ticks); }

    static string FileOf(string folder) => Path.Combine(DumpCache.CurrentFolder, $"romfs_{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToLowerInvariant())))[..16].ToLowerInvariant()}.bin");

    void Save()
    {
        if (Files.Count < KeepFrom) return;
        string file = FileOf(Folder), tmp = file + "." + Environment.ProcessId + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var w = new BinaryWriter(new BufferedStream(File.Create(tmp), 1 << 16)))
            {
                w.Write(Schema); w.Write(Folder); w.Write(Stamp); w.Write(Dirs.Count); w.Write(Files.Count);
                foreach (var d in Dirs) { w.Write(d.Parent); w.Write(d.Name); w.Write(d.Ticks); }
                foreach (var f in Files) Write(w, f);
            }
            File.Move(tmp, file, overwrite: true);
            foreach (var old in new DirectoryInfo(Path.GetDirectoryName(file)!).GetFiles("romfs_*.bin").OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeptLists)) old.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // listed again next time
    }

    static RomfsListing? Load(string folder)
    {
        string file = FileOf(folder);
        try
        {
            if (!File.Exists(file)) return null;
            using var r = new BinaryReader(new MemoryStream(File.ReadAllBytes(file)));
            if (r.ReadInt32() != Schema || !r.ReadString().Equals(folder, StringComparison.OrdinalIgnoreCase)) return null;
            string stamp = r.ReadString();
            int nd = r.ReadInt32(), nf = r.ReadInt32();
            var dirs = new List<Dir>(nd);
            var files = new List<Item>(nf);
            for (int i = 0; i < nd; i++) dirs.Add(new(r.ReadInt32(), r.ReadString(), r.ReadInt64()));
            for (int i = 0; i < nf; i++) files.Add(new(r.ReadInt32(), r.ReadString(), r.ReadInt64(), r.ReadInt64()));
            return new RomfsListing(folder, dirs, files, stamp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or FormatException) { return null; }
    }
}
