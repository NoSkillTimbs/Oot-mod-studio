using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OotModStudio.Workspace;

/// An archive that doesn't fit on the drive, said with both sizes. An IOException, so whoever shows a failed unpacking shows it.
public sealed class NoRoomException(string message) : IOException(message);

/// The folders the app makes in its temp folder: unpacked archives and half-done exports. Nothing removed them, and they filled
/// a drive (22 GB). This class notes which are used and removes the ones nobody needs.
/// A folder's note lies beside the folders, in "in-use": its time is the last use, its text the archive the folder came from.
/// Every process keeps the notes of what it used open until it ends, however it ends; the clean-up must have a note for itself
/// alone before it touches the folder, so neither can get between the other's steps.
/// <param name="root">the folder to look after; tests give one of their own</param>
/// <param name="library">the mod library, whose build records may name a folder as their source; null (or a missing folder):
/// not known, then no unpacked archive is removed</param>
/// <param name="mayDelete">asked before anything is removed</param>
public sealed partial class UnpackedCopies(string root, Func<string?> library, Func<bool> mayDelete) : IDisposable
{
    public static readonly TimeSpan Hour = TimeSpan.FromHours(1), TwoDays = TimeSpan.FromDays(2), TwoWeeks = TimeSpan.FromDays(14);
    const string Notes = "in-use";
    static readonly string[] JobFolders = ["export-playable", "anim-export"];

    static Func<string?>? _library;
    /// The app's own. It removes nothing until <see cref="Allow"/>, which only the program's start calls, and never in a test run.
    public static UnpackedCopies App { get; } = new(AppPaths.Temp, () => _library?.Invoke(), () => _library != null && !StudioConfig.RunningUnderTests);
    public static void Allow(Func<string?> library) => _library = library;

    /// All together may be this large before the longest unused go early.
    public long Most { get; init; } = 5_000_000_000;
    /// Left free on the drive after an unpacking (pictures packed inside an archive are unpacked too, and the build needs room).
    public long Reserve { get; init; } = 1_000_000_000;
    public Func<string, long?> Free { get; init; } = FreeAt;
    /// Archives in here were never the user's own files (one packed inside another): the copy of one that is gone may go in the end.
    public string Throwaway { get; init; } = Path.GetTempPath();
    /// One line per clean-up that had to leave something behind.
    public Action<string>? Log { get; set; }

    readonly string _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    readonly Dictionary<string, FileStream> _held = new(StringComparer.OrdinalIgnoreCase);
    readonly object _cleaning = new();
    int _queued;

    // ------------------------------------------------------------------ what the app makes here

    enum Kind { Copy, Package, Part, Job, Removed }

    /// Outfits.FolderOf, ModelPackage.Open, ModInspector.Untarred.
    [GeneratedRegex(@"\A((outfit|pack)_[0-9A-F]{12}|tar_[0-9A-F]{16})\z")] private static partial Regex CopyName();
    /// One of those while it is unpacked (<see cref="Make"/>).
    [GeneratedRegex(@"\A((outfit|pack)_[0-9A-F]{12}|tar_[0-9A-F]{16})\.[0-9a-f]{8}\z")] private static partial Regex PartName();
    /// ModInspector.Open.
    [GeneratedRegex(@"\Ainspect_[0-9a-f]{32}\z")] private static partial Regex PackageName();
    /// StandaloneExport (with and without "out_") and AnimGlb.
    [GeneratedRegex(@"\A(out_)?[0-9a-f]{10}\z")] private static partial Regex JobName();
    /// Renamed by <see cref="TryRemove"/>, on its way out.
    [GeneratedRegex(@"\Aremoved_[0-9a-f]{32}\z")] private static partial Regex RemovedName();
    [GeneratedRegex(@"(outfit|pack|tar|inspect)_[0-9A-Fa-f]{12,32}")] private static partial Regex AnyName();
    /// A record's line for the file a model was made from.
    [GeneratedRegex("\"source\"\\s*:\\s*\"[^\"]*\"", RegexOptions.IgnoreCase)] private static partial Regex SourceLine();

