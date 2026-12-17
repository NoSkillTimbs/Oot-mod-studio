using OotModStudio.Gui.Shell2;
using OotModStudio.Models;
using OotModStudio.Nup;

namespace OotModStudio.Gui;

// OWNER: A
/// The seven header tabs (Mods · Characters · Items · Audio · Schedules · Files · Settings, Ctrl+1..7; Audio since
/// 1.5.2, MainForm.AudioTab.cs) and the Files tab:
/// SubTabs "Models | Workshop" over today's two pages, moved there whole in the constructor before any window handle
/// exists (GL safety: the previews' contexts are never moved after they are made). ShowTab("Models" / "Workshop" /
/// "Dump") are aliases for it. Also the Activity panel's open/closed rule (closed on every tab by default).
public sealed partial class MainForm
{
    /// The header's tabs, in order (decision 5).
    internal static readonly string[] TabNames = ["Mods", "Models", "Audio", "Schedules", "Files", "Settings"];

    /// The Files tab's sub-tabs, in order: today's Models and Workshop pages.
    /// "Model files" (it was "Models" until the Models tab took the name).
    internal static readonly string[] FilesSubTabs = ["Model files", "Workshop"];

    SubTabs? _filesSub;
    HeadlessTabs? _filesInner;

    /// Where a tab name goes: the old Models, Workshop and Dump tabs are sub-tabs of Files now (the dump is step 1
    /// of the Workshop). Any other name, and its sub-tab, as given.
    internal static (string Tab, string? Sub) RouteTab(string name, string? sub) => name switch
    {
        // the old Characters and Items tabs are the Models tab now (ShowTab picks the chip); their Audio sub-tab is
        // the Audio tab
        "Characters" or "Items" => sub == "Audio" ? ("Audio", null) : ("Models", sub),
        "Model files" => ("Files", "Model files"),
        "Workshop" or "Dump" => ("Files", "Workshop"),
        "Files" => ("Files", sub == "Dump" ? "Workshop" : sub),
        _ => (name, sub),
    };

    /// The tab Ctrl+1..6 (top row or number pad) picks, or -1 for any other key.
    internal static int TabForKey(Keys keys)
    {
        if ((keys & Keys.Modifiers) != Keys.Control) return -1;
        var k = keys & Keys.KeyCode;
        int n = k is >= Keys.D1 and <= Keys.D9 ? k - Keys.D1 : k is >= Keys.NumPad1 and <= Keys.NumPad9 ? k - Keys.NumPad1 : -1;
        return n < TabNames.Length ? n : -1;
    }

    /// Builds the Files tab around today's Models and Workshop pages: the pages themselves move (with everything on
    /// them), nothing is rebuilt. Only before their windows exist: a GL viewport moved after its context is made
    /// can lose it, so a page that already has a handle is refused (<paramref name="warn"/>: said there instead,
    /// and moved anyway; the app passes it so a mistake can't stop the window opening).
    internal static (TabPage Files, SubTabs Sub, HeadlessTabs Inner) MergeFiles(TabPage models, TabPage workshop, Action<string>? warn = null)
    {
        foreach (var page in new[] { models, workshop })
            if (HasHandle(page) is { } made)
            {
                string why = $"The {page.Text} page already has a window ({made}): it has to be moved into Files before any handle exists.";
                if (warn == null) throw new InvalidOperationException(why);
                warn(why);
            }
        var files = new TabPage("Files");
        var inner = new HeadlessTabs { Dock = DockStyle.Fill };
        inner.TabPages.Add(models);
        inner.TabPages.Add(workshop);
        var sub = new SubTabs(FilesSubTabs) { AccessibleName = "Files" };
        sub.SelectedChanged += i => { if (inner.SelectedIndex != i) inner.SelectedIndex = i; };
        inner.SelectedIndexChanged += (_, _) => sub.Selected = inner.SelectedIndex;
        // the sub-tabs line up with the side panels' gold frames below them; the strip follows their height
        // padding S + 3 px at the sides (11 px at 100%) and ¾S on top, from the strip's font, set again on every
        // layout so AutoScale's pass can't scale it a second time
        var strip = new Panel { Dock = DockStyle.Top };
        strip.Controls.Add(sub);
        void Follow()
        {
            int s = Metrics.S(strip), side = s + Metrics.Px(strip, 3);
            var pad = new Padding(side, (int)Math.Round(0.75 * s), side, 0);
            if (strip.Padding != pad) strip.Padding = pad;
            int h = sub.Height + strip.Padding.Vertical; if (strip.Height != h) strip.Height = h;
        }
        sub.SizeChanged += (_, _) => Follow();
        strip.Layout += (_, _) => Follow();
        Follow();
        files.Controls.Add(inner);
        files.Controls.Add(strip);
        return (files, sub, inner);
    }

