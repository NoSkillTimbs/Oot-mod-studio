using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui.Guide;

/// The guide over one window: the dimming with its lit control, the text box and the fairy. It knows the window, the
/// card and where the target is, nothing else. It follows the window and the target; its timer runs only while
/// something moves.
public sealed class GuideOverlay : IDisposable
{
    readonly Form _host;
    readonly bool _offscreen;
    readonly float _scale;
    readonly GuideSurface _dim, _fairy;
    readonly GuideBox _box;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    readonly Watch? _watch;
    Func<GuideSpot?> _find = () => null;
    Func<GuideSpot?>? _clear;
    Rectangle Clear => _clear?.Invoke()?.In(_host) ?? Rectangle.Empty;
    GuideMotion? _motion;
    Rectangle? _target;
    Size _room;
    Point _origin;
    Action? _gone;
    bool _away, _first = true, _dimmed, _ring;
    Color _accent;

    // the dimming's own movement: the changed part fades from one drawing to the other
    (Rectangle Part, Bitmap From, Bitmap To, long Start)? _change;
    (float From, float To, long Start) _dimFade;

    /// The time everything here moves by (tests give their own).
    internal Func<long> Clock = () => Environment.TickCount64;
    internal bool? EffectsForTests;
    bool Effects => EffectsForTests ?? SystemInformation.UIEffectsEnabled;
    int StepMs => Effects ? GuideMotion.StepMs : GuideMotion.ShortMs;

    public GuideOverlay(Form host, bool offscreen = false)
    {
        (_host, _offscreen) = (host, offscreen);
        // the window's own text says how big things are here (17 px a line at 100%), in eighths
        _scale = Math.Max(1, MathF.Round(Metrics.L(host) / 17f * 8) / 8);
        _dim = new GuideSurface(offscreen ? null : host, host.ClientSize);
        _box = new GuideBox(_scale);
        if (offscreen) { _box.TopLevel = false; } else _box.Owner = host;
        _box.Cancelled += () => _box.Card?.Cancel?.Invoke();
        _fairy = new GuideSurface(offscreen ? null : _box, GuidePlace.FairyPicture(Rectangle.Empty, _scale).Size);
        DrawFairy();
        _timer.Tick += (_, _) => Move();
        Theme.Changed += ThemeChanged;
        if (offscreen) return;
        _watch = new Watch(this);
        Application.Idle += OnIdle;
    }

    public Form Host => _host;
    public GuideBox Box => _box;
    /// The lit control, in the window's client coordinates; null when the step's control isn't on screen.
    public Rectangle? Target => _target;
    /// Where the box is (or is on its way to).
    public Rectangle Place => _motion?.Target ?? Rectangle.Empty;
    internal Rectangle FairyPlace => GuidePlace.FairyBounds(Place, _scale);
    internal bool Moving => _timer.Enabled;
    internal GuidePose Pose => _motion?.At(Clock()) ?? default;
    /// The target came on screen, or left it.
    public event Action? TargetChanged;

    /// Shows a card about what <paramref name="find"/> finds (nothing: no control is lit, all is dimmed).
    public void Show(GuideCard card, Func<GuideSpot?>? find, Func<GuideSpot?>? clear = null)
    {
        _clear = clear;
        _find = find ?? (() => null);
        _ring = card.RingOnly;
        _dimmed = find == null;
        _gone = null;
        var size = _box.SetCard(card, _host.ClientSize.Width - (int)(24 * _scale));
        _target = _find()?.In(_host);
        _room = _host.ClientSize;
        long now = Clock();
        var place = GuidePlace.Find(_room, size, _target, _scale, Clear);
        _motion = _motion == null ? GuideMotion.Enter(place, (int)(GuideMotion.GlidePx * _scale), now, Effects) : _motion.Next(place, now, Effects);
        DimTo(now);
        Start();
    }

    /// Fades out, then calls <paramref name="gone"/>.
    public void Leave(Action gone)
    {
        if (_motion == null || _away) { gone(); return; }
        long now = Clock();
        _gone = gone;
        _motion = _motion.Leave(now, Effects);
        _dimFade = (DimAt(now), 0, now);
        Start();
    }

