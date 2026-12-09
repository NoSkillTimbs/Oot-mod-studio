using System.Drawing.Drawing2D;
using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Check;

namespace OotModStudio.Gui;

/// One character that can be swapped in.
/// <param name="Name">its display name</param>
/// <param name="Good">a good fit (about the target's height, with arms and legs): listed first</param>
/// <param name="FitLine">line 2: "Good fit · 98% of Malon's height", or "Poor fit: 25% taller" (Warn)</param>
/// <param name="InYourMods">one of the user's mods that are on changes this character's model</param>
/// <param name="Unusable">why it can't be swapped in (onto Link: no game character wears it), or "checking…"
/// while that is worked out; null when it can</param>
/// <param name="Which">which one, when other sources have the same name: where the game places it, else its model
/// (<see cref="SwapSourceList.TellApart"/>); null when the name is its own</param>
/// <param name="Place">the heading it is listed under in the Characters menu (its region, "Link", or its type);
/// the sources are grouped by it</param>
public sealed record SwapSource(CatalogEntry Entry, string Name, bool Good, string FitLine, bool InYourMods = false, string? Unusable = null, string? Which = null, string? Place = null);

// OWNER: E
/// The swap sources, owner-drawn as a dropdown: a title strip, then the sources grouped by where each is found, every
/// group under a header that folds it. A row has the name (+ "in your mods"), then how well it fits. In each group good
/// fits come first. Poor fits follow the panel's switch: <see cref="OnlyGood"/> on (the default) lists the good fits
/// only, plus any poor fit a search finds or that is picked; off lists them all. Sources that can't become Link are
/// greyed, below the ones that can, with the reason as line 2. Keys: Up/Down/Home/End/Page keys move, Enter or a
/// double-click swaps (not on a greyed row). Sizes come from L and S only, worked out when painting and laying out.
public sealed class SwapSourceList : Control
{
    /// A line of the list: a group header (<see cref="Source"/> null) or a source.
    public sealed record Row(string Text, SwapSource? Source, string Group)
    {
        public bool IsHeader => Source == null;
    }

    /// What a greyed source says while the game's actors are still being read.
    public const string Checking = "checking…";

    // ------------------------------------------------------------------ the pure rules (tested)

    /// The words for the sources the switch hides.
    /// <param name="Hidden">what they are called ("239 poor fits hidden"; items: "other items")</param>
    /// <param name="Switch">the switch's words ("Only good fits"; items: "Only the same kind")</param>
    public sealed record Words(string Hidden, string Switch);

    /// The Characters swap's words.
    public static readonly Words CharacterWords = new("poor fits", "Only good fits");
    /// The Items swap's: the same kind of item (a sword for a sword), and the other items.
    public static readonly Words ItemWords = new("other items", "Only the same kind");

    /// How many sources the switch hides: the poor ones, with it on and no search (the one picked is shown).
    public static int HiddenCount(IReadOnlyList<SwapSource> items, bool poorOpen, string filter, SwapSource? keep = null) =>
        poorOpen || filter.Trim().Length > 0 ? 0 : items.Count(s => !s.Good && s != keep);

