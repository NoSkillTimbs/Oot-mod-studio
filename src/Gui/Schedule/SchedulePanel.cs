using OotModStudio.Dialogue;
using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;
using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// The Schedules view, laid out like an animation tool: characters on the left, a layered 24-hour timeline with a
/// playhead, and under it the selected node, the character's dialogue, the text view, the dialogue tags and a
/// storage box for nodes.
///   Drag a node to another time, layer or character to play it there (Ctrl: fill the whole step, Alt: trade the
///   two steps); drag it to the storage box to keep it; drag stored nodes out onto any timeline.
///   Swap schedule: two characters trade whole schedules, one copies the other's, or two tables trade.
/// Step times never move and a step keeps its place, so characters keep their rhythm and can still meet. Every
/// edit can be undone (Ctrl+Z) and nothing is written until "Save to <mod>". Text and dialogue edits are not
/// written into a mod: Save puts them into the studio's text layer, which every install puts on top of the mods.
/// The state and the rules live in <see cref="ScheduleSession"/> (schedules, edits, unsaved, warnings, writing)
/// and <see cref="CharacterAnimations"/> (what each character can play); this view shows them and asks them.
public sealed partial class SchedulePanel : UserControl
{
    readonly Studio _studio;
    readonly Func<string?> _modRoot;
    readonly Action<string> _log;
    readonly ScheduleSession _session;
    readonly CharacterAnimations _anims;

