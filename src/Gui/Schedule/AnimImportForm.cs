using OotModStudio.Catalog;
using OotModStudio.Import.Anim;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui.Schedule;

/// "Import animation": an animation from another game or tool (FBX, GLB/glTF, DAE, .blend, HKX) or from another
/// game character, put on a character. Across the top: the animation, the character, what it plays instead of, the mod.
/// The column asks for one of them at a time, beside the preview, and then shows the options; a tile goes back to its
/// question.
/// The preview is made again by itself after every change; Save writes what it shows into the mod's copy of the
/// character's animation set.
public sealed partial class AnimImportForm : ImportWindow
{
    readonly Studio _studio;
    readonly Func<string?> _modRoot;
    readonly Action<string> _log;

    // what the window asks for
    string _source = "", _target = "";
    string? _skeleton, _sourceModel;
    /// What becomes of the animation. Until the user says, the preview works and Save waits: a new animation that
    /// nothing plays is never what someone gets by accident.
    internal enum Use { Unset, Replace, New }
    Use _use = Use.Unset;
    string _replace = "";
    ModTarget? _chosenMod;

    // across the top
    readonly RouteTile _fileTile = new("Your animation"), _whoTile = new("Character"), _playsTile = new("Plays instead of"), _intoTile = new("Saves into");

    // the column's questions, one at a time
    internal enum Step { Start, Game, Who, Move, Options }
    Step? _open;   // one the user went back to; null: the first that has no answer yet
    readonly Panel _stepBox = new() { Dock = DockStyle.Fill, Tag = "card", Padding = new Padding(14, 10, 14, 12) };
    readonly Label _stepTitle = new() { Dock = DockStyle.Top, AutoSize = false, Height = 28, UseMnemonic = false, Font = Theme.UiFont(12f, FontStyle.Bold) };
    readonly Label _stepHint = new() { Dock = DockStyle.Top, AutoSize = false, Height = 28, UseMnemonic = false, Tag = "muted" };
    readonly Button _stepBack = new() { Text = "Back", Dock = DockStyle.Bottom, Height = 34 };
    readonly Panel _whoHost = new() { Dock = DockStyle.Fill }, _playsHost = new() { Dock = DockStyle.Fill }, _gameHost = new() { Dock = DockStyle.Fill };
    readonly FlowLayoutPanel _startHost = NewColumn();
    readonly Button _openFile = new() { Text = "Open a file…", Size = new Size(320, 44), Tag = "primary", Margin = new Padding(0, 4, 0, 8) };
    readonly Button _fromGame = new() { Text = "Take one from a game character…", Size = new Size(320, 44), Margin = new Padding(0, 0, 0, 8), UseMnemonic = false };
    readonly Button _duo = new() { Text = "Animate two together…", Size = new Size(320, 44), Margin = new Padding(0, 0, 0, 8), UseMnemonic = false };
    readonly ClipPicker _plays = new() { Dock = DockStyle.Fill, Grouped = true }, _gameClips = new() { Dock = DockStyle.Fill };
    readonly Panel _gameWho = new() { Dock = DockStyle.Top, Height = 230, Padding = new Padding(0, 0, 0, 10) };
    CharacterPicker? _whoPick, _gamePick;
    readonly Button _asNew = new() { Text = "Add it as a new animation instead", AutoSize = false, Height = 38, Dock = DockStyle.Bottom, UseMnemonic = false };
    GameCatalog? _catalog;

    // the column
    readonly FlowLayoutPanel _look = NewColumn(), _several = NewColumn(), _named = NewColumn(), _hkx = NewColumn(), _did = NewColumn();
    readonly ComboBox _clip = new() { Width = 310, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Animation in the file" };
    readonly TextBox _newName = new() { Width = 310, AccessibleName = "Name of the new animation" };
    readonly ToggleField _loop = new("Repeat", true), _inPlace = new("Stay on the spot", false), _matchRest = new("Fix twisted arms and legs", false);
    readonly ComboBox _archive = new() { Width = 310, DropDownStyle = ComboBoxStyle.DropDownList, FormattingEnabled = true, AccessibleName = "Animation set" };
    readonly Label _skeletonNote = NewNote();
    readonly Button _browseSkeleton = new() { Text = "Choose its skeleton…", AutoSize = true };
    readonly Button _convertHkx = new() { Text = "Convert an .hkx animation…", AutoSize = true };
    readonly TextBox _notes = new() { Multiline = true, ReadOnly = true, WordWrap = true, Width = 310, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 8.5f) };

