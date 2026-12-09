using System.Diagnostics;
using OotModStudio.Dialogue;
using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// The search and replace page of the Schedules tab: "words" in quotes in the Characters box find that term in every
/// line of the text "Text from" shows, and replace it in one line or many. Its rows are grouped by character, then by
/// when the line is said (the Lines page's words); lines in no character's file come last under "No speaker"; the
/// names above text boxes are never listed; lines the player swap wrote are listed unticked ("written by the swap");
/// a line whose text comes from a mod says "from &lt;mod&gt;". Replacing puts the new text in the text layer as any edit
/// does: nothing is written until Save text, and Replace all is ONE pending change (one Undo step).
/// The search runs off the UI thread; a newer term (or option) wins over one still running; a count shows meanwhile.
internal sealed class SearchReplacePanel : UserControl
{
    readonly SchedulePanel _host;

    // header
    readonly Label _mark = new() { Text = "“ ”", TextAlign = ContentAlignment.MiddleCenter, Tag = "gold" };
    readonly Label _title = new() { Tag = "gold", AutoEllipsis = true, UseMnemonic = false };
    readonly Label _sub = new() { Tag = "muted", AutoEllipsis = true, UseMnemonic = false };
    readonly Label _where = new() { Tag = "muted", AutoEllipsis = true, UseMnemonic = false };
    readonly Button _undo = new() { Text = "↶", AccessibleName = "Undo" };
    readonly Button _redo = new() { Text = "↷", AccessibleName = "Redo" };
    readonly Button _pending = new() { Text = "● 0 pending ▾" };
    readonly Button _save = new() { Text = "Save text", Tag = "primary" };
    // options
    readonly Label _withLabel = new() { Text = "Replace with", TextAlign = ContentAlignment.MiddleLeft };
    readonly TextBox _with = new() { BorderStyle = BorderStyle.FixedSingle };
    readonly ToggleSwitch _case = new() { Size = new Size(34, 18), AccessibleName = "Match case" };
    readonly Label _caseLabel = new() { Text = "Match case", TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand };
    readonly ToggleSwitch _whole = new() { Size = new Size(34, 18), AccessibleName = "Whole word" };
    readonly Label _wholeLabel = new() { Text = "Whole word", TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand };
    readonly Button _replace = new() { Text = "Replace" };
    readonly Button _replaceAll = new() { Text = "Replace all ticked (0)", Tag = "primary" };
    // after a replace
    readonly Panel _banner = new() { Visible = false };
    readonly Label _bannerText = new() { AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
    readonly Button _bannerUndo = new() { Text = "↶ Undo" };
    // the list
    readonly Label _heads = new() { Tag = "muted", UseMnemonic = false };
    readonly SearchResultsList _list = new();
    readonly Label _foot = new() { Tag = "muted", AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
    // no results
    readonly Panel _none = new() { Visible = false };
    readonly Label _noneTitle = new() { TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false };
    readonly Label _noneSub = new() { Tag = "muted", TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false };
    readonly Button _noneOff = new();
    readonly Button _noneBack = new() { Text = "‹ Back to characters" };
    readonly OwnedToolTip _tips = new();
    readonly System.Windows.Forms.Timer _progress = new() { Interval = 120 };

    string _term = "";
    int _gen;
    volatile int _read;
    volatile int _whenDone, _whenTotal;
    int _total;
    IReadOnlyList<SearchHit> _hits = [];
    Dictionary<SearchHit, ReplacePreview> _previews = new(ReferenceEqualityComparer.Instance);
    bool _running;
    DialogueSearch? _search;
    ISearchLines? _lines;

    /// How long the last search and the last preview took (ms), and how many lines the search read.
    internal long LastSearchMs { get; private set; }
    internal long LastPreviewMs { get; private set; }
    internal int LinesRead => _total;
    internal bool Running => _running;
    internal string Term => _term;
    internal IReadOnlyList<SearchHit> Hits => _hits;
    internal IReadOnlyList<SearchResultsList.Row> Rows => _list.RowsShown;
    internal string ReplaceWith { get => _with.Text; set => _with.Text = value; }
    internal ToggleSwitch MatchCase => _case;
    internal ToggleSwitch WholeWord => _whole;
    internal string ReplaceText => _replace.Text;
    internal string ReplaceAllText => _replaceAll.Text;
    internal bool BannerShown => _banner.Visible;
    internal string BannerText => _bannerText.Text;
    internal string FootText => _foot.Text;
    internal string TitleText => _title.Text;
    internal string SubText => _sub.Text;
    internal bool NoResultsShown => _none.Visible;
    internal string NoResultsText => _noneTitle.Text + " " + _noneSub.Text;
    internal SearchResultsList ResultsList => _list;

    public SearchReplacePanel(SchedulePanel host)
    {
        _host = host;
        Font = Theme.UiFont(9);
        _title.Font = Theme.TitleFont(13f);
        _mark.Font = Theme.TitleFont(13f);
        _noneTitle.Font = Theme.TitleFont(12f);
        _whole.Checked = true;          // owner-approved guess: Whole word on, Match case off
        Controls.AddRange([_mark, _title, _sub, _where, _undo, _redo, _pending, _save, _withLabel, _with, _case, _caseLabel, _whole, _wholeLabel, _replace, _replaceAll, _banner, _heads, _list, _foot, _none]);
        _banner.Controls.AddRange([_bannerText, _bannerUndo]);
        _none.Controls.AddRange([_noneTitle, _noneSub, _noneOff, _noneBack]);
        _heads.Text = "WHO · WHEN";

        _undo.Click += (_, _) => { _host.Undo(); };
        _redo.Click += (_, _) => { _host.Redo(); };
        _pending.Click += (_, _) => _host.ShowPendingMenu(_pending);
        _save.Click += (_, _) => _host.SaveFromSearch();
        _with.TextChanged += (_, _) => { _banner.Visible = false; _list.ClearReplaced(); Preview(); LayoutAll(); };
        _case.CheckedChanged += (_, _) => Search(_term);
        _whole.CheckedChanged += (_, _) => Search(_term);
        _caseLabel.Click += (_, _) => _case.Checked = !_case.Checked;
        _wholeLabel.Click += (_, _) => _whole.Checked = !_whole.Checked;
        _replace.Click += (_, _) => ReplaceSelected();
        _replaceAll.Click += (_, _) => ReplaceAllTicked();
        _bannerUndo.Click += (_, _) => { _host.Undo(); _banner.Visible = false; Search(_term); LayoutAll(); };
        _noneBack.Click += (_, _) => _host.BackToCharacters();
        _noneOff.Click += (_, _) => { if (_whole.Checked) _whole.Checked = false; else if (_case.Checked) _case.Checked = false; };
        _list.TicksChanged += UpdateCounts;
        _list.FitRequested += row => _ = FitRow(row);
        _list.Opened += row => OpenRow(row);
        _list.SelectionChanged += UpdateCounts;
        _progress.Tick += (_, _) => { if (_running) ShowRunning(); };

        _tips.SetToolTip(_with, "What the term becomes. Empty: the term is taken out (the buttons say Remove).");
        _tips.SetToolTip(_case, "On: \"Link\" finds Link, not link.");
        _tips.SetToolTip(_caseLabel, "On: \"Link\" finds Link, not link.");
        _tips.SetToolTip(_whole, "On: a match is a whole word (\"Link\" doesn't find \"Linked\").");
        _tips.SetToolTip(_wholeLabel, "On: a match is a whole word (\"Link\" doesn't find \"Linked\").");
        _tips.SetToolTip(_replace, "Replace the term in the selected line. Nothing is written until Save text; Ctrl+Z takes it back.");
        _tips.SetToolTip(_replaceAll, "Replace the term in every ticked line, as one change: one Ctrl+Z takes it all back. Nothing is written until Save text (Ctrl+Enter).");
        _tips.SetToolTip(_save, "Save the edited lines into your text layer (and schedule edits into the mod for edits).");
        _tips.SetToolTip(_undo, "Undo (Ctrl+Z)");
        _tips.SetToolTip(_redo, "Redo (Ctrl+Y)");
        Theme.Apply(this);
        Theme.Changed += OnTheme;
        OnTheme();
        LayoutAll();
    }

    void OnTheme()
    {
        if (IsDisposed) return;
        _banner.BackColor = Theme.Mix(Theme.Surface, Theme.Good, 0.18f);
        _bannerText.ForeColor = Theme.Text;
        _mark.ForeColor = Theme.Gold;
        _mark.BackColor = Theme.Surface;
        Invalidate(true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // the term's mark is framed in gold, as the character's portrait is
        using var p = new Pen(Theme.GoldSolid);
        e.Graphics.DrawRectangle(p, Rectangle.Inflate(_mark.Bounds, 1, 1));
        if (_banner.Visible) { using var g = new Pen(Theme.Good); e.Graphics.DrawRectangle(g, Rectangle.Inflate(_banner.Bounds, 1, 1)); }
    }

    /// Stops a search under way (the page was left).
    internal void Stop() { _gen++; _running = false; _progress.Stop(); }

    internal void FocusResults() => _list.Focus();
    internal void JumpTo(string who) => _list.JumpTo(who);

    /// The tab's pending changes changed: the counts and the Save button follow.
    internal void PendingChanged()
    {
        if (IsDisposed) return;
        var p = _host.Session.Pending;
        _pending.Text = $"● {p.Count} pending ▾";
        _pending.Visible = p.Count > 0;
        _undo.Enabled = p.CanUndo; _redo.Enabled = p.CanRedo;
        _save.Text = _host.SaveText;
        _save.Enabled = _host.SaveEnabled;
        LayoutAll();
    }

    // ------------------------------------------------------------------ searching

    /// Finds <paramref name="term"/> in every line, off the UI thread; a newer call wins over one still running.
    internal void Search(string term)
    {
        _term = term;
        int gen = ++_gen;
        _banner.Visible = false;
        _title.Text = $"All dialogue: “{term}”";
        var lines = _host.Lines;
        if (lines.Session.Store is not { } store || !lines.Loaded)
        {
            // the text isn't read yet (the Lines page was never shown): read it, then search
            _running = true;
            _foot.Text = "Reading the game's text…";
            _sub.Text = "";
            lines.EnsureLoaded();
            WaitThen(gen, () => lines.Loaded, () => Search(term));
            return;
        }
        var options = new SearchOptions(_case.Checked, _whole.Checked, SearchText.Shown);
        // the lines characters say at places (schedule data) are read with the text (on this thread: the session is the window's)
        IReadOnlyList<PlaceLineAt> places;
        try { places = _host.Session.AllPlaceLines(); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException) { places = []; }
        var source = new AllDialogueLines(store, lines.Index, lines.Session.LoadedMod, places);
        _lines = source;
        _search = new DialogueSearch(source, lines.Session.Measure);
        var search = _search;
        _total = source.Count;
        _read = 0;
        _whenDone = _whenTotal = 0;
        _running = true;
        ShowRunning();
        _progress.Start();
        var counting = new CountingLines(source, () => Interlocked.Increment(ref _read));
        var countSearch = new DialogueSearch(counting, lines.Session.Measure);
        var index = lines.Index;
        Task.Run(() =>
        {
            var clock = Stopwatch.StartNew();
            // the first search of a text works out once when every line is said: that counts up too
            AllDialogueLines.SituationsOf(store, index, (n, all) => { if (gen == _gen) { _whenTotal = all; _whenDone = n; } });
            var found = countSearch.Find(term, options);
            return (found, clock.ElapsedMilliseconds);
        }).ContinueWith(t =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (gen != _gen || IsDisposed) return;      // a newer term (or option) is under way: this one is dropped
                    _running = false;
                    _progress.Stop();
                    if (!t.IsCompletedSuccessfully) { _foot.Text = "The search failed: " + t.Exception?.GetBaseException().Message; return; }
                    LastSearchMs = t.Result.ElapsedMilliseconds;
                    _hits = t.Result.found;
                    _list.SlotOf = _host.SlotOfLine;
                    _list.SetHits(_hits, RegionOf);
                    _host.HitsCounted(_list.Counts);
                    Preview();
                    ShowCounts();
                    LayoutAll();
                });
            }
            catch (InvalidOperationException) { }
        }, TaskScheduler.Default);
    }

    /// Runs <paramref name="then"/> once <paramref name="ready"/> holds (polled on this thread), unless a newer search started.
    void WaitThen(int gen, Func<bool> ready, Action then)
    {
        var timer = new System.Windows.Forms.Timer { Interval = 200 };
        timer.Tick += (_, _) =>
        {
            if (gen != _gen || IsDisposed) { timer.Dispose(); return; }
            if (!ready()) return;
            timer.Dispose();
            then();
        };
        timer.Start();
    }

    void ShowRunning()
    {
        int whenAll = _whenTotal, whenDone = _whenDone;
        _foot.Text = whenAll > 0 && whenDone < whenAll && _read == 0
            ? $"Searching… first working out when each line is said: {whenDone:N0} of {whenAll:N0} characters (once for this text)"
            : _total > 0 ? $"Searching… {Math.Min(_read, _total):N0} of {_total:N0} lines" : "Searching…";
        if (ProgressShown.Count == 0 || ProgressShown[^1] != _foot.Text) ProgressShown.Add(_foot.Text);
    }

    /// Every progress line the page showed while searching, in order (tests: the seam the progress is read through).
    internal List<string> ProgressShown { get; } = [];

    string? RegionOf(string actor) => _host.RegionOf(actor);

    /// What the replacement would make of each hit, and which would run off the text box (off the UI thread too: a
    /// newer replacement wins).
    void Preview()
    {
        string with = _with.Text;
        var hits = _hits;
        var search = _search;
        int gen = _gen;
        if (search == null || hits.Count == 0) { _previews = new(ReferenceEqualityComparer.Instance); _list.SetPreviews(_previews, with.Length > 0 ? with : null); UpdateCounts(); return; }
        Task.Run(() =>
        {
            var clock = Stopwatch.StartNew();
            var list = search.Preview(hits, with);
            return (list, clock.ElapsedMilliseconds);
        }).ContinueWith(t =>
        {
            if (IsDisposed || !IsHandleCreated || !t.IsCompletedSuccessfully) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (gen != _gen || with != _with.Text || IsDisposed) return;
                    LastPreviewMs = t.Result.ElapsedMilliseconds;
                    _previews = t.Result.list.ToDictionary(p => p.Hit, p => p, ReferenceEqualityComparer.Instance as IEqualityComparer<SearchHit> ?? EqualityComparer<SearchHit>.Default);
                    _list.SetPreviews(_previews, with.Length > 0 || _list.ShowRemoval ? with : null);
                    UpdateCounts();
                });
            }
            catch (InvalidOperationException) { }
        }, TaskScheduler.Default);
    }

    /// Waits for the search and the preview under way (tests: the page as it will be).
    internal bool Settle(int ms = 60000)
    {
        var end = Environment.TickCount64 + ms;
        string with = _with.Text;
        while (Environment.TickCount64 < end)
        {
            Application.DoEvents();
            if (!_running && (_hits.Count == 0 || _previews.Count == _hits.Count && _list.PreviewFor == (with.Length > 0 ? with : null))) return true;
            Thread.Sleep(10);
        }
        return false;
    }

    void ShowCounts()
    {
        int chars = _hits.Select(h => h.Line.Character).Distinct(StringComparer.Ordinal).Count();
        string from = _host.Lines.TextSourceLabel.Replace(" ▾", "");
        _sub.Text = $"{_hits.Count:N0} line{(_hits.Count == 1 ? "" : "s")} in {chars} {(chars == 1 ? "character" : "characters")} · read from {from}";
        _where.Text = "Text saves to your text layer · schedule edits to " + (_host.WorkingModName ?? "the mod you choose") + " (Into, at the top)";
        bool none = _hits.Count == 0 && !_running;
        _none.Visible = none;
        _list.Visible = _heads.Visible = !none;
        if (none)
        {
            _noneTitle.Text = $"No line says “{_term}”.";
            _noneSub.Text = $"Searched {_total:N0} lines as \"{from}\" shows them · Match case {(_case.Checked ? "on" : "off")} · Whole word {(_whole.Checked ? "on" : "off")}";
            _noneOff.Text = _whole.Checked ? "Turn off Whole word" : _case.Checked ? "Turn off Match case" : "";
            _noneOff.Visible = _whole.Checked || _case.Checked;
            _foot.Text = "";   // the search is done: no "Searching… 0 of N" left under the no-results page
        }
        UpdateCounts();
        PendingChanged();
    }

    void UpdateCounts()
    {
        int ticked = _list.TickedCount;
        bool remove = _with.Text.Length == 0;
        _replace.Text = remove ? "Remove" : "Replace";
        _replaceAll.Text = remove ? $"Remove from all ticked ({ticked})" : $"Replace all ticked ({ticked})";
        _replace.Enabled = _list.SelectedHit != null && Preview(_list.SelectedHit) is { After: not null };
        _replaceAll.Enabled = ticked > 0 && !_running;
        if (!_running && _hits.Count > 0)
            _foot.Text = _with.Text.Length == 0 && !_banner.Visible
                ? $"{_hits.Count:N0} lines found · Space ticks the selected row · a character's tick box ticks all its lines · Ctrl+Enter replaces all ticked"
                : $"{ticked} of {_hits.Count:N0} ticked · nothing is written until Save text · Replace all is one step that Ctrl+Z takes back";
        LayoutAll();
    }

    ReplacePreview? Preview(SearchHit h) => _previews.TryGetValue(h, out var p) ? p : null;

    // ------------------------------------------------------------------ replacing

    void ReplaceSelected()
    {
        if (_list.SelectedHit is not { } h || Preview(h) is not { After: not null } p) return;
        Apply([p], 1);
    }

    /// Every ticked row's replacement as ONE pending change (one Undo step).
    internal void ReplaceAllTicked()
    {
        var chosen = _list.Ticked.Select(Preview).OfType<ReplacePreview>().Where(p => p.After != null).ToList();
        if (chosen.Count == 0) return;
        Apply(chosen, chosen.Count);
    }

    void Apply(List<ReplacePreview> chosen, int n)
    {
        if (_search == null) return;
        var entry = _search.Apply(chosen, _term, _with.Text, _host.Session.Pending, _host.Session, out var refused);
        if (entry == null) { _foot.Text = "Nothing was replaced: " + refused; return; }
        _host.Lines.TextChangedByHistory();
        _list.MarkReplaced(chosen);
        string verb = _with.Text.Length == 0 ? $"Removed “{_term}” from" : $"Replaced “{_term}” with “{_with.Text}” in";
        int places = chosen.Count(p => p.Line.PlaceKey != null);
        _bannerText.Text = $"{verb} {n} line{(n == 1 ? "" : "s")}. " + NotSavedNote(n - places, places, _host.WorkingModName);
        _banner.Visible = true;
        PendingChanged();
        UpdateCounts();
        LayoutAll();
        Invalidate();
    }

    /// What a replace waits for, in the banner: text lines go into the text layer with "Save text", lines said at places
    /// into the mod with "Save to &lt;mod&gt;"; when both were touched it says both, and that one Undo takes both back.
    internal static string NotSavedNote(int texts, int places, string? mod)
    {
        string save = mod == null ? "Save to…" : "Save to " + WorkingModWrite.Short(mod);
        static string Lines(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
        if (places == 0) return "Not saved yet: Save text puts them in your text layer.";
        if (texts == 0) return $"Not saved yet: {save} writes them into the mod (they are lines said at places).";
        return $"Not saved yet: Save text puts the {Lines(texts, "text line")} in your text layer; {save} writes the {Lines(places, "line")} said at places into the mod. One Undo takes both back.";
    }

    /// "Fit…" on a line the change would run off the box: the change on that line, then the line in the Lines page's
    /// editor with Fit run on it (two Undo steps: the replace, then the fit).
    async Task FitRow(SearchHit h)
    {
        if (Preview(h) is { After: not null } p && !_list.IsReplaced(h)) Apply([p], 1);
        await OpenAt(h, fit: true);
    }

    void OpenRow(SearchHit h) => _ = OpenAt(h, fit: false);

    async Task OpenAt(SearchHit h, bool fit)
    {
        var l = h.Line;
        bool hasDay = l.Character.Length > 0 && _host.Session.All.Any(s => s.Character == l.Character);
        if (hasDay) await _host.OpenLine(l.Character, l.File, l.Label, fit);
        else _host.OpenAnyLine(l.Label, fit);
    }

    // ------------------------------------------------------------------ layout

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutAll(); }

    int TW(string s, Font? f = null) => TextRenderer.MeasureText(s, f ?? Font).Width;

    void LayoutAll()
    {
        if (_list == null || _none == null) return;
        int w = ClientSize.Width, h = ClientSize.Height;
        if (w < 80 || h < 80) return;
        int rowH = Math.Max(_with.PreferredHeight, 24) + 2, lineH = Font.Height + 4, gap = 8;
        // header: the mark, the title and two lines; Undo, Redo, pending, Save on the right
        int markW = _title.Font.Height * 2 + 6;
        _mark.SetBounds(2, 4, markW, markW);
        int x = w;
        void Right(Control c, int width) { if (!c.Visible) return; x -= width; c.SetBounds(x, 4, width, rowH); x -= 6; }
        Right(_save, TW(_save.Text) + 26);
        Right(_pending, TW(_pending.Text) + 22);
        Right(_redo, 30);
        Right(_undo, 30);
        int tx = markW + 14;
        _title.SetBounds(tx, 2, Math.Max(40, x - tx - 6), _title.Font.Height + 4);
        _sub.SetBounds(tx, _title.Bottom, Math.Max(40, w - tx), lineH);
        _where.SetBounds(tx, _sub.Bottom, Math.Max(40, w - tx), lineH);
        int y = Math.Max(_mark.Bottom, _where.Bottom) + gap;
        // options
        int ox = 0;
        int wl = TW(_withLabel.Text) + 6;
        _withLabel.SetBounds(ox, y, wl, rowH); ox += wl + 4;
        int rightW = TW(_replaceAll.Text) + 26 + 6 + TW(_replace.Text) + 26;
        int withW = Math.Clamp(w - ox - rightW - 260, 120, 260);
        _with.SetBounds(ox, y + (rowH - _with.PreferredHeight) / 2, withW, _with.PreferredHeight); ox += withW + 16;
        int sw = 34, sh = 18;
        _case.SetBounds(ox, y + (rowH - sh) / 2, sw, sh); ox += sw + 6;
        int cl = TW(_caseLabel.Text) + 6; _caseLabel.SetBounds(ox, y, cl, rowH); ox += cl + 12;
        _whole.SetBounds(ox, y + (rowH - sh) / 2, sw, sh); ox += sw + 6;
        int wl2 = TW(_wholeLabel.Text) + 6; _wholeLabel.SetBounds(ox, y, wl2, rowH); ox += wl2 + 12;
        int ra = TW(_replaceAll.Text) + 26, r1 = TW(_replace.Text) + 26;
        if (ox + r1 + ra + 12 > w)
        {
            // narrow: the buttons go under the switches
            y += rowH + 4;
            _replaceAll.SetBounds(w - ra, y, ra, rowH);
            _replace.SetBounds(w - ra - 6 - r1, y, r1, rowH);
        }
        else
        {
            _replaceAll.SetBounds(w - ra, y, ra, rowH);
            _replace.SetBounds(w - ra - 6 - r1, y, r1, rowH);
        }
        y += rowH + gap;
        if (_banner.Visible)
        {
            int bh = rowH + 8;
            _banner.SetBounds(0, y, w, bh);
            int bu = TW(_bannerUndo.Text) + 22;
            _bannerUndo.SetBounds(w - bu - 8, 4, bu, rowH);
            _bannerText.SetBounds(10, 0, Math.Max(40, w - bu - 26), bh);
            y += bh + gap;
        }
        _heads.SetBounds(8, y, w - 8, lineH);
        _list.HeadsChanged = _ => _heads.Invalidate();
        y += lineH;
        int foot = lineH + 4;
        _list.SetBounds(0, y, w, Math.Max(40, h - y - foot - 2));
        _none.SetBounds(0, y, w, Math.Max(40, h - y - foot - 2));
        _foot.SetBounds(0, h - foot, w, foot);
        // no results
        int nw = _none.Width, nh = _none.Height;
        _noneTitle.SetBounds(0, Math.Max(0, nh / 2 - 60), nw, _noneTitle.Font.Height + 10);
        _noneSub.SetBounds(0, _noneTitle.Bottom + 4, nw, lineH);
        int b1 = _noneOff.Visible ? TW(_noneOff.Text) + 26 : 0, b2 = TW(_noneBack.Text) + 26, bx = (nw - b1 - b2 - (b1 > 0 ? 8 : 0)) / 2;
        if (_noneOff.Visible) { _noneOff.SetBounds(bx, _noneSub.Bottom + 12, b1, rowH); bx += b1 + 8; }
        _noneBack.SetBounds(bx, _noneSub.Bottom + 12, b2, rowH);
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _heads.Paint += (_, pe) =>
        {
            pe.Graphics.Clear(_heads.BackColor);
            using var f = new Font(Font.FontFamily, Math.Max(6f, Font.Size - 1.4f));
            const TextFormatFlags tf = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            var (who, line, idRight) = _list.ColumnsNow();
            who += _list.Left; line += _list.Left; idRight += _list.Left;
            TextRenderer.DrawText(pe.Graphics, "W H O  ·  W H E N", f, new Rectangle(who - _heads.Left, 0, line - who, _heads.Height), Theme.GoldSolid, tf);
            TextRenderer.DrawText(pe.Graphics, "L I N E", f, new Rectangle(line - _heads.Left, 0, 120, _heads.Height), Theme.GoldSolid, tf);
            int iw = TextRenderer.MeasureText("I D", f).Width;
            TextRenderer.DrawText(pe.Graphics, "I D", f, new Rectangle(idRight - _heads.Left - iw, 0, iw + 2, _heads.Height), Theme.GoldSolid, tf);
        };
        _heads.Text = "";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _gen++; Theme.Changed -= OnTheme; _tips.Dispose(); _progress.Dispose(); }
        base.Dispose(disposing);
    }

    /// The lines a search reads, counting them as they are read (the "Searching… n of N" line).
    sealed class CountingLines(ISearchLines inner, Action counted) : ISearchLines
    {
        public string Language => inner.Language;
        public string? Source => inner.Source;
        public IEnumerable<SearchLine> Lines() { foreach (var l in inner.Lines()) { counted(); yield return l; } }
    }
}

