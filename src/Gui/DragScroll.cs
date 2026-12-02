using System.Runtime.CompilerServices;

namespace OotModStudio.Gui;

/// Click and drag to scroll: holding the left button on a scrolling panel's background (or a label, heading or
/// other non-interactive part of it) and moving the mouse scrolls the panel, like dragging a page. Buttons, text
/// boxes, sliders, lists, switches and the 3D view keep their own mouse handling. A press that doesn't move more
/// than a few pixels is still a normal click.
public static class DragScroll
{
    const int Threshold = 5;
    static readonly ConditionalWeakTable<Control, object> Hooked = new();

    /// Enables drag scrolling on <paramref name="panel"/> (an AutoScroll panel) and its non-interactive children,
    /// including children added later.
    public static void Enable(ScrollableControl panel)
    {
        if (Hooked.TryGetValue(panel, out _)) return;
        Hooked.Add(panel, panel);
        AttachTree(panel, panel);
        panel.ControlAdded += (_, e) => { if (e.Control != null) AttachTree(e.Control, panel); };
    }

    static bool Interactive(Control c) =>
        c is TextBoxBase or ComboBox or ButtonBase or TrackBar or ListBox or ListView or TreeView or ScrollBar or NumericUpDown
            or LinkLabel or DataGridView or ToggleSwitch
        || c.GetType().Name.Contains("Viewport", StringComparison.Ordinal) || c.GetType().Name.Contains("GLControl", StringComparison.Ordinal)
        || c.Cursor == Cursors.Hand;   // clickable headers (Parts, Files) keep their click

    static void AttachTree(Control c, ScrollableControl target)
    {
        // a nested scrolling panel scrolls itself
        if (!ReferenceEquals(c, target) && c is ScrollableControl { AutoScroll: true } inner) { Enable(inner); return; }
        if (!ReferenceEquals(c, target) && Interactive(c)) return;
        if (!ReferenceEquals(c, target) && Hooked.TryGetValue(c, out _)) return;
        if (!ReferenceEquals(c, target)) Hooked.Add(c, target);
        Attach(c, target);
        foreach (Control k in c.Controls) AttachTree(k, target);
        if (!ReferenceEquals(c, target)) c.ControlAdded += (_, e) => { if (e.Control != null) AttachTree(e.Control, target); };
    }

    static void Attach(Control c, ScrollableControl target)
    {
        bool down = false, dragging = false;
        Point start = default, origin = default;
        Cursor? before = null;
        c.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            down = true; dragging = false;
            start = Cursor.Position;
            origin = new Point(-target.AutoScrollPosition.X, -target.AutoScrollPosition.Y);
        };
        c.MouseMove += (_, e) =>
        {
            if (!down || (Control.MouseButtons & MouseButtons.Left) == 0) { down = false; return; }
            var now = Cursor.Position;
            int dx = now.X - start.X, dy = now.Y - start.Y;
            if (!dragging)
            {
                if (Math.Abs(dx) < Threshold && Math.Abs(dy) < Threshold) return;
                if (!target.VerticalScroll.Visible && !target.HorizontalScroll.Visible) return;   // nothing to scroll
                dragging = true;
                before = c.Cursor; c.Cursor = Cursors.SizeAll;
            }
            target.AutoScrollPosition = new Point(Math.Max(0, origin.X - dx), Math.Max(0, origin.Y - dy));
        };
        c.MouseUp += (_, _) =>
        {
            if (dragging && before != null) c.Cursor = before;
            down = false; dragging = false;
        };
    }
}
