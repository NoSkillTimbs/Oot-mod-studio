using System.IO.Hashing;
using System.Text;
using System.Text.Json;
using OotModStudio.Catalog;
using OotModStudio.Mods;

namespace OotModStudio.Gameplay;

/// A running program that may be the game: only ones whose name is a known emulator's or recomp's, with a visible window.
public sealed record GameProcess(int Pid, string Name, string? ExePath, DateTime Started, nint Window, long Area);

/// One of the app's mods in the running game that has its own Link: what its pictures belong to, and its Link models.
public sealed record LinkMod(PictureInstance Instance, IReadOnlyList<string> Files, string Romfs);

/// Finds those programs (the real one: SystemGameProcesses; tests give their own).
public interface IGameProcesses
{
    IReadOnlyList<GameProcess> Find(IReadOnlySet<string> names);
}

/// What the watcher knows about the running game. <see cref="Instance"/> is set only when it is certain that Link on
/// screen is one of the app's mods; else <see cref="Unsure"/> says why and no picture is kept.
public sealed record GameState(int Pid, string GameName, nint Window, DeployTarget? Target, bool Loaded,
    IReadOnlyList<string> Mods, bool PlayerIsOurs, PictureInstance? Instance, string? ModelFile, string? ModRomfs, string? Unsure)
{
    /// Every Link model of that mod (<see cref="ModelFile"/> is one of them).
    public IReadOnlyList<string> ModelFiles { get; init; } = [];
    /// The mods whose Link may be on screen. With several, only the skeleton that is followed tells which one it is.
    public IReadOnlyList<LinkMod> LinkMods { get; init; } = [];
    /// The mod has both an adult and a child model. With only one, the game may be showing Link at the other age, so
    /// being installed doesn't say that the mod's model is on screen.
    public bool BothAges => Has("Adult") && Has("Child");
    bool Has(string age) => ModelFiles.Any(f => Path.GetFileName(f).Contains(age, StringComparison.OrdinalIgnoreCase));
}

/// Which game is running, where it was installed to, and which mods are there. It only reads files.
public sealed class GameWatcher(IGameProcesses processes, Func<IReadOnlyList<DeployTarget>> targets)
{
    readonly object _gate = new();
    readonly Dictionary<string, (long Length, long Ticks, string Hash)> _hashes = new(StringComparer.OrdinalIgnoreCase);
    (int Pid, string? Models) _pinned;
    (int Pid, long Read, bool? Loaded) _log;
    GameState? _last;

    public event Action<GameState>? Started;
    public event Action<GameState>? Stopped;

