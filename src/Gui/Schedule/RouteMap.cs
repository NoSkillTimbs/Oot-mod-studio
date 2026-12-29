using System.ComponentModel;
using System.Drawing.Drawing2D;
using OotModStudio.Gui.Shell2;
using OotModStudio.Scene;
using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// A character's route drawn on its area's map: a numbered mark at every spot, arrows in the order of the day, the
/// spot it is at now in gold. Wheel: zoom. Drag: move the map. Click a mark: its step. Drag a mark: its stop is put
/// there; drag the point on its edge: it faces that way.
public sealed class RouteMap : Control
{
    AreaMap? _map;
    Bitmap? _picture;
    NpcRoute? _route;
    int _minute;
    float _zoom = 1;
    PointF _middle;          // the picture point in the middle of the view
    Point? _grab; PointF _grabbedMiddle; bool _dragged;
    int _hover = -1; bool _hoverNose;
    int _held = -1; bool _turning;      // the mark being dragged, or turned by its point
    PointF _heldAt; float _heldTurn; bool _heldOk;
    bool _adding;
    IReadOnlyList<IReadOnlyList<RouteStop>> _spots = [];
    readonly ToolTip _tip = new() { InitialDelay = 200, ReshowDelay = 100 };

    /// A mark was clicked: the step there (the one running now, else the first).
    public event Action<RouteStop>? Picked;

    /// A mark was put somewhere else on the map, or turned (radians about the up axis).
    public event Action<RouteStop, WalkSpot>? Moved;
    public event Action<RouteStop, float>? Turned;
    /// Somewhere on the ground was clicked while <see cref="Adding"/>.
    public event Action<WalkSpot>? Added;
    /// The right button on the map: what is there (a mark's stop, the ground under it), and where the menu goes.
    public event Action<RouteStop?, WalkSpot?, Point>? MenuAsked;

    /// The ground a scene point stands on, near a height; null where nobody can stand. Without it the marks stay put.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<float, float, float, WalkSpot?>? Ground { get; set; }

    /// The next click on the ground is a new stop.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Adding { get => _adding; set { if (_adding == value) return; _adding = value; Cursor = value ? Cursors.Cross : Cursors.Default; Invalidate(); } }

    /// Said in the middle while there is no map to show.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Empty { get => _empty; set { if (_empty == value) return; _empty = value; Invalidate(); } }
    string _empty = "";

