using OotModStudio.Export.N64;
using OotModStudio.Export.Otr;
using OotModStudio.Games;
using OotModStudio.Games.Ctr;
using OotModStudio.Import;
using OotModStudio.Import.Materials;
using OotModStudio.Preview.Render;
using OotModStudio.Workspace;

namespace OotModStudio.Gui.Modes;

/// The "Game modes" tab: pick N64 OoT / N64 MM / OoT3D / MM3D (the Switch game keeps its own tabs), see what the
/// mode supports, build mods from 3D files (N64: .zobj, .o2r, .otr; 3DS: texture replacements), keep them in the
/// mode's library and install them into the ports, recompilations and emulators found on this PC.
public sealed class ModesPanel : UserControl
{
    readonly Studio _studio;
    readonly ModesConfig _cfg;
    readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, DropDownWidth = 460, Margin = new Padding(0, 2, 0, 2), AccessibleName = "Game mode" };
    readonly Label _desc = new() { AutoSize = false, Dock = DockStyle.Fill, Margin = Padding.Empty, AutoEllipsis = true, UseMnemonic = false, Tag = "muted" };
    readonly ListView _features = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.None, MultiSelect = false, HideSelection = false, ShowItemToolTips = true };
    readonly Label _featureNote = new() { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(6, 4, 6, 0), AutoEllipsis = true, UseMnemonic = false, Tag = "muted" };
    /// What just happened (an install, a delete, a build, a look for installs): under the preview on every tab this
    /// panel shows, outside the sub-tabs, so it is seen whichever of them is open. The details stay in the build log.
    readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 24, Padding = new Padding(6, 4, 6, 0), AutoEllipsis = true, UseMnemonic = false, Tag = "muted" };
    readonly ListBox _chars = new() { Dock = DockStyle.Fill, IntegralHeight = false, Margin = Padding.Empty };
    readonly CheckedListBox _mods = new() { Dock = DockStyle.Fill, IntegralHeight = false, CheckOnClick = true, Margin = Padding.Empty };
    readonly CheckedListBox _targets = new() { Dock = DockStyle.Fill, IntegralHeight = false, CheckOnClick = true, HorizontalScrollbar = true, Margin = Padding.Empty };
    readonly TextBox _file = new() { Dock = DockStyle.Fill };
    readonly ComboBox _character = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly NumericUpDown _tris = new() { Minimum = 0, Maximum = 100000, Increment = 100, Width = 80, Dock = DockStyle.Left };
    // options are switches; the files to build stay tick boxes (a pick-several list)
    readonly ToggleSwitch _rigid = new(), _colours = new(), _modelHands = new();
    readonly ComboBox _texFormat = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90, Dock = DockStyle.Left };
    readonly CheckBox _outZobj = new() { Text = ".zobj (ModLoader64 / PlayerModelManager): turned off until further notice", Checked = false, Enabled = false };
    readonly CheckBox _outO2r = new() { Text = ".o2r (Ship of Harkinian / 2Ship)", Checked = true };
    readonly CheckBox _outOtr = new() { Text = ".otr (older ports)" };
    readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 8.5f) };
    readonly Button _build = new() { Text = "Build mod", AutoSize = true, Dock = DockStyle.Left, Tag = "primary" };
    readonly Panel _previewHost = new() { Dock = DockStyle.Fill };
    readonly Label _noPreview = new() { Text = "3D preview", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "muted" };
    ModelViewport? _viewport;
    readonly SidePanel _buildPanel = new("Make a Link replacement", MidWidth, DockStyle.Left);
    readonly Panel _n64Box = new() { Dock = DockStyle.Top, AutoSize = true };
    readonly Panel _ctrBox = new() { Dock = DockStyle.Top, AutoSize = true, Visible = false };
    readonly ListBox _ctrTextures = new() { Height = 200, IntegralHeight = false };
    readonly TextBox _ctrRomfsPath = new() { Text = "romfs/actor/zelda_link_child_new.zar" };
    byte[]? _ctrFile; string? _ctrFileName;
    Action? _buildLogTab;   // brings the build log forward (a failed build is said there)
    Action? _featuresTab;   // back to "What this mode supports", as the user's click does
    ModeLibrary? _lib;
    const int LeftWidth = 380, MidWidth = 450;

    GameMode Mode => (GameMode)_mode.SelectedItem!;

    /// The game shown (N64 or 3DS; the Switch game has the app's own tabs). Setting it reloads everything.
    public GameMode Game
    {
        get => Mode;
        set { if (value != GameModes.SwitchOot && value != Mode) _mode.SelectedItem = value; }
    }

    // the panel's sections, so each of the app's tabs can show the part that belongs to it (see Arrange)
    SidePanel _charPanel = null!, _libPanel = null!, _right = null!;
    readonly Panel _notice = new() { Dock = DockStyle.Fill, Padding = new Padding(40, 30, 40, 20), AutoScroll = true };
    readonly Label _noticeTitle = new() { Dock = DockStyle.Top, Height = 40, Tag = "gold", UseMnemonic = false };
    readonly Label _noticeText = new() { Dock = DockStyle.Top, AutoSize = false, Height = 60, UseMnemonic = false, Tag = "muted" };
    readonly Label _noticeList = new() { Dock = DockStyle.Top, AutoSize = false, Height = 300, UseMnemonic = false };
    string? _arranged;

    public ModesPanel(Studio studio, ModesConfig? config = null)
    {
        _studio = studio;
        _cfg = config ?? ModesConfig.Load();
        foreach (var m in GameModes.All) _mode.Items.Add(m);
        _mode.SelectedItem = GameModes.Get(_cfg.CurrentMode) ?? GameModes.N64Oot;
        if (_mode.SelectedItem == GameModes.SwitchOot) _mode.SelectedItem = GameModes.N64Oot;
        foreach (var f in Enum.GetNames<N64TexFormat>()) _texFormat.Items.Add(f);
        _texFormat.SelectedIndex = 0;
        _features.Columns.Add("Feature", 116); _features.Columns.Add("Here", 62); _features.Columns.Add("Switch", 62); _features.Columns.Add("How / why", 300);
        ListColumns.Fill(_features, 3, 140);   // the long column takes the rest; the selected row's text shows in full below

        // left columns: the game's characters; its library and install targets (framed like the other tabs' columns)
        _charPanel = new SidePanel("Characters", LeftWidth, DockStyle.Left);
        _charPanel.Body.AutoScroll = false;
        var charGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        charGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        charGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 60)); charGrid.Controls.Add(_desc, 0, 0);
        charGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); charGrid.Controls.Add(_chars, 0, 1);
        _charPanel.Body.Controls.Add(charGrid);
        var left = _libPanel = new SidePanel("Mod Library", LeftWidth, DockStyle.Left);
        left.Body.AutoScroll = false;
        var addTarget = new Button { Text = "Add install folder…", AutoSize = true };
        var rescan = new Button { Text = "Find installs", AutoSize = true };
        var install = new Button { Text = "Install", AutoSize = true }; var openLib = new Button { Text = "Folder", AutoSize = true }; var del = new Button { Text = "Delete", AutoSize = true };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Add(Control c, SizeType type, float size) { grid.RowStyles.Add(new RowStyle(type, size)); grid.Controls.Add(c, 0, grid.RowStyles.Count - 1); }
        // the game is picked with the switch at the top right of the window (the box stays as the panel's state)
        _mode.Visible = false;
        Add(_mode, SizeType.Absolute, 0);
        Add(Bar(install, openLib, del), SizeType.Absolute, 36); Add(_mods, SizeType.Percent, 55);
        Add(Heading("Install targets (ticked get the mods)"), SizeType.Absolute, 28); Add(_targets, SizeType.Percent, 45);
        Add(Bar(rescan, addTarget), SizeType.Absolute, 36);
        left.Body.Controls.Add(grid);

        // middle: what gets built
        BuildN64Box();
        BuildCtrBox();
        _buildPanel.Padding = new Padding(3, 11, 3, 11);   // between two panels: no outer margin of its own
        _buildPanel.Body.Controls.Add(_ctrBox); _buildPanel.Body.Controls.Add(_n64Box);

        // right: the preview over what the mode supports and the build log
        var right = _right = new SidePanel("Preview", 0, DockStyle.Fill);
        right.Padding = new Padding(3, 11, 11, 11);
        right.Body.AutoScroll = false;
        var tabs = new SubTabs("What this mode supports", "Build log");
        var featurePage = new Panel { Dock = DockStyle.Fill };
        featurePage.Controls.Add(_features); featurePage.Controls.Add(_featureNote);
        var logPage = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 4, 0, 0), Visible = false };
        logPage.Controls.Add(_log);
        var box = new TabBox { Dock = DockStyle.Fill };
        box.Controls.Add(featurePage); box.Controls.Add(logPage);
        tabs.SelectedChanged += i => { featurePage.Visible = i == 0; logPage.Visible = i == 1; _logShown = i == 1; };
        _buildLogTab = () => tabs.Selected = 1;
        _featuresTab = () => tabs.Selected = 0;
        var lower = new Panel { Dock = DockStyle.Bottom, Height = 236 };
        lower.Controls.Add(box); lower.Controls.Add(tabs);
        _previewHost.Controls.Add(_noPreview);
        right.Body.Controls.Add(_previewHost);
        right.Body.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 8 });
        right.Body.Controls.Add(lower);
        right.Body.Controls.Add(_status);   // added last: docked first, so it sits at the very bottom

        // the note a tab shows when this game has nothing for it yet
        _noticeTitle.Font = Theme.TitleFont(15f);
        _noticeList.Font = Theme.UiFont(10f);
        _notice.Controls.Add(_noticeList); _notice.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10 }); _notice.Controls.Add(_noticeText); _notice.Controls.Add(_noticeTitle);
        _notice.Resize += (_, _) => FitNotice();

        Arrange(null);
        // a narrow window: the two columns give up width so the preview keeps some
        void Fit()
        {
            float k = Math.Clamp((ClientSize.Width - 330) / (float)(LeftWidth + MidWidth), .7f, 1f);
            left.Width = _charPanel.Width = (int)(LeftWidth * k); _buildPanel.Width = (int)(MidWidth * k);
        }
        Resize += (_, _) => Fit();

        _mode.SelectedIndexChanged += (_, _) => { _cfg.CurrentMode = Mode.Id; Save(); Reload(); };
        rescan.Click += (_, _) => ReloadTargets(scan: true);
        addTarget.Click += (_, _) => AddTarget();
        install.Click += async (_, _) => { install.Enabled = false; try { await Install(); } finally { if (!install.IsDisposed) install.Enabled = true; } };
        openLib.Click += (_, _) => { if (_lib != null) System.Diagnostics.Process.Start("explorer.exe", _lib.Root); };
        del.Click += (_, _) => Delete();
        _mods.ItemCheck += (_, e) => BeginInvoke(() => { if (_lib == null || e.Index >= _lib.Mods.Count) return; _lib.Mods[e.Index].Enabled = _mods.GetItemChecked(e.Index); _lib.Save(); });
        _targets.ItemCheck += (_, e) => BeginInvoke(SaveTargetChoice);
        _mods.SelectedIndexChanged += async (_, _) => await PreviewSelectedMod();
        _features.SelectedIndexChanged += (_, _) => { if (_features.SelectedItems.Count > 0) _featureNote.Text = $"{_features.SelectedItems[0].Text}: {_features.SelectedItems[0].SubItems[3].Text}"; };
        Load += (_, _) => Reload();
        Theme.Changed += ColourFeatures;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= ColourFeatures; _tips.Dispose(); }   // its own tooltip goes with it (TIP-N1)
        base.Dispose(disposing);
    }

    // ---------------------------------------------------------------------- building blocks (as on the other tabs)

    static Label Heading(string t) => new() { Text = t, AutoSize = true, Font = Theme.UiFont(9.5f, FontStyle.Bold), Margin = new Padding(0, 7, 10, 0), UseMnemonic = false };
    static FlowLayoutPanel Bar(params Control[] cs) { var f = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty }; f.Controls.AddRange(cs); return f; }
    static Panel Space(int h) => new() { Dock = DockStyle.Top, Height = h };

    /// Adds controls top-to-bottom to a panel whose children are docked Top (docking stacks in reverse).
    static void Stack(Control parent, params Control[] items) { foreach (var c in items.Reverse()) { if (c.Dock == DockStyle.None) c.Dock = DockStyle.Top; parent.Controls.Add(c); } }

    /// Text that wraps to the panel's width (its height follows).
    static Label Wrapped(string text, bool muted = false)
    {
        var l = new Label { Text = text, Dock = DockStyle.Top, AutoSize = false, Height = 20, UseMnemonic = false, Tag = muted ? "muted" : null };
        void Fit()
        {
            if (l.Width < 40) return;
            int h = TextRenderer.MeasureText(l.Text, l.Font, new Size(l.Width, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 6;
            if (l.Height != h) l.Height = h;
        }
        l.SizeChanged += (_, _) => Fit(); l.FontChanged += (_, _) => Fit();
        return l;
    }

    /// A label with its control beside it; <paramref name="c"/> docks Fill (takes the rest) or Left (keeps its width).
    static Control Line(string label, Control c)
    {
        var p = new Panel { Dock = DockStyle.Top, Height = 32, Padding = new Padding(0, 3, 0, 3) };
        p.Controls.Add(c);
        p.Controls.Add(new Label { Text = label, Dock = DockStyle.Left, Width = 200, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false });
        return p;
    }

    /// The app's on/off pattern: a switch with its label beside it (the label wraps on a narrow panel and also toggles).
    static Control SwitchLine(ToggleSwitch sw, string text)
    {
        var p = new Panel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(56, 0, 0, 0) };
        sw.Location = new Point(0, 5);
        sw.AccessibleName = text;
        var l = new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        l.Click += (_, _) => { sw.Focus(); sw.Checked = !sw.Checked; };
        p.Controls.Add(l); p.Controls.Add(sw);
        return p;
    }

    void BuildN64Box()
    {
        var browse = new Button { Text = "Browse…", AutoSize = true, Dock = DockStyle.Right };
        var fileRow = new Panel { Dock = DockStyle.Top, Height = 30, Padding = new Padding(0, 2, 0, 2) };
        fileRow.Controls.Add(_file); fileRow.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 6 }); fileRow.Controls.Add(browse);
        var buildRow = new Panel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(0, 6, 0, 4) };
        buildRow.Controls.Add(_build);
        foreach (var c in new[] { _outZobj, _outO2r, _outOtr }) { c.AutoSize = false; c.Height = 26; c.UseMnemonic = false; }
        _tips.SetToolTip(_outZobj, N64Export.PlayAsTurnedOff);
        Stack(_n64Box,
            Wrapped("Model file (FBX, GLB, .blend, .zobj, .otr/.o2r, .zar/.gar) or a Switch game model (Model/...)"),
            fileRow, Space(4),
            Line("Character", _character),
            Line("Triangles (0 = an N64 model keeps all, others like vanilla Link)", _tris),
            Line("Texture format", _texFormat), Space(2),
            SwitchLine(_rigid, "Rigid limbs (no skinned joints)"),
            SwitchLine(_colours, "Use the file's vertex colours"),
            SwitchLine(_modelHands, "SoH: model's hands also when holding items (items hidden)"),
            Heading("Files to build"), Space(4),
            _outZobj, _outO2r, _outOtr,
            buildRow,
            Wrapped("The model is fitted onto Link's N64 skeleton (21 limbs), reduced to the N64 budget, its textures converted to N64 formats " +
                    "(4 KB each), and written as F3DEX2 display lists. The result is read back and shown on the right.", muted: true));
        browse.Click += (_, _) =>
        {
            using var d = new OpenFileDialog { Filter = $"Models|{Import.FileIdentification.Patterns(Import.FileIdentification.ModelExtensions.Where(e => e != ".pak").Append(".blend1").Concat(Import.FileIdentification.CtrExtensions.Where(e => e != ".ctxb")))}|All files|*.*" };
            if (d.ShowDialog(this) == DialogResult.OK) _file.Text = d.FileName;
        };
        _build.Click += async (_, _) => await BuildN64();
    }

    void BuildCtrBox()
    {
        var open = new Button { Text = "Open .zar / .gar / .cmb…", AutoSize = true };
        var replace = new Button { Text = "Replace selected texture with a PNG…", AutoSize = true };
        var export = new Button { Text = "Save the texture as PNG…", AutoSize = true };
        var add = new Button { Text = "Add the edited file to the library", AutoSize = true };
        static FlowLayoutPanel Row(params Control[] cs) { var f = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = Padding.Empty }; f.Controls.AddRange(cs); return f; }
        Stack(_ctrBox,
            Row(open),
            _ctrTextures,
            Row(replace, export), Space(4),
            new Label { Text = "Path in the game's romfs", Height = 22, TextAlign = ContentAlignment.BottomLeft },
            _ctrRomfsPath,
            Row(add),
            Wrapped("Textures are re-encoded to the slot's own format (ETC1, ETC1A4, RGBA8, RGB565, ...) and size. New geometry can't be written " +
                    "into CMB files yet: 3DS models can be read (and used as sources for the Switch and N64 modes) and re-textured.", muted: true));
        open.Click += (_, _) =>
        {
            using var d = new OpenFileDialog { Filter = $"3DS models|{Import.FileIdentification.CtrPatterns}|All files|*.*" };
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try { OpenCtr(d.FileName); }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException)
            { Log("! " + e.Message); Report($"Couldn't open {Path.GetFileName(d.FileName)}: {e.Message}", "bad"); }
        };
        replace.Click += (_, _) => ReplaceCtrTexture();
        export.Click += (_, _) => ExportCtrTexture();
        add.Click += (_, _) => AddCtrToLibrary();
    }

    /// Shows the part of the panel that belongs to one of the app's tabs: Mods (library and installs), Characters
    /// (the game's characters), Workshop (building a mod); any other tab gets a note on what this game supports.
    /// null: library, builder and preview side by side (as the command-line screenshot draws it).
    public void Arrange(string? tab)
    {
        if (tab == _arranged && Controls.Count > 0) return;
        _arranged = tab;
        SuspendLayout();
        // every section stays in the panel and the tab's ones are shown (they were taken out and put back on each tab
        // change). Docking runs from the last added: the left columns first (library, characters, builder), then the
        // preview fills the rest; the note fills the panel on its own.
        if (Controls.Count == 0) Controls.AddRange([_notice, _right, _buildPanel, _charPanel, _libPanel]);
        bool notice = tab is not (null or "Mods" or "Characters" or "Workshop");
        _right.Visible = !notice;
        _libPanel.Visible = tab is null or "Mods";
        _charPanel.Visible = tab == "Characters";
        _buildPanel.Visible = tab is null or "Workshop";
        _notice.Visible = notice;
        if (notice) ShowNotice(tab!);
        ResumeLayout(true);
        // themed once, and again after a theme change (it was themed whole on every tab change)
        if (_themed != Theme.Version) { Theme.Apply(this); _themed = Theme.Version; }
    }

    int _themed = -1;

    void ShowNotice(string tab)
    {
        var m = Mode;
        string game = ShortTitle(m);
        _noticeTitle.Text = $"{tab} isn't available for {game} yet";
        _noticeText.Text = $"This tab edits the Switch game's files. For {game}, use Mods to install, Characters to see who can be replaced, " +
                           "and Workshop to build a mod. The game button at the top right switches back to the Switch game.";
        var yes = m.Features.Where(f => f.Support != Support.No).Select(f => $"  {(f.Support == Support.Full ? "✓" : "◐")}  {Spaced(f.Feature)}: {f.How}");
        var no = m.Features.Where(f => f.Support == Support.No).Select(f => $"  ✕  {Spaced(f.Feature)}: {f.How}");
        string nl = Environment.NewLine;
        _noticeList.Text = $"What works for {game}:{nl}" + string.Join(nl, yes) + $"{nl}{nl}Not yet:{nl}" + string.Join(nl, no);
        FitNotice();
    }

    void FitNotice()
    {
        int w = Math.Max(200, _notice.ClientSize.Width - _notice.Padding.Horizontal - 20);
        foreach (var l in new[] { _noticeText, _noticeList })
            l.Height = TextRenderer.MeasureText(l.Text, l.Font, new Size(w, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 8;
    }

    static string Spaced(Feature f) => OotModStudio.Text.CamelCase.Spaced(f.ToString(), OotModStudio.Text.CamelBreaks.LowerUpper);

    /// "Ocarina of Time (N64)": the mode's title without the list of ports.
    public static string ShortTitle(GameMode m) => (m.Game == GameId.OcarinaOfTime ? "Ocarina of Time" : "Majora's Mask") +
        (m.Platform switch { Platform.N64 => " (N64)", Platform.Ctr => " 3D (3DS)", _ => " (Switch 2)" });

    void Save() { try { _cfg.Save(); } catch (IOException) { } }

    void Log(string s) { if (!IsDisposed) _log.AppendText(s + Environment.NewLine); }

    void SetStatus(string text, string tag)
    {
        if (IsDisposed) return;
        _status.Text = text;
        _status.Tag = tag;
        _tips.SetToolTip(_status, text);   // the line ends in "…" when it doesn't fit
        Theme.Apply(_status);
    }

    /// An outcome said on the status line ("good", "warn" or "bad"). A warning or failure also brings the build log
    /// forward: its details are there, and the log is otherwise hidden behind "What this mode supports".
    void Report(string text, string tag)
    {
        SetStatus(text, tag);
        _studio.Say($"{ShortTitle(Mode)}: {text}");   // the app's Terminal too, with the Switch game's results
        if (tag != "good") _buildLogTab?.Invoke();
    }

    /// File work off the UI thread: the status line says what is happening while it runs.
    async Task<T> Busy<T>(string what, Func<T> work)
    {
        string before = _status.Text, beforeTag = _status.Tag as string ?? "muted";
        SetStatus(what, "muted");
        UseWaitCursor = true;
        try { return await Task.Run(work); }
        finally { if (!IsDisposed) { UseWaitCursor = false; if (_status.Text == what) SetStatus(before, beforeTag); } }
    }

    // ---------------------------------------------------------------------- mode switch

    /// The game's own settings (game files, what it runs on) changed in the Settings tab: show them.
    public void SettingsChanged() { if (IsHandleCreated) Reload(); }

    void Reload()
    {
        var m = Mode;
        _desc.Text = m.Description;
        _tips.SetToolTip(_desc, m.Description);
        _buildPanel.Title = m.Platform == Platform.Ctr ? "3DS character files" : "Make a Link replacement";
        _features.Items.Clear();
        foreach (var f in m.Features)
            _features.Items.Add(new ListViewItem([f.Feature.ToString(), f.Support.ToString(), GameModes.SwitchOot.FeatureOf(f.Feature).Support.ToString(), f.How]) { ToolTipText = f.How });
        ColourFeatures();
        _featureNote.Text = "Select a row to read it in full.";
        SetStatus("", "muted");   // the last outcome was for the game shown before
        _chars.Items.Clear();
        IEnumerable<ModeCharacter> chars = m.Characters;
        if (m is CtrMode cm && _cfg.GameFiles.TryGetValue(m.Id, out var romfs)) chars = chars.Concat(cm.CharactersIn(romfs));
        foreach (var c in chars) _chars.Items.Add($"{c.Name}  —  {c.Note}");
        _character.Items.Clear();
        foreach (var c in m.Characters.Select(c => N64Character.Parse(c.Id)).OfType<N64Character>()) _character.Items.Add(new CharItem(c));
        if (_character.Items.Count > 0) _character.SelectedIndex = 0;
        bool n64 = m.Platform == Platform.N64;
        _n64Box.Visible = n64; _ctrBox.Visible = m.Platform == Platform.Ctr;
        _outZobj.Checked = _outZobj.Enabled = false;   // the play-as export is off (N64Export.PlayAsTurnedOff)
        _outO2r.Enabled = _outOtr.Enabled = n64;
        if (m is CtrMode) _ctrRomfsPath.Text = m.Characters[0].Id.StartsWith("romfs/") ? m.Characters[0].Id : "romfs/" + m.Characters[0].Id;
        if (_cfg.GameFiles.TryGetValue(m.Id, out var gameFile) && !string.IsNullOrWhiteSpace(gameFile))
            _desc.Text = $"{m.Description}  Game files: {gameFile}.  Runs on: {_cfg.RuntimeOf(m).Name}.";
        _lib = m == GameModes.SwitchOot ? null : new ModeLibrary(m, _cfg.Library);
        _charPanel.Title = ShortTitle(m) + " characters";
        if (_arranged is { } shown && shown is not ("Mods" or "Characters" or "Workshop")) ShowNotice(shown);
        ReloadMods();
        ReloadTargets(scan: false);
    }

    readonly OwnedToolTip _tips = new();

    // "No" and "Partial" rows in the theme's colours (again when the theme changes)
    void ColourFeatures()
    {
        foreach (ListViewItem it in _features.Items)
            it.ForeColor = it.SubItems[1].Text == nameof(Support.No) ? Theme.Bad : it.SubItems[1].Text == nameof(Support.Partial) ? Theme.Warn : Theme.Text;
    }

    sealed record CharItem(N64Character C) { public override string ToString() => C.Name; }

    void ReloadMods()
    {
        _mods.Items.Clear();
        if (_lib == null) return;
        _lib.Reload();
        foreach (var md in _lib.Mods) _mods.Items.Add($"{md.Name}  ({string.Join(", ", md.Files().Select(f => Path.GetFileName(f.Rel)))})", md.Enabled);
    }

    List<InstallTarget> _found = [];
    readonly Dictionary<string, List<InstallTarget>> _scanCache = new();

    int _targetsGeneration;

    /// Lists the install targets. Looking for installs walks the disk (emulator folders, SD cards): that runs in
    /// the background, and the list is filled when it is done (or at once from what an earlier look found).
    async void ReloadTargets(bool scan)
    {
        var m = Mode;
        int mine = ++_targetsGeneration;
        if (scan || !_scanCache.ContainsKey(m.Id))
        {
            _targets.Items.Clear();
            _targets.Items.Add("Looking for installs…", false);
            _found = [];
            List<InstallTarget> found;
            string? failed = null;
            try { found = await Busy("Looking for ports, recompilations and emulators on this PC…", () => m.DetectTargets().ToList()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                found = []; Log("! couldn't look for installs: " + e.Message);
                failed = e.Message;
            }
            if (IsDisposed) return;
            _scanCache[m.Id] = found;
            if (mine != _targetsGeneration) return;   // the mode changed meanwhile: its own look fills the list
            // said only now: the status line belongs to the game shown, not one the user has left
            if (failed != null) Report("Couldn't look for installs: " + failed, "bad");
        }
        // the game's own Settings say what it runs on: that runtime's targets come first (its folder's target at the
        // top), and when nothing was ticked yet for this game they are the ones ticked
        var runtime = _cfg.RuntimeOf(m);
        bool Mine(InstallTarget t) => runtime.Kinds.Contains(t.Kind);
        _found = _cfg.RuntimeTargets(m).Concat(_scanCache[m.Id]).Concat(_cfg.TargetsFor(m))
                     .DistinctBy(t => t.Folder, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(t => Mine(t) ? 0 : 1).ToList();
        _targets.Items.Clear();
        var on = _cfg.EnabledTargets.GetValueOrDefault(m.Id) ?? _found.Where(t => Mine(t) && t.Found).Select(t => t.Folder).ToList();
        foreach (var t in _found) _targets.Items.Add(t.ToString(), on.Contains(t.Folder, StringComparer.OrdinalIgnoreCase));
        if (m is CtrMode)
        {
            int misplaced = 0;
            foreach (var t in _found.Where(t => t.Found))
                foreach (var f in CtrMode.MisplacedFiles(t.Folder))
                {
                    Log($"! {Path.GetFileName(f)} is in {t.Folder} itself; LayeredFS only reads romfs/ (and exefs/) there, so it isn't loaded");
                    misplaced++;
                }
            SayMisplaced(m.Id, misplaced);
        }
    }

    readonly HashSet<string> _misplacedSaid = [];   // "game|count" warnings already said in full

    /// Files in a 3DS install folder that won't load. The targets are listed again on every switch to the game, added
    /// target and rescan: only news is said in full (Terminal, build log brought forward). The same warning again just
    /// stays on the status line, so the user can go back to "What this mode supports" until the files are moved.
    internal void SayMisplaced(string modeId, int misplaced)
    {
        if (misplaced == 0) { _misplacedSaid.RemoveWhere(k => k.StartsWith(modeId + "|")); return; }
        string text = $"{misplaced} file(s) in an install folder won't be loaded: they belong under romfs/. Details are in the Build log.";
        if (_misplacedSaid.Add(modeId + "|" + misplaced)) Report(text, "warn");
        else SetStatus(text, "warn");
    }

    void SaveTargetChoice()
    {
        if (_found.Count == 0) return;   // still looking: nothing to choose from yet
        var on = new List<string>();
        for (int i = 0; i < _targets.Items.Count && i < _found.Count; i++) if (_targets.GetItemChecked(i)) on.Add(_found[i].Folder);
        _cfg.EnabledTargets[Mode.Id] = on;
        Save();
    }

    void AddTarget()
    {
        using var d = new FolderBrowserDialog { Description = Mode.Platform == Platform.Ctr ? "The title folder (…/load/mods/<title id> or …/luma/titles/<title id>)" : "The mods folder (SoH/2Ship mods, or PlayerModelManager's models folder)" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var kind = Mode.Platform == Platform.Ctr ? (d.SelectedPath.Contains("luma", StringComparison.OrdinalIgnoreCase) ? TargetKind.Luma3ds : TargetKind.CtrEmulator)
                 : d.SelectedPath.Contains("playermodelmanager", StringComparison.OrdinalIgnoreCase) ? TargetKind.RecompPlayerModels : TargetKind.ShipMods;
        _cfg.Targets.Add(new ModesConfig.SavedTarget { Mode = Mode.Id, Name = Path.GetFileName(d.SelectedPath), Kind = kind, Folder = d.SelectedPath });
        Save();
        ReloadTargets(scan: false);
    }

    async Task Install()
    {
        if (_lib is not { } lib) return;
        var chosen = Enumerable.Range(0, _found.Count).Where(i => i < _targets.Items.Count && _targets.GetItemChecked(i)).Select(i => _found[i]).ToList();
        if (chosen.Count == 0) { MessageBox.Show(this, "Tick at least one install target.", "Install", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        await InstallInto(lib, chosen, (t, files) => MessageBox.Show(this, $"Install {files} file(s) into\n{t.Folder}?", "Install", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK);
    }

    /// Installs into each target that <paramref name="confirm"/> agrees to (it is told how many files go there).
    /// The outcome is said on the status line (each target's counts, or why it failed); the log keeps the details.
    internal async Task InstallInto(ModeLibrary lib, IReadOnlyList<InstallTarget> chosen, Func<InstallTarget, int, bool> confirm)
    {
        var said = new List<string>();
        bool failed = false, warned = false;
        foreach (var t in chosen)
        {
            if (t.Kind == TargetKind.ModLoader64)
            {
                Log($"{t.Name}: load the .zobj from Z64Online's custom model menu (files are in {lib.Root})");
                said.Add($"{t.Name}: load the .zobj from Z64Online's custom model menu");
                continue;
            }
            try
            {
                var (files, _) = lib.Plan(t);
                if (!confirm(t, files.Count)) continue;
                var r = await Busy($"Installing into {t.Name}…", () => lib.Install(t));   // copying, off the UI thread
                Log($"{t.Name}: {r.Copied} copied, {r.Unchanged} unchanged, {r.Removed} removed");
                foreach (var w in r.Warnings) Log("  ! " + w);
                said.Add($"Installed into {t.Name}: {r.Copied} copied, {r.Unchanged} unchanged, {r.Removed} removed" + (r.Warnings.Count > 0 ? $", {r.Warnings.Count} warning(s)" : ""));
                warned |= r.Warnings.Count > 0;
            }
            // ArgumentException: a bad path (a target folder with characters a path can't have, a record naming a
            // file outside the folder). A test-run guard refusal is an InvalidOperationException and is not caught
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Log($"! {t.Name}: {e.Message}");
                said.Add($"Couldn't install into {t.Name}: {e.Message}");
                failed = true;
            }
        }
        if (said.Count == 0) return;   // every install was answered "Cancel"
        Report(string.Join("  ", said.Select(s => s.TrimEnd('.') + ".")) + (failed || warned ? "  Details are in the Build log." : ""), failed ? "bad" : warned ? "warn" : "good");
    }

    void Delete()
    {
        if (_lib == null || _mods.SelectedIndex < 0 || _mods.SelectedIndex >= _lib.Mods.Count) return;
        var m = _lib.Mods[_mods.SelectedIndex];
        if (MessageBox.Show(this, $"Move {m.Name} to the library's .deleted folder?", "Delete", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        DeleteFrom(_lib, m);
    }

    /// Moves a mod to the library's .deleted folder (asked first by <see cref="Delete"/>).
    internal void DeleteFrom(ModeLibrary lib, ModeMod m)
    {
        try
        {
            lib.Delete(m);
            Report($"Moved {m.Name} to the library's .deleted folder.", "good");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"! couldn't delete {m.Name}: {e.Message} (is one of its files open in another program?)");
            Report($"Couldn't delete {m.Name}: is one of its files open in another program? Details are in the Build log.", "bad");
        }
        ReloadMods();
    }

    /// The line the user sees on the page whichever sub-tab is open, and whether the build log is the one shown.
    internal string StatusText => _status.Text;
    internal bool LogShown => _logShown;
    internal void ShowFeatures() => _featuresTab?.Invoke();
    bool _logShown;

    // ---------------------------------------------------------------------- preview

    void ShowModel(SourceModel src, string name)
    {
        var (pm, tex) = ModePreview.Build(src, name);
        if (_viewport == null)
        {
            _viewport = new ModelViewport { Dock = DockStyle.Fill, Background = ViewportBackground.Vignette };
            _noPreview.Visible = false;
            _previewHost.Controls.Add(_viewport);
        }
        _viewport.Textures = tex;
        _viewport.Model = pm;
        _viewport.FrameModel();
    }

    int _previewGeneration;

    /// Shows the selected mod's model. Reading it (a pack, a display list) happens in the background; picking
    /// another mod meanwhile shows that one instead.
    async Task PreviewSelectedMod()
    {
        if (_lib == null || _mods.SelectedIndex < 0 || _mods.SelectedIndex >= _lib.Mods.Count) return;
        var m = _lib.Mods[_mods.SelectedIndex];
        int mine = ++_previewGeneration;
        try
        {
            var src = await Busy($"Reading {m.Name}…", () =>
            {
                foreach (var (rel, full) in m.Files())
                {
                    var ext = Path.GetExtension(full).ToLowerInvariant();
                    if (ext is ".zobj" or ".o2r" or ".otr") return Import.Source.ModelImporter.Load(full);
                    if (CtrModel.IsCtrFile(full)) return CtrModel.Load(full, null);
                }
                return null;
            });
            if (src != null && mine == _previewGeneration && !IsDisposed) ShowModel(src, m.Name);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        { Log("! preview: " + e.Message); }
    }

    // ---------------------------------------------------------------------- N64 build

    async Task BuildN64()
    {
        if (_lib == null || _character.SelectedItem is not CharItem ci) return;
        string file = _file.Text.Trim();
        if (file.Length == 0) return;
        var opt = new N64ExportOptions
        {
            Character = ci.C, TargetTriangles = (int)_tris.Value, Skinning = _rigid.Checked ? N64Skinning.Rigid : N64Skinning.Skinned,
            UseVertexColours = _colours.Checked, TextureFormat = Enum.Parse<N64TexFormat>((string)_texFormat.SelectedItem!),
            HeldItemHands = _modelHands.Checked ? HeldItemHands.ModelHands : HeldItemHands.KeepVanilla,
            Name = Path.GetFileNameWithoutExtension(file).Split('.')[0], Author = _cfg.Author,
        };
        bool o2r = _outO2r.Checked, otr = _outOtr.Checked;
        if (Mode.Game == GameId.MajorasMask && ci.C.Game != N64Game.MajorasMask && (o2r || otr))
        {
            Log("an Ocarina of Time-layout Link is for PlayerModelManager (.zobj) only; 2 Ship 2 Harkinian needs the MM human form, so no pack is built");
            Log(N64Export.PlayAsTurnedOff);
            Report(N64Export.PlayAsTurnedOff, "bad");
            return;
        }
        if (!o2r && !otr)
        {
            Log(N64Export.PlayAsTurnedOff + " Choose .o2r or .otr (Ship of Harkinian / 2 Ship 2 Harkinian).");
            Report(N64Export.PlayAsTurnedOff, "bad");
            return;
        }
        _build.Enabled = false;
        Log($"building {opt.Name} for {ci.C.Name}…");
        try
        {
            var (files, notes, readBack) = await Task.Run(() =>
            {
                var src = ModesCli.LoadSource(_studio, file, out var images);
                opt.ImageResolver = images;
                var prep = N64Export.Prepare(src, opt);
                var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                var notes = new List<string>(prep.Notes.Concat(prep.Warnings.Distinct().Take(12).Select(w => "! " + w)));
                SourceModel? back = null;
                if (o2r || otr)
                {
                    var res = SohExport.Build(prep.Program, opt);
                    notes.AddRange(res.Notes);
                    var tmp = Path.Combine(Path.GetTempPath(), AppPaths.Profile + "_modes_" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(tmp);
                    try
                    {
                        foreach (var (ext, kind, on) in new[] { (".o2r", ShipArchive.O2r, o2r), (".otr", ShipArchive.Otr, otr) })
                        {
                            if (!on) continue;
                            var p = Path.Combine(tmp, opt.Name + ext);
                            SohExport.Write(p, res, kind);
                            files[opt.Name + ext] = File.ReadAllBytes(p);
                            back ??= Import.Source.Otr.OtrReader.Load(p);
                        }
                    }
                    finally { try { Directory.Delete(tmp, true); } catch (IOException) { } }
                }
                return (files, notes, back);
            });
            foreach (var n in notes) Log("  " + n);
            var mod = _lib.Create($"{opt.Name} ({ci.C.Name.Split(' ')[0]}{(ci.C.Game == N64Game.MajorasMask ? " MM" : "")})",
                                  new ModeModInfo { Author = opt.Author, Character = ci.C.Id.ToString(), Source = file, Notes = notes.Take(40).ToList() }, files, replace: true);
            Log($"added {mod.Name} to the library: {string.Join(", ", files.Keys)}");
            Report($"Added {mod.Name} to the library ({string.Join(", ", files.Keys)}). Install it from the Mods tab.", "good");
            ReloadMods();
            if (readBack != null) ShowModel(readBack, mod.Name);
        }
        catch (Exception e)
        {
            // whatever stops a build (a file that can't be read, a model the exporter can't fit, a converter that
            // isn't installed) is said in the build log, never in the "unexpected error" window
            Log("! " + (e is InvalidDataException or IOException or ArgumentException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException
                ? e.Message : $"the build stopped: {e.Message} ({e.GetType().Name})"));
            Report($"The build of {opt.Name} stopped: {e.Message}", "bad");
        }
        finally { if (!IsDisposed) _build.Enabled = true; }
    }

    // ---------------------------------------------------------------------- 3DS

    /// A 3DS file dropped on (or opened with) the main window while a 3DS game is open: opened in the 3DS box, as
    /// its Open button does. False when it couldn't be read (the panel says why).
    internal bool OpenCtrFile(string path)
    {
        try { OpenCtr(path); return true; }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException)
        { Log("! " + e.Message); Report($"Couldn't open {Path.GetFileName(path)}: {e.Message}", "bad"); return false; }
    }

    void OpenCtr(string path)
    {
        _ctrFile = File.ReadAllBytes(path); _ctrFileName = path;
        _ctrTextures.Items.Clear();
        foreach (var (name, data) in CtrModel.InnerFiles(_ctrFile, Path.GetFileName(path)))
            foreach (var t in CtrModel.Slots(data)) _ctrTextures.Items.Add(new TexItem(name, t));
        var rel = RomfsFolder.PathFromRomfs(path);   // "…/romfs/actor/x.zar" -> "romfs/actor/x.zar" when the file comes from a dump
        if (rel != null) _ctrRomfsPath.Text = rel;
        Log($"opened {Path.GetFileName(path)}: {_ctrTextures.Items.Count} texture(s)");
        try { ShowModel(CtrModel.Load(path, null), Path.GetFileName(path)); } catch (InvalidDataException e) { Log("  " + e.Message); }
    }

    sealed record TexItem(string File, CtrTextureSlot Slot) { public override string ToString() => $"{Path.GetFileName(File)}: {Slot.Name}  {Slot.Width}x{Slot.Height} {Slot.Format}"; }

    void ReplaceCtrTexture()
    {
        if (_ctrFile == null || _ctrTextures.SelectedItem is not TexItem ti) return;
        using var d = new OpenFileDialog { Filter = "Images|*.png;*.tga;*.dds;*.jpg;*.bmp" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var img = ImageFiles.Load(d.FileName, out var err);
        if (img == null) { Log("! " + err); return; }
        try
        {
            _ctrFile = CtrModel.ReplaceTexture(_ctrFile, ti.File, ti.Slot.Name, img, out var what);
            Log(what);
            var tmp = Path.Combine(Path.GetTempPath(), AppPaths.Profile + "_ctr_" + Path.GetFileName(_ctrFileName));
            File.WriteAllBytes(tmp, _ctrFile);
            ShowModel(CtrModel.Load(tmp, null), Path.GetFileName(_ctrFileName));
            File.Delete(tmp);
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException) { Log("! " + e.Message); }
    }

    void ExportCtrTexture()
    {
        if (_ctrFile == null || _ctrTextures.SelectedItem is not TexItem ti) return;
        using var d = new SaveFileDialog { Filter = "PNG|*.png", FileName = ti.Slot.Name + ".png" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var data = CtrModel.InnerFiles(_ctrFile, Path.GetFileName(_ctrFileName!)).First(f => f.Name == ti.File).Data;
        var img = CmbFile.DecodeSlot(data, ti.Slot);
        Preview.Textures.Png.Save(new Preview.DecodedTexture(ti.Slot.Name, img.W, img.H, img.Rgba, true, ti.Slot.Format.ToString()), d.FileName);
        Log("saved " + d.FileName);
    }

    void AddCtrToLibrary()
    {
        if (_lib == null || _ctrFile == null || _ctrFileName == null) return;
        var rel = _ctrRomfsPath.Text.Trim().Replace('\\', '/');
        if (!rel.StartsWith("romfs/", StringComparison.OrdinalIgnoreCase)) rel = "romfs/" + rel;
        var name = Path.GetFileName(_ctrFileName).Split('.')[0] + " (textures)";
        var m = _lib.Create(name, new ModeModInfo { Author = _cfg.Author, Source = _ctrFileName }, new Dictionary<string, byte[]> { [rel] = _ctrFile }, replace: true);
        Log($"added {m.Name}: {rel}");
        Report($"Added {m.Name} to the library ({rel}).", "good");
        ReloadMods();
    }
}
