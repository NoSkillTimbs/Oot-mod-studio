namespace OotModStudio.Mods;

public enum TargetLayout { Eden, Ryujinx, Custom }

/// A place mods get installed. Path is the per-game mod folder; each mod lands in &lt;Path&gt;/&lt;ModName&gt;/romfs.
public sealed class DeployTarget
{
    public const string TitleId = "0400486024DEC000";

    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public TargetLayout Layout { get; set; }
    public bool Enabled { get; set; } = true;

    /// Per-game mod folder from an emulator's user folder (e.g. %APPDATA%\eden).
    public static string GameFolderFor(TargetLayout layout, string emulatorRoot) => layout switch
    {
        TargetLayout.Eden => System.IO.Path.Combine(emulatorRoot, "load", TitleId),
        TargetLayout.Ryujinx => System.IO.Path.Combine(emulatorRoot, "mods", "contents", TitleId),
        _ => emulatorRoot,
    };

    /// Added by the startup look for emulators and recomps (TargetAutoscan), switched off, and not switched by the
    /// user since: the user switches on the ones they want. An auto-added recomp target follows its recomp's newer
    /// build. Cleared when the user flips its switch (<see cref="SwitchByUser"/>): it is then the user's target, which
    /// the look never moves (one switched on and off again used to be moved).
    public bool AutoAdded { get; set; }

    /// The user switched this target on or off: it is theirs from now on (<see cref="AutoAdded"/> cleared).
    public void SwitchByUser(bool on)
    {
        Enabled = on;
        AutoAdded = false;
    }

    /// A Switch emulator the studio installs into. <paramref name="Folder"/>: its user folder's name in %APPDATA%;
    /// <paramref name="Exes"/>: its program, for a portable copy (user\ beside a yuzu-family exe, portable\ beside
    /// Ryujinx's); <paramref name="Signs"/>: a sub-folder one of which a real user folder has (an empty folder left
    /// behind isn't an install). The yuzu family (yuzu, suyu, Citron, sudachi, Torzu) loads mods the way Eden does.
    public sealed record Emulator(string Name, string Folder, TargetLayout Layout, string[] Processes, string[] Exes, string[] Signs);

    public static readonly Emulator[] KnownEmulators =
    [
        new("Lichii", "lichii", TargetLayout.Eden, ["lichii", "lichii-cli"], ["lichii.exe"], []),
        new("Eden", "eden", TargetLayout.Eden, ["eden", "eden-cli"], ["eden.exe"], []),
        new("Ryujinx", "Ryujinx", TargetLayout.Ryujinx, ["Ryujinx", "Ryujinx.Ava"], ["Ryujinx.exe", "Ryujinx.Ava.exe"], []),
        new("yuzu", "yuzu", TargetLayout.Eden, ["yuzu", "yuzu-cmd"], ["yuzu.exe"], ["load", "nand", "config"]),
        new("suyu", "suyu", TargetLayout.Eden, ["suyu", "suyu-cmd"], ["suyu.exe"], ["load", "nand", "config"]),
        new("Citron", "citron", TargetLayout.Eden, ["citron", "citron-cmd"], ["citron.exe"], ["load", "nand", "config"]),
        new("sudachi", "sudachi", TargetLayout.Eden, ["sudachi", "sudachi-cmd"], ["sudachi.exe"], ["load", "nand", "config"]),
        new("Torzu", "torzu", TargetLayout.Eden, ["torzu", "torzu-cmd"], ["torzu.exe"], ["load", "nand", "config"]),
    ];

    /// The Switch emulators whose user folder is in %APPDATA% (or <paramref name="appData"/>), by name: Lichii first
    /// (it loads mods the way Eden does: load\&lt;title id&gt;), then Eden, Ryujinx and the yuzu family. Only folder
    /// checks: it runs every few seconds for the Setup checklist.
    public static List<DeployTarget> Detect(string? appData = null)
    {
        var roots = new List<string>();
        if (appData != null)
        {
            roots.Add(appData);
        }
        else if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            roots.Add(System.IO.Path.Combine(home, "Library", "Application Support"));
            roots.Add(System.IO.Path.Combine(home, ".local", "share"));
        }
        else
        {
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        }

