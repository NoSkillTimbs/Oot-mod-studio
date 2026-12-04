using OotModStudio.Models;
using OotModStudio.Restbl;
using RestblCalculator.Core;

namespace OotModStudio.Workspace;

/// An extracted romfs of the game (the base game's, or an update's whole one), recognised by what is in it.
/// It is the user's dump: the app only ever reads it (<see cref="Refuse"/>).
/// <param name="Update">a partial update's romfs laid over <paramref name="Folder"/>: its files are the ones used</param>
public sealed record RomfsDump(string Folder, int Version, string? Update = null)
{
    const string Dictionaries = "Pack/ZsDic.pack.zs", Strings = "Shader/ExternalBinaryString.bfres.zs", Player = "Pack/Actor/Player_Adult.pack.zs";

    /// The game's folders the app reads: one missing is an unfinished copy.
    static readonly string[] Folders = ["System", "Pack", "Shader", "Model", "Tex", "RSDB", "Mals", "Event", "AS", "Phive", "Sound", "Voice"];

    /// "1.1.1", from the size table's file name.
    public string VersionName => GameData.VersionName(Version);

    /// The game's program (exefs), when the dump has it beside the romfs.
    public string? Exefs => Path.GetDirectoryName(Update ?? Folder) is { } parent && Path.Combine(parent, "exefs") is var e && Directory.Exists(e) ? e : null;

    static string In(string folder, string romfsPath) => Path.Combine(folder, romfsPath.Replace('/', Path.DirectorySeparatorChar));
    static bool Has(string folder, string romfsPath) => new FileInfo(In(folder, romfsPath)) is { Exists: true, Length: > 0 };

    /// The romfs at exactly this folder; null when it isn't the game's. A few looks at the disk.
    public static RomfsDump? At(string? folder) => At(folder, out _);

    /// <param name="problem">why not, in a short line; null when the folder doesn't look like a romfs at all</param>
    public static RomfsDump? At(string? folder, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(folder)) return null;
        try
        {
            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (!Directory.Exists(folder)) return null;
            if (!Has(folder, Dictionaries) && !Has(folder, Strings))
            {
                if (Folders.Any(f => Directory.Exists(Path.Combine(folder, f))))
                    problem = "This is a mod's romfs or part of one, not the game's. Choose the romfs of your own dump.";
                return null;
            }
            string actors = In(folder, "Pack/Actor");
            if (!Has(folder, Player) && Directory.Exists(actors) && Directory.EnumerateFiles(actors, "*.pack.zs").Any())
            { problem = "This is another game's romfs."; return null; }
            string? missing = Folders.FirstOrDefault(f => !Directory.Exists(Path.Combine(folder, f)))
                              ?? new[] { Dictionaries, Strings, Player }.FirstOrDefault(f => !Has(folder, f));
            int? version = missing != null ? null : TableVersion(folder);
            if (version != null) return new(folder, version.Value);
            problem = $"This romfs is incomplete: {missing ?? "System/Resource (the size table)"} is missing.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { problem = "This folder can't be read: " + e.Message; }
        return null;
    }

    internal static int? TableVersion(string folder)
    {
        string dir = In(folder, "System/Resource");
        return !Directory.Exists(dir) ? null
            : Directory.EnumerateFiles(dir, "ResourceSizeTable.Product.*.rsizetable.zs").Select(f => RestblGenerator.FileVersion(f)).Max();
    }

    /// The romfs for the folder a user picked: that folder, or the newest one up to three folders below it (a folder
    /// holding romfs, a title folder, a dump with its update in a second folder).
    /// <param name="problem">what is wrong with the folder, in a short line (null: found)</param>
    public static RomfsDump? Find(string? picked, out string? problem)
    {
        picked = picked?.Trim().Trim('"').Trim() ?? "";
        if (picked.Length == 0 || !Directory.Exists(picked)) { problem = $"There's no folder at {Short(picked)}."; return null; }
        if (At(picked, out problem) is { } here) return here;
        string? below = null;
        var found = Below(picked).Select(d => { var r = At(d, out var why); below ??= why; return r; }).OfType<RomfsDump>().MaxBy(r => r.Version);
        if (found != null) { problem = null; return found; }
        problem ??= below ?? "No game files here. Choose the romfs folder of your dump.";
        return null;
    }

