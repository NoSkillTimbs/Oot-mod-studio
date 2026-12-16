using System.Drawing.Drawing2D;
using System.Globalization;
using OotModStudio.Gui.Shell2;
using OotModStudio.Sound.Audio;

namespace OotModStudio.Gui.Audio;

/// Characters › Audio: every sound of the game by category, as Ship of Harkinian's audio
/// editor has it. Top to bottom: the search box; Randomize all, Reset all, Lock all, Unlock all; the animation the
/// selected sound goes with (or "Not tied to an animation"); the list; what is changed, Import a file…, Save choices
/// and Save to <mod>.
/// The list (<see cref="AudioList"/>) folds by category (with Randomize, Reset, Lock, Unlock on each header) and by
/// group; a sound's row has its plain name (the game's ID in the tooltip), ▶ the original, ▷ the pick, ↺ reset,
/// ⤮ randomize, the lock, and under them the pick as a drop-down of the sounds of a compatible kind.
/// A view over <see cref="AudioEditorModel"/>: it calls the model, raises events for what needs files (play, import,
/// save, apply, the preview; MainForm.AudioEditor.cs) and reads nothing itself. Sizes come from L and S (Metrics).
///
/// Two of these show the same model (1.5.2): Characters › Audio (<see cref="Origin"/> "characters", with the
/// "Only the characters in this swap" switch over the list, on by default) and the Audio tab ("audio-tab", every
/// sound). Each panel's edits are marked with its origin, so an Apply from one can warn about sounds the other set.
public sealed class AudioEditorPanel : Panel
{
    AudioEditorModel? _model;
    readonly Random _random = new();
    readonly OwnedToolTip _tips = new();

    /// Which tab this panel's edits come from (AudioOrigin).
    public string Origin { get; init; } = AudioOrigin.Characters;

    /// "Only the characters in this swap": on, the list shows <see cref="Scope"/>'s sounds only; off, every sound.
    /// Shown only when <see cref="ScopeShown"/> (Characters › Audio).
    public ToggleField OnlyInvolved { get; } = new("Only the characters in this swap", true) { AccessibleName = "Only the characters in this swap" };
    /// What the list shows: "Young Link and Dampé · 3,602 sounds (filter on)".
    public Label ScopeLine { get; } = new() { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Tag = "muted", TextAlign = ContentAlignment.MiddleLeft };
    AudioScope? _scope;
    bool _scopeShown;
    /// The switch was turned (by the user, or <see cref="SetOnlyInvolved"/>).
    public event Action<bool>? OnlyInvolvedChanged;

    /// The switch and its line over the search box (Characters › Audio only).
    public bool ScopeShown { get => _scopeShown; set { _scopeShown = value; OnlyInvolved.Visible = ScopeLine.Visible = value; SyncScope(); PerformLayout(); } }

    /// The characters involved and their sounds (null: not known yet, every sound shows).
    public AudioScope? Scope => _scope;

    /// The characters involved and their sounds; null with <paramref name="note"/> (why there is none: no character
    /// picked, or it couldn't be worked out), every sound then shows.
    public void SetScope(AudioScope? scope, string? note = null)
    {
        if (IsHandleCreated && InvokeRequired) { BeginInvoke(() => SetScope(scope, note)); return; }
        _scope = scope;
        _scopeNote = note;
        SyncScope();
    }
    string? _scopeNote;

    /// The animation strip (the clips the selected sound goes with): Characters › Audio only (the Audio tab has no preview).
    public bool ShowsAnimations
    {
        get => _animations;
        set { _animations = value; foreach (var c in new Control[] { AnimationLabel, Clips, AnimationNote }) if (!value) c.Visible = false; PerformLayout(); }
    }
    bool _animations = true;

    /// Turns the switch without a click (a remembered setting, tests).
    public void SetOnlyInvolved(bool on)
    {
        if (OnlyInvolved.Checked == on) return;
        OnlyInvolved.Checked = on;
        SyncScope();
        OnlyInvolvedChanged?.Invoke(on);
    }

    /// The list's filter and the line follow the switch and the scope.
    void SyncScope()
    {
        bool filter = _scopeShown && OnlyInvolved.Checked && _scope != null;
        List.Only = filter ? _scope!.Cues : null;
        if (!_scopeShown) return;
        int all = _model?.Catalog.Entries.Count ?? 0;
        ScopeLine.Text = _model == null ? "" : _scope == null ? (_scopeNote ?? (OnlyInvolved.Checked ? "Finding the characters in this swap…" : $"All sounds · {all:N0} (filter off)"))
            : OnlyInvolved.Checked ? $"{_scope.Who} · {_scope.Cues.Count:N0} sound{(_scope.Cues.Count == 1 ? "" : "s")} (filter on)"
            : $"All sounds · {all:N0} (filter off; {_scope.Who}: {_scope.Cues.Count:N0})";
        _tips.SetToolTip(ScopeLine, _scope == null ? "" : $"The characters in this swap: {_scope.Who}. Their voices and their own sounds are listed with the filter on.");
    }

    /// The edits about to be made are this panel's (the model is shared with the other tab's panel).
    internal void Claim() { if (_model != null) _model.EditOrigin = Origin; }

    /// The sounds the list can show: the scope's with the filter on, else every sound.
    internal IEnumerable<AudioEntry> InScope(IEnumerable<AudioEntry> entries) => entries.Where(e => VoiceLanguages.Shows(e) && (List.Only is not { } only || only.Contains(e.Cue)));

    /// Which voice languages are listed (a folding box under the search).
    public VoiceLanguageBox Languages { get; } = new();