    // the preview
    readonly Button _pause = new() { Text = "Pause", AutoSize = true, Enabled = false, Dock = DockStyle.Left };
    readonly TrackBar _scrub = new() { Dock = DockStyle.Fill, TickStyle = TickStyle.None, AccessibleName = "Frame", Enabled = false };
    readonly Label _at = new() { Dock = DockStyle.Right, Width = 90, TextAlign = ContentAlignment.MiddleCenter, Tag = "muted" };
    readonly FlowLayoutPanel _empty = NewColumn();
    readonly Panel _playBar = new() { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(22, 4, 22, 8), Visible = false };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 }, _settle = new() { Interval = 350 };
    ModelViewport? _vp;

    AnimImportResult? _result;
    /// The set the result was built for: it is written there.
    string? _builtArchive;
    /// The request the result was built from: Save is on only while the window still asks for it (RefreshWrite), and it
    /// is built again on the chosen mod's copy of the set when needed.
    AnimImportRequest? _builtRequest;
    AnimImportRequest? _failed;   // the request that couldn't be built: not tried again by itself
    bool _writing, _building, _filling, _reading, _saved;
    bool _still;                  // a picture is taken: nothing is made or read by itself
    int _readNo;
    ClipBinding? _binding;
    Pose? _pose;
    float _frame;

    /// The game animation the window was opened to replace ("Swap animation… › From a file…"): the set and the
    /// animation are chosen, with its own loop setting.
    public sealed record ReplacePreset(string Archive, string Clip, bool Loop);

    /// A set was written into a mod: the file, the set (romfs path) and the mod.
    public event Action<string, string, ModTarget>? Wrote;

    /// Puts what was imported into the Schedules tab's storage; answers how many nodes were made.
    public Func<IReadOnlyList<OotModStudio.Schedule.ImportedMove>, Task<int>>? Keep { get; set; }
    /// The done message's sentence about it.
    internal const string Kept = "It is also in the Schedules tab’s storage: drag it onto a day.";

    /// <param name="initialFile">An animation (.fbx/.glb/.gltf/.dae/.blend/.hkx) to open right away (a skeleton-only .hkx
    /// is kept for the .hkx animation opened next).</param>
    /// <param name="replace">Open set to replace this animation of the character (see <see cref="ReplacePreset"/>).</param>
    /// <param name="catalog">The characters and their animations; null: read from the app's kept list when the window shows.</param>
    public AnimImportForm(Studio studio, Func<string?> modRoot, Action<string> log, string? targetModel = null, string? initialFile = null, ReplacePreset? replace = null, GameCatalog? catalog = null)
    {
        _studio = studio; _modRoot = modRoot; _log = log;
        Text = replace != null ? $"Import animation: replace {replace.Clip}" : "Import animation";

        // ---- the column's questions
        _startHost.Dock = DockStyle.Fill;
        _startHost.Controls.AddRange([_openFile, _fromGame, NewHeading("Two characters"), _duo, NewHeading("Other tools"), _convertHkx]);
        _playsHost.Controls.AddRange([_plays, _asNew]);
        _gameHost.Controls.AddRange([_gameClips, _gameWho]);
        _stepBox.Controls.AddRange([_startHost, _gameHost, _whoHost, _playsHost, _stepBack, _stepHint, _stepTitle]);
        SideBox.Controls.Add(_stepBox);

        // ---- the options, once they are answered
        _several.Controls.AddRange([NewHeading("Animation in the file"), _clip]);
        _named.Controls.AddRange([NewHeading("Name of the new animation"), _newName, NewHeading("Animation set for a new animation"), _archive]);
        _hkx.Controls.AddRange([NewHeading("Its skeleton"), _skeletonNote, _browseSkeleton]);
        _did.Controls.Add(_notes);
        Side.Controls.AddRange([Headline, _look, NewRule(), _several, _named, NewHeading("Options")]);
        void Option(ToggleField t, string words)
        {
            t.BackColor = Color.Transparent;
            var note = NewNote(words); note.Margin = new Padding(2, 0, 0, 8);
            Side.Controls.Add(t); Side.Controls.Add(note);
        }
        Option(_loop, "It starts again when it ends, as walking and standing do.");
        Option(_inPlace, "For a walk or run made moving forward: the game moves the character itself.");
        Option(_matchRest, "Turn it on when limbs point the wrong way in the preview.");
        Side.Controls.AddRange([_hkx, new SideSection("What the app did", _did)]);
        _several.Visible = _named.Visible = _hkx.Visible = false;

        // ---- the preview, with how to start while there is no animation yet
        _empty.Controls.AddRange([new Label { Text = "Import or Drag animation file here", AutoSize = true, Font = Theme.UiFont(15f, FontStyle.Bold), Anchor = AnchorStyles.None }]);
        Frame.Stage.Controls.Add(_empty);
        Frame.Stage.Layout += (_, _) => _empty.Location = new Point((Frame.Stage.Width - _empty.Width) / 2, (Frame.Stage.Height - _empty.Height) / 2);
        var bar = new Panel { Dock = DockStyle.Fill, Tag = "card", Padding = new Padding(6, 4, 6, 4) };
        bar.Controls.AddRange([_scrub, _at, _pause]);
        _playBar.Controls.Add(bar);

        Buttons.Controls.AddRange([SaveButton, CloseButton]);
        CloseButton.Click += (_, _) => Close();   // shown beside the main window, not over it
        var close = new Button { Text = "Close", AutoSize = true, Tag = "primary" };
        var another = new Button { Text = "Import another", AutoSize = true };
        close.Click += (_, _) => Close(); another.Click += (_, _) => { Saved.Visible = false; GoTo(Step.Start); };
        DoneButtons.Controls.AddRange([close, another]);
        Assemble(new RouteLine(_fileTile, _whoTile, _playsTile, _intoTile), _playBar);

        // ---- what starts as asked
        if (targetModel != null) { _target = targetModel; FillArchives(); }
        if (replace != null)
        {
            // the animation's set may be one the character shares (not found by its name): it is offered too
            if (!_archive.Items.Contains(replace.Archive)) _archive.Items.Add(replace.Archive);
            _archive.SelectedItem = replace.Archive;
            _use = Use.Replace; _replace = replace.Clip;
            _loop.Checked = replace.Loop;
        }
        Hook();
        if (catalog != null) UseCatalog(catalog);
        Finish();
        _scrub.BackColor = Theme.Surface;   // a slider can't be see-through
        RefreshWrite();
        EnableDrop(this);
        Shown += async (_, _) => { MakeViewport(); if (initialFile != null) DropFiles([initialFile]); await ReadCatalog(); };
    }

    void Hook()
    {
        // a tile opens its question again, and closes it
        void Goes(RouteTile tile, Func<Step> to) => tile.Pressed += () => { if (!_writing) GoTo(Now == to() ? null : to()); };
        Goes(_fileTile, () => Step.Start);
        Goes(_whoTile, () => Step.Who);
        Goes(_playsTile, () => _target.Length > 0 ? Step.Move : Step.Who);
        _openFile.Click += (_, _) => Browse();
        _fromGame.Click += (_, _) => GoTo(Step.Game);
        _duo.Click += (_, _) =>
        {
            var duo = new DuoImportForm(_studio, _modRoot, _log, _catalog);
            duo.Wrote += (f, set, mod) => Wrote?.Invoke(f, set, mod);
            duo.Keep = Keep;
            duo.Show(Owner ?? this);
            Close();
        };
        _stepBack.Click += (_, _) => GoTo(_open == Step.Game ? Step.Start : null);
        _intoTile.Pressed += () => { if (!_writing) ModPicker.Show(_intoTile, _studio, "Save the animation into which mod?", mod => { _chosenMod = mod; Changed(); }); };
        _plays.Picked += r => { _open = null; SetReplace(r.Archive.Path, r.Clip.Name, r.Clip.Loop); };
        _asNew.Click += (_, _) => { _open = null; SetNew(); };
        _gameClips.Picked += r =>
        {
            if (_gamePick?.Selected is { } from) { _open = null; _readNo++; _reading = false; SetSource(r.Archive.Path, r.Clip.Name, from.ModelPaths.First(p => p.EndsWith(".zs"))); }
        };
        _clip.SelectedIndexChanged += (_, _) => { if (!_filling) { Suggest(); Changed(); } };
        _newName.TextChanged += (_, _) => Changed();
        _archive.Format += (_, e) => { if (e.ListItem is string s) e.Value = CatalogRules.ShortArchive(Path.GetFileName(s).Split('.')[0]).Replace('_', ' '); };
        _archive.SelectedIndexChanged += (_, _) => { if (!_filling) Changed(); };
        foreach (var t in new[] { _loop, _inPlace, _matchRest }) t.CheckedChanged += (_, _) => Changed();
        _browseSkeleton.Click += (_, _) => ChooseSkeleton();
        _convertHkx.Click += async (_, _) => await ConvertHkxAsync();
        SaveButton.Click += (_, _) => WriteMod();
        _pause.Click += (_, _) =>
        {
            if (_timer.Enabled) _timer.Stop();
            else { if (_result is { } r && _frame >= r.Loaded.FrameCount) _frame = 0; _timer.Start(); }
            ShowPlaying();
        };
        _timer.Tick += (_, _) => Advance(1);
        _scrub.Scroll += (_, _) => { _timer.Stop(); ShowPlaying(); _frame = _scrub.Value; Advance(0); };
        _settle.Tick += async (_, _) => { _settle.Stop(); await BuildAsync(); };
        Activated += (_, _) => RefreshWrite();   // another mod may have been chosen in the main window
        AllowDrop = true;
        DragEnter += (_, e) => e.Effect = DroppedFiles(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) => DropFiles(DroppedFiles(e));
        FormClosed += (_, _) => { _timer.Dispose(); _settle.Dispose(); };
    }

    void MakeViewport()
    {
        if (_vp != null) return;
        if (!GlSupport.EnsureProbed()) { Notes("3D preview unavailable: this PC's graphics driver has no OpenGL 3.3."); return; }
        try
        {
            _vp = new ModelViewport { Dock = DockStyle.Fill, Background = ViewportBackground.Vignette, Visible = false, FollowTravel = true };
            Frame.Stage.Controls.Add(_vp);
            EnableDrop(Frame.Stage);
            _vp.PlayToggleRequested += (_, _) => { if (_pause.Enabled) _pause.PerformClick(); };
        }
        catch (Exception ex) { _vp = null; Notes("3D preview unavailable: " + ex.Message); }
    }

    // ------------------------------------------------------------------ the column's questions

    /// What the column shows: the question the user went back to, else the first without an answer, else the options.
    internal Step Now => _open ?? (_source.Length == 0 ? Step.Start : _target.Length == 0 ? Step.Who : _use == Use.Unset ? Step.Move : Step.Options);

    /// Opens a question (null: back to where the window was), ready to type in its search box.
    internal void GoTo(Step? step)
    {
        _open = step;
        ShowStep();
        if (!Visible) return;
        Control? host = Now switch { Step.Who => _whoHost, Step.Move => _playsHost, Step.Game => _gameWho, _ => null };
        if (host != null) SelectNextControl(host, true, true, true, false);
    }

    void ShowStep()
    {
        var now = Now;
        (_stepTitle.Text, _stepHint.Text) = now switch
        {
            Step.Start => ("Start with an animation", "Open a file, or drop it on the preview."),
            Step.Game => ("Take one from the game", "Choose a character, then one of its animations."),
            Step.Who => ("Choose who moves like this", _catalog == null ? "Reading the characters…" : ""),
            Step.Move => ("Choose what it replaces", "It plays wherever the game uses this one."),
            _ => ("", ""),
        };
        _stepHint.Visible = _stepHint.Text.Length > 0;
        _startHost.Visible = now == Step.Start; _gameHost.Visible = now == Step.Game; _whoHost.Visible = now == Step.Who; _playsHost.Visible = now == Step.Move;
        _stepBack.Visible = _open != null;
        _fromGame.Enabled = _catalog != null;
        _stepBox.Visible = now != Step.Options; Side.Visible = now == Step.Options;
        _fileTile.Current = now is Step.Start or Step.Game; _whoTile.Current = now == Step.Who; _playsTile.Current = now == Step.Move;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && _open != null) { GoTo(null); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ------------------------------------------------------------------ the characters and their animations

    /// The list the main window keeps, read in the background when the opener has none to give.
    async Task ReadCatalog()
    {
        if (_catalog != null || _still || Workspace.GameFiles.Of(_studio.Config) is not { } files) return;
        string? zsDic = Containers.ZsDictionaries.DataPack(_studio.Config.DataRoot);
        _whoTile.Note = "Reading the characters…";
        try
        {
            var read = await Task.Run(() => { using var src = CatalogSource.For(files, zsDic); return GameCatalog.LoadOrBuild(src); });
            if (!IsDisposed) { UseCatalog(read); RefreshWrite(); }
        }
        catch (Exception ex) { if (!IsDisposed) { _whoTile.Note = "Couldn't read the characters"; Notes(ex.Message); } }
    }

    internal void UseCatalog(GameCatalog catalog)
    {
        if (_catalog != null) return;
        _catalog = catalog;
        var all = ImportScreen.Characters(catalog);
        _whoPick = new CharacterPicker(all) { Dock = DockStyle.Fill, Selected = EntryOf(_target) };
        _whoPick.Picked += e => { _open = null; SetCharacter(e.ModelPaths.First(p => p.EndsWith(".zs"))); };
        _gamePick = new CharacterPicker(all) { Dock = DockStyle.Fill };
        _gamePick.Picked += e => _gameClips.Show(ClipsOf(e));
        _whoHost.Controls.Add(_whoPick); _gameWho.Controls.Add(_gamePick);
        Theme.Apply(_whoHost); Theme.Apply(_gameWho);
        FillPlays();
    }

    CatalogEntry? EntryOf(string model) => model.Length == 0 ? null : _catalog?.Entries.FirstOrDefault(e => e.ModelPaths.Contains(model, StringComparer.OrdinalIgnoreCase));
    string WhoName => EntryOf(_target)?.DisplayName ?? (_target.Length > 0 ? Path.GetFileName(_target).Split('.')[0].Replace('_', ' ') : "");

    /// The character's animations: the everyday moves first, its cutscenes last.
    IEnumerable<ClipRef> ClipsOf(CatalogEntry e, IEnumerable<string>? alsoSets = null)
    {
        var sets = _catalog!.ArchivesFor(e, includeCompatible: false).ToList();
        foreach (var path in alsoSets ?? [])
            if (_catalog.Archives.FirstOrDefault(a => a.Path == path) is { } a && !sets.Contains(a)) sets.Add(a);
        return sets.SelectMany(a => a.Clips.Select(c => new ClipRef(a, c)))
            .OrderBy(r => r.Archive.Name.StartsWith("Dm_", StringComparison.Ordinal)).ThenBy(r => ClipWords.Rank(r.Clip.Name)).ThenBy(r => r.Clip.Name.Length).ThenBy(r => r.Clip.Name, StringComparer.OrdinalIgnoreCase);
    }

    void FillPlays() { if (EntryOf(_target) is { } e) _plays.Show(ClipsOf(e, _archive.Items.Cast<string>())); else _plays.Show([]); SuggestMoves(); }
    /// A running animation most likely replaces a running one: those are listed first.
    void SuggestMoves() { if (_use == Use.Unset) _plays.Group = ClipWords.Says(_clip.Text) ?? ClipWords.Says(Path.GetFileNameWithoutExtension(_source)); }

    void FillArchives()
    {
        _filling = true;
        _archive.Items.Clear();
        if (_target.Length > 0) try { _archive.Items.AddRange(AnimImporter.ArchivesFor(_studio, _target).Cast<object>().ToArray()); } catch { }
        if (_archive.Items.Count > 0) _archive.SelectedIndex = _archive.Items.Count > 1 ? 1 : 0;
        _filling = false;
    }

    // ------------------------------------------------------------------ what the user chooses (each makes the preview again)

    /// The character it goes on. What it replaced belonged to the one before.
    internal void SetCharacter(string model)
    {
        if (model == _target) return;
        _target = model;
        if (_use == Use.Replace) { _use = Use.Unset; _replace = ""; }
        FillArchives(); FillPlays();
        Changed();
    }

    internal void SetReplace(string set, string clip, bool loop)
    {
        _filling = true;
        if (!_archive.Items.Contains(set)) _archive.Items.Add(set);
        _archive.SelectedItem = set;
        _loop.Checked = loop;   // as the one it takes the place of
        _filling = false;
        _use = Use.Replace; _replace = clip;
        Changed();
    }

    internal void SetNew(string? name = null) { _use = Use.New; if (name != null) _newName.Text = name; else Suggest(); Changed(); }

    /// An animation file, or a game set with the model it was made for.
    internal void SetSource(string source, string? clip = null, string? model = null)
    {
        _source = source.Trim(); _sourceModel = model;
        _filling = true;
        _clip.Items.Clear();
        if (clip != null) { _clip.Items.Add(clip); _clip.SelectedIndex = 0; }
        _filling = false;
        Suggest();
        Changed();
    }

    /// A new animation is called as the one in the file, until the user names it.
    string _suggested = "";
    void Suggest()
    {
        SuggestMoves();
        if (_newName.Text.Length > 0 && _newName.Text != _suggested) return;
        _newName.Text = _suggested = _clip.Text.Length > 0 ? AnimImporter.Sanitize(_clip.Text) : "";
    }

    /// Anything the preview is made from changed: it is made again in a moment.
    void Changed()
    {
        _saved = false;
        if (!_building) HideProblem();
        RefreshWrite();
        _settle.Stop();
        if (IsHandleCreated && Visible && !_still && !_reading && CanPreview) _settle.Start();
    }

    bool CanPreview => _source.Length > 0 && _target.Length > 0 && _archive.SelectedItem is string;

    void Browse()
    {
        using var dlg = new OpenFileDialog { Title = "Choose an animation", Filter = $"Animations ({Import.FileIdentification.AnimationPatterns})|{Import.FileIdentification.AnimationPatterns}|All files|*.*" };
        if (dlg.ShowDialog(this) == DialogResult.OK) DropFiles([dlg.FileName]);
    }

    void ChooseSkeleton()
    {
        using var dlg = new OpenFileDialog { Filter = "Havok skeleton (skeleton*.hkx)|*.hkx|All files|*.*", Title = "The skeleton.hkx it was made for" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _skeleton = dlg.FileName;
        if (IsHkx(_source)) _ = ReadSource();
    }

    /// Reads which animations the file holds, off the window's thread.
    async Task ReadSource()
    {
        string file = _source, name = Path.GetFileName(file); string? skeleton = _skeleton;
        int no = ++_readNo;
        _reading = true; _settle.Stop(); HideProblem(); RefreshWrite();
        try
        {
            var sk = await Task.Run(() => SourceAnimationReader.Load(file, null, skeleton));
            if (no != _readNo || IsDisposed) return;
            _reading = false;
            if (sk.Clips.Count == 0) { _failed = Inputs(); ShowProblem($"{name} has no animation in it.", "Choose another file at the top.", null); RefreshWrite(); return; }
            _filling = true;
            _clip.Items.Clear();
            _clip.Items.AddRange(sk.Clips.Select(c => (object)c.Name).ToArray());
            _clip.SelectedIndex = 0;
            _filling = false;
            Notes($"{name}: {sk.Joints.Count} joints, {sk.Clips.Count} animation(s) ({sk.Space})\r\n" + string.Join("\r\n", sk.Clips.Select(c => $"  {c.Name}: {c.FrameCount} frames ({c.Seconds:0.##} s)").Concat(sk.Warnings)));
            // an .hkx file's rest pose isn't the character's: retarget by where the limbs point
            if (IsHkx(file)) _matchRest.Checked = true;
            Suggest();
            Changed();
        }
        catch (Exception ex)
        {
            if (no != _readNo || IsDisposed) return;
            _reading = false; _failed = Inputs();
            if (IsHkx(file) && ex is FileNotFoundException) ShowProblem($"{name} needs the skeleton it was made for.", "It is a file called skeleton.hkx, from the same game and character.", () => { ChooseSkeleton(); return Task.CompletedTask; }, "Choose its skeleton…");
            else ShowProblem($"Couldn't read {name}: {ex.Message}", "Choose another file at the top, or try again.", ReadSource);
            RefreshWrite();
        }
    }

    static bool IsHkx(string f) => f.Trim().EndsWith(".hkx", StringComparison.OrdinalIgnoreCase);

    static string[] DroppedFiles(DragEventArgs e) =>
        e.Data?.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(f => File.Exists(f) && Import.FileIdentification.IsAnimationFile(f)).ToArray()
            : [];

    /// Every child accepts drops too (WinForms raises drag events on the control under the mouse, not its form).
    void EnableDrop(Control root)
    {
        foreach (Control c in root.Controls) EnableDrop(c);
        if (root == this) return;
        try { root.AllowDrop = true; } catch (InvalidOperationException) { return; }
        root.DragEnter += (_, e) => e.Effect = DroppedFiles(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        root.DragDrop += (_, e) => DropFiles(DroppedFiles(e));
    }

    /// Dropped (or opened-with) files: an animation is opened; a skeleton-only .hkx is kept for the .hkx animations.
    public void DropFiles(string[] files)
    {
        if (_writing) return;
        string? anim = null, skeleton = null;
        foreach (var f in files)
        {
            if (IsHkx(f) && IsSkeletonOnly(f)) skeleton ??= f;
            else anim ??= f;
        }
        if (skeleton != null) _skeleton = skeleton;
        if (anim != null) { Saved.Visible = false; _open = null; _source = anim.Trim(); _sourceModel = null; _filling = true; _clip.Items.Clear(); _filling = false; }
        if (anim != null || skeleton != null && IsHkx(_source)) _ = ReadSource();
        else if (skeleton != null) { Notes($"{Path.GetFileName(skeleton)} is a skeleton (no animation): it's used for the .hkx animation you open next."); RefreshWrite(); }
    }

    static bool IsSkeletonOnly(string hkx)
    {
        try { var f = Import.Anim.Hkx.HkxFile.Load(hkx); return f.Animations.Count == 0 && f.Skeletons.Count > 0; }
        catch { return false; }
    }

    /// "Convert HKX to FBX / Blend…": asks for the animation (the current source when that's an .hkx), the skeleton
    /// only when it can't be found, and where to write (.fbx, .blend or .glb).
    async Task ConvertHkxAsync()
    {
        string hkx = IsHkx(_source) && File.Exists(_source) ? _source : "";
        if (hkx.Length == 0)
        {
            using var dlg = new OpenFileDialog { Filter = "Havok animation (*.hkx)|*.hkx|All files|*.*", Title = "HKX animation to convert" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            hkx = dlg.FileName;
        }
        string? skeleton = _skeleton;
        try
        {
            var f = Import.Anim.Hkx.HkxFile.Load(hkx);
            if (f.Animations.Count == 0) { ShowProblem($"{Path.GetFileName(hkx)} has no animation (it holds {string.Join(", ", f.ClassCounts().Select(c => c.Class).Take(5))}).", "", null); return; }
            if (skeleton == null)
            {
                try { Import.Anim.Hkx.HkxSkeletonFinder.Resolve(f, hkx, null); }
                catch (FileNotFoundException ex)
                {
                    MessageBox.Show(this, ex.Message + "\n\nChoose the skeleton.hkx it was made for.", "Skeleton not found", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    using var dlg = new OpenFileDialog { Filter = "Havok skeleton (skeleton*.hkx)|*.hkx|All files|*.*", Title = "Skeleton for " + Path.GetFileName(hkx) };
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    skeleton = dlg.FileName;
                    _skeleton = skeleton;
                }
            }
        }
        catch (Exception ex) { ShowProblem("Couldn't read " + Path.GetFileName(hkx) + ": " + ex.Message, "", null); return; }
        string output;
        using (var save = new SaveFileDialog
        {
            Filter = "FBX (*.fbx)|*.fbx|Blender (*.blend)|*.blend|glTF binary (*.glb)|*.glb", FileName = Path.GetFileNameWithoutExtension(hkx),
            Title = "Convert " + Path.GetFileName(hkx) + " to", OverwritePrompt = true,
        })
        {
            if (save.ShowDialog(this) != DialogResult.OK) return;
            output = save.FileName;
            string want = save.FilterIndex switch { 2 => ".blend", 3 => ".glb", _ => ".fbx" };
            if (!output.EndsWith(want, StringComparison.OrdinalIgnoreCase)) output = Path.ChangeExtension(output, want);
        }
        string? converted = null;
        _convertHkx.Enabled = false;
        Why.Text = $"Converting {Path.GetFileName(hkx)}" + (output.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) ? "…" : " (Blender runs in the background; this takes a few seconds)…");
        try
        {
            var res = await Task.Run(() => Import.Anim.Hkx.HkxConvert.Convert(hkx, output, new Import.Anim.Hkx.HkxConvert.Options { Skeleton = skeleton }));
            string msg = $"Wrote {res.Output}";
            Notes(string.Join("\r\n", res.Notes));
            converted = res.Output;
            _log(msg);
        }
        catch (Exception ex) { ShowProblem("Couldn't convert " + Path.GetFileName(hkx) + ": " + ex.Message, "", null); }
        finally { if (!IsDisposed) { _convertHkx.Enabled = true; RefreshWrite(); if (converted != null) Why.Text = "Converted: " + converted; } }
    }

    // ------------------------------------------------------------------ what the window says

    void Notes(string text) { _notes.Text = text; FitText(_notes); }

    ModTarget? Mod => _chosenMod ?? WorkingModWrite.Of(_modRoot);

    /// The tiles, the headline and Save, as the window stands. Save is on only while the preview shows what it asks for.
    void RefreshWrite()
    {
        bool gameClip = _sourceModel != null;
        _fileTile.Value = _source.Length == 0 ? "Choose an animation" : gameClip ? ClipWords.Says(_clip.Text) ?? _clip.Text : Path.GetFileName(_source);
        _fileTile.Note = _source.Length == 0 ? "A file, or one from the game" : gameClip ? $"From {EntryOf(_sourceModel!)?.DisplayName ?? "the game"}"
            : _clip.Items.Count > 1 ? $"{_clip.Items.Count} animations in it" : _clip.Text;
        _whoTile.Value = WhoName.Length > 0 ? WhoName : "Choose a character";
        if (_catalog != null || _whoTile.Note.Length == 0) _whoTile.Note = _target.Length > 0 ? "Moves like this" : "Who should move like this?";
        _playsTile.Caption = _use == Use.New ? "Added as" : "Plays instead of";
        _playsTile.Value = _use switch { Use.Replace => ClipWords.Says(_replace) ?? _replace, Use.New => "A new animation", _ => "Choose a move" };
        _playsTile.Note = _use switch { Use.Replace => _replace, Use.New => "Plays only once a schedule uses it", _ => "Which one should it replace?" };
        _playsTile.Warn = _use == Use.Unset && _source.Length > 0 && _target.Length > 0;
        _intoTile.Value = Mod?.Name ?? "Choose a mod";
        _intoTile.Note = Mod == null ? "You can also choose when you save" : "The mod you're working on";
        SaveButton.Text = WorkingModWrite.Label(Mod);
        _several.Visible = _clip.Items.Count > 1;
        _named.Visible = _use == Use.New;
        _hkx.Visible = IsHkx(_source);
        _skeletonNote.Text = _skeleton != null ? $"Using {Path.GetFileName(_skeleton)}." : "Found next to the animation.";
        _empty.Visible = _result == null && _source.Length == 0;

        string why = WhyNoWrite();
        bool ready = why.Length == 0 && !_writing && !_building && !_reading && _result != null;
        bool preparing = _reading || _building || !ready && Busy;
        SaveButton.Enabled = ready;
        Why.Text = _writing ? $"Saving to {Mod?.Name}…" : _reading ? "Reading the file…" : _building ? "Putting it on the character…" : why;
        var things = ready ? Things() : [];
        if (_writing) ShowHeadline("Saving…", "muted");
        else if (Problem.Visible) ShowHeadline("Something went wrong", "warn");
        else if (preparing) ShowHeadline("Preparing the preview…", "muted");
        else if (!ready) ShowHeadline(_source.Length == 0 ? "Start with an animation" : _target.Length == 0 ? "Choose who moves like this" : _use == Use.Unset ? "Choose what it replaces" : "Almost ready", "warn");
        else if (_saved) ShowHeadline("Saved", "good");
        else ShowHeadline(ImportScreen.StatusText(things.Count, false), things.Count > 0 ? "warn" : "good");
        ShowThings(things);
        _playBar.Visible = _result != null;
        ShowStep();
    }

    /// The preview is about to be made again by itself.
    bool Busy => !_still && CanPreview && (_builtRequest == null || !SameSettings(Inputs(), _builtRequest)) && (_failed == null || !SameSettings(Inputs(), _failed));

    /// What to look at in the preview shown.
    List<string> Things()
    {
        var res = new List<string>();
        if (_result is not { } r) return res;
        if (r.Stretch > ClipHealth.Threshold) res.Add($"Some limbs stretch by up to {r.Stretch:P0}. Turn \"{_matchRest.Caption}\" {(_matchRest.Checked ? "off" : "on")} and look again.");
        return res;
    }

    string? _shownThings;
    void ShowThings(List<string> things)
    {
        string now = string.Join("\n", things);
        if (now == _shownThings) return;
        _shownThings = now;
        Ui.Replace(_look, things.Select(t => { var l = NewNote(t); l.MaximumSize = new Size(Px(ColumnWidth), 0); l.Tag = "warn"; return l; }));
    }

    string WhyNoWrite()
    {
        if (_writing || _building) return "";
        if (_result == null || _builtRequest == null)
            return _source.Length == 0 ? "Choose an animation to see it in the preview." : _target.Length == 0 ? "Choose the character to see it in the preview."
                : _archive.Items.Count == 0 ? $"{WhoName} has no animations of its own to put it in: choose another character for the preview."
                : Problem.Visible ? "Saving is off until the preview works (see the message above it)." : "Saving turns on when the preview is ready.";
        if (!SameSettings(Inputs(), _builtRequest)) return "The preview is being made again with your change.";
        return _use == Use.Unset ? "Choose which animation it plays instead of." : _use == Use.New && _newName.Text.Trim().Length == 0 ? "Give the new animation a name." : "";
    }

    /// The inputs the form sets (HeightRatio and BoneOverrides aren't on it).
    static bool SameSettings(AnimImportRequest a, AnimImportRequest b) =>
        a.Source == b.Source && a.SourceClip == b.SourceClip && a.SourceModel == b.SourceModel && a.HkxSkeleton == b.HkxSkeleton &&
        a.TargetModel == b.TargetModel && a.TargetArchive == b.TargetArchive && a.Replace == b.Replace && a.Name == b.Name &&
        a.Loop == b.Loop && a.InPlace == b.InPlace && a.MatchRestPose == b.MatchRestPose;

    /// What the window asks for now (no set picked yet reads as "").
    internal AnimImportRequest Inputs() => new()
    {
        Source = _source, SourceClip = _clip.Text.Length > 0 ? _clip.Text : null, SourceModel = _sourceModel, HkxSkeleton = _skeleton,
        TargetModel = _target, TargetArchive = _archive.SelectedItem as string ?? "",
        Replace = _use == Use.Replace ? _replace : null, Name = _use == Use.New && _newName.Text.Trim().Length > 0 ? _newName.Text.Trim() : null,
        Loop = _loop.Checked, InPlace = _inPlace.Checked, MatchRestPose = _matchRest.Checked,
    };

    /// A finished preview: the result and what it was built from.
    internal void Built(AnimImportRequest q, AnimImportResult r)
    {
        _result = r; _failed = null;
        _builtArchive = q.TargetArchive; _builtRequest = q;
        RefreshWrite();   // something changed while it was building: out of date already
    }

    internal bool WriteEnabled => SaveButton.Enabled;
    internal string WhyText => Why.Text;

    /// Makes the preview of what the window asks for, and again while that changed meanwhile.
    async Task BuildAsync()
    {
        if (_building || _writing || _reading || IsDisposed || !CanPreview) return;
        var q = Inputs();
        _building = true; HideProblem(); RefreshWrite();
        try
        {
            string? mod = Mod?.Root;
            var r = await Task.Run(() => AnimImporter.Build(_studio, q, mod));
            if (IsDisposed) return;
            Notes(string.Join("\r\n", r.Notes) + $"\r\nstretch while playing: {r.Stretch:P1}");
            ShowInPreview(r, mod);
            _building = false;
            Built(q, r);
            _timer.Start(); ShowPlaying();
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _builtRequest = null; _failed = q; _building = false;   // the shown preview isn't what the window asks for any more
            ShowProblem($"Couldn't put it on {WhoName}: {ex.Message}", "Choose another animation or character at the top, or try again.", BuildAsync);
        }
        finally
        {
            _building = false;
            if (!IsDisposed) { RefreshWrite(); if (Busy) _settle.Start(); }
        }
    }

    string _texturesOf = "";
    void ShowInPreview(AnimImportResult r, string? mod = null)
    {
        if (_vp != null)
        {
            // an import in the mod brings pictures of its own; else the window's game textures (one shared budget, decoded once)
            string of = mod != null && File.Exists(ShownModel.PathOf(_studio, _target, mod)) ? mod : "";
            if (_vp.Textures == null || of != _texturesOf) { _vp.Textures = of.Length > 0 ? ShownModel.Textures(_studio, of) : MainForm.GameTextureLibrary(_studio); _texturesOf = of; }
            bool same = _vp.Visible && _vp.Model?.Name == r.Target.Name;
            var c = _vp.Camera; var view = (c.Yaw, c.Pitch, c.Distance, c.Target);
            Preview.Render.PreviewScene.Put(_vp, r.Target);
            _empty.Visible = false;
            Frame.DrawsOval = false; _vp.Visible = true; MainForm.StyleViewport(_vp);
            if (same) (c.Yaw, c.Pitch, c.Distance, c.Target) = view; else _vp.FrameModel();
        }
        _binding = ClipBinding.Same(r.Loaded, r.Target);   // the Characters tab's path for a clip on its own character
        _pose = Pose.Bind(r.Target);
        _scrub.Maximum = Math.Max(1, r.Loaded.FrameCount);
        _frame = Math.Min(_frame, r.Loaded.FrameCount);
        _scrub.Enabled = _pause.Enabled = true;
    }

    void ShowPlaying() => _pause.Text = _timer.Enabled ? "Pause" : "Play";

    /// Puts a request and its finished result in the window, standing on a frame (pictures).
    internal void ShowFor(AnimImportRequest q, AnimImportResult r, float frame)
    {
        _still = true;
        MakeViewport();
        SetSource(q.Source, q.SourceClip, q.SourceModel);
        if (q.Replace != null) SetReplace(q.TargetArchive, q.Replace, q.Loop);
        else { _archive.SelectedItem = q.TargetArchive; SetNew(q.Name); }
        _loop.Checked = q.Loop; _inPlace.Checked = q.InPlace; _matchRest.Checked = q.MatchRestPose;
        Notes(string.Join("\r\n", r.Notes) + $"\r\nstretch while playing: {r.Stretch:P1}");
        if (_vp != null)
        {
            var textures = MainForm.GameTextureLibrary(_studio);
            _vp.Textures = textures;
            ((Preview.Textures.TextureLibrary)textures).PrefetchAsync(r.Target.Materials.SelectMany(Preview.PreviewPictures.Colours)).Wait();
        }
        ShowInPreview(r);
        Built(Inputs(), r);
        _timer.Stop(); ShowPlaying();
        _frame = frame; Advance(0); _scrub.Value = Math.Clamp((int)frame, 0, _scrub.Maximum);
    }

    /// Renders the window offscreen after an import (screenshots for docs): the window, with the 3D preview drawn into it.
    public static void SaveScreenshot(Studio studio, AnimImportRequest q, string png, float frame)
    {
        using var f = new AnimImportForm(studio, () => null, _ => { }, q.TargetModel)
        { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), FormBorderStyle = FormBorderStyle.None };
        f._still = true;
        f.Show();
        f.ShowFor(q, AnimImporter.Build(studio, q), frame);
        Application.DoEvents();
        using var bmp = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
        if (f._vp is { } vp)
        {
            string shot = Path.Combine(Path.GetTempPath(), "animimport_vp_" + Guid.NewGuid().ToString("N") + ".png");
            vp.SavePng(shot, vp.Width, vp.Height);
            using (var g = Graphics.FromImage(bmp))
            using (var img = Image.FromFile(shot))
            {
                var at = f.PointToClient(vp.PointToScreen(Point.Empty));
                g.DrawImage(img, at.X, at.Y, vp.Width, vp.Height);
            }
            try { File.Delete(shot); } catch { }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(png))!);
        bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        f.Close();
    }

    void Advance(float df)
    {
        if (_result == null || _binding == null || _pose == null) return;
        var clip = _result.Loaded;
        _frame += df;
        if (_frame > clip.FrameCount) { _frame = clip.Loop ? 0 : clip.FrameCount; if (!clip.Loop) { _timer.Stop(); ShowPlaying(); } }
        _binding.ResetUnbound(_pose);
        clip.Sample(_frame, _pose, _binding);
        _vp?.SetPose(_pose);
        if (df != 0) _scrub.Value = Math.Clamp((int)_frame, 0, _scrub.Maximum);
        _at.Text = $"{(int)_frame} / {clip.FrameCount}";
    }

    /// The mod at the top; with none its list asks. The animation is added to that mod's copy of the set: when the
    /// preview was built on another copy (the game's, or another mod's), it is built again on the chosen mod's first, so
    /// the imports already in that mod's set are kept.
    void WriteMod()
    {
        if (_result == null || _writing) return;
        if (Mod is { } working) { _ = WriteInto(working); return; }
        ModPicker.Show(SaveButton, _studio, "Save the animation into which mod?", async mod => { _chosenMod = mod; await WriteInto(mod); });
    }

    async Task WriteInto(ModTarget mod)
    {
        if (_result == null || _builtArchive == null || _writing) return;
        _writing = true; _settle.Stop(); HideProblem(); Saved.Visible = false;
        SideBox.Enabled = _fileTile.Enabled = _whoTile.Enabled = _playsTile.Enabled = _intoTile.Enabled = false;
        RefreshWrite();
        try
        {
            string archive = _builtArchive;
            var result = _result;
            // the set the character plays in that mod (a swap's or import's own copy), with what is already in it
            var actors = EntryOf(_target)?.Actors;
            var played = await Task.Run(() => PlayedSets.For(_studio, mod.Root).Where(archive, actors));
            if (_builtRequest is { } q && (played.Path != result.Set || !AnimImporter.CanWriteTo(result, played.Path, mod.Root, out _)))
            {
                Notes($"{_notes.Text}\r\nAdding it to {mod.Name}'s copy of {Path.GetFileName(played.Path).Split('.')[0]}, so the animations already imported there are kept…");
                result = await Task.Run(() => AnimImporter.BuildInto(_studio, q, mod, actors));
                _result = result;
            }
            archive = played.Path;
            // in a write session (review 3): installs and the install check wait for it; a throw fails it
            var f = await WorkingModWrite.InSessionAsync(_studio, mod, $"the animation import into {Path.GetFileName(archive).Split('.')[0]}",
                                                         _ => Task.Run(() => AnimImporter.Write(_studio, result, archive, mod)));
            string msg = $"Wrote {f} into {mod.Name}" + (result.BackedUp != null ? $" (previous copy backed up to {result.BackedUp})" : "");
            var written = new List<string> { msg };
            _log(msg);
            if (_builtRequest?.Replace == null) _log("  " + AnimImporter.NewNameNote);
            // a replace is recorded beside the mod (its ⇄ mark in the lists): one that couldn't be is said here
            else if (result.RecordProblem is { } unrecorded)
            {
                string said = $"The clip was replaced, but not recorded as a swap, so the lists won't mark it: {unrecorded}";
                written.Add(said);
                _log(said);
            }
            _saved = true;
            int kept = Keep == null ? 0 : await Keep([new(actors ?? [], _builtRequest?.Replace ?? result.Clip.Name, archive, result.Plays ?? result.Clip.Name, mod)]);
            if (kept > 0) written.Add(Loc.T(Kept));
            if (!IsDisposed) ShowDone($"Saved into {mod.Name}", _builtRequest?.Replace is { } was
                ? $"{WhoName} now plays this instead of {ClipWords.Text(was)}. Install the mod to see it in game."
                : kept > 0 ? Kept : "To use it: open the Schedules tab, pick the character, then “Add Node” under Imported in Storage.", written);
            Wrote?.Invoke(f, archive, mod);
        }
        catch (Exception ex)
        {
            _log("Couldn't save the animation: " + ex.Message);
            if (!IsDisposed) ShowProblem($"Saving to {mod.Name} failed: {ex.Message}", "Press “Retry”, or choose another mod at the top.", () => WriteInto(mod));
        }
        finally
        {
            _writing = false;
            if (!IsDisposed) { SideBox.Enabled = _fileTile.Enabled = _whoTile.Enabled = _playsTile.Enabled = _intoTile.Enabled = true; RefreshWrite(); }
        }
    }
}
