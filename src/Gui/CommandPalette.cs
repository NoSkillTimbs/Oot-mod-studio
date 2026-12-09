using System.Diagnostics;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

// Review 3, card 7 (menu research pattern 1, after VS Code's Command Palette / Quick Open): the header's search is
// one search-and-command box. Every page feeds it what it has, as a source: the sections and sub-tabs, characters,
// items, sounds, mods, NPCs, and actions (Install, Swap model, Auto-fit, Settings switches, the game). Each row says
// where it goes and shows its key. Prefixes narrow it: ">" commands and settings, "@" characters, items and NPCs,
// "#" mods, "?" lists the prefixes.
// Fast by design: every name and keyword is lower-cased once, when its source is read, and a keystroke filters the
// built index on the UI thread (a test holds it under 5 ms for 10,000 rows).
// Sources that stay current (retest 2026-11-25, PAL-B1 and PAL-B2; architecture candidate 8): the palette only reads.
//  * the tiny sources (sections, commands, settings, mods) are read again on every open (PaletteIndex.Open), so a
//    mod switched on or a setting changed elsewhere is never stale;
//  * the big ones (characters, items, sounds) are published by their owner when they change, built off the UI
//    thread (PaletteIndex.PublishAsync): an open never waits for them, and an open list fills in when they land;
//  * the others are read on the next open after their owner says they changed (Invalidate, from any thread).
// OWNER: review 3 shell and nav.

/// One row of the palette: a place, an object or an action.
/// <param name="Kind">what it is: Section, Command, Setting, Character, Item, NPC, Mod, Sound</param>
/// <param name="Where">where it lives ("Characters", "Settings › Appearance"), shown muted after the name</param>
/// <param name="Shortcut">its key, shown at the row's right end ("Ctrl+I")</param>
public sealed record PaletteItem(string Name, string Kind, string? Where, string[] Words, Action Go, string? Shortcut = null);

/// The palette's index: the sources and the query. Query, Build and Open run on the UI thread; Invalidate, Publish
/// and PublishAsync may be called from any thread.
public sealed class PaletteIndex
{
    readonly struct Row
    {
        public readonly PaletteItem Item;
        public readonly string Name;
        public readonly string[] Words;
        public readonly int Order;
        public readonly int KindRank;

        public Row(PaletteItem item)
        {
            Item = item;
            Name = item.Name.ToLowerInvariant();
            Words = item.Words.Select(w => w.ToLowerInvariant()).ToArray();
            Order = 0;
            KindRank = RankOf(item.Kind);
        }

        Row(in Row r, int order) { Item = r.Item; Name = r.Name; Words = r.Words; KindRank = r.KindRank; Order = order; }

        /// The same row at its place in the whole index (nothing is lower-cased again).
        public Row At(int order) => new(this, order);
    }

    sealed class Source(string kind, Func<IEnumerable<PaletteItem>>? items, bool everyOpen)
    {
        public readonly string Kind = kind;
        /// Null: a published source (its owner hands the rows over; the palette never asks for them).
        public readonly Func<IEnumerable<PaletteItem>>? Items = items;
        public readonly bool EveryOpen = everyOpen;
        public Row[]? Built;
        /// Counts Invalidate and Publish: a read or an off-thread build that was overtaken is not kept.
        public int Version;
    }

    readonly object _gate = new();
    readonly List<Source> _sources = [];
    Row[] _rows = [];
    bool _stale = true;

    /// Runs an action on the UI thread (the window's; null: where the caller is). An off-thread build hands its
    /// rows over through it, so the window hears of them (<see cref="Published"/>) on its own thread.
    public Action<Action>? Post { get; set; }

    /// Called on every open, before the sources are read: the window checks what its pages hold now.
    public Action? BeforeOpen { get; set; }

    /// A published source's rows arrived (its kind). Raised where the rows were handed over: the UI thread when
    /// <see cref="Post"/> is set.
    public event Action<string>? Published;

