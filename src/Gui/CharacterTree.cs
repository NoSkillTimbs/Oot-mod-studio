using System.Text.RegularExpressions;
using OotModStudio.Scene;

namespace OotModStudio.Gui;

/// One character in a <see cref="CharacterTree"/>. Name: the schedule's name (a quest-step copy has its own);
/// Actor: the character it belongs to ("Npc_Hylia_Malon_Child"), which decides its name, variant and region;
/// Tag: what the host gets back when it is picked; Count: shown on the right (a schedule's steps); Dirty: unsaved
/// edits (drawn in gold); Step: a quest-step variant.
/// <paramref name="Note"/>: a few words after the variant (what a switched-on mod shows in its place, "shows Young
/// Link"); <paramref name="NoteTip"/>: the longer form, in the tooltip.
/// <paramref name="Slot"/>: one of the character's locations (a row of its own: "Young Malon — Hyrule Castle");
/// <paramref name="SlotOrder"/>: its place among them.
public sealed record TreeCharacter(string Name, string Actor, object Tag, int Count, bool Dirty = false, bool Step = false, string? Note = null, string? NoteTip = null,
    string? Slot = null, int SlotOrder = 0);

/// One row's worth of a <see cref="FoldingTree"/>: the heading it goes under, its name, what tells it apart from
/// others of the same name (entries sharing a heading and a name become a sublist of their variants), the text on
/// the right, what the host gets back when it is picked, gold (unsaved edits, changed by a mod), its tooltip, and
/// extra words the search also looks in (the game's own name).
/// <paramref name="Order"/>: sorts the entry among its name's variants (null: by the variant's words), so quest steps
/// come in story order.
public sealed record TreeEntry(string Group, string Name, string Variant, object Tag, string Right = "", bool Gold = false, string? Tip = null, string Search = "", string? Order = null);

/// Names read as people and things.
/// From a game name: "Npc_Hylia_Malon_Child" is Malon, the child one; "Npc_Hylia_055_Child" is one of the Hylian
/// townsfolk (#55, child); "Animal_Dog_Richard_01" is Richard the dog, #1. From a display name: "Adult Malon" is
/// Malon, adult; "Young Link (Opening)" is Link, young, opening; "002 Carpet" is Carpet #2. Built by rule from the
/// name's parts, never from a list of characters, so a character a mod adds reads the same way.
public static partial class CharacterNames
{
    public sealed record Parsed(string Group, string Name, string Variant);

