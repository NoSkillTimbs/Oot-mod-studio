using System.Collections.Concurrent;
using OotModStudio.Catalog;
using OotModStudio.Mods;

namespace OotModStudio.Workspace;

/// Where the game's files are read from: the romfs folder, else the .nup.
/// With both set, the romfs is used once it has been compared with the .nup (<see cref="Settle"/>) and is as new and as
/// whole; until then, and when it isn't, the .nup is.
/// <param name="Nup">the .nup set beside a romfs of the same version: it also holds checksums and the game's program</param>
/// <param name="Why">why the romfs folder that is set isn't the one read; null when it is, or none is set</param>
public sealed record GameFiles(string Path, RomfsDump? Romfs, string? Nup = null, string? Why = null)
{
    public static GameFiles? Of(StudioConfig cfg)
    {
        string? nup = NupOf(cfg);
        var romfs = RomfsDump.At(cfg.GameRomfs)?.Newest();
        if (romfs == null) return nup == null ? null : new(nup, null);
        if (nup == null) return new(romfs.Folder, romfs);
        var c = Known(KeyOf(nup, romfs));
        return c is { Why: null } ? new(romfs.Folder, romfs, c.SameVersion ? nup : null)
            : new(nup, null, null, c?.Why ?? "The romfs folder is being compared with the .nup, which is read until then.");
    }

    static string? NupOf(StudioConfig cfg) => !string.IsNullOrWhiteSpace(cfg.GameNup) && File.Exists(cfg.GameNup) ? cfg.GameNup : null;

    /// "romfs folder, version 1.1.1", or "The Legend of Zelda….nup".
    public string Name => Romfs is { } r ? $"romfs folder, version {r.VersionName}" : System.IO.Path.GetFileName(Path);

    /// Changes when another dump is set or its file is replaced.
    public string Stamp => Romfs is { } r ? $"{r.Folder}|{r.Update}|{r.Version}" : StampOf(Path);

    static string StampOf(string nup)
    {
        var fi = new FileInfo(nup);
        return $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
    }

    // ------------------------------------------------------------------ the romfs against the .nup

    /// What a comparison found. <param name="Why">why the .nup is kept; null: the romfs is used</param>
    sealed record Choice(string? Why, bool SameVersion);

    const string Kind = "dumpchoice";
    const int Schema = 1;
    static readonly ConcurrentDictionary<string, Choice> Choices = new();

    // the folder's own time and its top folders' tell a folder that was filled or emptied since
    static string KeyOf(string nup, RomfsDump r) =>
        $"{StampOf(nup)}|{r.Folder}|{r.Update}|{r.Version}|{string.Join(',', new DirectoryInfo(r.Folder).EnumerateDirectories().Select(d => d.Name + d.LastWriteTimeUtc.Ticks).Order(StringComparer.Ordinal))}".ToLowerInvariant();

    static Choice? Known(string key)
    {
        if (Choices.TryGetValue(key, out var c)) return c;
        c = DumpCache.Load<Choice>(Kind, key, Schema);
        return c == null ? null : Choices.GetOrAdd(key, c);
    }

    /// Both a romfs and a .nup are set and haven't been compared yet.
    public static bool Undecided(StudioConfig cfg) => NupOf(cfg) is { } nup && RomfsDump.At(cfg.GameRomfs)?.Newest() is { } r && Known(KeyOf(nup, r)) == null;

    /// Compares the romfs with the .nup, once for each pair (seconds: not for the window's thread). True when the files
    /// in use are others than before.
    public static bool Settle(StudioConfig cfg)
    {
        if (!Undecided(cfg)) return false;
        string nup = NupOf(cfg)!;
        var romfs = RomfsDump.At(cfg.GameRomfs)!.Newest();
        string before = Of(cfg)!.Stamp, key = KeyOf(nup, romfs);
        Choice c;
        try { c = Compare(nup, romfs); }
        // a .nup that can't be read is no reason to keep it
        catch (InvalidDataException) { c = new(null, false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }   // compared next time
        Choices[key] = c;
        DumpCache.Save(Kind, key, Schema, c);
        return Of(cfg)!.Stamp != before;
    }

    static Choice Compare(string nupPath, RomfsDump romfs)
    {
        using var nup = new GameDump(nupPath);
        int theirs = nup.Highest.Version;
        if (theirs > romfs.Version) return new($"The romfs folder is version {romfs.VersionName}. The .nup is newer ({nup.Highest.Name}), so it is read.", false);
        if (theirs < romfs.Version) return new(null, false);
        if (romfs.Update != null) return new($"The romfs folder's update is only part of version {romfs.VersionName}. The .nup has all of it, so it is read.", false);
        var list = RomfsListing.Of(romfs.Folder);
        var full = list.FullPaths().Select(d => System.IO.Path.GetRelativePath(list.Folder, d).Replace('\\', '/')).ToArray();
        var sizes = list.Files.ToDictionary(f => full[f.Dir] == "." ? f.Name : full[f.Dir] + "/" + f.Name, f => f.Size, StringComparer.Ordinal);
        using var set = nup.FilesFor(theirs);
        int missing = 0, other = 0;
        foreach (var (path, f) in set.Files)
            if (path.StartsWith(GameFileSet.ExefsPrefix, StringComparison.Ordinal)) continue;
            else if (!sizes.TryGetValue(path, out long size)) missing++;
            else if (size != f.Size) other++;
        return new(missing + other == 0 ? null
            : missing > 0 ? $"The romfs folder is missing {missing:N0} of the game's files, so the .nup is read."
            : $"{other:N0} files in the romfs folder aren't the game's own, so the .nup is read.", true);
    }

    /// Lists the romfs in use again, to find files written over in place (see <see cref="RomfsListing"/>); true when the
    /// game's files must be read again. Reads the whole folder's directories: in the background.
    public static bool Recheck(StudioConfig cfg) =>
        Of(cfg)?.Romfs is { } r && new[] { r.Folder, r.Update }.OfType<string>().Select(RomfsListing.Recheck).ToList().Contains(true);
}
