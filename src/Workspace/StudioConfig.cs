using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OotModStudio.Mods;

namespace OotModStudio.Workspace;

/// Settings shared by every part of the studio (persisted in %APPDATA%\&lt;profile&gt;\config.json, see AppPaths).
public sealed class StudioConfig
{
    public string? DataRoot { get; set; }        // RESTBL Calculator "Data" folder
    public string? RestblTool { get; set; }      // the RESTBL Calculator (restbl.exe or its folder; null: the one the Data folder is in)
    public string? ToolboxExe { get; set; }
    public string? BlenderExe { get; set; }      // blender.exe, for importing .blend files (found automatically when unset)      // SwitchToolbox\Toolbox.exe
    public string? GameRomfs { get; set; }       // vanilla romfs (has Shader/ExternalBinaryString.bfres.zs)
    public string? ModelSource { get; set; }     // (old single source; migrated into ModelSources)
    public List<string> ModelSources { get; set; } = [];  // folders / .nup files listed in Models
    public string? ModRoot { get; set; }         // the mod being built (<mod>/romfs/...)
    /// The mods worked in last (their folders, the newest first): the "Into:" list shows them.
    public List<string> RecentMods { get; set; } = [];
    public List<string> SourceFolders { get; set; } = [];   // folders searched for the files imports were made from
    public string? LastNup { get; set; }
    public int? Version { get; set; }            // game version for RESTBL work, e.g. 111
    public bool AutoRestbl { get; set; } = true; // rebuild the mod's RESTBL when Toolbox saves a file in it
    public bool AutoRecompress { get; set; } = true; // re-apply the game's zstd dictionary to files Toolbox saved
    public string? ModLibrary { get; set; }      // folder holding every mod (<lib>/<mod>/romfs, mod.json)
    public string? GameNup { get; set; }         // vanilla dump used for pack merging and path checks
    public bool DarkMode { get; set; }
    public bool HyruleStyle { get; set; } = true;   // warm game-menu theme; the other is Dark (1.5.2: no Light mode, a saved one opens as Hyrule)
    /// Settings › Appearance › "Use the Windows title bar" (1.5.2): Windows' own title bar and frame instead of the
    /// app's (the banner as the top edge, with minimize, maximize and close drawn in it). Off by default.
    public bool WindowsTitleBar { get; set; }
    /// The app's language (1.5.4, Loc.cs): a code from Loc.Languages; null = English. The app's name is never translated.
    public string? Language { get; set; }
    /// Voice languages the audio editor lists besides the app language's own (Sound/Audio/VoiceLanguages.cs).
    public List<string>? AudioLanguages { get; set; }
    /// Settings › App › "Close to the system tray" (1.5.4): closing the window (its X, Alt+F4, the taskbar's Close)
    /// hides it to the notification area instead, where its icon opens it again or exits. On by default.
    public bool CloseToTray { get; set; } = true;
    /// "Inspection mode" (Gameplay\InspectionMode.cs): the app watches the running game. Off the first time, then the
    /// last choice.
    public bool InspectionMode { get; set; }
    /// Settings › Tool updates: ask GitHub once a day at start-up for newer required tools and say so. On by default.
    public bool CheckToolUpdates { get; set; } = true;
    /// The one-time note "still running in the system tray" has been shown.
    public bool TrayNoteSeen { get; set; }
    /// The builds whose first start already asked about a desktop shortcut: each
    /// "&lt;exe folder&gt;|&lt;version&gt;", so a new folder or a new version is asked once, whatever the answer was.
    public List<string> ShortcutAskedBuilds { get; set; } = [];
    public bool PreviewTextured { get; set; } = true;
    public bool PreviewSkeleton { get; set; }
    /// Previews are lit with the textures' normal, roughness, metal and occlusion maps (null: unless light 3D is on).
    public bool? PreviewMaps { get; set; }
    /// The 3D preview's dragged size, as parts of its frame's height: the room above it and its height (0: by itself).
    public float PreviewTop { get; set; }
    public float PreviewShare { get; set; }
    public bool? Light3D { get; set; }               // light 3D previews (no MSAA, textures up to 1024 px, 30 fps); null = automatic (on below 8 GB RAM or a weak GPU)
    public List<DeployTarget> Targets { get; set; } = [];
    /// Install targets the user removed in Settings › Mods (their folders; "recomp:&lt;name&gt;" for every build of a
    /// recomp): the startup look for emulators and recomps (TargetAutoscan) doesn't add them again, until "Look again".
    public List<string> DismissedTargets { get; set; } = [];

