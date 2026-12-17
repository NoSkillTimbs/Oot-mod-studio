using OotModStudio.Games;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import;
using OotModStudio.Import.Source;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

// OWNER: C
/// Drag files or folders anywhere onto the window. Each kind of file goes where it belongs: a mod package is
/// imported as a new mod; a texture or a model file goes into the working mod with no dialog (a toast offers Undo
/// and Change mod); with no working mod the chip menu opens. The hint over the window names where the drop goes.
public sealed partial class MainForm
{
    Label? _dropHint;

    void EnableDrop()
    {
        _dropHint = new Label
        {
            Text = "Drop to import", Dock = DockStyle.Top, Height = 34, Visible = false, TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.TitleFont(12f),
        };
        Controls.Add(_dropHint);
        _dropHint.BringToFront();
        Hook(this);

        void Hook(Control c)
        {
            c.AllowDrop = true;
            c.DragEnter += OnDragEnter;
            c.DragOver += OnDragEnter;
            c.DragLeave += (_, _) => ShowDropHint(null);
            c.DragDrop += OnDragDrop;
            c.ControlAdded += (_, e) => { if (e.Control != null) Hook(e.Control); };
            foreach (Control child in c.Controls) Hook(child);
        }
    }

    static string[] Dropped(DragEventArgs e) => e.Data?.GetData(DataFormats.FileDrop) as string[] ?? [];

    void OnDragEnter(object? sender, DragEventArgs e)
    {
        var files = Dropped(e);
        if (files.Length == 0) { e.Effect = DragDropEffects.None; return; }
        e.Effect = DragDropEffects.Copy;
        ShowDropHint(files.Length == 1 ? DropHintFor(HoverKind(files[0]), PeekWorkingMod()?.Name) : $"Drop {files.Length} items to import them");
    }

    void ShowDropHint(string? text)
    {
        if (_dropHint == null) return;
        if (text == null) { _dropHint.Visible = false; return; }
        _dropHint.Text = text;
        _dropHint.BackColor = Theme.Gold;
        _dropHint.ForeColor = Theme.Back;
        _dropHint.Visible = true;
        _dropHint.BringToFront();
    }

    /// The drop kind of a path (the strings <see cref="DropHintFor"/> knows), from <see cref="FileIdentification"/>.
    internal static string Kind(string path) => KindOf(FileIdentification.Identify(path));

    /// "folder", "zip" (a mod package), "nup", "model" / "texture" (game files), "source-model" (a model file, or a
    /// folder / archive with no mod in it that holds one), "image", "animation" (Havok, or an animation-only FBX / glTF /
    /// DAE), "3ds", "other".
    internal static string KindOf(FileIdentity id) => id.Kind switch
    {
        FileKind.FolderMod => "folder",
        FileKind.ArchiveMod => "zip",
        FileKind.NupDump => "nup",
        FileKind.GameModel => "model",
        FileKind.GameTexture => "texture",
        FileKind.HavokAnimation or FileKind.SourceAnimation => "animation",
        FileKind.SourceModel or FileKind.OtrPack => "source-model",
        FileKind.Image => "image",
        FileKind.Ctr3ds => "3ds",
        _ => "other",
    };

