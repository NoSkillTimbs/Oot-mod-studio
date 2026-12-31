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
    /// Another mod to save into, picked from the window's one "Working on" list opened at <paramref name="at"/>; null: not changed.
    Task<ModTarget?> ChangeModAsync(string newModName, Control at) => AskForModAsync(newModName, at);
    /// The write session of one save (it waits for an install that is copying the mods).
    Task<ModWriteSession> OpenWrite(ModTarget mod, string what) => ModWrites.OpenAsync(Studio, mod, what);
}

/// The model import window: FBX / glTF / OBJ / DAE / Blend → a game model in a mod.
/// Across the top: the file, who it replaces, the mod. Left (ImportScreen.Side.cs): what to look at and the options.
/// Centre: the model fitted to the game skeleton, playing the character's own animations.
/// The work itself (read → fit → built model → checks → build, and which of two overlapping steps counts) is
/// <see cref="ImportSession"/>'s; this is its view.
public sealed partial class ImportScreen : ImportWindow
{
    readonly IImportHost _host;
    readonly ImportSession _session;
    readonly Studio _studio;
    readonly GameCatalog _catalog;
    readonly string _name;            // the file's name (or the swapped-in character's), for messages
    ModTarget? _intoMod;     // the mod it saves into: the one it was opened for, else the working mod (null: a save asks)

    // what goes where
    readonly RouteTile _fileTile = new("Your model"), _whoTile = new("Replaces"), _intoTile = new("Saves into");
    readonly CharacterPicker _targetPick;
    readonly Panel _whoList;