    /// The first control under <paramref name="c"/> (itself included) that has a window handle, or null.
    static string? HasHandle(Control c)
    {
        if (c.IsHandleCreated) return string.IsNullOrEmpty(c.Name) ? c.GetType().Name : c.Name;
        foreach (Control child in c.Controls) if (HasHandle(child) is { } found) return found;
        return null;
    }

    /// The page in view, by its own name: a Files sub-tab is named for itself ("Models", "Workshop"), as the old
    /// tabs were. Use this, not _tabs.SelectedTab.Text (which says "Files" for both).
    internal string CurrentTabName =>
        _tabs?.SelectedTab is not { } page ? "" :
        page.Text == "Files" && _filesInner is { SelectedIndex: >= 0 } inner ? FilesSubTabs[inner.SelectedIndex] : page.Text;

    /// The leaf page in view: the selected tab, or on Files the selected sub-tab's page.
    TabPage? CurrentPage => _tabs?.SelectedTab is { Text: "Files" } && _filesInner != null ? _filesInner.SelectedTab : _tabs?.SelectedTab;

    /// Shows a tab, and on a tab with sub-tabs (Files, Characters' right panel) the sub-tab named. Part A.
    /// A sub-tab other than Files' goes to <see cref="ShowSubTab"/> (the tab's owner implements it).
    void ShowTab(string name, string? sub)
    {
        if (ChipForAlias(name) is { } chip && sub != "Audio") ShowModelsAlias(chip);   // MainForm.ModelsTab.cs
        var (tab, s) = RouteTab(name, sub);
        if (_tabs?.TabPages.Cast<TabPage>().ToList().FindIndex(t => t.Text == tab) is int i and >= 0) _header!.Selected = i;
        else return;
        if (s == null) return;
        if (tab == "Files") { if (Array.IndexOf(FilesSubTabs, s) is int j and >= 0 && _filesSub != null) _filesSub.Selected = j; }
        else ShowSubTab(tab, s);
    }

    /// A sub-tab of a tab other than Files ("Characters", "Swap model"): the code behind that tab implements it (part E
    /// for Characters' right panel). Without an implementation the call is left out.
    partial void ShowSubTab(string tab, string sub);

    // ------------------------------------------------------------------ the game-file browser's names (GameFileNames)

    /// The game's own names for its actors (ActorMsg "_Name" lines: "Enemy_Amos" -> "Armos"), read once a dump is
    /// open; null until then (the names follow the rules alone).
    IReadOnlyDictionary<string, string>? _gameNames;
    Task? _gameNamesLoading;
    /// The dump (and data folder) <see cref="_gameNames"/> are being read, or were read, from.
    string? _gameNamesFor;

    /// A package of the dump as a tree row: "Base game", its version muted; the title and title id in the tooltip.
    internal static GameFileNode PackageNode(NupPackageInfo d)
    {
        var n = new GameFileNode(GameFileNames.Package(d.Package.KindName), "v" + d.Package.VersionStr,
            $"{d.Title ?? d.Package.TitleIdHex}\n{d.Package.KindName} package {d.Package.Index}, title {d.Package.TitleIdHex}, version {d.Package.VersionStr}")
        { Tag = (d.Package.Index, true, (int)d.Package.RootDir, "") };
        n.Nodes.Add("…");
        return n;
    }

    /// A folder or file of the dump as a tree row (<paramref name="rel"/>: its path in the package, "romfs/Model/…").
    /// A folder: its plain name, its own name muted when that says something else ("Models   Model/"). A file: what
    /// it is, its size muted. The path in the tooltip.
    internal static GameFileNode DumpNode(int pkg, bool isDir, int index, string rel, string name, ulong size, IReadOnlyDictionary<string, string>? game)
    {
        if (isDir)
        {
            string plain = GameFileNames.Folder(rel);
            var d = new GameFileNode(plain, GameFileNames.Differs(plain, name) ? name + "/" : "", rel + "/") { Tag = (pkg, true, index, rel) };
            d.Nodes.Add("…");
            return d;
        }
        return new GameFileNode(GameFileNames.File(rel, game), NupService.FormatBytes(size), $"{rel}\n{NupService.FormatBytes(size)}") { Tag = (pkg, false, index, rel) };
    }

