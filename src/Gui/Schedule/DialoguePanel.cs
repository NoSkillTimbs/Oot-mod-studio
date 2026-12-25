using System.ComponentModel;
using OotModStudio.Dialogue;
using OotModStudio.Dialogue.TextBox;
using OotModStudio.Mods;
using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// The dialogue catalog/editor under the schedule timeline: the lines of the chosen character (or of the whole
/// game), a markup editor that stages edits as you type, the line in the game's own text box (animated, see
/// <see cref="TextBoxPreview"/>; a plain "how it reads" page view stands in when the game's text box cannot be
/// loaded) and who speaks the line. The Mask of Truth switch narrows the list to the lines heard through that mask
/// and draws the preview in the Mask of Truth window.
/// A character's lines are listed by conversation (see <see cref="FlowConversations"/>): a header per conversation,
/// its lines in spoken order, the player's answers under the line that asks, conditions as notes, then the lines no
/// conversation reaches. The conversations stand in sections by situation — when you talk to them, when you're
/// nearby, group conversations, while wearing a mask, after a quest step — and the lines nothing reaches come last,
/// under "Not spoken". "By conversation" off gives the plain order by label.
/// Loading runs off the UI thread; feedback goes to the inline status line.
public sealed class DialoguePanel : UserControl
{
    readonly Studio _studio;
    readonly Func<string?> _modRoot;
    readonly Action<string> _log;

