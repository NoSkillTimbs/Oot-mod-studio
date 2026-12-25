using System.Drawing.Drawing2D;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui.Guide;

/// The guide's text box: a window of its own, owned by the one it is over, in the palette the app isn't using. Showing
/// it and clicking its buttons never take the focus from what the user is typing in.
public sealed class GuideBox : Form
{
    static readonly FontFamily Family = Theme.Shared(Theme.FontKind.Ui, 9).FontFamily;

    /// One card's parts, measured for the box's width.
    sealed record Parts(GuideCard Card, GuideText Title, GuideText Body, Size Size, int TitleY, int BodyY, int ChoicesY, int TickY, int RowY);

    readonly float _scale;
    readonly Font _title, _body, _bold, _button, _small, _choice;
    readonly List<Key> _keys = [];
    TickBox? _tick;
    Parts? _now, _old;
    float _ink = 1, _oldInk;
    double _opacity = 1;

    public GuideBox(float scale)
    {
        _scale = scale;
        Font F(float px, FontStyle s = FontStyle.Regular) => new(Family, px * scale, s, GraphicsUnit.Pixel);
        (_title, _body, _bold, _button, _small, _choice) = (F(20, FontStyle.Bold), F(16), F(16, FontStyle.Bold), F(15), F(13), F(14));
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        KeyPreview = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        AccessibleRole = AccessibleRole.HelpBalloon;
        Text = AccessibleName = "Guide";
    }

    /// Alt+F4 here, or Esc: the guide stops; the box itself goes when the guide takes it away.
    public event Action? Cancelled;