    /// Every folder of the app's own names; never a link, nor anything under one.
    List<(string Path, Kind Kind)> Folders()
    {
        var res = new List<(string, Kind)>();
        if (!Directory.Exists(_root) || IsLink(_root)) return res;
        foreach (var d in Directory.GetDirectories(_root).Where(d => !IsLink(d)))
        {
            string n = Path.GetFileName(d);
            if (CopyName().IsMatch(n)) res.Add((d, Kind.Copy));
            else if (PartName().IsMatch(n)) res.Add((d, Kind.Part));
            else if (PackageName().IsMatch(n)) res.Add((d, Kind.Package));
            else if (RemovedName().IsMatch(n)) res.Add((d, Kind.Removed));
            else if (JobFolders.Contains(n)) res.AddRange(Directory.GetDirectories(d).Where(j => !IsLink(j) && JobName().IsMatch(Path.GetFileName(j))).Select(j => (j, Kind.Job)));
        }
        return res;
    }

    static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// What stands for one archive in a folder's name: its path, length and time.
    public static string Key(string archive)
    {
        var info = new FileInfo(archive);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")));
    }

    // ------------------------------------------------------------------ use

    /// A folder's note; a part shares that of the folder it becomes.
    string NoteOf(string folder)
    {
        string n = Path.GetRelativePath(_root, folder);
        return Path.Combine(_root, Notes, (PartName().IsMatch(n) ? n[..n.IndexOf('.')] : n).Replace('\\', '.') + ".txt");
    }

