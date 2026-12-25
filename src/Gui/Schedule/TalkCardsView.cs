using System.Drawing.Drawing2D;
using OotModStudio.Dialogue;

namespace OotModStudio.Gui.Schedule;

/// The Day view's conversations as cards (<see cref="TalkCards"/>): each opens to its parts ("The first time", "Later
/// visits", …), a part to its lines in the order they are said, with the speaker's head beside them; the player's answers
/// are buttons, and what the picked one leads to follows. A click on a line opens it in the line editor.
/// Keys: Up/Down move, Left/Right pick an answer or close and open, Enter opens (on a line: the caret goes to its text).
internal sealed class TalkCardsView : Control
{
    enum Kind { Card, Part, Line, Answers, Note, Back }
    sealed record Item(Kind Kind, TalkCard Card, TalkPart? Part, TalkStep? Step, int Y, int H, int X)
    {
        public List<(Rectangle R, int Index)> Chips = [];
        public string Key => Kind switch { Kind.Card => Card.Key, Kind.Part => Part!.Key, _ => Part!.Key + "#" + Kind + Step!.Row };
    }

    readonly VScrollBar _bar = new() { Dock = DockStyle.Right, Visible = false, TabStop = false };
    IReadOnlyList<TalkCard> _cards = [];
    readonly HashSet<string> _open = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<int, int>> _picks = new(StringComparer.Ordinal);
    List<Item> _items = [];
    string? _at, _hover;
    int _height;
    /// The bar is on (its own Visible reads false while the tab is hidden).
    bool _scrolls;
    string _empty = "";
    Font _bold;

    /// The line a reference names ("file:label"); null: the message files do not have it.
    public Func<string, DialogueLine?>? Find { get; set; }
    /// Whether a line plays only once in the game (the flag with a 1).
    public Func<string, bool>? PlaysOnce { get; set; }
    readonly OwnedToolTip _tip = new() { AutoPopDelay = 20000, InitialDelay = 350 };
    string? _tipText;
    /// Draws the head of the one who says a line into a rectangle (the line's message file names them).
    public Action<Graphics, string, Rectangle>? DrawHead { get; set; }
    /// A line (or an answer) was picked; true: the caret goes into the editor.
    public event Action<string, bool>? LinePicked;

    /// The line being edited, shared with the editor.
    public OpenLine Open
    {
        get => _line;
        set { _line.Changed -= OpenChanged; _line = value; _line.Changed += OpenChanged; OpenChanged(); }
    }
    OpenLine _line = new();
    string? _selected; bool _asked;
    /// The reference of the open line where these cards say it (it is marked); null: they don't.
    public string? Selected
    {
        get
        {
            if (!_asked && Find != null) { _selected = _line.In(_cards, Find); _asked = true; }
            return _selected;
        }
    }
    void OpenChanged()
    {
        _asked = false; _selected = null;
        AccessibleDescription = Selected == null ? null : _line.Line?.Preview;
        Invalidate();
    }

    /// Other cards came and no line of them was picked or shown since.
    public bool Fresh { get; private set; } = true;
    public IReadOnlyList<TalkCard> Cards => _cards;