    int Px(float at96) => (int)MathF.Round(at96 * _scale);

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; if (TopLevel) p.ExStyle |= GuideNative.ToolWindow | GuideNative.Layered; return p; } }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Fade(_opacity); }

    public void Fade(double opacity)
    {
        _opacity = opacity;
        if (IsHandleCreated && TopLevel) GuideNative.SetLayeredWindowAttributes(Handle, 0, (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255), 2);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Cancelled?.Invoke(); }
        base.OnFormClosing(e);
        if (e.CloseReason != CloseReason.UserClosing) e.Cancel = false;   // never holds up the app's closing
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Cancelled?.Invoke(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// The card shown (tests).
    internal GuideCard? Card => _now?.Card;
    internal IReadOnlyList<Button> Buttons => _keys;
    internal CheckBox? Tick => _tick;
    public bool Ticked => _tick?.Checked ?? false;

    /// The size this card needs, in a window this wide.
    Parts Measure(GuideCard card, int room)
    {
        int width = Math.Min(Px(card.Width), room), inner = width - Px(48);
        var title = new GuideText(Loc.T(card.Title), _title, _title, inner - Px(40));
        var body = new GuideText(Loc.T(Loc.ButtonNames(card.Body)), _body, _bold, inner - Px(12));
        int y = Px(20), titleY = y;
        y += title.Height - Px(3);
        y += Px(8);
        int bodyY = y;
        y += body.Height;
        int choicesY = y + Px(8);
        if (card.Choices.Count > 0) y += card.Choices.Count * (ChoiceHeight + Px(8));
        int tickY = y + Px(14);
        if (card.Tick.Length > 0) y = tickY + Px(20);
        int rowY = y + Px(16);
        return new(card, title, body, new Size(width, rowY + KeyHeight + Px(18)), titleY, bodyY, choicesY, tickY, rowY);
    }

    int KeyHeight => Px(32);
    int ChoiceHeight => Px(55);

    /// Puts a card in the box: its buttons work at once; its text fades over the old card's (<see cref="Ink"/>).
    public Size SetCard(GuideCard card, int room)
    {
        bool focus = _keys.Any(k => k.Focused) || (_tick?.Focused ?? false);
        _old = _now;
        _now = Measure(card, room);
        SuspendLayout();
        foreach (var k in _keys) k.Dispose();
        _tick?.Dispose();
        _keys.Clear();
        _tick = null;
        int tab = 0;
        foreach (var c in card.Choices)
            Add(new Key(this, c.Title, c.Subtitle, false) { TabIndex = tab++ }, c.Click);
        if (card.Tick.Length > 0) Controls.Add(_tick = new TickBox(this, card.Tick) { TabIndex = tab++ });
        // the main button is first by Tab: Enter presses it
        foreach (var b in card.Buttons.OrderByDescending(b => b.Primary)) Add(new Key(this, b.Text, null, b.Primary) { TabIndex = tab++ }, b.Click);
        AcceptButton = _keys.FirstOrDefault(k => k.Primary);
        AccessibleName = card.Title;
        AccessibleDescription = string.Join(" ", new[] { GuideText.Plain(card.Body).Replace('\n', ' '), card.Step }.Where(s => s.Length > 0));
        ResumeLayout(false);
        Place();
        if (focus) (_keys.FirstOrDefault(k => k.Primary) ?? _keys.FirstOrDefault())?.Focus();
        Invalidate();
        if (IsHandleCreated && TopLevel) AccessibilityNotifyClients(AccessibleEvents.SystemAlert, -1);
        return _now.Size;

        void Add(Key k, Action click) { k.Click += (_, _) => click(); _keys.Add(k); Controls.Add(k); }
    }

    /// Enter presses the main button, Tab goes round: the box takes the focus.
    public void TakeFocus()
    {
        if (!TopLevel || !Visible) return;
        Activate();
        (_keys.FirstOrDefault(k => k.Primary) ?? _keys.FirstOrDefault())?.Focus();
    }

    /// How much of the new and of the old text shows.
    public void Ink(float now, float old)
    {
        if (_ink == now && _oldInk == old) return;
        (_ink, _oldInk) = (now, old);
        if (now >= 1) _old = null;
        Invalidate();
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Place(); }

    /// The buttons stay at the bottom right while the box changes size.
    void Place()
    {
        if (_now is not { } p) return;
        int x = Width - Px(24), y = Height - Px(18) - KeyHeight;
        foreach (var b in p.Card.Buttons.Reverse())
        {
            var k = _keys.First(k => k.Subtitle == null && (k.Text == b.Text || Loc.En(k) == b.Text));
            int w = TextRenderer.MeasureText(b.Text, _button, Size.Empty, TextFormatFlags.NoPadding).Width + Px(28);
            k.Bounds = new Rectangle(x - w, y, w, KeyHeight);
            x -= w + Px(8);
        }
        int i = 0;
        foreach (var k in _keys.Where(k => k.Subtitle != null))
            k.Bounds = new Rectangle(Px(24), p.ChoicesY + i++ * (ChoiceHeight + Px(8)), Width - Px(48), ChoiceHeight);
        if (_tick != null) _tick.Bounds = new Rectangle(Px(24), p.TickY - Px(3), Width - Px(48), Px(24));
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e) => Theme.In(Theme.Other, () => { Draw(e.Graphics); return 0; });

    void Draw(Graphics g)
    {
        g.Clear(Theme.Surface);
        Rim(g);
        if (_old != null && _ink < 1) Words(g, _old, (1 - _ink) * _oldInk);
        if (_now != null) Words(g, _now, _ink);
    }

    void Words(Graphics g, Parts p, float ink)
    {
        if (ink <= .02f) return;
        Color In(Color c) => Theme.Mix(Theme.Surface, c, Math.Min(1, ink));
        p.Title.Draw(g, new Point(Px(24), p.TitleY), In(Theme.Gold));
        p.Body.Draw(g, new Point(Px(24), p.BodyY), In(Theme.Text));
        if (p.Card.Step.Length > 0)
            TextRenderer.DrawText(g, p.Card.Step, _small, new Rectangle(Px(24), Height - Px(18) - KeyHeight, Width, KeyHeight), In(Theme.Muted),
                TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    /// The frame: it fades out around the top right corner, where the fairy is.
    void Rim(Graphics g)
    {
        int t = Px(4);
        var line = Theme.GoldSolid;
        using (var b = new SolidBrush(line))
        {
            g.FillRectangle(b, 0, 0, t, Height);
            g.FillRectangle(b, 0, Height - t, Width, t);
            g.FillRectangle(b, 0, 0, Width - Px(95), t);
            g.FillRectangle(b, Width - t, Px(88), t, Math.Max(0, Height - Px(88)));
        }
        var top = new Rectangle(Width - Px(96), 0, Px(44), t);
        var side = new Rectangle(Width - t, Px(45), t, Px(44));
        using (var b = new LinearGradientBrush(top, line, Color.FromArgb(0, line), 0f)) g.FillRectangle(b, top.X + 1, 0, top.Width - 1, t);
        using (var b = new LinearGradientBrush(side, Color.FromArgb(0, line), line, 90f)) g.FillRectangle(b, side.X, side.Y + 1, t, side.Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) foreach (var f in new[] { _title, _body, _bold, _button, _small, _choice }) f.Dispose();
    }

    const int WmMouseActivate = 0x21, WmLeftDown = 0x201, NoActivate = 3;

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WmMouseActivate && ActiveForm != this) m.Result = NoActivate;
    }

    /// A button, or a lesson to pick (a title and a line under it).
    sealed class Key : Button
    {
        readonly GuideBox _box;
        bool _hover;
        public readonly string? Subtitle;
        public readonly bool Primary;

        public Key(GuideBox box, string text, string? subtitle, bool primary)
        {
            (_box, Subtitle, Primary) = (box, subtitle, primary);
            Text = AccessibleName = text;
            UseMnemonic = false;
            AccessibleDescription = subtitle;
            Cursor = Cursors.Hand;
            FlatStyle = FlatStyle.Flat;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override void WndProc(ref Message m)
        {
            // a click on a box that isn't active does its work and leaves the focus where it is
            bool quiet = m.Msg == WmLeftDown && ActiveForm != _box;
            if (quiet) SetStyle(ControlStyles.Selectable, false);
            base.WndProc(ref m);
            if (quiet && !IsDisposed) SetStyle(ControlStyles.Selectable, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; base.OnMouseLeave(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e) => Theme.In(Theme.Other, () => { Draw(e.Graphics); return 0; });

        void Draw(Graphics g)
        {
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            var back = Primary ? Theme.Accent : Theme.SurfaceAlt;
            g.Clear(_hover ? Theme.Mix(back, Theme.Text, .12f) : back);
            if (Subtitle != null)
            {
                using (var p = new Pen(Theme.Mix(Theme.SurfaceAlt, Theme.GoldSolid, .33f), _box.Px(1))) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
                TextRenderer.DrawText(g, Text, _box._bold, new Rectangle(_box.Px(13), _box.Px(8), Width - _box.Px(26), _box.Px(21)), Theme.Gold, flags);
                TextRenderer.DrawText(g, Subtitle, _box._choice, new Rectangle(_box.Px(13), _box.Px(28), Width - _box.Px(26), _box.Px(19)), Theme.Muted, flags);
            }
            else TextRenderer.DrawText(g, Text, _box._button, ClientRectangle, Primary ? Theme.OnAccent : Theme.Text, flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (Focused && ActiveForm == _box)
                using (var p = new Pen(Primary ? Theme.Text : Theme.Accent, _box.Px(2))) g.DrawRectangle(p, _box.Px(1), _box.Px(1), Width - _box.Px(2), Height - _box.Px(2));
        }
    }

    sealed class TickBox : CheckBox
    {
        readonly GuideBox _box;
        public TickBox(GuideBox box, string text)
        {
            _box = box;
            Text = AccessibleName = text;
            UseMnemonic = false;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override void OnPaint(PaintEventArgs e) => Theme.In(Theme.Other, () => { Draw(e.Graphics); return 0; });

        void Draw(Graphics g)
        {
            g.Clear(Theme.Surface);
            int s = _box.Px(16);
            var r = new Rectangle(0, (Height - s) / 2, s - 1, s - 1);
            using (var b = new SolidBrush(Checked ? Theme.Accent : Theme.Back)) g.FillRectangle(b, r);
            using (var p = new Pen(Focused && ActiveForm == _box ? Theme.Accent : Theme.GoldSolid, _box.Px(1))) g.DrawRectangle(p, r);
            if (Checked)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var p = new Pen(Theme.OnAccent, 2 * _box._scale);
                g.DrawLines(p, new PointF[] { new(r.X + s * .22f, r.Y + s * .5f), new(r.X + s * .42f, r.Y + s * .7f), new(r.X + s * .76f, r.Y + s * .27f) });
            }
            TextRenderer.DrawText(g, Text, _box._button, new Rectangle(s + _box.Px(8), 0, Width - s, Height), Theme.Text,
                TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }
}
