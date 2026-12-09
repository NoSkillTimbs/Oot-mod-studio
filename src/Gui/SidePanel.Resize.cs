using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

// OWNER: resizable side panels (1.5.4)

/// Where a window keeps the widths its side panels were dragged to (MainForm: StudioConfig.PanelWidths), by
/// <see cref="SidePanel.WidthKey"/>, each a share of the panel's page (0..1).
public interface IPanelWidthStore
{
    IDictionary<string, float> PanelWidths { get; }
    void SavePanelWidths();
}

/// A side menu's inner edge (the one facing the preview) drags to resize it:
/// - the edge is a strip a few pixels wide over the frame's inner border (<see cref="Edge"/>), with the resize cursor;
///   it draws nothing of its own (the panel shows through), so both looks keep their frame;
/// - the width is kept between <see cref="WidthRange"/>'s ends: no narrower than the narrowest the panel gives way to
///   on a small window (60% of its own width), no wider than leaves the centre its room;
/// - it is remembered as a share of the page (<see cref="IPanelWidthStore"/>), so another window size or DPI keeps the
///   proportion; whoever sets the width afterwards (Yield, the Mods page's own fit, a DPI change) gets the user's;
/// - a double-click on the edge, or Home with it focused, puts the default back; arrow keys move a focused edge.
/// Only a panel beside a centre that fills (a preview) has the edge: side panels side by side (the N64 / 3DS modes
/// page) set their own widths.
public sealed partial class SidePanel
{
    PanelEdge _edge = null!;
    float? _share;                 // the width the user chose, as a share of the parent's width (null: the default)
    bool _shareRead;               // the window's store has been read for this panel
    Func<int>? _centreMin;         // Yield's room for the centre (pixels now); else 18 lines
    Action? _refit;                // Yield's fit, run when the default width comes back
    Control? _watched;             // the parent whose resizes re-apply the share

    /// The strip on the inner edge that drags (tests reach it).
    internal Control Edge => _edge;

    /// The share of the page the user dragged this panel to, or null for its default width.
    internal float? WidthShare => _share;

    void InitEdge()
    {
        _edge = new PanelEdge(this);
        Controls.Add(_edge);
        _edge.BringToFront();
        NameEdge();
    }

    void NameEdge()
    {
        if (_edge == null) return;
        _edge.AccessibleName = $"Resize the {_title.Text} panel";
    }

    /// The name the width is kept under: the tab pages it is on, and its side ("Characters:Left", "Files/Models:Right").
    internal string WidthKey
    {
        get
        {
            var pages = new List<string>();
            for (Control? c = Parent; c != null && c is not Form; c = c.Parent)
                if (c is TabPage tp) pages.Insert(0, tp.Text);
            if (pages.Count == 0) pages.Add(_title.Text);
            return string.Join("/", pages) + ":" + (_dock == DockStyle.Right ? "Right" : "Left");
        }
    }

    /// Docked to a side, beside a centre that fills that isn't another side panel.
    internal bool Resizable
    {
        get
        {
            if (_dock is not (DockStyle.Left or DockStyle.Right) || Dock != _dock || Parent is not { } p) return false;
            foreach (Control c in p.Controls)
                if (c != this && c.Dock == DockStyle.Fill && c is not SidePanel) return true;
            return false;
        }
    }

    /// The narrowest and widest the user can make it now: 60% of its own width (what Yield gives way to) and at least
    /// 120 px; at most what leaves the centre its room beside the other side panels.
    internal (int Min, int Max) WidthRange()
    {
        int min = Math.Max(Metrics.Px(this, 120), (int)(NaturalWidth * .6f));
        if (Parent is not { } p || p.ClientSize.Width <= 0) return (min, Math.Max(min, Width));
        int others = 0;
        bool shown = p.Visible;
        foreach (Control c in p.Controls)
            if (c != this && c.Dock is DockStyle.Left or DockStyle.Right && (c.Visible || !shown)) others += c.Width;
        int centre = _centreMin?.Invoke() ?? 18 * Metrics.L(p);
        return (min, Math.Max(min, p.ClientSize.Width - others - centre));
    }

    int Clamp(int width) { var (min, max) = WidthRange(); return Math.Max(min, Math.Min(max, width)); }

    /// Reads the window's store once the panel is in one (the share it was dragged to last time).
    void ReadShare()
    {
        if (_shareRead || FindForm() is not IPanelWidthStore store) return;
        _shareRead = true;
        if (store.PanelWidths.TryGetValue(WidthKey, out float s) && s is > 0f and < 1f) _share = s;
    }

    /// The user's share applied to the parent's width now (when it has one and has a width).
    void ApplyShare()
    {
        ReadShare();
        if (_share is not float s || !Resizable || Parent is not { ClientSize.Width: > 0 } p) return;
        int w = Clamp((int)Math.Round(s * p.ClientSize.Width));
        if (Width != w) Width = w;
    }

