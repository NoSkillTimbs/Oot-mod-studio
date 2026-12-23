using OotModStudio.Mods;

namespace OotModStudio.Gui.Shell2;

// OWNER: D
/// The mod library as two columns side by side, "Your mods · 5" and "Imported · 7", in load order (your mods load
/// above imported ones). Each mod is a square tile (<see cref="ModTile"/>) drawn by its column
/// (<see cref="ModTileColumn"/>): the load-order number, the name on up to two lines, the file count, and ⏻ in the
/// corner. A tile that is on is filled with the theme's accent; the working mod has a thin outline. A click on a
/// tile works on that mod; only ⏻, Space / Enter and the menu switch it. Drag a tile within its column to reorder:
/// a gold bar shows where it lands, then the tile flashes; a drag into the other column is refused and the ghost
/// says why. Keys while a column has the focus: arrows move between tiles (across both columns), Alt+arrows move
/// the mod in the load order, Space / Enter switch, Del deletes, F2 renames. An empty library shows [Add mod] and
/// [Go to Characters]. A click on a heading closes or opens its list. The list only says what was asked (events); MainForm does it.
public sealed class ModListView : Panel
{
    /// One mod's content.
    /// <param name="Sub">the second line (files, author), or the clash note</param>
    /// <param name="Warn">the second line is a clash warning</param>
    /// <param name="Working">the working mod</param>
    /// <param name="Rebuild">built with an older importer (the Rebuild flag)</param>
    /// <param name="Imports">holds models made here (imports or swaps), so ↻ has something to make again</param>
    /// <param name="Files">the files line, also shown under a clash note (null: <paramref name="Sub"/>)</param>
    public sealed record RowInfo(LibraryMod Mod, string Sub, bool Warn, string? Tip, bool Working, bool Rebuild, string? Files = null, bool Imports = true);

    public const string CrossGroupRefusal = "Your own mods always load above imported ones, so a mod can only move within its own column.";

    readonly ModTileColumn _mine, _imported;
    readonly ColumnHeader _mineHeader, _importedHeader;
    readonly List<ModTile> _all = [];
    readonly Panel _empty = new() { Visible = false };
    readonly Label _ghost = new() { Visible = false, AutoSize = true, UseMnemonic = false };
    // while a drag rests near the top or bottom edge its column keeps scrolling under it
    readonly System.Windows.Forms.Timer _edgeScroll = new() { Interval = 60 };
    bool _emptyShown;
    string _filter = "";
    Font? _headerFont;
    ModTile? _selected;

