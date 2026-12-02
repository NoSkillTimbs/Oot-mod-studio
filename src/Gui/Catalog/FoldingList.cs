namespace OotModStudio.Gui;

/// A list under a header that folds: "▾ Parts (14 of 14 shown)" with the list below, "▸ …" with it folded away (or
/// cut down to a few rows). One control for every such list: the preview's Parts, the clip lists, the import
/// screen's parts. The host supplies the body (any list control), the caption and the body's height for each state.
public sealed class FoldingList : Panel
{
    readonly Label _header = new() { Dock = DockStyle.Top, Height = 24, Padding = new Padding(0, 5, 0, 0), Font = Theme.UiFont(9f, FontStyle.Bold), Cursor = Cursors.Hand, UseMnemonic = false };
    readonly List<Control> _below = [];
    bool _open, _headerShown = true;

    public FoldingList(Control body, bool open = true)
    {
        Body = body; _open = open;
        Dock = DockStyle.Top;
        body.Dock = DockStyle.Fill;
        Controls.Add(body);
        Controls.Add(_header);
        _header.Click += (_, _) => Open = !Open;
        _madeFont = _header.Font;
    }

    /// The header's font as made here (in points, at 100%), until <see cref="FitToWindow"/> replaces it.
    readonly Font _madeFont;
    Font? _fitted;

    /// A fold made after its window was scaled (the Details' "Files (N)", made when a mod is picked at 150%) had its
    /// header's font in points at 100%: tiny. Once it is in a window, a header still in the font made here takes
    /// the window's scale (<see cref="Theme.FontScale"/>), and its height and top padding follow that font. A header
    /// whose font was changed (by its host, or scaled with the window) keeps what it has.
    void FitToWindow()
    {
        if (!ReferenceEquals(_header.Font, _madeFont) || Theme.FontScale(this) == 1f) return;
        _header.Font = _fitted = Theme.UiFont(this, 9f, FontStyle.Bold);
        int l = Shell2.Metrics.L(_fitted), pad = (int)Math.Round(l * 0.3);   // 5 px over a 17 px line at 100%
        _header.Padding = new Padding(_header.Padding.Left, pad, _header.Padding.Right, 0);
        _header.Height = l + pad + 2;
        Relayout();
    }

    protected override void OnParentChanged(EventArgs e) { base.OnParentChanged(e); FitToWindow(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); FitToWindow(); }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { _madeFont.Dispose(); _fitted?.Dispose(); }
    }

    public Control Body { get; }
    public Label Header => _header;

    /// The header's text for a state, without the arrow ("Parts (3 of 5 shown)").
    public Func<bool, string> Caption { get; set; } = _ => "";
    /// The body's height for a state; 0 hides the body (and what is under it).
    public Func<bool, int> BodyHeight { get; set; } = open => open ? 120 : 0;
    /// False: the host sizes this control itself (it fills a box) and reads <see cref="ContentHeight"/>.
    public bool SizesItself { get; set; } = true;
    /// The arrow is left out while there is nothing to fold (an empty list).
    public Func<bool> CanFold { get; set; } = () => true;

    public bool Open
    {
        get => _open;
        set { if (_open == value) return; _open = value; Relayout(); OpenChanged?.Invoke(); }
    }

    /// Without a header the list is always open (it fills a tab page whose caption carries the count).
    public bool HeaderShown
    {
        get => _headerShown;
        set { _headerShown = value; _header.Visible = value; if (!value) _open = true; Relayout(); }
    }

    public event Action? OpenChanged;
    /// Raised after every <see cref="Relayout"/> (the host of a control that doesn't size itself follows it).
    public event Action? Relaid;

    /// Adds a control under the list (a note, a row of buttons), shown only while the list is.
    public void AddBelow(Control c)
    {
        c.Dock = DockStyle.Bottom;
        _below.Add(c);
        Controls.Add(c);
        c.SendToBack();   // docks before the body, so it keeps its height at the bottom
        Relayout();
    }

    /// Header + body + what is under it, for the current state.
    public int ContentHeight { get; private set; }

    /// Call after the body's rows or the counts in the caption changed.
    public void Relayout()
    {
        int body = Math.Max(0, BodyHeight(_open));
        bool show = body > 0;
        string text = Caption(_open);
        _header.Text = CanFold() ? $"{(_open ? "▾" : "▸")} {text}" : text;
        Body.Visible = show;
        foreach (var c in _below) c.Visible = show;
        ContentHeight = (_headerShown ? _header.Height : 0) + (show ? body + _below.Sum(c => c.Height) : 0) + Padding.Vertical;
        if (SizesItself && Dock != DockStyle.Fill && Height != ContentHeight) Height = ContentHeight;
        Relaid?.Invoke();
    }

    /// Height of <paramref name="rows"/> rows clamped to [min, max], plus a list's own border.
    public static int Rows(int rows, int min, int max, int rowHeight, int chrome = 4) => Math.Clamp(rows, min, max) * rowHeight + chrome;
}
