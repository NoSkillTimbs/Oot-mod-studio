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
    public static void Begin() { _left = Limit; DownloadFiles.Begin(); }

    /// The pictures and models in each archive by <see cref="UnpackedCopies.Key"/> (path, size, date), for as long as the program runs.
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
            var open = wants.ToList(); Own(modelFile, open, found); if (open.Count == 0) return found;
            var places = Places(download, dir);
            for (int at = 0; at < places.Count && open.Count > 0; at += 8)
            {
                // several listings at a time: each waits for a program of its own
                var few = places.Skip(at).Take(8).ToList(); var held = new List<(string Name, long Size)>?[few.Count];
                Parallel.For(0, few.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => held[i] = Left() > TimeSpan.Zero ? List(few[i], Left()) : null);
                for (int i = 0; i < few.Count && open.Count > 0; i++)
                {
                    if (held[i]?.Where(f => FileIdentification.IsImageFile(f.Name)).ToList() is not { Count: > 0 } files) continue;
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

    /// First of all in the model's own download, wherever in it: another outfit's folder, say.
    static void Own(string modelFile, List<Want> open, Dictionary<string, (string File, string Of)> found)
    {
        if (DownloadFiles.Of(modelFile) is not { } own) return; var home = own.HomeOf(modelFile); var pictures = own.Pictures.Where(e => e.Size > 0).ToLookup(e => e.Stem, StringComparer.OrdinalIgnoreCase);
        foreach (var w in open.ToList())
            if (w.Names.SelectMany(n => pictures[n].OrderBy(e => DownloadFiles.Apart(home, e.Folders)).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)).Select(own.File).FirstOrDefault(f => f != null) is { } file)
            { found[w.Material] = (file, Path.GetFileName(Path.GetDirectoryName(file)!)); open.Remove(w); }
    }

    /// A picture a model file names by itself, in the model's own download.
    public static (string File, string Of)? InDownload(string modelFile, string name)
    {
        var found = new Dictionary<string, (string, string)>(); Own(modelFile, [new("", [name])], found); return found.TryGetValue("", out var f) ? f : null;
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

    /// The pictures a place holds, its models and the files that go with those, by its list alone. Null: it can't be read, or not in time.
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
                    if (f.Length > 0 && Useful(f.Name)) here.Add((Path.GetRelativePath(place, f.FullName), f.Length));
                }
                return here;
            }
            string key = UnpackedCopies.Key(place);
            if (Lists.TryGetValue(key, out var known)) return known;
            Interlocked.Increment(ref Opened);
            if (Mods.ModInspector.ListOnly(place, limit) is not { } all) return null;
            return Lists[key] = [.. all.Where(e => e.Size > 0 && Useful(e.Name))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException) { return null; }
    }

    static bool Useful(string name) => FileIdentification.IsImageFile(name) || Shape(name) || Path.GetExtension(name).ToLowerInvariant() is ".bin" or ".mat" or ".material";
    /// A model that can hold joints and is read without another program.
    static bool Shape(string name) => Path.GetExtension(name).ToLowerInvariant() is ".fbx" or ".gltf" or ".glb" or ".vrm" or ".dae" or ".pmx" or ".smd";

    /// What <see cref="FindModel"/> made of an archive before, by the archive and what was asked of it.
    static readonly ConcurrentDictionary<string, object?> Tried = new(StringComparer.Ordinal);

    /// Looks through the models of the downloads beside this one, each download's main one: its files (no pictures) are unpacked, and
    /// the first <paramref name="take"/> can use ends the search. Nothing unpacked for it stays.
    /// <param name="names">joints it must have; a file that doesn't write them isn't read any further</param>
    /// <param name="asked">what is looked for, for the memory of what was tried</param>
    public static T? FindModel<T>(string modelFile, IReadOnlyList<string> names, string asked, Func<string, string, T?> take, out bool late) where T : class
    {
        late = false; var clock = Stopwatch.StartNew(); var budget = _left; TimeSpan Left() => budget - clock.Elapsed;
        try
        {
            if (Download(modelFile) is not { } download || Path.GetDirectoryName(download) is not { } dir) return null;
            var places = Places(download, dir); string ext = Path.GetExtension(modelFile);
            for (int at = 0; at < places.Count; at += 4)
            {
                if (Left() <= TimeSpan.Zero) { late = true; return null; }
                var few = places.Skip(at).Take(4).ToList(); var open = new (string? File, string? Folder, string? Key)[few.Count];
                try
                {
                    Parallel.For(0, few.Count, i =>
                    {
                        string? key = Directory.Exists(few[i]) ? null : UnpackedCopies.Key(few[i]) + "|" + asked; open[i].Key = key;
                        if (key != null && Tried.ContainsKey(key) || Left() <= TimeSpan.Zero || List(few[i], Left()) is not { } files) return;
                        // the main one, in the format of the model itself if there is one; what goes with it
                        if (files.Where(f => Shape(f.Name) && !FileIdentification.IsExtra(f.Name) && !ModelPackage.IsMotion(f.Name)).OrderByDescending(f => Path.GetExtension(f.Name).Equals(ext, StringComparison.OrdinalIgnoreCase)).ThenBy(f => ModelPieces.Rank(f.Name)).ThenByDescending(f => f.Size).Select(f => f.Name).FirstOrDefault() is not { } main)
                        { if (key != null) Tried[key] = null; return; }
                        if (key == null) { open[i].File = Path.Combine(few[i], main); return; }
                        string to = Path.Combine(Path.GetFullPath(AppPaths.Temp), "inspect_" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(open[i].Folder = to);
                        try
                        {
                            Interlocked.Increment(ref Opened);
                            Mods.ModInspector.ExtractSome(few[i], [main, .. files.Select(f => f.Name).Where(n => n != main && (Path.GetExtension(n).ToLowerInvariant() is ".mat" or ".material" || Stem(n).Equals(Stem(main), StringComparison.OrdinalIgnoreCase) && Path.GetExtension(n).Equals(".bin", StringComparison.OrdinalIgnoreCase)))], to, Left());
                            if (File.Exists(Path.Combine(to, Leaf(main)))) open[i].File = Path.Combine(to, Leaf(main));
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or NotSupportedException) { }
                    });
                    for (int i = 0; i < few.Count; i++)
                    {
                        if (open[i].Key is { } known && Tried.TryGetValue(known, out var was)) { if (was is T again) return again; continue; }
                        if (open[i].File is not { } file) continue;
                        if (Left() <= TimeSpan.Zero) { late = true; return null; }
                        var got = Writes(file, names) ? take(file, Path.GetFileName(few[i])) : null; if (open[i].Key is { } key) Tried[key] = got;
                        if (got != null) return got;
                    }
                }
                finally { foreach (var o in open) if (o.Folder is { } f) try { Directory.Delete(f, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        finally { _left = Left() is { Ticks: > 0 } more ? more : TimeSpan.Zero; }
    }

    /// Whether the file holds all these names as plain text (true for a format that writes them otherwise).
    static bool Writes(string file, IReadOnlyList<string> names)
    {
        if (Path.GetExtension(file).ToLowerInvariant() is not (".fbx" or ".gltf" or ".glb" or ".vrm" or ".dae") || new FileInfo(file).Length > 500_000_000) return true;
        var all = File.ReadAllBytes(file); return names.All(n => n.Any(c => c > 126 || c is '"' or '&' or '<' or '\\' or ':') || all.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(n)) >= 0);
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
        if (KeepFile(modelFile, Path.GetFileName(picture), of, own) is not { } to) return picture;
        try
        {
            if (File.Exists(to)) return to;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            string part = to + "." + Guid.NewGuid().ToString("N")[..8]; File.Copy(picture, part); File.Move(part, to, true);
            return to;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return picture; }
    }

    /// Where something of another download goes among the model's own pictures; null when the model lies in a folder of the user's.
    public static string? KeepFile(string modelFile, string name, string of, string? own)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(modelFile))!, temp = Path.GetFullPath(AppPaths.Temp) + Path.DirectorySeparatorChar;
        if (!dir.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && FileIdentification.OriginOf(modelFile) == null && Outfits.ArchiveOf(modelFile) == null) return null;
        try
        {
            // where the model's own pictures are: a model without any in its own folder is read with those of the folder beside it,
            // and a picture in its own folder would hide them
            string? home = null;
            for (var d = own == null ? null : new DirectoryInfo(Path.GetDirectoryName(own)!); d?.Parent != null; d = d.Parent)
                if (ModelImporter.PictureFolder(d.Name) && !d.FullName.Equals(dir, StringComparison.OrdinalIgnoreCase)) { home = d.FullName; break; }
            home ??= Path.Combine(dir, "textures");
            return Path.Combine(home, Prefix + of, name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// What of this kind was put with the model before (<see cref="KeepFile"/>), from whichever download.
    public static List<string> KeptFiles(string modelFile, string pattern)
    {
        var found = new List<string>();
        try
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(modelFile))!);
            for (var (d, n) = (dir, 0); n < 3 && d?.Parent != null; n++, d = d.Parent)
                foreach (var home in d.EnumerateDirectories().Where(h => ModelImporter.PictureFolder(h.Name)))
                    foreach (var f in home.EnumerateDirectories(Prefix + "*")) found.AddRange(f.EnumerateFiles(pattern).Select(x => x.FullName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found;
    }
}