    readonly TextBox _search = new() { BorderStyle = BorderStyle.FixedSingle };
    // the scope: one small dropdown (the two radio buttons it drives stay, hidden, so everything that reads them works)
    readonly RadioButton _scopeChar = new() { Text = "This character", AutoSize = true, Checked = true, Visible = false };
    readonly RadioButton _scopeAll = new() { Text = "All dialogue", AutoSize = true, Visible = false };
    readonly ComboBox _scope = new() { DropDownStyle = ComboBoxStyle.DropDownList, Visible = false };
    /// "Grouped": by conversation (the Lines page's sections) or by label. A switch, as every on/off of the app.
    readonly ToggleSwitch _byTalk = new() { Checked = true, Size = new Size(34, 18), AccessibleName = "Grouped" };
    readonly Label _byTalkLabel = new() { Text = "Grouped", AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand };
    /// "⋯": what the top row had besides the search and "Text from" (All dialogue, the language, New line…, Tags,
    /// Mask of Truth lines only).
    readonly Button _more = new() { Text = "⋯", AccessibleName = "More" };
    readonly LinesChips _chips = new();
    readonly LinesHeads _heads;
    readonly ComboBox _lang = new() { DropDownStyle = ComboBoxStyle.DropDownList, Visible = false };
    readonly Button _new = new() { Text = "New line…", Visible = false };
    readonly Button _tagsBtn = new() { Text = "Tags", Visible = false };
    /// "Tags" in the top row: the Schedules tab shows or hides its tags panel beside the dialogue.
    public event Action? TagsToggled;
    bool _tagsShown;
    public bool TagsShown { get => _tagsShown; set { _tagsShown = value; _tagsBtn.Text = value ? "Hide tags" : "Tags"; LayoutAll(); } }
    readonly Button _revert = new() { Text = "Revert line", Enabled = false };
    readonly Button _fitButton = new() { Text = "Fit to box", Enabled = false };
    readonly Button _from = new() { Text = "Text from: the game ▾", TextAlign = ContentAlignment.MiddleLeft };
    readonly FlowLayoutPanel _ask = new() { Visible = false, WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
    readonly Label _askText = new() { AutoSize = true, Tag = "warn", Margin = new Padding(0, 1, 6, 0) };
    readonly LinkLabel _askFit = new() { AutoSize = true, Text = "Fit them and write", Margin = new Padding(0, 1, 10, 0) };
    readonly LinkLabel _askAsIs = new() { AutoSize = true, Text = "Write as they are", Margin = new Padding(0, 1, 10, 0) };
    readonly LinkLabel _askCancel = new() { AutoSize = true, Text = "Cancel", Margin = new Padding(0, 1, 0, 0) };
    readonly LinkLabel _staleUse = new() { AutoSize = true, Text = "Use my edit", Visible = false };
    readonly LinkLabel _staleDrop = new() { AutoSize = true, Text = "Discard it", Visible = false };
    /// "Save": the edited lines go into the studio's text layer (no mod; in the game at the next install). With
    /// unsaved schedule edits as well (moves, lines at a place), it also writes those into the working mod.
    readonly Button _write = new() { Text = "Save", Tag = "primary", Enabled = false };
    readonly LineList _list = new();
    readonly Label _status = new() { Tag = "muted", AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly Label _title = new() { Tag = "gold", AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    // the reaction the line is said with ({anim:Name}), picked from the game's own (Dialogue.Reactions)
    readonly Button _reaction = new() { Text = "Reaction: none ▾", Enabled = false };
    List<Reactions.Choice>? _reactionsAll;      // every reaction of the loaded text, counted once per store
    DialogueStore? _reactionsOf;
    readonly TextBox _editor = new() { Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, ReadOnly = true, WordWrap = true };
    readonly Label _hint = new() { Tag = "muted", AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly Label _reads = new() { Tag = "muted", Text = "How it reads", AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly TextBox _preview = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, TabStop = false };
    readonly Label _used = new() { Tag = "muted", AutoEllipsis = true };
    // the Mask of Truth switch lives in "⋯" ("Mask of Truth lines only"); the controls stay, hidden, for what reads them
    readonly ToggleSwitch _truth = new() { Size = new Size(34, 18), AccessibleName = "Mask of Truth", Visible = false };
    readonly Label _truthLabel = new() { Tag = "muted", Text = "Mask of Truth", TextAlign = ContentAlignment.MiddleRight, Cursor = Cursors.Hand, Visible = false };
    readonly TextBoxPreview _box;
    readonly OwnedToolTip _tips = new();
    readonly Font _font = Theme.UiFont(9), _editFont = Theme.UiFont(10), _titleFont = Theme.TitleFont(9);

    const string UnusedNote = "Nothing in the game speaks this line yet. The event flow decides which lines are spoken; this app doesn't edit event flows.";
    const string HelpLine = "Tags: " + MsbtMarkup.Help;
    /// Under the editor in the Schedules tab (the tags' help is its tooltip).
    const string IdleHint = "Changes wait for “Save” · Ctrl+Z takes them back";

    /// Whose text, the edits, the kept edits, the misfits and the write: everything but the controls.
    readonly DialogueSession _session;
    DialogueStore? Store => _session.Store;
    DialogueIndex? _index;
    int _indexDump = -1;            // Studio.DumpGeneration the index was read for: another dump is read again
    string? _character;
    IReadOnlyList<string> _events = [];
    string _language = DialogueStore.DefaultLanguage;
    int _loadGen;
    bool _loading, _started, _settingEditor, _settingLang, _lastDirty, _compact;
    string? _loadError, _progress;
    List<DialogueLine> _base = [];
    /// The line in the editor (the cards beside it read the same one).
    internal OpenLine Open { get; } = new();
    DialogueLine? _current { get => Open.Line; set => Open.Set(value); }

    public DialoguePanel(Studio studio, Func<string?> modRoot, Action<string> log)
    {
        _studio = studio; _modRoot = modRoot; _log = log;
        _session = new DialogueSession(studio, mods: () => ModsHook?.Invoke(), layer: () => LayerHook != null ? LayerHook() : TextLayer.For(studio));
        _session.EditsChanged += DraftsChanged;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = _font;
        MinimumSize = new Size(420, 170);
        Size = new Size(900, 260);

        _search.PlaceholderText = "Search this character's lines (Ctrl+F)";
        _editor.Font = _editFont;
        _preview.Font = _editFont;
        _title.Font = _titleFont;
        _lang.Items.Add(_language);
        _lang.SelectedIndex = 0;
        _hint.Text = HelpLine;

        _tips.SetToolTip(_search, "Find lines by their words or label (Ctrl+F)");
        _tips.SetToolTip(_scopeAll, "Every message file of the game; searching here searches the whole game");
        _tips.SetToolTip(_lang, "Language of the messages to show and edit");
        const string groupedTip = "On: the lines in their sections (Everyday, Nearby, Masks, Quest steps, Other), each with when it is said.\n▸ an answer the player can pick; what it leads to is listed under it\n↩ listed further up: what follows is not listed again\n↻ said again here\nClick a section's heading to fold it.\nOff: every line by its label.";
        _tips.SetToolTip(_byTalk, groupedTip);
        _tips.SetToolTip(_byTalkLabel, groupedTip);
        _tips.SetToolTip(_new, "Add a new line to the message file of the selected line");
        _tips.SetToolTip(_from, "Whose text is shown and edited: in the game (the mods that are on, as the next install merges them line by line), the game's own, or one mod's copy.\nLines a mod changed are gold; lines the player swap wrote are a paler gold. Unsaved edits are kept with the text they were made on.");
        _ask.Controls.AddRange([_askText, _askFit, _askAsIs, _askCancel]);
        _askFit.LinkClicked += (_, _) => AnswerAsk(fit: true);
        _askAsIs.LinkClicked += (_, _) => AnswerAsk(fit: false);
        _askCancel.LinkClicked += (_, _) => { _session.CancelAsk(); HideAsk("Nothing was saved. Your edits are kept."); };
        _staleUse.LinkClicked += (_, _) => ResolveStale(use: true);
        _staleDrop.LinkClicked += (_, _) => ResolveStale(use: false);
        _from.Click += (_, _) => PickSource();
        _tips.SetToolTip(_fitButton, "Break the selected line's text again so that every line fits the game's text box (Ctrl+Shift+F).\nThe game does not wrap text: a line that is too long runs out of the window.");
        _tips.SetToolTip(_revert, "Take back the changes to the selected line (removes a line you added)");
        _tips.SetToolTip(_write, SaveTip);
        _tips.SetToolTip(_hint, HelpLine + "\nA line break in the box is a line break in the game. Leave {tag …} tokens as they are unless you know them.");
        const string truthTip = "On: only the lines heard through the Mask of Truth, drawn in the Mask of Truth window.\nOff: every line; a Mask of Truth line still gets its window.";
        _tips.SetToolTip(_truth, truthTip);
        _tips.SetToolTip(_truthLabel, truthTip);
        _box = new TextBoxPreview(studio) { Font = _font };
        _heads = new LinesHeads(_list);

        Controls.AddRange([_search, _scopeChar, _scopeAll, _lang, _new, _revert, _fitButton, _write, _from, _more, _chips, _heads, _list, _ask, _staleUse, _staleDrop, _status, _byTalk, _byTalkLabel, _title, _truthLabel, _truth, _editor, _hint, _box, _reads, _preview, _used, _head, _before, _inCard, _after]);
        _before.Click += (_, _) => StepLine?.Invoke(-1);
        _after.Click += (_, _) => StepLine?.Invoke(1);
        _head.Paint += (_, e) => { if (_cardPlace?.Speaker is { } who) DrawHead?.Invoke(e.Graphics, who, new Rectangle(0, 0, _head.Height, _head.Height)); };
        _list.PlaysOnce = l => PlaysOnce(l.Reference);
        _more.Click += (_, _) => ShowMoreMenu();
        _tips.SetToolTip(_more, "More: All dialogue (every line), Language, New line…, Tags, Mask of Truth lines only");
        _chips.ChosenChanged += () => { _fromTop = !_picked; ApplyFilter(); };
        _byTalkLabel.Click += (_, _) => { _byTalk.Checked = !_byTalk.Checked; _byTalk.Focus(); };
        _list.LinkActivated += key => ShowStepDay?.Invoke(StepSchedule(key));

        _scope.Items.AddRange(["This character", "All dialogue"]);
        _scope.SelectedIndex = 0;
        _scope.SelectedIndexChanged += (_, _) => { if (_scope.SelectedIndex == 1) _scopeAll.Checked = true; else _scopeChar.Checked = true; };
        _scopeChar.CheckedChanged += (_, _) => { if (_scopeChar.Checked && _scope.SelectedIndex != 0) _scope.SelectedIndex = 0; };
        _scopeAll.CheckedChanged += (_, _) => { if (_scopeAll.Checked && _scope.SelectedIndex != 1) _scope.SelectedIndex = 1; };
        Controls.Add(_scope);
        _tips.SetToolTip(_scope, "Whose lines are listed: this character's, or every line of the game.");
        FoldSections();
        _search.TextChanged += (_, _) => ApplyFilter();
        _scopeChar.CheckedChanged += (_, _) => { if (_scopeChar.Checked) ScopeChanged(); };
        _scopeAll.CheckedChanged += (_, _) => { if (_scopeAll.Checked) ScopeChanged(); };
        _lang.SelectedIndexChanged += (_, _) => LanguagePicked();
        _new.Click += (_, _) => NewLine();
        _tagsBtn.Click += (_, _) => TagsToggled?.Invoke();
        Controls.Add(_tagsBtn);
        _tips.SetToolTip(_tagsBtn, "The text tags (colours, icons, pauses, choices) of this character's lines, in a panel on the right");
        _revert.Click += (_, _) => RevertLine();
        _fitButton.Click += (_, _) => FitLine();
        _list.FoldRequested += ToggleGroup;
        _list.IsMisfit = _session.Misfit;
        _write.Click += (_, _) => WriteClicked();
        RefreshWriteLabel();
        _draftTimer.Tick += (_, _) => FlushDrafts();
        _text = new TextLineSource(_session, () => _pending);
        _list.SelectionChanged += () => { _picked = true; SelectLine(_list.SelectedLine, fromList: true); };
        _list.HeaderClicked += ToggleGroup;
        _byTalk.CheckedChanged += (_, _) => { ApplyFilter(); ShowUsed(); };
        _list.Activated += FocusEditor;
        _list.IsMuted = l => Unspoken(l);
        _editor.TextChanged += (_, _) => EditorChanged();
        _truth.CheckedChanged += (_, _) => TruthToggled();
        _truthLabel.Click += (_, _) => { _truth.Checked = !_truth.Checked; _truth.Focus(); };
        Controls.Add(_reaction);
        _reaction.Click += (_, _) => ShowReactionMenu();
        _tips.SetToolTip(_reaction, "The reaction the character plays with this line (the {anim:…} tag at its start), from the ones the game uses: this character's own first. The game decides what each name looks like for a character.");
        _box.ReadyChanged += () => { if (!IsDisposed) { _session.Measure = _box.Assets is { } a ? TextFit.For(a) : null; LayoutAll(); ShowPreview(restart: true); ShowHint(null); _list.Invalidate(); } };

        Theme.Changed += OnThemeChanged;
        LayoutAll();
        UpdateStatus();
        Theme.Apply(this);
    }

    // ------------------------------------------------------------------ public surface

    /// Shows the lines of this character (null: nothing chosen yet). eventNames: the talk/near event names of its
    /// schedule, shown as context.
    public void ShowCharacter(string? character, IReadOnlyList<string> eventNames)
    {
        bool changed = !string.Equals(character, _character, StringComparison.Ordinal);
        // another character: the typing runs end (a place line typed for the one before is in the session already,
        // keystroke by keystroke: E1)
        if (changed) { _pending?.Seal(); _picked = false; FoldSections(); }
        _character = character;
        _events = eventNames ?? [];
        _search.PlaceholderText = SearchPlaceholder();
        bool rebuilt = false;
        if (changed && character != null)
        {
            if (_search.TextLength > 0) { _search.Clear(); }
            if (!_scopeChar.Checked) { _scopeChar.Checked = true; rebuilt = true; }   // ScopeChanged rebuilds
        }
        // the working mod changed: its text is shown, unless the user picked whose text to show (or has
        // unwritten edits). Looked at also when the scope just went back from "All dialogue".
        if (_started && !_loading && !Dirty && !_session.SourceChosen && !DialogueSession.SameMod(_modRoot(), _lastWorkshop)) { Reload(); return; }
        if (rebuilt) return;
        if (_scopeChar.Checked) { RebuildBase(); ApplyFilter(); }
        else UpdateStatus();
    }

    // ---- the Lines page's quest steps and its quoted search

    /// Set by the Schedules section: a character's quest steps as the schedules know them (their schedules, names in
    /// words, how many steps each has, story order). Null: only the steps its conversations name.
    internal Func<string, IReadOnlyList<QuestStepInfo>>? StepsOf;
    /// "Show its day ›" under a quest step: the schedule to show on the Day tab.
    public event Action<string>? ShowStepDay;
    /// A term in quotes was typed in the search box ("Link"): search all dialogue (the Schedules section opens its
    /// search and replace page). The term without its quotes.
    public event Action<string>? QuotedSearch;
    List<StepLines> _stepLines = [];
    string _quotedSent = "";

    /// The schedule a step's key stands for ("Get_Epona_…_Npc_Hylia_Malon_Adult", or the character for a table step).
    string StepSchedule(string key) =>
        _stepLines.FirstOrDefault(s => s.Step.Key == key)?.Step.Schedule ?? (key.Contains('#') ? key[..key.IndexOf('#')] : key);

    /// Text in quotes, long enough to search all dialogue: <see cref="QuotedSearchMin"/> letters or more between them.
    public static bool IsQuoted(string text, out string term)
    {
        string t = text.Trim();
        term = "";
        if (t.Length < 2 || !(t[0] == '"' && t[^1] == '"' || t[0] == '“' && t[^1] == '”')) return false;
        term = t[1..^1];
        return term.Trim().Length >= QuotedSearchMin;
    }

    /// The fewest letters a quoted search starts at (owner-approved guess: 3).
    public const int QuotedSearchMin = 3;

    /// Text that starts a quoted search but isn't one yet (one quote typed, or under 3 letters).
    public static bool IsQuoteStarted(string text) { string t = text.TrimStart(); return t.Length > 0 && (t[0] == '"' || t[0] == '“') && !IsQuoted(text, out _); }

    ContextMenuStrip MoreMenu()
    {
        var menu = new ContextMenuStrip();
        var all = (ToolStripMenuItem)menu.Items.Add("All dialogue (every line)", null, (_, _) => { if (AllScope) _scopeChar.Checked = true; else _scopeAll.Checked = true; });
        all.Checked = AllScope;
        all.ToolTipText = "Every message file of the game; searching here searches the whole game. \"Words\" in quotes in the Characters search box search and replace all dialogue.";
        var lang = new ToolStripMenuItem("Language");
        foreach (var l in _lang.Items.Cast<object>().Select(o => o.ToString()!))
        {
            var it = (ToolStripMenuItem)lang.DropDownItems.Add(l, null, (_, _) => _lang.SelectedItem = l);
            it.Checked = l == _language;
        }
        lang.ShortcutKeyDisplayString = _language;
        menu.Items.Add(lang);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("New line…", null, (_, _) => NewLine()).Enabled = _new.Enabled;
        if (TagsToggled != null) menu.Items.Add(_tagsShown ? "Hide tags" : "Tags", null, (_, _) => TagsToggled?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        var truth = (ToolStripMenuItem)menu.Items.Add("Mask of Truth lines only", null, (_, _) => _truth.Checked = !_truth.Checked);
        truth.Checked = _truth.Checked;
        truth.ToolTipText = "On: only the lines heard through the Mask of Truth, drawn in the Mask of Truth window.";
        Theme.Apply(menu);
        return menu;
    }

    void ShowMoreMenu()
    {
        var menu = MoreMenu();
        menu.Closed += (_, _) => { if (IsHandleCreated && !IsDisposed) BeginInvoke(menu.Dispose); else menu.Dispose(); };
        menu.Show(_more, new Point(0, _more.Height));
    }

    /// Staged edits not yet written.
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Dirty => _session.Dirty;

    /// The Write buttons follow the section's own unsaved edits too (the section calls this when they change).
    internal void OthersChanged() => UpdateDirty();

    // ---- the line sources (D4) and the tab's pending changes (D3)
    /// The ordinary dialogue: every edit is recorded as a pending change.
    readonly TextLineSource _text;
    /// The lines said at places (set by the Schedules section; null: the panel stands alone and lists none).
    PlaceLineSource? _places;
    /// The Schedules tab's pending changes (null: the panel stands alone; its edits are only its session's).
    PendingChanges? _pending;

    /// Set by the Schedules section: the lines said at places as a second line source, and its pending changes, which
    /// record every text edit of this page (one undo and one Save for the tab) and read and put its text back through
    /// <see cref="DialogueTextLines"/>.
    internal void UseSources(PlaceLineSource places, PendingChanges pending)
    {
        _places = places;
        _pending = pending;
        pending.Text = new DialogueTextLines(_session);
    }

    /// An undo or redo of the tab put a text edit back: the list and the editor show the line as it is now.
    internal void TextChangedByHistory()
    {
        if (Store == null) return;
        var keep = _current;
        RebuildBase(); ApplyFilter();
        if (keep != null && Store.Find(keep.File, keep.Label) is { } now && _base.Contains(now)) SelectLine(now, fromList: false);
        else if (keep != null && !_base.Contains(keep)) SelectLine(null, fromList: false);
        _list.Invalidate();
        UpdateDirty();
        UpdateStatus();
    }

    /// The Schedules section's Save said what it did: the same sentence on this page's status line.
    internal void ShowSaved(string sentence, bool warn)
    {
        // kept at the head of the status line until the next edit, so a reload the save sets off doesn't hide it
        _statusNote = sentence;
        SetStatus(sentence, warn);
    }

    /// What the mirrored Save does into a chosen mod (<see cref="WriteVia"/>): the Schedules
    /// section's Save into that mod.
    internal Action<string>? SaveIntoRequested;

    /// Set by the Schedules section: the Talk row's Save shows the toolbar's Save (its words, whether it can be
    /// pressed, its tooltip) and pressing it presses that one (<see cref="SaveRequested"/>), so the tab has one Save
    /// (review S0). Null: the panel stands alone and saves by itself.
    internal Func<(string Text, bool Enabled, string Tip)>? SaveMirror;
    /// What the mirrored Save does: the Schedules section's own Save (the same as its toolbar button and Ctrl+S).
    internal Action? SaveRequested;

    public event Action? DirtyChanged;

    /// The language whose messages are shown and edited ("USen", "EUfr", …).
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Language => _language;

    /// Raised after the user picked another language (the lines of that language are loading).
    public event Action? LanguageChanged;

    // for tests: the Mask of Truth switch, the lines in the list (before the search narrows them), the status line and the preview
    internal ToggleSwitch TruthSwitch => _truth;
    internal IReadOnlyList<DialogueLine> ListedLines => _base;
    internal DialogueLine? CurrentLine => _current;
    internal string StatusText => _status.Text;
    internal TextBoxPreview BoxPreview => _box;
    internal bool Loaded => Store != null && !_loading;
    // tests: the line shown, typing into the editor, the pause after typing, New line…, Revert
    internal DialogueLine? ShownLine => _current;
    internal void TypeForTest(string text) => _editor.Text = text;
    /// The typing pauses: nothing waits on it any more (every keystroke is in the session or the store); the typing
    /// run ends, as when another line is chosen.
    internal void PauseForTest() => _pending?.Seal();
    internal bool SaveMirrored => SaveMirror != null;
    internal void NewLineForTest() => NewLine();
    internal void RevertForTest() => RevertLine();
    /// for tests: the "By conversation" switch and what the list shows, top to bottom: ("header", name), ("line",
    /// label), ("answer", label), ("note", text); repeats and jumps are ("repeat", label) / ("jump", label)
    internal ToggleSwitch ByConversation => _byTalk;
    // ---- the Lines page (tests): the chips, each line's When, the headers' counts, the quest steps
    internal LinesChip Chip { get => _chips.Chosen; set => _chips.Chosen = value; }
    internal IReadOnlyList<(string Label, string When)> ListedWhens => _list.Whens().ToList();
    internal IReadOnlyList<(string Header, string Meta, bool Dim)> ListedMetas => _list.Metas().ToList();
    internal IReadOnlyList<StepLines> QuestStepLines => _stepLines;
    internal bool LinesView => _list.LinesMode;
    internal void ActivateLink(string stepKey) => ShowStepDay?.Invoke(StepSchedule(stepKey));
    /// Reads the text now if it was never read (the search page asks before the Lines page was shown).
    internal void EnsureLoaded() { if (!_started) Reload(); }
    /// "⋯ › All dialogue": every line (true) or the character's.
    internal void UseAllDialogue(bool all) { if (all) _scopeAll.Checked = true; else _scopeChar.Checked = true; }
    /// The conversations as read from the game (null until read; the search page reads situations from them).
    internal DialogueIndex? Index => _index;
    /// "⋯"'s items, as the menu lists them (tests: nothing that was in the top row is lost).
    internal IReadOnlyList<string> MoreItems => MoreMenu().Items.Cast<ToolStripItem>().Where(i => i is not ToolStripSeparator).Select(i => i.Text ?? "").ToList();
    internal IReadOnlyList<(string Kind, string Text, int Depth)> ListedRows => _list.Describe();
    internal string? RowTip(int index) => _list.TipOf(index);
    internal void MoveSelection(int delta) => _list.MoveBy(delta);
    internal void ToggleConversation(string key) => ToggleGroup(key);
    internal string UsedText => _used.Text;
    internal TextBox SearchBox => _search;
    internal TextBox EditorBox => _editor;
    internal string TitleText => _title.Text;
    internal string HintText => _hint.Text;
    internal Button FitButton => _fitButton;
    internal void FitToBox() => FitLine();
    /// for tests: the mods offered under "Text from" and looked at for the default (instead of the user's library)
    internal Func<List<ModTarget>>? ModsHook { get; init; }
    /// Test hook: the text layer to show and save into instead of the library's (<see cref="TextLayer.For"/>).
    internal Func<TextLayer?>? LayerHook { get; init; }
    /// Test hook: answers "Move these text edits into the text layer?" (no message box may reach the desktop).
    internal Func<string, bool>? ConfirmImport { get; set; }
    internal void SaveForTest() => WriteClicked();
    internal string WriteLabel => _write.Text;
    internal bool WriteEnabled => _write.Enabled;
    internal bool RevertEnabled => _revert.Enabled;
    internal Task<string?> MoveIntoLayer(string modRoot) => ImportFromMod(modRoot);

    const string SaveTip = "Save the edited lines into your text layer. It is not a mod and has no switch: every install puts it on top of the mods that are on, so these lines read your way in the game from the next install (Ctrl+I). No mod is changed.";
    /// The mod whose text is shown (null: the game's own) — what "Text from" says.
    public string? TextSource => _session.LoadedMod;
    /// Raised after another text was loaded (another mod's, another language's).
    public event Action? TextSourceChanged;
    internal DialogueSession Session => _session;
    internal string TextSourceLabel => _from.Text;
    internal void ChooseTextSource(string? modRoot) => SetSource(modRoot);
    internal bool Asking => _session.Asking;
    internal string AskText => _askText.Text;
    internal void Answer(bool fit) => AnswerAsk(fit);
    internal void CancelAsk() { _session.CancelAsk(); HideAsk(null); }
    internal void WriteVia(string modRoot) => AskThenWrite(modRoot);
    internal IReadOnlyCollection<DialogueLine> StaleLines => _session.Stale.Keys.ToList();
    internal void Stale(bool use) => ResolveStale(use);
    internal void ListKey(Keys key) => _list.Press(key);
    internal DialogueDrafts Drafts => _session.Drafts;
    /// for tests: selects the first listed line with that label; false when there is none
    internal bool SelectLabel(string label)
    {
        var line = _base.FirstOrDefault(l => l.Label == label) ?? _session.Stale.Keys.FirstOrDefault(l => l.Label == label);
        if (line == null) return false;
        _picked = true;
        SelectLine(line, fromList: false);
        return ReferenceEquals(_current, line);
    }

    bool _editorOnly;
    /// The day sheet's line editor (R5): only the editor side shows (the line, the game's text box, Fit, Revert line,
    /// Reaction, "Text from ▾"); the list is the Lines view's. The same editor, the same pending entries and undo.
    internal bool EditorOnly { get => _editorOnly; set { if (_editorOnly == value) return; _editorOnly = value; MinimumSize = value ? new Size(240, 140) : new Size(420, 170); LayoutAll(); Invalidate(); } }

    /// The line in the editor was picked by the user (not the one a character opens on).
    internal bool PickedByUser => _picked;

    /// Where the edited line stands in the day's conversations, while the editor is beside them: its card, its place in
    /// it ("The first time · line 2"), whether a line comes before and after it, and who says it. Null: not in one.
    internal sealed record CardPlace(string Card, string Where, bool Before, bool After, string? Speaker);
    internal Func<DialogueLine, CardPlace?>? PlaceInCards { get; set; }
    /// "‹ Previous line" (-1) or "Next line ›" (1).
    internal event Action<int>? StepLine;
    /// Draws the head of the one who says the line.
    internal Action<Graphics, string, Rectangle>? DrawHead { get; set; }
    readonly Button _before = new() { Text = "‹ Previous line", Visible = false }, _after = new() { Text = "Next line ›", Visible = false };
    readonly Label _inCard = new() { Tag = "muted", AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleCenter, Visible = false };
    readonly Panel _head = new() { Visible = false };
    CardPlace? _cardPlace;

    /// The day's conversations or the pick in them changed: the title and the row under the text box follow.
    internal void CardsChanged() { ShowTitle(); LayoutAll(); }
    /// A head picture arrived.
    internal void HeadChanged() => _head.Invalidate();
    internal (string Title, string In, bool Before, bool After)? CardRow => _cardPlace == null ? null : (Loc.En(_title), Loc.En(_inCard), _before.Enabled, _after.Enabled);

    /// The line a conversation row names ("file:label"); null: the message files do not have it.
    internal DialogueLine? LineOf(string reference) =>
        reference.IndexOf(':') is int colon and > 0 && Store?.Find(reference[..colon], reference[(colon + 1)..]) is { } line ? line : null;
    internal bool PlaysOnce(string reference) => _index?.PlaysOnce(reference) == true;

    /// The conversations a row of a character's day starts, as cards.
    internal IReadOnlyList<TalkCard> CardsOfRow(string character, string schedule, int table) => _index == null || Store == null ? []
        : TalkCards.Of(_index.ConversationsFor(character).Where(c => c.Triggers.Any(t => t.Schedule == schedule && t.Table == table)), r => LineOf(r) != null, c => ConversationRows.SectionOf(c, character));

    /// Selects a line of the character by its message file and label (the day sheet's "Says on this row"), without
    /// leaving the page it is on; false when it isn't listed.
    internal bool SelectFileLine(string file, string label)
    {
        var line = _base.FirstOrDefault(l => l.Label == label && string.Equals(l.File, file, StringComparison.OrdinalIgnoreCase)) ?? _base.FirstOrDefault(l => l.Label == label);
        if (line == null) return false;
        _picked = true;
        SelectLine(line, fromList: false);
        return ReferenceEquals(_current, line);
    }

    /// Opens the very line a card names, whatever the Lines page lists just now (its switches don't hide cards).
    internal bool SelectReference(string reference)
    {
        if (LineOf(reference) is not { } line) return false;
        _picked = true;
        SelectLine(line, fromList: false);
        return ReferenceEquals(_current, line);
    }

    /// The lines said at a place, as the place line source has them now (the day sheet's place view).
    internal IReadOnlyList<DialogueLine> LinesAtPlace(string key) =>
        _places == null || _character == null ? [] : _places.Groups(_character).FirstOrDefault(g => g.Key == key)?.Lines ?? [];

    /// Selects a line said at a place in the editor (the day sheet's place view); false when there is no such line.
    internal bool SelectPlaceLine(string key, int index)
    {
        if (_places == null || _character == null) return false;
        _places.Groups(_character);
        if (_places.LineAt(key, index) is not { } line) return false;
        _picked = true;
        SelectLine(line, fromList: false);
        return ReferenceEquals(_current, line);
    }

    /// "New line here": a new line said at a place, selected in the editor.
    internal void AddLineAt(string key) => AddPlaceLine(key);

    /// The line in the editor: its message file and label (null: none).
    internal (string File, string Label)? EditedLine => _current is { } c ? (c.File, c.Label) : null;
    internal void FocusLineEditor() => FocusEditor();

    /// Writes the staged edits into that mod and says what came of it (see <see cref="DialogueWriteResult"/>):
    /// Written (into another mod than the one shown: the tab shows that mod's text afterwards); NeedsAnswer: edited
    /// lines do not fit the game's text box, so nothing was written and the tab asks (fit them, write as they are,
    /// or cancel; the edits stay, and the answer writes them; asked again while that question is open for the same
    /// mod, it writes them as they are); Nothing: no edits; Refused: the write failed (the status line says why;
    /// nothing is logged).
    public DialogueWriteResult WriteInto(string modRoot)
    {
        var result = InSession(modRoot, () => _session.Write(modRoot));
        Report(result);
        return result;
    }

    /// <see cref="WriteInto(string)"/> into a mod target.
    public DialogueWriteResult WriteInto(ModTarget mod) => WriteInto(mod.Root);

    /// Saves the staged edits into the studio's text layer (see <see cref="WriteInto(string)"/> for the answers; no
    /// mod is written).
    public DialogueWriteResult SaveToLayer() => WriteInto(SaveInstead ?? DialogueSession.LayerTarget);

    /// A mod Save writes the text into instead of the text layer (a guide lesson's own mod); null: the layer.
    internal string? SaveInstead { get; set; }

    /// Whose text shows follows the working mod again, after a lesson saved text into its own mod.
    internal void FollowWorkingModText()
    {
        if (!_session.SourceChosen) return;
        _session.ChooseNone();
        if (_started) Reload();
    }

    /// After a write. Into the mod the text came from: the written lines are the baseline now. Into another mod:
    /// the tab shows that mod's text, so that "edited" and "changed from the game" are measured against one mod.
    void Wrote(DialogueWriteResult.Written w)
    {
        if (w.ModRoot == DialogueSession.LayerTarget)
        {
            _list.Invalidate();
            if (_current != null) { _revert.Enabled = _current.Edited || _current.Layered; ShowTitle(); }
            UpdateDirty();
            UpdateStatus();
            SetStatus(w.Sentence, warn: false);
            ShowUsed();
            return;
        }
        if (w.OtherMod)
        {
            string? was = _session.LoadedMod;
            _afterLoad = w.Summary + $". The tab now shows {w.ModName}'s text" + (was == null ? "." : $" (it showed {NameOf(was)}'s).");
            Reload();
            return;
        }
        _list.Invalidate();
        if (_current != null) _revert.Enabled = _current.Edited;
        UpdateDirty();
        SetStatus(w.Summary + ".", warn: false);
        ShowUsed();
    }

    string NameOf(string? modRoot) => _session.NameOf(modRoot);

    // ------------------------------------------------------------------ whose text

    string? _lastWorkshop, _afterLoad;
    int _retries;

    void PickSource()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripLabel("Show and edit the text of:"));
        // what the next install leaves: the mods that are on, merged per line (the dialogue swap's lines, then load order)
        var inGame = (ToolStripMenuItem)menu.Items.Add("In the game (the mods that are on, as installed)", null, (_, _) => SetSource(DialogueSession.InGame));
        inGame.Checked = _session.LoadedMod == DialogueSession.InGame;
        inGame.ToolTipText = "What each line will say in the game after the next install: your text layer, then the player swap's lines, then the mods by load order.";
        var game = (ToolStripMenuItem)menu.Items.Add("The game's own text", null, (_, _) => SetSource(null));
        game.Checked = _session.LoadedMod == null;
        foreach (var m in _session.ModsWithText)
        {
            var item = (ToolStripMenuItem)menu.Items.Add(DialogueSession.SameMod(m.Root, _modRoot()) ? m.Name + "   (your working mod)" : m.Name, null, (_, _) => SetSource(m.Root));
            item.Checked = DialogueSession.SameMod(m.Root, _session.LoadedMod);
        }
        if (_session.ModsWithText.Count == 0) menu.Items.Add(new ToolStripLabel($"No mod has {_language} text yet") { Enabled = false });
        if (_session.ModsWithText.Count > 0 && _session.Layer != null)
        {
            // migration (1.5.3): text edits made into a mod before the text layer can be moved into it; the mod stays as it is
            menu.Items.Add(new ToolStripSeparator());
            var move = new ToolStripMenuItem("Move text edits into the text layer");
            foreach (var m in _session.ModsWithText) move.DropDownItems.Add($"From {m.Name}…", null, (_, _) => _ = ImportFromMod(m.Root));
            menu.Items.Add(move);
        }
        menu.Closed += (_, _) => { if (IsHandleCreated && !IsDisposed) BeginInvoke(menu.Dispose); else menu.Dispose(); };
        menu.Show(_from, new Point(0, _from.Height));
    }

    void SetSource(string? modRoot)
    {
        if (_loading) return;
        if (_session.Choose(modRoot)) Reload();       // unwritten edits stay kept with the text they were made on
    }

    // ------------------------------------------------------------------ loading

    /// Set by the window: true while a write into a mod is under way (a swap): a reload the text changing asked for
    /// waits until it has ended, so it never reads a half-written mod.
    internal Func<bool>? WritesUnderWay { get; set; }

    readonly System.Windows.Forms.Timer _outsideTimer = new() { Interval = 600 };
    bool _outsideHooked;
    (string File, string Label)? _reselect;

    /// The text the tab shows may have changed outside it (DLG-C2): a mod's message archive was written (a swap, a
    /// name plate, the Schedules tab: <paramref name="modRoot"/> and <paramref name="romfsPath"/>), or the mods that
    /// are on changed (switched, installed, moved in the load order: both null). The tab reads its text again (soon
    /// after, once nothing is being written) when it is the text shown: the mod's own, or "in the game". Edits not
    /// saved yet are kept and put back; one whose line changed underneath is listed as stale.
    public void TextChangedOutside(string? modRoot, string? romfsPath)
    {
        if (!_started || IsDisposed) return;
        string? shown = _session.LoadedMod;
        bool inGame = shown == DialogueSession.InGame;
        bool ours = modRoot == null
            ? inGame                                                   // the mods that are on: only "in the game" follows them
            : inGame || (shown != null && DialogueSession.SameMod(shown, modRoot) && (romfsPath == null || Store == null || romfsPath.Equals(Store.RomfsPath, StringComparison.OrdinalIgnoreCase)))
              || (shown == null && !_session.SourceChosen && DialogueSession.SameMod(modRoot, _modRoot()));   // the working mod got its own text
        if (!ours) return;
        _outsideWho = modRoot == null ? "the mods that are on" : NameOf(modRoot);
        // a tab that isn't shown reads nothing (on a 2-core PC the reading would compete with the swap or install
        // that set it off): it reads once, when it is shown again
        if (!Visible) { _outsideTimer.Stop(); _reloadWhenShown = true; return; }
        if (!_outsideHooked)
        {
            _outsideHooked = true;
            _outsideTimer.Tick += (_, _) =>
            {
                if (IsDisposed) { _outsideTimer.Stop(); return; }
                if (!Visible) { _outsideTimer.Stop(); _reloadWhenShown = true; return; }   // hidden meanwhile: when it is shown
                if (_loading || (WritesUnderWay?.Invoke() ?? false)) return;    // try again at the next tick
                _outsideTimer.Stop();
                if (_current != null) _reselect = (_current.File, _current.Label);
                _afterLoad ??= $"The text changed outside this tab ({_outsideWho}): it was read again.";
                Reload();
            };
        }
        _outsideTimer.Stop();
        _outsideTimer.Start();
    }

    string _outsideWho = "";
    bool _reloadWhenShown;

    /// For tests: a reload the text changing asked for is waiting.
    internal bool ReloadWaiting => _outsideTimer.Enabled;
    /// For tests: the text changed while the tab was hidden; it is read again when the tab is shown.
    internal bool ReloadWhenShown => _reloadWhenShown;

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible || !_reloadWhenShown || IsDisposed || !_started) return;
        _reloadWhenShown = false;
        // the same question as when it changed: "in the game" follows the mods that are on, a mod's text its mod.
        // Through the same pause, so it still waits for a write under way.
        string? shown = _session.LoadedMod;
        if (shown == DialogueSession.InGame) TextChangedOutside(null, null);
        else if (shown != null) TextChangedOutside(shown, null);
        else if (_modRoot() is { Length: > 0 } working && !_session.SourceChosen) TextChangedOutside(working, null);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!_started) Reload();
    }