    static readonly Dictionary<string, string> Peoples = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Hylia"] = "Hylian", ["Gerudo"] = "Gerudo", ["Goron"] = "Goron", ["Zora"] = "Zora", ["Kokiri"] = "Kokiri",
        ["Sheikah"] = "Sheikah", ["Deku"] = "Deku", ["Rito"] = "Rito",
    };
    static readonly HashSet<string> Ages = new(StringComparer.OrdinalIgnoreCase) { "Adult", "Child", "Young", "Old" };

    public static string Words(string s) => Text.CamelCase.Spaced(s, Text.CamelBreaks.Acronyms);
    static bool IsNumber(string s) => s.Length > 0 && s.All(char.IsDigit);
    static string Number(string p) => int.TryParse(p, out int n) ? n.ToString() : p;

    /// Group: the people or kind ("Hylian", "Goron", "Animal"); Name: the person ("Malon", "Hylian townsfolk");
    /// Variant: what tells this one apart from others of the same name ("Child", "#55 Child", "#2"), "" when nothing.
    public static Parsed Parse(string gameName)
    {
        var parts = gameName.Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
        string group = "Other";
        if (parts.Count > 0 && parts[0] == "Npc") parts.RemoveAt(0);
        else if (parts.Count > 0 && parts[0].StartsWith("Npc", StringComparison.Ordinal) && parts[0].Length > 3) parts[0] = parts[0][3..];   // NpcSecurityGuard
        if (parts.Count > 0 && Peoples.TryGetValue(parts[0], out var people)) { group = people; parts.RemoveAt(0); }
        else if (parts.Count > 1 && parts[0] == "Animal") { group = "Animal"; parts.RemoveAt(0); }

        // the name: the words before the first number or age; the rest tells variants apart
        var name = new List<string>(); var rest = new List<string>();
        foreach (var p in parts) (rest.Count > 0 || IsNumber(p) || Ages.Contains(p) ? rest : name).Add(p);
        string variant = string.Join(" ", rest.Select(p => IsNumber(p) ? "#" + Number(p) : Words(p)));   // "#2 Adult"
        if (name.Count == 0) return new(group, (group == "Other" ? "Unnamed" : group) + " townsfolk", variant);   // only a number: "#55"
        string display = string.Join(" ", name.Select(Words));
        if (group == "Animal" && name.Count > 1) display = string.Join(" ", name.Skip(1).Select(Words)) + " (" + Words(name[0]).ToLowerInvariant() + ")";   // Richard (dog)
        return new(group, display, variant);
    }

    /// A display name split into the name and its variant: "Adult Malon" -> (Malon, Adult); "Young Link (Opening)"
    /// -> (Link, Young · Opening); "002 Carpet" -> (Carpet, #2); "Sword 03" -> (Sword, #3).
    public static (string Name, string Variant) FromDisplay(string display)
    {
        var variant = new List<string>();
        string s = display.Trim();
        var paren = Regex.Match(s, @"^(.*?)\s*\(([^)]*)\)\s*$");
        string? tail = null;
        if (paren.Success && paren.Groups[1].Value.Length > 0) { s = paren.Groups[1].Value; tail = paren.Groups[2].Value; }
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && (Ages.Contains(words[0]) || IsNumber(words[0]))) { variant.Add(IsNumber(words[0]) ? "#" + Number(words[0]) : words[0]); words.RemoveAt(0); }
        while (words.Count > 1 && (Ages.Contains(words[^1]) || IsNumber(words[^1]))) { variant.Add(IsNumber(words[^1]) ? "#" + Number(words[^1]) : words[^1]); words.RemoveAt(words.Count - 1); }
        // the qualifier, lower case in the name ("Young Link (opening)", Text/NameRules), is a label of its own here
        if (tail != null) variant.Add(tail.Length > 0 ? char.ToUpperInvariant(tail[0]) + tail[1..] : tail);
        return (string.Join(" ", words), string.Join(" · ", variant));
    }

    /// "KakarikoVillage/KakarikoVillage_Child" -> "Kakariko Village".
    public static string Region(string scene) => Words(scene.Split('/', '\\')[0].Split('_')[0]);
}

/// A short list as a tree: headings that fold, one row per name, and a sublist when a name has variants. One control
/// for every list of characters or things to pick (the Schedules, Characters, Items and Models lists). Rows are drawn
/// by hand in the theme's colours; folding is instant (it is done constantly, so it doesn't animate).
/// Keys: Up/Down move, Right opens, Left closes or goes to the parent, Enter or Space folds a heading.
public class FoldingTree : ListBox
{
    /// Draws a small picture before a name (null: the rows are words only). A name with variants shows its first one's.
    internal Action<Graphics, TreeEntry, Rectangle>? DrawPicture { get; set; }

    enum Kind { Heading, Name, Item, Section }
    sealed class Row
    {
        public Kind Kind; public string Text = ""; public string Key = ""; public int Depth; public string Right = "";
        public TreeEntry? Entry, First; public bool Open;
        public override string ToString() => Text;
    }

    readonly HashSet<string> _open = new(StringComparer.Ordinal);
    /// Headings the user closed: a refresh that picks the same entry again leaves them closed.
    readonly HashSet<string> _shut = new(StringComparer.Ordinal);
    List<(string Group, List<(string Name, List<TreeEntry> Variants)> Names)> _tree = [];
    IReadOnlyList<TreeEntry> _all = [];
    /// The entries as last given (for tests).
    internal IReadOnlyList<TreeEntry> Entries => _all;
    Func<string, int>? _groupOrder;
    readonly OwnedToolTip _tip = new() { InitialDelay = 400, ReshowDelay = 0 };
    int _tipRow = -1;
    string _filter = "";
    bool _filling;
    object? _selected;
    Font? _bold;

    /// An entry was picked (its Tag); not raised while the list is being filled.
    public event Action<object>? SelectedChanged;
    /// An entry was right-clicked (its Tag and where, in the list's coordinates); it is selected first.
    public event Action<object, Point>? ContextRequested;

