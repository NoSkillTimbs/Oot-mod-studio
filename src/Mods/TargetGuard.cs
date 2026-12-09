using System.Text.Json;
using OotModStudio.Workspace;

namespace OotModStudio.Mods;

/// Inside a test run, nothing is ever installed into a real emulator or recomp folder (2026-11-18: a window test's
/// install wrote junk mods into the owner's Lichii, Eden and Ryujinx folders, rewrote their records and removed their
/// size tables). Every write to a target asks <see cref="Check(string, string)"/> first; outside tests it does nothing.
/// The installers don't ask by hand: they write through <see cref="TargetWriter"/>, which asks (GUARD-B1: the other
/// games' install and the recomps' code-patch rebuild used to skip the guard).
public static class TargetGuard
{
    static bool UnderTests => StudioConfig.RunningUnderTests;

    /// Tests point the guard at a stand-in for %APPDATA% (a temp folder with fake lichii/eden/Ryujinx folders), so
    /// checking "nothing was written" never depends on the user's real folders, which another install may be changing.
    /// It follows the test's own flow of control (AsyncLocal): a job the test starts on a pool thread, a Task.Run or a
    /// window on a thread of its own is checked against the same stand-in, and tests running at the same time keep the
    /// real check. It was [ThreadStatic] (GUARD-B1): an install through a job fell back to the real %APPDATA%, so a
    /// test that set the stand-in and installed through a job didn't test what it meant to.
    internal static string? AppDataForTests
    {
        get => StandIn.Value;
        set => StandIn.Value = value;
    }
    static readonly AsyncLocal<string?> StandIn = new();

    /// The other games' emulators and loaders that keep their mods in %APPDATA% (TargetAutoscan.QuickModes): refused
    /// by name like the Switch emulators, so a stand-in %APPDATA% in temp covers them too.
    static readonly string[] OtherGames = ["Citra", "Azahar", "Lime3DS", "Lime3DS-Mainline", "modloader64-gui"];

    /// Throws when this run is a test and <paramref name="target"/> is not a throwaway folder: under %APPDATA%\lichii,
    /// \eden or \Ryujinx, inside a recomp build the app knows of (its kept look, this run's look), or anywhere outside the
    /// temp folder and the test's own output folder.
    public static void Check(DeployTarget target) => Check(target.Path, target.Name);

    /// As <see cref="Check(DeployTarget)"/>, for any folder something is about to be written into
    /// (<paramref name="name"/>: what it is, for the message).
    public static void Check(string path, string name)
    {
        if (!UnderTests) return;
        if (Refusal(path) is { } why)
            throw new InvalidOperationException($"Refused to install into '{path}' ({name}) during a test run: {why}. Tests install into temp folders only.");
    }

    /// Why a test may not write to <paramref name="path"/>, or null when it may.
    internal static string? Refusal(string path)
    {
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return "the path can't be read"; }
        string appData = AppDataForTests ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var emu in DeployTarget.KnownEmulators.Select(e => e.Folder).Concat(OtherGames))
            if (Under(full, Path.Combine(appData, emu))) return $"it is the real {emu} folder";
        foreach (var build in RecompBuilds())
            if (Under(full, build)) return $"it is inside a recomp build ({build})";
        if (Under(full, Path.GetTempPath()) || Under(full, AppContext.BaseDirectory)) return null;
        return "it is outside the temp folder";
    }

    static bool Under(string full, string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return false;
        string r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return full.Equals(r, StringComparison.OrdinalIgnoreCase) || full.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// The recomp builds the app has found: its kept scan (%LOCALAPPDATA%\OotModStudio\installs-found.json, and the
    /// recomps.json it took over; read only) and the look of this run. A target is &lt;build&gt;\mods, so the build
    /// folder is what is refused.
    static IEnumerable<string> RecompBuilds()
    {
        var res = new List<string>();
        foreach (var (file, list) in new[] { (Path.Combine(AppPaths.Local, TargetAutoscan.StoreName), "Recomps"), (Path.Combine(AppPaths.Local, "recomps.json"), "Found") })
        {
            try
            {
                if (!File.Exists(file)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(list, out var found) && found.ValueKind == JsonValueKind.Array)
                    foreach (var r in found.EnumerateArray())
                        if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("Path", out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } s) res.Add(BuildOf(s));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
        foreach (var t in RecompTargets.Cached ?? []) res.Add(BuildOf(t.Path));
        return res.Where(b => !Under(b, Path.GetTempPath()));   // a test's own fake recomp lives in temp
    }

    static string BuildOf(string path)
    {
        string p = Path.TrimEndingDirectorySeparator(path);
        return Path.GetFileName(p).Equals("mods", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(p) ?? p : p;
    }
}
