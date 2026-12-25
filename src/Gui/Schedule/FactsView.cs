namespace OotModStudio.Gui.Schedule;

/// Facts one per line, each with a small dim label on the left (day sheet change 3: "Row  Default", "Lasts  6 h",
/// "Place  Hyrule Field", "Spot  the Action1 spot", "Waits here  Ingo waits for …"). As tall as its lines; a value too
/// long for the width ends in "…" and is whole in the tooltip. <see cref="Control.Text"/> is the facts as text, one
/// "Label: value" per line (tests, screen readers, the clipboard).
public sealed class FactsView : Control
{
    IReadOnlyList<(string Label, string Value)> _facts = [];
    readonly OwnedToolTip _tip = new();

    public FactsView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Theme.Changed += Invalidate;
    }

    protected override void Dispose(bool disposing) { if (disposing) { Theme.Changed -= Invalidate; _tip.Dispose(); } base.Dispose(disposing); }

    /// The facts shown; a single plain sentence (no label) is a fact with an empty label.
    public IReadOnlyList<(string Label, string Value)> Facts
    {
        get => _facts;
        set
        {
            _facts = value;
            Text = string.Join("\r\n", value.Select(f => f.Label.Length > 0 ? f.Label + ": " + f.Value : f.Value));
            _tip.SetToolTip(this, Text);
            Fit();
            Invalidate();
        }
    }

    /// The facts that open something when clicked (the day sheet: "Place" opens the place view); drawn gold with "›".
    public Func<string, bool>? IsLink { get; set; }
    /// A link fact was clicked: its label.
    public event Action<string>? LinkClicked;

    /// One line shown in place of the facts, which stay in the tooltip and in <see cref="Control.Text"/>.
    public string? Brief { get; set; }

    int Line => Math.Max(TextRenderer.MeasureText("Ag", Font).Height, 16) + 2;

    int RowAt(int y) => Brief != null || y < Padding.Top ? -1 : (y - Padding.Top) / Line is var i && i < _facts.Count ? i : -1;
    bool LinkAt(int y) => RowAt(y) is var i && i >= 0 && _facts[i].Label.Length > 0 && IsLink?.Invoke(_facts[i].Label) == true;

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Cursor = LinkAt(e.Y) ? Cursors.Hand : Cursors.Default; }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && LinkAt(e.Y)) LinkClicked?.Invoke(_facts[RowAt(e.Y)].Label);
    }

    int LabelWidth => _facts.Count == 0 ? 0 : _facts.Where(f => f.Label.Length > 0).Select(f => TextRenderer.MeasureText(f.Label, Font).Width).DefaultIfEmpty(0).Max() + 10;

    void Fit()
    {
        int h = Math.Max(Line, (Brief != null ? 1 : _facts.Count) * Line + Padding.Vertical);
        if (Dock is DockStyle.Top or DockStyle.Bottom or DockStyle.None && Height != h) Height = h;
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor is { A: 255 } b ? b : Theme.Back);
        int y = Padding.Top, lw = LabelWidth, line = Line;
        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
        if (Brief != null) { TextRenderer.DrawText(e.Graphics, Loc.T(Brief), Font, new Rectangle(Padding.Left, y, Math.Max(10, Width - Padding.Horizontal), line), Theme.Muted, flags); return; }
        foreach (var (label, value) in _facts)
        {
            if (label.Length > 0)
            {
                TextRenderer.DrawText(e.Graphics, label, Font, new Rectangle(Padding.Left, y, lw, line), Theme.Muted, flags);
                bool link = IsLink?.Invoke(label) == true;
                TextRenderer.DrawText(e.Graphics, link ? value + "  ›" : value, Font, new Rectangle(Padding.Left + lw, y, Math.Max(10, Width - Padding.Horizontal - lw), line), link ? Theme.Gold : Theme.Text, flags);
            }
            else TextRenderer.DrawText(e.Graphics, value, Font, new Rectangle(Padding.Left, y, Math.Max(10, Width - Padding.Horizontal), line), Theme.Muted, flags);
            y += line;
        }
    }
}
