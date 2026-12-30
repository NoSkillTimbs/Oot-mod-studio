using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Source;

/// Everything a download holds, by names and sizes alone: the archive or folder a model came in, with its nested folders and
/// the archives packed inside it (one level). It is listed when something is missing from the model, and only then.
public sealed class DownloadFiles
{
    /// <param name="Name">the path inside the download, '/' separated</param>
    /// <param name="Inside">the packed archive it lies in, by its own path in the download; null: it is a file of its own</param>
    public sealed record Entry(string Name, long Size, string? Inside = null)
    {
        public string Stem => Path.GetFileNameWithoutExtension(Name[(Name.LastIndexOf('/') + 1)..]);
        /// The folders it lies in, from the outermost.
        public string[] Folders => [.. (Inside == null ? "" : Inside + "/").Split('/', StringSplitOptions.RemoveEmptyEntries), .. Name.Split('/', StringSplitOptions.RemoveEmptyEntries).SkipLast(1)];
    }

    const int MostFiles = 50_000, MostArchives = 8; const long MostUnpacked = 500_000_000;

    public string Root { get; }
    /// A single file of the user's, not a download: what lies beside it may have nothing to do with it.
    public bool Loose { get; }
    readonly Lazy<List<Entry>> _all;
    DownloadFiles(string root, bool loose) { Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); Loose = loose; _all = new(List); }

    /// One known by its list alone (an archive that isn't unpacked).
    internal DownloadFiles(string root, IEnumerable<Entry> all) { Root = root; _all = new([.. all]); }

    public IEnumerable<Entry> Models => _all.Value.Where(e => FileIdentification.IsSourceModelFile(e.Name));
    public IEnumerable<Entry> Pictures => _all.Value.Where(e => FileIdentification.IsImageFile(e.Name));

    /// The folder a model was picked from by itself, for as long as the program runs: the file alone doesn't tell how far up it began.
    static readonly ConcurrentDictionary<string, string> Picked = new(StringComparer.OrdinalIgnoreCase);
    internal static void Remember(string folder, string model) => Picked[Path.GetFullPath(model)] = folder;

    [ThreadStatic] static Dictionary<string, DownloadFiles?>? _now;
    /// A new import begins: a download is listed once for all its files.
    internal static void Begin() => _now = new(StringComparer.OrdinalIgnoreCase);

    /// What the model came in, as it lies on the drive now; null when it is gone.
    public static DownloadFiles? Of(string modelFile)
    {
        string key = Path.GetFullPath(modelFile); if (_now?.TryGetValue(key, out var known) == true) return known;
        var it = Find(key); if (it != null && _now?.Values.FirstOrDefault(d => d?.Root == it.Root && d.Loose == it.Loose) is { } same) it = same;
        if (_now != null) _now[key] = it; return it;
    }
    static DownloadFiles? Find(string modelFile)
    {
        try
        {
            string file = Path.GetFullPath(modelFile), temp = Path.GetFullPath(AppPaths.Temp) + Path.DirectorySeparatorChar;
            for (int n = 0; n < 4; n++)
            {
                if (file.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && file[temp.Length..].Split(Path.DirectorySeparatorChar)[0] is var top && Regex.IsMatch(top, @"\A(outfit|pack)_[0-9A-F]{12}\z"))
                    return Directory.Exists(temp + top) ? new(temp + top, false) : null;
                if (Picked.TryGetValue(file, out var folder) && Directory.Exists(folder)) return new(folder, false);
                if (FileIdentification.OriginOf(file) is not { } origin || origin.Equals(file, StringComparison.OrdinalIgnoreCase)) break;
                file = origin;
            }
            var dir = new DirectoryInfo(Path.GetDirectoryName(file)!); if (!dir.Exists) return null;
            bool beside = dir.Parent is { Parent: not null } up && up.EnumerateDirectories().Any(d => !d.FullName.Equals(dir.FullName, StringComparison.OrdinalIgnoreCase) && ModelImporter.PictureFolder(d.Name));
            return new(beside ? dir.Parent!.FullName : dir.FullName, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    List<Entry> List()
    {
        var all = new List<Entry>(); var clock = Stopwatch.StartNew(); var most = TimeSpan.FromSeconds(5);
        try
        {
            foreach (var f in new DirectoryInfo(Root).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = Loose ? 5 : 12, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System }))
            {
                if (all.Count >= MostFiles || clock.Elapsed > most) break;
                all.Add(new(Path.GetRelativePath(Root, f.FullName).Replace('\\', '/'), f.Length));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (Loose) return all;
        foreach (var a in all.Where(e => FileIdentification.IsArchiveName(e.Name)).Take(MostArchives).ToList())
            try
            {
                if (most - clock.Elapsed is { Ticks: > 0 } left && Mods.ModInspector.ListOnly(Full(a.Name), left) is { } held && held.Count <= MostFiles && held.Sum(e => e.Size) <= MostUnpacked)
                    all.AddRange(held.Select(e => new Entry(e.Name, e.Size, a.Name)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or NotSupportedException) { }
        return all;
    }
    string Full(string name) => Path.Combine(Root, name.Replace('/', Path.DirectorySeparatorChar));

    /// The file on the drive; one in a packed archive is unpacked with what lies beside it. Null: it can't be had.
    public string? File(Entry e)
    {
        try
        {
            string home = e.Inside == null ? Root : ModelPackage.Open(Full(e.Inside)), at = Path.GetFullPath(Path.Combine(home, e.Name.Replace('/', Path.DirectorySeparatorChar)));
            return at.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(at) ? at : null;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or NotSupportedException or ArgumentException) { return null; }
    }

    static string[] FoldersOf(string root, string file) => [.. Path.GetRelativePath(root, Path.GetDirectoryName(file)!).Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Where(f => f != ".")];

    /// The model's own place in the download: a mod's copy stands for the file it was copied from.
    internal string[] HomeOf(string modelFile)
    {
        string file = Path.GetFullPath(modelFile);
        for (int n = 0; n < 4 && !file.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase); n++)
            if (FileIdentification.OriginOf(file) is { } o && !o.Equals(file, StringComparison.OrdinalIgnoreCase)) file = o; else return [];
        return file.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? FoldersOf(Root, file) : [];
    }

    /// How many folders lie between two places.
    internal static int Apart(string[] a, string[] b) { int same = 0; while (same < a.Length && same < b.Length && a[same].Equals(b[same], StringComparison.OrdinalIgnoreCase)) same++; return a.Length + b.Length - 2 * same; }

    // ------------------------------------------------------------------ the pieces a model was joined with

    /// Beside a copy of the app's: the pieces a search found for the model, so a rebuild takes the same ones without a search.
    static string NoteOf(string model) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(model))!, $".{Path.GetFileName(model)}.pieces");
    const string PieceFolder = "pieces";

    internal static List<string> Noted(string model)
    {
        try
        {
            string note = NoteOf(model), dir = Path.GetDirectoryName(note)!; if (!System.IO.File.Exists(note)) return [];
            return [.. System.IO.File.ReadLines(note).Take(20).Where(l => l.Length > 0).Select(l => new[] { Path.Combine(dir, l), Path.Combine(dir, InCopy(l)) }.Select(Path.GetFullPath).FirstOrDefault(System.IO.File.Exists)).OfType<string>()];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    /// Where a piece lies beside a copy of the model: as in the download when it is in the model's folder or under it, else in a folder of its own.
    static string InCopy(string relative) => relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? Path.Combine(PieceFolder, Path.GetFileNameWithoutExtension(relative), Path.GetFileName(relative)) : relative;

    /// What travels with a model for its found pieces: the note, the pieces, and the files they are read with.
    internal static IEnumerable<(string Source, string Relative)> Travelling(string model)
    {
        var pieces = Noted(model); if (pieces.Count == 0) yield break;
        yield return (NoteOf(model), Path.GetFileName(NoteOf(model)));
        string dir = Path.GetDirectoryName(Path.GetFullPath(model))!;
        foreach (var p in pieces) foreach (var f in With(p, InCopy(Path.GetRelativePath(dir, p)))) yield return f;
    }
    static IEnumerable<(string Source, string Relative)> With(string piece, string to) =>
        FileIdentification.CompanionFiles(piece).Select(c => (c.Source, Relative: Path.Combine(Path.GetDirectoryName(to)!, c.Relative))).Prepend((piece, to));

    /// Notes a found piece, and brings it into a mod's copy of the model with its pictures. Nothing is written beside a file of the user's.
    internal static void Keep(string modelFile, string found, SourceModel piece)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(modelFile))!, temp = Path.GetFullPath(AppPaths.Temp) + Path.DirectorySeparatorChar;
        bool copy = FileIdentification.OriginOf(modelFile) != null || Outfits.ArchiveOf(modelFile) != null, unpacked = dir.StartsWith(temp, StringComparison.OrdinalIgnoreCase);
        if (!copy && !unpacked) return;
        try
        {
            string line = Path.GetRelativePath(dir, found);
            if (copy)
            {
                // (as it would lie beside the file the copy was made from)
                string from = FileIdentification.OriginOf(modelFile) is { } o ? Path.GetDirectoryName(o)! : dir; line = InCopy(Path.GetRelativePath(from, found));
                var now = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (src, rel) in With(found, line).ToList())
                {
                    string to = Path.GetFullPath(Path.Combine(dir, rel)); if (!to.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!System.IO.File.Exists(to)) { Directory.CreateDirectory(Path.GetDirectoryName(to)!); string part = to + "." + Guid.NewGuid().ToString("N")[..8]; System.IO.File.Copy(src, part); System.IO.File.Move(part, to, true); }
                    if (new FileInfo(to).Length == new FileInfo(src).Length) now[Path.GetFullPath(src)] = to;
                }
                string? Now(string? f) => f != null && now.TryGetValue(Path.GetFullPath(f), out var to) ? to : f;
                foreach (var m in piece.Materials) { m.AlbedoFile = Now(m.AlbedoFile); m.NormalFile = Now(m.NormalFile); m.EmissiveFile = Now(m.EmissiveFile); }
            }
            string note = NoteOf(modelFile); if (!System.IO.File.Exists(note) || !System.IO.File.ReadLines(note).Contains(line, StringComparer.OrdinalIgnoreCase)) System.IO.File.AppendAllText(note, line + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
