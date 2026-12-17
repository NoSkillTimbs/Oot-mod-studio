using System.Text.Json;
using System.Text.RegularExpressions;
using OotModStudio.Workspace;

namespace OotModStudio.Mods;

/// Emulator updates, for the Switch emulators the studio installs into (the recomps' builds are followed in
/// RecompTargets / MainForm.RecompBuilds). An emulator update can change where mods are read from (its own
/// "load directory" setting) or switch mods off in its per-game add-on list; mods then sit where nothing reads them.
/// Read from the emulator's user folder only:
/// - its version: the "Version:" line its newest log starts with (written on every start);
/// - its load folder: qt-config.ini [Data%20Storage] load_directory (null when the default, &lt;user&gt;\load);
/// - the mods it switched off for this game: qt-config.ini [DisabledAddOns].
/// <see cref="Check"/> compares with what was seen last and says what changed and what it repairs: a moved load
/// folder moves the target (the install check then installs there); switched-off mods are only named, since the
/// emulator's settings are the user's.
public static class EmulatorUpdates
{
    /// The game's title id as the yuzu family writes it in its settings (decimal).
    public static readonly string TitleIdDecimal = Convert.ToUInt64(DeployTarget.TitleId, 16).ToString();

    /// What an emulator's user folder says now. <paramref name="SettingsRead"/>: its settings file was there and names
    /// the load folder the way the app knows; false, and what it says (a default load folder) is not to be trusted.
    public sealed record Facts(string? Version, string? LoadDirectory, IReadOnlyList<string> Disabled, bool SettingsRead = true);

    /// What was seen last for a target (by its path).
    public sealed record Seen(string? Version, string? LoadDirectory);

    /// What one check found: <paramref name="Updated"/> (old, new) on a version change; <paramref name="MoveTo"/> the
    /// target's new folder when the emulator reads mods elsewhere; <paramref name="SwitchedOff"/> installed mods the
    /// emulator switched off; <paramref name="Report"/> one line for the log (null when nothing to say).
    public sealed record Result((string? From, string To)? Updated, string? MoveTo, IReadOnlyList<string> SwitchedOff, string? Report);

    static readonly Regex VersionLine = new(@"Version:\s*(.+?)\s*$", RegexOptions.Compiled);

