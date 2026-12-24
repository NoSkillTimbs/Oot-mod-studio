using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OotModStudio.Mods;

/// Metadata stored in &lt;library&gt;/&lt;mod&gt;/mod.json. "Pieces" leaves room for per-equipment skins (built later).
public sealed class ModInfo
{
    public string Name { get; set; } = "";
    public string? Author { get; set; }
    public string? Version { get; set; }
    public string? Description { get; set; }
    public string? TargetCharacter { get; set; }          // e.g. Player_Adult, set by the import pipeline
    public Dictionary<string, string> Pieces { get; set; } = []; // equipment slot -> romfs path (future)
    public string? ImportedFrom { get; set; }             // the package file/folder name when the mod came from someone else
    public bool? Imported { get; set; }                   // which Mods tab it's on (null: worked out, see LibraryMod.IsImported)
    public int? GameVersion { get; set; }                 // game version a game-update fix last brought it to (e.g. 120); null: never fixed
}

public sealed class LibraryMod
{
    public required string Folder { get; init; }
    /// Settable so a read of the library again (<see cref="ModLibrary.Reload"/>) refreshes it in the same object:
    /// code that holds a mod (the selected one) keeps holding the one in the list.
    public required ModInfo Info { get; set; }
    public string Name => Path.GetFileName(Folder);
    public string Romfs => Path.Combine(Folder, "romfs");
    public bool Enabled { get; set; }
    /// Imported from a package (shown on the Imported tab) rather than made in the studio (the Personal tab).
    /// Mods imported before this was recorded are recognised by the description the importer wrote.
    public bool IsImported => Info.Imported ?? (Info.ImportedFrom != null || (Info.Description?.StartsWith("Imported from ", StringComparison.Ordinal) ?? false));

    /// romfs-relative paths of every file this mod ships (per-mod RESTBLs and junk excluded).
    /// Always walks the folder (installs and fixes need what is there now); the walk also refreshes <see cref="Facts"/>.
    public List<(string RomfsPath, string FullPath)> Files()
    {
        int gen = ModFacts.GenerationOf(Folder);
        var facts = ModFacts.Scan(Folder);
        ModFacts.Store(Folder, facts, gen);
        return [.. facts.Files];
    }

    /// What the folder held at the last walk, kept until it changes (<see cref="ModFacts.Get"/>): for what is only
    /// shown (row counts, summaries, file lists). Any thread.
    public ModFacts Facts => ModFacts.Get(Folder);

    /// Whole or not at all, and never over a mod.json that couldn't be read (what it holds isn't known then).
    public void SaveInfo() => Workspace.LibraryFile.Save(ModLibrary.InfoOf(Folder), JsonSerializer.Serialize(Info, ModLibrary.Json));
}

/// The folder of mods plus the load order / enabled state (&lt;library&gt;/library.json). Index 0 = highest priority.
public sealed class ModLibrary
{
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    sealed class State { public List<string> Order { get; set; } = []; public List<string> Enabled { get; set; } = []; }

    public string Root { get; }
    /// The mods in load order. A read of the library makes a new list, so one being gone through elsewhere (an install)
    /// doesn't change under it.
    public List<LibraryMod> Mods { get; private set; } = [];
    string StateFile => Path.Combine(Root, "library.json");