    /// Reads the game's name lines in the background, once per dump (GUI-B7: it used to be once per session, and a
    /// failed read was never tried again), then names the files already listed with them: only their text changes,
    /// so nothing in the list moves. The names are kept on disk per dump (<see cref="Catalog.DumpCache"/>).
    void LoadGameNames()
    {
        if (!_studio.HasGame) return;
        string key = Workspace.GameFiles.Of(_cfg)?.Stamp + "|" + _cfg.DataRoot;
        if (_gameNamesFor == key && (_gameNamesLoading != null || _gameNames != null)) return;
        if (_gameNamesFor != key) { _gameNames = null; _modelNames.Clear(); }
        _gameNamesFor = key;
        var studio = _studio;
        _gameNamesLoading = Workspace.Throttle.Background(() =>
        {
            try
            {
                string? diskKey = Catalog.DumpCache.KeyFor(studio);
                var names = Catalog.DumpCache.Load<Dictionary<string, string>>("gamenames", diskKey, 1);
                if (names == null)
                {
                    if (studio.Vanilla == null) { UI(() => { if (_gameNamesFor == key) _gameNamesLoading = null; }); return; }   // (opening the game's files can take a moment: not on the window's thread)
                    var store = Dialogue.DialogueStore.Load(studio);
                    var lines = store.Files.Where(f => f.StartsWith("ActorMsg/", StringComparison.Ordinal))
                        .SelectMany(f => store.Lines(f)).Select(l => (l.Label, l.PlainText));
                    names = GameFileNames.FromMessages(lines);
                    Catalog.DumpCache.Save("gamenames", diskKey, 1, names);
                }
                UI(() => { if (_gameNamesFor != key) return; _gameNames = names; RenameGameFiles(); });
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or KeyNotFoundException)
            {
                // tried again the next time the files are shown
                UI(() => { if (_gameNamesFor == key) _gameNamesLoading = null; Log("Game file names: the game's own names couldn't be read (" + e.Message + "); the files keep their names by rule."); });
            }
        }, Life);
    }

    /// Names every listed file again (with the game's names now read): the text only, the scroll and rows stay.
    void RenameGameFiles()
    {
        _modelNames.Clear();
        _models.Invalidate();
        if (_nupTree.Nodes.Count == 0) return;
        var top = _nupTree.TopNode;
        _nupTree.BeginUpdate();
        try
        {
            void Walk(TreeNodeCollection nodes)
            {
                foreach (TreeNode t in nodes)
                {
                    if (t is GameFileNode g && t.Tag is (int, bool isDir, int, string rel) && !isDir) g.Set(GameFileNames.File(rel, _gameNames), g.Note);
                    if (t.Nodes.Count > 0) Walk(t.Nodes);
                }
            }
            Walk(_nupTree.Nodes);
            if (top != null && _nupTree.TopNode != top) _nupTree.TopNode = top;
        }
        finally { _nupTree.EndUpdate(); }
    }

    /// The Models list's plain names, made once per entry (the list asks for rows constantly).
    readonly Dictionary<ModelEntry, string> _modelNames = [];

    string ModelName(ModelEntry e)
    {
        if (!_modelNames.TryGetValue(e, out var n)) _modelNames[e] = n = GameFileNames.File(e.RomfsPath, _gameNames);
        return n;
    }

    // ------------------------------------------------------------------ the Files pages follow the working mod

    /// The working mod changed (or its files did) while the Workshop wasn't in view: its list is filled on its next show.
    bool _workshopStale;
    /// The mod the Workshop's list shows (null: none yet).
    string? _workshopModShown;
    /// The Models list's source for the working mod's own files (null: none, or Models not opened yet), and whether it
    /// has to be read again on Models' next show.
    FolderSource? _workingModSource;
    bool _modelsModStale = true;

    /// The working mod changed, however it changed (a Mods-tab click, Working on, Edit in Workshop, a new mod made by a
    /// swap or an import, Undo): both Files pages show its files, at once when in view, else on their next show.
    void FilesFollowWorkingMod()
    {
        if (IsDisposed) return;
        RefreshModFiles();   // fills now in view, else marks the Workshop stale
        if (CurrentTabName == "Model files") RefreshWorkingModSource(); else _modelsModStale = true;
    }

    /// A file of the working mod changed on disk (written by a tab, Explorer, Switch Toolbox): the page in view reads
    /// it again (debounced by the caller), a hidden one on its next show.
    void WorkingModFolderChanged(string folder)
    {
        if (IsDisposed || _cfg.ModRoot is not { } root || !Mods.ModFolders.Contains(root, folder)) return;
        FilesFollowWorkingMod();
    }

