using System.Globalization;
using OotModStudio.Mods;

namespace OotModStudio.Gui.Shell2;

// OWNER: D
/// The Load order fold at the bottom of the library panel: a 2L header with the summary ("5 on · 1,204 files ·
/// ⚠ 2 clashes") that opens to 40% of the panel; the body holds the clashes that need the user, the fixes for the
/// selected one (Let “B” win, Turn off “B”, Keep as is) and the kept LoadOrderList with every line. It opens by
/// itself once for a new clash. Remembers open / closed under <see cref="Key"/> (StudioConfig.UiFolds, by MainForm).
/// Same surface as part B's Fold (Key, Open, Toggled), so it can take Fold as its base at integration.
public sealed class LoadOrderFold : Panel
{
    readonly LoadOrderHeader _header = new() { Cursor = Cursors.Hand, AccessibleRole = AccessibleRole.OutlineButton, AccessibleDefaultActionDescription = "Open or fold" };
    readonly Panel _body = new() { Visible = false };
    readonly ListBox _clashes = new() { IntegralHeight = false, BorderStyle = BorderStyle.None, AccessibleName = "Clashes to look at" };
    readonly Label _clashHint = new() { AutoSize = false, UseMnemonic = false, Tag = "muted" };
    readonly FlowLayoutPanel _fixes = new() { AutoSize = true, WrapContents = true, Visible = false };
    readonly Button _letWin = new() { AutoSize = true, Tag = "primary" };
    readonly Button _turnOff = new() { AutoSize = true };
    readonly Button _keep = new() { AutoSize = true, Text = "Keep as is" };
    readonly WhyLine _letWinWhy = new() { AutoSize = false, UseMnemonic = false };
    LoadOrderList? _list;
    string _summary = "Load order";
    bool _warn, _open;
    List<Clash> _open_clashes = [];

    public LoadOrderFold()
    {
        AccessibleRole = AccessibleRole.Outline;
        AccessibleName = "Load order";
        _header.Click += (_, _) => Open = !Open;
        _header.Paint += PaintHeader;
        _clashes.DrawMode = DrawMode.OwnerDrawVariable;
        _clashes.MeasureItem += (_, e) => e.ItemHeight = 2 * Metrics.L(this);
        _clashes.DrawItem += DrawClash;
        _clashes.SelectedIndexChanged += (_, _) => ShowFixes();
        _letWin.Click += (_, _) => { if (SelectedClash is { } c) LetWin?.Invoke(c, ClashFixes.Loser(c)); };
        _turnOff.Click += (_, _) => { if (SelectedClash is { } c) TurnOff?.Invoke(c, ClashFixes.Loser(c)); };
        _keep.Click += (_, _) => { if (SelectedClash is { } c) KeepAsIs?.Invoke(c); };
        _fixes.Controls.AddRange([_letWin, _turnOff, _keep]);
        _body.Controls.Add(_clashes);
        _body.Controls.Add(_clashHint);
        _body.Controls.Add(_fixes);
        _body.Controls.Add(_letWinWhy);
        // an imported mod can't move above one of yours: Let “B” win is off, and the line under it says why
        Gate.Bind(_letWin, _letWinWhy, () => SelectedClash is { } c && ClashFixes.Loser(c).IsImported != c.Winner.IsImported
            ? GateState.Closed(ClashFixes.CrossGroupWhy(ClashFixes.Loser(c), c.Winner)) : GateState.Ready);
        Controls.Add(_body);
        Controls.Add(_header);
        // the header takes the focus (Tab), and Enter or Space opens and folds it
        _header.KeyDown += (_, e) => { if (e.KeyCode is Keys.Enter or Keys.Space) { e.Handled = true; Open = !Open; } };
        SetSummary(_summary, false);
    }

    /// The UiFolds key it remembers its state under.
    public string Key { get; init; } = "mods.loadorder";

    /// Open (40% of the panel) or folded (its 2L header).
    public bool Open
    {
        get => _open;
        set { if (_open == value) return; _open = value; _body.Visible = value; Parent?.PerformLayout(); PerformLayout(); _header.Invalidate(); Toggled?.Invoke(); }
    }

    public event Action? Toggled;
    public event Action<Clash, LibraryMod>? LetWin;
    public event Action<Clash, LibraryMod>? TurnOff;
    public event Action<Clash>? KeepAsIs;

    // ------------------------------------------------------------------ pure parts (tested)

