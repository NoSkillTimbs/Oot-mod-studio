using System.Drawing.Drawing2D;

namespace OotModStudio.Gui.Shell2;

// OWNER: B
/// A section with a 2L header that opens and closes and remembers it (StudioConfig.UiFolds, by Key);
/// AccessibleRole Outline. The header shows a chevron, the title (gold) and a summary on the right (muted); click,
/// Space or Enter opens and closes it. Docked Top or Bottom, its height is the header alone when closed and the
/// header plus <see cref="OpenHeight"/> when open; docked Fill, only the body shows and hides.
public class Fold : Panel
{
    static IDictionary<string, bool>? _store;
    static readonly List<WeakReference<Fold>> Live = [];

    /// Where folds keep their state (MainForm hands it StudioConfig.UiFolds). Folds made before it is known pick
    /// their state up when it arrives.
    public static void UseStore(IDictionary<string, bool> store)
    {
        _store = store;
        List<Fold> folds;
        lock (Live)
        {
            Live.RemoveAll(w => !w.TryGetTarget(out var f) || f.IsDisposed);
            folds = [.. Live.Select(w => w.TryGetTarget(out var f) ? f : null).OfType<Fold>()];
        }
        foreach (var f in folds) f.Load();
    }

    readonly FoldHeader _header;
    string _key = "", _title = "", _summary = "";
    bool _open, _summaryWarn;

    public Fold()
    {
        _header = new FoldHeader(this) { Dock = DockStyle.Top };
        Body = new Panel { Dock = DockStyle.Fill, Visible = false };
        Controls.Add(Body);
        Controls.Add(_header);
        AccessibleRole = AccessibleRole.Outline;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;   // AutoSize follows GetPreferredSize: header, plus the body when open
        lock (Live) Live.Add(new(this));
        FitHeight();
    }