    public FoldingTree()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        IntegralHeight = false;
        BorderStyle = BorderStyle.None;
        FitRows();
        Theme.Changed += Invalidate;
    }

    // a dropdown (no box, chevron headers, hairline rows, names grey until hovered)
    int _hoverRow = -1;

    void HoverRow(MouseEventArgs e)
    {
        int i = IndexFromPoint(e.Location);
        if (i == _hoverRow) return;
        if (_hoverRow >= 0 && _hoverRow < Items.Count) Invalidate(GetItemRectangle(_hoverRow));
        _hoverRow = i;
        if (i >= 0 && i < Items.Count) Invalidate(GetItemRectangle(i));
    }

    void UnhoverRow()
    {
        if (_hoverRow >= 0 && _hoverRow < Items.Count) Invalidate(GetItemRectangle(_hoverRow));
        _hoverRow = -1;
    }

    /// A row: about twice the taller of the list's line and its bold one.
    int RowHeight()
    {
        _bold ??= new Font(Font, FontStyle.Bold);
        int line = Math.Max(Shell2.Metrics.L(Font), Shell2.Metrics.L(_bold));
        return (int)Math.Round(line * 1.9);
    }

    /// Rows of <see cref="RowHeight"/>, stretched by a pixel or two so a whole number of them fills the list: the
    /// last row is never cut at the bottom (it used to show its top half).
    void FitRows()
    {
        int row = RowHeight(), h = ClientSize.Height;
        if (h >= row) row = h / (h / row);
        row = Math.Clamp(row, 1, 255);   // 255: the list box's limit
        if (ItemHeight != row) ItemHeight = row;
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); FitRows(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); FitRows(); }

    /// The entries (call again whenever they change: folded headings, the picked entry and the scroll stay).
    /// groupOrder: sorts the headings (lower first; ties by name); null = by name.
    public void SetEntries(IReadOnlyList<TreeEntry> entries, Func<string, int>? groupOrder = null)
    {
        _all = entries; _groupOrder = groupOrder;
        Rebuild();
    }

    /// The kind a heading belongs to (the Models list under All: "Characters", "Items"…): a small gold line names it
    /// above the first of its headings, and folds them all away (open until the user closes it). Null (or a null answer): no
    /// such lines.
    public Func<string, string?>? SectionOf { get; set; }

    /// The headings whose entries stay in the order they were given, each a row of its own ("Recently edited"). They start
    /// open; their entries may be listed under their own heading too.
    public IReadOnlyList<string> KeptOrder { get => _kept; set { if (value.SequenceEqual(_kept)) return; _kept = [.. value]; foreach (var h in _kept) if (!_shut.Contains("G:" + h)) _open.Add("G:" + h); } }
    string[] _kept = [];
    /// The row last picked, by its key: an entry listed twice stays picked where the user clicked it.
    string? _pickedKey;

    /// Every heading and sublist open, as while <see cref="Filter"/> is set (a search the host ran itself).
    public bool OpenAll { get; set; }

    /// Words to look for ("" shows everything); matches show with their headings opened.
    public string Filter { get => _filter; set { value ??= ""; value = value.Trim(); if (value == _filter) return; _filter = value; Rebuild(); } }

    /// The picked entry's Tag. A new pick opens its heading (and sublist) and scrolls to it. The same pick again (a
    /// refresh, or the host echoing the user's click) opens a heading it has moved under (Schedules, once the places
    /// are read) but not one the user closed, and scrolls nothing: the rows in view stay where they are.
    public object? SelectedTag
    {
        get => _selected;
        set
        {
            bool fresh = !Equals(value, _selected);
            _selected = value;
            if (fresh) _pickedKey = null;
            if (value == null) { _filling = true; SelectedIndex = -1; _filling = false; return; }
            // listed already (under "Recently edited"): its other heading stays as the user has it
            if (Items.Cast<Row>().Any(r => r.Entry != null && Equals(r.Entry.Tag, value))) { LayRows(reveal: fresh); return; }
            foreach (var (group, names) in _tree)
                foreach (var (name, variants) in names)
                    if (variants.Any(v => Equals(v.Tag, value)))
                    {
                        string gk = "G:" + group, nk = "N:" + group + "/" + name;
                        if (fresh && SectionOf?.Invoke(group) is { } sec) _shut.Remove("S:" + sec);
                        if (fresh) { _shut.Remove(gk); _shut.Remove(nk); }
                        if (!_shut.Contains(gk)) _open.Add(gk);
                        if (variants.Count > 1 && !_shut.Contains(nk)) _open.Add(nk);
                    }
            LayRows(reveal: fresh);
        }
    }

    /// The row of the entry with this Tag, in the list's coordinates; null when its heading is closed or it is scrolled
    /// away.
    internal Rectangle? RectOf(object tag)
    {
        for (int i = 0; i < Items.Count; i++)
            if (Items[i] is Row { Entry: { } e } && Equals(e.Tag, tag)) return GetItemRectangle(i);
        return null;
    }

    /// Link, the playable character, leads every group he is in ("Link", "Young Link", "Adult Link", "Link (cutscene)").
    static bool IsLink(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, @"(^|\s)Link(?![a-z])");

    void Rebuild()
    {
        string f = _filter;
        bool Match(TreeEntry e) => f.Length == 0 || e.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || e.Variant.Contains(f, StringComparison.OrdinalIgnoreCase)
            || e.Search.Contains(f, StringComparison.OrdinalIgnoreCase) || e.Group.Contains(f, StringComparison.OrdinalIgnoreCase);
        _tree = _all.Where(Match).GroupBy(e => e.Group)
            .OrderBy(g => _groupOrder?.Invoke(g.Key) ?? 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, _kept.Contains(g.Key) ? g.Select(e => (e.Name, new List<TreeEntry> { e })).ToList() : g.GroupBy(e => e.Name)
                .OrderBy(n => !IsLink(n.Key)).ThenBy(n => Catalog.LinkModels.IsDarkLink(n.Key)).ThenBy(n => n.Key.EndsWith("townsfolk", StringComparison.Ordinal)).ThenBy(n => n.Key, NaturalOrder.Instance)
                .Select(n => (n.Key, n.OrderBy(e => e.Order ?? "0|" + e.Variant, NaturalOrder.Instance).ToList())).ToList()))
            .ToList();
        LayRows();
    }

    /// A row that keeps its place on screen while the rows are laid again: its key and its line in view (0 = the
    /// top line).
    readonly record struct RowAnchor(string Key, int Line);

    /// Lays the open rows into the list, keeping the picked entry and the rows in view where they were on screen:
    /// <paramref name="keep"/> stays on its line (a heading being folded), else the row at the top of the list stays
    /// the top row, wherever rows above it come or go. Only <paramref name="reveal"/> (a new pick) scrolls, and only
    /// when the pick is out of view. (It used to scroll to the pick on every fold and refresh: opening a heading
    /// below a picked character pushed it out of view, and the list jumped back up to it.)
    void LayRows(RowAnchor? keep = null, bool reveal = false)
    {
        var anchor = keep ?? (TopIndex >= 0 && TopIndex < Items.Count && Items[TopIndex] is Row first ? new RowAnchor(first.Key, 0) : null);
        bool searching = _filter.Length > 0 || OpenAll;
        var rows = new List<Row>();
        string? section = null; bool so = true;
        int plain = _tree.Count(t => !_kept.Contains(t.Group));
        foreach (var (group, names) in _tree)
        {
            if (SectionOf?.Invoke(group) is { } sec && sec != section)
            {
                section = sec;
                so = searching || !_shut.Contains("S:" + sec);
                rows.Add(new Row { Kind = Kind.Section, Text = sec.ToUpperInvariant(), Key = "S:" + sec, Depth = -1, Open = so,
                                   Right = _tree.Where(t => SectionOf(t.Group) == sec).Sum(t => t.Names.Sum(n => n.Variants.Count)).ToString() });
            }
            if (!so && SectionOf?.Invoke(group) == section) continue;
            string gk = "G:" + group;
            bool go = searching || _open.Contains(gk) || !_kept.Contains(group) && plain == 1 && !_shut.Contains(gk);
            rows.Add(new Row { Kind = Kind.Heading, Text = group, Key = gk, Right = names.Sum(n => n.Variants.Count).ToString(), Open = go });
            if (!go) continue;
            foreach (var (name, variants) in names)
            {
                if (variants.Count == 1)
                {
                    var e = variants[0];
                    rows.Add(new Row { Kind = Kind.Item, Text = e.Variant.Length > 0 ? $"{name}  ·  {e.Variant}" : name, Key = ItemKey(e), Depth = 1, Right = e.Right, Entry = e });
                    continue;
                }
                string nk = "N:" + group + "/" + name;
                bool no = searching || _open.Contains(nk);
                rows.Add(new Row { Kind = Kind.Name, Text = name, Key = nk, Depth = 1, Right = "×" + variants.Count, Open = no, First = variants[0] });
                if (no) foreach (var e in variants) rows.Add(new Row { Kind = Kind.Item, Text = e.Variant.Length > 0 ? e.Variant : name, Key = ItemKey(e), Depth = 2, Right = e.Right, Entry = e });
            }
        }
        int top = TopIndex;
        if (anchor is { } a && rows.FindIndex(r => r.Key == a.Key) is int at and >= 0) top = at - a.Line;
        _filling = true;
        BeginUpdate();
        Items.Clear();
        Items.AddRange(rows.ToArray());
        int sel = rows.FindIndex(r => r.Entry != null && Equals(r.Entry.Tag, _selected) && r.Key == _pickedKey);
        if (sel < 0) sel = rows.FindIndex(r => r.Entry != null && Equals(r.Entry.Tag, _selected));
        SelectedIndex = sel;   // (this scrolls the pick into view: the place is set again below)
        if (Items.Count > 0) TopIndex = Math.Clamp(top, 0, Items.Count - 1);
        if (reveal && sel >= 0 && (sel < TopIndex || sel >= TopIndex + Math.Max(1, ClientSize.Height / ItemHeight))) TopIndex = Math.Max(0, sel - 3);
        EndUpdate();
        _filling = false;
    }

    static string ItemKey(TreeEntry e) => "I:" + e.Group + "/" + e.Name + "/" + e.Variant;

    /// Opens or closes a heading where it is: it stays on its line in view, its rows open below it.
    void Toggle(Row r, bool? open = null)
    {
        bool now = open ?? (r.Kind == Kind.Section ? _shut.Contains(r.Key) : !_open.Contains(r.Key));
        if (now) { _open.Add(r.Key); _shut.Remove(r.Key); } else { _open.Remove(r.Key); _shut.Add(r.Key); }
        int line = Items.IndexOf(r) is int i and >= 0 ? i - TopIndex : 0;
        LayRows(new RowAnchor(r.Key, line));
        // the cursor stays on the heading that was folded
        int at = Items.Cast<Row>().ToList().FindIndex(x => x.Key == r.Key);
        if (at >= 0 && (SelectedIndex < 0 || Items[SelectedIndex] is Row { Entry: null })) { _filling = true; SelectedIndex = at; _filling = false; }
    }

    /// A left click (or double-click) on a heading folds it, and Windows' list box never sees it: the box would
    /// otherwise pick the heading, follow the mouse, and on the button's release scroll its own cursor (the picked
    /// entry, often far above) back into view, which moved the list after every fold.
    /// The same rule ("a fold never moves what's above it") in the other lists: <see cref="GameFileTree"/>'s WndProc
    /// (the Files tab's TreeView: drawing held, the top node put back) and <see cref="FoldScroll"/> (the Voices and
    /// Audio lists, which scroll their own rows).
    protected override void WndProc(ref Message m)
    {
        const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONDBLCLK = 0x203;
        if (m.Msg is WM_LBUTTONDOWN or WM_LBUTTONDBLCLK)
        {
            long l = m.LParam.ToInt64();
            int i = IndexFromPoint(new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)));
            if (i >= 0 && i < Items.Count && Items[i] is Row { Kind: not Kind.Item } r)
            {
                if (!Focused) Focus();
                Toggle(r);
                return;
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        int i = IndexFromPoint(e.Location);
        if (i >= 0 && Items[i] is Row { Kind: not Kind.Item } r && e.Button == MouseButtons.Left) { Focus(); Toggle(r); return; }
        if (i >= 0 && e.Button == MouseButtons.Right && Items[i] is Row { Entry: { } en })
        {
            SelectedIndex = i;
            ContextRequested?.Invoke(en.Tag, e.Location);
            return;
        }
        base.OnMouseDown(e);
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        if (_filling || SelectedIndex < 0 || Items[SelectedIndex] is not Row { Entry: { } en }) return;
        _pickedKey = ((Row)Items[SelectedIndex]!).Key;
        if (Equals(en.Tag, _selected)) return;
        _selected = en.Tag;
        SelectedChanged?.Invoke(en.Tag);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        HoverRow(e);
        int i = IndexFromPoint(e.Location);
        if (i == _tipRow) return;
        _tipRow = i;
        _tip.SetToolTip(this, i >= 0 && Items[i] is Row { Entry: { } en } ? en.Tip : null);
    }

    protected override void OnMouseLeave(EventArgs e) { UnhoverRow(); _tipRow = -1; _tip.SetToolTip(this, null); base.OnMouseLeave(e); }

    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Enter or Keys.Space || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (SelectedIndex >= 0 && Items[SelectedIndex] is Row r)
        {
            bool heading = r.Kind != Kind.Item;
            if (e.KeyCode is Keys.Enter or Keys.Space && heading) { Toggle(r); e.Handled = true; return; }
            if (e.KeyCode == Keys.Right && heading && !r.Open) { Toggle(r, true); e.Handled = true; return; }
            if (e.KeyCode == Keys.Left)
            {
                if (heading && r.Open) Toggle(r, false);
                else for (int i = SelectedIndex - 1; i >= 0; i--) if (Items[i] is Row p && p.Depth < r.Depth) { SelectedIndex = i; break; }
                e.Handled = true; return;
            }
        }
        base.OnKeyDown(e);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count || Items[e.Index] is not Row r) return;
        var g = e.Graphics;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        var b = e.Bounds;
        bool hov = e.Index == _hoverRow;
        if (r.Kind == Kind.Section)
        {
            using (var back = new SolidBrush(sel || hov ? Theme.Mix(Theme.Surface, Theme.Text, .08f) : Theme.Surface)) g.FillRectangle(back, e.Bounds);
            using var small = new Font(Font.FontFamily, Font.Size * .82f, FontStyle.Bold);
            int sx = e.Bounds.X + 2 * Shell2.Metrics.S(this); sx += Chevron(g, sx, e.Bounds.Bottom - small.Height / 2f - 1, r.Open, Theme.Gold);
            var tr = new Rectangle(sx, e.Bounds.Y, e.Bounds.Width - sx, e.Bounds.Height);
            TextRenderer.DrawText(g, r.Text, small, tr, Theme.Gold, TextFormatFlags.Bottom | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            int tw = TextRenderer.MeasureText(g, r.Text, small).Width;
            using (var line = new Pen(Theme.Mix(Theme.Surface, Theme.GoldSolid, .5f))) g.DrawLine(line, sx + tw + 4, e.Bounds.Bottom - small.Height / 2 - 2, e.Bounds.Right - 4, e.Bounds.Bottom - small.Height / 2 - 2);
            return;
        }
        bool heading = r.Kind != Kind.Item;
        var bg = sel || hov ? Theme.Mix(Theme.Surface, Theme.Text, .08f) : Theme.Surface;
        using (var fill = new SolidBrush(bg)) g.FillRectangle(fill, b);
        if (sel && r.Kind == Kind.Item) using (var a = new SolidBrush(Theme.GoldSolid)) g.FillRectangle(a, b.X, b.Y, Math.Max(3, Shell2.Metrics.Px(this, 3)), b.Height);
        using (var hair = new Pen(Theme.Mix(Theme.Surface, Theme.Back, .75f))) g.DrawLine(hair, b.X, b.Bottom - 1, b.Right, b.Bottom - 1);
        int s = Shell2.Metrics.S(this);
        int x = b.X + 2 * s + r.Depth * 2 * s;
        if (heading)
        {
            x += Chevron(g, x, b.Y + b.Height / 2f, r.Open, Theme.Text);
        }
        if (DrawPicture != null && r.Kind is Kind.Item or Kind.Name && (r.Entry ?? r.First) is { } pictured)
        {
            int side = b.Height - Math.Max(2, s / 2);
            if (r.Kind == Kind.Item) x -= r.Depth * s;      // the picture stands out by itself: less indent, more room for the name
            DrawPicture(g, pictured, new Rectangle(x, b.Y + (b.Height - side) / 2, side, side));
            x += side + s;
        }
        int rw = r.Right.Length > 0 ? TextRenderer.MeasureText(g, r.Right, Font).Width : 0;
        if (rw > 0) TextRenderer.DrawText(g, r.Right, Font, new Rectangle(b.Right - rw - s, b.Y, rw, b.Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.Right);
        string text = (r.Entry?.Gold == true ? "• " : "") + r.Text;
        // headings in the text colour; items grey until hovered or picked; modded ones keep the gold mark
        var ink = heading ? Theme.Text : r.Entry?.Gold == true ? Theme.Gold : sel || hov ? Theme.Text : Theme.Muted;
        TextRenderer.DrawText(g, text, Font, new Rectangle(x, b.Y, b.Right - rw - 2 * s - x, b.Height), ink,
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    /// The fold arrow at x, round cy: down when open, right when shut. Returns the room it takes.
    int Chevron(Graphics g, int x, float cy, bool open, Color ink)
    {
        float c = Shell2.Metrics.L(Font) * .3f, cx = x + c;
        var smooth = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var p = new Pen(ink, Math.Max(1.5f, Shell2.Metrics.Px(this, 2) * .9f)) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
            g.DrawLines(p, open
                ? [new PointF(cx - c, cy - c / 2), new PointF(cx, cy + c / 2), new PointF(cx + c, cy - c / 2)]
                : [new PointF(cx - c / 2, cy - c), new PointF(cx + c / 2, cy), new PointF(cx - c / 2, cy + c)]);
        g.SmoothingMode = smooth;
        return (int)(2 * c) + Shell2.Metrics.S(this);
    }

    protected override void OnFontChanged(EventArgs e) { _bold?.Dispose(); _bold = null; base.OnFontChanged(e); FitRows(); }

    protected override void Dispose(bool disposing) { if (disposing) { Theme.Changed -= Invalidate; _bold?.Dispose(); _tip.Dispose(); } base.Dispose(disposing); }

    /// "Child 2" before "Child 10".
    internal sealed class NaturalOrder : IComparer<string>
    {
        public static readonly NaturalOrder Instance = new();
        public int Compare(string? a, string? b)
        {
            static string Pad(string s) => Regex.Replace(s, @"\d+", m => m.Value.PadLeft(6, '0'));
            return string.Compare(Pad(a ?? ""), Pad(b ?? ""), StringComparison.OrdinalIgnoreCase);
        }
    }
}

/// The Schedules tab's character list: regions (where the game places each character), then names, then variants
/// (Adult and Child, numbered copies, quest steps). See <see cref="FoldingTree"/> for the list itself.
public sealed class CharacterTree : FoldingTree
{
    // actor -> its regions, the main one first
    Dictionary<string, List<string>>? _regions;

    /// Regions the user chose for characters (actor -> region), put first whatever the placements say.
    public IReadOnlyDictionary<string, string> RegionOverrides { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    /// The characters and where they are placed (actor -> placements, as NpcPlaces.ScanAll gives them; null while
    /// not read yet: grouped by people instead). Call it again whenever either changes (edits on the Where tab move
    /// characters): folded regions, the picked character and the scroll position stay as they were.
    /// A character placed in several regions is listed once, under its home: the region holding most of its schedule
    /// spots (each placement counts its anchors, at least one), then the one it is placed in most, then by name, so
    /// Young Malon (three spots at the ranch, one at each of two castle visits) is under Hyrule Field. A region in
    /// <see cref="RegionOverrides"/> wins. The other regions are named in its tooltip.
    /// <paramref name="homes"/>: where the game's own files place each character. A character stays under its home from
    /// there, so moving it on the Where page (or a mod that moves it) never makes it jump to another heading; where it
    /// is placed now is named in its tooltip. A character the game doesn't place goes by where it is placed now.
    public void SetCharacters(IReadOnlyList<TreeCharacter> characters, IReadOnlyDictionary<string, List<NpcPlaces.Placed>>? placements = null,
        IReadOnlyDictionary<string, List<NpcPlaces.Placed>>? homes = null)
    {
        static List<string> Ranked(List<NpcPlaces.Placed> list) => list.GroupBy(pl => CharacterNames.Region(pl.Scene))
            .OrderByDescending(g => g.Sum(pl => Math.Max(1, pl.Anchors.Count()))).ThenByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Key).ToList();
        _regions = placements?.ToDictionary(kv => kv.Key, kv => Ranked(kv.Value), StringComparer.Ordinal);
        if (_regions != null && homes != null)
            foreach (var (actor, list) in homes)
                if (Ranked(list).FirstOrDefault() is { } home)
                {
                    var now = _regions.TryGetValue(actor, out var l) ? l : _regions[actor] = [];
                    now.Remove(home);
                    now.Insert(0, home);
                }
        if (_regions != null)
            foreach (var (actor, region) in RegionOverrides)
            {
                var list = _regions.TryGetValue(actor, out var l) ? l : _regions[actor] = [];
                list.Remove(region);
                list.Insert(0, region);
            }
        const string NotPlaced = "Not placed in a scene";
        var entries = characters.Select(c =>
        {
            var p = ParseOf(c);
            var regions = RegionsOf(c.Actor);
            string group = _regions == null ? Plural(p.Group) : regions.Count > 0 ? regions[0] : NotPlaced;
            // the plain name first (day sheet change 4), the game's names under it
            string tip = OotModStudio.Schedule.PeopleNames.Name(c.Actor) + (c.Slot != null ? " — " + c.Slot : "") + (c.Step ? "  ·  " + OotModStudio.Schedule.QuestNames.Of(c.Name).Words : "")
                         + "\nGame name: " + c.Name + (c.Name != c.Actor ? $" (character {c.Actor})" : "") + (regions.Count > 1 ? $"\nAlso placed in: {string.Join(", ", regions.Skip(1))}" : "")
                         + (c.NoteTip != null ? "\n" + c.NoteTip : "");
            string variant = c.Note == null ? p.Variant : p.Variant.Length > 0 ? $"{p.Variant}  ·  {c.Note}" : c.Note;
            // a location slot: "Young Malon — Hyrule Castle" (plain names, no file names), in the slots' order
            // (under the character's own name in the list, so the row says what is left, place first: "Hyrule Castle · Young"; the
            // whole "Young Malon — Hyrule Castle" is the tooltip's first line and the header)
            if (c.Slot != null)
            {
                string who = OotModStudio.Schedule.PeopleNames.Name(c.Actor);
                string rest = who.Replace(p.Name, "").Trim();
                variant = c.Slot + (rest.Length > 0 ? "  ·  " + rest : "") + (c.Note != null ? "  ·  " + c.Note : "");   // the place first: the narrow list cuts the end
            }
            // a quest step: after the character's own schedules, in story order (QuestNames)
            string? order = c.Step ? "1|" + OotModStudio.Schedule.QuestNames.SortKey(c.Name) : c.Slot != null ? "0|" + c.SlotOrder.ToString("D3") : null;
            return new TreeEntry(group, p.Name, variant, c.Tag, c.Count.ToString(), c.Dirty, tip, c.Name + (c.Note != null ? " " + c.Note : ""), order);
        }).ToList();
        // places by name, the catch-all heading last
        SetEntries(entries, g => g == NotPlaced ? 1 : 0);
    }

    /// The regions a character is placed in, the main one first (empty: not placed, or not read yet).
    public IReadOnlyList<string> RegionsOf(string actor) => _regions?.GetValueOrDefault(actor) ?? (IReadOnlyList<string>)[];

    /// The character's name and variant from its actor; a schedule named beyond its actor adds what its name has
    /// beyond it. A quest-step schedule is named by its quest in words ("Child · Door of Time, step 1",
    /// <see cref="OotModStudio.Schedule.QuestNames"/>: the quest part comes before the actor in such a name); one whose
    /// name can't be read shows its file name.
    internal static CharacterNames.Parsed ParseOf(TreeCharacter c)
    {
        var p = CharacterNames.Parse(c.Actor);
        if (c.Step)
        {
            string quest = OotModStudio.Schedule.QuestNames.Of(c.Name).Words;
            return p with { Variant = p.Variant.Length > 0 ? $"{p.Variant}  ·  {quest}" : quest };
        }
        string extra = c.Name.Length > c.Actor.Length && c.Name.StartsWith(c.Actor, StringComparison.Ordinal)
            ? Regex.Replace(c.Name[c.Actor.Length..].Trim('_', '.'), "(?<=[a-z])(?=[A-Z])|_", " ").Trim() : "";
        return extra.Length == 0 ? p : p with { Variant = (p.Variant + " " + extra).Trim() };
    }

    static string Plural(string group) => group switch { "Other" => "Others", "Animal" => "Animals", "Gerudo" or "Zora" or "Kokiri" or "Sheikah" or "Deku" or "Rito" => group, _ => group + "s" };
}
