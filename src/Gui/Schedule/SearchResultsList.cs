using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// The search page's list: per character a header with a tick box (ticks all its lines), then a row per line with
/// its tick box, when it is said, the line with the matches lit (or, with a replacement, the old words struck through
/// and the new ones beside them), "from &lt;mod&gt;" / "written by the swap", and the line's ID; under a ticked line
/// the replacement would run off the text box, a ⚠ row with "Fit…". A virtual list: only the rows in view are painted.
/// Keys: Up/Down move, Space ticks, Enter opens the line on the Lines page (on a ⚠ row: Fit…), Home/End, Page keys.
internal sealed class SearchResultsList : Control
{
    public const string NoSpeaker = "No speaker";

    public enum Kind { Group, Hit, Warn }

    /// One row: a character's header (Who, Region, its hits), a line (Hit), or the ⚠ under one (Hit).
    public sealed record Row(Kind Kind, string Who, string Character, string? Region, SearchHit? Hit, IReadOnlyList<SearchHit> Members);

    List<Row> _rows = [];
    List<(string Who, string Character, string? Region, List<SearchHit> Hits)> _groups = [];
    readonly HashSet<SearchHit> _ticked = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<SearchHit> _replaced = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<SearchHit, string> _after = new(ReferenceEqualityComparer.Instance);
    IReadOnlyDictionary<SearchHit, ReplacePreview> _previews = new Dictionary<SearchHit, ReplacePreview>();
    int _sel = -1, _top, _idW = -1;
    readonly VScrollBar _bar = new() { Dock = DockStyle.Right, Visible = false, TabStop = false };
    Font? _bold, _strike, _small;
    readonly OwnedToolTip _tip = new() { AutoPopDelay = 20000, InitialDelay = 500 };
    int _tipRow = -1;

    public event Action? TicksChanged;
    public event Action? SelectionChanged;
    public event Action<SearchHit>? FitRequested;
    public event Action<SearchHit>? Opened;
    /// Where the columns are (the column heads above follow them).
    public Action<(int Who, int Line, int IdRight)>? HeadsChanged;

    /// The replacement the rows preview (null: only the matches are lit).
    public string? PreviewFor { get; private set; }
    /// An empty replacement shown as a removal (the term struck through, nothing beside it).
    public bool ShowRemoval { get; set; }