    /// Anything added to the fold itself goes into <see cref="Body"/>: docked beside the header it would push the
    /// header out of the folded height (the Workshop's "Advanced" fold had its tools on top and no header to click)
    /// and show while folded.
    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        var c = e.Control;
        if (c == null || c == _header || c == Body || _header == null || Body == null) return;
        Body.Controls.Add(c);   // moves it out of this collection
        FitHeight();
    }

    /// The header's height, plus the body's when open (what AutoSize and the parent's layout ask for).
    public override Size GetPreferredSize(Size proposedSize)
    {
        int width = proposedSize.Width is > 0 and < int.MaxValue ? proposedSize.Width : Width;
        return new Size(base.GetPreferredSize(proposedSize).Width, WantedHeight(width));
    }

    int WantedHeight(int width) => HeaderHeight + (_open ? OpenHeight?.Invoke() ?? Body.GetPreferredSize(new Size(width, 0)).Height : 0);

    /// The key its state is remembered by ("mods.loadOrder").
    public string Key { get => _key; init { _key = value; Load(); } }

    public bool Open
    {
        get => _open;
        set
        {
            if (_open == value) return;
            _open = value;
            if (_key.Length > 0 && _store != null) _store[_key] = value;
            Apply();
            OnToggled();
        }
    }

    public event Action? Toggled;

    protected void OnToggled() => Toggled?.Invoke();

    /// What the folded section holds.
    public Panel Body { get; }

    /// The gold title in the header. Empty: the fold's Text (callers that set Text still get a title).
    public string Title { get => _title.Length > 0 ? _title : Text ?? ""; set { _title = value; AccessibleName = value; Apply(); } }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (_title.Length > 0) return;
        // the Text stands in for the title, the name read out too (unless the caller named the fold itself)
        if (string.IsNullOrEmpty(AccessibleName) || AccessibleName == _textName) AccessibleName = _textName = Text ?? "";
        Apply();
    }

    string? _textName;

    /// The line at the right of the header ("5 on · 1,204 files · ⚠ 2 clashes").
    public string Summary { get => _summary; set { _summary = value; _header.AccessibleDescription = value; _header.Invalidate(); } }

    /// The summary in the warning colour.
    public bool SummaryWarn { get => _summaryWarn; set { _summaryWarn = value; _header.Invalidate(); } }

    /// The body's height when open (docked Top or Bottom). Null: the body's preferred height.
    public Func<int>? OpenHeight { get; set; }

    /// The header: two lines of text.
    public int HeaderHeight => 2 * Metrics.L(this);

    void Load()
    {
        if (_key.Length == 0 || _store == null || !_store.TryGetValue(_key, out var open) || open == _open) return;
        _open = open;
        Apply();
    }

    void Apply()
    {
        if (_header == null || Body == null) return;   // Text set by the base constructor
        Body.Visible = _open;
        _header.AccessibleName = (_open ? "Close " : "Open ") + Title;
        FitHeight();
        _header.Invalidate();
    }

    void FitHeight()
    {
        if (_header == null || Body == null) return;
        if (_header.Height != HeaderHeight) _header.Height = HeaderHeight;
        if (Dock is DockStyle.Fill) return;
        int h = WantedHeight(Width);
        if (Height != h) Height = h;
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitHeight(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); FitHeight(); }
    protected override void OnLayout(LayoutEventArgs e) { FitHeight(); base.OnLayout(e); }
    protected override void OnDockChanged(EventArgs e) { base.OnDockChanged(e); FitHeight(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) lock (Live) Live.RemoveAll(w => !w.TryGetTarget(out var f) || f == this);
        base.Dispose(disposing);
    }

    /// The painted header: chevron, title, summary. Focusable; an outline button for screen readers.
    sealed class FoldHeader : Control
    {
        readonly Fold _fold;
        bool _hover;

        public FoldHeader(Fold fold)
        {
            _fold = fold;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.OutlineButton;
        }

        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); _fold.Open = !_fold.Open; }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is Keys.Space or Keys.Enter) { e.Handled = true; _fold.Open = !_fold.Open; }
            else if (e.KeyCode == Keys.Right && !_fold.Open) { e.Handled = true; _fold.Open = true; }
            else if (e.KeyCode == Keys.Left && _fold.Open) { e.Handled = true; _fold.Open = false; }
        }
        protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(_hover ? Theme.Surface : Theme.Back);
            int l = Metrics.L(this), s = Metrics.S(this);
            using (var line = new Pen(Theme.Border, Metrics.Px(this, 1))) g.DrawLine(line, 0, 0, Width, 0);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = s + l / 2f, cy = Height / 2f, k = l / 4f;
            using (var gold = new SolidBrush(Theme.Gold))
                g.FillPolygon(gold, _fold.Open ? new PointF[] { new(cx - k, cy - k / 2), new(cx + k, cy - k / 2), new(cx, cy + k * .8f) }
                                               : new PointF[] { new(cx - k / 2, cy - k), new(cx + k * .8f, cy), new(cx - k / 2, cy + k) });
            g.SmoothingMode = SmoothingMode.None;
            const TextFormatFlags mid = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            var title = Theme.Shared(Theme.FontKind.Title, Math.Max(7f, Font.SizeInPoints));
            int x = s + l + s;
            int tw = Math.Min(Math.Max(0, Width - x - s), TextRenderer.MeasureText(g, _fold.Title, title, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width);
            TextRenderer.DrawText(g, _fold.Title, title, new Rectangle(x, 0, tw, Height), Theme.Gold, mid);
            if (_fold.Summary.Length > 0)
                TextRenderer.DrawText(g, _fold.Summary, Font, new Rectangle(x + tw + 2 * s, 0, Math.Max(0, Width - x - tw - 4 * s), Height),
                    _fold.SummaryWarn ? Theme.Warn : Theme.Muted, mid | TextFormatFlags.Right);
            if (Focused)
            {
                using var p = new Pen(Color.FromArgb(160, Theme.Gold), Metrics.Px(this, 1)) { DashStyle = DashStyle.Dot };
                g.DrawRectangle(p, s / 2, s / 2, x + tw, Height - s);
            }
        }
    }
}
