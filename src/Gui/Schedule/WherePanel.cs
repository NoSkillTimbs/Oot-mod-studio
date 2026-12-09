using OotModStudio.Scene;
using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// The Schedules tab's "Places" page: where the chosen character is, and moving it.
///
/// Left, "Now at": one card per place the character is placed, saying when it shows there and what it says there,
/// with "Lines…" (lines of its own at that place, <see cref="PlaceLines"/>) and "Remove". Under the cards, "Story
/// tables": pin one table of its schedule (the old "Always here", <see cref="ScheduleSession.ForceTable"/>).
/// Right, "Pick a new place": a search, the regions, the spots in the region (every scheduled character's, every
/// cow's and cucco's), how to stand there (take the spot, or stand beside whoever is there) and whether the place
/// ignores story progress; then "Move … here" (there, and nowhere else: <see cref="ScheduleSession.MoveTo"/>) or "Also
/// here" (there too: <see cref="ScheduleSession.PlaceAt"/>). The new place is selected afterwards, so "Lines…" is
/// one click away.
/// Every edit is staged like any schedule edit: the toolbar's Undo (Ctrl+Z) takes it back, and nothing is written
/// until "Write to mod…". The page follows the session (<see cref="ScheduleSession.Changed"/>); while the scenes are
/// read again for another mod there are no cards and no edits. The engine's names are in the tooltips.
public sealed class WherePanel : UserControl
{
    readonly Studio _studio;
    readonly ScheduleSession _session;
    readonly Action<EditOutcome> _reported;
    readonly Action _undo;

