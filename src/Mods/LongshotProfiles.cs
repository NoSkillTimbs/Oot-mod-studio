using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OotModStudio.Mods;

/// Longshot 4 (Longshot Launcher 2). The game no longer reads a mods folder in its build: each profile has its own,
/// %LOCALAPPDATA%\Longshot\data\profiles\&lt;profile&gt;\mods, and the profile's profile.json "mods" lists them in load order
/// (later wins), each {"id": "local/&lt;folder&gt;", "on": …, "path": "mods/&lt;folder&gt;"}; a folder copied in without an
/// entry starts off. The profile's "version" names the build it plays (data\versions\&lt;id&gt;\builds\default, whose
/// longshot_version.txt says "version=v4.1.0"). Longshot 4 also builds the profile's mods' ExeFS patches into the game
/// itself (after the player accepts them in the launcher), so the studio's rebuild with baked patches is not needed.
/// A profile is a Custom target named "Longshot" whose path is its mods folder, so RecompTargets treats it as a
/// Longshot build: the newer version wins over an old 3.x build folder and the saved target follows it.
public static class LongshotProfiles
{
    /// The data folder of an installed (not portable) launcher 2.
    static string DataOf(string local) => Path.Combine(local, "Longshot", "data");

    /// Each profile with a profile.json, as a target.
    public static List<DeployTarget> Targets(string? local = null)
    {
        local ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var res = new List<DeployTarget>();
        string profiles = Path.Combine(DataOf(local), "profiles");
        try
        {
            if (!Directory.Exists(profiles)) return res;
            foreach (var dir in Directory.EnumerateDirectories(profiles).Order(StringComparer.OrdinalIgnoreCase))
                if (File.Exists(Path.Combine(dir, "profile.json")))
                    res.Add(new DeployTarget { Name = "Longshot", Layout = TargetLayout.Custom, Path = Path.Combine(dir, "mods"), Enabled = false, AutoAdded = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return res;
    }

    /// Whether a target is a Longshot 4 profile's mods folder.
    public static bool IsProfile(DeployTarget t) => IsProfileFolder(RecompTargets.BuildOf(t));

    internal static bool IsProfileFolder(string dir) =>
        File.Exists(Path.Combine(dir, "profile.json")) &&
        Path.GetFileName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dir)) ?? "").Equals("profiles", StringComparison.OrdinalIgnoreCase);

    /// The build a profile plays (versions\&lt;id&gt;\builds\default), when its profile.json names one that is there.
    public static string? BuildOfProfile(string profileDir)
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(Path.Combine(profileDir, "profile.json")));
            if (root?["version"]?.GetValueKind() != JsonValueKind.String) return null;
            string data = Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(profileDir))!)!;
            string build = Path.Combine(data, "versions", (string)root["version"]!, "builds", "default");
            return Directory.Exists(build) ? build : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    /// What <see cref="SyncList"/> did. <paramref name="Backup"/>: the copy of profile.json made before it was changed.
    public sealed record Sync(bool Changed, string? Note, string? Backup = null);

    /// The folders a profile.json lists (switched on or off), by name; null when it can't be read or its list isn't one
    /// the app knows.
    internal static HashSet<string>? Listed(string profileJson)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(profileJson)) is not JsonObject root || root["mods"] is not (null or JsonArray)) return null;
            return (root["mods"] as JsonArray ?? []).OfType<JsonObject>().Where(o => o["id"]?.GetValueKind() == JsonValueKind.String)
                .Select(o => (string)o["id"]!).Where(id => id.StartsWith("local/", StringComparison.Ordinal)).Select(id => id["local/".Length..]).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    /// Puts the studio's folders in the profile's list: each of <paramref name="ours"/> (in this order, the "~" ones
    /// last) listed and on, after every mod that is not the studio's; <paramref name="removed"/> (folders the studio took
    /// out) leave the list. Other entries, their order and switches and every other key are kept. Nothing is written
    /// while the game or launcher runs from the profile (its .longshot.pid is a live process), or when "mods" isn't a list.
    /// <paramref name="switchOn"/> false: an entry that is off stays off (a repair, not an install).
    public static Sync SyncList(DeployTarget t, IReadOnlyList<string> ours, IReadOnlyCollection<string> removed, Func<int, bool>? pidAlive = null, bool switchOn = true)
    {
        string dir = RecompTargets.BuildOf(t), file = Path.Combine(dir, "profile.json");
        pidAlive ??= Alive;
        try
        {
            if (File.Exists(Path.Combine(dir, ".longshot.pid")) && int.TryParse(File.ReadAllText(Path.Combine(dir, ".longshot.pid")).Trim(), out int pid) && pidAlive(pid))
                return new Sync(false, "Longshot is running, so its mod list is set up at the next install after it closes.");
            string text = File.ReadAllText(file);
            if (JsonNode.Parse(text) is not JsonObject root) return new Sync(false, "Longshot's profile.json isn't a JSON object, so its mod list was left as it is.");
            // a Longshot update that keeps its list another way: writing ours over it would lose the player's
            if (root["mods"] is not (null or JsonArray)) return new Sync(false, "Longshot's profile.json keeps its mod list in a way this version of the app doesn't know, so it was left as it is. Switch the mods on in the Longshot launcher.");
            var list = root["mods"] as JsonArray ?? [];
            static string Id(string folder) => "local/" + folder;
            var ourIds = new HashSet<string>(ours.Select(Id), StringComparer.Ordinal);
            var gone = new HashSet<string>(removed.Select(Id), StringComparer.Ordinal);
            var kept = new List<JsonNode>(); var mine = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            var switchedOn = new List<string>();
            foreach (var n in list)
            {
                if (n is not JsonObject o || o["id"]?.GetValueKind() != JsonValueKind.String) { if (n != null) kept.Add(n.DeepClone()); continue; }
                string id = (string)o["id"]!;
                if (gone.Contains(id) && !ourIds.Contains(id)) continue;
                if (ourIds.Contains(id)) { if (!mine.ContainsKey(id)) mine[id] = (JsonObject)o.DeepClone(); continue; }
                kept.Add(o.DeepClone());
            }
            var res = new JsonArray();
            foreach (var n in kept) res.Add(n);
            foreach (var f in ours.OrderBy(f => f.StartsWith('~') ? 1 : 0))   // stable: the "~" folders last, in the order given
            {
                string id = Id(f);
                if (mine.TryGetValue(id, out var o))
                {
                    if (switchOn && o["on"]?.GetValueKind() == JsonValueKind.False) { o["on"] = true; switchedOn.Add(f); }
                    res.Add(o);
                }
                else res.Add(new JsonObject { ["id"] = id, ["on"] = true, ["path"] = "mods/" + f });
            }
            var opts = new JsonSerializerOptions { WriteIndented = true };
            if (JsonNode.DeepEquals(list, res)) return new Sync(false, null);
            string? backup = Repair.RepairLog.Backup(file);
            root["mods"] = res;
            string tmp = file + ".oot-mod-studio.tmp";
            File.WriteAllText(tmp, root.ToJsonString(opts));
            File.Move(tmp, file, overwrite: true);
            string note = "Longshot's mod list: the studio's mods are on, its merged folders load last";
            if (switchedOn.Count > 0) note += $"; switched on {string.Join(", ", switchedOn)}";
            return new Sync(true, note + ".", backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new Sync(false, $"Longshot's mod list ({file}) couldn't be set up: {e.Message}");
        }
    }

    static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited && p.ProcessName.StartsWith("longshot", StringComparison.OrdinalIgnoreCase); }   // a pid left behind may be another program's now
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
}