    public TextBox Search { get; } = new() { PlaceholderText = "Search sounds (name, group or game ID)" };
    public Button RandomizeAll { get; }
    public Button ResetAll { get; }
    public Button LockAll { get; }
    public Button UnlockAll { get; }
    public Label AnimationLabel { get; } = new() { Text = "Animation", AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
    /// The clips the selected sound goes with; hidden for a sound with none (<see cref="AnimationNote"/> says so).
    public ComboBox Clips { get; } = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    public Label AnimationNote { get; } = new() { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Tag = "muted", TextAlign = ContentAlignment.MiddleLeft };
    public AudioList List { get; }
    public Label Summary { get; } = new() { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Tag = "muted", TextAlign = ContentAlignment.MiddleLeft };
    public Button ImportFile { get; }
    public Button SaveChoices { get; }
    public Button ApplyNow { get; }

    /// ▶ / ▷ and the player bar: the sound and what to play for it (its original, or a pick).
    public event Action<AudioEntry, AudioPick>? PlayRequested;
    public event Action<AudioEntry>? ImportRequested;

    /// "Export .wav…" for the selected sound.
    public event Action<AudioEntry>? ExportRequested;
    public Button ExportWav { get; }
    /// "Export all…": every sound of the listed languages.
    public event Action<IReadOnlyList<AudioEntry>>? ExportAllRequested;
    public Button ExportAll { get; }
    public event Action? SaveClicked;
    public event Action? ApplyClicked;
    public event Action<AudioEntry?>? SelectedChanged;
    public event Action<SoundClip>? ClipPicked;

    public AudioEditorPanel()
    {
        static Button Make(string text, string tip, OwnedToolTip tips) { var b = new Button { Text = text, UseMnemonic = false, AutoSize = false }; tips.SetToolTip(b, tip); return b; }
        RandomizeAll = Make("Randomize all", "A random sound of the same kind for every sound not locked.", _tips);
        ResetAll = Make("Reset all", "Every sound not locked back to the game's own.", _tips);
        LockAll = Make("Lock all", "Randomize and Reset leave every sound alone.", _tips);
        UnlockAll = Make("Unlock all", "Randomize and Reset may change every sound again.", _tips);
        ImportFile = Make("Import a file…", $"Use a music or sound file for the selected sound ({AudioImport.ExtensionsText}), made into the game's format.", _tips);
        ExportWav = Make("Export .wav…", "Saves the game's own sound as a .wav file (cutscene mixes keep their 6 channels).", _tips);
        ExportAll = Make("Export all…", "Saves every sound of the listed voice languages as .wav files, in folders by category.", _tips);
        SaveChoices = Make("Save choices", "Keeps these choices in the working mod (.audio-choices.json).", _tips);
        ApplyNow = Make("Save to…", "Saves the changed sounds into the mod under Into: at the top; Install puts them in the game.", _tips);
        _tips.SetToolTip(Clips, "The animations this sound goes with: pick one to watch it in the preview.");
        List = new AudioList(this);

        // "all": every sound the list can show (with the filter on, the characters' only)
        RandomizeAll.Click += (_, _) => Do(m => m.RandomizeAll(InScope(m.Catalog.Entries).Select(e => e.Cue), _random.Next()));
        ResetAll.Click += (_, _) => Do(m => m.ResetAll(InScope(m.Catalog.Entries).Select(e => e.Cue)));
        LockAll.Click += (_, _) => Do(m => m.LockAll(InScope(m.Catalog.Entries).Select(e => e.Cue), true));
        UnlockAll.Click += (_, _) => Do(m => m.LockAll(InScope(m.Catalog.Entries).Select(e => e.Cue), false));
        OnlyInvolved.CheckedChanged += (_, _) => { SyncScope(); OnlyInvolvedChanged?.Invoke(OnlyInvolved.Checked); };
        ImportFile.Click += (_, _) => { if (List.Selected is { } e) ImportRequested?.Invoke(e); };
        ExportWav.Click += (_, _) => { if (List.Selected is { } e) ExportRequested?.Invoke(e); };
        ExportAll.Click += (_, _) => { if (_model is { } m) ExportAllRequested?.Invoke(m.Catalog.Entries.Where(VoiceLanguages.Shows).ToList()); };
        Languages.Changed += () =>
        {
            List.Recount();
            if (List.Selected is { } sel && !VoiceLanguages.Shows(sel)) List.Select(null, reveal: false);
            PerformLayout();
        };
        SaveChoices.Click += (_, _) => SaveClicked?.Invoke();
        ApplyNow.AutoEllipsis = true;
        ApplyNow.TextChanged += (_, _) => PerformLayout();   // its text names the mod
        ApplyNow.Click += (_, _) => ApplyClicked?.Invoke();
        var searchSoon = new System.Windows.Forms.Timer { Interval = 250 };
        searchSoon.Tick += (_, _) => { searchSoon.Stop(); List.FilterSoon(Search.Text); };
        Search.TextChanged += (_, _) => { searchSoon.Stop(); searchSoon.Start(); };
        Disposed += (_, _) => searchSoon.Dispose();
        Clips.SelectedIndexChanged += (_, _) => { if (Clips.SelectedItem is ClipItem c) { CurrentClip = c.Clip; ClipPicked?.Invoke(c.Clip); } };
        List.SelectedChanged += e => { SyncEnabled(); SelectedChanged?.Invoke(e); };

        Controls.AddRange([OnlyInvolved, ScopeLine, Search, RandomizeAll, ResetAll, LockAll, UnlockAll, AnimationLabel, Clips, AnimationNote, Languages, List, Summary, ImportFile, ExportWav, ExportAll, SaveChoices, ApplyNow]);
        OnlyInvolved.Visible = ScopeLine.Visible = false;
        SetModel(null, "Reading the game's sounds…");
    }

    sealed record ClipItem(SoundClip Clip, string Text) { public override string ToString() => Text; }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { if (_model != null) _model.Changed -= ModelChanged; _tips.Dispose(); }
        base.Dispose(disposing);
    }

    // ------------------------------------------------------------------ what it shows

    public AudioEditorModel? Model => _model;
    internal OwnedToolTip Tips => _tips;

    /// Shows <paramref name="model"/>; null with <paramref name="note"/> ("Reading the game's sounds…", "Set the game
    /// dump in Settings first") in its place.
    public void SetModel(AudioEditorModel? model, string? note = null)
    {
        // always on the window's thread (a control's window is made on the thread that first shows it)
        if (IsHandleCreated && InvokeRequired) { BeginInvoke(() => SetModel(model, note)); return; }
        // the same model again (after a Save or an Apply): the counts follow; the selection and the Animation box stay
        // (review AUD-B4: it went back to "Looking for its animations…" with an empty list)
        if (model != null && ReferenceEquals(model, _model)) { ModelChanged(); SyncScope(); return; }
        if (_model != null) _model.Changed -= ModelChanged;
        _model = model;
        if (model != null) model.Changed += ModelChanged;
        List.SetModel(model, note);
        SyncScope();
        SetClips(null);
        SyncEnabled();
        SyncSummary();
        PerformLayout();
    }

    void ModelChanged()
    {
        if (IsDisposed) return;
        if (IsHandleCreated && InvokeRequired) { try { BeginInvoke(ModelChanged); } catch (InvalidOperationException) { } return; }
        List.Recount();   // the headers' "N · M changed" (Randomize all, Reset all, Import… change many at once)
        SyncEnabled();
        SyncSummary();
    }

    void Do(Action<AudioEditorModel> act)
    {
        if (_model is not { } m) return;
        Claim();
        act(m);
    }

    internal void Play(AudioEntry e, AudioPick pick) => PlayRequested?.Invoke(e, pick);
    internal void ImportFileFor(AudioEntry e) => ImportRequested?.Invoke(e);
    internal int NextSeed() => _random.Next();

    /// The clips for the selected sound: null while they are read ("…"), empty for "Not tied to an animation".
    public void SetClips(IReadOnlyList<SoundClip>? clips, string? who = null)
    {
        if (IsHandleCreated && InvokeRequired) { BeginInvoke(() => SetClips(clips, who)); return; }
        CurrentClip = null;
        Clips.BeginUpdate();
        Clips.Items.Clear();
        if (clips is { Count: > 0 })
            foreach (var c in clips) Clips.Items.Add(new ClipItem(c, $"{(who != null ? who + ": " : "")}{c.Clip}"));
        Clips.EndUpdate();
        bool has = clips is { Count: > 0 };
        Clips.Visible = has && _animations;
        AnimationNote.Visible = !has && _animations;
        AnimationNote.Text = List.Selected == null ? "Pick a sound to see what it goes with" : clips == null ? "Looking for its animations…" : "Not tied to an animation";
        PerformLayout();
    }

    /// The clip last picked in the animation list (null after another sound is picked, until one is).
    public SoundClip? CurrentClip { get; private set; }