    Source? Find(string kind) => _sources.FirstOrDefault(s => s.Kind == kind);

    /// Adds (or replaces, by kind) a source: what one page offers. Read the next time the palette opens, and again
    /// only after it is invalidated. <paramref name="everyOpen"/>: read again on every open (a tiny source whose
    /// rows say a state: a mod on or off, a switch's "turn on").
    public void AddSource(string kind, Func<IEnumerable<PaletteItem>> items, bool everyOpen = false)
    {
        lock (_gate)
        {
            _sources.RemoveAll(s => s.Kind == kind);
            _sources.Add(new Source(kind, items, everyOpen));
            _stale = true;
        }
    }

    /// Adds (or replaces) a source its owner publishes (<see cref="Publish"/>, <see cref="PublishAsync"/>): empty
    /// until then, and never read on an open.
    public void AddPublished(string kind)
    {
        lock (_gate)
        {
            _sources.RemoveAll(s => s.Kind == kind);
            _sources.Add(new Source(kind, null, false));
            _stale = true;
        }
    }

    /// A source's items changed (the schedules were read): read again on the next open. Null: every source. From
    /// any thread. A published source keeps what it has until its owner publishes again.
    public void Invalidate(string? kind = null)
    {
        lock (_gate)
        {
            foreach (var s in _sources)
                if ((kind == null || s.Kind == kind) && s.Items != null) { s.Built = null; s.Version++; }
            _stale = true;
        }
    }

    /// Hands over a published source's rows (from any thread; the names are lower-cased here, on the caller's
    /// thread). A kind nobody added is added.
    public void Publish(string kind, IEnumerable<PaletteItem> items)
    {
        var rows = items.Select(i => new Row(i)).ToArray();
        lock (_gate)
        {
            var s = Find(kind);
            if (s == null) _sources.Add(s = new Source(kind, null, false));
            s.Built = rows;
            s.Version++;
            _stale = true;
        }
        Published?.Invoke(kind);
    }

    /// Builds a published source's rows on a pool thread (<paramref name="read"/> runs there: it must only touch
    /// what its owner captured for it) and hands them over through <see cref="Post"/>. A later call for the same
    /// kind wins. A read that throws leaves the rows as they were.
    public Task PublishAsync(string kind, Func<IEnumerable<PaletteItem>> read)
    {
        int asked;
        Source s;
        lock (_gate)
        {
            if (Find(kind) is { } found) s = found; else _sources.Add(s = new Source(kind, null, false));
            asked = ++s.Version;
        }
        return Task.Run(() =>
        {
            Row[] rows;
            try { rows = read().Select(i => new Row(i)).ToArray(); }
            catch (Exception e) when (e is not OutOfMemoryException) { Debug.WriteLine($"Palette source {kind}: {e.Message}"); return; }
            void Hand()
            {
                lock (_gate)
                {
                    if (s.Version != asked) return;   // published again meanwhile
                    s.Built = rows;
                    _stale = true;
                }
                Published?.Invoke(kind);
            }
            if (Post is { } post) post(Hand); else Hand();
        });
    }

    /// The sources' kinds, in the order added.
    public IReadOnlyList<string> Kinds { get { lock (_gate) return _sources.Select(s => s.Kind).ToList(); } }

    /// The palette opens: the window is asked what changed (<see cref="BeforeOpen"/>), the every-open sources are
    /// read again, and the index is built.
    public void Open()
    {
        BeforeOpen?.Invoke();
        lock (_gate)
        {
            foreach (var s in _sources) if (s.EveryOpen) { s.Built = null; s.Version++; }
            _stale = true;
        }
        Build();
    }

