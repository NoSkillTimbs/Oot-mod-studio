using OotModStudio.Nup;
using OotModStudio.Restbl;
using RestblCalculator.Core;
using OotModStudio.Workspace;

namespace OotModStudio.Mods;

/// What the dump holds compared with what the studio's RESTBL data knows.
public sealed record UpdateStatus(string Dump, List<DumpVersion> DumpVersions, int[] Known, int[] Calculator, int[] Built, bool Newer, string Text, int? OldHighest = null)
{
    public int Highest => DumpVersions[^1].Version;
}

/// Game updates, end to end: detect a newer game version in the dump (or a newer dump), find what changed
/// (cached per version pair), build the RESTBL data the new version needs, and fix every library mod for it.
/// Nothing outside the mods' own folders and the app's data folders is written; emulator folders only change when
/// the caller installs afterwards (the normal Deployer install).
public sealed class GameUpdateService : IDisposable
{
    public Studio Studio { get; }
    /// %LOCALAPPDATA%\OotModStudio unless given (tests).
    public string AppRoot { get; }
    public string CacheDir => Path.Combine(AppRoot, "GameUpdates");
    /// The app-owned RESTBL data folder <see cref="GameData"/> merges with the Calculator's.
    public string DataRoot { get; }
    readonly bool _defaultRoot;
    readonly Dictionary<string, GameDump> _dumps = new(StringComparer.OrdinalIgnoreCase);
    GameData? _game;

    public GameUpdateService(Studio studio, string? appRoot = null)
    {
        Studio = studio;
        _defaultRoot = appRoot == null;
        AppRoot = appRoot ?? AppPaths.Local;
        DataRoot = _defaultRoot ? GameData.DefaultExtraRoot : Path.Combine(AppRoot, "GameData");
    }

    public GameData Game => _game ??= new GameData(!string.IsNullOrWhiteSpace(Studio.Config.DataRoot) ? Studio.Config.DataRoot : Studio.Vanilla != null ? null
        : throw new InvalidOperationException("The size table needs your game dump, or the RESTBL Calculator's Data folder. Set either in Settings."), Oot.OotId, DataRoot, null, Studio.Vanilla);

    /// New version data was written: this service's and the Studio's game data read it again.
    void ReloadGame()
    {
        _game?.Dispose();
        _game = null;
        if (_defaultRoot) Studio.ResetGame();
    }

    public GameDump Dump(string path)
    {
        string full = Path.GetFullPath(path.Trim().Trim('"'));
        if (!_dumps.TryGetValue(full, out var d)) _dumps[full] = d = new GameDump(full);
        return d;
    }

    /// The .nup when it holds the same version as the romfs: its checksums save reading the files.
    string? Current => GameFiles.Of(Studio.Config) is { } f ? f.Nup ?? f.Path : null;
    string CurrentDump => Current ?? throw new InvalidOperationException("No game dump is set (Settings → game dump, or `config GameNup <file.nup>` / `config GameRomfs <folder>`).");

    // ------------------------------------------------------------------ 1. detect

    public UpdateStatus Detect(string? newNup = null)
    {
        var dump = Dump(newNup ?? CurrentDump);
        var g = Game;
        int calcMax = g.CalculatorVersions.Length > 0 ? g.CalculatorVersions.Max() : 0;
        int hi = dump.Highest.Version;
        bool newer = hi > calcMax;
        string? oldPath = null; int? oldHi = null;
        if (newNup != null && Current is { } cur && !PathsEqual.Same(cur, newNup))
        {
            oldPath = cur;
            try { oldHi = Dump(cur).Highest.Version; } catch (Exception) { oldHi = null; }
        }
        var lines = new List<string> { $"{Path.GetFileName(dump.Path)}: {string.Join(", ", dump.Versions.Select(v => v.ToString()))}." };
        if (oldPath != null)
            lines.Add(oldHi is { } o ? $"It would replace {Path.GetFileName(oldPath)} (newest {GameData.VersionName(o)}){(hi > o ? $": {GameData.VersionName(hi)} is newer." : hi == o ? ": the same version." : ": that one is newer!")}" : $"It would replace {Path.GetFileName(oldPath)} (couldn't be read).");
        if (newer && g.Versions.Contains(hi))
            lines.Add($"{GameData.VersionName(hi)} is newer than the RESTBL Calculator's data ({GameData.VersionName(calcMax)}); its size table and checksums were built from the dump by an earlier scan ({DataRoot}).");
        else if (newer)
            lines.Add($"{GameData.VersionName(hi)} is newer than anything the RESTBL data knows ({string.Join(", ", g.Versions.Select(GameData.VersionName))}). Scan the update to see what changed, build its data and fix the mods.");
        else lines.Add($"The newest version, {GameData.VersionName(hi)}, is one the RESTBL data already knows: there is no game update to handle.");
        return new UpdateStatus(dump.Path, dump.Versions, g.Versions, g.CalculatorVersions, g.ExtraVersions, newer, string.Join(Environment.NewLine, lines), oldHi);
    }