    // ---- the new shell (UI prototype, stage 2)
    public bool WelcomeSeen { get; set; }            // the first-run welcome card was closed with Done
    /// The guide (Gui\Guide): the tabs whose first visit already offered their lessons, the tabs a lesson was run on,
    /// and the tabs whose Guide pill goes straight to the lesson ("Do not show again").
    public List<string> GuideAsked { get; set; } = [];
    public List<string> GuideRun { get; set; } = [];
    public List<string> GuideNoQuestion { get; set; } = [];
    /// Mods tab: the two lists closed at their headings.
    public bool YourModsClosed { get; set; }
    public bool ImportedModsClosed { get; set; }
    /// Models tab: the chip chosen last ("All", "Characters", "Creatures", "Enemies", "Items", "Equipment"); null = All.
    public string? ModelsChip { get; set; }
    public string? LastCharTab { get; set; }         // Characters' right panel: "Animations" or "Swap model"
    public bool SwapOnlyGood { get; set; } = true;        // Characters › Swap model: "Only good fits" (1.5.2)
    public bool ItemSwapOnlyGood { get; set; } = true;    // Items › Swap model: "Only the same kind" (1.5.2)
    public bool SwapDialogue { get; set; } = true;        // Characters › Swap model, onto Link: "Change the English dialogue (name and pronouns)"
    /// Long hair rests on the stowed shield, sheath and sword of a playable character (HairOverEquipment), wherever
    /// the app makes or fits a player model: a swap, an import onto the player, a mod package's import, a library
    /// mod's fix, the Position panel's save. One switch for all of them (1.5.4).
    public bool HairOverEquipment { get; set; } = true;
    /// Arm covers (gauntlets, sleeves, suits) take the arm skin's weights wherever a player model is finished
    /// (Import.Swap.FitPolicy.ArmCovers). OFF by default and no switch in the window yet: not yet confirmed
    /// in game. The command line's --arm-covers / --no-arm-covers win over it for one run.
    public bool ArmCovers { get; set; }
    public Dictionary<string, bool> UiFolds { get; set; } = [];   // Fold key -> open
    /// The widths side panels were dragged to (1.5.4), each a share of its page's width (0..1), by panel
    /// (SidePanel.WidthKey: "Characters:Left", "Files/Models:Right"). A double-click on the edge removes one.
    public Dictionary<string, float> PanelWidths { get; set; } = [];
    public string? AnimExportFolder { get; set; }    // where Export animation… last wrote
    public SavedWindow? WindowBounds { get; set; }   // the main window's last place and size
    public List<KeptClash> KeptClashes { get; set; } = [];   // clashes answered with Keep both / Keep as is / Let B win (stage 3)

    /// Integration (screenshot harness): a config that is never written back, so a window built in a test reads the
    /// prototype profile's settings without ever saving over them.
    [System.Text.Json.Serialization.JsonIgnore] internal bool NoSave { get; set; }

    internal static string FilePath => Path.Combine(AppPaths.Roaming, "config.json");

    /// The real settings file (tests read it as it is, with <see cref="Load(string)"/>, to compare).
    internal static string UsersFile => FilePath;

    /// Running inside a test run (xUnit loaded into this process).
    public static bool RunningUnderTests =>
        AppDomain.CurrentDomain.GetAssemblies().Any(a => (a.GetName().Name ?? "").StartsWith("xunit", StringComparison.OrdinalIgnoreCase));