    /// Reads the sources that aren't built (each once until it is invalidated) and puts the index together. A
    /// source that throws is left out this time; a published source that hasn't arrived yet is empty. No source
    /// is read under the lock, and each source's rows are taken once, so a write on another thread meanwhile
    /// (Invalidate, Publish) can't pull them away (PAL-B2): it only makes the next Build read again.
    public void Build()
    {
        List<Source> sources;
        lock (_gate)
        {
            if (!_stale) return;
            _stale = false;
            sources = [.. _sources];
        }
        int order = 0;
        var all = new List<Row>();
        foreach (var s in sources)
        {
            Row[]? built;
            int version;
            lock (_gate) { built = s.Built; version = s.Version; }
            if (built == null)
            {
                if (s.Items == null) built = [];
                else
                {
                    try { built = s.Items().Select(i => new Row(i)).ToArray(); }
                    catch (Exception e) when (e is not OutOfMemoryException) { Debug.WriteLine($"Palette source {s.Kind}: {e.Message}"); built = []; }
                    lock (_gate) { if (s.Version == version) s.Built = built; else _stale = true; }
                }
            }
            foreach (ref readonly var r in built.AsSpan()) all.Add(r.At(order++));
        }
        _rows = [.. all];
    }

    /// The rows built (tests).
    public int Count { get { Build(); return _rows.Length; } }

    /// The prefixes and what they keep.
    public static readonly (string Prefix, string What)[] Prefixes =
    [
        (">", "commands and settings"),
        ("@", "characters, items and NPCs"),
        ("#", "mods"),
        ("?", "these prefixes"),
    ];

    static int RankOf(string kind) => kind switch
    {
        "Section" => 0, "Command" => 1, "Setting" => 2, "Character" => 3, "Item" => 4, "NPC" => 5, "Mod" => 6, "Sound" => 7, _ => 8,
    };

    static bool InScope(char prefix, string kind) => prefix switch
    {
        '>' => kind is "Command" or "Setting" or "Section",
        '@' => kind is "Character" or "Item" or "NPC",
        '#' => kind == "Mod",
        _ => true,
    };

    /// The best <paramref name="max"/> rows for what was typed. Empty: the sections and commands, in their fixed
    /// order (never sorted by use: the menu research's "avoid" list). Runs on the UI thread on every keystroke.
    public IReadOnlyList<PaletteItem> Query(string text, int max = 12)
    {
        Build();
        string t = text.TrimStart();
        char prefix = t.Length > 0 && t[0] is '>' or '@' or '#' or '?' ? t[0] : '\0';
        if (prefix == '?')
            return Prefixes.Select(p => new PaletteItem($"{p.Prefix}  {p.What}", "Help", null, [], () => { })).ToList();
        string q = (prefix != '\0' ? t[1..] : t).Trim().ToLowerInvariant();
        if (q.Length == 0)
        {
            var first = new List<PaletteItem>(max);
            foreach (var r in _rows)
            {
                if (prefix == '\0' ? r.KindRank > 1 : !InScope(prefix, r.Item.Kind)) continue;
                first.Add(r.Item);
                if (first.Count == max) break;
            }
            return first;
        }
        // the best max by (score, kind, length, order): a small sorted list, no full sort
        var best = new List<(int Score, int Kind, int Len, int Order, PaletteItem Item)>(max + 1);
        foreach (ref readonly var r in _rows.AsSpan())
        {
            if (prefix != '\0' && !InScope(prefix, r.Item.Kind)) continue;
            int score = Score(r, q);
            if (score < 0) continue;
            var key = (score, r.KindRank, r.Name.Length, r.Order, r.Item);
            if (best.Count == max && Compare(key, best[^1]) >= 0) continue;
            int at = best.Count;
            while (at > 0 && Compare(key, best[at - 1]) < 0) at--;
            best.Insert(at, key);
            if (best.Count > max) best.RemoveAt(best.Count - 1);
        }
        return best.Select(b => b.Item).ToList();

        static int Compare((int, int, int, int, PaletteItem) a, (int, int, int, int, PaletteItem) b)
        {
            int c = a.Item1.CompareTo(b.Item1); if (c != 0) return c;
            c = a.Item2.CompareTo(b.Item2); if (c != 0) return c;
            c = a.Item3.CompareTo(b.Item3); if (c != 0) return c;
            return a.Item4.CompareTo(b.Item4);
        }
    }