/// The characters whose lines have the searched words, with how many (the Characters panel while searching); a click
/// jumps to that character's lines on the search page. "No speaker" is last.
internal sealed class SearchHitsList : Control
{
    IReadOnlyList<(string Who, int Count)> _rows = [];
    int _sel = -1, _top;
    public event Action<string>? Picked;

    public SearchHitsList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        TabStop = true;
        Theme.Changed += Invalidate;
    }

    public IReadOnlyList<(string Who, int Count)> Rows { get => _rows; set { _rows = value; _sel = -1; _top = 0; Invalidate(); } }
    int RowH => Font.Height + 9;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var bg = new SolidBrush(Theme.Back)) g.FillRectangle(bg, ClientRectangle);
        const TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        using var rule = new Pen(Theme.Mix(Theme.Surface, Theme.Back, 0.6f));
        for (int i = _top, y = 0; i < _rows.Count && y < Height; i++, y += RowH)
        {
            var r = new Rectangle(0, y, Width, RowH);
            using (var b = new SolidBrush(i == _sel ? Theme.SurfaceAlt : Theme.Surface)) g.FillRectangle(b, r);
            if (i == _sel) { using var a = new SolidBrush(Theme.GoldSolid); g.FillRectangle(a, 0, y, 3, RowH); }
            g.DrawLine(rule, 0, r.Bottom - 1, r.Right, r.Bottom - 1);
            string n = _rows[i].Count.ToString();
            int nw = TextRenderer.MeasureText(n, Font).Width;
            TextRenderer.DrawText(g, n, Font, new Rectangle(r.Right - nw - 6, y, nw + 2, RowH), Theme.Text, f);
            bool none = _rows[i].Who == SearchResultsList.NoSpeaker;
            TextRenderer.DrawText(g, _rows[i].Who, Font, new Rectangle(8, y, Math.Max(0, r.Width - nw - 20), RowH), none ? Theme.Muted : Theme.Text, f);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        int i = _top + e.Y / RowH;
        if (i < 0 || i >= _rows.Count) return;
        _sel = i; Invalidate();
        Picked?.Invoke(_rows[i].Who);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _top = Math.Clamp(_top - Math.Sign(e.Delta) * 3, 0, Math.Max(0, _rows.Count - Height / RowH));
        Invalidate();
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.Enter || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_rows.Count == 0) return;
        if (e.KeyCode is Keys.Up or Keys.Down)
        {
            _sel = Math.Clamp(_sel + (e.KeyCode == Keys.Down ? 1 : -1), 0, _rows.Count - 1);
            int vis = Math.Max(1, Height / RowH);
            if (_sel < _top) _top = _sel; else if (_sel >= _top + vis) _top = _sel - vis + 1;
            Invalidate();
            Picked?.Invoke(_rows[_sel].Who);
            e.Handled = true;
        }
    }

    protected override void Dispose(bool disposing) { if (disposing) Theme.Changed -= Invalidate; base.Dispose(disposing); }
}
