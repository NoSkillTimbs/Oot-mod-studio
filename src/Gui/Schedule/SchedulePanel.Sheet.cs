using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// The day sheet (design 04-day-sheet, option A): one sheet with a "Day | Lines" switch.
///   Day: the inspector (R4) shows what is selected — a step (its facts one per line, what it plays, the lines its row
///   says), a place (its name, the detail under it, who else is placed there, the lines said there), a row (its
///   condition in plain words, "Always use it", the places that show with it, its steps, its lines) or nothing — with
///   the line editor (R5, the Lines page's own editor) beside it: a line picked in the inspector is edited there.
///   The Move drawer (R7) slides over both: "This step" (to another time or row, storage) and
///   "<Character> · New Location" (today's "Pick a new place", unchanged inside).
///   Lines: the Lines page as built, in place of the inspector, the editor and the timeline.
/// The header, the toolbar, Save, the Changes list and the timeline stay put across both views.
public sealed partial class SchedulePanel
{
    internal enum InspectorView { Step, Place, Row }
    internal enum MoveSide { Step, Place }

    // ---- the Day view's parts
    readonly Panel _inspector = new() { Dock = DockStyle.Fill };
    /// The line editor's place on the Day view (R5): the Lines page's editor, moved here while Day shows.
    readonly Panel _editorHost = new() { Dock = DockStyle.Right, Width = 460, Padding = new Padding(12, 4, 2, 2) };
    readonly Label _viewNote = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Tag = "muted", UseMnemonic = false };
    Panel _dialoguePage = null!, _placePage = null!, _rowPage = null!;
    InspectorView _inspectorView;
    bool _asTextOn;

    // ---- the step view's own controls (the rest are SchedulePanel.cs's)
    /// "Where it stands" and "Rows": their captions in one column, the chips beside them.
    readonly Panel _standsRow = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0, 2, 0, 0) };
    string _chipsFor = "";
    ActionRow? _animRow;

    // ---- the place view
    string? _placeKey;
    readonly Label _placeKicker = Kicker("PLACE");
    readonly Label _placeName = new() { Dock = DockStyle.Top, Height = 26, Font = Theme.TitleFont(12f), Tag = "gold", AutoEllipsis = true, UseMnemonic = false };
    /// The detail under the place's name, dimmer (owner: "place text … under the location name instead of next to it").
    readonly Label _placeDetail = new() { Dock = DockStyle.Top, Height = 20, Tag = "muted", AutoEllipsis = true, UseMnemonic = false };
    readonly FactsView _placeFacts = new() { Dock = DockStyle.Top, Padding = new Padding(0, 4, 0, 4) };
    readonly Label _placeLinesTitle = Kicker("LINES AT THIS PLACE · EXPERIMENTAL");
    readonly ListView _placeSays = SaysList();
    readonly Button _linesHere = new() { Text = "Lines here", AutoSize = true };
    readonly Button _newLineHere = new() { Text = "New line here", AutoSize = true };
    readonly Button _removePlace = new() { Text = "Remove this place", AutoSize = true };
    readonly Button _movePlace = new() { Text = "Move ▸", AutoSize = true };
    readonly Button _placeBack = new() { Text = "‹ Back", AutoSize = true };
    readonly Panel _otherPlaces = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };

    // ---- the row view
    (string Schedule, int Table)? _rowShown;
    readonly Label _rowKicker = Kicker("ROW");
    readonly Label _rowName = new() { Dock = DockStyle.Top, Height = 26, Font = Theme.TitleFont(12f), Tag = "gold", AutoEllipsis = true, UseMnemonic = false };
    readonly Label _rowSentence = new() { Dock = DockStyle.Top, Height = 34, Tag = "muted", AutoEllipsis = true, UseMnemonic = false };
    /// Today's Places page's "Story tables": pin this row, whatever the story flags; "and nowhere else" is a switch now.
    readonly Button _always = new() { Text = "Always use it", AutoSize = true };
    readonly ToggleField _onlyHere = new("and nowhere else", on: true);
    readonly Panel _rowPlaces = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    readonly ListView _rowSteps = SaysList();
    readonly ListView _rowSays = SaysList();
    readonly Button _rowBack = new() { Text = "‹ Back", AutoSize = true };

    // ---- the Move drawer
    readonly Panel _drawer = new() { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(10, 4, 8, 6) };
    readonly ViewSwitch _drawerSwitch = new("This step", "New Location");
    readonly Button _drawerClose = new() { Text = "✕", Width = 30, Height = 26, Dock = DockStyle.Right };
    readonly Panel _stepSide = new() { Dock = DockStyle.Fill };
    readonly Panel _placeSide = new() { Dock = DockStyle.Fill, Visible = false };
    readonly Label _moveTitle = new() { Dock = DockStyle.Top, Height = 24, Font = Theme.TitleFont(10f), Tag = "gold", AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
    readonly ComboBox _moveTime = new() { Width = 72, DropDownStyle = ComboBoxStyle.DropDown };
    readonly ComboBox _moveRow = new() { Width = 230, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly Button _moveGo = new() { Text = "Move it", AutoSize = true, Tag = "primary", Enabled = false };
    readonly Label _movePlan = new() { Dock = DockStyle.Top, Height = 20, Tag = "muted", AutoEllipsis = true, UseMnemonic = false };
    readonly Button _drawerKeep = new() { Text = "Keep a copy in storage", AutoSize = true, Enabled = false };
    readonly Button _drawerRemove = new() { Text = "Remove piece", AutoSize = true, Enabled = false };
    readonly Label _storageTitle = new() { Dock = DockStyle.Left, AutoSize = true, Font = Theme.TitleFont(9f), Tag = "gold", Text = "STORAGE", Padding = new Padding(0, 6, 0, 0) };
    bool _drawerOpen, _settingDrawer, _fillingMove;
    MoveSide _drawerSide;
    bool _storageOpen => _drawerOpen && _drawerSide == MoveSide.Step;

    static Label Kicker(string text) => new() { Text = text, Dock = DockStyle.Top, Height = 22, TextAlign = ContentAlignment.BottomLeft, Font = Theme.TitleFont(8.5f), Tag = "gold", UseMnemonic = false, AutoEllipsis = true };
    static ListView SaysList() => new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.None, MultiSelect = false, BorderStyle = BorderStyle.None, HideSelection = false };
    static Label Note(string text) => new() { Text = text, AutoSize = true, Tag = "muted", Padding = new Padding(0, 7, 6, 0), UseMnemonic = false };

    // ------------------------------------------------------------------ building

    /// The sheet under the toolbar: the "Day | Lines" switch, and the two views.
    Panel BuildSheet()
    {
        // ---- the step (or nothing) view
        var nodePage = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 6, 10, 6) };
        _anim.Width = 190;
        // (moving a step is the toolbar's "Move ▸")
        var animRow = _animRow = new ActionRow(Lbl("Plays"), _anim, _apply) { Folds = true, Tips = _tips, Padding = new Padding(0, 3, 0, 3) }.More(_importDay, _keep).More(_remove);
        var saysBox = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 2, 0, 0) };
        _says.Columns.Add("Conversation", 140); _says.Columns.Add("Line", 260);
        _openLine.Text = "All lines ›";
        // "All lines ›" at the right of the list's title (the list keeps the height)
        var saysHead = new Panel { Dock = DockStyle.Top, Height = 30 };
        _saysTitle.Dock = DockStyle.Fill;
        _openLine.Dock = DockStyle.Right;
        saysHead.Controls.Add(_saysTitle);
        saysHead.Controls.Add(_openLine);
        saysBox.Controls.Add(_says);
        saysBox.Controls.Add(saysHead);
        _report.Dock = DockStyle.Bottom; _report.Height = 0;
        _report.TextChanged += (_, _) => _report.Height = _report.TextLength == 0 ? 0 : 60;
        // docked last-to-first: the title, the facts, what it plays, where it stands, its rows; the lines fill the rest
        nodePage.Controls.Add(saysBox);
        nodePage.Controls.Add(_report);
        nodePage.Controls.Add(_standsRow);
        nodePage.Controls.Add(animRow);
        nodePage.Controls.Add(_nodeSub);
        nodePage.Controls.Add(_nodeTitle);
        saysBox.Resize += (_, _) => FitColumns(_says, 140);
        WireSays(_says);
        _says.SelectedIndexChanged += (_, _) => _openLine.Enabled = _says.SelectedItems.Count > 0;
        _openLine.Click += (_, _) => OpenSaid();
        _tips.SetToolTip(_openLine, "Shows the picked line among all the character's lines (the Lines view)");

        _nodeSub.IsLink = l => l == "Place" && StepPlace() != null;
        _nodeSub.LinkClicked += _ => { if (StepPlace() is { } p) ShowPlaceView(p.Key); };
        _whereNow.Cursor = Cursors.Hand;
        _whereNow.Click += (_, _) => { if ((StepPlace() ?? Day()?.Places.FirstOrDefault()) is { } p) ShowPlaceView(p.Key); };

        _placePage = BuildPlaceView();
        _rowPage = BuildRowView();

        var textPage = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8), Visible = false };
        textPage.Controls.Add(_details);
        _inspector.Controls.Add(nodePage);
        _inspector.Controls.Add(_placePage);
        _inspector.Controls.Add(_rowPage);
        _inspector.Controls.Add(textPage);

        // ---- the line editor beside the inspector (R5); on Lines the same editor is the Lines page's
        _editorHost.Controls.Add(_dialogue);
        _dialogue.EditorOnly = true;
        _editorHost.Paint += (_, e) => { using var p = new Pen(Theme.Mix(Theme.Back, Theme.Gold, .3f)); e.Graphics.DrawLine(p, 4, 4, 4, _editorHost.Height - 4); };

        // ---- the Move drawer (R7)
        BuildDrawer();

        _dialoguePage = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4) };
        var tagsPage = new Panel { Dock = DockStyle.Right, Width = 430, Padding = new Padding(4, 6, 4, 6), Visible = false };
        tagsPage.Controls.Add(_tags);
        var wherePage = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0) };
        wherePage.Controls.Add(_where);
        _where.PickOnly = true;
        _placeSide.Controls.Add(wherePage);
        _pages[0] = nodePage; _pages[1] = _dialoguePage; _pages[2] = textPage; _pages[3] = tagsPage; _pages[4] = wherePage;

        // Day: the inspector with the editor on its right; the drawer over both while it is open
        _dayBox.Controls.Add(_inspector);   // fill: added first, docked last
        _dayBox.Controls.Add(_editorHost);
        _dayBox.Controls.Add(_drawer);
        _dayBox.Resize += (_, _) => FitEditor();
        // Lines: the Lines page, with the tags in a panel on its right (Tags in its "⋯")
        var talkPage = new Panel { Dock = DockStyle.Fill, Visible = false };
        talkPage.Controls.Add(_dialoguePage);
        talkPage.Controls.Add(_tagsSplit);
        talkPage.Controls.Add(tagsPage);
        talkPage.Resize += (_, _) => PlaceTags();
        _dialogue.Layout += (_, _) => { if (_tagsOver) CoverList(); };
        _main[0] = _dayBox; _main[1] = talkPage;
        var box = new TabBox { Dock = DockStyle.Fill };
        foreach (var p in _main) box.Controls.Add(p);

        // the "Day | Lines" switch, and a line saying what the view is for
        var viewRow = new Panel { Dock = DockStyle.Top, Height = _tabs.Height + 10 };
        // side by side, not overlapping (an overlapped control is drawn under its neighbour in pictures)
        var switchBox = new Panel { Dock = DockStyle.Left, Width = _tabs.Width + 14 };
        _tabs.Location = new Point(0, 5);
        switchBox.Controls.Add(_tabs);
        viewRow.Controls.Add(_viewNote);
        viewRow.Controls.Add(switchBox);
        _tips.SetToolTip(_tabs, "Day: the inspector and the line editor above the timeline. Lines: every line the character says, in sections (Esc comes back to the day).");
        ViewNote(false);
        var lower = new Panel { Dock = DockStyle.Fill };
        lower.Controls.Add(box);
        lower.Controls.Add(viewRow);
        ApplyInspector();
        return lower;
    }

    /// The tags lie over the line list: the window is too narrow to put them beside it.
    bool _tagsOver;

    /// The tags beside the lines while the list and the editor keep their room; else over the list, under its search row,
    /// with the editor they go into still in sight.
    void PlaceTags()
    {
        if (_main[1] is not { } talk || _pages[3] is not { } tags || talk.ClientSize.Width <= 0) return;
        bool on = _dialogue.TagsShown, over = talk.ClientSize.Width - tags.Width - _tagsSplit.Width < Shell2.Metrics.Lines(this, 36);
        if (_tagsOver) over = talk.ClientSize.Width - _tagsWide - _tagsSplit.Width < Shell2.Metrics.Lines(this, 36);
        if (over != _tagsOver)
        {
            _tagsOver = over;
            if (over) { _tagsWide = tags.Width; tags.Dock = DockStyle.None; tags.BringToFront(); }
            else { tags.Width = _tagsWide; tags.Dock = DockStyle.Right; talk.Controls.SetChildIndex(tags, talk.Controls.Count - 1); }
        }
        _tagsSplit.Visible = on && !over;
        if (over) CoverList();
    }
    int _tagsWide;

    void CoverList()
    {
        var (talk, tags) = (_main[1], _pages[3]);
        var at = talk.RectangleToClient(_dialogue.RectangleToScreen(_dialogue.ListArea));
        if (tags.Bounds != at) tags.Bounds = at;
    }

    void ViewNote(bool lines) => _viewNote.Text = lines
        ? "Every line, in sections. The line editor is on the right; Esc comes back to the day."
        : "Click a step, a row's name on the timeline or a place: it shows here. A line you pick opens in the editor on the right.";

    void WireSays(ListView list)
    {
        list.SelectedIndexChanged += (_, _) => EditSaid(list, focus: false);
        list.DoubleClick += (_, _) => EditSaid(list, focus: true);
        list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; EditSaid(list, focus: true); } };
    }

    static void FitColumns(ListView list, int first)
    {
        if (list.Columns.Count < 2) return;
        list.Columns[0].Width = Math.Min(first, Math.Max(first * 3 / 4, list.ClientSize.Width / 2));
        list.Columns[1].Width = Math.Max(80, list.ClientSize.Width - list.Columns[0].Width - 4);
    }

    /// The editor takes about 45 % of the Day view (the design's guess: 55 / 45), at least 300 px, at most 620.
    void FitEditor()
    {
        int w = Math.Clamp(_dayBox.ClientSize.Width * 45 / 100, 300, 620);
        if (_editorHost.Width != w) _editorHost.Width = w;
    }

    Panel BuildPlaceView()
    {
        var page = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 6), Visible = false };
        _placeSays.Columns.Add("Label", 90); _placeSays.Columns.Add("Line", 300);
        var buttons = new ActionRow(_placeBack, _linesHere, _newLineHere) { Folds = true, Tips = _tips, Padding = new Padding(0, 3, 0, 3) }.More(_movePlace).More(_removePlace);
        var others = Kicker("OTHER PLACES");
        var lines = new Panel { Dock = DockStyle.Fill };
        lines.Controls.Add(_placeSays);
        lines.Controls.Add(_placeLinesTitle);
        // docked last-to-first
        page.Controls.Add(lines);
        page.Controls.Add(_otherPlaces);
        page.Controls.Add(others);
        page.Controls.Add(buttons);
        page.Controls.Add(_placeFacts);
        page.Controls.Add(_placeDetail);
        page.Controls.Add(_placeName);
        page.Controls.Add(_placeKicker);
        _otherTitle = others;
        lines.Resize += (_, _) => FitColumns(_placeSays, 90);
        WireSays(_placeSays);
        _linesHere.Click += (_, _) => { if (_placeKey != null) LinesHere(_placeKey); };
        _newLineHere.Click += (_, _) => { if (_placeKey != null) { _dialogue.AddLineAt(_placeKey); FillPlaceView(); } };
        _removePlace.Click += (_, _) => RemoveShownPlace();
        _movePlace.Click += (_, _) => OpenDrawer(MoveSide.Place);
        _placeBack.Click += (_, _) => ShowInspector(InspectorView.Step);
        _tips.SetToolTip(_linesHere, "The lines said at this place, in the line editor (a line to type over is added when it has none). Experimental: not tested in the game yet.");
        _tips.SetToolTip(_newLineHere, "Adds a line said at this place and opens it in the line editor");
        _tips.SetToolTip(_removePlace, "The character is no longer created here. Its schedule and its other places stay. Undo brings it back.");
        _tips.SetToolTip(_movePlace, "Move the character to a new location (the Move drawer)");
        return page;
    }
    Label? _otherTitle;

    Panel BuildRowView()
    {
        var page = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 6), Visible = false };
        _rowSteps.Columns.Add("When", 110); _rowSteps.Columns.Add("Plays", 220);
        _rowSays.Columns.Add("Conversation", 140); _rowSays.Columns.Add("Line", 260);
        var pin = new ActionRow(_rowBack, _always, _onlyHere) { Padding = new Padding(0, 3, 0, 3) };
        // the steps and the lines share what is left, side by side
        var lists = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        lists.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        lists.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        lists.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var steps = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 8, 0) };
        steps.Controls.Add(_rowSteps); steps.Controls.Add(Kicker("ITS STEPS"));
        var says = new Panel { Dock = DockStyle.Fill };
        says.Controls.Add(_rowSays); says.Controls.Add(Kicker("SAYS ON THIS ROW"));
        lists.Controls.Add(steps, 0, 0); lists.Controls.Add(says, 1, 0);
        page.Controls.Add(lists);
        page.Controls.Add(_rowPlaces);
        page.Controls.Add(Kicker("SHOWS AT"));
        page.Controls.Add(pin);
        page.Controls.Add(Kicker("PIN THIS ROW, WHATEVER THE STORY FLAGS"));
        page.Controls.Add(_rowSentence);
        page.Controls.Add(_rowName);
        page.Controls.Add(_rowKicker);
        steps.Resize += (_, _) => FitColumns(_rowSteps, 96);
        says.Resize += (_, _) => FitColumns(_rowSays, 140);
        WireSays(_rowSays);
        // a step of the row: selected on the timeline, the inspector shows it
        void PickStep()
        {
            if (_rowSteps.SelectedItems.Count == 0 || _rowSteps.SelectedItems[0].Tag is not int minute || _rowShown is not { } r) return;
            if (_session.Find(r.Schedule) is { } s && s != _current && s != _timeline.Pinned) return;
            SelectStep(r.Table, minute);
            ShowInspector(InspectorView.Step);
        }
        _rowSteps.DoubleClick += (_, _) => PickStep();
        _rowSteps.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; PickStep(); } };
        _always.Click += (_, _) => AlwaysUseRow();
        _rowBack.Click += (_, _) => ShowInspector(InspectorView.Step);
        _tips.SetToolTip(_always, "The character always uses this row, whatever the story flags, and every place that row goes with is always there (the row becomes the Default and the other rows go). Undo takes it back.");
        _tips.SetToolTip(_onlyHere, "Also take the character out of its other places.");
        _tips.SetToolTip(_rowSteps, "Double-click (or Enter) a step to select it on the timeline");
        return page;
    }

    void BuildDrawer()
    {
        var head = new Panel { Dock = DockStyle.Top, Height = 34 };
        var title = new Label { Text = "MOVE", AutoSize = true, Font = Theme.TitleFont(10f), Tag = "gold", Location = new Point(0, 8) };
        void PlaceSwitch() => _drawerSwitch.Location = new Point(Math.Max(64, title.Right + 8), 4);
        title.SizeChanged += (_, _) => PlaceSwitch(); PlaceSwitch();
        head.Controls.Add(title);
        head.Controls.Add(_drawerSwitch);
        head.Controls.Add(_drawerClose);
        _drawerSwitch.SelectedChanged += i => { if (_settingDrawer) return; _drawerSide = i == 0 ? MoveSide.Step : MoveSide.Place; ApplyDrawer(); PageShown(); };
        _drawerClose.Click += (_, _) => CloseDrawer();
        _tips.SetToolTip(_drawerClose, "Fold the Move drawer (Esc)");
        _tips.SetToolTip(_drawerSwitch, "This step: move the selected step to another time or row, or keep it in storage. New Location: put the character somewhere else in the game.");

        // ---- "This step": the step, where it goes, storage (everything the storage box had)
        static ActionRow Row(params Control[] cs) => new(cs) { Padding = new Padding(0, 2, 0, 2) };
        var timeRow = Row(Lbl("To time"), _moveTime);
        var moveRow = Row(Lbl("To row"), _moveRow, _moveGo);
        ActionRow.Align(timeRow, moveRow);
        var keepRow = Row(_drawerKeep, _drawerRemove, Note("or drag the node: this drawer opens by itself"));
        var storeHead = new Panel { Dock = DockStyle.Top, Height = 30 };
        storeHead.Controls.Add(new Label { Text = "drag a node out onto the timeline", Dock = DockStyle.Right, AutoSize = true, Tag = "muted", Padding = new Padding(0, 8, 0, 0) });
        storeHead.Controls.Add(_storageTitle);
        // storage's tools in three columns under the stored nodes: what it is, its box, its buttons
        ActionRow[] tools = [Row(Lbl("Length"), _length, Lbl("min")).Group(_placeHere, _binRemove), Row(Lbl("Animation"), _newAnim, _newNode), Row(Lbl("Imported"), _importedAnim, _newImported)];
        foreach (var t in tools) { t.Folds = true; t.Tips = _tips; }
        tools[2].More(_importAnim).More(_clearImports);
        ActionRow.Align(tools);
        var storeTools = new Panel { Dock = DockStyle.Bottom, Padding = new Padding(0, 4, 0, 0) };
        foreach (var t in tools) { storeTools.Controls.Add(t); t.BringToFront(); }
        // (one line each)
        void FitTools() => storeTools.Height = storeTools.Padding.Vertical + tools.Sum(t => t.Padding.Vertical + Shell2.Metrics.ButtonH(storeTools));
        storeTools.FontChanged += (_, _) => FitTools();
        FitTools();
        _length.Width = 142;   // with "min" as wide as the boxes under it
        // two columns (room at 1280 x 768): left, the step and where it goes; right, storage
        var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 12, 0) };
        left.Controls.Add(keepRow);
        left.Controls.Add(_movePlan);
        left.Controls.Add(moveRow);
        left.Controls.Add(timeRow);
        left.Controls.Add(_moveTitle);
        _movePlan.Height = 36;
        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(_bin);
        right.Controls.Add(storeTools);
        right.Controls.Add(storeHead);
        var cols = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        cols.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        cols.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        cols.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        cols.Controls.Add(left, 0, 0);
        cols.Controls.Add(right, 1, 0);
        _stepSide.Controls.Add(cols);

        for (int m = 0; m < Timeline.Day; m += 30) _moveTime.Items.Add(ScheduleEntry.Clock(m));
        _moveTime.TextChanged += (_, _) => { if (!_fillingMove) MovePlan(); };
        _moveRow.SelectedIndexChanged += (_, _) => { if (!_fillingMove) MovePlan(); };
        _moveTime.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; MoveIt(); } };
        _moveGo.Click += (_, _) => MoveIt();
        _drawerKeep.Click += (_, _) => KeepSelected();
        _drawerRemove.Click += (_, _) => RemoveSelected();
        _tips.SetToolTip(_moveTime, "The time to play the step at (hh:mm); the line under it says what will happen");
        _tips.SetToolTip(_moveRow, "The row (story table) to play it on");
        _tips.SetToolTip(_moveGo, "Does what dragging the node there does (the line above says what). Ctrl+Z takes it back.");

        _drawer.Controls.Add(_stepSide);
        _drawer.Controls.Add(_placeSide);
        _drawer.Controls.Add(head);
        _drawer.Paint += (_, e) => { using var p = new Pen(Theme.Mix(Theme.Back, Theme.Gold, .45f)); e.Graphics.DrawRectangle(p, 0, 0, _drawer.Width - 1, _drawer.Height - 1); };
    }

    // ------------------------------------------------------------------ the views

    /// Which inspector view shows (tests).
    internal InspectorView ShownInspector => _inspectorView;
    /// "Day" or "Lines" (tests).
    internal string ViewName => SubPages[_tabs.Selected];

    void ShowInspector(InspectorView v)
    {
        if (_inspectorView == v && (v != InspectorView.Step || _pages[0] == null)) { ApplyInspector(); return; }
        _inspectorView = v;
        ApplyInspector();
    }

    void ApplyInspector()
    {
        if (_pages[0] == null) return;
        _pages[0].Visible = !_asTextOn && _inspectorView == InspectorView.Step;
        _placePage.Visible = !_asTextOn && _inspectorView == InspectorView.Place;
        _rowPage.Visible = !_asTextOn && _inspectorView == InspectorView.Row;
        _pages[2].Visible = _asTextOn;
    }

    /// The Day view shows the schedule as text (true) or the inspector.
    void SetAsText(bool on)
    {
        _asTextOn = on;
        ApplyInspector();
    }

    /// The line editor goes where the view shows it: beside the inspector on Day, in the Lines page on Lines.
    void PlaceEditor(bool lines)
    {
        if (lines) CloseDrawer();   // the drawer is the day's: Lines shows in place of it
        var host = lines ? _dialoguePage : _editorHost;
        if (_dialogue.Parent != host) host.Controls.Add(_dialogue);
        _dialogue.EditorOnly = !lines;
        ViewNote(lines);
    }

    /// The line editor sits beside the inspector, editor side only (tests).
    internal bool EditorBesideInspector => _dialogue.Parent == _editorHost && _dialogue.EditorOnly && _editorHost.Visible;
    /// The line in the editor (tests).
    internal (string File, string Label)? EditorLine => _dialogue.EditedLine;

    /// A new character (or slot) is shown: the inspector starts on its step (or nothing) view.
    void CharacterShownInSheet()
    {
        _placeKey = null; _rowShown = null;
        ShowInspector(InspectorView.Step);
        _drawerSwitch.SetText(1, _current == null ? "New Location" : PeopleNames.Name(_current.Character) + " · New Location");
        if (_drawerOpen && _drawerSide == MoveSide.Step) FillMoveStep();
    }

    /// The place and row views follow the session (an edit, an undo, a move).
    void FillInspectorViews()
    {
        if (_placePage == null) return;
        if (_inspectorView == InspectorView.Place) FillPlaceView();
        else if (_inspectorView == InspectorView.Row) FillRowView();
        if (_drawerOpen && _drawerSide == MoveSide.Step) FillMoveStep();
    }

    /// Esc on the sheet: the drawer folds; Lines comes back to the day; a place or row view goes back to the step;
    /// a selected step is let go (nothing selected). False when there was nothing to do.
    bool EscapeSheet()
    {
        if (_searching) return false;
        if (_drawerOpen) { CloseDrawer(); return true; }
        if (_tabs.Selected == 1) { ShowPage(0); return true; }
        if (_inspectorView != InspectorView.Step) { ShowInspector(InspectorView.Step); return true; }
        if (_timeline.Selected != null) { _timeline.Select(null); return true; }
        return false;
    }

    /// Esc as the sheet takes it, outside a text box (tests).
    internal bool EscapeForTest() => EscapeSheet();

    /// The place the selected step stands at: the first place its row's flag gates, else the first place.
    DayPlace? StepPlace()
    {
        if (Day() is not { PlacesKnown: true } day || day.Places.Count == 0) return null;
        if (_timeline.Selected is { } seg && _timeline.SelectedSchedule == _current && day.Rows.FirstOrDefault(r => r.Table.Index == seg.Table.Index) is { Places.Count: > 0 } row) return row.Places[0];
        return day.Places[0];
    }

    /// After the step view was filled: its buttons, the place and row buttons, the drawer's step side.
    void AfterNode()
    {
        if (_placePage == null) return;
        bool has = _timeline.Selected != null && _timeline.SelectedSchedule != null;
        _drawerKeep.Enabled = has;
        // the step view: what it plays and its buttons; nothing selected: where it stands and its rows (4.1, 4.4)
        if (_animRow is { } row) foreach (Control c in row.Controls) if (c != _importDay && c != row.MoreButton) row.Show(c, has);
        _standsRow.Visible = !has;
        _drawerRemove.Enabled = _remove.Enabled;
        FillChips();
        _nodeSub.Invalidate();
        if (_drawerOpen && _drawerSide == MoveSide.Step) FillMoveStep();
    }

    /// "Where it stands" and "Rows": a button for each place and each row of the character's day (the keyboard's way
    /// to the place and row views; the mouse can also click the facts' Place or a row's name on the timeline).
    void FillChips()
    {
        var day = _current == null ? null : Day();
        var places = day?.Places.GroupBy(p => p.Key).Select(g => g.First()).ToList() ?? [];
        var rows = day?.Rows.Where(r => _timeline.TableFilter?.Invoke(_current!, r.Table) ?? true).ToList() ?? [];
        string sig = (_current?.Name ?? "") + "|" + string.Join(";", places.Select(p => p.Key + p.InGame + p.Unsaved)) + "|" + string.Join(";", rows.Select(r => r.Table.Index + (r.Area ?? r.Label)));
        if (sig == _chipsFor) return;
        _chipsFor = sig;
        Chips(_standsRow,
            ("Where it stands", places.Select(p => ("⌂ " + p.Where + (p.InGame ? "" : " · moved"), NpcDay.PlaceDetail(p), (Action)(() => ShowPlaceView(p.Key))))),
            ("Rows", rows.Select(r => (Short(r.Area ?? r.Label, 26), $"{r.Area ?? r.Label}: its condition, its steps and its lines", (Action)(() => ShowRowView(_current!, r.Table.Index))))));
    }

    /// Rows of a caption and its chips, in place of the ones that were there; more chips than fit go on under the first.
    /// A row without chips isn't shown.
    void Chips(Panel host, params (string Title, IEnumerable<(string Text, string Tip, Action Go)> Items)[] rows)
    {
        host.SuspendLayout();
        foreach (Control c in host.Controls.Cast<Control>().ToList()) { host.Controls.Remove(c); c.Dispose(); }
        List<ActionRow> made = [];
        foreach (var (title, items) in rows)
        {
            var chips = items.Select(i =>
            {
                var b = new Button { Text = i.Text, UseMnemonic = false };
                b.Click += (_, _) => i.Go();
                _tips.SetToolTip(b, i.Tip);
                return b;
            }).ToArray();
            if (chips.Length > 0) made.Add(new ActionRow([Note(title), .. chips]) { KeepAll = true, Padding = new Padding(0, 2, 0, 2) });
        }
        ActionRow.Align([.. made]);
        foreach (var r in made) { host.Controls.Add(r); r.BringToFront(); }
        Theme.Apply(host);
        host.ResumeLayout();
    }

    static string Short(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    // ---- the place view (4.2)

    /// Shows a place of the shown character in the inspector: its name, the detail under it, who else is placed there,
    /// the lines said there (picked: edited in the line editor beside it).
    internal void ShowPlaceView(string key)
    {
        if (_tabs.Selected != 0) _tabs.Selected = 0;
        CloseDrawer();
        _placeKey = key;
        ShowInspector(InspectorView.Place);
        FillPlaceView();
    }

    void FillPlaceView()
    {
        var day = _current == null ? null : Day();
        var places = day?.Places.GroupBy(p => p.Key).Select(g => g.First()).ToList() ?? [];
        var p = _placeKey == null ? null : places.FirstOrDefault(x => x.Key == _placeKey);
        _placeSays.BeginUpdate();
        _placeSays.Items.Clear();
        if (p == null || day == null)
        {
            _placeKicker.Text = "PLACE";
            _placeName.Text = _current == null ? "No character chosen" : "This place is gone";
            _placeDetail.Text = _current == null ? "" : "It was moved or undone. Pick another place, or press Esc.";
            _placeFacts.Facts = [];
            _placeSays.EndUpdate();
            _linesHere.Enabled = _newLineHere.Enabled = _removePlace.Enabled = false;
            Chips(_otherPlaces);
            return;
        }
        _placeKicker.Text = $"PLACE · {places.IndexOf(p) + 1} OF {places.Count}";
        _placeName.Text = p.Where;
        _placeDetail.Text = NpcDay.PlaceDetail(p);
        _tips.SetToolTip(_placeName, $"{p.Placement.Scene}, instance {p.Placement.Hash}" + (p.Placement.Gate != null ? $"; Presence {p.Placement.Gate.Exact}" : "; no Presence: always created"));
        var others = OthersAt(p);
        var facts = new List<(string, string)>
        {
            ("Row", p.Table == null ? "no story row's flag gates it: it shows with every row" : p.Table.Index < 0 ? "Default" : p.Table.FriendlyLabel),
            ("Also here", others.Count == 0 ? "nobody else is placed here" : string.Join(", ", others.Take(6)) + (others.Count > 6 ? $" and {others.Count - 6} more" : "")),
            ("Says", p.Lines == null ? "its usual talk (no lines of its own here)" : $"{p.Lines.Lines.Count} line{(p.Lines.Lines.Count == 1 ? "" : "s")} of its own here"),
        };
        _placeFacts.Facts = facts;
        var lines = _dialogue.LinesAtPlace(p.Key);
        for (int i = 0; i < lines.Count; i++) _placeSays.Items.Add(new ListViewItem([lines[i].Label, lines[i].Preview]) { Tag = (p.Key, i) });
        _placeSays.EndUpdate();
        _placeSays.BackColor = Theme.Back; _placeSays.ForeColor = Theme.Text;
        _placeLinesTitle.Text = lines.Count == 0 ? "LINES AT THIS PLACE · EXPERIMENTAL: none of its own (Lines here adds one)" : $"LINES AT THIS PLACE · EXPERIMENTAL ({lines.Count})";
        bool own = _current is { InPack: false };
        _linesHere.Enabled = _newLineHere.Enabled = own;
        _removePlace.Enabled = own && _session.Places.Ready;
        Chips(_otherPlaces, ("Go to", places.Where(x => x.Key != p.Key).Select(x => ("⌂ " + x.Where, NpcDay.PlaceDetail(x), (Action)(() => ShowPlaceView(x.Key))))));
        if (_otherTitle != null) _otherTitle.Visible = places.Count > 1;
    }

    /// The plain names of the other characters placed at the same place (by its name), the shown one left out.
    List<string> OthersAt(DayPlace p)
    {
        if (_placements is not { } all || _current == null) return [];
        return all.Where(kv => kv.Key != _current.Character && kv.Value.Any(x => x.Where == p.Where)).Select(kv => PeopleNames.Name(kv.Key)).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// "Lines here": the place view, its first line in the line editor (one to type over is added when it has none).
    /// False when the shown character has no such place.
    bool LinesHere(string key)
    {
        if (_current == null || Day()?.PlaceByKey(key) == null) return false;
        ShowPlaceView(key);
        _dialogue.ShowPlace(key);
        FillPlaceView();
        return true;
    }

    /// "Remove this place" (tests drive it): the character is no longer created there; one undo step.
    internal EditOutcome? RemoveShownPlace()
    {
        if (_current is not { InPack: false } s || _placeKey == null || Day()?.PlaceByKey(_placeKey) is not { } p) return null;
        var o = _session.RemovePlacement(s, p.Placement.Id);
        PlacesReported(o);
        if (o.Ok) { _placeKey = null; ShowInspector(InspectorView.Step); }
        return o;
    }

    internal string PlaceViewName => _placeName.Text;
    internal string PlaceViewDetail => _placeDetail.Text;
    internal IReadOnlyList<(string Label, string Value)> PlaceViewFacts => _placeFacts.Facts;
    internal IReadOnlyList<string> PlaceViewLines => _placeSays.Items.Cast<ListViewItem>().Select(i => i.SubItems[1].Text).ToList();
    /// Picks a line of a list in the inspector as a click does (tests): 0 the step's "Says on this row", 1 the place's
    /// lines, 2 the row's.
    internal void PickInspectorLine(int list, int index)
    {
        var l = list switch { 1 => _placeSays, 2 => _rowSays, _ => _says };
        if (index < 0 || index >= l.Items.Count) return;
        l.SelectedIndices.Clear();
        l.Items[index].Selected = true;
    }

    // ---- the row view (4.3)

    /// Shows a row (schedule table) in the inspector: its condition in words, "Always use it", the places that show
    /// with it, its steps and the lines it says.
    internal void ShowRowView(CharacterSchedule s, int table)
    {
        if (_tabs.Selected != 0) _tabs.Selected = 0;
        CloseDrawer();
        _rowShown = (s.Name, table);
        ShowInspector(InspectorView.Row);
        FillRowView();
    }

    void FillRowView()
    {
        var s = _rowShown is { } r ? _session.Find(r.Schedule) : null;
        var t = s?.Tables.FirstOrDefault(x => x.Index == _rowShown!.Value.Table);
        _rowSteps.BeginUpdate(); _rowSteps.Items.Clear();
        _rowSays.BeginUpdate(); _rowSays.Items.Clear();
        try
        {
            if (s == null || t == null || Day(s) is not { } day)
            {
                _rowKicker.Text = "ROW"; _rowName.Text = "This row is gone"; _rowSentence.Text = "It was undone or swapped away. Pick another row, or press Esc.";
                _always.Enabled = _onlyHere.Enabled = false;
                Chips(_rowPlaces);
                return;
            }
            var row = day.Rows.First(x => x.Table.Index == t.Index);
            int pos = s.Tables.IndexOf(t);
            _rowKicker.Text = t.Index < 0 ? $"ROW · DEFAULT · 1 OF {s.Tables.Count}" : $"ROW · STORY TABLE {pos + 1} OF {s.Tables.Count}";
            _rowName.Text = row.Area ?? row.Label;
            _rowSentence.Text = NpcDay.RowSentence(t);
            _tips.SetToolTip(_rowSentence, t.Condition is { } flag ? $"Story flag: {flag}{(t.Reverse ? " (not set)" : "")}" : "The Default row has no flag");
            var mine = _placements?.GetValueOrDefault(s.Character) ?? [];
            var home = ScheduleSession.HomeOf(t, mine).Select(p => p.Where).Distinct().ToList();
            _always.Text = home.Count > 0 ? $"Always at {string.Join(" and ", home)}" : "Always use it";
            _always.Enabled = !s.InPack && _session.Places.Ready;
            _onlyHere.Enabled = _always.Enabled && home.Count > 0;
            Chips(_rowPlaces, ("Shows at", row.Places.Select(p => ("⌂ " + p.Where, NpcDay.PlaceDetail(p), (Action)(() => ShowPlaceView(p.Key))))));
            if (row.Places.Count == 0) { var none = new ActionRow(Note("No place goes with this row's flag: it plays wherever the character stands.")); _rowPlaces.Controls.Add(none); Theme.Apply(none); }
            foreach (var seg in Timeline.Segments(t))
                _rowSteps.Items.Add(new ListViewItem([$"{ScheduleEntry.Clock(seg.Start)}–{ScheduleEntry.Clock(seg.End)}", Facts(s.Character)?.BoundClip(seg.Entry.Animation) ?? seg.Entry.Animation]) { Tag = seg.Start % Timeline.Day });
            foreach (var (conv, file, label, text) in _dialogue.LinesOfRow(s.Character, s.Name, t.Index))
                _rowSays.Items.Add(new ListViewItem([conv, text]) { Tag = (file, label), ToolTipText = label });
        }
        finally
        {
            _rowSteps.EndUpdate(); _rowSays.EndUpdate();
            foreach (var l in new[] { _rowSteps, _rowSays }) { l.BackColor = Theme.Back; l.ForeColor = Theme.Text; }
        }
    }

    /// "Always use it" / "Always at …" with the row shown (tests drive it).
    internal EditOutcome? AlwaysUseRow(bool? onlyHere = null)
    {
        if (onlyHere is { } oh) _onlyHere.Checked = oh;
        if (_rowShown is not { } r || _session.Find(r.Schedule) is not { InPack: false } s || s.Tables.All(t => t.Index != r.Table)) return null;
        var mine = _placements?.GetValueOrDefault(s.Character) ?? [];
        var t = s.Tables.First(x => x.Index == r.Table);
        bool only = _onlyHere.Checked && ScheduleSession.HomeOf(t, mine).Count > 0;
        var o = _session.ForceTable(s, r.Table, only);
        Show(o);
        // the row became the Default (index -1): the view follows it
        if (o.Ok) _rowShown = (s.Name, -1);
        FillRowView();
        return o;
    }

    internal string RowViewName => _rowName.Text;
    internal string RowViewSentence => _rowSentence.Text;
    internal IReadOnlyList<string> RowViewSteps => _rowSteps.Items.Cast<ListViewItem>().Select(i => i.SubItems[0].Text + " " + i.SubItems[1].Text).ToList();
    internal IReadOnlyList<string> RowViewLines => _rowSays.Items.Cast<ListViewItem>().Select(i => i.SubItems[1].Text).ToList();

    // ------------------------------------------------------------------ the Move drawer (R7)

    internal bool DrawerOpen => _drawerOpen;
    internal MoveSide DrawerSide => _drawerSide;

    /// Opens the Move drawer over the inspector and the editor, on one of its sides (the Day view shows first).
    internal void OpenDrawer(MoveSide side)
    {
        if (_tabs.Selected != 0) _tabs.Selected = 0;
        _drawerSide = side;
        _drawerOpen = true;
        _settingDrawer = true;
        try { _drawerSwitch.Selected = side == MoveSide.Step ? 0 : 1; }
        finally { _settingDrawer = false; }
        ApplyDrawer();
        PageShown();
    }

    internal void CloseDrawer()
    {
        if (!_drawerOpen) return;
        _drawerOpen = false;
        ApplyDrawer();
        RefreshText();
    }

    void ApplyDrawer()
    {
        _drawer.Visible = _drawerOpen;
        _inspector.Visible = _editorHost.Visible = !_drawerOpen;
        _stepSide.Visible = _drawerSide == MoveSide.Step;
        _placeSide.Visible = _drawerSide == MoveSide.Place;
        if (_drawerOpen) _drawer.BringToFront();
        if (_drawerOpen && _drawerSide == MoveSide.Step) FillMoveStep();
        StorageTitles();
    }

    sealed record RowItem(ScheduleTable T, string Text) { public override string ToString() => Text; }

    /// The drawer's "This step" side: the selected step, its time and row to move it to.
    void FillMoveStep()
    {
        var seg = _timeline.Selected; var s = _timeline.SelectedSchedule;
        bool has = seg != null && s != null;
        _fillingMove = true;
        try
        {
            _moveTime.Enabled = _moveRow.Enabled = has;
            if (!has)
            {
                _moveTitle.Text = "No step selected: click one on the timeline to move it. Storage is below.";
                _moveRow.Items.Clear();
                _movePlan.Text = "";
                _moveGo.Enabled = false;
                return;
            }
            var day = Day(s!);
            string rowName = day?.Rows.FirstOrDefault(r => r.Table.Index == seg!.Table.Index) is { } dr ? dr.Area ?? dr.Label : seg!.Table.FriendlyLabel;
            _moveTitle.Text = $"{Facts(s!.Character)?.BoundClip(seg!.Entry.Animation) ?? seg.Entry.Animation} · {ScheduleEntry.Clock(seg.Start)} – {ScheduleEntry.Clock(seg.End)} · {rowName}";
            string key = s.Name + "|" + seg.Table.Index + "|" + seg.Start;
            if (_moveFor != key)
            {
                _moveFor = key;
                _moveRow.Items.Clear();
                foreach (var t in s.Tables.Where(t => _timeline.TableFilter?.Invoke(s, t) ?? true))
                    _moveRow.Items.Add(new RowItem(t, day?.Rows.FirstOrDefault(r => r.Table.Index == t.Index) is { } r ? r.Area ?? r.Label : t.FriendlyLabel));
                _moveRow.SelectedItem = _moveRow.Items.OfType<RowItem>().FirstOrDefault(i => i.T.Index == seg.Table.Index);
                _moveTime.Text = ScheduleEntry.Clock(seg.Start);
            }
        }
        finally { _fillingMove = false; }
        MovePlan();
    }
    string? _moveFor;

    /// What "Move it" would do, said under the time and row (the drag's own hint); null when it can't.
    DropPlan? MovePlan()
    {
        DropPlan? plan = null;
        string why = "";
        if (_timeline.SelectedKey is { } key && _timeline.SelectedSchedule is { } s && _timeline.Lift(key) is { } drag && _moveRow.SelectedItem is RowItem row)
        {
            int? minute = null;
            try { minute = ScheduleCli.ParseClock(_moveTime.Text.Trim()); } catch (Exception e) when (e is FormatException or ArgumentException or OverflowException) { why = "Type a time of day as hh:mm (21:00)."; }
            if (minute is { } m)
            {
                plan = _session.PlanDrop(s, row.T.Index, m, drag.Node, DropKeys.ToTheMinute, 0, key);
                why = plan == null ? "That row has no step there to put it in." : plan.Nothing ? "That is where it is now." : plan.Hint;
            }
        }
        _movePlan.Text = why;
        _tips.SetToolTip(_movePlan, why);
        _moveGo.Enabled = plan is { Nothing: false };
        return plan is { Nothing: false } ? plan : null;
    }

    /// "Move it": the selected step to the time and row picked, as dragging the node there does.
    void MoveIt()
    {
        if (_timeline.SelectedKey is not { } key || _timeline.Lift(key) is not { } drag || MovePlan() is not { } plan) return;
        _moveFor = null;
        _timeline.Reveal(plan.Start);
        Show(_session.Place(plan, drag.Node, key), (plan.Schedule, plan.Table, plan.Start), plan.Lands);
    }

    /// "Move it" with a time and a row (tests): false when it can't (the plan line says why).
    internal bool MoveStepTo(int table, int minute)
    {
        if (!_drawerOpen || _drawerSide != MoveSide.Step) OpenDrawer(MoveSide.Step);
        _moveRow.SelectedItem = _moveRow.Items.OfType<RowItem>().FirstOrDefault(i => i.T.Index == table);
        _moveTime.Text = ScheduleEntry.Clock(minute);
        if (MovePlan() == null) return false;
        int before = _session.Pending.Count;
        MoveIt();
        return _session.Pending.Count > before;
    }

    internal string MovePlanText => _movePlan.Text;
    internal string MoveStepTitle => _moveTitle.Text;
    internal string DrawerPlaceSideText => _drawerSwitch.Items[1];
    internal string MoveButtonText => _storageBtn.Text;
}
