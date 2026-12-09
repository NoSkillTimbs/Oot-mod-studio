namespace OotModStudio.Gui;

// OWNER: Files tab names and folding
/// A row of the <see cref="GameFileTree"/>: its plain name (<see cref="Plain"/>, "Young Malon – model") and, after
/// it in the muted colour, a short note (<see cref="Note"/>: a folder's own name, a file's size). The game's path is
/// the tooltip. <see cref="TreeNode.Text"/> holds both parts, so the row is as wide as what is drawn.
public sealed class GameFileNode : TreeNode
{
    public const string Gap = "   ";
    public string Plain { get; private set; } = "";
    public string Note { get; private set; } = "";

    public GameFileNode(string plain, string note = "", string? tip = null)
    {
        Set(plain, note);
        if (tip != null) ToolTipText = tip;
    }

    public void Set(string plain, string note = "")
    {
        Plain = plain; Note = note;
        string text = note.Length > 0 ? plain + Gap + note : plain;
        if (Text != text) Text = text;
    }
}

/// The Files tab's game-file browser: a tree of the dump's packages, folders and files, each named in plain words
/// (<see cref="GameFileNode"/>), with the game's path in the tooltip.
/// Opening or closing a folder leaves it where it was on screen, its contents opening below it. Windows' tree
/// scrolls an opened folder's contents into view by itself, which moved the folder the user clicked up the list
/// (to the top when it holds many files); the scroll is put back before anything is drawn, so nothing moves.
/// The same rule ("a fold never moves what's above it") in the other lists: <see cref="FoldingTree"/>'s WndProc
/// (Characters, Items, Schedules: an anchor row, and the list box kept from picking a folded heading) and
/// <see cref="FoldScroll"/> (the Voices and Audio lists, which scroll their own rows).
public sealed class GameFileTree : TreeView
{
    const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONDBLCLK = 0x203, WM_KEYDOWN = 0x100;

    TreeNode? _folded;   // the node opened or closed while a click or key is handled
    int _foldedRow;      // its row on screen (from the top of the list) before

    public GameFileTree()
    {
        DrawMode = TreeViewDrawMode.OwnerDrawText;
        ShowNodeToolTips = true;
    }

    protected override void OnBeforeExpand(TreeViewCancelEventArgs e) { Note(e.Node); base.OnBeforeExpand(e); }
    protected override void OnBeforeCollapse(TreeViewCancelEventArgs e) { Note(e.Node); base.OnBeforeCollapse(e); }

    void Note(TreeNode? n)
    {
        if (n == null || !IsHandleCreated || _folded != null) return;
        _folded = n;
        _foldedRow = ItemHeight > 0 ? (int)Math.Floor(n.Bounds.Top / (double)ItemHeight) : 0;
    }

    protected override void WndProc(ref Message m)
    {
        bool folds = m.Msg is WM_LBUTTONDOWN ? OnPlusMinus(m.LParam) : m.Msg is WM_LBUTTONDBLCLK or WM_KEYDOWN;
        if (!folds || !IsHandleCreated) { base.WndProc(ref m); return; }
        // the box was clicked (or a double-click or key may fold a node): drawing is held while Windows opens it and
        // scrolls, and the scroll is put back before anything shows
        _folded = null;
        bool held = m.Msg != WM_KEYDOWN || IsFoldKey((Keys)(int)m.WParam);
        if (held) BeginUpdate();
        try
        {
            base.WndProc(ref m);
            KeepPlace();
        }
        finally
        {
            _folded = null;
            if (held) EndUpdate();
        }
    }

    static bool IsFoldKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Add or Keys.Subtract or Keys.Multiply or Keys.Enter;

    bool OnPlusMinus(IntPtr lParam)
    {
        long l = lParam.ToInt64();
        var p = new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
        return HitTest(p).Location == TreeViewHitTestLocations.PlusMinus;
    }

    /// The folded node back on its row: the list's first row is the node that many rows above it.
    void KeepPlace()
    {
        if (_folded is not { } n || n.TreeView != this || ItemHeight <= 0) return;
        int row = (int)Math.Floor(n.Bounds.Top / (double)ItemHeight);
        if (row == _foldedRow || !IsShown(n)) return;
        var top = n;
        for (int i = 0; i < _foldedRow && top.PrevVisibleNode is { } prev; i++) top = prev;
        if (TopNode != top) TopNode = top;
    }

    /// True when every folder above the node is open (it has a row).
    static bool IsShown(TreeNode n)
    {
        for (var p = n.Parent; p != null; p = p.Parent) if (!p.IsExpanded) return false;
        return true;
    }

    /// A row's plain name in the list's colour, then its note in the muted colour; a picked row as Windows draws it.
    protected override void OnDrawNode(DrawTreeNodeEventArgs e)
    {
        if (e.Node is not GameFileNode n || n.Note.Length == 0 || (e.State & TreeNodeStates.Selected) != 0 || e.Bounds.IsEmpty)
        {
            e.DrawDefault = true;
            base.OnDrawNode(e);
            return;
        }
        var g = e.Graphics;
        var b = e.Bounds;
        using (var back = new SolidBrush(BackColor)) g.FillRectangle(back, b);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        var font = n.NodeFont ?? Font;
        int pad = Math.Max(1, (b.Width - TextRenderer.MeasureText(g, n.Text, font, b.Size, flags).Width) / 2);
        var plain = new Rectangle(b.X + pad, b.Y, b.Width - pad, b.Height);
        TextRenderer.DrawText(g, n.Plain, font, plain, n.ForeColor.IsEmpty ? ForeColor : n.ForeColor, flags);
        int w = TextRenderer.MeasureText(g, n.Plain + GameFileNode.Gap, font, b.Size, flags).Width;
        TextRenderer.DrawText(g, n.Note, font, new Rectangle(plain.X + w, b.Y, Math.Max(0, plain.Width - w), b.Height), Theme.Muted, flags);
        base.OnDrawNode(e);
    }
}
