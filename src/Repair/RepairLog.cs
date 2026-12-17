using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Repair;

/// Where self-repair keeps its own files: repairs.json (the list the user sees), known-good.json, targets-seen.json,
/// repair-backups\ and last-good\. Null switches every repair off: inside a test run unless the test gives a folder (so
/// no test touches the user's), and with OOTMS_NO_REPAIR=1 (the app then behaves as it did before self-repair).
public static class RepairPaths
{
    static readonly AsyncLocal<string?> Test = new();
    internal static string? FolderForTests { get => Test.Value; set => Test.Value = value; }

    public static string? Folder =>
        Environment.GetEnvironmentVariable("OOTMS_NO_REPAIR") == "1" ? null
        : FolderForTests ?? (StudioConfig.RunningUnderTests ? null : AppPaths.Local);

    internal static string? In(string name) => Folder is { } f ? Path.Combine(f, name) : null;
}

/// One thing an undo puts back. <paramref name="Kind"/>: "setting" (Where: a <see cref="StudioConfig"/> path setting),
/// "target" (an install target's folder, New back to Old), "file" (Where: the file, Old: its backup, New: the hash the
/// repair left), "install" (Where: the target folder whose re-installed mods are taken out), "known" (a remembered program).
public sealed record RepairUndo(string Kind, string Where, string? Old, string? New);

