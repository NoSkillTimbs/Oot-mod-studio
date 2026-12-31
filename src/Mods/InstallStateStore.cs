using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OotModStudio.Workspace;

namespace OotModStudio.Mods;

/// What the last install check found waiting ("3 files to copy to Eden"), kept on disk with the key of what it was
/// worked out from (the mods that are on, their files' sizes and times, the game files). At the next start the
/// install pill shows it at once when the key still matches, and the check itself runs later, when the window is
/// idle (it took 1–5 s with two mods on, up to minutes with many, at every start).
public static class InstallStateStore
{
    sealed record Stored(string Key, List<string> Waiting, DateTime Utc);

    /// Tests point it somewhere else (null: <see cref="RunFolderForTests"/>, else %LOCALAPPDATA%\OotModStudio).
    internal static string? FolderForTests;

    /// The test run's own folder (OotModStudio.Tests' module initializer sets it before any test runs), so a test
    /// that installs or checks a temp library never writes install-state_*.json into the user's profile, even after
    /// a test that set <see cref="FolderForTests"/> has put it back to null.
    internal static string? RunFolderForTests;

    static string FileFor(string library)
    {
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(library).ToLowerInvariant())))[..16].ToLowerInvariant();
        return Path.Combine(FolderForTests ?? RunFolderForTests ?? AppPaths.Local, $"install-state_{name}.json");
    }

    /// Keeps what is waiting for the library at <paramref name="library"/>, found from <paramref name="key"/>.
    public static void Save(string? library, string key, IReadOnlyList<string> waiting)
    {
        if (string.IsNullOrWhiteSpace(library)) return;
        try
        {
            string file = FileFor(library);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(new Stored(key, [.. waiting], DateTime.UtcNow)));
            File.Move(file + ".tmp", file, overwrite: true);
            // a library not checked for two months (moved, or gone): its state is worked out again if it comes back
            foreach (var old in Directory.EnumerateFiles(Path.GetDirectoryName(file)!, "install-state_*.json").Where(f => DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(60)).ToList()) File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    /// What was waiting when the library was last checked, if it was checked with exactly <paramref name="key"/>; null
    /// otherwise (the check has to run before anything is said).
    public static List<string>? Load(string? library, string key)
    {
        if (string.IsNullOrWhiteSpace(library)) return null;
        try
        {
            string file = FileFor(library);
            if (!File.Exists(file)) return null;
            var s = JsonSerializer.Deserialize<Stored>(File.ReadAllText(file));
            return s != null && s.Key == key ? s.Waiting : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }
}
