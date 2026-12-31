using System.Security.Cryptography;
using OotModStudio.Import.Source;
using OotModStudio.Mods;

namespace OotModStudio.Import;

/// Finds the file an imported model was made from, wherever it went: the recorded place, the mod's own copy, the copies later
/// imports moved into the mod's backups, the user's original, another mod's copy, or a folder the user names. It never guesses:
/// two different files that both fit are given back as a choice (a rebuild used to take any model file in the mod's source
/// folder, so King Zora's import came back as adult Link's).
public static class SourceFinder
{
    public enum Place { Recorded, ModCopy, ModBackup, Original, OtherMod, Folder, OnlyOne, Archive }
    /// <paramref name="File"/>: null when nothing certain was found; <paramref name="Choices"/>: different files that fit equally well.
    public sealed record Found(string? File, Place From, IReadOnlyList<string> Choices)
    {
        public string Where => From switch
        {
            Place.Recorded => "where it was", Place.ModCopy or Place.OnlyOne => "the mod's own copy", Place.ModBackup => "the mod's backups",
            Place.Original => "the original file", Place.OtherMod => "another mod's copy", Place.Archive => "its archive", _ => "the folder you chose",
        };
    }

    /// <param name="folders">folders of the user's to search, inside and out</param>
    /// <param name="library">the library folder, for copies other mods keep</param>
    /// <param name="objectsOf">the names of a model file's objects (tests; null: read the file). Only asked to tell files apart.</param>
    public static Found Find(string modFolder, BuildSettings? s, IReadOnlyList<string>? folders = null, string? library = null, Func<string, IReadOnlyCollection<string>>? objectsOf = null)
    {
        string? recorded = s?.Source;
        if (recorded != null && File.Exists(recorded))
        {
            // a later import whose file has the same name ("model.dae") took this one's place in the source folder: its objects tell.
            // Only when another model of the mod names the same file: else a changed file is the user's own update
            if (BuildRecords.ForMod(modFolder).Count(r => r.Value.Build?.Source is { } o && Same(o, recorded)) > 1 && s!.Parts is { Count: > 0 } had && Inside(Path.GetFullPath(recorded), Path.GetFullPath(Path.Combine(modFolder, "source"))) && TailInMod(recorded) is { } at
                && SourceFolders(modFolder).Skip(1).Select(d => Path.Combine(d, at)).Where(File.Exists).ToList() is { Count: > 0 } older && Different(older.Prepend(recorded)) is { Count: > 1 } other
                && Objects(recorded, had, objectsOf ?? ObjectsOf) == false && other.Skip(1).Where(f => Objects(f, had, objectsOf ?? ObjectsOf) == true).ToList() is [var its]) return new(its, Place.ModBackup, []);
            return new(Path.GetFullPath(recorded), Place.Recorded, []);
        }
        if (recorded == null)
        {
            // records from before the source was written down: certain only when the mod has one import and one model
            var one = Models(Path.Combine(modFolder, "source"));
            bool alone = BuildRecords.ForMod(modFolder).Count(r => IsImport(r.Key, r.Value.Build)) == 1;
            return alone && one.Count == 1 ? new(one[0], Place.OnlyOne, []) : new(null, Place.OnlyOne, one);
        }
        // a copy unpacked from an archive that was cleaned away since: Keep unpacks it again
        if (Workspace.UnpackedCopies.App.CanHaveAgain(recorded) != null) return new(Path.GetFullPath(recorded), Place.Archive, []);
        string name = Path.GetFileName(recorded), stem = Path.GetFileNameWithoutExtension(recorded), loose = Path.Combine(stem, name); string? exact = TailInMod(recorded);
        string? was = Path.GetFileName(Path.GetDirectoryName(recorded)); var parts = s!.Parts is { Count: > 0 } p ? p : null; var sources = SourceFolders(modFolder); var read = objectsOf ?? ObjectsOf;
        // the very place the record names, in the mod's source folder or its backups
        if (exact != null)
        {
            foreach (var (place, roots) in new[] { (Place.ModCopy, sources.Take(1)), (Place.ModBackup, sources.Skip(1)) })
            {
                var hits = Files(() => roots.Select(r => Path.Combine(r, exact)).Where(File.Exists)); if (hits.Count == 0) continue;
                var fits = parts == null ? hits : hits.Where(h => Objects(h, parts, read) != false).ToList();
                if (fits.Count > 1 && parts != null && fits.Where(h => Objects(h, parts, read) == true).ToList() is { Count: > 0 } sure) fits = sure;
                if (fits.Count == 1) return new(fits[0], place, []);
                if (fits.Count > 1) return new(null, place, fits);
            }
            // the user's own file that copy was made from
            var mine = Files(() => sources.Select(r => FileIdentification.OriginOf(Path.Combine(r, exact))).OfType<string>().Where(o => Same(Path.GetFileName(o), name) && File.Exists(o)));
            if (mine.Count == 1) return new(mine[0], Place.Original, []);
            if (mine.Count > 1) return new(null, Place.Original, mine);
        }
        // elsewhere only the name says it is the one, and names repeat ("model.glb" of two characters, with parts of the same
        // names): a copy says where it came from, a file's folder has its old name, or its name is one nobody else uses
        var others = BuildRecords.ForMod(modFolder).Select(r => r.Value.Build?.Source).OfType<string>().Where(o => !Same(o, recorded)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var maybe = new List<string>(); Place maybeFrom = Place.Folder;
        foreach (var (place, files) in new (Place, Func<IEnumerable<string>>)[]
        {
            (Place.ModCopy, () => Copies(sources.Take(1))),
            (Place.ModBackup, () => Copies(sources.Skip(1))),
            (Place.OtherMod, () => library == null || !Directory.Exists(library) ? [] : Copies(Directory.EnumerateDirectories(library).Where(d => !Same(Path.GetFullPath(d), Path.GetFullPath(modFolder))).SelectMany(SourceFolders))),
            (Place.Folder, () => (folders ?? []).Where(Directory.Exists).SelectMany(f => Directory.EnumerateFiles(f, name, All))),
        })
        {
            var hits = Files(() => files().Where(h => !others.Contains(Path.GetFullPath(h)))); if (hits.Count == 0) continue;
            if (hits.Where(h => FileIdentification.OriginOf(h) is { } o && Same(o, recorded)).ToList() is [var its]) return new(its, place, []);
            var fits = hits.Where(h => (FileIdentification.OriginOf(h) is not { } o || Same(o, recorded) || place is Place.Folder) && (parts == null ? !Common(stem) : Objects(h, parts, read) == true)).ToList();
            // "Old Outfit\\model.glb": the folder it was in tells ("model\\model.glb" says nothing)
            if (was is { Length: > 0 } && !Same(was, stem) && !Common(was) && fits.Where(h => Same(Path.GetFileName(Path.GetDirectoryName(h)!), was)).ToList() is [var there]) return new(there, place, []);
            if (fits.Count == 1 && !Common(stem)) return new(fits[0], place, []);
            if (maybe.Count == 0 && fits.Count > 0) { maybe = fits; maybeFrom = place; }
        }
        if (maybe.Count > 0) return new(null, maybeFrom, maybe);

        IEnumerable<string> Copies(IEnumerable<string> roots) => roots.Select(r => Path.Combine(r, loose)).Concat(exact == null ? [] : roots.Select(r => Path.Combine(r, exact))).Concat(roots.SelectMany(r => Enumerable.Range(2, 8).Select(i => Path.Combine(r, $"{stem}-{i}", name)))).Where(File.Exists);
        static List<string> Files(Func<IEnumerable<string>> files) { try { return Different(files()); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } }
        return new(null, Place.Recorded, []);
    }

    /// An import: a model the importer made from a file (not a swap, and not one of the game's own models).
    public static bool IsImport(string key, BuildSettings? s) => key.StartsWith("Model/", StringComparison.Ordinal) && !Swap.SwapBuild.IsSwap(s) && !FromGame(s);
    public static bool FromGame(BuildSettings? s) => s?.Source is { } f && f.StartsWith("Model/", StringComparison.Ordinal) && !File.Exists(f);

    /// Brings a found file into the mod's own source folder when it isn't safe where it is (the backups, a temporary folder,
    /// another mod), with everything that travels with it, and takes a newer save of the user's original. Returns the file to build from.
    public static string Keep(string modFolder, Found found, out string? said)
    {
        said = null; string file = Path.GetFullPath(found.File!), root = Path.GetFullPath(Path.Combine(modFolder, "source"));
        if (found.From == Place.Archive && !Workspace.UnpackedCopies.App.Again(file)) throw new FileNotFoundException($"{Path.GetFileName(file)} is no longer in the archive it came from");
        if (!Inside(file, root) && (found.From is Place.ModBackup or Place.OtherMod || Inside(file, Path.GetFullPath(Path.GetTempPath()))))
        {
            string to = FreeFolder(root, Path.GetFileNameWithoutExtension(file), file);
            var files = new List<(string Source, string Relative)> { (file, Path.GetFileName(file)) }; files.AddRange(FileIdentification.CompanionFiles(file));
            foreach (var (src, rel) in files.DistinctBy(f => f.Relative, StringComparer.OrdinalIgnoreCase))
            {
                string dest = Path.Combine(to, rel); Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(src, dest, true); File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(src));
            }
            // a copy says where it came from, so it is never taken for another file of its name
            FileIdentification.WriteOrigin(to, FileIdentification.OriginOf(file) ?? file);
            string kept = Path.Combine(to, Path.GetFileName(file)); said = $"its source is back in {to} (from {found.Where})"; file = kept;
        }
        // the user saved their own file since: the copy follows (never the other way round, the copy may have been worked on)
        if (Inside(file, root) && FileIdentification.OriginOf(file) is { } original && File.Exists(original) && File.GetLastWriteTimeUtc(original) > File.GetLastWriteTimeUtc(file).AddSeconds(2)
            && SourceCopy.Refresh(original, file).Count > 0) said = $"took your newer save of {original}";
        return file;
    }