    /// Picks the clip at <paramref name="index"/> in the animation list (raises ClipPicked).
    public void PickClip(int index) { if (index >= 0 && index < Clips.Items.Count) Clips.SelectedIndex = index; }

    void SyncEnabled()
    {
        bool has = _model != null;
        foreach (var c in new Control[] { Search, RandomizeAll, ResetAll, LockAll, UnlockAll, List, OnlyInvolved }) c.Enabled = has;
        ImportFile.Enabled = has && List.Selected != null;
        ExportWav.Enabled = List.Selected != null;   // with no working mod, the import asks for one
        SaveChoices.Enabled = has && _model!.Dirty;
        ApplyNow.Enabled = has;
        ExportAll.Enabled = has;
    }

    void SyncSummary()
    {
        if (_model is not { } m) { Summary.Text = ""; return; }
        int n = m.ChangedCount, locked = m.Choices.Sounds.Count(kv => kv.Value.Locked);
        Summary.Text = (n == 0 ? "Every sound is the game's own" : n == 1 ? "1 sound changed" : $"{n:N0} sounds changed")
                       + (locked > 0 ? $" · {locked:N0} locked" : "") + (m.Dirty ? " · not saved" : "");
    }

    // ------------------------------------------------------------------ layout (L and S only)

    int L => Metrics.L(this);
    int S => Metrics.S(this);
    int ButtonH => Metrics.Lines(this, 1.75);

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); PerformLayout(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); }

    int WidthOf(Control c) => TextRenderer.MeasureText(c.Text, c.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width + 2 * L;

    int Flow(IEnumerable<Control> items, int x0, int y, int w, bool place)
    {
        int s = S, h = ButtonH, x = 0, lines = 0;
        foreach (var c in items)
        {
            int cw = Math.Min(w, WidthOf(c));
            if (lines == 0) lines = 1;
            else if (x + cw > w) { x = 0; lines++; }
            if (place) c.SetBounds(x0 + x, y + (lines - 1) * (h + s / 2), cw, h);
            x += cw + s;
        }
        return lines == 0 ? 0 : lines * h + (lines - 1) * (s / 2);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int s = S, l = L, h = ButtonH;
        int x = s, w = Math.Max(10, ClientSize.Width - 2 * s), y = s;
        if (_scopeShown)
        {
            var ps = OnlyInvolved.GetPreferredSize(new Size(w, 0));
            OnlyInvolved.SetBounds(x, y, Math.Min(w, ps.Width), ps.Height);
            y += ps.Height;
            ScopeLine.SetBounds(x, y, w, l + s / 2);
            y += l + s / 2 + s / 2;
        }
        Search.SetBounds(x, y, w, Math.Max(Search.PreferredHeight, h - s / 2));
        y += Search.Height + s;
        int box = Languages.HeightFor(w);
        Languages.SetBounds(x, y, w, box);
        y += box + s;
        y += Flow([RandomizeAll, ResetAll, LockAll, UnlockAll], x, y, w, true) + s;
        if (_animations)
        {
            int lw = TextRenderer.MeasureText(AnimationLabel.Text, AnimationLabel.Font).Width + s;
            AnimationLabel.SetBounds(x, y, lw, h);
            Clips.SetBounds(x + lw, y + (h - Clips.Height) / 2, w - lw, Clips.Height);
            AnimationNote.SetBounds(x + lw, y, w - lw, h);
            y += h + s;
        }
        // the footer, from the bottom up
        int fh = Flow([ImportFile, ExportWav, ExportAll, SaveChoices, ApplyNow], x, 0, w, false);
        int fy = ClientSize.Height - s - fh;
        Flow([ImportFile, ExportWav, ExportAll, SaveChoices, ApplyNow], x, fy, w, true);
        Summary.SetBounds(x, fy - s / 2 - l, w, l);
        List.SetBounds(x, y, w, Math.Max(3 * l, Summary.Top - s / 2 - y));
    }
}

/// The audio editor's list: folding categories and groups over thousands of sounds, painted by hand (only the rows on
/// screen are drawn; the 13,000-odd sound effects would be far too many controls). A header folds open or shut where
/// it is: the list never scrolls by itself when one is clicked (closing one near the end leaves room below rather than
/// pulling the rows down).
public sealed class AudioList : Control
{
    public enum Kind { Category, Group, Sound }

    /// One line of the list.
    public sealed record Row(Kind Kind, AudioCategory Category, string Group, AudioEntry? Entry, int Count, int Changed, int Top, int Height)
    {
        public string Key => Kind == Kind.Category ? Category.ToString() : $"{Category}|{Group}";
    }

    /// What a click on a row lands on.
    public enum Hit { None, Header, Name, PlayOriginal, PlayPick, Reset, Randomize, Lock, PickBox, HeadRandomize, HeadReset, HeadLock, HeadUnlock }

    readonly AudioEditorPanel _panel;
    readonly VScrollBar _bar = new() { Dock = DockStyle.Right, SmallChange = 20 };
    AudioEditorModel? _model;
    string? _note;
    string _filter = "";
    SoundIndex.Block[]? _matched;          // the filter's matches (null: the whole catalog)
    IReadOnlySet<string>? _only;           // the sounds the list may show (null: every sound)
    CancellationTokenSource? _search;      // the search running in the background
    readonly HashSet<string> _open = new(StringComparer.Ordinal);
    List<Row> _rows = [];
    int _scroll;
    /// The height the list scrolls over, which keeps a fold's room below ("a fold never moves what's above it"), the
    /// Voices rows' rule too.
    readonly FoldScroll _fold = new();
    AudioEntry? _selected;
    (int Row, Hit Hit) _hover = (-1, Hit.None);
    readonly OwnedToolTip _tip = new() { InitialDelay = 500 };
    string _tipText = "";

    public event Action<AudioEntry?>? SelectedChanged;

    internal AudioList(AudioEditorPanel panel)
    {
        _panel = panel;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.Outline;
        AccessibleName = "Sounds";
        Controls.Add(_bar);
        _bar.Scroll += (_, e) => { ScrollTo(e.NewValue, user: true); };
        Theme.Changed += ThemeChanged;
    }