    /// The app's settings. Inside a test run they keep the game dump and tool paths (tests read the game) but never
    /// point at the real mod library, working mod or emulator folders, and are never saved: the window tests build
    /// the whole main window from these, and with the real settings that window opened the real library.
    public static StudioConfig Load()
    {
        var cfg = Load(FilePath);
        if (RunningUnderTests)
        {
            cfg.NoSave = true;
            cfg.ModLibrary = Path.Combine(Path.GetTempPath(), "oms-test-library-" + Environment.ProcessId);
            cfg.ModRoot = null;
            cfg.Targets = [];
            cfg.DismissedTargets = [];
            cfg.InspectionMode = false;   // no test run watches the owner's games
            cfg.KeptClashes = [];
            cfg.PanelWidths = [];   // the saved dragged widths never move the tests' panels
        }
        return cfg;
    }

    /// The settings in <paramref name="file"/>, read through <see cref="LibraryFile"/>.
    /// Not there: a new profile's, and saving makes the file. There but unreadable (cut short by a crash, bad JSON,
    /// locked): a new profile's in memory, with <see cref="LoadProblem"/> saying so; the damaged file is copied aside
    /// (config.json.unreadable) when its bytes could be read, and <see cref="Save"/> won't write over it until
    /// <see cref="StartFresh"/> is called.
    internal static StudioConfig Load(string file)
    {
        string? text = null;
        var read = LibraryFile.Read(file, t => { var c = JsonSerializer.Deserialize<StudioConfig>(t) ?? throw new InvalidDataException("the file holds no settings"); text = t; return c; });
        var cfg = read.Found ? read.Value! : new StudioConfig();
        cfg._read = read;
        cfg._file = file;
        cfg._seen = read.Found && text != null ? Parse(text) : null;
        return cfg;
    }

    /// The file this copy was read from and saves to (<see cref="FilePath"/> for a config made in code).
    string? _file;

    /// The settings as this copy last read or wrote them, field by field (null: made in code, or the file wasn't
    /// there): a save puts on the file only the fields changed here since then (<see cref="Merge"/>).
    JsonObject? _seen;

    static JsonObject? Parse(string text) { try { return JsonNode.Parse(text) as JsonObject; } catch (JsonException) { return null; } }

    /// How the settings file last read: the token a save needs (null for a config made in code: its save reads first).
    LibraryRead? _read;

    /// The settings file couldn't be read when the app started, in a sentence for the user (with the name of the copy
    /// kept beside it); null when it read or wasn't there. While it is set, these are a new profile's settings and
    /// they are not saved over the damaged file (see <see cref="StartFresh"/>).
    [System.Text.Json.Serialization.JsonIgnore]
    public string? LoadProblem => _read is { Unreadable: true } r
        ? $"Your settings couldn't be read ({r.Reason}), so the app started with new ones and won't save over the file"
          + (r.SetAsideCopy != null ? $"; a copy was kept as {Path.GetFileName(r.SetAsideCopy)}." : "; close any program that has config.json open and start the app again.")
        : null;

    /// The user was told (<see cref="LoadProblem"/>) and wants to go on with new settings: saves are allowed again,
    /// provided the damaged file's bytes were kept aside (config.json.unreadable; <see cref="LibraryFile.ReplaceKept"/>).
    /// False, and saves stay refused, when they weren't: the file couldn't be opened at all (locked by another
    /// program), so what it holds is kept nowhere else and may well be fine; starting the app again once the lock is
    /// gone reads it. True when there was nothing to accept.
    public bool StartFresh()
    {
        if (_read is not { Unreadable: true } r) return true;
        if (LibraryFile.ReplaceKept(r) is not { } ok) return false;
        _read = ok;
        return true;
    }

    /// Writes the settings (atomically: written beside config.json and moved over it, so a crash never leaves half a
    /// file). Never throws: a save that is refused (the file couldn't be read, <see cref="LoadProblem"/>) or fails is
    /// done without; <see cref="TrySave"/> says why.
    public void Save() => TrySave(out _);