    /// The header's summary: "5 on · 1,204 files · ⚠ 2 clashes" (<paramref name="on"/> null: not worked out yet).
    public static string Summary(int? on, int files, int clashes)
    {
        if (on is not int n) return "Checking…";
        var inv = CultureInfo.InvariantCulture;
        string f = files.ToString("N0", inv) + (files == 1 ? " file" : " files");
        string c = clashes == 0 ? "no clashes" : $"⚠ {clashes.ToString("N0", inv)} clash{(clashes == 1 ? "" : "es")}";
        return $"{n.ToString("N0", inv)} on · {f} · {c}";
    }

    // ------------------------------------------------------------------ content

    /// Takes the kept LoadOrderList (every line of the plan) into the body, under the clashes.
    public void Adopt(LoadOrderList list)
    {
        if (_list == list && list.Parent == _body) return;
        _list = list;
        list.Parent?.Controls.Remove(list);
        list.Dock = DockStyle.None;
        _body.Controls.Add(list);
        Theme.Apply(list);   // it arrives after the window got its colours: without this it keeps Windows' white
        PerformLayout();
    }

    public LoadOrderList? List => _list;
    /// The header (focusable: Tab reaches it, Enter or Space opens and folds).
    internal Control Header => _header;

    public void SetSummary(string text, bool warn)
    {
        _summary = text; _warn = warn;
        _header.Text = text;
        _header.AccessibleName = "Load order: " + text;
        _header.Invalidate();
    }

    /// The clashes that need the user and weren't kept as they are.
    public void SetClashes(IReadOnlyList<Clash> open)
    {
        string? keep = SelectedClash is { } sel ? ClashFixes.Key(sel) : null;
        _open_clashes = [.. open];
        _clashes.BeginUpdate();
        _clashes.Items.Clear();
        foreach (var c in open) _clashes.Items.Add(c);
        _clashes.EndUpdate();
        int again = keep == null ? -1 : _open_clashes.FindIndex(c => ClashFixes.Key(c) == keep);
        _clashes.SelectedIndex = again >= 0 ? again : open.Count > 0 ? 0 : -1;
        _clashHint.Text = open.Count == 0 ? "No clashes need you. Every line of what gets installed is below." : "These mods change the same file. Pick one to choose which wins:";
        ShowFixes();
        PerformLayout();
    }

    public Clash? SelectedClash => _clashes.SelectedItem as Clash;

    /// Opens the fold at the first clash of <paramref name="m"/>.
    public void ShowClashOf(LibraryMod m)
    {
        int i = _open_clashes.FindIndex(c => c.Mods.Any(x => x.Name == m.Name));
        if (i >= 0) _clashes.SelectedIndex = i;
        Open = true;
    }

    /// Opens the fold at <paramref name="c"/> (the same clash in the list, found by its file and mods), for Install
    /// when it meets a clash nobody has answered.
    public void ShowClash(Clash c)
    {
        string key = ClashFixes.Key(c);
        int i = _open_clashes.FindIndex(x => ClashFixes.Key(x) == key);
        if (i >= 0) _clashes.SelectedIndex = i;
        else ShowClashOf(c.Winner);
        Open = true;
    }

    void ShowFixes()
    {
        if (SelectedClash is not { } c) { _fixes.Visible = false; return; }
        var loser = ClashFixes.Loser(c);
        _letWin.Text = ClashFixes.LetWinText(loser);
        _turnOff.Text = ClashFixes.TurnOffText(loser);
        Ui.Tip(_letWin, $"Moves {loser.Info.Name} just above {c.Winner.Info.Name} and installs (with Undo).");
        Ui.Tip(_turnOff, $"Switches {loser.Info.Name} off and installs (with Undo).");
        Ui.Tip(_keep, $"{c.Winner.Info.Name} keeps winning over {loser.Info.Name}; you won't be asked again unless the clash changes.");
        _fixes.Visible = true;
        Gate.RefreshAll();
    }

