using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using OotModStudio.Mods;

namespace OotModStudio.Gui.Shell2;

// OWNER: D (mod library grid, 1.5.1)
/// One mod in the library grid. Not a control: its column draws it, so a library of hundreds of mods is still two
/// controls. Everything a tile shows is held here (set when the list is filled or a row is brought up to date), so a
/// paint never reads the disk.
public sealed class ModTile
{
    readonly ModTileColumn _column;
    string _sub, _files;
    bool _subWarn, _working, _on, _rebuild, _selected;
    int _number;

    internal ModTile(ModTileColumn column, ModListView.RowInfo info, int number)
    {
        _column = column;
        Mod = info.Mod;
        _sub = info.Sub;
        _subWarn = info.Warn;
        _files = info.Files ?? (info.Warn ? "" : info.Sub);
        Tip = info.Tip;
        _working = info.Working;
        _rebuild = info.Rebuild;
        Imports = info.Imports;
        _on = info.Mod.Enabled;
        _number = number;
    }

    public LibraryMod Mod { get; }

    /// The place in the load order, from 1 (your mods first, then imported ones).
    public int Number { get => _number; set { if (_number == value) return; _number = value; Changed(); } }

    /// The row's second line: files and author, or the clash note (<see cref="SubWarn"/>).
    public string Sub { get => _sub; set { if (_sub == value) return; _sub = value; Changed(); } }

    /// <see cref="Sub"/> is a clash note: the tile shows ⚠ (a click opens the Load order fold at it).
    public bool SubWarn { get => _subWarn; set { if (_subWarn == value) return; _subWarn = value; Changed(); } }

    /// The tile's bottom line: the file count (and author), also while a clash note is shown.
    public string Files { get => _files; set { value ??= ""; if (_files == value) return; _files = value; Changed(); } }

    /// More to say in the tooltip (what a click on the clash does).
    public string? Tip { get; set; }

    /// The working mod: a gold frame and a "✓ Working" corner, on or off.
    public bool Working { get => _working; set { if (_working == value) return; _working = value; Changed(); } }

    /// Picked in the list (keys move it; the details show it).
    public bool Selected { get => _selected; internal set { if (_selected == value) return; _selected = value; Changed(); } }

    /// Switched on: the tile is filled with the theme's accent.
    public bool On => _on;

    /// Sets what the tile shows as on or off (the program, not the user, set it).
    public void SetOn(bool on) { if (_on == on) return; _on = on; Changed(); }

    /// Built with an older importer: ↻ on the tile (a click rebuilds).
    public bool Rebuild { get => _rebuild; set { if (_rebuild == value) return; _rebuild = value; Changed(); } }

    /// Holds models made here, so ↻ makes them again; else ↻ is faint and says there's nothing to do.
    public bool Imports { get; }

    /// The Find filter shows it.
    public bool Shown { get; internal set; } = true;

    /// Where it sits in its column's content (not scrolled), and where that is in the list now.
    internal Rectangle Cell { get; set; }
    public Rectangle Bounds => _column.InList(Cell);
    public int Top => Bounds.Top;
    public int Bottom => Bounds.Bottom;
    public int Left => Bounds.Left;
    public int Right => Bounds.Right;

    /// The column that draws it.
    public ModTileColumn Column => _column;

    public string Name => Mod.Info.Name;

    /// What a screen reader says: "3. Malon swap, working in it, on. 4 files. ⚠ clashes with …".
    public string AccessibleName =>
        $"{_number}. {Name}{(_working ? ", working in it" : "")}{(_on ? ", on" : ", off")}. {_files}" +
        (_subWarn ? ". " + _sub : "") + (_rebuild ? ". Built with an older importer" : "");

    /// The tooltip: the whole name, then what the tile can't fit.
    public string TipText
    {
        get
        {
            var lines = new List<string> { Name, _files };
            if (_subWarn) lines.Add(_sub);
            if (Tip != null) lines.Add(Tip);
            if (_rebuild) lines.Add("⚠ Built with an older importer: click ↻ to rebuild it.");
            else lines.Add(Imports ? "Click ↻ to reimport its models with this version of the app." : "No models were imported or swapped here, so ↻ has nothing to do.");
            lines.Add(_working ? "You're working in it: your saves go into it." : "Double-click to work in it.");
            lines.Add(_on ? "On. Click ⏻ (or press Space) to switch it off." : "Off. Click ⏻ (or press Space) to switch it on.");
            return string.Join("\n", lines.Where(l => l.Length > 0));
        }
    }

    void Changed() => _column.InvalidateTile(this);

    (Font? Font, int Width, string First, string Second) _wrap;