    /// <see cref="Save"/>, with false and <paramref name="problem"/> (a sentence for the user) when nothing was written.
    ///
    /// Never a stale copy (integration pass 3, the rule library.json got in card 18): the window and the command line
    /// each hold a copy of the settings, and a whole-file write by one used to undo what the other had saved meanwhile
    /// (a target the command line added, the theme the window changed). Under a lock shared by every process
    /// (<see cref="LibraryList.Hold"/> keyed by the file's path) the file is read again and only the fields THIS copy
    /// changed since it last read or wrote them go on top of it (<see cref="Merge"/>); the fields another copy changed
    /// are taken into this one. Fields this build doesn't know (a newer build's) are kept.
    public bool TrySave(out string? problem)
    {
        problem = null;
        if (NoSave) return true;
        // the user hasn't accepted new settings over a damaged file yet: refused, as before (LoadProblem)
        if (_read is { Unreadable: true }) return LibraryFile.TrySave(_read, "", out problem);
        string file = _file ?? FilePath;
        try
        {
            using (LibraryList.Hold(file))
            {
                var disk = LibraryFile.ReadRaw(file);
                var mine = (JsonObject)JsonSerializer.SerializeToNode(this)!;
                var onDisk = disk.Found && disk.Value is { } bytes ? Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')) : null;
                var result = mine;
                if (_seen != null && onDisk != null)
                {
                    result = Merge(_seen, mine, onDisk, out var theirs);
                    TakeOver(result, theirs);
                }
                if (!LibraryFile.TrySave(disk, result.ToJsonString(Indented), out problem)) return false;
                _read = disk;
                _seen = (JsonObject)result.DeepClone();
                return true;
            }
        }
        catch (IOException e) { problem = e.Message; return false; }   // LibraryListBusyException: another copy is saving
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// The settings to write: <paramref name="disk"/> with every field <paramref name="mine"/> changed since
    /// <paramref name="seen"/> put on top; <paramref name="theirs"/>: the fields someone else changed (on disk, not
    /// here), which this copy takes over. A field both changed: this copy's (the save is the newer intent).
    public static JsonObject Merge(JsonObject seen, JsonObject mine, JsonObject disk, out List<string> theirs)
    {
        var result = (JsonObject)disk.DeepClone();
        var changedHere = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (k, v) in mine)
            if (!JsonNode.DeepEquals(seen[k], v)) { changedHere.Add(k); result[k] = v?.DeepClone(); }
        theirs = disk.Where(kv => !changedHere.Contains(kv.Key) && !JsonNode.DeepEquals(seen[kv.Key], kv.Value)).Select(kv => kv.Key).ToList();
        return result;
    }

    /// Takes the fields another copy saved (<paramref name="names"/>) into this one.
    void TakeOver(JsonObject result, IEnumerable<string> names)
    {
        var taken = new List<string>();
        foreach (string n in names)
        {
            var prop = typeof(StudioConfig).GetProperty(n);
            if (prop is not { CanWrite: true } || prop.IsDefined(typeof(JsonIgnoreAttribute), true)) continue;
            try
            {
                object? value = result[n].Deserialize(prop.PropertyType);
                if (value is List<DeployTarget> targets) value = SameTargets(targets);
                prop.SetValue(this, value);
                taken.Add(n);
            }
            catch (JsonException) { }   // a field this build reads differently: this copy keeps its own value
        }
        if (taken.Count > 0) TakenOver?.Invoke(taken);
    }

    /// The settings a save took over from another copy of the app, by field name: what shows them is drawn again.
    public event Action<IReadOnlyList<string>>? TakenOver;

    /// The targets as saved, with the objects this copy has already (by folder): the Settings rows hold them.
    List<DeployTarget> SameTargets(List<DeployTarget> saved)
    {
        var have = Targets ?? [];
        return saved.Select(s =>
        {
            if (have.Find(t => PathsEqual.Same(t.Path, s.Path)) is not { } t) return s;
            (t.Name, t.Layout, t.Enabled, t.AutoAdded) = (s.Name, s.Layout, s.Enabled, s.AutoAdded);
            return t;
        }).ToList();
    }
}

/// A clash the user answered (Keep both, Keep as is, Let “B” win), kept across restarts: the mods in it (folder
/// names, sorted) and the files they clash on, as a count and a hash of the sorted paths. When the mods clash on
/// other files later (one was updated), the hash no longer matches and the clash is asked about again.
public sealed class KeptClash
{
    public List<string> Mods { get; set; } = [];
    public int Files { get; set; }
    public string Hash { get; set; } = "";
}

/// Where the main window was (device pixels, as Form.Bounds gives them) and whether it was maximised.
public sealed class SavedWindow
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
}