    void ThemeChanged() { if (!IsDisposed) Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= ThemeChanged; _tip.Dispose(); _bold?.Dispose(); _bold = null; _search?.Cancel(); Picker?.Close(); }
        base.Dispose(disposing);
    }

    // ------------------------------------------------------------------ state

    public IReadOnlyList<Row> Rows => _rows;
    public int ScrollOffset => _scroll;

    /// Only these sounds are listed (Characters › Audio's "Only the characters in this swap"); null: every sound.
    /// The headers count only them; the selected sound stays selected only when it is one of them.
    public IReadOnlySet<string>? Only
    {
        get => _only;
        set
        {
            if (ReferenceEquals(_only, value)) return;
            _only = value;
            Rebuild();
            if (_selected != null && value != null && !value.Contains(_selected.Cue)) Select(null, reveal: false);
            ScrollTo(Math.Min(_scroll, Math.Max(0, _fold.Extent - ViewHeight)));
        }
    }
    public AudioEntry? Selected => _selected;

    /// The search shown. Set: matched at once on this thread (fast: one lowercase key per sound, made once per
    /// catalog). The search box uses <see cref="FilterSoon"/>, which matches on a pool thread.
    public string Filter
    {
        get => _filter;
        set
        {
            value = value?.Trim() ?? "";
            _search?.Cancel(); _search = null;
            if (value == _filter) return;
            ShowMatches(value, _model == null || value.Length == 0 ? null : SoundIndex.For(_model.Catalog).Match(value, CancellationToken.None));
        }
    }

    /// A search is being matched in the background (<see cref="FilterSoon"/>).
    public bool Searching => _search != null;

    /// How long the last rebuild of the rows held the window's thread (ms).
    public double LastRebuildMs { get; private set; }

    /// The search box's search: matched over the catalog on a pool thread, then shown (only the rows of the result
    /// are made, on this thread). A newer search, or <see cref="Filter"/>, drops an older one still running.
    public void FilterSoon(string text)
    {
        string q = text?.Trim() ?? "";
        _search?.Cancel(); _search = null;
        if (_model is not { } m || q.Length == 0 || !IsHandleCreated) { Filter = q; return; }
        if (q == _filter) return;
        var cts = _search = new CancellationTokenSource();
        var index = SoundIndex.For(m.Catalog);
        Task.Run(() => index.Match(q, cts.Token), cts.Token).ContinueWith(t =>
        {
            if (t.Status != TaskStatus.RanToCompletion || cts.IsCancellationRequested || IsDisposed) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (cts.IsCancellationRequested || IsDisposed || _search != cts || !ReferenceEquals(_model, m)) return;
                    _search = null;
                    ShowMatches(q, t.Result);
                });
            }
            catch (InvalidOperationException) { }   // the window is gone
        }, TaskScheduler.Default);
    }

    void ShowMatches(string filter, SoundIndex.Block[]? matched)
    {
        _filter = filter;
        _matched = filter.Length == 0 ? null : matched;
        Rebuild();
        ScrollTo(0);
    }

    internal void SetModel(AudioEditorModel? model, string? note)
    {
        _search?.Cancel(); _search = null;
        _model = model;
        _note = note;
        if (model == null) _selected = null;
        _matched = model == null || _filter.Length == 0 ? null : SoundIndex.For(model.Catalog).Match(_filter, CancellationToken.None);
        Rebuild();
    }

    /// The model changed (a pick, a lock, Randomize, Reset…): the counts on the headers are made again.
    internal void Recount() => Rebuild();

    /// The sounds shown (open categories and groups, the filter's), in list order: Previous and Next step through these.
    public IEnumerable<AudioEntry> VisibleSounds => _rows.Where(r => r.Kind == Kind.Sound).Select(r => r.Entry!);

    /// Opens or closes a category or group. The rows above it don't move and the scroll stays: the header is where it
    /// was on screen.
    public void Toggle(string key)
    {
        if (!_open.Remove(key)) _open.Add(key);
        Rebuild();   // the list keeps the room below if it got shorter, so nothing has to move up (FoldScroll)
    }

    public void Select(AudioEntry? e, bool reveal = true)
    {
        if (e != null && reveal)
        {
            bool changed = _open.Add(e.Category.ToString()) | _open.Add($"{e.Category}|{e.Group}");
            if (changed) Rebuild();
            int i = _rows.FindIndex(r => r.Entry == e);
            if (i >= 0)
            {
                var r = _rows[i];
                if (r.Top < _scroll) ScrollTo(r.Top);
                else if (r.Top + r.Height > _scroll + ViewHeight) ScrollTo(r.Top + r.Height - ViewHeight);
            }
        }
        if (ReferenceEquals(_selected, e)) { Invalidate(); return; }
        _selected = e;
        Invalidate();
        SelectedChanged?.Invoke(e);
    }

    // ------------------------------------------------------------------ rows

    int L => Metrics.L(this);
    int S => Metrics.S(this);
    int CategoryH => Metrics.Lines(this, 1.9);
    int GroupH => Metrics.Lines(this, 1.5);
    int Btn => L + S / 2;
    int SoundH => 2 * Btn + S;
    int ViewHeight => Math.Max(1, ClientSize.Height);

    /// The rows from the matches (or the whole catalog, grouped once per catalog): a header per category and group
    /// with its counts, and a row per sound only for the groups that are open.
    void Rebuild()
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var rows = new List<Row>();
        int y = 0;
        if (_model != null)
        {
            bool searching = _filter.Length > 0;
            var blocks = searching ? _matched ?? [] : SoundIndex.For(_model.Catalog).All;
            int catH = CategoryH, groupH = GroupH, soundH = SoundH;
            var only = _only;
            bool In(AudioEntry e) => VoiceLanguages.Shows(e) && (only == null || only.Contains(e.Cue));
            foreach (var b in blocks)
            {
                int count = 0, changed = 0;
                foreach (var g in b.Groups) foreach (var e in g.Entries) { if (!In(e)) continue; count++; if (_model.IsChanged(e.Cue)) changed++; }
                if (count == 0) continue;
                rows.Add(new Row(Kind.Category, b.Category, "", null, count, changed, y, catH)); y += catH;
                if (!searching && !_open.Contains(b.Category.ToString())) continue;
                foreach (var g in b.Groups)
                {
                    int gn = 0, gc = 0;
                    foreach (var e in g.Entries) { if (!In(e)) continue; gn++; if (_model.IsChanged(e.Cue)) gc++; }
                    if (gn == 0) continue;
                    rows.Add(new Row(Kind.Group, b.Category, g.Name, null, gn, gc, y, groupH)); y += groupH;
                    if (!(searching && gn <= 200) && !_open.Contains($"{b.Category}|{g.Name}")) continue;
                    foreach (var e in g.Entries) { if (!In(e)) continue; rows.Add(new Row(Kind.Sound, b.Category, g.Name, e, 1, 0, y, soundH)); y += soundH; }
                }
            }
        }
        LastRebuildMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        _rows = rows;
        _fold.Layout(y, _scroll, ViewHeight);
        SyncBar();
        Invalidate();
    }

    void SyncBar()
    {
        int extent = _fold.Extent;
        int max = Math.Max(0, extent - ViewHeight);
        if (_scroll > max) _scroll = max;
        _bar.Maximum = Math.Max(0, extent - 1);
        _bar.LargeChange = ViewHeight;
        _bar.SmallChange = Math.Max(1, SoundH / 2);
        _bar.Value = Math.Clamp(_scroll, 0, Math.Max(0, _bar.Maximum));
        _bar.Visible = extent > ViewHeight;
    }

    void ScrollTo(int y, bool user = false)
    {
        // the room left below after a fold goes once the user scrolls up past it
        y = _fold.ScrollTo(y, _scroll, ViewHeight, user);
        if (y == _scroll) return;
        _scroll = y;
        SyncBar();
        Invalidate();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); SyncBar(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); _bold?.Dispose(); _bold = null; Rebuild(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Rebuild(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollTo(_scroll - e.Delta * SoundH / 120 * 2, user: true);
    }

    int RowAt(int y)
    {
        int v = y + _scroll;
        int lo = 0, hi = _rows.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var r = _rows[mid];
            if (v < r.Top) hi = mid - 1; else if (v >= r.Top + r.Height) lo = mid + 1; else return mid;
        }
        return -1;
    }

    int Width0 => ClientSize.Width - (_bar.Visible ? _bar.Width : 0);

    /// Where a part of row <paramref name="i"/> is on screen.
    public Rectangle RectOf(int i, Hit part)
    {
        var r = _rows[i];
        int s = S, b = Btn, w = Width0, top = r.Top - _scroll;
        if (r.Kind == Kind.Sound)
        {
            int y1 = top + s / 2, y2 = y1 + b + s / 2;
            int bx = w - s - 5 * b - 4 * (s / 3);
            int Slot(int k) => bx + k * (b + s / 3);
            return part switch
            {
                Hit.PlayOriginal => new Rectangle(Slot(0), y1, b, b),
                Hit.PlayPick => new Rectangle(Slot(1), y1, b, b),
                Hit.Reset => new Rectangle(Slot(2), y1, b, b),
                Hit.Randomize => new Rectangle(Slot(3), y1, b, b),
                Hit.Lock => new Rectangle(Slot(4), y1, b, b),
                Hit.Name => new Rectangle(2 * s, y1, Math.Max(10, bx - 2 * s - s), b),
                Hit.PickBox => new Rectangle(2 * s, y2, Math.Max(10, w - 3 * s), b),
                _ => new Rectangle(0, top, w, r.Height),
            };
        }
        if (r.Kind == Kind.Category)
        {
            int y = top + (r.Height - b) / 2;
            int bx = w - s - 4 * b - 3 * (s / 3);
            int Slot(int k) => bx + k * (b + s / 3);
            return part switch
            {
                Hit.HeadRandomize => new Rectangle(Slot(0), y, b, b),
                Hit.HeadReset => new Rectangle(Slot(1), y, b, b),
                Hit.HeadLock => new Rectangle(Slot(2), y, b, b),
                Hit.HeadUnlock => new Rectangle(Slot(3), y, b, b),
                _ => new Rectangle(0, top, w, r.Height),
            };
        }
        return new Rectangle(0, top, w, r.Height);
    }

    (int Row, Hit Hit) HitTest(Point p)
    {
        int i = RowAt(p.Y);
        if (i < 0 || p.X >= Width0) return (-1, Hit.None);
        var r = _rows[i];
        var parts = r.Kind switch
        {
            Kind.Sound => new[] { Hit.PlayOriginal, Hit.PlayPick, Hit.Reset, Hit.Randomize, Hit.Lock, Hit.PickBox },
            Kind.Category => new[] { Hit.HeadRandomize, Hit.HeadReset, Hit.HeadLock, Hit.HeadUnlock },
            _ => [],
        };
        foreach (var h in parts) if (RectOf(i, h).Contains(p)) return (i, h);
        return (i, r.Kind == Kind.Sound ? Hit.Name : Hit.Header);
    }

    // ------------------------------------------------------------------ mouse and keys

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var h = HitTest(e.Location);
        if (h != _hover) { _hover = h; Invalidate(); Cursor = h.Hit is Hit.None or Hit.Name ? Cursors.Default : Cursors.Hand; SetTip(TipFor(h)); }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = (-1, Hit.None); Invalidate(); }

    void SetTip(string t) { if (t == _tipText) return; _tipText = t; _tip.SetToolTip(this, t); }

    string TipFor((int Row, Hit Hit) h)
    {
        if (h.Row < 0 || _model == null) return "";
        var r = _rows[h.Row];
        if (r.Kind != Kind.Sound) return h.Hit switch
        {
            Hit.HeadRandomize => $"Randomize every unlocked sound of {AudioCatalog.CategoryName(r.Category)}",
            Hit.HeadReset => $"Every unlocked sound of {AudioCatalog.CategoryName(r.Category)} back to the game's own",
            Hit.HeadLock => $"Lock every sound of {AudioCatalog.CategoryName(r.Category)}",
            Hit.HeadUnlock => $"Unlock every sound of {AudioCatalog.CategoryName(r.Category)}",
            _ => r.Kind == Kind.Category ? $"{AudioCatalog.CategoryName(r.Category)}: click to open or close" : $"{r.Group}: click to open or close",
        };
        var e = r.Entry!;
        var pick = _model.PickOf(e.Cue);
        return h.Hit switch
        {
            Hit.PlayOriginal => "Play the game's own sound",
            Hit.PlayPick => pick.IsOriginal ? "Play (the original: nothing picked)" : $"Play the pick: {PickText(pick)}",
            Hit.Reset => "Back to the game's own sound",
            Hit.Randomize => "A random sound of the same kind",
            Hit.Lock => _model.IsLocked(e.Cue) ? "Locked: Randomize and Reset leave it alone (click to unlock)" : "Lock it, so Randomize and Reset leave it alone",
            Hit.PickBox => $"Plays: {PickText(pick)}\r\nClick to pick another {e.KindText.ToLowerInvariant()} sound, or a file",
            _ => $"{e.Name}\r\nIn the game: {e.Cue}\r\n{e.KindText}, {e.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s{(e.Banks.Count > 1 ? $", in {e.Banks.Count} banks" : "")}",
        };
    }

    /// The pick in words: "Original", "Zora domain (Music · Places and themes)", "File: Hah!!.ogg".
    public string PickText(AudioPick p)
    {
        if (p.IsOriginal) return "Original";
        if (p.File != null) return "File: " + Path.GetFileName(p.File);
        return _model != null && _model.Catalog.ByCue.TryGetValue(p.Cue!, out var e) ? $"{e.Name} ({e.Group})" : p.Cue!;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left || _model == null) return;
        var (i, hit) = HitTest(e.Location);
        if (i < 0) return;
        Press(i, hit);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        var (i, hit) = HitTest(e.Location);
        if (i >= 0 && hit == Hit.Name && _rows[i].Entry is { } en && _model != null) _panel.Play(en, _model.PickOf(en.Cue));
    }

    /// Does what clicking <paramref name="hit"/> on row <paramref name="i"/> does (tests use it too).
    public void Press(int i, Hit hit)
    {
        if (_model is not { } m || i < 0 || i >= _rows.Count) return;
        var r = _rows[i];
        if (hit != Hit.Header) _panel.Claim();
        IEnumerable<string> CueOf(AudioCategory c) => _panel.InScope(m.Catalog.In(c)).Select(x => x.Cue);
        switch (hit)
        {
            case Hit.Header: Toggle(r.Key); return;
            case Hit.HeadRandomize: m.RandomizeAll(CueOf(r.Category), _panel.NextSeed()); break;
            case Hit.HeadReset: m.ResetAll(CueOf(r.Category)); break;
            case Hit.HeadLock: m.LockAll(CueOf(r.Category), true); break;
            case Hit.HeadUnlock: m.LockAll(CueOf(r.Category), false); break;
        }
        if (r.Entry is not { } en) return;   // a header's buttons change the model: its Changed recounts
        Select(en, reveal: false);
        switch (hit)
        {
            case Hit.PlayOriginal: _panel.Play(en, AudioPick.Original); break;
            case Hit.PlayPick: _panel.Play(en, m.PickOf(en.Cue)); break;
            case Hit.Reset: if (!m.IsLocked(en.Cue)) m.Reset(en.Cue); break;
            case Hit.Randomize: if (!m.IsLocked(en.Cue)) m.Randomize(en.Cue, _panel.NextSeed()); break;
            case Hit.Lock: m.SetLocked(en.Cue, !m.IsLocked(en.Cue)); break;
            case Hit.PickBox: OpenPicker(i); break;
        }
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.Space or Keys.Enter or Keys.Left or Keys.Right || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var sounds = VisibleSounds.ToList();
        int at = _selected == null ? -1 : sounds.IndexOf(_selected);
        if (e.KeyCode == Keys.Down && sounds.Count > 0) Select(sounds[Math.Min(sounds.Count - 1, at + 1)]);
        else if (e.KeyCode == Keys.Up && sounds.Count > 0) Select(sounds[Math.Max(0, at - 1)]);
        else if (e.KeyCode == Keys.Space && _selected != null && _model != null) _panel.Play(_selected, _model.PickOf(_selected.Cue));
        else if (e.KeyCode == Keys.Enter && _selected != null) { int i = _rows.FindIndex(r => r.Entry == _selected); if (i >= 0) OpenPicker(i); }
        else return;
        e.Handled = true;
    }

    // ------------------------------------------------------------------ the drop-down

    /// The open picker (null when none), for tests and pictures.
    public AudioPicker? Picker { get; private set; }

    void OpenPicker(int i)
    {
        if (_model is not { } m || _rows[i].Entry is not { } en) return;
        var box = RectOf(i, Hit.PickBox);
        Picker?.Close();
        var picker = Picker = new AudioPicker(m, en, Font, PickText);
        picker.Picked += p => { if (p == null) _panel.ImportFileFor(en); else { _panel.Claim(); m.Choose(en.Cue, p); } };
        picker.PlayRequested += p => _panel.Play(en, p);
        // its windows go when it closes (a drop-down of up to 2,000 sounds each time)
        picker.Closed += (_, _) =>
        {
            if (Picker == picker) Picker = null;
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(picker.Dispose); else picker.Dispose(); }
            catch (InvalidOperationException) { picker.Dispose(); }
        };
        picker.Show(this, new Point(box.X, box.Bottom), Math.Max(box.Width, Metrics.Lines(this, 20)));
    }

    // ------------------------------------------------------------------ painting

    protected override void OnPaint(PaintEventArgs pe)
    {
        var g = pe.Graphics;
        using (var bg = new SolidBrush(Theme.Surface)) g.FillRectangle(bg, ClientRectangle);
        if (_model == null)
        {
            TextRenderer.DrawText(g, _note ?? "", Font, new Rectangle(S, S, Math.Max(10, Width0 - 2 * S), 3 * L), Theme.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }
        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, $"No sound matches “{_filter}”.", Font, new Rectangle(S, S, Math.Max(10, Width0 - 2 * S), 2 * L), Theme.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int first = Math.Max(0, RowAt(0));
        for (int i = first; i < _rows.Count; i++)
        {
            var r = _rows[i];
            if (r.Top - _scroll > ClientSize.Height) break;
            switch (r.Kind)
            {
                case Kind.Category: PaintCategory(g, i, r); break;
                case Kind.Group: PaintGroup(g, i, r); break;
                default: PaintSound(g, i, r); break;
            }
        }
    }

    Font Bold => _bold ??= new Font(Font, FontStyle.Bold);
    Font? _bold;

    void PaintCategory(Graphics g, int i, Row r)
    {
        var rect = RectOf(i, Hit.None);
        using (var b = new SolidBrush(Theme.SurfaceAlt)) g.FillRectangle(b, rect);
        using (var gold = Theme.GoldPen(this, new RectangleF(rect.X, rect.Bottom - 2, rect.Width, 2), 1.5f, 0f)) g.DrawLine(gold, rect.X, rect.Bottom - 1, rect.Right, rect.Bottom - 1);
        bool open = _open.Contains(r.Key) || _filter.Length > 0;
        int s = S;
        Chevron(g, new Rectangle(s, rect.Y, L, rect.Height), open, Theme.Gold);
        string title = AudioCatalog.CategoryName(r.Category);
        int x = s + L + s / 2;
        int bx = RectOf(i, Hit.HeadRandomize).X;
        TextRenderer.DrawText(g, title, Bold, new Rectangle(x, rect.Y, bx - x, rect.Height), Theme.Heading, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        int tw = TextRenderer.MeasureText(title, Bold).Width;
        string count = r.Changed > 0 ? $"{r.Count:N0} · {r.Changed:N0} changed" : $"{r.Count:N0}";
        // the count only when it fits whole (a cut "2." for 22 reads as a wrong number)
        if (TextRenderer.MeasureText(count, Font).Width <= bx - x - tw - s)
            TextRenderer.DrawText(g, count, Font, new Rectangle(x + tw + s / 2, rect.Y, Math.Max(0, bx - x - tw - s), rect.Height), r.Changed > 0 ? Theme.AccentText : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        foreach (var h in new[] { Hit.HeadRandomize, Hit.HeadReset, Hit.HeadLock, Hit.HeadUnlock })
            IconButton(g, RectOf(i, h), h switch { Hit.HeadRandomize => Hit.Randomize, Hit.HeadReset => Hit.Reset, _ => Hit.Lock }, _hover == (i, h), h == Hit.HeadLock, unlockedLook: h == Hit.HeadUnlock);
    }

    void PaintGroup(Graphics g, int i, Row r)
    {
        var rect = RectOf(i, Hit.None);
        if (_hover.Row == i) using (var b = new SolidBrush(Theme.Hover)) g.FillRectangle(b, rect);
        bool open = _open.Contains(r.Key) || (_filter.Length > 0 && r.Count <= 200);
        int s = S, x = 2 * s;
        Chevron(g, new Rectangle(x, rect.Y, L, rect.Height), open, Theme.Muted);
        x += L + s / 2;
        string count = r.Changed > 0 ? $"{r.Count:N0} · {r.Changed:N0} changed" : $"{r.Count:N0}";
        int cw = TextRenderer.MeasureText(count, Font).Width;
        TextRenderer.DrawText(g, r.Group, Font, new Rectangle(x, rect.Y, Math.Max(0, rect.Width - x - cw - 2 * s), rect.Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, count, Font, new Rectangle(rect.Right - cw - s, rect.Y, cw, rect.Height), r.Changed > 0 ? Theme.AccentText : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        using var line = new Pen(Theme.Border);
        g.DrawLine(line, x, rect.Bottom - 1, rect.Right - s, rect.Bottom - 1);
    }

    void PaintSound(Graphics g, int i, Row r)
    {
        var e = r.Entry!;
        var m = _model!;
        var rect = RectOf(i, Hit.None);
        bool sel = ReferenceEquals(e, _selected), changed = m.IsChanged(e.Cue), locked = m.IsLocked(e.Cue);
        if (sel || _hover.Row == i) using (var b = new SolidBrush(sel ? Theme.Mix(Theme.Surface, Theme.GoldSolid, .18f) : Theme.Hover)) g.FillRectangle(b, rect);
        if (changed) using (var gb = AudioPlayerBar.GoldGradient(new RectangleF(rect.X, rect.Y, Metrics.Px(this, 4), rect.Height), 90f)) g.FillRectangle(gb, rect.X + S / 2, rect.Y + S / 2, Metrics.Px(this, 4), rect.Height - S);
        var name = RectOf(i, Hit.Name);
        TextRenderer.DrawText(g, e.Name, Font, name, Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        IconButton(g, RectOf(i, Hit.PlayOriginal), Hit.PlayOriginal, _hover == (i, Hit.PlayOriginal), false);
        IconButton(g, RectOf(i, Hit.PlayPick), Hit.PlayPick, _hover == (i, Hit.PlayPick), changed);
        IconButton(g, RectOf(i, Hit.Reset), Hit.Reset, _hover == (i, Hit.Reset), false, dim: !changed || locked);
        IconButton(g, RectOf(i, Hit.Randomize), Hit.Randomize, _hover == (i, Hit.Randomize), false, dim: locked);
        IconButton(g, RectOf(i, Hit.Lock), Hit.Lock, _hover == (i, Hit.Lock), locked, unlockedLook: !locked);

        // the pick, as a drop-down box
        var box = RectOf(i, Hit.PickBox);
        bool hot = _hover == (i, Hit.PickBox);
        using (var fb = new SolidBrush(hot ? Theme.Hover : Theme.Back)) g.FillRectangle(fb, box);
        using (var bp = new Pen(hot ? Theme.GoldSolid : Theme.FieldBorder)) g.DrawRectangle(bp, box.X, box.Y, box.Width - 1, box.Height - 1);
        var pick = m.PickOf(e.Cue);
        string text = pick.IsOriginal ? "Original" : "→ " + PickText(pick);
        var tr = new Rectangle(box.X + S / 2, box.Y, box.Width - S - L, box.Height);
        TextRenderer.DrawText(g, text, Font, tr, changed ? Theme.AccentText : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        Chevron(g, new Rectangle(box.Right - L - S / 4, box.Y, L, box.Height), true, Theme.Muted);
    }

    static void Chevron(Graphics g, Rectangle r, bool open, Color ink)
    {
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, u = Math.Max(3f, r.Width / 5f);
        using var p = new Pen(ink, Math.Max(1.5f, u / 2.2f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (open) g.DrawLines(p, [new PointF(cx - u, cy - u / 2), new PointF(cx, cy + u / 2), new PointF(cx + u, cy - u / 2)]);
        else g.DrawLines(p, [new PointF(cx - u / 2, cy - u), new PointF(cx + u / 2, cy), new PointF(cx - u / 2, cy + u)]);
    }

    /// A small round icon button: ▶ (original, outlined), ▶ (pick, filled), ↺, ⤮, a lock.
    void IconButton(Graphics g, Rectangle r, Hit what, bool hot, bool on, bool dim = false, bool unlockedLook = false)
    {
        if (hot) using (var hb = new SolidBrush(Theme.Mix(Theme.Surface, Theme.Text, .14f))) g.FillEllipse(hb, r);
        var ink = dim ? Theme.Off : on ? Theme.Gold : hot ? Theme.Text : Theme.Muted;
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, u = r.Width / 6f;
        using var pen = new Pen(ink, Math.Max(1.3f, r.Width / 13f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var br = new SolidBrush(ink);
        switch (what)
        {
            case Hit.PlayOriginal:
            {
                var t = new[] { new PointF(cx - 1.1f * u, cy - 1.5f * u), new PointF(cx - 1.1f * u, cy + 1.5f * u), new PointF(cx + 1.6f * u, cy) };
                g.DrawPolygon(pen, t);
                break;
            }
            case Hit.PlayPick:
            {
                var t = new[] { new PointF(cx - 1.1f * u, cy - 1.5f * u), new PointF(cx - 1.1f * u, cy + 1.5f * u), new PointF(cx + 1.6f * u, cy) };
                if (on) { using var gb = AudioPlayerBar.GoldGradient(new RectangleF(cx - 1.1f * u, cy - 1.5f * u, 2.7f * u, 3f * u)); g.FillPolygon(gb, t); }
                else g.FillPolygon(br, t);
                break;
            }
            case Hit.Reset:
            {
                g.DrawArc(pen, cx - 1.5f * u, cy - 1.5f * u, 3 * u, 3 * u, -60, 290);
                float ax = cx + 1.5f * u * (float)Math.Cos(-60 * Math.PI / 180), ay = cy + 1.5f * u * (float)Math.Sin(-60 * Math.PI / 180);
                g.FillPolygon(br, [new PointF(ax + 0.9f * u, ay - 0.1f * u), new PointF(ax - 0.4f * u, ay - 0.9f * u), new PointF(ax - 0.2f * u, ay + 0.7f * u)]);
                break;
            }
            case Hit.Randomize:
            {
                g.DrawBezier(pen, cx - 2f * u, cy - 1.1f * u, cx - 0.4f * u, cy - 1.1f * u, cx + 0.4f * u, cy + 1.1f * u, cx + 1.6f * u, cy + 1.1f * u);
                g.DrawBezier(pen, cx - 2f * u, cy + 1.1f * u, cx - 0.4f * u, cy + 1.1f * u, cx + 0.4f * u, cy - 1.1f * u, cx + 1.6f * u, cy - 1.1f * u);
                g.FillPolygon(br, [new PointF(cx + 2.3f * u, cy - 1.1f * u), new PointF(cx + 1.4f * u, cy - 1.8f * u), new PointF(cx + 1.4f * u, cy - 0.4f * u)]);
                g.FillPolygon(br, [new PointF(cx + 2.3f * u, cy + 1.1f * u), new PointF(cx + 1.4f * u, cy + 0.4f * u), new PointF(cx + 1.4f * u, cy + 1.8f * u)]);
                break;
            }
            default:   // lock
            {
                var body = new RectangleF(cx - 1.4f * u, cy - 0.2f * u, 2.8f * u, 2f * u);
                if (on) { using var gb = AudioPlayerBar.GoldGradient(body); g.FillRectangle(gb, body); }
                else g.DrawRectangle(pen, body.X, body.Y, body.Width, body.Height);
                // the shackle: closed, or swung open
                if (unlockedLook) g.DrawArc(pen, cx - 0.9f * u + 0.9f * u, cy - 2.1f * u, 1.8f * u, 2.6f * u, 180, 180);
                else g.DrawArc(pen, cx - 0.9f * u, cy - 1.9f * u, 1.8f * u, 2.6f * u, 180, 180);
                break;
            }
        }
    }
}

/// The pick drop-down: a search box over "Original", "Import a file…" and every sound of a compatible kind (the
/// slot's own category first), each with ▶. Picking closes it.
public sealed class AudioPicker : ToolStripDropDown
{
    readonly AudioEditorModel _model;
    readonly AudioEntry _slot;
    readonly List<AudioEntry> _options;
    readonly Func<AudioPick, string> _text;
    public TextBox Search { get; } = new() { PlaceholderText = "Search…" };
    public ListBox List { get; } = new() { DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false, BorderStyle = BorderStyle.None };
    public Panel Host { get; } = new();

    /// A pick (null: "Import a file…").
    public event Action<AudioPick?>? Picked;
    public event Action<AudioPick>? PlayRequested;

    sealed record Item(AudioPick? Pick, string Text, string Detail) { public override string ToString() => Text; }

    public AudioPicker(AudioEditorModel model, AudioEntry slot, Font font, Func<AudioPick, string> text)
    {
        _model = model; _slot = slot; _text = text;
        _options = model.Catalog.OptionsFor(slot);
        Padding = Padding.Empty; Margin = Padding.Empty;
        Font = font;
        Host.Font = font; Search.Font = font; List.Font = font;
        Host.Controls.Add(List);
        Host.Controls.Add(Search);
        Search.Dock = DockStyle.Top;
        List.Dock = DockStyle.Fill;
        List.ItemHeight = Metrics.Lines(Host, 1.5);
        List.DrawItem += DrawItem;
        List.MouseClick += (_, e) => Choose(e.Location);
        List.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && List.SelectedItem is Item it) Pick(it); };
        Search.KeyDown += (_, e) => { if (e.KeyCode == Keys.Down && List.Items.Count > 0) { List.Focus(); List.SelectedIndex = Math.Min(List.Items.Count - 1, List.SelectedIndex + 1); e.Handled = true; } else if (e.KeyCode == Keys.Enter && List.Items.Count > 0) Pick((Item)List.Items[Math.Max(0, List.SelectedIndex)]); };
        Search.TextChanged += (_, _) => Fill();
        List.BackColor = Theme.Surface; List.ForeColor = Theme.Text;
        Theme.Apply(Host);
        var h = new ToolStripControlHost(Host) { Padding = Padding.Empty, Margin = Padding.Empty, AutoSize = false };
        base.Items.Add(h);
        Fill();
    }

    /// Up to this many sounds are listed at once (the search narrows them).
    public const int Shown = 2000;

    public int Count => List.Items.Count;
    /// The pick of line <paramref name="i"/> (null: "Import a file…").
    public AudioPick? PickAt(int i) => ((Item)List.Items[i]).Pick;

    void Fill()
    {
        string q = Search.Text.Trim();
        List.BeginUpdate();
        List.Items.Clear();
        if (q.Length == 0)
        {
            List.Items.Add(new Item(AudioPick.Original, "Original", "the game's own sound"));
            List.Items.Add(new Item(null, "Import a file…", AudioImport.ExtensionsText));
        }
        int n = 0;
        foreach (var e in _options)
        {
            if (q.Length > 0 && !(e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Group.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Cue.Contains(q, StringComparison.OrdinalIgnoreCase))) continue;
            if (n++ >= Shown) break;
            List.Items.Add(new Item(AudioPick.Of(e.Cue), e.Name, $"{e.Group} · {AudioCatalog.CategoryName(e.Category)} · {e.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s"));
        }
        var cur = _model.PickOf(_slot.Cue);
        for (int i = 0; i < List.Items.Count; i++) if (((Item)List.Items[i]).Pick == cur) { List.SelectedIndex = i; break; }
        List.EndUpdate();
    }

    int PlayW => List.ItemHeight;

    void Choose(Point p)
    {
        int i = List.IndexFromPoint(p);
        if (i < 0) return;
        var it = (Item)List.Items[i];
        if (p.X >= List.ClientSize.Width - PlayW && it.Pick != null) { PlayRequested?.Invoke(it.Pick); return; }
        Pick(it);
    }

    void Pick(Item it) { Close(); Picked?.Invoke(it.Pick); }

    void DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var it = (Item)List.Items[e.Index];
        bool sel = (e.State & DrawItemState.Selected) != 0;
        var g = e.Graphics;
        using (var b = new SolidBrush(sel ? Theme.Mix(Theme.Surface, Theme.GoldSolid, .25f) : Theme.Surface)) g.FillRectangle(b, e.Bounds);
        int s = Metrics.S(List);
        var r = e.Bounds;
        int dw = Math.Min(r.Width / 2, TextRenderer.MeasureText(it.Detail, List.Font).Width);
        var textR = new Rectangle(r.X + s / 2, r.Y, r.Width - dw - PlayW - s, r.Height);
        TextRenderer.DrawText(g, it.Text, List.Font, textR, it.Pick == null || it.Pick.IsOriginal ? Theme.AccentText : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, it.Detail, List.Font, new Rectangle(r.Right - dw - PlayW - s / 2, r.Y, dw, r.Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        if (it.Pick != null)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = r.Right - PlayW / 2f, cy = r.Y + r.Height / 2f, u = r.Height / 7f;
            using var pb = new SolidBrush(Theme.Muted);
            g.FillPolygon(pb, [new PointF(cx - u, cy - 1.4f * u), new PointF(cx - u, cy + 1.4f * u), new PointF(cx + 1.4f * u, cy)]);
        }
    }

    /// Opens under <paramref name="at"/> of <paramref name="owner"/>, <paramref name="width"/> wide, 14 rows tall.
    public void Show(Control owner, Point at, int width)
    {
        int h = Search.PreferredHeight + List.ItemHeight * 14;
        Host.Size = new Size(width, h);
        ((ToolStripControlHost)base.Items[0]).Size = Host.Size;
        Show(owner, at);
        Search.Focus();
    }
}

/// The catalog's sounds as the Audio list shows them: by category and group, in list order, each with one lowercase
/// search key ("name|group|cue"), made once per catalog. Matching a search is a plain ordinal search over those keys,
/// safe on any thread (perf.md hotspot 11: the search used to group the whole catalog again on the window's thread).
public sealed class SoundIndex
{
    public sealed record Group(string Name, AudioEntry[] Entries, string[] Keys);

    public sealed record Block(AudioCategory Category, Group[] Groups);

    /// Every sound, by category (in the enum's order) and group (in the catalog's order).
    public Block[] All { get; }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AudioCatalog, SoundIndex> Made = new();

    public static SoundIndex For(AudioCatalog cat) => Made.GetValue(cat, c => new SoundIndex(c));

    SoundIndex(AudioCatalog cat)
    {
        var blocks = new List<Block>();
        foreach (var c in Enum.GetValues<AudioCategory>())
        {
            var groups = cat.In(c).GroupBy(e => e.Group)
                            .Select(g => { var es = g.ToArray(); return new Group(g.Key, es, es.Select(e => $"{e.Name}|{e.Group}|{e.Cue}".ToLowerInvariant()).ToArray()); })
                            .ToArray();
            blocks.Add(new Block(c, groups));
        }
        All = [.. blocks];
    }

    /// The sounds whose name, group or game ID holds <paramref name="text"/> (any case), in list order.
    public Block[] Match(string text, CancellationToken ct)
    {
        string q = text.Trim().ToLowerInvariant();
        if (q.Length == 0) return All;
        var res = new Block[All.Length];
        for (int b = 0; b < All.Length; b++)
        {
            var groups = new List<Group>();
            foreach (var g in All[b].Groups)
            {
                ct.ThrowIfCancellationRequested();
                List<int>? hits = null;
                for (int i = 0; i < g.Keys.Length; i++)
                    if (g.Keys[i].Contains(q, StringComparison.Ordinal)) (hits ??= []).Add(i);
                if (hits == null) continue;
                groups.Add(hits.Count == g.Keys.Length ? g : new Group(g.Name, hits.Select(i => g.Entries[i]).ToArray(), hits.Select(i => g.Keys[i]).ToArray()));
            }
            res[b] = new Block(All[b].Category, [.. groups]);
        }
        return res;
    }
}