    // ------------------------------------------------------------------ layout and paint

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); PerformLayout(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); }

    /// The height the fold wants inside a panel of <paramref name="available"/> height.
    public int WantedHeight(int available) => _open ? Math.Max(2 * Metrics.L(this) + 6 * Metrics.L(this), (int)(available * 0.4)) : 2 * Metrics.L(this);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int l = Metrics.L(this), s = Metrics.S(this), w = ClientSize.Width;
        _header.Bounds = new Rectangle(0, 0, w, 2 * l);
        if (!_open) return;
        _body.Bounds = new Rectangle(0, 2 * l, w, Math.Max(0, ClientSize.Height - 2 * l));
        int y = s / 2;
        _clashHint.Font = Font;
        _clashHint.Bounds = new Rectangle(0, y, w, l + s / 2); y += _clashHint.Height;
        int listH = _open_clashes.Count == 0 ? 0 : Math.Min(_open_clashes.Count, 3) * 2 * l;
        _clashes.Bounds = new Rectangle(0, y, w, listH); _clashes.Visible = listH > 0; y += listH;
        if (_fixes.Visible)
        {
            _fixes.MaximumSize = new Size(w, 0);
            _fixes.Location = new Point(0, y + s / 2);
            y = _fixes.Bottom + s / 2;
            _letWinWhy.Font = Font;
            _letWinWhy.Bounds = new Rectangle(0, y, w, _letWinWhy.Text.Length == 0 ? 0 : TextRenderer.MeasureText(_letWinWhy.Text, Font, new Size(w, 0), TextFormatFlags.WordBreak).Height);
            y = _letWinWhy.Bottom + (_letWinWhy.Height > 0 ? s / 2 : 0);
        }
        if (_list != null) _list.Bounds = new Rectangle(0, y, w, Math.Max(l, _body.ClientSize.Height - y));
    }

    void PaintHeader(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        int l = Metrics.L(this), s = Metrics.S(this);
        var r = _header.ClientRectangle;
        using (var b = new SolidBrush(Theme.SurfaceAlt)) g.FillRectangle(b, r);
        using (var p = Theme.GoldPen(r, Metrics.Px(this, 1.5f))) g.DrawLine(p, 0, 0, r.Width, 0);
        const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(g, _open ? "▾" : "▸", Font, new Rectangle(s, 0, l, r.Height), Theme.Gold, one);
        using var title = new Font(Font, FontStyle.Bold);
        int tw = TextRenderer.MeasureText("Load order", title).Width;
        TextRenderer.DrawText(g, "Load order", title, new Rectangle(s + l, 0, tw, r.Height), Theme.Gold, one);
        TextRenderer.DrawText(g, _summary, Font, new Rectangle(s + l + tw + s, 0, Math.Max(0, r.Width - (s + l + tw + 2 * s)), r.Height), _warn ? Theme.Warn : Theme.Muted, one);
        if (_header.Focused) { int inset = Metrics.Px(this, 2); ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(r, -inset, -inset)); }
    }

    void DrawClash(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _clashes.Items.Count || _clashes.Items[e.Index] is not Clash c) return;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var b = new SolidBrush(sel ? Theme.SurfaceAlt : Theme.Surface)) e.Graphics.FillRectangle(b, e.Bounds);
        if (sel) using (var a = new SolidBrush(Theme.GoldSolid)) e.Graphics.FillRectangle(a, e.Bounds.X, e.Bounds.Y, Metrics.Px(this, 3), e.Bounds.Height);
        int l = Metrics.L(this), s = Metrics.S(this);
        var loser = ClashFixes.Loser(c);
        const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(e.Graphics, $"⚠ {c.Winner.Info.Name} wins over {loser.Info.Name}", Font, new Rectangle(e.Bounds.X + s, e.Bounds.Y, e.Bounds.Width - s, l), Theme.Warn, one);
        TextRenderer.DrawText(e.Graphics, ClashFixes.Where(c), Font, new Rectangle(e.Bounds.X + s, e.Bounds.Y + l, e.Bounds.Width - s, l), Theme.Muted, one);
    }

    /// Theme colours for the parts Theme.Apply doesn't reach.
    public void ApplyTheme()
    {
        _clashes.BackColor = Theme.Surface;
        _header.BackColor = Theme.SurfaceAlt;
        _header.Invalidate(); _clashes.Invalidate();
    }
}

/// The fold's header: drawn by the fold (PaintHeader), clickable, and a tab stop that takes Enter and Space.
sealed class LoadOrderHeader : Control
{
    public LoadOrderHeader()
    {
        SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        TabStop = true;
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Enter or Keys.Space || base.IsInputKey(keyData);
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
}

/// The fixes offered for a clash on the Mods page (the clash dialog at switch-on stays for new serious ones).
public static class ClashFixes
{
    /// The clash's second line: what and where, and for a merged archive which file inside it is lost ("Young Link's
    /// actor pack  ·  2 files inside: Actor/Player_Child.engine__actor__ActorParam.bgyml (A over B)").
    /// Read from the plan's decision (<see cref="Clash.Decision"/>) when the clash has one: the part that is decided
    /// on its own is named for what it is ("1 row: Npc_X (A over B)" for a game table, "2 sounds: …" for a bank).
    public static string Where(Clash c)
    {
        if (c.Decision is { Outcome: DecisionOutcome.MergedWithLosses, Losses.Count: > 0 } d && d.Kind is DecisionKind.RsdbPerRow or DecisionKind.SoundBankPerCue)
            return $"{c.What}  ·  {d.Losses.Count} {Describe.Part(c.RomfsPath, d.Losses.Count)}: {d.Losses[0].What} ({d.Losses[0].To} over {d.Losses[0].Mod})";
        return c.Kind == ClashKind.MergedWithOverrides && c.InnerOverrides.Count > 0
            ? $"{c.What}  ·  {c.InnerOverrides.Count} file{(c.InnerOverrides.Count == 1 ? "" : "s")} inside: {c.InnerOverrides[0]}"
            : c.Lost.Count > 0 ? $"{c.What}  ·  {c.Lost.Count} row{(c.Lost.Count == 1 ? "" : "s")} lost: {string.Join(", ", c.Lost.Take(2).Select(l => l.Id))}"
            : c.LostSounds.Count > 0 ? $"{c.What}  ·  {c.LostSounds.Count} sound{(c.LostSounds.Count == 1 ? "" : "s")} lost: {string.Join(", ", c.LostSounds.Take(2).Select(l => l.Id))}"
            : c.What + "  ·  " + c.RomfsPath;
    }