    // choices
    readonly ComboBox _tierPick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 310 };
    readonly TrackBar _slider = new() { Width = 310, TickStyle = TickStyle.None, Minimum = 1000, Maximum = 2000, SmallChange = 1000, LargeChange = 5000 };
    readonly Label _triLabel = new() { AutoSize = true, MaximumSize = new Size(ColumnWidth, 0), Tag = "muted" };
    readonly ToggleField _keepHead = new("Keep the game's head", false);
    readonly ToggleField _gameWeights = new("Use the game's skin weights", false);
    readonly ToggleField _keepColors = new("Keep the file's vertex colours", false);
    readonly ToggleField _fileShading = new("Use the file's shading pictures", true);
    readonly ToggleField _hardShadows = new("Hard shadows", false);
    readonly ToggleField _playAsColours = new(Import.Source.N64.PlayAsMod.OptionWords, false);
    // off by default: an N64 model keeps its own shape; on asks for the round-5 reshape onto Link's joints
    readonly ToggleField _n64Proportions = new(Import.Rig.RigFitter.Options.N64ProportionsWords, false);
    // on: the model keeps its own height from the file (a tall character stands taller than Link); off: exactly as tall
    // as the game character (the tops of their heads level). N64 models always use hip height (their units aren't a real size)
    readonly ToggleField _realHeight = new("Keep its own height", false);
    readonly ToggleField _voice = new("Replace Link's voice", true) { Visible = false };   // shown by ShowVoiceToggle
    readonly ToggleField _watch, _rebuildOnSave;
    readonly Label _gameWeightsHelp;
    readonly CheckedListBox _partsList = new() { CheckOnClick = true, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false, HorizontalScrollbar = true };
    readonly SideSection _parts;
    readonly List<string> _partNames = [];
    bool _fillingParts;
    // as tall as their words (FitText): no scroll bar inside the column's own
    readonly TextBox _rigText = new() { Multiline = true, ReadOnly = true, WordWrap = true, Width = 310, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 8.5f) };
    readonly TextBox _issuesText = new() { Multiline = true, ReadOnly = true, WordWrap = true, Width = 310, BorderStyle = BorderStyle.None };
    readonly ComboBox _clipPick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, FormattingEnabled = true, AccessibleName = "Test animation" };
    readonly Button _pause = new() { Text = "Pause", AutoSize = true, AccessibleName = "Pause or play the test animation" };
    readonly Button _undo = new() { Text = "Undo", AutoSize = true, Enabled = false };
    readonly Button _cancelSave = new() { Text = "Cancel", AutoSize = true, Visible = false };
    readonly ProgressBar _progress = new() { Width = 180, Height = 18, Maximum = 1000, Margin = new Padding(6, 9, 6, 3), Visible = false };
    readonly Button _compare = new() { Text = CompareWords, AutoSize = true, Margin = new Padding(10, 1, 0, 0) };
    const string CompareWords = "Show the game's own";
    readonly MadeFromChoice _madeFrom;
    readonly FlowLayoutPanel _materials = NewMaterialsPanel();
    ModelViewport? _vp;

    string? _running;   // the step whose progress Why shows ("Fitting to Malon"), so a late report of an earlier one is dropped
    int _fitNo;         // the newest fit: an older one that fails after it started says nothing
    // the newest fit hasn't worked (yet): the session still holds the previous plan then, which must not be built
    // into the mod (a save's quiet rebuild would write it and hide the fit's error)
    bool _unfitted = true;
    bool _builtFailed;
    /// What the file looks like, and by what ("bone names", "name"); null: nothing.
    CatalogEntry? _targetGuess; string? _targetHow;
    // "Use the game's skin weights" follows each fit's detection until the user sets it (ImportSettings.GameWeights): a
    // later fit that disagrees says so in a note instead of flipping it
    bool _hasCloth;
    bool? _looksLikeGameEdit;
    bool _forN64;     // a Nintendo 64 model: its own switches show
    readonly bool _swap;
    bool _n64Rigid;   // the source is an N64 model: the game's weights aren't used (BuiltModel.GameWeightsUsable)

    // the test animation on the preview
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 33 };
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    readonly Latest _clipPicks = new();
    Import.Check.GameCheckClip? _test;   // the test animation as the saved mod plays it in game (ImportSession.AsInGame)

    // watching the file
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 1500 };
    FileSystemWatcher? _watcher;

    /// Where the materials and the voice come from ("made from" in the code).
    internal const string MadeFromWords = "Borrow materials and voice from";
    readonly bool _canWatch;

    bool _saving;    // a save runs, its voice included
    bool _leaving;   // the closing was asked about (a dropped file, "Close without saving")
    ModTarget? _lastMod;   // the mod the last build went into: later saves rebuild it

    /// A model file dropped onto the screen: the opener shows the screen again with it, for <see cref="TargetId"/>.
    public string? DroppedFile { get; private set; }
    /// The target character chosen when the screen closed.
    public string? TargetId => Target?.Id;

    /// <param name="name">The file's name, or the swapped-in character's when the source is a game model.</param>
    /// <param name="swap">The source is another game character's model (the title says "Swap model").</param>
    /// <param name="target">The character to start on.</param>
    /// <param name="originRomfs">For a swap: the swapped-in character's model, which is then the made-from character.</param>
    public ImportScreen(IImportHost host, ImportSession session, string name, bool swap, CatalogEntry target, ModTarget? intoMod, string? originRomfs)
    {
        _host = host; _session = session; _studio = host.Studio; _catalog = host.Catalog; _name = name; _intoMod = intoMod; _swap = swap;
        Ask = d => { d.ShowDialog(this); return d.Answer; };
        Text = swap ? $"Swap model: {name}" : $"Import {name}";

        var characters = Characters(_catalog);
        _targetPick = new CharacterPicker(characters) { Selected = characters.Contains(target) ? target : characters.FirstOrDefault() };
        _whoList = NewFlyout(_targetPick, new Size(360, 440));
        // a swap's target was picked with the game model it gets, which its bones would "detect" as itself: no note
        if (!swap) (_targetGuess, _targetHow) = DetectTarget(_catalog, session.Source, name);
        // the made-from character (one visible, changeable choice: the material resolver and the voice swap read it)
        _madeFrom = NewMadeFrom(characters, session.Source, originRomfs, intoMod, target);

        _gameWeightsHelp = new Label { Text = GameWeightsHelp, AutoSize = true, MaximumSize = new Size(270, 0), Tag = "muted", UseMnemonic = false, Margin = new Padding(50, 0, 0, 6) };
        // the words beside a switch say what it does; the whole story is in its tooltip
        static void Explain(ToggleField t, string words) { Ui.Tip(t, words); foreach (Control c in t.Controls) Ui.Tip(c, words); }
        Explain(_keepHead, "Uses your model's body with the game's own face, eyes and teeth. Turn it on if your file's face can't move.");
        Explain(_realHeight, "On: a tall character stands taller than Link and a short one shorter. Off: it is exactly as tall as the character it replaces, to the top of the head. Ears, horns and hats stand out above.");
        Explain(_playAsColours, "Off: the outfit is green, red and blue for the three tunics, as in the game. On: the colours the Nintendo 64 mod chose for each tunic, where it sets one.");
        Explain(_n64Proportions, Import.Rig.RigFitter.Options.N64ProportionsHelp);
        Explain(_fileShading, "Ink lines, folds and roughness from pictures beside the model's colours, where it has some.");
        Explain(_hardShadows, "Light turns to shade at a sharp edge, as in cartoon-style games. On by itself where the file has such a game's shading pictures. Cut-out and see-through parts stay soft.");
        Explain(_keepColors, "Off: the game's own colour masks are used (vertex colours here are skin, face and hair shading masks, and Blender adds plain white). On: keep colours you painted as masks on purpose.");
        // what only means something for a Nintendo 64 model shows for one (.zobj, ModLoader64 .pak, Ship of Harkinian
        // .o2r/.otr); those always use hip height (their units aren't a real size)
        bool n64 = _forN64 = FileIdentification.IsN64Model(session.SourceFile) || session.Source.FromN64;
        _canWatch = session.WatchFile != null;
        _watch = new ToggleField("Refresh when the file is saved", _canWatch) { Visible = _canWatch };
        _rebuildOnSave = new ToggleField("Save to the mod each time too", false) { Visible = _canWatch };
        Explain(_watch, session.IsCopy
            ? $"Reloads the preview when you save {Path.GetFileName(session.WatchFile)} where you keep it ({Path.GetDirectoryName(session.WatchFile)}); the mod's copy is refreshed from it."
            : "Reloads the preview when you save the file (e.g. in Blender).");
        Explain(_rebuildOnSave, "Each time you save the file, the mod is updated too, after the first save here.");

        // parts: untick to leave a part out of the model; starts with what the file hides (Blender's eye icon)
        _parts = new SideSection("Parts", _partsList);
        Ui.Tip(_partsList, "Untick a part to leave it out of the model. Parts hidden in Blender start unticked.");

        // for a model from outside the game there is nothing to borrow
        bool outside = _madeFrom.Romfs == null;
        string? looksLike = outside ? null : _catalog.Entries.FirstOrDefault(e => e.ModelPaths.Contains(_madeFrom.Romfs!, StringComparer.OrdinalIgnoreCase))?.DisplayName ?? "own model";
        _fileTile.Value = !swap && File.Exists(session.Source.File) ? Outfits.Title(session.Source.File) : Path.GetFileName(name); _fileTile.Changeable = !swap;
        _fileTile.Note = swap ? "From the game" : n64 ? "Nintendo 64 model" : looksLike != null ? $"Made from {looksLike}" : session.Source.Bones.Count == 0 ? "No skeleton: may bend roughly" : "From outside the game";
        _moreOptions = new SideSection(AdvancedWords, _advanced);
        _whatItDid = new SideSection(DetailsWords, _details);
        _fileNote.Text = KindNote(n64, looksLike, session.Source.Bones.Count > 0);
        NameMod();
        BuildSide(n64);

        // the bottom bar: Cancel and its bar stand where Save was while a save runs
        Buttons.Controls.AddRange([_progress, _cancelSave, SaveButton, _undo, CloseButton]);
        _play.Row(_pause, _clipPick, _clipNow, _compare);
        Ui.Tip(_compare, "Switches the preview between your model and the character it replaces.");
        Ui.Tip(_undo, "Takes back your last change here: a switch, a part, a correction or a moved joint.");
        var close = new Button { Text = "Close", AutoSize = true, Tag = "primary" };
        var more = new Button { Text = "Keep editing", AutoSize = true };
        close.Click += (_, _) => Close(); more.Click += (_, _) => Saved.Visible = false;
        DoneButtons.Controls.AddRange([close, more]);
        Assemble(new RouteLine(_fileTile, _whoTile, _intoTile), _play);
        NewChecksPanel();
        HookChoices();
        // where it starts: the file's last save, else what the file looks like
        string to = RomfsOf(_targetPick.Selected ?? target);
        var was = originRomfs == null ? Remembered(to) : null;
        if (was != null)
        {
            _session.Recall(was.SizeAgain(SavedHere()));
            _remembered.Visible = true;
            if (was.SizeChosen || SavedHere() != null) _sizeAnsweredFor = to;
        }
        else _session.Change(s => s with { Target = to, MadeFrom = _madeFrom.Romfs, FlatDetail = _madeFrom.FlatDetail, Size = Import.Rig.ImportFit.NewImport }, byUser: false);
        ShowChoices();
        Finish();
        _slider.BackColor = Theme.Surface;   // a slider can't be see-through
        _vp = host.CreateViewport(Frame);
        if (_vp is { } shown) shown.LightingChanged += (_, _) => _light.SelectedIndex = (int)shown.Lighting;
        HookJointEdits();   // the skeleton editor (ImportScreen.JointEdits.cs)
        HookPartPicking();   // a click on a part opens its choices (ImportScreen.Surfaces.cs)

        _anim.Tick += (_, _) => ShowTestFrame();
        _clipPick.Format += (_, ev) => { if (ev.ListItem is ClipRef r) ev.Value = ClipWords.Text(r.Clip.Name); };
        _clipPick.SelectedIndexChanged += async (_, _) => await PlayTestClip();
        _pause.Click += (_, _) => TogglePlay();
        _compare.Click += async (_, _) => await Compare(!_showingGame);
        SaveButton.Click += async (_, _) => await SaveClicked();
        _fileTile.Pressed += ChooseFile;
        _whoTile.Pressed += () => OpenFlyout(_whoList, _whoTile);
        _intoTile.Pressed += async () => { if (!_saving && await _host.ChangeModAsync(NewModName, _intoTile) is { } other) { _intoMod = other; NameMod(); } };
        _cancelSave.Click += (_, _) => { _cancelSave.Enabled = false; Why.Text = "Cancelling…"; _session.CancelSave(); };

        WatchFile();
        HookDrop(this);
        Shown += async (_, _) => await Fit();
        FormClosed += (_, _) => { _session.Close(); _checkTip.Dispose(); _anim.Dispose(); _watcher?.Dispose(); _debounce.Dispose(); };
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
        // the one rule for it (the made-from choice asks the same)
        if (ImportPipeline.GuessMadeFrom(source, characters.Select(e => (e.Id, (IReadOnlyCollection<string>)e.BoneNameIds.Select(i => catalog.Names[i]).ToList()))) is { } g)
            return (characters.First(e => e.Id == g.Romfs), "bone names");
        string hay = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        var byName = characters.Where(e => hay.Contains(e.Id.ToLowerInvariant())).OrderByDescending(e => e.Id.Length).FirstOrDefault();
        return byName != null ? (byName, "name") : (null, null);
    }

    /// The line under the character it replaces: how it was chosen.
    internal static string TargetNote(CatalogEntry? target, CatalogEntry? guess, string? how) =>
        target == null ? ""
        : guess == null ? "Not recognised from the file: check this"
        : guess == target ? $"Detected from the file's {how}"
        : $"The file looks like {guess.DisplayName}";

    bool WrongTarget => _targetGuess is { } g && g != Target && _targetPick.Has(g);

    void ShowTargetNote()
    {
        _whoTile.Value = Target?.DisplayName ?? "Choose a character";
        _whoTile.Note = _swap ? "" : TargetNote(Target, _targetGuess, _targetHow);
        _whoTile.Warn = !_swap && (_targetGuess == null || _targetGuess != Target);
        _otherWho.Visible = WrongTarget;
        _otherWhoText.Text = $"This file looks like {_targetGuess?.DisplayName} (from its {_targetHow}), but it replaces {Target?.DisplayName}.";
        _useGuess.Text = $"Use {_targetGuess?.DisplayName}";
    }

    static string RomfsOf(CatalogEntry e) => e.ModelPaths.First(p => p.EndsWith(".zs"));

    /// A model file the importer reads (FBX, glTF, OBJ, DAE, .blend/.blend1, N64 .zobj, ModLoader64 .pak, Ship of Harkinian .o2r/.otr),
    /// or an archive that holds one.
    public static bool IsModelFile(string path) =>
        FileIdentification.IsSourceModelFile(path) || FileIdentification.IsArchiveName(path);

    /// The open-file filter for model files: every type <see cref="IsModelFile"/> takes (.blend1 included).
    public static string ModelFileFilter
    {
        get
        {
            string pats = FileIdentification.ModelPatterns;
            string packed = FileIdentification.Patterns(FileIdentification.ArchiveExtensions);
            return $"3D models and archives|{pats};{packed}|3D models ({pats})|{pats}|ModLoader64 mods (*.pak)|*.pak|All files|*.*";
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

    CatalogEntry? Target => _targetPick.Selected;

    /// Runs a step with a bar on the terminal; the step reports (fraction, text) from its own thread. With
    /// <paramref name="here"/> ("Fitting to Malon") the screen's own status line shows it too.
    IProgress<(double, string)> Bar(int bar, string label, double scale = 1, string? here = null) =>
        new PacedProgress<(double, string)>(p =>
        {
            if (!IsDisposed && IsHandleCreated) BeginInvoke(() =>
            {
                _host.UpdateProgress(bar, label, p.Item1 * scale, p.Item2);
                if (here != null && _running == here && !IsDisposed) { if (_cancelSave.Enabled || !_saving) Why.Text = Step(here, p.Item1 * scale, p.Item2); if (_saving) _progress.Value = Math.Clamp((int)(p.Item1 * scale * 1000), 0, 1000); }
            });
        }, p => p.Item1);

    static string Step(string what, double fraction, string? item) =>
        $"{what}… {fraction:P0}{(string.IsNullOrWhiteSpace(item) ? "" : $" ({item})")}";

    // ------------------------------------------------------------------ what the screen says: Build's state, problems, the result

    /// Save greyed out, and why (or what is running: <paramref name="running"/> names the step whose progress shows).
    void BuildOff(string why, string? running = null) { SaveButton.Enabled = false; Why.Text = why; _running = running; ShowStatus(); }

    void BuildOn() { SaveButton.Enabled = true; Why.Text = ""; _running = null; ShowStatus(); }

    // ------------------------------------------------------------------ the mod it goes into

    string NewModName => _proposal?.NewMod ?? $"{Path.GetFileNameWithoutExtension(_name)} as {Target?.DisplayName ?? "model"}";

    /// Save and the last tile name the mod it goes into.
    void NameMod()
    {
        SaveButton.Text = MainForm.WriteLabelFor("Save", _intoMod is { } m ? Schedule.WorkingModWrite.Short(m.Name) : null);
        Ui.Tip(SaveButton, _intoMod == null ? "Asks which mod to save into." : $"Saves the model into \"{_intoMod.Name}\".");
        _intoTile.Value = _intoMod?.Name ?? "Choose a mod";
        _intoTile.Note = _intoMod == null ? "You can also choose when you save" : "The mod you're working on";
    }

    /// Save: into the mod named on the button, asking for one when there is none.
    async Task SaveClicked()
    {
        if (_session.Plan == null || _saving) return;
        _intoMod ??= await _host.AskForModAsync(NewModName, SaveButton);
        if (_intoMod == null) return;
        NameMod();
        await BuildInto(_intoMod, quiet: false);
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
        issues.AddRange(plan.Source.Warnings.Where(Import.Source.MissingHands.Asks).Select(w => "⚠ " + w));
        // (first those that ask for something: a picture that is nowhere)
        issues.AddRange(plan.Source.Warnings.Where(w => !w.StartsWith("No skin weights:", StringComparison.Ordinal) && !Import.Source.MissingHands.Asks(w)).Distinct().OrderBy(w => w.EndsWith("in the Materials list.", StringComparison.Ordinal) || w.StartsWith(Import.Source.MissingHands.Mark, StringComparison.Ordinal) ? 0 : 1).Take(8));
        issues.AddRange(plan.Fitted.Warnings.Concat(plan.Mapping.Warnings).Distinct());
        if (plan.Face is { } face) issues.AddRange(face.Lines().Select(l => l.Trim()));
        _issuesText.Text = issues.Count == 0 ? "No problems found." : string.Join("\r\n", issues);
        FitText(_issuesText);
        ShowFileProblems(plan, issues.Where(i => i.StartsWith('⚠')));
    }

    /// A choice the model is fitted with changed: the save's result and its clip list describe the old fit, so they go.
    Task Refit() { Saved.Visible = false; return Fit(); }

    /// Fits the file to the chosen character and shows the result. A newer fit (the target, made-from or colours
    /// changed again) wins over one still running. True when this fit and its built model worked and are current.
    internal async Task<bool> Fit()
    {
        if (Target is not { } e || IsDisposed) return false;
        int fitNo = ++_fitNo;
        HideProblem(); _builtFailed = false; _unfitted = true;
        ClearClipList();
        string doing = $"Fitting to {e.DisplayName}";
        BuildOff($"{doing}…", doing);
        int bar = _host.BeginProgress("Fit");
        ImportPlan? plan;
        try { plan = await _session.Fit(Bar(bar, "Fit", here: doing)); }
        catch (Exception ex)
        {
            _host.UpdateProgress(bar, "Fit", 0, "failed"); _host.Log($"Couldn't fit to {e.DisplayName}: {ex.Message}");
            // said here, not only in the terminal behind this window; an older fit failing after a newer one started says nothing
            if (fitNo == _fitNo && !IsDisposed)
            {
                // a file the import refuses (a ModLoader64 weapon) says what to do instead: trying again won't help
                ShowProblem($"Couldn't fit {Path.GetFileNameWithoutExtension(_name)} to {e.DisplayName}: {ex.Message}",
                    ex is Import.ImportRefusedException refused ? refused.Hint : "Press “Retry”, or choose another character at the top.", Fit);
                BuildOff("Saving is off until the model fits (see the message above the preview).");
            }
            return false;
        }
        if (plan == null || IsDisposed) { _host.UpdateProgress(bar, "Fit", 1, "replaced by a newer fit"); return false; }
        _unfitted = false;
        _host.UpdateProgress(bar, "Fit", 1, $"{plan.Mapping.BodyCoverage:P0} of the body mapped onto {e.DisplayName}");
        FillParts(plan);
        _rigText.Text = $"{plan.Mapping.BodyCoverage:P0} of the body mapped, scale ×{plan.Fitted.Scale:F2}\r\n" + Import.Rig.BoneMapper.Describe(plan.Mapping).Replace("\n", "\r\n");

        FitText(_rigText);
        ShowQuality(plan);
        // an edit of the game's own model should keep the game's weights: its hair/cloth physics drives those bones
        _looksLikeGameEdit = ImportPipeline.LooksLikeGameEdit(plan);
        _gameWeights.Checked = _session.GameWeights; _hardShadows.Checked = _session.HardShadows; _hardShadows.Enabled = !plan.Materials.SameCharacter;
        ShowGameWeightsHelp();

        // preview: the built model (its skeleton, cloth bones and weights) with the resolved materials
        ShowMaterials(plan);
        ShowTris();   // again, with the parts that stay grey
        ShowBoneRows(plan);
        StopTestClip();
        if (!await RebuildBuilt(newFit: true)) return false;                 // it says what went wrong; Build stays off
        if (!ReferenceEquals(_session.Plan, plan) || IsDisposed) return false;   // a newer fit finished meanwhile: it fills the rest
        // the parts the game would leave pieces of out were closed as the model was built: said once
        if (_session.Built?.Surfaces is { } surfaces && surfaces.Said != _surfaceFix) { _surfaceFix = surfaces.Said; if (_surfaceFix != null) _host.Log(_surfaceFix); }
        _quickParts = _session.Preview;
        MarkPart();

        // test animations: what the character does in play (idle, walk, run, jump, ...) first, then more of its own sets.
        // It starts standing idle as in play: the bind pose and the menus look right for models that break in play
        _clipPick.Items.Clear(); _clipPick.Items.Add("Standing still (no animation)");
        var offered = Import.Check.SwapCheck.PickClips(_catalog, e);
        foreach (var a in _catalog.ArchivesFor(e, includeCompatible: false).OrderBy(a => a.Name.StartsWith("Dm_")).Take(3))
            offered.AddRange(a.Clips.OrderBy(c => c.Name.Contains("Wait") ? 0 : c.Name.Contains("Walk") ? 1 : c.Name.Contains("Run") ? 2 : 3).Take(25).Select(c => new ClipRef(a, c)));
        foreach (var r in offered.DistinctBy(r => (r.Archive.Name, r.Clip.Name))) _clipPick.Items.Add(r);
        _clipPick.SelectedIndex = _clipPick.Items.Count > 1 ? 1 : 0;
        ShowVoiceToggle(plan.MadeFrom, e);
        if (_openPart != null) await OpenPart(_openPart, plan);   // still and marked again after a change in its row
        ShowUndo();
        if (!_session.Building) BuildOn();
        _ = RunChecks();
        return true;
    }

    /// The built model (GLOSSARY): the skeleton and weights the game file gets. The preview, the checks and Build all
    /// read this one; it's redone whenever a choice changes (fit, parts, corrections, game weights).
    /// False when making it failed (said in the screen, Build off); true otherwise, also when a newer one replaced it.
    /// The view and the test animation go on as they were, unless it is of a <paramref name="newFit"/>.
    async Task<bool> RebuildBuilt(bool newFit = false)
    {
        if (_session.Plan is not { } plan) return true;
        Import.Build.BuiltModel? b;
        try { b = await _session.Rebuild(); }
        catch (Exception ex)
        {
            _host.Log($"Couldn't build the skeleton and weights: {ex.Message}");
            if (!IsDisposed && ReferenceEquals(_session.Plan, plan))
            {
                // the preview would show an older model (or none) over an enabled Build: say it and keep Build off
                _builtFailed = true;
                ShowProblem($"Couldn't make the skeleton and weights for {Target?.DisplayName ?? plan.TargetName}: {ex.Message}", $"Press “Retry”, or change \"{MadeFromWords}\" or \"Use the game's skin weights\" (in More options).", Fit);
                BuildOff("Saving is off: the skeleton couldn't be made (see the message above the preview).");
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
        if (_vp == null) return true;
        var view = View();
        ShowingMine();
        await _host.ShowInViewport(_vp, preview);
        if (IsDisposed || !ReferenceEquals(_session.Preview, preview)) return true;
        _vp.Textures = MyTextures(plan);
        if (!newFit) { PutView(view); ShowTestFrame(); }
        _vp.Invalidate();
        _ = PictureTunics();
        return true;
    }

    (float Yaw, float Pitch, float Distance, System.Numerics.Vector3 Target)? View() => _vp is { Model: not null, Camera: var c } ? (c.Yaw, c.Pitch, c.Distance, c.Target) : null;
    void PutView((float Yaw, float Pitch, float Distance, System.Numerics.Vector3 Target)? v)
    {
        if (_vp == null || v is not { } c) return;
        (_vp.Camera.Yaw, _vp.Camera.Pitch, _vp.Camera.Distance, _vp.Camera.Target) = c;
    }

    /// The test animation's frame on whichever model is shown: yours as the saved mod plays it, the game's own as it is.
    void ShowTestFrame()
    {
        if (_vp == null || _test == null || (_outfitShown?.Model ?? (_showingGame ? _session.Plan?.Target : _session.Preview)) is not { } shown || !ReferenceEquals(_vp.Model, shown)) return;
        var pose = Pose.Bind(shown);
        float frame = TestFrame();
        _test.Sample(shown, frame, pose);
        PlayHair(shown, _test, pose, frame);
        _vp.SetPose(pose);
    }

    bool _showingGame;
    void ShowingMine() { _showingGame = false; if (_outfitShown != null) { _outfitShown = null; ShowOutfits(); } _compare.Text = CompareWords; if (_vp != null) _vp.HostShowsOther = false; }

    /// The preview shows the character the model replaces, or the model again.
    async Task Compare(bool game)
    {
        if (_vp == null || _session.Plan is not { } plan || _session.Preview is not { } mine) return;
        _vp.SetHighlight(null);
        var view = View();
        if (game) { ShowingMine(); _showingGame = _vp.HostShowsOther = true; _compare.Text = "Show your model"; } else ShowingMine();
        await _host.ShowInViewport(_vp, game ? plan.Target : mine);
        if (IsDisposed || _showingGame != game) return;
        _vp.Textures = game ? _host.GameTextures : MyTextures(plan);
        PutView(view);   // the same view of both, in the same animation
        ShowTestFrame();
        _vp.Invalidate();
        _clipNow.Text = game ? $"The game's {Target?.DisplayName}" : "";
    }

    void StopTestClip() { _clipPicks.Drop(); _test = null; _anim.Stop(); ShowPlaying(); _hairNote.Visible = false; }

    /// The test animation picked under the preview, played on the built model. A set that finishes loading after
    /// another animation was picked (or the model was rebuilt) is not started.
    async Task PlayTestClip()
    {
        StopTestClip();
        int ticket = _clipPicks.Begin();
        _vp?.SetHighlight(null);
        _clipNow.Text = "";
        if (_showingGame || _outfitShown != null) await Compare(false);
        var preview = _session.Preview;
        if (preview == null || _vp == null || !_clipPicks.IsCurrent(ticket)) return;
        if (_clipPick.SelectedItem is not ClipRef r) { _vp.SetPose(Pose.Bind(preview)); return; }
        var arc = await _host.LoadSet(r.Archive);
        if (!_clipPicks.IsCurrent(ticket) || IsDisposed || !ReferenceEquals(_session.Preview, preview)) return;
        var c = arc?.FindSkeletal(r.Clip.Name);
        if (c == null) return;
        _test = _session.AsInGame(c, r.Archive.Name);
        _pausedAt = -1; _from = 0;
        ShowTestFrame();
        _clock.Restart(); _anim.Start(); ShowPlaying();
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
            _partsList.Items.Add($"{obj}  ({tri:N0} triangles{(hid ? ", " + p.Source.WhyLeftOut(obj) : "")})", !p.LeftOut.Contains(obj));
        }
        _partsList.EndUpdate();
        _fillingParts = false;
        SayParts();
    }

    // ------------------------------------------------------------------ build

    /// What a finished build says in the screen: a title and one line per thing written (paths inside the mod), the
    /// build's problems and warnings.
    internal static (string Title, List<string> Lines) BuildSummary(ImportOutput o, ModTarget mod)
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
        lines.AddRange(Listed(o.Warnings).Select(w => $"⚠ {w}"));
        return ($"Saved into {mod.Name}", lines);
    }

    /// Every warning once, what is known to break a model in the game first (none is left out: the last ones used to be).
    internal static IEnumerable<string> Listed(IEnumerable<string> warnings) =>
        warnings.Distinct().OrderBy(w => w.StartsWith(ModelCheck, StringComparison.Ordinal) ? 0 : 1);
    const string ModelCheck = "model check:";

    /// What to do once it is saved.
    internal static string NextStep(ModTarget mod, bool modOn) =>
        modOn ? "Next: install it (the install pill at the top right of the main window, or Ctrl+I) and try it in game."
              : $"Next: turn \"{mod.Name}\" on in the Mods tab (it installs by itself) and try it in game.";

    void ShowResult(ImportOutput o, ModTarget mod, bool modOn, string? voice)
    {
        var (title, lines) = BuildSummary(o, mod);
        if (voice != null) lines.Add(voice);
        _next = NextStep(mod, modOn);
        if (o.Warnings.Any(w => w.StartsWith(ModelCheck, StringComparison.Ordinal))) _next += "\r\n⚠ The game may not show this model right: see “What was written”.";
        ShowDone(title, _next, lines);
        _savedEarly = _checking;
        SayChecks();
    }

    string _next = ""; bool _savedEarly;

    /// Saved while the movement checks still ran: the notice says so, and then what they found.
    void SayChecks()
    {
        if (!_savedEarly || !Saved.Visible) return;
        SayNext(_next + "\r\n" + (_checking ? "Still checking how it moves: what that finds is said here."
            : _session.Result == null ? "The check of how it moves didn't finish."
            : _findingCount > 0 ? "⚠ The check of how it moves found something: see the list on the left, then save again if you change anything."
            : "The check of how it moves found nothing wrong."));
        _savedEarly = _checking;
    }

    /// Beside Save while the checks run: it can be pressed, and what that means.
    void SayWait()
    {
        const string wait = "Still checking how it moves. You can save now or wait for the result.";
        if (_checking && SaveButton.Enabled && Loc.En(Why).Length == 0) Why.Text = wait;
        else if (!_checking && Loc.En(Why) == wait) Why.Text = "";
    }

    bool ModIsOn(ModTarget mod) =>
        _studio.Library.Mods.FirstOrDefault(m => Workspace.PathsEqual.Same(m.Folder, mod.Root)) is { Enabled: true };

    internal async Task BuildInto(ModTarget mod, bool quiet)
    {
        if (_session.Plan is not { } plan || _session.Building || _saving) return;
        // the newest fit or its skeleton and weights failed: the plan held is an older one, and its problem stays up
        if (_unfitted || _builtFailed) return;
        _lastMod = mod;
        HideProblem();
        if (!quiet) Saved.Visible = false;
        string doing = $"Saving to {mod.Name}";
        BuildOff($"{doing}…", doing);
        Saving(true);
        string? voiceFrom = _voiceOffered && _session.Settings.Voice ? VoiceSourceFor(plan.MadeFrom, plan.TargetName) : null, voice = null;
        _host.Log($"Building {_name} as {plan.TargetName} ({_session.Settings.TrianglesFor(plan):N0} triangles) into {mod.Name}");
        int bar = _host.BeginProgress("Build");
        Task<ModWriteSession> Open() => _host.OpenWrite(mod, $"the import of {_name}");
        bool changed = false;
        try
        {
            var outp = await _session.Save(mod, Open, Bar(bar, "Build", here: doing), async (_, cancel) => { changed = true; if (voiceFrom != null) voice = await ApplyVoiceSwap(voiceFrom, plan.TargetName, mod, cancel); });
            _host.UpdateProgress(bar, "Build", 1, "done");
            _host.Log($"Converted model: {outp.ModelFile}");
            foreach (var t in outp.TextureFiles) _host.Log($"  texture: {t}");
            if (outp.Removed.Count > 0) _host.Log($"  removed {outp.Removed.Count} file(s) the previous build of this character left behind (kept in Backups…)");
            _host.Log($"  {outp.Triangles:N0} triangles, {outp.Lods} LODs; RESTBL entry needed {outp.RequiredRestbl:N0} bytes (written when you install).");
            foreach (var i in outp.Issues) _host.Log("  " + i);
            if (outp.ClothFile != null) _host.Log("  cloth: " + outp.ClothFile);
            foreach (var nt in outp.Notes) _host.Log("  " + nt);
            foreach (var w in Listed(outp.Warnings)) _host.Log("  warning: " + w);
            if (!IsDisposed) ShowClipList(outp, mod);   // the clip check's list (Fit.ClipStep), under the checks
            RememberSettings();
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
                if (Saved.Visible && !IsDisposed) ShowResult(outp, mod, on, voice);   // a rebuild after a save: the result shown is this one
                // a build never installs by itself: the install pill counts the change, Install puts it in the game
                if (on) _host.Log("  the mod is on: install to put the new build in the game.");
            }
        }
        catch (OperationCanceledException)
        {
            _host.UpdateProgress(bar, "Build", 0, "cancelled"); _host.Log($"Save cancelled: {mod.Name} is as it was.");
            if (!IsDisposed) _clipNow.Text = $"Save cancelled: {mod.Name} is as it was.";
        }
        catch (Exception ex)
        {
            _host.UpdateProgress(bar, "Build", 0, "failed"); _host.Log($"Build failed: {ex.Message}");
            if (!IsDisposed) ShowProblem($"Saving to {mod.Name} failed: {ex.Message}", "The mod is as it was. Press “Retry”, or choose another mod at the top.", () => BuildInto(mod, quiet: false));
        }
        finally
        {
            if (changed) _host.ModsChanged();
            _saving = false;
            if (!IsDisposed) { Saving(false); BuildOn(); }
        }
        if (_session.ReadAgain && !IsDisposed) { _session.ReadAgain = false; _ = ReloadAfterSave(); }   // the file was saved meanwhile
    }

    /// While a save runs nothing on the left can be changed, and Cancel and its progress stand where Save was.
    void Saving(bool on)
    {
        _saving = on;
        CloseFlyout();
        SideBox.Enabled = _fileTile.Enabled = _whoTile.Enabled = _intoTile.Enabled = !on;
        SaveButton.Visible = CloseButton.Enabled = !on;
        _cancelSave.Visible = _cancelSave.Enabled = _progress.Visible = on;
        _progress.Value = 0;
        ShowUndo();
    }

    // ------------------------------------------------------------------ closing

    internal const string CloseVerb = "Close without saving", SaveVerb = "Save and close";

    /// Shows a question and returns the answer pressed (null: Cancel). Tests answer without showing it.
    internal Func<Shell2.ConfirmDialog, string?> Ask { get; set; } = null!;

    /// Never over a running save, and not over unsaved changes without asking.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing) return;
        if (_saving) { e.Cancel = true; Why.Text = "Still saving: it closes when that's done, or press Cancel first."; return; }
        if (_leaving || !_session.Unsaved) return;
        using var q = Shell2.Confirm.Build(null, "Close without saving?", $"Your changes to {_name} aren't in a mod yet.", SaveVerb, CloseVerb);
        string? answer = Ask(q);
        if (answer == CloseVerb) return;
        e.Cancel = true;
        if (answer == SaveVerb) BeginInvoke(async () => { await SaveClicked(); if (!IsDisposed && !_session.Unsaved) { _leaving = true; Close(); } });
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
        if ((!_watch.Checked && !asked) || Target == null) return;
        if (_saving || _session.Reloading) { _session.ReadAgain = true; return; }   // read when that is done
        string file = Path.GetFileName(_session.WatchFile!);
        try
        {
            _host.Log($"{file} changed: reloading");
            int bar = _host.BeginProgress("Reload");
            if (!await _session.Reload(Bar(bar, "Reload", 0.9))) return;
            _host.UpdateProgress(bar, "Reload", 1, $"{_session.Source.TriangleCount:N0} triangles");
            // a refit that failed says so over the preview: the mod keeps its last good build
            if (!await Fit()) return;
            if (_rebuildOnSave.Checked && _lastMod != null) await BuildInto(_lastMod, quiet: true);
            else if (_rebuildOnSave.Checked) _host.Log("  build into a mod once; later saves rebuild it automatically");
        }
        catch (Exception ex)
        {
            _host.Log($"Couldn't reload {file}: {ex.Message} (it may still be saving; save again to retry)");
            if (!IsDisposed) ShowProblem($"Couldn't reload {file}: {ex.Message}", "It may still be saving: save it again, or click “Retry”.", () => ReloadAfterSave(asked: true));
        }
        if (_session.ReadAgain && !_saving && !_session.Reloading && !IsDisposed) { _session.ReadAgain = false; await ReloadAfterSave(); }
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
        if (_saving || IsDisposed) return false;   // not while a save runs
        string? builtInto = Result?.Mod.Name;
        if (_session.Unsaved || builtInto != null)
        {
            using var q = ReplaceQuestion(_name, Path.GetFileName(file), _session.Unsaved, builtInto);
            if ((ask ?? Ask)(q) != ReplaceVerb) return false;
        }
        DroppedFile = file; _leaving = true;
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
        _voice.Visible = _voiceOffered = src != null;
        if (src != null && _voice.Controls.OfType<Label>().FirstOrDefault() is { } label)
            label.Text = $"Replace Link's voice with {_catalog.Get(src)?.DisplayName ?? src}'s";
    }

    /// After a model build: Link's voice cues <- the closest clips of the source character's voice bank, into the same mod.
    /// Returns the line the build's result shows.
    async Task<string> ApplyVoiceSwap(string sourceId, string targetId, ModTarget mod, CancellationToken cancel)
    {
        string was = Loc.En(Why);
        try
        {
            var actors = _catalog.Get(sourceId)?.Actors;
            var vplan = await Task.Run(() => Sound.VoiceSwap.Plan(_studio, sourceId, targetId, Sound.VoiceSwap.DefaultLanguage, actors));
            var waiting = Sound.ModSoundBanks.OpenAsync(mod.Root, cancel);   // Cancel ends the wait
            if (!waiting.IsCompleted)
            {
                const string wait = "Waiting for another change to this mod's sounds to finish…";
                _host.Log("Voice: " + wait);
                if (!IsDisposed) Why.Text = wait;
            }
            Sound.VoiceSwapResult res;
            using (var banks = await waiting)
            {
                if (!IsDisposed) Why.Text = was;
                res = await Task.Run(() => banks.Voice(_studio, vplan, Sound.VoiceSwap.VoiceName(vplan.Bank.Name)).Commit().Voice!);
            }
            _host.Log("Voice: " + vplan.Summary());
            _host.Log($"  wrote {vplan.BarsPath} and {res.Written.Count - 1} stream file(s) from {vplan.Bank.Name}");
            if (res.Removed.Count > 0) _host.Log($"  removed {res.Removed.Count} voice file(s) the previous voice swap left behind (kept in Backups…)");
            return $"Voice: Link's voice replaced with {_catalog.Get(sourceId)?.DisplayName ?? sourceId}'s ({res.Written.Count} files).";
        }
        catch (OperationCanceledException) { _host.Log("Voice not replaced: cancelled while it waited for the mod's sounds."); return "⚠ Voice not replaced: cancelled while it waited for the mod's sounds."; }
        catch (Exception ex) { _host.Log($"Voice not replaced: {ex.Message}"); return $"⚠ Voice not replaced: {ex.Message}"; }
        finally
        {
            if (!IsDisposed && Loc.En(Why) != was && Loc.En(Why).StartsWith("Waiting for another change", StringComparison.Ordinal)) Why.Text = was;
        }
    }
}
