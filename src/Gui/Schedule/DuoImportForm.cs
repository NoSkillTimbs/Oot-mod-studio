using OotModStudio.Catalog;
using OotModStudio.Import.Anim;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.GameDraw;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui.Schedule;

/// Imports an animation of two characters onto the game's dancing couple (<see cref="DuoImport"/>): a file for each, or
/// one that holds both; whose models they wear; when the couple does it; how the two stand to each other. Both move in
/// the preview, where the skeleton box turns and moves the joints of one of them at a time.
public sealed class DuoImportForm : ImportWindow
{
    /// One of the two in the column: its file, and the animation (and figure) in it.
    sealed class Side2(string name)
    {
        public readonly string Name = name;
        public readonly Button Open = new() { Text = "Open a file…", Size = new Size(ColumnWidth - 10, 38), Margin = new Padding(0, 2, 0, 4), UseMnemonic = false };
        public readonly ComboBox Clip = new() { Width = ColumnWidth - 10, DropDownStyle = ComboBoxStyle.DropDownList, Visible = false, AccessibleName = name + ": animation in the file" };
        public string File = "";
        /// The character whose model this one wears (null: what the couple shows in the mod).
        public CatalogEntry? Wears;
        public readonly Button Look = new() { Size = new Size(ColumnWidth - 10, 38), Margin = new Padding(0, 2, 0, 4), UseMnemonic = false, AutoEllipsis = true };
        /// The model it is shown with, and where that came from.
        public PreviewModel? Model; public string Path = "";
        /// Its joints moved by hand (the preview keeps them while the other one is adjusted).
        public JointOffsets Edits = new();
        public IReadOnlyList<SourceSkeleton> Figures = [];
        public (SourceSkeleton Skeleton, SourceClip Clip, DuoSide Side)? Picked => Clip.SelectedItem is Choice c ? (c.Skeleton, c.Clip, new DuoSide(File, c.Figure, c.Clip.Name)) : null;
        // what plays in the preview
        public AnimImportResult? Built; public ClipBinding? Binding; public Pose? Pose; public BoundModel? Shown;
    }
    sealed record Choice(int Figure, SourceSkeleton Skeleton, SourceClip Clip, string Words) { public override string ToString() => Words; }

