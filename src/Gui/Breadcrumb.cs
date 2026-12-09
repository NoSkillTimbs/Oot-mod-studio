using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

// Review 3, card 7 (menu research pattern 3, after Windows 11 Settings): where you are below the banner, for places
// with sub-tabs: "Characters › Swap model". Each part is clickable: the section goes to its first sub-tab; the
// sub-tab opens a menu of its siblings. It sits in the bar under the banner, after the working-mod chip, and sizes
// itself from its text. Keyboard: Tab reaches it, ← → move between the parts, Enter or Space clicks one.
// OWNER: review 3 shell and nav.
public sealed class Breadcrumb : Control
{
    /// A part: its text, what a click does, or (for the last part) the siblings a click lists.
    public sealed record Part(string Text, Action? Click, IReadOnlyList<(string Name, Action Go)>? Siblings);

    IReadOnlyList<Part> _parts = [];
    Rectangle[] _rects = [];
    int _hover = -1, _focus;
    readonly OwnedToolTip _tip = new();

    public Breadcrumb()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        TabStop = true;
        AccessibleRole = AccessibleRole.Grouping;
        Visible = false;
        Fit();
    }

    public IReadOnlyList<Part> Parts => _parts;

    public void SetParts(IReadOnlyList<Part> parts)
    {
        _parts = parts;
        Text = string.Join(" › ", parts.Select(p => p.Text));
        AccessibleDescription = Text;
        _focus = Math.Min(_focus, Math.Max(0, parts.Count - 1));
        Fit();
        Invalidate();
    }

    string Separator => " › ";

    void Fit()
    {
        int s = Metrics.S(this);
        int x = 0, h = Metrics.Lines(this, 1.5);
        _rects = new Rectangle[_parts.Count];
        int sep = TextRenderer.MeasureText(Separator, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        for (int i = 0; i < _parts.Count; i++)
        {
            if (i > 0) x += sep;
            int w = TextRenderer.MeasureText(_parts[i].Text + (_parts[i].Siblings != null ? " ▾" : ""), Font, Size.Empty, TextFormatFlags.NoPadding).Width + s;
            _rects[i] = new Rectangle(x, 0, w, h);
            x += w;
        }
        var size = new Size(Math.Max(1, x), h);
        if (Size != size) Size = size;
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Fit(); }
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { base.ScaleControl(factor, specified); Fit(); }

    int At(Point p) => Array.FindIndex(_rects, r => r.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = At(e.Location);
        if (h == _hover) return;
        _hover = h;
        Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
        _tip.SetToolTip(this, h < 0 ? "" : _parts[h].Siblings != null ? "Other pages here" : $"Back to {_parts[h].Text}");
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && At(e.Location) is var i and >= 0) { _focus = i; Activate(i); }
    }

    /// Clicks part <paramref name="i"/>: its action, or the menu of its siblings under it.
    public void Activate(int i)
    {
        if (i < 0 || i >= _parts.Count) return;
        var part = _parts[i];
        if (part.Siblings is { } siblings)
        {
            var menu = new ContextMenuStrip { ShowImageMargin = false, Font = Font };
            foreach (var (name, go) in siblings)
            {
                var item = new ToolStripMenuItem((name == part.Text ? "● " : "    ") + name) { ForeColor = Theme.Text, BackColor = Theme.Surface };
                item.Click += (_, _) => go();
                menu.Items.Add(item);
            }
            menu.BackColor = Theme.Surface;
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(this, new Point(_rects[i].Left, Height));
            return;
        }
        part.Click?.Invoke();
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_parts.Count == 0) return;
        if (e.KeyCode == Keys.Left) { _focus = Math.Max(0, _focus - 1); Invalidate(); }
        else if (e.KeyCode == Keys.Right) { _focus = Math.Min(_parts.Count - 1, _focus + 1); Invalidate(); }
        else if (e.KeyCode is Keys.Enter or Keys.Space) Activate(_focus);
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;   // the bar shows through (BackColor Transparent: the Dark sky, the Hyrule fill)
        var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        int sepW = TextRenderer.MeasureText(Separator, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        for (int i = 0; i < _parts.Count; i++)
        {
            var r = _rects[i];
            if (i > 0) TextRenderer.DrawText(g, Separator, Font, new Rectangle(r.Left - sepW, 0, sepW, Height), Theme.Muted, flags);
            bool last = i == _parts.Count - 1, hot = i == _hover;
            var color = last ? Theme.Text : hot ? Theme.Text : Theme.Muted;
            string text = _parts[i].Text + (_parts[i].Siblings != null ? " ▾" : "");
            using var font = hot ? new Font(Font, FontStyle.Underline) : null;
            TextRenderer.DrawText(g, text, font ?? Font, new Rectangle(r.Left + Metrics.S(this) / 2, 0, r.Width, Height), color, flags);
            if (Focused && i == _focus)
                using (var p = new Pen(Color.FromArgb(140, Theme.Text)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot })
                    g.DrawRectangle(p, r.X, r.Y + 1, r.Width - 1, r.Height - 3);
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new CrumbAccessible(this);

    /// Each part as a link (the last as a menu button) for screen readers.
    sealed class CrumbAccessible(Breadcrumb owner) : ControlAccessibleObject(owner)
    {
        public override AccessibleRole Role => AccessibleRole.Grouping;
        public override int GetChildCount() => owner._parts.Count;
        public override AccessibleObject? GetChild(int index) => index >= 0 && index < owner._parts.Count ? new PartObject(owner, this, index) : null;
    }

    sealed class PartObject(Breadcrumb owner, AccessibleObject parent, int index) : AccessibleObject
    {
        public override AccessibleObject Parent => parent;
        public override AccessibleRole Role => owner._parts[index].Siblings != null ? AccessibleRole.ButtonMenu : AccessibleRole.Link;
        public override string Name => owner._parts[index].Text;
        public override string DefaultAction => owner._parts[index].Siblings != null ? "Open" : "Go";
        public override Rectangle Bounds => index < owner._rects.Length ? owner.RectangleToScreen(owner._rects[index]) : Rectangle.Empty;
        public override void DoDefaultAction() => owner.Activate(index);
    }

    protected override void Dispose(bool disposing) { if (disposing) _tip.Dispose(); base.Dispose(disposing); }
}
