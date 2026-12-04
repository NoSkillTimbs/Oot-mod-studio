using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OotModStudio.Workspace;

namespace OotModStudio.Catalog;

/// Indexes worked out from a game dump, kept on disk like the catalog (%LOCALAPPDATA%\OotModStudio\dump-cache):
/// the actor index, the Files tab's game names, the characters' places. Each was rebuilt every session (0.4–7 s of
/// reading the dump, more on a hard disk). A kept index is for one dump file (path, size, time), one data folder and
/// one schema of its kind; when a new one is written, those of other dumps beyond the last <see cref="Kept"/> go.
public static class DumpCache
{
    /// Indexes of how many dumps are kept per kind (the one in use and the last other one).
    public const int Kept = 2;

    static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    sealed record Stored<T>(string Key, T Value);

    public static string DefaultFolder => Path.Combine(AppPaths.Local, "dump-cache");

    /// Tests point it somewhere else (null: <see cref="DefaultFolder"/>).
    internal static string? FolderForTests;

    internal static string CurrentFolder => Folder(null);

    static string Folder(string? folder) => folder ?? FolderForTests ?? DefaultFolder;

    /// What identifies a dump's indexes: the .nup's path, size and time, and the data folder (its dictionaries unpack
    /// the files). Null when there is no dump file.
    public static string? KeyFor(string? nupPath, string? dataRoot)
    {
        if (string.IsNullOrWhiteSpace(nupPath)) return null;
        var fi = new FileInfo(nupPath);
        if (!fi.Exists) return null;
        return $"{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|{dataRoot?.ToLowerInvariant()}";
    }

    /// The dump key of a Studio's settings (null: no dump). A romfs folder's says which files it has, with their sizes
    /// and times, so it may read the folder's list: not for the window's thread.
    public static string? KeyFor(Studio studio) => GameFiles.Of(studio.Config) switch
    {
        null => null,
        { Romfs: { } r } => $"{r.FilesKey()}|{studio.Config.DataRoot?.ToLowerInvariant()}",
        var nup => KeyFor(nup.Path, studio.Config.DataRoot),
    };

    static string FileOf(string kind, string key, int schema, string? folder) =>
        Path.Combine(Folder(folder), $"{kind}_{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key + "|v" + schema)))[..16].ToLowerInvariant()}.json");

    /// The kept index of <paramref name="kind"/> for this dump and schema; null when there is none (or it can't be read).
    public static T? Load<T>(string kind, string? key, int schema, string? folder = null) where T : class
    {
        if (key == null) return null;
        string file = FileOf(kind, key, schema, folder);
        try
        {
            if (!File.Exists(file)) return null;
            using var fs = File.OpenRead(file);
            var s = JsonSerializer.Deserialize<Stored<T>>(fs, Json);
            if (s == null || s.Key != key + "|v" + schema) return null;
            try { File.SetLastWriteTimeUtc(file, DateTime.UtcNow); } catch (IOException) { } catch (UnauthorizedAccessException) { }   // used: kept longest
            return s.Value;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    /// Keeps <paramref name="value"/> as the index of <paramref name="kind"/> for this dump (written beside, then
    /// moved over: never half a file), and deletes that kind's indexes of older dumps.
    public static void Save<T>(string kind, string? key, int schema, T value, string? folder = null)
    {
        if (key == null) return;
        string file = FileOf(kind, key, schema, folder);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string tmp = file + ".tmp";
            using (var fs = File.Create(tmp)) JsonSerializer.Serialize(fs, new Stored<T>(key + "|v" + schema, value), Json);
            File.Move(tmp, file, overwrite: true);
            Prune(kind, file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }   // used this session only
    }

    static void Prune(string kind, string inUse)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(inUse)!);
        var stale = dir.GetFiles(kind + "_*.json")
            .Where(f => !f.FullName.Equals(Path.GetFullPath(inUse), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc).Skip(Kept - 1)
            .Concat(dir.GetFiles(kind + "_*.json.tmp").Where(t => t.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1)));
        foreach (var f in stale) try { f.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