    static string Short(string path) => path.Length == 0 ? "that path" : path.Length <= 80 ? path : "…" + path[^79..];

    static IEnumerable<string> Below(string folder) => Directory.EnumerateDirectories(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true })
        .Take(5_000).Where(d => Path.GetFileName(d).Equals("romfs", StringComparison.OrdinalIgnoreCase) || File.Exists(In(d, Dictionaries)));

    static readonly string[] UpdateFolders = ["updates", "update"];

    /// The other romfs folders of the dump <paramref name="romfs"/> is in: "base", "update", "updates/131072"…
    static List<string> Beside(string title)
    {
        static IEnumerable<string> In(string d) { try { return Directory.Exists(d) ? Directory.EnumerateDirectories(d) : []; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } }
        return In(title).Concat(UpdateFolders.SelectMany(u => In(Path.Combine(title, u)))).Select(d => Path.Combine(d, "romfs")).Where(Directory.Exists).ToList();
    }

    /// The folder the dump's base and updates are in, for a romfs in it; null for one that stands alone.
    static string? TitleOf(string romfs)
    {
        if (Path.GetDirectoryName(Path.GetDirectoryName(romfs)) is not { } up) return null;
        if (UpdateFolders.Contains(Path.GetFileName(up), StringComparer.OrdinalIgnoreCase)) up = Path.GetDirectoryName(up)!;
        return Path.GetPathRoot(up) == up ? null : up;
    }

    /// Every version of the game in the same dump (this one, its base, its updates), oldest first.
    public List<RomfsDump> Versions()
    {
        var all = new List<RomfsDump> { Update == null ? this : At(Folder)! };
        if (TitleOf(Folder) is not { } title) return all;
        var beside = Beside(title);
        all.AddRange(beside.Select(At).OfType<RomfsDump>().Where(r => all.All(a => a.Version != r.Version)).DistinctBy(r => r.Version).ToList());
        var top = all.MaxBy(r => r.Version)!;
        // an update that holds only the files it changes is laid over the newest whole one
        if (beside.Where(d => IsUpdateFolder(d) && At(d) == null).Select(d => (Folder: d, Version: TableVersion(d) ?? 0)).Where(u => u.Version > top.Version)
                  .OrderBy(u => u.Version).LastOrDefault() is { Folder: not null } part)
            all.Add(new(top.Folder, part.Version, part.Folder));
        return [.. all.OrderBy(r => r.Version)];
    }

    static bool IsUpdateFolder(string romfs) =>
        Path.GetDirectoryName(romfs) is { } d && (UpdateFolders.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                                                  || UpdateFolders.Contains(Path.GetFileName(Path.GetDirectoryName(d)), StringComparer.OrdinalIgnoreCase));

    /// The newest version of the game in the same dump: this one, or its update in a second folder.
    public RomfsDump Newest() => Versions()[^1] is var n && n.Version > Version ? n : this;

    /// The game's romfs <paramref name="path"/> is (or is in); null when it is in none.
    public static string? Holding(string path)
    {
        for (string? d = Path.GetFullPath(path); d != null; d = Path.GetDirectoryName(d))
            if (At(d) is { } r) return r.Folder;
            else if (IsUpdateFolder(d) && Path.GetFileName(d).Equals("romfs", StringComparison.OrdinalIgnoreCase) && TitleOf(d) is { } title
                     && Beside(title).Select(At).OfType<RomfsDump>().Any(b => PathsEqual.Same(b.Newest().Update ?? "", d))) return d;
        return null;
    }

    /// Says which files the dump has, with their sizes and times (reads the folder's list).
    public string FilesKey() => "romfs|" + string.Join('|', new[] { Folder, Update }.OfType<string>().Select(f => f.ToLowerInvariant() + "|" + RomfsListing.Of(f).Stamp));

    /// Throws when <paramref name="romfs"/> (where a mod's files are about to be written) is the game's own.
    public static void Refuse(string romfs)
    {
        if (Holding(romfs) is { } dump) throw new InvalidOperationException($"{dump} is your game dump, which is never changed. Choose a mod folder to write into.");
    }
}
