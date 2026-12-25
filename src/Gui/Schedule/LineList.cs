using OotModStudio.Dialogue;

namespace OotModStudio.Gui.Schedule;

/// A virtual list of lines grouped under headers (a file, or a conversation): only the visible rows are painted,
/// so 15,000 lines cost nothing. Painted from <see cref="Theme"/> every time.
/// A row is a header (Header, Count; Key names its group, Folded: its rows are hidden; a header too long for
/// the list's width goes on on a second row, Tail), a line (Line; in a conversation with Depth and Sign), or a
/// note (Note: a condition, or with Leaf a remark that stands for rows not listed; not selectable). Tip: the
/// exact names behind the row, shown when the pointer rests on it. The rows are worked out by <see cref="ConversationRows"/>.
internal sealed class LineList : Control
{
    IReadOnlyList<ListRow> _rows = [];
    int _sel = -1, _top;
    readonly VScrollBar _bar = new() { Dock = DockStyle.Right, Visible = false, TabStop = false };
    Font? _bold, _italic, _signs, _sectionFont;
    const int IndentStep = 9, MaxIndent = 10, SignW = 13;
    string _longest = "";
    bool _anyAdded, _nested;
    int _labelW = -1;

    public Func<DialogueLine, bool>? IsMuted;
    /// True for a line whose text does not fit the game's text box (a ⚠ after its label).
    public Func<DialogueLine, bool>? IsMisfit;
    /// True for a line that plays only once in the game (a small flag with a 1 before it).
    public Func<DialogueLine, bool>? PlaysOnce;
    public event Action? SelectionChanged;
    /// The fill of the new places' rows.
    static readonly Color Yellow = Color.FromArgb(226, 186, 52);
    public event Action? Activated;
    /// A header with a Key was clicked.
    public event Action<string>? HeaderClicked;
    /// Left on a line (fold its group) or Right / Enter on a folded header (unfold it): the group's Key.
    public event Action<string>? FoldRequested;

    /// A row the selection can rest on: a line, the header of a folded group (so that the keyboard can reach it and
    /// unfold it), or a quest step's "Show its day ›".
    bool Selectable(int i) => i >= 0 && i < _rows.Count && (_rows[i].Line != null || (_rows[i].Header != null && _rows[i].Key != null && _rows[i].Folded && !_rows[i].Tail && !_rows[i].Dim)
                                                             || _rows[i].Role == LinesRole.StepLink);

    /// The Lines page's look (Schedules › Lines): one row per line in three columns, When | Line | ID, sections with
    /// one count format, quest steps that open (<see cref="LinesLayout"/>). Off: the rows as before (by file, the
    /// conversations with their condition rows).
    public bool LinesMode { get => _linesMode; set { if (_linesMode == value) return; _linesMode = value; FixScroll(); Invalidate(); } }
    bool _linesMode;
    /// "Show its day ›" under a quest step was clicked (or Enter on it): the step's key (without its prefix).
    public event Action<string>? LinkActivated;
    /// Where the columns are, in this list's coordinates (the column heads above the list follow them).
    public (int When, int Line, int IdRight) Columns { get; private set; }
    public event Action? ColumnsChanged;
    /// For tests: the When of each listed line row (label, when).
    public IEnumerable<(string Label, string When)> Whens() => _rows.Where(r => r.Line != null).Select(r => (r.Line!.Label, r.When ?? ""));
    /// For tests: the words a header shows on its right ("4 lines · 2 changed").
    public IEnumerable<(string Header, string Meta, bool Dim)> Metas() => _rows.Where(r => r.Header != null).Select(r => (r.Header!, r.Meta ?? "", r.Dim));
    /// The selected row (for the panel: a step's link, a folded header).
    public ListRow? SelectedRow => _sel >= 0 && _sel < _rows.Count ? _rows[_sel] : null;

    /// A key as if typed into the list (for tests).
    public void Press(Keys key) => OnKeyDown(new KeyEventArgs(key));

    /// The tooltip of a row, and the Key of the group it is listed in.
    public string? TipOf(int index)
    {
        if (index < 0 || index >= _rows.Count) return null;
        var r = _rows[index];
        // the Lines page: a line's full condition and its whole text (the row shows the short words and the start)
        if (_linesMode && r.Line is { } l)
            return string.Join("\n", new[] { PlaysOnce?.Invoke(l) == true ? Loc.T(TalkCards.OnceTip) : null, r.WhenTip, l.PlainText.Length > 300 ? l.PlainText[..300] + "…" : l.PlainText, r.Tip }.Where(s => !string.IsNullOrEmpty(s)));
        return r.Tip;
    }
    public string? KeyOf(int index) => index >= 0 && index < _rows.Count ? _rows[index].Key : null;

