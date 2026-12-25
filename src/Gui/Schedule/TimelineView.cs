using System.Drawing.Drawing2D;
using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// A node being dragged: from a timeline (<paramref name="From"/> names the step, <paramref name="FromCharacter"/>
/// whose it is) or from the storage box. The step is named by value: an edit made while the drag is on its way
/// rebuilds the steps, and the drop looks the live one up.
public sealed record NodeDrag(StoredNode Node, StepKey? From = null, string? FromCharacter = null)
{
    /// The drag in progress. Kept here rather than in the drag data: both ends are this program.
    public static NodeDrag? Current { get; set; }
    public const string Format = "OotModStudio.ScheduleNode";
}

/// A dragged node was dropped on a timeline: the plan that was shown is the one to carry out.
public sealed record NodeDrop(DropPlan Plan, NodeDrag Drag);

/// A character's day laid out like an animation timeline: a layer per schedule table (Default, then each
/// condition), a 24-hour ruler with a playhead, and each step a node from its start until the next step, coloured
/// by its action (the place it stands) and labelled with its animation. A second character can be pinned
/// underneath. Nodes are dragged to other times, other layers, the other character or the storage box; pieces put
/// inside a step can be resized by their left edge. Ctrl+wheel zooms, the wheel scrolls.
public sealed class TimelineView : Control
{
    CharacterSchedule? _schedule, _pinned;
    public CharacterSchedule? Schedule { get => _schedule; set { _schedule = value; _plus = null; SelectedKey = null; Relayout(); } }
    /// A second character shown under the first (to drag nodes between them).
    public CharacterSchedule? Pinned { get => _pinned; set { _pinned = value; _plus = null; Relayout(); } }
    public DependencyIndex? Dependencies { get; set; }
    /// The selected step, by value. <see cref="Selected"/> looks the live step up each time it is asked: after an
    /// edit, an undo or a reload it is the step now at that time, or nothing when there is none.
    public StepKey? SelectedKey { get; private set; }
    public CharacterSchedule? SelectedSchedule => SelectedKey is { } k ? Shown(k.Schedule) : null;
    public Segment? Selected => SelectedKey is { } k ? k.In(Shown(k.Schedule)) : null;
    /// Shows one table only (offscreen pictures).
    string? _onlyTable;

    /// The shown schedule by that name (the character's or the pinned one).
    CharacterSchedule? Shown(string name) => _schedule?.Name == name ? _schedule : _pinned?.Name == name ? _pinned : null;
    Segment? Live(StepKey key) => key.In(Shown(key.Schedule));
    /// Schedules with edits not written yet (marked in the layer column).
    public Func<CharacterSchedule, bool>? IsDirty { get; set; }
    /// Another name to show on a node than its sequence (an imported clip played through a spare sequence);
    /// null = show the sequence name.
    public Func<CharacterSchedule, string, string?>? LabelOf { get; set; }
    /// A row that belongs to a new area the character was placed in ("At Link's House"); null = its usual label.
    /// Such rows are tinted yellow, like the new places' sections of the Talk list.
    public Func<CharacterSchedule, ScheduleTable, string?>? AreaOf { get; set; }
    static readonly Color AreaYellow = Color.FromArgb(226, 186, 52);

    int _playhead = 12 * 60;
    public int PlayheadMinute { get => _playhead; set { _playhead = Math.Clamp(value, 0, Timeline.Day - 1); Invalidate(); } }

    public event Action? SelectionChanged;
    public event Action? PlayheadChanged;
    public event Action<NodeDrop>? NodeDropped;
    /// A piece's left edge was dragged to a minute.
    public event Action<StepKey, int>? StartMoved;
    public event Action? DeleteRequested;
    public event Action? NodeActivated;
    /// A step is wanted at a minute of a row: a double-click there, or a click on the "+" that follows the mouse along
    /// the row's upper edge.
    public event Action<CharacterSchedule, int, int, Point>? AddRequested;
    (Row Row, int Minute)? _plus;

    /// Where the "+" stands for a point: over a row's track, at the five-minute mark (drawn on the row's upper edge).
    (Row Row, int Minute)? PlusAt(Point p)
    {
        if (AddRequested == null || !TracksArea.Contains(p) || RowAt(p.Y) is not { T: { } t } row || row.S.InPack) return null;
        int m = (int)Math.Round(Math.Clamp(MinuteAtX(p.X), 0, Timeline.Day - 5) / 5.0) * 5;
        return Timeline.At(t, m) == null ? null : (row, m);
    }
    /// The minute under a point, at the five-minute mark.
    internal int MinuteAt(Point p) => (int)Math.Round(Math.Clamp(MinuteAtX(p.X), 0, Timeline.Day - 5) / 5.0) * 5;
    bool OnPlus(Point p) => _plus is { } at && Math.Abs(p.X - X(at.Minute)) <= 10 && p.Y <= PlusY(at.Row) + 6 && p.Y >= PlusY(at.Row) - 8;
    /// On the row's upper edge, above the steps' names: a click on a name still picks the step.
    int PlusY(Row r) => Y(r) + NodeInset + 2;

    /// Only the strip the "+" and its line stand in: it moves with the mouse, and the whole day is slow to draw.
    void InvalidatePlus()
    {
        if (_plus is not { } at) return;
        int x = (int)X(at.Minute), y = (int)PlusY(at.Row) - 9;
        Invalidate(new Rectangle(x - 10, y, 21, Math.Max(20, (int)TrackRect(at.Row).Bottom - y + 2)));
    }