    /// The name on two lines for <paramref name="width"/>: as many words as fit on the first, the rest on the second
    /// (cut with … when it runs over; a word too long for a line is cut too). Worked out once per width and font.
    internal (string First, string Second) NameLines(Font font, int width)
    {
        if (ReferenceEquals(_wrap.Font, font) && _wrap.Width == width) return (_wrap.First, _wrap.Second);
        var (a, b) = WrapTwo(Name, w => TextRenderer.MeasureText(w, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width, width);
        _wrap = (font, width, a, b);
        return (a, b);
    }

    /// Splits <paramref name="text"/> into two lines at a space, the first as full as <paramref name="width"/> allows
    /// (by <paramref name="measure"/>). The second line is whatever is left (the caller cuts it with an ellipsis).
    public static (string First, string Second) WrapTwo(string text, Func<string, int> measure, int width)
    {
        text = text.Trim();
        if (measure(text) <= width) return (text, "");
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int n = 0;
        while (n < words.Length && measure(string.Join(' ', words.Take(n + 1))) <= width) n++;
        if (n == 0) return (text, "");   // the first word alone is too long: one line, cut at its end
        return (string.Join(' ', words.Take(n)), string.Join(' ', words.Skip(n)));
    }
}

/// One column of the library grid ("Your mods" or "Imported"): its tiles drawn as a grid that flows left to right
/// and scrolls up and down (its own scroll bar, so the drag-to-scroll of AutoScroll panels can't take a tile drag).
/// One control per column whatever the number of mods; a paint draws only the tiles in view, from what they hold.
/// What the mouse and keys ask for goes to the <see cref="ModListView"/> that owns it.
public sealed class ModTileColumn : Control
{
    readonly ModListView _owner;
    readonly List<ModTile> _tiles = [];
    readonly List<ModTile> _shown = [];
    readonly System.Windows.Forms.Timer _flashTimer = new() { Interval = 700 };
    ModTile? _flash, _hover, _down;
    TilePart _hoverPart, _downPart;
    Point _downAt;
    bool _dragging, _laying;
    int _scroll, _content, _cols = 1;
    Font? _bold;
    int _numberWidth = -1;
    string? _tipShown;
    AccessibleObject[]? _childObjects;

    public ModTileColumn(ModListView owner, bool imported)
    {
        _owner = owner;
        Imported = imported;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint
                 | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = imported ? "Imported mods, in load order" : "Your mods, in load order";
        _flashTimer.Tick += (_, _) => { _flashTimer.Stop(); var f = _flash; _flash = null; if (f != null) InvalidateTile(f); };
    }

    /// The imported mods' column (else your own mods').
    public bool Imported { get; }

    /// What is said in the column when no tile is shown (an empty group, or nothing matches Find).
    public string EmptyText { get; set; } = "";

    public IReadOnlyList<ModTile> Tiles => _tiles;
    public IReadOnlyList<ModTile> ShownTiles => _shown;

    /// Tiles across a row now (at least one).
    public int Columns => _cols;

    /// The tiles' size now.
    public Size TileSize { get; private set; }

    /// The gap between tiles.
    public int Gap { get; private set; }

    /// How far the column is scrolled, and how far it can be.
    public int ScrollTop => _scroll;
    public int ScrollMax => Math.Max(0, _content - ClientSize.Height);

    // ------------------------------------------------------------------ pure parts (tested)

    /// The grid for a column <paramref name="width"/> wide: as many tiles across as fit at four and a half lines
    /// wide (at least one a row), sharing the width; square up to six lines high, and never shorter than the four
    /// lines and padding a tile needs. The library's column at its usual width takes two across.
    public static (int Cols, int Width, int Height) Grid(int width, int l, int gap, int pad)
    {
        int need = Need(l, pad);
        int min = (int)Math.Round(4.5 * l);
        int cols = Math.Max(1, (width + gap) / (min + gap));
        int w = Math.Max(1, (width - (cols - 1) * gap) / cols);
        int h = Math.Max(need, Math.Min(w, 6 * l));
        return (cols, w, h);
    }

    /// The height a tile needs: the number and ⏻, the name's two lines, the files line, padding and the outline's frame.
    public static int Need(int l, int pad) => 4 * l + 3 * pad + 2 * Inset(l);

    /// The frame kept round a tile for the working mod's outline (two pixels at 100%).
    static int Inset(int l) => Math.Max(3, (int)Math.Round(l * 0.18));

