using System.Drawing.Drawing2D;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui.Shell2;

// OWNER: C
/// "Into: <mod> ▾", beside the Install button: the mod your next save goes into. It opens a list of "New mod…" (inline),
/// the recent mods and all mods. It only shows the mod and asks for the menu
/// (<see cref="MenuRequested"/>); MainForm builds the <see cref="ChipMenu"/> and makes the change.
public sealed class WorkingModChip : Control
{
    const string Lead = "Into:";
    string? _name;
    bool _imported;

    public WorkingModChip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw
                 | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.ButtonDropDown;
        AccessibleDescription = "The mod your next save goes into. Enter opens the list.";
        Margin = new Padding(0);
        SetMod(null, false);
    }

    /// The working mod's name (null: none).
    public string? ModName => _name;
    public bool Imported => _imported;

    /// Warn with no mod yet; otherwise Info (gold name).
    public Tone Tone => _name == null ? Tone.Warn : Tone.Info;

    /// The name part as shown: "no mod yet", the name, or "the name (imported)".
    public static string Caption(string? name, bool imported) => name == null ? "no mod yet" : imported ? name + " (imported)" : name;

    /// Shows <paramref name="name"/> (null: no working mod).
    public void SetMod(string? name, bool imported)
    {
        _name = string.IsNullOrWhiteSpace(name) ? null : name;
        _imported = _name != null && imported;
        AccessibleName = $"{Lead} {Caption(_name, _imported)}";
        Text = AccessibleName;
        SizeAgain();
        Invalidate();
    }

    /// The size follows the text through a layout pass (OnLayout sizes it), never set here directly.
    void SizeAgain()
    {
        if (!AutoSize) return;
        Parent?.PerformLayout(this, nameof(Size));
        PerformLayout();
    }

    /// The bar is narrow: no wider than this (0: no limit of the bar's). The name gets "…".
    internal int Room { get => _room; set { if (_room == value) return; _room = value; FitToText(); Invalidate(); } }
    int _room;

    /// While an install runs the mod can't be changed: no ▾, and a click does nothing.
    public bool Locked { get => _locked; set { if (_locked == value) return; _locked = value; Cursor = value ? Cursors.Default : Cursors.Hand; Invalidate(); } }
    bool _locked;

    /// The user asked for the menu (click, Enter, Space or Down).
    public event Action? MenuRequested;

    public override bool AutoSize { get => base.AutoSize; set { base.AutoSize = value; SizeAgain(); } }

    int L => Metrics.L(this);

    Font NameFont => Theme.Shared(Theme.FontKind.Ui, Math.Max(6f, Font.SizeInPoints - 0.5f), FontStyle.Bold);

    /// 1.75 lines high; as wide as "Into: <name> ▾" needs, never more than 22 lines (the name gets "…").
    public override Size GetPreferredSize(Size proposedSize)
    {
        int l = L, s = Metrics.S(this);
        int lead = TextRenderer.MeasureText(Lead, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        int name = TextRenderer.MeasureText(Caption(_name, _imported), NameFont, Size.Empty, TextFormatFlags.NoPadding).Width;
        int arrow = TextRenderer.MeasureText("▾", Font, Size.Empty, TextFormatFlags.NoPadding).Width;
        int w = 2 * s + lead + s / 2 + name + s + arrow + 2 * s;
        if (_room > 0) w = Math.Min(w, Math.Max(_room, 8 * l));
        return new Size(Math.Min(w, 22 * l), (int)Math.Round(1.75 * l));
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitToText(); Invalidate(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); FitToText(); }
    protected override void OnLayout(LayoutEventArgs levent) { FitToText(); base.OnLayout(levent); }

    void FitToText()
    {
        if (!AutoSize) return;
        var want = GetPreferredSize(Size.Empty);
        if (Size != want) Size = want;
    }

    /// AutoScale moves it but never stretches it: its size comes from its font (already scaled), so scaling it as
    /// well would make it 1.5 × too big at 144 dpi.
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
    {
        base.ScaleControl(factor, AutoSize ? specified & ~BoundsSpecified.Size : specified);
        FitToText();
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    bool _hover;

    protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); if (!_locked) MenuRequested?.Invoke(); }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Down or Keys.Enter or Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Press(e.KeyCode)) { e.Handled = true; e.SuppressKeyPress = true; return; }
        base.OnKeyDown(e);
    }

    /// Enter, Space or Down open the menu (true: the key was taken).
    public bool Press(Keys key)
    {
        if (key is not (Keys.Enter or Keys.Space or Keys.Down)) return false;
        if (!_locked) MenuRequested?.Invoke();
        return true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int s = Metrics.S(this);
        float pen = Focused ? Metrics.Px(this, 2) : Metrics.Px(this, 1);
        var r = new RectangleF(pen / 2f, pen / 2f, Width - pen - 1, Height - pen - 1);
        using (var path = Theme.Pill(r))
        {
            using (var fill = new SolidBrush(_hover && !_locked ? Theme.SurfaceAlt : Theme.Surface)) g.FillPath(fill, path);
            using var rim = _name == null ? new Pen(Theme.Warn, pen) : Theme.GoldPen(r, pen);
            g.DrawPath(rim, path);
        }
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        int x = 2 * s;
        int lead = TextRenderer.MeasureText(g, Lead, Font, Size.Empty, flags).Width;
        TextRenderer.DrawText(g, Lead, Font, new Rectangle(x, 0, lead, Height), Theme.Muted, flags);
        x += lead + s / 2;
        int arrowW = TextRenderer.MeasureText(g, "▾", Font, Size.Empty, flags).Width;
        int room = Math.Max(0, Width - x - s - arrowW - 2 * s);
        var ink = _name == null ? Theme.Warn : Theme.Gold;
        TextRenderer.DrawText(g, Caption(_name, _imported), NameFont, new Rectangle(x, 0, room, Height), ink, flags | TextFormatFlags.EndEllipsis);
        if (!_locked) TextRenderer.DrawText(g, "▾", Font, new Rectangle(Width - 2 * s - arrowW, 0, arrowW, Height), Theme.Muted, flags);
    }
}