    public TalkCardsView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "Conversations";
        _bold = new Font(Font, FontStyle.Bold);
        Controls.Add(_bar);
        _bar.ValueChanged += (_, _) => Invalidate();
        Theme.Changed += Invalidate;
        Loc.Changed += Relay;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _line.Changed -= OpenChanged; Theme.Changed -= Invalidate; Loc.Changed -= Relay; _bold.Dispose(); _tip.Dispose(); }
        base.Dispose(disposing);
    }

    void Relay() { Lay(); Invalidate(); }

    /// The cards shown. The same cards again (an edit, an undo) keep what is open and picked; others open on their first
    /// part. <paramref name="empty"/>: what to say when there are none.
    public void Show(IReadOnlyList<TalkCard> cards, string empty)
    {
        bool same = cards.Count > 0 && cards.Select(c => c.Key).SequenceEqual(_cards.Select(c => c.Key));
        _cards = cards;
        _empty = empty;
        _asked = false; _selected = null;
        if (!same)
        {
            _open.Clear(); _picks.Clear();
            _at = null; Fresh = true;
            if (_scrolls) _bar.Value = 0;
            if (cards.Count > 0) { _open.Add(cards[0].Key); if (cards[0].Parts.Count > 0) _open.Add(cards[0].Parts[0].Key); }
        }
        Lay();
        Invalidate();
    }

    // ------------------------------------------------------------------ layout

    int Line => Math.Max(16, TextRenderer.MeasureText("Ag", Font).Height);
    int S => Math.Max(4, Line / 3);
    int Head => Line + S;

    IReadOnlyDictionary<int, int> PicksOf(TalkPart p) => _picks.GetValueOrDefault(p.Key) ?? [];

    void Lay()
    {
        var items = new List<Item>();
        int y = 0, w = Math.Max(120, ClientSize.Width - (_scrolls ? _bar.Width : 0)), s = S, line = Line;
        foreach (var c in _cards)
        {
            items.Add(new Item(Kind.Card, c, null, null, y, line + 4 * s, 2 * s));
            y += line + 4 * s;
            if (_open.Contains(c.Key))
            {
                foreach (var p in c.Parts)
                {
                    if (p.Title.Length > 0) { items.Add(new Item(Kind.Part, c, p, null, y, line + 2 * s, 5 * s)); y += line + 2 * s; }
                    if (p.Title.Length > 0 && !_open.Contains(p.Key)) continue;
                    foreach (var step in TalkCards.Follow(c, p, PicksOf(p)))
                    {
                        int x = 7 * s + Math.Min(step.Depth, 6) * 4 * s;
                        if (step.Kind == TalkStepKind.Line && Find?.Invoke(step.Reference!) == null) continue;
                        var kind = step.Kind switch { TalkStepKind.Line => Kind.Line, TalkStepKind.Answers => Kind.Answers, TalkStepKind.Note => Kind.Note, _ => Kind.Back };
                        var it = new Item(kind, c, p, step, y, kind == Kind.Line ? Head + s : line + s, x);
                        if (kind == Kind.Answers)
                        {
                            // the answers side by side, on as many rows as they need
                            int cx = x + TextRenderer.MeasureText(Loc.T("You answer"), Font).Width + s, cy = y + s / 2, ch = line + s;
                            int first = cx;
                            for (int i = 0; i < step.Answers!.Count; i++)
                            {
                                int cw = Math.Min(System.Windows.Forms.TextRenderer.MeasureText(AnswerText(step.Answers[i]), Font).Width + 3 * s, Math.Max(60, w - first - 2 * s));
                                if (cx > first && cx + cw > w - 2 * s) { cx = first; cy += ch + s / 2; }
                                it.Chips.Add((new Rectangle(cx, cy, cw, ch), i));
                                cx += cw + s;
                            }
                            it = it with { H = cy + ch + s - y };
                        }
                        items.Add(it);
                        y += it.H;
                    }
                }
                y += s;
            }
            y += s;
        }
        _items = items;
        _height = y;
        int view = Math.Max(1, ClientSize.Height);
        bool need = _height > view;
        if (_scrolls != need) { _scrolls = _bar.Visible = need; if (need) { Lay(); return; } }
        _bar.Maximum = Math.Max(0, _height - 1);
        _bar.LargeChange = view;
        _bar.SmallChange = line * 2;
        if (!need) _bar.Value = 0; else if (_bar.Value > _height - view) _bar.Value = Math.Max(0, _height - view);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Lay(); }
    protected override void OnFontChanged(EventArgs e) { _bold.Dispose(); _bold = new Font(Font, FontStyle.Bold); base.OnFontChanged(e); Lay(); }

    int Top => _scrolls ? _bar.Value : 0;

    // (the game's own words are drawn with Windows Forms' TextRenderer: the one of this namespace translates)
    string AnswerText(TalkAnswer a) => a.Reference != null && Find?.Invoke(a.Reference) is { } l ? l.Preview : Loc.T(a.Text ?? "…");

    /// Who says a line: its message file is named after the character ("EventFlowMsg/Npc_Hylia_Malon_Adult").
    static string Speaker(string reference)
    {
        int colon = reference.IndexOf(':');
        string file = colon < 0 ? reference : reference[..colon];
        return file[(file.LastIndexOf('/') + 1)..];
    }

    static string LinesText(int n) => Loc.T($"{n} line{(n == 1 ? "" : "s")}");

    // ------------------------------------------------------------------ painting

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int w = ClientSize.Width - (_scrolls ? _bar.Width + 4 : 1), s = S, top = Top;
        const TextFormatFlags one = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        if (_cards.Count == 0)
        {
            TextRenderer.DrawText(g, Loc.T(_empty), Font, new Rectangle(0, 0, w, Height), Theme.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }
        // the cards' frames
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].Kind != Kind.Card) continue;
            int j = i + 1;
            while (j < _items.Count && _items[j].Kind != Kind.Card) j++;
            int bottom = _items[j - 1].Y + _items[j - 1].H + (j - 1 > i ? s : 0);
            var box = new RectangleF(.5f, _items[i].Y - top + .5f, w - 1, bottom - _items[i].Y - 1);
            if (box.Bottom < 0 || box.Top > Height) continue;
            using var path = TimelineView.Rounded(box, 6);
            using var fill = new SolidBrush(Theme.Surface);
            using var edge = new Pen(Theme.Border);
            g.FillPath(fill, path);
            g.DrawPath(edge, path);
        }
        foreach (var it in _items)
        {
            var r = new Rectangle(0, it.Y - top, w, it.H);
            if (r.Bottom < 0 || r.Top > Height) continue;
            bool at = Focused && it.Key == _at, hot = it.Key == _hover;
            bool sel = it.Kind == Kind.Line && it.Step!.Reference == Selected;
            if (sel || hot && it.Kind is not (Kind.Note or Kind.Answers))
                using (var b = new SolidBrush(sel ? Theme.TabActiveTop : Theme.Hover)) g.FillRectangle(b, new Rectangle(1, r.Y + 1, w - 2, r.Height - 1));
            if (sel) using (var b = new SolidBrush(Theme.GoldSolid)) g.FillRectangle(b, 1, r.Y + 1, 3, r.Height - 1);
            int x = it.X;
            switch (it.Kind)
            {
                case Kind.Card:
                {
                    Arrow(g, x, r.Y + r.Height / 2f, _open.Contains(it.Card.Key), Theme.Gold);
                    x += 3 * s;
                    var speaker = it.Card.Talk.Rows.Select(x => x.Reference).FirstOrDefault(x => x != null && Find?.Invoke(x) != null);
                    if (speaker != null) { DrawHead?.Invoke(g, Speaker(speaker), new Rectangle(x, r.Y + (r.Height - Head - 2) / 2, Head + 2, Head + 2)); x += Head + 2 + s; }
                    Right(LinesText(it.Card.Lines), r, w, out int rw);
                    TextRenderer.DrawText(g, Loc.T(it.Card.Title), _bold, new Rectangle(x, r.Y, w - rw - x - 2 * s, r.Height), Theme.Text, one);
                    break;
                }
                case Kind.Part:
                {
                    using (var hair = new Pen(Theme.Mix(Theme.Surface, Theme.Border, .5f))) g.DrawLine(hair, 1, r.Y, w - 2, r.Y);
                    bool open = _open.Contains(it.Part!.Key);
                    Arrow(g, x, r.Y + r.Height / 2f, open, open ? Theme.Gold : Theme.Text);
                    x += 3 * s;
                    Right(LinesText(it.Part.Lines), r, w, out int rw);
                    string title = Loc.T(it.Part.Title);
                    var f = open ? _bold : Font;
                    int tw = Math.Min(TextRenderer.MeasureText(title, f).Width, w - rw - x - 2 * s);
                    TextRenderer.DrawText(g, title, f, new Rectangle(x, r.Y, tw, r.Height), open ? Theme.Gold : Theme.Text, one);
                    if (it.Part.Detail.Length > 0) TextRenderer.DrawText(g, Loc.T(it.Part.Detail), Font, new Rectangle(x + tw + s, r.Y, Math.Max(1, w - rw - x - tw - 3 * s), r.Height), Theme.Muted, one);
                    break;
                }
                case Kind.Line:
                {
                    var line = Find!(it.Step!.Reference!)!;
                    DrawHead?.Invoke(g, Speaker(it.Step.Reference!), new Rectangle(x, r.Y + (r.Height - Head) / 2, Head, Head));
                    x += Head + s;
                    if (PlaysOnce?.Invoke(it.Step.Reference!) == true) { OnceFlag.Draw(g, Font, x, r.Y + r.Height / 2f); x += OnceFlag.WidthOf(Font) + s; }
                    System.Windows.Forms.TextRenderer.DrawText(g, (line.Edited || line.Altered || line.Added ? "• " : "") + line.Preview, Font, new Rectangle(x, r.Y, Math.Max(10, w - x - 2 * s), r.Height), line.Edited || line.Altered || line.Added ? Theme.Gold : Theme.Text, one);
                    break;
                }
                case Kind.Answers:
                    TextRenderer.DrawText(g, Loc.T("You answer"), Font, new Rectangle(x, r.Y + s / 2, w, Line + s), Theme.Muted, one);
                    foreach (var (chip, i) in it.Chips)
                    {
                        var cr = chip with { Y = chip.Y - top };
                        bool on = i == it.Step!.Picked;
                        using var path = TimelineView.Rounded(cr, cr.Height / 2f);
                        using (var b = new SolidBrush(on ? Theme.Accent : Theme.SurfaceAlt)) g.FillPath(b, path);
                        using (var p = new Pen(on ? Theme.Accent : hot ? Theme.Gold : Theme.Border)) g.DrawPath(p, path);
                        System.Windows.Forms.TextRenderer.DrawText(g, AnswerText(it.Step.Answers![i]), Font, cr, on ? Theme.OnAccent : Theme.Text, one | TextFormatFlags.HorizontalCenter);
                    }
                    break;
                case Kind.Note:
                    TextRenderer.DrawText(g, Loc.T(it.Step!.Text), Font, new Rectangle(x, r.Y, w - x - s, r.Height), Theme.Muted, one);
                    break;
                case Kind.Back:
                    System.Windows.Forms.TextRenderer.DrawText(g, "↩ " + Loc.T("goes on from:") + " " + (Find?.Invoke(it.Step!.Reference!)?.Preview ?? ""), Font, new Rectangle(x, r.Y, w - x - s, r.Height), hot ? Theme.Text : Theme.Muted, one);
                    break;
            }
            if (at) ControlPaint.DrawFocusRectangle(g, new Rectangle(2, r.Y + 1, w - 4, r.Height - 2), Theme.Text, Theme.Surface);
        }

        void Right(string text, Rectangle r, int width, out int rw)
        {
            rw = TextRenderer.MeasureText(text, Font).Width;
            TextRenderer.DrawText(g, text, Font, new Rectangle(width - rw - 2 * s, r.Y, rw, r.Height), Theme.Muted, one | TextFormatFlags.Right);
        }
    }

    void Arrow(Graphics g, float x, float cy, bool open, Color ink)
    {
        float c = Line * .24f, cx = x + c;
        using var p = new Pen(ink, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(p, open ? [new PointF(cx - c, cy - c / 2), new PointF(cx, cy + c / 2), new PointF(cx + c, cy - c / 2)]
                            : [new PointF(cx - c / 2, cy - c), new PointF(cx + c / 2, cy), new PointF(cx - c / 2, cy + c)]);
    }

    // ------------------------------------------------------------------ what a click or a key does

    void Do(Item it, int chip, bool focus)
    {
        _at = it.Key;
        switch (it.Kind)
        {
            case Kind.Card: Toggle(it.Card.Key); break;
            case Kind.Part: Toggle(it.Part!.Key); break;
            case Kind.Line: Pick(it.Step!.Reference!, focus); break;
            case Kind.Back: Reveal(it.Step!.Reference!); Pick(it.Step.Reference!, false); break;
            case Kind.Answers when chip >= 0:
                if (!_picks.TryGetValue(it.Part!.Key, out var picks)) _picks[it.Part.Key] = picks = [];
                picks[it.Step!.Row] = it.Step.Answers![chip].Row;
                Lay();
                if (it.Step.Answers[chip].Reference is { } r && Find?.Invoke(r) != null) Pick(r, false);   // its own words can be edited too
                break;
        }
        Invalidate();
    }

    void Toggle(string key) { if (!_open.Remove(key)) _open.Add(key); Lay(); }

    void Pick(string reference, bool focus)
    {
        Fresh = false;
        LinePicked?.Invoke(reference, focus);
    }

    /// Opens the card and part a line is in, with the answers that lead to it picked, and scrolls to it. False: no card
    /// has it.
    public bool Reveal(string reference)
    {
        if (!_items.Any(Has))
        {
            foreach (var c in _cards)
            {
                if (TalkCards.PathTo(c, reference) is not { } path) continue;
                _open.Add(c.Key); _open.Add(path.Part.Key);
                if (!_picks.TryGetValue(path.Part.Key, out var picks)) _picks[path.Part.Key] = picks = [];
                foreach (var (menu, answer) in path.Picks) picks[menu] = answer;
                Lay();
                break;
            }
        }
        if (_items.FirstOrDefault(Has) is not { } it) return false;
        Fresh = false;
        _at = it.Key;
        Into(it);
        Invalidate();
        return true;

        bool Has(Item i) => i.Kind == Kind.Line && i.Step!.Reference == reference || i.Kind == Kind.Answers && i.Step!.Answers!.Any(a => a.Reference == reference);
    }

    void Into(Item it)
    {
        if (!_scrolls) return;
        int view = ClientSize.Height;
        if (it.Y < _bar.Value) _bar.Value = it.Y;
        else if (it.Y + it.H > _bar.Value + view) _bar.Value = Math.Clamp(it.Y + it.H - view, 0, Math.Max(0, _height - view));
    }

    /// The first line shown (what the editor opens on), null when nothing is open.
    public string? FirstShown => _items.FirstOrDefault(i => i.Kind == Kind.Line)?.Step!.Reference;

    /// The line before or after the selected one, as they are shown; null at the ends.
    public string? Beside(int by)
    {
        var lines = _items.Where(i => i.Kind == Kind.Line).Select(i => i.Step!.Reference!).ToList();
        int at = lines.IndexOf(Selected ?? "");
        if (at < 0)
        {
            // an answer is selected: the lines round its menu
            int menu = _items.FindIndex(i => i.Kind == Kind.Answers && i.Step!.Answers!.Any(a => a.Reference == Selected));
            if (menu < 0) return null;
            var near = by > 0 ? _items.Skip(menu + 1) : _items.Take(menu).Reverse();
            return near.FirstOrDefault(i => i.Kind == Kind.Line)?.Step!.Reference;
        }
        return at + by >= 0 && at + by < lines.Count ? lines[at + by] : null;
    }

    public void Go(int by) { if (Beside(by) is { } r) { Reveal(r); Pick(r, false); } }

    /// Where the selected line is, in words: "The first time · line 2".
    public (string Card, string Where)? Place
    {
        get
        {
            if (Selected is not { } sel || _items.FirstOrDefault(i => i.Kind == Kind.Line && i.Step!.Reference == sel || i.Kind == Kind.Answers && i.Step!.Answers!.Any(a => a.Reference == sel)) is not { } it) return null;
            int n = _items.Where(i => i.Kind == Kind.Line && i.Part!.Key == it.Part!.Key).ToList().FindIndex(i => i.Step!.Reference == sel) + 1;
            string part = it.Part!.Title.Length > 0 ? it.Part.Title : it.Card.Title;
            return (it.Card.Title, part + " · " + (it.Kind == Kind.Answers ? "your answer" : $"line {n}"));
        }
    }

    // ------------------------------------------------------------------ mouse and keys

    Item? ItemAt(int y) => _items.FirstOrDefault(i => y + Top >= i.Y && y + Top < i.Y + i.H);
    static int ChipAt(Item it, Point p, int top) => it.Chips.FindIndex(c => c.R.Contains(p.X, p.Y + top));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Left && ItemAt(e.Y) is { } it) Do(it, ChipAt(it, e.Location, Top), focus: e.Clicks > 1);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var it = ItemAt(e.Y);
        bool link = it != null && it.Kind != Kind.Note && (it.Kind != Kind.Answers || ChipAt(it, e.Location, Top) >= 0);
        Cursor = link ? Cursors.Hand : Cursors.Default;
        string? key = link ? it!.Key : null;
        if (key != _hover) { _hover = key; Invalidate(); }
        string? tip = it == null ? null : TipAt(it, e.X, ChipAt(it, e.Location, Top));
        if (tip != _tipText) { _tipText = tip; _tip.SetToolTip(this, tip); }
    }

    /// Over the flag: what it means; over a line or an answer: its whole text.
    string? TipAt(Item it, int x, int chip)
    {
        string? reference = it.Kind == Kind.Line ? it.Step!.Reference : it.Kind == Kind.Answers && chip >= 0 ? it.Step!.Answers![chip].Reference : null;
        if (reference == null) return it.Kind == Kind.Note ? it.Step!.Text : null;
        int flag = it.X + Head + S;
        if (it.Kind == Kind.Line && x >= flag - 2 && x <= flag + OnceFlag.WidthOf(Font) + 2 && PlaysOnce?.Invoke(reference) == true) return TalkCards.OnceTip;
        return Find?.Invoke(reference)?.PlainText;
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hover != null) { _hover = null; Invalidate(); } }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!_scrolls) return;
        _bar.Value = Math.Clamp(_bar.Value - Math.Sign(e.Delta) * Line * 3, 0, Math.Max(0, _height - ClientSize.Height));
        if (e is HandledMouseEventArgs h) h.Handled = true;
    }

    protected override bool IsInputKey(Keys k) => (k & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Enter || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var stops = _items.Where(i => i.Kind != Kind.Note).ToList();
        if (stops.Count == 0) return;
        int at = stops.FindIndex(i => i.Key == _at);
        var it = at < 0 ? null : stops[at];
        switch (e.KeyCode)
        {
            case Keys.Up or Keys.Down:
                it = stops[Math.Clamp(at < 0 ? 0 : at + (e.KeyCode == Keys.Down ? 1 : -1), 0, stops.Count - 1)];
                _at = it.Key;
                Into(it);
                if (it.Kind == Kind.Line) Pick(it.Step!.Reference!, false);
                break;
            case Keys.Enter or Keys.Space when it != null: Do(it, it.Kind == Kind.Answers ? Math.Max(0, it.Step!.Picked) : -1, focus: true); break;
            case Keys.Left or Keys.Right when it?.Kind == Kind.Answers:
                Do(it, Math.Clamp(it.Step!.Picked + (e.KeyCode == Keys.Right ? 1 : -1), 0, it.Step.Answers!.Count - 1), focus: false);
                break;
            case Keys.Left or Keys.Right when it?.Kind is Kind.Card or Kind.Part:
                if (_open.Contains(it.Kind == Kind.Card ? it.Card.Key : it.Part!.Key) != (e.KeyCode == Keys.Right)) Do(it, -1, false);
                break;
            default: return;
        }
        e.Handled = true;
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    // ------------------------------------------------------------------ tests

    /// What shows, top to bottom: the kind and its words.
    internal IReadOnlyList<(string Kind, string Text)> Described => _items.Select(i => (i.Kind.ToString(), i.Kind switch
    {
        Kind.Card => i.Card.Title, Kind.Part => i.Part!.Title, Kind.Note => i.Step!.Text ?? "", Kind.Answers => string.Join(" | ", i.Step!.Answers!.Select(AnswerText)),
        _ => Find?.Invoke(i.Step!.Reference!)?.Preview ?? "",
    })).ToList();
    internal string? FlagTipForTest(string reference) => _items.FirstOrDefault(i => i.Kind == Kind.Line && i.Step!.Reference == reference) is { } it ? TipAt(it, it.X + Head + S + 3, -1) : null;
    internal void ClickForTest(string kind, int index, int chip = -1) => Do(_items.Where(i => i.Kind.ToString() == kind).ElementAt(index), chip, false);
}