    void PaintPlus(Graphics g)
    {
        if (_plus is not { } at) return;
        var tr = TrackRect(at.Row);
        float x = X(at.Minute), y = PlusY(at.Row);
        using (var guide = new Pen(Color.FromArgb(150, Theme.GoldSolid), 1f) { DashStyle = DashStyle.Dot }) g.DrawLine(guide, x, y + 7, x, tr.Bottom);
        using (var fill = new SolidBrush(Theme.GoldSolid)) g.FillEllipse(fill, x - 7, y - 7, 14, 14);
        using var ink = new Pen(Color.FromArgb(28, 24, 16), 2f);
        g.DrawLine(ink, x - 4, y, x + 4, y);
        g.DrawLine(ink, x, y - 4, x, y + 4);
    }
    public event Action? UnpinRequested;
    /// What a drop would do, while dragging (null when the drag leaves).
    public event Action<string?>? Hint;
    /// A node is about to be dragged (the storage drawer opens for it) / the drag is over.
    public event Action? DragStarting;
    public event Action? DragEnded;
    public event Action<Point>? ContextRequested;
    /// A row's header (the label column) was clicked: the day sheet shows the row (its condition, its steps, its lines).
    public event Action<CharacterSchedule, ScheduleTable>? RowHeaderClicked;

    const int LayerWidth = 214, RulerHeight = 34, RowHeight = 48, HeaderHeight = 26, NodeInset = 5, Bar = 9, DragThreshold = 5;
    static readonly Color PlayheadColor = Color.FromArgb(236, 84, 72);

    /// A layer (or a character's header when TableIndex is null). The table is looked up each time: every edit,
    /// undo and rolled-back edit rebuilds a schedule's tables, and a kept one would be a dead copy.
    sealed record Row(CharacterSchedule S, int? TableIndex, int Top, int Height)
    {
        public ScheduleTable? T => TableIndex is { } i ? S.Tables.FirstOrDefault(t => t.Index == i) : null;
        public bool IsHeader => TableIndex == null;
    }
    List<Row> _rows = [];
    int _contentHeight;
    float _zoom = 1;
    int _scrollX, _scrollY;