/// The Into list (never a typed combo): "New mod…" (opens into a name box in place: Enter makes it, no dialog), the
/// recent mods with an on dot and ✓ on the current one, "All mods…" (lists the rest in place, imported ones muted) and
/// "No mod (ask each time)".
public sealed class ChipMenu : ToolStripDropDownMenu
{
    public const string NewModText = "New mod…";
    public const string AllModsText = "All mods…";
    public const string NoModText = "No mod (ask each time)";
    /// How many mods the list shows before "All mods…".
    public const int RecentCount = 5;
    readonly IReadOnlyList<LibraryMod> _mods;
    readonly ToolStripMenuItem _newMod, _all;
    readonly ToolStripSeparator _allLine;
    readonly List<ToolStripItem> _headers = [], _recent = [];
    readonly string? _currentRoot;
    ToolStripMenuItem? _current;

    public ChipMenu(IReadOnlyList<LibraryMod> mods, string? currentRoot) : this(mods, currentRoot, offerNoMod: true) { }

    public ChipMenu(IReadOnlyList<LibraryMod> mods, string? currentRoot, bool offerNoMod) : this(mods, currentRoot, offerNoMod, null) { }

    /// <param name="offerNoMod">false while a write waits for a mod: "no mod" isn't an answer then (closing is)</param>
    /// <param name="recent">the folders worked in last, the newest first (the list is filled up with other mods)</param>
    public ChipMenu(IReadOnlyList<LibraryMod> mods, string? currentRoot, bool offerNoMod, IReadOnlyList<string>? recent)
    {
        _mods = mods;
        _currentRoot = currentRoot;
        ShowImageMargin = false;
        ShowCheckMargin = true;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Renderer = new MenuLook();

        _newMod = new ToolStripMenuItem(NewModText) { ForeColor = Theme.Gold };
        // in place: the menu stays open and the item becomes a name box
        _newMod.Click += (_, _) => BeginNewMod();
        Items.Add(_newMod);
        Items.Add(new ToolStripSeparator());

        var shown = Recent(mods, currentRoot, recent);
        _recent.Add(Header(mods.Count > 0 ? "Recent mods" : "No mods yet"));
        _recent.AddRange(shown.Select(m => ModItem(m, muted: m.IsImported)));
        Items.AddRange([.. _recent]);

        _allLine = new ToolStripSeparator();
        _all = new ToolStripMenuItem(AllModsText) { ForeColor = Theme.Text };
        _all.Click += (_, _) => ShowAll();
        if (mods.Count > shown.Count) Items.AddRange([_allLine, _all]);
        else if (offerNoMod) Items.Add(_allLine);
        if (offerNoMod)
        {
            // none: every write asks which mod (or makes one)
            var none = new ToolStripMenuItem(NoModText) { Checked = currentRoot == null, ForeColor = Theme.Text, ToolTipText = "Every save asks which mod, or makes one." };
            if (currentRoot == null) _current = none;
            none.Click += (_, _) => NoModRequested?.Invoke();
            Items.Add(none);
        }
        Fonts();
    }

    /// The mods the list starts with: the current one, then those worked in last, then the library's first ones.
    internal static List<LibraryMod> Recent(IReadOnlyList<LibraryMod> mods, string? currentRoot, IReadOnlyList<string>? recent)
    {
        var order = (currentRoot != null ? new[] { currentRoot } : []).Concat(recent ?? []);
        return [.. order.Select(r => mods.FirstOrDefault(m => PathsEqual.Same(m.Folder, r))).OfType<LibraryMod>()
                        .Concat(mods.OrderBy(m => m.IsImported)).Distinct().Take(RecentCount)];
    }