    public ModLibrary(string root)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        Reload();
    }

    public static bool IsIgnored(string romfsRel)
    {
        string name = Path.GetFileName(romfsRel);
        return name.StartsWith('.') || name is "desktop.ini" or "Thumbs.db" ||
               Workspace.LibraryFile.IsHelperFile(name) ||   // a temp file of an atomic write (LibraryFile's and ModWrites' ".writing"), a set-aside copy, an unfinished mark
               (romfsRel.StartsWith("System/Resource/", StringComparison.Ordinal) && name.StartsWith("ResourceSizeTable.", StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------ library.json: the load order and what is on
    // It has more than one writer (this window, the command line, a text editor). Every save reads the file again
    // under a cross-process lock and, when it changed since this library last read or wrote it, puts only this
    // library's own changes on top of it (LibraryList.Merge): a stale copy is never written (review D6). The file is
    // read and written through LibraryFile: atomic writes, and an unreadable list is never taken for an empty one.

    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// The list as this library last read or wrote it: what its own changes are worked out from.
    ListState _seen = new([], []);
    /// The file's content at that moment ("F:" + text, "M" missing, "U" unreadable): a save compares it with the file.
    string _seenKey = "M";
    /// library.json's time and size at that moment: another writer's change differs (<see cref="ChangedOnDisk"/>).
    (long Ticks, long Length) _stateSeen;
    /// The last read of the file (the token a save needs; Unreadable: <see cref="ListProblem"/>).
    Workspace.LibraryRead? _read;
    /// The user chose a new list in place of an unreadable one (<see cref="StartNewList"/>).
    bool _startAgain;

    (long, long) StateNow()
    {
        var fi = new FileInfo(StateFile);
        return fi.Exists ? (fi.LastWriteTimeUtc.Ticks, fi.Length) : (0, 0);
    }

    /// library.json was changed on disk by someone else (the command line, another window, a text editor) since this
    /// library read or wrote it: what is on and the order may differ from <see cref="Mods"/>.
    public bool ChangedOnDisk
    {
        get { try { return StateNow() != _stateSeen; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } }
    }

    /// library.json couldn't be read (bad JSON, cut short, held open by another program), in a sentence for the user;
    /// null when it read or isn't there. While set, the list shown is the mods' folders with none on, and nothing is
    /// saved over the file (a save throws <see cref="Workspace.LibraryFileUnreadableException"/>) until
    /// <see cref="StartNewList"/>.
    public string? ListProblem => _read is { Unreadable: true } r
        ? $"The mod list (library.json) couldn't be read ({r.Reason}), so the mods are shown in name order with none switched on, and the list isn't saved over"
          + (r.SetAsideCopy != null ? $". A copy of it was kept as {Path.GetFileName(r.SetAsideCopy)} in {Root}." : ": close any program that has library.json open, then try again.")
        : null;

    /// The user was told (<see cref="ListProblem"/>) and wants a new list in place of the unreadable one: the next save
    /// writes it. False, and saves stay refused, when the damaged file's bytes couldn't be kept aside (it was held open,
    /// so it may well be fine; reading it again once it is free shows it). True when there was nothing to accept.
    public bool StartNewList()
    {
        if (_read is not { Unreadable: true } r) return true;
        if (Workspace.LibraryFile.ReplaceKept(r) is null) return false;
        _startAgain = true;
        return true;
    }

    /// A change of this library's that no longer applied when it was put on top of someone else's (the mod was taken
    /// out meanwhile), in a plain sentence: raised after the save or read that found it, on that thread.
    public static event Action<ModLibrary, string>? ListNote;

    /// The sentences of the last save or read (see <see cref="ListNote"/>); empty when everything applied.
    public IReadOnlyList<string> LastNotes { get; private set; } = [];

    /// The list as this library holds it now.
    ListState Current() => new(Mods.Select(m => m.Name), Mods.Where(m => m.Enabled).Select(m => m.Name));

    /// What is on disk: the read of library.json, its text, the list it makes with the mod folders that are there
    /// (listed ones in its order, then unlisted ones by name), and those folders by name.
    sealed record Disk(Workspace.LibraryRead Read, string? Text, ListState List, Dictionary<string, string> Folders)
    {
        public string Key => Read.Found ? "F:" + Text : Read.Missing ? "M" : "U";
    }

    Disk ReadDisk()
    {
        string? text = null;
        var read = Workspace.LibraryFile.Read(StateFile, s => { text = s; return JsonSerializer.Deserialize<State>(s) ?? throw new InvalidDataException("the file holds no mod list"); });
        var st = read.Found ? read.Value! : new State();
        var folders = new Dictionary<string, string>(Names);
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            // the studio's own install folders (merged archives, the size table) are not mods
            if (Path.GetFileName(dir).StartsWith('.') || Path.GetFileName(dir).StartsWith("~OoT Mod Studio", StringComparison.OrdinalIgnoreCase) || !(Directory.Exists(Path.Combine(dir, "romfs")) || Directory.Exists(Path.Combine(dir, "exefs")))) continue;   // code-patch-only mods (exefs/ alone) count
            folders.TryAdd(Path.GetFileName(dir), dir);
        }
        // known order first (spelled as the folder is), new mods appended (lowest priority) alphabetically
        var order = (st.Order ?? []).Where(n => n != null && folders.ContainsKey(n)).Select(n => Path.GetFileName(folders[n])).Distinct(Names).ToList();
        var listed = new HashSet<string>(order, Names);
        order.AddRange(folders.Keys.Where(n => !listed.Contains(n)).Order(Names));
        var on = new HashSet<string>((st.Enabled ?? []).Where(n => n != null), Names);
        return new Disk(read, text, new ListState(order, order.Where(on.Contains)), folders);
    }

    /// Makes <see cref="Mods"/> the list <paramref name="list"/>, keeping the objects of mods it already holds (code
    /// that holds one, such as the selected mod, keeps holding the one in the list). <paramref name="refreshInfo"/>:
    /// read each kept mod's mod.json again (a read of the library); new ones are always read.
    void Rebuild(ListState list, Dictionary<string, string> folders, bool refreshInfo)
    {
        var held = new Dictionary<string, LibraryMod>(Names);
        foreach (var m in Mods) held.TryAdd(m.Name, m);
        var next = new List<LibraryMod>();
        foreach (string n in list.Order)
        {
            if (!folders.TryGetValue(n, out var dir)) continue;
            if (held.TryGetValue(n, out var m) && string.Equals(m.Folder, dir, StringComparison.OrdinalIgnoreCase)) { if (refreshInfo) m.Info = ReadInfo(dir); }
            else m = new LibraryMod { Folder = dir, Info = ReadInfo(dir) };
            m.Enabled = list.Enabled.Contains(n);
            next.Add(m);
        }
        Mods = next;
    }

    internal static Workspace.LibraryRead<ModInfo> InfoOf(string dir) =>
        Workspace.LibraryFile.Read(Path.Combine(dir, "mod.json"), s => JsonSerializer.Deserialize<ModInfo>(s) ?? new ModInfo { Name = Path.GetFileName(dir) });

    static ModInfo ReadInfo(string dir) => InfoOf(dir).ValueOr(new ModInfo { Name = Path.GetFileName(dir) });

    /// (the file's time and size are taken before it is read: a write after that is seen as a change)
    void Seen(Disk disk)
    {
        _read = disk.Read;
        _seenKey = disk.Key;
        _seen = disk.List;
    }

    void Say(IReadOnlyList<string> notes)
    {
        LastNotes = notes;
        foreach (var n in notes) ListNote?.Invoke(this, n);
    }

    /// Reads the mod folders and library.json again. Changes this library holds that weren't saved yet (a mod
    /// switched on and not saved) are kept on top of what was read, the same way a save keeps them
    /// (<see cref="LibraryList.Merge"/>): a read of the library never drops the user's change.
    public void Reload()
    {
        var mine = Current();
        var seen = _seen;
        bool pending = !mine.SameAs(seen);
        try { _stateSeen = StateNow(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var disk = ReadDisk();
        Seen(disk);
        var list = disk.List;
        IReadOnlyList<string> notes = [];
        if (pending)
        {
            var merged = LibraryList.Merge(seen, mine, disk.List);
            list = merged.Result;
            notes = merged.Notes;
        }
        Rebuild(list, disk.Folders, refreshInfo: true);
        Say(notes);
    }

    /// Writes the load order and what is on. Under the library's lock (<see cref="LibraryList.Hold"/>; another writer
    /// holding it past a few seconds: <see cref="LibraryListBusyException"/>), library.json is read again; when someone
    /// else changed it since this library last read or wrote it, only this library's own changes are put on top of
    /// it and <see cref="Mods"/> becomes the result (a change that no longer applies is said: <see cref="ListNote"/>).
    /// Refused, writing nothing, when the file can't be read (<see cref="Workspace.LibraryFileUnreadableException"/>;
    /// see <see cref="ListProblem"/>). The write is atomic.
    public void Save()
    {
        IReadOnlyList<string> notes = [];
        using (LibraryList.Hold(Root))
        {
            var disk = ReadDisk();
            if (disk.Read.Unreadable)
            {
                _read = disk.Read;
                if (!_startAgain || Workspace.LibraryFile.ReplaceKept(disk.Read) is not { } kept) throw new Workspace.LibraryFileUnreadableException(disk.Read);
                Write(kept, Current());   // the new list: the one shown
                _startAgain = false;
                return;
            }
            var mine = Current();
            var result = mine;
            if (disk.Key != _seenKey)
            {
                var merged = LibraryList.Merge(_seen, mine, disk.List);
                result = merged.Result;
                notes = merged.Notes;
                Rebuild(result, disk.Folders, refreshInfo: false);
            }
            Write(disk.Read, result);
        }
        Say(notes);
    }

    /// <see cref="Save"/> without the throw: false and why, in a plain sentence, when nothing was written.
    public bool TrySave(out string? problem)
    {
        try { Save(); problem = null; return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem = e.Message; return false; }
    }

    void Write(Workspace.LibraryRead read, ListState list)
    {
        string text = JsonSerializer.Serialize(new State { Order = [.. list.Order], Enabled = [.. list.Order.Where(list.Enabled.Contains)] }, Json);
        Workspace.LibraryFile.Save(read, text);
        _read = read;
        _seenKey = "F:" + text;
        _seen = list;
        try { _stateSeen = StateNow(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// The mods in another order (or without some): not saved.
    public void SetOrder(IEnumerable<LibraryMod> mods) => Mods = [.. mods];

    public LibraryMod Get(string name) => Mods.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                                          ?? throw new ArgumentException($"No mod named '{name}' in {Root}");

    /// The mod in the list that <paramref name="mod"/> stands for: itself, or the one of its name after a read of the
    /// library made new objects. Throws (plain words) when it was taken out of the library meanwhile.
    LibraryMod InList(LibraryMod mod) =>
        Mods.Contains(mod) ? mod
        : Mods.FirstOrDefault(m => m.Name.Equals(mod.Name, StringComparison.OrdinalIgnoreCase))
          ?? throw new ArgumentException($"“{mod.Name}” isn't in the library any more (it was taken out outside the app).");

    /// Switches the named mods on or off and saves. Every name is checked first: an unknown one changes nothing.
    public void SetEnabled(IEnumerable<string> names, bool on)
    {
        var mods = names.Select(Get).ToList();
        foreach (var m in mods) m.Enabled = on;
        Save();
    }

    public void Move(LibraryMod mod, int newIndex)
    {
        mod = InList(mod);
        Mods.Remove(mod);
        Mods.Insert(Math.Clamp(newIndex, 0, Mods.Count), mod);
        Save();
    }

    /// Renames the mod's folder and display name, keeping its place in the load order and its on/off state.
    public LibraryMod Rename(LibraryMod mod, string newName)
    {
        mod = InList(mod);
        string folder = Path.Combine(Root, SafeName(newName));
        if (!folder.Equals(mod.Folder, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(folder)) throw new IOException($"A mod called '{Path.GetFileName(folder)}' already exists");
            Directory.Move(mod.Folder, folder);
        }
        mod.Info.Name = newName;
        var renamed = new LibraryMod { Folder = folder, Info = mod.Info, Enabled = mod.Enabled };
        Mods[Mods.IndexOf(mod)] = renamed;
        renamed.SaveInfo();
        Save();
        return InList(renamed);
    }

    public LibraryMod Create(string name)
    {
        string folder = Path.Combine(Root, SafeName(name));
        if (Directory.Exists(folder)) throw new IOException($"A mod called '{Path.GetFileName(folder)}' already exists");
        Directory.CreateDirectory(Path.Combine(folder, "romfs"));
        var m = new LibraryMod { Folder = folder, Info = new ModInfo { Name = name } };
        m.SaveInfo();
        Mods.Add(m);
        Save();
        return InList(m);
    }

    /// Packs the mod into a .zip holding one folder, &lt;mod&gt;/ (its romfs/, exefs/ and records inside), ready to drop
    /// into an emulator's game folder (…\load\&lt;title id&gt;\&lt;mod&gt;\romfs): emulators read a mod from a folder of its
    /// own there, and ignore a romfs/ put straight into the game folder (the zip held
    /// romfs/ at its top, and an unzipped export loaded nothing). The app's own import finds the romfs at any depth.
    public string Export(LibraryMod mod, string zipPath)
    {
        string top = ExportFolderName(mod);
        string tmp = zipPath + Workspace.LibraryFile.WritingSuffix;
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            // not the backups, and not the files LibraryFile keeps beside a side-file (temp files, set-aside copies, marks)
            foreach (var f in Directory.EnumerateFiles(mod.Folder, "*", SearchOption.AllDirectories).Where(f => !Path.GetRelativePath(mod.Folder, f).StartsWith(Backups.FolderName, StringComparison.OrdinalIgnoreCase) && !Workspace.LibraryFile.IsHelperFile(f)))
                zip.CreateEntryFromFile(f, top + "/" + Path.GetRelativePath(mod.Folder, f).Replace('\\', '/'), CompressionLevel.Optimal);
        File.Move(tmp, zipPath, overwrite: true);   // a failed export leaves the earlier zip as it was
        return zipPath;
    }

    /// The one folder an exported zip holds: the mod's folder name.
    public static string ExportFolderName(LibraryMod mod) => SafeName(mod.Name);

    /// Where an exported mod's folder goes, in one plain sentence (the export's finished message).
    public static string WhereItGoes(string folder) =>
        $"Unzip it and put the “{folder}” folder (the one holding romfs) inside the emulator's folder for this game, for example …\\load\\{DeployTarget.TitleId}\\{folder}\\romfs; a romfs folder put straight into …\\load\\{DeployTarget.TitleId} is ignored.";

    public static string SafeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().Trim('.');
        return name.Length == 0 ? "Mod" : name;
    }
}
