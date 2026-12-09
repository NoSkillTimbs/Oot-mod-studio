using System.Drawing.Drawing2D;

namespace OotModStudio.Gui;

// OWNER: B
/// A progress meter in the style of an action game's magic meter: a dark rounded track inside a light rim, filled
/// from the left with a glossy green bar that eases up to its value (it never jumps). Drawn here from scratch.
///  * <see cref="Value"/> 0..1; null shows a green glint sweeping the empty track (work with no share to report).
///  * <see cref="State"/>: running (green), done (a brighter green), failed (red), stopped (grey).
public sealed class MagicMeter : Control
{
    public enum MeterState { Running, Done, Failed, Stopped }

    double? _target;
    double _shown;           // what is drawn: eases toward _target
    float _sweep;            // the glint's position (0..1) for an unknown share
    MeterState _state;
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 16 };

    public MagicMeter()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                 | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Height = 14;
        MinimumSize = new Size(40, 10);
        AccessibleRole = AccessibleRole.ProgressBar;
        _tick.Tick += (_, _) => Step();
    }

    /// The share done (0..1), or null when the work has no share to report.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public double? Value
    {
        get => _target;
        set
        {
            double? v = value is { } x ? Math.Clamp(x, 0, 1) : null;
            if (v == _target) return;
            if (v != null && v < _shown - 0.001) _shown = v.Value;   // a new task starts again from where it is
            _target = v;
            AccessibleDescription = v is { } p ? $"{p:P0}" : "working";
            Animate();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public MeterState State { get => _state; set { if (_state == value) return; _state = value; Invalidate(); } }

    /// Puts the meter at a value at once (no easing), for a meter that is shown already part-way.
    public void Snap(double? value) { _target = value is { } x ? Math.Clamp(x, 0, 1) : null; _shown = _target ?? 0; Invalidate(); Animate(); }

    void Animate() { if (!_tick.Enabled && IsHandleCreated && Visible) _tick.Start(); Invalidate(); }

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) Animate(); else _tick.Stop(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Animate(); }

    void Step()
    {
        if (_target is { } t)
        {
            double d = t - _shown;
            if (Math.Abs(d) < 0.002) { _shown = t; _tick.Stop(); }
            else _shown += d * 0.18 + Math.Sign(d) * 0.002;   // eases in, like a meter refilling
        }
        else _sweep = (_sweep + 0.012f) % 1.4f;
        Invalidate();
    }

    protected override void Dispose(bool disposing) { if (disposing) _tick.Dispose(); base.Dispose(disposing); }

    // ------------------------------------------------------------------ drawing

    static GraphicsPath Capsule(RectangleF r)
    {
        float d = Math.Min(r.Height, r.Width);
        var p = new GraphicsPath();
        if (d <= 0) return p;
        p.AddArc(r.X, r.Y, d, d, 90, 180);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 180);
        p.CloseFigure();
        return p;
    }

    (Color Top, Color Mid, Color Bottom) Fill() => _state switch
    {
        MeterState.Done => (Color.FromArgb(196, 255, 170), Color.FromArgb(70, 226, 70), Color.FromArgb(22, 140, 40)),
        MeterState.Failed => (Color.FromArgb(255, 170, 160), Color.FromArgb(220, 60, 50), Color.FromArgb(130, 24, 20)),
        MeterState.Stopped => (Color.FromArgb(200, 200, 190), Color.FromArgb(140, 140, 132), Color.FromArgb(84, 84, 78)),
        _ => (Color.FromArgb(150, 255, 130), Color.FromArgb(40, 205, 60), Color.FromArgb(14, 118, 34)),
    };

    /// Where the frame, the light rim and the dark track go in a meter of <paramref name="size"/> at
    /// <paramref name="dpi"/>: the rim and the insets are 96-dpi lengths, scaled. Pen: the width of a 1-pixel line.
    public static (RectangleF Outer, RectangleF Rim, RectangleF Track, float Pen) Geometry(Size size, int dpi)
    {
        float k = dpi / 96f;
        float h = size.Height - 1;
        var outer = new RectangleF(0.5f, (size.Height - h) / 2f, size.Width - 1, h);
        var rim = RectangleF.Inflate(outer, -1.2f * k, -1.2f * k);
        var track = RectangleF.Inflate(rim, -1.8f * k, -1.8f * k);
        return (outer, rim, track, k);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        // the rim and the track's insets are 96-dpi lengths, scaled to the meter's DPI (Px), so it keeps its look at 150%
        var (outer, rim, track, k) = Geometry(Size, DeviceDpi);

        // the frame: a dark outline, a light rim, then the dark track
        using (var p = Capsule(outer)) using (var b = new SolidBrush(Color.FromArgb(18, 14, 10))) g.FillPath(b, p);
        using (var p = Capsule(rim)) using (var b = new LinearGradientBrush(rim, Color.FromArgb(250, 246, 232), Color.FromArgb(196, 186, 160), LinearGradientMode.Vertical)) g.FillPath(b, p);
        if (track.Width <= 2 * k || track.Height <= 2 * k) return;
        using (var p = Capsule(track)) using (var b = new LinearGradientBrush(track, Color.FromArgb(10, 22, 12), Color.FromArgb(26, 40, 28), LinearGradientMode.Vertical)) g.FillPath(b, p);

        using var trackPath = Capsule(track);
        var clip = g.Clip;
        g.SetClip(trackPath, CombineMode.Intersect);
        var (top, mid, bottom) = Fill();
        if (_target == null && _state == MeterState.Running)
        {
            // no share known: a short green glint sweeps along the track
            float w = Math.Max(track.Height * 3, track.Width * 0.22f);
            float x = track.X - w + _sweep / 1.4f * (track.Width + 2 * w);
            var seg = new RectangleF(x, track.Y, w, track.Height);
            using var b = new LinearGradientBrush(new RectangleF(seg.X - 1, seg.Y, seg.Width + 2, seg.Height), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal)
            { InterpolationColors = new ColorBlend { Colors = [Color.FromArgb(0, mid), Color.FromArgb(230, mid), Color.FromArgb(0, mid)], Positions = [0f, .5f, 1f] } };
            g.FillRectangle(b, seg);
        }
        else
        {
            float fw = (float)(track.Width * _shown);
            if (fw > 0.5f)
            {
                var bar = new RectangleF(track.X, track.Y, fw, track.Height);
                using (var b = new LinearGradientBrush(new RectangleF(bar.X, bar.Y - .5f, Math.Max(1, bar.Width), bar.Height + 1), top, bottom, LinearGradientMode.Vertical)
                       { InterpolationColors = new ColorBlend { Colors = [top, mid, mid, bottom], Positions = [0f, .38f, .62f, 1f] } })
                    g.FillRectangle(b, bar);
                // the gloss along the top third, and a bright leading edge
                var gloss = new RectangleF(bar.X + 1, bar.Y + bar.Height * .12f, Math.Max(0, bar.Width - 2), bar.Height * .26f);
                if (gloss.Width > 1) using (var b = new SolidBrush(Color.FromArgb(_state == MeterState.Done ? 150 : 110, 255, 255, 255))) g.FillRectangle(b, gloss);
                if (_shown < 0.999 && fw > 2 * k) using (var pen = new Pen(Color.FromArgb(200, top), 1.4f * k)) g.DrawLine(pen, bar.Right - .7f * k, bar.Y, bar.Right - .7f * k, bar.Bottom);
            }
        }
        // the track's own inner shadow along its top edge
        using (var pen = new Pen(Color.FromArgb(120, 0, 0, 0), k)) g.DrawLine(pen, track.X + track.Height / 2, track.Y + .5f, track.Right - track.Height / 2, track.Y + .5f);
        g.Clip = clip;
    }
}
