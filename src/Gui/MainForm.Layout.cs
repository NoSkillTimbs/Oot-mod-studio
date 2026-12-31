using OotModStudio.Models;
using OotModStudio.Mods;
using OotModStudio.Nup;
using OotModStudio.Preview.Render;
using OotModStudio.Restbl;
using OotModStudio.Toolbox;
using OotModStudio.Gui.Shell2;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// Labelled toggle switch, used everywhere an option is on/off (replaces checkboxes).
public sealed class ToggleField : FlowLayoutPanel
{
    readonly ToggleSwitch _switch = new() { Margin = new Padding(0, 2, 8, 2) };
    public event EventHandler? CheckedChanged;
    public ToggleField(string text, bool on = false)
    {
        AutoSize = true; WrapContents = false; Margin = new Padding(0, 4, 0, 4);
        _switch.SetQuiet(on);
        _switch.CheckedChanged += (s, e) => CheckedChanged?.Invoke(this, e);
        Controls.Add(_switch);
        Controls.Add(new Label { Text = text, AutoSize = true, UseMnemonic = false, Padding = new Padding(0, 5, 0, 0) });
    }
    public bool Checked { get => _switch.Checked; set => _switch.SetQuiet(value); }
    /// What a click on the switch does (it raises CheckedChanged; tests).
    public void PerformToggle() { if (_switch.Enabled && Enabled) _switch.Checked = !_switch.Checked; }
    /// The words beside the switch.
    public string Caption { get => Controls[1].Text; set => Controls[1].Text = value; }

    // docked across a panel: the label wraps at the panel's width instead of running off its edge
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Dock != DockStyle.Top || Controls.Count < 2) return;
        var max = new Size(Math.Max(80, Width - _switch.Width - _switch.Margin.Horizontal - 6), 0);
        if (Controls[1].MaximumSize != max) Controls[1].MaximumSize = max;
    }
}

public sealed partial class MainForm : IPanelWidthStore
{
    // the widths the side panels were dragged to (SidePanel.Resize.cs), kept in the settings
    IDictionary<string, float> IPanelWidthStore.PanelWidths => _cfg.PanelWidths;
    void IPanelWidthStore.SavePanelWidths() => _cfg.Save();

    // ------------------------------------------------------------------ shared building blocks
    static Label Heading(string text) => new() { Text = text, Dock = DockStyle.Top, Height = 26, Padding = new Padding(0, 8, 0, 0), Font = Theme.UiFont(9.5f, FontStyle.Bold) };
    static Label Muted(string text, int height = 34) => FitHeight(new() { Text = text, Dock = DockStyle.Top, Height = height, Tag = "muted" });

    /// Lets a docked note grow to the lines its text needs at the panel's width (narrow windows cut the last line off).
    static Label FitHeight(Label l)
    {
        int least = l.Height;
        void Fit()
        {
            if (l.Width < 40) return;
            int h = Math.Max(least, TextRenderer.MeasureText(l.Text, l.Font, new Size(l.Width - l.Padding.Horizontal, 0), TextFormatFlags.WordBreak).Height + l.Padding.Vertical + 2);
            if (l.Height != h) l.Height = h;
        }
        l.SizeChanged += (_, _) => Fit(); l.FontChanged += (_, _) => Fit();
        return l;
    }
    /// A row of buttons and boxes with a little room above and below.
    static ActionRow Row(params Control[] cs) => new(cs) { Padding = new Padding(0, 3, 0, 3) };
    /// The same as a one-line row that puts what doesn't fit into "⋯".
    static ActionRow FoldingRow(params Control[] cs) { var r = Row(cs); r.Folds = true; return r; }
    static ActionRow CentredRow(params Control[] cs) { var r = Row(cs); r.Centred = true; return r; }
    static Button Primary(string text, EventHandler click) { var b = Btn(text, click); b.Tag = "primary"; return b; }

    /// Adds controls top-to-bottom to a panel whose children are docked Top (docking stacks in reverse).
    static void Stack(Control parent, params Control[] items) { foreach (var c in items.Reverse()) { c.Dock = c.Dock == DockStyle.None ? DockStyle.Top : c.Dock; parent.Controls.Add(c); } }

    // ================================================================== Dump
    readonly Label _dumpTitle = new() { Dock = DockStyle.Top, Height = 46, AutoEllipsis = true };
    readonly Panel _dumpPackages = new() { Dock = DockStyle.Top, AutoSize = true };
    readonly TextBox _dumpSelection = new() { Multiline = true, ReadOnly = true, Dock = DockStyle.Top, Height = 180, BorderStyle = BorderStyle.None };

    // The game dump is step 1 of the Workshop: everything else (previews, recompression, size table, the catalog)
    // reads game files from it.
    readonly Label _dumpStep = new() { Dock = DockStyle.Top, AutoSize = false, Height = 34, Tag = "muted", UseMnemonic = false, AutoEllipsis = true };
    /// "Choose romfs…": the primary button only while no dump is set (UpdateWorkshopSteps).
    Button? _chooseDump;

    Control BuildDumpSection()
    {
        _deep.Checked = true;
        _dumpTitle.Font = Theme.UiFont(10f, FontStyle.Bold);
        _dumpTitle.Height = 24;
        _dumpTitle.Text = "No dump open";
        _nupPath.Dock = DockStyle.Top;
        _nupPath.PlaceholderText = "Path to the game dump (romfs folder or .nup), or drop one on the window";

        var top = new Panel { Dock = DockStyle.Top, AutoSize = true };
        Stack(top,
            Heading("Step 1 · Game dump"),
            _dumpStep,
            _nupPath,
            // one action sets the game dump and opens it (Open used to only browse it, and a third button set it); a path
            // typed above is set and opened the same way
            CentredRow(_chooseDump = Primary("Choose romfs…", (_, _) => { if (PickFolder("Your dump's romfs folder", _cfg.GameRomfs) is { } f) SetupActions.SetRomfs(new SetupHost(this), f); }),
                Btn("Choose .nup…", (_, _) => { if (PickFile("NUP dumps (*.nup)|*.nup|All files|*.*") is { } f) SetupActions.SetDump(new SetupHost(this), f); }),
                Btn("Use the path above", (_, _) => UseTypedDump(new SetupHost(this), _nupPath.Text))),
            _dumpTitle, _dumpPackages,
            CentredRow(_deep, Btn("Verify", async (_, _) => await NupVerify())),
            CentredRow(Btn("Extract all…", async (_, _) => await NupExtract("all", 0, null)),
                Btn("Models + shaders…", async (_, _) => await NupExtractModels()),
                Btn("Browse in Models", (_, _) => { if (_nup != null) { AddModelSource(_nup.FilePath); ShowTab("Files", "Model files"); } })),
            Heading("Game files"));

        // the file browser fills the rest: typing in the search box swaps the tree for matching files
        _nupSearch.Dock = DockStyle.Top; _nupSearch.Width = 0;
        _nupSearch.PlaceholderText = "Search every file (e.g. Malon, Player_Adult, .bntx)";
        _nupResults.Visible = false;
        _nupTree.BorderStyle = BorderStyle.None; _nupResults.BorderStyle = BorderStyle.None;
        var searchTimer = new System.Windows.Forms.Timer { Interval = 250 };
        searchTimer.Tick += (_, _) =>
        {
            searchTimer.Stop(); bool on = _nupSearch.Text.Trim().Length >= 2;
            _nupSearching = on; _nupResults.Visible = on; _nupTree.Visible = !on;
            if (on) NupSearch();
            ShowDumpSelection();   // the details and the extract button follow the list in view
        };
        _nupSearch.TextChanged += (_, _) => { searchTimer.Stop(); searchTimer.Start(); };
        _nupTree.BeforeExpand += (_, e) => ExpandNode(e.Node!);
        _nupTree.AfterSelect += (_, _) => ShowDumpSelection();
        _nupResults.SelectedIndexChanged += (_, _) => ShowDumpSelection();
        _dumpSelection.Height = 64; _dumpSelection.Dock = DockStyle.Bottom; _dumpSelection.ScrollBars = ScrollBars.Vertical;
        // grows to two lines when the button names a long file
        var extractRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true };
        _extractSelected.Click += async (_, _) => await NupExtractSelected();
        extractRow.Controls.Add(_extractSelected);
        extractRow.Controls.Add(new Label { Text = "Folders extract with everything inside.", AutoSize = true, Tag = "muted", Padding = new Padding(4, 8, 0, 0) });

        var browser = new Panel { Dock = DockStyle.Fill };
        browser.Controls.Add(_nupTree);
        browser.Controls.Add(_nupResults);
        browser.Controls.Add(_nupSearch);
        browser.Controls.Add(_dumpSelection);
        browser.Controls.Add(extractRow);