    // whoever sets the width (Yield, the Mods page's fit, AutoScale, the dock layout), the user's width wins
    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
    {
        if (_share is float s && Parent is { ClientSize.Width: > 0 } p && Resizable)
            width = Clamp((int)Math.Round(s * p.ClientSize.Width));
        base.SetBoundsCore(x, y, width, height, specified);
    }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        if (_watched != null) _watched.Resize -= ParentResized;
        _watched = Parent;
        if (_watched != null) _watched.Resize += ParentResized;
    }

    void ParentResized(object? sender, EventArgs e) { if (_share != null) ApplyShare(); }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplyShare(); }

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) ApplyShare(); }

    /// The edge over the frame's inner border: 6 px (at 96 dpi), on the panel's own margin and the content's empty
    /// margin beside it; only the margin when a left panel's content has its scrollbar there.
    void PlaceEdge()
    {
        if (_edge == null) return;
        // switched off by size, never by Visible: showing a control whose parent is in a window makes WinForms create
        // the handles up the chain, and Models and Workshop must have none until they are moved into Files
        bool on = Resizable;
        if (_edge.Enabled != on) _edge.Enabled = on;
        if (!on) { if (_edge.Bounds != Rectangle.Empty) _edge.Bounds = Rectangle.Empty; return; }
        int margin = _dock == DockStyle.Left ? Padding.Right : Padding.Left;
        int w = Metrics.Px(this, 6);
        if (_dock == DockStyle.Left && Body.VerticalScroll.Visible) w = Math.Min(w, Math.Max(2, margin));
        var r = new Rectangle(_dock == DockStyle.Left ? Width - w : 0, 0, w, Height);
        if (_edge.Bounds != r) _edge.Bounds = r;
    }

    // ---- the edge's moves

    int _dragFrom;
    float? _shareFrom;

    internal void BeginResize() { ReadShare(); _dragFrom = Width; _shareFrom = _share; }

    /// The width the edge was dragged or stepped to (kept in range); laid out once, saved by <see cref="EndResize"/>.
    internal void ResizeTo(int width)
    {
        if (Parent is not { ClientSize.Width: > 0 } p) return;
        int w = Clamp(width);
        _share = w / (float)p.ClientSize.Width;
        if (Width != w) Width = w;
    }

    /// The drag ended: kept (saved in the window's store) or cancelled (Esc: the width it had).
    internal void EndResize(bool keep)
    {
        if (!keep)
        {
            _share = _shareFrom;
            if (_share == null) { Width = _dragFrom; _refit?.Invoke(); } else ApplyShare();
            return;
        }
        if (Width == _dragFrom && _share == _shareFrom) return;
        if (FindForm() is IPanelWidthStore store && _share is float s)
        {
            store.PanelWidths[WidthKey] = s;
            store.SavePanelWidths();
        }
    }

    /// Back to the default width (and forgotten).
    public void ResetWidth()
    {
        ReadShare();
        _share = null;
        if (FindForm() is IPanelWidthStore store && store.PanelWidths.Remove(WidthKey)) store.SavePanelWidths();
        Width = _natural;   // a width in lines or pixels; Yield's share of it below
        _refit?.Invoke();
        Parent?.PerformLayout();   // a page that fits its own panels (Mods) sets them again
    }
}

/// The strip on a side panel's inner edge: drag it (or use the arrow keys with it focused) to resize the panel;
/// double-click (or Home) for the default width. It draws only a faint line while hovered or dragged, and a focus
/// mark when reached from the keyboard; otherwise the panel's frame shows through it.
sealed class PanelEdge : Control
{
    readonly SidePanel _side;
    bool _dragging, _hot;
    int _fromX, _fromWidth;

    public PanelEdge(SidePanel side)
    {
        _side = side;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        TabStop = false;
        AccessibleRole = AccessibleRole.Grip;
        AccessibleDescription = "Drag, or press the left and right arrow keys, to change the panel's width. Double-click or Home: the default width.";
    }

    bool LeftSide => _side.Dock == DockStyle.Left;

    /// The resize cursor, always (not set through Control.Cursor: its setter reads Handle, and a handle made before
    /// the window is built breaks moving Models and Workshop into Files).
    public override Cursor Cursor { get => Cursors.SizeWE; set { } }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (e.Clicks >= 2) { _dragging = false; _side.ResetWidth(); return; }
        Focus();
        _side.BeginResize();
        _dragging = true;
        _fromX = PointToScreen(e.Location).X;
        _fromWidth = _side.Width;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        int dx = PointToScreen(e.Location).X - _fromX;
        _side.ResizeTo(_fromWidth + (LeftSide ? dx : -dx));   // one layout per move at most (none when unchanged)
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !_dragging) return;
        _dragging = false;
        _side.EndResize(keep: true);
        Invalidate();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (_dragging && !Capture) { _dragging = false; _side.EndResize(keep: true); Invalidate(); }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hot = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hot = false; Invalidate(); }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Escape or Keys.Home || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape && _dragging) { _dragging = false; Capture = false; _side.EndResize(keep: false); e.Handled = true; return; }
        if (e.KeyCode == Keys.Home) { _side.ResetWidth(); e.Handled = true; return; }
        if (e.KeyCode is not (Keys.Left or Keys.Right)) return;
        int step = Metrics.Px(this, e.Control ? 40 : 10);
        int grow = (e.KeyCode == Keys.Right) == LeftSide ? step : -step;   // the arrow moves the edge
        _side.BeginResize();
        _side.ResizeTo(_side.Width + grow);
        _side.EndResize(keep: true);
        e.Handled = true;
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // the frame shows through (a see-through background paints the panel under it); a faint line while hovered
        // or dragged says it can move
        if (_hot || _dragging)
        {
            int w = Math.Max(1, Metrics.Px(this, 2)), x = LeftSide ? Width - w - Metrics.Px(this, 1) : Metrics.Px(this, 1);
            using var b = new SolidBrush(Color.FromArgb(_dragging ? 150 : 90, Theme.Gold));
            e.Graphics.FillRectangle(b, x, 0, w, Height);
        }
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, new Rectangle(0, 0, Width, Height));
    }
}