/// A repair that was made, or something that changed and needs the user (<see cref="NeedsYou"/>).
public sealed class RepairEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public DateTime Utc { get; set; } = DateTime.UtcNow;
    /// What it is about ("toolbox", "target:C:\…"): a report of a key replaces the key's earlier one.
    public string Key { get; set; } = "";
    /// What exactly was found: a repair undone, or a report dismissed, isn't made again for the same signature.
    public string Signature { get; set; } = "";
    public bool NeedsYou { get; set; }
    public string What { get; set; } = "";
    public string? Affects { get; set; }
    /// The one thing the user can do.
    public string? Do { get; set; }
    /// A button for it: "install", "turn-off:&lt;mod&gt;" (null: none).
    public string? Action { get; set; }
    public List<RepairUndo> Undo { get; set; } = [];
    public DateTime? UndoneUtc { get; set; }
    /// A report that no longer holds, or that the user closed.
    public DateTime? ClosedUtc { get; set; }
    public bool Dismissed { get; set; }

    [JsonIgnore] public bool Open => NeedsYou && ClosedUtc == null;
    [JsonIgnore] public bool CanUndo => !NeedsYou && UndoneUtc == null && Undo.Count > 0;

    /// The whole text: what changed, what it affects, what to do.
    public string Text() => string.Join(" ", new[] { What, Affects, Do }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// The list of repairs and open reports (repairs.json), shown in Settings › Updates and repairs.
public static class RepairLog
{
    const int Keep = 200;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly object Gate = new();

    /// Raised after the list changed, on the thread that changed it; the entry when one was added.
    public static event Action<RepairEntry?>? Changed;

    static string? FilePath => RepairPaths.In("repairs.json");

    public static List<RepairEntry> All() => FilePath is { } f ? Read(f).Value ?? [] : [];
    public static List<RepairEntry> Open() => [.. All().Where(e => e.Open)];

    static LibraryRead<List<RepairEntry>> Read(string f) => LibraryFile.Read(f, t => JsonSerializer.Deserialize<List<RepairEntry>>(t) ?? []);

    /// Changes the list under a lock shared by every copy of the app. <paramref name="change"/> says whether it did.
    static void Edit(Func<List<RepairEntry>, (bool Changed, RepairEntry? Added)> change)
    {
        if (FilePath is not { } file) return;
        (bool Changed, RepairEntry? Added) done;
        try
        {
            lock (Gate)
            using (LibraryList.Hold(file))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var read = Read(file);
                var list = read.Value ?? [];
                done = change(list);
                if (!done.Changed) return;
                // the oldest closed ones go first; an open report or a repair that can still be undone is kept longest
                if (list.Count > Keep)
                    foreach (var old in list.OrderBy(e => e.Open || e.CanUndo).ThenBy(e => e.Utc).Take(list.Count - Keep).ToList()) list.Remove(old);
                LibraryRead token = read.Unreadable && LibraryFile.ReplaceKept(read) is { } kept ? kept : read;
                LibraryFile.TrySave(token, JsonSerializer.Serialize(list, Json), out _);
            }
        }
        catch (IOException) { return; }   // another copy is saving: noticed again at the next check
        Changed?.Invoke(done.Added);
    }

    /// Notes a repair that was made; the key's open report, if any, is closed by it.
    public static void Repaired(string key, string signature, string what, params RepairUndo[] undo) => Edit(list =>
    {
        Close(list, key);
        var e = new RepairEntry { Key = key, Signature = signature, What = what, Undo = [.. undo] };
        list.Add(e);
        return (true, e);
    });

    /// Notes something the app can't repair. Said once: the same report again changes nothing, and one the user
    /// dismissed stays away until what it says changes.
    public static void Report(string key, string signature, string what, string? affects, string? doThis, string? action = null) => Edit(list =>
    {
        if (list.Any(x => x.NeedsYou && x.Key == key && x.Signature == signature && (x.Open || x.Dismissed))) return (false, null);
        Close(list, key);
        var e = new RepairEntry { Key = key, Signature = signature, NeedsYou = true, What = what, Affects = affects, Do = doThis, Action = action };
        list.Add(e);
        return (true, e);
    });

    static bool Close(List<RepairEntry> list, string key)
    {
        bool any = false;
        foreach (var x in list.Where(x => x.Open && x.Key == key)) { x.ClosedUtc = DateTime.UtcNow; any = true; }
        return any;
    }

    /// What was reported for <paramref name="key"/> no longer holds.
    public static void Solved(string key)
    {
        if (FilePath is { } f && File.Exists(f) && All().Any(x => x.Open && x.Key == key)) Edit(list => (Close(list, key), null));
    }

    /// The user closed a report.
    public static void Dismiss(string id) => Edit(list =>
    {
        if (list.FirstOrDefault(x => x.Id == id) is not { Open: true } e) return (false, null);
        e.Dismissed = true; e.ClosedUtc = DateTime.UtcNow;
        return (true, null);
    });

    /// The user undid this very repair: it isn't made again.
    public static bool WasUndone(string key, string signature) => All().Any(e => e.Key == key && e.Signature == signature && e.UndoneUtc != null);

    // ------------------------------------------------------------------ undo

    /// The settings a repair may change (and an undo puts back).
    internal static readonly string[] Settings = [nameof(StudioConfig.ToolboxExe), nameof(StudioConfig.RestblTool), nameof(StudioConfig.DataRoot),
                                                  nameof(StudioConfig.BlenderExe), nameof(StudioConfig.GameNup), nameof(StudioConfig.GameRomfs)];

    internal static string? Setting(StudioConfig cfg, string name) => (string?)typeof(StudioConfig).GetProperty(name)!.GetValue(cfg);
    internal static void Set(StudioConfig cfg, string name, string? value) => typeof(StudioConfig).GetProperty(name)!.SetValue(cfg, value);

    /// Puts back what a repair changed. Nothing is touched when any part of it has changed since (the user chose
    /// something else): <paramref name="said"/> says so. Saves the settings.
    public static bool Undo(string id, StudioConfig cfg, out string said)
    {
        var e = All().FirstOrDefault(x => x.Id == id);
        if (e is not { CanUndo: true }) { said = "That repair can't be undone any more."; return false; }
        try
        {
            foreach (var u in e.Undo)
                if (Blocked(u, cfg) is { } why) { said = why; return false; }
            foreach (var u in e.Undo) PutBack(u, cfg);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { said = "Couldn't undo it: " + x.Message; return false; }
        cfg.Save();
        Edit(list =>
        {
            if (list.FirstOrDefault(x => x.Id == id) is not { } mine) return (false, null);
            mine.UndoneUtc = DateTime.UtcNow;
            return (true, null);
        });
        said = "Undone: " + e.What;
        return true;
    }

    static string? Blocked(RepairUndo u, StudioConfig cfg) => u.Kind switch
    {
        "setting" when !Settings.Contains(u.Where) => "That setting isn't known to this version of the app.",
        "setting" when !PathsEqual.Same(Setting(cfg, u.Where), u.New) => "You have chosen another path since, so nothing was changed.",
        "target" when Target(cfg, u.New) == null => "That install target has changed since, so nothing was changed.",
        "target" when Target(cfg, u.Old) != null => "The old folder is an install target of its own now, so nothing was changed.",
        "file" when !File.Exists(u.Old) => $"The backup {u.Old} isn't there any more.",
        "file" when !File.Exists(u.Where) || HashOf(u.Where) != u.New => $"{Path.GetFileName(u.Where)} has changed since, so nothing was changed. Its backup is {u.Old}.",
        "install" when Target(cfg, u.Where) == null => "That install target has changed since, so nothing was changed.",
        "install" when Deployer.RunningEmulators([Target(cfg, u.Where)!]).Count > 0 => "Close the game first.",
        _ => null,
    };

    static void PutBack(RepairUndo u, StudioConfig cfg)
    {
        switch (u.Kind)
        {
            case "setting": Set(cfg, u.Where, u.Old); break;
            case "target": Target(cfg, u.New)!.Path = u.Old!; break;
            case "file": File.Copy(u.Old!, u.Where, overwrite: true); break;
            case "known": KnownGood.Set(u.Where, u.Old == null ? null : new KnownGood.Item(u.Old, null, null)); break;
            case "install": Deployer.TakeOut(Target(cfg, u.Where)!); TargetRepair.Remember([Target(cfg, u.Where)!]); break;
        }
    }

    static DeployTarget? Target(StudioConfig cfg, string? path) => path == null ? null : cfg.Targets.FirstOrDefault(t => PathsEqual.Same(t.Path, path));

    // ------------------------------------------------------------------ backups

    internal static string HashOf(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    /// A copy of another program's file before the app changes it: repair-backups\&lt;time&gt;\&lt;name&gt;. Null: repairs
    /// are off. Throws IOException when it can't be copied, and the change must then not be made.
    internal static string? Backup(string file)
    {
        if (RepairPaths.In("repair-backups") is not { } root) return null;
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"), dir = Path.Combine(root, stamp);
        for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(root, $"{stamp}-{i}");
        Directory.CreateDirectory(dir);
        string to = Path.Combine(dir, Path.GetFileName(file));
        File.Copy(file, to);
        return to;
    }
}

/// The last place, version and fingerprint at which each program and data file worked (known-good.json).
public static class KnownGood
{
    public sealed record Item(string Path, string? Version, string? Stamp, DateTime? SearchedUtc = null);

    static readonly object Gate = new();
    static string? FilePath => RepairPaths.In("known-good.json");

    public static Item? Get(string key) => FilePath is { } f ? SmallJson.Load<Dictionary<string, Item>>(f)?.GetValueOrDefault(key) : null;

    /// Keeps it (null: forgets it). Written only when it differs.
    public static void Set(string key, Item? item)
    {
        if (FilePath is not { } f) return;
        lock (Gate)
        {
            var all = SmallJson.Load<Dictionary<string, Item>>(f) ?? [];
            if (Equals(all.GetValueOrDefault(key), item)) return;
            if (item == null) all.Remove(key); else all[key] = item;
            SmallJson.Save(f, all);
        }
    }

    /// Size and time: cheap, and different after any update.
    public static string? StampOf(string? file)
    {
        try { return file != null && new FileInfo(file) is { Exists: true } i ? $"{i.Length}|{i.LastWriteTimeUtc.Ticks}" : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// A program's own version ("4.5.1"), or null.
    public static string? VersionOf(string? exe)
    {
        try { return exe != null && File.Exists(exe) && System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion is { Length: > 0 } v ? v : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// Small files that only remember things: one that can't be read counts as empty, and a failed save is done without.
static class SmallJson
{
    public static T? Load<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static void Save<T>(string file, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string tmp = $"{file}.{Guid.NewGuid().ToString("N")[..6]}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