    // the hint is asked for on every mouse move of a drag: the path is looked at once
    (string Path, string Kind)? _hoverKind;
    string HoverKind(string path)
    {
        if (_hoverKind is { } k && k.Path == path) return k.Kind;
        string kind;
        try { kind = Kind(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { kind = "other"; }
        _hoverKind = (path, kind);
        return kind;
    }

    async void OnDragDrop(object? sender, DragEventArgs e)
    {
        ShowDropHint(null);
        _hoverKind = null;
        var files = Dropped(e);
        if (files.Length == 0) return;
        await OpenPaths(files);
    }

    /// Opens a path the way a drop of it goes: a mod package or mod folder is imported as a new mod, a model (or a
    /// folder / archive with no mod in it that holds one) opens the import screen, a texture or game file goes into the
    /// working mod, an animation into the animation import, and so on. For the Mods tab's import bar and "Paste path".
    internal Task OpenPath(string path) => OpenPaths([path]);

    /// "Open with" at startup: once the window is up; what needs the characters (a model, an animation) once they've
    /// been read from the game dump.
    internal void OpenAtStartup(string path) => Shown += async (_, _) => await OpenWhenReady(path);

    /// "Open with" for a window that is up (at startup, once shown: <see cref="OpenAtStartup"/>; from another start
    /// of the app: FromAnotherStart, MainForm.Tray.cs): the path is identified off the window's thread,
    /// and what needs the characters (a model, an animation) waits until they've been read from the game dump. Then it
    /// opens the way a drop of it goes.
    internal async Task OpenWhenReady(string path)
    {
        FileIdentity id;
        try { id = await Task.Run(() => FileIdentification.Identify(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Reject(path, $"{Path.GetFileName(path)} couldn't be read: {e.Message}"); return; }
        if (NeedsCatalog(id) && _catalog == null) _onCatalogReady.Add(() => BeginInvoke(async () => await OpenPaths([path])));
        else await OpenPaths([path]);
    }

    /// What opens only once the characters have been read from the game dump: a model or an animation.
    internal static bool NeedsCatalog(FileIdentity id) => id.Kind is FileKind.SourceModel or FileKind.OtrPack or FileKind.SourceAnimation or FileKind.HavokAnimation;

    /// Several paths at once (one drop): each identified, the files that travel with a model in the same drop (its
    /// textures, .bin, .mtl, texture folder) going with it instead of being imported on their own.
    async Task OpenPaths(string[] paths)
    {
        IReadOnlyList<FileIdentity> ids;
        try { ids = await Task.Run(() => FileIdentification.IdentifyAll(paths)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Reject(paths[0], $"Couldn't read what was dropped: {ex.Message}"); return; }
        if (ids.Count < paths.Length) Log($"{paths.Length - ids.Count} of the dropped files go with the model dropped with them (its textures and data), not on their own.");
        foreach (var id in ids)
        {
            try { await HandleIdentified(id); }
            catch (Exception ex)
            {
                Log($"Couldn't import {Path.GetFileName(id.Path)}: {ex.Message}");
                Toast(Tone.Bad, $"Couldn't import {Path.GetFileName(id.Path)}: {ex.Message}", new ToastAction("Details", () => OpenActivity()));
            }
        }
        RefreshMods();
    }

    /// A drop that goes nowhere: said in the log and in a toast.
    void Reject(string path, string why)
    {
        Toast(Tone.Warn, why);   // Toast logs it too (it was in Activity twice)
    }

    Task HandleDrop(string path) => HandleIdentified(FileIdentification.Identify(path));

    async Task HandleIdentified(FileIdentity id)
    {
        string path = id.Path;
        switch (id.Kind)
        {
            case FileKind.FolderMod:
            case FileKind.ArchiveMod:
                ShowTab("Mods");
                await ImportMod(path);
                break;
            case FileKind.NupDump:
                _nupPath.Text = path;
                ShowTab("Dump");
                if (!await OpenNup()) break;
                if (string.IsNullOrEmpty(_cfg.GameNup) || !File.Exists(_cfg.GameNup))
                {
                    _cfg.GameNup = path; _cfg.Save();
                    Log("Using it as the game dump.");
                    GameDumpChanged();   // the catalog is built from it now (it was only built at startup)
                    RefreshReadiness();  // a dropped .nup fills the checklist's first row
                    Toast(Tone.Good, $"Game dump set: {Path.GetFileName(path)}");
                }
                break;
            case FileKind.GameModel: await DropModel(path); break;
            case FileKind.GameTexture:
            {
                var mod = await DropMod($"Add the texture {Path.GetFileName(path)}");
                if (mod == null) return;
                string name = Path.GetFileName(path);
                // the game loads Tex/<name>.bntx.zs, packed without a dictionary: a plain .bntx is packed that way here
                bool plain = !name.EndsWith(".zs", StringComparison.OrdinalIgnoreCase);
                bool pack = plain && _studio.HasGame;
                if (pack) name += ".zs";
                // through ModWrites, like every other edit: the mod's previous copy is backed up, the file is written
                // whole or not at all, and the Install button hears that the emulator is now behind
                var target = ModWrites.For(_studio, mod.Folder);
                var bytes = await Task.Run(() => File.ReadAllBytes(path));
                ModWrite written;
                using (var writing = await OpenModWriteAsync(target, $"the texture {name}"))
                {
                    written = pack ? await Task.Run(() => writing.Write("Tex/" + name, bytes)) : writing.WriteRaw("Tex/" + name, bytes);
                    writing.Commit();
                }
                if (written.Backup != null) Log($"Backed up the mod's previous {name} ({written.Backup}).");
                if (plain && !pack) NeedSetup(SetupItem.SizeTable, "Plain .bntx textures are packed the way the game reads them once the size-table data is set up.");
                Log($"Added texture {name} to {mod.Name}{(pack ? " (packed the way the game reads textures)" : "")}");
                DroppedInto(path, $"Added {name} to {mod.Name}", () => UndoWrite(written, _studio));
                break;
            }
            case FileKind.SourceModel or FileKind.OtrPack when id.InContainer:
                Log($"{Path.GetFileName(path)}: {id.Reason}; importing the model.");
                if (Directory.Exists(path)) await ImportSourceModel(id.InnerPath!);
                else await ImportModelFromArchive(id);
                break;
            case FileKind.SourceModel or FileKind.OtrPack: await ImportSourceModel(path); break;
            case FileKind.Image: await DropImageTexture(path); break;
            case FileKind.SourceAnimation:
                Log($"{Path.GetFileName(path)}: {id.Reason}; opening the animation import.");
                await ImportAnimationFile(id.InnerPath ?? path);
                break;
            case FileKind.HavokAnimation: await ImportAnimationFile(path); break;
            case FileKind.Ctr3ds:
                if (_game.Platform == Platform.Ctr)
                {
                    ShowTab("Workshop");
                    if (_modes != null) _modes.OpenCtrFile(path);
                    else Reject(path, $"{Path.GetFileName(path)}: open the Workshop tab, then use Open .zar / .gar / .cmb… there.");
                }
                else Reject(path, $"{Path.GetFileName(path)} is a 3DS file: switch the game (top right) to Ocarina of Time 3D or Majora's Mask 3D, then drop it again.");
                break;
            default:
                Reject(path, $"{Path.GetFileName(path)}: {id.Reason ?? "not a mod, dump, model, animation or texture"}.");
                break;
        }
    }

    /// An animation file (Havok, or an FBX / glTF / DAE / .blend holding only animations): straight into the picked
    /// character's animation list (Models tab: its model's character), else the import window to choose one.
    internal async Task ImportAnimationFile(string path)
    {
        var into = CurrentTabName == "Model files" && _modelAnims.Selected != null ? _modelAnims : _chars.Selected != null ? _chars : null;
        if (into != null) await QuickImportAnimations(into, [path]);
        else OpenAnimationImport(null, path);
    }

    /// A zip / 7z / rar with no mod in it that holds a model: unpacked into the app's temp folder (the model's
    /// textures and data with it) and the model imported from there, as a drop of the model itself would.
    async Task ImportModelFromArchive(FileIdentity id)
    {
        string temp = Path.Combine(AppPaths.Temp, "drop_" + Guid.NewGuid().ToString("N"));
        bool keep = false;
        try
        {
            await Task.Run(() => { Directory.CreateDirectory(temp); ModInspector.ExtractArchive(id.Path, temp); });
            string inner = Path.GetFullPath(Path.Combine(temp, id.InnerPath!.Replace('/', Path.DirectorySeparatorChar)));
            if (!inner.StartsWith(temp + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(inner))
            { Reject(id.Path, $"{Path.GetFileName(id.Path)}: {id.InnerPath} wasn't found in the unpacked archive."); return; }
            var model = await Task.Run(() => FileIdentification.Identify(inner));
            if (model.Kind == FileKind.SourceAnimation)
            {
                keep = true;   // the animation window reads it after this returns
                await ImportAnimationFile(inner);
            }
            else { _fromArchive = id.Path; await ImportSourceModel(inner); }
        }
        finally
        {
            _fromArchive = null;
            if (!keep) try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// A DDS (or PNG, TGA...) dropped: encoded as the game texture of its name, Tex/&lt;name&gt;.bntx.zs, into the mod,
    /// laid out like the game's texture of that name (<see cref="TextureFileImport"/>).
    async Task DropImageTexture(string path)
    {
        if (!_studio.HasGame) { NeedSetup(SetupItem.SizeTable, $"{Path.GetFileName(path)} wasn't added: a texture is packed the way the game reads it once the size-table data is set up."); return; }
        string name = TextureFileImport.NameFor(path);
        var mod = await DropMod($"Add the texture {name}");
        if (mod == null) return;
        var vanilla = _studio.Vanilla;
        TextureFileImport.Result built;
        try
        {
            built = await Task.Run(() => TextureFileImport.Build(path, name,
                vanilla == null ? null : rp => vanilla.Read(rp) is { } raw ? _studio.Game.Decompress(raw, rp) : null));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException)
        { Log($"{Path.GetFileName(path)} wasn't added: {e.Message}"); Toast(Tone.Bad, $"{Path.GetFileName(path)} wasn't added: {e.Message}"); return; }
        var target = ModWrites.For(_studio, mod.Folder);
        ModWrite written;
        using (var writing = await OpenModWriteAsync(target, $"the texture {built.Name}"))
        {
            written = await Task.Run(() => writing.Write(built.RomfsPath, built.Plain));
            writing.Commit();
        }
        if (written.Backup != null) Log($"Backed up the mod's previous {built.Name} ({written.Backup}).");
        Log($"Added texture {built.Name} ({built.Width}x{built.Height}, BC7 {(built.Srgb ? "sRGB" : "linear")}{(built.GameFormat != null ? $"; the game's is {built.GameFormat}" : "")}) to {mod.Name} from {Path.GetFileName(path)}");
        foreach (var n in built.Notes) Log("  " + n);
        DroppedInto(path, $"Added {built.Name} to {mod.Name}", () => UndoWrite(written, _studio));
    }

    // ------------------------------------------------------------------ FBX / glTF / OBJ upload

    /// Copies a source model (and its texture folder) into the mod with a terminal progress bar, and says where the
    /// converted game file goes. The converter itself is the model import pipeline (milestone 4).
    async Task ImportSourceModel(string path)
    {
        // a ModLoader64 .pak: the model inside (picked when there are several) is what the mod keeps and imports
        if (Import.Source.N64.Ml64Pak.IsPak(path))
        {
            if (await UnpackPakModel(path) is not { } unpacked) return;
            path = unpacked;
        }
        else if (Path.GetExtension(path).Equals(".pak", StringComparison.OrdinalIgnoreCase))
        {
            // an Unreal Engine or Quake .pak (often gigabytes): not copied into the mod, only said
            Say($"{Path.GetFileName(path)} isn't a ModLoader64 pak. Only ModLoader64 .pak files can be imported (Unreal Engine and Quake paks are other formats).");
            return;
        }
        // one at a time: a second file dropped while the first is still being copied would move the first one's
        // copy aside from under it
        if (_importingSource || _jobs.IsRunning(SourceImportJob))
        { Say($"{Path.GetFileName(path)} not imported: another model is still being copied into a mod. Drop it again when that has finished."); return; }
        _importingSource = true;
        try { await ImportSourceModelOnce(path); }
        finally { _importingSource = false; }
    }

    bool _importingSource;
    /// The archive the model being imported came out of.
    string? _fromArchive;

    /// A dropped model that is another outfit of the one a mod already puts on Adult Link: "Use it for a tunic?". The tunic
    /// picked, "" for replacing the model as any drop does, null: cancelled. Nothing is asked otherwise.
    (string? Tunic, string? Source) AskTunic(string path, string modRoot)
    {
        const string goron = "Goron tunic", zora = "Zora tunic", replace = "Replace the model";
        if (WornBy(modRoot) is not { } source || !OutfitOf(path, _fromArchive, source)) return ("", null);
        using var q = Shell2.Confirm.Build(this, "Use it for a tunic?",
            $"{Path.GetFileNameWithoutExtension(_fromArchive ?? path)} looks like another outfit of {Path.GetFileNameWithoutExtension(source)}, which this mod already puts on Adult Link.\r\n\r\nShow it when Link wears the Goron or Zora tunic, or replace the model?", goron, zora, replace);
        q.ShowDialog(this);
        return (q.Answer switch { goron => "Goron", zora => "Zora", replace => "", _ => null }, source);
    }

    /// The model file a mod's import onto Adult Link was made from; null: none, or it is gone.
    internal static string? WornBy(string modRoot)
    {
        try
        {
            return BuildRecords.ForMod(modRoot).Where(r => r.Key.StartsWith("Model/Player_Adult.", StringComparison.OrdinalIgnoreCase)).Select(r => r.Value.Build)
                .FirstOrDefault(b => b is { Item: null, Source: { } s } && !Import.Swap.SwapBuild.IsSwap(b) && File.Exists(s))?.Source;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    /// By the names of the files, or of the archives both came in.
    internal static bool OutfitOf(string path, string? archive, string source) =>
        Outfits.SameCharacter(Path.GetFileNameWithoutExtension(path), Path.GetFileNameWithoutExtension(source))
        || archive != null && Outfits.ArchiveOf(source) is { } its && Outfits.SameCharacter(Path.GetFileNameWithoutExtension(archive), Path.GetFileNameWithoutExtension(its));

    /// The character a dropped or opened model file starts on in the import screen: the one picked on the Characters
    /// tab while that tab is in view (the user can see the pick), else none, and the screen detects it from the file.
    /// The Characters tab's selection used to count from every tab, so a Malon edit dropped on Models opened on Link.
    internal static string? ImportTargetFor(string? tab, Catalog.CatalogEntry? charactersPick) => tab is "Characters" or "Models" ? charactersPick?.Id : null;

    async Task ImportSourceModelOnce(string path)
    {
        // an item, not a character (MainForm.ItemImport.cs): on the Items tab "Which item is this for?"; elsewhere a
        // file that looks like a prop asks first instead of opening the character screen (it would become the body)
        var (route, read) = await RouteDroppedModel(path);
        if (route == null) return;
        if (route == "item")
        {
            if (AskWhichItem(path) is { } forItem) await UseOwnModel(forItem, path, read);
            return;
        }
        string? targetId = ImportTargetFor(CurrentTabName, _modelsTab.Shown == _charsView ? _chars.Selected : null);
        var target = targetId != null ? _catalog?.Get(targetId) : null;
        var mod = await DropMod(target != null ? $"Import {Path.GetFileName(path)} for {target.DisplayName}" : $"Import {Path.GetFileName(path)}");
        if (mod == null) return;
        if (target == null || target.Id == "Player_Adult")
        {
            var (tunic, worn) = await Task.Run(() => WornBy(mod.Folder)) != null ? AskTunic(path, mod.Folder) : ("", null);
            if (tunic == null) return;
            if (tunic.Length > 0)
            {
                await OpenImportScreen(worn!, "Player_Adult", mod, original: FileIdentification.OriginOf(worn!), tunic: (tunic, new TunicLook(_fromArchive ?? path)));
                return;
            }
        }
        string stem = Path.GetFileNameWithoutExtension(path);
        string staging = Path.Combine(mod.Folder, "source", stem);
        // the mod keeps one copy of its source: the previous one (copies of files kept elsewhere) is replaced
        string sourceRoot = Path.Combine(mod.Folder, "source");
        // re-importing the copy the mod already keeps: use it as it is
        if (Path.GetFullPath(path).StartsWith(Path.GetFullPath(sourceRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            await OpenImportScreen(path, targetId, mod);
            return;
        }
        // ...moved aside, never deleted: it may be the only copy of a model someone worked on
        string? aside = null;
        if (Directory.Exists(sourceRoot))
        {
            // a folder of its own even when two imports (or a file backup) land in the same second
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string holder = Path.Combine(mod.Folder, Backups.FolderName, stamp);
            for (int i = 2; Directory.Exists(Path.Combine(holder, "source")); i++) holder = Path.Combine(mod.Folder, Backups.FolderName, $"{stamp}-{i}");
            aside = Path.Combine(holder, "source");
            try
            {
                Directory.CreateDirectory(holder);
                Directory.Move(sourceRoot, aside);
                Log($"Moved {mod.Name}'s previous source copy to {aside}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log($"Import stopped: couldn't move {mod.Name}'s previous source copy aside ({ex.Message}). Nothing was changed; close whatever has files in {sourceRoot} open and try again.");
                return;
            }
        }
        // the model plus what travels with it (FileIdentification.CompanionFiles): its images, .bin and .mtl, its texture
        // folders, and the files it names, in the layout it reads them from
        var files = new List<(string src, string rel)> { (path, Path.GetFileName(path)) };
        files.AddRange(await Task.Run(() => FileIdentification.CompanionFiles(path)));
        files = files.DistinctBy(f => f.rel, StringComparer.OrdinalIgnoreCase).ToList();
        long total = Math.Max(1, files.Sum(f => new FileInfo(f.src).Length));
        Log($"Uploading {Path.GetFileName(path)} ({files.Count} file(s), {total / 1048576.0:F1} MB){(target != null ? $" for {target.DisplayName}" : "")} into {mod.Name}");
        Exception? failure = null;
        var outcome = await _jobs.Run(SourceImportJob, "Upload", job => Task.Run(() =>
        {
            try
            {
                long done = 0;
                var buf = new byte[1 << 20];
                foreach (var (src, rel) in files)
                {
                    var dest = Path.Combine(staging, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    using var i = File.OpenRead(src); using var o = File.Create(dest);
                    int n;
                    while ((n = i.Read(buf, 0, buf.Length)) > 0)
                    {
                        job.Token.ThrowIfCancellationRequested();
                        o.Write(buf, 0, n); done += n;
                        job.Report(done / (double)total, rel);
                    }
                }
                // where the user's file is, so what is found beside it (a Ship of Harkinian pack's oot.o2r) still is
                FileIdentification.WriteOrigin(staging, path);
                if (_fromArchive is { } archive) Outfits.WriteArchive(staging, archive);
                job.Report(1, "done");
            }
            catch (Exception e) when (e is not OperationCanceledException) { failure = e; throw; }
        }), new JobOptions(Terminal: true));
        if (outcome != JobOutcome.Done)
        {
            // the copy stopped part-way: what was copied is removed and the previous source copy is put back, so the
            // mod is as it was before the drop
            try { if (Directory.Exists(sourceRoot)) Directory.Delete(sourceRoot, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"  the part that was copied is still in {sourceRoot} ({ex.Message})."); }
            if (aside != null)
            {
                try
                {
                    if (!Directory.Exists(sourceRoot)) { Directory.Move(aside, sourceRoot); Log($"  {mod.Name}'s previous source copy is back in {sourceRoot}."); }
                    else Log($"  {mod.Name}'s previous source copy is in {aside}: move it back to {sourceRoot} by hand once that folder can be removed.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"  {mod.Name}'s previous source copy couldn't be put back ({ex.Message}); it is in {aside}."); }
            }
            Say(outcome == JobOutcome.Cancelled ? $"Upload of {Path.GetFileName(path)} cancelled. Nothing in {mod.Name} was changed."
                : $"Upload of {Path.GetFileName(path)} failed{(failure != null ? ": " + failure.Message : "")}. The original file is untouched at {path}.");
            return;
        }
        Log($"Source saved to: {staging}");
        // with no character picked yet, the file name depends on the one chosen in the import screen
        if (targetId != null) Log($"Converted model goes to: {Path.Combine(mod.Romfs, "Model", $"{targetId}.{targetId}.bfres.zs")}");
        RefreshMods();
        // the screen watches the user's own file (re-reading when they save it), not the copy kept in the mod
        await OpenImportScreen(Path.Combine(staging, Path.GetFileName(path)), targetId, mod, original: path);
    }



    async Task DropModel(string path)
    {
        if (!_studio.HasGame) { NeedSetup(SetupItem.SizeTable, $"{Path.GetFileName(path)} wasn't added: a model file needs the size-table data first."); return; }
        string rp = "Model/" + Path.GetFileName(path);
        var vanilla = _studio.Vanilla;
        // the game's name for it when that is plain: another case, no ".zs", the model name once (one match only)
        // without the dump no name matches: it said "doesn't match a game model name" for every file
        if (vanilla == null) { NeedSetup(SetupItem.GameDump, $"{Path.GetFileName(path)} wasn't added: set your game dump first, so the studio can tell which game model it replaces."); return; }
        if (vanilla.Resolve(rp) is not { } resolved)
        {
            // asked, not refused: the user picks the game model it replaces (it used to say "rename it")
            var hint = vanilla.SuggestPath(rp);
            if (GameModelPicker.Pick(this, Path.GetFileName(path), GameModelPicker.Models(vanilla.Paths), hint) is not { } picked) return;
            resolved = picked;
        }
        if (resolved != rp) Log($"{Path.GetFileName(path)} replaces {resolved} (the game's name for it).");
        rp = resolved;
        List<SwapNote> notes = [];
        bool checkedOk = false;
        await _jobs.Run("check-model", "Check model", _ => Task.Run(() =>
        {
            if (!_studio.EnsureExternalStrings()) throw new InvalidOperationException("The game dump is needed to read OoT model names.");
            var original = vanilla.Read(rp) ?? throw new FileNotFoundException($"{rp} isn't in the game dump.");
            notes = ItemSwap.Check(_studio.Game.Decompress(original, rp), _studio.ReadPlain(path, rp), vanilla.Exists);
            checkedOk = true;
        }), Exclusive);
        if (!checkedOk) return;   // the check failed (logged) or another job was running
        bool problems = notes.Any(n => n.Severity == SwapSeverity.Problem);
        var mod = await DropMod($"Replace {Describe.Path(rp)}");
        if (mod == null) return;
        if (!_studio.Library.Mods.Contains(mod)) { Toast(Tone.Warn, $"{mod.Name} isn't in your mod library, so a model file can't be added to it. Choose a library mod as the working mod."); return; }
        string dest = Path.Combine(mod.Romfs, rp.Replace('/', Path.DirectorySeparatorChar));
        // in a write session: it waits for an install that is copying, and installs wait for it
        IReadOnlyDictionary<string, byte[]?> before;
        List<string> written;
        using (var writing = await OpenModWriteAsync(ModWrites.For(_studio, mod.Folder), $"the model {Path.GetFileName(path)}"))
        {
            // what the mod had there before, so Undo can put it back (or remove the file when it is new)
            before = DropUndo.Snapshot([dest]);
            written = [.. ItemSwap.Apply(_studio.Library, mod.Name, rp, path, _studio.Game, vanilla, notes)];
            writing.Commit();
        }
        SaveLibraryList();
        foreach (var n in notes.Where(n => n.Severity != SwapSeverity.Info)) Log($"  [{n.Severity}] {n.Text}");
        Log($"Added {Path.GetFileName(path)} to {mod.Name} ({written.Count} file)");
        // the check's problems are said with the result (they used to be read in the chooser before picking)
        string said = $"Added {Path.GetFileName(path)} to {mod.Name}" + (problems ? $" · {notes.Count(n => n.Severity == SwapSeverity.Problem)} problem(s), see Details" : "");
        // Undo puts back the mod's own copy, or removes the file when the mod didn't have it
        DroppedInto(path, said, () => DropUndo.Restore(before, written, _studio), problems ? Tone.Warn : Tone.Good);
        // a Switch Toolbox file repaired on the way in (or not): one line of its own (ToolboxRepair)
        foreach (var n in notes.Where(n => ToolboxRepair.IsRepairLine(n.Text))) Toast(n.Severity == SwapSeverity.Info ? Tone.Info : Tone.Warn, n.Text);
        RefreshMods();
    }

    /// The mod a dropped file goes into: the working mod, with no dialog (an imported one asks once; with none the
    /// chip menu opens), as the library mod when it is one.
    async Task<LibraryMod?> DropMod(string what)
    {
        if (await WorkingModOrAsk(what) is not { } t) return null;
        return LibraryModAt(t.Root) ?? new LibraryMod { Folder = t.Root, Info = new ModInfo { Name = t.Name } };
    }

    /// A drop went into the working mod: a toast says where, with [Undo] (when it can be undone) and [Change mod]
    /// (undoes it, asks for another mod, and drops the file again there).
    void DroppedInto(string path, string said, Action undo, Tone tone = Tone.Good)
    {
        void Undo()
        {
            try { undo(); Toast(Tone.Info, "Undone: " + said[0].ToString().ToLowerInvariant() + said[1..]); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Toast(Tone.Bad, "Couldn't undo it: " + e.Message); }
            RefreshMods(); RefreshModFiles(); RefreshInstallState();
        }
        async Task<bool> PickOther()
        {
            string before = _cfg.ModRoot ?? "";
            return await PickWorkingMod("Put it in which mod instead?") is { } other && !other.Equals(before, StringComparison.OrdinalIgnoreCase);
        }
        async Task DropAgain()
        {
            try { await HandleDrop(path); }
            catch (Exception ex) { Log($"Couldn't import {Path.GetFileName(path)}: {ex.Message}"); Toast(Tone.Bad, $"Couldn't import {Path.GetFileName(path)}: {ex.Message}"); }
        }
        Toast(tone, said, DropToastActions(Undo, PickOther, DropAgain, tone == Tone.Warn ? () => OpenActivity() : null));
    }

    /// Puts back what a write replaced (its backup), or removes the file it added. In a write session (WRITE-B2):
    /// with <paramref name="studio"/> (the window's) it waits for an install that is copying, holds the install
    /// countdown and is announced like any write. On the window's thread the wait is the small "Waiting for the
    /// install" dialog; "Don't write" there throws ModWriteRefusedException (an IOException: "Couldn't undo it: …").
    internal static void UndoWrite(ModWrite w, Studio? studio = null)
    {
        using var writing = ModWrites.Open(studio, w.Mod, "the undo");
        writing.Undo(w);
        writing.Commit();
    }

    /// A drop's toast links: [Undo]; [Change mod] (another mod is picked: this drop is undone and the file dropped
    /// again there; none picked: nothing changes); [Details] when the drop has problems to read.
    internal static ToastAction[] DropToastActions(Action undo, Func<Task<bool>> pickOther, Func<Task> dropAgain, Action? details)
    {
        var actions = new List<ToastAction>
        {
            new("Undo", undo),
            new("Change mod", async () =>
            {
                if (!await pickOther()) return;
                undo();
                await dropAgain();
            }),
        };
        if (details != null) actions.Add(new("Details", details));
        return [.. actions];
    }

    /// One row of the chooser: a library mod, said the way the pop-up chooser on the other tabs says it
    /// (<see cref="ModPicker"/>: the Workshop mod first and marked).
    internal sealed record ModChoice(LibraryMod Mod, bool Workshop)
    {
        public override string ToString() => Mod.Name + (Workshop ? "   ✎ working on it" : "") + (Mod.IsImported ? "   (imported)" : "");
    }

    /// The "Choose a mod" window, apart from MainForm so it can be built and read without one. A list, not a typed
    /// box: a typo or a half-edited name used to become a new mod without asking. A new mod is the explicit
    /// "New mod…" entry, which asks for its name.
    internal static class ModChooser
    {
        internal const string NewMod = "New mod…";

        /// <param name="action">The OK button's text: what happens ("Import into this mod", "Add the texture").</param>
        internal static Form Build(string message, IReadOnlyList<ModChoice> choices, ModChoice? first, string action, out ComboBox combo, out Button ok)
        {
            // a FooterDialog: the buttons sit in a footer that can't be cut off, the sizes follow the font
            var f = new FooterDialog { Text = "Choose a mod" };
            var text = new Label { Text = message, AutoSize = false, UseMnemonic = false };
            var pick = new Label { Text = $"Mod (pick one, or {NewMod} to make one):", AutoSize = false, UseMnemonic = false };
            combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            combo.Items.AddRange(choices.Cast<object>().ToArray());
            combo.Items.Add(NewMod);
            combo.SelectedItem = (object?)first ?? NewMod;
            f.Stack(34, (text, 0), (pick, 0), (combo, 0));
            ok = f.AddButton(action, primary: true);
            ok.DialogResult = DialogResult.OK;
            var cancel = f.AddButton("Cancel");
            cancel.DialogResult = DialogResult.Cancel;
            f.AcceptButton = ok; f.CancelButton = cancel;
            var list = combo;
            f.Shown += (_, _) => list.Focus();
            return f;
        }

        /// What was chosen after OK: the mod picked, or for "New mod…" the name <paramref name="askName"/> asks for
        /// (a name an existing mod already has picks that mod); (null, null) = nothing (the name was not given).
        internal static (LibraryMod? Mod, string? NewName) Chosen(ComboBox combo, IReadOnlyList<ModChoice> choices, IEnumerable<LibraryMod> mods, Func<string?> askName)
        {
            if (combo.SelectedItem is ModChoice picked) return (picked.Mod, null);
            if (!Equals(combo.SelectedItem, NewMod)) return (null, null);
            string? name = askName()?.Trim();
            if (string.IsNullOrWhiteSpace(name)) return (null, null);
            if (mods.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || m.Info.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } named) return (named, null);
            return (null, name);
        }

        /// The name for a new mod (Create mod / Cancel); null when the user backed out.
        internal static string? AskName(IWin32Window owner)
        {
            using var f = BuildAskName(out var box);
            return f.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
        }

        /// The new mod's name question, built but not shown (Create mod / Cancel on a <see cref="FooterDialog"/>;
        /// Create mod is off until a name is typed).
        internal static Form BuildAskName(out TextBox answer)
        {
            var f = TextPrompt.Build(NewMod.TrimEnd('…'), "Name for the new mod:", "", "Create mod", out answer);
            var create = f.FooterButtons[0];
            var box = answer;
            create.Enabled = false;
            box.TextChanged += (_, _) => create.Enabled = !string.IsNullOrWhiteSpace(box.Text);
            return f;
        }
    }

    /// The chooser with "new mod": the library's mods in the order <see cref="ModPicker"/> shows them (the Workshop
    /// mod first), or "New mod…", which asks for a name. Returns null on cancel. <paramref name="suggest"/> is filled in
    /// to start with; without it, the Workshop mod, else the mod highlighted on the Mods tab.
    LibraryMod? PickOrCreateMod(string message, LibraryMod? suggest = null, string action = "Use this mod")
    {
        var lib = _studio.Library;
        // the same mods the other tabs' chooser lists (ModWrites.Targets), as library mods; the Workshop mod first
        var current = ModWrites.Current(_studio);
        var targets = ModWrites.Targets(_studio);
        var choices = lib.Mods.Where(m => targets.Any(t => t.Root.Equals(Path.GetFullPath(m.Folder), StringComparison.OrdinalIgnoreCase)))
            .Select(m => new ModChoice(m, current != null && current.Root.Equals(Path.GetFullPath(m.Folder), StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(c => c.Workshop).ToList();
        var first = (suggest != null ? choices.FirstOrDefault(c => c.Mod.Name == suggest.Name) : null)
                    ?? choices.FirstOrDefault(c => c.Workshop)
                    ?? choices.FirstOrDefault(c => c.Mod.Name == _selectedMod?.Name);
        using var f = ModChooser.Build(message, choices, first, action, out var combo, out _);
        if (f.ShowDialog(this) != DialogResult.OK) return null;
        var (picked, typed) = ModChooser.Chosen(combo, choices, lib.Mods, () => ModChooser.AskName(this));
        if (picked != null) return picked;
        if (typed == null) return null;
        try
        {
            var made = lib.Create(typed);
            Log($"Created mod {made.Name}");
            SyncTargetCombos();
            return made;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Say($"Couldn't make the mod \"{typed}\": {e.Message}"); return null; }
    }
}

/// What a drop's Undo puts back: the files it will write, looked at before it writes.
internal static class DropUndo
{
    /// Each file's bytes now (null: not there yet).
    public static IReadOnlyDictionary<string, byte[]?> Snapshot(IEnumerable<string> files)
    {
        var d = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files) d[Path.GetFullPath(f)] = File.Exists(f) ? File.ReadAllBytes(f) : null;
        return d;
    }

    /// Undoes a write of <paramref name="written"/>: a file that was there gets its bytes back, one that wasn't is
    /// removed, and a file that wasn't looked at first is left alone (never deleted).
    /// The files are a mod's: each mod's are put back in a write session (WRITE-B2; with <paramref name="studio"/>,
    /// the window's, it waits for an install that is copying, holds the install countdown and is announced).
    public static void Restore(IReadOnlyDictionary<string, byte[]?> before, IEnumerable<string> written, Studio? studio = null)
    {
        var looked = written.Where(f => before.ContainsKey(Path.GetFullPath(f))).ToList();
        foreach (var files in looked.GroupBy(f => ModWrites.TargetOf(studio, f)?.Root ?? "", StringComparer.OrdinalIgnoreCase))
        {
            // a file outside every mod (none today) is covered by a session over any mod
            var mod = files.Key.Length > 0 ? ModWrites.TargetOf(studio, files.First()) : null;
            using var writing = ModWrites.Open(studio, mod, "the undo");
            foreach (var f in files)
            {
                var bytes = before[Path.GetFullPath(f)];
                if (mod != null) writing.PutBack(f, bytes);
                else if (bytes != null) System.IO.File.WriteAllBytes(f, bytes);
                else if (System.IO.File.Exists(f)) System.IO.File.Delete(f);
            }
            writing.Commit();
        }
    }
}