    readonly Studio _studio;
    readonly Func<string?> _modRoot;
    readonly Action<string> _log;
    readonly Side2 _lead = new("The man"), _partner = new("The woman");
    readonly RouteTile _leadTile = new("The man"), _partnerTile = new("The woman"), _whenTile = new("When they do it") { Changeable = false }, _intoTile = new("Saves into");
    readonly Button _swap = new() { Text = "Trade places", AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
    readonly CheckedListBox _when = new() { Width = ColumnWidth - 10, CheckOnClick = true, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, AccessibleName = "When they do it" };
    readonly NumericUpDown _apart = Number(-300, 300), _aside = Number(-300, 300), _turn = Number(-180, 180);
    readonly Label _notes = NewNote();
    readonly Label _empty = new() { Text = "Open or drop the animation of two characters: one file for both, or one for each", AutoSize = true, Font = Theme.UiFont(13f, FontStyle.Bold), MaximumSize = new Size(520, 0), TextAlign = ContentAlignment.MiddleCenter };
    readonly Button _pause = new() { Text = "Pause", AutoSize = true, Enabled = false, Dock = DockStyle.Left };
    readonly TrackBar _scrub = new() { Dock = DockStyle.Fill, TickStyle = TickStyle.None, AccessibleName = "Frame", Enabled = false };
    readonly Panel _playBar = new() { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(22, 4, 22, 8), Visible = false };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 }, _settle = new() { Interval = 300 };
    IReadOnlyList<DuoMoment> _moments = [];
    ModelViewport? _vp;
    ModTarget? _chosenMod;
    DuoImport.Plan? _plan;
    CancellationTokenSource? _making;
    GameCatalog? _catalog;
    CharacterPicker? _picker; Panel? _pickerFlyout; Side2? _picking;
    Side2 _adjusted;
    readonly ToggleField _skeleton = new("Skeleton") { Dock = DockStyle.Right, Margin = Padding.Empty, Padding = new Padding(8, 6, 0, 0) };
    readonly ComboBox _adjust = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, Dock = DockStyle.Right, AccessibleName = "Whose joints", Visible = false };
    readonly Panel _boxHost = new() { Dock = DockStyle.Right, Visible = false, AutoScroll = true, Padding = new Padding(0, 14, 10, 14) };
    SkeletonBar? _box;
    float _frame;
    bool _filling, _reading, _writing, _framed;

    /// A set was written into a mod: the file, the set (romfs path) and the mod.
    public event Action<string, string, ModTarget>? Wrote;

    /// Puts both animations into the Schedules tab's storage; answers how many nodes were made.
    public Func<IReadOnlyList<OotModStudio.Schedule.ImportedMove>, Task<int>>? Keep { get; set; }

    static NumericUpDown Number(int least, int most) => new() { Minimum = least, Maximum = most, Increment = 5, Width = 90, TextAlign = HorizontalAlignment.Right };

    public DuoImportForm(Studio studio, Func<string?> modRoot, Action<string> log, GameCatalog? catalog = null)
    {
        _studio = studio; _modRoot = modRoot; _log = log; _catalog = catalog; _adjusted = _lead;
        Text = "Animate two together";
        var note = NewNote("The dancing couple in the Market plays it. They can wear any character’s model.");
        Side.Controls.AddRange([Headline, note, NewRule()]);
        foreach (var s in new[] { _lead, _partner }) Side.Controls.AddRange([NewHeading(s.Name), s.Look, s.Open, s.Clip]);
        Side.Controls.AddRange([_swap, NewHeading("When they do it"), _when, NewHeading("How they stand")]);
        foreach (var (words, box) in new[] { ("Further apart (cm)", _apart), ("To the side (cm)", _aside), ("Turn the woman (°)", _turn) })
        {
            var row = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 4), BackColor = Color.Transparent };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ColumnWidth - 110)); row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            box.AccessibleName = words;
            row.Controls.Add(new Label { Text = words, AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false }, 0, 0); row.Controls.Add(box, 1, 0);
            Side.Controls.Add(row);
            box.ValueChanged += (_, _) => Changed();
        }
        Side.Controls.Add(_notes);

        Frame.Stage.Controls.Add(_empty);
        Frame.Stage.Layout += (_, _) => _empty.Location = new Point((Frame.Stage.Width - _empty.Width) / 2, (Frame.Stage.Height - _empty.Height) / 2);
        var bar = new Panel { Dock = DockStyle.Fill, Tag = "card", Padding = new Padding(6, 4, 6, 4) };
        _adjust.Items.AddRange([Loc.T(_lead.Name), Loc.T(_partner.Name)]); _adjust.SelectedIndex = 0;
        bar.Controls.AddRange([_scrub, _pause, _adjust, _skeleton]);
        _playBar.Controls.Add(bar);
        Buttons.Controls.AddRange([SaveButton, CloseButton]);
        CloseButton.Click += (_, _) => Close();
        var close = new Button { Text = "Close", AutoSize = true, Tag = "primary" };
        close.Click += (_, _) => Close();
        DoneButtons.Controls.Add(close);
        Assemble(new RouteLine(_leadTile, _partnerTile, _whenTile, _intoTile), _playBar);
        Controls.Add(_boxHost); Controls.SetChildIndex(_boxHost, 1);   // right of the preview, over the play bar's end
        Finish();
        _scrub.BackColor = Theme.Surface;

        foreach (var s in new[] { _lead, _partner })
        {
            s.Open.Click += (_, _) => Browse(s);
            s.Look.Click += async (_, _) => await PickLook(s);
            s.Clip.SelectedIndexChanged += (_, _) => { if (!_filling) { SuggestPlacing(); Changed(); } };
        }
        _leadTile.Pressed += () => Browse(_lead); _partnerTile.Pressed += () => Browse(_partner);
        _intoTile.Pressed += () => { if (!_writing) ModPicker.Show(_intoTile, _studio, "Save the animation into which mod?", async mod => { _chosenMod = mod; Say(); await LoadLooks(); }); };
        _swap.Click += (_, _) => Trade();
        _skeleton.CheckedChanged += (_, _) => ShowBox();
        _adjust.SelectedIndexChanged += (_, _) => Adjust(_adjust.SelectedIndex == 1 ? _partner : _lead);
        _when.ItemCheck += (_, _) => { if (IsHandleCreated) BeginInvoke(Say); };
        SaveButton.Click += (_, _) => Save();
        _pause.Click += (_, _) => Play(!_timer.Enabled);
        _scrub.Scroll += (_, _) => { Play(false); _frame = _scrub.Value; Advance(0); };
        _timer.Tick += (_, _) => Advance(1);
        _settle.Tick += async (_, _) => { _settle.Stop(); await Make(); };
        Activated += (_, _) => Say();
        EnableDrop(this);
        FormClosed += (_, _) => { _timer.Dispose(); _settle.Dispose(); _making?.Cancel(); };
        Shown += async (_, _) => { MakeViewport(); await ReadCouple(); };
        Say();
    }

    void MakeViewport()
    {
        if (_vp != null) return;
        if (!GlSupport.EnsureProbed()) { _notes.Text = "3D preview unavailable: this PC's graphics driver has no OpenGL 3.3."; return; }
        try
        {
            _vp = new ModelViewport { Dock = DockStyle.Fill, Background = ViewportBackground.Vignette, Visible = false };
            Frame.Stage.Controls.Add(_vp);
            _vp.ClipState = () => (_lead.Built == null ? null : (int)_frame, !_timer.Enabled);
            _vp.JointGrabbed += (_, _) => Play(false);
            _vp.PlayToggleRequested += (_, _) => { if (_pause.Enabled) _pause.PerformClick(); };
            var vp = _vp;
            _box = new SkeletonBar(vp, new JointSaveHost { Clip = () => null, Mod = () => Mod?.Name, Save = _ => Task.CompletedTask, Say = t => Why.Text = t }) { SavedWithWindow = true };
            _boxHost.Controls.Add(_box);
            Theme.Apply(_boxHost);
            EnableDrop(Frame.Stage);
        }
        catch (Exception ex) { _vp = null; _notes.Text = "3D preview unavailable: " + ex.Message; }
    }

    /// The couple's models and the moments they dance, read off the window's thread.
    internal Task ReadCouple() => _couple is { IsCompleted: false } || _moments.Count > 0 ? _couple! : _couple = ReadCoupleNow();
    Task? _couple;

    async Task ReadCoupleNow()
    {
        try
        {
            var moments = await Task.Run(() => { _studio.EnsureExternalStrings(); return DuoImport.Moments(_studio); });
            await LoadLooks();
            if (IsDisposed) return;
            _moments = moments;
            foreach (var m in moments) _when.Items.Add(Loc.T(m.Name), true);
            _when.Height = _when.ItemHeight * moments.Count + 8;
            Say();
        }
        catch (Exception ex) { if (!IsDisposed) ShowProblem("The couple couldn’t be read from your game dump: " + ex.Message, "", ReadCouple); }
    }

    // ------------------------------------------------------------------ whose models they wear

    /// The models as chosen, or as the couple shows them in the mod the window saves into.
    async Task LoadLooks()
    {
        string? mod = Mod?.Root;
        bool changed = false;
        foreach (var s in new[] { _lead, _partner })
        {
            bool partner = s == _partner; var wears = s.Wears;
            var (path, model) = await Task.Run(() =>
            {
                string p = wears?.ModelPaths.First(x => x.EndsWith(".zs")) ?? DuoImport.ShownIn(_studio, partner, mod);
                return (p, p == s.Path ? s.Model! : AnimImporter.LoadModel(_studio, p));
            });
            if (IsDisposed) return;
            if (s.Path == path) continue;
            (s.Path, s.Model) = (path, model); changed = true;
            if (s != _adjusted) s.Edits = new();   // they were for the bones of the model before (the preview keeps the adjusted one's)
        }
        if (!changed) return;
        _texturesOf = null;
        SuggestPlacing(); Changed();
    }

    string? _texturesOf;
    readonly HashSet<(string Mod, bool Partner, string Path)> _dressed = [];   // done already by an earlier save of this window

    async Task PickLook(Side2 s)
    {
        if (_writing) return;
        if (_catalog == null && Workspace.GameFiles.Of(_studio.Config) is { } files)
        {
            string? zsDic = Containers.ZsDictionaries.DataPack(_studio.Config.DataRoot);
            Why.Text = Loc.T("Reading the characters…");
            try { _catalog = await Task.Run(() => { using var src = CatalogSource.For(files, zsDic); return GameCatalog.LoadOrBuild(src); }); }
            catch (Exception ex) { if (!IsDisposed) ShowProblem(ex.Message, "", null); return; }
            if (IsDisposed) return;
            Say();
        }
        if (_catalog == null) return;
        if (_pickerFlyout == null)
        {
            _picker = new CharacterPicker(ImportScreen.Characters(_catalog));
            _picker.Picked += async e => { if (_picking is { } to) { CloseFlyout(); await Wear(to, e); } };
            var own = new Button { Text = "The couple’s own model", Dock = DockStyle.Top, Height = 34, UseMnemonic = false };
            own.Click += async (_, _) => { if (_picking is { } to) { CloseFlyout(); await Wear(to, null); } };
            var body = new Panel(); _picker.Dock = DockStyle.Fill; body.Controls.Add(_picker); body.Controls.Add(own);
            _pickerFlyout = NewFlyout(body, new Size(Px(340), Px(380)));
            Theme.Apply(_pickerFlyout);
        }
        _picking = s; _picker!.Selected = s.Wears;
        OpenFlyout(_pickerFlyout, s.Look);
    }

    async Task Wear(Side2 s, CatalogEntry? who)
    {
        if (s.Wears == who || _writing) return;
        s.Wears = who; Say();
        try { await LoadLooks(); }
        catch (Exception ex) { if (!IsDisposed) ShowProblem(ex.Message, "", null); }
    }
    internal Task Wear(bool partner, CatalogEntry? who) => Wear(partner ? _partner : _lead, who);

    // ------------------------------------------------------------------ the files

    void Browse(Side2 s)
    {
        if (_writing) return;
        using var dlg = new OpenFileDialog { Title = Loc.T("Choose an animation"), Filter = $"Animations ({OotModStudio.Import.FileIdentification.AnimationPatterns})|{OotModStudio.Import.FileIdentification.AnimationPatterns}|All files|*.*" };
        if (dlg.ShowDialog(this) == DialogResult.OK) _ = Open(s == _partner ? null : dlg.FileName, s == _partner ? dlg.FileName : null);
    }

    static string[] Dropped(DragEventArgs e) => e.Data?.GetData(DataFormats.FileDrop) is string[] f ? [.. f.Where(x => File.Exists(x) && OotModStudio.Import.FileIdentification.IsAnimationFile(x))] : [];

    void EnableDrop(Control c)
    {
        foreach (Control k in c.Controls) EnableDrop(k);
        try { c.AllowDrop = true; } catch (InvalidOperationException) { return; }
        c.DragEnter += (_, e) => e.Effect = Dropped(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        c.DragDrop += (_, e) =>
        {
            var f = Dropped(e);
            if (f.Length > 1) _ = Open(f[0], f[1]);
            else if (f.Length == 1) _ = _lead.File.Length > 0 && _partner.File.Length == 0 ? Open(null, f[0]) : Open(f[0], null);
        };
    }

    /// Opens a file for one of the two or both; a file with two characters in it fills both.
    internal async Task Open(string? lead, string? partner)
    {
        if (_reading || _writing) return;
        _reading = true; HideProblem(); Saved.Visible = false; Say();
        try
        {
            await ReadCouple();
            if (_lead.Model is not { } like) return;
            var read = new Dictionary<string, IReadOnlyList<SourceSkeleton>>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in new[] { lead, partner }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                read[f] = await Task.Run(() => DuoImport.Figures(SourceAnimationReader.Load(f), like));
            if (IsDisposed) return;
            if (lead != null && partner == null && read[lead].Count > 1) partner = lead;
            else if (partner != null && lead == null && read[partner].Count > 1) lead = partner;
            if (lead != null) Fill(_lead, lead, read[lead], 0);
            if (partner != null) Fill(_partner, partner, read[partner], partner == lead ? 1 : 0);
            SuggestPlacing();
            Changed();
        }
        catch (Exception ex) { if (!IsDisposed) ShowProblem(ex.Message, "", null); }
        finally { _reading = false; if (!IsDisposed) Say(); }
    }

    void Fill(Side2 s, string file, IReadOnlyList<SourceSkeleton> figures, int figure)
    {
        s.File = file; s.Figures = figures;
        FillClips(s, figure);
    }

    void FillClips(Side2 s, int figure)
    {
        _filling = true;
        s.Clip.Items.Clear();
        for (int i = 0; i < s.Figures.Count; i++)
            foreach (var c in s.Figures[i].Clips)
                s.Clip.Items.Add(new Choice(i, s.Figures[i], c, (s.Figures.Count > 1 ? $"{Loc.T("Character")} {i + 1} · " : "") + $"{c.Name} ({c.Seconds:0.0} s)"));
        s.Clip.SelectedItem = s.Clip.Items.Cast<Choice>().FirstOrDefault(c => c.Figure == figure) ?? s.Clip.Items.Cast<Choice>().FirstOrDefault();
        s.Clip.Visible = s.Clip.Items.Count > 1;
        s.Open.Text = Path.GetFileName(s.File);
        _filling = false;
        if (s.Clip.Items.Count == 0) ShowProblem($"{Path.GetFileName(s.File)} has no animations.", "", null);
    }

    /// The man's file becomes the woman's and the other way round.
    void Trade()
    {
        if (_writing || _reading) return;
        var (a, b) = (_lead.Picked, _partner.Picked);
        (_lead.File, _partner.File) = (_partner.File, _lead.File);
        (_lead.Figures, _partner.Figures) = (_partner.Figures, _lead.Figures);
        void Back(Side2 s, (SourceSkeleton Skeleton, SourceClip Clip, DuoSide Side)? was)
        {
            if (s.File.Length == 0) { s.Clip.Items.Clear(); s.Clip.Visible = false; s.Open.Text = Loc.T("Open a file…"); return; }
            FillClips(s, was?.Side.Figure ?? 0);
            _filling = true;
            if (was is { } w) s.Clip.SelectedItem = s.Clip.Items.Cast<Choice>().FirstOrDefault(c => c.Skeleton == w.Skeleton && c.Clip == w.Clip) ?? s.Clip.SelectedItem;
            _filling = false;
        }
        Back(_lead, b); Back(_partner, a);
        Changed();
    }

    /// Two files made one by one have both characters on the same spot: the woman is put in front of the man, facing him.
    void SuggestPlacing()
    {
        if (_lead.Picked is not { } a || _partner.Picked is not { } b || _lead.Model is not { } man || _partner.Model is not { } woman) return;
        bool same = DuoImport.OnOneSpot(a.Skeleton, a.Clip, b.Skeleton, b.Clip, man, woman);
        _filling = true;
        (_apart.Value, _aside.Value, _turn.Value) = same ? (80, 0, 180) : (0, 0, 0);
        _filling = false;
    }

    // ------------------------------------------------------------------ the preview

    void Changed() { if (_filling) return; _plan = null; _settle.Stop(); _settle.Start(); Say(); }

    /// Both clips made and shown together.
    internal async Task Make()
    {
        _making?.Cancel();
        if (_lead.Picked is not { } a || _partner.Picked is not { } b || _lead.Model is not { } man || _partner.Model is not { } woman || _moments.Count == 0) return;
        var stop = _making = new CancellationTokenSource();
        var placing = new DuoPlacing((float)_apart.Value / 100, (float)_aside.Value / 100, (float)_turn.Value);
        var moment = _moments[0];
        try
        {
            var plan = DuoImport.Of(a, b, man, woman, placing);
            var both = await Task.WhenAll(Task.Run(() => DuoImport.Build(_studio, plan, moment, false, null, stop.Token, _lead.Path)), Task.Run(() => DuoImport.Build(_studio, plan, moment, true, null, stop.Token, _partner.Path)));
            if (IsDisposed || stop.IsCancellationRequested) return;
            HideProblem();
            _plan = plan;
            _notes.Text = string.Join("\r\n", plan.Notes);
            Show(both[0], both[1]);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!IsDisposed && !stop.IsCancellationRequested) ShowProblem(ex.Message, "", Make); }
        if (!IsDisposed) Say();
    }

    void Show(AnimImportResult man, AnimImportResult woman)
    {
        foreach (var (s, r) in new[] { (_lead, man), (_partner, woman) }) { s.Built = r; s.Binding = ClipBinding.Same(r.Loaded, r.Target); s.Pose = Pose.Bind(r.Target); }
        _empty.Visible = false;
        _playBar.Visible = _pause.Enabled = _scrub.Enabled = true;
        _scrub.Maximum = man.Loaded.FrameCount;
        _frame = Math.Min(_frame, man.Loaded.FrameCount);
        if (_vp != null)
        {
            // a model imported into the mod brings pictures of its own
            string of = (_lead.Wears == null && File.Exists(_lead.Path) || _partner.Wears == null && File.Exists(_partner.Path)) && Mod is { } m ? m.Root : "";
            if (_texturesOf != of) { _vp.Textures = of.Length > 0 ? ShownModel.Textures(_studio, of) : MainForm.GameTextureLibrary(_studio); _texturesOf = of; }
            PutModels();
            Frame.DrawsOval = false; _vp.Visible = true; MainForm.StyleViewport(_vp);
        }
        Advance(0);
        if (_vp != null && !_framed) { _framed = true; _vp.FrameModel(); _vp.Camera.Distance *= 1.25f; }
        if (_pause.Text != "Play") _timer.Start();
    }

    /// The one being adjusted is the preview's model (its joints can be grabbed); the other stands beside it.
    void PutModels()
    {
        if (_vp == null || _lead.Built == null) return;
        var other = _adjusted == _lead ? _partner : _lead;
        var c = _vp.Camera; var view = (c.Yaw, c.Pitch, c.Distance, c.Target);
        _vp.EditsFor = _adjusted == _lead ? "man:" : "woman:";
        PreviewScene.Put(_vp, _adjusted.Built!.Target);
        if (_framed) (c.Yaw, c.Pitch, c.Distance, c.Target) = view;
        _adjusted.Edits = _vp.JointEdits; _adjusted.Shown = null;
        _adjusted.Edits.UseClip(DuoImport.EditsClip, _lead.Built.Loaded.FrameCount);
        _vp.BoundModels.Clear();
        _vp.BoundModels.Add(other.Shown = new BoundModel { Model = other.Built!.Target });
    }

    /// Whose joints the skeleton box and the preview's handles change.
    internal void Adjust(bool partner) => _adjust.SelectedIndex = partner ? 1 : 0;
    void Adjust(Side2 s)
    {
        if (_adjusted == s) return;
        _adjusted = s;
        PutModels(); Advance(0); _box?.Sync();
    }

    internal void ShowSkeleton(bool on) { _skeleton.Checked = on; ShowBox(); }
    void ShowBox()
    {
        if (_vp == null || _box == null) return;
        bool on = _skeleton.Checked;
        _vp.ShowSkeleton = on; _adjust.Visible = on;
        _box.Sync();
        var full = _box.FitIn(Px(200));
        _box.Location = new Point(0, _boxHost.Padding.Top); _box.Size = full;
        _boxHost.Width = full.Width + _boxHost.Padding.Right + SystemInformation.VerticalScrollBarWidth;
        _boxHost.Visible = on;
    }

    void Play(bool on) { _timer.Enabled = on; _pause.Text = on ? "Pause" : "Play"; }

    void Advance(float by)
    {
        if (_lead.Built is not { } man) return;
        _frame += by;
        if (_frame > man.Loaded.FrameCount) _frame = 0;
        foreach (var s in new[] { _lead, _partner }) { s.Binding!.ResetUnbound(s.Pose!); s.Built!.Loaded.Sample(_frame, s.Pose!, s.Binding); }
        foreach (var s in new[] { _lead, _partner }) if (s.Shown is { } p) p.Posed = BoneBind.Skin(p.Model, s.Edits.Apply(p.Model, s.Pose!, (int)_frame));
        _vp?.SetPose(_adjusted.Pose!);
        _scrub.Value = Math.Clamp((int)_frame, 0, _scrub.Maximum);
    }

    // ------------------------------------------------------------------ saving

    ModTarget? Mod => _chosenMod ?? WorkingModWrite.Of(_modRoot);

    List<DuoMoment> Chosen => [.. _when.CheckedIndices.Cast<int>().Select(i => _moments[i])];

    void Say()
    {
        void Tile(RouteTile t, Side2 s) { t.Value = s.File.Length > 0 ? Path.GetFileName(s.File) : "Choose a file"; t.Note = s.Picked is { } p ? $"{p.Clip.Name} · {p.Clip.Seconds:0.0} s" : ""; t.Current = s.File.Length == 0; }
        Tile(_leadTile, _lead); Tile(_partnerTile, _partner);
        foreach (var s in new[] { _lead, _partner }) s.Look.Text = s.Wears?.DisplayName ?? "The couple’s own model";
        int n = _when.CheckedItems.Count;
        _whenTile.Value = n == 0 ? "Never" : n == _when.Items.Count ? "Always" : string.Join(", ", _when.CheckedItems.Cast<string>());
        _intoTile.Value = Mod?.Name ?? "Choose a mod";
        string why = _writing ? "Saving…" : _reading ? "Reading the file…" : _lead.Picked == null || _partner.Picked == null ? "Choose an animation for both." : n == 0 ? "Choose when they do it." : _plan == null ? "Making the preview…" : "";
        SaveButton.Enabled = why.Length == 0;
        SaveButton.Text = Mod is { } m ? $"Save to {m.Name}" : "Save to…";
        Why.Text = Loc.T(why);
        _swap.Enabled = _lead.File.Length + _partner.File.Length > 0;
        ShowHeadline(why.Length == 0 ? "Ready to save" : "An animation for two", why.Length == 0 ? "good" : "");
    }

    void Save()
    {
        if (_plan == null || _writing) return;
        if (Mod is { } mod) { _ = SaveInto(mod); return; }
        ModPicker.Show(SaveButton, _studio, "Save the animation into which mod?", async m => { _chosenMod = m; await SaveInto(m); });
    }

    internal async Task SaveInto(ModTarget mod)
    {
        if (_plan is not { } plan || _writing || Chosen is not { Count: > 0 } moments) return;
        _writing = true; HideProblem(); Saved.Visible = false; SideBox.Enabled = false; Say();
        try
        {
            var said = new Progress<(double At, string What)>(x => { if (!IsDisposed && _writing) Why.Text = $"{Loc.T("Saving…")} {x.At:P0}"; });
            var dress = new[] { _lead, _partner }.Where(s => s.Wears != null).Select(s => (Partner: s == _partner, Who: s.Wears!, s.Path)).ToList();
            var by = new[] { _lead, _partner }.Select(s => (s.Edits.Copy(), s.Built!.Target)).ToArray();
            var files = await WorkingModWrite.InSessionAsync(_studio, mod, "the animation of two characters", _ => Task.Run(() =>
            {
                foreach (var d in dress)
                    if (_dressed.Add((mod.Root, d.Partner, d.Path))) { _dressed.RemoveWhere(x => x.Mod == mod.Root && x.Partner == d.Partner && x.Path != d.Path); DuoImport.Dress(_studio, d.Partner, d.Who, d.Path, mod, said); }
                return DuoImport.Write(_studio, plan, moments, mod, said, partner => by[partner ? 1 : 0]);
            }));
            _log($"Wrote the animation of two characters into {mod.Name}: {string.Join(", ", files)}");
            int kept = Keep == null ? 0 : await Keep([.. new[] { false, true }.Select(p => DuoImport.Move(_studio, plan, moments[0], p, mod))]);
            if (kept > 0) files.Add(Loc.T(AnimImportForm.Kept));
            if (!IsDisposed) ShowDone($"Saved into {mod.Name}", "The dancing couple in the Market now does this. Install the mod to see it in game.", files);
            foreach (var f in files.Where(File.Exists)) Wrote?.Invoke(f, "Model/" + Path.GetFileName(f), mod);
        }
        catch (Exception ex)
        {
            _log("Couldn't save the animation: " + ex.Message);
            if (!IsDisposed) ShowProblem($"Saving to {mod.Name} failed: {ex.Message}", "", () => SaveInto(mod));
        }
        finally { _writing = false; if (!IsDisposed) { SideBox.Enabled = true; Say(); } }
    }

    internal bool Ready => SaveButton.Enabled;
    internal (string Man, string Woman) Files => (_lead.File, _partner.File);
    internal (decimal Apart, decimal Aside, decimal Turn) Placing => (_apart.Value, _aside.Value, _turn.Value);
    internal ModelViewport? View => _vp;
    /// Whether each of the two has bones that move.
    internal IEnumerable<(bool Moves, string Who)> Moving => new[] { _lead, _partner }.Select(s => (s.Picked is { } p && p.Clip.Animated.Count > 10 && p.Clip.Local[0].Zip(p.Clip.Local[^1]).Any(x => x.First != x.Second), s.Name + " doesn't move"));
    /// Where a bone of the man or the woman is at a frame of what plays, before joint edits (tests).
    internal System.Numerics.Vector3 BoneAt(bool partner, string bone, float frame)
    {
        var s = partner ? _partner : _lead; var on = s.Built!.Target;
        var pose = Pose.Bind(on); s.Binding!.ResetUnbound(pose); s.Built.Loaded.Sample(frame, pose, s.Binding);
        return on.World(pose)[on.Bone(bone)].Translation;
    }
    internal void ShowFrame(int frame) { Play(false); _frame = frame; Advance(0); }
}