    public ModListView()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        AccessibleRole = AccessibleRole.Grouping;
        AccessibleName = "Mods, in load order";
        _mine = new ModTileColumn(this, imported: false) { EmptyText = "No mods of your own yet. Swap a character's model, or add an empty mod, and it shows here." };
        _imported = new ModTileColumn(this, imported: true) { EmptyText = "No imported mods yet. Mods you download and add show here." };
        _mineHeader = Header(false);
        _importedHeader = Header(true);
        Ui.Tip(_mineHeader, "Your own mods load above imported ones, so they win when both change the same file.");
        Ui.Tip(_importedHeader, "Mods you downloaded and added. They load under your own mods.");
        var text = new Label { Text = "No mods yet. Add one you downloaded, or make one by giving a character another model.", AutoSize = false, Dock = DockStyle.Top, Tag = "muted", UseMnemonic = false };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        var add = new Button { Text = "Add mod", AutoSize = true, Tag = "primary" };
        var chars = new Button { Text = "Go to Characters", AutoSize = true };
        add.Click += (_, _) => AddModRequested?.Invoke(add);
        chars.Click += (_, _) => GoToCharactersRequested?.Invoke();
        buttons.Controls.AddRange([add, chars]);
        _empty.Controls.Add(buttons);
        _empty.Controls.Add(text);
        _empty.Layout += (_, _) => text.Height = TextRenderer.MeasureText(text.Text, text.Font, new Size(Math.Max(40, _empty.ClientSize.Width), 0), TextFormatFlags.WordBreak).Height + Metrics.S(this);
        Controls.Add(_empty);
        Controls.Add(_mineHeader);
        Controls.Add(_importedHeader);
        Controls.Add(_mine);
        Controls.Add(_imported);
        Controls.Add(_ghost);
        _edgeScroll.Tick += (_, _) => EdgeScroll();
    }

    ColumnHeader Header(bool imported)
    {
        var h = new ColumnHeader
        {
            Text = GroupTitle(imported, 0), AutoSize = false, Tag = "gold", UseMnemonic = false, TextAlign = ContentAlignment.BottomLeft, AutoEllipsis = true,
            ForeColor = Theme.Gold, BackColor = Color.Transparent, AccessibleRole = AccessibleRole.OutlineButton, Cursor = Cursors.Hand,
        };
        h.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) SetClosed(imported, !h.Closed); };
        return h;
    }

    /// A column's heading with an arrow after the count: down while its list is open, left while it is closed.
    internal sealed class ColumnHeader : Label
    {
        bool _closed;
        public bool Closed { get => _closed; set { if (_closed == value) return; _closed = value; Invalidate(); } }

        int TextWidth => TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPrefix).Width;
        /// The width the heading and its arrow need.
        public int Needed => TextWidth + Metrics.L(this);

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            float k = Metrics.L(this) / 4.2f, cx = Math.Min(TextWidth + k, Width - k - 1), cy = Height - Font.Height / 2f - 1;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var b = new SolidBrush(ForeColor);
            e.Graphics.FillPolygon(b, _closed ? new PointF[] { new(cx + k * .6f, cy - k), new(cx - k * .8f, cy), new(cx + k * .6f, cy + k) }
                                              : new PointF[] { new(cx - k, cy - k * .6f), new(cx + k, cy - k * .6f), new(cx, cy + k * .8f) });
        }
    }

    /// Whether a column's list was closed at its heading (Find shows its matches all the same).
    public bool IsClosed(bool imported) => HeaderOf(imported).Closed;
    internal ColumnHeader HeaderOf(bool imported) => imported ? _importedHeader : _mineHeader;
    public void SetClosed(bool imported, bool closed)
    {
        if (IsClosed(imported) == closed) return;
        HeaderOf(imported).Closed = closed;
        ApplyFilter();
        ClosedChanged?.Invoke();
    }
    /// A list was closed or opened.
    public event Action? ClosedChanged;

    /// Nothing of the column is drawn: it is closed and Find isn't looking through it.
    bool Folded(bool imported) => IsClosed(imported) && _filter.Trim().Length == 0;

    // ------------------------------------------------------------------ what the list asks for

    public event Action<LibraryMod?>? SelectedChanged;
    /// A tile itself was clicked with the left button (not its ⏻, ⚠ or ↻, and not a drag): the Mods tab makes that
    /// mod the working mod. Keys and right-clicks only select; a click never switches a mod.
    public event Action<LibraryMod>? RowClicked;
    /// A tile was double-clicked (not its ⏻, ⚠ or ↻).
    public event Action<LibraryMod>? RowDoubleClicked;
    public event Action<LibraryMod, bool>? Switched;              // ⏻ was clicked (on = true: what it is switched to)
    public event Action<LibraryMod>? ToggleRequested;             // Space or Enter
    public event Action<LibraryMod, int>? MoveRequested;          // Alt+arrows: -1 / +1
    public event Action<LibraryMod, int>? MoveToRequested;        // a drag landed: the new index within its group
    public event Action<LibraryMod>? DeleteRequested;             // Del
    public event Action<LibraryMod>? RenameRequested;             // F2
    public event Action<LibraryMod, Control, Point>? MenuRequested; // right-click, the menu key
    /// ↻ on a tile: make the mod's imported models again.
    public event Action<LibraryMod>? RebuildRequested;
    public event Action<LibraryMod>? ClashClicked;
    public event Action<Control>? AddModRequested;
    public event Action? GoToCharactersRequested;

    // ------------------------------------------------------------------ pure parts (tested)

    /// A column's heading: "Your mods · 5", "Imported · 7"; "Your mods · 2 of 5" while Find hides some.
    public static string GroupTitle(bool imported, int count, int? shown = null) =>
        (imported ? "Imported" : "Your mods") + " · " + (shown is { } n && n != count ? $"{n} of {count}" : count.ToString());

    /// A tile's clash note for the clashes that need the user (null: none): "⚠ clashes with Ruto Pack: Ruto Pack wins".
    public static string? ClashNote(LibraryMod m, IEnumerable<Clash> clashes)
    {
        var mine = clashes.Where(c => c.NeedsAttention && c.Mods.Any(x => x.Name == m.Name)).ToList();
        if (mine.Count == 0) return null;
        var c = mine[0];
        // what is lost and to whom, from this mod's side: "⚠ loses Young Link's body model to another mod"
        // rows of a game table and sounds of a bank are parts "of" it; files are "inside" a pack
        string what = c.Kind == ClashKind.MergedWithOverrides
            ? $"{c.InnerOverrides.Count} {Describe.Part(c.RomfsPath, c.InnerOverrides.Count)} {(c.IsGameTable || c.IsSoundBank ? "of" : "inside")} {c.What}"
            : c.What;
        string note = c.Winner.Name == m.Name
            ? $"⚠ wins {what} over {ClashFixes.Loser(c).Info.Name}"
            : $"⚠ loses {what} to {c.Winner.Info.Name}";
        return mine.Count > 1 ? note + $" (+{mine.Count - 1} more)" : note;
    }

    // ------------------------------------------------------------------ content

    /// Every tile, in load order (your mods first).
    public IReadOnlyList<ModTile> Rows => _all;
    /// The two columns' headings.
    public IReadOnlyList<string> Headers => _emptyShown ? [] : [_mineHeader.Text, _importedHeader.Text];
    /// The tiles the filter shows, in load order.
    public IReadOnlyList<ModTile> ShownRows => _all.Where(t => t.Shown).ToList();
    public bool EmptyShown => _emptyShown;
    /// The columns (your mods, imported).
    public ModTileColumn MineColumn => _mine;
    public ModTileColumn ImportedColumn => _imported;
    public ModTileColumn ColumnOf(ModTile t) => t.Mod.IsImported ? _imported : _mine;

    /// Shows <paramref name="rows"/> (in load order; your mods first). Selection and scroll are kept by name.
    public void SetMods(IReadOnlyList<RowInfo> rows)
    {
        string? keep = _selected?.Mod.Name;
        _all.Clear();
        int number = 0;
        var mine = new List<ModTile>();
        var imported = new List<ModTile>();
        foreach (var info in rows.Where(r => !r.Mod.IsImported).Concat(rows.Where(r => r.Mod.IsImported)))
        {
            var t = new ModTile(info.Mod.IsImported ? _imported : _mine, info, ++number);
            (info.Mod.IsImported ? imported : mine).Add(t);
            _all.Add(t);
        }
        _selected = keep == null ? null : _all.FirstOrDefault(t => t.Mod.Name == keep);
        if (_selected != null) _selected.Selected = true;
        _emptyShown = rows.Count == 0;
        _empty.Visible = _emptyShown;
        foreach (Control c in new Control[] { _mine, _imported, _mineHeader, _importedHeader }) c.Visible = !_emptyShown;
        _mine.SetTiles(mine);
        _imported.SetTiles(imported);
        ApplyFilter();
        _ghost.BringToFront();
    }

    /// The "Find a mod" text: tiles whose name, folder or author contain it.
    public string Filter { get => _filter; set { _filter = value ?? ""; ApplyFilter(); } }

    void ApplyFilter()
    {
        string f = _filter.Trim();
        foreach (var t in _all)
            t.Shown = f.Length == 0 ? !Folded(t.Mod.IsImported) : t.Mod.Info.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || t.Mod.Name.Contains(f, StringComparison.OrdinalIgnoreCase)
                      || (t.Mod.Info.Author?.Contains(f, StringComparison.OrdinalIgnoreCase) ?? false);
        foreach (var (col, header, imported) in new[] { (_mine, _mineHeader, false), (_imported, _importedHeader, true) })
        {
            int all = col.Tiles.Count, shown = col.Tiles.Count(t => t.Shown);
            header.AccessibleDescription = header.Closed ? "Closed" : "Open";
            header.Text = GroupTitle(imported, all, f.Length == 0 ? null : shown);
            col.EmptyText = all > 0 && shown == 0 ? $"Nothing here matches “{f}”."
                : imported ? "No imported mods yet. Mods you download and add show here." : "No mods of your own yet. Swap a character's model, or add an empty mod, and it shows here.";
            col.AccessibleDescription = header.Text;
            col.Relayout();
        }
        PerformLayout();
    }

    public LibraryMod? Selected
    {
        get => _selected?.Mod;
        set
        {
            var t = value == null ? null : _all.FirstOrDefault(r => r.Mod.Name == value.Name);
            if (t == _selected && (t != null || value == null)) return;
            Select(t);
        }
    }

    void Select(ModTile? t)
    {
        if (_selected != null) _selected.Selected = false;
        _selected = t;
        if (t != null)
        {
            t.Selected = true;
            var col = ColumnOf(t);
            col.ScrollIntoView(t);
            col.AnnounceSelected(t);
        }
        SelectedChanged?.Invoke(t?.Mod);
    }

    /// The tile of a mod (by folder name), or null.
    public ModTile? RowOf(string name) => _all.FirstOrDefault(r => r.Mod.Name == name);

    /// A short flash on the tile that just landed.
    public void FlashLanding(string name)
    {
        if (RowOf(name) is not { } t) return;
        SetClosed(t.Mod.IsImported, false);
        var col = ColumnOf(t);
        col.ScrollIntoView(t);
        col.Flash(t);
    }

    /// Puts the keyboard on the tiles: the selected one's column (or the first column with a tile shown).
    public void FocusTiles()
    {
        var col = _selected is { } s && s.Shown ? ColumnOf(s) : _mine.ShownTiles.Count > 0 || _imported.ShownTiles.Count == 0 ? _mine : _imported;
        if (col.CanFocus) col.Focus();
    }

    // ------------------------------------------------------------------ from the columns

    internal void SelectFromColumn(ModTile t) { if (t != _selected) Select(t); }
    internal void ClickFromColumn(ModTile t) => RowClicked?.Invoke(t.Mod);
    internal void DoubleClickFromColumn(ModTile t) => RowDoubleClicked?.Invoke(t.Mod);
    internal void ClashFromColumn(ModTile t) => ClashClicked?.Invoke(t.Mod);
    internal void RebuildFromColumn(ModTile t) => RebuildRequested?.Invoke(t.Mod);
    internal void MenuFromColumn(ModTile t, Control at, Point where) => MenuRequested?.Invoke(t.Mod, at, where);

    /// ⏻ (or the screen reader's default action): the tile shows the new state at once; MainForm switches the mod.
    internal void SwitchFromColumn(ModTile t)
    {
        bool on = !t.On;
        t.SetOn(on);
        Switched?.Invoke(t.Mod, on);
    }

    // ------------------------------------------------------------------ layout

    /// Two columns side by side, each half the width (an S gap between), the headings over them.
    protected override void OnLayout(LayoutEventArgs levent)
    {
        int l = Metrics.L(this), s = Metrics.S(this);
        int w = Math.Max(2 * l, ClientSize.Width - Padding.Horizontal);
        if (_emptyShown)
        {
            _empty.Bounds = new Rectangle(Padding.Left + s, Padding.Top + s, Math.Max(l, w - 2 * s), 6 * l);
            base.OnLayout(levent);
            return;
        }
        // a closed list is as narrow as its heading, and the open one takes the room
        bool mineFolded = Folded(false), importedFolded = Folded(true);
        int colW = Math.Max(l, (w - s) / 2);
        if (mineFolded && !importedFolded) colW = Math.Min(colW, _mineHeader.Needed);
        else if (importedFolded && !mineFolded) colW = Math.Max(colW, w - s - _importedHeader.Needed);
        int hh = Metrics.Lines(this, 1.6);
        int top = Padding.Top;
        int bodyH = Math.Max(l, ClientSize.Height - Padding.Vertical - hh);
        int x1 = Padding.Left + colW + s, w1 = Math.Max(l, w - colW - s);
        SetBounds(_mineHeader, new Rectangle(Padding.Left, top, colW, hh));
        SetBounds(_importedHeader, new Rectangle(x1, top, w1, hh));
        SetBounds(_mine, mineFolded ? new Rectangle(Padding.Left, top + hh, 0, 0) : new Rectangle(Padding.Left, top + hh, colW, bodyH));
        SetBounds(_imported, importedFolded ? new Rectangle(x1, top + hh, 0, 0) : new Rectangle(x1, top + hh, w1, bodyH));
        base.OnLayout(levent);
    }

    static void SetBounds(Control c, Rectangle r) { if (c.Bounds != r) c.Bounds = r; }

    protected override void OnFontChanged(EventArgs e)
    {
        var old = _headerFont;
        _headerFont = new Font(Font, FontStyle.Bold);
        _mineHeader.Font = _importedHeader.Font = _headerFont;
        old?.Dispose();
        base.OnFontChanged(e);
        PerformLayout();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_headerFont == null) { _headerFont = new Font(Font, FontStyle.Bold); _mineHeader.Font = _importedHeader.Font = _headerFont; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _headerFont?.Dispose(); _edgeScroll.Dispose(); }
        base.Dispose(disposing);
    }

    // ------------------------------------------------------------------ keys

    /// The list's keys on the selected tile. True when the key was used.
    internal bool HandleKey(Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        bool alt = (keyData & Keys.Alt) != 0, other = (keyData & (Keys.Control | Keys.Shift)) != 0;
        if (other) return false;
        if (!alt && key is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Home or Keys.End)
        {
            var shown = ShownRows.ToList();
            if (shown.Count == 0) return false;
            int i = _selected == null ? -1 : shown.IndexOf(_selected);
            int to;
            if (key is Keys.Home or Keys.End)
            {
                var col = _selected is { } s ? ColumnOf(s) : _mine.ShownTiles.Count > 0 ? _mine : _imported;
                var within = col.ShownTiles;
                if (within.Count == 0) return false;
                to = shown.IndexOf(key == Keys.Home ? within[0] : within[^1]);
            }
            else
            {
                // one space for both columns: each column's content at its own left edge, not scrolled
                var cells = shown.Select(t => new Rectangle(ColumnOf(t).Left + t.Cell.X, t.Cell.Y, t.Cell.Width, t.Cell.Height)).ToList();
                to = ModTileColumn.Neighbour(cells, i, key);
                if (to < 0) to = Math.Max(0, i);
            }
            var target = shown[to];
            Select(target);
            var tcol = ColumnOf(target);
            if (!tcol.Focused && (_mine.Focused || _imported.Focused) && tcol.CanFocus) tcol.Focus();
            return true;
        }
        if (_selected is not { } t0) return false;
        var m = t0.Mod;
        switch (key)
        {
            case Keys.Up or Keys.Left when alt: MoveRequested?.Invoke(m, -1); return true;
            case Keys.Down or Keys.Right when alt: MoveRequested?.Invoke(m, +1); return true;
            case Keys.Space or Keys.Enter when !alt: ToggleRequested?.Invoke(m); return true;
            case Keys.Delete when !alt: DeleteRequested?.Invoke(m); return true;
            case Keys.F2 when !alt: RenameRequested?.Invoke(m); return true;
            case Keys.Apps when !alt:
                var col = ColumnOf(t0);
                col.ScrollIntoView(t0);
                var b = t0.Bounds;
                MenuRequested?.Invoke(m, col, new Point(b.Left - col.Left + b.Width / 3, b.Top - col.Top + b.Height / 2));
                return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ drag within a column

    sealed record DragState(ModTile Tile, int FromIndex) { public Point Last { get; set; } public ModTileColumn From => Tile.Column; }
    DragState? _drag;

    internal void BeginDrag(ModTile t)
    {
        var group = _all.Where(r => r.Mod.IsImported == t.Mod.IsImported).ToList();
        _drag = new DragState(t, group.IndexOf(t));
    }

    /// Where a drop of <paramref name="tile"/> at <paramref name="at"/> (the list's client coordinates) lands: its new
    /// index in its whole group, or why it can't land there (over the other column). With Find on, the drop is
    /// worked out among the shown tiles and then placed in the whole group (just before the shown tile it lands
    /// before, or just after the last shown one); hidden tiles keep their order. (-1, null): not over its column.
    internal (int To, string? Refusal) DropAt(ModTile tile, Point at)
    {
        var col = ColumnOf(tile);
        var other = col == _mine ? _imported : _mine;
        var otherHeader = col == _mine ? _importedHeader : _mineHeader;
        if (other.Bounds.Contains(at) || otherHeader.Bounds.Contains(at)) return (-1, CrossGroupRefusal);
        if (at.X < col.Left || at.X >= col.Right) return (-1, null);
        var shown = col.ShownTiles;
        int index = ModTileColumn.InsertIndex(shown.Select(t => t.Cell).ToList(), col.ToContent(new Point(at.X - col.Left, at.Y - col.Top)));
        var group = _all.Where(r => r.Mod.IsImported == tile.Mod.IsImported).ToList();
        int full = index < shown.Count ? group.IndexOf(shown[index]) : shown.Count == 0 ? group.Count : group.IndexOf(shown[^1]) + 1;
        return (ModOrder.GroupIndexForDrop(group.IndexOf(tile), full), null);
    }

    internal void DragMove(ModTileColumn from, Point clientAt)
    {
        if (_drag is not { } d) return;
        var at = PointToClient(from.PointToScreen(clientAt));
        d.Last = at;
        int edge = Metrics.L(this);
        int y = at.Y - from.Top;
        if ((y < edge || y > from.Height - edge) && !_edgeScroll.Enabled) { EdgeScroll(); _edgeScroll.Start(); }
        ShowDrop(d, at);
    }

    /// The gold bar and the ghost for a drag at <paramref name="at"/> (list coordinates).
    void ShowDrop(DragState d, Point at)
    {
        var (_, why) = DropAt(d.Tile, at);
        var col = d.From;
        if (why == null && at.X >= col.Left && at.X < col.Right)
            col.DropIndex = ModTileColumn.InsertIndex(col.ShownTiles.Select(t => t.Cell).ToList(), col.ToContent(new Point(at.X - col.Left, at.Y - col.Top)));
        else col.DropIndex = -1;
        _ghost.Text = why ?? $"Move {d.Tile.Name} here";
        _ghost.ForeColor = why != null ? Theme.Warn : Theme.Text;
        _ghost.BackColor = Theme.SurfaceAlt;
        _ghost.Font = Font;
        int s = Metrics.S(this);
        _ghost.Padding = new Padding(s / 2, s / 4, s / 2, s / 4);
        _ghost.MaximumSize = new Size(Math.Max(Metrics.L(this) * 4, ClientSize.Width - s), 0);
        _ghost.Location = new Point(Math.Clamp(at.X + Metrics.L(this), 0, Math.Max(0, ClientSize.Width - _ghost.Width)), Math.Clamp(at.Y + s, 0, Math.Max(0, ClientSize.Height - _ghost.Height)));
        _ghost.Visible = true;
        _ghost.BringToFront();
        Cursor.Current = why != null ? Cursors.No : Cursors.SizeAll;
    }

    /// The drag rests near its column's top or bottom: scroll a little and show where it would land now.
    void EdgeScroll()
    {
        if (_drag is not { } d) { _edgeScroll.Stop(); return; }
        var col = d.From;
        int edge = Metrics.L(this);
        int y = d.Last.Y - col.Top;
        if (y >= edge && y <= col.Height - edge) { _edgeScroll.Stop(); return; }
        int before = col.ScrollTop;
        col.ScrollTo(before + (y < edge ? -edge : edge));
        if (col.ScrollTop == before) { _edgeScroll.Stop(); return; }
        ShowDrop(d, d.Last);
    }

    internal void EndDrag(ModTileColumn from, Point clientAt)
    {
        var d = _drag;
        _drag = null;
        _edgeScroll.Stop();
        from.DropIndex = -1;
        _ghost.Visible = false;
        if (d == null) return;
        var (to, why) = DropAt(d.Tile, PointToClient(from.PointToScreen(clientAt)));
        if (why == null && to >= 0 && to != d.FromIndex) MoveToRequested?.Invoke(d.Tile.Mod, to);
    }
}

/// The load order kept as two groups: your mods first, then imported ones. Moves never cross between them.
public static class ModOrder
{
    /// The mods of a group, in load order.
    public static List<LibraryMod> Group(ModLibrary lib, bool imported) => lib.Mods.Where(m => m.IsImported == imported).ToList();

    /// The group index a drop ends at: <paramref name="dropIndex"/> counts the dragged tile itself, which leaves its
    /// place first.
    public static int GroupIndexForDrop(int fromIndex, int dropIndex) => dropIndex > fromIndex ? dropIndex - 1 : dropIndex;

    /// Moves <paramref name="mod"/> to <paramref name="groupIndex"/> within its own group (clamped), keeping your
    /// mods above imported ones. Saves library.json. Returns its group index before the move.
    public static int MoveInGroup(ModLibrary lib, LibraryMod mod, int groupIndex)
    {
        var group = Group(lib, mod.IsImported);
        int from = group.FindIndex(m => m.Name == mod.Name);
        if (from < 0) return -1;
        int to = Math.Clamp(groupIndex, 0, group.Count - 1);
        if (to == from) return from;
        group.RemoveAt(from);
        group.Insert(to, mod);
        var others = Group(lib, !mod.IsImported);
        lib.Mods.Clear();
        lib.Mods.AddRange(mod.IsImported ? others.Concat(group) : group.Concat(others));
        lib.Save();
        return from;
    }
}