    void Start() { if (!_offscreen) _timer.Start(); Move(); }

    // ------------------------------------------------------------------ the dimming

    bool ShowsDim => _target != null || _dimmed;
    float DimAt(long now)
    {
        float t = Math.Clamp((now - _dimFade.Start) / (float)(_motion is { Leaving: true } ? GuideMotion.OutMs : StepMs), 0, 1);
        return _dimFade.From + (_dimFade.To - _dimFade.From) * t;
    }

    Bitmap DrawDim(Rectangle part, Rectangle? target)
    {
        var b = new Bitmap(part.Width, part.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(b);
        GuideDim.Draw(g, part, target, _ring, _accent, _scale);
        return b;
    }

    Rectangle? _drawn;

    /// Draws the dimming for the target now: fading over from the last one, or at once when none showed.
    void DimTo(long now, bool fade = true)
    {
        _accent = Theme.Accent;
        _dim.Resize(_room);
        float at = DimAt(now);
        DropChange();
        if (!fade || at < .05f || !ShowsDim)
        {
            if (ShowsDim) Whole();
            if (fade) _dimFade = (at, ShowsDim ? 1 : 0, now);
            return;
        }
        _dimFade = (at, 1, now);
        var part = Rectangle.Empty;
        foreach (var r in new[] { _drawn, _target })
            if (r is { } x) { x.Inflate(GuideDim.Reach(_scale), GuideDim.Reach(_scale)); part = part.IsEmpty ? x : Rectangle.Union(part, x); }
        part.Intersect(new Rectangle(Point.Empty, _room));
        if (part.Width < 1 || part.Height < 1) return;
        var from = _dim.Picture.Clone(part, PixelFormat.Format32bppPArgb);
        _change = (part, from, DrawDim(part, _target), now);
        _drawn = _target;

        void Whole()
        {
            var all = new Rectangle(Point.Empty, _room);
            using var g = Graphics.FromImage(_dim.Picture);
            GuideDim.Draw(g, all, _target, _ring, _accent, _scale);
            _drawn = _target;
        }
    }

    void DropChange()
    {
        if (_change is not { } c) return;
        // what shows now is kept as the picture the next change starts from
        c.From.Dispose(); c.To.Dispose();
        _change = null;
    }

    // ------------------------------------------------------------------ moving

    /// One moment of what is moving; the timer stops when nothing does.
    internal void Move()
    {
        if (_motion is not { } m || _away) return;
        long now = Clock();
        Rectangle? changed = new Rectangle(0, 0, 1, 1);
        if (_change is { } c)
        {
            float t = Math.Clamp((now - c.Start) / (float)StepMs, 0, 1);
            GuideDim.Fade(_dim.Picture, c.Part, c.From, c.To, t);
            changed = c.Part;
            if (t >= 1) DropChange();
        }
        var at = m.At(now);
        _origin = _offscreen ? Point.Empty : _host.PointToScreen(Point.Empty);
        bool still = m.Done(now);
        float dim = DimAt(now);
        _dim.Show(_origin, dim, _first || dim < 1 ? null : changed);
        _first = false;
        Put(at);
        if (!still || _change != null || dim != _dimFade.To) return;
        _timer.Stop();
        if (!m.Leaving) return;
        var gone = _gone;
        _gone = null;
        gone?.Invoke();
    }

    void Put(GuidePose at)
    {
        var r = Rectangle.Round(at.Box);
        var fairy = GuidePlace.FairyPicture(r, _scale);
        r.Offset(_origin);
        fairy.Offset(_origin);
        _box.Ink(at.Ink, _motion!.OldInk);
        if (_box.Bounds != r) _box.Bounds = r;
        _box.Fade(at.Opacity);
        if (!_box.Visible) _box.Visible = true;
        _fairy.Show(fairy.Location, at.Opacity);
    }

    void DrawFairy()
    {
        using var s = typeof(GuideOverlay).Assembly.GetManifestResourceStream("Guide.fairy.png")!;
        using var fairy = new Bitmap(s);
        using var g = Graphics.FromImage(_fairy.Picture);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(fairy, new Rectangle(Point.Empty, _fairy.Size));
    }

    // ------------------------------------------------------------------ following the window

    void OnIdle(object? s, EventArgs e) => Follow();

    void ThemeChanged()
    {
        if (_motion == null) return;
        DimTo(Clock(), fade: false);
        _first = true;
        _box.Invalidate(true);
        Start();
    }

    /// Looks where the window and the target are now; does nothing when neither moved.
    public void Follow()
    {
        if (_motion == null || _host.IsDisposed || _motion.Leaving) return;
        // a file picker or another dialog has the window disabled, or the window is hidden: the guide waits out of the way
        bool away = !_offscreen && (!_host.Visible || _host.WindowState == FormWindowState.Minimized || !GuideNative.IsWindowEnabled(_host.Handle));
        if (away != _away) { if (away) Away(); else Back(); }
        if (_away) return;
        var origin = _offscreen ? Point.Empty : _host.PointToScreen(Point.Empty);
        var target = _find()?.In(_host);
        bool resized = _host.ClientSize != _room, moved = target != _target;
        if (origin == _origin && !resized && !moved) return;
        bool had = _target != null;
        _target = target;
        _room = _host.ClientSize;
        if (resized || moved)
        {
            long now = Clock();
            _motion = _motion.Toward(GuidePlace.Find(_room, _box.Card is null ? _box.Size : _motion.Target.Size, target, _scale, Clear), now);
            DimTo(now, fade: had != (target != null));
            _first = true;
        }
        if (had != (target != null)) TargetChanged?.Invoke();
        Start();
    }

    void Away()
    {
        _away = true;
        _timer.Stop();
        _dim.Hide(); _fairy.Hide();
        if (_box.Visible) _box.Hide();
        // a fade out under way is over
        if (_motion is { Leaving: true }) { var gone = _gone; _gone = null; gone?.Invoke(); }
    }

    void Back()
    {
        _away = false;
        _first = true;
        _room = default;   // everything is looked at again
        _motion = GuideMotion.Enter(_motion!.Target, (int)(GuideMotion.GlidePx * _scale), Clock(), Effects);
        _dimFade = (0, ShowsDim ? 1 : 0, Clock());
    }

    /// The window's messages the guide can't wait for idle with: moving (Windows' own loop) and being disabled.
    sealed class Watch : NativeWindow
    {
        readonly GuideOverlay _o;
        public Watch(GuideOverlay o) { _o = o; AssignHandle(o._host.Handle); }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg is 0x47 or 0x0A or 0x18) _o.Follow();   // WM_WINDOWPOSCHANGED, WM_ENABLE, WM_SHOWWINDOW
        }
    }

    /// Draws what shows over <paramref name="window"/>'s picture (offscreen pictures).
    internal void Compose(Bitmap window)
    {
        using var g = Graphics.FromImage(window);
        Draw(_dim.Picture, _dim.At, _dim.Opacity);
        using (var box = new Bitmap(_box.Width, _box.Height))
        {
            _box.DrawToBitmap(box, new Rectangle(Point.Empty, _box.Size));
            Draw(box, _box.Location, Pose.Opacity);
        }
        Draw(_fairy.Picture, _fairy.At, _fairy.Opacity);

        void Draw(Bitmap b, Point at, float opacity)
        {
            using var a = new ImageAttributes();
            a.SetColorMatrix(new ColorMatrix { Matrix33 = opacity });
            g.DrawImage(b, new Rectangle(at, b.Size), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, a);
        }
    }

    public void Dispose()
    {
        Application.Idle -= OnIdle;
        Theme.Changed -= ThemeChanged;
        _watch?.ReleaseHandle();
        _timer.Dispose();
        _motion = null;
        DropChange();
        _fairy.Dispose();
        _box.Dispose();
        _dim.Dispose();
    }
}