    public SearchResultsList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        TabStop = true;
        Controls.Add(_bar);
        _bar.ValueChanged += (_, _) => { if (_top != _bar.Value) { _top = _bar.Value; Invalidate(); } };
        Theme.Changed += Invalidate;
    }

    int RowH => Font.Height + 10;
    int Visible_ => Math.Max(1, ClientSize.Height / RowH);

    // ---- what is listed
    public IReadOnlyList<Row> RowsShown => _rows;
    public IEnumerable<SearchHit> Ticked => _groups.SelectMany(g => g.Hits).Where(h => _ticked.Contains(h) && !_replaced.Contains(h));
    public int TickedCount => Ticked.Count();
    public bool IsTicked(SearchHit h) => _ticked.Contains(h);
    public bool IsReplaced(SearchHit h) => _replaced.Contains(h);
    public SearchHit? SelectedHit => _sel >= 0 && _sel < _rows.Count ? _rows[_sel].Hit : null;
    /// The characters with how many lines each (for the Characters panel), "No speaker" last.
    public IReadOnlyList<(string Who, int Count)> Counts => _groups.Select(g => (g.Who, g.Hits.Count)).ToList();

    /// New results: grouped by character (A–Z, "No speaker" last), then by when the line is said; every line ticked
    /// but those the player swap wrote.
    /// The location slot a line is said at, for a character with several (owner's request 2026-12-01): the group is
    /// "Young Malon — Hyrule Castle"; null: the character has one location, or the line's can't be told.
    public Func<SearchLine, string?>? SlotOf { get; set; }

    public void SetHits(IReadOnlyList<SearchHit> hits, Func<string, string?> regionOf)
    {
        var slotOf = SlotOf;
        string Slot(SearchHit h) => h.Line.Character.Length == 0 || slotOf == null ? "" : slotOf(h.Line) ?? "";
        _ticked.Clear(); _replaced.Clear(); _after.Clear();
        _previews = new Dictionary<SearchHit, ReplacePreview>();
        PreviewFor = null;
        _groups = hits.GroupBy(h => (h.Line.Character, Slot: Slot(h)))
            .Select(g => (Who: g.Key.Character.Length == 0 ? NoSpeaker : (AllDialogueLines.IsCharacter(g.Key.Character) ? OotModStudio.Schedule.PeopleNames.Name(g.Key.Character) : Dialogue.DialogueWords.Words(g.Key.Character))
                                + (g.Key.Slot.Length > 0 ? " — " + g.Key.Slot : ""),
                          Character: g.Key.Character, Region: g.Key.Character.Length == 0 ? "quest log, signs, menus" : AllDialogueLines.IsCharacter(g.Key.Character) ? (g.Key.Slot.Length > 0 ? g.Key.Slot : regionOf(g.Key.Character)) : "an event's lines",
                          Hits: g.OrderBy(h => (int)h.Line.Situation).ThenBy(h => h.Line.Detail ?? "", StringComparer.Ordinal)
                                 .ThenBy(h => h.Line.File, StringComparer.Ordinal).ThenBy(h => h.Line.Label, Comparer<string>.Create(Dialogue.ConversationRows.NaturalCompare)).ToList()))
            // characters A–Z, then the events' message files, then "No speaker" last
            .OrderBy(g => g.Character.Length == 0 ? 2 : AllDialogueLines.IsCharacter(g.Character) ? 0 : 1).ThenBy(g => g.Who, StringComparer.OrdinalIgnoreCase).ToList();
        _idW = -1;
        foreach (var h in hits) if (!h.Line.BySwap) _ticked.Add(h);
        _sel = -1; _top = 0;
        Relist();
    }

    public void SetPreviews(IReadOnlyDictionary<SearchHit, ReplacePreview> previews, string? replacement)
    {
        _previews = previews;
        PreviewFor = replacement;
        // a line that can't be replaced (it reads differently, the new text isn't valid) can't be ticked
        foreach (var (h, p) in previews) if (p.Skipped != null) _ticked.Remove(h);
        Relist();
    }

    public void ClearReplaced() { if (_replaced.Count == 0) return; _replaced.Clear(); _after.Clear(); Relist(); }

    /// After a replace: those rows read their new text (gold, with a dot) and can't be ticked again.
    public void MarkReplaced(IEnumerable<ReplacePreview> done)
    {
        foreach (var p in done) { _replaced.Add(p.Hit); _after[p.Hit] = p.After ?? ""; }
        Relist();
        TicksChanged?.Invoke();
    }

    void Relist()
    {
        var rows = new List<Row>();
        foreach (var g in _groups)
        {
            rows.Add(new Row(Kind.Group, g.Who, g.Character, g.Region, null, g.Hits));
            foreach (var h in g.Hits)
            {
                rows.Add(new Row(Kind.Hit, g.Who, g.Character, g.Region, h, []));
                if (PreviewFor != null && !_replaced.Contains(h) && _ticked.Contains(h) && _previews.TryGetValue(h, out var p) && p.Overflows)
                    rows.Add(new Row(Kind.Warn, g.Who, g.Character, g.Region, h, []));
            }
        }
        int keep = _sel;
        var was = _sel >= 0 && _sel < _rows.Count ? _rows[_sel] : null;
        _rows = rows;
        _sel = was == null ? -1 : rows.FindIndex(r => r.Kind == was.Kind && ReferenceEquals(r.Hit, was.Hit) && r.Character == was.Character);
        if (_sel < 0 && keep >= 0) _sel = Math.Min(keep, rows.Count - 1);
        FixScroll();
        Invalidate();
    }

    public void JumpTo(string who)
    {
        int at = _rows.FindIndex(r => r.Kind == Kind.Group && r.Who == who);
        if (at < 0) return;
        _sel = at; _top = at;
        FixScroll();
        Invalidate();
        SelectionChanged?.Invoke();
    }

    void FixScroll()
    {
        int vis = Visible_;
        _top = Math.Clamp(_top, 0, Math.Max(0, _rows.Count - vis));
        bool need = _rows.Count > vis;
        if (need)
        {
            _bar.Minimum = 0; _bar.LargeChange = vis; _bar.SmallChange = 1; _bar.Maximum = Math.Max(0, _rows.Count - 1);
            _bar.Value = Math.Clamp(_top, 0, Math.Max(0, _bar.Maximum - _bar.LargeChange + 1));
        }
        if (_bar.Visible != need) _bar.Visible = need;
    }

    void EnsureVisible(int i)
    {
        int vis = Visible_;
        if (i < _top) _top = i; else if (i >= _top + vis) _top = i - vis + 1;
        FixScroll();
    }

    // ---- ticks
    void Toggle(int i)
    {
        if (i < 0 || i >= _rows.Count) return;
        var r = _rows[i];
        if (r.Kind == Kind.Group)
        {
            var open = r.Members.Where(h => !_replaced.Contains(h) && Replaceable(h)).ToList();
            bool all = open.All(_ticked.Contains);
            foreach (var h in open) { if (all) _ticked.Remove(h); else _ticked.Add(h); }
        }
        else if (r.Hit is { } h && !_replaced.Contains(h) && Replaceable(h)) { if (!_ticked.Remove(h)) _ticked.Add(h); }
        Relist();
        TicksChanged?.Invoke();
    }

    bool Replaceable(SearchHit h) => !_previews.TryGetValue(h, out var p) || p.Skipped == null;

    /// Ticks or unticks a line (tests).
    public void SetTick(SearchHit h, bool on) { if (on) _ticked.Add(h); else _ticked.Remove(h); Relist(); TicksChanged?.Invoke(); }
    /// Selects a line's row (tests, and the keyboard).
    public void SelectHit(SearchHit h) { int at = _rows.FindIndex(r => r.Kind == Kind.Hit && ReferenceEquals(r.Hit, h)); if (at >= 0) { _sel = at; EnsureVisible(at); Invalidate(); SelectionChanged?.Invoke(); } }

    /// What a click on a line's ⚠ row does ("Fit…"): false when the line has no ⚠ row now (tests, and the keyboard).
    public bool RequestFit(SearchHit h)
    {
        int at = _rows.FindIndex(r => r.Kind == Kind.Warn && ReferenceEquals(r.Hit, h));
        if (at < 0) return false;
        _sel = at; EnsureVisible(at); Invalidate(); SelectionChanged?.Invoke();
        FitRequested?.Invoke(h);
        return true;
    }

    // ---- input
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        int i = _top + e.Y / RowH;
        if (i < 0 || i >= _rows.Count) return;
        _sel = i;
        Invalidate();
        SelectionChanged?.Invoke();
        if (e.X < 30 && _rows[i].Kind != Kind.Warn) Toggle(i);
        else if (_rows[i] is { Kind: Kind.Warn, Hit: { } w }) FitRequested?.Invoke(w);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (SelectedHit is { } h && _rows[_sel].Kind == Kind.Hit) Opened?.Invoke(h);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _top -= Math.Sign(e.Delta) * 3;
        FixScroll();
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = _top + e.Y / RowH;
        if (i == _tipRow) return;
        _tipRow = i;
        string? tip = i >= 0 && i < _rows.Count && _rows[i].Hit is { } h
            ? h.Line.Id + "\n" + SearchDisplay.Of(h.Text, []).Text + (_previews.TryGetValue(h, out var p) && p.After != null && PreviewFor != null ? "\n→ " + SearchDisplay.Of(p.After, []).Text : "")
              + (p?.FitProblems.Count > 0 ? "\n⚠ " + string.Join(" · ", p.FitProblems) : "") + (p?.Skipped is { } why ? "\n" + why : "")
            : null;
        _tip.SetToolTip(this, tip);
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End or Keys.Space or Keys.Enter || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int n = _rows.Count;
        if (n == 0) return;
        int to = _sel;
        switch (e.KeyCode)
        {
            case Keys.Down: to = Math.Min(n - 1, _sel + 1); break;
            case Keys.Up: to = Math.Max(0, _sel - 1); break;
            case Keys.PageDown: to = Math.Min(n - 1, _sel + Visible_ - 1); break;
            case Keys.PageUp: to = Math.Max(0, _sel - Visible_ + 1); break;
            case Keys.Home: to = 0; break;
            case Keys.End: to = n - 1; break;
            case Keys.Space: Toggle(_sel); e.Handled = true; return;
            case Keys.Enter when e.Control: return;
            case Keys.Enter:
                if (_sel >= 0 && _rows[_sel] is { Kind: Kind.Warn, Hit: { } w }) FitRequested?.Invoke(w);
                else if (SelectedHit is { } h) Opened?.Invoke(h);
                e.Handled = true; return;
            default: return;
        }
        _sel = Math.Max(0, to);
        EnsureVisible(_sel);
        Invalidate();
        SelectionChanged?.Invoke();
        e.Handled = true;
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); FixScroll(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    /// Where the who-and-when, line and ID columns are at the list's width now.
    public (int Who, int Line, int IdRight) ColumnsNow()
    {
        int w = ClientSize.Width - (_bar.Visible ? _bar.Width : 0);
        return (30, Math.Clamp((int)(w * 0.22), 150, 210), w - 8);
    }

    // ---- painting
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        int w = ClientSize.Width - (_bar.Visible ? _bar.Width : 0), h = ClientSize.Height;
        using (var bg = new SolidBrush(Theme.Surface)) g.FillRectangle(bg, ClientRectangle);
        _bold ??= new Font(Font, FontStyle.Bold);
        _strike ??= new Font(Font, FontStyle.Strikeout);
        _small ??= new Font(Font.FontFamily, Math.Max(6f, Font.Size - 0.6f));
        const TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        int rowH = RowH;
        var (whoX, lineX, idRight) = ColumnsNow();
        // the ID column as wide as the longest ID listed (a quarter of the width at most)
        if (_idW < 0) _idW = TextRenderer.MeasureText(_groups.SelectMany(x => x.Hits).Select(x => x.Line.Label).DefaultIfEmpty("Talk_000").MaxBy(s => s.Length)!, Font).Width + 8;
        int idW = Math.Min(_idW, w / 4);
        HeadsChanged?.Invoke((whoX + Left, lineX + Left, idRight + Left));
        var sec = Theme.Mix(Theme.SurfaceAlt, Theme.Border, 0.12f);
        var selFill = Focused ? Theme.Mix(Theme.Surface, Theme.Accent, 0.32f) : Theme.Mix(Theme.Surface, Theme.Accent, 0.2f);
        using var rule = new Pen(Theme.Mix(Theme.Surface, Theme.Back, 0.55f));
        var hitBack = Theme.Mix(Theme.Surface, Theme.Gold, 0.3f);
        for (int i = _top, y = 0; i < _rows.Count && y < h; i++, y += rowH)
        {
            var row = _rows[i];
            var r = new Rectangle(0, y, w, rowH);
            bool sel = i == _sel;
            if (row.Kind == Kind.Group)
            {
                using (var b = new SolidBrush(sel ? selFill : sec)) g.FillRectangle(b, r);
                if (sel) { using var a = new SolidBrush(Theme.Accent); g.FillRectangle(a, 0, y, 3, rowH); }
                var open = row.Members.Where(m => !_replaced.Contains(m)).ToList();
                int t = open.Count(_ticked.Contains);
                Tick(g, new Rectangle(10, y + (rowH - 14) / 2, 14, 14), t == 0 ? 0 : t == open.Count ? 2 : 1);
                int nw = TextRenderer.MeasureText(g, row.Who, _bold, Size.Empty, TextFormatFlags.NoPadding).Width;
                TextRenderer.DrawText(g, row.Who, _bold, new Rectangle(whoX, y, nw + 2, rowH), row.Character.Length == 0 ? Theme.Text : Theme.Gold, f);
                string meta = (row.Region is { Length: > 0 } reg ? "  ·  " + reg : "") + $"  ·  {row.Members.Count} line{(row.Members.Count == 1 ? "" : "s")}" + (t < open.Count ? $", {t} ticked" : "");
                TextRenderer.DrawText(g, meta, _small, new Rectangle(whoX + nw + 4, y, Math.Max(0, w - whoX - nw - 12), rowH), Theme.Muted, f | TextFormatFlags.EndEllipsis);
                g.DrawLine(rule, 0, r.Bottom - 1, w, r.Bottom - 1);
                continue;
            }
            var hit = row.Hit!;
            var line = hit.Line;
            if (row.Kind == Kind.Warn)
            {
                if (sel) { using var sb = new SolidBrush(selFill); g.FillRectangle(sb, r); }
                string probs = _previews.TryGetValue(hit, out var wp) && wp.FitProblems.Count > 0 ? " (" + wp.FitProblems[0] + ")" : "";
                TextRenderer.DrawText(g, "⚠  After the change this line runs off the text box" + probs + ".  Fit…", Font, new Rectangle(whoX, y, Math.Max(0, w - whoX - 8), rowH), Theme.Warn, f | TextFormatFlags.EndEllipsis);
                g.DrawLine(rule, 0, r.Bottom - 1, w, r.Bottom - 1);
                continue;
            }
            bool replaced = _replaced.Contains(hit);
            bool ticked = _ticked.Contains(hit) && !replaced;
            bool pale = !ticked && !replaced;
            if (sel) { using var sb = new SolidBrush(selFill); g.FillRectangle(sb, r); using var a = new SolidBrush(Theme.Accent); g.FillRectangle(a, 0, y, 3, rowH); }
            g.DrawLine(rule, 0, r.Bottom - 1, w, r.Bottom - 1);
            var text = pale ? Theme.Mix(Theme.Text, Theme.Surface, 0.45f) : Theme.Text;
            var muted = pale ? Theme.Mix(Theme.Muted, Theme.Surface, 0.4f) : Theme.Muted;
            if (!replaced) Tick(g, new Rectangle(10, y + (rowH - 14) / 2, 14, 14), ticked ? 2 : 0);
            TextRenderer.DrawText(g, line.Detail ?? line.Situation.ToString(), Font, new Rectangle(whoX, y, lineX - whoX - 8, rowH), pale ? muted : Theme.Mix(Theme.Text, Theme.Muted, 0.38f), f | TextFormatFlags.EndEllipsis);
            // the ID, and what the line's text is (a mod's, the swap's) just before it
            TextRenderer.DrawText(g, line.Label, Font, new Rectangle(idRight - idW, y, idW, rowH), muted, f | TextFormatFlags.Right | TextFormatFlags.EndEllipsis);
            int noteRight = idRight - idW - 6;
            string? note = line.BySwap && !replaced ? "written by the swap" : line.FromMod is { } mod ? "from " + mod : null;
            if (note != null)
            {
                int nw = Math.Min(TextRenderer.MeasureText(g, note, _small, Size.Empty, TextFormatFlags.NoPadding).Width + 4, (noteRight - lineX) / 3);
                TextRenderer.DrawText(g, note, _small, new Rectangle(noteRight - nw, y, nw, rowH), line.BySwap ? Theme.Mix(Theme.Gold, Theme.Muted, 0.45f) : muted, f | TextFormatFlags.EndEllipsis);
                noteRight -= nw + 8;
            }
            int x = lineX, right = Math.Max(lineX, noteRight);
            if (replaced)
            {
                TextRenderer.DrawText(g, "•", _bold, new Rectangle(x, y, 10, rowH), Theme.Accent, f);
                TextRenderer.DrawText(g, SearchDisplay.Of(_after.GetValueOrDefault(hit) ?? "", []).Text, Font, new Rectangle(x + 11, y, Math.Max(0, right - x - 11), rowH), Theme.Gold, f | TextFormatFlags.EndEllipsis);
                continue;
            }
            var (shown, marks) = SearchDisplay.Of(hit.Text, hit.Ranges);
            string? with = PreviewFor;
            _previews.TryGetValue(hit, out var pv);
            bool preview = with != null && pv is { After: not null };
            int at = 0;
            bool Run(string s, Font font, Color ink, Color? back = null)
            {
                if (s.Length == 0) return true;
                int room = right - x;
                if (room <= 8) return false;
                int tw = TextRenderer.MeasureText(g, s, font, Size.Empty, TextFormatFlags.NoPadding).Width;
                var rr = new Rectangle(x, y + 3, Math.Min(tw, room), rowH - 6);
                if (back is { } bk) { using var hb = new SolidBrush(bk); g.FillRectangle(hb, rr); }
                TextRenderer.DrawText(g, s, font, new Rectangle(x, y, Math.Min(tw + 1, room), rowH), ink, f | (tw > room ? TextFormatFlags.EndEllipsis : 0));
                x += tw;
                return tw <= room;
            }
            foreach (var (start, length) in marks)
            {
                if (!Run(shown[at..start], Font, text)) break;
                string term = shown.Substring(start, length);
                if (preview)
                {
                    if (!Run(term, _strike, muted)) break;
                    if (with!.Length > 0) { x += 2; if (!Run(with, _bold, pale ? muted : Theme.Good, Theme.Mix(Theme.Surface, Theme.Good, pale ? 0.08f : 0.2f))) break; }
                }
                else if (!Run(term, Font, text, pale ? null : hitBack)) break;
                at = start + length;
            }
            if (at < shown.Length) Run(shown[at..], Font, text);
        }
        if (_rows.Count == 0) TextRenderer.DrawText(g, "No lines", Font, new Rectangle(0, 0, w, rowH * 2), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        using var border = new Pen(Theme.Border);
        g.DrawRectangle(border, 0, 0, ClientSize.Width - 1, h - 1);
    }

    /// A tick box: 0 empty, 1 some (a dash), 2 ticked.
    static void Tick(Graphics g, Rectangle r, int state)
    {
        var smooth = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (state == 2) { using var b = new SolidBrush(Theme.Accent); g.FillRectangle(b, r); }
        using (var p = new Pen(state == 0 ? Theme.Muted : Theme.Accent, 1.5f)) g.DrawRectangle(p, r);
        if (state == 2)
        {
            using var c = new Pen(Theme.OnAccent, 2f);
            g.DrawLines(c, [new Point(r.X + 3, r.Y + 7), new Point(r.X + 6, r.Y + 10), new Point(r.X + 11, r.Y + 4)]);
        }
        else if (state == 1) { using var d = new SolidBrush(Theme.Accent); g.FillRectangle(d, r.X + 3, r.Y + 6, r.Width - 6, 2); }
        g.SmoothingMode = smooth;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= Invalidate; _bold?.Dispose(); _strike?.Dispose(); _small?.Dispose(); _tip.Dispose(); }
        base.Dispose(disposing);
    }
}