    // ---- now at
    readonly Label _info = new() { Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.TopLeft, Padding = new Padding(0, 2, 0, 6) };
    readonly FlowLayoutPanel _cards = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(0, 0, 4, 0) };
    readonly ComboBox _table = new() { Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly Button _always = new() { Text = "Always use it", AutoSize = true, Enabled = false };
    readonly CheckBox _onlyHere = new() { Text = "and nowhere else", AutoSize = true, Checked = true, Padding = new Padding(0, 4, 0, 0) };
    // the selected card's buttons live on the card; these stand for the selected card (tests, keyboard)
    readonly Button _remove = new() { Text = "Remove", AutoSize = true, Enabled = false };
    readonly Button _lines = new() { Text = "Lines…", AutoSize = true, Enabled = false };

    // ---- pick a new place
    readonly TextBox _spotSearch = new() { Dock = DockStyle.Top, PlaceholderText = "Search places, characters, cows, cuccos…" };
    readonly ListBox _regions = new() { Dock = DockStyle.Left, Width = 180, IntegralHeight = false, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 24 };
    readonly ListBox _spot = new() { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 40 };
    readonly RadioButton _take = new() { Text = "Take the spot", AutoSize = true, Checked = true, Padding = new Padding(0, 4, 0, 0) };
    readonly RadioButton _beside = new() { Text = "Stand beside it", AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
    /// A switch (owner's standing decision: switches, not check boxes).
    readonly ToggleField _regardless = new("Always there (ignore story progress)", on: true);
    /// "Take the spot | Stand beside it": the two-way choice the round buttons were (they stay, hidden, for what reads them).
    readonly ViewSwitch _how = new("Take the spot", "Stand beside it");
    readonly Button _move = new() { Text = "Move here", AutoSize = true, Enabled = false, Tag = "primary" };
    readonly Button _put = new() { Text = "Also here", AutoSize = true, Enabled = false };
    /// Why a button is greyed out (Windows shows no tooltip on a disabled button, so it is said here).
    readonly Label _why = new() { Dock = DockStyle.Bottom, Height = 0, TextAlign = ContentAlignment.TopLeft, Padding = new Padding(0, 2, 0, 2), Tag = "muted" };

    readonly TextBox _report = new() { Dock = DockStyle.Bottom, Height = 0, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None };
    readonly OwnedToolTip _tips = new();

    CharacterSchedule? _current;
    /// Every placement now (animals' spots too), from the session's placement index (D2: this page scans nothing
    /// itself); null while the index is being read.
    IReadOnlyDictionary<string, List<NpcPlaces.Placed>>? _places => _scanning ? null : _session.Places.Peek()?.NowWithAnimals;
    Task? _scan;
    int _asked;
    List<Row> _rows = [];
    Row? _selected;

    /// One row: a table and the placement that goes with it (either may be missing), and the placement's own lines.
    internal sealed record Row(ScheduleTable? Table, NpcPlaces.Placed? Placement, PlaceLinesSpot? Lines = null);

    sealed record Spot(NpcPlaces.Placed P, int Number = 0)
    {
        public string Who => OotModStudio.Schedule.PeopleNames.Name(P.Actor) + (Number > 0 ? $" #{Number}" : "");
        public string When => P.Gate?.Words ?? "always";
        public string Region => CharacterNames.Region(P.Scene);
        public override string ToString() => $"{P.Spot}" + (Number > 0 ? $" #{Number}" : "") + $"  — {When}";
    }

    sealed record TableItem(ScheduleTable T)
    {
        public override string ToString() => T.FriendlyLabel;
    }

    /// <paramref name="reported"/>: called after an edit was made (or refused) with what it did (the status line).
    /// <paramref name="undo"/>: the Schedules tab's undo (one history for every schedule and place edit).
    public WherePanel(Studio studio, ScheduleSession session, Action<EditOutcome> reported, Action undo)
    {
        _studio = studio; _session = session; _reported = reported; _undo = undo;
        AutoScroll = true;

        // ---- left: now at
        var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 14, 0) };
        var tableRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 4, 0, 0) };
        tableRow.Controls.AddRange([_table, _always, _onlyHere]);
        var tableNote = new Label { Dock = DockStyle.Bottom, AutoSize = false, Height = 20, Text = "Pin one table of its schedule, whatever the story flags:", Tag = "muted" };
        // docking goes from the last control added to the first: "Now at" on top and the cards filling; at the
        // bottom, from the top down, "Story tables", its note, its row
        left.Controls.Add(_cards);
        left.Controls.Add(Section("Now at"));
        left.Controls.Add(Section("Story tables", bottom: true));
        left.Controls.Add(tableNote);
        left.Controls.Add(tableRow);

        // ---- right: pick a new place
        var right = new Panel { Dock = DockStyle.Fill };
        var lists = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 6) };
        lists.Controls.Add(_spot);
        lists.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 8 });
        lists.Controls.Add(_regions);
        var how = _howRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true };
        _take.Visible = _beside.Visible = false;
        _how.Margin = new Padding(0, 4, 12, 4);
        how.Controls.AddRange([_take, _beside, _how, _regardless]);
        _how.SelectedChanged += i => { if (i == 0) _take.Checked = true; else _beside.Checked = true; };
        _take.CheckedChanged += (_, _) => _how.Selected = _take.Checked ? 0 : 1;
        var go = _goRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 4, 0, 0) };
        go.Controls.AddRange([_move, _put]);
        // docking goes from the last control added to the first: title, search, the lists filling; at the bottom,
        // from the top down, how to stand there, the buttons, why one is greyed out
        right.Controls.Add(lists);
        right.Controls.Add(_spotSearch);
        right.Controls.Add(Section("Pick a new place"));
        right.Controls.Add(how);
        right.Controls.Add(go);
        right.Controls.Add(_why);

        var columns = _columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        _left = left;
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        columns.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        columns.Controls.Add(left, 0, 0);
        columns.Controls.Add(right, 1, 0);

        Controls.Add(columns);
        Controls.Add(_info);
        Controls.Add(_report);

        _regions.SelectedIndexChanged += (_, _) => FillSpotList();
        _spot.SelectedIndexChanged += (_, _) => UpdateButtons();
        _spot.DoubleClick += (_, _) => { if (_move.Enabled) MoveHere(); };
        _spot.DrawItem += DrawSpot;
        _regions.DrawItem += DrawRegion;
        _spotSearch.TextChanged += (_, _) => FillSpots();
        _take.CheckedChanged += (_, _) => UpdateButtons();
        _table.SelectedIndexChanged += (_, _) => UpdateButtons();
        _always.Click += (_, _) => AlwaysHere();
        _move.Click += (_, _) => MoveHere();
        _put.Click += (_, _) => PutHere();
        _cards.Resize += (_, _) => FitCards();
        _tips.SetToolTip(_always, "The character always uses this table, whatever the story flags, and every place that table goes with is always there " +
                                  "(the table becomes the Default and the other tables go; each placement gated by the table's flag loses its Presence gate, and so do its props).");
        _tips.SetToolTip(_onlyHere, "Also take the character out of its other places.");
        _tips.SetToolTip(_take, "The character stands in that placement instead of whoever is there (same spot, same links). They are no longer created there.");
        _tips.SetToolTip(_beside, "A copy of the spot is added a step to the side; whoever is there stays.");
        _tips.SetToolTip(_how, "Take the spot: the character stands in that placement instead of whoever is there (same spot, same links); they are no longer created there.\nStand beside it: a copy of the spot is added a step to the side; whoever is there stays.");
        _tips.SetToolTip(_regardless, "The place is there whatever the story flags (its Presence gate goes). Off: it shows when the spot's character would.");
        _tips.SetToolTip(_move, "Put the character at this spot and take it out of all its other places (one undo step). It keeps its own schedule and talk.");
        _tips.SetToolTip(_put, "Put the character at this spot too; its other places stay.");
        _info.Text = "Choose a character.";
        _info.TextChanged += (_, _) => PerformLayout();
        _why.TextChanged += (_, _) => PerformLayout();
        Theme.Apply(this);
        OnTheme();
        Theme.Changed += OnTheme;
        _session.Changed += SessionChanged;
        _session.Places.Replaced += PlacesReplaced;
    }

    /// The placement index found the files changed outside the app (raised on the thread pool): the page follows.
    void PlacesReplaced()
    {
        if (!Live) { _stale = true; return; }
        try { BeginInvoke(() => { if (Closing) return; if (!Visible || _scanning) { _stale = true; return; } FillSpots(); Fill(); }); }
        catch (InvalidOperationException) { }   // the page went away meanwhile
    }

    TableLayoutPanel? _columns;
    FlowLayoutPanel? _howRow, _goRow;
    Panel? _left;
    bool _pickOnly;

    /// The day sheet's Move drawer, New Location side: only "Pick a new place" (unchanged inside); the "Now at" cards
    /// and "Story tables" are the inspector's Place and Row views. The cards are still built (tests read them).
    internal bool PickOnly
    {
        get => _pickOnly;
        set
        {
            if (_pickOnly == value || _columns == null || _left == null) return;
            _pickOnly = value;
            _left.Visible = !value;
            _columns.ColumnStyles[0].Width = value ? 0 : 42;
            _columns.ColumnStyles[1].Width = value ? 100 : 58;
            // in the drawer (short): how to stand there and the buttons right under the search, the lists below them
            if (_howRow is { Parent: { } pick } && _goRow != null)
            {
                _howRow.Dock = _goRow.Dock = value ? DockStyle.Top : DockStyle.Bottom;
                if (value) { pick.Controls.SetChildIndex(_howRow, 1); pick.Controls.SetChildIndex(_goRow, 1); }
            }
            if (_filled) Fill();
            PerformLayout();
        }
    }

    static Label Section(string text, bool bottom = false) => new()
    {
        Text = text.ToUpperInvariant(), Dock = bottom ? DockStyle.Bottom : DockStyle.Top, Height = 24, TextAlign = ContentAlignment.BottomLeft,
        Font = Theme.TitleFont(9f), Tag = "gold",
    };

    void OnTheme()
    {
        foreach (var l in new Control[] { _regions, _spot }) { l.BackColor = Theme.Surface; l.ForeColor = Theme.Text; }
        _report.BackColor = Theme.Back;
        _info.ForeColor = Theme.Text;
        foreach (var c in _cards.Controls.OfType<PlaceCard>()) c.Invalidate();
    }

    /// The tooltip goes after the controls it serves: disposed first, a combo box making its window while the page
    /// closes asked the dead tooltip for its handle (NullReferenceException in ToolTip.CreateHandle).
    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= OnTheme; _session.Changed -= SessionChanged; _session.Places.Replaced -= PlacesReplaced; }
        base.Dispose(disposing);
        if (disposing) _tips.Dispose();
    }

    // ------------------------------------------------------------------ layout

    bool _fitting;

    protected override void OnLayout(LayoutEventArgs e)
    {
        FitRows();
        base.OnLayout(e);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (IsDisposed || Disposing) return;
        FitRows();
        if (Live && Visible && _stale && !_scanning) ReadAgain();
    }

    /// The summary, the reason line and the report wrap to the page's width; the page scrolls rather than squeezing
    /// the lists below a few rows.
    void FitRows()
    {
        if (_fitting || Closing) return;
        _fitting = true;
        try
        {
            int w = Math.Max(ClientSize.Width - Padding.Horizontal, 60);
            static int Wrapped(Label l, int width) => l.Text.Length == 0 ? 0
                : TextRenderer.MeasureText(l.Text, l.Font, new Size(Math.Max(width - l.Padding.Horizontal, 20), 0), TextFormatFlags.WordBreak).Height + l.Padding.Vertical;
            int hi = Wrapped(_info, w);
            if (_info.Height != hi) _info.Height = hi;
            int hw = Wrapped(_why, (int)(w * 0.56));
            if (_why.Height != hw) _why.Height = hw;
            int report = _report.Text.Length == 0 ? 0 : 64;
            if (_report.Height != report) _report.Height = report;
            int need = hi + report + MinBody;
            var min = new Size(0, ClientSize.Height < need ? need : 0);
            if (AutoScrollMinSize != min) AutoScrollMinSize = min;
        }
        finally { _fitting = false; }
    }

    const int MinBody = 320;

    void FitCards()
    {
        if (Closing) return;
        int w = Math.Max(_cards.ClientSize.Width - _cards.Padding.Horizontal - 2, 120);
        foreach (Control c in _cards.Controls) if (c is PlaceCard && c.Width != w) c.Width = w;
    }

    // ------------------------------------------------------------------ following the session

    void SessionChanged(SessionChange c)
    {
        if (IsDisposed) return;
        // one more keystroke of a place line, or a change outside the files (an imported animation's binding): the
        // cards showed the first keystroke already, and the spots don't change
        if (c.Typing || c.What == SessionParts.Pending) return;
        if (!_shownOnce && !_scanning) return;   // never shown: the first showing reads it all
        if (!Visible || _scanning || !Live) { _stale = true; return; }   // brought up to date when shown
        // the index has the staged scenes on top already: the spots and the cards follow at once, nothing is scanned
        if (c.Touches(SessionParts.Scenes | SessionParts.Mod)) ReadAgain(); else Fill();
    }

    bool _stale, _shownOnce;
    bool Closing => IsDisposed || Disposing || FindForm() is { } f && (f.IsDisposed || f.Disposing);
    bool Live => !IsDisposed && !Disposing && IsHandleCreated && FindForm() is { IsDisposed: false, Disposing: false };

    /// Shows a character. The placement index is read the first time, and again for another mod chosen for edits (a
    /// few seconds, in the background); after a session change made while the page was hidden the page is brought up
    /// to date first. Otherwise the character is shown from the index at once (nothing is rebuilt when it is already
    /// shown), and the index checks the scenes on disk again in the background (a file changed outside the app); the
    /// page follows only if they changed (<see cref="PlacementIndex.Replaced"/>).
    public void ShowCharacter(CharacterSchedule? s)
    {
        bool same = ReferenceEquals(s, _current);
        if (!same) _selected = null;
        _current = s;
        _select = null;
        _shownOnce = true;
        if (_scanning) return;
        if (!_session.Places.Ready || _scannedFor != Root) { StartScan(); return; }
        if (_stale) { ReadAgain(); return; }
        if (!same || !ReferenceEquals(_filledFor, s) || !_filled) Fill();
        if (Live) _ = _session.Places.RecheckAsync();
    }

    /// Fill has shown <see cref="_filledFor"/> from the places as they are now.
    CharacterSchedule? _filledFor;
    bool _filled;

    /// The same placements, actor by actor, in the same order (<see cref="PlacementIndex.SamePlaces"/>).
    internal static bool SamePlaces(IReadOnlyDictionary<string, List<NpcPlaces.Placed>>? a, IReadOnlyDictionary<string, List<NpcPlaces.Placed>> b) => PlacementIndex.SamePlaces(a, b);

    internal Task Ready => _scan ?? Task.CompletedTask;

    string? _scannedFor;
    bool _scanning;
    string Root => _session.ModRoot ?? "";
    bool RowsCurrent => !_scanning && _session.Places.Ready && _scannedFor == Root;

    void StartScan()
    {
        int ask = ++_asked;
        _info.Text = "Reading the scenes for where characters are placed…";
        _scannedFor = Root;
        _scanning = true;
        _stale = false;
        _filled = false;
        _rows = []; _selected = null;
        RebuildCards();
        _spot.Items.Clear(); _regions.Items.Clear();
        UpdateButtons();
        _scan = _session.Places.LoadAsync().ContinueWith(t =>
        {
            if (IsDisposed || !IsHandleCreated) { if (ask == _asked) { _scanning = false; if (!t.IsCompletedSuccessfully) _scannedFor = null; } return; }
            try
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed || ask != _asked) return;
                    _scanning = false;
                    if (t.IsFaulted) { _info.Text = "Couldn't read the scenes: " + t.Exception!.InnerException!.Message; _scannedFor = null; return; }
                    if (_stale) { ReadAgain(); return; }
                    FillSpots();
                    Fill();
                });
            }
            catch (InvalidOperationException) { }   // the page went away meanwhile
        }, TaskScheduler.Default);
    }

    /// The places as the index has them now (staged edits on top: no scan, E7); the files are read first only when
    /// the index has not read them for the mod chosen for edits.
    void ReadAgain()
    {
        _stale = false;
        if (_scanning) return;
        if (!_session.Places.Ready || _scannedFor != Root) { StartScan(); return; }
        FillSpots();
        Fill();
    }

    internal IReadOnlyDictionary<string, List<NpcPlaces.Placed>>? Places => _places;

    List<NpcPlaces.Placed> Mine => _current == null || _places is not { } places ? [] : places.GetValueOrDefault(_current.Character) ?? [];

    internal IReadOnlyList<Row> Rows => _rows;
    internal Row? Selected => _selected;

    (string? Key, string Scene, HashSet<string> Before)? _select;

    string Who => _current != null ? OotModStudio.Schedule.PeopleNames.Name(_current.Character) : "";

    void Fill()
    {
        if (Closing) return;
        string? keep = _selected?.Placement?.Key;
        _rows = [];
        if (_current == null) { _info.Text = "Choose a character on the left."; RebuildCards(); FillTables(); UpdateButtons(); return; }
        if (_places == null) { RebuildCards(); UpdateButtons(); return; }
        // the rows are the character's day's (D1: NpcDay.PlaceRows): each layer with the places its flag gates, then the rest
        foreach (var r in _session.DayOf(_current).PlaceRows()) _rows.Add(new Row(r.Table, r.Placement, r.Lines));

        // select the placement just put, else the one selected before, else the first place
        Row? pick = null;
        if (_select is { } sel)
        {
            pick = _rows.FirstOrDefault(r => r.Placement is { } p && (sel.Key != null ? p.Key == sel.Key : p.Scene == sel.Scene && !sel.Before.Contains(p.Key)));
            if (pick != null) _select = null;
        }
        pick ??= keep == null ? null : _rows.FirstOrDefault(r => r.Placement?.Key == keep);
        pick ??= _rows.FirstOrDefault(r => r.Placement != null) ?? _rows.FirstOrDefault();
        _selected = pick;

        var places = Mine.Select(p => p.Where).Distinct().ToList();
        string there = _pickOnly ? "below" : "on the right";
        _info.Text = Mine.Count == 0 ? $"{Who} is not placed anywhere, so it doesn't appear in the game. Pick a place {there}."
            : $"{Who} is at {string.Join(", ", places)}. Pick a place {there} to move {Who} there.";
        RebuildCards();
        FillTables();
        UpdateButtons();
        _filledFor = _current;
        _filled = true;
    }

    // ------------------------------------------------------------------ cards

    void RebuildCards()
    {
        if (Closing) return;
        _cards.SuspendLayout();
        foreach (Control c in _cards.Controls.Cast<Control>().ToList()) { _cards.Controls.Remove(c); c.Dispose(); }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in _rows.Where(r => r.Placement != null))
        {
            if (!seen.Add(r.Placement!.Key)) continue;
            _cards.Controls.Add(new PlaceCard(this, r));
        }
        if (_cards.Controls.Count == 0 && _current != null && _places != null)
            _cards.Controls.Add(new Label { Text = $"{Who} has no place of its own yet.", AutoSize = true, Tag = "muted", Padding = new Padding(0, 6, 0, 0) });
        Theme.Apply(_cards);
        _cards.ResumeLayout();
        FitCards();
    }

    void SelectRow(Row r)
    {
        _selected = r;
        foreach (var c in _cards.Controls.OfType<PlaceCard>()) c.Invalidate(true);
        UpdateButtons();
    }

    bool IsSelected(Row r) => _selected != null && (ReferenceEquals(_selected, r) || _selected.Placement != null && _selected.Placement.Key == r.Placement?.Key);

    /// One place the character is at: where, when it shows, what it says there; "Lines…" and "Remove".
    sealed class PlaceCard : Panel
    {
        readonly WherePanel _page;
        public Row Row { get; }
        readonly Label _title = new() { AutoSize = false, Height = 22, Font = Theme.TitleFont(10f), Dock = DockStyle.Top };
        readonly Label _sub = new() { AutoSize = false, Tag = "muted", Dock = DockStyle.Top };
        readonly Button _lines = new() { AutoSize = true };
        readonly Button _remove = new() { Text = "Remove", AutoSize = true };
        readonly FlowLayoutPanel _buttons = new() { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };

        public PlaceCard(WherePanel page, Row row)
        {
            _page = page; Row = row;
            var p = row.Placement!;
            Padding = new Padding(10, 8, 10, 8);
            Margin = new Padding(0, 0, 0, 8);
            _title.Text = p.Where;
            string talk = row.Lines != null ? $"says its own lines here (experimental): “{Preview(row.Lines.Lines[0])}”" + (row.Lines.Lines.Count > 1 ? $" (+{row.Lines.Lines.Count - 1})" : "") : "usual talk";
            string table = row.Table == null ? "" : row.Table.Index < 0 ? " · Default table" : $" · “{row.Table.FriendlyLabel}” table";
            _sub.Text = $"{(p.Gate is { } g ? "shows " + g.Words : "always there")}{table}\n{talk}";
            Text = p.Where + "\n" + _sub.Text;   // read by tests (CardTexts) and screen readers
            _lines.Text = row.Lines != null ? "Edit lines… (experimental)" : "Lines… (experimental)";
            _buttons.Controls.AddRange([_lines, _remove]);
            // docked last-to-first: title, sub, buttons
            Controls.Add(_buttons);
            Controls.Add(_sub);
            Controls.Add(_title);
            _lines.Click += (_, _) => { _page.SelectRow(Row); _page.EditLines(); };
            _remove.Click += (_, _) => { _page.SelectRow(Row); _page.RemoveHere(); };
            foreach (Control c in new Control[] { this, _title, _sub, _buttons }) c.Click += (_, _) => _page.SelectRow(Row);
            page._tips.SetToolTip(_title, $"{p.Scene} (instance {p.Hash}{(p.InstanceName != null ? $", named \"{p.InstanceName}\"" : "")}); " +
                                          (p.Gate != null ? $"Presence {p.Gate.Exact}" : "no Presence: always created"));
            page._tips.SetToolTip(_lines, $"Lines {page.Who} says when talked to here; everywhere else it keeps its usual talk.\nExperimental: not tested in the game yet.");
            page._tips.SetToolTip(_remove, $"{page.Who} is no longer created at {p.Where}. Its schedule and its other places stay. Undo brings it back.");
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        }

        public bool Ready => _lines.Enabled;

        protected override void OnLayout(LayoutEventArgs e)
        {
            int w = Math.Max(Width - Padding.Horizontal, 40);
            int sh = TextRenderer.MeasureText(_sub.Text, _sub.Font, new Size(w, 0), TextFormatFlags.WordBreak).Height + 2;
            if (_sub.Height != sh) _sub.Height = sh;
            int bh = _buttons.GetPreferredSize(new Size(w, 0)).Height;
            int h = Padding.Vertical + _title.Height + sh + bh;
            if (Height != h) Height = h;
            base.OnLayout(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool on = _page.IsSelected(Row);
            var back = on ? ControlPaint.Light(Theme.Surface, 0.15f) : Theme.Surface;
            e.Graphics.Clear(back);
            using var pen = new Pen(on ? Theme.GoldSolid : ControlPaint.Light(Theme.Surface, 0.35f), on ? 2 : 1);
            e.Graphics.DrawRectangle(pen, on ? 1 : 0, on ? 1 : 0, Width - (on ? 2 : 1), Height - (on ? 2 : 1));
            foreach (Control c in new Control[] { _title, _sub, _buttons }) if (c.BackColor != back) c.BackColor = back;
            _title.ForeColor = Theme.Text;
        }
    }

    static string Preview(string line)
    {
        string flat = System.Text.RegularExpressions.Regex.Replace(line, @"\{[^}]*\}", "").Replace('\n', ' ').Trim();
        return flat.Length > 40 ? flat[..40] + "…" : flat;
    }

    void FillTables()
    {
        if (Closing) return;
        var was = (_table.SelectedItem as TableItem)?.T.Index;
        _table.BeginUpdate();
        _table.Items.Clear();
        if (_current != null) foreach (var t in _current.Tables) _table.Items.Add(new TableItem(t));
        _table.SelectedItem = _table.Items.OfType<TableItem>().FirstOrDefault(i => i.T.Index == was) ?? _table.Items.OfType<TableItem>().FirstOrDefault();
        _table.EndUpdate();
        _table.DropDownWidth = Math.Clamp(_table.Items.OfType<TableItem>().Select(i => TextRenderer.MeasureText(i.ToString(), _table.Font).Width + 24).DefaultIfEmpty(0).Max(), _table.Width, 600);
    }

    // ------------------------------------------------------------------ the place picker

    List<Spot> _allSpots = [];

    void FillSpots()
    {
        if (Closing || _places == null) return;
        var scheduled = _session.All.Where(s => !s.InPack).Select(s => s.Character).ToHashSet(StringComparer.Ordinal);
        var all = _places.Where(kv => scheduled.Contains(kv.Key) || NpcPlaces.IsSpotAnimal(kv.Key)).SelectMany(kv => kv.Value)
            .OrderBy(p => p.Scene, StringComparer.Ordinal).ThenBy(p => p.Hash).ToList();
        // several that read the same (16 cuccos at the Kakariko pen, a dozen castle soldiers) are told apart by number
        var same = all.GroupBy(p => (p.Spot, p.Gate?.Words)).Where(g => g.Count() > 1).SelectMany(g => g.Select((p, i) => (p, i + 1))).ToDictionary(x => x.p.Key, x => x.Item2);
        _allSpots = all.Select(p => new Spot(p, same.GetValueOrDefault(p.Key))).ToList();
        FillRegions();
    }

    void FillRegions()
    {
        if (Closing) return;
        var regionWas = _regions.SelectedItem as string;
        var regions = Matching().GroupBy(s => s.Region).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.Key).ToList();
        _regions.BeginUpdate();
        _regions.Items.Clear();
        foreach (var r in regions) _regions.Items.Add(r);
        _regions.EndUpdate();
        // stay in the region shown; else the character's own region; else the first
        string? home = Mine.Select(p => CharacterNames.Region(p.Scene)).FirstOrDefault();
        var pick = regions.Contains(regionWas ?? "\0") ? regionWas : regions.Contains(home ?? "\0") ? home : regions.FirstOrDefault();
        if (pick != null && !Equals(_regions.SelectedItem, pick)) _regions.SelectedItem = pick;
        else FillSpotList();
    }

    IEnumerable<Spot> Matching()
    {
        string q = _spotSearch.Text.Trim();
        return _allSpots.Where(s => q.Length == 0 || s.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) || s.Who.Contains(q, StringComparison.OrdinalIgnoreCase)
                                    || s.Region.Contains(q, StringComparison.OrdinalIgnoreCase) || s.P.Actor.Contains(q, StringComparison.OrdinalIgnoreCase) || s.P.Scene.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    void FillSpotList()
    {
        if (Closing) return;
        var was = (_spot.SelectedItem as Spot)?.P.Key;
        string? region = _regions.SelectedItem as string;
        var spots = Matching().Where(s => region == null || s.Region == region)
            .OrderBy(s => s.P.Where, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Who, StringComparer.OrdinalIgnoreCase).ToArray();
        _spot.BeginUpdate();
        _spot.Items.Clear();
        _spot.Items.AddRange(spots);
        _spot.SelectedItem = spots.FirstOrDefault(s => s.P.Key == was) ?? spots.FirstOrDefault(s => s.P.Actor != _current?.Character) ?? spots.FirstOrDefault();
        _spot.EndUpdate();
        UpdateButtons();
    }

    void DrawRegion(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _regions.Items.Count) return;
        string region = (string)_regions.Items[e.Index];
        bool on = (e.State & DrawItemState.Selected) != 0;
        using var back = new SolidBrush(on ? Theme.Accent : Theme.Surface);
        e.Graphics.FillRectangle(back, e.Bounds);
        var r = e.Bounds; r.X += 6; r.Width -= 6;
        bool home = Mine.Any(p => CharacterNames.Region(p.Scene) == region);
        TextRenderer.DrawText(e.Graphics, region + (home ? "  •" : ""), _regions.Font, r, on ? Theme.Back : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }

    /// Who a switched-on mod shows in a character's place ("Young Link"), by actor; null: its own look.
    public Func<string, string?>? ShowsOf { get; set; }
    internal string? ShowsAt(NpcPlaces.Placed spot) => ShowsOf?.Invoke(spot.Actor);

    void DrawSpot(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _spot.Items.Count) return;
        var s = (Spot)_spot.Items[e.Index];
        bool on = (e.State & DrawItemState.Selected) != 0;
        using var back = new SolidBrush(on ? Theme.Accent : Theme.Surface);
        e.Graphics.FillRectangle(back, e.Bounds);
        // day sheet change 2: the place's name on its own line, what spot it is under it, dimmer (never side by side)
        var who = s.Who + "'s spot" + (ShowsAt(s.P) is { } shows ? $" (shows {shows})" : "") + (s.P.Actor == _current?.Character ? "  (here now)" : "");
        var r = e.Bounds; r.X += 6; r.Width -= 6;
        int half = r.Height / 2;
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(e.Graphics, s.P.Where, _spot.Font, new Rectangle(r.X, r.Y + 1, r.Width, half), on ? Theme.Back : Theme.Text, flags);
        TextRenderer.DrawText(e.Graphics, $"{who} · {s.When}", _spot.Font, new Rectangle(r.X, r.Y + half - 1, r.Width, r.Height - half), on ? Theme.Back : Theme.Muted, flags);
    }

    // ------------------------------------------------------------------ buttons

    void UpdateButtons()
    {
        if (Closing) return;
        var r = _selected;
        bool live = RowsCurrent;
        var t = (_table.SelectedItem as TableItem)?.T;
        _always.Enabled = live && _current != null && t != null;
        var home = t != null ? ScheduleSession.HomeOf(t, Mine).Select(p => p.Where).Distinct().ToList() : [];
        _always.Text = home.Count > 0 ? $"Always at {string.Join(" and ", home)}" : "Always use it";
        _onlyHere.Enabled = _always.Enabled && home.Count > 0;
        var spot = (_spot.SelectedItem as Spot)?.P;
        bool own = spot != null && spot.Actor == _current?.Character;
        bool can = live && _current != null && !_current.InPack && spot != null;
        _move.Enabled = can && !(own && _take.Checked);
        _put.Enabled = can && !(own && _take.Checked);
        _move.Text = _current != null ? $"Move {Who} here" : "Move here";
        if (spot != null) _tips.SetToolTip(_spot, $"{spot.Scene}, instance {spot.Hash}, actor {spot.Actor}" + (spot.Gate != null ? $", Presence {spot.Gate.Exact}" : ", no Presence"));
        _remove.Enabled = live && _current != null && r?.Placement != null;
        _lines.Enabled = live && _current != null && r?.Placement != null && !_current.InPack;
        _why.Text = WhyDisabled(live, spot, own);
    }

    string WhyDisabled(bool live, NpcPlaces.Placed? spot, bool own)
    {
        if (_scanning) return "Reading the scenes (a few seconds the first time)…";
        if (_current == null) return "Choose a character on the left.";
        if (!live) return "The scenes are being read again for the mod chosen for edits…";
        if (_current.InPack) return "This is a quest-step schedule: choose the character's own schedule to move it.";
        if (spot == null) return _spotSearch.Text.Trim().Length > 0 ? "No place matches the search." : "Pick a spot in the list.";
        if (own && _take.Checked) return $"That is {Who}'s own spot: pick another, or “Stand beside it”.";
        return "";
    }

    internal bool CanUndoHere => _session.Pending.CanUndo;
    internal IReadOnlyList<(string Text, NpcPlaces.Placed Spot)> SpotList => Matching().OrderBy(s => s.ToString(), StringComparer.OrdinalIgnoreCase).Select(x => (x.ToString(), x.P)).ToList();
    internal string WhyText => _why.Text;
    internal string MoveText => _move.Text;
    internal bool InfoFits => _info.Height >= TextRenderer.MeasureText(_info.Text, _info.Font, new Size(Math.Max(_info.Width - _info.Padding.Horizontal, 20), 0), TextFormatFlags.WordBreak).Height;
    internal bool LinesEnabled => _lines.Enabled;
    internal bool RemoveEnabled => _remove.Enabled;
    internal bool CanPut => _put.Enabled;
    internal bool CanEditLines => _lines.Enabled;
    internal int CardCount => _cards.Controls.OfType<PlaceCard>().Count();
    /// The cards' texts (where, then the lines under it), for tests.
    internal IReadOnlyList<string> CardTexts => _cards.Controls.OfType<PlaceCard>().Select(c => c.Text).ToList();
    /// How tall the spot list is (tests: never squeezed to nothing).
    internal int ListHeight => _spot.Height;
    /// Where the Move button and the spot list are on the page (tests: both visible, the button not under the list).
    internal (Rectangle Move, Rectangle List) Bounds_ForTests =>
        (RectangleToClient(_move.RectangleToScreen(_move.ClientRectangle)), RectangleToClient(_spot.RectangleToScreen(_spot.ClientRectangle)));

    void Report(EditOutcome o)
    {
        var r = o.Result;
        var lines = r.Errors.Select(x => "✖ " + x).Concat(r.Done.Select(x => "✔ " + x)).Concat(r.Warnings.Select(x => "⚠ " + x)).Concat(r.Notes.Distinct().Select(x => "• " + x));
        _report.Text = string.Join("\r\n", lines);
        _report.ForeColor = !r.Ok ? Theme.Bad : r.Warnings.Count > 0 ? Theme.Warn : Theme.Text;
        PerformLayout();
    }

    internal string ReportText => _report.Text;

    void Pick(int? row)
    {
        if (row is not { } i || i < 0 || i >= _rows.Count) return;
        SelectRow(_rows[i]);
    }

    /// "Always use it" / "Always at …" with the chosen table (tests drive it with a row's index).
    internal EditOutcome? AlwaysHere(int? row = null, bool? onlyHere = null)
    {
        if (!RowsCurrent) return null;
        if (onlyHere is { } oh) _onlyHere.Checked = oh;
        var t = row is { } i && i >= 0 && i < _rows.Count ? _rows[i].Table : (_table.SelectedItem as TableItem)?.T;
        if (_current is not { } s || t == null) return null;
        bool only = _onlyHere.Checked && ScheduleSession.HomeOf(t, Mine).Count > 0;
        var o = _session.ForceTable(s, t.Index, only);
        Done(o);
        return o;
    }

    /// "Also here": the character is put at the spot too (tests pass the spot and the choices).
    internal EditOutcome? PutHere(NpcPlaces.Placed? spot = null, bool? alongside = null, bool? regardless = null) => Place(spot, alongside, regardless, move: false);

    /// "Move … here": the character is put at the spot and taken out of its other places, as one undo step.
    internal EditOutcome? MoveHere(NpcPlaces.Placed? spot = null, bool? alongside = null, bool? regardless = null) => Place(spot, alongside, regardless, move: true);

    EditOutcome? Place(NpcPlaces.Placed? spot, bool? alongside, bool? regardless, bool move)
    {
        if (alongside is { } a) { if (a) _beside.Checked = true; else _take.Checked = true; }
        if (regardless is { } g) _regardless.Checked = g;
        spot ??= (_spot.SelectedItem as Spot)?.P;
        if (_current is not { } s || spot == null || !RowsCurrent) return null;
        var mode = _beside.Checked ? ScheduleSession.SpotMode.Alongside : ScheduleSession.SpotMode.Instead;
        // beside: a step to the side, so the two don't stand inside each other
        float[] offset = mode == ScheduleSession.SpotMode.Alongside ? SideStep(spot) : [0, 0, 0];
        // where the new placement will be: an animal's (Dynamic) spot puts the character into the scene's Static file, as its own instance
        string into = _session.HomeSceneFor(spot);
        _select = (mode == ScheduleSession.SpotMode.Instead && into == spot.Scene ? spot.Key : null, into, Mine.Select(p => p.Key).ToHashSet(StringComparer.Ordinal));
        var o = move ? _session.MoveTo(s, spot.Id, mode, _regardless.Checked, offset) : _session.PlaceAt(s, spot.Id, mode, _regardless.Checked, offset);
        if (!o.Ok) _select = null;
        Done(o);
        return o;
    }

    /// "Remove" on a place (tests drive it with the row's index).
    internal EditOutcome? RemoveHere(int? row = null)
    {
        if (!RowsCurrent) return null;
        Pick(row);
        if (_current is not { } s || _selected?.Placement is not { } p) return null;
        var o = _session.RemovePlacement(s, p.Id);
        Done(o);
        return o;
    }

    /// "Lines…": writes, changes or removes the lines the character says at a place (tests pass the lines, or an
    /// empty list to remove).
    internal EditOutcome? EditLines(int? row = null, IReadOnlyList<string>? lines = null)
    {
        if (!RowsCurrent) return null;
        Pick(row);
        if (_current is not { InPack: false } s || _selected?.Placement is not { } p) return null;
        if (lines == null)
        {
            // the lines are written in the Talk list, in the place's own section
            LinesRequested?.Invoke(p.Id);
            return null;
        }
        var o = lines.Count == 0 ? _session.RemovePlaceLines(s, p.Id) : _session.SetPlaceLines(s, p.Id, lines);
        Done(o);
        return o;
    }

    internal void UndoHere() => _undo();

    /// "Lines…" on a place card: the Schedules tab shows that place's lines in the Talk list, where they are written.
    public event Action<PlacementKey>? LinesRequested;

    static float[] SideStep(NpcPlaces.Placed p) => [MathF.Cos(p.RotY), 0, -MathF.Sin(p.RotY)];

    void Done(EditOutcome o)
    {
        Report(o);
        _reported(o);
        UpdateButtons();
    }
}