        var host = new Panel { Dock = DockStyle.Fill };
        host.Controls.Add(browser);
        host.Controls.Add(top);
        KeepBrowserRoom(host, top, extractRow);
        return host;
    }

    /// Step 1's column keeps room for the file browser under the steps: the search box and six rows of the tree (or
    /// the search results), the selection's details and the extract row. The browser had only what the steps above
    /// left, which at 150% at 1280×642 was nothing (the search box and tree were gone); now the column scrolls
    /// instead, like Steps 2-4's column (KeepListRoom).
    void KeepBrowserRoom(Panel host, Control top, Control extractRow)
    {
        bool fitting = false, again = false;
        ScrollableControl? column = null;
        void Fit()
        {
            if (host.Parent is not ScrollableControl col || col.IsDisposed) return;
            if (fitting) { again = true; return; }   // the scroll bar coming or going re-wraps the steps: measured again below
            fitting = true;
            try
            {
                int listRoom = Math.Max(6 * _nupTree.ItemHeight, Metrics.Lines(_nupTree, 6)), extra = 0;
                for (int pass = 0; pass < 4; pass++)
                {
                    again = false;
                    // anything else docked in the column above or below the browser (a gate or why-line, a fold
                    // header) takes its height first
                    int others = col.Controls.Cast<Control>().Where(c => c != host && c.Visible && c.Dock is DockStyle.Top or DockStyle.Bottom)
                                    .Sum(c => c.Height + c.Margin.Vertical);
                    int need = top.Height + top.Margin.Vertical + _nupSearch.Height + listRoom
                             + _dumpSelection.Height + extractRow.Height + host.Padding.Vertical + col.Padding.Vertical + others + extra;
                    var min = new Size(0, need);
                    bool scroll = need > col.ClientSize.Height, changed = col.AutoScrollMinSize != min || col.AutoScroll != scroll;
                    if (col.AutoScrollMinSize != min) col.AutoScrollMinSize = min;   // (this turns AutoScroll on)
                    if (col.AutoScroll != scroll) col.AutoScroll = scroll;
                    // the browser takes its room now, not at the next resize
                    if (changed) { col.PerformLayout(); host.PerformLayout(); }
                    // the sum above misses what the scaled layout adds (at 150% the list still came out at 88 px of its
                    // 138): measure the list itself and give the column the shortfall
                    // (by the search state: Visible is false for every control of a window not shown yet)
                    var list = _nupSearching ? (Control)_nupResults : _nupTree;
                    int shortBy = listRoom - list.Height;
                    if (shortBy > 0) { extra += shortBy; continue; }
                    if (!again) break;
                }
            }
            finally { fitting = false; }
        }
        void Follow()
        {
            if (host.Parent is not ScrollableControl col || col == column) return;
            if (column != null) { column.Resize -= OnResize; column.FontChanged -= OnResize; }
            column = col;
            col.Resize += OnResize; col.FontChanged += OnResize;
            Fit();
        }
        void OnResize(object? sender, EventArgs e) => Fit();
        host.ParentChanged += (_, _) => Follow();
        top.SizeChanged += (_, _) => Fit();
        extractRow.SizeChanged += (_, _) => Fit();
        _nupSearch.SizeChanged += (_, _) => Fit();
        _dumpSelection.SizeChanged += (_, _) => Fit();
        bool posted = false;   // a fit is posted (FitLater)
        // the list itself: the window's 150% scaling pass can shrink it after the last fit (it came out at 88 px)
        _nupTree.SizeChanged += (_, _) => { Fit(); FitLater(); };
        _nupResults.SizeChanged += (_, _) => { Fit(); FitLater(); };
        // once the layout has settled (the scaling pass suspends layout, so a fit in the middle of it measures sizes
        // that change afterwards): one more fit, posted, coalesced
        void FitLater()
        {
            if (posted || !host.IsHandleCreated || host.IsDisposed) return;
            posted = true;
            host.BeginInvoke(() => { posted = false; if (!host.IsDisposed) Fit(); });
        }
        host.Layout += (_, _) => FitLater();
    }

    /// The open dump's packages as cards (described once, when the dump was opened).
    void ShowDumpPackages()
    {
        if (_nup == null) { Ui.Clear(_dumpPackages); return; }
        _dumpTitle.Text = _nupPackages.FirstOrDefault()?.Title ?? Path.GetFileNameWithoutExtension(_nup.FilePath);
        var cards = new List<Control>();
        // made when the dump opens, so after the window was scaled: the font at the window's scale, the sizes from it
        // (the labels came out at 100% at 150%, in 26 px cards)
        var bold = Theme.Shared(this, Theme.FontKind.Ui, 9f, FontStyle.Bold);
        int l = Metrics.L(bold), s = Metrics.S(bold);
        static string Kind(NupPackageInfo d) => $"{char.ToUpper(d.Package.KindName[0])}{d.Package.KindName[1..]} v{d.Package.VersionStr}";
        int kindWidth = _nupPackages.Count == 0 ? 0 : _nupPackages.Max(d => TextRenderer.MeasureText(Kind(d), bold).Width) + s;
        foreach (var d in _nupPackages.AsEnumerable().Reverse())   // docked Top: the last added ends up first
        {
            var card = new Panel { Dock = DockStyle.Top, Height = l + s, Tag = "card", Padding = new Padding(s, s / 2, s, 0), Margin = new Padding(0, 0, 0, s / 2) };
            card.Controls.Add(new Label { Dock = DockStyle.Fill, Tag = "muted", AutoEllipsis = true, UseMnemonic = false, Text = $"{d.FileCount:N0} files · {NupService.FormatBytes(d.UncompressedBytes)}" });
            card.Controls.Add(new Label { Dock = DockStyle.Left, Width = kindWidth, Font = bold, UseMnemonic = false, Text = Kind(d) });
            cards.Add(card);
            cards.Add(new Panel { Dock = DockStyle.Top, Height = Metrics.Px(this, 3) });
        }
        Ui.Replace(_dumpPackages, cards);
    }

    readonly Button _extractSelected = new() { Text = ExtractButtonText(null), AutoSize = true, Margin = new Padding(3), Enabled = false };

    /// Shows the dump browser's one current selection (<see cref="DumpSelection"/>) in the details box and on the
    /// extract button, which is on only while something is picked.
    void ShowDumpSelection()
    {
        var pick = _nup != null ? DumpSelection() : null;
        _extractSelected.Text = ExtractButtonText(pick);
        _extractSelected.Enabled = pick != null;
        if (_nup == null) return;
        if (pick is not { } p) { _dumpSelection.Text = ""; return; }
        if (p.IsDir)
        {
            var files = _nup.GatherFiles((uint)p.Index);
            _dumpSelection.Text = $"{(p.Path.Length == 0 ? "(package root)" : p.Path + "/")}\r\n\r\n{files.Count:N0} files, {NupService.FormatBytes((ulong)files.Sum(x => (long)_nup.Files[x.FileIndex].Size))}";
        }
        else
        {
            var f = _nup.Files[p.Index];
            _dumpSelection.Text = $"{p.Path}\r\n\r\nSize      {NupService.FormatBytes(f.Size)}\r\nStored    {NupService.FormatBytes(f.ExtentSize)} ({f.CodecName})\r\n{(f.Sha256.Length == 0 ? "" : $"SHA-256   {Convert.ToHexString(f.Sha256)[..16].ToLowerInvariant()}…\r\n")}What      {Describe.Path(StripPkg(p.Path))}";
        }
        // a search result's path starts with its package ("base/romfs/…"), a tree path with "romfs/"
        static string StripPkg(string p) { int i = p.IndexOf("/romfs/", StringComparison.Ordinal); return i >= 0 ? p[(i + 7)..] : p.StartsWith("romfs/", StringComparison.Ordinal) ? p[6..] : p; }
    }

    // ================================================================== Models (multi-source library + preview)
    readonly MultiSource _sources = new();
    readonly FlowLayoutPanel _sourceChips = new() { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    readonly PreviewFrame _modelFrame = new() { Title = "No model selected", Description = "Add a source, then pick a model from the list.", Hints = "Drag: rotate   ·   Right-drag: pan   ·   Wheel: zoom   ·   F: frame" };
    ModelViewport? _modelViewport;

    TabPage BuildModelsTab()
    {
        var page = new TabPage("Model files");
        var left = new SidePanel("Model Library", 470, DockStyle.Left);
        var right = new SidePanel("Model", 400, DockStyle.Right);
        foreach (var (t, w) in new[] { ("File", 250), ("Kind", 58), ("State", 62), ("Source", 92) }) _models.Columns.Add(t, w);
        _models.BorderStyle = BorderStyle.None;
        _models.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        ListColumns.Fill(_models);   // File takes what Kind, State and Source leave: no sideways scrolling
        _kind.Items.AddRange(["All", "Model", "Animation", "Skeleton"]);
        _kind.SelectedIndex = 1;
        _group.Items.AddRange(["Characters & gear", "Link", "Characters", "Gear", "Environment", "Everything"]);
        _group.SelectedIndex = 0;
        _group.SelectedIndexChanged += (_, _) => ApplyFilter();
        // the list can ask for a row from the old view while a refilter shrinks it: hand back a blank row then
        _models.RetrieveVirtualItem += (_, e) => e.Item = e.ItemIndex >= 0 && e.ItemIndex < _view.Count ? Row(_view[e.ItemIndex])
            : new ListViewItem(["", "", "", ""]) { BackColor = Theme.Surface };
        _models.SelectedIndexChanged += (_, _) => { ShowDetails(); _ = PreviewSelectedModel(); };
        _models.DoubleClick += (_, _) => EditSelected();
        // typing: the list (tens of thousands of entries) is filtered once the typing pauses, not on every key
        var filterSoon = Ui.Debounce(_filter, 180, ApplyFilter);
        _filter.TextChanged += (_, _) => filterSoon();
        _kind.SelectedIndexChanged += (_, _) => ApplyFilter();
        _onlyChanged.CheckedChanged += (_, _) => ApplyFilter();
        _filter.Dock = DockStyle.Top; _filter.PlaceholderText = "Search (e.g. Malon, Npc_, Enemy_, Hookshot)";
        _models.Dock = DockStyle.Fill;
        TwoColumns(_models);   // two columns of file names, half the width each
        left.Body.Controls.Add(_models);
        var top = new Panel { Dock = DockStyle.Top, AutoSize = true };
        Stack(top,
            Heading("Sources"), Muted("Add a folder, a mod, or the game dump. Models in it are found and listed automatically.", 34),
            _sourceChips,
            Row(Btn("Add folder…", (_, _) => { if (PickFolder("Any folder with models (a romfs, romfs/Model, a mod…)") is { } f) AddModelSource(f); }),
                Btn("Add .nup…", (_, _) => { if (PickFile("NUP dumps (*.nup)|*.nup") is { } f) AddModelSource(f); }),
                Btn("Add all mods", async (_, _) => { foreach (var m in _studio.Library.Mods.ToList()) await AddModelSourceAsync(m.Folder, quiet: true); RefreshSourceChips(); }),
                Btn("Refresh", async (_, _) => await RefreshModelSources())),
            Heading("Find"), _filter, Row(new Label { Text = "Show", AutoSize = true, Padding = new Padding(0, 6, 4, 0) }, _group, _kind), Row(_onlyChanged), new Panel { Height = 6 });
        left.Body.Controls.Add(top);
        // under the file list: the selected model's animations and Import animation; the panel scrolls rather than
        // squeezing the file list below ~8 rows
        var anims = ModelAnimationsPanel();
        left.Body.Controls.Add(anims);
        left.Body.AutoScroll = true;
        void KeepListRoom() => left.Body.AutoScrollMinSize = new Size(0, top.Height + anims.Height + 110);
        top.SizeChanged += (_, _) => KeepListRoom(); anims.SizeChanged += (_, _) => KeepListRoom();
        KeepListRoom();
        AddModelPlayerBar();

        _details.Dock = DockStyle.Fill; _details.BorderStyle = BorderStyle.None; _details.Font = Theme.UiFont(9.5f);
        // the details read as two columns (the box keeps the text, out of sight)
        var detailLines = TwoColumnLines(_details);
        detailLines.Font = Theme.UiFont(8.5f);
        right.Body.Controls.Add(detailLines);
        var actions = new Panel { Dock = DockStyle.Top, AutoSize = true };
        _modelsTargetMod.SelectedIndexChanged += (_, _) => OnTargetModPicked(_modelsTargetMod);
        _modelsTargetMod.DropDown += (_, _) => FillTargetCombo(_modelsTargetMod);
        Stack(actions,
            Heading("Edits go into"), _modelsTargetMod,
            Muted("\"Save to…\" copies the selected models into the mod you're working in (Into: ▾ at the top); \"Edit in Switch Toolbox\" edits that copy.", 34),
            Row(Primary("Edit in Switch Toolbox", (_, _) => EditSelected()), NamesWorkingMod(Btn("Save to…", (_, _) => AddSelectedToMod()), "Save")),
            Row(Btn("View original in Toolbox", (_, _) => ViewVanilla()),
                Btn("Export to Blender (.glb)…", async (_, _) =>
                {
                    if (Selected().FirstOrDefault() is { Kind: ModelKind.Model } m && IsExportableModel(m.RomfsPath)) await ExportModelEntry(m);
                    else Toast(Tone.Info, "Select a model (not an animation or .mc file) to export to Blender.");
                })),
            // decision 6: the expert tools behind a fold
            Remembered(AdvancedFold("models.advanced", Btn("Export decompressed…", (_, _) => ExportDecompressed()), Btn("Export list as CSV…", (_, _) => ExportCsv()))),
            PreviewPartsPanel(() => _modelViewport),
            Heading("Import"),
            Row(Btn("Import FBX / glTF / OBJ…", async (_, _) =>
            {
                using var d = new OpenFileDialog { Title = "Import a model", Filter = ImportScreen.ModelFileFilter };
                if (d.ShowDialog(this) == DialogResult.OK) await ImportSourceModel(d.FileName);
            })),
            Muted("Fits it to a game character's skeleton, reduces it to the game's budget and builds the .bfres.zs into a mod. You can also drag the file onto the window.", 48),
            new Panel { Height = 8 });
        right.Body.Controls.Add(actions);
        // the details box under the buttons and the Parts list keeps ~12 lines; the panel scrolls instead of squeezing it
        right.Body.AutoScroll = true;
        actions.SizeChanged += (_, _) => right.Body.AutoScrollMinSize = new Size(0, actions.Height + 200);
        right.Body.AutoScrollMinSize = new Size(0, actions.Height + 200);

        _modelFrame.Stage.Controls.Add(new Label { Text = "3D preview", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "muted" });
        page.Controls.Add(_modelFrame);
        page.Controls.Add(right);
        page.Controls.Add(left);
        SidePanel.Yield(page, left, right);
        return page;
    }

    /// Adds a folder or .nup to the Models library; its models are listed and analysed in the background.
    void AddModelSource(string path, bool quiet = false) => _ = AddModelSourceAsync(path, quiet);

    readonly HashSet<string> _sourcesOpening = new(StringComparer.OrdinalIgnoreCase);

    /// Opens the source in the background (a dump or a big folder takes a moment to scan), then lists its models.
    async Task AddModelSourceAsync(string path, bool quiet = false)
    {
        try
        {
            path = Path.GetFullPath(path);
            if (_sources.Sources.Any(s => s.Description.Equals(path, StringComparison.OrdinalIgnoreCase)) || !_sourcesOpening.Add(path)) { if (!quiet) Toast(Tone.Info, "Already listed: " + path); return; }
            IModelSource src;
            try { src = await Throttle.Background(() => { var s = Cli.OpenSource(path); _ = s.Entries.Count; return s; }, Life); }
            finally { _sourcesOpening.Remove(path); }
            if (IsDisposed) { (src as IDisposable)?.Dispose(); return; }
            if (src.Entries.Count == 0) { if (!quiet) Toast(Tone.Warn, $"No models found in {path}"); (src as IDisposable)?.Dispose(); return; }
            _sources.Add(src);
            if (!_cfg.ModelSources.Contains(path, StringComparer.OrdinalIgnoreCase)) { _cfg.ModelSources.Add(path); _cfg.Save(); }
            if (src is FolderSource { LayoutWarning: { } w }) Log("Note: " + w);
            Log($"Models: added {ShortName(path)} — found {src.Entries.Count:N0} model file(s)");
            if (!quiet) RefreshSourceChips();
            ApplyFilter();
            QueueAnalysis(src.Entries);
        }
        catch (Exception e) { Toast(Tone.Bad, $"Couldn't add {path}: {e.Message}"); }
    }

    /// Re-scans every source (new, changed or deleted files show up) and drops cached textures so edits are visible.
    async Task RefreshModelSources()
    {
        var paths = _sources.Sources.Select(s => s.Description).ToList();
        await StopAnalysis();   // nothing is still reading a source when it is closed
        foreach (var s in _sources.Sources.ToList()) { _sources.Remove(s); (s as IDisposable)?.Dispose(); }
        _reports.Clear();
        ClearTextureCache();
        foreach (var p in paths) await AddModelSourceAsync(p, quiet: true);
        RefreshSourceChips();
        ApplyFilter();
        Log($"Models: refreshed {paths.Count} source(s), {_sources.Sources.Sum(s => s.Entries.Count):N0} model file(s)");
    }

    async Task RemoveModelSource(IModelSource s)
    {
        if (!_sources.Sources.Contains(s)) return;
        _sources.Remove(s);
        _cfg.ModelSources.RemoveAll(p => p.Equals(s.Description, StringComparison.OrdinalIgnoreCase));
        _cfg.Save();
        foreach (var e in _reports.Keys.Where(k => k.Source == s).ToList()) _reports.Remove(e);
        RefreshSourceChips();
        ApplyFilter();
        // the background check may be reading it: stopped first, then carried on for the sources that are left
        await StopAnalysis();
        (s as IDisposable)?.Dispose();
        QueueAnalysis(_sources.Entries);
    }

    void RefreshSourceChips()
    {
        var chips = new List<Control>();
        foreach (var s in _sources.Sources)
        {
            var chip = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 2) };
            var x = new Button { Text = "✕", Width = 24, Height = 22, Margin = new Padding(0, 0, 6, 0), AccessibleName = "Remove " + ShortName(s.Description) };
            x.Click += async (_, _) => await RemoveModelSource(s);
            chip.Controls.Add(x);
            chip.Controls.Add(new Label { Text = $"{ShortName(s.Description)}  ·  {s.Entries.Count:N0}", AutoSize = true, Padding = new Padding(0, 4, 0, 0) });
            chips.Add(chip);
        }
        if (_sources.Sources.Count == 0) chips.Add(new Label { Text = "No sources yet.", AutoSize = true, Tag = "muted" });
        Ui.Replace(_sourceChips, chips);
    }

    static bool GroupMatch(ModelGroup g, string choice) => choice switch
    {
        "Characters & gear" => g != ModelGroup.Environment,
        "Characters" => g == ModelGroup.Character,
        "Link" => true,   // narrowed by file name in ApplyFilter
        "Gear" => g == ModelGroup.Gear,
        "Environment" => g == ModelGroup.Environment,
        _ => true,
    };

    static string ShortName(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        if (name.Equals("romfs", StringComparison.OrdinalIgnoreCase) || name.Equals("Model", StringComparison.OrdinalIgnoreCase))
            name = Path.GetFileName(Path.GetDirectoryName(path.TrimEnd('\\', '/'))!) + "/" + name;
        return name.EndsWith(".nup", StringComparison.OrdinalIgnoreCase) ? "Game dump (.nup)" : name;
    }

    // The background check of the listed model files (changed or original, size-table entry): one queue, worked
    // through by one job, so it can be stopped before a source is closed and started again afterwards.
    readonly List<ModelEntry> _toAnalyze = [];

    /// Files › Models has been shown this session. Until then the model sources are neither opened nor checked: that
    /// read all 7,893 files of the user's source (2.6 GB, on a hard disk) on every core at every start, 31–45 s,
    /// slowing the first previews and the Audio catalog 2–10×, whether or not Models was ever opened.
    bool _modelsWanted;

    /// Called whenever a page comes into view: the first time it is Files › Models, its sources are opened and checked.
    void ModelsMaybeShown()
    {
        // either Files page names its files with the game's own names (GUI-B7: they were only read when the
        // Workshop's dump browser was opened, so the Models list's names depended on that)
        if (_tabs?.SelectedTab is { Text: "Files" }) LoadGameNames();
        if (CurrentTabName == "Workshop") OpenWorkshopDumpOnce();
        if (IsDisposed) return;
        FilesPageShown();
        if (_modelsWanted || CurrentTabName != "Model files") return;
        _modelsWanted = true;
        _ = OpenSavedModelSources();
    }

    /// The model sources saved in the settings, listed, then checked (what was checked before and is unchanged comes
    /// from <see cref="ModelReportCache"/> at once).
    async Task OpenSavedModelSources()
    {
        if (_cfg.ModelSources.Count == 0 && _cfg.ModelSource != null) _cfg.ModelSources.Add(_cfg.ModelSource);
        foreach (var p in _cfg.ModelSources.ToList())
        {
            if (IsDisposed || Life.IsCancellationRequested) return;
            if (File.Exists(p) || Directory.Exists(p)) await AddModelSourceAsync(p, quiet: true);
        }
        if (IsDisposed) return;
        RefreshWorkingModSource();   // the working mod's own files, listed with the sources
        RefreshSourceChips();
        QueueAnalysis(_sources.Entries);
    }

    /// Kept check results per source, for the game data they were made with (opened by the check job).
    readonly Dictionary<IModelSource, ModelReportCache> _reportCaches = [];

    void QueueAnalysis(IEnumerable<ModelEntry> entries)
    {
        // nothing is checked until Files › Models has been shown (ModelsMaybeShown queues everything then)
        if (!_modelsWanted || !_studio.HasGame || IsDisposed) return;
        var waiting = _toAnalyze.ToHashSet();
        var added = entries.Where(e => !_reports.ContainsKey(e) && !waiting.Contains(e)).ToList();
        if (added.Count > 0)
        {
            // the rows the list shows now first, in their order; then characters and gear, environment last
            var shown = new Dictionary<ModelEntry, int>();
            for (int i = 0; i < _view.Count; i++) shown.TryAdd(_view[i], i);
            var ordered = _toAnalyze.Concat(added).OrderBy(e => shown.TryGetValue(e, out int at) ? at : int.MaxValue)
                .ThenBy(e => e.Group == ModelGroup.Environment).ToList();
            _toAnalyze.Clear(); _toAnalyze.AddRange(ordered);
        }
        if (_toAnalyze.Count == 0 || _jobs.IsRunning(AnalyzeJob)) return;
        _ = _jobs.Run(AnalyzeJob, "Checking model files", async job =>
        {
            var game = await Throttle.Background(() => _studio.Game, job.Token); int ver = _studio.Version;
            string gameKey = $"{_cfg.DataRoot}|{ver}";
            int done = 0;
            try
            {
                while (_toAnalyze.Count > 0)
                {
                    // small batches, so the list fills in as it goes; a file unchanged since it was last checked is
                    // not read again
                    var batch = _toAnalyze.Take(200).ToList();
                    var caches = batch.Select(e => e.Source).Distinct()
                        .ToDictionary(s => s, s => _reportCaches.TryGetValue(s, out var c) && c.Game == gameKey ? c : null);
                    var res = await Throttle.Background(() =>
                    {
                        foreach (var s in caches.Keys.ToList()) caches[s] ??= ModelReportCache.Open(s.Description, gameKey);
                        var kept = new List<ModelReport>(); var toRead = new List<ModelEntry>();
                        foreach (var e in batch) { if (caches[e.Source]!.Get(e) is { } r) kept.Add(r); else toRead.Add(e); }
                        var read = ModelAnalyzer.AnalyzeAll(toRead, game, ver, null, job.Token);
                        foreach (var r in read) caches[r.Entry.Source]!.Put(r);
                        return kept.Concat(read).ToList();
                    }, job.Token);
                    foreach (var (s, c) in caches) if (_sources.Sources.Contains(s) && c != null) _reportCaches[s] = c;
                    job.Token.ThrowIfCancellationRequested();
                    var gone = batch.ToHashSet();
                    _toAnalyze.RemoveAll(gone.Contains);
                    foreach (var r in res.Where(r => _sources.Sources.Contains(r.Entry.Source))) _reports[r.Entry] = r;
                    done += batch.Count;
                    job.Report(done, done + _toAnalyze.Count);
                    _models.Invalidate();
                }
            }
            finally
            {
                // what was checked is kept for the next session, also when the check was stopped part way
                var keep = _reportCaches.Where(kv => _sources.Sources.Contains(kv.Key)).Select(kv => (Cache: kv.Value, kv.Key.Entries)).ToList();
                await Task.Run(() => { foreach (var (c, list) in keep) { c.KeepOnly(list); c.Save(); } });
            }
            if (_onlyChanged.Checked) ApplyFilter();
        }, new JobOptions(Quiet: true));
    }

    /// Stops the background check and waits until it has let go of the sources. What it had not reached is dropped
    /// (call <see cref="QueueAnalysis"/> again for what should still be checked).
    async Task StopAnalysis()
    {
        _toAnalyze.Clear();
        _jobs.Cancel(AnalyzeJob);
        await _jobs.WhenEnded(AnalyzeJob);
    }

    string? _modelFileShown, _workshopFileShown;   // the file each Files preview shows

    async Task PreviewSelectedModel()
    {
        var e = Selected().FirstOrDefault();
        if (e == null) return;
        // an animation, skeleton or .mc row: the preview says so instead of keeping the last model and its title
        string? none = e.Kind != ModelKind.Model ? NoPreviewReason(e.RomfsPath) ?? "No 3D preview for this file type." : NoPreviewReason(e.RomfsPath);
        if (none != null)
        {
            ShowNoPreview(_modelFrame, _modelViewport, Describe.Path(e.RomfsPath), e.RomfsPath, none);
            if (_modelViewport != null) { FillPreviewParts(_modelViewport, null); SetModelAnimations(e, null); }   // the old model's clip stops too
            return;
        }
        _modelViewport ??= CreateViewport(_modelFrame);
        if (_modelViewport == null) return;
        _modelFrame.Title = Describe.Path(e.RomfsPath);
        _modelFrame.Description = e.RomfsPath;
        _modelFileStamp = e.DiskPath is { } disk ? LoadOrderFiles.StampOf(disk) : null;
        string shownFile = e.DiskPath + "|" + e.RomfsPath;
        bool same = _modelFileShown == shownFile && _modelViewport.Model != null;   // read again: seen from the same place
        _modelFileShown = shownFile;
        byte[] raw;
        try { raw = await Task.Run(e.ReadRaw); } catch (Exception ex) { Log(ex.Message); return; }
        var model = await LoadPreviewModel(e.DiskPath, e.RomfsPath, raw);
        if (Selected().FirstOrDefault() != e) return;
        string? modRomfs = e.DiskPath != null && e.Source is FolderSource fs && Directory.Exists(Path.Combine(fs.Root, "romfs")) ? Path.Combine(fs.Root, "romfs") : null;
        _modelViewport.KeepView = same;
        try { await ShowInViewport(_modelViewport, model, modRomfs, () => Selected().FirstOrDefault() == e, of: e); }
        finally { _modelViewport.KeepView = false; }
        if (Selected().FirstOrDefault() == e) SetModelAnimations(e, model);
        if (model != null)
            _modelFrame.Description = $"{model.Meshes.Sum(x => x.Indices.Length / 3):N0} triangles  ·  {model.Bones.Count} bones  ·  {model.Materials.Count} materials\n{ShortName(e.Source.Description)}";
    }

    // ------------------------------------------------------------------ the mod that receives edits (shared by Models and Workshop)
    readonly ComboBox _modelsTargetMod = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
    const string NewModItem = "＋ New mod…";
    bool _fillingTargets;

    void FillTargetCombo(ComboBox box)
    {
        _fillingTargets = true;
        box.Items.Clear();
        foreach (var m in _studio.Library.Mods) box.Items.Add(m.Name);
        var current = _studio.Mod?.Root;
        var sel = _studio.Library.Mods.FirstOrDefault(m => m.Folder.Equals(current, StringComparison.OrdinalIgnoreCase));
        if (sel == null && current != null) box.Items.Add(Path.GetFileName(current));
        box.Items.Add(NewModItem);
        box.SelectedItem = sel?.Name ?? (current != null ? Path.GetFileName(current) : null);
        _fillingTargets = false;
    }

    /// A mod picked in the Models or Workshop mod box. The box shows the working mod (it follows the chip); picking
    /// another one there is an explicit "work on this one", so it changes the working mod for every tab and says so
    /// with Undo (WorkOnWithNotice), as a change made anywhere but the chip should (decision 2: the working mod never
    /// changes without the user seeing it).
    void OnTargetModPicked(ComboBox box)
    {
        if (_fillingTargets || box.SelectedItem is not string name) return;
        LibraryMod? m = name == NewModItem ? NewModPrompt() : _studio.Library.Mods.FirstOrDefault(x => x.Name == name);
        if (m == null) { FillTargetCombo(box); return; }
        if (!m.Folder.Equals(_cfg.ModRoot, StringComparison.OrdinalIgnoreCase)) WorkOnWithNotice(m.Folder);
        SyncTargetCombos();
    }

    LibraryMod? NewModPrompt()
    {
        string? name = Prompt("New mod", "Name of the new mod:");
        if (string.IsNullOrWhiteSpace(name)) return null;
        try { var m = _studio.Library.Create(name); Log($"Created mod {m.Name}"); RefreshMods(); return m; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Toast(Tone.Bad, $"Couldn't make the mod \"{name}\": {e.Message}"); return null; }
    }

    void SyncTargetCombos() { FillTargetCombo(_modelsTargetMod); FillTargetCombo(_workshopMod); }

    /// The mod edits go into: the working mod; with none the Into list asks.
    async Task<Workspace.ModWorkspace?> EnsureTargetMod(string question)
    {
        if (WorkingMod != null && _studio.Mod is { } existing) return existing;
        if (await PickWorkingMod(question) is not { } folder) return null;
        SetWorkingMod(folder);
        return _studio.Mod;
    }

    // ================================================================== Workshop (edit one mod with Switch Toolbox)
    readonly ComboBox _workshopMod = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly PreviewFrame _workshopFrame = new() { Title = "Workshop", Description = "Pick a mod, then a model file to preview or edit.", Hints = "Double-click a file to open it in Switch Toolbox" };
    ModelViewport? _workshopViewport;

    TabPage BuildModTab()
    {
        var page = new TabPage("Workshop");
        // left: step 1 (the game dump); right: steps 2 and 3 (edit a mod, check its size table); centre: preview
        var left = new SidePanel("Workshop", 420, DockStyle.Left);
        var right = new SidePanel("Edit a mod", 470, DockStyle.Right);
        // one column per sub-item the rows add (MainForm.RefreshModFiles / Restbl)
        foreach (var (t, w) in new[] { ("File", 220), ("State", 64), ("Dictionary", 64), ("Vanilla size", 80), ("Needed", 80) }) _modFiles.Columns.Add(t, w);
        foreach (var (t, w) in new[] { ("", 24), ("Resource", 200), ("Vanilla", 72), ("Calculated", 72), ("Entry", 72) }) _entries.Columns.Add(t, w);
        _modFiles.BorderStyle = BorderStyle.None; _entries.BorderStyle = BorderStyle.None;
        ListColumns.Fill(_modFiles); ListColumns.Fill(_entries, 1);
        _modFiles.Dock = DockStyle.Fill; _entries.Dock = DockStyle.Fill;
        _modFiles.DoubleClick += (_, _) => EditModFileInToolbox();
        _modFiles.SelectedIndexChanged += async (_, _) => await PreviewWorkshopFile();
        _autoRestbl.Checked = _cfg.AutoRestbl; _autoRecompress.Checked = _cfg.AutoRecompress;
        _autoRestbl.CheckedChanged += (_, _) => { _cfg.AutoRestbl = _autoRestbl.Checked; _cfg.Save(); };
        _autoRecompress.CheckedChanged += (_, _) => { _cfg.AutoRecompress = _autoRecompress.Checked; _cfg.Save(); };
        _version.SelectedIndexChanged += (_, _) =>
        {
            if (_fillingVersions || _version.SelectedItem is not string s || !int.TryParse(s.Replace(".", ""), out int v) || v == _cfg.Version) return;
            _cfg.Version = v; _cfg.Save();
            // what was checked against the other version's size table is checked again, and the installed table is for the old one
            _reports.Clear();
            ApplyFilter();
            QueueAnalysis(_sources.Entries);
            RefreshModFiles();
            RefreshInstallState();
        };
        _workshopMod.SelectedIndexChanged += (_, _) => OnTargetModPicked(_workshopMod);
        _workshopMod.DropDown += (_, _) => FillTargetCombo(_workshopMod);

        left.Body.Controls.Add(BuildDumpSection());   // the column scrolls only when the browser would lose its room (KeepBrowserRoom)

        // ---- right: step 2 (pick + edit files) over step 3 (resource size table), sharing the height
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // the panel's width, not the widest row's (the lists ran off the edge)
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 40));

        var editTop = new Panel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        Stack(editTop,
            _workshopGate,
            Heading("Step 2 · Pick the mod"), _workshopMod,
            Row(Btn("Other folder…", (_, _) => { if (PickFolder("Mod folder (contains or will contain romfs/)") is { } f) WorkOnWithNotice(f); }),
                Btn("Open folder", (_, _) => { string? root = _studio.Mod?.Root; if (OpenModFolderProblem(root) is { } why) Toast(Tone.Warn, why); else System.Diagnostics.Process.Start("explorer.exe", root!); }),
                Btn("Refresh", (_, _) => RefreshModFiles())),
            Heading("Step 3 · Edit its files"),
            Muted("Select a file to preview it. Edit opens it in Switch Toolbox; when Toolbox saves, the app recompresses it for the game and updates the size table (the two switches below).", 48),
            Row(_editInToolbox, Btn("Add edited file…", (_, _) => InstallFile())),
            _editWhy,
            _autoRecompress, _autoRestbl,
            _modFilesEmpty);
        _editInToolbox.Click += (_, _) => EditModFileInToolbox();
        _check.Click += async (_, _) => await Restbl(false);
        _recompress.Click += (_, _) => Recompress();
        _modFilesEmpty.SizeChanged += (_, _) => SetWhy(_modFilesEmpty, _modFilesEmpty.Text);
        _workshopGate.SizeChanged += (_, _) => SetWhy(_workshopGate, _workshopGate.Text);
        _workshopGate.FontChanged += (_, _) => SetWhy(_workshopGate, _workshopGate.Text);
        // Steps 3 and 4 as gates: a button that can't run says why under itself, with the link that fixes it. Bound
        // once the page has its window: binding shows a closed gate's WhyLine, and a control made visible makes its
        // window and its parents' (the page has to have none until it is in Files, MergeFiles: every start logged
        // "The Workshop page already has a window (WhyLine)", the window check of 1.5.3 test 2). The page gets its
        // window when it is first shown, so the gates are right before anyone can see them.
        bool gatesBound = false;
        page.HandleCreated += (_, _) =>
        {
            if (gatesBound) return;
            gatesBound = true;
            Gate.Bind(_editInToolbox, _editWhy, () => CurrentWorkshopGates().Edit);
            Gate.Bind(_check, _checkWhy, () => CurrentWorkshopGates().Check);
            Gate.Bind(_recompress, null, () => CurrentWorkshopGates().Check);
        };
        grid.Controls.Add(editTop, 0, 0);
        grid.Controls.Add(_modFiles, 0, 1);

        var restTop = new Panel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        Stack(restTop,
            Heading("Step 4 · Resource size table"),
            Muted("Every changed file needs room in the game's resource size table, or the game won't load it. Installing (the install pill at the top right) writes one merged table; Check shows what this mod alone needs.", 48),
            Row(new Label { Text = "Game version", AutoSize = true, Padding = new Padding(0, 7, 6, 0) }, _version, _check),
            _checkWhy,
            WorkshopAdvanced());
        grid.Controls.Add(restTop, 0, 2);
        grid.Controls.Add(_entries, 0, 3);
        right.Body.Controls.Add(grid);
        KeepListRoom(right.Body, grid, editTop, restTop);

        _workshopFrame.Stage.Controls.Add(new Label { Text = "3D preview", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "muted" });
        page.Controls.Add(_workshopFrame);
        page.Controls.Add(right);
        page.Controls.Add(left);
        SidePanel.Yield(page, left, right, 280);   // the steps matter more than the preview here
        page.VisibleChanged += (_, _) => { if (page.Visible) UpdateWorkshopSteps(); };
        UpdateWorkshopSteps();
        return page;
    }

    /// The Workshop's right column keeps room for rows in the mod's file list (and the size-table details while they
    /// show): when the steps above and below take the height, the column scrolls instead. Squeezed to a few pixels,
    /// the list drew as a stray small box right of the "Reinstall with a fresh merged RESTBL" toggle.
    void KeepListRoom(Panel column, TableLayoutPanel grid, Control editTop, Control restTop)
    {
        bool fitting = false;
        void Fit()
        {
            if (fitting || column.IsDisposed) return;
            fitting = true;
            try
            {
                int width = Math.Max(1, column.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
                int rows = Metrics.Lines(_modFiles, 6) + _modFiles.Margin.Vertical;
                // the list's row has its share (grid row 1, a percentage) of what the two steps leave, the details' row
                // (grid row 3) the rest: read from the grid, so a change to its RowStyles is followed here
                float listShare = Share(1), detailsShare = Share(3);
                int leftOver = Math.Max((int)Math.Ceiling(rows / listShare), _entries.Visible ? (int)Math.Ceiling((Metrics.Lines(_entries, 4) + _entries.Margin.Vertical) / detailsShare) : 0);
                int need = editTop.GetPreferredSize(new Size(width, 0)).Height + editTop.Margin.Vertical
                         + restTop.GetPreferredSize(new Size(width, 0)).Height + restTop.Margin.Vertical
                         + grid.Padding.Vertical + leftOver;
                var min = new Size(0, need);
                if (column.AutoScrollMinSize != min) column.AutoScrollMinSize = min;
                column.AutoScroll = need > column.ClientSize.Height;
            }
            finally { fitting = false; }
        }
        float Share(int row)
        {
            float total = grid.RowStyles.Cast<RowStyle>().Where(r => r.SizeType == SizeType.Percent).Sum(r => r.Height);
            return row < grid.RowStyles.Count && grid.RowStyles[row].SizeType == SizeType.Percent && total > 0 ? grid.RowStyles[row].Height / total : 1f;
        }
        column.Resize += (_, _) => Fit();
        grid.Layout += (_, _) => Fit();
        _entries.VisibleChanged += (_, _) => Fit();
        column.FontChanged += (_, _) => Fit();
        Fit();
    }

    // Order of operations: until a game dump is set, steps 2-4 explain what's missing instead of failing later.
    readonly Label _workshopGate = new() { Dock = DockStyle.Top, AutoSize = false, Height = 0, Tag = "warn", UseMnemonic = false };

    void UpdateWorkshopSteps()
    {
        var files = GameFiles.Of(_cfg);
        bool haveDump = files != null;
        _dumpStep.Text = haveDump
            ? $"✓ Game dump set: {(files!.Romfs != null ? files.Name : Path.GetFileNameWithoutExtension(files.Path))}"
            : "⚠ Needed first: pick your game dump's romfs folder (a .nup works too). Previews, recompressing for the game and the size table all read game files from it.";
        string stepTag = haveDump ? "muted" : "warn";
        bool retag = _dumpStep.Tag as string != stepTag;
        _dumpStep.Tag = stepTag;
        if (_chooseDump != null && (_chooseDump.Tag as string == "primary") != !haveDump)
        {
            _chooseDump.Tag = haveDump ? null : "primary";
            Theme.Apply(_chooseDump);
        }
        // as tall as its lines at the column's width (a fixed 40 px cut the second line at 144 dpi)
        SetWhy(_workshopGate, haveDump ? "" : "⚠ Do step 1 first (left): set the game dump. Until then files can be listed but not previewed, recompressed or checked.");
        UpdateWorkshopButtons();
        // only the line whose colour (tag) changed is themed again: theming both steps' panels on every showing of
        // the Workshop redrew every field's frame there (the window's own Theme.Apply themes them once, and again on
        // a theme change; the gate line's tag never changes, the why-lines colour themselves)
        if (retag) Theme.Apply(_dumpStep);
    }

    /// Steps 3 and 4: what is missing turns its buttons off, and a line says what to set (Step 4's Check used to
    /// open the crash window without the size-table data). Again whenever the mod or the settings change.
    void UpdateWorkshopButtons() => Gate.RefreshAll();

    (GateState Edit, GateState Check) CurrentWorkshopGates() =>
        WorkshopGates(_studio.HasGame, _cfg.ToolboxExe != null, _studio.Mod != null, item => OpenSetup(item), () => OpenChipMenu(IntoWhich));

    /// Step 4's expert tools (decision 6): Re-apply the game dictionary and the size-table details (the entries
    /// list under it shows while the fold is open; Check opens the fold, so its results are on screen).
    Control WorkshopAdvanced()
    {
        var fold = Remembered(AdvancedFold("workshop.advanced", _recompress));
        SizeTableDetails(fold, _entries, _check);
        return fold;
    }

    /// A fold opens as the user last left it (StudioConfig.UiFolds), and remembers it.
    Fold Remembered(Fold fold)
    {
        fold.Open = _cfg.UiFolds.GetValueOrDefault(fold.Key);
        fold.Toggled += () => { _cfg.UiFolds[fold.Key] = fold.Open; _cfg.Save(); };
        return fold;
    }

    /// Why Workshop's Open folder can't open the mod's folder; null when it can. A mod picked whose folder was
    /// moved or deleted is said as such (it used to say to pick a mod, which was already picked).
    internal static string? OpenModFolderProblem(string? root) =>
        root == null ? "Pick the mod in Step 2 first."
        : Directory.Exists(root) ? null
        : $"The folder of \"{Path.GetFileName(root.TrimEnd('\\', '/'))}\" isn't there any more ({root}). Pick the mod again in Step 2 (“Folder…” finds one that was moved).";

    /// Opens the file selected in the Workshop list in Switch Toolbox, or says why it can't.
    void EditModFileInToolbox()
    {
        if (_modFiles.SelectedItems.Count == 0 || _modFiles.SelectedItems[0].Tag is not string f) { Toast(Tone.Info, "Select a file in the list first."); return; }
        try { _studio.OpenInToolbox(f); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { Toast(Tone.Bad, $"Couldn't open {Path.GetFileName(f)} in Switch Toolbox: {e.Message}"); }
    }

    /// Why a file has no 3D preview (an animation, a skeleton, a mesh-codec .mc file, a texture or any other
    /// non-model file); null for a model the preview can draw.
    internal static string? NoPreviewReason(string romfsPath)
    {
        string what = romfsPath.Contains(".anim.", StringComparison.Ordinal) ? "an animation"
            : romfsPath.Contains(".Skeleton.", StringComparison.Ordinal) ? "a skeleton"
            : romfsPath.EndsWith(".mc", StringComparison.OrdinalIgnoreCase) ? "a packed copy of a model (.mc)"
            : !romfsPath.Contains(".bfres", StringComparison.OrdinalIgnoreCase) ? "not a model"
            : "";
        return what.Length == 0 ? null : $"No 3D preview for this file type ({what}).";
    }

    /// A file the preview can't draw: the frame names it and says so, and the model shown before is taken away (it
    /// used to stay on screen under the new file's name).
    internal static void ShowNoPreview(PreviewFrame frame, ModelViewport? vp, string title, string path, string reason)
    {
        frame.Title = title;
        frame.Description = reason + "\n" + path;
        if (vp is { IsDisposed: false }) { vp.Model = null; vp.Invalidate(); }
    }

    /// What the Workshop's Step 3 (edit) and Step 4 (size table) can do now, and the line that says why a button is
    /// off (Windows shows no tooltip on a disabled button). Add edited file… and Re-apply stay on: they ask which
    /// mod when none is picked.
    internal sealed record WorkshopReadiness(string EditWhy, string CheckWhy, bool CanEdit, bool CanCheck);

    internal static WorkshopReadiness WorkshopWhy(bool haveData, bool haveToolbox, bool haveMod) => new(
        !haveMod ? "Pick the mod in Step 2 first, or choose the working mod at the top (Into: ▾)."
            : !haveToolbox ? "Edit needs Switch Toolbox (optional in Settings › Setup)." : "",
        !haveData ? "Check and Re-apply need the size-table data (the RESTBL Calculator data folder): set it up in Settings › Setup." : "",
        CanEdit: haveMod && haveToolbox,
        CanCheck: haveData);

    readonly WhyLine _editWhy = new() { Dock = DockStyle.Top, AutoSize = true, Tag = "muted", UseMnemonic = false, Visible = false };
    readonly WhyLine _checkWhy = new() { Dock = DockStyle.Top, AutoSize = true, Tag = "muted", UseMnemonic = false, Visible = false };
    readonly Label _modFilesEmpty = new() { Dock = DockStyle.Top, Height = 0, Tag = "muted", UseMnemonic = false };
    readonly Button _editInToolbox = new() { Text = "Edit selected in Toolbox", AutoSize = true, Margin = new Padding(3), Tag = "primary" };
    readonly Button _check = new() { Text = "Check", AutoSize = true, Margin = new Padding(3) };
    readonly Button _recompress = new() { Text = "Re-apply game dictionary", AutoSize = true, Margin = new Padding(3) };

    /// Sets a "why" line: it takes the lines its text needs at the panel's width, none when empty.
    static void SetWhy(Label l, string text)
    {
        if (l.Text != text) l.Text = text;
        int h = text.Length == 0 || l.Width < 40 ? 0 : TextRenderer.MeasureText(text, l.Font, new Size(l.Width, 0), TextFormatFlags.WordBreak).Height + 4;
        if (l.Height != h) l.Height = h;
    }

    async Task PreviewWorkshopFile()
    {
        if (_modFiles.SelectedItems.Count == 0 || _modFiles.SelectedItems[0].Tag is not string f || _studio.Mod is not { } mod) return;
        string rel = Path.GetRelativePath(mod.Romfs, f).Replace('\\', '/');
        if (NoPreviewReason(rel) is { } none) { ShowNoPreview(_workshopFrame, _workshopViewport, Describe.Path(rel), rel, none); if (_workshopViewport != null) FillPreviewParts(_workshopViewport, null); return; }
        _workshopFrame.Title = Describe.Path(rel);
        _workshopFrame.Description = rel;
        _workshopViewport ??= CreateViewport(_workshopFrame);
        if (_workshopViewport == null) return;
        bool StillWanted() => _modFiles.SelectedItems.Count > 0 && _modFiles.SelectedItems[0].Tag as string == f;
        _workshopFileStamp = LoadOrderFiles.StampOf(f);
        bool same = _workshopFileShown == f && _workshopViewport.Model != null;
        _workshopFileShown = f;
        var model = await LoadPreviewModel(f, rel);
        if (!StillWanted()) return;   // another file was picked while this one loaded
        _workshopViewport.KeepView = same;
        try { await ShowInViewport(_workshopViewport, model, mod.Romfs, stillWanted: StillWanted); }
        finally { _workshopViewport.KeepView = false; }
        if (!StillWanted()) return;
        if (model != null) _workshopFrame.Description = $"{model.Meshes.Sum(x => x.Indices.Length / 3):N0} triangles  ·  {model.Bones.Count} bones  ·  {model.Materials.Count} materials";
    }

    // ================================================================== Settings (grouped cards, auto-save)
    readonly Dictionary<TextBox, Label> _pathStatus = [];

    TabPage BuildSettingsTab()
    {
        var page = new TabPage("Settings");
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(0, 10, 0, 10) };
        var column = new Panel { Width = 900, AutoSize = true, Location = new Point(0, 0) };
        scroll.Resize += (_, _) => column.Left = Math.Max(10, (scroll.ClientSize.Width - column.Width) / 2);
        scroll.Controls.Add(column);

        var gameCard = Card("Game files", "Where the studio finds the game and the tools it builds on.");
        Stack(gameCard.Body,
            PathRow("Game dump: romfs folder", RomfsHelp, _sRomfs, () => PickFolder("Your dump's romfs folder", _cfg.GameRomfs), RomfsOk, RomfsText),
            PathRow("Game dump: .nup file (optional)", "Read when there is no romfs folder.", _sNup, () => PickFile("NUP dumps (*.nup)|*.nup"), p => File.Exists(p)),
            PathRow("RESTBL Calculator data", "Vanilla size tables, checksums and zstd dictionaries (the RESTBL Calculator is a required download).", _sData, () => PickFolder("RestblCalculator-win-x64\\Data"), p => GameData.FindDataRoot(p) != null),
            RestblToolRow(),
            PathRow("Switch Toolbox", "The program the Edit buttons open.", _sToolbox, () => PickFile("Toolbox.exe|Toolbox.exe"), File.Exists),
            _sToolboxRomfs);
        _sToolboxRomfs.Dock = DockStyle.Top; _sToolboxRomfs.AutoSize = false; _sToolboxRomfs.Height = 22; _sToolboxRomfs.Tag = "muted";

        var modsCard = Card("Mods", "Your mod library and the emulators mods get installed into.");
        Stack(modsCard.Body,
            PathRow("Mod library folder", "Every mod lives here, one folder each.", _sLibrary, () => PickFolder("Mod library folder", _cfg.ModLibrary), Directory.Exists),
            HairSwitchRow(),
            Heading("Emulator targets"), Muted("Each mod that is on gets installed into every target that is on.", 22),
            _targetsPanel,
            Row(Btn("Add Eden…", (_, _) => AddTarget(TargetLayout.Eden)), Btn("Add Ryujinx…", (_, _) => AddTarget(TargetLayout.Ryujinx)), Btn("Add custom folder…", (_, _) => AddTarget(TargetLayout.Custom))));

        var looksCard = Card("Appearance", "");
        // One choice for the two looks (review 3, GUI-C10: it was two switches that always mirrored each other)
        _lookHyrule.CheckedChanged += (_, _) => { if (_lookHyrule.Checked) PickLook(Theme.Mode.Hyrule); };
        _lookDark.CheckedChanged += (_, _) => { if (_lookDark.Checked) PickLook(Theme.Mode.Dark); };
        ShowLook();
        // 3D preview quality (StudioConfig.Light3D): Automatic (light on a PC with little memory or a weak GPU), Light, Full
        _light3D.Items.Clear();
        _light3D.Items.AddRange([.. Light3DChoices]);
        _light3D.SelectedIndex = Light3DIndex(_cfg.Light3D);
        _light3D.SelectedIndexChanged += (_, _) =>
        {
            var want = Light3DSetting(_light3D.SelectedIndex);
            if (want == _cfg.Light3D) return;
            _cfg.Light3D = want; _cfg.Save();
            ApplyLight3D();
        };
        Stack(looksCard.Body,
            LookRow(),
            ChoiceRow("3D preview", Light3DHint, _light3D));

        // the Switch game's files, mods and tools show only while the Switch game is picked; every other game gets
        // its own card (game files, what it runs on) in their place (MainForm.GameSettings.cs)
        _switchSettings.Clear();
        _switchSettings.AddRange([Spaced(BuildSetupCard()), Spaced(gameCard), Spaced(modsCard), Spaced(BuildToolUpdatesCard()), Spaced(BuildRepairsCard())]);
        _modeSettings = Spaced(BuildModeSettingsCard());
        Control[] cards = [.. _switchSettings, _modeSettings, looksCard, Spaced(BuildAppCard())];
        // the cards in two columns across the page's width (alternating left and right)
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var colL = new Panel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 7, 0) };
        var colR = new Panel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(7, 0, 0, 0) };
        Stack(colL, [.. cards.Where((_, i) => i % 2 == 0)]);
        Stack(colR, [.. cards.Where((_, i) => i % 2 == 1)]);
        grid.Controls.Add(colL, 0, 0);
        grid.Controls.Add(colR, 1, 0);
        column.Controls.Add(grid);
        scroll.Resize += (_, _) => { column.Width = Math.Max(600, scroll.ClientSize.Width - 24); column.Left = 12; };
        page.Controls.Add(scroll);
        _settingsScroll = scroll;
        // the cards settle to their rows' heights whenever the page's width changes or it is shown (GUI-UI2), and
        // again soon after a row changes its height on its own (a help line wraps, a status line grows)
        scroll.Resize += (_, _) => SettleSettingsCards();
        page.VisibleChanged += (_, _) => { if (page.Visible) SettleSettingsCards(); };
        foreach (var card in Descendants(scroll).OfType<CardPanel>())
            card.Body.ControlAdded += (_, e) => { if (e.Control is { } row) row.SizeChanged += (_, _) => SettleSoon(); };
        foreach (var card in Descendants(scroll).OfType<CardPanel>())
            foreach (Control row in card.Body.Controls) row.SizeChanged += (_, _) => SettleSoon();
        return page;
    }

    // ------------------------------------------------------------------ Appearance › Look (GUI-C10)

    /// Settings › Appearance › Look: Hyrule or Dark, one choice (it was two switches, "Hyrule style" and "Dark
    /// Mode", where turning one off turned the other on). Saved as the config's two old fields, always as a pair, so
    /// an older copy reads it the same; MigrateLook still mends an old contradictory pair on load.
    readonly RadioButton _lookHyrule = new() { Text = "Hyrule", AutoSize = true, AccessibleName = "Look: Hyrule", AccessibleDescription = "Warm, game-menu look" };
    readonly RadioButton _lookDark = new() { Text = "Dark", AutoSize = true, AccessibleName = "Look: Dark", AccessibleDescription = "Night-blue file-select look" };

    internal const string LookSetting = "Look";
    internal const string LookHint = "Hyrule: warm, game-menu look. Dark: night-blue file-select look.";

    /// Shows the saved look on the choice (without picking it again).
    void ShowLook()
    {
        bool dark = ThemeModeOf(_cfg) == Theme.Mode.Dark;
        if (_lookDark.Checked != dark) _lookDark.Checked = dark;
        if (_lookHyrule.Checked == dark) _lookHyrule.Checked = !dark;
    }

    /// Picks a look: saved, applied at once, and shown on the choice (also from the command palette).
    internal void PickLook(Theme.Mode look)
    {
        bool toDark = look == Theme.Mode.Dark;
        bool changed = _cfg.DarkMode != toDark || _cfg.HyruleStyle == toDark;
        _cfg.DarkMode = toDark; _cfg.HyruleStyle = !toDark;
        ShowLook();
        if (!changed && Theme.Current == ThemeMode()) return;
        _cfg.Save();
        Theme.Set(ThemeMode());
    }

    /// The Look row: its title and help, and the two choices on one line under them (wrapping at the card's width).
    Control LookRow()
    {
        var p = new Panel { Dock = DockStyle.Top, Height = 64, AccessibleRole = AccessibleRole.Grouping, AccessibleName = LookSetting };
        var head = new Label { Text = LookSetting, AutoSize = true, UseMnemonic = false, Font = Theme.UiFont(9.5f, FontStyle.Bold) };
        var note = new Label { Text = LookHint, AutoSize = true, UseMnemonic = false, Tag = "muted" };
        var choices = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = Padding.Empty, Padding = Padding.Empty, BackColor = Color.Transparent };
        choices.Controls.AddRange([_lookHyrule, _lookDark]);
        p.Controls.AddRange([head, note, choices]);
        bool laying = false;
        void Lay()
        {
            if (laying || p.ClientSize.Width <= 0) return;
            laying = true;
            try
            {
                int s = Metrics.S(p), width = p.ClientSize.Width;
                var wrap = new Size(width, 0);
                if (note.MaximumSize != wrap) note.MaximumSize = wrap;
                var m = new Padding(0, 0, 2 * s, 0);
                foreach (Control c in choices.Controls) if (c.Margin != m) c.Margin = m;
                if (choices.MaximumSize != wrap) choices.MaximumSize = wrap;
                head.Location = Point.Empty;
                note.Location = new Point(0, head.Bottom);
                choices.Location = new Point(0, note.Bottom + s / 2);
                int h = choices.Bottom + s;
                if (p.Height != h) p.Height = h;
            }
            finally { laying = false; }
        }
        p.Layout += (_, _) => Lay();
        p.SizeChanged += (_, _) => Lay();
        return p;
    }

    // ------------------------------------------------------------------ the cards' heights (GUI-UI2)

    Panel? _settingsScroll;
    bool _settling, _settleQueued;

    static IEnumerable<Control> Descendants(Control c) { foreach (Control ch in c.Controls) { yield return ch; foreach (var x in Descendants(ch)) yield return x; } }

    /// Settings' rows size themselves from their text in their own layout (a help line wraps at the card's width),
    /// which runs while their card is being laid out: the card, and the columns around it, kept the height from
    /// before (at 1,100 px the N64 card's folder row was cut off, and the App card's path ran into the next line).
    /// This lays each card out again from its rows up to the page, until no height changes.
    internal void SettleSettingsCards()
    {
        if (_settling || _settingsScroll is not { } scroll || scroll.ClientSize.Width <= 0) return;
        _settling = true;
        try
        {
            var cards = Descendants(scroll).OfType<CardPanel>().ToList();
            for (int pass = 0; pass < 4; pass++)
            {
                // the cards first with the page held, then the page once: laying the page out again after each card was
                // half the time Settings took to open
                var heights = cards.ConvertAll(c => c.Height);
                var held = scroll.Controls.Cast<Control>().Prepend(scroll).ToList();
                foreach (var h in held) h.SuspendLayout();
                try { foreach (var card in cards) { foreach (Control row in card.Body.Controls) row.PerformLayout(); card.Body.PerformLayout(); card.PerformLayout(); } }
                finally { for (int i = held.Count - 1; i >= 0; i--) held[i].ResumeLayout(true); }
                if (cards.ConvertAll(c => c.Height).SequenceEqual(heights)) break;
            }
            // the column around the cards only grows on its own: it kept the room of cards that got shorter
            foreach (Control column in scroll.Controls)
                if (column.Controls.Count > 0) column.Height = column.Controls.Cast<Control>().Max(c => c.Bottom) + column.Padding.Bottom;
        }
        finally { _settling = false; }
    }

    /// <see cref="SettleSettingsCards"/> once the current layout is done (rows change height inside it).
    void SettleSoon()
    {
        if (_settling || _settleQueued || !IsHandleCreated) return;
        _settleQueued = true;
        BeginInvoke(() => { _settleQueued = false; SettleSettingsCards(); });
    }

    sealed class CardPanel : Panel
    {
        public Panel Body { get; } = new() { Dock = DockStyle.Top, AutoSize = true };

        public CardPanel() => SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);

        /// Each card is framed like the side panels: the double frame with gold corner curls.
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            float k = DeviceDpi / 96f;
            Ornaments.DrawFrame(e.Graphics, new RectangleF(1, 1, Width - 3, Height - 3), k);
        }
    }

    static CardPanel Card(string title, string subtitle)
    {
        var c = new CardPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(18, 12, 18, 14), Tag = "card" };
        c.Controls.Add(c.Body);
        if (subtitle.Length > 0) c.Controls.Add(FitHeight(new Label { Text = subtitle, Dock = DockStyle.Top, Height = 24, Tag = "muted", UseMnemonic = false }));
        c.Controls.Add(new Label { Text = title, Dock = DockStyle.Top, Height = 32, Font = Theme.TitleFont(14f), Tag = "gold" });
        c.Body.BackColor = Color.Transparent;
        return c;
    }

    /// <param name="say">the row's line for what the box holds (null: always <paramref name="help"/>)</param>
    Control PathRow(string title, string help, TextBox box, Func<string?> browse, Func<string, bool> valid, Func<string, string>? say = null)
    {
        var p = new Panel { Dock = DockStyle.Top, Height = 70 };
        var status = new Label { AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Tag = "muted", UseMnemonic = false };
        _pathStatus[box] = status;
        box.Width = 560;
        var change = new Button { Text = "Change…", AutoSize = true };
        change.Click += (_, _) => { if (browse() is { } v) { box.Text = v; SaveSettings(); } };
        box.Leave += (_, _) => SaveSettings();   // saves (and resets) only what was actually edited
        // the check looks at the disk (a network path can take a while): once the typing pauses, not on every key
        var note = new Label { Text = help, AutoSize = true, UseMnemonic = false, Tag = "muted" };
        void Check()
        {
            UpdateStatus(box, valid);
            if (say != null) note.Text = box.Text.Trim().Length == 0 ? help : say(box.Text);
        }
        var checkSoon = Ui.Debounce(box, 300, Check);
        if (say != null) _dumpSettled += Check;
        box.TextChanged += (_, _) => { if (box.Focused) checkSoon(); else Check(); };
        // the title and the help are the row's first two labels (MainForm.GameSettings.cs renames them)
        var head = new Label { Text = title, AutoSize = true, UseMnemonic = false, Font = Theme.UiFont(9.5f, FontStyle.Bold) };
        p.Controls.AddRange([head, note, box, change, status]);
        // stacked from the parts' own heights, set again on every layout (it was laid out in pixels at 100%: at 150%
        // Change… ran past the row into the next row's title): the title, the help (wrapping at the row's width),
        // then the box, Change… and the status centred on one line, half a line under the help
        bool laying = false;
        void Lay()
        {
            if (laying || p.ClientSize.Width <= 0) return;
            laying = true;
            try
            {
                int s = Metrics.S(p), width = p.ClientSize.Width;
                var wrap = new Size(Math.Max(Metrics.Lines(p, 6), width), 0);
                if (note.MaximumSize != wrap) note.MaximumSize = wrap;
                head.Location = Point.Empty;
                int y = head.Bottom;
                bool helped = note.Text.Length > 0;   // (Visible says false while the tab isn't shown)
                if (note.Visible != helped) note.Visible = helped;
                if (helped) { note.Location = new Point(0, y); y = note.Bottom; }
                y += s / 2;
                int statusWidth = new[] { "○ not set", "✓ found", "⚠ not found" }.Max(t => TextRenderer.MeasureText(t, status.Font).Width) + s / 2;
                int line = Math.Max(box.Height, change.Height);
                int boxWidth = Math.Max(Metrics.Lines(p, 8), width - change.Width - statusWidth - 2 * s);
                if (box.Width != boxWidth) box.Width = boxWidth;
                box.Location = new Point(0, y + (line - box.Height) / 2);
                change.Location = new Point(box.Right + s, y + (line - change.Height) / 2);
                status.Bounds = new Rectangle(change.Right + s, y, statusWidth, line);
                int h = y + line + s / 2;
                if (p.Height != h) p.Height = h;
            }
            finally { laying = false; }
        }
        p.Layout += (_, _) => Lay();
        note.TextChanged += (_, _) => { note.Visible = note.Text.Length > 0; p.PerformLayout(); };   // the game settings card renames it
        head.TextChanged += (_, _) => p.PerformLayout();
        UpdateStatus(box, valid);
        return p;
    }

    const string RomfsHelp = "The extracted romfs of your own dump of the game. Every original file is read from it.";

    /// The game's romfs; next to a .nup, the part Switch Toolbox needs is enough.
    bool RomfsOk(string p) => RomfsDump.At(p) != null || (File.Exists(_cfg.GameNup) && ToolboxBridge.ExternalStringTable(p) != null);

    /// The romfs row's line: the version found, or what is wrong with the folder.
    string RomfsText(string p) =>
        RomfsDump.Find(p, out var why) is { } r ? SetupActions.RomfsNote(_cfg, r) ?? $"Game version {r.VersionName}."
        : RomfsOk(p) ? RomfsHelp : why!;

    void UpdateStatus(TextBox box, Func<string, bool> valid)
    {
        if (!_pathStatus.TryGetValue(box, out var s)) return;
        bool ok = box.Text.Length > 0 && SafeValid(valid, box.Text);
        s.Text = box.Text.Length == 0 ? "○ not set" : ok ? "✓ found" : "⚠ not found";
        // the colour is named in the Tag, so a theme change keeps it (it used to fall back to plain text)
        s.Tag = box.Text.Length == 0 ? "muted" : ok ? "good" : "warn";
        s.ForeColor = box.Text.Length == 0 ? Theme.Muted : ok ? Theme.Good : Theme.Warn;
        static bool SafeValid(Func<string, bool> v, string t) { try { return v(t); } catch { return false; } }
    }

    /// Settings › Appearance › 3D preview: Automatic / Light / Full (StudioConfig.Light3D null / true / false).
    readonly ComboBox _light3D = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, AccessibleName = "3D preview quality" };

    internal static readonly string[] Light3DChoices = ["Automatic (light on smaller PCs)", "Light (faster)", "Full quality"];

    internal const string Light3DHint = "Light: no edge smoothing, textures up to 1024 px, 30 frames a second. Texture size and frame rate change at once; smoothing changes for previews opened afterwards.";

    /// The choice shown for a setting, and the setting a choice saves.
    internal static int Light3DIndex(bool? setting) => setting switch { null => 0, true => 1, false => 2 };
    internal static bool? Light3DSetting(int index) => index switch { 1 => true, 2 => false, _ => null };

    /// A title, a muted line under it and a drop-down beside the title (as <see cref="SwitchRow"/> places a switch).
    static Control ChoiceRow(string title, string help, ComboBox box)
    {
        var p = new Panel { Dock = DockStyle.Top, Height = 64 };
        var head = new Label { Text = title, AutoSize = true, Font = Theme.UiFont(9.5f, FontStyle.Bold) };
        var note = new Label { Text = help, AutoSize = false, Tag = "muted", UseMnemonic = false };
        p.Controls.AddRange([head, box, note]);
        bool laying = false;
        void Lay()
        {
            if (laying || p.ClientSize.Width <= 0) return;
            laying = true;
            try
            {
                int s = Metrics.S(p);
                head.Location = new Point(0, s / 2);
                box.Location = new Point(head.Right + s, 0);
                int w = Math.Max(Metrics.L(p) * 4, p.ClientSize.Width);
                int h = TextRenderer.MeasureText(note.Text, note.Font, new Size(w, 0), TextFormatFlags.WordBreak).Height;
                note.Bounds = new Rectangle(0, Math.Max(head.Bottom, box.Bottom) + s / 2, w, h);
                int need = note.Bottom + s;
                if (p.Height != need) p.Height = need;
            }
            finally { laying = false; }
        }
        p.Layout += (_, _) => Lay();
        p.SizeChanged += (_, _) => Lay();
        return p;
    }

    static Control SwitchRow(string title, string help, ToggleSwitch sw)
    {
        var p = new Panel { Dock = DockStyle.Top, Height = 48 };
        sw.Location = new Point(0, 8);
        if (string.IsNullOrEmpty(sw.AccessibleName)) sw.AccessibleName = title;
        var head = new Label { Text = title, Location = new Point(58, 4), AutoSize = true, UseMnemonic = false, Font = Theme.UiFont(9.5f, FontStyle.Bold) };
        var note = new Label { Text = help, Location = new Point(58, 22), AutoSize = true, UseMnemonic = false, Tag = "muted" };
        p.Controls.Add(sw);
        p.Controls.Add(head);
        p.Controls.Add(note);
        // laid out from the parts' own sizes on every layout (review 3, GUI-UI2: the help ran past the card's edge
        // at 1,100 px): the switch, then the title and the help beside it, the help wrapping at the row's width
        bool laying = false;
        void Lay()
        {
            if (laying || p.ClientSize.Width <= 0) return;
            laying = true;
            try
            {
                int s = Metrics.S(p);
                int x = sw.Width + 2 * s;
                var wrap = new Size(Math.Max(Metrics.Lines(p, 6), p.ClientSize.Width - x), 0);
                if (note.MaximumSize != wrap) note.MaximumSize = wrap;
                if (head.MaximumSize != wrap) head.MaximumSize = wrap;
                head.Location = new Point(x, s / 2);
                note.Location = new Point(x, head.Bottom);
                sw.Location = new Point(0, head.Top + Math.Max(0, (head.Height - sw.Height) / 2) + s / 4);
                int h = Math.Max(note.Bottom, sw.Bottom) + s;
                if (p.Height != h) p.Height = h;
            }
            finally { laying = false; }
        }
        p.Layout += (_, _) => Lay();
        p.SizeChanged += (_, _) => Lay();
        return p;
    }
}