    public RouteMap()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        Dock = DockStyle.Fill;
        TabStop = true;
        AccessibleName = "Route on the map";
        Theme.Changed += Invalidate;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= Invalidate; _tip.Dispose(); _picture?.Dispose(); _picture = null; }
        base.Dispose(disposing);
    }

    /// The map shown (null: none) with its picture, which becomes this control's.
    public void ShowMap(AreaMap? map, Bitmap? picture)
    {
        if (!ReferenceEquals(picture, _picture)) _picture?.Dispose();
        _map = picture == null ? null : map;
        _picture = picture;
        Frame();
    }

    public AreaMap? Map => _map;
    public NpcRoute? Route => _route;

    public void ShowRoute(NpcRoute? route, int minute)
    {
        bool same = route != null && _route is { } was && was.Place.Key == route.Place.Key && was.Table.Index == route.Table.Index;
        _route = route; _minute = minute;
        _spots = route?.Spots() ?? [];
        _hover = _held = -1;
        if (!same) Frame(); else Invalidate();
    }

    /// The whole route in sight, with some of the area around it.
    public void Frame()
    {
        if (_picture != null && _map != null)
        {
            var at = _spots.Select(s => _map.At(s[0].X, s[0].Z, _picture.Size)).ToList();
            var all = new RectangleF(PointF.Empty, _picture.Size);
            var box = at.Count == 0 ? all : RectangleF.FromLTRB(at.Min(p => p.X), at.Min(p => p.Y), at.Max(p => p.X), at.Max(p => p.Y));
            _middle = new(box.X + box.Width / 2, box.Y + box.Height / 2);
            // never closer than 70 metres across: enough around one spot to see where it is
            float closest = 70 * _picture.Height / _map.Metres;
            float fit = Fit;
            _zoom = fit <= 0 ? 1 : Math.Clamp(Math.Min(Width * .7f / Math.Max(box.Width, closest), Height * .7f / Math.Max(box.Height, closest)) / fit, 1, Closest);
            Keep();
        }
        Invalidate();
    }

    const float Closest = 14;
    /// Screen pixels per picture pixel with the whole map in sight.
    float Fit => _picture == null || Width < 8 || Height < 8 ? 0 : Math.Min(Width / (float)_picture.Width, Height / (float)_picture.Height);
    float Scale2 => Fit * _zoom;

    PointF Screen(PointF p) => new(Width / 2f + (p.X - _middle.X) * Scale2, Height / 2f + (p.Y - _middle.Y) * Scale2);
    PointF Screen(RouteStop s) => Screen(_map!.At(s.X, s.Z, _picture!.Size));

    /// The map doesn't slide out of the view; whole, it is centred.
    void Keep()
    {
        if (_picture == null || Scale2 <= 0) return;
        float Axis(float at, float view, float size) { float half = view / 2 / Scale2; return half * 2 >= size ? size / 2 : Math.Clamp(at, half, size - half); }
        _middle = new(Axis(_middle.X, Width, _picture.Width), Axis(_middle.Y, Height, _picture.Height));
    }

    int Mark => Metrics.L(this) * 3 / 4;   // a mark's radius

    /// The marks' places on the control (tests, the lessons).
    internal IReadOnlyList<Rectangle> Marks => _picture == null || _map == null ? [] : [.. _spots.Select(s => { var p = Screen(s[0]); int r = Mark; return new Rectangle((int)p.X - r, (int)p.Y - r, 2 * r, 2 * r); })];

    int Over(Point p) { var m = Marks; for (int i = m.Count - 1; i >= 0; i--) if (m[i].Contains(p)) return i; return -1; }

    /// The mark whose point (the way it faces) is there; only the point outside the mark.
    int OverNose(Point p)
    {
        if (Ground == null || _picture == null || _map == null) return -1;
        int r = Mark;
        for (int i = _spots.Count - 1; i >= 0; i--)
        {
            var c = Screen(_spots[i][0]); var s = Shown(i);
            float dx = p.X - (c.X + MathF.Sin(s.RotY) * r * 1.4f), dy = p.Y - (c.Y + MathF.Cos(s.RotY) * r * 1.4f);
            if (dx * dx + dy * dy <= r * r * .4f && Over(p) != i) return i;
        }
        return -1;
    }

    /// The stop a mark stands for: the one running now, else the first there.
    RouteStop Shown(int mark) => _spots[mark].FirstOrDefault(s => s.Step.Contains(_minute)) ?? _spots[mark][0];

    /// The ground under a point of the control, near the height of the stop it is meant for.
    WalkSpot? Under(PointF p, float height)
    {
        if (_picture == null || _map == null || Scale2 <= 0) return null;
        var (x, z) = _map.From(new(_middle.X + (p.X - Width / 2f) / Scale2, _middle.Y + (p.Y - Height / 2f) / Scale2), _picture.Size);
        return Ground?.Invoke(x, z, height);
    }

    float HeightNow => _route?.At(_minute)?.Y ?? _route?.Place.Y ?? 0;

    protected override void OnResize(EventArgs e) { base.OnResize(e); Keep(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_picture == null || Scale2 <= 0) { base.OnMouseWheel(e); return; }
        var under = new PointF(_middle.X + (e.X - Width / 2f) / Scale2, _middle.Y + (e.Y - Height / 2f) / Scale2);
        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.25f : .8f), 1, Closest);
        _middle = new(under.X - (e.X - Width / 2f) / Scale2, under.Y - (e.Y - Height / 2f) / Scale2);
        Keep();
        Invalidate();
        if (e is HandledMouseEventArgs h) h.Handled = true;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        _dragged = false;
        if (e.Button == MouseButtons.None || _picture == null) return;
        _grab = e.Location; _grabbedMiddle = _middle;
        if (e.Button != MouseButtons.Left || _adding || Ground == null) return;
        _turning = OverNose(e.Location) is >= 0;
        _held = _turning ? OverNose(e.Location) : Over(e.Location);
        if (_held < 0) return;
        _heldAt = Screen(_spots[_held][0]); _heldTurn = Shown(_held).RotY; _heldOk = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_grab is { } from && Scale2 > 0)
        {
            if (Math.Abs(e.X - from.X) + Math.Abs(e.Y - from.Y) > 4) _dragged = true;
            if (!_dragged) return;
            if (_held >= 0)
            {
                if (_turning) { var c = Screen(_spots[_held][0]); _heldTurn = MathF.Atan2(e.X - c.X, e.Y - c.Y); }
                else if (Under(e.Location, Shown(_held).Y) is { } on) { _heldAt = Screen(_map!.At(on.X, on.Z, _picture!.Size)); _heldOk = true; }
                else { _heldAt = e.Location; _heldOk = false; }
                Invalidate();
                return;
            }
            _middle = new(_grabbedMiddle.X - (e.X - from.X) / Scale2, _grabbedMiddle.Y - (e.Y - from.Y) / Scale2);
            Keep();
            Cursor = Cursors.SizeAll;
            Invalidate();
            return;
        }
        int nose = _adding ? -1 : OverNose(e.Location), h = _adding ? -1 : nose >= 0 ? nose : Over(e.Location);
        if (h == _hover && nose >= 0 == _hoverNose) return;
        _hover = h; _hoverNose = nose >= 0;
        Cursor = _adding ? Cursors.Cross : h >= 0 ? Cursors.Hand : Cursors.Default;
        _tip.SetToolTip(this, h < 0 ? "" : _hoverNose ? Loc.T("Drag to turn the character") : string.Join("\n", _spots[h].Select(Words)));
        Invalidate();
    }

    static string Words(RouteStop s) => $"{ScheduleEntry.Clock(s.Step.Start)}–{ScheduleEntry.Clock(s.Step.End)}  {s.Step.Entry.Animation}";

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        bool click = _grab != null && !_dragged && e.Button == MouseButtons.Left;
        bool dropped = _held >= 0 && _dragged && _grab != null;
        int held = _held;
        _grab = null; _held = -1;
        Cursor = _adding ? Cursors.Cross : Cursors.Default;
        if (dropped)
        {
            Invalidate();
            var stop = Shown(held);
            if (_turning) Turned?.Invoke(stop, _heldTurn);
            else if (_heldOk && Under(e.Location, stop.Y) is { } to) Moved?.Invoke(stop, to);
            return;
        }
        if (e.Button == MouseButtons.Right && !_dragged && _picture != null)
        {
            int at = Over(e.Location);
            MenuAsked?.Invoke(at >= 0 ? Shown(at) : null, at >= 0 ? null : Under(e.Location, HeightNow), e.Location);
            return;
        }
        if (click && _adding) { if (Under(e.Location, HeightNow) is { } here) Added?.Invoke(here); return; }
        if (click && Over(e.Location) is >= 0 and var i) Picked?.Invoke(Shown(i));
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hover >= 0) { _hover = -1; Invalidate(); } }
    protected override void OnDoubleClick(EventArgs e) { base.OnDoubleClick(e); if (_hover < 0) Frame(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Back);
        if (_picture == null || _map == null)
        {
            TextRenderer.DrawText(g, _empty, Font, ClientRectangle, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }
        g.InterpolationMode = Scale2 < .6f ? InterpolationMode.HighQualityBilinear : InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        var corner = Screen(PointF.Empty);
        g.DrawImage(_picture, new RectangleF(corner.X, corner.Y, _picture.Width * Scale2, _picture.Height * Scale2), new RectangleF(PointF.Empty, _picture.Size), GraphicsUnit.Pixel);
        if (_route == null) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int r = Mark;
        var now = _route.At(_minute);
        // where it walks about
        foreach (var s in _route.Stops.Where(s => s.Wander > 0))
        {
            var c = Screen(s); float w = s.Wander * _picture.Height / _map.Metres * Scale2;
            using var fill = new SolidBrush(Color.FromArgb(46, Theme.Gold));
            using var edge = new Pen(Color.FromArgb(170, Theme.Gold), 1.5f) { DashStyle = DashStyle.Dash };
            g.FillEllipse(fill, c.X - w, c.Y - w, 2 * w, 2 * w);
            g.DrawEllipse(edge, c.X - w, c.Y - w, 2 * w, 2 * w);
        }
        // the order of the day, back to the first spot; there and back between two spots is two lines side by side
        for (int i = 0; i < _route.Stops.Count && _spots.Count > 1; i++)
        {
            var (a, b) = (Screen(_route.Stops[i]), Screen(_route.Stops[(i + 1) % _route.Stops.Count]));
            Leg(g, a, b, r, ReferenceEquals(_route.Stops[(i + 1) % _route.Stops.Count], now));
        }
        using var font = Theme.UiFont(9f, FontStyle.Bold);
        for (int i = 0; i < _spots.Count; i++)
        {
            bool held = i == _held && _dragged;
            var c = held && !_turning ? _heldAt : Screen(_spots[i][0]);
            bool here = now != null && _spots[i].Contains(now);
            var box = new RectangleF(c.X - r, c.Y - r, 2 * r, 2 * r);
            // the way it faces there
            var facing = here ? now! : _spots[i][0];
            float turn = held && _turning ? _heldTurn : facing.RotY, dx = MathF.Sin(turn), dz = MathF.Cos(turn);
            using (var nose = new SolidBrush(here ? Theme.Gold : Theme.Text))
                g.FillPolygon(nose, [new PointF(c.X + dx * r * 1.55f, c.Y + dz * r * 1.55f), new PointF(c.X + dz * r * .75f, c.Y - dx * r * .75f), new PointF(c.X - dz * r * .75f, c.Y + dx * r * .75f)]);
            using var fill = new SolidBrush(here ? Theme.Gold : i == _hover ? Theme.SurfaceAlt : Theme.Surface);
            using var edge = new Pen(held && !_heldOk ? Theme.Bad : here ? Theme.Surface : Theme.Text, held ? 3 : 2);
            g.FillEllipse(fill, box);
            g.DrawEllipse(edge, box);
            TextRenderer.DrawText(g, (i + 1).ToString(), font, Rectangle.Round(box), here ? Theme.OnAccent : Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    static void Leg(Graphics g, PointF a, PointF b, int r, bool now)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y, len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 2 * r + 6) return;
        dx /= len; dy /= len;
        float side = r * .45f;
        PointF At(float along, float across) => new(a.X + dx * along - dy * across, a.Y + dy * along + dx * across);
        var (from, to) = (At(r + 2, side), At(len - r - 3, side));
        using var dark = new Pen(Color.FromArgb(150, 0, 0, 0), 5);
        using var line = new Pen(now ? Theme.Gold : Color.FromArgb(235, 250, 246, 236), 2.5f);
        g.DrawLine(dark, from, to);
        g.DrawLine(line, from, to);
        using var tip = new SolidBrush(line.Color);
        g.FillPolygon(tip, [to, At(len - r - 14, side - 6), At(len - r - 14, side + 6)]);
    }
}
