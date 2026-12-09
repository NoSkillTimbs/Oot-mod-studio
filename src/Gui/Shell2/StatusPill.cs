using System.Drawing.Drawing2D;

namespace OotModStudio.Gui.Shell2;

// OWNER: C
/// How a <see cref="StatusPill"/> is drawn.
public enum PillLook
{
    Toned,    // a rim and text in the tone's colour
    Action,   // filled with the theme's accent, as a primary button: something to do
    Quiet,    // no fill, muted words: nothing to do
}

/// A pill in the context bar: the Install button ("✓ Up to date", "Install · 3", …), the readiness ("Setup 2/4 ▾"),
/// Refresh and Guide. 1.75 lines high, as wide as its text; a MagicMeter while <see cref="Busy"/>. Clicks (and Enter /
/// Space) raise Click; what that does is up to MainForm. With <see cref="StopShown"/> its right end is a × with a
/// click of its own (<see cref="StopClicked"/>; Esc from the keyboard).
public sealed class StatusPill : Control
{
    Tone _tone;
    PillLook _look;
    bool _busy, _hover, _flash, _stop, _stopHot;
    readonly MagicMeter _meter = new() { Visible = false, TabStop = false };

    public StatusPill()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw
                 | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
        Margin = new Padding(0);
        Controls.Add(_meter);
    }

    public Tone Tone { get => _tone; set { if (_tone == value) return; _tone = value; Invalidate(); } }

    public PillLook Look { get => _look; set { if (_look == value) return; _look = value; Invalidate(); } }

    /// A × at the right end that stops what the pill is counting down to.
    public bool StopShown { get => _stop; set { if (_stop == value) return; _stop = value; Resize2(); Invalidate(); } }

    /// The × was clicked (the pill's own Click isn't raised).
    public event Action? StopClicked;

    /// What a click on the × does.
    public void PressStop() { if (_stop) StopClicked?.Invoke(); }

    int StopWidth => _stop ? Metrics.L(this) + Metrics.S(this) : 0;

    bool OnStop(Point p) => _stop && p.X >= Width - StopWidth - Metrics.S(this) / 2;

    /// Where the mouse went down last (null: a key or a screen reader clicks).
    Point? _downAt;

    internal void ClickAt(Point p) { _downAt = p; OnClick(EventArgs.Empty); }

    protected override void OnMouseDown(MouseEventArgs e) { _downAt = e.Location; base.OnMouseDown(e); }

    protected override void OnClick(EventArgs e)
    {
        var at = _downAt;
        _downAt = null;
        if (at is { } p && OnStop(p)) { PressStop(); return; }
        base.OnClick(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool hot = OnStop(e.Location);
        if (hot == _stopHot) return;
        _stopHot = hot;
        Invalidate();
    }

    /// Shows a meter after the text (an install running); <see cref="Progress"/> is its share (null: a glint).
    public bool Busy
    {
        get => _busy;
        set
        {
            if (_busy == value) return;
            _busy = value;
            _meter.Visible = value;
            if (value) { _meter.State = MagicMeter.MeterState.Running; _meter.Snap(null); }
            Resize2();
        }
    }

    public double? Progress { get => _meter.Value; set => _meter.Value = value; }

    /// Draws attention for a moment (OpenSetup on this pill).
    public void Flash()
    {
        _flash = true; Invalidate();
        var t = new System.Windows.Forms.Timer { Interval = 900 };
        t.Tick += (_, _) => { t.Dispose(); _flash = false; if (!IsDisposed) Invalidate(); };
        t.Start();
    }

    public override string Text
    {
        get => base.Text;
#pragma warning disable CS8765
        set { if (base.Text == value) return; base.Text = value; AccessibleName = value; Resize2(); Invalidate(); }
#pragma warning restore CS8765
    }

    /// The size follows the text through a layout pass (OnLayout sizes it), never set here directly.
    void Resize2()
    {
        if (AutoSize) Parent?.PerformLayout(this, nameof(Size));
        PerformLayout();
    }

    public override bool AutoSize { get => base.AutoSize; set { base.AutoSize = value; Resize2(); } }

    void FitToText()
    {
        if (!AutoSize) return;
        var want = GetPreferredSize(Size.Empty);
        if (Size != want) Size = want;
    }

    /// AutoScale moves it but never stretches it: its size comes from its font (already scaled), so scaling it as
    /// well would make it 1.5 × too big at 144 dpi.
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
    {
        base.ScaleControl(factor, AutoSize ? specified & ~BoundsSpecified.Size : specified);
        FitToText();
    }

    /// 1.75 lines high; the text plus a line of padding (half each side), plus 4 lines of meter while busy.
    public override Size GetPreferredSize(Size proposedSize)
    {
        int l = Metrics.L(this), s = Metrics.S(this);
        int text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine).Width;
        return new Size(text + 2 * s + (_busy ? 4 * l + s : 0) + StopWidth + Metrics.Px(this, 2), (int)Math.Round(1.75 * l));
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        FitToText();
        base.OnLayout(levent);
        int l = Metrics.L(this), s = Metrics.S(this);
        int h = Math.Max(4, l / 3);
        _meter.Bounds = new Rectangle(Width - s - 4 * l, (Height - h) / 2, 4 * l, h);
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitToText(); PerformLayout(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); FitToText(); PerformLayout(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = _stopHot = false; Invalidate(); }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || (_stop && keyData == Keys.Escape) || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Press(e.KeyCode)) { e.Handled = true; e.SuppressKeyPress = true; return; }
        base.OnKeyDown(e);
    }

    /// Enter or Space click the pill, Esc its × (true: the key was taken).
    public bool Press(Keys key)
    {
        if (key == Keys.Escape && _stop) { PressStop(); return true; }
        if (key is not (Keys.Enter or Keys.Space)) return false;
        _downAt = null;
        OnClick(EventArgs.Empty);
        return true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool action = _look == PillLook.Action, quiet = _look == PillLook.Quiet;
        var ink = action ? Theme.OnAccent : quiet ? Theme.Muted : Theme.ToneColor(_tone);
        float pen = Focused || _flash ? Metrics.Px(this, 2) : Metrics.Px(this, 1);
        var r = new RectangleF(pen / 2f, pen / 2f, Width - pen - 1, Height - pen - 1);
        using (var path = Theme.Pill(r))
        {
            var back = action ? Theme.Mix(Theme.Accent, Theme.Text, _hover && !_stopHot ? .12f : 0f) : Theme.Mix(Theme.Surface, ink, _flash ? .28f : _hover ? .16f : .08f);
            if (!quiet || _hover || _flash) using (var fill = new SolidBrush(back)) g.FillPath(fill, path);
            using var rim = action ? new Pen(Focused || _flash ? Theme.Text : back, pen) : quiet ? new Pen(Focused || _flash ? Theme.Text : Theme.Border, pen) : _tone == Tone.Info ? Theme.GoldPen(r, pen) : new Pen(ink, pen);
            g.DrawPath(rim, path);
        }
        int s = Metrics.S(this);
        int right = _busy ? _meter.Left - s / 2 : Width - s - StopWidth;
        TextRenderer.DrawText(g, Text, Font, new Rectangle(s, 0, Math.Max(0, right - s), Height), _look == PillLook.Toned && _tone == Tone.Info ? Theme.Text : ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        if (!_stop) return;
        // the × in a ring of its own, so it reads as a second thing to press
        int l = Metrics.L(this);
        var ring = new RectangleF(Width - s - l, (Height - l) / 2f, l, l);
        using (var dot = new SolidBrush(Theme.Mix(Theme.Accent, Theme.OnAccent, _stopHot ? .45f : .2f))) g.FillEllipse(dot, ring);
        using var cross = new Pen(ink, Math.Max(1.4f, Metrics.Px(this, 1) * 1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float d = l * .2f, cx = ring.X + l / 2f, cy = ring.Y + l / 2f;
        g.DrawLine(cross, cx - d, cy - d, cx + d, cy + d);
        g.DrawLine(cross, cx - d, cy + d, cx + d, cy - d);
    }
}