    // ------------------------------------------------------------------ 2. what changed

    /// Scans the newest version of <paramref name="newNup"/> (default: the configured dump) against
    /// <paramref name="from"/> (default: the old dump's newest when a new dump replaces it, else the newest version the
    /// RESTBL Calculator knows). Null with <paramref name="message"/> saying why when there is nothing to compare.
    public GameUpdateReport? Scan(string? newNup, int? from, out string message, bool buildData = true, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        var dump = Dump(newNup ?? CurrentDump);
        int to = dump.Highest.Version;
        GameDump? old = null;
        if (newNup != null && Current is { } cur && !PathsEqual.Same(cur, newNup)) old = Dump(cur);
        int? want = from ?? old?.Highest.Version;
        if (want == null)
        {
            int[] known = Game.CalculatorVersions;
            if (known.Length > 0 && known.Max() < to) want = known.Max();
        }
        if (want == null)
        {
            message = $"No game update: the dump's newest version, {GameData.VersionName(to)}, is already known. Use --from <version> to compare it with an older one (the dump has {string.Join(", ", dump.Versions.Select(v => v.Name))}).";
            return null;
        }
        if (want >= to) { message = $"{GameData.VersionName(want.Value)} is not older than {GameData.VersionName(to)}: nothing to compare."; return null; }

        // the "from" files: the old dump, else this one; the exact version, else the closest older one there is
        var notes = new List<string>();
        GameFileSet fromSet;
        if (old?.Has(want.Value) == true) fromSet = old.FilesFor(want.Value);
        else if (dump.Has(want.Value)) fromSet = dump.FilesFor(want.Value);
        else
        {
            var cands = new[] { old, dump }.OfType<GameDump>().SelectMany(d => d.Versions.Where(v => v.Version < to).Select(v => (d, v))).OrderByDescending(x => x.v.Version <= want.Value).ThenByDescending(x => x.v.Version).ToList();
            if (cands.Count == 0) { message = $"Neither dump has {GameData.VersionName(want.Value)}'s files (or any version older than {GameData.VersionName(to)}) to compare with."; return null; }
            var (d, v) = cands[0];
            fromSet = d.FilesFor(v.Version);
            notes.Add($"{GameData.VersionName(want.Value)}'s files aren't in {(old != null ? "either dump" : "the dump")}, so {v.Name} was compared instead: files that changed between {v.Name} and {GameData.VersionName(want.Value)} show as changed too.");
        }
        var toSet = dump.FilesFor(to);
        var report = Scan(fromSet, toSet, buildData, progress, ct);
        foreach (var n in notes.Where(n => !report.Notes.Contains(n))) report.Notes.Add(n);
        GameUpdateScanner.Save(CacheDir, report);
        message = report.Summary;
        return report;
    }

    /// Compares two file sets (cached), then builds the RESTBL data for the new version when nobody has it yet.
    public GameUpdateReport Scan(GameFileSet from, GameFileSet to, bool buildData = true, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        var report = GameUpdateScanner.Load(CacheDir, from.Version, to.Version, from.Identity, to.Identity);
        if (report != null) progress?.Report(new UpdateProgress($"Using the saved scan of {report.FromName} → {report.ToName} ({report.Made:g})"));
        else
        {
            progress?.Report(new UpdateProgress($"Comparing {from.Description} with {to.Description}…"));
            report = GameUpdateScanner.Diff(from, to, progress, ct);
            if (report.ZsDicChanged) report.Notes.Add("The update changed the zstd dictionary pack (Pack/ZsDic.pack.zs): every mod file packed with a dictionary has to be repacked.");
            if (report.ExefsChanged) report.Notes.Add("The update changed the game's code (exefs/main): code patches made for the old build won't apply.");
        }
        if (buildData && !Game.CalculatorVersions.Contains(to.Version) && (!Game.Versions.Contains(to.Version) || report.DataBuilt == null))
        {
            progress?.Report(new UpdateProgress($"Building the RESTBL data for {report.ToName}…"));
            var data = GameUpdateData.Build(report, to, Game, DataRoot, progress, ct);
            report.DataBuilt = data.Summary;
            report.Notes.AddRange(data.Warnings);
            ReloadGame();
        }
        else if (Game.CalculatorVersions.Contains(to.Version)) report.DataBuilt ??= $"{report.ToName} is in the RESTBL Calculator's data.";
        GameUpdateScanner.Save(CacheDir, report);
        return report;
    }

