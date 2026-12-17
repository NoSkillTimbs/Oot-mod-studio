using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

/// The dropdowns and switches under a 3D preview: one row per group (<see cref="Row"/>), each centred. A group wider
/// than the panel goes on in a second centred line of its own; two groups never share a line. Another CentredRows given
/// as a row takes the whole width. The panel's height follows its rows.
public class CentredRows : Panel
{
    readonly List<Control[]> _rows = [];
    AsideBox? _aside;

    public CentredRows() { BackColor = Color.Transparent; Margin = Padding.Empty; }

    /// The groups, top to bottom.
    public IReadOnlyList<IReadOnlyList<Control>> Rows => _rows;

    /// Adds a group under the others.
    public void Row(params Control[] controls)
    {
        _rows.Add(controls);
        Controls.AddRange(controls);
    }

    /// A box at the right of the rows (the skeleton tools) while it is visible, never under them: the rows move left and are
    /// centred in what is left, and where that is little the box makes itself narrower (<see cref="AsideBox.FitIn"/>).
    public void SetAside(AsideBox box)
    {
        _aside = box;
        Controls.Add(box);
    }

    /// The box of <see cref="SetAside"/>, if any.
    public AsideBox? Aside => _aside;

    /// The muted words a group starts with.
    protected static Label Caption(string text) => new() { Text = text, AutoSize = true, UseMnemonic = false, Tag = "muted", Margin = new Padding(0, 0, 4, 0) };

    public override Size GetPreferredSize(Size proposed)
    {
        int w = proposed.Width is > 1 and < int.MaxValue ? proposed.Width : Width;
        return new Size(w, Arrange(w, place: false));
    }

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) PerformLayout(); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        // under a hidden parent every control reads hidden: the rows are laid out when the panel is seen again
        if (!Visible || ClientSize.Width <= 1) return;
        int h;
        SuspendLayout();
        try { h = Arrange(ClientSize.Width, place: true); } finally { ResumeLayout(false); }
        if (Height == h) return;
        Height = h;
        // set while the parent lays out, a new height isn't docked again: the rows stayed where the old ones were
        if (Dock != DockStyle.None && IsHandleCreated && Parent is { } p) BeginInvoke(() => { if (!p.IsDisposed) { p.PerformLayout(); p.Invalidate(); } });
    }

    /// Puts each row's lines in the middle of <paramref name="width"/>; returns the height they need.
    int Arrange(int width, bool place)
    {
        int y = Padding.Top, left = Padding.Left, room = Math.Max(1, width - Padding.Horizontal);
        int low = 0;
        if (_aside is { Visible: true } box)
        {
            var m = box.Margin; int all = room;
            box.FitIn(all - m.Horizontal - Metrics.Px(this, 250));
            room = Math.Max(1, all - box.Width - m.Horizontal);
            if (place) box.SetBounds(left + all - m.Right - box.Width, y + m.Top, box.Width, box.Height);
            low = y + box.Height + m.Vertical;
        }
        foreach (var row in _rows)
        {
            var line = new List<(Control C, Size Size)>(); int used = 0;
            foreach (var c in row)
            {
                if (!c.Visible) continue;
                if (c is CentredRows inner)
                {
                    Close();
                    int h = inner.GetPreferredSize(new Size(room, 0)).Height;
                    if (place) inner.SetBounds(left, y, room, h);
                    y += h;
                    continue;
                }
                var size = c.AutoSize ? c.GetPreferredSize(Size.Empty) : c.Size;
                int w = size.Width + c.Margin.Horizontal;
                if (line.Count > 0 && used + w > room) Close();
                line.Add((c, size)); used += w;
            }
            Close();

            void Close()
            {
                if (line.Count == 0) return;
                int h = line.Max(x => x.Size.Height + x.C.Margin.Vertical), x0 = left + Math.Max(0, (room - used) / 2);
                foreach (var (c, size) in line)
                {
                    if (place) c.SetBounds(x0 + c.Margin.Left, y + (h - size.Height) / 2, size.Width, size.Height);
                    x0 += size.Width + c.Margin.Horizontal;
                }
                y += h; line.Clear(); used = 0;
            }
        }
        y = Math.Max(y, low);
        return y + Padding.Bottom;
    }
}

/// A box beside the rows (<see cref="CentredRows.SetAside"/>) that can make do with less width.
public abstract class AsideBox : Panel
{
    /// Takes the best form that is at most <paramref name="width"/> wide, or the narrowest there is.
    public abstract void FitIn(int width);
}