    /// Makes room for a new import in the mod's source folder. The copies other models of the mod were built from stay; copies
    /// nothing uses any more are moved to <paramref name="aside"/>, never deleted. Returns the folder for the new copy, and what was moved.
    public static (string Folder, List<(string From, string To)> Moved) MakeRoom(string modFolder, string file, Func<string> aside)
    {
        string root = Path.GetFullPath(Path.Combine(modFolder, "source")), stem = Path.GetFileNameWithoutExtension(file);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in BuildRecords.ForMod(modFolder).Where(r => IsImport(r.Key, r.Value.Build)))
        {
            // a record without a source can't say which copy is its own: all stay
            if (r.Value.Build?.Source is not { } src) { used.UnionWith(Entries(root).Select(e => Path.GetFileName(e)!)); break; }
            if (TailInMod(src) is { } t) used.Add(t.Split('\\', '/')[0]);
        }
        var moved = new List<(string, string)>(); string to = Path.Combine(root, stem);
        bool again = Directory.Exists(to) && FileIdentification.OriginOf(Path.Combine(to, "x")) is { } o && Same(o, Path.GetFullPath(file));
        string? holder = null;
        foreach (var e in Entries(root).Where(e => !used.Contains(Path.GetFileName(e)) || again && Same(Path.GetFullPath(e), to)).ToList())
        {
            holder ??= aside(); Directory.CreateDirectory(holder); string dest = Path.Combine(holder, Path.GetFileName(e));
            try { Directory.Move(e, dest); moved.Add((e, dest)); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { PutBack(moved); throw; }
        }
        return (FreeFolder(root, stem, null), moved);
    }