    public GameUpdateReport? Last() => GameUpdateScanner.LoadLast(CacheDir);

    /// Opens the two file sets a report was made from (the same files, or it fails).
    public (GameFileSet From, GameFileSet To) Open(GameUpdateReport r)
    {
        GameFileSet Get(GameSource? s, string identity)
        {
            if (s == null) throw new InvalidDataException("The scan doesn't say where its files came from: scan again.");
            GameFileSet set = s.Kind == "nup" || RomfsDump.Find(s.Path, out _)?.Versions().Any(v => v.Version == s.Version) == true ? Dump(s.Path).FilesFor(s.Version) : new FolderFileSet(s.Path, s.Version);
            if (set.Identity != identity) throw new InvalidDataException($"{s} has changed since the scan: scan again.");
            return set;
        }
        return (Get(r.FromSource, r.FromIdentity), Get(r.ToSource, r.ToIdentity));
    }

    // ------------------------------------------------------------------ 3. fix the mods

    public List<ModFixPlan> Plan(GameUpdateReport report, IEnumerable<LibraryMod>? mods = null, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        var (from, to) = Open(report);
        return Plan(report, from, to, mods ?? Studio.Library.Mods, progress, ct);
    }

    public List<ModFixPlan> Plan(GameUpdateReport report, GameFileSet from, GameFileSet to, IEnumerable<LibraryMod> mods, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        using var codec = new UpdateCodec(Game, from, to, report.ZsDicChanged);
        var fixer = new GameUpdateFixer(report, from, to, Game, codec);
        var list = mods.ToList();
        var plans = new List<ModFixPlan>();
        for (int i = 0; i < list.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new UpdateProgress($"Checking {list[i].Name}", i, list.Count));
            plans.Add(fixer.Plan(list[i], ct));
        }
        progress?.Report(new UpdateProgress($"Checked {list.Count} mod(s)", list.Count, list.Count));
        return plans;
    }

    public List<ModFixResult> Apply(GameUpdateReport report, IEnumerable<ModFixPlan> plans, bool dryRun, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        var (from, to) = Open(report);
        return Apply(report, from, to, plans, dryRun, progress, ct);
    }

    public List<ModFixResult> Apply(GameUpdateReport report, GameFileSet from, GameFileSet to, IEnumerable<ModFixPlan> plans, bool dryRun, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        using var codec = new UpdateCodec(Game, from, to, report.ZsDicChanged);
        var fixer = new GameUpdateFixer(report, from, to, Game, codec);
        var list = plans.ToList();
        var results = new List<ModFixResult>();
        for (int i = 0; i < list.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new UpdateProgress($"{(dryRun ? "Trying" : "Fixing")} {list[i].Mod.Name}", i, list.Count));
            results.Add(fixer.Apply(list[i], dryRun, ct));
        }
        progress?.Report(new UpdateProgress($"{(dryRun ? "Tried" : "Fixed")} {list.Count} mod(s)", list.Count, list.Count));
        return results;
    }

    /// After the mods are fixed: when the settings pin the RESTBL version to an older one, they now use the new one
    /// (so installs build the merged table for it). Returns what changed, or null.
    public string? AdoptVersion(int version)
    {
        if (!Game.Versions.Contains(version)) return null;
        if (Studio.Config.Version is { } pinned && pinned >= version) return null;
        if (Studio.Config.Version == null) { ReloadGame(); return null; }   // follows the newest known version by itself
        int? was = Studio.Config.Version;
        Studio.Config.Version = version;
        Studio.Config.Save();
        ReloadGame();
        return $"RESTBL version setting: {GameData.VersionName(was!.Value)} → {GameData.VersionName(version)}.";
    }

    public void Dispose()
    {
        foreach (var d in _dumps.Values) d.Dispose();
        _dumps.Clear();
        _game?.Dispose();
    }
}