    /// A Files page came into view: what went stale while it was hidden is read now.
    void FilesPageShown()
    {
        if (CurrentTabName == "Workshop" && _workshopStale) RefreshModFiles();
        if (CurrentTabName == "Model files" && _modelsModStale && _modelsWanted) RefreshWorkingModSource();
    }

    /// The Workshop's preview back to "Pick a model file": the old mod's model doesn't stay on screen.
    void ClearWorkshopPreview()
    {
        _modFiles.SelectedItems.Clear();
        _workshopFrame.Title = "Workshop";
        _workshopFrame.Description = WorkshopPickText;
        if (_workshopViewport is { IsDisposed: false } vp) { vp.Model = null; vp.Attachments.Clear(); vp.Invalidate(); FillPreviewParts(vp, null); }
    }

    internal const string WorkshopPickText = "Pick a model file in the list to preview it.";

    /// The first model file among a mod's files (romfs-relative), or null: the one a newly picked mod shows.
    internal static int? FirstModelRow(IEnumerable<string> rels)
    {
        int i = 0;
        foreach (var r in rels)
        {
            if (r.StartsWith("Model/", StringComparison.OrdinalIgnoreCase) && r.Contains(".bfres", StringComparison.OrdinalIgnoreCase) && NoPreviewReason(r) == null) return i;
            i++;
        }
        return null;
    }

    /// The Models list's working-mod source made again for the mod worked on now (read in the background): the old
    /// mod's rows go, a selected row of the old mod is dropped with its preview, the new mod's files are listed and checked.
    async void RefreshWorkingModSource()
    {
        _modelsModStale = false;
        string? root = _studio.Mod?.Root;
        var old = _workingModSource;
        if (old != null && root != null && string.Equals(Path.GetFullPath(old.Root), Path.GetFullPath(Path.Combine(root, "romfs")), StringComparison.OrdinalIgnoreCase)
            && !_sources.Sources.Contains(old)) old = null;   // (removed by hand meanwhile)
        FolderSource? fresh = null;
        string romfs = root != null ? Path.Combine(root, "romfs") : "";
        // a mod already listed as a source of its own (Add all mods, a saved source) isn't listed twice
        bool listedByHand = root != null && _sources.Sources.Any(s => s != old && (s.Description.Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) || s.Description.Equals(Path.GetFullPath(romfs), StringComparison.OrdinalIgnoreCase)));
        if (root != null && !listedByHand && Directory.Exists(romfs))
        {
            try { fresh = await Workspace.Throttle.Background(() => new FolderSource(romfs), Life); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { fresh = null; }
        }
        if (IsDisposed || !string.Equals(_studio.Mod?.Root, root, StringComparison.OrdinalIgnoreCase)) return;   // another mod meanwhile: that call fills it
        bool selectedOld = old != null && Selected().Any(e => e.Source == old);
        // the same mod read again: the file that was picked stays picked (and is shown as it is now)
        string? keep = selectedOld && root != null && Workspace.PathsEqual.Same(old!.Root, romfs) ? Selected().First(e => e.Source == old).RomfsPath : null;
        if (keep != null && fresh?.Entries.Any(e => e.RomfsPath == keep) != true) keep = null;
        if (old != null) { _sources.Remove(old); foreach (var e in _reports.Keys.Where(k => k.Source == old).ToList()) _reports.Remove(e); }
        _workingModSource = fresh is { Entries.Count: > 0 } ? fresh : null;
        if (_workingModSource != null) _sources.Add(_workingModSource);
        if (selectedOld)
        {
            _models.SelectedIndices.Clear();
        }
        if (selectedOld && keep == null)
        {
            _modelFrame.Title = "No model selected";
            _modelFrame.Description = "Pick a model from the list.";
            if (_modelViewport is { IsDisposed: false } vp) { vp.Model = null; vp.Attachments.Clear(); vp.Invalidate(); FillPreviewParts(vp, null); }
            _details.Text = "";
        }
        ApplyFilter();
        if (keep != null && _view.FindIndex(e => e.Source == _workingModSource && e.RomfsPath == keep) is >= 0 and var at) _models.SelectedIndices.Add(at);
        RefreshSourceChips();
        if (_workingModSource != null) QueueAnalysis(_workingModSource.Entries);
    }

    /// Whether the Activity panel is open: the user's own choice this session (cleared by a tab switch), else closed
    /// on every tab.
    internal static bool ActivityOpen(bool? user, int tab) => user ?? false;

    /// The open Activity body's height: nine lines, or the height the user dragged it to, never more than 40% of the
    /// window's client area.
    internal static int ActivityBodyHeight(int? user, int l, int clientHeight) => Math.Max(0, Math.Min(user ?? 9 * l, (int)(clientHeight * 0.4)));
}