    /// 0 the name is it, 1 the name starts with it, 2 a word of the name starts with it, 3 the name has it, 4 a
    /// keyword starts with it, 5 a keyword has it, 6 the letters in order (initials: "sm" finds "Swap model");
    /// -1 no match.
    static int Score(in Row r, string q)
    {
        string n = r.Name;
        if (n.Length == q.Length && n == q) return 0;
        if (n.StartsWith(q, StringComparison.Ordinal)) return 1;
        int at = n.IndexOf(q, StringComparison.Ordinal);
        if (at > 0) return n[at - 1] is ' ' or '-' or '_' or '(' or '›' ? 2 : 3;
        foreach (var w in r.Words) if (w.StartsWith(q, StringComparison.Ordinal)) return 4;
        foreach (var w in r.Words) if (w.Contains(q, StringComparison.Ordinal)) return 5;
        if (q.Length >= 2 && Initials(n, q)) return 6;
        return -1;
    }

    /// The letters of <paramref name="q"/> start words of <paramref name="n"/>, in order ("sm": "swap model").
    static bool Initials(string n, string q)
    {
        int j = 0;
        for (int i = 0; i < n.Length && j < q.Length; i++)
            if ((i == 0 || n[i - 1] == ' ') && n[i] == q[j]) j++;
        return j == q.Length;
    }
}

/// The palette's result rows, under the search box, over the window's content (a child of the window, so it is part
/// of the window: no popup takes the focus from the box, and screenshots see it). The box keeps the keyboard; the
/// list follows ↑ ↓ Page Up/Down, and Enter or a click runs the row.
public sealed class PaletteList : Control
{
    IReadOnlyList<PaletteItem> _items = [];
    int _selected, _hover = -1, _top;

    public event Action<PaletteItem>? Picked;