    // interaction state
    // steps are held by value everywhere here: nothing keeps a step object across an edit
    (Row Row, StepKey Key)? _hover, _press;
    Point _down;
    bool _scrub;
    (Row Row, StepKey Key, int Minute, int From)? _resize;
    (Row Row, StepKey Key)? _edgeHover;
    (Row Row, DropPlan Plan)? _ghost;
    readonly OwnedToolTip _tip = new();
    string? _tipText;
    int _thumbDrag;   // 1 horizontal, 2 vertical
    int _thumbFrom;
    readonly List<(CharacterSchedule S, int Table, int Start, int End, long At)> _flashes = [];
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };
    const int FlashMs = 260;

    public TimelineView()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        Font = Theme.UiFont(8.5f);
        TabStop = true;
        AllowDrop = true;
        _anim.Tick += (_, _) =>
        {
            long now = Environment.TickCount64;
            _flashes.RemoveAll(f => now - f.At > FlashMs);
            if (_flashes.Count == 0) _anim.Stop();
            Invalidate();
        };
        Theme.Changed += OnTheme;
    }

    void OnTheme() => Invalidate();

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= OnTheme; _anim.Dispose(); _tip.Dispose(); }
        base.Dispose(disposing);
    }

    // ------------------------------------------------------------------ layout

    IEnumerable<ScheduleTable> TablesOf(CharacterSchedule s) => s.Tables.Where(t => (_onlyTable == null || t.Key == _onlyTable) && (TableFilter?.Invoke(s, t) ?? true));

    /// Which rows show (a location slot's tables only); null: every row.
    public Func<CharacterSchedule, ScheduleTable, bool>? TableFilter
    {
        get => _tableFilter;
        set { _tableFilter = value; Relayout(); Invalidate(); }
    }
    Func<CharacterSchedule, ScheduleTable, bool>? _tableFilter;

    public void Relayout()
    {
        var rows = new List<Row>();
        int y = 0;
        foreach (var s in new[] { _schedule, _pinned })
        {
            if (s == null || (s == _pinned && s == _schedule)) continue;
            if (_pinned != null && _pinned != _schedule) { rows.Add(new Row(s, null, y, HeaderHeight)); y += HeaderHeight; }
            foreach (var t in TablesOf(s)) { rows.Add(new Row(s, t.Index, y, RowHeight)); y += RowHeight; }
        }
        _rows = rows;
        _contentHeight = y;
        ClampScroll();
        Invalidate();
    }

    public int PreferredHeight => RulerHeight + Math.Max(RowHeight, _contentHeight) + Bar + 4;

    int ViewWidth => Math.Max(40, Width - LayerWidth - Bar - 2);
    int ViewHeight => Math.Max(10, Height - RulerHeight - Bar - 2);
    float ContentWidth => ViewWidth * _zoom;

    void ClampScroll()
    {
        _scrollX = (int)Math.Clamp(_scrollX, 0, Math.Max(0, ContentWidth - ViewWidth));
        _scrollY = Math.Clamp(_scrollY, 0, Math.Max(0, _contentHeight - ViewHeight));
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); ClampScroll(); }

    float X(float minute) => LayerWidth + minute * ContentWidth / Timeline.Day - _scrollX;
    int MinuteAtX(int x) => (int)Math.Round((x - LayerWidth + _scrollX) * Timeline.Day / ContentWidth);
    /// The middle of a layer at a minute, in client coordinates (for tests and tools that point at the timeline).
    internal Point PointAt(CharacterSchedule s, int tableIndex, int minute)
    {
        var row = _rows.First(r => r.S == s && r.T?.Index == tableIndex);
        return new Point((int)X(minute) + 1, Y(row) + row.Height / 2);
    }

    /// That layer has a row.
    internal bool Shows(CharacterSchedule s, int tableIndex) => _rows.Any(r => r.S == s && r.T?.Index == tableIndex);

    int Y(Row r) => RulerHeight + r.Top - _scrollY;
    RectangleF TrackRect(Row r) => new(LayerWidth, Y(r) + NodeInset, ViewWidth, r.Height - NodeInset * 2);
    Rectangle TracksArea => new(LayerWidth, RulerHeight, ViewWidth, ViewHeight);

    Row? RowAt(int y) => _rows.FirstOrDefault(r => y >= Y(r) && y < Y(r) + r.Height);

    (Row Row, StepKey Key)? Hit(Point p)
    {
        if (!TracksArea.Contains(p) || RowAt(p.Y) is not { T: { } t } row) return null;
        int m = MinuteAtX(p.X);
        if (m < 0 || m >= Timeline.Day) return null;
        return Timeline.At(t, m) is { } seg ? (row, StepKey.Of(row.S, seg)) : null;
    }

    /// The piece whose (movable) left edge is under the point.
    (Row Row, StepKey Key)? EdgeHit(Point p)
    {
        if (!TracksArea.Contains(p) || RowAt(p.Y) is not { T: { } t } row) return null;
        var segs = Timeline.Segments(t);
        for (int i = 0; i < segs.Count && segs.Count > 1; i++)
            if (Math.Abs(X(segs[i].Start % Timeline.Day) - p.X) <= 4 && ScheduleEditor.CanMoveStart(t, segs[i].Entry)) return (row, StepKey.Of(row.S, segs[i]));
        return null;
    }

    /// The layer whose label column is under the point.
    Row? LabelHit(Point p) => p.X < LayerWidth && p.Y >= RulerHeight && RowAt(p.Y) is { IsHeader: false } r ? r : null;

    static IEnumerable<(int A, int B)> Parts(int start, int end)
    {
        if (end <= Timeline.Day) { yield return (start, end); yield break; }
        if (start < Timeline.Day) yield return (start, Timeline.Day);
        yield return (Math.Max(0, start - Timeline.Day), end - Timeline.Day);
    }

    /// Follows a session: every change it announces lays the layers out again (an edit, undo or reload rebuilds
    /// the tables), keeps the selection on the step now at the selected time, and takes the session's
    /// dependencies after a read. Unsaved schedules are marked by the session's own answer.
    public void Follow(ScheduleSession session)
    {
        IsDirty = session.IsDirty;
        Dependencies = session.Dependencies;
        session.Changed += c =>
        {
            if (IsDisposed) return;
            if (c.Why is ChangeReason.Load or ChangeReason.ModChange) Dependencies = session.Dependencies;
            if (!c.Touches(SessionParts.Schedules)) { Invalidate(); return; }
            Relayout();
            if (SelectedKey is { } k && Shown(k.Schedule) is { } s) Reselect(s, k.Table, k.Start);
            else Select(null, raise: false);
        };
    }

    // ------------------------------------------------------------------ public actions

    public void Select(StepKey? step, bool raise = true)
    {
        SelectedKey = step is { } k && Live(k) != null ? k : null;
        Invalidate();
        if (raise) SelectionChanged?.Invoke();
    }

    /// Selects the step running at a minute of a table (after an edit: the piece that now covers that time).
    public void Reselect(CharacterSchedule s, int tableIndex, int minute)
    {
        var t = s.Tables.FirstOrDefault(x => x.Index == tableIndex);
        var seg = t == null ? null : Timeline.At(t, ((minute % Timeline.Day) + Timeline.Day) % Timeline.Day);
        Select(seg == null ? null : StepKey.Of(s, seg), raise: false);
    }

    /// Lights up a stretch of a layer for a moment: where a drop landed.
    public void Flash(CharacterSchedule s, int tableIndex, int start, int end)
    {
        if (!SystemInformation.UIEffectsEnabled) return;
        _flashes.Add((s, tableIndex, start, end, Environment.TickCount64));
        _anim.Start();
    }

    public float Zoom
    {
        get => _zoom;
        set => ZoomAround(value, LayerWidth + ViewWidth / 2);
    }

    void ZoomAround(float zoom, int x)
    {
        zoom = Math.Clamp(zoom, 1f, 24f);
        float minute = (x - LayerWidth + _scrollX) * Timeline.Day / ContentWidth;
        _zoom = zoom;
        _scrollX = (int)(minute * ContentWidth / Timeline.Day - (x - LayerWidth));
        ClampScroll();
        Invalidate();
    }

    /// Scrolls so a minute is in view.
    public void Reveal(int minute)
    {
        float x = minute * ContentWidth / Timeline.Day;
        if (x < _scrollX + 20) _scrollX = (int)x - 40; else if (x > _scrollX + ViewWidth - 20) _scrollX = (int)x - ViewWidth + 40;
        ClampScroll();
        Invalidate();
    }

    // ------------------------------------------------------------------ painting

    static readonly Color[] Palette =
    [
        Color.FromArgb(86, 156, 214), Color.FromArgb(78, 201, 176), Color.FromArgb(220, 160, 90), Color.FromArgb(197, 134, 192),
        Color.FromArgb(214, 108, 108), Color.FromArgb(150, 190, 90), Color.FromArgb(110, 140, 230), Color.FromArgb(230, 200, 110),
        Color.FromArgb(120, 200, 220), Color.FromArgb(200, 120, 160),
    ];

    public static Color ColorOf(string action)
    {
        if (action.Length == 0) return Color.FromArgb(170, 170, 176);
        if (action.StartsWith("Wander", StringComparison.Ordinal)) return Color.FromArgb(132, 132, 132);
        if (action.StartsWith("Sleep", StringComparison.Ordinal)) return Color.FromArgb(104, 104, 168);
        if (action == "GoBackHome") return Color.FromArgb(170, 128, 96);
        int n = action.StartsWith("Action", StringComparison.Ordinal) && int.TryParse(action[6..], out var k) ? k : (action.Sum(c => c) & 7) + 1;
        return Palette[Math.Abs(n - 1) % Palette.Length];
    }

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d < 1) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Surface);
        using var bold = Theme.UiFont(8.5f, FontStyle.Bold);
        if (_schedule == null)
        {
            using var hint = Theme.UiFont(10f);
            TextRenderer.DrawText(g, "Choose a character on the left to see its day.", hint, ClientRectangle, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var area = TracksArea;

        // layers and tracks
        var clipRows = new Rectangle(0, RulerHeight, Width, ViewHeight);
        g.SetClip(clipRows);
        using (var alt = new SolidBrush(Theme.Mix(Theme.Surface, Theme.SurfaceAlt, 0.45f)))
        using (var line = new Pen(Theme.Mix(Theme.Surface, Theme.Border, 0.55f)))
            for (int i = 0; i < _rows.Count; i++)
            {
                var r = _rows[i];
                int y = Y(r);
                if (y > Height || y + r.Height < RulerHeight) continue;
                if (r.IsHeader)
                {
                    using var hb = new SolidBrush(Theme.SurfaceAlt);
                    g.FillRectangle(hb, 0, y, Width, r.Height);
                    bool dirty = IsDirty?.Invoke(r.S) == true;
                    TextRenderer.DrawText(g, OotModStudio.Schedule.PeopleNames.Of(r.S) + (dirty ? "  •" : ""), bold, new Rectangle(10, y, Width - 60, r.Height), Theme.Gold, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                    if (r.S == _pinned)
                        TextRenderer.DrawText(g, "Unpin  ✕", Font, UnpinRect(r), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
                    continue;
                }
                if (i % 2 == 1) g.FillRectangle(alt, 0, y, Width, r.Height);
                g.DrawLine(line, 0, y + r.Height - 0.5f, Width, y + r.Height - 0.5f);
                if (r.T is not { } t) continue;
                var lr = new Rectangle(10, y + 4, LayerWidth - 18, r.Height - 8);
                string? areaLabel = AreaOf?.Invoke(r.S, t);
                if (areaLabel != null)
                {
                    using var ab = new SolidBrush(Theme.Mix(Theme.Surface, AreaYellow, 0.35f));
                    g.FillRectangle(ab, 0, y, LayerWidth, r.Height - 1);
                }
                // the condition as a plain phrase, on up to two lines; the exact flag is in the tooltip and the text view
                if (t.Index < 0 && areaLabel == null) TextRenderer.DrawText(g, "Default", bold, lr, Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                else
                {
                    const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
                    string phrase = areaLabel ?? t.FriendlyLabel;
                    int lineHeight = TextRenderer.MeasureText(g, "Ag", Font, Size.Empty, TextFormatFlags.NoPrefix).Height;
                    int h = Math.Min(lineHeight * 2, TextRenderer.MeasureText(g, phrase, Font, new Size(lr.Width, int.MaxValue), wrap).Height);
                    TextRenderer.DrawText(g, phrase, Font, new Rectangle(lr.X, lr.Y + (lr.Height - h) / 2, lr.Width, h), Theme.Text, wrap);
                }
            }

        // time grid and nodes
        g.SetClip(Rectangle.Intersect(area, clipRows));
        var (labelStep, minorStep) = Steps();
        using (var grid = new Pen(Color.FromArgb(34, Theme.Text)))
            for (int m = 0; m <= Timeline.Day; m += labelStep) { float x = X(m); if (x >= area.Left - 1 && x <= area.Right) g.DrawLine(grid, x, area.Top, x, area.Bottom); }
        foreach (var r in _rows)
        {
            if (r.T is not { } table || Y(r) > Height || Y(r) + r.Height < RulerHeight) continue;
            PaintRow(g, r, table, bold);
        }
        PaintGhost(g, bold);
        PaintPlus(g);
        g.ResetClip();

        // ruler
        using (var rb = new SolidBrush(Theme.SurfaceAlt)) g.FillRectangle(rb, 0, 0, Width, RulerHeight);
        g.SetClip(new Rectangle(LayerWidth, 0, ViewWidth, RulerHeight));
        using (var tick = new Pen(Theme.Muted))
        {
            for (int m = 0; m <= Timeline.Day; m += minorStep)
            {
                float x = X(m);
                if (x < LayerWidth - 30 || x > Width) continue;
                bool major = m % labelStep == 0;
                g.DrawLine(tick, x, RulerHeight - (major ? 10 : 5), x, RulerHeight - 1);
                if (major && m < Timeline.Day)
                    TextRenderer.DrawText(g, ScheduleEntry.Clock(m), Font, new Point((int)x + 3, 3), Theme.Muted, TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }
        }
        g.ResetClip();
        using (var edge = new Pen(Theme.Border))
        {
            g.DrawLine(edge, 0, RulerHeight - 0.5f, Width, RulerHeight - 0.5f);
            g.DrawLine(edge, LayerWidth - 0.5f, 0, LayerWidth - 0.5f, Height);
        }
        // the clock in the corner: where the playhead is
        using (var big = Theme.TitleFont(11f))
            TextRenderer.DrawText(g, ScheduleEntry.Clock(_resize?.Minute ?? _ghost?.Plan.Start ?? _playhead), big, new Rectangle(8, 0, 90, RulerHeight), Theme.Gold, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        TextRenderer.DrawText(g, "Layers", Font, new Rectangle(90, 0, LayerWidth - 98, RulerHeight), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);

        // playhead
        float px = X(_playhead);
        if (px >= LayerWidth - 1 && px <= LayerWidth + ViewWidth)
        {
            using var pen = new Pen(PlayheadColor, 1.5f);
            g.DrawLine(pen, px, RulerHeight - 2, px, RulerHeight + Math.Min(ViewHeight, _contentHeight - _scrollY));
            using var head = new SolidBrush(PlayheadColor);
            g.FillPolygon(head, [new PointF(px - 6, RulerHeight - 15), new PointF(px + 6, RulerHeight - 15), new PointF(px + 6, RulerHeight - 7), new PointF(px, RulerHeight - 1), new PointF(px - 6, RulerHeight - 7)]);
        }

        // resize line with its time
        if (_resize is { } rz)
        {
            float x = X(((rz.Minute % Timeline.Day) + Timeline.Day) % Timeline.Day);
            using var pen = new Pen(Theme.Accent, 2);
            g.DrawLine(pen, x, RulerHeight, x, Y(rz.Row) + rz.Row.Height);
            Bubble(g, ScheduleEntry.Clock(rz.Minute), x, bold);
        }
        else if (_ghost is { } gh)
        {
            var (from, to) = gh.Plan.Lands;
            Bubble(g, $"{ScheduleEntry.Clock(from)} – {ScheduleEntry.Clock(to)}", X(gh.Plan.Mode == DropMode.Insert ? gh.Plan.Start : MinuteAtX(PointToClient(Cursor.Position).X)), bold);
        }

        PaintBars(g);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, new Rectangle(1, 1, Width - 2, Height - 2));
    }

    Rectangle UnpinRect(Row r) => new(Width - 96, Y(r), 84, r.Height);

    void Bubble(Graphics g, string text, float x, Font font)
    {
        var size = TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
        var r = new RectangleF(Math.Clamp(x - size.Width / 2f - 6, LayerWidth + 2, Width - size.Width - 16), 5, size.Width + 12, 20);
        using var path = Rounded(r, 5);
        using var b = new SolidBrush(Theme.Accent);
        g.FillPath(b, path);
        TextRenderer.DrawText(g, text, font, Rectangle.Round(r), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
    }

    /// Minutes between ruler labels and between ticks, for the zoom.
    (int Label, int Minor) Steps()
    {
        float perMinute = ContentWidth / Timeline.Day;
        int label = new[] { 15, 30, 60, 120, 180, 360 }.FirstOrDefault(s => s * perMinute >= 52, 360);
        int minor = label switch { 15 => 5, 30 => 10, 60 => 15, 120 => 30, 180 => 60, _ => 120 };
        return (label, minor);
    }

    void PaintRow(Graphics g, Row row, ScheduleTable t, Font bold)
    {
        var tr = TrackRect(row);
        var segs = Timeline.Segments(t);   // sorted once per layer per paint
        for (int si = 0; si < segs.Count; si++)
        {
            var seg = segs[si];
            var key = StepKey.Of(row.S, seg);
            bool selected = SelectedKey == key;
            bool hover = _hover?.Key == key;
            bool pressed = _press?.Key == key;
            var col = ColorOf(seg.Entry.Action);
            if (pressed) col = ControlPaint.Dark(col, 0.04f); else if (hover || selected) col = ControlPaint.Light(col, selected ? 0.45f : 0.25f);
            bool waitedOn = Dependencies?.On(row.S.Character, seg.Entry.ActionHash) is { Count: > 0 };
            bool movable = segs.Count > 1 && ScheduleEntry.SamePlace(segs[(si - 1 + segs.Count) % segs.Count].Entry, seg.Entry);
            foreach (var (a, b) in Parts(seg.Start, seg.End))
            {
                var r = new RectangleF(X(a) + 1, tr.Top, Math.Max(2, (b - a) * ContentWidth / Timeline.Day - 2), tr.Height);
                if (r.Right < LayerWidth || r.Left > Width) continue;
                using (var path = Rounded(r, 5))
                {
                    using (var br = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), ControlPaint.Light(col, 0.18f), col, 90f)) g.FillPath(br, path);
                    if (selected) { using var pen = new Pen(Color.White, 2); g.DrawPath(pen, path); }
                    if (waitedOn)
                    {
                        var clip = g.Clip;
                        g.SetClip(path, CombineMode.Intersect);
                        using var gold = new SolidBrush(Theme.GoldSolid);
                        g.FillRectangle(gold, r.Left, r.Top, r.Width, 3.5f);
                        g.Clip = clip;
                    }
                }
                // a piece's left edge can be dragged: a grip says so
                if (movable && a == seg.Start % Timeline.Day && r.Width > 14)
                {
                    bool hot = _edgeHover?.Key == key || _resize?.Key == key;
                    using var grip = new Pen(Color.FromArgb(hot ? 230 : 110, 20, 20, 20), hot ? 2 : 1);
                    g.DrawLine(grip, r.Left + 3, r.Top + 8, r.Left + 3, r.Bottom - 8);
                }
                if (r.Width > 30)
                {
                    // keep the label on screen while its node is scrolled partly out
                    float left = Math.Max(r.Left, LayerWidth) + 7;
                    var text = Rectangle.Round(new RectangleF(left, r.Top + 3, r.Right - left - 4, r.Height - 6));
                    if (text.Width > 18)
                    {
                        var ink = Color.FromArgb(22, 22, 24);
                        TextRenderer.DrawText(g, LabelOf?.Invoke(row.S, seg.Entry.Animation) ?? seg.Entry.Animation, bold, new Rectangle(text.X, text.Y, text.Width, text.Height / 2), ink, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.Bottom | TextFormatFlags.NoPadding);
                        TextRenderer.DrawText(g, $"{seg.Entry.Action} · {ScheduleEntry.Clock(seg.Start)}", Font, new Rectangle(text.X, text.Y + text.Height / 2, text.Width, text.Height / 2), Color.FromArgb(60, 60, 64), TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.Top | TextFormatFlags.NoPadding);
                    }
                }
            }
        }
        // where a drop just landed
        long now = Environment.TickCount64;
        foreach (var f in _flashes)
        {
            if (f.S != row.S || f.Table != t.Index) continue;
            float p = Math.Clamp((now - f.At) / (float)FlashMs, 0, 1);
            float ease = 1 - MathF.Pow(1 - p, 3);   // ease-out: bright at once, then settles
            using var white = new SolidBrush(Color.FromArgb((int)(150 * (1 - ease)), Color.White));
            foreach (var (a, b) in Parts(f.Start, f.End))
            {
                using var path = Rounded(new RectangleF(X(a) + 1, tr.Top, Math.Max(2, (b - a) * ContentWidth / Timeline.Day - 2), tr.Height), 5);
                g.FillPath(white, path);
            }
        }
    }

    void PaintGhost(Graphics g, Font bold)
    {
        if (_ghost is not { } gh || NodeDrag.Current is not { } drag || gh.Plan.Step.In(gh.Row.S) is not { } target) return;
        var tr = TrackRect(gh.Row);
        using var pen = new Pen(Theme.Accent, 2);
        var (from, to) = gh.Plan.Lands;
        if (gh.Plan.Mode == DropMode.Insert)
        {
            foreach (var (a, b) in Parts(from, to))
            {
                var r = new RectangleF(X(a) + 1, tr.Top - 2, Math.Max(3, (b - a) * ContentWidth / Timeline.Day - 2), tr.Height + 4);
                using var path = Rounded(r, 5);
                using var fill = new SolidBrush(Color.FromArgb(215, ControlPaint.Light(ColorOf(target.Entry.Action), 0.55f)));
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
                if (r.Width > 40) TextRenderer.DrawText(g, drag.Node.Label ?? drag.Node.Animation, bold, Rectangle.Round(RectangleF.Inflate(r, -6, -3)), Color.FromArgb(22, 22, 24), TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.VerticalCenter);
            }
        }
        else
        {
            pen.DashStyle = gh.Plan.Mode == DropMode.Swap ? DashStyle.Dash : DashStyle.Solid;
            foreach (var (a, b) in Parts(from, to))
            {
                var r = new RectangleF(X(a) + 1, tr.Top - 2, Math.Max(3, (b - a) * ContentWidth / Timeline.Day - 2), tr.Height + 4);
                using var path = Rounded(r, 5);
                using var fill = new SolidBrush(Color.FromArgb(70, Color.White));
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
        }
    }

    Rectangle HBar => new(LayerWidth, Height - Bar, ViewWidth, Bar - 2);
    Rectangle VBar => new(Width - Bar, RulerHeight, Bar - 2, ViewHeight);
    Rectangle HThumb { get { var b = HBar; float f = ViewWidth / ContentWidth; return new((int)(b.X + _scrollX / ContentWidth * b.Width), b.Y, Math.Max(24, (int)(b.Width * f)), b.Height); } }
    Rectangle VThumb { get { var b = VBar; float f = ViewHeight / (float)Math.Max(1, _contentHeight); return new(b.X, (int)(b.Y + _scrollY / (float)Math.Max(1, _contentHeight) * b.Height), b.Width, Math.Max(24, (int)(b.Height * f))); } }
    bool HScrolls => ContentWidth > ViewWidth + 1;
    bool VScrolls => _contentHeight > ViewHeight;

    void PaintBars(Graphics g)
    {
        using var b = new SolidBrush(Color.FromArgb(_thumbDrag != 0 ? 190 : 120, Theme.Muted));
        if (HScrolls) { using var p = Rounded(HThumb, 3); g.FillPath(b, p); }
        if (VScrolls) { using var p = Rounded(VThumb, 3); g.FillPath(b, p); }
    }

    // ------------------------------------------------------------------ mouse

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        _down = e.Location;
        if (_schedule == null) return;
        if (e.Button == MouseButtons.Left && HScrolls && Rectangle.Inflate(HBar, 0, 3).Contains(e.Location)) { _thumbDrag = 1; _thumbFrom = _scrollX; return; }
        if (e.Button == MouseButtons.Left && VScrolls && Rectangle.Inflate(VBar, 3, 0).Contains(e.Location)) { _thumbDrag = 2; _thumbFrom = _scrollY; return; }
        if (e.Y < RulerHeight)
        {
            if (e.Button == MouseButtons.Left && e.X >= LayerWidth) { _scrub = true; Scrub(e.X); }
            return;
        }
        if (RowAt(e.Y) is { IsHeader: true } header)
        {
            if (header.S == _pinned && UnpinRect(header).Contains(e.Location)) UnpinRequested?.Invoke();
            return;
        }
        if (e.Button == MouseButtons.Left && EdgeHit(e.Location) is { } edge && Live(edge.Key) is { } es) { _resize = (edge.Row, edge.Key, es.Start, es.Start); Capture = true; Invalidate(); return; }
        // a row's header (its label column): the row is selected, the day sheet's inspector shows its row view
        if (e.Button == MouseButtons.Left && LabelHit(e.Location) is { T: { } rowTable } labelRow && RowHeaderClicked != null)
        {
            Select(null);
            RowHeaderClicked(labelRow.S, rowTable);
            Invalidate();
            return;
        }
        if (e.Button == MouseButtons.Left && e.Clicks == 1 && OnPlus(e.Location) && _plus is { } add) { AddRequested?.Invoke(add.Row.S, add.Row.T!.Index, add.Minute, e.Location); return; }
        var hit = Hit(e.Location);
        Select(hit?.Key);
        if (e.Button == MouseButtons.Left) _press = hit;
        if (e.Button == MouseButtons.Right) ContextRequested?.Invoke(e.Location);
        Invalidate();
    }

    void Scrub(int x)
    {
        int m = Math.Clamp(MinuteAtX(x), 0, Timeline.Day - 1);
        if ((ModifierKeys & Keys.Shift) == 0) m = Math.Min(Timeline.Day - 1, (int)Math.Round(m / 5.0) * 5);
        if (m == _playhead) return;
        _playhead = m;
        Invalidate();
        PlayheadChanged?.Invoke();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_schedule == null) return;
        if (_thumbDrag == 1) { _scrollX = _thumbFrom + (int)((e.X - _down.X) * ContentWidth / Math.Max(1, HBar.Width)); ClampScroll(); Invalidate(); return; }
        if (_thumbDrag == 2) { _scrollY = _thumbFrom + (int)((e.Y - _down.Y) * _contentHeight / (float)Math.Max(1, VBar.Height)); ClampScroll(); Invalidate(); return; }
        if (_scrub) { Scrub(e.X); return; }
        if (_resize is { } rz)
        {
            int m = MinuteAtX(e.X);
            m = (ModifierKeys & Keys.Shift) != 0 ? m : (int)Math.Round(m / 5.0) * 5;
            if (rz.Row.T is not { } rt || Live(rz.Key) is not { } piece || ScheduleEditor.StartRange(rt, piece.Entry) is not { } range) { _resize = null; Capture = false; Invalidate(); return; }
            m = ScheduleEditor.IntoRange(m, range.Lo, range.Hi);
            _resize = (rz.Row, rz.Key, m, rz.From);
            Invalidate();
            return;
        }
        if (_press is { } press && e.Button == MouseButtons.Left && (Math.Abs(e.X - _down.X) > DragThreshold || Math.Abs(e.Y - _down.Y) > DragThreshold))
        {
            _press = null;
            if (Lift(press.Key) is not { } drag) return;
            NodeDrag.Current = drag;
            DragStarting?.Invoke();
            try { DoDragDrop(new DataObject(NodeDrag.Format, drag.Node.Id), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
            finally { NodeDrag.Current = null; _ghost = null; Hint?.Invoke(null); Invalidate(); DragEnded?.Invoke(); }
            return;
        }
        var edge = e.Button == MouseButtons.None ? EdgeHit(e.Location) : null;
        var hover = e.Button == MouseButtons.None ? Hit(e.Location) : _hover;
        Cursor = edge != null ? Cursors.SizeWE : Cursors.Default;
        // (it stays put while the pointer is on it)
        var plus = e.Button != MouseButtons.None || edge != null ? null : OnPlus(e.Location) ? _plus : PlusAt(e.Location);
        if (plus?.Minute != _plus?.Minute || plus?.Row != _plus?.Row) { InvalidatePlus(); _plus = plus; InvalidatePlus(); }
        if (OnPlus(e.Location)) Cursor = Cursors.Hand;
        if (edge?.Key != _edgeHover?.Key || hover?.Key != _hover?.Key) { _edgeHover = edge; _hover = hover; Invalidate(); }
        // over a layer's label: the exact flag, the reverse marker and the table number
        string? tip = LabelHit(e.Location)?.T is { } lt ? LayerTip(lt) : null;
        if (tip != null && LabelHit(e.Location) is { T: { } at0 } lh && AreaOf?.Invoke(lh.S, at0) is { } at)
            tip = $"{at}: the row of the new area. Drop nodes here to change what {OotModStudio.Schedule.PeopleNames.Name(lh.S.Character)} does there.\n" + tip;
        tip ??= IdleTip;   // anywhere else: how the timeline works (the words the hint row used to show all the time)
        if (tip != _tipText) { _tipText = tip; _tip.SetToolTip(this, tip ?? ""); }
    }

    /// The tooltip anywhere but on a layer's label (null: none).
    internal string? IdleTip { get; set; }

    /// The tooltip of a layer's label: what the plain phrase stands for, exactly.
    internal static string LayerTip(ScheduleTable t) => t.Index < 0 ? "Default: the day when no condition below holds."
        : $"Table #{t.Index}: while the flag {t.Condition ?? "(none)"} is {(t.Reverse ? "NOT set (reversed)" : "set")}" + (ConditionWords.Phrase(t.Condition, t.Reverse).Computed ? "\n(_Exp: a flag the game works out from others)" : "");

    /// The node a drag of a step carries: what the step plays, with its imported-clip label, and where it came from.
    internal NodeDrag? Lift(StepKey step)
    {
        if (Shown(step.Schedule) is not { } s || step.In(s) is not { } seg) return null;
        return new NodeDrag(StoredNode.From(s, seg, LabelOf?.Invoke(s, seg.Entry.Animation)), step, s.Character);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _thumbDrag = 0; _scrub = false; _press = null;
        if (_resize is { } rz)
        {
            _resize = null; Capture = false;
            if (rz.Minute != rz.From) StartMoved?.Invoke(rz.Key, rz.Minute);
        }
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != null || _edgeHover != null || _plus != null) { _hover = null; _edgeHover = null; _plus = null; Invalidate(); }
        if (_tipText != null) { _tipText = null; _tip.SetToolTip(this, ""); }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left) return;
        if (EdgeHit(e.Location) == null && PlusAt(e.Location) is { } at) AddRequested?.Invoke(at.Row.S, at.Row.T!.Index, at.Minute, e.Location);
        else if (Hit(e.Location) != null) NodeActivated?.Invoke();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_schedule == null) return;
        if ((ModifierKeys & Keys.Control) != 0) { ZoomAround(_zoom * (e.Delta > 0 ? 1.25f : 0.8f), Math.Max(LayerWidth, e.X)); return; }
        if ((ModifierKeys & Keys.Shift) != 0 || !VScrolls) _scrollX -= Math.Sign(e.Delta) * Math.Max(40, ViewWidth / 8);
        else _scrollY -= Math.Sign(e.Delta) * RowHeight;
        ClampScroll();
        Invalidate();
    }

    // ------------------------------------------------------------------ keyboard

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_schedule == null) return;
        var tables = _rows.Where(r => r.T != null).ToList();
        var selected = Selected;   // the live step, looked up once for this key press
        var key = SelectedKey;
        int ri = selected == null || key == null ? -1 : tables.FindIndex(r => r.S.Name == key.Value.Schedule && r.TableIndex == key.Value.Table);
        switch (e.KeyCode)
        {
            case Keys.Delete or Keys.Back when selected != null: DeleteRequested?.Invoke(); break;
            case Keys.Enter when selected != null: NodeActivated?.Invoke(); break;
            case Keys.Left or Keys.Right when ri >= 0:
            {
                var segs = Timeline.Segments(tables[ri].T!);
                int i = Math.Max(0, segs.FindIndex(x => x.Start % Timeline.Day == key!.Value.Start));
                var next = segs[(i + (e.KeyCode == Keys.Right ? 1 : segs.Count - 1)) % segs.Count];
                Select(StepKey.Of(tables[ri].S, next));
                Reveal(next.Start % Timeline.Day);
                break;
            }
            case Keys.Left or Keys.Right or Keys.Up or Keys.Down when tables.Count > 0:
            {
                int to = ri < 0 ? 0 : Math.Clamp(ri + (e.KeyCode == Keys.Down ? 1 : e.KeyCode == Keys.Up ? -1 : 0), 0, tables.Count - 1);
                int minute = selected?.Start % Timeline.Day ?? _playhead;
                Select(Timeline.At(tables[to].T!, minute) is { } at ? StepKey.Of(tables[to].S, at) : null);
                if (Y(tables[to]) < RulerHeight) _scrollY = tables[to].Top;
                else if (Y(tables[to]) + RowHeight > RulerHeight + ViewHeight) _scrollY = tables[to].Top + RowHeight - ViewHeight;
                ClampScroll();
                break;
            }
            case Keys.Home: PlayheadMinute = 0; PlayheadChanged?.Invoke(); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    // ------------------------------------------------------------------ drops

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        if (NodeDrag.Current == null) return;   // not a node (a file from Explorer): the window's own drop handling decides
        e.Effect = DragAt(PointToClient(new Point(e.X, e.Y)), e.KeyState);
    }

    /// The drag in progress is over a point (client coordinates): shows what a drop there would do.
    internal DragDropEffects DragAt(Point p, int keyState)
    {
        var drag = NodeDrag.Current;
        // near the left and right ends the day scrolls under the node
        if (HScrolls && p.Y >= RulerHeight)
        {
            if (p.X > LayerWidth && p.X < LayerWidth + 28) { _scrollX -= 14; ClampScroll(); }
            else if (p.X > LayerWidth + ViewWidth - 28) { _scrollX += 14; ClampScroll(); }
        }
        if (drag == null || !TracksArea.Contains(p) || RowAt(p.Y) is not { T: { } t } row)
        {
            if (_ghost != null) { _ghost = null; Invalidate(); }
            Hint?.Invoke(drag == null ? null : "Drop on a layer to play it there, or on the storage box to keep it.");
            return DragDropEffects.None;
        }
        var keys = ((keyState & 8) != 0 ? DropKeys.Fill : 0) | ((keyState & 4) != 0 ? DropKeys.ToTheMinute : 0) | ((keyState & 32) != 0 ? DropKeys.Trade : 0);
        int minute = Math.Clamp(MinuteAtX(p.X), 0, Timeline.Day - 1);
        // where it lands is the editor's to decide (ScheduleEditor.PlanDrop); the view shows that plan and hands it on.
        // Within seven pixels of the step's start the node snaps onto it.
        var plan = ScheduleEditor.PlanDrop(row.S, t, minute, drag.Node, keys, 7 * Timeline.Day / ContentWidth, drag.From, drag.FromCharacter);
        if (plan == null) return DragDropEffects.None;
        Hint?.Invoke(plan.Hint);
        if (plan.Nothing)
        {
            // back on the step it came from: nothing to do there
            if (_ghost != null) { _ghost = null; Invalidate(); }
            return DragDropEffects.None;
        }
        _ghost = (row, plan);
        Invalidate();
        return plan.Mode == DropMode.Swap ? DragDropEffects.Link : DragDropEffects.Copy;
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        _ghost = null;
        Hint?.Invoke(null);
        Invalidate();
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        DropNow();
    }

    /// Drops the drag in progress where it was last shown.
    internal void DropNow()
    {
        var gh = _ghost; var drag = NodeDrag.Current;
        _ghost = null;
        Hint?.Invoke(null);
        Invalidate();
        if (gh is not { } g || drag == null) return;
        NodeDropped?.Invoke(new NodeDrop(g.Plan, drag));
    }

    // ------------------------------------------------------------------ offscreen

    /// Renders the view offscreen (CLI and reports).
    public static void SavePng(CharacterSchedule s, DependencyIndex? deps, string path, string? onlyTable = null, int width = 1500)
    {
        using var v = new TimelineView { Dependencies = deps, _onlyTable = onlyTable };
        v.Schedule = s;
        v.Size = new Size(width, v.PreferredHeight + 30);
        v.Relayout();
        using var bmp = new Bitmap(v.Width, v.Height);
        v.DrawToBitmap(bmp, new Rectangle(Point.Empty, v.Size));
        using (var g = Graphics.FromImage(bmp))
        using (var f = Theme.UiFont(9f, FontStyle.Bold))
        using (var b = new SolidBrush(Theme.Text))
            g.DrawString($"{s.Name} - 24 h schedule ({s.Tables.Count} table(s))", f, b, 6, v.Height - 22);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }
}
