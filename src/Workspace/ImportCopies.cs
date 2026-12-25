namespace OotModStudio.Workspace;

/// The copies the importers make of the user's files so that a reader can open them: Blender's exports and repaired
/// glTF files (kept, so the next look at the same file is quick), and files copied to a path the reader can read (made
/// anew every time). Nothing ever removed them. Kept now: the ones used last, up to <see cref="Most"/>; everything here
/// can be made again from the user's own file.
public static class ImportCopies
{
    /// What the kept copies may take together.
    public const long Most = 512L << 20;
    /// Used this recently, a copy stays whatever its size: an import may be open on it.
    public static readonly TimeSpan Recent = TimeSpan.FromHours(12), RecentNow = TimeSpan.FromHours(1);

    /// A test run's own folder (its module initializer sets it), so tests never write to the user's.
    internal static string? FolderForTests;
    static string Root => FolderForTests ?? AppPaths.Local;
    /// Blender's exports and the repaired glTF copies.
    public static string Converted => Path.Combine(Root, "blend_cache");
    /// Copies at a path of plain letters.
    public static string PlainPath => Path.Combine(Root, "unicode_read");

    /// Says a kept copy is used (its time is what the clean-up goes by).
    public static string Used(string copy)
    {
        try { File.SetLastWriteTimeUtc(copy, DateTime.UtcNow); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return copy;
    }

    /// What they take now.
    public static long Size() => All().Sum(c => c.Bytes);

    /// Removes what is over <paramref name="most"/>, the longest unused first, and every plain-path copy not in use.
    /// Returns the bytes freed. Never throws.
    /// <param name="now">asked for by the user: everything not used within the hour goes</param>
    public static long Clean(bool now, long most = Most)
    {
        var before = DateTime.UtcNow - (now ? RecentNow : Recent);
        long freed = 0, total = 0;
        foreach (var c in All().OrderByDescending(c => c.Used))
        {
            total += c.Bytes;
            if (c.Used > before || c.Kept && !now && total <= most) continue;
            if (Remove(c)) freed += c.Bytes;
        }
        return freed;
    }

    readonly record struct Copy(string[] Files, string? Folder, DateTime Used, long Bytes, bool Kept);

    /// A converted file with its notes beside it, or one plain-path folder. The export scripts are none of these.
    static List<Copy> All()
    {
        var res = new List<Copy>();
        try
        {
            if (Directory.Exists(Converted))
                foreach (var g in new DirectoryInfo(Converted).EnumerateFiles().Where(f => f.Name.Contains(".glb", StringComparison.OrdinalIgnoreCase))
                             .GroupBy(f => f.Name[..(f.Name.IndexOf(".glb", StringComparison.OrdinalIgnoreCase) + 4)], StringComparer.OrdinalIgnoreCase))
                    res.Add(new([.. g.Select(f => f.FullName)], null, g.Max(f => f.LastWriteTimeUtc), g.Sum(f => f.Length), Kept: true));
            if (Directory.Exists(PlainPath))
                foreach (var d in new DirectoryInfo(PlainPath).EnumerateDirectories())
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var files = d.GetFiles();
                    // (a copied file keeps its source's time: the folder's own says when it was made)
                    res.Add(new([.. files.Select(f => f.FullName)], d.FullName, files.Select(f => f.LastAccessTimeUtc > f.LastWriteTimeUtc ? f.LastAccessTimeUtc : f.LastWriteTimeUtc).Append(d.LastWriteTimeUtc).Max(), files.Sum(f => f.Length), Kept: false));
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return res;
    }

    static bool Remove(Copy c)
    {
        try
        {
            foreach (var f in c.Files) File.Delete(f);
            if (c.Folder != null) Directory.Delete(c.Folder);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }   // open somewhere: the next time
    }
}
