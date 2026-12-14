namespace OotModStudio.Workspace;

/// Files the app keeps on disk only to be quicker, all of which it can make again: decoded and encoded textures, copies of
/// the user's files, head pictures. One rule for all of them: the ones used last stay, up to a size; a file that is open
/// stays for the next time. A kind of file is one of these, with its folder, its limit and what belongs together.
/// (Unpacked archives may be a model's only copy: <see cref="UnpackedCopies"/> has rules of its own for them.)
/// <param name="folder">where they are; null: the kind is switched off</param>
/// <param name="most">what they may take together; 0: they are of no use once their work is done</param>
/// <param name="ownerOf">the file a file goes with, by name (a note goes with its copy); null: not one of these, left alone</param>
public sealed class KeptFiles(Func<string?> folder, long most, Func<string, string?> ownerOf)
{
    /// Used this recently, one stays however full it is.
    public TimeSpan Recent { get; init; }
    /// Each is a folder of its own files.
    public bool Folders { get; init; }
    static readonly TimeSpan Hour = TimeSpan.FromHours(1), Day = TimeSpan.FromDays(1);

    readonly object _gate = new();
    long _total = -1;        // what they take by the last count and what was added since; -1: not counted
    string? _counted;        // the folder counted

    static readonly List<KeptFiles> Extra = [];
    static readonly object ExtraGate = new();

    /// Registers an additional cache owned outside Core (such as portrait thumbnails in the Windows UI).
    public static void Register(KeptFiles kept)
    {
        lock (ExtraGate)
            if (!Extra.Contains(kept)) Extra.Add(kept);
    }

    /// All the kinds the app has.
    static IEnumerable<KeptFiles> App
    {
        get
        {
            yield return Preview.Textures.TextureDiskCache.Kept;
            yield return Import.Write.EncodedTextureCache.Kept;
            yield return ImportCopies.KeptConverted;
            yield return ImportCopies.KeptPlainPath;
            KeptFiles[] extra;
            lock (ExtraGate) extra = [.. Extra];
            foreach (var k in extra) yield return k;
        }
    }
    /// Cleans every kind (never the user's in a test run) and returns the bytes freed.
    public static long CleanApp(bool now) => StudioConfig.RunningUnderTests ? 0 : App.Sum(k => k.Clean(now));
    public static long SizeApp() => App.Sum(k => k.Size());

    /// Says a file is used: its time is what the clean-up goes by.
    public static string Used(string file)
    {
        try { File.SetLastWriteTimeUtc(file, DateTime.UtcNow); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return file;
    }

    /// Says a file was written; when they are over their limit, the longest unused go.
    public void Added(string file)
    {
        lock (_gate)
        {
            try
            {
                if (_total < 0 || _counted != folder()) Count(); else _total += new FileInfo(file).Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _total = -1; return; }
            if (_total > most) Clean(now: false);
        }
    }

    void Count() { _counted = folder(); _total = Size(); }

    /// What they take now.
    public long Size() => All().Sum(k => k.Bytes);

    /// Brings them down to four fifths of the limit when they are over it, the longest unused first; returns the bytes
    /// freed. Never throws.
    /// <param name="now">asked for by the user: everything not used within the hour goes</param>
    public long Clean(bool now, long? mostForTests = null)
    {
        long limit = mostForTests ?? most, freed = 0, kept = 0;
        lock (_gate)
        {
            var all = All();
            bool over = all.Sum(k => k.Bytes) > limit;
            var before = DateTime.UtcNow - (now ? Hour : Recent);
            foreach (var k in all.OrderByDescending(k => k.Used))
            {
                kept += k.Bytes;
                bool stays = k.Used > before || !now && most > 0 && (!over || kept <= limit / 5 * 4);
                if (!stays && Remove(k)) { freed += k.Bytes; kept -= k.Bytes; }
            }
            Unfinished();
            Count();
        }
        return freed;
    }

    readonly record struct Kept(string[] Files, string? Folder, DateTime Used, long Bytes);

    List<Kept> All()
    {
        var res = new List<Kept>();
        try
        {
            if (folder() is not { } f || !Directory.Exists(f)) return res;
            var dir = new DirectoryInfo(f);
            if (Folders)
            {
                foreach (var d in dir.EnumerateDirectories())
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var files = d.GetFiles();
                    // (a copied file keeps its source's time: the folder's own says when it was made)
                    res.Add(new([.. files.Select(x => x.FullName)], d.FullName, files.Select(Time).Append(d.LastWriteTimeUtc).Max(), files.Sum(x => x.Length)));
                }
            }
            else
            {
                foreach (var g in dir.EnumerateFiles().Where(x => x.Extension != ".tmp").Select(x => (File: x, Owner: ownerOf(x.Name))).Where(x => x.Owner != null).GroupBy(x => x.Owner!, StringComparer.OrdinalIgnoreCase))
                    res.Add(new([.. g.Select(x => x.File.FullName)], null, g.Max(x => Time(x.File)), g.Sum(x => x.File.Length)));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return res;

        static DateTime Time(FileInfo x) => x.LastAccessTimeUtc > x.LastWriteTimeUtc ? x.LastAccessTimeUtc : x.LastWriteTimeUtc;
    }

    /// Files a run that ended was still writing.
    void Unfinished()
    {
        try
        {
            if (folder() is not { } f || !Directory.Exists(f)) return;
            foreach (var t in new DirectoryInfo(f).EnumerateFiles("*.tmp").Where(t => DateTime.UtcNow - t.LastWriteTimeUtc > Day)) t.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static bool Remove(Kept k)
    {
        try
        {
            foreach (var f in k.Files) File.Delete(f);
            if (k.Folder != null) Directory.Delete(k.Folder);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }   // open somewhere: the next time
    }

    /// Every file with this extension, each on its own.
    public static Func<string, string?> Each(string extension) => name => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name : null;
}
