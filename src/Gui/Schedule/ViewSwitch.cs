namespace OotModStudio.Gui.Schedule;

/// A two-way (or more) switch drawn as one rounded pill with its choices side by side, the chosen one filled: the
/// day sheet's "Day | Lines", the Move drawer's "This step | Malon · New Location", "Take the spot | Stand beside it".
/// Mouse: click a choice. Keyboard: Tab to it, Left / Right (or Space) to change. Not a third level of tabs.
public sealed class ViewSwitch : Control
{
    readonly List<string> _items = [];
    int _selected, _hover = -1;
    Rectangle[] _rects = [];

    public event Action<int>? SelectedChanged;

    public ViewSwitch(params string[] items)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        Font = Theme.UiFont(9f, FontStyle.Bold);
        TabStop = true;
        AccessibleRole = AccessibleRole.PageTabList;
        _items.AddRange(items);
        Fit();
        Theme.Changed += Invalidate;
        Loc.Changed += Refit;   // the words are drawn translated: as wide as they are now
    }

    protected override void Dispose(bool disposing) { if (disposing) { Theme.Changed -= Invalidate; Loc.Changed -= Refit; } base.Dispose(disposing); }

    public IReadOnlyList<string> Items => _items;

    public int Selected
    {
        get => _selected;
        set
        {
            if (value < 0 || value >= _items.Count || value == _selected) return;
            _selected = value;
            AccessibleDescription = _items[value];
            Invalidate();
            SelectedChanged?.Invoke(value);
        }
    }

    /// Changes a choice's words (a character's name in "Malon · New Location").
    public void SetText(int index, string text)
    {
        if (index < 0 || index >= _items.Count || _items[index] == text) return;
        _items[index] = text;
        Fit();
        Invalidate();
    }

    void Refit() { Fit(); Invalidate(); }
    /// Every choice is inside the pill (tests).
    internal bool Fits { get { Measure(); return _rects.Length == 0 || _rects[^1].Right <= Width - 1; } }

    int Pad => Font.Height;

    void Fit()
    {
        int w = 4 + _items.Sum(i => TextRenderer.MeasureText(i, Font).Width + Pad);
        int h = Font.Height + 10;
        if (Size != new Size(w, h)) Size = new Size(w, h);
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }

    void Measure()
    {
        _rects = new Rectangle[_items.Count];
        int x = 2;
        for (int i = 0; i < _items.Count; i++) { int w = TextRenderer.MeasureText(_items[i], Font).Width + Pad; _rects[i] = new Rectangle(x, 2, w, Height - 4); x += w; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = Array.FindIndex(_rects, r => r.Contains(e.Location));
        if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { Focus(); int h = Array.FindIndex(_rects, r => r.Contains(e.Location)); if (h >= 0) Selected = h; }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left) Selected = Math.Max(0, _selected - 1);
        else if (e.KeyCode == Keys.Right) Selected = Math.Min(_items.Count - 1, _selected + 1);
        else if (e.KeyCode == Keys.Space) Selected = (_selected + 1) % _items.Count;
        else base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.ClearToParent(this, g);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        Measure();
        var outer = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Pill(outer))
        {
            using var back = new SolidBrush(Theme.Back);
            g.FillPath(back, path);
            using var edge = new Pen(Theme.Mix(Theme.Back, Theme.Gold, .45f));
            g.DrawPath(edge, path);
        }
        for (int i = 0; i < _rects.Length; i++)
        {
            var r = _rects[i];
            bool sel = i == _selected;
            if (sel)
            {
                using var path = Pill(r);
                using var fill = new SolidBrush(Theme.Mix(Theme.Surface, Theme.Gold, .28f));
                g.FillPath(fill, path);
            }
            var color = sel ? Theme.Gold : i == _hover ? Theme.Text : Theme.Muted;
            TextRenderer.DrawText(g, _items[i], Font, r, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (sel && Focused)
            {
                using var p = new Pen(Color.FromArgb(140, Theme.Text)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
                g.DrawRectangle(p, r.X + 3, r.Y + 3, r.Width - 7, r.Height - 7);
            }
        }
    }

    static System.Drawing.Drawing2D.GraphicsPath Pill(Rectangle r)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath();
        int d = Math.Max(2, Math.Min(r.Height, r.Width));
        p.AddArc(r.X, r.Y, d, d, 90, 180);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 180);
        p.CloseFigure();
        return p;
    }
}