    async void Reload()
    {
        _started = true;
        // the loading goes on after its awaits on this thread, which needs the thread's WinForms context. The app's
        // UI thread always has it (Application.Run); a thread that only shows forms (offscreen hosts, tests) can be
        // without it — then the rest of the loading ran on a pool thread, beside the UI
        if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext && IsHandleCreated && !InvokeRequired)
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        int gen = ++_loadGen;
        string lang = _language;
        string? workshop = _modRoot();
        _lastWorkshop = workshop;
        _session.Language = lang;
        _loading = true; _loadError = null; _progress = null;
        HideAsk(null);
        _draftTimer.Stop();
        // a place line typed is in the schedule session already, keystroke by keystroke: a reload drops nothing (TXT-B8)
        _pending?.Seal();
        _reloadWhenShown = false;
        _session.Close();               // its edits are kept first
        _current = null;
        RebuildBase(); ApplyFilter(); UpdateDirty();
        try
        {
            var plan = _session.Plan(workshop);
            var text = await Task.Run(() => _session.Read(plan));
            if (gen != _loadGen || IsDisposed) return;
            foreach (var note in _session.Open(text)) _log(note);
            // a layer that couldn't be read: said in the status line, where Save's refusal will be too (TXT-B1)
            if (text.LayerProblem is { } unread) _afterLoad = DialogueSession.LayerUnreadNote(unread);
            _retries = 0;
            _from.Text = "Text from: " + NameOf(text.Mod) + " ▾";
            _settingLang = true;
            _lang.Items.Clear();
            foreach (var l in text.Languages) _lang.Items.Add(l);
            _lang.SelectedItem = lang;
            _settingLang = false;
            LayoutAll();
            RebuildBase(); ApplyFilter(); UpdateDirty();
            TextSourceChanged?.Invoke();
            // who speaks each line: kept per game dump (DialogueIndex), so asking again is cheap once it is read; an
            // index whose conversations could not be worked out is not kept, and the next load asks again
            if (_index is not { Complete: true } || _indexDump != _studio.DumpGeneration)
            {
                int dump = _studio.DumpGeneration;
                bool first = _index == null;
                if (first) { _progress = "Finding out who speaks each line (first time only)…"; UpdateStatus(); }
                var index = await Task.Run(() => { var i = DialogueIndex.Load(_studio); _ = i.Once; return i; });
                if (IsDisposed) return;
                _index = index; _indexDump = dump;
                if (index.Info is { FromCache: false } info)
                {
                    _log($"Dialogue: read the game's {info.FlowFiles} event flows and worked out the conversations in {info.Milliseconds / 1000.0:0.0} s (kept for next time).");
                    if (info.Problems.Count > 0) _log($"Dialogue: {info.Problems.Count} event flow{(info.Problems.Count == 1 ? "" : "s")} could not be read, e.g. {info.Problems[0]}");
                }
                if (gen != _loadGen) return;
                if (first) _fromTop = !_picked;        // the list regroups by conversation: start at its top unless a line was chosen
            }
            _loading = false; _progress = null;
            RebuildBase(); ApplyFilter();
            if (_reselect is { } again)
            {
                _reselect = null;
                if (Store?.Find(again.File, again.Label) is { } back && _base.Contains(back)) SelectLine(back, fromList: false);
            }
            ShowUsed();
            ConversationsReady?.Invoke();
            if (_afterLoad is { } after) { _afterLoad = null; _statusNote = after; UpdateStatus(); }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException && _retries++ < 2)
        {
            // the game dump was changed while it was being read: read the new one
            if (gen != _loadGen || IsDisposed) return;
            _loading = false;
            Reload();
        }
        catch (Exception ex)
        {
            if (gen != _loadGen || IsDisposed) return;
            _loading = false; _progress = null;
            if (Store == null) _loadError = "Dialogue could not be loaded: " + ex.Message;
            else _log("Dialogue: could not read the event flows: " + ex.Message);
            RebuildBase(); ApplyFilter();
        }
    }

    void LanguagePicked()
    {
        if (_settingLang || _lang.SelectedItem is not string lang || lang == _language) return;
        // edits stay with their language (kept by the app), so nothing is lost by switching
        _language = lang;
        Reload();
        LanguageChanged?.Invoke();
    }

    // ------------------------------------------------------------------ list contents

    bool AllScope => _scopeAll.Checked;
    bool TruthOnly => _truth.Checked;

    void TruthToggled()
    {
        _box.ForceTruth = TruthOnly;
        RebuildBase(); ApplyFilter();
    }

    void ScopeChanged()
    {
        _search.PlaceholderText = SearchPlaceholder();
        LayoutAll();
        RebuildBase(); ApplyFilter();
    }

    /// "Search Darunia Child's lines (Ctrl+F)"; "Search all dialogue (Ctrl+F)".
    string SearchPlaceholder() => AllScope ? "Search all dialogue (Ctrl+F)"
        : _character != null ? $"Search {OotModStudio.Schedule.PeopleNames.Name(_character)}'s lines (Ctrl+F)" : "Search this character's lines (Ctrl+F)";

    /// The lines of the scope, sorted by file (the character's own file first) and label.
    void RebuildBase() => _base = ConversationRows.InScope(Store, _index, _character, AllScope, TruthOnly);

    int _shown, _groups;
    bool _picked;                 // the user chose the selected line
    bool _fromTop;                // the next listing selects its first line (the conversations just arrived)
    List<Conversation> _conversations = [];
    /// What starts each line of a character, by "file:label": the (schedule, table) of every conversation that says it.
    /// Empty while the conversations are not read.
    internal Dictionary<string, List<(string Schedule, int Table)>> TriggersByLine(string character)
    {
        var res = new Dictionary<string, List<(string, int)>>(StringComparer.Ordinal);
        if (_index == null) return res;
        foreach (var c in _index.ConversationsFor(character))
            foreach (var r in c.Rows)
                if (r.Reference is { } reference && reference.IndexOf(':') is var colon and > 0 && Store?.Find(reference[..colon], reference[(colon + 1)..]) is { } line)
                {
                    string key = line.File + ":" + line.Label;   // the store's spelling, as a search hit names it
                    if (!res.TryGetValue(key, out var l)) res[key] = l = [];
                    l.AddRange(c.Triggers.Select(t => (t.Schedule, t.Table)));
                }
        return res;
    }

    /// The lines and conversations were read (the day sheet's inspector lists a row's lines from them).
    public event Action? ConversationsReady;

    /// The lines a row (schedule table) of a character's day says (the day sheet's inspector, R4): the conversations
    /// that table's events start, in order, each line once: (conversation name, message file, label, text). Empty
    /// while the conversations are not read yet.
    internal IReadOnlyList<(string Conversation, string File, string Label, string Text)> LinesOfRow(string character, string schedule, int table)
    {
        if (_index == null || Store is not { } store) return [];
        var res = new List<(string, string, string, string)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in _index.ConversationsFor(character).Where(c => c.Triggers.Any(t => t.Schedule == schedule && t.Table == table)))
            foreach (var r in c.Rows)
            {
                if (r.Reference is not { } reference || !seen.Add(reference)) continue;
                int colon = reference.IndexOf(':');
                if (colon <= 0 || store.Find(reference[..colon], reference[(colon + 1)..]) is not { } line) continue;
                res.Add((c.Name, line.File, line.Label, line.Preview));
            }
        return res;
    }

    /// The location slot shown (null: the whole character): which conversations it lists and how a shared one is marked.
    public sealed record SlotLines(Func<Conversation, (bool Show, string? Note)> Conversation, bool KeepsUnreached);
    SlotLines? _slot;
    public SlotLines? Slot { get => _slot; set { _slot = value; if (_character != null) ApplyFilter(); } }
    readonly HashSet<string> _folded = new(StringComparer.Ordinal);

    /// The Lines page: every section with lines starts open (owner-approved; they all started folded before), and
    /// every quest step starts folded. Kept for the tests that set it: off clears what the user folded.
    internal bool FoldByDefault { get => _foldByDefault; set { _foldByDefault = value; if (!value) _folded.Clear(); } }
    bool _foldByDefault = true;

    /// Another character: nothing folded (a quest step's key in <see cref="_folded"/> means it is OPEN).
    void FoldSections() => _folded.Clear();

    /// The places' lines changed (a place edit, an undo, a write): the list follows. The line being typed is the
    /// session's already, so listing again never undoes typing.
    public void RefreshPlaces() { if (!AllScope && _character != null && Store != null) ApplyFilter(); }

    // ---- lines said at places: the place line source's sections (D4); the list keeps only which place sections the
    // user has seen (a new one starts folded)
    readonly HashSet<string> _seenPlaces = new(StringComparer.Ordinal);
    string? _showPlace;

    IReadOnlyList<PlaceGroup> PlaceGroups()
    {
        if (AllScope || _character == null || _places == null) return [];
        var groups = _places.Groups(_character);
        foreach (var g in groups) _seenPlaces.Add(g.Key);   // open, as every section with lines
        return groups;
    }

    /// Opens a place's section and selects its first line; a place with no lines gets one to type over.
    public void ShowPlace(string key)
    {
        if (Store == null || _character == null || _places == null) { _showPlace = key; return; }
        _folded.Remove(key);
        ApplyFilter();
        var first = _places.LineAt(key, 0);
        // the user asked for this place: the conversations arriving later (the first listing) don't move the
        // selection back to the top of the list
        _picked = true;
        if (first == null) { AddPlaceLine(key); return; }
        SelectLine(first, fromList: false);
        FocusEditor();
    }

    /// Adds a line at the end of a place's lines ("New line", selected so typing replaces it).
    void AddPlaceLine(string key)
    {
        if (_places == null) return;
        var (index, why) = _places.Add(key);
        if (why != null) { SetStatus(why, warn: true); return; }
        _folded.Remove(key);
        ApplyFilter();
        var added = _places.LineAt(key, index);
        if (added == null) return;
        SelectLine(added, fromList: false);
        FocusEditor();
        _editor.SelectAll();
        SetStatus($"Added {added.Label} at {_places.Title(key)}: type what the character says there. It is saved with the schedule edits (Save to the mod).", warn: false);
    }

    /// Takes a line said at a place away (the last one: the place has no lines of its own any more).
    void RemovePlaceLine(DialogueLine line)
    {
        if (_places?.Remove(line) is { } why) { SetStatus(why, warn: true); return; }
        _current = null;
        ApplyFilter();
        SetStatus($"Removed {line.Label}.", warn: false);
    }

    /// The list is grouped by conversation: a character is shown, the switch is on, and the event flows are read.
    bool Grouped => !AllScope && _byTalk.Checked && _index != null && _character != null && Store != null;

    void ToggleGroup(string key)
    {
        bool added = !_folded.Remove(key);
        if (added) _folded.Add(key);
        // a quest step's key in the set means open: removing it folds it
        bool folding = key.StartsWith(LinesLayout.StepPrefix, StringComparison.Ordinal) ? !added : added;
        // folding the group the selection is in: the selection rests on its header (not on the same line elsewhere)
        if (folding && (_list.SelectedKey == key || (key.StartsWith('§') && _list.SelectedKey is { } k && SectionOfKey(k) == key))) _fromTop = true;
        ApplyFilter(nearKey: key);
    }

    /// The section key ("§When you talk to them") a group key is listed under, from the rows as they are.
    string? SectionOfKey(string key)
    {
        string? section = null;
        foreach (var r in _list.Describe().Zip(Enumerable.Range(0, int.MaxValue)))
        {
            string? k = _list.KeyOf(r.Second);
            if (r.First.Kind == "section") section = k;
            else if (k == key) return section;
        }
        return null;
    }

    void ApplyFilter(string? nearKey = null)
    {
        // "words" in quotes search all dialogue (the Schedules section's search page): the list isn't narrowed by them
        string typed = _search.Text;
        bool quoted = IsQuoted(typed, out _) || IsQuoteStarted(typed);
        var words = quoted ? [] : typed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _conversations = !AllScope && _index != null && _character != null ? _index.ConversationsFor(_character) : [];
        var shown = _base;
        // a location slot: only the conversations its tables start, a shared one marked
        // "shared with …"; lines only other slots' conversations say are left out; lines no conversation says stay
        // only in the Everywhere slot (the data can't tell where they are said)
        if (!AllScope && Slot is { } slot && _conversations.Count > 0)
        {
            var kept = new List<Conversation>();
            foreach (var c in _conversations)
            {
                var (show, note) = slot.Conversation(c);
                if (!show) continue;
                kept.Add(note == null ? c : new Conversation { Flow = c.Flow, EntryPoint = c.EntryPoint, Rows = c.Rows, Triggers = c.Triggers, Truncated = c.Truncated, Note = note });
            }
            // a flow names a line by "file:label" in its own spelling: the store finds the line object it means
            var store = Store;
            HashSet<DialogueLine> Said(IEnumerable<Conversation> cs)
            {
                var res = new HashSet<DialogueLine>(ReferenceEqualityComparer.Instance);
                if (store == null) return res;
                foreach (var reference in cs.SelectMany(c => c.Rows).Select(r => r.Reference).OfType<string>())
                {
                    int colon = reference.IndexOf(':');
                    if (colon > 0 && store.Find(reference[..colon], reference[(colon + 1)..]) is { } l) res.Add(l);
                }
                return res;
            }
            var keptLines = Said(kept);
            var allLines = Said(_conversations);
            shown = _base.Where(l => keptLines.Contains(l) || !allLines.Contains(l) && slot.KeepsUnreached).ToList();
            _conversations = kept;
        }
        var stale = _session.Stale.ToDictionary(kv => kv.Key, kv => kv.Value.Markup);
        var places = PlaceGroups();
        // the Lines page: by conversation, in its five sections (LinesLayout); by label (Grouped off) and All dialogue
        // as before, by file
        bool lines = Grouped && _conversations.Count > 0;
        List<ListRow> rows;
        if (lines)
        {
            var steps = StepsOf?.Invoke(_character!) ?? [];
            var listing = LinesLayout.Build(shown, words, stale, _folded, Store!, _conversations, _character!, TruthOnly, places, steps, _chips.Chosen);
            rows = listing.Rows; _shown = listing.Shown; _groups = listing.Conversations;
            _stepLines = listing.Steps.ToList();
            _chips.Counts = listing.Chips;
        }
        else
        {
            var listing = ConversationRows.Build(shown, words, stale, _folded, Store, Grouped ? _conversations : null, _character, TruthOnly, places);
            rows = listing.Rows; _shown = listing.Shown; _groups = listing.Groups;
            _stepLines = [];
        }
        if (_list.LinesMode != lines) { _list.LinesMode = lines; LayoutAll(); }
        var keep = _fromTop ? null : _current;
        _fromTop = false;
        _list.SetRows(rows, keep, nearKey);
        if (!ReferenceEquals(_list.SelectedLine, _current)) SelectLine(_list.SelectedLine, fromList: true);
        UpdateStatus();
        if (IsQuoted(typed, out var term) && !_quotedSent.Equals(term, StringComparison.Ordinal)) { _quotedSent = term; QuotedSearch?.Invoke(term); }
        else if (!quoted) _quotedSent = "";
        if (_showPlace is { } pending && Store != null && _character != null && IsHandleCreated) { _showPlace = null; BeginInvoke(() => ShowPlace(pending)); }
    }

    bool Unspoken(DialogueLine l) => _index != null && _index.UseOf(l) == DialogueUse.Unspoken;

    // ------------------------------------------------------------------ status line

    void Tone(Label l, bool warn)
    {
        l.Tag = warn ? "warn" : "muted";
        l.ForeColor = warn ? Theme.Warn : Theme.Muted;
    }

    void SetStatus(string text, bool warn)
    {
        Tone(_status, warn);
        _status.Text = text;
        _tips.SetToolTip(_status, text);
    }

    void UpdateStatus()
    {
        _new.Enabled = Store != null && (_current != null || _character != null);
        if (_loadError != null) { SetStatus(_loadError, warn: true); return; }
        if (Store == null) { SetStatus(_started ? "Loading dialogue…" : "", warn: false); return; }
        if (!AllScope && _character == null) { SetStatus("Pick a character to see its lines, or switch to All dialogue.", warn: false); return; }
        var parts = new List<string>();
        if (_statusNote != null) parts.Add(_statusNote);
        bool filtered = _search.Text.Trim().Length > 0;
        string what = AllScope ? "all dialogue" : _character!;
        if (TruthOnly && _base.Count == 0) parts.Add(AllScope ? "No Mask of Truth lines" : "This character has no Mask of Truth lines");
        else parts.Add(filtered ? $"{_shown} of {_base.Count} lines match" : $"{_base.Count} {(TruthOnly ? "Mask of Truth " : "")}line{(_base.Count == 1 ? "" : "s")}" + (_list.LinesMode ? "" : " · " + what));
        if (Grouped && _groups > 0 && !filtered) parts.Add($"{_groups} conversation{(_groups == 1 ? "" : "s")}");
        if (!AllScope && _base.Count == 0 && !filtered && !TruthOnly)
            parts.Add(Store.HasFile(DialogueStore.CharacterFile(_character!)) ? "its message file is empty" : "this character has no message file (it may speak through another character's flow: try All dialogue)");
        int edited = Store.Edited.Count;
        if (edited > 0) parts.Add($"{edited} edited, not saved yet");
        int layered = _base.Count(l => l.Layered);
        if (layered > 0) parts.Add($"{layered} from your text layer (on top of every install)");
        string events = !AllScope && _events.Count > 0 ? "schedule events: " + string.Join(", ", _events) : "";
        // the Lines page: the event names go to the tooltip, the keys that search take their place
        if (_list.LinesMode) { if (_statusNote == null && edited == 0) parts.Add("Ctrl+F searches · \"quotes\" in Characters search all dialogue"); }
        else if (events.Length > 0) parts.Add(events);
        if (_progress != null) parts.Add(_progress);
        string text = string.Join(" · ", parts);
        SetStatus(text, warn: false);
        if (_list.LinesMode && events.Length > 0) _tips.SetToolTip(_status, text + "\n" + events);
    }

    void UpdateDirty()
    {
        bool d = Dirty;
        if (SaveMirror is { } mirror)
        {
            var m = mirror();
            _write.Enabled = m.Enabled;
        }
        else _write.Enabled = Dirty;
        RefreshWriteLabel();
        if (d == _lastDirty) return;
        _lastDirty = d;
        DirtyChanged?.Invoke();
    }

    // ------------------------------------------------------------------ the editor

    void SelectLine(DialogueLine? line, bool fromList)
    {
        // another line: its typing is an entry of its own (the one typed until now stays one undo step)
        if (!ReferenceEquals(line, _current)) _pending?.Seal();
        _current = line;
        _settingEditor = true;
        _editor.Text = line?.Markup.Replace("\n", "\r\n") ?? "";
        _editor.ReadOnly = line == null;
        _settingEditor = false;
        ShowTitle();
        ShowReaction();
        bool atPlace = line != null && _places?.Owns(line) == true;
        _revert.Enabled = atPlace || (line?.Edited ?? false) || (line?.Layered ?? false);
        _tips.SetToolTip(_revert, atPlace ? "Remove this line from the place (the place keeps its other lines)"
            : line is { Edited: false, Layered: true } ? $"Take this line out of your text layer: it reads as {_session.WhoseText(_session.LoadedMod)} text again, in the game from the next install"
            : "Take back the changes to the selected line (removes a line you added)");
        _new.Enabled = Store != null && (line != null || _character != null);
        ShowHint(null);
        ShowPreview(restart: true);
        ShowUsed();
        if (!fromList) { _list.Select(line); ShowTitle(); }
    }

    void ShowTitle()
    {
        var line = _current;
        _cardPlace = _editorOnly && line != null ? PlaceInCards?.Invoke(line) : null;
        if (_cardPlace is { } place)
        {
            _before.Enabled = place.Before; _after.Enabled = place.After;
            _inCard.Text = (Loc.Current == "en" ? "in " : "") + $"“{place.Card}”";
            if (Loc.En(_title) != place.Where) _title.Text = place.Where;
            _tips.SetToolTip(_title, line!.Reference);
            _head.Invalidate();
            return;
        }
        // the Lines page: the label and when it is said ("Talk_02 · The first time"); the file is in the tooltip
        string? when = _list.LinesMode && _list.SelectedRow is { Line: { } sl } row && ReferenceEquals(sl, line) && !string.IsNullOrEmpty(row.When) ? row.When : null;
        string text = line == null ? "" : (_list.LinesMode ? line.Label + (when != null ? "  ·  " + when : "") : $"{line.Label}  ·  {(line.File.EndsWith(".msbt", StringComparison.Ordinal) ? line.File[..^5] : line.File)}")
            + (line.Added ? "  ·  new line" : line.Layered ? (line.Edited ? "  ·  your text layer, edited" : "  ·  your text layer") : line.GameMarkup == null ? "  ·  a line the mod added"
               : !line.Altered ? ""
               : !line.Edited && line.Origin is { Kind: TextContributor.DialogueSwap } swap ? "  ·  " + swap.Describe
               : !line.Edited && _session.LoadedMod == DialogueSession.InGame && line.Origin is { Kind: TextContributor.Mod, Mod: { } by } ? $"  ·  changed from the game's text by {by}"
               : "  ·  changed from the game's text");
        if (_title.Text == text) return;
        _title.Text = text;
        string? whenFull = _list.SelectedRow is { Line: { } tl } trow && ReferenceEquals(tl, line) ? trow.WhenTip : null;
        string? tipText = string.Join("\n", new[] { line?.Reference, whenFull, line is { Altered: true, GameMarkup: { } game } ? "The game's own text:\n" + game : null }.Where(s => !string.IsNullOrEmpty(s)));
        _tips.SetToolTip(_title, string.IsNullOrEmpty(tipText) ? null : tipText);
    }

    string? _statusNote;            // what a write that changed whose text is shown said; until the next edit

    void EditorChanged()
    {
        if (_settingEditor || _current == null || Store == null) return;
        ShowReaction();
        if (_places is { } places && places.Where(_current) is { } at)
        {
            // a line said at a place (D4): into the schedule session at once, the run's keystrokes one undo step
            string? refused = places.Edit(_current, _editor.Text.Replace("\r\n", "\n"));
            ShowHint(refused != null ? "Not saved yet: " + refused : $"Said at {at.Title} · kept with the schedule edits, saved with them (Save to the mod)");
            ShowPreview(restart: false);
            _list.Invalidate();
            UpdateDirty();
            return;
        }
        _statusNote = null;
        ShowHint(_text.Edit(_current, _editor.Text) is { } why ? "Not saved yet: " + why : null);
        ShowPreview(restart: false);
        ShowTitle();
        _revert.Enabled = _current.Edited || _current.Layered;
        _list.Invalidate();
        UpdateDirty();
        UpdateStatus();
    }

    // ------------------------------------------------------------------ the reaction a line is said with

    string ReactionNow => Reactions.Of(_editor.Text.Replace("\r\n", "\n")) ?? "none";
    internal string ReactionText => "Reaction: " + ReactionNow;

    void ShowReaction()
    {
        string text = ReactionText + " ▾";
        _reaction.Enabled = _current != null && !_editor.ReadOnly;
        if (_reaction.Text == text) return;
        _reaction.Text = text;
        LayoutAll();
    }

    /// The reactions to pick from: the character's own (the lines listed now) first, then the rest the game uses.
    internal List<Reactions.Choice> ReactionChoices()
    {
        if (Store is not { } store) return [];
        if (!ReferenceEquals(_reactionsOf, store) || _reactionsAll == null)
        {
            _reactionsAll = Reactions.Ranked(store.AllLines(), []);
            _reactionsOf = store;
        }
        var mine = Reactions.Ranked(_base, []).ToDictionary(c => c.Name, c => c.All, StringComparer.Ordinal);
        return _reactionsAll.Select(c => c with { Here = mine.GetValueOrDefault(c.Name) })
            .Concat(mine.Where(kv => !_reactionsAll.Any(c => c.Name == kv.Key)).Select(kv => new Reactions.Choice(kv.Key, kv.Value, kv.Value)))
            .OrderByDescending(c => c.Here > 0).ThenByDescending(c => c.Here).ThenByDescending(c => c.All).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
    }

    void ShowReactionMenu()
    {
        if (_current == null || _editor.ReadOnly) return;
        var choices = ReactionChoices();
        string now = ReactionNow;
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripLabel("Say this line with:") { ForeColor = Theme.Muted });
        var none = (ToolStripMenuItem)menu.Items.Add("No reaction", null, (_, _) => ApplyReaction(null));
        none.Checked = now == "none";
        var own = choices.Where(c => c.Here > 0).ToList();
        if (own.Count > 0)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripLabel(_character != null ? "This character's" : "In the lines listed") { ForeColor = Theme.Muted });
            foreach (var c in own) Item(menu.Items, c, $"{c.Here} line{(c.Here == 1 ? "" : "s")} here");
        }
        var rest = choices.Where(c => c.Here == 0).ToList();
        if (rest.Count > 0)
        {
            menu.Items.Add(new ToolStripSeparator());
            var more = new ToolStripMenuItem($"Other reactions in the game ({rest.Count})");
            foreach (var c in rest) Item(more.DropDownItems, c, $"{c.All} line{(c.All == 1 ? "" : "s")}");
            menu.Items.Add(more);
        }
        menu.Closed += (_, _) => { if (IsHandleCreated && !IsDisposed) BeginInvoke(menu.Dispose); else menu.Dispose(); };
        menu.Show(_reaction, new Point(0, _reaction.Height));

        void Item(ToolStripItemCollection into, Reactions.Choice c, string count)
        {
            var item = new ToolStripMenuItem(c.Name) { ShortcutKeyDisplayString = count, Checked = c.Name == now };
            item.Click += (_, _) => ApplyReaction(c.Name);
            into.Add(item);
        }
    }

    /// Sets, changes or removes the line's reaction as one edit of the editor (Ctrl+Z takes it back).
    void ApplyReaction(string? name)
    {
        if (_current == null || _editor.ReadOnly) return;
        string now = _editor.Text.Replace("\r\n", "\n");
        string next = Reactions.Set(now, name);
        if (next == now) return;
        if (_editor.IsHandleCreated)
        {
            _editor.Focus();
            _editor.SelectAll();
            _editor.SelectedText = next.Replace("\n", "\r\n");
        }
        if (_editor.Text.Replace("\r\n", "\n") != next) _editor.Text = next.Replace("\n", "\r\n");
        ShowReaction();
    }

    internal void ChooseReactionForTest(string? name) => ApplyReaction(name);

    // ------------------------------------------------------------------ does it fit the text box

    /// The measure of the game's talk window (once the text box is loaded).
    TextFit? Fit => _session.Measure;

    static string? ElsewhereNote(DialogueLine line) => DialogueSession.ElsewhereNote(line);

    /// What does not fit of the text in the editor (also while it is not valid markup yet); null: it fits.
    string? FitProblem()
    {
        if (_current == null || ElsewhereNote(_current) != null || Fit is not { } fit || !fit.CanMeasure(_editor.Text)) return null;
        var problems = fit.Problems(_editor.Text.Replace("\r\n", "\n"));
        return problems.Count == 0 ? null : string.Join(" · ", problems.Take(2)) + (problems.Count > 2 ? $" · and {problems.Count - 2} more" : "") + " — the game does not wrap text. “Fit” (Ctrl+Shift+F) breaks it for you.";
    }

    static string MsbtMarkupPreview(string markup)
    {
        string one = markup.Replace("\n", " ");
        return one.Length > 70 ? one[..70] + "…" : one;
    }

    /// "Fit to box": the editor's text broken again so that it fits, as one edit that Ctrl+Z takes back.
    void FitLine()
    {
        if (_current == null || _editor.ReadOnly || Fit is not { } fit) return;
        string now = _editor.Text.Replace("\r\n", "\n");
        string fitted = fit.Fit(now);
        if (fitted == now) { SetStatus(fit.Fits(now) ? "The text already fits the box." : "A word is wider than the text box: it has to be shortened by hand.", warn: !fit.Fits(now)); return; }
        _editor.Focus();
        _editor.SelectAll();
        _editor.SelectedText = fitted.Replace("\n", "\r\n");          // one undoable edit
        if (_editor.Text.Replace("\r\n", "\n") != fitted) _editor.Text = fitted.Replace("\n", "\r\n");      // (no handle yet: set it plainly)
        SetStatus($"{_current.Label} now fits the box: {fit.Measure(fitted).Count(l => l.Page == 0)} line{(fit.Measure(fitted).Count(l => l.Page == 0) == 1 ? "" : "s")}" + (fitted.Contains("{page}") && !now.Contains("{page}") ? ", on more than one page" : "") + ". Ctrl+Z in the editor takes it back.", warn: false);
    }

    /// Before a write with lines that run off the text box: the bottom row asks once what to do. Nothing is
    /// written until it is answered; the edits stay as they are meanwhile.
    void ShowAsk(int count)
    {
        _askShown = true;
        _askText.Text = $"{count} line{(count == 1 ? " runs" : "s run")} off the text box —";
        string verb = _session.AskTarget == DialogueSession.LayerTarget ? "save" : "write";
        _askFit.Text = count == 1 ? $"Fit it and {verb}" : $"Fit them and {verb}";
        _askAsIs.Text = verb == "save" ? (count == 1 ? "Save as it is" : "Save as they are") : (count == 1 ? "Write as it is" : "Write as they are");
        foreach (var link in new[] { _askFit, _askAsIs, _askCancel }) { link.LinkColor = Theme.Accent; link.ActiveLinkColor = Theme.Text; link.VisitedLinkColor = Theme.Accent; link.BackColor = Color.Transparent; }
        _askText.ForeColor = Theme.Warn;
        _ask.BackColor = BackColor;
        _ask.Visible = true;
        LayoutAll();
        _ask.BringToFront();
        _askFit.Focus();
    }

    /// The question's row is up (read apart from Visible, which is false while the tab is hidden: the Schedules
    /// button can ask while another page is up). Whether a question is open is the session's.
    bool _askShown;

    void HideAsk(string? status)
    {
        if (!_askShown) return;
        _ask.Visible = false; _askShown = false;
        LayoutAll();
        if (status != null) SetStatus(status, warn: false);
    }

    void AnswerAsk(bool fit)
    {
        if (!_session.Asking) return;
        var result = InSession(_session.AskTarget, () => _session.Answer(fit));       // answered: what still runs off is written as it is, not asked about again
        HideAsk(null);
        if (fit && _current != null) SelectLine(_current, fromList: true);
        Report(result);
        if (result is DialogueWriteResult.Written { StillWide: > 0 and var stillWide })
            _log($"Dialogue: {stillWide} line{(stillWide == 1 ? " has" : "s have")} a word wider than the text box and could not be fitted; written as {(stillWide == 1 ? "it is" : "they are")}.");
    }

    /// This tab's write: it always asks about lines that run off the box, also while the question is open.
    void AskThenWrite(string modRoot)
    {
        _session.CancelAsk();
        // in the Schedules tab: its one Save, into that mod (the schedule edits go there, the text into the text layer)
        if (SaveIntoRequested != null) { SaveIntoRequested(modRoot); UpdateDirty(); return; }
        Report(InSession(modRoot, () => _session.Write(modRoot)));
    }

    /// A write of the edited lines into a mod runs in a write session (review 3, DLG-B3: installs and the install
    /// check wait for it, as for a swap), failed when the write was refused. The text layer's save is not a mod
    /// write and runs as it is; so does a write that only asks (NeedsAnswer: nothing written, the session commits).
    DialogueWriteResult InSession(string? modRoot, Func<DialogueWriteResult> write)
    {
        if (modRoot is not { Length: > 0 } root || root == DialogueSession.LayerTarget || WorkingModWrite.Of(() => root) is not { } mod) return write();
        try
        {
            return WorkingModWrite.InSession(_studio, mod, "the Lines page's text", s =>
            {
                var r = write();
                if (r is DialogueWriteResult.Refused) s.Fail();
                return r;
            });
        }
        // an install was running and the user chose not to write (the write gate): nothing was written, the edits stay
        catch (ModWriteRefusedException e) { return new DialogueWriteResult.Refused(e.Message, e); }
    }

    /// What a write or save of the text came to: the one place that shows it (the ask row, the status line, the log);
    /// its words are the result's own (<see cref="DialogueWriteResult.Sentence"/>).
    void Report(DialogueWriteResult result)
    {
        switch (result)
        {
            case DialogueWriteResult.Written w:
                HideAsk(null);
                _log(w.Summary);
                Wrote(w);
                break;
            case DialogueWriteResult.Refused r:
                HideAsk(null);
                SetStatus(r.Sentence, warn: true);
                _log("Dialogue: " + r.Sentence);
                break;
            case DialogueWriteResult.NeedsAnswer ask:
                ShowAsk(ask.Misfits.Count);
                _log($"Dialogue: {ask.Misfits.Count} edited line{(ask.Misfits.Count == 1 ? " runs" : "s run")} off the text box. Nothing was written yet: the Lines page asks whether to fit {(ask.Misfits.Count == 1 ? "it" : "them")} first.");
                break;
        }
    }

    /// The selected line has a kept edit that was not applied: use it (it becomes an unwritten edit of the line) or
    /// discard it.
    void ResolveStale(bool use)
    {
        if (_current == null || Store == null || !_session.Stale.ContainsKey(_current)) return;
        var line = _current;
        if (use)
        {
            // one that cannot be used stays kept (and listed): it is the user's text
            if (_session.UseStale(line) is { } why) { SetStatus("That kept edit can't be used: " + why, warn: true); return; }
        }
        else _session.DiscardStale(line);
        ApplyFilter();
        SelectLine(line, fromList: false);
        UpdateDirty();
        SetStatus(use ? $"{line.Label} now has your kept edit. Save puts it in your text layer." : $"The kept edit of {line.Label} is discarded.", warn: false);
    }

    bool _staleShown;            // the "Use my edit / Discard it" links are up (read apart from Visible, which is false while the tab is hidden)

    void ShowHint(string? error)
    {
        bool stale = _current != null && _session.Stale.ContainsKey(_current);
        if (stale && error == null) error = "A kept edit of this line was made on other text and was not applied: “" + MsbtMarkupPreview(_session.Stale[_current!].Markup) + "”";
        if (stale != _staleShown)
        {
            _staleUse.Visible = _staleDrop.Visible = _staleShown = stale;
            foreach (var link in new[] { _staleUse, _staleDrop }) { link.LinkColor = Theme.Accent; link.ActiveLinkColor = Theme.Text; link.VisitedLinkColor = Theme.Accent; }
            LayoutAll();
        }
        string? unchecked_ = error == null && _current != null && ElsewhereNote(_current) == null && Fit is { } measure && !measure.CanMeasure(_editor.Text)
            ? "Not checked against the text box: this text has characters the loaded game font does not have (other languages use other fonts)." : null;
        error ??= FitProblem();
        _fitButton.Enabled = _current != null && !_editor.ReadOnly && Fit is { } f && f.CanMeasure(_editor.Text) && !f.Fits(_editor.Text.Replace("\r\n", "\n")) && ElsewhereNote(_current) == null;
        bool was = _hint.Tag as string == "warn";
        Tone(_hint, error != null);
        if (was != (error != null) && _compact) LayoutAll();      // the narrow layout only has a hint row while it reports a problem
        _hint.Text = error ?? unchecked_ ?? (SaveMirror != null ? IdleHint : HelpLine);
        _tips.SetToolTip(_hint, error ?? unchecked_ ?? HelpLine + "\nA line break in the box is a line break in the game. Leave {tag …} tokens as they are unless you know them.");
    }

    /// restart: another line (the text box comes in again); otherwise the shown line's text changed.
    void ShowPreview(bool restart)
    {
        var pages = _current?.Pages ?? [];
        string why = _box.Problem is { } problem ? " · " + problem : "";
        _reads.Text = (pages.Count > 1 ? $"How it reads · {pages.Count} pages (▼ = the player presses a button)" : "How it reads") + why;
        _tips.SetToolTip(_reads, why.Length > 0 ? _box.Problem : null);
        PerformLayout();   // the line's height depends on what it says
        _preview.Text = string.Join(" ▼\r\n\r\n", pages.Select(p => p.Replace("\n", "\r\n")));
        if (_current == null) _box.ShowLine(null, null);
        else if (restart) _box.ShowLine(_current.Markup, SpeakerOf(_current), ElsewhereNote(_current));
        else _box.UpdateText(_editor.Text.Replace("\r\n", "\n"));       // what is typed, also while it is not valid markup yet
    }

    /// The name on the text box's name plate: the name of the character whose message file the line is in
    /// (ActorMsg/Npc, "<character>_Name"). The player's own answers (all-digit labels) have none.
    string? SpeakerOf(DialogueLine line)
    {
        const string folder = "EventFlowMsg/";
        if (Store == null || !line.File.StartsWith(folder, StringComparison.Ordinal) || line.Label.All(char.IsAsciiDigit)) return null;
        string character = line.File[folder.Length..];
        if (character.EndsWith(".msbt", StringComparison.Ordinal)) character = character[..^5];
        string? name = Store.Find("ActorMsg/Npc.msbt", character + "_Name")?.PlainText.Trim();
        return string.IsNullOrEmpty(name) || name.Contains('\n') ? null : name;
    }

    void ShowUsed()
    {
        string text = "";
        if (_current != null)
        {
            if (_index == null) text = _progress ?? "";
            else
            {
                var by = _index.UsedBy(_current);
                string? place = PlaceNote(_current);
                text = _index.UseOf(_current) switch
                {
                    _ when place != null => place,
                    DialogueUse.Spoken => "Named by " + (by.Count == 1 ? "the flow " + DialogueWords.Heading(by[0]) : $"{by.Count} flows") + ", in a part of it that was not read (a cutscene)",
                    DialogueUse.Choice => "An answer the player could pick, but no conversation offers it.",
                    DialogueUse.FoundByGame => "No event flow names this line: the game finds it by its label (menus, items, names, shop and reaction lines).",
                    _ when _current.Added => UnusedNote,
                    _ => "No event flow names this line, so it is probably never spoken. The event flow decides which lines are spoken; this app doesn't edit event flows.",
                };
            }
        }
        if (_used.Text == text) return;
        _used.Text = text;
        if (text.Length > 0 && _current != null && _index != null && _session.LoadedMod != null)
        {
            // the conversations are read from the game's flows only: say so when this mod replaces one of them
            var flows = _index.UsedBy(_current).Concat(_index.PlacesOf(_current).Select(p => p.Conversation.Flow)).Distinct(StringComparer.Ordinal);
            if (flows.FirstOrDefault(ModHasFlow) is { } own) text += $" · {NameOf(_session.LoadedMod)} has its own {own} event flow: the order shown here is the game's";
        }
        // the exact names stay one hover away
        string exact = text;
        if (_current != null && _index != null)
        {
            var flows = _index.UsedBy(_current);
            if (flows.Count > 0) exact += "\nEvent flows that name it: " + string.Join(", ", flows.Take(8)) + (flows.Count > 8 ? $" and {flows.Count - 8} more" : "");
            var where = _index.PlacesOf(_current).Select(p => p.Conversation).Distinct().Take(6).Select(c => c.Flow + " · " + c.EntryPoint).ToList();
            if (where.Count > 0) exact += "\nConversations: " + string.Join("; ", where);
        }
        _tips.SetToolTip(_used, exact);
        LayoutAll();
    }

    readonly Dictionary<string, bool> _modFlows = new(StringComparer.OrdinalIgnoreCase);

    /// True when the mod whose text is shown ships its own copy of that event flow (any version of the file).
    bool ModHasFlow(string flow)
    {
        if (_session.LoadedMod == null) return false;
        string key = _session.LoadedMod + "|" + flow;
        if (_modFlows.TryGetValue(key, out bool has)) return has;
        try
        {
            has = ModdedRomfs.Override(_session.LoadedMod, DialogueIndex.FlowFolder + flow + DialogueIndex.FlowSuffix) != null;
            string dir = Path.Combine(_session.LoadedMod, "romfs", "Event", "EventFlow");
            if (!has && Directory.Exists(dir)) has = Directory.EnumerateFiles(dir, flow + ".*.bfevfl.zs").Any();
        }
        catch (Exception) { has = false; }
        return _modFlows[key] = has;
    }

    /// Where the selected line sits in its conversation, in plain words: "In “Talk (default)”: line 4 of 12", or
    /// for an answer the line it answers. The conversation is the one the selection is listed under when the list
    /// is grouped; the count is of the character's own lines there.
    string? PlaceNote(DialogueLine line)
    {
        if (_index == null) return null;
        var places = _index.PlacesOf(line);
        if (places.Count == 0) return null;
        string? key = Grouped ? _list.SelectedKey : null;
        // the one it is listed under; else the first of this character's conversations that has it
        var mine = places.Where(p => _conversations.Contains(p.Conversation)).OrderBy(p => _conversations.IndexOf(p.Conversation)).ThenBy(p => p.Row).ToList();
        int all = places.Select(p => p.Conversation).Distinct().Count();
        if (mine.Count == 0 && all > 3) return $"Said in {all} conversations: a message many characters share";
        var at = places.FirstOrDefault(p => p.Conversation.Id == key, mine.Count > 0 ? mine[0] : places[0]);
        var c = at.Conversation;
        int others = (mine.Count > 0 ? mine.Select(p => p.Conversation).Distinct().Count() : all) - 1;
        string more = others <= 0 ? "" : others == 1 ? " · also in one other conversation" : others <= 4 ? $" · also in {others} other conversations" : " · also in several other conversations";
        var row = c.Rows[at.Row];
        if (row.Kind == ConversationRowKind.Answer)
        {
            // the line it answers: the nearest line above, one level up
            for (int i = at.Row - 1; i >= 0; i--)
                if (c.Rows[i].Kind == ConversationRowKind.Line && c.Rows[i].Depth == row.Depth - 1 && c.Rows[i].Reference is { } q)
                    return $"An answer to {q[(q.IndexOf(':') + 1)..]} in “{c.Name}”{more}";
            return $"An answer in “{c.Name}”{more}";
        }
        var inBase = AllScope ? null : new HashSet<string>(_base.Select(l => l.Reference), StringComparer.Ordinal);
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in c.Rows) if (r.Reference is { } reference && (inBase == null || inBase.Contains(reference)) && seen.Add(reference)) order.Add(reference);
        int n = order.IndexOf(line.Reference) + 1;
        return n > 0 ? $"In “{c.Name}”: line {n} of {order.Count}{more}" : $"In “{c.Name}”{more}";
    }

    /// Puts a token ("{pause}", "{color:0}") into the editor where the caret is, as one edit that Ctrl+Z takes
    /// back, and gives the editor the focus. Without a selected line nothing happens but a note in the status line.
    public void InsertAtCaret(string token)
    {
        if (string.IsNullOrEmpty(token)) return;
        if (_current == null || _editor.ReadOnly) { SetStatus("Select a line first: the tag goes into its text where the caret is.", warn: true); return; }
        _editor.Focus();
        _editor.SelectedText = token.Replace("\r\n", "\n").Replace("\n", "\r\n");       // replaces a selection, as typing would
    }

    void FocusEditor()
    {
        if (_current == null) return;
        _editor.Focus();
        _editor.SelectionStart = _editor.TextLength;
        _editor.SelectionLength = 0;
    }

    void RevertLine()
    {
        if (Store != null && _current != null && _places?.Owns(_current) == true) { RemovePlaceLine(_current); return; }
        if (Store != null && _current is { Edited: false, Layered: true } layered) { RemoveFromLayer(layered); return; }
        if (Store == null || _current == null || !_current.Edited) return;
        var line = _current;
        string label = line.Label;
        bool added = line.Added;
        var before = line.Bytes;
        Store.Revert(line);
        // an entry of the tab's changes: Ctrl+Z puts the edit back
        _text.Reverted(line.File, label, before, added ? null : line.Bytes);
        if (added)
        {
            _current = null;
            RebuildBase(); ApplyFilter();
            SetStatus($"Removed the new line {label}.", warn: false);
        }
        else
        {
            SelectLine(line, fromList: true);
            _list.Invalidate();
            UpdateStatus();
            SetStatus($"{label} is back to how it was.", warn: false);
        }
        UpdateDirty();
        _list.Focus();
    }

    /// Takes a saved line out of the text layer as a pending change like any edit (one Ctrl+Z takes it back; Save
    /// text does it: the mod's or the game's text shows again from the next install).
    void RemoveFromLayer(DialogueLine line)
    {
        string label = line.Label;
        bool only = line.Beneath == null;
        if (_text.TakeOutOfLayer(line) is { } why) { SetStatus("It could not be taken out of your text layer: " + why, warn: true); return; }
        SelectLine(line, fromList: true);
        _list.Invalidate();
        UpdateDirty();
        UpdateStatus();
        SetStatus(only ? $"Your line {label} comes out of the text layer at “Save”: the game won't have it after the next install. Ctrl+Z takes it back."
                       : $"{label} comes out of your text layer at “Save”: it reads as {_session.WhoseText(_session.LoadedMod)} text again, in the game from the next install. Ctrl+Z takes it back.", warn: false);
        _list.Focus();
    }

    /// Migration (1.5.3): the lines a mod's message archives change from the game's are put into the text layer:
    /// the mod's own edits only, never the lines its player swap wrote or its name plates (TXT-B3). The mod is never
    /// changed. The mod's text is read off the UI thread (it unpacks the mod's archives); then it asks, saying what
    /// was found. Returns what it came to (null: nothing asked, or the answer was no). Refused while the layer's
    /// file can't be read (TXT-B1).
    async Task<string?> ImportFromMod(string modRoot)
    {
        if (_session.Layer is not { } layer) { SetStatus("There is no text layer (the game dump is needed: Settings).", warn: true); return null; }
        if (layer.Problem is { } unread) { SetStatus("Nothing was moved. " + unread, warn: true); return null; }
        if (_importing) return null;
        string name = NameOf(modRoot);
        TextLayerImport.Found found;
        _importing = true;
        SetStatus($"Reading {name}'s text…", warn: false);
        // the rest runs on this thread after the await, which needs the thread's WinForms context (see Reload)
        if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext && IsHandleCreated && !InvokeRequired)
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        try { found = await Task.Run(() => TextLayerImport.Find(_studio, modRoot)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException) { if (!IsDisposed) SetStatus($"{name}'s text could not be read: {ex.Message}", warn: true); return null; }
        finally { _importing = false; }
        if (IsDisposed) return null;
        if (found.Lines.Count == 0)
        {
            int stay = found.SwapLines.Count + found.NamePlates.Count;
            string none = stay == 0 ? $"{name} changes no line of the game's text: there is nothing to move."
                : $"{name} has no text edits of its own to move: the {stay} line{(stay == 1 ? "" : "s")} it changes {(stay == 1 ? "is" : "are")} its player swap's or its name plates, which stay with {name}.";
            SetStatus(none, warn: false);
            return none;
        }
        string question = found.Describe(name) + "\n\nMove them into your text layer? " + name + " itself is not changed: switch it off afterwards if text was all it held (its lines then come from the text layer).";
        var ask = ConfirmImport ?? (q => MessageBox.Show(FindForm(), q, "Move text edits", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes);
        if (!ask(question)) { SetStatus("Nothing was moved.", warn: false); return null; }
        string done;
        // the layer as it is now (the reading took a while): the lines go into that one
        if (_session.Layer is { } now) layer = now;
        try { done = TextLayerImport.Into(layer, found, name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { SetStatus("Nothing was moved. " + ex.Message, warn: true); return null; }
        _log("Dialogue: " + done);
        _afterLoad = done;
        Reload();
        return done;
    }

    bool _importing;

    /// The places the character was moved to, for New line…'s "Where is it said?" (none: the question isn't asked).
    IReadOnlyList<(string Key, string Title)> NewLinePlaces(string file)
    {
        if (AllScope || _character == null || _places == null || file != DialogueStore.CharacterFile(_character)) return [];
        return _places.Places(_character);
    }

    /// Tests answer New line… here (the dialog is never shown on the desktop).
    internal Func<NewLineDialog, DialogResult>? ShowNewLine;

    void NewLine()
    {
        if (Store == null) return;
        // in a place's section: a new line said there
        string? place = _current != null && _places?.Where(_current) is { } at ? at.Key
            : _list.SelectedKey is { } sk && sk.StartsWith("~place:", StringComparison.Ordinal) ? sk : null;
        if (place != null) { AddPlaceLine(place); return; }
        string? file = _current?.File ?? (_character != null ? DialogueStore.CharacterFile(_character) : null);
        if (file == null) { SetStatus("Pick a line or a character first: the new line goes into that message file.", warn: true); return; }
        if (!Store.HasFile(file))
        {
            SetStatus($"{(_character ?? "This character")} has no message file of its own, so there is nowhere to add a line. Select a line of the file you want to add to (All dialogue) and try again.", warn: true);
            return;
        }
        using var dlg = new NewLineDialog(Store, file, _current, NewLinePlaces(file));
        if ((ShowNewLine?.Invoke(dlg) ?? dlg.ShowDialog(FindForm())) != DialogResult.OK) return;
        if (dlg.PlaceKey is { } saidAt) { AddPlaceLine(saidAt); return; }   // said at a place: its section, as New line… there does
        try
        {
            var line = Store.Add(file, dlg.LabelText, dlg.Copy && _current != null ? _current.Markup : "");
            _text.Added(line);   // an entry of the tab's changes: Ctrl+Z takes the new line away
            if (_search.TextLength > 0) _search.Clear();
            _current = line;
            RebuildBase(); ApplyFilter();
            SelectLine(line, fromList: false);
            UpdateDirty();
            UpdateStatus();
            FocusEditor();
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or NotSupportedException)
        {
            SetStatus(ex.Message, warn: true);
        }
    }

    /// Saves with the Schedules section's own Save, so an edit cannot go to different mods by which button wrote it.
    void WriteClicked()
    {
        // one Save for the tab (S0, D3): the Schedules section's
        if (SaveRequested != null) { SaveRequested(); UpdateDirty(); return; }
        // alone: the text into the text layer, no mod needed
        if (Dirty) AskThenSave();
    }

    /// The text into the text layer: asks about lines that run off the box first, as a write does.
    void AskThenSave()
    {
        _session.CancelAsk();
        Report(_session.Save());
    }

    /// In the Schedules tab the toolbar's Save, word for word ("Save to <mod>", "Save text"); alone "Save text" while
    /// lines are edited, else "Save" (call when the working mod changes).
    public void RefreshWriteLabel()
    {
        if (SaveMirror is { } mirror)
        {
            // the toolbar's Save, word for word (one Save for the tab)
            var m = mirror();
            _tips.SetToolTip(_write, m.Tip);
            if (_write.Text == m.Text) return;
            _write.Text = m.Text;
            LayoutAll();
            return;
        }
        string text = Dirty ? "Save text" : "Save";
        _tips.SetToolTip(_write, SaveTip);
        if (_write.Text == text) return;
        _write.Text = text;
        LayoutAll();
    }

    // ------------------------------------------------------------------ kept edits

    readonly System.Windows.Forms.Timer _draftTimer = new() { Interval = 400 };

    /// The edits changed: the kept edits are saved shortly after the typing pauses (not on every keystroke).
    void DraftsChanged()
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { _draftTimer.Stop(); _draftTimer.Start(); });
    }

    /// Saves the kept edits now (before a reload, when the app closes, after a write).
    void FlushDrafts()
    {
        _draftTimer.Stop();
        _session.SaveDrafts();
    }

    protected override void OnHandleDestroyed(EventArgs e) { FlushDrafts(); base.OnHandleDestroyed(e); }

    // ------------------------------------------------------------------ keyboard

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.F:
                _search.Focus(); _search.SelectAll();
                return true;
            case Keys.Control | Keys.Shift | Keys.F when _current != null:
                FitLine();
                return true;
            case Keys.F2 when _current != null:
                FocusEditor();
                return true;
            case Keys.Escape when _editor.Focused:
                _list.Focus();
                return true;
            case Keys.Escape when _search.Focused:
                if (_search.TextLength > 0) _search.Clear(); else _list.Focus();
                return true;
            case Keys.Down when _search.Focused: _list.MoveBy(1); return true;
            case Keys.Up when _search.Focused: _list.MoveBy(-1); return true;
            case Keys.PageDown when _search.Focused: _list.MoveBy(_list.PageSize); return true;
            case Keys.PageUp when _search.Focused: _list.MoveBy(-_list.PageSize); return true;
            case Keys.Enter when _search.Focused:
                _list.Focus();
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ------------------------------------------------------------------ layout and theme

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutAll(); }

    int TextWidth(string s, Font f) => TextRenderer.MeasureText(s, f).Width;

    void LayoutAll()
    {
        if (_list == null || _box == null || _heads == null) return;      // called from the base constructor and before the preview exists
        int w = ClientSize.Width, h = ClientSize.Height;
        if (w < 50 || h < 50) return;
        _compact = true;
        _new.Text = "New line…";
        _revert.Text = "Revert line";
        _fitButton.Text = "Fit";
        const int gap = 6;
        int rowH = Math.Max(_search.PreferredHeight + 2, Gui.Shell2.Metrics.ClickH(this));
        int lineH = Font.Height + 3;
        bool mirrored = SaveMirror != null;
        bool lines = _list.LinesMode;
        bool only = _editorOnly;
        // the Lines page: the list about 6 : 4 with the editor (580 px of a 1280 window's); the list keeps 300 px
        int leftW = only ? 0 : Math.Clamp((int)(w * 0.58), Math.Min(300, w / 2), Math.Max(Math.Min(300, w / 2), w - 240));
        int y = 2;
        int footH = lineH + 4;
        if (only)
        {
            // the day sheet's line editor (R5): the editor side alone, the status line across the bottom
            _search.Visible = _more.Visible = _list.Visible = _chips.Visible = _heads.Visible = _byTalk.Visible = _byTalkLabel.Visible = false;
            _status.Visible = !_askShown;
            _status.SetBounds(0, h - footH, w, footH);
            if (_askShown) _ask.SetBounds(0, h - lineH, w, lineH);
            LayoutEditor(h, 0, w, y, gap, rowH, lineH, h - footH);
            return;
        }
        _search.Visible = _more.Visible = _list.Visible = true;

        // ---- left: search, "Text from ▾", "⋯"; the chips; the column heads; the list; the status and "Grouped"
        int x = leftW;
        void Right(Control c, int width, int height) { x -= width; c.SetBounds(x, y + (rowH - height) / 2, width, height); x -= gap; }
        Right(_more, Math.Max(28, TextWidth("⋯", Font) + 16), rowH);
        Right(_from, Math.Min(Math.Max(80, leftW / 2), TextWidth(_from.Text, Font) + 18), rowH);
        _search.SetBounds(0, y + (rowH - _search.PreferredHeight) / 2, Math.Max(60, x), _search.PreferredHeight);
        int top = y + rowH + gap;
        _chips.Visible = _heads.Visible = lines;
        if (lines)
        {
            int chipH = Font.Height + 10;
            _chips.SetBounds(0, top, leftW, chipH);
            top += chipH + 4;
            int headH = Font.Height + 2;
            _heads.SetBounds(0, top, leftW, headH);
            top += headH;
        }
        _list.SetBounds(0, top, leftW, Math.Max(20, h - top - footH - 2));
        if (_askShown) _ask.SetBounds(0, h - lineH, w, lineH);
        _byTalk.Visible = _byTalkLabel.Visible = !AllScope && !_askShown;     // the question takes the whole bottom row while it is asked
        _status.Visible = !_askShown;
        int swH = Math.Min(18, lineH), swW = swH * 2 - 2;
        int labW = TextWidth(_byTalkLabel.Text, Font) + 6;
        int byW = _byTalk.Visible ? Math.Min(swW + 6 + labW, leftW / 2) : 0;
        int fy = h - footH;
        _byTalk.SetBounds(leftW - byW, fy + (footH - swH) / 2, swW, swH);
        // the switch keeps a size of its own: it is lifted to stay inside the panel
        if (_byTalk.Bottom > h) _byTalk.Top = Math.Max(0, h - _byTalk.Height);
        _byTalkLabel.SetBounds(_byTalk.Right + 6, fy, Math.Max(0, leftW - _byTalk.Right - 6), footH);
        _status.SetBounds(0, fy, leftW - (byW > 0 ? byW + 8 : 0), footH);

        // ---- right: the title (Save in the top row when the panel stands alone), the editor, the hint, the game's
        // text box, where the line is said, then Fit | Revert line | Reaction
        int rx0 = leftW + gap + 6;
        LayoutEditor(h, rx0, Math.Max(40, w - rx0), y, gap, rowH, lineH, h - (_askShown ? lineH + 2 : 0));
    }

    /// The list with its chips and headings, in the panel's own coordinates: what a narrow window's tags lie over.
    internal Rectangle ListArea => _list.LinesMode ? Rectangle.Union(_chips.Bounds, _list.Bounds) : _list.Bounds;

    /// The editor side: from <paramref name="rx"/>, <paramref name="rw"/> wide, down to <paramref name="bottom"/>.
    void LayoutEditor(int h, int rx, int rw, int y, int gap, int rowH, int lineH, int bottom)
    {
        bool mirrored = SaveMirror != null;
        _write.Visible = !mirrored;
        int tx = rx + rw;
        if (!mirrored)
        {
            int ww = TextWidth(_write.Text, Font) + 22;
            _write.SetBounds(tx - ww - 2, y, ww, rowH); tx -= ww + 2 + gap;
        }
        if (_editorOnly)
        {
            // "Text from ▾" in the title row (the list's top row isn't shown)
            int fw = Math.Min(Math.Max(80, rw / 2), TextWidth(_from.Text, Font) + 18);
            _from.Visible = true;
            _from.SetBounds(tx - fw, y, fw, rowH); tx -= fw + gap;
        }
        bool cards = _cardPlace != null, head = cards && _cardPlace!.Speaker != null && DrawHead != null;
        _head.Visible = head; _before.Visible = _after.Visible = _inCard.Visible = cards; _used.Visible = !cards;
        if (head) _head.SetBounds(rx, y, rowH, rowH);
        int titleX = rx + (head ? rowH + gap : 0);
        _title.SetBounds(titleX, y, Math.Max(20, tx - titleX), rowH);
        int btnH = rowH;
        int usedH = cards ? btnH : lineH;
        if (!cards && _used.Text.Length > 0 && TextWidth(_used.Text, Font) > rw && h >= 190) usedH = Font.Height * 2 + 3;
        bool graphic = _box.Problem == null;                         // the game's text box (also while it loads)
        int yy = y + rowH + 4;
        int free = bottom - yy - lineH - (graphic ? 3 : lineH) - usedH - btnH - 10;      // for editor + preview
        int editH, prevH;
        if (graphic)
        {
            // the dialogue window is about 3.4 times as wide as it is tall; the editor keeps at least two lines
            int twoLines = _editFont.Height * 2 + 8;
            prevH = Math.Clamp((int)(free * 0.62), 30, Math.Max(30, (int)(rw / 3.4f)));
            editH = Math.Max(24, free - prevH);
            if (editH < twoLines) { editH = Math.Max(24, Math.Min(free - 30, twoLines)); prevH = Math.Max(20, free - editH); }
            editH = Math.Min(editH, Math.Max(twoLines, _editFont.Height * 5 + 8));     // the box takes what more there is
            prevH = Math.Max(prevH, Math.Min((int)(rw / 3.4f), free - editH));
        }
        else { editH = Math.Max(24, (int)(free * 0.56)); prevH = Math.Max(20, free - editH); }
        _editor.SetBounds(rx, yy, rw, editH); yy += editH + 1;
        _hint.Visible = true;
        int links = 0;
        if (_staleShown)
        {
            var use = _staleUse.GetPreferredSize(Size.Empty); var drop = _staleDrop.GetPreferredSize(Size.Empty);
            links = use.Width + drop.Width + 14;
            _staleDrop.SetBounds(rx + rw - drop.Width, yy + 1, drop.Width, lineH - 1);
            _staleUse.SetBounds(rx + rw - links + 4, yy + 1, use.Width, lineH - 1);
        }
        _hint.SetBounds(rx, yy, Math.Max(40, rw - links), lineH); yy += lineH;
        _box.Visible = graphic; _reads.Visible = _preview.Visible = !graphic;
        if (graphic) { yy += 2; _box.SetBounds(rx, yy, rw, prevH); }
        else
        {
            // a long note (the text box couldn't be loaded) takes a second line: the text preview gives up the difference
            int readH = Math.Clamp(_reads.GetPreferredSize(new Size(rw, 0)).Height, lineH, 2 * lineH);
            _reads.SetBounds(rx, yy, rw, readH); yy += readH;
            prevH = Math.Max(lineH, prevH - (readH - lineH)); _preview.SetBounds(rx, yy, rw, prevH);
        }
        yy += prevH + 2;
        _used.SetBounds(rx, yy, rw, usedH);
        if (cards)
        {
            int bw = Math.Min(TextWidth(_before.Text, Font) + 22, rw / 3), aw = Math.Min(TextWidth(_after.Text, Font) + 22, rw / 3);
            _before.SetBounds(rx, yy, bw, btnH);
            _after.SetBounds(rx + rw - aw, yy, aw, btnH);
            _inCard.SetBounds(rx + bw + gap, yy, Math.Max(0, rw - bw - aw - 2 * gap), btnH);
        }
        yy += usedH + 4;
        // the editor's buttons, beside the line they work on
        int bx = rx;
        void Btn(Control c, int width) { width = Math.Min(width, Math.Max(0, rx + rw - bx)); c.SetBounds(bx, yy, width, btnH); bx += width + gap; }
        _fitButton.Visible = _revert.Visible = _reaction.Visible = true;
        Btn(_fitButton, TextWidth(_fitButton.Text, Font) + 22);
        Btn(_revert, TextWidth(_revert.Text, Font) + 22);
        Btn(_reaction, TextWidth(_reaction.Text, Font) + 22);
    }
    void OnThemeChanged()
    {
        if (IsDisposed) return;
        Tone(_status, _status.Tag as string == "warn");
        Tone(_hint, _hint.Tag as string == "warn");
        Invalidate(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _outsideTimer.Dispose();
        if (disposing) _draftTimer.Dispose();
        if (disposing)
        {
            Theme.Changed -= OnThemeChanged;
            _loadGen++;
            _tips.Dispose();
            _font.Dispose(); _editFont.Dispose(); _titleFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