        var found = new List<DeployTarget>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in KnownEmulators)
        {
            foreach (var baseDir in roots)
            {
                var root = System.IO.Path.Combine(baseDir, e.Folder);
                if (!Directory.Exists(root)) continue;
                if (e.Signs.Length > 0 && !e.Signs.Any(s => Directory.Exists(System.IO.Path.Combine(root, s)))) continue;
                var gameFolder = GameFolderFor(e.Layout, root);
                if (seen.Add(gameFolder))
                    found.Add(new DeployTarget { Name = e.Name, Layout = e.Layout, Path = gameFolder });
            }
        }
        return found;
    }

    /// The portable copy of a Switch emulator in <paramref name="exeFolder"/> (its exe there, its user folder beside
    /// it: user\ for the yuzu family, portable\ for Ryujinx); null when there is none.
    public static DeployTarget? DetectPortable(string exeFolder)
    {
        foreach (var e in KnownEmulators)
        {
            if (!e.Exes.Any(x => File.Exists(System.IO.Path.Combine(exeFolder, x)))) continue;
            string user = System.IO.Path.Combine(exeFolder, e.Layout == TargetLayout.Ryujinx ? "portable" : "user");
            if (!Directory.Exists(user)) return null;
            return new DeployTarget { Name = e.Name + " (portable)", Layout = e.Layout, Path = GameFolderFor(e.Layout, user) };
        }
        return null;
    }

    /// The known emulator a target is a folder of (by its name); null for others.
    internal static Emulator? EmulatorOf(DeployTarget t) =>
        KnownEmulators.FirstOrDefault(e => t.Name.Contains(e.Name, StringComparison.OrdinalIgnoreCase) && e.Layout == t.Layout);

    /// The game's mod folder from a folder picked at any level: the emulator's user folder, its load (or
    /// mods\contents) folder, the title folder itself, or a mod inside it. A wrong pick used to install mods into
    /// a folder the emulator never reads (picking eden\load gave load\load\&lt;title id&gt;).
    public static string NormaliseGameFolder(TargetLayout layout, string picked)
    {
        string full = System.IO.Path.TrimEndingDirectorySeparator(picked);
        // inside the title folder (or the title folder itself): cut back to it
        var parts = full.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        int title = Array.FindLastIndex(parts, p => p.Equals(TitleId, StringComparison.OrdinalIgnoreCase));
        if (title >= 0) return string.Join(System.IO.Path.DirectorySeparatorChar, parts[..(title + 1)]);
        string name = System.IO.Path.GetFileName(full), parent = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(full) ?? "");
        return layout switch
        {
            TargetLayout.Eden when name.Equals("load", StringComparison.OrdinalIgnoreCase) => System.IO.Path.Combine(full, TitleId),
            TargetLayout.Ryujinx when name.Equals("contents", StringComparison.OrdinalIgnoreCase) && parent.Equals("mods", StringComparison.OrdinalIgnoreCase) => System.IO.Path.Combine(full, TitleId),
            TargetLayout.Ryujinx when name.Equals("mods", StringComparison.OrdinalIgnoreCase) => System.IO.Path.Combine(full, "contents", TitleId),
            TargetLayout.Custom => full,
            _ => GameFolderFor(layout, full),
        };
    }

    /// Emulator processes that may hold the mod files open.
    [System.Text.Json.Serialization.JsonIgnore]
    public string[] ProcessNames => Layout switch
    {
        // Lichii loads mods the way Eden does, so it is an Eden-layout target told apart by its name
        // (the yuzu family too: each told apart by its name, Eden's when the name says none)
        TargetLayout.Eden => EmulatorOf(this)?.Processes ?? ["eden", "eden-cli"],
        TargetLayout.Ryujinx => ["Ryujinx", "Ryujinx.Ava"],
        // a recomp's mods folder (Ocarina Reborn): RecompTargets.cs
        _ => RecompTargets.ProcessesFor(this),
    };

    public override string ToString() => $"{Name} ({Layout}) -> {Path}";
}
