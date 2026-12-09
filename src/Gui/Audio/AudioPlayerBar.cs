using System.Drawing.Drawing2D;
using System.Globalization;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui.Audio;

/// The Audio tab's player, under the 3D preview, as a music player's bar: on top, centred, Shuffle, Previous, the big
/// round Play button, Next, Repeat; below, the time played, a thin seek bar the width of the bar, and the length.
/// Play is a Triforce turned on its side to point right like ▶, in metallic gold in every colour scheme; playing,
/// it is a gold pause sign. One control, painted by hand; sized from L and S only (Metrics), so it scales with the
/// screen. A view: it raises events, the owner plays (MainForm.AudioEditor.cs).
public sealed class AudioPlayerBar : Control
{
    public enum Part { None, Shuffle, Previous, Play, Next, Repeat, Seek }

    bool _playing, _shuffle, _repeat, _dragging;
    double _position, _length;
    Part _hover, _down;
    readonly OwnedToolTip _tips = new();

    public event Action? PlayPauseClicked;
    public event Action? PreviousClicked;
    public event Action? NextClicked;
    public event Action<bool>? RepeatChanged;
    /// The seek bar was clicked or dragged to this many seconds. While a drag goes on it is raised at most every
    /// <see cref="SeekEveryMs"/> (the player reopens the sound device on each), and once more where the drag ends.
    public event Action<double>? Seeked;

    /// The least time between two Seeked while the seek bar is dragged.
    public const int SeekEveryMs = 100;
    /// The clock the drag is timed with (tests set their own).
    internal Func<long> Clock = () => Environment.TickCount64;
    long _lastSeekAt = long.MinValue;
    double _lastSeekRaised = double.NaN;