    /// Undoes <see cref="MakeRoom"/>.
    public static void PutBack(List<(string From, string To)> moved)
    {
        foreach (var (from, to) in moved.AsEnumerable().Reverse()) if (Directory.Exists(to) || File.Exists(to)) Directory.Move(to, from);
        moved.Clear();
    }

    // ------------------------------------------------------------------

    static readonly EnumerationOptions All = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    static bool Inside(string file, string folder) => file.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    static IEnumerable<string> Entries(string root) => Directory.Exists(root) ? Directory.EnumerateFileSystemEntries(root) : [];

    /// A free folder of that name; the one there when it already holds <paramref name="same"/>'s very file.
    static string FreeFolder(string root, string stem, string? same)
    {
        string to = Path.Combine(root, stem);
        for (int i = 2; Directory.Exists(to); i++)
        {
            if (same != null && Path.Combine(to, Path.GetFileName(same)) is var there && File.Exists(there) && Hash(there) == Hash(same)) break;
            to = Path.Combine(root, $"{stem}-{i}");
        }
        return to;
    }

    /// The part of a recorded path inside a mod's source folder (the mod may have been moved or renamed since).
    static string? TailInMod(string recorded)
    {
        int at = recorded.Replace('/', '\\').LastIndexOf("\\source\\", StringComparison.OrdinalIgnoreCase); if (at < 0) return null;
        string tail = recorded[(at + 8)..]; return tail.Length > 0 ? tail : null;
    }

    /// The mod's source folder, then the ones imports moved into its backups, newest first.
    static List<string> SourceFolders(string mod)
    {
        var r = new List<string> { Path.Combine(mod, "source") }; string b = Path.Combine(mod, Backups.FolderName);
        if (Directory.Exists(b)) r.AddRange(Directory.EnumerateDirectories(b).OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).Select(d => Path.Combine(d, "source")).Where(Directory.Exists));
        return r;
    }

    static List<string> Models(string folder) => Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder, "*", All).Where(FileIdentification.IsSourceModelFile)] : [];

    /// Names converters and rippers give every file.
    static bool Common(string stem) => stem.ToLowerInvariant() is "model" or "scene" or "body" or "mesh" or "untitled" or "export" or "source" or "character" or "main" or "0" or "1";

    /// One of each file that is really different, in the order given.
    static List<string> Different(IEnumerable<string> files)
    {
        var all = files.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); if (all.Count < 2) return all;
        return [.. all.DistinctBy(Hash)];
    }
    static string Hash(string file) { using var f = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(f)); }

    /// Whether the file holds the objects a model was built from; null when it can't be read (Blender missing, a damaged file).
    static bool? Objects(string file, IReadOnlyCollection<string> parts, Func<string, IReadOnlyCollection<string>> objectsOf)
    {
        try { return objectsOf(file).ToHashSet(StringComparer.Ordinal).IsSupersetOf(parts); } catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }
    static IReadOnlyCollection<string> ObjectsOf(string file) { var m = ModelImporter.Load(file); return [.. m.Meshes.Select(x => m.ObjectOf(x.Name)).Distinct()]; }
}
