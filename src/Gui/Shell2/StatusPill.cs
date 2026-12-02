using System.Drawing.Drawing2D;

namespace OotModStudio.Gui.Shell2;

/// A pill in the context bar: the install status ("✓ Up to date", "● Install 3 changes", …) or the readiness
/// ("Setup 2/4 ▾"). 1.75 lines high, as wide as its text; a tone-coloured rim and text, a MagicMeter while
/// <see cref="Busy"/>. Clicks (and Enter / Space) raise Click; what that does is up to MainForm.
public sealed class StatusPill : Control
{
    Tone _tone;
    bool _busy, _hover, _flash;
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
        return new Size(text + 2 * s + (_busy ? 4 * l + s : 0) + Metrics.Px(this, 2), (int)Math.Round(1.75 * l));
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
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Press(e.KeyCode)) { e.Handled = true; e.SuppressKeyPress = true; return; }
        base.OnKeyDown(e);
    }

    /// Enter or Space click the pill (true: the key was taken).
    public bool Press(Keys key)
    {
        if (key is not (Keys.Enter or Keys.Space)) return false;
        OnClick(EventArgs.Empty);
        return true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var ink = Theme.ToneColor(_tone);
        float pen = Focused || _flash ? Metrics.Px(this, 2) : Metrics.Px(this, 1);
        var r = new RectangleF(pen / 2f, pen / 2f, Width - pen - 1, Height - pen - 1);
        using (var path = Theme.Pill(r))
        {
            var back = Theme.Mix(Theme.Surface, ink, _flash ? .28f : _hover ? .16f : .08f);
            using (var fill = new SolidBrush(back)) g.FillPath(fill, path);
            using var rim = _tone == Tone.Info ? Theme.GoldPen(r, pen) : new Pen(ink, pen);
            g.DrawPath(rim, path);
        }
        int s = Metrics.S(this);
        int right = _busy ? _meter.Left - s / 2 : Width - s;
        TextRenderer.DrawText(g, Text, Font, new Rectangle(s, 0, Math.Max(0, right - s), Height), _tone == Tone.Info ? Theme.Text : ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}
