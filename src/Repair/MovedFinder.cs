using System.Diagnostics;

namespace OotModStudio.Repair;

/// Finds a program, file or folder again after it was moved, or its folder renamed by an update: looked for by name near
/// where it was, from the nearest folder that is still there outwards to the drive, within a short time budget. Only
/// folder names and the one file name are looked at; <c>valid</c> decides whether a find is the right thing.
public static class MovedFinder
{
    internal static TimeSpan Budget = TimeSpan.FromSeconds(2);

    static readonly string[] Skip = ["Windows", "System Volume Information", "node_modules", ".git", "ProgramData"];

    public static string? FindFile(string old, Func<string, bool> valid) => Find(old, valid, folder: false);
    public static string? FindFolder(string old, Func<string, bool> valid) => Find(old, valid, folder: true);

    static string? Find(string old, Func<string, bool> valid, bool folder)
    {
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(old)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        string name = Path.GetFileName(full);
        var clock = Stopwatch.StartNew();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (string? from = Path.GetDirectoryName(full); from != null && clock.Elapsed < Budget; from = Path.GetDirectoryName(from))
        {
            if (!Directory.Exists(from)) continue;
            var found = new List<string>();
            var queue = new Queue<(string Dir, int Left)>([(from, Path.GetDirectoryName(from) == null ? 3 : 4)]);   // a whole drive: not as deep
            while (queue.Count > 0 && clock.Elapsed < Budget)
            {
                var (dir, left) = queue.Dequeue();
                if (!seen.Add(dir)) continue;   // looked through already, from a folder further in
                string at = Path.Combine(dir, name);
                if ((folder ? Directory.Exists(at) : File.Exists(at)) && !at.Equals(full, StringComparison.OrdinalIgnoreCase) && Valid(valid, at)) found.Add(at);
                if (left == 0) continue;
                try { foreach (var d in new DirectoryInfo(dir).EnumerateDirectories()) if (Wanted(d)) queue.Enqueue((d.FullName, left - 1)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            }
            // several copies: the newest (an update may leave the old one beside it)
            if (found.Count > 0) return found.OrderByDescending(f => folder ? Directory.GetLastWriteTimeUtc(f) : File.GetLastWriteTimeUtc(f)).First();
        }
        return null;
    }

    static bool Valid(Func<string, bool> valid, string at)
    {
        try { return valid(at); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    /// Not the bin, Windows' own folders, links, or the copies an updater kept (….backup-&lt;time&gt;).
    static bool Wanted(DirectoryInfo d) =>
        !d.Name.StartsWith('$') && !Skip.Contains(d.Name, StringComparer.OrdinalIgnoreCase) && !d.Name.Contains(".backup-", StringComparison.OrdinalIgnoreCase)
        && (d.Attributes & FileAttributes.ReparsePoint) == 0;
}