    public static Facts Read(string userFolder)
    {
        string? version = null;
        try
        {
            foreach (var dir in new[] { "log", "Logs" })
            {
                string d = Path.Combine(userFolder, dir);
                if (!Directory.Exists(d)) continue;
                var log = new DirectoryInfo(d).EnumerateFiles("*.*").Where(f => !f.Name.Contains(".old", StringComparison.OrdinalIgnoreCase)
                                                                               && (f.Extension is ".txt" or ".log"))
                                                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (log == null) continue;
                using var sr = new StreamReader(new FileStream(log.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                for (int i = 0; i < 200 && sr.ReadLine() is { } line; i++)
                    if (VersionLine.Match(line) is { Success: true } m) { version = m.Groups[1].Value; break; }
                if (version != null) break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        string? load = null; var disabled = new List<string>(); bool read = false;
        string ini = Path.Combine(userFolder, "config", "qt-config.ini");
        try
        {
            if (File.Exists(ini))
            {
                string section = ""; bool loadDefault = true; string? loadValue = null;
                var titleOf = new Dictionary<string, string>(); var names = new List<(string Entry, string Name)>();
                foreach (var raw in File.ReadLines(ini))
                {
                    string line = raw.Trim();
                    if (line.StartsWith('[')) { section = line; continue; }
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string key = line[..eq].Trim(), val = line[(eq + 1)..].Trim();
                    if (section == "[Data%20Storage]")
                    {
                        if (key is @"load_directory\default" or "load_directory") read = true;
                        if (key == @"load_directory\default") loadDefault = val == "true";
                        else if (key == "load_directory") loadValue = val;
                    }
                    else if (section == "[DisabledAddOns]")
                    {
                        var k = key.Split('\\');
                        if (k.Length == 2 && k[1] == "title_id") titleOf[k[0]] = val;
                        else if (k.Length == 4 && k[1] == "disabled" && k[3] == "d") names.Add((k[0], val));
                    }
                }
                if (!loadDefault && !string.IsNullOrWhiteSpace(loadValue)) load = Path.GetFullPath(loadValue.Replace('/', Path.DirectorySeparatorChar));
                disabled.AddRange(names.Where(n => titleOf.GetValueOrDefault(n.Entry) == TitleIdDecimal).Select(n => n.Name));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new Facts(version, load, disabled, read);
    }

    /// The user folder of an emulator target: two levels above a default load path (&lt;user&gt;\load\&lt;title&gt;),
    /// else the known emulator's folder in %APPDATA% (<paramref name="appData"/>); null for a recomp or unknown one.
    public static string? UserFolderOf(DeployTarget t, string? appData = null)
    {
        // by name: a Lichii target may be saved as a custom folder; a recomp's mods folder is never an emulator's
        if (RecompTargets.RecompOf(t) != null || EmulatorFor(t) is not { } emu) return null;
        string? title = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(t.Path));
        if (title != null && emu.Layout == TargetLayout.Eden && Path.GetFileName(title).Equals("load", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(title) is { } user && Directory.Exists(Path.Combine(user, "config")))
            return user;
        appData ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string known = Path.Combine(appData, emu.Folder);
        return Directory.Exists(known) ? known : null;
    }

    /// Compares <paramref name="now"/> with what <paramref name="seen"/> holds for the target and records it.
    /// <paramref name="installed"/>: the names of the mod folders the studio installs. <paramref name="userFolder"/>: the
    /// emulator's user folder the facts were read from. The target follows a moved load folder only when it was that
    /// emulator's mod folder: its default one (&lt;user&gt;\load\&lt;title&gt;) or the custom one seen last; a folder
    /// the user picked elsewhere is never moved.
    public static Result Check(DeployTarget t, Facts now, Dictionary<string, Seen> seen, IReadOnlyCollection<string> installed, string? userFolder = null)
    {
        string key = t.Path;
        seen.TryGetValue(key, out var before);
        // a settings file that is gone or has another layout doesn't say "default": the load folder seen last stays
        if (!now.SettingsRead && before?.LoadDirectory is { } last) now = now with { LoadDirectory = last };
        (string?, string)? updated = before != null && now.Version != null && before.Version != now.Version ? (before.Version, now.Version) : null;

        string? moveTo = null;
        if (EmulatorFor(t)?.Layout == TargetLayout.Eden)
        {
            string want = now.LoadDirectory is { } ld ? Path.Combine(ld, DeployTarget.TitleId) : null!;
            bool tracked = (userFolder != null && PathsEqual.Same(t.Path, Path.Combine(userFolder, "load", DeployTarget.TitleId)))
                           || (before?.LoadDirectory is { } was && PathsEqual.Same(t.Path, Path.Combine(was, DeployTarget.TitleId)));
            if (want != null && tracked && !PathsEqual.Same(want, t.Path)) moveTo = want;
        }
        var off = installed.Where(m => now.Disabled.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();

        var parts = new List<string>();
        if (moveTo != null) parts.Add($"it reads mods from {moveTo} now, so the mods are installed there (the old folder is left as it is)");
        else if (updated != null) parts.Add("mod folder unchanged");
        if (off.Count > 0) parts.Add($"it has {string.Join(", ", off)} switched off in its own add-on list (switch them on in {t.Name}: right-click the game > Properties)");
        string? report = null;
        if (updated is { } u) report = $"{t.Name} updated ({u.Item1 ?? "?"} → {u.Item2}): {string.Join("; ", parts)}.";
        else if (parts.Count > 0 && (moveTo != null || off.Count > 0)) report = $"{t.Name}: {string.Join("; ", parts)}.";

        seen[moveTo ?? key] = new Seen(now.Version ?? before?.Version, now.LoadDirectory);
        if (moveTo != null) seen.Remove(key);
        return new Result(updated, moveTo, off, report);
    }

    /// The known emulator a target is a folder of, by its name (its saved layout may be a custom folder's).
    internal static DeployTarget.Emulator? EmulatorFor(DeployTarget t) =>
        DeployTarget.EmulatorOf(t) ?? DeployTarget.KnownEmulators.FirstOrDefault(e => t.Name.Contains(e.Name, StringComparison.OrdinalIgnoreCase));

    public static string StoreFile => Path.Combine(InstallStateStore.RunFolderForTests ?? AppPaths.Local, "emulator-versions.json");

    public static Dictionary<string, Seen> LoadSeen(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, Seen>>(File.ReadAllText(file)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    public static void SaveSeen(string file, Dictionary<string, Seen> seen)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(seen));
    }
}