    public static readonly IReadOnlySet<string> KnownNames = DeployTarget.KnownEmulators.SelectMany(e => e.Processes)
        .Concat(RecompTargets.Known.SelectMany(r => r.Processes)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// Forgets what was seen (inspection mode turned off).
    public void Reset() { lock (_gate) { _last = null; _pinned = default; _log = default; } }

    public GameState? Look()
    {
        GameState? now, before;
        lock (_gate)
        {
            before = _last;
            now = _last = Read();
        }
        if (before != null && before.Pid != now?.Pid) Stopped?.Invoke(before);
        if (now != null && before?.Pid != now.Pid) Started?.Invoke(now);
        return now;
    }

    GameState? Read()
    {
        var found = processes.Find(KnownNames).Where(p => KnownNames.Contains(p.Name) && p.Window != 0).ToList();
        // a recomp's launcher stays open beside its game
        found.RemoveAll(p => found.Any(g => g.Name.Equals(p.Name + "-game", StringComparison.OrdinalIgnoreCase)));
        if (found.Count == 0) return null;
        var game = found.OrderByDescending(p => p.Area).First();
        var target = TargetOf(game, targets());
        string name = target?.Name ?? game.Name;
        GameState Plain(string? why, bool loaded = true) => new(game.Pid, name, game.Window, target, loaded, [], false, null, null, null, why);

        if (target != null && (target.Layout == TargetLayout.Eden || EmulatorFor(target)?.Layout == TargetLayout.Eden) && LoadedByLog(game, target) == false) return Plain("Ocarina of Time isn't running in it yet.", loaded: false);
        if (found.Count > 1) return Plain("More than one game is open.");
        if (target == null) return Plain("This game isn't one of the places mods are installed to.");

        var manifest = ReadManifest(target.Path);
        var mods = manifest.Where(f => f is not (Deployer.MergedFolder or Deployer.RestblFolder)).ToList();
        var ours = new List<(string Mod, List<string> Files)>();
        bool others = false;
        foreach (var dir in Folders(target.Path))
        {
            var files = PlayerModels(dir);
            if (files.Count == 0) continue;
            string folder = Path.GetFileName(dir);
            if (mods.Contains(folder, StringComparer.OrdinalIgnoreCase)) ours.Add((folder, files)); else others = true;
        }
        GameState With(string? why, PictureInstance? instance = null, string? file = null, string? romfs = null) =>
            new(game.Pid, name, game.Window, target, true, mods, ours.Count > 0, instance, file, romfs, why);

        if (ours.Count == 0) return With(others ? "Another mod there changes Link." : "Link here is the game's own model.");
        // a mod the app didn't install isn't looked into, so it can't be told apart from ours
        if (others) return With("More than one mod there changes Link.");
        // the game keeps what it read when it started
        if (ours.SelectMany(o => o.Files).Any(f => Newest(f) > game.Started.ToUniversalTime())) return With("The model was installed after the game started. Restart the game.");
        string library = Manifest(target.Path)?.Library ?? "";
        var links = ours.Select(o =>
        {
            var all = new XxHash64();
            foreach (var f in o.Files) all.Append(Encoding.UTF8.GetBytes(Path.GetFileName(f) + ":" + HashOf(f) + ";"));
            string hash = Convert.ToHexString(all.GetCurrentHash()).ToLowerInvariant();
            return new LinkMod(new((library + "|" + o.Mod).ToLowerInvariant(), o.Mod, hash, target.Name, target.Path), o.Files, Path.Combine(target.Path, o.Mod, "romfs"));
        }).ToList();
        string seen = string.Join("|", links.Select(l => l.Instance.ModelName + "|" + l.Instance.ModelHash));
        if (_pinned.Pid != game.Pid) _pinned = (game.Pid, seen);
        else if (_pinned.Models != seen) return With("The mods changed while the game was running. Restart the game.");
        if (links.Count > 1) return With("More than one mod there changes Link.") with { ModelFiles = links.SelectMany(l => l.Files).ToList(), LinkMods = links };
        // the adult model first: it is the one shown beside the picture
        string shown = links[0].Files.OrderByDescending(f => Path.GetFileName(f).Contains("Adult", StringComparison.OrdinalIgnoreCase)).First();
        return With(null, links[0].Instance, shown, links[0].Romfs) with { ModelFiles = links[0].Files, LinkMods = links };
    }

    static DateTime Newest(string file)
    {
        var f = new FileInfo(file);
        return f.CreationTimeUtc > f.LastWriteTimeUtc ? f.CreationTimeUtc : f.LastWriteTimeUtc;
    }

    string HashOf(string file)
    {
        var f = new FileInfo(file);
        if (_hashes.TryGetValue(file, out var had) && had.Length == f.Length && had.Ticks == f.LastWriteTimeUtc.Ticks) return had.Hash;
        var h = new XxHash64();
        using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) h.Append(s);
        string hash = Convert.ToHexString(h.GetCurrentHash());
        _hashes[file] = (f.Length, f.LastWriteTimeUtc.Ticks, hash);
        return hash;
    }

