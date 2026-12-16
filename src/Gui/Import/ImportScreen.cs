using OotModStudio.Catalog;
using OotModStudio.Import;
using OotModStudio.Import.Source;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// What the import screen needs from the window that opens it.
public interface IImportHost
{
    Studio Studio { get; }
    GameCatalog Catalog { get; }
    void Log(string text);
    /// A progress bar on the terminal: <see cref="BeginProgress"/> starts one, <see cref="UpdateProgress"/> moves
    /// it (1 = done, the item "failed" ends it as failed). UI thread.
    int BeginProgress(string label);
    void UpdateProgress(int bar, string label, double fraction, string item);
    /// A 3D preview in the frame, or null when OpenGL isn't available.
    ModelViewport? CreateViewport(PreviewFrame frame);
    Task ShowInViewport(ModelViewport viewport, PreviewModel? model);
    /// The game's own textures (parts that keep a game texture show it).
    ITextureSource GameTextures { get; }
    Task<AnimationArchive?> LoadSet(AnimArchive set);
    /// Asks for a new or existing mod; null when the user backed out.
    ModTarget? AskForMod(string question);
    /// A save with no mod chosen yet: asks, at the button <paramref name="at"/>, with a new mod named
    /// <paramref name="newModName"/> offered first. A host without it asks AskForMod.
    Task<ModTarget?> AskForModAsync(string newModName, Control? at) => Task.FromResult(AskForMod($"Put {newModName} into which mod?"));
    /// Where each file's last choices are kept (ImportChoices); null: they aren't.
    string? ChoicesFile => null;
    /// Files in a mod changed: lists that show mods refresh.
    void ModsChanged();
    /// Installs the enabled mods to the emulator again. Kept for hosts; the screen no longer installs by itself
    /// (UI-PROTOTYPE-SPEC.md: builds never install by themselves).
    Task Reinstall();
}

/// The model import screen: FBX / glTF / OBJ / DAE / Blend → a game model in a mod.
/// Left: what it replaces, quality (triangle budget), what the rig mapping found, problems. Centre: the model fitted to
/// the game skeleton, playable with the character's own animations. Bottom: build into a mod.
/// The work itself (read → fit → built model → checks → build, and which of two overlapping steps counts) is
/// <see cref="ImportSession"/>'s; this is its view.
public sealed partial class ImportScreen : Form
{
    readonly IImportHost _host;
    readonly ImportSession _session;
    readonly Studio _studio;
    readonly GameCatalog _catalog;
    readonly string _name;            // the file's name (or the swapped-in character's), for messages
    ModTarget? _intoMod;     // the mod it saves into: the one it was opened for, else the working mod (null: a save asks)

