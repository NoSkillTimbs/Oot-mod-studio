using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Source;

/// Pictures a material's own file names that lie in another download. A game's outfits share pictures, and a rip of one
/// outfit holds only its own: the skin and the hair are in the character's first outfit. They are looked for by exactly the
/// written name in the archives and folders beside the download, and only those files are unpacked.
/// A found picture goes into a folder "from &lt;download&gt;" among the model's own pictures when the model lies in a copy of
/// the app's (an unpacked archive, a mod's source): it travels with the model from then on, and a rebuild doesn't need the
/// neighbour. Nothing is written into a folder of the user's; there the unpacked file itself is used.
internal static class NeighbourPictures
{
    /// How long one import may look, all its pieces together.
    internal static TimeSpan Limit = TimeSpan.FromSeconds(20);
    /// How many archives have been listed or opened since the program started (for the tests).
    internal static int Opened;

    /// <param name="Names">the names that will do, the best first, without extension</param>
    public sealed record Want(string Material, IReadOnlyList<string> Names);

    const string Prefix = "from ";
    /// Where a picture among the model's own came from ("from <download>"); null: it is the download's own.
    public static string? From(string picture) => Path.GetFileName(Path.GetDirectoryName(picture)) is { } f && f.Length > Prefix.Length && f.StartsWith(Prefix, StringComparison.Ordinal) ? f[Prefix.Length..] : null;

    [ThreadStatic] static TimeSpan _left;
    /// A new import begins: its time starts anew. (A model's pieces are read on the same thread.)
    public static void Begin() => _left = Limit;

    /// The pictures in each archive by <see cref="UnpackedCopies.Key"/> (path, size, date), for as long as the program runs.
    static readonly ConcurrentDictionary<string, List<(string Name, long Size)>> Lists = new(StringComparer.Ordinal);

    /// The first names found, each with its file and the download it lies in. <paramref name="late"/>: the time was up before
    /// everything had been looked at.
    public static Dictionary<string, (string File, string Of)> Find(string modelFile, IReadOnlyList<Want> wants, out bool late)
    {
        late = false; var found = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        if (wants.Count == 0) return found;
        var clock = Stopwatch.StartNew(); var budget = _left; TimeSpan Left() => budget - clock.Elapsed;
        try
        {
            if (Download(modelFile) is not { } download || Path.GetDirectoryName(download) is not { } dir) return found;
            var open = wants.ToList(); var places = Places(download, dir);
            for (int at = 0; at < places.Count && open.Count > 0; at += 8)
            {
                // several listings at a time: each waits for a program of its own
                var few = places.Skip(at).Take(8).ToList(); var held = new List<(string Name, long Size)>?[few.Count];
                Parallel.For(0, few.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => held[i] = Left() > TimeSpan.Zero ? List(few[i], Left()) : null);
                for (int i = 0; i < few.Count && open.Count > 0; i++)
                {
                    if (held[i] is not { Count: > 0 } files) continue;
                    var hits = new Dictionary<Want, string>();
                    foreach (var w in open)
                        if (w.Names.SelectMany(n => files.Where(f => Stem(f.Name).Equals(n, StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Name.Length).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)).Select(f => f.Name).FirstOrDefault() is { } hit) hits[w] = hit;
                    if (hits.Count == 0) continue;
                    var got = Take(few[i], [.. hits.Values.Distinct(StringComparer.OrdinalIgnoreCase)], Left());
                    foreach (var (w, name) in hits) if (got.TryGetValue(name, out var file)) { found[w.Material] = (file, Path.GetFileName(few[i])); open.Remove(w); }
                }
                if (Left() <= TimeSpan.Zero) { late = open.Count > 0; break; }
            }
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return found; }
        finally { _left = Left() is { Ticks: > 0 } more ? more : TimeSpan.Zero; }
    }

    static string Stem(string name) => Path.GetFileNameWithoutExtension(name[(name.LastIndexOfAny(['/', '\\']) + 1)..]);

    /// The archive or folder the model came in, on the user's drive. A loose file's: the folder that holds it and its pictures.
    static string? Download(string modelFile)
    {
        string file = Path.GetFullPath(modelFile);
        for (int n = 0; n < 4; n++)
        {
            if ((Outfits.ArchiveOf(file) ?? UnpackedCopies.App.ArchiveOf(file)) is { } archive) return File.Exists(archive) ? Path.GetFullPath(archive) : null;
            if (FileIdentification.OriginOf(file) is not { } origin || origin.Equals(file, StringComparison.OrdinalIgnoreCase)) break;
            file = origin;
        }
        var dir = new DirectoryInfo(Path.GetDirectoryName(file)!);
        if (!dir.Exists) return null;
        bool beside = dir.Parent is { Parent: not null } up && up.EnumerateDirectories().Any(d => !d.FullName.Equals(dir.FullName, StringComparison.OrdinalIgnoreCase) && ModelImporter.PictureFolder(d.Name));
        return beside ? dir.Parent!.FullName : dir.FullName;
    }