    /// The list's lines: grouped by where each source is found, as the Characters menu is: "Link" first,
    /// then the regions by name, then other people, creatures, enemies, mini-bosses, bosses. In each group good fits
    /// come first, then poor ones, the usable before the greyed. A group in <paramref name="shut"/> shows only its
    /// header ("Kakariko Village (14)"); a search opens every group.
    /// <param name="onlyGood">the switch on: poor fits only when a search finds them or one is picked (<paramref name="keep"/>)</param>
    public static List<Row> LinesByPlace(IReadOnlyList<SwapSource> items, ISet<string> shut, string filter = "", Func<string, int>? order = null, bool onlyGood = false, SwapSource? keep = null)
    {
        string f = filter.Trim();
        var shown = f.Length == 0 ? items : items.Where(s => s == keep || TextOf(s).Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
        if (onlyGood && f.Length == 0) shown = shown.Where(s => s.Good || s == keep).ToList();
        var Order = order ?? CharacterPlaceOrder;
        var rows = new List<Row>();
        foreach (var g in shown.GroupBy(s => s.Place ?? "Others").OrderBy(g => Order(g.Key)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            rows.Add(new($"{g.Key} ({g.Count()})", null, g.Key));
            if (f.Length > 0 || !shut.Contains(g.Key))
                rows.AddRange(g.OrderBy(s => s.Good ? 0 : 1).ThenBy(s => s.Unusable == null ? 0 : 1).Select(s => new Row(TextOf(s), s, g.Key)));
        }
        return rows;
    }

    /// The Characters menu's order of the place groups: Link first, the regions by name, then other people,
    /// creatures, enemies, mini-bosses, bosses.
    public static int CharacterPlaceOrder(string h) => h switch
    {
        "Link" => -100, "Other people" => 2, "Creatures" => 3, "Others" => 3, "Enemies" => 4, "Mini-bosses" => 5, "Bosses" => 6, _ => 0,
    };

    /// The order of the place groups, and the one group that starts open; the rest start folded.
    /// Characters: <see cref="CharacterPlaceOrder"/> and "Link"; Items: the same kind's group first and open.
    public Func<string, int> PlaceOrder { get; set; } = CharacterPlaceOrder;
    public Func<string, bool> PlaceStartsOpen { get; set; } = g => g == "Link";

    /// The group every same-kind item source is listed under (Items): first, and open.
    public const string SameKindPlace = "Same kind";

    /// The place groups fold as they start again (another target: the groups it lists are others).
    public void ResetPlaces()
    {
        _shutPlaces.Clear();
        _placesSeeded = false;
    }

    /// A source's line 1 as read: "Hylian Man 001 · Kakariko Village" (the name, and which one when it isn't its own).
    public static string TextOf(SwapSource s) => s.Which == null ? s.Name : $"{s.Name} · {s.Which}";

    /// Line 2 of a source: how well it fits the target, in plain words.
    public static string FitLine(SwapFit.Fit fit, string targetName) =>
        fit.Good
            ? float.IsFinite(fit.HeightRatio) && fit.HeightRatio > 0 ? $"Good fit · {Math.Round(fit.HeightRatio * 100):0}% of {targetName}'s height" : "Good fit"
            : "Poor fit: " + (fit.Reason ?? "a different build");

    /// Onto Young or Adult Link: why <paramref name="e"/> can't become him (the same question the swap asks,
    /// <see cref="Import.Swap.ModelSwap.Resolve"/>), or null when it can. <paramref name="index"/> null: the game's
    /// actors are still being read (<see cref="Checking"/>).
    public static string? PlayerUnusable(ActorIndex? index, CatalogEntry e, string targetId, string targetName)
    {
        if (index == null) return Checking;
        if (e.ModelPaths.FirstOrDefault(p => p.EndsWith(".zs", StringComparison.Ordinal)) is not { } model) return $"Can't become {targetName}: it has no model file";
        return Import.Swap.ModelSwap.Resolve(index, e.Id, model, targetId, null).CanSwap ? null : $"Can't become {targetName}: no game character wears this model";
    }

    /// Look-alike sources (the game has four "Hylian Man 001"): for each entry whose display name another entry
    /// has too (any case), what tells it apart. Where the game places it (<paramref name="region"/>) when no other
    /// look-alike is placed there; else its model ("Npc_Hylia_MN_001"). Entries with a name of their own aren't in it.
    public static Dictionary<CatalogEntry, string> TellApart(IEnumerable<CatalogEntry> entries, Func<CatalogEntry, string?> region)
    {
        var which = new Dictionary<CatalogEntry, string>();
        foreach (var same in entries.GroupBy(e => e.DisplayName.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            var where = same.ToDictionary(e => e, e => region(e) is { Length: > 0 } r ? r : null);
            foreach (var e in same)
            {
                string? r = where[e];
                bool own = r != null && where.Values.Count(x => string.Equals(x, r, StringComparison.OrdinalIgnoreCase)) == 1;
                which[e] = own ? r! : e.Id;
            }
        }
        return which;
    }

    // ------------------------------------------------------------------ state

    List<SwapSource> _items = [];
    List<Row> _rows = [];
    bool _poorOpen;
    string _filter = "";
    int _selected = -1, _hover = -1;
    int _top;                    // scrolled by, in pixels
    bool _dragThumb; int _dragFrom, _dragTop;

    /// The selection moved (null: none).
    public event Action<SwapSource?>? SelectedChanged;
    /// Enter or a double-click on a usable source: do the panel's primary action.
    public event Action<SwapSource>? Activated;
    /// The switch was turned (<see cref="OnlyGood"/>).
    public event Action? PoorToggled;
    /// The lines were made again (another source list, the switch, a search): the hidden count may have changed.
    public event Action? RowsChanged;

    public SwapSourceList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                 | ControlStyles.UserPaint | ControlStyles.Selectable | ControlStyles.StandardDoubleClick, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "Characters to swap in";
    }

    public IReadOnlyList<SwapSource> Items => _items;

    /// What the switch and the hidden line say (Characters or Items: <see cref="ItemWords"/>).
    public Words GroupWords { get; set; } = CharacterWords;
    public IReadOnlyList<Row> Rows => _rows;
    /// What the list says when it has no lines.
    public string EmptyText { get => _empty; set { _empty = value; Invalidate(); } }
    string _empty = "No characters to swap in.";

    /// The switch off: every poor fit is listed (<see cref="OnlyGood"/> is its opposite).
    public bool PoorOpen { get => _poorOpen; set { if (_poorOpen == value) return; _poorOpen = value; Relayout(); PoorToggled?.Invoke(); } }

    /// "Only good fits" (Items: "Only the same kind"): on (the default), the poor fits are left out of the list,
    /// except those a search finds and the one picked.
    public bool OnlyGood { get => !_poorOpen; set => PoorOpen = !value; }

    /// How many sources the switch hides now ("239 poor fits hidden").
    public int Hidden => HiddenCount(_items, _poorOpen, _filter, Selected);

    /// Only sources whose name contains this (a search opens the poor fits too).
    public string Filter { get => _filter; set { value ??= ""; if (_filter == value) return; _filter = value; Relayout(); } }

    /// Replaces the sources; the selected one stays selected when it is still there (by its entry).
    public void SetSources(IEnumerable<SwapSource> items)
    {
        var keep = Selected?.Entry;
        _items = items.ToList();
        _rows = Build(keep == null ? null : _items.FirstOrDefault(s => s.Entry == keep));
        _selected = keep == null ? -1 : _rows.FindIndex(r => r.Source?.Entry == keep);
        ClampTop();   // the same list refilled (new "in your mods" marks) keeps its place
        Invalidate();
        RowsChanged?.Invoke();
        if (keep != null && _selected < 0) SelectedChanged?.Invoke(null);
    }

    /// Back to the first line (another character's sources).
    public void ScrollToTop() { _top = 0; Invalidate(); }

    /// The selected source (null: none). Setting one in a folded group opens the group.
    public SwapSource? Selected
    {
        get => _selected >= 0 && _selected < _rows.Count ? _rows[_selected].Source : null;
        set
        {
            if (value == Selected) return;
            if (value != null) _shutPlaces.Remove(value.Place ?? "Others");
            // a poor fit picked with the switch on (from a search) stays listed while it is picked
            _rows = Build(value);
            _selected = value == null ? -1 : _rows.FindIndex(r => r.Source == value);
            EnsureVisible(_selected);
            Invalidate();
            RowsChanged?.Invoke();
            SelectedChanged?.Invoke(Selected);
        }
    }

    /// Enter / double-click: the primary action, for a source that can be swapped in.
    public void ActivateSelected()
    {
        if (Selected is { Unusable: null } s) Activated?.Invoke(s);
    }

    /// The lines as shown (<see cref="LinesByPlace"/>). The first sources given fold every group but the ones that
    /// start open.
    List<Row> Build(SwapSource? keep)
    {
        if (!_placesSeeded && _items.Count > 0)
        {
            _placesSeeded = true;
            foreach (var g in _items.Select(s => s.Place ?? "Others").Distinct(StringComparer.OrdinalIgnoreCase)) if (!PlaceStartsOpen(g)) _shutPlaces.Add(g);
        }
        return LinesByPlace(_items, _shutPlaces, _filter, PlaceOrder, onlyGood: !_poorOpen, keep);
    }

    void Relayout()
    {
        var keep = Selected;
        _rows = Build(keep);
        _selected = keep == null ? -1 : _rows.FindIndex(r => r.Source == keep);
        ClampTop();
        Invalidate();
        RowsChanged?.Invoke();
        if (keep != null && _selected < 0) SelectedChanged?.Invoke(null);
    }

    // ------------------------------------------------------------------ sizes (L and S, at this control's DPI)

    int L => Metrics.L(this);
    int S => Metrics.S(this);
    /// A source row: 2L + S/2.
    public int RowHeight => 2 * L + S / 2;
    /// A group header: 2L.
    public int HeaderHeight => 2 * L;
    int HeightOf(Row r) => r.IsHeader ? HeaderHeight : RowHeight;
    int TotalHeight => _rows.Sum(HeightOf) + NoteHeight;

    /// The muted last line while the switch hides sources ("239 poor fits hidden · show them"); "" for none. It
    /// scrolls with the list (it takes none of the list's height); a click on it raises <see cref="HiddenNoteClicked"/>.
    public string HiddenNote { get => _note; set { value ??= ""; if (_note == value) return; _note = value; ClampTop(); Invalidate(); } }
    string _note = "";
    /// The hidden line was clicked (the panel turns its switch off).
    public event Action? HiddenNoteClicked;
    int NoteHeight => _note.Length > 0 ? HeaderHeight : 0;

    /// Where the hidden line is, in client coordinates (empty: none).
    internal Rectangle NoteRect => _note.Length == 0 ? Rectangle.Empty : new Rectangle(0, Head - _top + _rows.Sum(HeightOf), ClientSize.Width, NoteHeight);

    void DrawNote(Graphics g, int y, int w)
    {
        if (_note.Length == 0 || y >= ClientSize.Height) return;
        int s = S;
        var font = Theme.Shared(Theme.FontKind.Ui, Math.Max(6f, Font.SizeInPoints - 0.5f), FontStyle.Underline);
        TextRenderer.DrawText(g, _note, font, new Rectangle(2 * s, y, Math.Max(1, w - 3 * s), NoteHeight), Theme.Muted,
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
    int ThumbWidth => Math.Max(3, S / 2);

    // ---- the dropdown. A title strip at the top (it doesn't scroll), then each group under
    // a chevron header that folds it; rows split by hairlines, names grey until hovered or picked. No frame.

    /// The title strip's words.
    public string Title { get; set { field = value; Invalidate(); } } = "Characters that can be swapped in";

    /// The title strip's height.
    int Head => 2 * L;
    /// The scrolling area's height.
    int View => Math.Max(0, ClientSize.Height - Head);

    /// The place groups that are folded. Every group but Link starts folded; a group is opened (or folded) by its
    /// header, and stays as it is while the same character's sources are refilled.
    readonly HashSet<string> _shutPlaces = new(StringComparer.OrdinalIgnoreCase);
    bool _placesSeeded;

    int TopOf(int index) { int y = 0; for (int i = 0; i < index; i++) y += HeightOf(_rows[i]); return y; }

    int RowAt(int clientY)
    {
        if (clientY < Head) return -1;
        int y = Head - _top;
        for (int i = 0; i < _rows.Count; i++) { int h = HeightOf(_rows[i]); if (clientY >= y && clientY < y + h) return i; y += h; }
        return -1;
    }

    void ClampTop() => _top = Math.Clamp(_top, 0, Math.Max(0, TotalHeight - View));

    void EnsureVisible(int index)
    {
        if (index < 0) return;
        int y = TopOf(index), h = HeightOf(_rows[index]);
        if (y < _top) _top = y;
        else if (y + h > _top + View) _top = y + h - View;
        ClampTop();
    }

    /// Where the scroll thumb is drawn (empty: everything fits).
    internal Rectangle ThumbBounds => ThumbRect();

    /// The room kept clear round the scroll thumb's track.
    int ThumbRoom => Metrics.Px(this, 1.4f) + Math.Max(1, S / 4);

    /// The thumb runs in a track at the right.
    Rectangle ThumbRect()
    {
        int total = TotalHeight, view = View;
        if (total <= view || view <= 0) return Rectangle.Empty;
        int room = ThumbRoom, track = Math.Max(1, view - 2 * room);
        int h = Math.Min(track, Math.Max(L, (int)((long)track * view / total)));
        int y = Head + room + (int)((long)(track - h) * _top / Math.Max(1, total - view));
        return new Rectangle(ClientSize.Width - room - ThumbWidth, y, ThumbWidth, h);
    }

    /// A tall thumb with round ends (Theme.Pill rounds the ends of a wide pill: on a tall one its arcs stick out).
    internal static GraphicsPath ThumbShape(Rectangle r)
    {
        float d = Math.Min(r.Width, r.Height);
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 180);
        p.AddArc(r.X, r.Bottom - d, d, d, 0, 180);
        p.CloseFigure();
        return p;
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); ClampTop(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); ClampTop(); Invalidate(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); ClampTop(); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    // ------------------------------------------------------------------ input

    protected override bool IsInputKey(Keys k) => (k & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown or Keys.Enter or Keys.Space || base.IsInputKey(k);

    /// The rows the keys stop on: every source, and the group headers, which fold.
    bool Stop(int i) => i >= 0 && i < _rows.Count;

    /// Opens or closes the group under header <paramref name="i"/>.
    void ToggleGroup(int i)
    {
        string place = _rows[i].Group;
        if (!_shutPlaces.Remove(place)) _shutPlaces.Add(place);
        Relayout();
        _selected = _rows.FindIndex(r => r.IsHeader && r.Group == place);
        Invalidate();
    }

    void MoveTo(int i)
    {
        if (!Stop(i)) return;
        _selected = i;
        EnsureVisible(i);
        Invalidate();
        SelectedChanged?.Invoke(Selected);
    }

    int Step(int from, int dir)
    {
        for (int i = from + dir; i >= 0 && i < _rows.Count; i += dir) if (Stop(i)) return i;
        return from;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (HandleKey(e.KeyCode)) e.Handled = true;
    }

    /// The list's keys (also sent from the filter box above it): true when the key did something here.
    public bool HandleKey(Keys key)
    {
        int page = Math.Max(1, ClientSize.Height / Math.Max(1, RowHeight));
        switch (key)
        {
            case Keys.Down: MoveTo(Step(_selected, 1)); break;
            case Keys.Up: MoveTo(_selected < 0 ? Step(-1, 1) : Step(_selected, -1)); break;
            case Keys.Home: MoveTo(Step(-1, 1)); break;
            case Keys.End: MoveTo(Step(_rows.Count, -1)); break;
            case Keys.PageDown: { int i = _selected; for (int k = 0; k < page; k++) i = Step(i, 1); MoveTo(i); break; }
            case Keys.PageUp: { int i = Math.Max(_selected, 0); for (int k = 0; k < page; k++) i = Step(i, -1); MoveTo(i); break; }
            case Keys.Enter or Keys.Space when _selected >= 0 && _rows[_selected].IsHeader: ToggleGroup(_selected); break;
            case Keys.Enter: ActivateSelected(); break;
            default: return false;
        }
        return true;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        var thumb = ThumbRect();
        if (!thumb.IsEmpty && e.X >= thumb.Left - 2) { _dragThumb = true; _dragFrom = e.Y; _dragTop = _top; if (!thumb.Contains(e.Location)) { _top = (int)((long)e.Y * TotalHeight / Math.Max(1, ClientSize.Height)) - ClientSize.Height / 2; ClampTop(); _dragTop = _top; Invalidate(); } return; }
        if (NoteRect.Contains(e.Location)) { HiddenNoteClicked?.Invoke(); return; }
        int i = RowAt(e.Y);
        if (i < 0) return;
        if (_rows[i].IsHeader) { ToggleGroup(i); return; }
        MoveTo(i);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragThumb)
        {
            int view = View, total = TotalHeight, track = Math.Max(1, view - 2 * ThumbRoom), h = ThumbRect().Height;
            _top = _dragTop + (int)((long)(e.Y - _dragFrom) * (total - view) / Math.Max(1, track - h));
            ClampTop(); Invalidate();
            return;
        }
        int i = RowAt(e.Y);
        Cursor = i >= 0 && Stop(i) ? Cursors.Hand : Cursors.Default;
        if (i != _hover) { _hover = i; Invalidate(); }
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _dragThumb = false; }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hover != -1) { _hover = -1; Invalidate(); } }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        int i = RowAt(e.Y);
        if (i >= 0 && i == _selected && !_rows[i].IsHeader) ActivateSelected();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _top -= Math.Sign(e.Delta) * RowHeight * Math.Max(1, SystemInformation.MouseWheelScrollLines);
        ClampTop();
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    // ------------------------------------------------------------------ painting (Theme colours and fonts only)

    /// The title strip, chevron headers, hairline rows.
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        int l = L, s = S, w = ClientSize.Width - (ThumbRect().IsEmpty ? 0 : ThumbWidth + 2 * ThumbRoom), head = Head;
        var regular = Theme.Shared(Theme.FontKind.Ui, Font.SizeInPoints - 0.5f);
        var small = Theme.Shared(Theme.FontKind.Ui, Math.Max(6f, Font.SizeInPoints - 1.5f));
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        var hairColor = Theme.Mix(Theme.Surface, Theme.Back, .75f);
        using var hair = new Pen(hairColor, Math.Max(1, Metrics.Px(this, 1)));
        int pad = 2 * s;
        g.SetClip(new Rectangle(0, head, ClientSize.Width, View));
        if (_rows.Count == 0)
            TextRenderer.DrawText(g, _empty, Font, new Rectangle(pad, head + s, Math.Max(1, ClientSize.Width - 2 * pad), Math.Max(1, View - 2 * s)), Theme.Muted,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter);
        int y = head - _top;
        for (int i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            int h = HeightOf(r);
            if (y + h > head && y < ClientSize.Height)
            {
                var box = new Rectangle(0, y, w, h);
                bool sel = i == _selected, hov = i == _hover;
                if (r.IsHeader)
                {
                    // ⌄ Kakariko Village (14)   /   › Enemies (3)
                    bool open = _filter.Trim().Length > 0 || !_shutPlaces.Contains(r.Group);
                    if (sel || hov) using (var b = new SolidBrush(Theme.Hover)) g.FillRectangle(b, box);
                    float c = l * .32f, cx = pad + c, cy = y + h / 2f;
                    var was = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var chev = new Pen(Theme.Text, Math.Max(1.5f, Metrics.Px(this, 2) * .9f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawLines(chev, open
                            ? [new PointF(cx - c, cy - c / 2), new PointF(cx, cy + c / 2), new PointF(cx + c, cy - c / 2)]
                            : [new PointF(cx - c / 2, cy - c), new PointF(cx + c / 2, cy), new PointF(cx - c / 2, cy + c)]);
                    g.SmoothingMode = was;
                    TextRenderer.DrawText(g, r.Text, regular, new Rectangle(pad + 2 * (int)c + s, y, w - pad - 2 * (int)c - 2 * s, h), Theme.Text, One);
                    g.DrawLine(hair, 0, y + h - 1, ClientSize.Width, y + h - 1);
                    if (sel && Focused) DrawFocus(g, box);
                }
                else
                {
                    var src = r.Source!;
                    bool grey = src.Unusable != null || !Enabled;
                    if (sel || hov) using (var b = new SolidBrush(Theme.Hover)) g.FillRectangle(b, box);
                    if (sel) using (var a = new SolidBrush(Theme.GoldSolid)) g.FillRectangle(a, 0, y, Math.Max(3, Metrics.Px(this, 3)), h);
                    // The rows read grey and turn white under the pointer or when picked
                    var ink = grey ? Theme.Mix(Theme.Muted, Theme.Surface, .35f) : sel || hov ? Theme.Text : Theme.Muted;
                    var line1 = new Rectangle(pad, y + s / 4, w - pad - s, l);
                    var line2 = new Rectangle(pad, y + s / 4 + l, w - pad - s, l);
                    var name = TextRenderer.MeasureText(g, src.Name, regular, line1.Size, One);
                    TextRenderer.DrawText(g, src.Name, regular, line1, ink, One);
                    int after = line1.X + name.Width + s;
                    if (src.InYourMods && after < line1.Right)
                    {
                        const string Mine = "in your mods";
                        TextRenderer.DrawText(g, Mine, small, new Rectangle(after, line1.Y, line1.Right - after, l), Theme.Gold, One);
                        after += TextRenderer.MeasureText(g, Mine, small, Size.Empty, One).Width + s;
                    }
                    if (src.Which != null && after < line1.Right)
                        TextRenderer.DrawText(g, src.Which, small, new Rectangle(after, line1.Y, line1.Right - after, l), Theme.Muted, One);
                    string two = src.Unusable ?? src.FitLine;
                    TextRenderer.DrawText(g, two, small, line2, src.Unusable != null || src.Good ? Theme.Mix(Theme.Muted, Theme.Surface, .2f) : Theme.Warn, One);
                    g.DrawLine(hair, 0, y + h - 1, ClientSize.Width, y + h - 1);
                    if (sel && Focused) DrawFocus(g, box);
                }
            }
            y += h;
        }
        DrawNote(g, y, w);
        var thumb = ThumbRect();
        if (!thumb.IsEmpty)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = ThumbShape(thumb);
            using var b = new SolidBrush(Theme.Mix(Theme.Surface, Theme.Text, .25f));
            g.FillPath(b, path);
        }
        g.ResetClip();
        // the title strip: a step lighter than the rows, with a hairline under it
        using (var b = new SolidBrush(Theme.Mix(Theme.Surface, Theme.Text, .07f))) g.FillRectangle(b, 0, 0, ClientSize.Width, head);
        TextRenderer.DrawText(g, Title, regular, new Rectangle(pad, 0, ClientSize.Width - 2 * pad, head), Theme.Text, One);
        g.DrawLine(hair, 0, head - 1, ClientSize.Width, head - 1);
    }

    void DrawFocus(Graphics g, Rectangle box)
    {
        using var p = new Pen(Color.FromArgb(140, Theme.Text)) { DashStyle = DashStyle.Dot };
        g.DrawRectangle(p, box.X + 2, box.Y + 1, box.Width - 5, box.Height - 3);
    }

    // ------------------------------------------------------------------ accessibility: each line is a list item

    protected override AccessibleObject CreateAccessibilityInstance() => new ListAccessible(this);

    sealed class ListAccessible(SwapSourceList owner) : ControlAccessibleObject(owner)
    {
        public override int GetChildCount() => owner._rows.Count;
        public override AccessibleObject? GetChild(int index) => index >= 0 && index < owner._rows.Count ? new RowAccessible(owner, index, this) : null;
        public override AccessibleObject? GetFocused() => owner._selected >= 0 ? GetChild(owner._selected) : base.GetFocused();
        public override AccessibleObject? GetSelected() => GetFocused();
    }

    sealed class RowAccessible(SwapSourceList owner, int index, AccessibleObject parent) : AccessibleObject
    {
        Row R => owner._rows[index];
        public override AccessibleObject Parent => parent;
        public override string? Name => R.IsHeader ? R.Text : $"{R.Source!.Name}{(R.Source.Which != null ? ", " + R.Source.Which : "")}{(R.Source.InYourMods ? ", in your mods" : "")}: {R.Source.Unusable ?? R.Source.FitLine}";
        public override AccessibleRole Role => R.IsHeader ? AccessibleRole.Grouping : AccessibleRole.ListItem;
        public override AccessibleStates State =>
            AccessibleStates.Selectable | AccessibleStates.Focusable
            | (index == owner._selected ? AccessibleStates.Selected | AccessibleStates.Focused : 0)
            | (R.Source?.Unusable != null ? AccessibleStates.Unavailable : 0);
        public override Rectangle Bounds => owner.RectangleToScreen(new Rectangle(0, owner.TopOf(index) - owner._top, owner.ClientSize.Width, owner.HeightOf(R)));
        public override string? DefaultAction => R.IsHeader ? null : R.Source!.Unusable == null ? "Swap" : null;
        public override void DoDefaultAction()
        {
            if (!R.IsHeader) { owner.MoveTo(index); owner.ActivateSelected(); }
        }
        public override void Select(AccessibleSelection flags) { if (!R.IsHeader) owner.MoveTo(index); }
    }
}
