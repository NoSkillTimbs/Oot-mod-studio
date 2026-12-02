namespace OotModStudio.Games;

public enum GameId { OcarinaOfTime, MajorasMask }

public enum Platform { Switch2, N64, Ctr }

/// The app's features, as each mode supports them (see <see cref="GameMode.Features"/>).
public enum Feature
{
    ModLibrary, Install, ModelImport, ModelExport, Characters, Preview, GameAnimations, ModelSwap, Textures,
    Voice, Equipment, ClothPhysics, FaceExpressions, Lods, Restbl,
}

public enum Support { Full, Partial, No }

public sealed record FeatureSupport(Feature Feature, Support Support, string How);

/// A file format the mode reads or writes.
public sealed record ModFormat(string Extension, string Description, bool Import, bool Export);

/// A character the mode can put a model on.
public sealed record ModeCharacter(string Id, string Name, string Note);

/// Where a mode's mods can be installed: one emulator, port or recompilation's mod folder.
public sealed record InstallTarget(string Name, TargetKind Kind, string Folder, bool Found, string Layout)
{
    public override string ToString() => $"{Name} [{Kind}] {Folder}{(Found ? "" : " (not found)")}";
}

public enum TargetKind
{
    /// The Switch emulators the app always supported (Eden, Ryujinx): handled by Mods.Deployer.
    SwitchEmulator,
    /// Ship of Harkinian / 2 Ship 2 Harkinian: .otr/.o2r files in the port's mods folder.
    ShipMods,
    /// Zelda64Recomp + PlayerModelManager filesystem addon: .zobj in mod_data/yazmt_z64_playermodelmanager/models.
    RecompPlayerModels,
    /// Zelda64Recomp .nrm mods folder (code mods; models go through PlayerModelManager).
    RecompMods,
    /// ModLoader64 / Z64Online: the .zobj is loaded through Z64Online's custom model option.
    ModLoader64,
    /// Citra / Azahar / Lime3DS: load/mods/&lt;title id&gt;/romfs.
    CtrEmulator,
    /// Luma3DS LayeredFS on a console SD card: luma/titles/&lt;title id&gt;/romfs.
    Luma3ds,
}

/// One game on one platform: what files it uses, where its mods go, which of the app's features it has.
public abstract class GameMode
{
    public abstract string Id { get; }
    public abstract string Title { get; }
    public abstract GameId Game { get; }
    public abstract Platform Platform { get; }
    public abstract string Description { get; }
    public abstract IReadOnlyList<ModFormat> Formats { get; }
    public abstract IReadOnlyList<FeatureSupport> Features { get; }
    public abstract IReadOnlyList<ModeCharacter> Characters { get; }
    /// Install targets found on this PC (read-only scan; nothing is created).
    public abstract IEnumerable<InstallTarget> DetectTargets();

    public FeatureSupport FeatureOf(Feature f) => Features.FirstOrDefault(x => x.Feature == f) ?? new FeatureSupport(f, Support.No, "not available in this mode");
    public override string ToString() => Title;

    /// Where an installed mod's file lands under a target folder ("" when the target doesn't take this file).
    public virtual string? InstallPath(InstallTarget target, string modName, string fileName) => null;
}

public static class GameModes
{
    public static readonly GameMode SwitchOot = new SwitchOotMode();
    public static readonly GameMode N64Oot = new N64Mode(GameId.OcarinaOfTime);
    public static readonly GameMode N64Mm = new N64Mode(GameId.MajorasMask);
    public static readonly GameMode Oot3d = new CtrMode(GameId.OcarinaOfTime);
    public static readonly GameMode Mm3d = new CtrMode(GameId.MajorasMask);

    public static readonly IReadOnlyList<GameMode> All = [SwitchOot, N64Oot, N64Mm, Oot3d, Mm3d];

    public static GameMode? Get(string id) => All.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? id.ToLowerInvariant() switch
        {
            "switch" or "oot" or "switch-oot" => SwitchOot,
            "n64" or "oot64" or "soh" => N64Oot,
            "mm" or "mm64" or "2ship" or "recomp" => N64Mm,
            "3ds" or "oot3d" => Oot3d,
            "mm3d" => Mm3d,
            _ => null,
        };

    /// The comparison of every mode's features against the Switch mode (the "what doesn't carry over" table).
    public static IEnumerable<(Feature Feature, FeatureSupport Switch, GameMode Mode, FeatureSupport Here)> Differences()
    {
        foreach (var m in All.Where(m => m != SwitchOot))
            foreach (var f in Enum.GetValues<Feature>())
            {
                var s = SwitchOot.FeatureOf(f); var h = m.FeatureOf(f);
                if (s.Support != h.Support || h.Support == Support.Partial) yield return (f, s, m, h);
            }
    }

    // ------------------------------------------------------------------ shared detection helpers (read-only)

    internal static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    internal static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// Folders that hold one of the given executables, a shallow scan of the usual install places plus any extra roots.
    internal static IEnumerable<string> FindExeFolders(string[] exeNames, IEnumerable<string>? extraRoots = null)
    {
        var roots = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), LocalAppData,
        };
        if (extraRoots != null) roots.AddRange(extraRoots);
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            roots.Add(d.RootDirectory.FullName);
            roots.Add(Path.Combine(d.RootDirectory.FullName, "Program Files"));
            roots.Add(Path.Combine(d.RootDirectory.FullName, "Program Files (x86)"));
            roots.Add(Path.Combine(d.RootDirectory.FullName, "Games"));
            roots.Add(Path.Combine(d.RootDirectory.FullName, "Emulators"));
            roots.Add(Path.Combine(d.RootDirectory.FullName, "Program Files", "Emulators"));
            roots.Add(Path.Combine(d.RootDirectory.FullName, "Program Files (x86)", "Emulators"));
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var dir in Shallow(root, 3))
                if (exeNames.Any(e => File.Exists(Path.Combine(dir, e))) && seen.Add(dir)) yield return dir;
    }

    static IEnumerable<string> Shallow(string root, int depth)
    {
        if (!Directory.Exists(root)) yield break;
        var q = new Queue<(string, int)>();
        q.Enqueue((root, 0));
        int visited = 0;
        while (q.Count > 0 && visited < 6000)
        {
            var (d, k) = q.Dequeue();
            visited++;
            yield return d;
            if (k >= depth) continue;
            string[] subs;
            try { subs = Directory.GetDirectories(d); } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { continue; }
            foreach (var s in subs)
            {
                var n = Path.GetFileName(s);
                if (n.StartsWith('.') || n.StartsWith('$') || n is "Windows" or "node_modules" or "WinSxS" or "System Volume Information") continue;
                q.Enqueue((s, k + 1));
            }
        }
    }
}