    // characters
    /// Finds characters by name; "words" in quotes search every line instead (the search and replace page).
    readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "Find a character, or \"words\" in lines" };
    /// Kept (owner's answer 1): with it on, each quest-step schedule is a row of its own, named by its quest in words.
    readonly ToggleField _variants = new("Quest-step variants") { Dock = DockStyle.Top };
    // the quoted search: what the box is doing now, the way back, and the characters whose lines have the words
    readonly Label _searchNote = new() { Dock = DockStyle.Top, Height = 20, Tag = "gold", AutoEllipsis = true, Visible = false, UseMnemonic = false };
    readonly LinkLabel _backLink = new() { Dock = DockStyle.Top, Height = 20, Text = "‹ Back to characters (Esc)", Visible = false };
    readonly Label _hitsTitle = new() { Dock = DockStyle.Top, Height = 26, Tag = "gold", AutoEllipsis = true, Visible = false, UseMnemonic = false, TextAlign = ContentAlignment.BottomLeft };
    readonly SearchHitsList _hits = new() { Dock = DockStyle.Fill, Visible = false };
    /// The right-click "Show under…" of a character, as a button (every right-click action has one).
    readonly Button _moveBtn = new() { Dock = DockStyle.Bottom, Text = "List it under… ▾", Height = 28, Enabled = false };
    /// The search and replace page (a term in quotes in the Characters box, Ctrl+K "Search all dialogue…").
    readonly SearchReplacePanel _searchPage;
    Panel? _bottom;
    /// The toolbar's buttons that work on the timeline: shown on the Day and Places pages, not on Lines.
    List<Control> _dayOnly = [];
    readonly ToggleField _flat = new("Characters without a day cycle") { Dock = DockStyle.Top };
    /// Only the characters something changes (S0): unsaved edits, the working mod's own schedule, placed elsewhere
    /// than in the game, or lines in your text layer (the list's M and T badges).
    /// The Characters panel's switch: lists only characters with something changed (NpcDay.Changed). Not the Lines
    /// page's chip, which lists the lines that read differently than in the game.
    internal const string ChangedCharactersText = "Only characters with changes";
    readonly ToggleField _changedOnly = new(ChangedCharactersText) { Dock = DockStyle.Top };
    /// The characters by region (where they are placed) ▸ name ▸ variants; see <see cref="CharacterTree"/>.
    readonly CharacterTree _list = new() { Dock = DockStyle.Fill };
    /// Where everyone is placed, from the session's placement index (D2: one read per mod, staged edits on top, no
    /// scan of its own); null while the index is being read.
    Scene.PlacementSnapshot? Places => _session.Places.Peek();
    /// Where each character is placed now (actor → placements); null until the index was read.
    IReadOnlyDictionary<string, List<Scene.NpcPlaces.Placed>>? _placements => Places?.Now;
    /// Where the game's own files place each character: the list keeps a character under that home, however it is moved.
    IReadOnlyDictionary<string, List<Scene.NpcPlaces.Placed>>? _homes => Places?.Game;
    /// The index finished reading before this panel had a window: shown once it has one.
    volatile bool _placesEarly;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        LoadOverrides();
        if (_placesEarly) { _placesEarly = false; BeginInvoke(() => { if (IsDisposed || Disposing) return; PlacesArrived(); }); }
    }
    int _placementsAsked;
    /// Where the user moved characters in the list (actor -> region); kept between sessions.
    readonly Dictionary<string, string> _regionOverrides = ScheduleFiles.KeepOut ? new(StringComparer.Ordinal) : ScheduleFiles.ReadCharacterRegions();

    // toolbar
    readonly Button _undo = new() { Text = "↶  Undo", AutoSize = true, Enabled = false };
    readonly Button _redo = new() { Text = "↷  Redo", AutoSize = true, Enabled = false };
    readonly Button _swap = new() { Text = "⇄  Swap schedule…", AutoSize = true, Enabled = false };
    readonly Button _pin = new() { Text = "Pin below", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Enabled = false };
    readonly Button _places = new() { Text = "Show places", AutoSize = true };
    readonly Button _zoomOut = new() { Text = "−", Width = 30, Height = 27 };
    readonly Button _zoomIn = new() { Text = "+", Width = 30, Height = 27 };
    readonly Button _zoomFit = new() { Text = "Whole day", AutoSize = true };
    readonly Button _shown = new() { Text = "Show written files", AutoSize = true, Visible = false };
    /// "● 3 pending ▾": what Save will write (the Changes list folded into a button).
    readonly Button _pendingBtn = new() { Text = "● 0 pending ▾", AutoSize = true, Visible = false };
    /// "?" beside the timeline's buttons: the words the hint row used to show all the time (also the timeline's tooltip).
    readonly Button _dayHelp = new() { Text = "?", Width = 30, Height = 27 };
    /// "Save" when only text is unsaved (it goes into the text layer); "Save to <mod>" when schedule edits are too
    /// (they still go into a mod; the text still goes into the layer).
    readonly Button _write = new() { Text = "Save", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Tag = "primary", Enabled = false };

    readonly TimelineView _timeline = new() { Dock = DockStyle.Fill };
    readonly ActionRow _tools = new() { Folds = true, Padding = new Padding(3, 3, 3, 5) };
    /// The timeline with the character's picture to its left; the splitter under it sizes both.
    readonly Panel _timelineRow = new() { Dock = DockStyle.Top, Height = 220 };
    readonly CharacterPortrait _portrait;
    readonly Splitter _split = new() { Dock = DockStyle.Top, Height = 5, MinSize = 110, MinExtra = 150 };
    readonly Label _hint = new() { Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Tag = "muted" };

    // the selected node
    readonly Label _nodeTitle = new() { Dock = DockStyle.Top, Height = 28, Font = Theme.TitleFont(11f), Tag = "gold", AutoEllipsis = true };
    /// The selected step's facts, one per line with a small dim label (day sheet change 3).
    readonly FactsView _nodeSub = new() { Dock = DockStyle.Top, Padding = new Padding(0, 2, 0, 4) };
    readonly ComboBox _anim = new() { Width = 250, DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
    readonly Button _apply = new() { Text = "Change", AutoSize = true };
    readonly Button _keep = new() { Text = "Keep a copy in storage", AutoSize = true };
    readonly Button _remove = new() { Text = "Remove piece", AutoSize = true };
    /// What the selected step's row says, as conversation cards; a line picked there opens in the editor beside them.
    readonly Label _saysTitle = new() { Dock = DockStyle.Top, Height = 22, Text = "CONVERSATIONS", TextAlign = ContentAlignment.BottomLeft, Tag = "gold", UseMnemonic = false };
    readonly TalkCardsView _cards = new() { Dock = DockStyle.Fill };
    readonly HeadPictures _heads;
    readonly AddStepPanel _addStep = new();
    readonly TextBox _report = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None };
    readonly TextBox _details = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9f), BorderStyle = BorderStyle.None };
    /// The one sheet's "Day | Lines" switch (day sheet option A, owner's answer P14): Day (the inspector and the line
    /// editor above the timeline), Lines (the Lines page as built). The Places page is gone: its cards are the
    /// inspector's Place and Row views, "Pick a new place" is the Move drawer's New Location side (P15).
    readonly ViewSwitch _tabs = new("Day", "Lines", "Mapping");
    // no third tab level (UI decision 5): the schedule as text is a view of the Day tab, the tags a panel beside the dialogue
    readonly Button _asText = new() { Text = "As text", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    readonly Panel _dayBox = new() { Dock = DockStyle.Fill };
    readonly Splitter _tagsSplit = new() { Dock = DockStyle.Right, Width = 6, Visible = false };
    readonly Panel[] _main = new Panel[3];
    /// The five pages, by their old numbers (0 node, 1 dialogue, 2 text view, 3 tags, 4 places): a page is shown when
    /// its tab (and for the talk pages, its switch) is chosen.
    readonly Panel[] _pages = new Panel[5];
    readonly DialoguePanel _dialogue;
    readonly TagsPanel _tags;
    readonly WherePanel _where;

    // storage
    readonly NodeStore _store;
    readonly NodeBin _bin;
    readonly NumericUpDown _length = new() { Width = 62, Minimum = 1, Maximum = 1440, Value = 30, Enabled = false };
    readonly Button _placeHere = new() { Text = "Play at playhead", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Enabled = false };
    readonly Button _binRemove = new() { Text = "Delete", AutoSize = true, Enabled = false };
    readonly ComboBox _newAnim = new() { Width = 176, DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
    readonly Button _newNode = new() { Text = "New node", AutoSize = true };
    // imported animations (clips mods added to this character's sets): their own list, under the game's
    readonly ComboBox _importedAnim = new() { Width = 176, DropDownStyle = ComboBoxStyle.DropDownList, Enabled = false };
    readonly Button _newImported = new() { Text = "New node", AutoSize = true, Enabled = false };
    readonly Button _importAnim = new() { Text = "Import animation…", AutoSize = true, Enabled = false };
    /// The same, on the Day tab, where the steps it is for are (the storage drawer is often closed).
    readonly Button _importDay = new() { Text = "Import animation…", AutoSize = true, Enabled = false };
    readonly Button _clearImports = new() { Text = "Clear imports…", AutoSize = true, Enabled = false };
    /// Test hook: the mods to look in for imports instead of the library's.
    internal Func<List<(string Name, string Root)>>? ModsHook;
    IReadOnlyList<ModTarget> ImportMods() => ModsHook is { } h ? h().Select(m => new ModTarget(m.Name, Path.GetFullPath(m.Root))).ToList() : ModWrites.Targets(_studio);
    bool _clearing;
    const string NoImports = "(none imported yet)";
    /// Heads the clip names offered to a character without a sequence file (it can't be chosen).
    const string GuessedHeader = "── " + StepNames.GuessedNote + " ──";

    /// The Changes rail (day sheet R6): "● N pending ▾" opens it on the right of the sheet; folded otherwise (P19).
    readonly ChangesRail _rail;
    readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };

    // header: the character's picture, its name and where it is now
    readonly Panel _header = new() { Dock = DockStyle.Top, Height = 64, Padding = new Padding(0, 0, 0, 6) };
    readonly Label _who = new() { Dock = DockStyle.Top, Height = 30, TextAlign = ContentAlignment.BottomLeft, AutoEllipsis = true, Font = Theme.TitleFont(14f), Tag = "gold" };
    readonly Label _whereNow = new() { Dock = DockStyle.Top, Height = 22, TextAlign = ContentAlignment.TopLeft, AutoEllipsis = true, Tag = "muted" };
    /// "Copy game name": the schedule's file name to the clipboard (day sheet change 4: shown nowhere as a label).
    readonly LinkLabel _copyName = new() { Text = "Copy game name", AutoSize = true, Visible = false };
    /// Where saves go, in one line (Save's tooltip has it at length).
    string _editing = "";

    /// "Text saves to your text layer · schedule edits to Malon swap".
    internal static string EditingWords(string? mod) => "Text saves to your text layer · schedule edits to " + (mod ?? "the mod you choose");
    // storage folds away as a drawer: this button opens it, and it opens by itself while a node is dragged
    readonly Button _storageBtn = new() { Text = "Storage", AutoSize = true };
    bool _storageForDrag;

    CharacterSchedule? _current;
    /// The location slot shown ("Young Malon — Hyrule Castle"), null: the whole character
    /// (one location, or none). <see cref="_slots"/>: every slot of the character shown.
    LocationSlot? _slot;
    IReadOnlyList<LocationSlot> _slots = [];
    internal IReadOnlyList<LocationSlot> CurrentSlots => _slots;

    /// A slot row's tag in the Characters list: equal by schedule and slot key (the slots are worked out again on every fill).
    internal sealed class SlotTag(CharacterSchedule schedule, LocationSlot slot)
    {
        public CharacterSchedule Schedule { get; } = schedule;
        public LocationSlot Slot { get; } = slot;
        public override bool Equals(object? o) => o is SlotTag t && t.Schedule.Name == Schedule.Name && t.Slot.Key == Slot.Key;
        public override int GetHashCode() => HashCode.Combine(Schedule.Name, Slot.Key);
        public override string ToString() => Slot.Title;
    }

    /// The slots of a character's day where it is placed now (none while the places are not read, or for one location).
    IReadOnlyList<LocationSlot> SlotsOf(CharacterSchedule s) => _placements is { } now ? LocationSlots.Of(s, now.GetValueOrDefault(s.Character) ?? []) : [];
    readonly OwnedToolTip _tips = new();
    bool _userSized, _settingLength;
    const string IdleHint = "Drag a node to another time, layer or the storage box.   Ctrl+wheel zooms   ·   drag the ruler to move the playhead   ·   Delete removes a piece";

    /// <paramref name="store"/>: the storage box; the user's own (<see cref="NodeStore.OpenUsers"/>) when none is
    /// given, which is refused while <see cref="ScheduleFiles.KeepOut"/> is set.
    public SchedulePanel(Studio studio, Func<string?> modRoot, Action<string> log, NodeStore? store = null)
    {
        _studio = studio; _modRoot = modRoot; _log = log;
        _store = store ?? NodeStore.OpenUsers();
        _anims = new CharacterAnimations(studio, ImportMods, SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext());
        _session = new ScheduleSession(studio, ModTargetNow, _anims);
        _bin = new NodeBin(_store) { Dock = DockStyle.Fill };
        _dialogue = new DialoguePanel(studio, modRoot, log) { Dock = DockStyle.Fill };
        // the Tags page lists the tags of the text the Dialogue page shows ("Text from"), in its language
        _tags = new TagsPanel(studio, () => _dialogue.TextSource, s => _status.Text = s) { Dock = DockStyle.Fill, Language = _dialogue.Language };
        _dialogue.TextSourceChanged += () => { if (_pages[3].Visible) _tags.ShowCharacter(_current?.Character); };
        _dialogue.LanguageChanged += () => { _tags.Language = _dialogue.Language; if (_pages[3].Visible) _tags.ShowCharacter(_current?.Character); };
        _where = new WherePanel(_session, PlacesReported, Undo) { Dock = DockStyle.Fill };
        // the Talk list's two line sources (D4): the text, and the lines said at places (the session's, by place key);
        // both record their edits in the tab's one list of pending changes (D3)
        _dialogue.UseSources(new PlaceLineSource(_session, PlaceGroupsOf), _session.Pending);
        _session.Pending.Changed += () => { if (!IsDisposed && !Disposing) UpdateButtons(); };
        // one Save for the tab (review S0): the Talk row's Save mirrors the toolbar's and presses it
        _dialogue.SaveMirror = () => (_write.Text, _write.Enabled, _tips.GetToolTip(_write) ?? "");
        _dialogue.SaveRequested = () => Write();
        _dialogue.SaveIntoRequested = root => { string full = Path.GetFullPath(root); WriteInto(new ModTarget(Path.GetFileName(full.TrimEnd('\\', '/')), full)); };
        // the files changed outside the app (the index found it in the background): the views follow
        _session.Places.Replaced += () =>
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try { BeginInvoke(() => { if (!IsDisposed && !Disposing) PlacesArrived(); }); } catch (InvalidOperationException) { }
        };
        // "Lines…" on a place card: the Lines tab, at that place's section
        // "Lines here" on a place: the place view on the day, its first line in the line editor (one is added to
        // type over when it has none)
        _where.LinesRequested += key => LinesHere(NpcDay.PlaceKey(key.Scene, key.Hash));
        // the Lines page's quest steps (named and in story order, with how many steps each has), "Show its day ›",
        // and a quoted search typed in its own box
        _dialogue.StepsOf = StepsOf;
        _dialogue.ShowStepDay += ShowStepDay;
        _dialogue.QuotedSearch += term => { _search.Text = "\"" + term + "\""; _search.Focus(); _search.SelectionStart = _search.TextLength; };
        _searchPage = new SearchReplacePanel(this) { Dock = DockStyle.Fill, Visible = false };
        _rail = new ChangesRail
        {
            Dock = DockStyle.Right, Width = 320, Visible = false,
            Pending = () => _session.Pending,
            WorkingMod = () => ModTargetNow()?.Name,
            ModChanged = ModChangedFor,
            GoTo = GoToKey,
            SlotOf = SlotOfEntry,
            UndoOne = UndoEntry,
            WrittenFolder = () => _writtenFolder,
            ShowWritten = () => _tools.Press(_shown),
        };
        _rail.Closed += () => SetRail(false);
        _heads = new HeadPictures(studio, this);
        _portrait = new CharacterPortrait(studio) { Dock = DockStyle.Left, Width = 58, ShowName = false, Padding = new Padding(0) };
        _timelineRow.Controls.Add(_timeline);
        var names = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 0, 0) };
        names.Controls.Add(_whereNow);
        // the link right after the name, on its line
        var nameRow = new Panel { Dock = DockStyle.Top, Height = _who.Height };
        _who.Dock = DockStyle.None;
        nameRow.Controls.Add(_who);
        nameRow.Controls.Add(_copyName);
        nameRow.Layout += (_, _) =>
        {
            var link = _copyName.PreferredSize; int gap = 2 * Metrics.S(this), all = nameRow.ClientSize.Width;
            int w = Math.Max(1, Math.Min(all - link.Width - gap, TextRenderer.MeasureText(_who.Text, _who.Font, Size.Empty, TextFormatFlags.NoPrefix).Width + Metrics.S(this)));
            _who.SetBounds(0, 0, w, nameRow.ClientSize.Height);
            _copyName.Location = new Point(w + gap, nameRow.ClientSize.Height - link.Height - Metrics.Px(this, 3));
        };
        _who.TextChanged += (_, _) => nameRow.PerformLayout();
        names.Controls.Add(nameRow);
        _header.Controls.Add(names);
        _copyName.LinkClicked += (_, _) => CopyGameName();
        _header.Controls.Add(_portrait);
        Dock = DockStyle.Fill;

        // the same framed column as the other tabs' left panels; the list scrolls itself, so the body doesn't
        // the Characters menu is narrow, so the timeline gets the width (240 px: the Lines design's
        // R1, room for a quest step's name; it was 170)
        var left = new SidePanel("Characters", 240, DockStyle.Left);
        left.Body.AutoScroll = false;
        left.Body.Controls.Add(_list); left.Body.Controls.Add(_hits); left.Body.Controls.Add(_moveBtn);
        left.Body.Controls.Add(_changedOnly); left.Body.Controls.Add(_flat); left.Body.Controls.Add(_variants);
        left.Body.Controls.Add(_hitsTitle); left.Body.Controls.Add(_backLink); left.Body.Controls.Add(_searchNote);
        left.Body.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 4 }); left.Body.Controls.Add(_search);
        _tips.SetToolTip(_search, "A name finds characters. \"Words\" in quotes (3 letters or more) search every line of the game, to read or replace them.");
        _tips.SetToolTip(_moveBtn, "Show this character under another place in the list (as right-clicking it does)");
        _tips.SetToolTip(_variants, "On: each quest step's own schedule is a row of its own, named by its quest (\"Door of Time, step 1\"). Off: one row per character; its quest steps are in the Lines page's Quest steps section.");

        // grouped: history | the view | the other character | storage and writing at the right edge. On a narrow window
        // "Pin below" and "As text" go into the row's "⋯" first (buttons used to be cut off).
        var tools = _tools;
        // "Show places" is gone (P15): the placement index reads where everyone stands by itself, once for the tab
        _dayOnly = [_zoomOut, _zoomIn, _zoomFit, _dayHelp, _pin, _swap, _asText, _storageBtn];
        tools.Tips = _tips;
        tools.Group(_undo, _redo).Group(_zoomOut, _zoomIn, _zoomFit, _dayHelp).Group(_swap, _pin, _asText)
            .End(_storageBtn, _shown, _pendingBtn, _write).Spare(_asText, _pin);
        tools.Show(_pendingBtn, false); tools.Show(_shown, false);
        _pendingBtn.Click += (_, _) => SetRail(!_rail.Visible);
        _dayHelp.Click += (_, _) => _tips.Show(IdleHint.Replace("   ·   ", "\n").Replace(".   ", ".\n"), _dayHelp, 0, _dayHelp.Height, 8000);
        _tips.SetToolTip(_dayHelp, "How the timeline works");

        // the day sheet (SchedulePanel.Sheet.cs): the inspector (a step, a place, a row, or nothing) with the line editor
        // beside it, the Move drawer over both, and the "Day | Lines" switch; Lines shows the Lines page in their place
        var lower = BuildSheet();
        var bottom = new Panel { Dock = DockStyle.Fill };
        bottom.Controls.Add(lower);
        bottom.Controls.Add(_rail);

        var right = new Panel { Dock = DockStyle.Fill };
        _bottom = bottom;
        right.Controls.Add(_searchPage);
        right.Controls.Add(bottom);
        right.Controls.Add(_hint);
        right.Controls.Add(_split);
        right.Controls.Add(_timelineRow);
        right.Controls.Add(tools);
        right.Controls.Add(_header);
        right.Controls.Add(_status);
        // the timeline docked along the bottom, as in animation software, with its hint and its sizing bar above it; the
        // toolbar and the Day / Talk / Places details sit above, filling the rest
        _timelineRow.Dock = DockStyle.Bottom;
        _split.Dock = DockStyle.Bottom;
        _hint.Dock = DockStyle.Bottom;
        // the whole schedule area in one carved frame, as the side menus are
        right.Padding = new Padding(14, 12, 14, 12);
        right.Paint += (_, e) => Ornaments.DrawFrame(e.Graphics, new RectangleF(2, 2, right.Width - 5, right.Height - 5), right.DeviceDpi / 96f);
        right.Resize += (_, _) => right.Invalidate();
        Controls.Add(right);
        Controls.Add(left);

        _search.TextChanged += (_, _) => SearchTyped();
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && (_searching || _search.TextLength > 0)) { e.SuppressKeyPress = e.Handled = true; BackToCharacters(); }
            else if (e.KeyCode == Keys.Enter && _searching) { e.SuppressKeyPress = e.Handled = true; _searchPage.FocusResults(); }
        };
        _backLink.LinkClicked += (_, _) => BackToCharacters();
        _hits.Picked += who => _searchPage.JumpTo(who);
        _moveBtn.Click += (_, _) => { if (_current != null) ShowRegionMenu(_current, new Point(0, _moveBtn.Height), _moveBtn); };
        _variants.CheckedChanged += (_, _) => Fill();
        _flat.CheckedChanged += (_, _) => Fill();
        _changedOnly.CheckedChanged += (_, _) => Fill();
        _list.SelectedChanged += tag =>
        {
            if (tag is SlotTag st) { if (st.Schedule != _current || st.Slot.Key != _slot?.Key) Select(st.Schedule, st.Slot); }
            else if (tag is CharacterSchedule cs && (cs != _current || _slot != null)) Select(cs, null);
        };
        _list.RegionOverrides = _regionOverrides;
        _list.ContextRequested += (tag, at) => { if (tag is CharacterSchedule cs) ShowRegionMenu(cs, at); else if (tag is SlotTag st) ShowRegionMenu(st.Schedule, at); };

        _undo.Click += (_, _) => Undo();
        _redo.Click += (_, _) => Redo();
        _swap.Click += (_, _) => SwapSchedule();
        _pin.Click += (_, _) => TogglePin();
        _places.Click += async (_, _) => { if (!_places.Enabled) return; _places.Enabled = false; try { await LoadPlaces(); } finally { _places.Enabled = _session.Loaded; } };
        _places.Enabled = false;
        _zoomIn.Click += (_, _) => _timeline.Zoom *= 1.5f;
        _zoomOut.Click += (_, _) => _timeline.Zoom /= 1.5f;
        _zoomFit.Click += (_, _) => _timeline.Zoom = 1;
        _write.Click += (_, _) => Write();
        _shown.Click += (_, _) => { try { if (_writtenFolder != null && Directory.Exists(_writtenFolder)) System.Diagnostics.Process.Start("explorer.exe", $"\"{_writtenFolder}\""); } catch (Exception ex) { _status.Text = "Couldn't open the folder: " + ex.Message; } };

        _timeline.SelectionChanged += () => { _addStep.Hide(); ShowInspector(InspectorView.Step); ShowNode(); OpenFirstLine(); };
        _timeline.RowHeaderClicked += (s, t) => { if (s == _current || s == _timeline.Pinned) ShowRowView(s, t.Index); };
        _timeline.PlayheadChanged += PlayheadMoved;
        _timeline.NodeDropped += Dropped;
        _timeline.StartMoved += (key, minute) => Show(_session.MoveStart(key, minute), (key.Schedule, key.Table, minute));
        _timeline.DeleteRequested += RemoveSelected;
        _timeline.NodeActivated += ChangeWhatItPlays;
        _timeline.AddRequested += AskNewStep;
        _addStep.Accepted += AddStep;
        Controls.Add(_addStep);
        _cards.Find = _dialogue.LineOf;
        _cards.Open = _dialogue.Open;
        _cards.PlaysOnce = _dialogue.PlaysOnce;
        _cards.DrawHead = _dialogue.DrawHead = _heads.Draw;
        _cards.LinePicked += EditCardLine;
        _dialogue.PlaceInCards = PlaceInCards;
        _dialogue.StepLine += by => _cards.Go(by);
        _heads.Changed += () => { _list.Invalidate(); _cards.Invalidate(); _dialogue.HeadChanged(); };
        _list.DrawPicture = (g, e, r) => { if (((e.Tag as SlotTag)?.Schedule ?? e.Tag as CharacterSchedule) is { } who) _heads.Draw(g, who.Character, r); };
        _timeline.UnpinRequested += () => { _timeline.Pinned = null; PinChanged(); };
        // the hint row shows only while it says something about what is being done (a drag): its usual words are the
        // timeline's tooltip and the "?" beside the timeline's buttons
        _timeline.Hint += h => { _hint.Text = h ?? IdleHint; _hint.Visible = h != null && _tabs.Selected != 1; };
        _timeline.ContextRequested += ShowMenu;
        _timeline.LabelOf = (s, anim) => Facts(s.Character)?.BoundClip(anim);
        // a new area the character was placed in has a row of its own (ScheduleEditor.AreaTable): its label says where
        _timeline.AreaOf = (s, t) => AreaRowsOf(s).GetValueOrDefault(t.Index);
        _split.SplitterMoved += (_, _) => _userSized = true;

        _tabs.SelectedChanged += i =>
        {
            for (int k = 0; k < _main.Length; k++) _main[k].Visible = k == i;
            LinesShown(i == 1);
            if (i == MapView) FillMap(); else LeaveMap();
            PageShown();
            NavPartsChanged?.Invoke();
        };
        _asText.Click += (_, _) => { bool on = !_asTextOn; CloseDrawer(); SetAsText(on); _tabs.Selected = 0; PageShown(); };
        _dialogue.TagsToggled += () => SetTags(!_tags.Parent!.Visible);
        _tips.SetToolTip(_asText, "The whole schedule written out as text, on the Day tab (click again for the selected step)");
        _storageBtn.Click += (_, _) => { _storageForDrag = false; SetStorage(!_storageOpen); };
        _timeline.DragStarting += () => { if (!_storageOpen) { _storageForDrag = true; SetStorage(true); _drawer.Update(); } };
        _timeline.DragEnded += () => { if (_storageForDrag) { _storageForDrag = false; SetStorage(false); } };
        _apply.Click += (_, _) => ChangeAnimation();
        _anim.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ChangeAnimation(); } };
        _keep.Click += (_, _) => KeepSelected();
        _remove.Click += (_, _) => RemoveSelected();

        _bin.SelectionChanged += BinSelection;
        _bin.Stored += n => _status.Text = $"Kept {n.Label ?? n.Animation} ({NodeBin.Length(n.Minutes)}) in storage. Drag it onto any character's timeline.";
        _bin.Activated += PlaceAtPlayhead;
        _store.Changed += StorageTitles;
        _length.ValueChanged += (_, _) => { if (!_settingLength && _bin.Selected is { } n) { n.Minutes = (int)_length.Value; _store.Touch(); } };
        _placeHere.Click += (_, _) => PlaceAtPlayhead();
        _binRemove.Click += (_, _) => _bin.RemoveSelected();
        _newNode.Click += (_, _) => NewNode(_newAnim.Text, _newAnim);
        _newAnim.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; NewNode(_newAnim.Text, _newAnim); } };
        _newImported.Click += (_, _) => NewNode(_importedAnim.SelectedItem?.ToString() ?? "", _importedAnim);
        _importedAnim.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && !_importedAnim.DroppedDown) { e.SuppressKeyPress = true; NewNode(_importedAnim.SelectedItem?.ToString() ?? "", _importedAnim); } };
        _importedAnim.DrawMode = DrawMode.OwnerDrawFixed;
        _importedAnim.DrawItem += DrawImported;
        _importAnim.Click += (_, _) => ImportAnimation();
        _importDay.Click += (_, _) => ImportAnimation();
        _clearImports.Click += (_, _) =>
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add(_current != null ? $"Clear {_current.Character}'s imports…" : "Clear this character's imports…", null, async (_, _) => await ClearImports(everyone: false)).Enabled = _current != null;
            menu.Items.Add("Clear all characters' imports…", null, async (_, _) => await ClearImports(everyone: true));
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(_clearImports, new Point(0, _clearImports.Height));
        };
        _tips.SetToolTip(_clearImports, "Removes imported animations from your mods (this character's, or every character's), so the game's own animations play again. Each removed file is backed up in its mod first.");
        _tips.SetToolTip(_anim, "The animation sequence the step plays: one of the character's sequences (from its sequence file). Type to search; any name can be typed.");
        _tips.SetToolTip(_newAnim, "The character's animation sequences. A step names a sequence; the sequence decides which clips play.");
        _tips.SetToolTip(_importedAnim, "Clips your mods added to this character, each with the sequences that play it. A step names a sequence, so a clip no sequence plays can't be reached from a schedule: import it as \"Replace the clip\" onto one a sequence plays.");
        _tips.SetToolTip(_importAnim, "Opens the animation import window for this character. What you import shows in the Imported list.");
        _tips.SetToolTip(_importDay, "Opens the animation import window for this character. What you import shows in the Storage drawer under Imported, ready to drop on the timeline.");
        _dialogue.DirtyChanged += UpdateButtons;
        _dialogue.ConversationsReady += () => { _lineTriggers.Clear(); if (!IsDisposed) { ShowNode(); OpenFirstLine(); } };
        _anims.Changed += AnimationsArrived;
        // the timeline and the Where page follow the session themselves; the timeline first, so the node shown
        // below is the step it reselected
        _timeline.Follow(_session);
        _session.Changed += SessionChanged;

        _hint.Text = IdleHint;
        _hint.Visible = false;
        _timeline.IdleTip = IdleHint.Replace("   ·   ", "\n").Replace(".   ", ".\n");
        StorageTitles();
        _tips.SetToolTip(_storageBtn, "Opens the Storage drawer: move the selected step to another time or row, keep nodes in storage to use on any character, or move the character to a new location. It also opens by itself while you drag a node.");
        ShowNode();
        Theme.Apply(this);
        _report.BackColor = _details.BackColor = Theme.Back;
        Theme.Changed += OnTheme;
    }

    ModTarget? ModTargetNow()
    {
        if (_modRoot() is not { Length: > 0 } r) return null;
        string root = Path.GetFullPath(r);
        return new ModTarget(Path.GetFileName(root.TrimEnd('\\', '/')), root);
    }

    string? ModRoot => _session.ModRoot;
    CharacterAnimationFacts? Facts(string character) => _anims.Known(character, ModRoot);

    void OnTheme() { _report.BackColor = _details.BackColor = Theme.Back; _list.Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= OnTheme; _tips.Dispose(); _anims.Dispose(); _heads.Dispose(); }
        base.Dispose(disposing);
    }

    static Label Lbl(string t) => new() { Text = t, AutoSize = true, Padding = new Padding(0, 7, 0, 0) };


    /// "Move ▸ · 2 stored" (the storage box's button is the Move drawer's: R3 tool row), and the drawer's storage heading.
    void StorageTitles()
    {
        int n = _store.Nodes.Count;
        _storageTitle.Text = n == 0 ? "STORAGE" : $"STORAGE · {n}";
        _storageBtn.Text = (_drawerOpen ? "Move ◂" : "Move ▸") + (n > 0 ? $" · {n} stored" : "");
    }

    /// Opens the Move drawer on its "This step" side (storage is there), or folds it.
    void SetStorage(bool open)
    {
        if (open) OpenDrawer(MoveSide.Step); else CloseDrawer();
    }

    /// The drawer is open on its "This step" side, where storage is (tests; the old storage box).
    internal bool StorageOpen => _storageOpen;
    internal bool CanImportFromDay => _importDay.Enabled && (_importDay.Visible || _animRow?.InMenu.Contains(_importDay) == true || _importIdle.Visible);
    /// The Day tab's line under the node title (tests).
    internal string NodeText => _nodeSub.Text;
    /// The Day page's facts, one per line (tests).
    internal IReadOnlyList<(string Label, string Value)> NodeFacts => _nodeSub.Facts;

    /// What a page needs when it is shown: the text view its text, the tags and places page their character.
    void PageShown()
    {
        _pagesShown++;
        _asText.Text = _asTextOn ? "As steps" : "As text";   // what a click does: text on the Day tab, or back to the step
        if (_pages[2].Visible) RefreshText();
        if (_pages[3].Visible) _tags.ShowCharacter(_current?.Character);
        if (_pages[4].Visible) _where.ShowCharacter(_current);
        FillInspectorViews();
    }

    /// A character's day, as the session has it now (D1: <see cref="NpcDay"/>, the one read model every view here
    /// asks). <paramref name="s"/>: the schedule (the shown one when null).
    NpcDay? Day(CharacterSchedule? s = null)
    {
        s ??= _current;
        return s == null ? null : _session.DayOf(s, TextLayerFiles().GetValueOrDefault(DialogueStore.CharacterFile(s.Character)));
    }

    /// How many lines of each message file are in the text layer, in the Talk page's language (the Talk side's
    /// layer; empty without one).
    Dictionary<string, int> TextLayerFiles()
    {
        try
        {
            if (_dialogue.Session.Layer is not { } layer) return [];
            return layer.Messages.Where(m => m.Language == _dialogue.Language).GroupBy(m => m.File, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return []; }
    }

    /// The places a character was moved to (placed where the game doesn't place it) and those with lines of its own,
    /// with the lines said there, for the Talk list's sections at the end (<see cref="NpcDay.PlaceSections"/>).
    IReadOnlyList<Dialogue.PlaceText> PlaceGroupsOf(string actor) =>
        _current is { } s && s.Character == actor ? Day(s)?.PlaceSections() ?? [] : [];

    /// The rows of a character's timeline that belong to new areas it was placed in, by table index.
    IReadOnlyDictionary<int, string> AreaRowsOf(CharacterSchedule s) => Places == null ? new Dictionary<int, string>() : Day(s)?.AreaRows ?? new Dictionary<int, string>();
    internal string? AreaRowLabel(CharacterSchedule s, int table) => AreaRowsOf(s).GetValueOrDefault(table);

    // ------------------------------------------------------------------ what switched-on mods show

    /// What the library's switched-on mods show in characters' places, for the list's tooltips only: the tab itself shows
    /// the game's own characters. By
    /// actor (Catalog.ModelOverrides). Read in the background when the tab is shown; empty until then.
    IReadOnlyDictionary<string, Catalog.ModelOverride> _overrides = new Dictionary<string, Catalog.ModelOverride>();
    /// For tests: the overrides to use instead of the library's switched-on mods.
    internal Func<IReadOnlyDictionary<string, Catalog.ModelOverride>>? OverridesHook;
    int _overridesAsked;

    void LoadOverrides()
    {
        if (!IsHandleCreated) return;
        int ask = ++_overridesAsked;
        var read = OverridesHook ?? (() => Catalog.ModelOverrides.ForEnabled(_studio));
        Task.Run(read).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully || IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed || ask != _overridesAsked) return;
                    var now = t.Result;
                    bool same = now.Count == _overrides.Count && now.All(kv => _overrides.TryGetValue(kv.Key, out var o) && o == kv.Value);
                    _overrides = now;
                    if (same) return;
                    Fill();
                });
            }
            catch (InvalidOperationException) { }
        }, TaskScheduler.Default);
    }

    Catalog.ModelOverride? OverrideOf(string actor) => _overrides.GetValueOrDefault(actor);
    internal string HeaderText => _who.Text;

    internal DialoguePanel DialoguePage => _dialogue;
    internal string EditingText => _editing;
    /// Which pages show now: the Day step, the dialogue, the schedule as text, the tags, the places.
    internal bool[] PagesShown => _pages.Select(p => p.Visible).ToArray();
    internal void ClickAsText() => _tools.Press(_asText);
    internal string AsTextLabel => _asText.Text;

    /// The header: the character's name and where it is placed now.
    void UpdateHeader()
    {
        var mod = ModTargetNow();
        // where saves go (the Lines design's header): text into the text layer, schedule edits into the mod for edits
        _editing = EditingWords(mod?.Name);
        _copyName.Visible = _current != null;
        if (_current == null) { _who.Text = "No character chosen"; _whereNow.Text = "Choose a character on the left."; return; }
        _who.Text = WhoText(_current);
        _tips.SetToolTip(_who, PeopleNames.Tip(_current.Character) + (_current.Name != _current.Character ? "\nSchedule: " + _current.Name : ""));
        _tips.SetToolTip(_copyName, "Copies " + _current.Name + " (the game's name for this schedule) to the clipboard");
        _whereNow.Text = _slot is { Everywhere: false } sl
            ? string.Join(", ", sl.Placements.Select(p => p.Where).Distinct()) + "  ·  one of " + _slots.Count + " locations"
            : _slot is { Everywhere: true } ? "What no single location can claim  ·  one of " + _slots.Count + " locations" : Day()!.WhereNow;
    }

    // ------------------------------------------------------------------ loading

    protected override async void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) return;
        _anims.Invalidate();   // files may have changed while the tab was hidden; known answers stay until checked
        LoadOverrides();       // and which mods are switched on
        if (!_session.Loaded) await LoadAll();
        else await FollowMod();
        UpdateHeader();
    }

    /// Reads the schedules. A read already under way is joined, not repeated.
    public async Task LoadAll()
    {
        _status.Text = "Reading schedules…";
        try { await _session.Load(); ShowLoaded(); }
        catch (Exception ex) { _status.Text = "Couldn't read the schedules: " + ex.Message; }
    }

    /// The app's working mod changed (MainForm.WorkingModChanged): the header says so at once, and a visible tab
    /// reads the schedules through the new mod (a hidden one does when it is shown).
    public void WorkingModChanged()
    {
        UpdateHeader();
        UpdateButtons();
        _dialogue.RefreshWriteLabel();
        if (Visible && _session.Loaded) _ = FollowMod();
    }

    /// The mod chosen for edits changed: the schedules are read through it; unsaved ones are kept as they are.
    async Task FollowMod()
    {
        if (!_session.ModChanged) return;
        try
        {
            var kept = await _session.FollowMod();
            UpdateHeader();
            if (_current != null && _session.Find(_current.Name) is { } again) _current = again;
            Select(_current);
            if (kept.Count > 0)
                _status.Text = $"The mod for edits is now \"{ModTargetNow()?.Name ?? "none"}\". Unsaved edits to {string.Join(", ", kept.Take(4).Select(PeopleNames.Of))}{(kept.Count > 4 ? $" and {kept.Count - 4} more" : "")} were kept; each still holds the copy it was read from.";
        }
        catch (Exception ex) { _status.Text = "Couldn't read the schedules again: " + ex.Message; }
    }

    void ShowLoaded()
    {
        var all = _session.All;
        _places.Enabled = all.Count > 0;
        _status.Text = $"{all.Count} schedule files: {all.Count(s => !s.InPack)} characters, {all.Count(s => s.InPack)} quest-step variants; {all.Count(s => !s.InPack && s.HasClock)} change over the day.";
        Fill();
        ScanPlacements();
    }

    /// Has the placement index read where every character is placed (the scenes, through the mod for edits), in the
    /// background, then regroups the character tree by region. The index reads each mod's files once; staged edits
    /// are put on top without a scan, so an edit or an undo never comes here (E9).
    void ScanPlacements()
    {
        int ask = ++_placementsAsked;
        if (_session.Places.Ready) { PlacesArrived(); return; }
        // brought back to this control's thread by hand: a host without a Windows Forms context (tests, offscreen
        // pictures) would otherwise touch the tree from a pool thread
        _session.Places.LoadAsync().ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully || IsDisposed || Disposing) return;   // no dump: grouped by people
            // read before this panel has a window (cached scenes are quick): shown once it has one
            if (!IsHandleCreated) { if (ask == _placementsAsked) _placesEarly = true; return; }
            try { BeginInvoke(() => { if (!IsDisposed && !Disposing && ask == _placementsAsked) PlacesArrived(); }); }
            catch (InvalidOperationException) { }   // closed meanwhile
        }, TaskScheduler.Default);
    }

    /// The placements are in (or changed): the step line, the list, the Talk list's place sections and the
    /// timeline's area rows show them.
    void PlacesArrived()
    {
        ApplySlot();
        ShowNode();
        Fill();
        _dialogue.RefreshPlaces();
        _timeline.Invalidate();
    }

    internal TimelineView TimelineControl => _timeline;
    /// Selects the step of the shown character's table at a minute, as a click on it does (tests, pictures, Go to).
    internal void SelectStep(int table, int minute) { if (_current == null) return; _timeline.Reselect(_current, table, minute); ShowInspector(InspectorView.Step); ShowNode(); }
    internal NodeBin Storage => _bin;
    internal ScheduleSession Session => _session;
    internal WherePanel WherePage => _where;
    internal CharacterPortrait Portrait => _portrait;
    /// Shows a page by its old number: 0 Node (Day: the inspector), 1 Dialogue (Lines), 2 Text view (Day, as text),
    /// 3 Tags (Lines, with the tags), 4 Where (the Places page before the day sheet: now the Day view with the Move
    /// drawer open on its New Location side, where "Pick a new place" is).
    internal void ShowPage(int page)
    {
        int shown = _pagesShown;
        if (page == 2) { CloseDrawer(); SetAsText(true); _tabs.Selected = 0; }
        else if (page is 1 or 3) { if (page == 3) SetTags(true); _tabs.Selected = 1; }
        else if (page == 4) { _tabs.Selected = 0; OpenDrawer(MoveSide.Place); }
        else if (page == 5) { CloseDrawer(); _tabs.Selected = MapView; }
        else { CloseDrawer(); SetAsText(false); _tabs.Selected = 0; }
        // once: the tab's change already showed the page when the tab changed (twice started the Places page's
        // background check of the scenes twice when the first had finished: E9)
        if (_pagesShown == shown) PageShown();
    }
    int _pagesShown;

    /// The tags panel beside the dialogue, shown or hidden.
    void SetTags(bool on)
    {
        _pages[3].Visible = on;
        _dialogue.TagsShown = on;
        PlaceTags();
        if (on) _tags.ShowCharacter(_current?.Character);
    }
    internal CharacterAnimations Animations => _anims;

    /// Where the tab is, for the window's breadcrumb (S0): the character shown and the page, as
    /// "Schedules › Malon Adult › Talk" reads them (empty before a character is chosen). The window's breadcrumb
    /// (MainForm.Nav) shows them and listens to <see cref="NavPartsChanged"/>; <see cref="ShowSubPage"/> goes to a page.
    public IReadOnlyList<string> NavParts =>
        _searching ? [$"Search “{_searchTerm}”", SubPages[1]]
        : _current == null ? [] : [WhoText(_current), SubPages[_tabs.Selected]];
    /// The sheet's views, by name (the "Day | Lines | Mapping" switch).
    public static IReadOnlyList<string> SubPages { get; } = ["Day", "Lines", "Mapping"];
    /// The character or the page changed (<see cref="NavParts"/>).
    public event Action? NavPartsChanged;
    /// Shows a view by its name ("Day", "Lines"); old names from history and Ctrl+K: "Talk" is Lines, "Places" is the
    /// Day view with the Move drawer on its New Location side. False for another name. Leaves the search page (a
    /// breadcrumb or back step to a page).
    public bool ShowSubPage(string page)
    {
        int go = page switch { "Day" => 0, "Lines" or "Talk" => 1, "Places" => 4, "Mapping" => 5, _ => -1 };
        if (go < 0) return false;
        if (_searching) BackToCharacters();
        ShowPage(go);
        return true;
    }

    /// "Darunia Child"; a quest step's own schedule "Darunia Child · Door of Time, step 1".
    string WhoText(CharacterSchedule s) => _slot != null && s == _current ? _slot.Title : PeopleNames.Of(s);

    /// The Lines page is shown (or another page): the timeline and its buttons are the Day and Places pages'.
    void LinesShown(bool lines)
    {
        PlaceEditor(lines);
        foreach (var c in _dayOnly) _tools.Show(c, !lines);
        _timelineRow.Visible = _split.Visible = !lines;
        if (lines) _hint.Visible = false;
    }

    /// A character's quest steps, for the Lines page: its quest-step schedules (named in words, in story order, with
    /// how many steps each has).
    IReadOnlyList<Dialogue.QuestStepInfo> StepsOf(string actor) =>
        _session.All.Where(s => s.InPack && (s.Character == actor || Dialogue.LinesLayout.NamesActor(s.Name, actor)) && s.Name != actor)
            .Select(s => new Dialogue.QuestStepInfo(s.Name, QuestNames.Of(s.Name).Words, s.Name, s.StepCount, QuestNames.SortKey(s.Name), s.Name)).ToList();

    /// "Show its day ›": the step's own schedule on the Day page (the character's own for a table of its schedule).
    void ShowStepDay(string schedule)
    {
        if (_session.Find(schedule) is not { } s) { _status.Text = $"The schedule {schedule} isn't read."; return; }
        Select(s);
        ShowPage(0);
        _status.Text = s.InPack ? $"{WhoText(s)}: this quest step's own day. Its edits are saved as the other schedule edits are." : $"{WhoText(s)}'s day.";
    }

    // ------------------------------------------------------------------ the quoted search

    bool _searching;
    string _searchTerm = "";
    internal bool Searching => _searching;
    internal TextBox CharactersSearch => _search;
    internal ToggleField VariantsSwitch => _variants;
    internal SearchReplacePanel SearchPage => _searchPage;
    internal string SearchNote => _searchNote.Text;
    internal IReadOnlyList<(string Who, int Count)> SearchHitCounts => _hits.Rows;

    /// The Characters box changed: a name filters the list; "words" in quotes search every line (the box says so, the
    /// search page opens on the right); one quote typed is not a search yet.
    void SearchTyped()
    {
        string text = _search.Text;
        if (DialoguePanel.IsQuoted(text, out var term))
        {
            _list.Filter = "";
            _searchTerm = term;
            SetSearchMode(true);
            _searchNote.Text = $"Searching all dialogue for “{term}”";
            _hitsTitle.Text = $"CHARACTERS WITH “{term.ToUpperInvariant()}”";
            _searchPage.Search(term);
            NavPartsChanged?.Invoke();
            return;
        }
        if (DialoguePanel.IsQuoteStarted(text))
        {
            // one quote typed: nothing searched yet; the list stays as it is
            if (_searching) SetSearchMode(false);
            _searchNote.Text = "Close the quote to search all lines (3 letters or more)";
            _searchNote.Visible = true; _searchNote.ForeColor = Theme.Muted;
            _list.Filter = "";
            return;
        }
        if (_searching) SetSearchMode(false);
        _searchNote.Visible = false;
        _list.Filter = text;
    }

    void SetSearchMode(bool on)
    {
        bool changed = on != _searching;
        _searching = on;
        _searchNote.Visible = _backLink.Visible = _hitsTitle.Visible = _hits.Visible = on;
        _searchNote.ForeColor = Theme.Gold;
        foreach (var link in new[] { _backLink }) { link.LinkColor = Theme.Gold; link.ActiveLinkColor = Theme.Text; link.VisitedLinkColor = Theme.Gold; }
        _variants.Visible = _flat.Visible = _changedOnly.Visible = _list.Visible = _moveBtn.Visible = !on;
        _searchPage.Visible = on;
        if (_bottom != null) _bottom.Visible = !on;
        _header.Visible = _tools.Visible = !on;
        _timelineRow.Visible = _split.Visible = !on && _tabs.Selected != 1;
        if (on) _hint.Visible = false;
        if (!on) _searchPage.Stop();
        if (changed) { NavPartsChanged?.Invoke(); if (on) _searchPage.BringToFront(); }
    }

    /// "‹ Back to characters" (or Esc, or a quote deleted): the list and the page the character was on.
    internal void BackToCharacters()
    {
        _search.Text = "";
        SetSearchMode(false);
        _searchNote.Visible = false;
        _list.Focus();
    }

    /// Ctrl+K "Search all dialogue…": the Characters box with a pair of quotes, the caret between them.
    public void StartDialogueSearch(string? term = null)
    {
        _search.Focus();
        _search.Text = "\"" + (term ?? "") + "\"";
        _search.SelectionStart = 1 + (term?.Length ?? 0);
        _search.SelectionLength = 0;
    }

    /// The search page's results came in: the left list names the characters with how many lines.
    internal void HitsCounted(IReadOnlyList<(string Who, int Count)> rows) => _hits.Rows = rows;

    /// Opens or folds the Changes rail (P19: folded into "● N pending ▾" until clicked).
    internal void SetRail(bool open)
    {
        _rail.Visible = open;
        if (open) _rail.Refresh();
        _pendingBtn.Text = $"● {_session.Pending.Count} pending {(open ? "▴" : "▾")}";
        _tools.Show(_pendingBtn, open || _session.Pending.Count > 0);
    }
    internal ChangesRail Rail => _rail;

    readonly Dictionary<string, Dictionary<string, List<(string Schedule, int Table)>>> _lineTriggers = new(StringComparer.Ordinal);

    /// The location slot(s) a search hit is said at, for a character with several: a line at a place by its place's
    /// region; another by the tables whose conversations say it ("Hyrule Castle", "Hyrule Castle and Market"); the
    /// Everywhere slot when no table of its schedule starts it. Null for a character with one location.
    internal string? SlotOfLine(SearchLine l)
    {
        if (l.Character.Length == 0 || _session.All.FirstOrDefault(x => !x.InPack && x.Character == l.Character) is not { } s) return null;
        var slots = SlotsOf(s);
        if (slots.Count == 0) return null;
        if (l.PlaceKey is { } pk && pk.StartsWith("~place:", StringComparison.Ordinal)) return PeopleNames.Region(pk["~place:".Length..].Split('#')[0]);
        if (!_lineTriggers.TryGetValue(l.Character, out var byLine) || byLine.Count == 0) _lineTriggers[l.Character] = byLine = _dialogue.TriggersByLine(l.Character);
        var share = LocationSlots.Share(slots, s.Name, byLine.GetValueOrDefault(l.File + ":" + l.Label) ?? []);
        return string.Join(" and ", share.Slots.Select(x => x.Location));
    }

    /// The location slot each change was made in (the slot shown when it appeared), so the Changes list names it.
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<PendingEntry, string> _entrySlots = new();

    /// The slot a change belongs to: the one shown when it was made, else for a move the region of its place; null
    /// when the character has one location or the change can't say.
    internal string? SlotOfEntry(PendingEntry e)
    {
        if (_entrySlots.TryGetValue(e, out var at) && at.Length > 0) return at;
        if (e.Key is { } k && k.StartsWith("~place:", StringComparison.Ordinal) && e.Character != null
            && _session.Find(e.Key) == null && _session.All.FirstOrDefault(x => !x.InPack && x.Character == e.Character) is { } s && SlotsOf(s).Count > 0)
            return PeopleNames.Region(k["~place:".Length..].Split('#')[0]);
        return null;
    }

    /// New changes made while a slot is shown belong to it.
    void NoteEntrySlots()
    {
        if (_current == null) return;
        foreach (var e in _session.Pending.Entries)
            if (e.Character == _current.Character && !_entrySlots.TryGetValue(e, out _)) _entrySlots.AddOrUpdate(e, _slot?.Location ?? "");
    }

    /// One chosen change undone (P20), the newest or an older one; refused with the reason when a later one needs it.
    internal UndoOutcome? UndoEntry(PendingEntry e)
    {
        var u = _session.Pending.UndoEntry(e);
        if (u == null) return null;
        _status.Text = u.Done ? $"Undone: {u.Entry.Description}." : $"\"{u.Entry.Description}\" was not undone: {u.Refused}";
        if (u.Done) AfterHistory(u); else UpdateButtons();
        return u;
    }

    /// Go to: a schedule's name shows its day, a place key the place's lines, "file:label" the line.
    internal void GoToKey(string key)
    {
        // a place: its view in the inspector, with its lines (the Lines view when the place is gone)
        if (key.StartsWith("~place:", StringComparison.Ordinal)) { if (!LinesHere(key)) { ShowPage(1); _dialogue.ShowPlace(key); } return; }
        if (_session.Find(key) is { } s) { Select(s); ShowPage(0); return; }
        int colon = key.LastIndexOf(':');
        if (colon > 0)
        {
            string file = key[..colon], label = key[(colon + 1)..];
            _ = OpenLine(PendingChanges.CharacterOfFile(file) ?? "", file, label, fit: false);
            return;
        }
        if (_session.All.FirstOrDefault(x => !x.InPack && x.Character == key) is { } c) { Select(c); ShowPage(0); }
    }

    /// "What this mod changed" (day sheet 4.6) for the character shown: what the WORKING mod's files change about its
    /// day (its own copy of the schedule, where it is placed, lines at a place). Other switched-on mods are not read
    /// here (the rail says so).
    (string Who, IReadOnlyList<(string Words, string? Key)> Items, string Covers)? ModChangedFor()
    {
        if (_current == null || Day() is not { } day) return null;
        string mod = ModTargetNow()?.Name is { } n ? $"your working mod \"{n}\"" : "no mod (none is chosen for edits)";
        var items = ModChanges(day).Select(x => (x.Words, x.Key)).ToList();
        return (PeopleNames.Of(_current), items, mod + " (other switched-on mods aren't read here)");
    }

    /// The working mod's changes to one character's day, in words, each with a go-to key (tests).
    internal static IReadOnlyList<(string Words, string? Key)> ModChanges(NpcDay day)
    {
        var res = new List<(string, string?)>();
        if (day.FromMod) res.Add(("Its day: the mod has its own copy of the schedule", day.Schedule.Name));
        foreach (var p in day.Places.Where(p => !p.InGame)) res.Add(($"Placed at {p.Where} (the game doesn't place it there)" + (p.Unsaved ? ", not written yet" : ""), p.Key));
        foreach (var g in day.GamePlaces.Where(g => day.Places.All(p => p.Placement.Key != g.Key))) res.Add(($"No longer at {g.Where}", day.Schedule.Name));
        foreach (var sp in day.PlaceLines) res.Add(($"Lines of its own at {Scene.Banc.Plain(sp.Scene)}: {sp.Lines.Count}", NpcDay.PlaceKey(sp.Scene, sp.Hash)));
        return res;
    }

    /// "● 3 pending ▾": what Save writes, and Undo for the last of it.
    internal void ShowPendingMenu(Control at)
    {
        var entries = _session.Pending.Entries;
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripLabel(entries.Count == 0 ? "Nothing is waiting to be saved." : $"Save writes {entries.Count} change{(entries.Count == 1 ? "" : "s")}:") { ForeColor = Theme.Muted });
        foreach (var e in entries.Take(12)) menu.Items.Add(new ToolStripMenuItem("• " + e.Description + (e.Target == PendingTarget.TextLayer ? "  (text layer)" : "")) { Enabled = false });
        if (entries.Count > 12) menu.Items.Add(new ToolStripMenuItem($"… and {entries.Count - 12} more") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_session.Pending.NextUndo is { } u ? $"Undo: {u.Description}" : "Nothing to undo", null, (_, _) => Undo()).Enabled = _session.Pending.CanUndo;
        if (_writtenFolder != null) menu.Items.Add("Show written files", null, (_, _) => _tools.Press(_shown));
        Theme.Apply(menu);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(at, new Point(0, at.Height));
    }

    // ---- what the search page asks of the tab (ISearchHost)
    internal DialoguePanel Lines => _dialogue;
    internal string? RegionOf(string actor) => _list.RegionsOf(actor).FirstOrDefault();
    internal string SaveText => _write.Text;
    internal bool SaveEnabled => _write.Enabled;
    internal void SaveFromSearch() => Write();
    internal string? WorkingModName => ModTargetNow()?.Name;
    /// A line of the search opened in the Lines page's editor (Fit…): its character, the Lines page, the line selected.
    internal async Task OpenLine(string character, string file, string label, bool fit)
    {
        BackToCharacters();
        if (character.Length > 0)
        {
            var s = _session.All.FirstOrDefault(x => !x.InPack && x.Character == character) ?? _session.All.FirstOrDefault(x => x.Character == character);
            if (s != null) Select(s);
        }
        ShowPage(1);
        await Task.Yield();
        if (!_dialogue.SelectLabel(label)) { _status.Text = $"{label} isn't listed on the Lines page of {(character.Length > 0 ? character : "this character")}."; return; }
        if (fit) _dialogue.FitToBox();
    }

    /// Opens a line with no schedule of its own (no speaker, a character without a day) on the Lines page, in All dialogue.
    internal void OpenAnyLine(string label, bool fit)
    {
        BackToCharacters();
        ShowPage(1);
        _dialogue.UseAllDialogue(true);
        if (!_dialogue.SelectLabel(label)) { _status.Text = $"{label} isn't listed."; return; }
        if (fit) _dialogue.FitToBox();
    }
    internal void Show(CharacterSchedule s) => Select(s);

    /// Takes schedules that were read elsewhere (tests, offscreen pictures).
    internal void SetData(List<CharacterSchedule> all)
    {
        _session.Use(all, ModRoot);
        ShowLoaded();
    }

    async Task LoadPlaces()
    {
        _status.Text = "Reading the scenes for places (once; cached afterwards)…";
        try
        {
            var all = _session.All;
            // from the placement index (the game's own files, with their anchors): no scan of its own (D2)
            await _session.Places.LoadAsync();
            var places = _session.Places.Get().SchedulePlaces(all.Select(s => s.Character));
            foreach (var s in all)
            {
                s.Placements.Clear();
                if (places.TryGetValue(s.Character, out var l)) s.Placements.AddRange(l);
            }
            _status.Text = $"Places from {all.Sum(s => s.Placements.Count)} placements.";
            ShowNode();
            RefreshText();
        }
        catch (Exception ex) { _status.Text = "Couldn't read the scenes: " + ex.Message; }
    }

    /// Right-click on a character: "Show under" a region of its own (or any other), or back to where its spots are.
    void ShowRegionMenu(CharacterSchedule s, Point at, Control? from = null)
    {
        var menu = new ContextMenuStrip();
        var under = new ToolStripMenuItem($"Show {OotModStudio.Schedule.PeopleNames.Name(s.Character)} under");
        var own = _list.RegionsOf(s.Character).ToList();
        _regionOverrides.TryGetValue(s.Character, out var chosen);
        if (chosen != null) own.Remove(chosen);
        var all = _placements?.Values.SelectMany(l => l).Select(p => CharacterNames.Region(p.Scene)).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
        void Item(ToolStripMenuItem parent, string region, string? note = null)
        {
            var it = new ToolStripMenuItem(region + (note != null ? $"  ({note})" : "")) { Checked = _list.RegionsOf(s.Character).FirstOrDefault() == region };
            it.Click += (_, _) => MoveToRegion(s, region);
            parent.DropDownItems.Add(it);
        }
        if (chosen != null) Item(under, chosen, "your choice");
        foreach (var r in own) Item(under, r, "placed there");
        var others = all.Where(r => r != chosen && !own.Contains(r)).ToList();
        if (others.Count > 0)
        {
            var more = new ToolStripMenuItem("Other regions");
            foreach (var r in others) Item(more, r);
            under.DropDownItems.Add(new ToolStripSeparator());
            under.DropDownItems.Add(more);
        }
        menu.Items.Add(under);
        if (chosen != null)
        {
            var auto = new ToolStripMenuItem("Back to where its schedule spots are");
            auto.Click += (_, _) => MoveToRegion(s, null);
            menu.Items.Add(auto);
        }
        Theme.Apply(menu);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(from ?? _list, at);
    }

    /// Lists a character under a region the user chose (null: back to automatic), and remembers it.
    internal void MoveToRegion(CharacterSchedule s, string? region)
    {
        if (region == null) _regionOverrides.Remove(s.Character); else _regionOverrides[s.Character] = region;
        ScheduleFiles.SaveCharacterRegions(_regionOverrides);
        Fill();
        _status.Text = region == null ? $"{PeopleNames.Of(s)} is listed where its schedule spots are again." : $"{PeopleNames.Of(s)} is listed under {region}.";
    }

    internal CharacterTree CharacterList => _list;

    /// The characters the toggles let through (the search filters inside the tree), with unsaved edits marked and
    /// the badges of what is changed (S0): "M" its schedule is the working mod's copy or it is placed elsewhere than
    /// in the game, "T" lines of it are in your text layer. "Only characters with changes" lists just those (and unsaved ones).
    void Fill()
    {
        var places = Places;
        var layer = TextLayerFiles();
        var chars = new List<TreeCharacter>();
        foreach (var s in _session.All)
        {
            bool dirty = _session.IsDirty(s);
            // the one shown is always listed (by name too: a read of the schedules again makes new objects)
            bool shown = s == _current || _current != null && s.Name == _current.Name;
            if (!((_variants.Checked || !s.InPack) && (_flat.Checked || s.HasClock || s.InPack && _variants.Checked) || shown || dirty)) continue;
            // the cheap facts only (no place lines read): the list is filled on every change
            var day = NpcDay.Of(s, places, unsaved: dirty, textLayerLines: layer.GetValueOrDefault(DialogueStore.CharacterFile(s.Character)));
            if (_changedOnly.Checked && !day.Changed && !shown) continue;
            var o = OverrideOf(s.Character);
            string? note = null, tip = o != null ? "In the game: " + o.Describe() : null;
            if (day.Badges.Length > 0) { note = day.Badges; tip = tip == null ? day.BadgeTip : tip + "\n" + day.BadgeTip; }
            var slots = SlotsOf(s);
            if (slots.Count == 0) { chars.Add(new TreeCharacter(s.Name, s.Character, s, s.StepCount, dirty, s.InPack, note, tip)); continue; }
            // one row per location (owner's request): "Young Malon — Hyrule Castle", grouped under the character
            for (int i = 0; i < slots.Count; i++)
            {
                var sl = slots[i];
                string slotTip = $"{sl.Title}: " + (sl.Everywhere ? "what no single location can claim (tables no placement's flag gates, lines no table starts)"
                    : $"its day and lines at {sl.Location} ({sl.Placements.Count} placement{(sl.Placements.Count == 1 ? "" : "s")})");
                chars.Add(new TreeCharacter(s.Name, s.Character, new SlotTag(s, sl), s.Tables.Where(t => sl.Tables.Contains(t.Index)).Sum(t => t.Entries.Count), dirty, false, note,
                    tip == null ? slotTip : slotTip + "\n" + tip, Slot: sl.Location, SlotOrder: i));
            }
        }
        _list.SetCharacters(chars, _placements, _homes);
        UpdateHeader();
        if (_current != null) _list.SelectedTag = ListTag();   // also opens its region once the places are in
    }

    /// Shows the first of these schedule names that exists, loading the schedules first if needed; false when none
    /// does.
    public async Task<bool> ShowCharacter(params string[] names)
    {
        await LoadAll();
        var all = _session.All;
        foreach (var name in names)
            if (all.FirstOrDefault(x => !x.InPack && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } s) { Select(s); return true; }
        // no exact name: a schedule named with the words of one of the names only (Npc_Hylia_Malon_Child for the
        // model Npc_Hylia_WC_Malon_Child), the one sharing the most words
        foreach (var name in names)
        {
            var words = name.Split('_').ToHashSet(StringComparer.OrdinalIgnoreCase);
            var best = all.Where(x => !x.InPack)
                .Select(x => (S: x, W: x.Name.Split('_')))
                .Where(x => x.W.Length >= 3 && x.W.All(words.Contains))
                .OrderByDescending(x => x.W.Length).FirstOrDefault();
            if (best.S != null) { Select(best.S); return true; }
        }
        return false;
    }

    /// Fills a name list with what the character's steps can name: its sequences, and only for a character
    /// without a sequence file its clip names, under a heading that says they are a guess.
    void FillNames(ComboBox box, CharacterSchedule s)
    {
        var names = Facts(s.Character)?.NamesForSteps(_session.All) ?? new StepNames(s.Tables.SelectMany(t => t.Entries).Select(e => e.Animation).Where(a => a != "(default)").Distinct().OrderBy(a => a, StringComparer.Ordinal).ToList(), [], null);
        box.BeginUpdate();
        box.Items.Clear();
        box.Items.AddRange(names.Sequences.Cast<object>().ToArray());
        if (names.Guessed.Count > 0) { box.Items.Add(GuessedHeader); box.Items.AddRange(names.Guessed.Cast<object>().ToArray()); }
        box.EndUpdate();
    }

    /// The tag the list knows the shown character (and slot) by.
    object? ListTag()
    {
        if (_current == null) return null;
        if (_slot != null) return new SlotTag(_current, _slot);
        return _current;   // a character with slots shown whole (from a search, Go to): no one row stands for it
    }

    /// Shows a character at one of its locations (null: the whole character).
    internal void Select(CharacterSchedule? s, LocationSlot? slot)
    {
        bool same = ReferenceEquals(s, _current);
        _slot = slot;
        if (same) { ApplySlot(); _list.SelectedTag = ListTag(); UpdateHeader(); NavPartsChanged?.Invoke(); return; }
        Select(s);
    }

    /// What a slot narrows: the timeline's rows to its tables, the Lines page to its conversations, the header's name.
    void ApplySlot()
    {
        _slots = _current == null ? [] : SlotsOf(_current);
        if (_slot != null && _slots.All(x => x.Key != _slot.Key)) _slot = null;
        var slot = _slot;
        var cur = _current;
        _timeline.TableFilter = slot == null || cur == null ? null : (s, t) => s != cur || slot.Tables.Contains(t.Index);
        var slots = _slots;
        _dialogue.Slot = slot == null || cur == null ? null : new DialoguePanel.SlotLines(c =>
        {
            var share = LocationSlots.Share(slots, cur.Name, c.Triggers.Select(t => (t.Schedule, t.Table)));
            return share.Slots.Any(x => x.Key == slot.Key) ? (true, share.SharedNote(slot)) : (false, null);
        }, slot.Everywhere);
    }

    void Select(CharacterSchedule? s)
    {
        // another character: the typing runs end (a place line typed for the one shown until now is in the session
        // already, with every keystroke: E1)
        if (!ReferenceEquals(s, _current)) { _session.Pending.Seal(); if (_slot != null && _slot.Actor != s?.Character) _slot = null; }
        _current = s;
        ApplySlot();
        _timeline.Schedule = _current;
        _portrait.Show(_current?.Character, _current?.Name);
        UpdateHeader();
        FitTimeline();
        // one the switches leave out (no day cycle, a quest step's own day): listed while it is shown
        if (_current != null && !_list.Entries.Any(e => ReferenceEquals(e.Tag, _current) || e.Tag is SlotTag st && st.Schedule == _current)) Fill();
        if (_current != null) _list.SelectedTag = ListTag();   // also opens its region once the places are in
        _anim.Items.Clear(); _newAnim.Items.Clear();
        if (_current != null) { FillNames(_anim, _current); FillNames(_newAnim, _current); }
        _report.Text = "";
        ShowNode();
        RefreshText();
        PinChanged();
        _dialogue.ShowCharacter(_current?.Character, _current == null ? [] : Day(_current)!.EventNames);
        // the inspector lists the selected row's lines: the conversations are read once, in the background
        if (_current != null && IsHandleCreated) _dialogue.EnsureLoaded();
        if (_pages[3].Visible) _tags.ShowCharacter(_current?.Character);
        if (_pages[4].Visible) _where.ShowCharacter(_current);
        CharacterShownInSheet();
        FillImported();
        UpdateButtons();
        NavPartsChanged?.Invoke();
        if (_session.ModChanged) _ = FollowMod();
    }

    /// A newer answer about a character's animations arrived (read in the background): the lists, the node and the
    /// labels show it.
    void AnimationsArrived(string character)
    {
        if (IsDisposed) return;
        _timeline.Invalidate();
        if (_current?.Character != character && _timeline.Pinned?.Character != character) return;
        if (_current?.Character == character)
        {
            string a = _anim.Text, n = _newAnim.Text;
            FillNames(_anim, _current); FillNames(_newAnim, _current);
            _anim.Text = a; _newAnim.Text = n;
            FillImported();
        }
        ShowNode();
        RefreshText();
    }


    /// The timeline is as tall as its layers, up to half the view (unless the divider was dragged).
    void FitTimeline()
    {
        _timeline.Relayout();
        if (_userSized) return;
        int room = Math.Max(160, (Height - 120) / 2);
        _timelineRow.Height = Math.Clamp(_timeline.PreferredHeight, 132, room);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); if (IsHandleCreated) FitTimeline(); }

    // ------------------------------------------------------------------ the selected node


    /// The inspector's lines: the selected step's row (nothing selected: the character's Default row).
    void FillSays(CharacterSchedule? s, int? table)
    {
        var cards = s != null && table is { } t ? _dialogue.CardsOfRow(s.Character, s.Name, t) : [];
        _saysRow = s != null && table is { } at ? (s.Character, s.Name, at) : null;
        _cards.Show(cards, s == null ? "" : _dialogue.Loaded ? "Nothing is said on this row." : "The lines are still being read…");
        _dialogue.CardsChanged();
    }

    /// The lines the inspector lists (tests).
    internal IReadOnlyList<string> SaysLines => _saysRow is { } r ? _dialogue.LinesOfRow(r.Character, r.Schedule, r.Table).Select(l => l.Text).ToList() : [];
    (string Character, string Schedule, int Table)? _saysRow;
    internal TalkCardsView Cards => _cards;
    internal HeadPictures Heads => _heads;

    /// A line picked in the cards opens in the editor beside them.
    void EditCardLine(string reference, bool focus)
    {
        if (_current == null || _dialogue.LineOf(reference) is not { } line) return;
        if (!_dialogue.SelectReference(reference)) { _status.Text = $"{line.Label} isn't listed among {PeopleNames.Of(_current)}'s lines yet (they may still be being read)."; return; }
        _dialogue.CardsChanged();
        if (focus) _dialogue.FocusLineEditor();
    }

    /// The editor opens on what this row says: its first line, unless one of its lines is in it already.
    void OpenFirstLine()
    {
        if (_tabs.Selected != 0 || _inspectorView != InspectorView.Step || _cards.FirstShown is not { } first) return;
        if (_cards.Selected is { } open && (!_cards.Fresh || _dialogue.PickedByUser))
        {
            if (_cards.Fresh && _cards.Reveal(open)) _dialogue.CardsChanged();
            return;
        }
        _cards.Reveal(first);
        EditCardLine(first, focus: false);
    }

    /// Where the edited line stands in the cards (the editor's title and its Previous and Next line).
    DialoguePanel.CardPlace? PlaceInCards(Dialogue.DialogueLine line)
    {
        if (_inspectorView != InspectorView.Step || _cards.Selected is not { } sel || !ReferenceEquals(_dialogue.Open.Line, line) || _cards.Place is not { } p) return null;
        string file = sel[..sel.IndexOf(':')];
        return new(p.Card, p.Where, _cards.Beside(-1) != null, _cards.Beside(1) != null, file[(file.LastIndexOf('/') + 1)..]);
    }

    // ------------------------------------------------------------------ a new step on the timeline

    /// "Add a step at 15:00": asked for by a double-click, the timeline's "+" or its menu.
    internal void AskNewStep(CharacterSchedule s, int table, int minute, Point at)
    {
        if (s.InPack || s.Tables.FirstOrDefault(t => t.Index == table) is not { } t || Timeline.At(t, minute) is not { } seg) return;
        FillNames(_anim, s);
        var names = _anim.Items.Cast<object>().ToArray();
        _anim.Text = _timeline.Selected?.Entry.Animation is { } a && a != "(default)" ? a : "";
        _addStep.Ask((s.Name, table), minute, seg, names, Facts(s.Character)?.BoundClip(seg.Entry.Animation) ?? seg.Entry.Animation);
        // over the timeline's upper edge, beside the spot, inside the tab
        var p = PointToClient(_timeline.PointToScreen(at));
        _addStep.Location = new Point(Math.Clamp(p.X + 14, 4, Math.Max(4, ClientSize.Width - _addStep.Width - 4)), Math.Clamp(p.Y - _addStep.Height - 8, 4, Math.Max(4, ClientSize.Height - _addStep.Height - 4)));
    }

    void AddStep(string animation, int minutes)
    {
        var (schedule, table) = _addStep.Target;
        if (_session.Find(schedule) is not { } s) return;
        var node = StoredNode.New(animation, minutes, s.Character);
        if (_session.PlanDrop(s, table, _addStep.Start, node) is not { } plan) return;
        Show(_session.Place(plan, node), (plan.Schedule, plan.Table, plan.Start), plan.Lands);
        _timeline.Focus();
    }

    internal AddStepPanel AddStepBox => _addStep;

    /// A line picked in a "Says" list of the inspector: it opens in the line editor beside it (day sheet R5), the
    /// Day view stays. <paramref name="focus"/>: the caret goes into the editor (Enter, double-click).
    void EditSaid(ListView list, bool focus)
    {
        if (list.SelectedItems.Count == 0 || _current == null) return;
        switch (list.SelectedItems[0].Tag)
        {
            case (string file, string label):
                if (!_dialogue.SelectFileLine(file, label)) { _status.Text = $"{label} isn't listed among {PeopleNames.Of(_current)}'s lines yet (they may still be being read)."; return; }
                break;
            case (string key, int index):
                if (!_dialogue.SelectPlaceLine(key, index)) return;
                break;
            default: return;
        }
        if (focus) _dialogue.FocusLineEditor();
    }

    void ShowNode()
    {
        ShowNodeFacts();
        AfterNode();   // the step's Move, the places and rows to open, the drawer's step side (SchedulePanel.Sheet.cs)
    }

    void ShowNodeFacts()
    {
        var seg = _timeline.Selected; var s = _timeline.SelectedSchedule;
        bool has = seg != null && s != null;
        FillSays(has ? s : _current, has ? seg!.Table.Index : _current?.Tables.FirstOrDefault()?.Index);
        _anim.Enabled = _apply.Enabled = _keep.Enabled = has;
        _remove.Enabled = has && ScheduleEditor.CanMoveStart(seg!.Table, seg.Entry);
        if (!has)
        {
            _nodeTitle.Text = _current == null ? "No character chosen" : PlayheadText();
            _nodeSub.Brief = null;
            _nodeSub.Facts = (_current == null ? "Choose a character on the left." : Day()!.IdleLine).Split(Environment.NewLine).Select(l => ("", l)).ToList();
            _anim.Text = "";
            return;
        }
        var e = seg!.Entry;
        var facts = Facts(s!.Character);
        _nodeTitle.Text = $"{facts?.BoundClip(e.Animation) ?? e.Animation}   {ScheduleEntry.Clock(seg.Start)} – {ScheduleEntry.Clock(seg.End)}";
        var waited = _session.Dependencies?.On(s.Character, e.ActionHash).Select(d => d.Waiter).Distinct().ToList() ?? [];
        // one line under the title; every fact is in its tooltip
        string where = StepPlace() is { } at ? at.Where : Day(s)!.PlaceSentence ?? "";
        _nodeSub.Brief = string.Join(" · ", new[] { NodeBin.Length(seg.Minutes), where, waited.Count > 0 ? $"{string.Join(", ", waited.Select(PeopleNames.Name))} wait{(waited.Count == 1 ? "s" : "")} here" : "" }.Where(x => x.Length > 0));
        _nodeSub.Facts = Day(s)!.StepFacts(seg, NodeBin.Length(seg.Minutes), facts?.PlaysText(e.Animation) ?? "", waited.Select(PeopleNames.Name).ToList());
        if (s != _current) FillNames(_anim, s);
        else if (_anim.Items.Count == 0 && _current != null) FillNames(_anim, _current);
        _anim.Text = e.Animation == "(default)" ? "" : e.Animation;
    }

    // what it does at the playhead needs the schedule only (no places): cheap while the ruler is dragged
    string PlayheadText() => _current == null ? "" : NpcDay.Of(_current, null).At(_timeline.PlayheadMinute);

    void PlayheadMoved()
    {
        if (_timeline.Selected == null) _nodeTitle.Text = PlayheadText();
        FillMap();
        UpdateButtons();
    }

    void RefreshText()
    {
        if (!_pages[2].Visible) return;
        var shown = new[] { _current, _timeline.Pinned }.OfType<CharacterSchedule>().Distinct();
        _details.Text = string.Join("\r\n", shown.Select(s => ScheduleCli.Describe(s, _session.Dependencies, Facts(s.Character)).Replace("\r", "").Replace("\n", "\r\n")));
    }

    // ------------------------------------------------------------------ edits

    /// Shows what an edit did and selects the step at <paramref name="reselect"/> (schedule, table, minute);
    /// the selection otherwise stays on the step at the same time. <paramref name="flash"/>: the stretch to light up.
    bool Show(EditOutcome o, (string Schedule, int Table, int Minute)? reselect = null, (int Start, int End)? flash = null)
    {
        var r = o.Result;
        var keep = reselect ?? (_timeline.SelectedKey is { } k ? (k.Schedule, k.Table, k.Start) : null);
        var lines = new List<(string, string)>();
        lines.AddRange(r.Errors.Select(x => ("✖ ", x)));
        lines.AddRange(r.Done.Select(x => ("✔ ", x)));
        lines.AddRange(r.Warnings.Select(x => ("⚠ ", x)));
        lines.AddRange(r.Notes.Distinct().Select(x => ("• ", x)));
        Report(lines, !r.Ok ? Theme.Bad : r.Warnings.Count > 0 ? Theme.Warn : Theme.Text);
        if (!r.Ok) { _status.Text = r.Errors[0]; _tabs.Selected = 0; _timeline.Relayout(); ShowNode(); return false; }
        if (r.Warnings.Count > 0) _tabs.Selected = 0;
        // the session announced the edit (SessionChanged): only the step to select is this edit's own
        if (reselect is { } rk && _session.Find(rk.Schedule) is { } ks && (ks == _current || ks == _timeline.Pinned)) { _timeline.Reselect(ks, rk.Table, rk.Minute); ShowNode(); }
        if (flash is { } f && keep is { } at && _session.Find(at.Schedule) is { } fs) _timeline.Flash(fs, at.Table, f.Start, f.End);
        _status.Text = r.Done.FirstOrDefault() is { } d ? d + (r.Warnings.Count > 0 ? $"   ({r.Warnings.Count} warning{(r.Warnings.Count == 1 ? "" : "s")}, see Day)" : "") : o.Label;
        return true;
    }

    void Report(List<(string Mark, string Text)> lines, Color color)
    {
        _report.Text = string.Join("\r\n", lines.Select(l => l.Mark + l.Text));
        _report.ForeColor = color;
    }

    /// The session changed (an edit here or on the Where page, an undo or redo, a write, a read): the character
    /// list, the node, the text view and the buttons show it. The timeline (<see cref="TimelineView.Follow"/>) and
    /// the Where page follow the session on their own.
    void SessionChanged(SessionChange c)
    {
        if (IsDisposed || Disposing) return;
        // one more keystroke of a place line (D4): its run's first keystroke showed everything this changes
        if (c.Typing) { UpdateButtons(); return; }
        Fill();   // unsaved marks; on a load or mod change also which characters there are
        // the placement index has the staged scenes on top already (no scan): the place sections follow at once
        if (c.Touches(SessionParts.Talks | SessionParts.Scenes)) _dialogue.RefreshPlaces();
        _timeline.Invalidate();   // E8: always (it read as if it were part of the condition above)
        // a read or another mod: the index reads that mod's files, once, in the background
        if (c.Why is ChangeReason.Load or ChangeReason.ModChange || c.Touches(SessionParts.Mod)) ScanPlacements();
        FitTimeline();
        ShowNode();
        RefreshText();
        FillInspectorViews();
        UpdateButtons();
    }

    /// An edit on the Where page was made (or refused): its own page shows what it did, the session announced the
    /// change to everything else; the status line says it.
    void PlacesReported(EditOutcome o)
    {
        if (!o.Ok) { _status.Text = o.Result.Errors.FirstOrDefault() ?? o.Label; return; }
        _status.Text = o.Label + (o.Result.Warnings.Count > 0 ? $"   ({o.Result.Warnings.Count} warning{(o.Result.Warnings.Count == 1 ? "" : "s")}, see Places)" : "") + ". Nothing is written until you save it to the mod.";
    }

    /// The schedule edits (schedules, scenes, place lines) Save writes into the working mod; an imported
    /// animation's binding goes into its clip's own mod and needs no working mod.
    int ModEdits => _session.UnsavedCount - _session.Pending.WaitingBindings;

    /// "Save to <mod>" (something goes into a mod: the working mod's name, or the imported clip's when only a binding
    /// waits), "Save text" (only text, into the text layer), "Save" (nothing to save).
    internal static string SaveLabel(int modEdits, int bindings, int text, ModTarget? working, string? clipMod) =>
        modEdits > 0 ? (working == null ? "Save to…" : $"Save to {WorkingModWrite.Short(working.Name)}")
        : bindings > 0 ? $"Save to {WorkingModWrite.Short(clipMod ?? "the clip's mod")}"
        : text > 0 ? "Save text" : "Save";

    void UpdateButtons()
    {
        var pending = _session.Pending;
        NoteEntrySlots();
        _undo.Enabled = pending.CanUndo; _redo.Enabled = pending.CanRedo;
        _tips.SetToolTip(_undo, pending.NextUndo is { } u ? $"Undo: {u.Description}  (Ctrl+Z)" : "Nothing to undo");
        _tips.SetToolTip(_redo, pending.NextRedo is { } rd ? $"Redo: {rd.Description}  (Ctrl+Y)" : "Nothing to redo");
        var entries = pending.Entries;
        int mod = ModEdits, bindings = pending.WaitingBindings, text = entries.Count(e => e.Target == PendingTarget.TextLayer);
        _write.Enabled = entries.Count > 0;
        var into = ModTargetNow();
        string? clipMod = entries.FirstOrDefault(e => e.Kind == PendingKind.AnimationBinding)?.IntoMod;
        _write.Text = SaveLabel(mod, bindings, text, into, clipMod);
        string what = entries.Count == 0 ? "Nothing is waiting to be saved."
            : "Save writes:\n" + string.Join("\n", entries.Take(8).Select(e => "• " + e.Description + (e.Target == PendingTarget.TextLayer ? "  (text layer)" : ""))) + (entries.Count > 8 ? $"\n… and {entries.Count - 8} more" : "");
        _tips.SetToolTip(_write, what + "\n" + (mod > 0 && into == null ? "No mod is chosen yet (Into: at the top): the save asks which one.\n" : "") + WriteTargets(into)
            + "\n" + (into == null ? "Schedules are read from the game. Choose a mod to work on before writing them." : $"Schedules are read through and written to this mod.\n{into.Root}"));
        _pendingBtn.Text = $"● {entries.Count} pending ▾";
        _tools.Show(_pendingBtn, entries.Count > 0 || _rail.Visible);
        if (_rail.Visible) _rail.Refresh();
        _tips.SetToolTip(_pendingBtn, what);
        _moveBtn.Enabled = _current != null;
        _searchPage.PendingChanged();
        // the Lines page's Save mirrors this one (one Save for the tab): it reads the words just set
        _dialogue.OthersChanged();
        _swap.Enabled = _pin.Enabled = _current != null;
        _placeHere.Enabled = _bin.Selected != null && _current != null;
        _placeHere.Text = _bin.Selected != null && TargetTable() != null ? $"Play at {ScheduleEntry.Clock(_timeline.PlayheadMinute)}" : "Play at playhead";
    }

    /// A node was dropped: the plan the timeline showed is carried out as it is.
    void Dropped(NodeDrop d) => Show(_session.Place(d.Plan, d.Drag.Node, d.Drag.From), (d.Plan.Schedule, d.Plan.Table, d.Plan.Start), d.Plan.Lands);

    void ChangeAnimation()
    {
        if (_timeline.SelectedKey is not { } key || _timeline.Selected is not { } seg) return;
        string anim = _anim.Text.Trim();
        if (anim.Length == 0 || anim == GuessedHeader) { Report([("✖ ", "Type or pick the animation to play.")], Theme.Bad); return; }
        if (anim == seg.Entry.Animation) return;
        Show(_session.ChangeAnimation(key, anim));
    }

    internal void RemoveSelected()
    {
        if (_timeline.SelectedKey is not { } key) return;
        int before = ((key.Start - 1) % Timeline.Day + Timeline.Day) % Timeline.Day;
        Show(_session.Remove(key), (key.Schedule, key.Table, before));
    }

    /// The table a keyboard placement goes to: the selected node's, else the first layer.
    (CharacterSchedule S, int Table)? TargetTable()
    {
        if (_timeline.SelectedKey is { } k && _timeline.SelectedSchedule is { } s && s.Tables.Any(t => t.Index == k.Table)) return (s, k.Table);
        return _current?.Tables.FirstOrDefault() is { } t0 ? (_current, t0.Index) : null;
    }

    internal void PlaceAtPlayhead()
    {
        if (_bin.Selected is not { } node || TargetTable() is not { } target) return;
        int minute = _timeline.PlayheadMinute;
        if (_session.PlanDrop(target.S, target.Table, minute, node) is not { } plan) return;
        _timeline.Reveal(minute);
        Show(_session.Place(plan, node), (plan.Schedule, plan.Table, plan.Start));
    }

    void BinSelection()
    {
        var n = _bin.Selected;
        _settingLength = true;
        _length.Enabled = _binRemove.Enabled = n != null;
        if (n != null) _length.Value = Math.Clamp(n.Minutes, 1, 1440);
        _settingLength = false;
        UpdateButtons();
    }

    void NewNode(string animation, Control from)
    {
        string anim = animation.Trim();
        if (anim.Length == 0 || anim == NoImports || anim == GuessedHeader) { _status.Text = "Type or pick an animation for the new node first."; from.Focus(); return; }
        // an imported clip: a step names a sequence, so the node is made from a sequence that plays the clip
        if (from == _importedAnim && _importedAnim.SelectedItem is ImportedClip { SequencesKnown: true } clip)
        {
            if (clip.Bound == null && clip.Players.Count > 0)
            {
                string seq = clip.Players[0];
                _bin.Add(StoredNode.New(seq, 30, _current?.Character ?? ""));
                _status.Text = $"New node {seq} (30 min) is in storage: {seq} is the sequence that plays the imported clip {clip.Name}" +
                               (clip.Players.Count > 1 ? $" (so do {string.Join(", ", clip.Players.Skip(1).Take(3))}{(clip.Players.Count > 4 ? ", …" : "")})." : ".");
                return;
            }
            // no sequence plays it: it is given a spare sequence of the character (nothing existing is replaced)
            _ = BindImported(clip, _current?.Character ?? "");
            return;
        }
        var node = StoredNode.New(anim, 30, _current?.Character ?? "");
        if (_current != null && Facts(_current.Character)?.BoundClip(anim) is { } label) node.Label = label;
        _bin.Add(node);
        _status.Text = $"New node {anim} (30 min) is in storage. Drag it onto the timeline, or press \"Play at playhead\".";
    }

    /// The Imported list: the clip's name, then (muted) which sequences play it, or that none does.
    void DrawImported(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool sel = (e.State & DrawItemState.Selected) != 0, edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
        using (var b = new SolidBrush(sel && !edit ? Theme.SurfaceAlt : Theme.Surface)) e.Graphics.FillRectangle(b, e.Bounds);
        object item = _importedAnim.Items[e.Index];
        string name = item.ToString() ?? "", suffix = item is ImportedClip c ? c.Suffix : "";
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        // a clip no sequence plays is marked by its colour too: the closed box has no room for the words
        Color fore = !_importedAnim.Enabled ? Theme.Muted : item is ImportedClip { SequencesKnown: true, Players.Count: 0, Bound: null } ? Theme.Warn : Theme.Text;
        int w = Math.Min(TextRenderer.MeasureText(e.Graphics, name, e.Font ?? Font, Size.Empty, TextFormatFlags.NoPrefix).Width, e.Bounds.Width - 4);
        TextRenderer.DrawText(e.Graphics, name, e.Font ?? Font, new Rectangle(e.Bounds.X + 2, e.Bounds.Y, w, e.Bounds.Height), fore, flags);
        if (suffix.Length > 0 && e.Bounds.Width - w - 12 > 20)
            TextRenderer.DrawText(e.Graphics, suffix, e.Font ?? Font, new Rectangle(e.Bounds.X + w + 10, e.Bounds.Y, e.Bounds.Width - w - 12, e.Bounds.Height),
                item is ImportedClip { Players.Count: 0, Bound: null } ? Theme.Warn : Theme.Muted, flags);
    }

    /// Fills the Imported list from what is known about the shown character (read in the background by
    /// <see cref="CharacterAnimations"/>; a newer answer fills it again). Nothing is read here.
    void FillImported()
    {
        _importAnim.Enabled = _importDay.Enabled = _importIdle.Enabled = _current != null;
        var facts = _current == null ? null : Facts(_current.Character);
        var clips = facts?.Imported ?? [];
        object? was = _importedAnim.SelectedItem;
        _importedAnim.BeginUpdate();
        _importedAnim.Items.Clear();
        if (_current == null || facts == null) { _importedAnim.EndUpdate(); _importedAnim.Enabled = _newImported.Enabled = false; return; }
        if (clips.Count == 0) _importedAnim.Items.Add(NoImports); else _importedAnim.Items.AddRange(clips.Cast<object>().ToArray());
        _importedAnim.SelectedIndex = Math.Max(0, was is ImportedClip w ? clips.ToList().FindIndex(c => c.Name == w.Name) : 0);
        _importedAnim.EndUpdate();
        _importedAnim.Enabled = _newImported.Enabled = clips.Count > 0;
        // wide enough to read the "played by …" part when the list is open
        _importedAnim.DropDownWidth = Math.Clamp(clips.Select(c => TextRenderer.MeasureText(c.Name + "    " + c.Suffix, _importedAnim.Font).Width + 24).DefaultIfEmpty(0).Max(), _importedAnim.Width, 560);
        _clearImports.Enabled = true;
    }

    /// What follows an await must run on this thread. Under Application.Run that is given; a panel driven offscreen
    /// (screenshots, tests pumping DoEvents) loses the Windows Forms context after its first pump.
    static void KeepOnUiThread()
    {
        if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext) SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
    }

    // test hooks
    internal IReadOnlyList<string> ImportedClips => _importedAnim.Items.OfType<ImportedClip>().Select(c => c.Name).ToList();
    internal IReadOnlyList<string> OfferedNames => _newAnim.Items.Cast<object>().Select(o => o.ToString()!).ToList();
    internal string StatusText => _status.Text;
    internal IReadOnlyList<StoredNode> StoredNodes => _store.Nodes;
    internal string ReportText => _report.Text;
    /// What pressing New node does for an imported clip no sequence plays: bind it and store its node.
    internal Task<StoredNode?> NewImportedNode(string clip) =>
        _importedAnim.Items.OfType<ImportedClip>().FirstOrDefault(c => c.Name == clip) is { } c && _current != null ? BindImported(c, _current.Character) : Task.FromResult<StoredNode?>(null);

    /// Gives an imported clip no sequence plays a spare sequence of the character (see SequenceSlots) and puts a
    /// node for it in storage. The node names the spare sequence and is labelled with the clip. The slot is chosen
    /// now (read only); the binding and the copy of the clip it plays are a pending change (owner's decision): Save
    /// writes them into the clip's own mod with the other edits, undo takes the binding and its node away, and
    /// closing with it pending asks as for every other edit. A clip bound already (its copy still there) is reused:
    /// nothing waits then.
    async Task<StoredNode?> BindImported(ImportedClip clip, string who)
    {
        if (clip.ModRoot.Length == 0 || who.Length == 0) return null;
        KeepOnUiThread();
        _status.Text = $"Finding a spare sequence for {clip.Name}…";
        var all = _session.All;
        var taken = (Facts(who)?.Bindings ?? []).Where(b => !b.ModRoot.Equals(clip.ModRoot, StringComparison.OrdinalIgnoreCase)).Select(b => b.Binding.Sequence)
            .Concat(_session.Pending.PlannedSequences(who)).ToHashSet(StringComparer.Ordinal);
        SequenceSlots.BindPlan plan;
        try { plan = await Task.Run(() => SequenceSlots.Plan(_studio, who, clip.Name, clip.ModRoot, clip.Archive, all, taken)); }
        catch (Exception e)
        {
            _status.Text = $"{clip.Name} can't be played from a schedule yet: {e.Message} The other way is to import it with \"Replace the clip\" onto a clip one of the sequences plays.";
            _log(_status.Text);
            return null;
        }
        if (IsDisposed) return null;
        var node = StoredNode.New(plan.Sequence, 30, who);
        node.Label = clip.Name;
        _bin.Add(node);
        if (plan.Reused)
        {
            _status.Text = $"New node {clip.Name} is in storage. It plays through the unused sequence {plan.Sequence}, as before; nothing {who} already does was changed.";
            try { await _anims.Get(who, ModRoot); } catch { }
            _timeline.Invalidate();
            return node;
        }
        var into = new ModTarget(clip.Mod, Path.GetFullPath(clip.ModRoot));
        _session.Pending.AddBinding(new PendingBinding
        {
            Character = who, Clip = clip.Name, Sequence = plan.Sequence, ModName = into.Name, ModRoot = into.Root,
            Write = () => WriteBinding(plan, clip.Mod, who),
            Undone = () => { if (_store.Nodes.Contains(node)) { if (_bin.Selected == node) _bin.Select(null); _store.Remove(node); _bin.Invalidate(); } },
            Redone = () => { if (!_store.Nodes.Contains(node)) _bin.Add(node); },
        });
        _status.Text = $"New node {clip.Name} is in storage. It will play through the unused sequence {plan.Sequence}; nothing {who} already does is changed. " +
                       $"\"{WorkingModWrite.Short(clip.Mod)}\" gets the binding and the animation it plays when you save (it waits with the other edits; Ctrl+Z takes it back).";
        _timeline.Invalidate();
        return node;
    }

    /// Writes a planned binding (on Save, inside its write session): null when it did, else why not.
    string? WriteBinding(SequenceSlots.BindPlan plan, string modName, string who)
    {
        var r = SequenceSlots.Apply(_studio, plan);
        _anims.Invalidate(who);   // the binding file changed (ModWrites announced the set)
        string set = Path.GetFileName(r.Binding.Archive).Split('.')[0];
        if (!r.Reused) _log($"{plan.Clip} plays through {who}'s unused sequence {r.Binding.Sequence}: a copy named {r.Binding.SlotClip} was added to {set} in \"{modName}\"" + (r.Backup != null ? $" (previous copy backed up to {r.Backup})" : "") + (r.Slot != null ? $". Chosen because: {r.Slot.Why}." : "."));
        _ = RefreshFacts(who);
        return null;
    }

    async Task RefreshFacts(string who)
    {
        // the answer that knows the binding, so the timeline labels it
        try { await _anims.Get(who, ModRoot); } catch { }
        if (!IsDisposed) _timeline.Invalidate();
    }

    /// Removes imported animations from the mods: the shown character's, or every character's. Asks first (the same
    /// question as the Characters tab); bindings to spare sequences go with their clips, and nodes that still name
    /// such a sequence are pointed out, not removed.
    internal async Task ClearImports(bool everyone, Func<string, bool>? confirm = null)
    {
        if (_clearing) return;
        KeepOnUiThread();
        string? who = _current?.Character;
        string whose = "every character";
        IReadOnlyList<string>? only = null;
        _clearing = true;
        try
        {
            if (!everyone)
            {
                if (who == null) { _status.Text = "Choose a character first: its imported animations are the ones cleared."; return; }
                whose = who;
                only = await Task.Run(() => CharacterAnimations.SetsOf(_studio, who));
                if (only.Count == 0) { _status.Text = $"{who} has no animation set of its own, so nothing was imported for it."; return; }
            }
            var mods = ImportMods().Select(m => (m.Name, m.Root)).ToList();
            List<Import.Anim.ImportedSet> found;
            try { found = await Task.Run(() => Import.Anim.AnimImports.Find(_studio, mods, only)); }
            catch (Exception e) { _status.Text = "Couldn't look for imported animations: " + e.Message; return; }
            if (found.Count == 0) { _status.Text = $"No imported animations for {whose} in your mods."; return; }
            confirm ??= text => MessageBox.Show(this, text, "Clear imported animations", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;
            if (!confirm(Import.Anim.AnimImports.ClearPrompt(whose, found))) return;

            // the sets and the spare-sequence bindings whose clips went with those files, in one write session that
            // covers every mod they are in (review 3): installs and the install check wait for it
            var (cleared, failed, dropped) = await WorkingModWrite.InSessionAsync(_studio, null, "clearing the imported animations", async _ =>
            {
                var c = Import.Anim.AnimImports.Clear(_studio, found, out var f);
                var roots = c.Select(x => x.Set.ModRoot).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var d = await Task.Run(() => roots.SelectMany(r => SequenceSlots.Prune(_studio, r)).ToList());
                return (c, f, d);
            });
            foreach (var c in cleared) _log($"Cleared {c.Set.Describe()} (backup: {c.Backup})");
            foreach (var (set, why) in failed) _log($"Couldn't clear {set.Mod}'s {Path.GetFileName(set.RomfsPath)}: {why}");
            _anims.Invalidate();
            var lines = new List<(string, string)>();
            bool touched = false;
            foreach (var d in dropped)
            {
                // nodes that still name the now-empty sequence are kept and marked
                var stored = _store.Nodes.Where(n => n.Animation == d.Sequence && n.Label == d.Clip).ToList();
                foreach (var n in stored) { n.Label = d.Clip + " (import cleared)"; touched = true; }
                var steps = _session.All.Where(s => s.Character == d.Character).SelectMany(s => s.Tables.SelectMany(t => Timeline.Segments(t).Where(g => g.Entry.ArrivalAS == d.Sequence || g.Entry.WaitArrivalAS == d.Sequence)
                    .Select(g => $"{s.Name} [{t.Label}] {ScheduleEntry.Clock(g.Start)}"))).Distinct().ToList();
                if (stored.Count + steps.Count == 0) continue;
                lines.Add(("⚠ ", $"{d.Clip} is gone, so {d.Character}'s sequence {d.Sequence} plays nothing again." +
                    (stored.Count > 0 ? $" {stored.Count} stored node{(stored.Count == 1 ? "" : "s")} still name{(stored.Count == 1 ? "s" : "")} it (marked \"import cleared\"; delete or keep)." : "") +
                    (steps.Count > 0 ? $" Steps that still name it: {string.Join(", ", steps.Take(6))}{(steps.Count > 6 ? $" (+{steps.Count - 6} more)" : "")} — change what they play, or import the animation again." : "")));
            }
            if (touched) { _store.Touch(); _bin.Invalidate(); }
            if (lines.Count > 0) { Report(lines, Theme.Warn); _tabs.Selected = 0; }
            _status.Text = cleared.Count == 0 ? "Nothing was cleared." + (failed.Count > 0 ? $" {failed[0].Set.Mod}'s {Path.GetFileName(failed[0].Set.RomfsPath)}: {failed[0].Why}" : "")
                : $"Cleared the imported animations of {whose}: {cleared.Count} set{(cleared.Count == 1 ? "" : "s")} back to the game's" +
                  (dropped.Count > 0 ? $", {dropped.Count} spare-sequence binding{(dropped.Count == 1 ? "" : "s")} removed" : "") + ". Install (Ctrl+I) so the game drops them too." +
                  (lines.Count > 0 ? "   (see Day)" : "");
            if (who != null) try { await _anims.Get(who, ModRoot); } catch { }
            _timeline.Invalidate();
            ShowNode();
            FillImported();
        }
        finally { _clearing = false; }
    }

    /// Opens the animation import window on this character; when it closes, the lists pick up what was imported.
    void ImportAnimation()
    {
        if (_current is not { } s) return;
        string who = s.Character;
        string? model = Facts(who)?.ModelPath;
        var form = new AnimImportForm(_studio, _modRoot, _log, model);
        // characters share models: the node is for the one shown
        form.Keep = moves => KeepImported([.. moves.Select(m => m.Actors.Contains(who) ? m with { Actors = [who] } : m)]);
        // afterwards the storage drawer opens: the Imported list there turns what was imported into a node to drop
        form.FormClosed += (_, _) => { if (!IsDisposed) { _anims.Invalidate(who); SetStorage(true); } _ = Facts(who); };
        form.Show(FindForm());
    }

    /// Puts imported animations into storage as nodes ready to drop (an import from any tab ends here); how many were made.
    internal async Task<int> KeepImported(IReadOnlyList<ImportedMove> moves)
    {
        KeepOnUiThread();
        int made = 0;
        try
        {
            var all = _session.Loaded ? _session.All : await Task.Run(() => ScheduleReader.ReadAll(_studio));
            foreach (var m in moves)
            {
                IReadOnlySet<string> Taken(string who) => (Facts(who)?.Bindings ?? []).Where(b => !b.ModRoot.Equals(m.Mod.Root, StringComparison.OrdinalIgnoreCase)).Select(b => b.Binding.Sequence)
                    .Concat(_session.Pending.PlannedSequences(who)).ToHashSet(StringComparer.Ordinal);
                var taken = m.Actors.Where(a => all.Any(s => s.Character == a)).Take(1).ToDictionary(a => a, Taken);
                var node = await WorkingModWrite.InSessionAsync(_studio, m.Mod, "keeping the imported animation in storage", _ => Task.Run(() => ImportNodes.Make(_studio, m, all, a => taken[a])));
                if (node == null || IsDisposed) continue;
                made++;
                // imported again: the node made the first time is it
                if (!_store.Nodes.Any(n => n.Character == node.Character && n.Animation == node.Animation && n.Label == node.Label)) _bin.Add(node);
                _anims.Invalidate(node.Character);
                _ = RefreshFacts(node.Character);
            }
        }
        catch (Exception e) { _log("The imported animation couldn't be put into the Schedules tab's storage: " + e.Message); }
        return made;
    }

    void KeepSelected()
    {
        if (_timeline.SelectedKey is not { } key || _timeline.Lift(key) is not { } lifted) return;
        _bin.Add(lifted.Node);
        _status.Text = $"Kept {lifted.Node.Label ?? lifted.Node.Animation} in storage.";
    }

    /// Right-click on the timeline: the buttons' actions on the node under the pointer (it is selected first).
    void ShowMenu(Point at)
    {
        var menu = new ContextMenuStrip();
        bool has = _timeline.Selected != null;
        menu.Items.Add("Keep a copy in storage", null, (_, _) => KeepSelected()).Enabled = has;
        menu.Items.Add("Change animation…", null, (_, _) => ChangeWhatItPlays()).Enabled = has;
        if (_timeline.SelectedSchedule is { InPack: false } on && _timeline.Selected is { } step)
        {
            int minute = _timeline.MinuteAt(at);
            menu.Items.Add($"Add a step at {ScheduleEntry.Clock(minute)}…", null, (_, _) => AskNewStep(on, step.Table.Index, minute, at));
            menu.Items.Add("Show this row", null, (_, _) => ShowRowView(on, step.Table.Index));
        }
        menu.Items.Add("Move…", null, (_, _) => OpenDrawer(MoveSide.Step)).Enabled = has;
        menu.Items.Add("Remove piece", null, (_, _) => RemoveSelected()).Enabled = _remove.Enabled;
        menu.Items.Add(new ToolStripSeparator());
        if (_bin.Selected is { } node)
            menu.Items.Add($"Play {node.Label ?? node.Animation} at {ScheduleEntry.Clock(_timeline.PlayheadMinute)} (playhead)", null, (_, _) => PlaceAtPlayhead());
        menu.Items.Add("Swap schedule…", null, (_, _) => SwapSchedule());
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_timeline, at);
    }

    // ------------------------------------------------------------------ undo, pin, swap

    /// Undoes the last change of the tab, whatever its kind (D3: a schedule or place edit, a line said at a place, a
    /// text edit, an imported animation's binding); the status line names it.
    internal void Undo()
    {
        if (_session.Pending.Undo() is not { } u) return;
        _report.Text = ""; _report.ForeColor = Theme.Text;
        _status.Text = u.Done ? $"Undone: {u.Entry.Description}." : $"\"{u.Entry.Description}\" can't be undone: {u.Refused} It left the undo list.";
        AfterHistory(u);
    }

    internal void Redo()
    {
        if (_session.Pending.Redo() is not { } u) return;
        _status.Text = u.Done ? $"Redone: {u.Entry.Description}." : $"\"{u.Entry.Description}\" can't be redone: {u.Refused} It left the redo list.";
        AfterHistory(u);
    }

    /// A text edit was undone or redone: the Talk page shows the line as it is now.
    void AfterHistory(UndoOutcome u)
    {
        if (u.Entry.Kind is PendingKind.Text or PendingKind.Several) _dialogue.TextChangedByHistory();
        UpdateButtons();
    }

    internal void TogglePin()
    {
        if (_current == null) return;
        _timeline.Pinned = _timeline.Pinned == _current ? null : _current;
        PinChanged();
        if (_timeline.Pinned != null) _status.Text = $"{PeopleNames.Of(_current)} is pinned. Choose another character: both timelines show, and nodes can be dragged between them.";
    }

    void PinChanged()
    {
        if (_timeline.SelectedKey != null && _timeline.Selected == null) { _timeline.Select(null, raise: false); ShowNode(); }
        _pin.Text = _timeline.Pinned != null && _timeline.Pinned == _current ? "Unpin" : _timeline.Pinned != null ? $"Pin {Short(_current)} instead" : "Pin below";
        FitTimeline();
        RefreshText();
        _list.Invalidate();
    }

    static string Short(CharacterSchedule? s) => s == null ? "" : PeopleNames.Of(s) is var n && n.Length > 22 ? n[..21] + "…" : PeopleNames.Of(s);

    /// "Copy game name": the shown schedule's file name on the clipboard; the status line says what was copied.
    internal string? CopyGameName()
    {
        if (_current == null) return null;
        try { Clipboard.SetText(_current.Name); _status.Text = $"Copied the game's name for {PeopleNames.Of(_current)}: {_current.Name}"; }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException) { _status.Text = "Couldn't copy to the clipboard: " + ex.Message; }
        return _current.Name;
    }

    void SwapSchedule()
    {
        if (_current == null) return;
        var a = _current;
        using var dlg = new SwapScheduleForm(a, _session.All, _timeline.Pinned != a ? _timeline.Pinned : null, _timeline.SelectedSchedule == a ? _timeline.SelectedKey?.Table : null);
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK || dlg.Other is not { } b) return;
        bool ok = dlg.Choice switch
        {
            SwapScheduleForm.Kind.Trade => Show(_session.SwapSchedules(a, b)),
            SwapScheduleForm.Kind.CopyFrom => Show(_session.CopySchedule(b, a)),
            _ => dlg.MineTable is { } mt && dlg.TheirTable is { } tt && Show(_session.SwapTables(a, mt, b, tt)),
        };
        // the other character is shown underneath, so both results are in view
        if (ok && b != a && dlg.Choice != SwapScheduleForm.Kind.CopyFrom && _timeline.Pinned != b) { _timeline.Pinned = b; PinChanged(); }
    }

    // ------------------------------------------------------------------ writing

    /// Where each kind of edit goes (S0: stated in the Save tooltips and the header's tooltip, so no tooltip has to be
    /// read twice to learn it): schedules, moves and lines at a place into the mod; text into the text layer; an
    /// imported clip's spare-sequence binding into the clip's own mod; all of them on Save.
    internal static string WriteTargets(ModTarget? into) =>
        "Where edits go: schedule edits, moves and lines at a place → " + (into == null ? "the mod you choose" : $"your working mod, {into.Name}") +
        " (on Save); text and dialogue edits → your text layer, no mod (on Save; every install puts it on top of the mods, so they are in the game from the next install);" +
        " a spare sequence for an imported animation → that animation's own mod (on Save, with the others).";

    /// The one Save of the tab: every pending change (<see cref="PendingChanges"/>). Schedule edits go straight into
    /// the working mod; with none, the Into list asks. Text and imported animations need no working mod.
    void Write(Func<string, bool>? confirm = null)
    {
        var pending = _session.Pending;
        pending.Seal();
        if (pending.Count == 0) return;
        if (ModEdits == 0) { WriteInto(ModTargetNow(), confirm); return; }
        if (ModTargetNow() is { } mod) WriteInto(mod, confirm);
        else ModPicker.Show(_write, _studio, "Save the edits into which mod?", m => WriteInto(m, confirm));
    }
    internal void ClickWrite(Func<string, bool>? confirm = null) => Write(confirm);
    internal string WriteText => _write.Text;

    /// The folder of the last write (shown by "Show written files"); null when the last write wrote nothing.
    string? _writtenFolder;
    /// "Write them anyway?" naming what each warning says (an example of what a warning could be:
    /// Malon's moved-to place had switched her race tables off, and the box didn't say so). A few per character.
    string WarningQuestion(IEnumerable<CharacterSchedule> dirty)
    {
        var sb = new System.Text.StringBuilder();
        int shown = 0, chars = 0;
        foreach (var s in dirty)
        {
            var w = _session.Warnings(s);
            if (w.Count == 0) continue;
            if (++chars > 4) { sb.AppendLine("…and other characters' (see Day)."); break; }
            sb.AppendLine($"{OotModStudio.Schedule.PeopleNames.Name(s.Character)}:");
            foreach (var line in w.Take(3)) { sb.AppendLine("  • " + Plain(line)); shown++; }
            if (w.Count > 3) sb.AppendLine($"  • and {w.Count - 3} more (see Day)");
        }
        sb.AppendLine();
        sb.Append("Write them anyway?");
        return sb.ToString();

        // "Gone: [#0 LonLonRanch_…] Lon Lon Ranch …" reads as the table that stops being used
        static string Plain(string w) => w.StartsWith("Gone: ", StringComparison.Ordinal)
            ? "No longer used: " + System.Text.RegularExpressions.Regex.Replace(w[6..], @"^\[[^\]]*\]\s*", "")
            : w;
    }

    /// Tests answer the "write them anyway?" question here (no message box may reach the desktop).
    internal Func<string, bool>? ConfirmForTests;

    /// Set by the window (DLG-B3): why a write into a mod can't start now (another write is under way: a swap's
    /// text pass reads and writes the same message archives), or null when it can. Nothing is written meanwhile; the
    /// edits stay unsaved.
    internal Func<string?>? WriteRefusal { get; set; }

    /// The last Save's report, entry by entry (tests, and what the Day report box shows).
    internal SaveReport? LastSave { get; private set; }

    /// Saves every pending change (D3, <see cref="PendingChanges.Save"/>): imported animations' bindings and the
    /// schedule edits into the mod inside one write session (installs and the install check wait for it), then the
    /// text into the text layer, also when the mod write could not run (E3). <paramref name="mod"/>: the mod the
    /// schedule edits go into (null: none chosen; only text and bindings can be saved then).
    /// <paramref name="confirm"/>: asks about edits that warned (a message box when null). Returns the mod write's
    /// report (null when none ran).
    internal WriteReport? WriteInto(ModTarget? mod, Func<string, bool>? confirm = null)
    {
        var pending = _session.Pending;
        pending.Seal();
        if (pending.Count == 0) return null;
        var dirty = _session.Dirty;
        bool warned = dirty.Any(s => _session.Warnings(s).Count > 0);
        confirm ??= ConfirmForTests ?? (text => MessageBox.Show(this, text, "Schedules", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes);
        _writtenFolder = null;   // a folder from an earlier write is not this write's
        var report = LastSave = pending.Save(mod, new TabModWrite(_studio, () => WriteRefusal?.Invoke()), new TalkTextLayer(_dialogue), () => !warned || confirm(WarningQuestion(dirty)));
        ShowSaved(report, mod);
        return report.Mod;
    }

    /// What a Save did: the log gets every file, the status line one sentence (what went where, what did not and why),
    /// the Day report box the entries when something was not written.
    void ShowSaved(SaveReport report, ModTarget? mod)
    {
        if (report.Mod is { } written)
        {
            foreach (var line in written.Lines()) _log(line);
            if (written.Writes.LastOrDefault() is { } last) _writtenFolder = last.Folder;
        }
        if (report.ModNotRun is { } notRun) _log("The schedule edits were not saved: " + notRun);
        _tools.Show(_shown, _writtenFolder != null);
        var intoMod = report.Written.Where(e => e.Entry.Target != PendingTarget.TextLayer).ToList();
        var missed = report.NotWritten.Where(e => e.Entry.Target != PendingTarget.TextLayer).ToList();
        var parts = new List<string>();
        // the refusal says what happened and what to do (MainForm.Schedule.cs); a prefix only repeated it
        if (report.ModNotRun is { } why) parts.Add(why);
        else if (intoMod.Count > 0)
        {
            string into = intoMod.Any(e => e.Entry.Target == PendingTarget.WorkingMod) && mod != null ? $"\"{mod.Name}\"" : string.Join(", ", intoMod.Select(e => e.Entry.IntoMod).OfType<string>().Distinct().Select(n => $"\"{n}\""));
            // what was written, once per thing (not per file: place lines are 20 files or so)
            var things = (report.Mod?.Written ?? []).Concat(intoMod.Where(e => e.Entry.Binding != null).Select(e => e.Entry.Description)).Distinct(StringComparer.Ordinal).ToList();
            parts.Add($"Saved {(things.Count > 0 ? string.Join(", ", things) : $"{intoMod.Count} change{(intoMod.Count == 1 ? "" : "s")}")} to {into}{(_writtenFolder != null ? $" ({_writtenFolder})" : "")}. Install it (Ctrl+I) to use it in the game.");
        }
        if (report.ModNotRun == null && missed.Count > 0) parts.Add($"{missed.Count} not saved (see Day); those are still unsaved.");
        if (report.Text is { } text) parts.Add(text.Sentence);
        _status.Text = parts.Count == 0 ? "Nothing was saved." : string.Join(" ", parts);
        // the same sentence on the Talk page (the text layer's save there may have opened its "runs off the box" row)
        if (report.Text is not { State: TextSaveState.WaitsForAnswer }) _dialogue.ShowSaved(_status.Text, warn: report.NotWritten.Any());
        if (report.NotWritten.Any() || report.Mod is { Files.Count: > 0 })
        {
            var lines = report.Entries.Select(e => (e.Written ? "✔ " : "✖ ", e.Written ? e.Entry.Description : $"{e.Entry.Description}: {e.Why}")).ToList();
            if (report.Mod is { } m) lines.AddRange(m.Lines().Select(l => (l.Contains(" was not written", StringComparison.Ordinal) ? "✖ " : "• ", l)));
            Report(lines, report.NotWritten.Any() ? Theme.Bad : Theme.Text);
            if (missed.Count > 0) _tabs.Selected = 0;
        }
        UpdateButtons();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // text boxes keep their own undo
        var focus = FindFocus(this);
        bool typing = focus is TextBoxBase { ReadOnly: false } or ComboBox;
        switch (keyData)
        {
            case Keys.Control | Keys.Z when !typing: UndoKey(); return true;
            case Keys.Control | Keys.Y or Keys.Control | Keys.Shift | Keys.Z when !typing: Redo(); return true;
            case Keys.Control | Keys.S: Write(); return true;
            case Keys.Escape when _searching: BackToCharacters(); return true;
            case Keys.Escape when _rail.Visible: SetRail(false); return true;
            // the sheet: Esc folds the Move drawer, then comes back from Lines to the day, then from a place or row view
            // to the step (or to nothing selected)
            case Keys.Escape when !typing && EscapeSheet(): return true;
            case Keys.Control | Keys.Enter when _searching: _searchPage.ReplaceAllTicked(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// Ctrl+Z (outside a text box, which keeps its own undo): the last change of the tab, whatever its kind and
    /// whichever page it was made on (owner's decision, replacing E4's page rule); the status line names it.
    /// Returns what it did: "undone", "refused" (it couldn't be, and left the list) or "nothing".
    internal string UndoKey()
    {
        if (!_session.Pending.CanUndo) return "nothing";
        string before = _status.Text;
        Undo();
        return Loc.En(_status).StartsWith("Undone", StringComparison.Ordinal) ? "undone" : _status.Text == before ? "nothing" : "refused";
    }

    static Control? FindFocus(Control c)
    {
        while (c is ContainerControl { ActiveControl: { } inner }) c = inner;
        return c.Focused ? c : c.Controls.Cast<Control>().Select(FindFocus).FirstOrDefault(x => x != null);
    }

    // ------------------------------------------------------------------ offscreen

    /// Renders the panel offscreen (screenshots for docs and tests). <paramref name="edit"/> puts an animation
    /// inside a step first; <paramref name="pin"/> shows a second character underneath.
    /// It never touches the user's files: the storage box is a throwaway file (deleted afterwards), the places
    /// cache is read but not written, imports are looked for only in <paramref name="importMod"/> (none when null),
    /// and the user's storage box can't be opened while it runs (<see cref="ScheduleFiles.KeepOut"/>).
    public static void SaveScreenshot(Studio studio, string character, string png, (string Table, string Start, int Minutes, string Anim)? edit = null, string? pin = null, Size? size = null, int tab = 0, string? importMod = null, string? bindClip = null, NodeStore? store = null, int? step = null, int? add = null)
    {
        bool keptOut = ScheduleFiles.KeepOut;
        ScheduleFiles.KeepOut = true;
        var shotStore = store ?? NodeStore.Throwaway();
        try
        {
            using var form = new Form { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Size = size ?? new Size(1500, 900) };
            var p = new SchedulePanel(studio, () => null, _ => { }, shotStore)
            {
                // imports are looked for in this one mod folder (a copy made for the picture), never in the user's library
                ModsHook = () => importMod != null ? [(Path.GetFileName(importMod.TrimEnd('\\', '/')), Path.GetFullPath(importMod))] : [],
            };
            var all = ScheduleReader.ReadAll(studio);
            try { ScheduleReader.AttachPlaces(studio, all, save: false); } catch { }
            p.SetData(all);   // before it shows: a shown panel with no schedules reads them itself
            form.Controls.Add(p);
            form.Show();
            void Pump(Func<bool> until, double seconds) { for (var end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end && !until();) { Application.DoEvents(); Thread.Sleep(15); } }
            CharacterSchedule Find(string name) => all.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"No schedule named {name}");
            if (pin != null) { p.Select(Find(pin)); p.TogglePin(); }
            var s = Find(character);
            p.Select(s);
            // what the character can play is read in the background: give it a moment to arrive
            var facts = p._anims.Get(s.Character, null);
            Pump(() => facts.IsCompleted, 20);
            Pump(() => false, 0.2);
            if (edit is { } e)
            {
                var t = s.Tables[Math.Max(0, s.Tables.FindIndex(t => t.Key == e.Table))];
                int minute = ScheduleCli.ParseClock(e.Start);
                p.Show(p._session.Insert(s, t.Index, minute, e.Minutes, e.Anim), (s.Name, t.Index, minute));
            }
            p.ShowPage(tab);
            if (tab == 3) Pump(() => p._tags.Ready.IsCompleted && p._tags.Shown.Count > 0, 30);
            if (tab == 4) Pump(() => p._where.Places != null, 60);
            if (bindClip != null && p._importedAnim.Items.OfType<ImportedClip>().FirstOrDefault(c => c.Name == bindClip) is { } imported)
            {
                // an imported clip bound to a spare sequence and played at noon
                p._importedAnim.SelectedItem = imported;
                var task = p.BindImported(imported, s.Character);
                Pump(() => task.IsCompleted, 60);
                if (task.IsCompletedSuccessfully && task.Result != null) { p._timeline.PlayheadMinute = 12 * 60; p.PlaceAtPlayhead(); }
                Pump(() => false, 1);
            }
            if (step is { } m0) { Pump(() => p._dialogue.Loaded, 60); p.SelectStep(p._current!.Tables[0].Index, m0); }
            if (add is { } m1) p.AskNewStep(p._current!, p._current!.Tables[0].Index, m1, p._timeline.PointAt(p._current!, p._current!.Tables[0].Index, m1));
            Pump(() => p._portrait.Loading.IsCompleted, 30);
            // a window off the screen isn't painted: painted once here, so the list asks for its heads
            using (var once = new Bitmap(form.Width, form.Height)) form.DrawToBitmap(once, new Rectangle(Point.Empty, form.Size));
            Pump(() => p._heads.Idle, 60);
            Pump(() => false, 0.3);
            Application.DoEvents();
            using var bmp = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
            // the headshot is a plain picture: DrawToBitmap draws it with the rest; the box over the timeline is drawn on top
            if (p._addStep.Visible) p._addStep.DrawToBitmap(bmp, form.RectangleToClient(p._addStep.RectangleToScreen(p._addStep.ClientRectangle)));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(png))!);
            bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            form.Close();
        }
        finally
        {
            if (store == null) shotStore.Discard();
            ScheduleFiles.KeepOut = keptOut;
        }
    }
}