    readonly OwnedToolTip _tip = new() { AutoPopDelay = 20000, InitialDelay = 500 };
    int _tipRow = -1;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = _top + (e.Y - 1) / RowH;
        if (i == _tipRow) return;
        _tipRow = i;
        _tip.SetToolTip(this, TipOf(i));
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _tipRow = -1; _tip.SetToolTip(this, null); }

    IReadOnlyList<ListRow> _given = [];

    /// The rows as shown: a header whose name does not fit the width gets a second row for the rest of it.
    List<ListRow> Wrapped(IReadOnlyList<ListRow> rows)
    {
        var res = new List<ListRow>(rows.Count + 8);
        int w = ClientSize.Width - (_bar.Visible ? _bar.Width : 0);
        _bold ??= new Font(Font, FontStyle.Bold);
        foreach (var r in rows)
        {
            if (r.Header == null || r.Key == null || w < 80 || _linesMode) { res.Add(r); continue; }
            int room = w - 2 - 19 - (TextRenderer.MeasureText(r.Count.ToString(), Font).Width + 6) - 4;
            if (TextRenderer.MeasureText(r.Header, _bold).Width <= room) { res.Add(r); continue; }
            // break at the last space that still fits
            int cut = -1;
            for (int i = r.Header.Length - 1; i > 0; i--)
                if (r.Header[i] == ' ' && TextRenderer.MeasureText(r.Header[..i], _bold).Width <= room) { cut = i; break; }
            if (cut <= 0) { res.Add(r); continue; }
            res.Add(r with { Header = r.Header[..cut].TrimEnd(' ') });
            res.Add(r with { Header = r.Header[(cut + 1)..], Tail = true, Members = null });
        }
        return res;
    }

    public string? SelectedKey => _sel >= 0 && _sel < _rows.Count ? _rows[_sel].Key : null;

    /// What is listed, top to bottom (for tests).
    public List<(string Kind, string Text, int Depth)> Describe()
    {
        var res = new List<(string, string, int)>(_rows.Count);
        foreach (var r in _rows)
            res.Add(r.Line is { } l ? (r.Role == LinesRole.SharedNote ? "shared" : r.Sign switch { RowMark.Answer => "answer", RowMark.Repeat => "repeat", RowMark.Jump => "jump", RowMark.Stale => "stale", _ => "line" }, l.Label, r.Depth)
                : r.Header != null ? (r.Role == LinesRole.Step ? "step" : r.Tail ? (r.Section ? "section+" : "header+") : r.Section ? "section" : "header", r.Header, 0)
                : r.Role == LinesRole.StepLink ? ("link", r.Note ?? "", 0) : ("note", r.Note ?? "", r.Depth));
        return res;
    }

    public LineList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        TabStop = true;
        Controls.Add(_bar);
        _bar.ValueChanged += (_, _) => { if (_top != _bar.Value) { _top = _bar.Value; Invalidate(); } };
    }

    int RowH => Font.Height + (_linesMode ? 9 : 6);
    public int PageSize => Math.Max(1, (ClientSize.Height - 2) / RowH - 1);
    int Visible_ => Math.Max(1, (ClientSize.Height - 2) / RowH);

    public DialogueLine? SelectedLine => _sel >= 0 && _sel < _rows.Count ? _rows[_sel].Line : null;

    /// New contents; keeps <paramref name="keep"/> selected when it is still there (at the same row when it is
    /// listed there, else at its first place), else selects the first line — or, when the group
    /// <paramref name="nearKey"/> was just folded, the line nearest to its header, without scrolling away.
    public void SetRows(IReadOnlyList<ListRow> rows, DialogueLine? keep, string? nearKey = null)
    {
        int was = _sel;
        var wasLine = SelectedLine;
        _given = rows;
        rows = Wrapped(rows);
        if (was >= 0 && was < rows.Count && wasLine != null && !ReferenceEquals(rows[was].Line, wasLine)) was = -1;
        _rows = rows;
        // the label column is as wide as the longest label (measured when painted)
        _longest = ""; _anyAdded = false; _labelW = -1; _nested = false;
        foreach (var r in rows)
            if (r.Line is { } l)
            {
                if (l.Label.Length > _longest.Length) _longest = l.Label;
                _anyAdded |= l.Added;
                _nested |= r.Key != null;
            }
        _wrappedFor = ClientSize.Width;
        int at = -1;
        if (keep != null) at = was >= 0 && was < rows.Count && ReferenceEquals(rows[was].Line, keep) ? was : IndexOf(keep);
        bool scroll = true;
        if (at < 0 && nearKey != null)
        {
            int header = -1;
            for (int i = 0; i < rows.Count; i++) if (rows[i].Header != null && rows[i].Key == nearKey) { header = i; break; }
            // just folded: the selection rests on its header; just unfolded: on its first line
            if (header >= 0) { at = rows[header].Folded ? header : Next(header, 1); if (at < 0) at = Next(header, -1); scroll = false; }
        }
        if (at < 0) { at = Next(-1, 1); _top = 0; }
        _sel = at;
        FixScroll();
        if (at >= 0 && scroll && nearKey == null) EnsureVisible(at);
        Invalidate();
    }

    int IndexOf(DialogueLine line)
    {
        for (int i = 0; i < _rows.Count; i++) if (ReferenceEquals(_rows[i].Line, line)) return i;
        return -1;
    }

    /// Selects the line without raising SelectionChanged.
    public void Select(DialogueLine? line)
    {
        int at = line == null ? -1 : IndexOf(line);
        if (at < 0 && line != null) return;
        _sel = at;
        if (at >= 0) EnsureVisible(at);
        Invalidate();
    }

    /// The next line row from <paramref name="from"/> in direction <paramref name="dir"/> (headers are skipped); -1: none.
    int Next(int from, int dir)
    {
        for (int i = from + dir; i >= 0 && i < _rows.Count; i += dir) if (Selectable(i)) return i;
        return -1;
    }

    public void MoveBy(int delta)
    {
        if (_rows.Count == 0) return;
        int target = Math.Clamp((_sel < 0 ? (delta > 0 ? -1 : _rows.Count) : _sel) + delta, 0, _rows.Count - 1);
        if (!Selectable(target))
        {
            int n = Next(target, delta > 0 ? 1 : -1);
            if (n < 0) n = Next(target, delta > 0 ? -1 : 1);
            target = n;
        }
        SetSelection(target);
    }

    void SetSelection(int index)
    {
        if (!Selectable(index)) return;
        // show the file header above the first line of a group
        EnsureVisible(index > 0 && _rows[index - 1].Line == null ? index - 1 : index);
        EnsureVisible(index);
        if (index == _sel) { Invalidate(); return; }
        _sel = index;
        Invalidate();
        SelectionChanged?.Invoke();
    }

    void EnsureVisible(int index)
    {
        int vis = Visible_;
        if (index < _top) _top = index;
        else if (index >= _top + vis) _top = index - vis + 1;
        FixScroll();
    }

    void FixScroll()
    {
        int vis = Visible_;
        int maxTop = Math.Max(0, _rows.Count - vis);
        _top = Math.Clamp(_top, 0, maxTop);
        bool need = _rows.Count > vis;
        if (need)
        {
            _bar.Minimum = 0;
            _bar.LargeChange = vis;
            _bar.SmallChange = 1;
            _bar.Maximum = Math.Max(0, _rows.Count - 1);
            _bar.Value = Math.Clamp(_top, 0, Math.Max(0, _bar.Maximum - _bar.LargeChange + 1));
        }
        if (_bar.Visible != need) _bar.Visible = need;
    }

    int _wrappedFor = -1;

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // headers wrap by the width: lay the rows out again when it changes
        if (ClientSize.Width != _wrappedFor && _given.Count > 0)
        {
            _wrappedFor = ClientSize.Width;
            var keep = SelectedLine;
            int top = _top;
            SetRows(_given, keep);
            _top = top;
        }
        FixScroll();
    }
    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        _bold?.Dispose(); _italic?.Dispose(); _signs?.Dispose(); _sectionFont?.Dispose();
        _bold = _italic = _signs = _sectionFont = null;
        _labelW = -1;
        FixScroll();
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        int i = _top + (e.Y - 1) / RowH;
        if (e.Button == MouseButtons.Left && i >= 0 && i < _rows.Count && _rows[i] is { Role: LinesRole.StepLink, Key: { } link })
        {
            _sel = i; Invalidate();
            LinkActivated?.Invoke(link.StartsWith(LinesLayout.StepPrefix, StringComparison.Ordinal) ? link[LinesLayout.StepPrefix.Length..] : link);
            return;
        }
        if (e.Button == MouseButtons.Left && i >= 0 && i < _rows.Count && _rows[i].Header != null && _rows[i].Key is { } key && !_rows[i].Dim) { HeaderClicked?.Invoke(key); return; }
        if (e.Button == MouseButtons.Left && i >= 0 && i < _rows.Count && _rows[i].Line != null)
        {
            if (i == _sel) return;
            _sel = i;
            if (i >= _top + Visible_) EnsureVisible(i);
            Invalidate();
            SelectionChanged?.Invoke();
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (SelectedLine != null) Activated?.Invoke();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int lines = SystemInformation.MouseWheelScrollLines is > 0 and < 20 ? SystemInformation.MouseWheelScrollLines : 3;
        _top -= Math.Sign(e.Delta) * lines;
        FixScroll();
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Down: MoveBy(1); break;
            case Keys.Up: MoveBy(-1); break;
            case Keys.PageDown: MoveBy(PageSize); break;
            case Keys.PageUp: MoveBy(-PageSize); break;
            case Keys.Home: SetSelection(Next(-1, 1)); break;
            case Keys.End: SetSelection(Next(_rows.Count, -1)); break;
            case Keys.Left when _sel >= 0 && _sel < _rows.Count && _rows[_sel] is { Line: not null, Key: { } fold }: FoldRequested?.Invoke(fold); break;
            case Keys.Right or Keys.Enter when _sel >= 0 && _sel < _rows.Count && _rows[_sel] is { Header: not null, Folded: true, Key: { } unfold }: FoldRequested?.Invoke(unfold); break;
            case Keys.Left or Keys.Right: break;
            case Keys.Enter when _sel >= 0 && _sel < _rows.Count && _rows[_sel] is { Role: LinesRole.StepLink, Key: { } link }:
                LinkActivated?.Invoke(link.StartsWith(LinesLayout.StepPrefix, StringComparison.Ordinal) ? link[LinesLayout.StepPrefix.Length..] : link);
                break;
            case Keys.Enter or Keys.F2: if (SelectedLine != null) Activated?.Invoke(); break;
            default: return;
        }
        e.Handled = true; e.SuppressKeyPress = true;
    }


    /// Where the When, Line and ID columns are at the list's width now (When about a third, 120–232 px).
    public (int When, int Line, int IdRight) ColumnsNow()
    {
        int w = ClientSize.Width - (_bar.Visible ? _bar.Width : 0);
        return (26, Math.Clamp((int)(w * 0.34), 120, 232), w - 8);
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); ColumnsChanged?.Invoke(); }

    /// The Lines page's rows: sections, sub-headers, quest steps and one row per line in three columns.
    void PaintLines(Graphics g)
    {
        int w = ClientSize.Width - (_bar.Visible ? _bar.Width : 0), h = ClientSize.Height;
        using (var bg = new SolidBrush(Theme.Surface)) g.FillRectangle(bg, ClientRectangle);
        _bold ??= new Font(Font, FontStyle.Bold);
        _sectionFont ??= new Font(Font.FontFamily, Font.Size + 1, FontStyle.Bold);
        int rowH = RowH;
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        // the columns: When about a third (190–220 px), the ID as wide as the longest label, the line the rest
        int idW = Math.Clamp(TextRenderer.MeasureText(_longest.Length > 0 ? _longest : "Talk_00", Font).Width + 10 + (_anyAdded ? TextRenderer.MeasureText("new ", Font).Width : 0), 56, Math.Max(56, w / 4));
        var (whenCol, lineX, idRight) = ColumnsNow();
        int whenX = whenCol - 18;
        if (Columns != (whenCol, lineX, idRight)) { Columns = (whenCol, lineX, idRight); ColumnsChanged?.Invoke(); }
        var sec = Theme.Mix(Theme.SurfaceAlt, Theme.Border, 0.12f);
        var sub = Theme.Mix(Theme.Surface, Theme.SurfaceAlt, 0.6f);
        var selFill = Focused ? Theme.Mix(Theme.Surface, Theme.Accent, 0.32f) : Theme.Mix(Theme.Surface, Theme.Accent, 0.2f);
        using var rule = new Pen(Theme.Mix(Theme.Surface, Theme.Back, 0.55f));
        using var line = new Pen(Theme.Border);
        for (int i = _top, y = 1; i < _rows.Count && y < h; i++, y += rowH)
        {
            var row = _rows[i];
            var r = new Rectangle(1, y, w - 2, rowH);
            bool sel = i == _sel;
            if (row.Header != null)
            {
                bool step = row.Role == LinesRole.Step;
                var fill = row.Section ? sec : step ? Theme.Mix(Theme.Surface, Theme.SurfaceAlt, 0.5f) : sub;
                if (row.Highlight) fill = Theme.Mix(Theme.Surface, Yellow, 0.3f);
                using (var hb = new SolidBrush(sel ? selFill : fill)) g.FillRectangle(hb, r);
                if (sel) { using var a = new SolidBrush(Theme.Accent); g.FillRectangle(a, r.X, r.Y, 3, r.Height); }
                g.DrawLine(row.Section ? line : rule, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
                int hx = r.X + (row.Section ? 10 : step ? 22 : 26);
                if (row.Key != null && !row.Dim && (row.Section || step))
                {
                    int cx = hx + 4, cy = r.Y + r.Height / 2;
                    Point[] tri = row.Folded ? [new(cx - 2, cy - 4), new(cx + 3, cy), new(cx - 2, cy + 4)] : [new(cx - 4, cy - 2), new(cx + 4, cy - 2), new(cx, cy + 3)];
                    using var tb = new SolidBrush(Theme.Muted);
                    g.FillPolygon(tb, tri);
                }
                if (row.Section || step) hx += 16;
                string meta = row.Meta ?? (row.Count > 0 ? row.Count.ToString() : "");
                var metaFont = Font;
                int mw = meta.Length > 0 ? TextRenderer.MeasureText(g, meta, metaFont, Size.Empty, TextFormatFlags.NoPadding).Width + 4 : 0;
                mw = Math.Min(mw, Math.Max(0, r.Width / 2));
                if (meta.Length > 0)
                {
                    // the "· 2 changed" part in gold, as changed lines are
                    int cut = meta.IndexOf(" · ", StringComparison.Ordinal);
                    bool goldTail = cut > 0 && meta.EndsWith("changed", StringComparison.Ordinal);
                    var mr = new Rectangle(r.Right - 10 - mw, r.Y, mw, r.Height);
                    if (goldTail)
                    {
                        string head = meta[..(cut + 3)], tail = meta[(cut + 3)..];
                        int tw = TextRenderer.MeasureText(g, tail, metaFont, Size.Empty, TextFormatFlags.NoPadding).Width;
                        TextRenderer.DrawText(g, tail, metaFont, new Rectangle(r.Right - 10 - tw, r.Y, tw + 2, r.Height), Theme.Gold, flags);
                        TextRenderer.DrawText(g, head, metaFont, new Rectangle(mr.X, r.Y, mr.Width - tw, r.Height), Theme.Muted, flags | TextFormatFlags.Right);
                    }
                    else TextRenderer.DrawText(g, meta, metaFont, mr, Theme.Muted, flags | TextFormatFlags.Right);
                }
                var font = row.Section ? _sectionFont : step ? Font : _bold;
                Color headInk = row.Dim ? Theme.Mix(Theme.Muted, Theme.Surface, 0.25f) : row.Section ? Theme.Text : step ? Theme.Text : row.Highlight ? Theme.Text : Theme.Gold;
                TextRenderer.DrawText(g, row.Header, font, new Rectangle(hx, r.Y, Math.Max(0, r.Right - 14 - mw - hx), r.Height), headInk, flags);
                continue;
            }
            if (row.Line is not { } l)
            {
                // a note (no lines yet, the same lines as Everyday) or a step's "Show its day ›"
                bool link = row.Role == LinesRole.StepLink;
                if (sel) { using var sb = new SolidBrush(selFill); g.FillRectangle(sb, r); using var a = new SolidBrush(Theme.Accent); g.FillRectangle(a, r.X, r.Y, 3, r.Height); }
                TextRenderer.DrawText(g, row.Note, Font, new Rectangle(r.X + (link ? 40 : 26), r.Y, Math.Max(0, r.Width - 46), r.Height), link ? Theme.Gold : Theme.Muted, flags);
                g.DrawLine(rule, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
                continue;
            }
            if (sel)
            {
                using var sb = new SolidBrush(selFill);
                g.FillRectangle(sb, r);
                using var ab = new SolidBrush(Theme.Accent);
                g.FillRectangle(ab, r.X, r.Y, 3, r.Height);
            }
            g.DrawLine(rule, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
            bool changed = l.Altered || l.Edited;
            bool muted = row.Sign is RowMark.Repeat or RowMark.Jump || (IsMuted?.Invoke(l) ?? false);
            Color gold = !l.Edited && l.Origin is { Kind: TextContributor.DialogueSwap } ? Theme.Mix(Theme.Gold, Theme.Muted, 0.55f) : Theme.Gold;
            // ID, on the right, dim (with its marks: new, ⚠ runs off the box)
            string id = l.Label;
            int idx = idRight - idW;
            int marks = 0;
            if (l.Added)
            {
                int nw = TextRenderer.MeasureText("new", Font).Width;
                TextRenderer.DrawText(g, "new", Font, new Rectangle(idx, r.Y, nw, r.Height), sel ? Theme.Text : Theme.Accent, flags);
                marks += nw + 2;
            }
            if (changed && (IsMisfit?.Invoke(l) ?? false))
            {
                int ww = TextRenderer.MeasureText("⚠", _signs ??= new Font("Segoe UI Symbol", Font.Size)).Width - 2;
                TextRenderer.DrawText(g, "⚠", _signs, new Rectangle(idx + marks, r.Y, ww + 4, r.Height), Theme.Warn, flags);
                marks += ww + 2;
            }
            TextRenderer.DrawText(g, id, Font, new Rectangle(idx + marks, r.Y, Math.Max(0, idW - marks), r.Height), sel ? Theme.Text : Theme.Muted, flags | TextFormatFlags.Right);
            if (row.Role == LinesRole.SharedNote)
            {
                // under Masks: "Every mask ends with: “Alright, no rules today!”"
                string lead = (row.When ?? "Every mask ends with") + ":  ";
                int lw0 = TextRenderer.MeasureText(g, lead, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
                TextRenderer.DrawText(g, lead, Font, new Rectangle(r.X + 26, r.Y, lw0, r.Height), Theme.Muted, flags);
                System.Windows.Forms.TextRenderer.DrawText(g, "“" + l.Preview + "”", _bold, new Rectangle(r.X + 26 + lw0, r.Y, Math.Max(0, idx - 8 - r.X - 26 - lw0), r.Height), changed ? gold : Theme.Text, flags);
                continue;
            }
            // When: plain words, upright
            var whenColor = sel ? Theme.Text : Theme.Mix(Theme.Text, Theme.Muted, 0.38f);
            TextRenderer.DrawText(g, row.When ?? "", Font, new Rectangle(whenX + 18, r.Y, Math.Max(0, lineX - whenX - 28), r.Height), whenColor, flags);
            // Line: a dot before it when changed; ▸ an answer, ↻ said again, ↩ back to a line above, ≠ a kept edit
            int x = lineX + Math.Min(row.Depth, 4) * 8;
            if (changed) TextRenderer.DrawText(g, "•", _bold, new Rectangle(x, r.Y, 10, r.Height), sel ? Theme.Text : Theme.Accent, flags);
            x += 11;
            if (row.Sign != RowMark.None)
            {
                string sign = row.Sign switch { RowMark.Answer => "▸", RowMark.Repeat => "↻", RowMark.Stale => "≠", _ => "↩" };
                TextRenderer.DrawText(g, sign, _signs ??= new Font("Segoe UI Symbol", Font.Size), new Rectangle(x - 2, r.Y, SignW, r.Height), sel ? Theme.Text : row.Sign == RowMark.Answer ? Theme.Accent : row.Sign == RowMark.Stale ? Theme.Warn : Theme.Muted, flags);
                x += SignW;
            }
            if (PlaysOnce?.Invoke(l) == true) { OnceFlag.Draw(g, Font, x, r.Y + r.Height / 2f); x += OnceFlag.WidthOf(Font) + 5; }
            int room = Math.Max(0, idx - 10 - x);
            string preview = l.Preview.Length > 0 ? l.Preview : "(no text)";
            Color ink = changed ? gold : muted && !sel ? Theme.Muted : Theme.Text;
            int tw2 = System.Windows.Forms.TextRenderer.MeasureText(g, preview, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            if (row.After is { } after && tw2 < room - 60)
            {
                System.Windows.Forms.TextRenderer.DrawText(g, preview, Font, new Rectangle(x, r.Y, tw2 + 2, r.Height), ink, flags);
                var small = _italic ??= new Font(Font, FontStyle.Italic);
                TextRenderer.DrawText(g, after, small, new Rectangle(x + tw2 + 10, r.Y, Math.Max(0, room - tw2 - 10), r.Height), Theme.Muted, flags);
            }
            else System.Windows.Forms.TextRenderer.DrawText(g, preview, Font, new Rectangle(x, r.Y, room, r.Height), ink, flags);
        }
        if (_rows.Count == 0)
            TextRenderer.DrawText(g, "No lines", Font, new Rectangle(0, 0, w, Math.Min(h, rowH * 2)), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        g.DrawRectangle(line, 0, 0, ClientSize.Width - 1, h - 1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (_linesMode) { PaintLines(g); return; }
        int w = ClientSize.Width - (_bar.Visible ? _bar.Width : 0), h = ClientSize.Height;
        using (var bg = new SolidBrush(Theme.Surface)) g.FillRectangle(bg, ClientRectangle);
        _bold ??= new Font(Font, FontStyle.Bold);
        int rowH = RowH;
        if (_labelW < 0) _labelW = _longest.Length == 0 ? 0 : TextRenderer.MeasureText(_longest, Font).Width + (_anyAdded ? TextRenderer.MeasureText("new", Font).Width + 2 : 0);
        int labelFull = Math.Clamp(_labelW, 60, Math.Max(60, (int)(w * 0.38)));
        // in a conversation the words matter more than a long label: the column is as wide as an ordinary one
        if (_nested) labelFull = Math.Min(labelFull, TextRenderer.MeasureText("EponaSongTalk_00", Font).Width);
        int answerW = TextRenderer.MeasureText("00000", Font).Width;
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        using var line = new Pen(Theme.Border);
        for (int i = _top, y = 1; i < _rows.Count && y < h; i++, y += rowH)
        {
            var row = _rows[i];
            var r = new Rectangle(1, y, w - 2, rowH);
            int labelW = row.Sign == RowMark.Answer ? Math.Min(labelFull, answerW) : labelFull;      // an answer's label is a number
            int indent = Math.Min(row.Depth, MaxIndent) * IndentStep;
            if (row.Line is not { } l)
            {
                if (row.Header == null)
                {
                    // a condition: what the rows under it depend on
                    TextRenderer.DrawText(g, row.Note, _italic ??= new Font(Font, FontStyle.Italic), new Rectangle(r.X + 17 + indent, r.Y, Math.Max(0, r.Width - 19 - indent), r.Height), Theme.Muted, flags);
                    continue;
                }
                using (var hb = new SolidBrush(i == _sel ? (Focused ? Theme.Mix(Theme.Surface, Theme.Accent, 0.32f) : Theme.SurfaceAlt) : Theme.Mix(Theme.Surface, Theme.SurfaceAlt, 0.6f))) g.FillRectangle(hb, r);
                if (i == _sel) { using var hs = new SolidBrush(Theme.Accent); g.FillRectangle(hs, r.X, r.Y, 3, r.Height); }
                if (!(i + 1 < _rows.Count && _rows[i + 1].Tail)) g.DrawLine(line, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
                string count = row.Count.ToString();
                int cw = TextRenderer.MeasureText(count, Font).Width + 6;
                int hx = r.X + 6;
                var nameFont = row.Section ? (_sectionFont ??= new Font(Font.FontFamily, Font.Size + 1, FontStyle.Bold)) : _bold;
                Color nameColor = row.Section ? Theme.Text : Theme.Gold;
                if (row.Section && !(i == _sel))
                    using (var sb2 = new SolidBrush(Theme.Mix(Theme.SurfaceAlt, Theme.Accent, 0.18f))) g.FillRectangle(sb2, r);
                if (row.Highlight)
                {
                    // the places a character was moved to: an olive-yellow fill, brighter while selected
                    using var yb = new SolidBrush(Theme.Mix(Theme.Surface, Yellow, i == _sel ? 0.5f : 0.35f));
                    g.FillRectangle(yb, r);
                    if (i == _sel) { using var hs2 = new SolidBrush(Theme.Accent); g.FillRectangle(hs2, r.X, r.Y, 3, r.Height); }
                    nameColor = Theme.Text;
                }
                if (row.Tail)
                {
                    TextRenderer.DrawText(g, row.Header, nameFont, new Rectangle(hx + 13, r.Y, r.Width - 21, r.Height), nameColor, flags);
                    continue;
                }
                if (row.Key != null)
                {
                    // a group that folds: a small triangle, pointing down while open
                    int cx = hx + 4, cy = r.Y + r.Height / 2;
                    Point[] tri = row.Folded ? [new(cx - 2, cy - 4), new(cx + 3, cy), new(cx - 2, cy + 4)] : [new(cx - 4, cy - 2), new(cx + 4, cy - 2), new(cx, cy + 3)];
                    using var tb = new SolidBrush(Theme.Muted);
                    g.FillPolygon(tb, tri);
                    hx += 13;
                }
                // how many of its lines read differently than in the game
                int changed = 0;
                if (row.Members != null) foreach (var m in row.Members) if (m.Altered) changed++;
                if (changed > 0)
                {
                    string note = changed + " changed";
                    int nw = TextRenderer.MeasureText(note, Font).Width + 4;
                    if (r.Right - cw - nw - hx > 60)
                    {
                        TextRenderer.DrawText(g, note, Font, new Rectangle(r.Right - cw - nw, r.Y, nw, r.Height), Theme.Gold, flags | TextFormatFlags.Right);
                        cw += nw + 4;
                    }
                }
                int room = r.Right - cw - 4 - hx;
                int nameW = Math.Min(room, TextRenderer.MeasureText(row.Header, nameFont).Width);
                TextRenderer.DrawText(g, row.Header, nameFont, new Rectangle(hx, r.Y, nameW, r.Height), nameColor, flags);
                TextRenderer.DrawText(g, count, Font, new Rectangle(r.Right - cw, r.Y, cw - 4, r.Height), Theme.Muted, flags | TextFormatFlags.Right);
                continue;
            }
            bool sel = i == _sel;
            if (sel)
            {
                using var sb = new SolidBrush(Focused ? Theme.Mix(Theme.Surface, Theme.Accent, 0.32f) : Theme.SurfaceAlt);
                g.FillRectangle(sb, r);
                using var ab = new SolidBrush(Theme.Accent);
                g.FillRectangle(ab, r.X, r.Y, 3, r.Height);
            }
            // listed before (said again, or the talk comes back to it): quieter, like an unspoken line
            bool again = row.Sign is RowMark.Repeat or RowMark.Jump;
            bool muted = again || (IsMuted?.Invoke(l) ?? false);
            // a line that reads differently than in the game is gold, like a modded model in the Characters list
            bool altered = l.Altered;
            // a line the player swap wrote (not edited since) is a paler gold: the user's own changes stand out (DLG-UI2)
            Color gold = !l.Edited && l.Origin is { Kind: TextContributor.DialogueSwap } ? Theme.Mix(Theme.Gold, Theme.Muted, 0.55f) : Theme.Gold;
            Color text = altered ? gold : muted && !sel ? Theme.Muted : Theme.Text;
            int x = r.X + 6;
            // marker column: • edited
            if (l.Edited && !l.Added) TextRenderer.DrawText(g, "•", _bold, new Rectangle(x, r.Y, 10, r.Height), sel ? Theme.Text : Theme.Accent, flags);
            x += 11 + indent;
            if (row.Sign != RowMark.None)
            {
                // ▸ an answer, ↻ said again, ↩ back to a line listed further up
                string sign = row.Sign switch { RowMark.Answer => "▸", RowMark.Repeat => "↻", RowMark.Stale => "≠", _ => "↩" };
                TextRenderer.DrawText(g, sign, _signs ??= new Font("Segoe UI Symbol", Font.Size), new Rectangle(x - 2, r.Y, SignW, r.Height), sel ? Theme.Text : row.Sign == RowMark.Answer ? Theme.Accent : row.Sign == RowMark.Stale ? Theme.Warn : Theme.Muted, flags);
                x += SignW;
            }
            int lw = labelW;
            if (l.Added)
            {
                int nw = TextRenderer.MeasureText("new", Font).Width;
                TextRenderer.DrawText(g, "new", Font, new Rectangle(x + lw - nw, r.Y, nw, r.Height), sel ? Theme.Text : Theme.Accent, flags);
                lw -= nw + 2;
            }
            if (altered && (IsMisfit?.Invoke(l) ?? false))
            {
                int ww = TextRenderer.MeasureText("⚠", _signs ??= new Font("Segoe UI Symbol", Font.Size)).Width - 4;
                TextRenderer.DrawText(g, "⚠", _signs, new Rectangle(x + lw - ww, r.Y, ww + 4, r.Height), Theme.Warn, flags);
                lw -= ww + 2;
            }
            TextRenderer.DrawText(g, l.Label, Font, new Rectangle(x, r.Y, lw, r.Height), text, flags);
            x += labelW + 8;
            string preview = l.Preview;
            // an answer is what the player says: its words are the row, so they get the full text colour
            System.Windows.Forms.TextRenderer.DrawText(g, preview.Length > 0 ? preview : Loc.T("(no text)"), Font, new Rectangle(x, r.Y, Math.Max(0, r.Right - x - 2), r.Height),
                altered ? gold : preview.Length > 0 ? (muted && !sel ? Theme.Muted : row.Sign == RowMark.Answer ? Theme.Text : Theme.Mix(Theme.Text, Theme.Muted, 0.35f)) : Theme.Muted, flags);
        }
        if (_rows.Count == 0)
            TextRenderer.DrawText(g, "No lines", Font, new Rectangle(0, 0, w, Math.Min(h, rowH * 2)), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        g.DrawRectangle(line, 0, 0, ClientSize.Width - 1, h - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _bold?.Dispose(); _italic?.Dispose(); _signs?.Dispose(); _sectionFont?.Dispose(); _tip.Dispose(); }
        base.Dispose(disposing);
    }
}