    /// "All mods…": every mod in place of the recent ones (yours, then imported ones). The menu stays open.
    void ShowAll()
    {
        if (!Items.Contains(_all)) return;
        int at = Items.IndexOf(_recent[0]);
        SuspendLayout();
        foreach (var i in _recent) { _headers.Remove(i); Items.Remove(i); }
        _recent.Clear();
        var own = _mods.Where(m => !m.IsImported).ToList();
        var imported = _mods.Where(m => m.IsImported).ToList();
        if (own.Count > 0) _recent.Add(Header("Your mods"));
        _recent.AddRange(own.Select(m => ModItem(m, muted: false)));
        if (imported.Count > 0) _recent.Add(Header("Imported mods (a save changes that package)"));
        _recent.AddRange(imported.Select(m => ModItem(m, muted: true)));
        foreach (var i in _recent) Items.Insert(at++, i);
        Items.Remove(_all);
        Fonts();
        ResumeLayout(true);
        Reopened?.Invoke();
    }

    /// The list grew in place: it may need to be put again where it was opened.
    internal event Action? Reopened;

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fonts(); }

    /// The headers a little smaller than the items and the current mod in bold, both from the menu's font.
    void Fonts()
    {
        float size = Font.SizeInPoints;
        // Theme's UI fonts add half a point: these come out at size - 0.5 and size
        foreach (var h in _headers) h.Font = Theme.Shared(Theme.FontKind.Ui, Math.Max(6f, size - 1f));
        if (_current != null) _current.Font = Theme.Shared(Theme.FontKind.Ui, Math.Max(6f, size - 0.5f), FontStyle.Bold);
        if (NameBox != null) NameBox.Width = NameBoxWidth();
    }

    int NameBoxWidth() => Math.Max(16 * Metrics.L(this), Width - 2 * Metrics.L(this));

    ToolStripItem Header(string text)
    {
        var h = new ToolStripLabel(text) { ForeColor = Theme.Muted };
        _headers.Add(h);
        return h;
    }

    ToolStripMenuItem ModItem(LibraryMod m, bool muted)
    {
        bool current = _currentRoot != null && PathsEqual.Same(m.Folder, _currentRoot);
        var item = new ToolStripMenuItem((m.Enabled ? "● " : "○ ") + m.Name)
        {
            Checked = current,
            ForeColor = muted ? Theme.Muted : Theme.Text,
            ToolTipText = (m.Enabled ? "On: installed with the others." : "Off: not installed.") + (muted ? " Someone else's package: a save changes that package." : ""),
            Tag = m,
        };
        if (current) _current = item;
        item.Click += (_, _) => Picked?.Invoke(m);
        return item;
    }

    /// A mod was picked.
    public event Action<LibraryMod>? Picked;
    /// "No mod (ask each time)" was picked.
    public event Action? NoModRequested;
    /// "New mod…" was filled in and Enter pressed: the name.
    public event Action<string>? CreateRequested;

    /// The name box "New mod…" opened into (null until then).
    public ToolStripTextBox? NameBox { get; private set; }

    /// A name for a new mod that no mod has yet: "My mod", "My mod 2", …
    public static string SuggestName(IEnumerable<LibraryMod> mods, string stem = "My mod")
    {
        var taken = mods.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(stem)) return stem;
        for (int i = 2; ; i++) if (!taken.Contains($"{stem} {i}")) return $"{stem} {i}";
    }

    /// Turns "New mod…" into a name box, filled in (with <paramref name="name"/>, else a free one) and selected
    /// (typing replaces it). No dialog.
    public void BeginNewMod(string? name = null)
    {
        if (NameBox != null) { NameBox.Focus(); return; }
        int at = Items.IndexOf(_newMod);
        var box = NameBox = new ToolStripTextBox
        {
            Text = name ?? SuggestName(_mods),
            AutoSize = false,
            Width = NameBoxWidth(),
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
            ToolTipText = "Name the new mod, then press Enter. Esc closes.",
            AccessibleName = "New mod name",
        };
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (CommitNewMod()) Close(ToolStripDropDownCloseReason.ItemClicked); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Close(ToolStripDropDownCloseReason.Keyboard); }
        };
        Items.Insert(at, Header("Name for the new mod (Enter makes it):"));
        Fonts();
        Items.Insert(at + 1, box);
        Items.Remove(_newMod);
        if (Visible) { box.Focus(); box.SelectAll(); }
        else box.SelectAll();
    }

    /// Enter in the name box: asks for the mod to be made (true), unless the name is blank.
    public bool CommitNewMod()
    {
        string name = NameBox?.Text.Trim() ?? "";
        if (name.Length == 0) return false;
        CreateRequested?.Invoke(name);
        return true;
    }

    protected override void OnItemClicked(ToolStripItemClickedEventArgs e)
    {
        // "New mod…" and "All mods…" open in place: the base (which closes the menu) isn't called, so the menu stays
        // open, and AutoClose is left as it is (a click elsewhere still closes it)
        if (e.ClickedItem == _newMod) { BeginNewMod(); return; }
        if (e.ClickedItem == _all) { ShowAll(); return; }
        base.OnItemClicked(e);
    }
}
