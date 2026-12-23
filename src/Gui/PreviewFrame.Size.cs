using System.Drawing;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

// How tall the 3D preview is in its frame. By itself it takes more than half the frame: the words under it go first, then
// the rows under it scroll (PreviewRows). Its top and bottom edge can be dragged to any height (a double-click on an
// edge: by itself again); one size for every preview, kept in the settings.
public sealed partial class PreviewFrame : Preview.Render.IMouseFirst
{
    /// The share of the frame's height the preview takes by itself, at least.
    const float Own = 0.56f;

    /// The dragged size, as parts of the frame's height: what is left free above it, and its height (0: by itself).
    static float _top, _share;
    public static (float Top, float Share) StageSize
    {
        get => (_top, _share);
        set { (_top, _share) = (Math.Clamp(value.Top, 0, 0.8f), Math.Clamp(value.Share, 0, 1)); StageSizeChanged?.Invoke(); }
    }
    static event Action? StageSizeChanged;
    /// A drag ended or an edge was double-clicked (the settings keep the size).
    public static event Action? StageSizeSet;

    void OnStageSize() { PerformLayout(); Invalidate(); }

    /// The rows under the preview.
    PreviewRows? Under => Controls.OfType<PreviewRows>().FirstOrDefault();

    int TopFree => (int)(_top * Height);
    /// The height the preview asks for before anything under it: the dragged one, or its own.
    int Wanted => (int)((_share > 0 ? _share : Own) * Height);

    /// The rows get what the preview, its title and the play bar leave, never less than their first row.
    void FitRows()
    {
        if (Under is not { } u || !u.Visible) return;
        int others = Controls.Cast<Control>().Where(c => c != u && c.Visible && c.Dock == DockStyle.Bottom).Sum(c => c.Height);
        int room = Height - others - 2 * Gap - Vine - TopFree - Wanted;
        if (_share == 0 && Captioned) room -= Gap + TitleLine + Math.Max(Gap / 2, Metrics.Px(this, 6)) + Math.Max(Gap, Metrics.Px(this, 7));   // its title stays
        int h = Math.Clamp(u.Need(ClientSize.Width - Padding.Horizontal), 0, Math.Max(u.FirstRow, room));
        if (u.Height != h) u.Height = h;
    }

    // ------------------------------------------------------------------ dragging an edge

    enum Edge { None, Top, Bottom }
    Edge _edge; int _grab;

    Edge EdgeAt(Point p)
    {
        var o = Oval;
        if (o.Height <= 0 || p.X < o.Left || p.X >= o.Right) return Edge.None;
        int reach = Metrics.Px(this, 8);
        return Math.Abs(p.Y - o.Bottom) <= reach ? Edge.Bottom : Math.Abs(p.Y - o.Top) <= reach ? Edge.Top : Edge.None;
    }

    /// True while the pointer is on an edge or drags one.
    bool OverEdge(Point p) => _edge != Edge.None || EdgeAt(p) != Edge.None;

    void Grab(Point p) { _edge = EdgeAt(p); _grab = p.Y - (_edge == Edge.Top ? Oval.Top : Oval.Bottom); }

    void Drag(Point p)
    {
        if (_edge == Edge.None || Height <= 0) return;
        var o = Oval; int y = p.Y - _grab, least = 5 * Metrics.L(BodyFont), first = Gap + Vine;
        int others = Controls.Cast<Control>().Where(c => c is not PreviewRows && c.Visible && c.Dock == DockStyle.Bottom).Sum(c => c.Height);
        int lowest = Height - Math.Max(others + (Under is { Visible: true } u ? u.FirstRow : 0), BottomReserve) - Gap;
        int top = o.Top, bottom = o.Bottom;
        if (_edge == Edge.Top) top = Math.Clamp(y, first, Math.Max(first, bottom - least));
        else bottom = Math.Clamp(y, Math.Min(top + least, lowest), lowest);
        StageSize = ((top - first + 0.5f) / Height, (bottom - top + 0.5f) / Height);
    }

    void Drop() { if (_edge == Edge.None) return; _edge = Edge.None; StageSizeSet?.Invoke(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || EdgeAt(e.Location) == Edge.None) return;
        if (e.Clicks > 1) { StageSize = (0, 0); StageSizeSet?.Invoke(); return; }
        Grab(e.Location);
    }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Cursor = OverEdge(e.Location) ? Cursors.SizeNS : Cursors.Default; Drag(e.Location); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Drop(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_edge == Edge.None) Cursor = Cursors.Default; }

    // the viewport fills the glass, so half of each edge is its own: it asks here first
    bool Preview.Render.IMouseFirst.Down(Control from, MouseEventArgs e)
    {
        var p = PointToClient(from.PointToScreen(e.Location));
        if (e.Button != MouseButtons.Left || EdgeAt(p) == Edge.None) return false;
        if (e.Clicks > 1) { StageSize = (0, 0); StageSizeSet?.Invoke(); } else Grab(p);
        return true;
    }
    bool Preview.Render.IMouseFirst.Move(Control from, MouseEventArgs e)
    {
        var p = PointToClient(from.PointToScreen(e.Location));
        bool over = _edge != Edge.None || (e.Button == MouseButtons.None && EdgeAt(p) != Edge.None);
        from.Cursor = over ? Cursors.SizeNS : Cursors.Default;
        Drag(p);
        return over;
    }
    void Preview.Render.IMouseFirst.Up() => Drop();

    /// A short bar on the middle of each edge: it can be dragged.
    void PaintGrips(Graphics g, Rectangle oval)
    {
        int w = Metrics.Px(this, 44), h = Math.Max(2, Metrics.Px(this, 3)), off = Metrics.Px(this, 3);
        using var b = new SolidBrush(Color.FromArgb(150, Theme.Muted));
        g.FillRectangle(b, oval.Left + (oval.Width - w) / 2, oval.Bottom + off, w, h);
        g.FillRectangle(b, oval.Left + (oval.Width - w) / 2, oval.Top - off - h, w, h);
    }
}

/// The rows under a 3D preview; they scroll when the preview leaves them less room than they need.
public sealed class PreviewRows : Panel
{
    readonly CentredRows _rows;

    public PreviewRows(CentredRows rows)
    {
        _rows = rows; rows.Dock = DockStyle.Top;
        Dock = DockStyle.Bottom; AutoScroll = true; BackColor = Color.Transparent; Margin = Padding.Empty;
        Controls.Add(rows);
        // the box beside the rows is as tall as what is in sight, and stays there while the rows scroll
        void Follow() { if (rows.Aside is { Visible: true } && rows.IsHandleCreated) rows.PerformLayout(); }
        int seen = 0;
        ClientSizeChanged += (_, _) => { if (seen != ClientSize.Height) { seen = ClientSize.Height; if (IsHandleCreated) BeginInvoke(Follow); } };
        rows.LocationChanged += (_, _) => Follow();
        rows.SizeChanged += (_, _) => { if (IsHandleCreated && Parent is { } p) BeginInvoke(() => { if (!p.IsDisposed) { p.PerformLayout(); p.Invalidate(); } }); };
    }

    public CentredRows Rows => _rows;
    /// The height every row needs at a width.
    internal int Need(int width) => _rows.GetPreferredSize(new Size(Math.Max(2, width), 0)).Height;
    /// The height of the first row (how the model is drawn): always in sight.
    internal int FirstRow => _rows.Rows[0].Max(c => (c.AutoSize ? c.GetPreferredSize(Size.Empty).Height : c.Height) + c.Margin.Vertical) + _rows.Padding.Vertical;

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) Parent?.PerformLayout(); }
}
