using System.Text.Json;
using System.Text.Json.Serialization;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Games;

/// Settings of the non-Switch modes (%APPDATA%\OotModStudio\modes.json; the Switch mode keeps using StudioConfig).
public sealed class ModesConfig
{
    public string CurrentMode { get; set; } = GameModes.SwitchOot.Id;
    /// Root of the per-mode libraries (each mode gets a sub-folder). Null = %LOCALAPPDATA%\OotModStudio\ModeLibrary.
    public string? LibraryRoot { get; set; }
    public string Author { get; set; } = "";
    /// Install targets added by hand (mode id, name, kind, folder).
    public List<SavedTarget> Targets { get; set; } = [];
    /// Per mode: a romfs dump (3DS) or the game's resource archive (oot.o2r / mm.o2r) or ROM, used as read-only sources.
    public Dictionary<string, string> GameFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// Per mode: targets switched on for install (by folder).
    public Dictionary<string, List<string>> EnabledTargets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// Per mode: the emulator, port or recompilation it is played on (a <see cref="GameRuntime.Id"/>).
    public Dictionary<string, string> Runtime { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// Per mode: the folder of that emulator / port / recomp (or the SD card for Luma3DS); adds an install target.
    public Dictionary<string, string> RuntimeFolder { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// The runtime picked for a mode (the first of its list when none is picked).
    public GameRuntime RuntimeOf(GameMode m) => GameRuntimes.Find(m, Runtime.GetValueOrDefault(m.Id)) ?? GameRuntimes.For(m)[0];

    /// Targets the picked runtime's folder gives (none when no folder is set).
    public IEnumerable<InstallTarget> RuntimeTargets(GameMode m) =>
        RuntimeFolder.TryGetValue(m.Id, out var f) && !string.IsNullOrWhiteSpace(f) ? GameRuntimes.TargetsAt(m, RuntimeOf(m), f) : [];

    public sealed class SavedTarget
    {
        public string Mode { get; set; } = "";
        public string Name { get; set; } = "";
        public TargetKind Kind { get; set; }
        public string Folder { get; set; } = "";
        /// Found and added by the startup look (Mods.TargetAutoscan), not ticked: the user ticks it to install there.
        public bool AutoAdded { get; set; }
    }

    [JsonIgnore] public string? File { get; private set; }
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static string DefaultFile => Path.Combine(AppPaths.Roaming, "modes.json");
    public string Library => LibraryRoot ?? Path.Combine(AppPaths.Local, "ModeLibrary");

    public static ModesConfig Load(string? file = null)
    {
        file ??= DefaultFile;
        ModesConfig c = new();
        try { if (System.IO.File.Exists(file)) c = JsonSerializer.Deserialize<ModesConfig>(System.IO.File.ReadAllText(file), Json) ?? new(); }
        catch (JsonException) { }
        c.File = file;
        return c;
    }

    public void Save()
    {
        var f = File ?? DefaultFile;
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        System.IO.File.WriteAllText(f, JsonSerializer.Serialize(this, Json));
    }

    public IEnumerable<InstallTarget> TargetsFor(GameMode mode) =>
        Targets.Where(t => t.Mode.Equals(mode.Id, StringComparison.OrdinalIgnoreCase))
               .Select(t => new InstallTarget(t.Name, t.Kind, t.Folder, Directory.Exists(t.Folder), t.AutoAdded ? "found on this PC" : "added by hand"));
}

public sealed class ModeModInfo
{
    public string Name { get; set; } = "";
    public string Mode { get; set; } = "";
    public string? Author { get; set; }
    public string? Version { get; set; }
    public string? Description { get; set; }
    public string? Character { get; set; }
    /// Where it came from (the imported file) and what the export said.
    public string? Source { get; set; }
    public List<string> Notes { get; set; } = [];
}

/// A mod of a non-Switch mode: &lt;library&gt;/&lt;mode&gt;/&lt;mod&gt;/mod.json plus files/ (the built files: a .zobj, an
/// .o2r, or romfs/... for 3DS).
public sealed class ModeMod
{
    public required string Folder { get; init; }
    public required ModeModInfo Info { get; init; }
    public bool Enabled { get; set; }
    public string Name => Path.GetFileName(Folder);
    public string FilesFolder => Path.Combine(Folder, "files");

    public List<(string Rel, string Full)> Files()
    {
        if (!Directory.Exists(FilesFolder)) return [];
        return Directory.EnumerateFiles(FilesFolder, "*", SearchOption.AllDirectories)
                        .Select(f => (Path.GetRelativePath(FilesFolder, f).Replace('\\', '/'), f))
                        .OrderBy(x => x.Item1, StringComparer.Ordinal).ToList();
    }

    public void SaveInfo() => File.WriteAllText(Path.Combine(Folder, "mod.json"), JsonSerializer.Serialize(Info, ModesConfig.Json));
}

public sealed record ModeInstallReport(InstallTarget Target, int Copied, int Unchanged, int Removed, List<string> Warnings);

/// The library of one mode, with the load order (index 0 wins when two mods ship the same file) and install.
public sealed class ModeLibrary
{
    sealed class State { public List<string> Order { get; set; } = []; public List<string> Enabled { get; set; } = []; }
    sealed class Manifest { public string Mode { get; set; } = ""; public List<string> Files { get; set; } = []; }
    public const string ManifestName = ".ootmodstudio-modes.json";

    public GameMode Mode { get; }
    public string Root { get; }
    public List<ModeMod> Mods { get; } = [];
    string StateFile => Path.Combine(Root, "library.json");

    public ModeLibrary(GameMode mode, string libraryRoot)
    {
        Mode = mode;
        Root = Path.GetFullPath(Path.Combine(libraryRoot, mode.Id));
        Directory.CreateDirectory(Root);
        Reload();
    }

    public void Reload()
    {
        Mods.Clear();
        State st = new();
        try { if (File.Exists(StateFile)) st = JsonSerializer.Deserialize<State>(File.ReadAllText(StateFile)) ?? new(); } catch (JsonException) { }
        var found = new List<ModeMod>();
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            if (Path.GetFileName(dir).StartsWith('.')) continue;
            var info = new ModeModInfo { Name = Path.GetFileName(dir), Mode = Mode.Id };
            var mj = Path.Combine(dir, "mod.json");
            try { if (File.Exists(mj)) info = JsonSerializer.Deserialize<ModeModInfo>(File.ReadAllText(mj), ModesConfig.Json) ?? info; } catch (JsonException) { }
            found.Add(new ModeMod { Folder = dir, Info = info, Enabled = st.Enabled.Contains(Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase) });
        }
        Mods.AddRange(st.Order.Select(n => found.FirstOrDefault(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).OfType<ModeMod>());
        Mods.AddRange(found.Except(Mods).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase));
        _seen = Current();
    }

    /// The list as this library last read or wrote it (the base of <see cref="Save"/>'s merge).
    ListState _seen = new([], []);

    ListState Current() => new(Mods.Select(m => m.Name), Mods.Where(m => m.Enabled).Select(m => m.Name));

    ListState ReadDisk()
    {
        State st = new();
        try { if (File.Exists(StateFile)) st = JsonSerializer.Deserialize<State>(File.ReadAllText(StateFile)) ?? new(); } catch (JsonException) { }
        // the list as Reload makes it: the file's order of the folders that are there, then the other folders A–Z
        var folders = Directory.EnumerateDirectories(Root).Select(Path.GetFileName).OfType<string>().Where(n => !n.StartsWith('.')).ToList();
        var order = st.Order.Where(n => folders.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        order.AddRange(folders.Where(f => !order.Contains(f, StringComparer.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase));
        return new ListState(order, st.Enabled);
    }

    /// Writes the load order and what is on, never a stale copy (integration pass 3, the rule library.json got in
    /// card 18): under the list's cross-process lock (<see cref="LibraryList.Hold"/>) the file is read again, and when
    /// another copy changed it since this one last read or wrote it, only this copy's own changes go on top of it
    /// (<see cref="LibraryList.Merge"/>); <see cref="Mods"/> takes the result's order and on/off.
    public void Save()
    {
        using (LibraryList.Hold(Root))
        {
            var mine = Current();
            var disk = ReadDisk();
            var result = disk.SameAs(_seen) ? mine : LibraryList.Merge(_seen, mine, disk).Result;
            if (!result.SameAs(mine))
            {
                var byName = Mods.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
                var ordered = result.Order.Where(byName.ContainsKey).Select(n => byName[n]).ToList();
                ordered.AddRange(Mods.Except(ordered));
                Mods.Clear(); Mods.AddRange(ordered);
                foreach (var m in Mods) m.Enabled = result.Enabled.Contains(m.Name);
            }
            File.WriteAllText(StateFile, JsonSerializer.Serialize(new State { Order = [.. result.Order], Enabled = result.Order.Where(result.Enabled.Contains).ToList() }, ModesConfig.Json));
            _seen = result;
        }
    }

    public ModeMod Get(string name) => Mods.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                                       ?? throw new ArgumentException($"No {Mode.Title} mod named '{name}' in {Root}");

    /// A new (or replaced, when <paramref name="replace"/>) mod holding the given files (relative path -> bytes).
    public ModeMod Create(string name, ModeModInfo info, IReadOnlyDictionary<string, byte[]> files, bool replace = false)
    {
        string folder = Path.Combine(Root, OotModStudio.Mods.ModLibrary.SafeName(name));
        if (Directory.Exists(folder))
        {
            if (!replace) throw new IOException($"A mod called '{Path.GetFileName(folder)}' already exists");
            Directory.Delete(folder, true);
        }
        Directory.CreateDirectory(Path.Combine(folder, "files"));
        foreach (var (rel, data) in files)
        {
            var p = Path.Combine(folder, "files", rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, data);
        }
        info.Name = name; info.Mode = Mode.Id;
        var m = new ModeMod { Folder = folder, Info = info, Enabled = true };
        m.SaveInfo();
        Mods.RemoveAll(x => x.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase));
        Mods.Insert(0, m);
        Save();
        return m;
    }

    public void Delete(ModeMod mod)
    {
        // into the recycle-bin-like ".deleted" folder of the library, not gone for good
        var bin = Path.Combine(Root, ".deleted");
        Directory.CreateDirectory(bin);
        var dest = Path.Combine(bin, mod.Name + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.Move(mod.Folder, dest);
        Mods.Remove(mod);
        Save();
    }

    /// The files the enabled mods put in a target: path in the target -> source file (load order decides clashes).
    public (Dictionary<string, string> Files, List<string> Clashes) Plan(InstallTarget target)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var clashes = new List<string>();
        foreach (var m in Mods.Where(m => m.Enabled))
            foreach (var (rel, full) in m.Files())
            {
                var dest = Mode.InstallPath(target, m.Name, rel);
                if (dest == null) continue;
                if (files.ContainsKey(dest)) clashes.Add($"{rel}: {m.Name} is lower in the load order; its copy isn't installed");
                else files[dest] = full;
            }
        return (files, clashes);
    }

    /// Installs the enabled mods into a target folder. Files the studio installed there before and no mod ships any
    /// more are removed (tracked in the target's .ootmodstudio-modes.json); nothing else in the folder is touched.
    /// Every write goes through <see cref="OotModStudio.Mods.TargetWriter"/> (GUARD-B1): inside a test run a real
    /// emulator, port or recomp folder is refused here, before anything is written, and nothing is ever written or
    /// deleted outside the target's folder.
    public ModeInstallReport Install(InstallTarget target)
    {
        var writer = OotModStudio.Mods.TargetWriter.For(target.Folder, target.Name);
        var (files, clashes) = Plan(target);
        var warnings = new List<string>(clashes);
        writer.CreateFolder();
        var manifestFile = Path.Combine(target.Folder, ManifestName);
        Manifest old = new();
        try { if (File.Exists(manifestFile)) old = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestFile)) ?? new(); } catch (JsonException) { }
        int copied = 0, same = 0, removed = 0;
        foreach (var (dest, src) in files)
        {
            if (File.Exists(dest) && new FileInfo(dest).Length == new FileInfo(src).Length && File.ReadAllBytes(dest).AsSpan().SequenceEqual(File.ReadAllBytes(src))) { same++; continue; }
            if (File.Exists(dest) && !old.Files.Contains(Path.GetRelativePath(target.Folder, dest), StringComparer.OrdinalIgnoreCase))
            {
                warnings.Add($"{Path.GetRelativePath(target.Folder, dest)} existed and wasn't installed by the studio; replaced (old copy kept as .bak)");
                writer.Backup(dest);
            }
            writer.CreateFolder(Path.GetDirectoryName(dest)!);
            writer.Copy(src, dest);
            copied++;
        }
        var now = files.Keys.Select(d => Path.GetRelativePath(target.Folder, d)).ToList();
        foreach (var rel in old.Files.Except(now, StringComparer.OrdinalIgnoreCase))
        {
            var p = Path.Combine(target.Folder, rel);
            // a record that names a file outside the folder (edited by hand, damaged): never followed out of it
            if (!writer.Holds(p)) { warnings.Add($"{rel}: the install record names a file outside {target.Folder}; it was left alone"); continue; }
            if (File.Exists(p)) { writer.Delete(p); removed++; }
            writer.DeleteEmptyFolders(Path.GetDirectoryName(p));
        }
        writer.WriteText(manifestFile, JsonSerializer.Serialize(new Manifest { Mode = Mode.Id, Files = now }, ModesConfig.Json));
        if (target.Kind == TargetKind.CtrEmulator)
            foreach (var f in CtrMode.MisplacedFiles(target.Folder))
                warnings.Add($"{Path.GetFileName(f)} sits in the title folder itself, where LayeredFS doesn't look; it belongs under romfs/");
        return new ModeInstallReport(target, copied, same, removed, warnings);
    }
}