    /// The mod whose copy is not used: the second in priority; for a merged file, the mod the plan's decision names
    /// as having lost a part of it to the clash's winner (with three mods in a pack that need not be the second).
    public static LibraryMod Loser(Clash c)
    {
        if (c.Mods.Count < 2) return c.Mods[0];
        if (c.Decision is { Outcome: DecisionOutcome.MergedWithLosses } d
            && d.Losses.FirstOrDefault(l => l.To == c.Winner.Name) is { } loss
            && c.Mods.FirstOrDefault(m => m.Name == loss.Mod && m != c.Winner) is { } named) return named;
        return c.Mods[1];
    }

    public static string LetWinText(LibraryMod b) => $"Let “{b.Info.Name}” win";
    public static string TurnOffText(LibraryMod b) => $"Turn off “{b.Info.Name}”";

    public static string CrossGroupWhy(LibraryMod b, LibraryMod winner) => b.IsImported && !winner.IsImported
        ? $"{b.Info.Name} is an imported package, and your own mods always win over imported ones. Turn off {winner.Info.Name}, or move {b.Info.Name} to your mods from its menu."
        : $"{b.Info.Name} and {winner.Info.Name} are in different groups, and your own mods always win over imported ones.";

    /// Moves <paramref name="b"/> just above the clash's winner, in its own group. Null when done (and
    /// <paramref name="oldIndex"/> is its place before, for Undo); otherwise why not (nothing moved).
    public static string? LetWin(ModLibrary lib, Clash c, LibraryMod b, out int oldIndex)
    {
        oldIndex = lib.Mods.FindIndex(m => m.Name == b.Name);
        int winner = lib.Mods.FindIndex(m => m.Name == c.Winner.Name);
        if (oldIndex < 0 || winner < 0) return $"{b.Info.Name} isn't in the library any more.";
        var mod = lib.Mods[oldIndex];
        if (mod.IsImported != lib.Mods[winner].IsImported) return CrossGroupWhy(mod, lib.Mods[winner]);
        if (oldIndex < winner) return null;   // already wins
        lib.Mods.RemoveAt(oldIndex);
        lib.Mods.Insert(winner, mod);
        lib.Save();
        return null;
    }

    /// The clashes a choice on <paramref name="c"/> settles: every one in <paramref name="all"/> between the same mods
    /// that needs the user (the load order is per mod, so Let “B” win or Keep as is decides all their files), and
    /// <paramref name="c"/> itself.
    public static List<Clash> Settled(Clash c, IEnumerable<Clash> all)
    {
        static string Mods(Clash x) => string.Join("|", x.Mods.Select(m => m.Name.ToUpperInvariant()).Order(StringComparer.Ordinal));
        string mods = Mods(c);
        var settled = all.Where(x => x.NeedsAttention && Mods(x) == mods).ToList();
        if (!settled.Any(x => Key(x) == Key(c))) settled.Insert(0, c);
        return settled;
    }

    /// The same clash across plans (by file and the mods in it, not by object).
    public static string Key(Clash c) => MainForm.AcceptedClashes.Key(c);

    /// The clashes that need the user and weren't kept as they are.
    internal static List<Clash> Open(IEnumerable<Clash> clashes, MainForm.AcceptedClashes kept) => kept.Unaccepted(clashes.Where(c => c.NeedsAttention));

    /// True once for a clash not seen before (the fold opens by itself); marks them seen.
    public static bool OpensItself(IEnumerable<Clash> open, HashSet<string> seen)
    {
        bool any = false;
        foreach (var c in open) any |= seen.Add(Key(c));
        return any;
    }
}