    public PaletteList()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        SetStyle(ControlStyles.Selectable, false);   // the box keeps the focus
        TabStop = false;
        Visible = false;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "Search results";
    }

    public IReadOnlyList<PaletteItem> Items => _items;
    public int Selected => _selected;
    public PaletteItem? SelectedItem => _selected >= 0 && _selected < _items.Count ? _items[_selected] : null;

    /// The rows shown at once.
    public const int Rows = 12;

    int RowHeight => (int)Math.Round(1.9 * Metrics.L(this));

    public void SetItems(IReadOnlyList<PaletteItem> items)
    {
        _items = items;
        _selected = items.Count > 0 ? 0 : -1;
        _top = 0;
        _hover = -1;
        Invalidate();
        Announce();
    }

    /// The height for the rows it has (at most <see cref="Rows"/>), with its rim.
    public int WantHeight => Math.Max(1, Math.Min(Rows, Math.Max(1, _items.Count))) * RowHeight + 2;

    /// Shows new rows with the highlight kept on <paramref name="keep"/> when it is still among them (a source's
    /// rows arrived while the list was open).
    public void SetItems(IReadOnlyList<PaletteItem> items, PaletteItem? keep)
    {
        int top = _top;
        SetItems(items);
        if (keep == null) return;
        for (int i = 0; i < items.Count; i++)
        {
            if (!ReferenceEquals(items[i], keep)) continue;
            _selected = i;
            _top = Math.Clamp(top, Math.Max(0, i - Rows + 1), i);
            Invalidate();
            Announce();
            return;
        }
    }

    /// Moves the highlight by <paramref name="by"/> rows (↑ ↓, Page Up/Down), keeping it in view. (Named Move until
    /// 1.5.3: it hid Control.Move, CS0108.)
    public void MoveSelection(int by)
    {
        if (_items.Count == 0) return;
        _selected = Math.Clamp(_selected + by, 0, _items.Count - 1);
        if (_selected < _top) _top = _selected;
        if (_selected >= _top + Rows) _top = _selected - Rows + 1;
        Invalidate();
        Announce();
    }

    void Announce()
    {
        AccessibleDescription = SelectedItem is { } i ? Describe(i) : "No results";
        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Selection, Math.Max(0, _selected));
    }

    internal static string Describe(PaletteItem i) => i.Name + (i.Where != null ? ", " + i.Where : "") + (i.Shortcut != null ? ", " + i.Shortcut : "");

    int RowAt(Point p) { int r = _top + (p.Y - 1) / Math.Max(1, RowHeight); return r >= 0 && r < _items.Count && p.Y > 0 ? r : -1; }

    protected override void OnMouseMove(MouseEventArgs e) { int r = RowAt(e.Location); if (r != _hover) { _hover = r; Cursor = r >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && RowAt(e.Location) is var r and >= 0) { _selected = r; Picked?.Invoke(_items[r]); }
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int most = Math.Max(0, _items.Count - Rows);
        _top = Math.Clamp(_top - Math.Sign(e.Delta) * 3, 0, most);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var bg = new SolidBrush(Theme.Surface)) g.FillRectangle(bg, ClientRectangle);
        int h = RowHeight, s = Metrics.S(this);
        var nameFont = Font;
        var small = Theme.Shared(this, Theme.FontKind.Ui, Math.Max(7f, Font.SizeInPoints - 1f));
        if (_items.Count == 0)
            TextRenderer.DrawText(g, "Nothing found. Type ? for the prefixes.", nameFont, new Rectangle(2 * s, 1, Width - 4 * s, h), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        for (int i = _top; i < _items.Count && i < _top + Rows; i++)
        {
            var row = new Rectangle(1, 1 + (i - _top) * h, Width - 2, h);
            var it = _items[i];
            if (i == _selected) using (var sel = new SolidBrush(Theme.Mix(Theme.Surface, Theme.GoldSolid, .22f))) g.FillRectangle(sel, row);
            else if (i == _hover) using (var hov = new SolidBrush(Theme.Mix(Theme.Surface, Theme.Text, .07f))) g.FillRectangle(hov, row);
            if (i == _selected) using (var bar = new SolidBrush(Theme.GoldSolid)) g.FillRectangle(bar, row.X, row.Y, Math.Max(2, s / 3), row.Height);
            int right = row.Right - 2 * s;
            if (it.Shortcut is { } key)
            {
                int kw = TextRenderer.MeasureText(key, small).Width;
                var kr = new Rectangle(right - kw - s, row.Y + h / 5, kw + s, h - 2 * (h / 5));
                using (var pen = new Pen(Theme.Border)) g.DrawRectangle(pen, kr);
                TextRenderer.DrawText(g, key, small, kr, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                right = kr.Left - s;
            }
            string kind = it.Kind is "Section" or "Help" ? "" : it.Kind;
            if (kind.Length > 0)
            {
                int kw = TextRenderer.MeasureText(kind, small).Width;
                TextRenderer.DrawText(g, kind, small, new Rectangle(right - kw, row.Y, kw, h), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                right -= kw + s;
            }
            int x = row.X + 2 * s;
            int nw = Math.Min(TextRenderer.MeasureText(it.Name, nameFont).Width, Math.Max(0, right - x));
            TextRenderer.DrawText(g, it.Name, nameFont, new Rectangle(x, row.Y, nw, h), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            if (it.Where is { } where && x + nw + s < right)
                TextRenderer.DrawText(g, where, small, new Rectangle(x + nw + s, row.Y, right - (x + nw + s), h), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
        using var rim = new Pen(Theme.GoldSolid);
        g.DrawRectangle(rim, 0, 0, Width - 1, Height - 1);
    }
}