    // choices
    readonly ComboBox _targetPick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    readonly ComboBox _tierPick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    readonly TrackBar _slider = new() { Width = 320, TickStyle = TickStyle.None, Minimum = 1000, Maximum = 2000, SmallChange = 1000, LargeChange = 5000 };
    readonly Label _triLabel = new() { AutoSize = true, MaximumSize = new Size(320, 0), Tag = "muted" };
    readonly ToggleField _keepHead = new("Keep the game's head", false);
    readonly ToggleField _gameWeights = new("Use the game's skin weights", false);
    readonly ToggleField _keepColors = new("Keep the file's vertex colours", false);
    readonly ToggleField _playAsColours = new(Import.Source.N64.PlayAsMod.OptionWords, false);
    // off by default: an N64 model keeps its own shape; on asks for the round-5 reshape onto Link's joints
    readonly ToggleField _n64Proportions = new(Import.Rig.RigFitter.Options.N64ProportionsWords, false);
    // on: the model keeps its own height from the file (a tall character stands taller than Link); off: its hips at
    // the game character's hip height. N64 models always use hip height (their units aren't a real size)
    readonly ToggleField _realHeight = new("Keep its own height", true);
    readonly ToggleField _voice = new("Replace Link's voice", true) { Visible = false };   // shown by ShowVoiceToggle
    readonly ToggleField _watch, _rebuildOnSave;
    readonly Label _gameWeightsHelp;
    readonly CheckedListBox _partsList = new() { CheckOnClick = true, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, HorizontalScrollbar = true };
    readonly FoldingList _parts;
    readonly List<string> _partNames = [];
    bool _fillingParts;
    readonly TextBox _rigText = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Height = 110, Width = 320, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 8.5f) };
    readonly TextBox _issuesText = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = 90, Width = 320, BorderStyle = BorderStyle.FixedSingle };
    readonly ComboBox _clipPick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly Button _build = new() { Text = "Save to…", AutoSize = true, Tag = "primary" };
    readonly Button _cancel = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
    readonly Panel _left = new() { Dock = DockStyle.Left, Width = 396, Padding = new Padding(14) };
    // a solid card: a see-through column smears over the sky as it scrolls (black boxes behind the words)
    readonly FlowLayoutPanel _flow = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Tag = "card", Padding = new Padding(10, 0, 0, 10) };
    readonly PreviewFrame _frame;
    readonly MadeFromChoice _madeFrom;
    readonly FlowLayoutPanel _materials = NewMaterialsPanel();
    ModelViewport? _vp;

    // what the screen says itself: this window is modal, so the terminal behind it can't be read while it is open
    /// A fit or build that failed, over the preview, with Try again.
    readonly FlowLayoutPanel _problem = new() { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14, 8, 14, 8), Visible = false };
    readonly Label _problemText = new() { AutoSize = true, UseMnemonic = false, Tag = "warn" };
    readonly Label _problemHint = new() { AutoSize = true, UseMnemonic = false, Tag = "muted" };
    readonly Button _tryAgain = new() { Text = "Try again", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    Func<Task>? _retry;
    /// The finished build: what was written where, its warnings and the next step.
    readonly FlowLayoutPanel _result = new() { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14, 8, 14, 8), Visible = false };
    readonly Label _resultTitle = new() { AutoSize = true, UseMnemonic = false, Tag = "gold", Font = Theme.UiFont(10.5f, FontStyle.Bold) };
    readonly TextBox _resultText = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = 130, BorderStyle = BorderStyle.FixedSingle };
    readonly Button _resultClose = new() { Text = "Close", AutoSize = true, Tag = "primary", Margin = new Padding(0, 6, 0, 0) };
    /// Why Build is greyed out, or what is running (Windows shows no tooltip on a disabled button, so it is said here).
    readonly Label _why = new() { Dock = DockStyle.Bottom, Height = 20, Tag = "muted", UseMnemonic = false, AutoEllipsis = true };
    string? _running;   // the step whose progress _why shows ("Fitting to Malon"), so a late report of an earlier one is dropped
    int _fitNo;         // the newest fit: an older one that fails after it started says nothing
    // the newest fit hasn't worked (yet): the session still holds the previous plan then, which must not be built
    // into the mod (a save's quiet rebuild would write it and hide the fit's error)
    bool _unfitted = true;
    bool _builtFailed;
    /// How the character it replaces was chosen (detected from the file, or picked before the screen opened).
    readonly Label _targetNote = new() { AutoSize = true, MaximumSize = new Size(320, 0), Tag = "muted", UseMnemonic = false };
    CatalogEntry? _targetGuess; string? _targetHow;
    // "Use the game's skin weights" follows each fit's detection until the user sets it; after that the switch is
    // theirs, and a later fit that disagrees says so in a note instead of flipping it
    bool _weightsByUser, _hasCloth;
    bool? _looksLikeGameEdit;
    bool _n64Rigid;   // the source is an N64 model: the game's weights aren't used (BuiltModel.GameWeightsUsable)

    // the test animation on the preview
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 33 };
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    readonly Latest _clipPicks = new();
    SkeletalClip? _clip; ClipBinding? _binding; Pose? _pose;

    // watching the file
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 1500 };
    FileSystemWatcher? _watcher;

    /// Where the materials and the voice come from ("made from" in the code).
    internal const string MadeFromWords = "Borrow materials and voice from";
    readonly bool _canWatch;
    readonly string _title;   // what the model is called under the preview

    bool _changedSinceBuild;   // the user changed a choice since the screen opened or the last build
    readonly Panel _bottom = new() { Dock = DockStyle.Bottom, Height = 76, Padding = new Padding(14, 10, 14, 6) };
    readonly FlowLayoutPanel _bottomFlow = new() { Dock = DockStyle.Fill, WrapContents = true, FlowDirection = FlowDirection.RightToLeft };
    float _scale = 1f;   // how much the screen has been scaled from its 96-dpi layout (controls made later follow it)

    /// A length laid out at 96 dpi, at the screen's scale (for controls made after it was scaled).
    int Px(int px96) => (int)Math.Round(px96 * _scale);

    protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
    {
        _scale *= factor.Height;
        base.ScaleControl(factor, specified);
    }

    /// The bottom bar wraps onto a second row when the window is narrow (150% on a small screen): Build and Close
    /// are never cut off, and the bar is as tall as its rows.
    protected override void OnLayout(LayoutEventArgs e)
    {
        int w = Math.Max(1, ClientSize.Width - _bottom.Padding.Horizontal);
        int h = _bottomFlow.GetPreferredSize(new Size(w, 0)).Height + _why.Height + _bottom.Padding.Vertical;
        if (_bottom.Height != h) _bottom.Height = h;
        base.OnLayout(e);
    }

    /// Never bigger than the work area it opens on (<see cref="ClampSize"/>): after the DPI scaling, when the screen
    /// opens and after a DPI change.
    internal void FitTo(Rectangle workArea)
    {
        var (fit, min) = ClampSize(Size, MinimumSize, workArea);
        MinimumSize = min; Size = fit;
        if (StartPosition != FormStartPosition.Manual && Visible && !workArea.Contains(Bounds))
            Location = new Point(Math.Clamp(Left, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width)), Math.Clamp(Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height)));
    }

    protected override void OnLoad(EventArgs e)
    {
        FitTo(Screen.FromControl(Owner ?? (Control)this).WorkingArea);   // before the base centres it on its owner
        base.OnLoad(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        FitTo(Screen.FromControl(this).WorkingArea);
    }
    ModTarget? _lastMod;   // the mod the last build went into: later saves rebuild it


    /// A model file dropped onto the screen: the opener shows the screen again with it, for <see cref="TargetId"/>.
    public string? DroppedFile { get; private set; }
    /// The target character chosen when the screen closed.
    public string? TargetId => (_targetPick.SelectedItem as CatalogEntry)?.Id;

    /// <param name="name">The file's name, or the swapped-in character's when the source is a game model.</param>
    /// <param name="swap">The source is another game character's model (the title says "Swap model").</param>
    /// <param name="target">The character to start on.</param>
    /// <param name="originRomfs">For a swap: the swapped-in character's model, which is then the made-from character.</param>
    public ImportScreen(IImportHost host, ImportSession session, string name, bool swap, CatalogEntry target, ModTarget? intoMod, string? originRomfs)
    {
        _host = host; _session = session; _studio = host.Studio; _catalog = host.Catalog; _name = name; _intoMod = intoMod;
        // scaled by DPI (UI-PROTOTYPE-SPEC.md section 6): laid out at 96 dpi below, scaled once on a bigger screen
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = swap ? $"Swap model: {name}" : $"Import {name}";
        Width = 1180; Height = 860; StartPosition = FormStartPosition.CenterParent; MinimumSize = new Size(900, 600);
        // never bigger than the screen it opens on (the tightest is 1280×642 DIP): Build and Close stay reachable
        var (fit, min) = ClampSize(Size, MinimumSize, Screen.FromPoint(Cursor.Position).WorkingArea);
        MinimumSize = min; Size = fit;
        Font = Theme.UiFont(9.5f);
        _frame = new PreviewFrame { Dock = DockStyle.Fill, Title = Path.GetFileNameWithoutExtension(name), Description = "Fitted to the game skeleton" };
        var bottom = _bottom;

        var characters = Characters(_catalog);
        foreach (var e in characters) _targetPick.Items.Add(e);
        _targetPick.Format += (_, ev) => { if (ev.ListItem is CatalogEntry ce) ev.Value = $"{ce.DisplayName}  ({ce.Id})"; };
        _targetPick.SelectedItem = characters.Contains(target) ? target : characters.FirstOrDefault();
        // a swap's target was picked with the game model it gets, which its bones would "detect" as itself: no note
        if (!swap) (_targetGuess, _targetHow) = DetectTarget(_catalog, session.Source, name);
        _targetNote.Visible = !swap;
        ShowTargetNote();
        // the made-from character (one visible, changeable choice: the material resolver and the voice swap read it)
        _madeFrom = NewMadeFrom(characters, session.Source, originRomfs, intoMod, target);

        Label Help(string t) => new() { Text = t, AutoSize = true, MaximumSize = new Size(270, 0), Tag = "muted", UseMnemonic = false, Margin = new Padding(50, 0, 0, 6) };
        _gameWeightsHelp = Help(GameWeightsHelp);
        // the words beside a switch say what it does; the whole story is in its tooltip
        static void Explain(ToggleField t, string words) { Ui.Tip(t, words); foreach (Control c in t.Controls) Ui.Tip(c, words); }
        Explain(_keepHead, "Uses your model's body with the game's own face, eyes and teeth. Turn it on if your file's face can't move.");
        Explain(_realHeight, "On: a tall character stands taller than Link and a short one shorter. Off: its hips are put at the game character's hip height, so its steps match the animations.");
        Explain(_playAsColours, "Off: the outfit is green, red and blue for the three tunics, as in the game. On: the colours the Nintendo 64 mod chose for each tunic, where it sets one.");
        Explain(_n64Proportions, Import.Rig.RigFitter.Options.N64ProportionsHelp);
        Explain(_keepColors, "Off: the game's own colour masks are used (vertex colours here are skin, face and hair shading masks, and Blender adds plain white). On: keep colours you painted as masks on purpose.");
        // what only means something for a Nintendo 64 model shows for one (.zobj, ModLoader64 .pak, Ship of Harkinian
        // .o2r/.otr); those always use hip height (their units aren't a real size)
        bool n64 = FileIdentification.IsN64Model(session.SourceFile) || session.Source.FromN64;
        _playAsColours.Visible = _n64Proportions.Visible = n64;
        _realHeight.Visible = !n64;
        _canWatch = session.WatchFile != null;
        _watch = new ToggleField("Watch the file: refresh when it's saved", _canWatch) { Visible = _canWatch };
        _rebuildOnSave = new ToggleField("Rebuild into the mod on each save", false) { Visible = _canWatch };
        Explain(_watch, session.IsCopy
            ? $"Reloads the preview when you save {Path.GetFileName(session.WatchFile)} where you keep it ({Path.GetDirectoryName(session.WatchFile)}); the mod's copy is refreshed from it."
            : "Reloads the preview when you save the file (e.g. in Blender).");
        Explain(_rebuildOnSave, "Each save also updates the mod, after the first build.");

        // parts: untick to leave a part out of the model; starts with what the file hides (Blender's eye icon)
        _parts = new FoldingList(_partsList) { Dock = DockStyle.None, Width = 320, Margin = new Padding(0, 6, 0, 4) };
        _parts.Header.Font = Theme.UiFont(9.5f, FontStyle.Bold); _parts.Header.Height = 26;
        _parts.Caption = open => $"Parts ({_partsList.CheckedItems.Count} of {_partsList.Items.Count} included){(open || _partsList.Items.Count <= 1 ? "" : "  — click to show all")}";
        _parts.BodyHeight = open => (open ? Math.Clamp(_partsList.Items.Count, 1, 12) : 1) * _partsList.ItemHeight + 6;   // folded: one row
        Ui.Tip(_partsList, "Untick a part to leave it out of the model. Parts hidden in Blender start unticked.");

        NameMod();

        Label H(string t) => new() { Text = t, AutoSize = true, Font = Theme.UiFont(9.5f, FontStyle.Bold), Margin = new Padding(0, 10, 0, 4), UseMnemonic = false };
        Label Step(string t) => new() { Text = t, AutoSize = true, Font = Theme.UiFont(11.5f, FontStyle.Bold), Tag = "gold", Margin = new Padding(0, 14, 0, 4), UseMnemonic = false };
        // for a model from outside the game there is nothing to borrow: that choice waits in Advanced
        bool outside = _madeFrom.Romfs == null;
        string? looksLike = outside ? null : _catalog.Entries.FirstOrDefault(e => e.ModelPaths.Contains(_madeFrom.Romfs!, StringComparer.OrdinalIgnoreCase))?.DisplayName ?? "own model";
        _fileNote.Text = KindNote(n64, looksLike, session.Source.Bones.Count > 0);
        _otherFile.Visible = !swap;
        // an exported game model is called by its character, not by its file ("Npc_Zora_ZU_Ruto_Adult_0")
        _title = looksLike != null && Path.GetFileName(_madeFrom.Romfs!).Split('.')[0] is { } id && Path.GetFileNameWithoutExtension(name).StartsWith(id, StringComparison.OrdinalIgnoreCase) ? looksLike : Path.GetFileNameWithoutExtension(name);
        _frame.Title = _title;
        Control[] madeFrom = [H(MadeFromWords), _madeFrom.Pick, _madeFrom.Note];
        _flow.Controls.AddRange([_fileNote, _otherFile,
            Step("1  Who does it replace?"), _targetPick, _targetNote, _useGuess,
            Step("2  How should it look?"), _tierPick, _triLabel, _realHeight, _keepHead, _playAsColours, _n64Proportions, _voice, .. outside ? [] : madeFrom,
            Step("3  Check it"), _checkStep, _advancedToggle, _advanced]);
        _checkStep.Controls.AddRange([_fileProblems, _boneRows]);
        _advanced.Controls.AddRange([.. outside ? madeFrom : [], H("Exact number of triangles"), _slider, _gameWeights, _gameWeightsHelp, _keepColors, _watch, _rebuildOnSave,
            _parts, H("Materials"), _materials, H("Bones"), _rigText, H("Notes about the file"), _issuesText]);
        AdvancedOpen = false;
        // everything in the column shows the card behind it (Theme.Apply keeps a see-through one so)
        foreach (Control c in new Control[] { _checkStep, _boneRows, _advanced, _parts, _realHeight, _keepHead, _playAsColours, _n64Proportions, _voice, _gameWeights, _keepColors, _watch, _rebuildOnSave }) c.BackColor = Color.Transparent;
        _left.Controls.Add(_flow);
        var bflow = _bottomFlow;
        bflow.Controls.AddRange([_cancel, _build, _status]);   // from the right: Close, Save, what there is to look at
        _play.Controls.AddRange([new Label { Text = "Test animation", AutoSize = true, Padding = new Padding(0, 7, 4, 0) }, _clipPick, _clipNow]);
        bottom.Controls.Add(bflow); bottom.Controls.Add(_why);
        _problem.Controls.AddRange([_problemText, _problemHint, _tryAgain]);
        _tryAgain.Click += async (_, _) => { if (_retry is { } again) await again(); };
        _result.Controls.AddRange([_resultTitle, _resultText, _resultClose]);
        _resultClose.Click += (_, _) => Close();
        // the messages wrap at the preview's width
        void Wrap(Control panel, params Control[] cs)
        {
            panel.SizeChanged += (_, _) =>
            {
                int w = Math.Max(200, panel.ClientSize.Width - panel.Padding.Horizontal - 6);
                foreach (var c in cs) if (c is TextBox) c.Width = w; else c.MaximumSize = new Size(w, 0);
            };
        }
        Wrap(_problem, _problemText, _problemHint);
        Wrap(_result, _resultTitle, _resultText);
        // docking goes from the last added: the bottom bar, the left column, then the messages over the preview
        Controls.Add(_frame); Controls.Add(_play); Controls.Add(_result); Controls.Add(_problem); Controls.Add(_left); Controls.Add(bottom);
        CancelButton = _cancel;
        NewChecksPanel();
        HookSteps();
        RecallChoices();
        Theme.Apply(this);
        _slider.BackColor = Theme.Surface;   // a slider can't be see-through
        ResumeLayout(false);
        PerformLayout();   // the DPI scaling happens here: clamp the scaled size to the screen again
        FitTo(Screen.FromPoint(Cursor.Position).WorkingArea);
        _vp = host.CreateViewport(_frame);
        HookJointEdits();   // the skeleton editor (ImportScreen.JointEdits.cs)

        _anim.Tick += (_, _) =>
        {
            if (_vp == null || _session.Preview == null || _clip == null || _binding == null || _pose == null) return;
            float fr = (float)(_clock.Elapsed.TotalSeconds * 30 % Math.Max(1, _clip.FrameCount));
            _binding.ResetUnbound(_pose); _clip.Sample(fr, _pose, _binding);
            _vp.SetPose(_pose);
        };
        _parts.OpenChanged += () => { };
        _partsList.ItemCheck += (_, ev) =>
        {
            if (_fillingParts || _session.Plan == null || ev.Index < 0 || ev.Index >= _partNames.Count) return;
            string part = _partNames[ev.Index]; bool on = ev.NewValue == CheckState.Checked;
            BeginInvoke(async () =>
            {
                if (_session.Plan is not { } plan) return;
                _session.SetPart(part, on);
                _parts.Relayout();
                // the slider's top is the parts kept; the preview and checks redraw without the left-out ones
                _slider.Maximum = Math.Max(_slider.Minimum + 1, plan.SourceTriangles);
                ShowTris();
                await RebuildBuilt();
                await RunChecks();
            });
        };
        // a choice the user makes: a drop of another file asks first while it isn't built
        _targetPick.SelectionChangeCommitted += (_, _) => _changedSinceBuild = true;
        _tierPick.SelectionChangeCommitted += (_, _) => { _changedSinceBuild = true; _wantTier = _tierPick.SelectedIndex; };
        _slider.Scroll += (_, _) => _changedSinceBuild = true;
        _madeFrom.Changed += () => _changedSinceBuild = true;   // the made-from pick and the materials' flat detail switches
        foreach (var t in new[] { _keepHead, _gameWeights, _keepColors, _playAsColours, _n64Proportions, _realHeight, _voice }) t.CheckedChanged += (_, _) => _changedSinceBuild = true;   // clicks only
        _partsList.ItemCheck += (_, _) => { if (!_fillingParts) _changedSinceBuild = true; };
        _clipPick.Format += (_, ev) => { if (ev.ListItem is ClipRef r) ev.Value = $"{r.Clip.Name}  ({CatalogRules.ShortArchive(r.Archive.Name)})"; };
        _clipPick.SelectedIndexChanged += async (_, _) => await PlayTestClip();
        _tierPick.SelectedIndexChanged += (_, _) =>
        {
            if (_session.Plan is not { } plan || _tierPick.SelectedIndex < 0) return;
            _slider.Value = Math.Clamp(plan.Tiers[_tierPick.SelectedIndex].Triangles, _slider.Minimum, _slider.Maximum);
            ShowTris();
        };
        _slider.ValueChanged += (_, _) => ShowTris();
        _targetPick.SelectedIndexChanged += async (_, _) => { ShowTargetNote(); await Refit(); };
        _keepColors.CheckedChanged += async (_, _) => await Refit();
        _playAsColours.CheckedChanged += async (_, _) => await Refit();
        _n64Proportions.CheckedChanged += async (_, _) => await Refit();
        _realHeight.CheckedChanged += async (_, _) => await Refit();
        // only a click raises this (the program sets it quietly): from then on the switch is the user's
        _gameWeights.CheckedChanged += async (_, _) => { _weightsByUser = true; ShowGameWeightsHelp(); await RebuildBuilt(); };   // the built model's weights change with it
        _madeFrom.Changed += async () => await Refit();
        _build.Click += async (_, _) =>
        {
            if (_session.Plan == null) return;
            _intoMod ??= await _host.AskForModAsync($"{Path.GetFileNameWithoutExtension(_name)} as {Target?.DisplayName ?? "model"}", _build);
            if (_intoMod == null) return;
            NameMod();
            await BuildInto(_intoMod, quiet: false);
        };

        WatchFile();
        HookDrop(this);
        Shown += async (_, _) => await Fit();
        FormClosed += (_, _) => { _session.Close(); _anim.Dispose(); _watcher?.Dispose(); _debounce.Dispose(); };
    }

    /// What the last build that the user asked for wrote: the opener turns it into
    /// the same result card a swap gets. Null when nothing was built.
    /// <param name="Source">the file's (or swapped-in character's) name</param>
    /// <param name="Target">the character it went onto</param>
    /// <param name="Written">the files written: the model, its textures and its cloth</param>
    /// <param name="Problems">the build's budget issues</param>
    /// <param name="Warnings">its warnings, each once</param>
    public sealed record BuildResult(ModTarget Mod, string Source, string Target, int Written, IReadOnlyList<string> Problems, int Warnings, bool ModOn)
    {
        /// The result card (ResultCards.ForSwap, part B's wording). <paramref name="changesWaiting"/>: the mod is on and
        /// not installed yet.
        public Shell2.JobResult Card(bool changesWaiting) =>
            Shell2.ResultCards.ForSwap(Source, Target, ontoPlayer: false, Mod.Name, ModOn, changesWaiting, Written, Problems, Warnings) with { Key = "import-screen" };
    }

    /// The last build the user asked for (not the quiet rebuilds after a save).
    public BuildResult? Result { get; private set; }

    public static BuildResult ResultFrom(ImportOutput o, ModTarget mod, bool modOn, string source, string target) =>
        new(mod, source, target, 1 + o.TextureFiles.Count + (o.ClothFile != null ? 1 : 0), o.Issues.Select(i => i.Message).ToList(), o.Warnings.Distinct().Count(), modOn);

    /// The screen's size and minimum on a work area: at most 90% of it, so the bottom bar (Build, Close) is never
    /// off screen at 1920×1080 and 150% (1280×642 DIP); the minimum shrinks with it.
    public static (Size Size, Size Min) ClampSize(Size wanted, Size min, Rectangle workArea)
    {
        int maxW = (int)(workArea.Width * 0.9), maxH = (int)(workArea.Height * 0.9);
        var size = new Size(Math.Min(wanted.Width, maxW), Math.Min(wanted.Height, maxH));
        return (size, new Size(Math.Min(min.Width, size.Width), Math.Min(min.Height, size.Height)));
    }

    /// The characters a model can be put on (they have a skeleton and a packed model file), by name.
    public static List<CatalogEntry> Characters(GameCatalog catalog) =>
        catalog.Entries.Where(e => e.Kind == CatalogKind.Character && e.Skinned && e.ModelPaths.Any(p => p.EndsWith(".zs")))
            .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

    /// The target the screen starts on: the one asked for, else the game skeleton sharing the most bone names with
    /// the file (a model made from a game rig keeps its names), else the character named in the file's name, else
    /// <paramref name="selected"/> (the Characters tab's), else Adult Link.
    public static CatalogEntry DefaultTarget(GameCatalog catalog, SourceModel source, string fileName, string? targetId, CatalogEntry? selected) =>
        (targetId != null ? catalog.Get(targetId) : null) ?? DetectTarget(catalog, source, fileName).Entry ?? selected ?? catalog.Get("Player_Adult") ?? Characters(catalog).First();

    /// The character the file looks like: the game skeleton sharing the most bone names with it ("bone names"), else
    /// the character named in the file's name ("name"); (null, null) when neither says.
    internal static (CatalogEntry? Entry, string? How) DetectTarget(GameCatalog catalog, SourceModel source, string fileName)
    {
        var characters = Characters(catalog);
        var names = new HashSet<string>(source.Bones.Select(b => b.Name), StringComparer.Ordinal);
        var byBones = characters.Select(e => (e, hit: e.BoneNameIds.Count(i => names.Contains(catalog.Names[i])) / (double)Math.Max(1, e.BoneNameIds.Length)))
            .Where(x => x.hit >= 0.6).OrderByDescending(x => x.hit).ThenByDescending(x => x.e.BoneNameIds.Length).Select(x => x.e).FirstOrDefault();
        if (byBones != null) return (byBones, "bone names");
        string hay = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        var byName = characters.Where(e => hay.Contains(e.Id.ToLowerInvariant())).OrderByDescending(e => e.Id.Length).FirstOrDefault();
        return byName != null ? (byName, "name") : (null, null);
    }

    /// The line under Replaces: whether the character was detected from the file, or picked before the screen opened
    /// and what the file looks like then (a file dropped on another tab used to start on that tab's character).
    internal static string TargetNote(CatalogEntry? target, CatalogEntry? guess, string? how) =>
        target == null ? ""
        : guess == null ? "Not detected from the file: check that this is the character it replaces."
        : guess == target ? $"Detected from the file's {how}."
        : $"The file looks like {guess.DisplayName} (from its {how}).";

    void ShowTargetNote()
    {
        _targetNote.Text = TargetNote(Target, _targetGuess, _targetHow);
        _useGuess.Visible = _targetGuess is { } g && g != Target && _targetPick.Items.Contains(g);
        _useGuess.Text = $"Use {_targetGuess?.DisplayName}";
    }

    /// A model file the importer reads (FBX, glTF, OBJ, DAE, .blend/.blend1, N64 .zobj, ModLoader64 .pak, Ship of Harkinian .o2r/.otr).
    public static bool IsModelFile(string path) =>
        FileIdentification.IsSourceModelFile(path);

    /// The open-file filter for model files: every type <see cref="IsModelFile"/> takes (.blend1 included).
    public static string ModelFileFilter
    {
        get
        {
            string pats = FileIdentification.ModelPatterns;
            return $"3D models ({pats})|{pats}|ModLoader64 mods (*.pak)|*.pak|All files|*.*";
        }
    }

    const string GameWeightsHelp = "For models made from this character's own game model: each vertex takes the game's bone weights, so the game's hair and cloth physics move it as intended. Set automatically from the file until you change it; after that it stays as you set it.";
    const string GameWeightsClothHelp = "Not used: this model brings its own hair and cloth movement, which the game's weights would stop.";

    /// The help under the switch, with a note when the latest fit's detection disagrees with what the switch is set to.
    void ShowGameWeightsHelp()
    {
        if (_n64Rigid && !_hasCloth) { _gameWeightsHelp.Text = "Automatic: " + Import.Build.BuiltModel.N64GameWeightsNote[(Import.Build.BuiltModel.N64GameWeightsNote.IndexOf(':') + 2)..]; return; }
        string note = _hasCloth || _looksLikeGameEdit is not { } edit || edit == _gameWeights.Checked ? ""
            : edit ? $" Note: this file looks like an edit of {Target?.DisplayName ?? "the character"}'s own model, so this is usually on."
                   : $" Note: this file doesn't look like an edit of {Target?.DisplayName ?? "the character"}'s own model (its bones or size differ), so this is usually off.";
        _gameWeightsHelp.Text = (_hasCloth ? GameWeightsClothHelp : GameWeightsHelp) + note;
    }

    CatalogEntry? Target => _targetPick.SelectedItem as CatalogEntry;

    /// Runs a step with a bar on the terminal; the step reports (fraction, text) from its own thread. With
    /// <paramref name="here"/> ("Fitting to Malon") the screen's own status line shows it too.
    IProgress<(double, string)> Bar(int bar, string label, double scale = 1, string? here = null) =>
        new SyncProgress<(double, string)>(p =>
        {
            if (!IsDisposed && IsHandleCreated) BeginInvoke(() =>
            {
                _host.UpdateProgress(bar, label, p.Item1 * scale, p.Item2);
                if (here != null && _running == here && !IsDisposed) _why.Text = Step(here, p.Item1 * scale, p.Item2);
            });
        });

    static string Step(string what, double fraction, string? item) =>
        $"{what}… {fraction:P0}{(string.IsNullOrWhiteSpace(item) ? "" : $" ({item})")}";

    // ------------------------------------------------------------------ what the screen says: Build's state, problems, the result

    /// Build greyed out, and why (or what is running: <paramref name="running"/> names the step whose progress shows).
    void BuildOff(string why, string? running = null) { _build.Enabled = false; _why.Text = why; _running = running; ShowStatus(); }

    void BuildOn() { _build.Enabled = true; _why.Text = ""; _running = null; ShowStatus(); }

    void ShowProblem(string what, string hint, Func<Task> retry)
    {
        _problemText.Text = what; _problemHint.Text = hint; _retry = retry;
        _problem.Visible = true;
    }

    void HideProblem() { _problem.Visible = false; _retry = null; }

    // ------------------------------------------------------------------ the mod it goes into

    /// The button names the mod it saves into ("Into:" at the top of the main window).
    void NameMod()
    {
        _build.Text = MainForm.WriteLabelFor("Save", _intoMod is { } m ? Schedule.WorkingModWrite.Short(m.Name) : null);
        Ui.Tip(_build, _intoMod == null ? "Asks which mod to save into." : $"Builds the model and saves it into \"{_intoMod.Name}\".");
    }

    // ------------------------------------------------------------------ fit → built model → preview

    void ShowTris()
    {
        if (_session.Plan is not { } plan) return;
        int n = _slider.Value;
        _triLabel.Text = $"{n:N0} triangles (the game's own model has {plan.Budget.VanillaTriangles:N0})";
        Ui.Tip(_triLabel, $"The file has {plan.SourceTriangles:N0}; the biggest character in the game has {plan.Budget.HardMaxTriangles:N0}.");
        var issues = new List<string>();
        if (n > plan.Budget.HardMaxTriangles) issues.Add($"⚠ {n:N0} triangles is more than any character in the game ({plan.Budget.HardMaxTriangles:N0}). It may run slowly or run out of memory on the console.");
        else if (n > plan.Budget.RecommendedTriangles * 2) issues.Add($"Note: {n / (double)Math.Max(1, plan.Budget.VanillaTriangles):F1}× the game's own model. Fine on emulators; heavier on the console.");
        // parts the file left without skin weights first: the fit can only guess bones for them; then what reading the
        // file changed (shape keys applied, invisible stand-in pieces left out, skin weights folded, …)
        issues.AddRange(plan.Source.Warnings.Where(w => w.StartsWith("No skin weights:", StringComparison.Ordinal)).Select(w => "⚠ " + w));
        issues.AddRange(plan.Source.Warnings.Where(w => !w.StartsWith("No skin weights:", StringComparison.Ordinal)).Distinct().Take(8));
        issues.AddRange(plan.Fitted.Warnings.Concat(plan.Mapping.Warnings).Distinct().Take(12));
        if (plan.Face is { } face) issues.AddRange(face.Lines().Select(l => l.Trim()));
        _issuesText.Text = issues.Count == 0 ? "No problems found." : string.Join("\r\n", issues);
        ShowFileProblems(plan, issues.Where(i => i.StartsWith('⚠')));
    }

    /// A choice the model is fitted with changed: the "Built into" result describes the old fit, so it goes.
    Task Refit() { _result.Visible = false; return Fit(); }

    int _wantTier = -1;   // the quality the user picked: a fit after another choice keeps it

    /// Fits the file to the chosen character and shows the result. A newer fit (the target, made-from or colours
    /// changed again) wins over one still running. True when this fit and its built model worked and are current.
    internal async Task<bool> Fit()
    {
        if (Target is not { } e || IsDisposed) return false;
        int fitNo = ++_fitNo;
        HideProblem(); _builtFailed = false; _unfitted = true;
        string doing = $"Fitting to {e.DisplayName}";
        BuildOff($"{doing}… Build turns on when it's done.", doing);
        string rp = e.ModelPaths.First(p => p.EndsWith(".zs"));
        int bar = _host.BeginProgress("Fit");
        ImportPlan? plan;
        try { plan = await _session.Fit(new FitChoices(rp, _madeFrom.Romfs, _keepColors.Checked, _madeFrom.FlatDetail, _playAsColours.Checked, _n64Proportions.Checked ? Import.Rig.RigFitter.Options.DefaultN64Proportions : null, _realHeight.Checked ? Import.Rig.SizeRule.RealHeight : Import.Rig.SizeRule.HipHeight), Bar(bar, "Fit", here: doing)); }
        catch (Exception ex)
        {
            _host.UpdateProgress(bar, "Fit", 0, "failed"); _host.Log($"Couldn't fit to {e.DisplayName}: {ex.Message}");
            // said here, not only in the terminal behind this window; an older fit failing after a newer one started says nothing
            if (fitNo == _fitNo && !IsDisposed)
            {
                // a file the import refuses (a ModLoader64 weapon) says what to do instead: trying again won't help
                ShowProblem($"Couldn't fit {Path.GetFileNameWithoutExtension(_name)} to {e.DisplayName}: {ex.Message}",
                    ex is Import.ImportRefusedException refused ? refused.Hint : $"Try again, or pick another character in step 1 or under \"{MadeFromWords}\".", Fit);
                _frame.Description = "Not fitted";
                BuildOff("Build is off: the model isn't fitted yet (see the message above the preview).");
            }
            return false;
        }
        if (plan == null || IsDisposed) { _host.UpdateProgress(bar, "Fit", 1, "replaced by a newer fit"); return false; }
        _unfitted = false;
        _host.UpdateProgress(bar, "Fit", 1, $"{plan.Mapping.BodyCoverage:P0} of the body mapped onto {e.DisplayName}");
        FillParts(plan);
        _frame.Title = $"{_title} → {e.DisplayName}";
        _frame.Description = $"{plan.Mapping.BodyCoverage:P0} of the body mapped · scale ×{plan.Fitted.Scale:F2}";
        _rigText.Text = Import.Rig.BoneMapper.Describe(plan.Mapping).Replace("\n", "\r\n");

        // quality: presets + a slider between a tenth of the game's count and the source (or the hard limit)
        _tierPick.Items.Clear();
        foreach (var t in plan.Tiers) _tierPick.Items.Add($"{t.Name} — {t.Triangles:N0}");
        _slider.Minimum = Math.Max(500, Math.Min(plan.SourceTriangles, plan.Budget.VanillaTriangles / 10));
        _slider.Maximum = Math.Max(_slider.Minimum + 1, plan.SourceTriangles);
        _slider.Value = Math.Clamp(plan.Tiers.FirstOrDefault().Triangles, _slider.Minimum, _slider.Maximum);
        _tierPick.SelectedIndex = _wantTier >= 0 && _wantTier < _tierPick.Items.Count ? _wantTier : _tierPick.Items.Count > 0 ? 0 : -1;
        if (_rememberedTriangles is { } last) { _slider.Value = Math.Clamp(last, _slider.Minimum, _slider.Maximum); _rememberedTriangles = null; }   // the file's last build
        ShowTris();
        // an edit of the game's own model should keep the game's weights: its hair/cloth physics drives those bones.
        // Set from each fit until the user sets it: later fits (another option changed, a save in Blender) keep their choice
        _looksLikeGameEdit = ImportPipeline.LooksLikeGameEdit(plan);
        if (!_weightsByUser) _gameWeights.Checked = _looksLikeGameEdit.Value;
        ShowGameWeightsHelp();

        // preview: the built model (its skeleton, cloth bones and weights) with the resolved materials
        ShowMaterials(plan);
        ShowTris();   // again, with the parts that stay grey
        ShowBoneRows(plan);
        if (!await RebuildBuilt(resetClip: false)) return false;                 // it says what went wrong; Build stays off
        if (!ReferenceEquals(_session.Plan, plan) || IsDisposed) return false;   // a newer fit finished meanwhile: it fills the rest

        // test animations: the character's own sets (idle / walk / run first)
        _clipPick.Items.Clear(); _clipPick.Items.Add("Bind pose");
        foreach (var a in _catalog.ArchivesFor(e, includeCompatible: false).OrderBy(a => a.Name.StartsWith("Dm_")).Take(3))
            foreach (var c in a.Clips.OrderBy(c => c.Name.Contains("Wait") ? 0 : c.Name.Contains("Walk") ? 1 : c.Name.Contains("Run") ? 2 : 3).Take(25))
                _clipPick.Items.Add(new ClipRef(a, c));
        _clipPick.SelectedIndex = 0;
        ShowVoiceToggle(_madeFrom.Romfs, e);
        if (!_session.Building) BuildOn();
        _ = RunChecks();
        return true;
    }

    /// The built model (GLOSSARY): the skeleton and weights the game file gets. The preview, the checks and Build all
    /// read this one; it's redone whenever a choice changes (fit, parts, corrections, game weights).
    /// False when making it failed (said in the screen, Build off); true otherwise, also when a newer one replaced it.
    async Task<bool> RebuildBuilt(bool resetClip = true)
    {
        if (_session.Plan is not { } plan) return true;
        Import.Build.BuiltModel? b;
        try { b = await _session.Rebuild(_gameWeights.Checked); }
        catch (Exception ex)
        {
            _host.Log($"Couldn't build the skeleton and weights: {ex.Message}");
            if (!IsDisposed && ReferenceEquals(_session.Plan, plan))
            {
                // the preview would show an older model (or none) over an enabled Build: say it and keep Build off
                _builtFailed = true;
                ShowProblem($"Couldn't make the skeleton and weights for {Target?.DisplayName ?? plan.TargetName}: {ex.Message}", $"Try again, or change \"{MadeFromWords}\" or \"Use the game's skin weights\" (in Advanced).", Fit);
                BuildOff("Build is off: the skeleton and weights couldn't be made (see the message above the preview).");
            }
            return false;
        }
        if (b == null || IsDisposed) return true;   // a newer one is on its way, or the plan was replaced
        if (_builtFailed && !_session.Building) { _builtFailed = false; HideProblem(); BuildOn(); }   // a later choice made it work
        // the game's weights have none of the made-from character's cloth bones: with her physics it's off
        // nor are they used with an N64 model (rigid limbs; BuiltModel.GameWeightsUsable)
        _gameWeights.Enabled = !b.HasCloth && Import.Build.BuiltModel.GameWeightsUsable(plan);
        _hasCloth = b.HasCloth;
        _n64Rigid = !Import.Build.BuiltModel.GameWeightsUsable(plan);
        ShowGameWeightsHelp();
        var preview = _session.Preview;
        if (resetClip) StopTestClip();
        if (_vp == null) return true;
        await _host.ShowInViewport(_vp, preview);
        if (IsDisposed || !ReferenceEquals(_session.Preview, preview)) return true;
        _vp.Textures = new ImportTextures(plan.Materials, _host.GameTextures);
        if (resetClip && _clipPick.SelectedIndex != 0 && _clipPick.Items.Count > 0) _clipPick.SelectedIndex = 0;
        _vp.Invalidate();
        return true;
    }

    void StopTestClip() { _clipPicks.Drop(); _clip = null; _anim.Stop(); }

    /// The test animation picked under the preview, played on the built model. A set that finishes loading after
    /// another animation was picked (or the model was rebuilt) is not started.
    async Task PlayTestClip()
    {
        StopTestClip();
        int ticket = _clipPicks.Begin();
        _vp?.SetHighlight(null);
        _clipNow.Text = "";
        var preview = _session.Preview;
        if (preview == null || _vp == null) return;
        if (_clipPick.SelectedItem is not ClipRef r) { _vp.SetPose(Pose.Bind(preview)); return; }
        var arc = await _host.LoadSet(r.Archive);
        if (!_clipPicks.IsCurrent(ticket) || IsDisposed || !ReferenceEquals(_session.Preview, preview)) return;
        var c = arc?.FindSkeletal(r.Clip.Name);
        if (c == null) return;
        _clip = c; _binding = ClipBinding.Same(c, preview); _pose = Pose.Bind(preview);
        _clock.Restart(); _anim.Start();
    }

    // ------------------------------------------------------------------ parts

    void FillParts(ImportPlan p)
    {
        _fillingParts = true;
        _partsList.BeginUpdate();
        _partsList.Items.Clear(); _partNames.Clear();
        foreach (var (obj, tri, hid) in p.Parts)
        {
            _partNames.Add(obj);
            _partsList.Items.Add($"{obj}  ({tri:N0} triangles{(hid ? ", hidden in Blender" : "")})", !p.LeftOut.Contains(obj));
        }
        _partsList.EndUpdate();
        _fillingParts = false;
        _parts.Relayout();
    }

    // ------------------------------------------------------------------ build

    /// What a finished build says in the screen: a title and one line per thing written (paths inside the mod), the
    /// build's problems and warnings, and the next step.
    internal static (string Title, List<string> Lines) BuildSummary(ImportOutput o, ModTarget mod, bool modOn)
    {
        string In(string file) =>
            Path.GetFullPath(file).StartsWith(Path.GetFullPath(mod.Root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? Path.GetRelativePath(mod.Root, file) : file;
        var lines = new List<string> { $"Model: {In(o.ModelFile)}  ({o.Triangles:N0} triangles, {o.Lods} LODs)" };
        foreach (var t in o.TextureFiles.Take(6)) lines.Add($"Texture: {In(t)}");
        if (o.TextureFiles.Count > 6) lines.Add($"… and {o.TextureFiles.Count - 6} more texture files");
        if (o.ClothFile != null) lines.Add($"Cloth: {In(o.ClothFile)}");
        if (o.Removed.Count > 0) lines.Add($"Removed {o.Removed.Count} file(s) the previous build left behind (copies are kept in Backups).");
        foreach (var i in o.Issues) lines.Add($"⚠ {i.Message}");
        foreach (var w in o.Warnings.Distinct().Take(8)) lines.Add($"⚠ {w}");
        lines.Add(modOn ? "Next: install it (the install pill at the top right, or Ctrl+I) and try it in game."
                        : $"Next: turn \"{mod.Name}\" on in the Mods tab (it installs at once) and try it in game.");
        return ($"Built into {mod.Name}", lines);
    }

    void ShowResult(ImportOutput o, ModTarget mod, bool modOn, string? voice)
    {
        var (title, lines) = BuildSummary(o, mod, modOn);
        if (voice != null) lines.Insert(lines.Count - 1, voice);
        _resultTitle.Text = title;
        _resultText.Text = string.Join("\r\n", lines);
        _result.Visible = true;
    }

    bool ModIsOn(ModTarget mod) =>
        _studio.Library.Mods.FirstOrDefault(m => Workspace.PathsEqual.Same(m.Folder, mod.Root)) is { Enabled: true };

    internal async Task BuildInto(ModTarget mod, bool quiet)
    {
        if (_session.Plan is not { } plan || _session.Building) return;
        // the newest fit or its skeleton and weights failed: the plan held is an older one, and its problem stays up
        if (_unfitted || _builtFailed) return;
        _lastMod = mod;
        HideProblem();
        if (!quiet) _result.Visible = false;
        string doing = $"Building into {mod.Name}";
        BuildOff($"{doing}…", doing);
        _left.Enabled = false;   // the plan is read by the build on another thread: no changes to it until it's done
        int tris = _slider.Value;
        string? voiceFrom = _voice.Visible && _voice.Checked ? VoiceSourceFor(plan.MadeFrom, plan.TargetName) : null;
        _host.Log($"Building {_name} as {plan.TargetName} ({tris:N0} triangles) into {mod.Name}");
        int bar = _host.BeginProgress("Build");
        try
        {
            var outp = await _session.Build(tris, mod.Romfs, _keepHead.Checked, _gameWeights.Checked, Bar(bar, "Build", here: doing));
            _host.UpdateProgress(bar, "Build", 1, "done");
            _host.Log($"Converted model: {outp.ModelFile}");
            foreach (var t in outp.TextureFiles) _host.Log($"  texture: {t}");
            if (outp.Removed.Count > 0) _host.Log($"  removed {outp.Removed.Count} file(s) the previous build of this character left behind (kept in Backups…)");
            _host.Log($"  {outp.Triangles:N0} triangles, {outp.Lods} LODs; RESTBL entry needed {outp.RequiredRestbl:N0} bytes (written when you install).");
            foreach (var i in outp.Issues) _host.Log("  " + i);
            if (outp.ClothFile != null) _host.Log("  cloth: " + outp.ClothFile);
            foreach (var nt in outp.Notes) _host.Log("  " + nt);
            foreach (var w in outp.Warnings.Distinct().Take(8)) _host.Log("  warning: " + w);
            if (!IsDisposed) ShowClipList(outp, mod);   // the clip check's list (Fit.ClipStep), under the checks
            string? voice = voiceFrom != null ? await ApplyVoiceSwap(voiceFrom, plan.TargetName, mod) : null;
            _host.ModsChanged();
            if (!IsDisposed) RememberChoices();
            _changedSinceBuild = false;   // what was chosen is in the mod now
            bool on = ModIsOn(mod);
            if (!quiet)
            {
                _host.Log(on ? $"Built into {mod.Name}. Install (Ctrl+I) to try it in game." : $"Built into {mod.Name}. Turn the mod on in the Mods tab (it installs a few seconds later) to try it in game.");
                // done: the screen stays open on what was written where (the terminal is behind this window, often closed);
                // the opener shows the same as a result card when the screen closes
                Result = ResultFrom(outp, mod, on, Path.GetFileNameWithoutExtension(_name), Target?.DisplayName ?? plan.TargetName);
                if (!IsDisposed) ShowResult(outp, mod, on, voice);
                if (_rebuildOnSave.Checked) _host.Log("  the import screen rebuilds this mod each time you save the file while it is open.");
            }
            else
            {
                if (_result.Visible && !IsDisposed) ShowResult(outp, mod, on, voice);   // a rebuild after a save: the result shown is this one
                // a build never installs by itself: the install pill counts the change, Install puts it in the game
                if (on) _host.Log("  the mod is on: install to put the new build in the game.");
            }
        }
        catch (Exception ex)
        {
            _host.UpdateProgress(bar, "Build", 0, "failed"); _host.Log($"Build failed: {ex.Message}");
            if (!IsDisposed) ShowProblem($"Saving to {mod.Name} failed: {ex.Message}", "Try again, or close this window and pick another mod under Into: at the top.", () => BuildInto(mod, quiet: false));
        }
        finally { if (!IsDisposed) { BuildOn(); _left.Enabled = true; } }
    }

    // ------------------------------------------------------------------ watch the file

    /// Watches the user's own file (the session knows which: not the mod's copy of it). Blender and most tools save
    /// to a temp file and rename it over the original, so the whole folder is watched: a name filter misses that.
    void WatchFile()
    {
        if (_session.WatchFile is not { } file) return;
        string watchedName = Path.GetFileName(file);
        try
        {
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(file)!) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName, EnableRaisingEvents = true };
        }
        catch (Exception ex) when (ex is ArgumentException or IOException) { _host.Log($"Can't watch {file} for saves: {ex.Message}"); return; }
        void Poke(string? name) { if (string.Equals(name, watchedName, StringComparison.OrdinalIgnoreCase) && !IsDisposed && IsHandleCreated) BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); }); }
        _watcher.Changed += (_, e) => Poke(e.Name);
        _watcher.Created += (_, e) => Poke(e.Name);
        _watcher.Renamed += (_, e) => Poke(e.Name);
        _debounce.Tick += async (_, _) => { _debounce.Stop(); await ReloadAfterSave(); };
    }

    /// <param name="asked">Try again was clicked: it reloads even with "Watch the file" turned off since.</param>
    internal async Task ReloadAfterSave(bool asked = false)
    {
        if ((!_watch.Checked && !asked) || _session.Reloading || _session.Building || Target == null) return;
        string file = Path.GetFileName(_session.WatchFile!);
        try
        {
            _host.Log($"{file} changed: reloading");
            int bar = _host.BeginProgress("Reload");
            if (!await _session.Reload(Bar(bar, "Reload", 0.9))) return;
            _host.UpdateProgress(bar, "Reload", 1, $"{_session.Source.TriangleCount:N0} triangles");
            int keepTris = _slider.Value;
            // a refit that failed says so over the preview: the mod keeps its last good build
            if (!await Fit()) return;
            _slider.Value = Math.Clamp(keepTris, _slider.Minimum, _slider.Maximum);
            if (_rebuildOnSave.Checked && _lastMod != null) await BuildInto(_lastMod, quiet: true);
            else if (_rebuildOnSave.Checked) _host.Log("  build into a mod once; later saves rebuild it automatically");
        }
        catch (Exception ex)
        {
            _host.Log($"Couldn't reload {file}: {ex.Message} (it may still be saving; save again to retry)");
            if (!IsDisposed) ShowProblem($"Couldn't reload {file}: {ex.Message}", "It may still be saving: save it again, or click Try again.", () => ReloadAfterSave(asked: true));
        }
    }

    // ------------------------------------------------------------------ drop another model file onto the screen
    // it reopens with that file, for the same character

    void HookDrop(Control c)
    {
        c.AllowDrop = true;
        c.DragEnter += (_, e) => e.Effect = DroppedModel(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
        c.DragOver += (_, e) => e.Effect = DroppedModel(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
        // asked after the drop has finished, so the program the file came from isn't held while the question is open
        c.DragDrop += (_, e) => { if (DroppedModel(e) is { } file) BeginInvoke(() => TakeDrop(file)); };
        foreach (Control child in c.Controls) HookDrop(child);
    }

    /// A model file dropped on the screen: it closes, and the opener shows the screen again with that file.
    /// <paramref name="ask"/> shows the question (tests answer it without showing anything). False: not taken.
    /// When the screen holds something the drop would lose (choices not built yet, or a build whose result only
    /// this screen shows), it asks first: "Replace the model on this screen with X?".
    internal bool TakeDrop(string file, Func<Shell2.ConfirmDialog, string?>? ask = null)
    {
        if (_session.Building || IsDisposed) return false;   // not while a build runs
        string? builtInto = Result?.Mod.Name;
        if (_changedSinceBuild || builtInto != null)
        {
            using var q = ReplaceQuestion(_name, Path.GetFileName(file), _changedSinceBuild, builtInto);
            ask ??= d => { d.ShowDialog(this); return d.Answer; };
            if (ask(q) != ReplaceVerb) return false;
        }
        DroppedFile = file;
        _host.Log($"Opening {Path.GetFileName(file)} in the import screen");
        // modal (as the opener shows it): ending the dialog closes it; shown on its own, it closes after this
        if (Modal) DialogResult = DialogResult.Cancel; else if (IsHandleCreated) BeginInvoke(Close);
        return true;
    }

    internal const string ReplaceVerb = "Replace it";

    /// "Replace the model on this screen with X?" (Replace it / Cancel), built but not shown. <paramref name="unbuilt"/>:
    /// choices made here since the last build; <paramref name="builtInto"/>: the mod the last build went into, whose
    /// result only this screen still shows.
    internal static Shell2.ConfirmDialog ReplaceQuestion(string current, string dropped, bool unbuilt, string? builtInto)
    {
        var lost = new List<string>();
        if (unbuilt) lost.Add($"The changes you made to {current} here haven't been built yet, and they'd be lost.");
        if (builtInto != null) lost.Add($"The result of the build into {builtInto} closes with this screen (the mod keeps what was built).");
        string text = $"Replace the model on this screen with {dropped}?" + (lost.Count > 0 ? "\r\n\r\n" + string.Join("\r\n", lost) : "");
        return Shell2.Confirm.Build(null, "Replace the model?", text, ReplaceVerb);
    }

    static string? DroppedModel(DragEventArgs e) =>
        (e.Data?.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(p => File.Exists(p) && IsModelFile(p));

    // ------------------------------------------------------------------ voice swap (Sound/VoiceSwap.cs)

    /// The game character whose voice goes on Link, from the model the file was made from; null when it doesn't apply
    /// (the target isn't Young/Adult Link, the origin is unknown, or it is Link himself).
    static string? VoiceSourceFor(string? originRomfs, string targetId)
    {
        if (originRomfs == null || Sound.VoiceSwap.TargetBank(targetId) == null) return null;
        string src = Sound.VoiceSwap.ModelId(originRomfs);
        return src.StartsWith("Player_", StringComparison.Ordinal) || src == Sound.VoiceSwap.ModelId(targetId) ? null : src;
    }

    void ShowVoiceToggle(string? originRomfs, CatalogEntry target)
    {
        var src = VoiceSourceFor(originRomfs, target.Id);
        _voice.Visible = src != null;
        if (src != null && _voice.Controls.OfType<Label>().FirstOrDefault() is { } label)
            label.Text = $"Replace Link's voice with {_catalog.Get(src)?.DisplayName ?? src}'s";
    }

    /// After a model build: Link's voice cues <- the closest clips of the source character's voice bank, into the same mod.
    /// Returns the line the build's result shows.
    async Task<string> ApplyVoiceSwap(string sourceId, string targetId, ModTarget mod)
    {
        // the wait for the mod's sound banks ends when this screen closes (AUD-N5: the synchronous wait sat on a pool
        // thread for up to ten minutes behind a window Apply showing its Replace/Keep question, then failed)
        using var closed = new CancellationTokenSource();
        FormClosedEventHandler onClosed = (_, _) => { try { closed.Cancel(); } catch (ObjectDisposedException) { } };
        FormClosed += onClosed;
        string was = _why.Text;
        try
        {
            var actors = _catalog.Get(sourceId)?.Actors;
            var vplan = await Task.Run(() => Sound.VoiceSwap.Plan(_studio, sourceId, targetId, Sound.VoiceSwap.DefaultLanguage, actors));
            var waiting = Sound.ModSoundBanks.OpenAsync(mod.Root, closed.Token);
            if (!waiting.IsCompleted)
            {
                const string wait = "Waiting for another change to this mod's sounds to finish…";
                _host.Log("Voice: " + wait);
                if (!IsDisposed) _why.Text = wait;
            }
            Sound.VoiceSwapResult res;
            using (var banks = await waiting)
            {
                if (!IsDisposed) _why.Text = was;
                res = await Task.Run(() => banks.Voice(_studio, vplan, Sound.VoiceSwap.VoiceName(vplan.Bank.Name)).Commit().Voice!);
            }
            _host.Log("Voice: " + vplan.Summary());
            _host.Log($"  wrote {vplan.BarsPath} and {res.Written.Count - 1} stream file(s) from {vplan.Bank.Name}");
            if (res.Removed.Count > 0) _host.Log($"  removed {res.Removed.Count} voice file(s) the previous voice swap left behind (kept in Backups…)");
            return $"Voice: Link's voice replaced with {_catalog.Get(sourceId)?.DisplayName ?? sourceId}'s ({res.Written.Count} files).";
        }
        catch (OperationCanceledException) { _host.Log("Voice not replaced: the import screen closed while it waited for the mod's sounds."); return "⚠ Voice not replaced: the import screen closed while it waited for the mod's sounds."; }
        catch (Exception ex) { _host.Log($"Voice not replaced: {ex.Message}"); return $"⚠ Voice not replaced: {ex.Message}"; }
        finally
        {
            FormClosed -= onClosed;
            if (!IsDisposed && _why.Text != was && _why.Text.StartsWith("Waiting for another change", StringComparison.Ordinal)) _why.Text = was;
        }
    }
}