    /// Where a drop at <paramref name="p"/> (content coordinates) lands among <paramref name="cells"/> (shown
    /// tiles in reading order): the index of the tile it goes before, or the count (the end).
    public static int InsertIndex(IReadOnlyList<Rectangle> cells, Point p)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            var c = cells[i];
            if (p.Y < c.Top) return i;                                       // above this row: before its first tile
            if (p.Y < c.Bottom && p.X < c.Left + c.Width / 2) return i;      // in this row, left of this tile's middle
        }
        return cells.Count;
    }

    /// The tile an arrow key moves to from <paramref name="from"/> among <paramref name="cells"/> (both columns,
    /// in one coordinate space): the nearest one that way, a row down before one across. -1 when there is none.
    public static int Neighbour(IReadOnlyList<Rectangle> cells, int from, Keys dir)
    {
        if (cells.Count == 0) return -1;
        if (from < 0 || from >= cells.Count) return 0;
        var c = Centre(cells[from]);
        int best = -1;
        long bestScore = long.MaxValue;
        for (int i = 0; i < cells.Count; i++)
        {
            if (i == from) continue;
            var d = Centre(cells[i]);
            int dx = d.X - c.X, dy = d.Y - c.Y;
            (int along, int across) = dir switch
            {
                Keys.Right => (dx, Math.Abs(dy)),
                Keys.Left => (-dx, Math.Abs(dy)),
                Keys.Down => (dy, Math.Abs(dx)),
                Keys.Up => (-dy, Math.Abs(dx)),
                _ => (0, 0),
            };
            if (along <= 0) continue;
            // across the way counts three times: the next row's tile below, not the next column's
            long score = along + 3L * across;
            if (score < bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    static Point Centre(Rectangle r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);

    // ------------------------------------------------------------------ content

    internal void SetTiles(IEnumerable<ModTile> tiles)
    {
        _tiles.Clear();
        _tiles.AddRange(tiles);
        if (_hover != null && !_tiles.Contains(_hover)) _hover = null;
        if (_down != null && !_tiles.Contains(_down)) { _down = null; _dragging = false; }
        if (_flash != null && !_tiles.Contains(_flash)) _flash = null;
        _childObjects = null;
        Relayout();
    }

    /// Lays the shown tiles out again (after the filter, a resize, a font or DPI change).
    internal void Relayout()
    {
        if (_laying) return;
        _laying = true;
        try
        {
            // twice at most: the scroll bar coming in (or going) changes the width the grid has
            for (int pass = 0; pass < 2; pass++)
            {
                int width = ClientSize.Width;
                Place();
                UpdateScrollBar();
                if (ClientSize.Width == width) break;
            }
        }
        finally { _laying = false; }
        Invalidate();
    }

    void Place()
    {
        _shown.Clear();
        _shown.AddRange(_tiles.Where(t => t.Shown));
        _childObjects = null;
        int l = Metrics.L(this);
        Gap = Math.Max(Metrics.Px(this, 4), Metrics.S(this) / 2);
        int pad = Pad;
        var (cols, w, h) = Grid(Math.Max(1, ClientSize.Width), l, Gap, pad);
        _cols = cols;
        TileSize = new Size(w, h);
        for (int i = 0; i < _shown.Count; i++)
            _shown[i].Cell = new Rectangle(i % cols * (w + Gap), i / cols * (h + Gap), w, h);
        int rows = (_shown.Count + cols - 1) / cols;
        _content = rows == 0 ? 0 : rows * (h + Gap) - Gap;
        _scroll = Math.Clamp(_scroll, 0, ScrollMax);
    }

    int Pad => Math.Max(Metrics.Px(this, 4), Metrics.S(this) / 2);

    /// A content rectangle where it is in the list's client area now.
    internal Rectangle InList(Rectangle cell) => new(Left + cell.X, Top + cell.Y - _scroll, cell.Width, cell.Height);

    /// A point of this control's client area in content coordinates (scroll added).
    internal Point ToContent(Point client) => new(client.X, client.Y + _scroll);

    /// Where a tile's part is in this control's client area (for clicks and tests).
    internal Point PointOf(ModTile tile, TilePart part)
    {
        var p = Parts(Scrolled(tile.Cell), tile.SubWarn);
        var r = part switch { TilePart.Power => p.Power, TilePart.Clash => p.Clash, TilePart.Rebuild => p.Rebuild, _ => p.Name };
        return new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
    }

    Rectangle Scrolled(Rectangle cell) { cell.Offset(0, -_scroll); return cell; }

    internal void InvalidateTile(ModTile t)
    {
        if (!_shown.Contains(t)) return;
        var r = Scrolled(t.Cell);
        r.Inflate(Gap, Gap);
        Invalidate(r);
    }

    /// Shows <paramref name="t"/>: scrolls just enough.
    internal void ScrollIntoView(ModTile t)
    {
        if (!_shown.Contains(t)) return;
        var c = t.Cell;
        if (c.Top < _scroll) ScrollTo(c.Top);
        else if (c.Bottom > _scroll + ClientSize.Height) ScrollTo(c.Bottom - ClientSize.Height);
    }

    public void ScrollTo(int y)
    {
        y = Math.Clamp(y, 0, ScrollMax);
        if (y == _scroll) return;
        _scroll = y;
        UpdateScrollBar();
        Invalidate();
    }

    /// A short gold flash on a tile that just landed.
    internal void Flash(ModTile t)
    {
        var was = _flash;
        _flash = t;
        if (was != null && was != t) InvalidateTile(was);
        InvalidateTile(t);
        _flashTimer.Stop();
        _flashTimer.Start();
    }

    // ------------------------------------------------------------------ the drop marker

    int _dropIndex = -1;

    /// Where a drag in this column would land (a gold bar before that tile, or after the last); -1: none.
    internal int DropIndex
    {
        get => _dropIndex;
        set { if (_dropIndex == value) return; _dropIndex = value; Invalidate(); }
    }

    Rectangle DropBar()
    {
        if (_dropIndex < 0 || _shown.Count == 0) return Rectangle.Empty;
        int w = Metrics.Px(this, 3);
        var cell = _dropIndex < _shown.Count ? _shown[_dropIndex].Cell : _shown[^1].Cell;
        int x = _dropIndex < _shown.Count ? cell.Left - Gap / 2 - w / 2 : cell.Right + Gap / 2 - w / 2;
        x = Math.Clamp(x, 0, Math.Max(0, ClientSize.Width - w));
        return new Rectangle(x, cell.Top - _scroll, w, cell.Height);
    }

    // ------------------------------------------------------------------ painting

    /// The fill of a tile that is on: the theme's accent. Light and Hyrule: Accent (the teal blue of the old
    /// switches); Dark: Warn, the only gold that palette has. No colour is added to any scheme.
    public static Color OnFill => Theme.Current == Theme.Mode.Dark ? Theme.Warn : Theme.Accent;

    /// Text on a tile that is on.
    public static Color OnInk => Theme.OnAccent;

    internal readonly record struct TileParts(Rectangle Body, Rectangle Number, Rectangle Clash, Rectangle Rebuild, Rectangle Power, Rectangle Name, Rectangle Files);

    /// Where everything on a tile goes, from its cell alone (no measuring of its text): the number at the top
    /// left, ⏻ at the top right with ⚠ and ↻ just before it (<paramref name="clash"/>: ⚠ is shown, so ↻ goes
    /// before it), the name's two lines, and the files line at the bottom.
    internal TileParts Parts(Rectangle cell, bool clash = true)
    {
        int l = Metrics.L(this), pad = Pad, inset = Inset(l), gap = Math.Max(1, pad / 2);
        var body = Rectangle.Inflate(cell, -inset, -inset);
        int top = body.Top + pad;
        var power = new Rectangle(body.Right - pad - l, top, l, l);
        var warn = new Rectangle(power.Left - gap - l, top, l, l);
        var rebuild = clash ? new Rectangle(warn.Left - gap - l, top, l, l) : warn;
        int numLeft = body.Left + pad;
        var number = new Rectangle(numLeft, top, Math.Max(0, Math.Min(NumberWidth(), power.Left - gap - numLeft)), l);
        // the files line sits at the bottom; the name takes up to two lines between
        var files = new Rectangle(body.Left + pad, body.Bottom - pad - l, Math.Max(1, body.Width - 2 * pad), l);
        int nameTop = top + l + pad / 2;
        var name = new Rectangle(body.Left + pad, nameTop, Math.Max(1, body.Width - 2 * pad), Math.Max(l, Math.Min(2 * l, files.Top - nameTop)));
        return new TileParts(body, number, warn, rebuild, power, name, files);
    }

    int NumberWidth()
    {
        if (_numberWidth < 0) _numberWidth = TextRenderer.MeasureText("999", Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        return _numberWidth;
    }

    /// What the working mod's corner says.
    internal const string WorkingMark = "✓ Working";

    Font Bold => _bold ??= new Font(Font, FontStyle.Bold);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var back = new SolidBrush(BackColor)) g.FillRectangle(back, ClientRectangle);
        if (_shown.Count == 0)
        {
            if (EmptyText.Length > 0)
            {
                int s = Metrics.S(this);
                TextRenderer.DrawText(g, EmptyText, Font, new Rectangle(s / 2, s / 2, Math.Max(1, ClientSize.Width - s), Math.Max(1, ClientSize.Height - s)), Theme.Muted,
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
            }
            return;
        }
        // only the rows in view (a library of hundreds of mods draws a screenful)
        int h = TileSize.Height + Gap;
        int first = Math.Max(0, (_scroll + e.ClipRectangle.Top) / Math.Max(1, h)) * _cols;
        int last = Math.Min(_shown.Count - 1, ((_scroll + e.ClipRectangle.Bottom) / Math.Max(1, h) + 1) * _cols - 1);
        for (int i = first; i <= last; i++)
        {
            var r = Scrolled(_shown[i].Cell);
            if (r.IntersectsWith(e.ClipRectangle)) DrawTile(g, _shown[i], r);
        }
        if (DropBar() is { IsEmpty: false } bar) using (var gold = new SolidBrush(Theme.GoldSolid)) g.FillRectangle(gold, bar);
    }

    void DrawTile(Graphics g, ModTile t, Rectangle cell)
    {
        var p = Parts(cell, t.SubWarn);
        bool on = t.On, hot = t == _hover;
        var fill = on ? OnFill : t.Selected ? Theme.SurfaceAlt : Theme.Surface;
        if (hot) fill = Theme.Mix(fill, Theme.Text, on ? .12f : .06f);
        if (_flash == t) fill = Theme.Mix(fill, Theme.GoldSolid, .35f);
        var ink = on ? OnInk : Theme.Text;
        var muted = on ? Theme.Mix(OnInk, fill, .28f) : Theme.Muted;
        using (var b = new SolidBrush(fill)) g.FillRectangle(b, p.Body);
        int px = Metrics.Px(this, 1);
        if (!on) using (var frame = new Pen(t.Selected ? Theme.Muted : Theme.Border, px)) g.DrawRectangle(frame, p.Body.X, p.Body.Y, p.Body.Width - 1, p.Body.Height - 1);
        // the working mod: a gold frame round the tile, in the gap the tile keeps for it
        if (t.Working)
        {
            int w = Metrics.Px(this, 3);
            var ring = Rectangle.Inflate(cell, -w / 2, -w / 2);
            using var pen = new Pen(Theme.GoldSolid, w) { Alignment = PenAlignment.Center };
            g.DrawRectangle(pen, ring.X, ring.Y, ring.Width - 1, ring.Height - 1);
        }
        // the keyboard's place, while the list has the focus
        if (t.Selected && Focused)
        {
            using var dash = new Pen(ink, px) { DashStyle = DashStyle.Dot };
            var f = Rectangle.Inflate(p.Body, -2 * px, -2 * px);
            g.DrawRectangle(dash, f.X, f.Y, f.Width - 1, f.Height - 1);
        }

        const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        // the number gives way to ⚠ and ↻ (they are what needs seeing)
        int badgesLeft = p.Rebuild.Left;
        var number = p.Number with { Width = Math.Max(0, Math.Min(p.Number.Width, badgesLeft - Math.Max(1, Pad / 2) - p.Number.Left)) };
        TextRenderer.DrawText(g, t.Number.ToString(), Font, number, muted, one);
        if (t.SubWarn) Badge(g, p.Clash, "⚠");
        if (t.Rebuild) Badge(g, p.Rebuild, "↻");
        else
        {
            // a quiet box, so it reads as a button; bare and faint when there is nothing to make again
            var mark = !t.Imports ? Theme.Mix(fill, muted, .4f) : hot && _hoverPart == TilePart.Rebuild ? ink : muted;
            if (t.Imports) using (var box = new Pen(hot && _hoverPart == TilePart.Rebuild ? ink : Theme.Mix(fill, muted, .6f), px)) g.DrawRectangle(box, p.Rebuild.X, p.Rebuild.Y, p.Rebuild.Width - 1, p.Rebuild.Height - 1);
            TextRenderer.DrawText(g, "↻", Font, p.Rebuild, mark, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }
        DrawPower(g, p.Power, on, fill, ink, muted, hot && _hoverPart == TilePart.Power);
        var (first, second) = t.NameLines(Bold, p.Name.Width);
        int l = Metrics.L(this);
        TextRenderer.DrawText(g, first, Bold, p.Name with { Height = l }, ink, one);
        if (second.Length > 0 && p.Name.Height >= 2 * l) TextRenderer.DrawText(g, second, Bold, new Rectangle(p.Name.X, p.Name.Y + l, p.Name.Width, l), ink, one);
        var files = p.Files;
        if (t.Working)
        {
            // "✓ Working" in the bottom right corner, against the frame
            // (only its tick on a tile too narrow for the words, which used to read "✓ …")
            string words = WorkingMark;
            int tagW = TextRenderer.MeasureText(g, words, Bold, new Size(int.MaxValue, l), one & ~TextFormatFlags.EndEllipsis).Width + Pad;
            if (tagW > p.Body.Width) { words = WorkingMark[..1]; tagW = TextRenderer.MeasureText(g, words, Bold, new Size(int.MaxValue, l), one & ~TextFormatFlags.EndEllipsis).Width + Pad; }
            var tag = Rectangle.FromLTRB(Math.Max(p.Body.Left, p.Body.Right - tagW), p.Files.Top, p.Body.Right, p.Body.Bottom);
            using (var b = new SolidBrush(Theme.GoldSolid)) g.FillRectangle(b, tag);
            TextRenderer.DrawText(g, words, Bold, tag, OnInk, one | TextFormatFlags.HorizontalCenter);
            files.Width = Math.Max(0, tag.Left - Pad / 2 - files.Left);
        }
        TextRenderer.DrawText(g, t.Files, Font, files, muted, one);
    }

    /// A small chip (⚠ a clash, ↻ an older build): Surface with the warning colour, readable on any tile.
    void Badge(Graphics g, Rectangle r, string glyph)
    {
        using (var b = new SolidBrush(Theme.Surface)) g.FillRectangle(b, r);
        using (var pen = new Pen(Theme.Warn, Metrics.Px(this, 1))) g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
        TextRenderer.DrawText(g, glyph, Font, r, Theme.Warn, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    /// The on/off control in the tile's corner: a power mark in a ring; filled when on.
    void DrawPower(Graphics g, Rectangle r, bool on, Color fill, Color ink, Color muted, bool hot)
    {
        var was = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float px = Metrics.Px(this, 1);
        var c = new RectangleF(r.X + px, r.Y + px, r.Width - 2 * px - 1, r.Height - 2 * px - 1);
        var markInk = on ? fill : hot ? ink : muted;
        if (on) using (var b = new SolidBrush(ink)) g.FillEllipse(b, c);
        else
        {
            if (hot) using (var b = new SolidBrush(Theme.Mix(fill, Theme.Text, .12f))) g.FillEllipse(b, c);
            using var ring = new Pen(hot ? ink : muted, px * (hot ? 2 : 1.4f));
            g.DrawEllipse(ring, c);
        }
        float cx = c.X + c.Width / 2, cy = c.Y + c.Height / 2, rad = c.Width * 0.27f;
        using (var pen = new Pen(markInk, Math.Max(1.4f, px * 1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawArc(pen, cx - rad, cy - rad, 2 * rad, 2 * rad, -50, 280);
            g.DrawLine(pen, cx, cy - rad * 1.25f, cx, cy - rad * 0.15f);
        }
        g.SmoothingMode = was;
    }

    // ------------------------------------------------------------------ hit testing

    public enum TilePart { None, Body, Power, Clash, Rebuild }

    /// The tile and the part of it at <paramref name="client"/> (this control's client coordinates).
    internal (ModTile? Tile, TilePart Part) HitTest(Point client)
    {
        var p = ToContent(client);
        foreach (var t in _shown)
        {
            if (!t.Cell.Contains(p)) continue;
            var parts = Parts(t.Cell, t.SubWarn);
            int slack = Math.Max(1, Pad / 2);
            if (t.SubWarn && parts.Clash.Contains(p)) return (t, TilePart.Clash);
            if (parts.Rebuild.Contains(p)) return (t, TilePart.Rebuild);
            // ⏻ takes a little more than its ring (it is small), but never a badge's place
            var power = Rectangle.Inflate(parts.Power, slack, slack);
            if (power.Contains(p)) return (t, TilePart.Power);
            return (t, TilePart.Body);
        }
        return (null, TilePart.None);
    }

    // ------------------------------------------------------------------ mouse

    string? _clicked;   // the tile pressed last (its mod's name)
    bool _double;       // the press under way is a double-click's second

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (CanFocus) Focus();
        var (t, part) = HitTest(e.Location);
        // the second press of a double-click belongs to the tile of the first: picking it opens the details beside the
        // library, which narrows it, so another tile may lie under the pointer now
        _double = e.Clicks > 1 && e.Button == MouseButtons.Left && _downPart == TilePart.Body && _clicked != null;
        if (_double && _tiles.FirstOrDefault(x => x.Mod.Name == _clicked) is { } first) (t, part) = (first, TilePart.Body);
        _clicked = e.Button == MouseButtons.Left && part == TilePart.Body ? t?.Mod.Name : null;
        _down = t; _downPart = part; _downAt = e.Location; _dragging = false;
        if (t != null) _owner.SelectFromColumn(t);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_down != null && (e.Button & MouseButtons.Left) != 0 && _downPart == TilePart.Body)
        {
            if (!_dragging && (Math.Abs(e.X - _downAt.X) >= Metrics.S(this) || Math.Abs(e.Y - _downAt.Y) >= Metrics.S(this)))
            {
                _dragging = true;
                _owner.BeginDrag(_down);
            }
            if (_dragging) { _owner.DragMove(this, e.Location); return; }
        }
        var (t, part) = HitTest(e.Location);
        SetHover(t, part);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var down = _down; var downPart = _downPart;
        _down = null;
        if (_dragging) { _dragging = false; _owner.EndDrag(this, e.Location); return; }
        // let go off the column: nothing. Not a hit test again: picking a tile opens the details beside the library,
        // which narrows it, so the tiles may have moved under the pointer since the button went down
        // (and the list may have been filled again meanwhile: the same mod's new tile)
        if (down == null || !ClientRectangle.Contains(e.Location)) return;
        if ((_tiles.Contains(down) ? down : _tiles.FirstOrDefault(x => x.Mod.Name == down.Mod.Name)) is not { } t) return;
        var part = downPart;
        if (e.Button == MouseButtons.Right) { _owner.MenuFromColumn(t, this, e.Location); return; }
        if (e.Button != MouseButtons.Left) return;
        switch (part)
        {
            case TilePart.Power: _owner.SwitchFromColumn(t); break;
            case TilePart.Clash: _owner.ClashFromColumn(t); break;
            case TilePart.Rebuild: _owner.RebuildFromColumn(t); break;
            default: if (_double) _owner.DoubleClickFromColumn(t); else _owner.ClickFromColumn(t); break;
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_dragging) SetHover(null, TilePart.None);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int lines = SystemInformation.MouseWheelScrollLines <= 0 ? 3 : SystemInformation.MouseWheelScrollLines;
        ScrollTo(_scroll - e.Delta * lines * Metrics.L(this) / 120);
        if (e is HandledMouseEventArgs h) h.Handled = true;
    }

    void SetHover(ModTile? t, TilePart part)
    {
        if (t == _hover && part == _hoverPart) return;
        var was = _hover;
        _hover = t; _hoverPart = part;
        if (was != null) InvalidateTile(was);
        if (t != null) InvalidateTile(t);
        Cursor = t == null ? Cursors.Default : Cursors.Hand;
        string? tip = t?.TipText;
        if (tip != _tipShown) { _tipShown = tip; Ui.Tip(this, tip); }
    }

    /// The tooltip now (the hovered tile's).
    internal string? TipShown => _tipShown;

    // ------------------------------------------------------------------ keys

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Space or Keys.Enter or Keys.Delete or Keys.F2 or Keys.Home or Keys.End
        || base.IsInputKey(keyData);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        (Focused && _owner.HandleKey(keyData)) || base.ProcessCmdKey(ref msg, keyData);

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); if (_shown.FirstOrDefault(t => t.Selected) is { } s) InvalidateTile(s); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); if (_shown.FirstOrDefault(t => t.Selected) is { } s) InvalidateTile(s); }

    // ------------------------------------------------------------------ size, font, theme

    protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }
    protected override void OnFontChanged(EventArgs e) { _bold?.Dispose(); _bold = null; _numberWidth = -1; base.OnFontChanged(e); Relayout(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); _numberWidth = -1; Relayout(); }
    protected override void OnBackColorChanged(EventArgs e) { base.OnBackColorChanged(e); ThemeScrollBar(); }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ThemeScrollBar();
        UpdateScrollBar();
    }

    // ------------------------------------------------------------------ the scroll bar (the window's own)

    const int WS_VSCROLL = 0x00200000, WM_VSCROLL = 0x0115, SB_VERT = 1;
    const uint SIF_RANGE = 0x1, SIF_PAGE = 0x2, SIF_POS = 0x4, SIF_TRACKPOS = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    struct ScrollInfo { public uint cbSize, fMask; public int nMin, nMax; public uint nPage; public int nPos, nTrackPos; }

    [DllImport("user32.dll")] static extern int SetScrollInfo(IntPtr hwnd, int bar, ref ScrollInfo si, bool redraw);
    [DllImport("user32.dll")] static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref ScrollInfo si);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string? app, string? idList);

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.Style |= WS_VSCROLL; return cp; }
    }

    bool? _darkBar;

    void ThemeScrollBar()
    {
        if (!IsHandleCreated || _darkBar == Theme.Dark) return;
        _darkBar = Theme.Dark;
        try { SetWindowTheme(Handle, Theme.Dark ? "DarkMode_Explorer" : null, null); } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
    }

    void UpdateScrollBar()
    {
        if (!IsHandleCreated) return;
        var si = new ScrollInfo
        {
            cbSize = (uint)Marshal.SizeOf<ScrollInfo>(), fMask = SIF_RANGE | SIF_PAGE | SIF_POS,
            nMin = 0, nMax = Math.Max(0, _content - 1), nPage = (uint)Math.Max(0, ClientSize.Height), nPos = _scroll,
        };
        SetScrollInfo(Handle, SB_VERT, ref si, true);   // shows the bar when the tiles don't fit, hides it when they do
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_VSCROLL)
        {
            int l = Metrics.L(this);
            int code = (int)((long)m.WParam & 0xFFFF);
            int y = _scroll;
            switch (code)
            {
                case 0: y -= l; break;                                  // line up
                case 1: y += l; break;                                  // line down
                case 2: y -= ClientSize.Height; break;                  // page up
                case 3: y += ClientSize.Height; break;                  // page down
                case 4: case 5:                                         // the thumb
                    var si = new ScrollInfo { cbSize = (uint)Marshal.SizeOf<ScrollInfo>(), fMask = SIF_TRACKPOS };
                    if (GetScrollInfo(Handle, SB_VERT, ref si)) y = si.nTrackPos;
                    break;
                case 6: y = 0; break;
                case 7: y = ScrollMax; break;
            }
            ScrollTo(y);
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    // ------------------------------------------------------------------ accessibility: each tile a list item

    protected override AccessibleObject CreateAccessibilityInstance() => new ColumnAccessible(this);

    internal AccessibleObject TileObject(int i)
    {
        _childObjects ??= new AccessibleObject[_shown.Count];
        if (_childObjects.Length != _shown.Count) _childObjects = new AccessibleObject[_shown.Count];
        return _childObjects[i] ??= new TileAccessible(this, _shown[i]);
    }

    /// Tells screen readers the selected tile moved here.
    internal void AnnounceSelected(ModTile t)
    {
        int i = _shown.IndexOf(t);
        if (i < 0 || !IsHandleCreated) return;
        AccessibilityNotifyClients(AccessibleEvents.Selection, i);
        if (Focused) AccessibilityNotifyClients(AccessibleEvents.Focus, i);
    }

    sealed class ColumnAccessible(ModTileColumn column) : ControlAccessibleObject(column)
    {
        public override AccessibleRole Role => AccessibleRole.List;
        public override int GetChildCount() => column._shown.Count;
        public override AccessibleObject? GetChild(int index) => index >= 0 && index < column._shown.Count ? column.TileObject(index) : null;
        public override AccessibleObject? GetSelected() => column._shown.FindIndex(t => t.Selected) is int i and >= 0 ? column.TileObject(i) : null;
        public override AccessibleObject? GetFocused() => column.Focused ? GetSelected() : null;
    }

    sealed class TileAccessible(ModTileColumn column, ModTile tile) : AccessibleObject
    {
        public override string? Name { get => tile.AccessibleName; set { } }
        public override AccessibleRole Role => AccessibleRole.ListItem;
        public override AccessibleObject? Parent => column.AccessibilityObject;
        public override string? DefaultAction => tile.On ? "Switch off" : "Switch on";
        public override string? Description => tile.Working ? "The mod you're working in" : "Double-click to work in this mod; Space switches it on or off";
        public override AccessibleStates State
        {
            get
            {
                var s = AccessibleStates.Selectable | AccessibleStates.Focusable;
                if (tile.Selected) s |= AccessibleStates.Selected;
                if (tile.Selected && column.Focused) s |= AccessibleStates.Focused;
                if (tile.On) s |= AccessibleStates.Checked;
                if (!column.InList(tile.Cell).IntersectsWith(column.Parent?.ClientRectangle ?? Rectangle.Empty)) s |= AccessibleStates.Offscreen;
                return s;
            }
        }
        public override Rectangle Bounds => column.IsHandleCreated ? column.RectangleToScreen(new Rectangle(tile.Cell.X, tile.Cell.Y - column._scroll, tile.Cell.Width, tile.Cell.Height)) : Rectangle.Empty;
        public override void DoDefaultAction() => column._owner.SwitchFromColumn(tile);
        public override void Select(AccessibleSelection flags) { if ((flags & (AccessibleSelection.TakeSelection | AccessibleSelection.TakeFocus)) != 0) column._owner.SelectFromColumn(tile); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _bold?.Dispose(); _flashTimer.Dispose(); }
        base.Dispose(disposing);
    }
}