    /// What lies beside the download: first what starts with the same word (the character's other outfits), then the rest, by name.
    static List<string> Places(string download, string dir)
    {
        string word = Regex.Match(Path.GetFileName(download), @"^[^_\-. ]+").Value;
        bool Same(string p) => word.Length > 0 && Regex.Match(Path.GetFileName(p), @"^[^_\-. ]+").Value.Equals(word, StringComparison.OrdinalIgnoreCase);
        return [.. Directory.EnumerateFiles(dir).Where(FileIdentification.IsArchiveName)
            .Concat(Directory.EnumerateDirectories(dir).Where(d => (File.GetAttributes(d) & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) == 0))
            .Where(p => !p.Equals(download, StringComparison.OrdinalIgnoreCase)).OrderByDescending(Same).ThenBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)];
    }

    /// The pictures a place holds, by its list alone. Null: it can't be read, or not in time.
    static List<(string Name, long Size)>? List(string place, TimeSpan limit)
    {
        try
        {
            if (Directory.Exists(place))
            {
                var here = new List<(string, long)>(); var clock = Stopwatch.StartNew(); int seen = 0;
                foreach (var f in new DirectoryInfo(place).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System }))
                {
                    if (++seen > 50_000 || clock.Elapsed > limit) break;
                    if (f.Length > 0 && FileIdentification.IsImageFile(f.Name)) here.Add((Path.GetRelativePath(place, f.FullName), f.Length));
                }
                return here;
            }
            string key = UnpackedCopies.Key(place);
            if (Lists.TryGetValue(key, out var known)) return known;
            Interlocked.Increment(ref Opened);
            if (Mods.ModInspector.ListOnly(place, limit) is not { } all) return null;
            return Lists[key] = [.. all.Where(e => e.Size > 0 && FileIdentification.IsImageFile(e.Name))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException) { return null; }
    }

    /// The files of those names, by name. Of an archive only these are unpacked, into a folder of the app's temp folder.
    static Dictionary<string, string> Take(string place, List<string> names, TimeSpan limit)
    {
        var got = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(place)) { foreach (var n in names) got[n] = Path.Combine(place, n); return got; }
        // unpacked flat: two pictures of one file name (from two folders) would be one, so each has a folder
        foreach (var same in names.GroupBy(n => names.Where(m => Leaf(m).Equals(Leaf(n), StringComparison.OrdinalIgnoreCase)).ToList().IndexOf(n)))
        {
            var few = same.Order(StringComparer.Ordinal).ToList();
            string id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(UnpackedCopies.Key(place) + "|" + string.Join("|", few))))[..12];
            string to = Path.Combine(Path.GetFullPath(AppPaths.Temp), "pack_" + id);
            try
            {
                Interlocked.Increment(ref Opened);
                bool Whole(string part) => few.All(n => new FileInfo(Path.Combine(part, Leaf(n))) is { Exists: true, Length: > 0 });
                UnpackedCopies.App.Make(to, place, () => Lists.TryGetValue(UnpackedCopies.Key(place), out var l) ? l.Where(e => few.Contains(e.Name)).Sum(e => e.Size) : null, part => Mods.ModInspector.ExtractSome(place, few, part, limit), Whole);
                if (Directory.Exists(to) && Whole(to)) foreach (var n in few) got[n] = Path.Combine(to, Leaf(n));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or NotSupportedException) { }
        }
        return got;
    }
    static string Leaf(string name) => name[(name.LastIndexOfAny(['/', '\\']) + 1)..];

    /// Puts a found picture among the model's own when the model lies in a copy of the app's, and says where it is now.
    /// <param name="own">one of the model's own pictures; null when it has none</param>
    public static string Keep(string modelFile, string picture, string of, string? own)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(modelFile))!, temp = Path.GetFullPath(AppPaths.Temp) + Path.DirectorySeparatorChar;
        if (!dir.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && FileIdentification.OriginOf(modelFile) == null && Outfits.ArchiveOf(modelFile) == null) return picture;
        try
        {
            // where the model's own pictures are: a model without any in its own folder is read with those of the folder beside it,
            // and a picture in its own folder would hide them
            string? home = null;
            for (var d = own == null ? null : new DirectoryInfo(Path.GetDirectoryName(own)!); d?.Parent != null; d = d.Parent)
                if (ModelImporter.PictureFolder(d.Name) && !d.FullName.Equals(dir, StringComparison.OrdinalIgnoreCase)) { home = d.FullName; break; }
            home ??= Path.Combine(dir, "textures");
            string to = Path.Combine(home, Prefix + of, Path.GetFileName(picture)); if (File.Exists(to)) return to;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            string part = to + "." + Guid.NewGuid().ToString("N")[..8]; File.Copy(picture, part); File.Move(part, to, true);
            return to;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return picture; }
    }
}
