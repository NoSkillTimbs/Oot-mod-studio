using System.Drawing.Drawing2D;
using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// The storage box: schedule nodes kept as chips. Drag a node from a timeline onto it to keep a copy; drag a chip
/// out onto any character's timeline; drag chips within it to reorder. The wheel scrolls; Delete removes the
/// selected chip.
public sealed class NodeBin : Control
{
    readonly NodeStore _store;
    StoredNode? _selected, _hover, _press;
    Point _down;
    int _scroll, _contentHeight, _insertAt = -1;
    bool _dropHot;
    readonly Dictionary<string, long> _born = [];
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };
    const int ChipW = 164, ChipH = 44, Gap = 6, Pad = 8, DragThreshold = 5, BornMs = 180;

    public event Action? SelectionChanged;
    /// A node was stored by dropping it here.
    public event Action<StoredNode>? Stored;
    public event Action? Activated;

    public NodeBin(NodeStore store)
    {
        _store = store;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        Font = Theme.UiFont(8.5f);
        TabStop = true;
        AllowDrop = true;
        _store.Changed += OnStore;
        Theme.Changed += OnTheme;
        _anim.Tick += (_, _) =>
        {
            long now = Environment.TickCount64;
            foreach (var id in _born.Where(kv => now - kv.Value > BornMs).Select(kv => kv.Key).ToList()) _born.Remove(id);
            if (_born.Count == 0) _anim.Stop();
            Invalidate();
        };
    }

    void OnStore() { if (_selected != null && !_store.Nodes.Contains(_selected)) Select(null); Invalidate(); }
    void OnTheme() => Invalidate();

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _store.Changed -= OnStore; Theme.Changed -= OnTheme; _anim.Dispose(); }
        base.Dispose(disposing);
    }

    public StoredNode? Selected => _selected;

    public void Select(StoredNode? n)
    {
        if (_selected == n) return;
        _selected = n;
        Invalidate();
        SelectionChanged?.Invoke();
    }

    /// Stores a node and shows it arriving.
    public void Add(StoredNode n)
    {
        if (SystemInformation.UIEffectsEnabled) { _born[n.Id] = Environment.TickCount64; _anim.Start(); }
        _store.Add(n);
        Select(n);
        EnsureVisible(n);
    }

    public void RemoveSelected()
    {
        if (_selected is not { } n) return;
        int i = _store.Nodes.IndexOf(n);
        _store.Remove(n);
        Select(_store.Nodes.Count == 0 ? null : _store.Nodes[Math.Min(i, _store.Nodes.Count - 1)]);
    }

    int Columns => Math.Max(1, (Width - Pad * 2 + Gap) / (ChipW + Gap));

    Rectangle ChipRect(int i)
    {
        int cols = Columns;
        // chips share the row's width evenly
        int w = (Width - Pad * 2 - Gap * (cols - 1)) / cols;
        return new Rectangle(Pad + (i % cols) * (w + Gap), Pad + (i / cols) * (ChipH + Gap) - _scroll, w, ChipH);
    }

    void ClampScroll()
    {
        int rows = (_store.Nodes.Count + Columns - 1) / Columns;
        _contentHeight = Pad * 2 + rows * (ChipH + Gap) - Gap;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _contentHeight - Height));
    }

    void EnsureVisible(StoredNode n)
    {
        int i = _store.Nodes.IndexOf(n);
        if (i < 0) return;
        ClampScroll();
        var r = ChipRect(i);
        if (r.Top < 0) _scroll += r.Top - Pad; else if (r.Bottom > Height) _scroll += r.Bottom - Height + Pad;
        ClampScroll();
        Invalidate();
    }

    StoredNode? At(Point p)
    {
        for (int i = 0; i < _store.Nodes.Count; i++) if (ChipRect(i).Contains(p)) return _store.Nodes[i];
        return null;
    }

    /// Where a chip dropped at a point would go.
    int IndexAt(Point p)
    {
        int n = _store.Nodes.Count;
        for (int i = 0; i < n; i++)
        {
            var r = ChipRect(i);
            if (p.Y < r.Bottom + Gap / 2 && p.X < r.Left + r.Width / 2) return i;
            if (p.Y < r.Bottom + Gap / 2 && p.X < r.Right + Gap / 2) return i + 1;
        }
        return n;
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); ClampScroll(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Surface);
        ClampScroll();
        using var bold = Theme.UiFont(8.5f, FontStyle.Bold);
        var frame = new RectangleF(2.5f, 2.5f, Width - 5, Height - 5);
        if (_store.Nodes.Count == 0)
        {
            using var path = TimelineView.Rounded(frame, 8);
            using var dash = new Pen(_dropHot ? Theme.Accent : Theme.Border, _dropHot ? 2 : 1) { DashStyle = DashStyle.Dash };
            g.DrawPath(dash, path);
            TextRenderer.DrawText(g, _dropHot ? "Release to keep it here" : "Drag a node here to keep it.\nDrop stored nodes on any character's timeline.", Font, Rectangle.Inflate(ClientRectangle, -12, -8),
                _dropHot ? Theme.Accent : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }
        long now = Environment.TickCount64;
        for (int i = 0; i < _store.Nodes.Count; i++)
        {
            var n = _store.Nodes[i];
            RectangleF r = ChipRect(i);
            if (r.Bottom < 0 || r.Top > Height) continue;
            float alpha = 1;
            if (_born.TryGetValue(n.Id, out long at))
            {
                // arrives from slightly smaller and transparent, fast at first (ease-out)
                float p = Math.Clamp((now - at) / (float)BornMs, 0, 1), ease = 1 - MathF.Pow(1 - p, 3);
                float s = 0.95f + 0.05f * ease;
                r = new RectangleF(r.X + r.Width * (1 - s) / 2, r.Y + r.Height * (1 - s) / 2, r.Width * s, r.Height * s);
                alpha = ease;
            }
            bool sel = n == _selected, hover = n == _hover, pressed = n == _press;
            var back = sel ? Theme.SurfaceAlt : hover ? Theme.Mix(Theme.Surface, Theme.SurfaceAlt, 0.6f) : Theme.Mix(Theme.Surface, Theme.SurfaceAlt, 0.3f);
            if (pressed) back = Theme.Mix(back, Color.Black, 0.06f);
            using (var path = TimelineView.Rounded(r, 6))
            {
                using (var b = new SolidBrush(Color.FromArgb((int)(255 * alpha), back))) g.FillPath(b, path);
                var clip = g.Clip;
                g.SetClip(path, CombineMode.Intersect);
                using (var stripe = new SolidBrush(Color.FromArgb((int)(255 * alpha), TimelineView.ColorOf(n.Action)))) g.FillRectangle(stripe, r.X, r.Y, 6, r.Height);
                g.Clip = clip;
                using var pen = new Pen(sel ? Theme.Accent : Theme.Border, sel ? 2 : 1);
                g.DrawPath(pen, path);
            }
            if (alpha < 0.6f) continue;
            var tr = Rectangle.Round(new RectangleF(r.X + 13, r.Y + 4, r.Width - 18, r.Height - 8));
            // a node with a label (an imported clip played through a spare sequence) shows the label, then the sequence
            TextRenderer.DrawText(g, n.Label ?? n.Animation, bold, new Rectangle(tr.X, tr.Y, tr.Width, tr.Height / 2), Theme.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.Bottom | TextFormatFlags.NoPadding);
            string from = n.Label != null ? " · as " + n.Animation : n.Character.Length > 0 ? " · " + n.Character : "";
            TextRenderer.DrawText(g, $"{Length(n.Minutes)}{from}", Font, new Rectangle(tr.X, tr.Y + tr.Height / 2, tr.Width, tr.Height / 2), Theme.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.Top | TextFormatFlags.NoPadding);
        }
        if (_insertAt >= 0)
        {
            // where a reordered chip will go
            var r = _insertAt < _store.Nodes.Count ? ChipRect(_insertAt) : ChipRect(_store.Nodes.Count - 1);
            int x = _insertAt < _store.Nodes.Count ? r.Left - Gap / 2 : r.Right + Gap / 2;
            using var pen = new Pen(Theme.Accent, 2);
            g.DrawLine(pen, x, r.Top, x, r.Bottom);
        }
        if (_dropHot)
        {
            using var path = TimelineView.Rounded(frame, 8);
            using var pen = new Pen(Theme.Accent, 2);
            g.DrawPath(pen, path);
        }
        if (_contentHeight > Height)
        {
            float f = Height / (float)_contentHeight;
            using var b = new SolidBrush(Color.FromArgb(120, Theme.Muted));
            using var thumb = TimelineView.Rounded(new RectangleF(Width - 6, _scroll * f, 4, Math.Max(20, Height * f)), 2);
            g.FillPath(b, thumb);
        }
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, new Rectangle(1, 1, Width - 2, Height - 2));
    }

    public static string Length(int minutes) => minutes >= 60 ? (minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min") : $"{minutes} min";

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        _down = e.Location;
        var n = At(e.Location);
        Select(n);
        if (e.Button == MouseButtons.Left) _press = n;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_press is { } n && e.Button == MouseButtons.Left && (Math.Abs(e.X - _down.X) > DragThreshold || Math.Abs(e.Y - _down.Y) > DragThreshold))
        {
            _press = null;
            NodeDrag.Current = new NodeDrag(n);
            try { DoDragDrop(new DataObject(NodeDrag.Format, n.Id), DragDropEffects.Copy | DragDropEffects.Move); }
            finally { NodeDrag.Current = null; _insertAt = -1; _dropHot = false; Invalidate(); }
            return;
        }
        var hover = At(e.Location);
        if (hover != _hover) { _hover = hover; Invalidate(); }
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _press = null; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hover != null) { _hover = null; Invalidate(); } }
    protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (At(e.Location) != null) Activated?.Invoke(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _scroll -= Math.Sign(e.Delta) * (ChipH + Gap);
        ClampScroll();
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int n = _store.Nodes.Count, i = _selected == null ? -1 : _store.Nodes.IndexOf(_selected);
        if (n == 0) return;
        int to = e.KeyCode switch
        {
            Keys.Right => i + 1, Keys.Left => i - 1, Keys.Down => i < 0 ? 0 : i + Columns, Keys.Up => i - Columns, Keys.Home => 0, Keys.End => n - 1, _ => int.MinValue,
        };
        if (e.KeyCode == Keys.Delete) { RemoveSelected(); e.Handled = true; return; }
        if (e.KeyCode == Keys.Enter && _selected != null) { Activated?.Invoke(); e.Handled = true; return; }
        if (to == int.MinValue) return;
        var next = _store.Nodes[Math.Clamp(to, 0, n - 1)];
        Select(next);
        EnsureVisible(next);
        e.Handled = true;
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        var drag = NodeDrag.Current;
        if (drag == null) return;   // not a node (a file from Explorer): the window's own drop handling decides
        bool own = _store.Nodes.Contains(drag.Node);
        e.Effect = own ? DragDropEffects.Move : DragDropEffects.Copy;
        int at = own ? IndexAt(PointToClient(new Point(e.X, e.Y))) : -1;
        if (_dropHot != !own || at != _insertAt) { _dropHot = !own; _insertAt = at; Invalidate(); }
    }

    protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); _dropHot = false; _insertAt = -1; Invalidate(); }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        var drag = NodeDrag.Current;
        int at = _insertAt;
        _dropHot = false; _insertAt = -1;
        Invalidate();
        if (drag == null) return;
        if (_store.Nodes.Contains(drag.Node)) { if (at >= 0) _store.Move(drag.Node, at); return; }
        Add(drag.Node);
        Stored?.Invoke(drag.Node);
    }
}
