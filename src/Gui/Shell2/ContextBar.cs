namespace OotModStudio.Gui.Shell2;

// OWNER: A
/// The bar under the header tabs, 2.1 lines tall: the working-mod chip on the left, the install and readiness pills
/// on the right, in the Back fill the active header tab opens into. Its controls keep their own size (they size
/// themselves from their text) and are centred on the bar's middle, 1S apart, 2S from the window's edges.
public sealed class ContextBar : Panel
{
    readonly List<Control> _left = [], _right = [];

    /// The "Into:" pill: on a narrow window it gives way, so nothing in the row overlaps.
    public WorkingModChip? GivesWay { get; set; }

    public ContextBar()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
        Dock = DockStyle.Top;
        AccessibleRole = AccessibleRole.ToolBar;
        AccessibleName = "Where you are, the mod you save into, and Install";
        Fit();
    }

    /// Adds a control at the left (Refresh, then the where-you-are line).
    public void AddLeft(Control c) { _left.Add(c); Controls.Add(c); PerformLayout(); }

    /// Adds a control at the left end, before what is there.
    public void AddLeftFirst(Control c) { _left.Insert(0, c); Controls.Add(c); PerformLayout(); }

    /// Adds a control at the right; the first one added sits rightmost (Setup, Install, Into, Guide).
    public void AddRight(Control c) { _right.Add(c); Controls.Add(c); PerformLayout(); }

    void Fit()
    {
        int h = Metrics.Lines(this, 2.1);
        if (Height != h) Height = h;
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Fit(); }
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { base.ScaleControl(factor, specified); Fit(); }

    protected override void OnControlRemoved(ControlEventArgs e)
    {
        base.OnControlRemoved(e);
        if (e.Control is { } c) { _left.Remove(c); _right.Remove(c); }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        Fit();
        int s = Metrics.S(this), edge = 2 * s;
        int x = edge;
        foreach (var c in _left.Where(c => c.Visible || !IsHandleCreated))
        {
            c.Location = new Point(x, (Height - c.Height) / 2);
            x += c.Width + s;
        }
        int r = Width - edge;
        var right = _right.Where(c => c.Visible || !IsHandleCreated).ToList();
        if (GivesWay is { } into && right.Contains(into)) into.Room = Math.Max(1, r - x - right.Where(c => c != into).Sum(c => c.Width + s));
        foreach (var c in right)
        {
            r -= c.Width;
            c.Location = new Point(Math.Max(x, r), (Height - c.Height) / 2);
            r -= s;
        }
        base.OnLayout(e);
    }
}
