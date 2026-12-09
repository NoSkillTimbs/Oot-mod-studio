namespace OotModStudio.Gui.Shell2;

// OWNER: A
/// Looks for text cut off, children spilling out of their parent and buttons off the window (run on Shown, on
/// Ctrl+Shift+D and in tests). Run it on a shown window, or on a panel with no parent: hidden controls are skipped,
/// and an unshown form counts every control as hidden.
/// Left alone on purpose: text that ends in "…" (AutoEllipsis), whatever sits in a scrolling panel (it scrolls),
/// docked children (they are given the room there is) and a tab control's pages.
public static class DpiAudit
{
    /// One line per problem found under <paramref name="root"/>, in plain words.
    public static List<string> Run(Control root)
    {
        var found = new List<string>();
        Walk(root, root, found, scrolled: false);
        return found;
    }

    static void Walk(Control root, Control c, List<string> found, bool scrolled)
    {
        foreach (Control child in c.Controls)
        {
            if (!child.Visible) continue;
            Clipped(child, found);
            if (SticksOut(c, child) is int by and > 0) found.Add($"{Name(child)} sticks out of {Name(c)} by {by} px");
            if (!scrolled && child is ButtonBase && !Inside(root, child)) found.Add($"{Name(child)} is off the window (or cut by its edge)");
            Walk(root, child, found, scrolled || child is ScrollableControl { AutoScroll: true });
        }
    }

    /// Text that needs more room than the control has.
    static void Clipped(Control c, List<string> found)
    {
        if (string.IsNullOrEmpty(c.Text) || c.Width <= 0 || c.Height <= 0) return;
        var flags = TextFormatFlags.NoPrefix;
        switch (c)
        {
            case Label { AutoSize: false, AutoEllipsis: false } label:
            {
                int w = Math.Max(1, label.ClientSize.Width - label.Padding.Horizontal);
                int h = label.ClientSize.Height - label.Padding.Vertical;
                var need = TextRenderer.MeasureText(label.Text, label.Font, new Size(w, int.MaxValue), flags | TextFormatFlags.WordBreak);
                if (need.Height > h + 1 || need.Width > w + 1) found.Add($"{Name(c)}: text clipped (needs {need.Width}×{need.Height} px, has {w}×{h})");
                break;
            }
            case ButtonBase { AutoSize: false, AutoEllipsis: false } button when button.Image == null:
            {
                // a button's text has the border and the focus cue around it; check boxes and radio buttons a glyph
                int chrome = button is CheckBox or RadioButton ? TextRenderer.MeasureText("M", button.Font).Height + 4 : 8;
                var need = TextRenderer.MeasureText(button.Text, button.Font, Size.Empty, flags | TextFormatFlags.SingleLine);
                int w = button.Width - button.Padding.Horizontal - chrome, h = button.Height - button.Padding.Vertical - (button is CheckBox or RadioButton ? 0 : 4);
                if (need.Width > w + 1 || need.Height > h + 1) found.Add($"{Name(c)}: text clipped (needs {need.Width}×{need.Height} px, has {Math.Max(0, w)}×{Math.Max(0, h)})");
                break;
            }
        }
    }

    /// How far a child reaches past its parent's client area (0 or less: it fits).
    static int? SticksOut(Control parent, Control child)
    {
        if (parent is ScrollableControl { AutoScroll: true } or TabControl or SplitContainer) return null;
        if (child.Dock != DockStyle.None) return null;
        var room = parent.ClientSize;
        if (room.Width <= 0 || room.Height <= 0) return null;
        var b = child.Bounds;
        return Math.Max(Math.Max(b.Right - room.Width, b.Bottom - room.Height), Math.Max(-b.Left, -b.Top));
    }

    /// The control lies wholly inside the root's client area (1 px of slack).
    static bool Inside(Control root, Control c)
    {
        var r = new Rectangle(Point.Empty, c.Size);
        for (Control? p = c; p != null && p != root; p = p.Parent) r.Offset(p.Location);
        var room = Rectangle.Inflate(new Rectangle(Point.Empty, root.ClientSize), 1, 1);
        return room.Contains(r);
    }

    /// The control's name, else its kind and text: "narrow", or "Button "Install everything…"".
    static string Name(Control c)
    {
        if (!string.IsNullOrEmpty(c.Name)) return c.Name;
        string text = (c.Text ?? "").ReplaceLineEndings(" ");
        if (text.Length > 30) text = text[..29] + "…";
        return text.Length > 0 ? $"{c.GetType().Name} \"{text}\"" : c.GetType().Name;
    }
}