    static IEnumerable<string> Folders(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// The files in a mod folder that are Link's own model (not his animations).
    static List<string> PlayerModels(string modFolder)
    {
        try
        {
            string model = Path.Combine(modFolder, "romfs", "Model");
            if (!Directory.Exists(model)) return [];
            return Directory.GetFiles(model, "*.bfres*")
                .Where(f => Path.GetFileName(f) is var n && n.StartsWith("Player_", StringComparison.Ordinal) && LinkModels.IsLinkFile(n)
                            && !n.Contains("_Animation", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    static Deployer.Manifest? Manifest(string targetPath)
    {
        try
        {
            string file = Path.Combine(targetPath, ".ootmodstudio.json");
            return File.Exists(file) ? JsonSerializer.Deserialize<Deployer.Manifest>(File.ReadAllText(file)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    static List<string> ReadManifest(string targetPath) => Manifest(targetPath)?.Folders ?? [];

    static bool Same(string a, string b) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// The emulator whose folder a target is, by its path (&lt;emulator&gt;\load\&lt;title&gt;) or its name, whatever its Layout
    /// says: one set up by hand may say Custom. Installing still goes by the Layout; this is only for watching. A
    /// recomp's folder is no emulator's.
    static DeployTarget.Emulator? EmulatorFor(DeployTarget t)
    {
        if (t.Layout == TargetLayout.Custom && RecompTargets.ProcessesFor(t).Length > 0) return null;
        var parts = Path.TrimEndingDirectorySeparator(t.Path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        int title = Array.FindLastIndex(parts, p => p.Equals(DeployTarget.TitleId, StringComparison.OrdinalIgnoreCase));
        string? Up(int n) => title >= n ? parts[title - n] : null;
        string? folder = string.Equals(Up(1), "load", StringComparison.OrdinalIgnoreCase) ? Up(2)
            : string.Equals(Up(1), "contents", StringComparison.OrdinalIgnoreCase) && string.Equals(Up(2), "mods", StringComparison.OrdinalIgnoreCase) ? Up(3) : null;
        return DeployTarget.KnownEmulators.FirstOrDefault(e => e.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase))
               ?? DeployTarget.KnownEmulators.FirstOrDefault(e => t.Name.Contains(e.Name, StringComparison.OrdinalIgnoreCase));
    }

    /// The install place this program plays from; null when that isn't certain.
    static DeployTarget? TargetOf(GameProcess game, IReadOnlyList<DeployTarget> all)
    {
        var mine = all.Where(t => (EmulatorFor(t)?.Processes ?? t.ProcessNames).Contains(game.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        string? exeDir = Path.GetDirectoryName(game.ExePath);
        if (RecompTargets.Known.Any(r => r.Processes.Contains(game.Name, StringComparer.OrdinalIgnoreCase)))
        {
            if (exeDir == null) return mine.Count == 1 ? mine[0] : null;
            if (Path.GetFileName(exeDir).Equals("bin", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(exeDir) is { } up && File.Exists(Path.Combine(up, "image.bin"))) exeDir = up;
            var here = mine.Where(t =>
            {
                string build = RecompTargets.BuildOf(t);
                if (LongshotProfiles.IsProfileFolder(build)) build = LongshotProfiles.BuildOfProfile(build) ?? build;
                return Same(build, exeDir);
            }).ToList();
            return here.Count == 1 ? here[0] : null;
        }
        if (exeDir != null)
        {
            bool Beside(DeployTarget t) => t.Path.StartsWith(Path.TrimEndingDirectorySeparator(exeDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            var portable = mine.Where(Beside).ToList();
            if (portable.Count == 1) return portable[0];
            // a portable copy that isn't set up here: not the installed one's folder
            if (Directory.Exists(Path.Combine(exeDir, "user")) || Directory.Exists(Path.Combine(exeDir, "portable"))) return null;
            mine = mine.Where(t => !t.Name.Contains("(portable)", StringComparison.OrdinalIgnoreCase)).ToList();
        }
        return mine.Count == 1 ? mine[0] : null;
    }

    /// Lines of an emulator's log that say which game it started.
    static readonly string[] Boot = ["Load: Loading ", "BootGame: Booting game: ", "Applied RomFS patches (LayeredFS) for title "];

    /// Whether the emulator's log says Ocarina of Time was the last game started; null when there is no log to ask.
    bool? LoadedByLog(GameProcess game, DeployTarget target)
    {
        // <user folder>\load\<title id> -> <user folder>\log\eden_log.txt
        if (Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(target.Path))) is not { } user) return null;
        string file = Path.Combine(user, "log", "eden_log.txt");
        try
        {
            if (!File.Exists(file)) return null;
            if (File.GetLastWriteTimeUtc(file) < game.Started.ToUniversalTime()) return false;
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (_log.Pid != game.Pid || _log.Read > s.Length) _log = (game.Pid, 0, null);
            s.Position = _log.Read;
            using var r = new StreamReader(s);
            bool? loaded = _log.Loaded;
            while (r.ReadLine() is { } line)
                if (Boot.Any(b => line.Contains(b, StringComparison.Ordinal))) loaded = line.Contains(DeployTarget.TitleId, StringComparison.OrdinalIgnoreCase);
            // the next look reads what was added, from a little before the end so a line cut in two is read whole
            _log = (game.Pid, Math.Max(0, s.Length - 512), loaded);
            return loaded == true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