    /// Says this process uses a folder, from now until it ends. Called BEFORE looking whether the folder is there: after it the
    /// folder stays. Never throws: a note that can't be written must not stop an import (the folder's own time then speaks).
    /// <param name="archive">what the folder was unpacked from; null for a job's own folder, whose note goes with the process</param>
    public void Use(string folder, string? archive = null)
    {
        string note = NoteOf(folder);
        try
        {
            FileStream? s; lock (_held) _held.TryGetValue(note, out s);
            if (s == null && Open(note, archive == null) is { } made)
            {
                lock (_held) if (!_held.TryGetValue(note, out s)) _held[note] = s = made;
                if (s != made) made.Dispose();
                else if (archive != null && Encoding.UTF8.GetBytes(Path.GetFullPath(archive)) is var text && s.Length != text.Length) { s.SetLength(0); s.Write(text); s.Flush(); }
            }
            if (s != null) File.SetLastWriteTimeUtc(s.SafeFileHandle, DateTime.UtcNow);
            if (Directory.Exists(folder)) Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) { }

        // a clean-up has the note for the moment it takes to rename the folder: waited for
        static FileStream? Open(string note, bool own)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(note)!);
            for (int i = 0; ; i++)
                try { return new(note, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite, 1, own ? FileOptions.DeleteOnClose : FileOptions.None); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (i == (e is IOException ? 200 : 20)) return null; Thread.Sleep(50); }
        }
    }

    /// The archive a file in one of these folders was unpacked from, by the folder's note; null when it lies elsewhere.
    public string? ArchiveOf(string file)
    {
        string full = Path.GetFullPath(file); if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        string name = full[(_root.Length + 1)..].Split(Path.DirectorySeparatorChar)[0]; if (!CopyName().IsMatch(name)) return null;
        try
        {
            using var s = new StreamReader(new FileStream(NoteOf(Path.Combine(_root, name)), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
            return s.ReadToEnd().Trim() is { Length: > 0 } a && Path.IsPathRooted(a) ? a : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// Lets go of everything, as the end of the process does.
    public void Dispose() { lock (_held) { foreach (var s in _held.Values) s.Dispose(); _held.Clear(); } }

    // ------------------------------------------------------------------ unpacking

    /// Unpacks into <paramref name="to"/>, whole or not at all: into a folder beside it, which gets the name when all is there.
    /// <param name="size">the unpacked size by the archive's listing; null when it doesn't tell</param>
    /// <param name="whole">whether what came out is what it should be (else nothing is kept)</param>
    public void Make(string to, string archive, Func<long?> size, Action<string> unpack, Func<string, bool>? whole = null)
    {
        Use(to, archive);
        if (Directory.Exists(to)) return;
        Room(archive, size);
        string part = to + "." + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Directory.CreateDirectory(part); unpack(part);
            if (whole?.Invoke(part) == false) return;
            // (a virus scanner still reading the new files holds the folder for a moment)
            for (int i = 0; ; i++)
                try { Directory.Move(part, to); break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (Directory.Exists(to)) break; if (i == 10) throw; Thread.Sleep(200); }
            Use(to, archive);
        }
        finally { if (Directory.Exists(part)) try { Directory.Delete(part, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        CleanSoon();
    }

    /// Makes sure an archive fits before it is unpacked: too little room, and the clean-up runs first; still too little, and it
    /// says so instead of leaving half a model and a full drive.
    public void Room(string archive, Func<long?> size)
    {
        if (size() is not ({ } bytes and > 0) || Free(_root) is not { } free || free >= bytes + Reserve) return;
        Clean(now: true);
        if (Free(_root) is { } left && left < bytes + Reserve)
            throw new NoRoomException($"There isn't enough room on drive {Path.GetPathRoot(_root)?.TrimEnd('\\')} to unpack {Path.GetFileName(archive)}: it needs {Text(bytes + Reserve)}, and {Text(left)} is free.");
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FreeSpace(string folder, out long free, out long total, out long all);
    /// Of the drive the folder really lies on; null when Windows can't say.
    static long? FreeAt(string folder)
    {
        while (!Directory.Exists(folder)) if (Path.GetDirectoryName(folder) is { } up) folder = up; else return null;
        return FreeSpace(folder + "\\", out long free, out _, out _) ? free : null;
    }

    public static string Text(long bytes) => bytes < 100_000_000 ? $"{bytes / 1e6:0} MB" : $"{bytes / 1e9:0.0} GB";

    // ------------------------------------------------------------------ cleaning up

    /// What all the folders take.
    public long Size()
    {
        try { return Folders().Sum(f => SizeOf(f.Path)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// What the copies take that stay for good: the archive they came from was moved, changed or deleted, so each may be the only one.
    public long OnlyCopies()
    {
        try { return Folders().Where(f => f.Kind == Kind.Copy && ArchiveOf(Path.Combine(f.Path, "x")) is { } a && !Unpackable(f.Path, a)).Sum(f => SizeOf(f.Path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    static long SizeOf(string folder)
    {
        try { return new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => f.Length); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <see cref="Clean"/> on a thread of its own that gives way to everything else; asked again while one waits, it runs once.
    public void CleanSoon()
    {
        if (!mayDelete() || Interlocked.Exchange(ref _queued, 1) == 1) return;
        Quietly(() => { Volatile.Write(ref _queued, 0); Clean(now: false); });
    }

    public static void Quietly(Action work) => new Thread(() => work()) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "Temporary files" }.Start();

    /// Removes what nobody needs and returns the bytes freed. Never throws.
    /// <param name="now">asked for, or the drive is full: everything that may go does, not only what lay for two days</param>
    public long Clean(bool now)
    {
        if (!mayDelete()) return 0;
        var left = new List<string>(); long freed = 0;
        lock (_cleaning)
        {
            try
            {
                var all = Folders(); var recorded = Recorded();
                // begun by a run that ended before it was done
                foreach (var (path, _) in all.Where(f => f.Kind == Kind.Removed)) freed += Delete(path, left);
                var rest = new List<(string Path, Kind Kind)>();
                foreach (var f in all.Where(f => f.Kind != Kind.Removed).OrderBy(f => LastUse(f.Path)))
                    if (TryRemove(f.Path, f.Kind, now ? Hour : TwoDays, recorded, left) is { } bytes) freed += bytes; else rest.Add(f);
                if (!now)
                {
                    var sizes = rest.Select(f => (f.Path, f.Kind, Bytes: SizeOf(f.Path))).ToList(); long total = sizes.Sum(f => f.Bytes);
                    foreach (var f in sizes)
                    {
                        if (total <= Most) break;
                        if (TryRemove(f.Path, f.Kind, Hour, recorded, left) is { } bytes) { freed += bytes; total -= f.Bytes; }
                    }
                }
                OldNotes(recorded);
            }
            catch (Exception e) { left.Add(e.Message); }   // whatever it is: tidying up is never worth an error on screen
        }
        if (left.Count > 0) try { Log?.Invoke($"Temporary files: {left.Count:N0} left for next time ({string.Join("; ", left.Distinct().Take(3))})."); } catch (Exception) { }
        return freed;
    }

    /// The later of the note's time and the folder's own (older versions of the app write no notes).
    DateTime LastUse(string folder) => new[] { File.GetLastWriteTimeUtc(NoteOf(folder)), Directory.GetLastWriteTimeUtc(folder), Directory.GetCreationTimeUtc(folder) }.Max();

    /// Whether the very archive a copy came from is still there, so <see cref="Again"/> can make the copy again.
    static bool Unpackable(string folder, string? archive) => !string.IsNullOrEmpty(archive) && CopyName().Match(Path.GetFileName(folder)) is { Success: true } && File.Exists(archive)
        && Key(archive).StartsWith(Path.GetFileName(folder)[(Path.GetFileName(folder).IndexOf('_') + 1)..], StringComparison.Ordinal);

    /// The archive a file that went with its copy can be unpacked from again; null when it is there, or can't be had back.
    public string? CanHaveAgain(string file) =>
        !File.Exists(file) && ArchiveOf(file) is { } a && Unpackable(CopyOf(file)!, a) ? a : null;

    /// Unpacks the copy a mod's build record names again, when it was removed; whether the file is there now.
    public bool Again(string file)
    {
        if (CanHaveAgain(file) is not { } archive) return File.Exists(file);
        Make(CopyOf(file)!, archive, () => Import.ModelPackage.SizeOf(archive), part => Import.ModelPackage.Unpack(archive, part));
        return File.Exists(file);
    }

    /// The folder of ours a file lies in, or lay in; null when it is none of the unpacked archives.
    string? CopyOf(string file)
    {
        string full = Path.GetFullPath(file); if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        string name = full[(_root.Length + 1)..].Split(Path.DirectorySeparatorChar)[0]; return CopyName().IsMatch(name) ? Path.Combine(_root, name) : null;
    }

    /// Whether a folder nobody has open may go. When in doubt it stays: it may be the only copy of a model.
    bool MayGo(string folder, Kind kind, string? archive, TimeSpan idle, TimeSpan limit, Dictionary<string, bool>? recorded)
    {
        if (idle < Hour) return false;
        if (kind is Kind.Part or Kind.Job) return idle >= TwoDays;   // half-done work, of use to nobody
        // a mod made from it: only what a rebuild can unpack again
        if (recorded == null || recorded.TryGetValue(Path.GetFileName(folder), out bool source) && !(source && !Path.GetFileName(folder).StartsWith("tar_", StringComparison.Ordinal) && Unpackable(folder, archive))) return false;
        if (string.IsNullOrEmpty(archive)) return idle >= TwoWeeks;   // not known where it came from
        // the very same archive is still there: it can be unpacked again
        if (File.Exists(archive) && (kind == Kind.Package || Key(archive).StartsWith(Path.GetFileName(folder)[(Path.GetFileName(folder).IndexOf('_') + 1)..], StringComparison.Ordinal))) return idle >= limit;
        return idle >= TwoWeeks && Path.GetFullPath(archive).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Throwaway)) + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// Removes one folder when it may go; null: it stays. Renamed first, so what is left of one deleted half way is never taken
    /// for a whole copy.
    long? TryRemove(string folder, Kind kind, TimeSpan limit, Dictionary<string, bool>? recorded, List<string> left)
    {
        string note = NoteOf(folder), gone = Path.Combine(_root, "removed_" + Guid.NewGuid().ToString("N"));
        try
        {
            if (DateTime.UtcNow - LastUse(folder) < Hour) return null;
            bool noted = File.Exists(note); var last = LastUse(folder);
            Directory.CreateDirectory(Path.GetDirectoryName(note)!);
            FileStream only;
            // alone with the note: no process uses the folder, and none can start to before the folder has its other name
            try { only = new(note, noted ? FileMode.Open : FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Delete, 1, noted ? FileOptions.None : FileOptions.DeleteOnClose); }
            catch (IOException) { return null; }
            using (only)
            {
                if (noted) last = LastUse(folder);   // it may have been used since
                string archive = new StreamReader(only, Encoding.UTF8, false, 1024, leaveOpen: true).ReadToEnd().Trim();
                if (!MayGo(folder, kind, archive, DateTime.UtcNow - last, limit, recorded) || IsLink(folder) || !Path.GetFullPath(folder).StartsWith(_root + "\\", StringComparison.OrdinalIgnoreCase)) return null;
                if (HasLink(folder)) { left.Add($"{Path.GetFileName(folder)} holds a link"); return null; }
                Directory.Move(folder, gone);
                if (noted && kind != Kind.Part && recorded?.ContainsKey(Path.GetFileName(folder)) != true) File.Delete(note);   // a mod's copy is found again by its note
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left.Add($"{Path.GetFileName(folder)}: {e.Message.TrimEnd('.')}"); return null; }
        return Delete(gone, left);
    }

    static bool HasLink(string folder) => new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 })
        .Any(e => (e.Attributes & FileAttributes.ReparsePoint) != 0);

    /// Deletes a renamed folder file by file; what is in use stays for the next time.
    static long Delete(string folder, List<string> left)
    {
        long freed = 0;
        try
        {
            foreach (var e in new DirectoryInfo(folder).GetFileSystemInfos())
                try
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) left.Add($"{e.Name} is a link");
                    else if (e is FileInfo f) { long n = f.Length; if (f.IsReadOnly) f.IsReadOnly = false; f.Delete(); freed += n; }
                    else freed += Delete(e.FullName, left);
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { left.Add($"{e.Name} is in use or locked"); }
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { left.Add($"{Path.GetFileName(folder)}: {x.Message.TrimEnd('.')}"); }
        return freed;
    }

    /// Notes of folders that are gone.
    void OldNotes(Dictionary<string, bool>? recorded)
    {
        string notes = Path.Combine(_root, Notes);
        if (recorded == null || !Directory.Exists(notes) || IsLink(notes)) return;
        var there = Folders().Select(f => NoteOf(f.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var n in Directory.GetFiles(notes, "*.txt").Where(n => !there.Contains(n) && !recorded.ContainsKey(Path.GetFileNameWithoutExtension(n)) && DateTime.UtcNow - File.GetLastWriteTimeUtc(n) > Hour))
            try { using var only = new FileStream(n, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete); File.Delete(n); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// Every folder of ours a build record of the library names, those of the mods' backups included (an undo brings them back).
    /// Whether each is named only as the file a model was made from: a rebuild looks for that one, and can have it unpacked again.
    /// Null when the library can't be read whole: then any might be named.
    Dictionary<string, bool>? Recorded()
    {
        try
        {
            if (library() is not { Length: > 0 } lib || !Directory.Exists(lib)) return null;
            var res = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in Directory.GetDirectories(lib))
                foreach (var f in new[] { mod }.Concat(Path.Combine(mod, Mods.Backups.FolderName) is var b && Directory.Exists(b) ? Directory.GetDirectories(b) : []).SelectMany(d => Directory.GetFiles(d, ".imports.json*")))
                {
                    using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    string text = new StreamReader(s).ReadToEnd(); var sources = SourceLine().Matches(text);
                    foreach (Match m in AnyName().Matches(text)) res[m.Value] = res.GetValueOrDefault(m.Value, true) && sources.Any(l => m.Index > l.Index && m.Index < l.Index + l.Length);
                }
            return res;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