    public AudioPlayerBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Font = Theme.UiFont(9f);
        Dock = DockStyle.Bottom;
        TabStop = true;
        AccessibleRole = AccessibleRole.ToolBar;
        AccessibleName = "Sound player";
        AccessibleDescription = KeysHelp;
        Theme.Changed += ThemeChanged;
        Fit();
    }

    void ThemeChanged() { if (!IsDisposed) Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= ThemeChanged; _tips.Dispose(); }
        base.Dispose(disposing);
    }

    // ------------------------------------------------------------------ state

    public bool Playing { get => _playing; set { if (_playing == value) return; _playing = value; Invalidate(); StateChanged(Part.Play); } }
    public bool Shuffle { get => _shuffle; set { if (_shuffle == value) return; _shuffle = value; Invalidate(); StateChanged(Part.Shuffle); } }
    public bool Repeat { get => _repeat; set { if (_repeat == value) return; _repeat = value; Invalidate(); StateChanged(Part.Repeat); RepeatChanged?.Invoke(value); } }

    /// The keys, as the bar's description says them (review AUD-UI2: only Space and the arrows worked).
    public const string KeysHelp = "Space: play or pause · ←/→: back or on 5 seconds · Home: to the start · P / Ctrl+←: previous sound · N / Ctrl+→: next sound · S: shuffle · R: repeat";

    /// A part's state changed: screen readers hear it (the parts are accessible objects of their own).
    void StateChanged(Part p)
    {
        if (!IsHandleCreated) return;
        int i = Array.IndexOf(AccessibleParts, p);
        if (i >= 0) { AccessibilityNotifyClients(AccessibleEvents.StateChange, i); AccessibilityNotifyClients(AccessibleEvents.NameChange, i); }
    }
    /// Seconds played (kept within the length).
    public double Position { get => _position; set { var v = Math.Clamp(value, 0, Math.Max(0, _length)); if (Math.Abs(v - _position) < 0.005) return; _position = v; Invalidate(); } }
    /// The sound's length in seconds (0: nothing loaded).
    public double Length { get => _length; set { _length = Math.Max(0, value); _position = Math.Min(_position, _length); Invalidate(); } }

    /// "0:00" / "5:18" (minutes and seconds; hours when it needs them).
    public static string Time(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(seconds)));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    public string ElapsedText => Time(_position);
    public string LengthText => Time(_length);

    // ------------------------------------------------------------------ layout (L and S)

    int L => Metrics.L(this);
    int S => Metrics.S(this);
    /// The big Play button's diameter: 2.25 lines.
    int PlayD => Metrics.Lines(this, 2.25);
    /// The small buttons: 1.5 lines square.
    int SmallD => Metrics.Lines(this, 1.5);

    void Fit()
    {
        int h = S + PlayD + S / 2 + L + S;
        if (Height != h) Height = h;
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); Invalidate(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Fit(); Invalidate(); }
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { base.ScaleControl(factor, specified); Fit(); }
    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Fit(); }

    /// Where each part is, in client coordinates.
    public Rectangle RectOf(Part p)
    {
        int s = S, d = PlayD, sm = SmallD, gap = 2 * s;
        int cx = Width / 2, top = s, cy = top + d / 2;
        Rectangle Small(int x) => new(x - sm / 2, cy - sm / 2, sm, sm);
        int step = d / 2 + gap + sm / 2;
        return p switch
        {
            Part.Play => new Rectangle(cx - d / 2, top, d, d),
            Part.Previous => Small(cx - step),
            Part.Next => Small(cx + step),
            Part.Shuffle => Small(cx - step - sm - gap),
            Part.Repeat => Small(cx + step + sm + gap),
            Part.Seek => SeekRect,
            _ => Rectangle.Empty,
        };
    }

    /// The seek bar's track (the full width between the two times).
    Rectangle SeekRect
    {
        get
        {
            int s = S, l = L, y = s + PlayD + s / 2;
            int tw = TextRenderer.MeasureText("00:00", Font).Width;
            int x0 = 2 * s + tw + s, x1 = Width - 2 * s - tw - s;
            return new Rectangle(x0, y, Math.Max(10, x1 - x0), l);
        }
    }

    Rectangle ElapsedRect { get { var r = SeekRect; return new Rectangle(0, r.Y, r.X - S, r.Height); } }
    Rectangle LengthRect { get { var r = SeekRect; return new Rectangle(r.Right + S, r.Y, Width - r.Right - S, r.Height); } }

    Part HitTest(Point p)
    {
        foreach (var part in new[] { Part.Play, Part.Previous, Part.Next, Part.Shuffle, Part.Repeat })
        {
            var r = RectOf(part);
            // round buttons: inside the circle
            float dx = p.X - (r.X + r.Width / 2f), dy = p.Y - (r.Y + r.Height / 2f);
            if (dx * dx + dy * dy <= r.Width * r.Width / 4f) return part;
        }
        var seek = SeekRect;
        seek.Inflate(0, S / 2);
        return seek.Contains(p) ? Part.Seek : Part.None;
    }

    // ------------------------------------------------------------------ mouse and keys

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging) { DragTo(e.X); return; }
        var h = HitTest(e.Location);
        if (h != _hover)
        {
            _hover = h;
            Cursor = h == Part.None ? Cursors.Default : Cursors.Hand;
            _tips.SetToolTip(this, h switch
            {
                Part.Play => _playing ? "Pause" : "Play the selected sound (its pick, else the original)",
                Part.Previous => "Previous sound in the list",
                Part.Next => "Next sound in the list",
                Part.Shuffle => _shuffle ? "Shuffle is on: Next plays a random sound of this category" : "Shuffle: play random sounds of this category",
                Part.Repeat => _repeat ? "Repeat is on: the sound plays again and again" : "Repeat the sound",
                Part.Seek => "Click or drag to move through the sound",
                _ => "",
            });
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (!_dragging) { _hover = Part.None; Invalidate(); } }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        _down = HitTest(e.Location);
        if (_down == Part.Seek && _length > 0) { Capture = true; BeginDrag(e.X); }
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging) { Capture = false; EndDrag(); Invalidate(); return; }
        var up = HitTest(e.Location);
        if (up == _down) Press(up);
        _down = Part.None;
        Invalidate();
    }

    /// Does what clicking <paramref name="p"/> does (tests and keys use it too).
    public void Press(Part p)
    {
        switch (p)
        {
            case Part.Play: PlayPauseClicked?.Invoke(); break;
            case Part.Previous: PreviousClicked?.Invoke(); break;
            case Part.Next: NextClicked?.Invoke(); break;
            case Part.Shuffle: Shuffle = !Shuffle; break;
            case Part.Repeat: Repeat = !Repeat; break;
        }
    }

    double SecondsAt(int x)
    {
        var r = SeekRect;
        return Math.Clamp((x - r.X) / (double)Math.Max(1, r.Width), 0, 1) * _length;
    }

    /// A press on the seek bar at <paramref name="x"/>: the position moves there and is said at once.
    internal void BeginDrag(int x)
    {
        _dragging = true;
        Position = SecondsAt(x);
        RaiseSeeked();
    }

    /// The drag moved to <paramref name="x"/>: the knob follows; the new position is said only when
    /// <see cref="SeekEveryMs"/> has passed since the last time (each one reopens the sound device).
    internal void DragTo(int x)
    {
        Position = SecondsAt(x);
        if (Clock() - _lastSeekAt >= SeekEveryMs) RaiseSeeked();
    }

    /// The drag ended: where it ended is said, unless that was the last position said.
    internal void EndDrag()
    {
        _dragging = false;
        if (_lastSeekRaised != _position) RaiseSeeked();
    }

    void RaiseSeeked()
    {
        _lastSeekAt = Clock();
        _lastSeekRaised = _position;
        Seeked?.Invoke(_position);
    }

    /// Moves the position as a click on the seek bar does, and says so.
    public void SeekSeconds(double t)
    {
        Position = t;
        RaiseSeeked();
    }

    protected override bool IsInputKey(Keys k) => (k & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Space or Keys.Home || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        e.Handled = Key(e.KeyCode, e.Control);
    }

    /// What a key does on the bar (<see cref="KeysHelp"/>); true when it did something.
    internal bool Key(Keys key, bool control = false)
    {
        switch (key)
        {
            case Keys.Space: Press(Part.Play); return true;
            case Keys.Left when control: case Keys.P: Press(Part.Previous); return true;
            case Keys.Right when control: case Keys.N: Press(Part.Next); return true;
            case Keys.Left when _length > 0: SeekSeconds(_position - 5); return true;
            case Keys.Right when _length > 0: SeekSeconds(_position + 5); return true;
            case Keys.Home when _length > 0: SeekSeconds(0); return true;
            case Keys.S: Press(Part.Shuffle); return true;
            case Keys.R: Press(Part.Repeat); return true;
            default: return false;
        }
    }

    // ------------------------------------------------------------------ accessibility

    /// The parts screen readers see, in order (Shuffle, Previous, Play, Next, Repeat).
    static readonly Part[] AccessibleParts = [Part.Shuffle, Part.Previous, Part.Play, Part.Next, Part.Repeat];

    protected override AccessibleObject CreateAccessibilityInstance() => new BarAccessible(this);

    /// The bar with a child for each button: its name ("Play", "Pause", "Shuffle"…), whether a switch is on, and its
    /// default action pressing it.
    sealed class BarAccessible(AudioPlayerBar bar) : ControlAccessibleObject(bar)
    {
        public override int GetChildCount() => AccessibleParts.Length;
        public override AccessibleObject? GetChild(int index) => index >= 0 && index < AccessibleParts.Length ? new PartAccessible(bar, this, AccessibleParts[index]) : null;
        public override string? Description => (bar.Playing ? "Playing" : "Stopped") + $" · {bar.ElapsedText} of {bar.LengthText}" + (bar.Shuffle ? " · shuffle on" : "") + (bar.Repeat ? " · repeat on" : "") + ". " + KeysHelp;
    }

    sealed class PartAccessible(AudioPlayerBar bar, AccessibleObject parent, Part part) : AccessibleObject
    {
        public override AccessibleObject Parent => parent;
        public override string Name => part switch
        {
            Part.Play => bar.Playing ? "Pause" : "Play",
            Part.Previous => "Previous sound",
            Part.Next => "Next sound",
            Part.Shuffle => "Shuffle",
            Part.Repeat => "Repeat",
            _ => part.ToString(),
        };
        public override AccessibleRole Role => part is Part.Shuffle or Part.Repeat ? AccessibleRole.CheckButton : AccessibleRole.PushButton;
        public override AccessibleStates State
        {
            get
            {
                var s = AccessibleStates.Focusable;
                if (!bar.Enabled) s |= AccessibleStates.Unavailable;
                if ((part == Part.Shuffle && bar.Shuffle) || (part == Part.Repeat && bar.Repeat) || (part == Part.Play && bar.Playing)) s |= AccessibleStates.Checked | AccessibleStates.Pressed;
                return s;
            }
        }
        public override string DefaultAction => "Press";
        public override void DoDefaultAction() => bar.Press(part);
        public override Rectangle Bounds => bar.IsHandleCreated ? bar.RectangleToScreen(bar.RectOf(part)) : Rectangle.Empty;
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    // ------------------------------------------------------------------ painting

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.ClearToParent(this, g);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // the small buttons: theme-coloured icons on a round hover
        foreach (var p in new[] { Part.Shuffle, Part.Previous, Part.Next, Part.Repeat })
        {
            var r = RectOf(p);
            bool on = (p == Part.Shuffle && _shuffle) || (p == Part.Repeat && _repeat);
            if (_hover == p || on)
            {
                using var hb = new SolidBrush(on ? Color.FromArgb(70, Theme.GoldSolid) : Theme.Hover);
                g.FillEllipse(hb, r);
            }
            var ink = on ? Theme.Gold : _hover == p ? Theme.Text : Theme.Muted;
            if (!Enabled) ink = Theme.Off;
            DrawIcon(g, p, r, ink);
        }

        // the big Play button: a round surface in the theme, gold-rimmed, the gold Triforce (or pause) on it
        var pr = RectOf(Part.Play);
        var face = Theme.Mix(Theme.Surface, Theme.Text, _down == Part.Play ? .16f : _hover == Part.Play ? .09f : .03f);
        using (var fb = new SolidBrush(face)) g.FillEllipse(fb, pr);
        using (var rim = Theme.GoldPen(this, pr, 2f)) g.DrawEllipse(rim, RectangleF.Inflate(pr, -Metrics.Px(this, 1), -Metrics.Px(this, 1)));
        var glyph = RectangleF.Inflate(pr, -pr.Width * 0.22f, -pr.Height * 0.22f);
        if (_playing) PaintPause(g, glyph, this); else PaintTriforcePlay(g, glyph, this);
        if (Focused)
        {
            using var fp = new Pen(Color.FromArgb(150, Theme.Text)) { DashStyle = DashStyle.Dot };
            g.DrawEllipse(fp, RectangleF.Inflate(pr, Metrics.Px(this, 2), Metrics.Px(this, 2)));
        }

        // the times and the seek bar
        TextRenderer.DrawText(g, ElapsedText, Font, ElapsedRect, Theme.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, LengthText, Font, LengthRect, Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        var sr = SeekRect;
        int th = Math.Max(2, Metrics.Px(this, 3));
        var track = new RectangleF(sr.X, sr.Y + (sr.Height - th) / 2f, sr.Width, th);
        using (var tb = new SolidBrush(Theme.Mix(Theme.Surface, Theme.Text, .22f))) g.FillRectangle(tb, track);
        float frac = _length > 0 ? (float)(_position / _length) : 0;
        var done = new RectangleF(track.X, track.Y, track.Width * frac, track.Height);
        if (done.Width > 0.5f) using (var gb = GoldGradient(done, 90f)) g.FillRectangle(gb, done);
        if (_length > 0)
        {
            float knob = (_hover == Part.Seek || _dragging ? 1.0f : 0.8f) * L * 0.7f;
            var k = new RectangleF(track.X + track.Width * frac - knob / 2, track.Y + th / 2f - knob / 2, knob, knob);
            using (var kb = GoldGradient(k, 45f)) g.FillEllipse(kb, k);
            using (var kp = new Pen(GoldDark, Math.Max(1f, Metrics.Px(this, 1)))) g.DrawEllipse(kp, k);
        }
    }

    static void DrawIcon(Graphics g, Part p, Rectangle r, Color ink)
    {
        float w = r.Width, cx = r.X + w / 2f, cy = r.Y + r.Height / 2f, u = w / 6f;
        using var pen = new Pen(ink, Math.Max(1.4f, w / 12f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var br = new SolidBrush(ink);
        switch (p)
        {
            case Part.Previous:
            case Part.Next:
            {
                float dir = p == Part.Next ? 1 : -1;
                // ▶| : a triangle and a bar
                var tri = new[] { new PointF(cx - dir * 1.2f * u, cy - 1.3f * u), new PointF(cx - dir * 1.2f * u, cy + 1.3f * u), new PointF(cx + dir * 0.9f * u, cy) };
                g.FillPolygon(br, tri);
                g.DrawLine(pen, cx + dir * 1.35f * u, cy - 1.3f * u, cx + dir * 1.35f * u, cy + 1.3f * u);
                break;
            }
            case Part.Shuffle:
            {
                // ⤮ : two crossing arrows
                g.DrawBezier(pen, cx - 2 * u, cy - 1.2f * u, cx - 0.3f * u, cy - 1.2f * u, cx + 0.3f * u, cy + 1.2f * u, cx + 1.8f * u, cy + 1.2f * u);
                g.DrawBezier(pen, cx - 2 * u, cy + 1.2f * u, cx - 0.3f * u, cy + 1.2f * u, cx + 0.3f * u, cy - 1.2f * u, cx + 1.8f * u, cy - 1.2f * u);
                Arrow(g, br, cx + 2.2f * u, cy - 1.2f * u, u);
                Arrow(g, br, cx + 2.2f * u, cy + 1.2f * u, u);
                break;
            }
            case Part.Repeat:
            {
                // ⟲ : a loop with an arrow head
                var box = new RectangleF(cx - 1.9f * u, cy - 1.3f * u, 3.8f * u, 2.6f * u);
                using (var path = new GraphicsPath())
                {
                    path.AddArc(box.X, box.Y, 1.6f * u, box.Height, 90, 180);
                    path.AddArc(box.Right - 1.6f * u, box.Y, 1.6f * u, box.Height, 270, 150);
                    g.DrawPath(pen, path);
                }
                Arrow(g, br, cx + 0.4f * u, cy + 1.3f * u, u, left: true);
                break;
            }
        }
    }

    static void Arrow(Graphics g, Brush b, float x, float y, float u, bool left = false)
    {
        float d = left ? -1 : 1;
        g.FillPolygon(b, new[] { new PointF(x + d * 0.6f * u, y), new PointF(x - d * 0.6f * u, y - 0.8f * u), new PointF(x - d * 0.6f * u, y + 0.8f * u) });
    }

    // ------------------------------------------------------------------ the gold Triforce

    /// Deep and light gold of the trim (Hyrule's), used for the Play button in every colour scheme.
    static readonly Color GoldDark = Color.FromArgb(96, 64, 18);

    /// A metallic gold gradient: highlight to deep gold, the trim's colours.
    internal static LinearGradientBrush GoldGradient(RectangleF area, float angle = 60f)
    {
        var r = area.Width < 1 || area.Height < 1 ? new RectangleF(area.X, area.Y, Math.Max(1, area.Width), Math.Max(1, area.Height)) : area;
        var b = new LinearGradientBrush(r, Color.Black, Color.Black, angle)
        {
            InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(255, 244, 196), Color.FromArgb(240, 204, 110), Color.FromArgb(214, 166, 64), Color.FromArgb(168, 120, 38), Color.FromArgb(226, 186, 96), Color.FromArgb(140, 98, 30)],
                Positions = [0f, .22f, .45f, .68f, .82f, 1f],
            },
        };
        return b;
    }

    /// The three triangles of a Triforce turned on its side so the whole points right like ▶ (the middle one left
    /// open), in <paramref name="box"/>: the big triangle's corners and the midpoints of its sides.
    public static PointF[][] TriforcePlay(RectangleF box)
    {
        // an equilateral triangle pointing right, as large as fits, centred on its own centroid a little right of
        // the box's centre (as a play sign sits)
        float h = Math.Min(box.Height, box.Width / 0.866f);
        float w = h * 0.866f;
        float x0 = box.X + (box.Width - w) / 2f + w * 0.06f, y0 = box.Y + (box.Height - h) / 2f;
        PointF top = new(x0, y0), bottom = new(x0, y0 + h), tip = new(x0 + w, y0 + h / 2f);
        PointF mLeft = Mid(top, bottom), mTop = Mid(top, tip), mBottom = Mid(bottom, tip);
        return [[top, mLeft, mTop], [mLeft, bottom, mBottom], [mTop, mBottom, tip]];
    }

    static PointF Mid(PointF a, PointF b) => new((a.X + b.X) / 2f, (a.Y + b.Y) / 2f);

    internal static void PaintTriforcePlay(Graphics g, RectangleF box, Control scale)
    {
        var tris = TriforcePlay(box);
        var all = BoundsOf(tris.SelectMany(t => t));
        using var fill = GoldGradient(all, 60f);
        using var edge = new Pen(GoldDark, Math.Max(1f, scale.DeviceDpi / 96f)) { LineJoin = LineJoin.Miter };
        foreach (var t in tris) { g.FillPolygon(fill, t); g.DrawPolygon(edge, t); }
    }

    /// Pause: two gold bars, with the same gradient and outline as the Triforce.
    internal static void PaintPause(Graphics g, RectangleF box, Control scale)
    {
        float h = box.Height * 0.86f, bw = box.Width * 0.24f, gap = box.Width * 0.18f;
        float x = box.X + (box.Width - 2 * bw - gap) / 2f, y = box.Y + (box.Height - h) / 2f;
        var bars = new[] { new RectangleF(x, y, bw, h), new RectangleF(x + bw + gap, y, bw, h) };
        using var fill = GoldGradient(new RectangleF(x, y, 2 * bw + gap, h), 60f);
        using var edge = new Pen(GoldDark, Math.Max(1f, scale.DeviceDpi / 96f));
        foreach (var r in bars) { g.FillRectangle(fill, r); g.DrawRectangle(edge, r.X, r.Y, r.Width, r.Height); }
    }

    static RectangleF BoundsOf(IEnumerable<PointF> pts)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        foreach (var p in pts) { x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y); }
        return RectangleF.FromLTRB(x0, y0, x1, y1);
    }
}
