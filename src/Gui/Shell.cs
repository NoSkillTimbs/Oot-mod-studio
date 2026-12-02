using System.Drawing.Drawing2D;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

// Sizes follow the one spacing rule (Shell2.Metrics): L is a line of text, S
// half of it. Each control sizes itself only in OnLayout, OnFontChanged, OnDpiChangedAfterParent and after
// ScaleControl, so the window's AutoScale pass can't scale it twice.

/// Top navigation: centered section names, the active one raised like a tab cut into the header.
/// Switching is instant (sections are changed constantly, so no animation). Two lines of its title font tall.
public sealed class HeaderTabs : Control
{
    readonly List<string> _items = [];
    int _selected, _hover = -1;
    Rectangle[] _rects = [];

    public event Action<int>? SelectedChanged;

    public HeaderTabs()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Dock = DockStyle.Top;
        Font = Theme.StudioLook ? Theme.TitleFont(11.5f) : Theme.TitleFont(13f);
        TabStop = true;
        AccessibleRole = AccessibleRole.PageTabList;
        AccessibleName = "Sections";
        Fit();
    }

    public void SetItems(IEnumerable<string> names) { _items.Clear(); _items.AddRange(names); Arrange(); Invalidate(); }

    public IReadOnlyList<string> Items => _items;

    /// Width kept free at the right end for controls placed there (the game button); the tabs centre in the rest.
    /// (The caption buttons, when shown, take their own room right of it: <see cref="CaptionReserve"/>.)
    public int RightReserve { get; set { field = value; if (_items.Count > 0) Arrange(); Invalidate(); } }

    // ---- the window's own frame (1.5.2, WindowFrame.cs, MainForm.Frame.cs): minimize, maximize/restore and close in
    // the banner's top-right corner, in the band's ink. The window decides what each point is (FrameHit); the banner
    // passes the caption, the buttons and the top resize strip on to it.

    /// Draws minimize, maximize/restore and close at the right end (the window draws its own frame).
    public bool CaptionButtons
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (_items.Count > 0) Arrange();
            Invalidate();
            OnResize(EventArgs.Empty);   // what is placed from the banner's width (the game button) moves with them
        }
    }

    /// The window is maximized: the middle button restores.
    public bool Maximized { get; set { if (field == value) return; field = value; InvalidateCaptions(); } }

    /// The button under the mouse, and the one pressed on (the window follows the mouse over them).
    internal WindowFrame.Part CaptionHot { get; set { if (field == value) return; field = value; InvalidateCaptions(); CaptionTipFollow(value); } }
    internal WindowFrame.Part CaptionPressed { get; set { if (field == value) return; field = value; InvalidateCaptions(); } }

    /// The width the caption buttons take at the right end (0 when they are not shown).
    public int CaptionReserve => CaptionButtons ? 3 * WindowFrame.ButtonWidth(Height) : 0;

    /// Where the caption buttons are, in the banner's coordinates.
    internal WindowFrame.Buttons Captions => WindowFrame.Layout(Width, Height, WindowFrame.ButtonWidth(Height));

    /// What can be clicked in the banner (the arrows, the sections, the gear, and the controls in it: search, the
    /// game button), in the banner's coordinates: only the room around them is the window's caption.
    internal IReadOnlyList<Rectangle> Live
    {
        get
        {
            var live = new List<Rectangle>();
            if (_prev.Width > 0) live.Add(_prev);
            if (_next.Width > 0) live.Add(_next);
            live.AddRange(_rects.Where(r => !r.IsEmpty));
            foreach (Control c in Controls) if (c.Visible) live.Add(c.Bounds);
            return live;
        }
    }

    /// The window's own frame: what a point on the screen is to the window (WindowFrame.HitTest). A point of the
    /// banner that isn't the window's client area (the caption, a caption button, the top resize strip) is passed on
    /// to the window. Null: the banner is all client (Windows' own title bar).
    internal Func<Point, int>? FrameHit { get; set; }

    void InvalidateCaptions() { if (CaptionButtons) Invalidate(Captions.All); }

    /// What a caption button does when a screen reader or UI Automation presses it (the window posts the same
    /// WM_SYSCOMMAND a click does).
    internal Action<WindowFrame.Part>? CaptionAction { get; set; }

    /// A caption button's name, as Windows names its own ("Restore Down" when maximized).
    internal string CaptionName(WindowFrame.Part p) => p switch
    {
        WindowFrame.Part.Min => "Minimize",
        WindowFrame.Part.Max => Maximized ? "Restore Down" : "Maximize",
        WindowFrame.Part.Close => "Close",
        _ => "",
    };

    // the caption buttons are non-client to Windows (the window answers HTMINBUTTON…), so the banner's ToolTip never
    // sees the mouse over them: their tooltip is shown by hand, half a second after the mouse settles on one
    readonly OwnedToolTip _captionTip = new();
    readonly System.Windows.Forms.Timer _captionTipWait = new() { Interval = 500 };
    WindowFrame.Part _captionTipFor;

    void CaptionTipFollow(WindowFrame.Part hot)
    {
        if (hot == _captionTipFor) return;
        _captionTipFor = hot;
        _captionTipWait.Stop();
        if (IsHandleCreated) _captionTip.Hide(this);
        if (hot == WindowFrame.Part.None || !CaptionButtons) return;
        if (_captionTipWait.Tag == null)
        {
            _captionTipWait.Tag = this;
            _captionTipWait.Tick += (_, _) =>
            {
                _captionTipWait.Stop();
                if (_captionTipFor == WindowFrame.Part.None || !IsHandleCreated || !Visible) return;
                var r = Captions.Of(_captionTipFor);
                _captionTip.Show(CaptionName(_captionTipFor), this, r.Left, r.Bottom + Metrics.S(this) / 2, 4000);
            };
        }
        _captionTipWait.Start();
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new HeaderAccessible(this);

    /// The banner to screen readers and UI Automation: a tab list with a tab per section, and the window's three
    /// caption buttons as push buttons (Narrator and Inspect found none of them).
    sealed class HeaderAccessible(HeaderTabs owner) : ControlAccessibleObject(owner)
    {
        static readonly WindowFrame.Part[] Parts = [WindowFrame.Part.Min, WindowFrame.Part.Max, WindowFrame.Part.Close];
        int Buttons => owner.CaptionButtons ? 3 : 0;
        public override AccessibleRole Role => AccessibleRole.PageTabList;
        public override int GetChildCount() => owner._items.Count + Buttons;
        public override AccessibleObject? GetChild(int index) =>
            index < 0 ? null :
            index < owner._items.Count ? new TabPart(owner, this, index) :
            index - owner._items.Count < Buttons ? new CaptionPart(owner, this, Parts[index - owner._items.Count]) : null;
        public override AccessibleObject? GetSelected() => owner._selected < owner._items.Count ? GetChild(owner._selected) : null;
        public override AccessibleObject? HitTest(int x, int y)
        {
            var p = owner.PointToClient(new Point(x, y));
            if (owner.CaptionButtons) for (int i = 0; i < 3; i++) if (owner.Captions.Of(Parts[i]).Contains(p)) return GetChild(owner._items.Count + i);
            int t = Array.FindIndex(owner._rects, r => r.Contains(p));
            return t >= 0 ? GetChild(t) : base.HitTest(x, y);
        }
    }

    sealed class TabPart(HeaderTabs owner, AccessibleObject parent, int index) : AccessibleObject
    {
        public override AccessibleObject Parent => parent;
        public override AccessibleRole Role => AccessibleRole.PageTab;
        public override string Name => owner._items[index];
        public override string? Description => owner.TipOf(index);
        public override string DefaultAction => "Switch";
        public override string? KeyboardShortcut => index < 9 ? $"Ctrl+{index + 1}" : null;
        public override AccessibleStates State => AccessibleStates.Selectable | AccessibleStates.Focusable | (owner._selected == index ? AccessibleStates.Selected : 0);
        public override Rectangle Bounds => index < owner._rects.Length ? owner.RectangleToScreen(owner._rects[index]) : Rectangle.Empty;
        public override void DoDefaultAction() => owner.Selected = index;
    }

    sealed class CaptionPart(HeaderTabs owner, AccessibleObject parent, WindowFrame.Part part) : AccessibleObject
    {
        public override AccessibleObject Parent => parent;
        public override AccessibleRole Role => AccessibleRole.PushButton;
        public override string Name => owner.CaptionName(part);
        public override string DefaultAction => "Press";
        public override AccessibleStates State => AccessibleStates.Focusable | (owner.CaptionHot == part ? AccessibleStates.HotTracked : 0);
        public override Rectangle Bounds => owner.RectangleToScreen(owner.Captions.Of(part));
        public override void DoDefaultAction() => owner.CaptionAction?.Invoke(part);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x0084;
        if (m.Msg == WM_NCHITTEST && FrameHit is { } hit)
        {
            long lp = (long)m.LParam;
            var screen = new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
            if (hit(screen) != WindowFrame.HTCLIENT) { m.Result = WindowFrame.HTTRANSPARENT; return; }
        }
        base.WndProc(ref m);
    }

    /// Minimize, maximize/restore and close: the glyphs in the band's ink (white on red for Close under the mouse,
    /// as Windows draws it), a wash of the ink under the mouse and a deeper one pressed.
    void PaintCaptionButtons(Graphics g)
    {
        if (!CaptionButtons) return;
        var b = Captions;
        var ink = Theme.StudioLook ? Theme.BandInk : Theme.Text;
        bool outlined = Theme.StudioLook && Theme.BandOutlined;
        float a = Math.Max(7f, Height * 0.2f), pw = Math.Max(1f, Height / 40f);
        var was = g.SmoothingMode;
        foreach (var part in new[] { WindowFrame.Part.Min, WindowFrame.Part.Max, WindowFrame.Part.Close })
        {
            var r = b.Of(part);
            bool hot = CaptionHot == part, down = CaptionPressed == part && hot;
            var glyph = ink;
            if (part == WindowFrame.Part.Close && (hot || down))
            {
                using (var red = new SolidBrush(down ? Color.FromArgb(148, 32, 22) : Color.FromArgb(196, 43, 28))) g.FillRectangle(red, r);
                glyph = Color.White;
            }
            else if (hot || down) using (var w = new SolidBrush(Color.FromArgb(down ? 70 : 38, ink))) g.FillRectangle(w, r);
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, h = a / 2f;
            var lines = new List<PointF[]>();
            switch (part)
            {
                case WindowFrame.Part.Min:
                    lines.Add([new(cx - h, cy), new(cx + h, cy)]);
                    break;
                case WindowFrame.Part.Max when Maximized:
                    float d = a * 0.22f;
                    var front = new RectangleF(cx - h, cy - h + d, a - d, a - d);
                    lines.Add([new(front.Left, front.Top), new(front.Right, front.Top), new(front.Right, front.Bottom), new(front.Left, front.Bottom), new(front.Left, front.Top)]);
                    lines.Add([new(front.Left + d, front.Top), new(front.Left + d, cy - h), new(cx + h, cy - h), new(cx + h, front.Bottom - d), new(front.Right, front.Bottom - d)]);
                    break;
                case WindowFrame.Part.Max:
                    lines.Add([new(cx - h, cy - h), new(cx + h, cy - h), new(cx + h, cy + h), new(cx - h, cy + h), new(cx - h, cy - h)]);
                    break;
                default:
                    lines.Add([new(cx - h, cy - h), new(cx + h, cy + h)]);
                    lines.Add([new(cx + h, cy - h), new(cx - h, cy + h)]);
                    break;
            }
            // the square glyphs on whole pixels (crisp), the cross smoothed
            g.SmoothingMode = part == WindowFrame.Part.Close ? System.Drawing.Drawing2D.SmoothingMode.AntiAlias : System.Drawing.Drawing2D.SmoothingMode.None;
            if (outlined && !(part == WindowFrame.Part.Close && (hot || down)))   // Dark's metal: the ink outlined in black
                using (var o = new Pen(Color.Black, pw + 2f) { LineJoin = LineJoin.Miter, StartCap = LineCap.Square, EndCap = LineCap.Square })
                    foreach (var l in lines) g.DrawLines(o, l);
            using (var p = new Pen(glyph, pw) { LineJoin = LineJoin.Miter, StartCap = LineCap.Square, EndCap = LineCap.Square })
                foreach (var l in lines) g.DrawLines(p, l);
        }
        g.SmoothingMode = was;
    }

    public int Selected
    {
        get => _selected;
        set
        {
            if (value < 0 || value >= _items.Count || value == _selected) return;
            _selected = value;
            AccessibleDescription = _items[value];
            if (Fitted == TabFit.IconsAndPicked) Arrange();   // the picked section shows its name
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.Selection, value);
            SelectedChanged?.Invoke(value);
        }
    }

    int Gap => 2 * Metrics.S(this);   // the least room either side of a name

    // ---- the Studio design (canvas "OoT Mod Studio – Hyrule Ornaments"): the carved band (Hyrule: the
    // trim's gradient; Dark: a rigid see-through blue metal plate with white, black-outlined ink), the app icon and
    // name, then ‹ the sections › (the arrows step one section and stop at the ends), the picked section a recessed
    // dark tab, and at the right the search (a magnifier that opens into a box) and the Settings gear. Switching is
    // instant; the page underneath fades (PageFade).

    /// The brand's text at the bar's left end.
    const string Brand = "OOT MOD STUDIO";
    Font BrandFont => Theme.Shared(this, Theme.FontKind.Title, 9f);
    Font? _bold;
    Font BoldFont => _bold != null && _bold.Size == Font.Size ? _bold : _bold = new Font(Font, FontStyle.Bold);
    Bitmap? _icon;

    /// The app icon at the bar's scale.
    Bitmap? Icon32
    {
        get
        {
            int side = IconSide;
            if (_icon != null && _icon.Width == side) return _icon;
            _icon?.Dispose(); _icon = null;
            if (MainForm.AppIcon is not { } ico) return null;
            try { using var sized = new Icon(ico, side, side); _icon = sized.ToBitmap(); } catch (ArgumentException) { }
            return _icon;
        }
    }

    int IconSide => (int)Math.Round(Height * 0.56);

    /// The room the brand takes at the left (icon, name, a gap): 0 in the gold-framed design.
    int BrandWidth => Theme.StudioLook ? 2 * Metrics.S(this) + IconSide + Metrics.S(this) + TextRenderer.MeasureText(Brand, BrandFont).Width + 2 * Metrics.S(this) : 0;

    /// The brand without its name (the app icon alone), for a banner too narrow for every section's name.
    int BrandIconWidth => Theme.StudioLook ? 2 * Metrics.S(this) + IconSide + 2 * Metrics.S(this) : 0;

    /// How the sections fit (every section always shows, there is no overflow):
    /// Names: every name; NamesNoBrand: every name, the brand's text left out; IconsAndPicked: icons, the picked
    /// section's name beside its icon; Icons: icons only. The tooltips name each section and its Ctrl+N key.
    public enum TabFit { Names, NamesNoBrand, IconsAndPicked, Icons }

    /// How the sections fit now.
    public TabFit Fitted { get; private set; }

    bool BrandNameShown => Fitted == TabFit.Names;

    /// The section's icon (Segoe Fluent Icons / Segoe MDL2 Assets), or null for one with none.
    internal static string? IconOf(string section) => section switch
    {
        "Mods" => "\uEA86",          // puzzle piece
        "Characters" => "\uE77B",    // person
        "Items" => "\uEA18",         // shield
        "Audio" => "\uE8D6",         // music note
        "Schedules" => "\uE787",     // calendar
        "Files" => "\uE8B7",         // folder
        "Settings" => "\uE713",      // gear
        _ => null,
    };

    static string? _iconFamily;
    /// The icon font: Segoe Fluent Icons (Windows 11), else Segoe MDL2 Assets (Windows 10), else none (the first
    /// two letters of the name stand in).
    internal static string? IconFamily
    {
        get
        {
            if (_iconFamily != null) return _iconFamily.Length == 0 ? null : _iconFamily;
            using var installed = new System.Drawing.Text.InstalledFontCollection();
            var names = installed.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _iconFamily = names.Contains("Segoe Fluent Icons") ? "Segoe Fluent Icons" : names.Contains("Segoe MDL2 Assets") ? "Segoe MDL2 Assets" : "";
            return _iconFamily.Length == 0 ? null : _iconFamily;
        }
    }

    Font? _iconFont;
    Font? IconFont
    {
        get
        {
            if (IconFamily is not { } fam) return null;
            float px = Math.Max(10f, Height * 0.36f);
            if (_iconFont != null && Math.Abs(_iconFont.Size - px) < .01f) return _iconFont;
            _iconFont?.Dispose();
            return _iconFont = new Font(fam, px, FontStyle.Regular, GraphicsUnit.Pixel);
        }
    }

    /// The width of a section drawn as its icon alone.
    int IconTabWidth => (int)Math.Round(Height * (Theme.StudioLook ? 0.95 : 1.1));

    /// The section is drawn as its icon (no name) at this fit.
    bool IconOnly(int i) => Fitted == TabFit.Icons || Fitted == TabFit.IconsAndPicked && i != _selected;

    /// The section shows its icon beside its name (the picked one when the others are icons).
    bool IconAndName(int i) => Fitted == TabFit.IconsAndPicked && i == _selected;

    /// The section shown as an icon at the right end instead of a name (Settings: the gear); -1: none.
    public int IconIndex { get; set { field = value; if (_items.Count > 0) Arrange(); Invalidate(); } } = -1;

    /// The last section the arrows reach (the gear's section is reached by the gear).
    int LastNamed => IconIndex == _items.Count - 1 ? _items.Count - 2 : _items.Count - 1;

    /// The search control placed at the right end, left of the gear (Studio design; hidden otherwise). It keeps
    /// its own width (it opens and closes); the bar places its right edge.
    public Control? Search { get; set { field = value; if (value != null && !Controls.Contains(value)) Controls.Add(value); if (_items.Count > 0) Arrange(); } }

    /// Where the search's right edge goes, and how far left it may open (the end of the names).
    public int SearchRight { get; private set; }
    public int NamesRight { get; private set; }
    public event Action? SearchPlaced;

    Rectangle _prev, _next;
    /// Where the sections sit, and where the brand ends (tests). Prev and Next are the group's left and right edges,
    /// no wider than a line: the ‹ › arrows are gone (Alt+← / Alt+→ step back and forward; every section
    /// always shows).
    internal (Rectangle Prev, Rectangle Next, IReadOnlyList<Rectangle> Tabs, int BrandRight) Placed => (_prev, _next, _rects, BrandNameShown ? BrandWidth : BrandIconWidth);
    const int HoverPrev = -2, HoverNext = -3;
    readonly OwnedToolTip _tip = new() { InitialDelay = 500 };
    int _tipFor = int.MinValue;

    bool CanPrev => _selected > 0 && _selected <= LastNamed;
    bool CanNext => _selected < LastNamed;

    /// 2.0 × the title font's line (2.4 in the Studio design).
    void Fit()
    {
        int h = Theme.StudioLook ? (int)Math.Round(2.4 * Metrics.L(this)) : 2 * Metrics.L(this);
        if (Height != h) Height = h;
    }

    /// The narrowest the header can be with every name and its least padding, plus the reserve at the right.
    public override Size GetPreferredSize(Size proposedSize)
    {
        int s = Metrics.S(this);
        int text = _items.Sum(t => TextRenderer.MeasureText(t, Font).Width + Gap);
        return new Size(s + BrandWidth + text + RightReserve + CaptionReserve + s, Height);
    }

    void Arrange()
    {
        var text = _items.Select(t => TextRenderer.MeasureText(t, BoldFont).Width).ToArray();
        int s = Metrics.S(this);
        if (Search != null && !Search.Visible) Search.Visible = true;   // both designs: the command palette (Ctrl+K)
        int icon = IconTabWidth;
        if (Theme.StudioLook)
        {
            int h = Height;
            _rects = new Rectangle[_items.Count];
            int names = Math.Max(1, _items.Count - (IconIndex >= 0 ? 1 : 0));
            int right = Width - RightReserve - CaptionReserve;
            int gear = IconIndex >= 0 ? h : 0;
            int searchW = Search?.Height ?? 0;   // the closed search: a round button
            int namesW = text.Where((_, i) => i != IconIndex).Sum();
            int end = right - gear - searchW - 2 * s;   // the sections stop here: never under the search or the gear
            int picked = _selected >= 0 && _selected < text.Length && _selected != IconIndex ? text[_selected] : 0;
            // the widest fit that leaves every section in view: names, then names without the brand's
            // name, then icons with the picked section's name, then icons alone
            int Need(TabFit f) => f switch
            {
                TabFit.Names or TabFit.NamesNoBrand => namesW + names * Gap,
                TabFit.IconsAndPicked => names * icon + picked + s,
                _ => names * icon,
            };
            int BrandAt(TabFit f) => f == TabFit.Names ? BrandWidth : BrandIconWidth;
            Fitted = new[] { TabFit.Names, TabFit.NamesNoBrand, TabFit.IconsAndPicked }.FirstOrDefault(f => Need(f) <= end - BrandAt(f), TabFit.Icons);
            int left = BrandAt(Fitted);
            int WidthOf(int i) => IconOnly(i) ? icon : IconAndName(i) ? icon + text[i] + s : text[i];
            int content = Enumerable.Range(0, _items.Count).Where(i => i != IconIndex).Sum(WidthOf);
            int padA = Fitted is TabFit.Names or TabFit.NamesNoBrand ? Math.Clamp((end - left - content) / names, Gap, 3 * s) : 0;
            // the sections centred on the banner; a narrow window slides them right of the brand, and they never
            // reach the search (closed) or the gear
            int group = content + names * padA;
            int x = Math.Max(left, Math.Min((Width - group) / 2, end - group));
            _prev = new Rectangle(x, 0, 0, h);
            for (int i = 0; i < _items.Count; i++)
            {
                if (i == IconIndex) continue;
                int w = WidthOf(i) + padA;
                _rects[i] = new Rectangle(x, 0, w, h); x += w;
            }
            _next = new Rectangle(x, 0, 0, h);
            NamesRight = x + s;
            if (IconIndex >= 0 && IconIndex < _items.Count) { _rects[IconIndex] = new Rectangle(right - h, 0, h, h); right -= h; }
            SearchRight = right - s;
            SearchPlaced?.Invoke();
            return;
        }
        _prev = _next = Rectangle.Empty;
        // a narrow window: the tabs give up padding, then show their icons (the picked one with its name), rather
        // than push the last one under the game button
        text = _items.Select(t => TextRenderer.MeasureText(t, Font).Width).ToArray();
        int search = Search != null ? Search.Height + s : 0;   // the palette's magnifier, right of the tabs
        int room = Width - RightReserve - CaptionReserve - search - 2 * s;
        int pickedW = _selected >= 0 && _selected < text.Length ? text[_selected] : 0;
        Fitted = text.Sum() + text.Length * Gap <= room ? TabFit.Names
               : text.Length * icon + pickedW + s <= room ? TabFit.IconsAndPicked : TabFit.Icons;
        var widths = Enumerable.Range(0, text.Length).Select(i => IconOnly(i) ? icon : IconAndName(i) ? icon + text[i] + s : text[i]).ToArray();
        int pad = Fitted == TabFit.Names ? Math.Clamp((room - widths.Sum()) / Math.Max(1, text.Length), Gap, 5 * s) : 0;
        widths = widths.Select(w => w + pad).ToArray();
        int total = widths.Sum(), x0 = Math.Max(s, (Width - RightReserve - CaptionReserve - search - total) / 2);
        int top = Math.Max(2, s / 2);
        _rects = new Rectangle[_items.Count];
        for (int i = 0; i < _items.Count; i++) { _rects[i] = new Rectangle(x0, top, widths[i], Height - top); x0 += widths[i]; }
        NamesRight = x0 + s;
        SearchRight = Width - RightReserve - CaptionReserve - s;
        SearchPlaced?.Invoke();
    }

    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Fit(); if (_items.Count > 0) Arrange(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); _bold = null; Fit(); if (_items.Count > 0) Arrange(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Fit(); }
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { base.ScaleControl(factor, specified); Fit(); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); if (_items.Count > 0) Arrange(); }

    int HitAt(Point p)
    {
        if (_prev.Contains(p)) return HoverPrev;
        if (_next.Contains(p)) return HoverNext;
        return Array.FindIndex(_rects, r => r.Contains(p));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitAt(e.Location);
        if (h != _hover)
        {
            _hover = h;
            bool live = h >= 0 || h == HoverPrev && CanPrev || h == HoverNext && CanNext;
            Cursor = live ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        if (h != _tipFor)
        {
            _tipFor = h;
            _tip.SetToolTip(this, h >= 0 && h < _items.Count ? TipOf(h) : "");
        }
    }

    /// A section's tooltip: its name and its key ("Characters (Ctrl+2)"); an icon-only section is known by it.
    internal string TipOf(int i) => i < 9 ? $"{_items[i]} (Ctrl+{i + 1})" : _items[i];

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        int h = HitAt(e.Location);
        // the arrows step one section and stop at the ends (Mods, Files): past the end they do nothing
        if (h == HoverPrev) { if (CanPrev) Selected = _selected - 1; return; }
        if (h == HoverNext) { if (CanNext) Selected = _selected + 1; return; }
        if (h >= 0) Selected = h;
        Focus();
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Home or Keys.End || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_items.Count == 0) return;
        if (e.KeyCode == Keys.Left) Selected = (_selected + _items.Count - 1) % _items.Count;
        if (e.KeyCode == Keys.Right) Selected = (_selected + 1) % _items.Count;
        if (e.KeyCode == Keys.Home) Selected = 0;
        if (e.KeyCode == Keys.End) Selected = _items.Count - 1;
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    void PaintStudioLook(Graphics g)
    {
        if (Sky.On) Sky.PaintBehind(this, g);   // Dark: the metal is see-through
        Theme.PaintBand(g, ClientRectangle);
        int s = Metrics.S(this);
        // the brand: the app icon, then the name in the band's ink
        int ix = 2 * s, side = IconSide;
        if (Icon32 is { } icon) g.DrawImage(icon, new Rectangle(ix, (Height - side) / 2, side, side));
        if (BrandNameShown)
            Theme.BandText(g, Brand, BrandFont, new Rectangle(ix + side + s, 0, BrandWidth, Height), Theme.BandInk,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        // ‹ and ›: greyed and inert at the ends
        float pw = Math.Max(2f, Metrics.Px(this, 2.4f));
        void Arrow(Rectangle r, bool enabled, bool hovered, int dir)
        {
            if (hovered && enabled) using (var w = new SolidBrush(Color.FromArgb(36, Theme.BandInk))) g.FillRectangle(w, r.X + 2, r.Y + s / 2, r.Width - 4, r.Height - s);
            float a = Metrics.Px(this, 6.5f), cx = r.X + r.Width / 2f, cy = r.Height / 2f;
            PointF[] pts = [new(cx + dir * a * .5f, cy - a), new(cx - dir * a * .5f, cy), new(cx + dir * a * .5f, cy + a)];
            Theme.BandLines(g, pts, pw, enabled ? 255 : 80);
        }
        if (_prev.Width > 0) Arrow(_prev, CanPrev, _hover == HoverPrev, 1);
        if (_next.Width > 0) Arrow(_next, CanNext, _hover == HoverNext, -1);
        for (int i = 0; i < _rects.Length; i++)
        {
            var r = _rects[i];
            bool sel = i == _selected, hov = i == _hover;
            if (sel) Theme.PaintRecess(g, r, this);
            else if (hov) using (var w = new SolidBrush(Color.FromArgb(30, Theme.BandInk))) g.FillRectangle(w, r.X, r.Y + s / 2, r.Width, r.Height - s);
            if (i == IconIndex) { Gear(g, r, sel ? Theme.Gold : Theme.BandInk, pw * .75f, !sel); continue; }
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            if (IconOnly(i) || IconAndName(i))
            {
                PaintIconTab(g, i, r, sel, onBand: true);
                continue;
            }
            if (sel) TextRenderer.DrawText(g, _items[i], BoldFont, r, Theme.Gold, flags);
            else Theme.BandText(g, _items[i], Font, r, Theme.BandInk, flags);
        }
        if (Focused && _selected < _rects.Length)
        {
            var r = _rects[_selected];
            int k = Metrics.Px(this, 6);
            using var p = new Pen(Color.FromArgb(140, Theme.Text)) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(p, r.X + k, r.Y + k, r.Width - 2 * k, r.Height - 2 * k);
        }
        PaintCaptionButtons(g);
    }

    /// A section as its icon, or its icon and name (the picked one when the others are icons). Without an icon font
    /// the first two letters stand in.
    void PaintIconTab(Graphics g, int i, Rectangle r, bool sel, bool onBand, Color? plain = null)
    {
        int s = Metrics.S(this), icon = IconTabWidth;
        string glyph = IconOf(_items[i]) is { } gl && IconFont != null ? gl : _items[i][..Math.Min(2, _items[i].Length)];
        var font = IconFont is { } f && IconOf(_items[i]) != null ? f : BoldFont;
        var color = plain ?? (sel ? Theme.Gold : Theme.BandInk);
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        bool both = IconAndName(i);
        int iconW = both ? icon : r.Width;
        var ir = new Rectangle(both ? r.X + (r.Width - (icon + TextRenderer.MeasureText(_items[i], BoldFont).Width + s)) / 2 : r.X, r.Y, iconW, r.Height);
        if (onBand && !sel) Theme.BandText(g, glyph, font, ir, color, flags);
        else TextRenderer.DrawText(g, glyph, font, ir, color, flags);
        if (!both) return;
        var tr = new Rectangle(ir.Right, r.Y, r.Right - ir.Right, r.Height);
        var tf = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        if (onBand && !sel) Theme.BandText(g, _items[i], Font, tr, color, tf);
        else TextRenderer.DrawText(g, _items[i], sel ? BoldFont : Font, tr, color, tf);
    }

    /// The settings icon: a toothed ring around a hole (outlined in the band's style when it sits on the band).
    static void Gear(Graphics g, Rectangle r, Color c, float pw, bool onBand)
    {
        float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, ro = r.Height * .22f, ri = ro * .62f;
        using var path = new GraphicsPath();
        var pts = new List<PointF>();
        for (int i = 0; i < 16; i++)
        {
            double a0 = (i * 22.5 - 6) * Math.PI / 180, a1 = (i * 22.5 + 6) * Math.PI / 180;
            float rr = i % 2 == 0 ? ro : ro * .78f;
            pts.Add(new PointF(cx + rr * (float)Math.Cos(a0), cy + rr * (float)Math.Sin(a0)));
            pts.Add(new PointF(cx + rr * (float)Math.Cos(a1), cy + rr * (float)Math.Sin(a1)));
        }
        path.AddPolygon(pts.ToArray());
        path.AddEllipse(cx - ri / 2, cy - ri / 2, ri, ri);
        if (onBand && Theme.BandOutlined) using (var o = new Pen(Color.Black, pw + 2f) { LineJoin = LineJoin.Round }) g.DrawPath(o, path);
        using var p = new Pen(c, pw) { LineJoin = LineJoin.Round };
        g.DrawPath(p, path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (Theme.StudioLook) { if (_rects.Length != _items.Count || _prev.IsEmpty) Arrange(); PaintStudioLook(g); return; }
        using (var bg = new LinearGradientBrush(ClientRectangle, Theme.HeaderTop, Theme.HeaderBottom, 90f)) g.FillRectangle(bg, ClientRectangle);
        int rule = Metrics.Px(this, 3);
        using (var line = Theme.GoldPen(new RectangleF(0, Height - rule, Width, rule), rule, 0f)) g.DrawLine(line, 0, Height - rule / 2f - 0.5f, Width, Height - rule / 2f - 0.5f);
        for (int i = 0; i < _rects.Length; i++)
        {
            var r = _rects[i];
            bool sel = i == _selected, hov = i == _hover;
            if (sel)
            {
                using var path = RoundedTop(r, Metrics.Px(this, 6));
                using var b = new LinearGradientBrush(r, Theme.TabActiveTop, Theme.Back, 90f);
                g.FillPath(b, path);
                using var p = Theme.GoldPen(this, r, 2.4f, 90f);
                g.DrawPath(p, path);
                // open the bottom edge into the content below (the context bar's Back fill)
                using var cover = new SolidBrush(Theme.Back);
                int edge = Metrics.Px(this, 2);
                g.FillRectangle(cover, r.X + edge, Height - rule - 1, r.Width - 2 * edge, rule + 2);
            }
            var color = sel ? Theme.Gold : hov ? Theme.Text : Theme.Muted;
            if (IconOnly(i) || IconAndName(i)) { PaintIconTab(g, i, r, sel, onBand: false, color); continue; }
            TextRenderer.DrawText(g, _items[i], Font, r, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        if (Focused && _selected < _rects.Length)
        {
            var r = _rects[_selected];
            int k = Metrics.Px(this, 6);
            using var p = new Pen(Color.FromArgb(120, Theme.Gold)) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(p, r.X + k, r.Y + k, r.Width - 2 * k, r.Height - 2 * k - rule);
        }
        PaintCaptionButtons(g);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _captionTipWait.Dispose(); _captionTip.Dispose(); _tip.Dispose(); _iconFont?.Dispose(); _icon?.Dispose(); _bold?.Dispose(); }
        base.Dispose(disposing);
    }

    static GraphicsPath RoundedTop(Rectangle r, int rad)
    {
        var p = new GraphicsPath();
        p.AddLine(r.Left, r.Bottom, r.Left, r.Top + rad);
        p.AddArc(r.Left, r.Top, rad * 2, rad * 2, 180, 90);
        p.AddArc(r.Right - rad * 2 - 1, r.Top, rad * 2, rad * 2, 270, 90);
        p.AddLine(r.Right - 1, r.Top + rad, r.Right - 1, r.Bottom);
        return p;
    }
}

/// The game picker at the right end of the header: which game the whole app edits ("Ocarina of Time · Switch 2 ▾").
/// Clicking opens a menu of the games; the app keeps its tabs and layout, their contents follow the game.
/// Sized from its own two lines of text (the game in Font, the platform in SmallFont).
public sealed class GameButton : Control
{
    bool _hover, _down;
    Font? _small;
    bool _ownsSmall;              // only a font made here is disposed here
    float _smallRatio = 8.5f / 9.5f;   // the platform line's size to the game line's: kept when Font changes (DPI)

    public string Game { get => field ?? ""; set { field = value; AccessibleName = $"Game: {value}"; Fit(); Invalidate(); } }
    public string Platform { get => field ?? ""; set { field = value; AccessibleDescription = value; Fit(); Invalidate(); } }

    /// The platform line's font (the game's name uses Font). It keeps its size to Font's: when Font changes (a move
    /// to a screen of another DPI scales it) the platform line is scaled with it. A font given here is never disposed
    /// by the button.
    public Font SmallFont
    {
        get { if (_small == null) { _small = new Font(Theme.Family, Font.Size * _smallRatio); _ownsSmall = true; } return _small; }
        set
        {
            if (_ownsSmall) _small?.Dispose();
            _small = value; _ownsSmall = false;
            _smallRatio = value.Size / Font.Size;
            Fit(); Invalidate();
        }
    }

    /// The platform line follows Font at the same ratio (a copy is made; the caller's font is left alone).
    void FollowFont()
    {
        if (_small == null) return;
        float want = Font.Size * _smallRatio;
        if (Math.Abs(_small.Size - want) < 0.01f) return;
        var scaled = new Font(_small.FontFamily, want, _small.Style, _small.Unit);
        if (_ownsSmall) _small.Dispose();
        _small = scaled; _ownsSmall = true;
    }

    public GameButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Font = Theme.UiFont(9f, FontStyle.Bold);
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.ButtonDropDown;
        Fit();
    }

    int Pad(int height) => height / 2 + Metrics.Px(this, 2);

    /// Both lines with room for the rounded ends and the drop-down arrow.
    public override Size GetPreferredSize(Size proposedSize)
    {
        int h = Metrics.L(Font) + Metrics.L(SmallFont) + Metrics.Px(this, 6);
        int text = Math.Max(TextRenderer.MeasureText(Game, Font).Width, TextRenderer.MeasureText(Platform, SmallFont).Width);
        return new Size(2 * Pad(h) + Metrics.Px(this, 12) + text, h);
    }

    void Fit() { var want = GetPreferredSize(Size.Empty); if (Size != want) Size = want; }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FollowFont(); Fit(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); FollowFont(); Fit(); }
    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Fit(); }
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { base.ScaleControl(factor, specified); Fit(); }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override bool IsInputKey(Keys k) => k is Keys.Enter or Keys.Space or Keys.Down || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Enter or Keys.Space or Keys.Down) { OnClick(EventArgs.Empty); e.Handled = true; } base.OnKeyDown(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // pressed: drawn 1 px smaller, so the button answers the click
        var r = new RectangleF(_down ? 1.5f : 0.5f, _down ? 1.5f : 0.5f, Width - (_down ? 3f : 1f), Height - (_down ? 3f : 1f));
        if (Theme.StudioLook)
        {
            // a dark pill sunk into the band, rimmed in the band's ink; hover lifts it a step, a press a step more
            using (var path = Theme.Pill(r))
            {
                var well = Theme.TabRecess;
                using (var fill = new SolidBrush(_down ? Theme.Mix(well, Theme.Text, .16f) : _hover ? Theme.Mix(well, Theme.Text, .08f) : well)) g.FillPath(fill, path);
                using var pen = new Pen(Theme.BandOutlined ? Color.FromArgb(200, 255, 255, 255) : Theme.BandInk, Focused ? Metrics.Px(this, 2) : Metrics.Px(this, 1.5f));
                g.DrawPath(pen, path);
            }
        }
        else
        using (var path = Theme.Pill(r))
        {
            using (var fill = new SolidBrush(_hover ? Theme.Mix(Theme.Surface, Theme.Gold, 0.12f) : Theme.Surface)) g.FillPath(fill, path);
            using var pen = Theme.GoldPen(this, r, _hover || Focused ? 2f : 1.4f);
            g.DrawPath(pen, path);
        }
        int pad = Pad(Height), arrowRoom = Metrics.Px(this, 12);
        var text = new Rectangle(pad, 0, Width - pad * 2 - arrowRoom + Metrics.Px(this, 4), Height / 2 + Metrics.Px(this, 1));
        var sub = new Rectangle(pad, Height / 2 - Metrics.Px(this, 1), text.Width, Height / 2);
        var flags = TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, Game, Font, text, Theme.Heading, flags | TextFormatFlags.Bottom);
        TextRenderer.DrawText(g, Platform, SmallFont, sub, Theme.Muted, flags | TextFormatFlags.Top);
        // the drop-down arrow (Studio: a thin chevron)
        float a = Metrics.Px(this, 5), ax = Width - pad - Metrics.Px(this, 4), ay = Height / 2f;
        if (Theme.StudioLook)
        {
            using var chev = new Pen(Theme.Muted, Math.Max(1.4f, Metrics.Px(this, 2) * .8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(chev, [new PointF(ax - a * .8f, ay - a * .35f), new PointF(ax, ay + a * .45f), new PointF(ax + a * .8f, ay - a * .35f)]);
            return;
        }
        using var arrow = new SolidBrush(Theme.Text);
        g.FillPolygon(arrow, [new PointF(ax - a, ay - a / 2), new PointF(ax + a, ay - a / 2), new PointF(ax, ay + a * 0.7f)]);
    }

    /// A rectangle with corners of radius <paramref name="rad"/> (Studio's slabs).
    internal static GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = Math.Max(1f, rad * 2);
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void Dispose(bool disposing) { if (disposing && _ownsSmall) _small?.Dispose(); base.Dispose(disposing); }
}

/// The centre of a section: an oval-framed stage for the 3D preview, with the subject's name,
/// an ornamented divider and a short description under it, and control hints along the bottom.
/// The caption and hint heights follow their fonts' lines (Shell2.Metrics), not fixed pixels; when the frame is
/// short, parts are left out rather than drawn over each other (<see cref="Parts"/>).
public sealed class PreviewFrame : Panel
{
    readonly Panel _stage = new() { BackColor = Color.Transparent };
    string _title = "", _description = "", _hints = "";

    public PreviewFrame()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Dock = DockStyle.Fill;
        Controls.Add(_stage);
        Padding = new Padding(8);
    }

    /// Where the viewport (or a placeholder) goes.
    public Panel Stage => _stage;

    public string Title { get => _title; set { _title = value; Invalidate(); } }
    public string Description { get => _description; set { _description = value; Invalidate(); } }
    public string Hints { get => _hints; set { _hints = value; Invalidate(); } }
    /// Extra space kept free at the bottom, in pixels. A control docked at the bottom inside the frame (the player bar)
    /// is kept free anyway, at its own height.
    public int BottomReserve { get; set; }

    /// False once a viewport (which paints its own oval) fills the stage.
    public bool DrawsOval { get; set; } = true;

    // fonts at the window's scale now (Theme.FontScale): a frame painted after a move to a screen of another DPI (or
    // in the 150% screenshots) draws its title and hints at the size its neighbours have
    Font TitleFont => Theme.Shared(this, Theme.FontKind.Title, 22f);
    Font BodyFont => Theme.Shared(this, Theme.FontKind.Body, 10.5f);
    Font HintFont => Theme.Shared(this, Theme.FontKind.Body, 9f);

    int TitleLine => Metrics.L(TitleFont);
    int Gap => Metrics.S(BodyFont);
    int HintHeight => _hints.Length == 0 ? 0 : (int)Math.Round(1.75 * Metrics.L(HintFont));

    /// What is docked along the bottom inside the frame (the player bar), or BottomReserve if that is more.
    int Reserve => Math.Max(BottomReserve, Controls.Cast<Control>().Where(c => c.Visible && c.Dock == DockStyle.Bottom).Sum(c => c.Height));

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        var r = Oval;
        if (r.Width <= 0 || r.Height <= 0) { _stage.Bounds = Rectangle.Empty; return; }
        // The stage covers the oval's bounding box; the viewport paints its own vignette to match.
        // Studio design: the glass rectangle; a live viewport paints the whole glass itself, a placeholder sits
        // inside the rim this frame paints.
        if (Theme.StudioLook) { _stage.Bounds = DrawsOval ? Rectangle.Inflate(r, -GlassWidth - Metrics.Px(this, 2), -GlassWidth - Metrics.Px(this, 2)) : r; return; }
        _stage.Bounds = DrawsOval ? Rectangle.Inflate(r, -Metrics.Px(this, 4), -Metrics.Px(this, 4))
            : Rectangle.Intersect(Rectangle.Inflate(r, Metrics.Px(this, 24), Metrics.Px(this, 8)), new Rectangle(0, 0, Width, Math.Max(0, Height - Reserve)));
    }

    /// Where each part of the frame goes (an empty rectangle: that part is left out).
    internal readonly record struct Areas(Rectangle Oval, Rectangle Title, Rectangle Rule, Rectangle Description, Rectangle Hint);

    Rectangle Oval => Parts.Oval;

    /// The parts, from the lines of their fonts: a gap, the oval, a gap, the title, the rule, up to three lines of
    /// description, a gap, the hint line, then what is docked at the bottom. The oval gets what the rest leaves, at
    /// least 5 lines of the description's font when there is room for that. When the frame is too short, parts are
    /// left out rather than drawn over each other: the description's lines first, then the hint, then the title with
    /// its rule; at the very end the oval shrinks to what is left.
    internal Areas Parts
    {
        get
        {
            int gap = Gap, title = TitleLine, line = Metrics.L(BodyFont), hint = HintHeight;
            int d = Metrics.Px(this, 6);   // the rule's diamonds: the rule is as tall as they are
            int above = Math.Max(gap / 2, d), below = Math.Max(gap, d + 1);
            int bottom = Height - Reserve, room = bottom - 2 * gap;
            int lines = 3;
            bool withTitle = true, withHint = hint > 0;
            int Caption() => withTitle ? gap + title + above + below + lines * line : 0;
            int Need() => 5 * line + Caption() + (withHint ? hint : 0);
            while (Need() > room && lines > 0) lines--;
            if (Need() > room) withHint = false;
            if (Need() > room) withTitle = false;
            int ovalH = Math.Max(0, room - Caption() - (withHint ? hint : 0));
            // the oval is 0.82 as wide as tall; the Studio design's glass rectangle takes the whole width
            int w = Theme.StudioLook ? Math.Max(0, Width - 2 * gap) : Math.Max(0, Math.Min(Width - 3 * gap, (int)(ovalH * 0.82)));
            // the Studio design keeps room round the glass for the carved vine (Hyrule)
            int vine = Ornaments.Carves ? Metrics.Px(this, 30) : 0;
            if (vine > 0) { w = Math.Max(0, w - 2 * vine); ovalH = Math.Max(0, ovalH - vine); }
            var oval = w > 0 && ovalH > 0 ? new Rectangle((Width - w) / 2, gap + vine, w, ovalH) : Rectangle.Empty;
            int cx = Width / 2;
            int blockW = Math.Max(0, Math.Min(Width - 4 * gap, Math.Max(w + 7 * line, 20 * line)));
            int x = cx - blockW / 2;
            Rectangle titleRect = Rectangle.Empty, rule = Rectangle.Empty, description = Rectangle.Empty, hintRect = Rectangle.Empty;
            if (withTitle && blockW > 0)
            {
                int y = gap + vine + ovalH + gap;   // under the glass (and its vine room)
                titleRect = new Rectangle(x, y, blockW, title);
                y += title + above;   // the rule's middle
                int half = Math.Max(0, Math.Min(blockW / 2 - 2 * gap, 13 * line));
                rule = new Rectangle(cx - half - d, y - d, 2 * (half + d), 2 * d);
                y += below;
                if (lines > 0) description = new Rectangle(x, y, blockW, lines * line);
            }
            if (withHint && blockW > 0) hintRect = new Rectangle(x, bottom - hint, blockW, hint);
            return new Areas(oval, titleRect, rule, description, hintRect);
        }
    }

    // The frame's look without its text (the sky, the vine, the glass, the rule) is drawn once into a picture and copied
    // from it: the placeholder in the stage and its labels repaint their piece of it (Backdrop). The text is drawn on
    // every paint (it changes with the subject, and GDI text can't go into a picture with an alpha channel cleanly).
    readonly Backdrop _look = new();

    protected override void OnPaint(PaintEventArgs e)
    {
        var a = Parts;
        var form = Sky.On ? FindForm() : null;
        var at = form != null ? form.PointToClient(PointToScreen(Point.Empty)) : Point.Empty;
        var key = (Theme.Version, DeviceDpi, DrawsOval, a, at, form?.ClientSize ?? Size.Empty, Sky.Stamp.Made, Sky.On);
        _look.Paint(e.Graphics, Size, key, g => PaintLook(g, a));
        var gr = e.Graphics;
        gr.SmoothingMode = SmoothingMode.AntiAlias;
        // the caption is laid out on the oval's centre line so it reads as part of the preview (shared fonts: this
        // used to make three or four new ones on every paint)
        var center = TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix;
        if (a.Title.Height > 0)
            TextRenderer.DrawText(gr, _title, TitleFont, a.Title, Theme.Text, center | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        if (a.Description.Height > 0)
            TextRenderer.DrawText(gr, _description, BodyFont, a.Description, Theme.Muted, center | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
        if (a.Hint.Height > 0)
            TextRenderer.DrawText(gr, _hints, HintFont, a.Hint, Theme.Muted, center | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    /// Everything but the text (the rule sits under the title's line, so drawing it before the title changes nothing).
    void PaintLook(Graphics g, Areas a)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (Sky.On) Sky.PaintBehind(this, g); else g.Clear(Theme.Back);
        var oval = a.Oval;
        // the carved vine converging on the glass (Hyrule); drawn whether the stage is the placeholder or a
        // live viewport (which paints the glass itself, inside the stage)
        if (Theme.StudioLook && oval.Width > 0 && oval.Height > 0) Ornaments.DrawConvergingVine(g, oval, ClientRectangle, DeviceDpi / 96f);
        if (Theme.StudioLook && DrawsOval && oval.Width > 0 && oval.Height > 0) Glass.Paint(g, oval, GlassRadius, GlassWidth);
        else if (DrawsOval && oval.Width > 0 && oval.Height > 0)
        {
            // soft halo behind the stage (Studio: none, a flat stage)
            if (!Theme.StudioLook)
            using (var halo = new GraphicsPath())
            {
                halo.AddEllipse(Rectangle.Inflate(oval, Metrics.Px(this, 18), Metrics.Px(this, 18)));
                using var pb = new PathGradientBrush(halo) { CenterColor = Color.FromArgb(70, Theme.Ornament), SurroundColors = [Color.FromArgb(0, Theme.Back)] };
                g.FillPath(pb, halo);
            }
            using (var fill = new SolidBrush(Theme.StageCenter)) g.FillEllipse(fill, oval);
            using (var rim = Theme.GoldPen(this, oval, 3.5f)) g.DrawEllipse(rim, oval);
        }
        if (a.Rule.Width > 0 && Theme.StudioLook)
        {
            // the Studio design: a rule with curled ends under the title
            float dk = DeviceDpi / 96f, rw = Math.Min(a.Rule.Width, 420 * dk);
            Ornaments.DrawRule(g, new RectangleF(a.Rule.Left + (a.Rule.Width - rw) / 2, a.Rule.Top + a.Rule.Height / 2f - 8 * dk, rw, 16 * dk), dk);
        }
        else if (a.Rule.Width > 0)
        {
            int d = a.Rule.Height / 2, y = a.Rule.Top + d, left = a.Rule.Left + d, right = a.Rule.Right - d, cx = (left + right) / 2;
            using (var p = Theme.GoldPen(this, a.Rule, 2.4f, 0f)) g.DrawLine(p, left, y, right, y);
            using var b = Theme.GoldBrush(a.Rule, 0f);
            Diamond(g, b, left, y, d); Diamond(g, b, right, y, d); Diamond(g, b, cx, y, Math.Max(1, d - Metrics.Px(this, 1)));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _look.Dispose();
        base.Dispose(disposing);
    }

    /// The glass rectangle's corner radius and rim width at this frame's DPI (the viewport's shader gets the same).
    public int GlassRadius => Metrics.Px(this, 18);
    public int GlassWidth => Metrics.Px(this, 10);

    static void Diamond(Graphics g, Brush b, int x, int y, int r) =>
        g.FillPolygon(b, [new Point(x - r, y), new Point(x, y - r), new Point(x + r, y), new Point(x, y + r)]);
}

/// A side menu: titled, scrollable column with the header drawn in the title font.
/// Its width is given in pixels at 96 dpi (AutoScale scales it once) or in lines of its font (widthEm × L).
public sealed partial class SidePanel : Panel
{
    /// The panel's content; its padding is S + 2 px at the sides and bottom and S/2 at the top (FitChrome).
    public Panel Body { get; } = new() { Dock = DockStyle.Fill, AutoScroll = true };
    readonly Label _title = new() { Dock = DockStyle.Top, UseMnemonic = false, AutoEllipsis = true };
    readonly DockStyle _dock;
    readonly float _widthEm;    // 0: the width is in pixels
    float _scaled = 1f;         // what AutoScale has scaled the panel by (pixel widths and minimum centres follow it)
    bool _yielding;             // Yield sets the width from here on
    int _natural;

    public SidePanel(string title, int width, DockStyle dock)
    {
        Dock = _dock = dock; Width = _natural = width;
        // the frame and carving span the whole panel: repaint it all when it is resized
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        _title.Text = title;
        _title.Font = Theme.TitleFont(12.5f);
        _title.Tag = "gold";
        Controls.Add(Body);
        Controls.Add(_title);
        Tag = "side";
        InitEdge();   // the inner edge that drags to resize it (SidePanel.Resize.cs)
        FitChrome();
    }

    /// A side panel <paramref name="widthEm"/> lines of its font wide (24L for the Mods library, 26L for details).
    public SidePanel(string title, float widthEm, DockStyle dock) : this(title, 0, dock)
    {
        _widthEm = widthEm;
        FitWidth();
    }

    public string Title { get => _title.Text; set { _title.Text = value; NameEdge(); } }

    /// The room under the title for its curled rule (Studio design).
    int RuleRoom => Metrics.Px(this, 16);

    /// The width the panel asks for before Yield shares out a narrow window.
    public int NaturalWidth => _natural;

    /// Raised when <see cref="NaturalWidth"/> changed (font, DPI, AutoScale).
    public event Action? NaturalWidthChanged;

    /// The title one line of its font plus a gap; the frame's room S + 2 px at the window's edge, 3 px inside.
    void FitChrome()
    {
        int s = Metrics.S(this), lt = Metrics.L(_title.Font);
        var titlePad = new Padding(s + Metrics.Px(this, 1), s, 0, 0);
        if (_title.Padding != titlePad) _title.Padding = titlePad;
        // the Studio design: a curled rule under the title (RuleRoom px)
        int titleH = lt + s + (Theme.StudioLook ? RuleRoom : 0);
        if (_title.Height != titleH) _title.Height = titleH;
        int outer = s + Metrics.Px(this, 2), inner = Metrics.Px(this, 3);
        // the Studio design frames the whole panel, so its room is the same on every side
        if (Theme.StudioLook) inner = outer;
        var pad = new Padding(_dock == DockStyle.Left ? outer : inner, outer, _dock == DockStyle.Right ? outer : inner, outer);
        if (Padding != pad) Padding = pad;
        int edge = s + Metrics.Px(this, 2);   // 10, 4, 10, 10 px at 100%, as before
        var body = new Padding(edge, s / 2, edge, edge);
        if (Body.Padding != body) Body.Padding = body;
    }

    void FitWidth()
    {
        int natural = _widthEm > 0 ? (int)Math.Round(_widthEm * Metrics.L(this)) : _natural;
        bool changed = natural != _natural;
        _natural = natural;
        // only a width in lines is kept here; a width in pixels is the caller's (ModesPanel sets its own)
        // (a width the user dragged to is kept instead: SidePanel.Resize.cs)
        if (_widthEm > 0 && !_yielding && _share == null && _dock is DockStyle.Left or DockStyle.Right && Width != natural) Width = natural;
        if (changed) NaturalWidthChanged?.Invoke();
    }

    protected override void OnLayout(LayoutEventArgs e) { FitChrome(); if (_widthEm > 0) FitWidth(); base.OnLayout(e); PlaceEdge(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); FitChrome(); FitWidth(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); FitChrome(); FitWidth(); }

    protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
    {
        base.ScaleControl(factor, specified);
        _scaled *= factor.Width;
        if (_widthEm == 0 && factor.Width != 1f)
        {
            _natural = (int)Math.Round(_natural * factor.Width);
            NaturalWidthChanged?.Invoke();
        }
        FitChrome();
        FitWidth();
    }

    /// Keeps the middle of a page at least <paramref name="minCentre"/> wide (pixels at 96 dpi): on a narrow window
    /// the two side panels give up width in proportion (down to 60% of their own), instead of squeezing the preview
    /// to nothing.
    public static void Yield(Control page, SidePanel left, SidePanel right, int minCentre = 440) =>
        YieldCore(page, left, right, () => (int)Math.Round(minCentre * left._scaled));

    static void YieldCore(Control page, SidePanel left, SidePanel right, Func<int> minCentre)
    {
        left._yielding = right._yielding = true;
        left._centreMin = right._centreMin = minCentre;   // a dragged width leaves the centre this much
        void Fit()
        {
            if (page.ClientSize.Width <= 0) return;
            int l0 = left.NaturalWidth, r0 = right.NaturalWidth;
            float k = Math.Clamp((page.ClientSize.Width - minCentre()) / (float)Math.Max(1, l0 + r0), .6f, 1f);
            int l = (int)(l0 * k), r = (int)(r0 * k);
            if (left.Width != l) left.Width = l;
            if (right.Width != r) right.Width = r;
        }
        left._refit = right._refit = Fit;   // a double-click on the edge puts these widths back
        page.Resize += (_, _) => Fit();
        left.NaturalWidthChanged += Fit;
        right.NaturalWidthChanged += Fit;
        Fit();
    }

    // The Studio design's look (sky, surface, carving, frame, rule) is drawn once into a picture and copied from it:
    // every see-through label and panel in the body repaints its piece of it (Backdrop).
    readonly Backdrop _look = new();

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (!Theme.StudioLook) { base.OnPaintBackground(e); return; }
        var form = Sky.On ? FindForm() : null;
        var at = form != null ? form.PointToClient(PointToScreen(Point.Empty)) : Point.Empty;
        var key = (Theme.Version, BackColor, DeviceDpi, Padding, _title.Bottom, at, form?.ClientSize ?? Size.Empty, Sky.Stamp.Made);
        _look.Paint(e.Graphics, Size, key, g =>
        {
            using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, new Rectangle(Point.Empty, Size));
            PaintStudioLook(g);
        });
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Theme.StudioLook) return;   // drawn with the background (OnPaintBackground)
        // drawn just outside the padding box so docked content never covers it
        int k = Metrics.Px(this, 2);
        var r = new Rectangle(Padding.Left - k, Padding.Top - k, Width - Padding.Horizontal + k + 1, Height - Padding.Vertical + k + 1);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var p = Theme.GoldPen(this, r, 2.6f);
        e.Graphics.DrawRectangle(p, r);
    }

    void PaintStudioLook(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // the carved panel: corner carving fading toward the middle (Hyrule), the double frame with gold
        // curls in its corners, and a curled rule under the title
        float dk = DeviceDpi / 96f;
        var frame = new RectangleF(Metrics.Px(this, 2), Metrics.Px(this, 2), Width - 2 * Metrics.Px(this, 2) - 1, Height - 2 * Metrics.Px(this, 2) - 1);
        if (Sky.On)
        {
            // Dark: the sky shows through the panel's surface (80% opaque)
            Sky.PaintBehind(this, g);
            using var path = GameButton.Rounded(frame, 6 * dk);
            using var surface = new SolidBrush(Color.FromArgb(204, Theme.Surface));
            g.FillPath(surface, path);
        }
        Ornaments.DrawCornerCarving(g, frame, dk);
        Ornaments.DrawFrame(g, frame, dk);
        int ry = _title.Bottom - RuleRoom / 2 - Metrics.Px(this, 2), m = Metrics.S(this) + Metrics.Px(this, 4);
        Ornaments.DrawRule(g, new RectangleF(Padding.Left + m - Metrics.S(this), ry - 6 * dk, Width - Padding.Horizontal - 2 * (m - Metrics.S(this)), 12 * dk), dk);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _look.Dispose();
        base.Dispose(disposing);
    }
}

/// Details lists without a horizontal scrollbar: one column takes the width the others leave.
public static class ListColumns
{
    /// Sizes <paramref name="column"/> to the list's width minus the other columns (call after adding the columns).
    /// When even <paramref name="min"/> doesn't fit, the other columns shrink in proportion.
    public static void Fill(ListView lv, int column = 0, int min = 90)
    {
        var natural = lv.Columns.Cast<ColumnHeader>().Select(c => c.Width).ToArray();
        bool busy = false;
        void Fit()
        {
            int room = lv.ClientSize.Width - 1;
            if (busy || room <= 0 || lv.Columns.Count != natural.Length) return;
            busy = true;
            int others = natural.Sum() - natural[column];
            float k = others > 0 ? Math.Clamp((room - min) / (float)others, .4f, 1f) : 1f;
            int used = 0;
            for (int i = 0; i < natural.Length; i++)
            {
                if (i == column) continue;
                int w = (int)(natural[i] * k);
                if (lv.Columns[i].Width != w) lv.Columns[i].Width = w;
                used += w;
            }
            int fill = Math.Max(min, room - used);
            if (lv.Columns[column].Width != fill) lv.Columns[column].Width = fill;
            busy = false;
        }
        lv.ClientSizeChanged += (_, _) => Fit();
        lv.HandleCreated += (_, _) => Fit();
        Fit();
    }
}


/// Small folder tabs that sit on top of a bordered box (see <see cref="TabBox"/>): the selected tab opens into it.
/// 1.75 lines of its font tall.
public sealed class SubTabs : Control
{
    readonly List<string> _items = [];
    int _selected, _hover = -1;
    Rectangle[] _rects = [];

    public event Action<int>? SelectedChanged;

    public SubTabs(params string[] items)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Dock = DockStyle.Top;
        Font = Theme.UiFont(9f, FontStyle.Bold);
        TabStop = true;
        AccessibleRole = AccessibleRole.PageTabList;
        _items.AddRange(items);
        Fit();
    }

    public int Selected
    {
        get => _selected;
        set
        {
            if (value < 0 || value >= _items.Count || value == _selected) return;
            // the Studio design: the page under the tabs fades from the old one (the page change)
            // (not where the tabs are alone in their parent, as Files' strip: the pages are elsewhere, nothing to fade)
            if (Parent != null && IsHandleCreated && Parent.Controls.Count > 1) PageFade.Cover(Parent);
            _selected = value;
            AccessibleDescription = _items[value];
            Invalidate();
            // the pages these tabs switch sit beside them: their layout is held while one shows (LayoutHold)
            if (Parent is { } host) LayoutHold.Run(host, () => SelectedChanged?.Invoke(value));
            else SelectedChanged?.Invoke(value);
        }
    }

    /// The tabs' captions, in order.
    public IReadOnlyList<string> Items => _items;

    /// Changes a tab's caption (e.g. to show a count) without selecting it.
    public void SetText(int index, string text) { if (index < _items.Count && _items[index] != text) { _items[index] = text; Invalidate(); } }

    void Fit()
    {
        int h = Metrics.Lines(this, 1.75);
        if (Height != h) Height = h;
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Fit(); }
    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Fit(); }
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { base.ScaleControl(factor, specified); Fit(); }

    void Measure()
    {
        _rects = new Rectangle[_items.Count];
        int x = 0, pad = 3 * Metrics.S(this), top = Metrics.Px(this, 2);
        for (int i = 0; i < _items.Count; i++) { int w = TextRenderer.MeasureText(_items[i], Font).Width + pad; _rects[i] = new Rectangle(x, top, w, Height - top); x += w - 1; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = Array.FindIndex(_rects, r => r.Contains(e.Location));
        if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { int h = Array.FindIndex(_rects, r => r.Contains(e.Location)); if (h >= 0) Selected = h; Focus(); }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left) Selected = Math.Max(0, _selected - 1);
        if (e.KeyCode == Keys.Right) Selected = Math.Min(_items.Count - 1, _selected + 1);
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.ClearToParent(this, g);   // the parent may be see-through (carving, the Dark sky)
        Measure();
        if (Theme.StudioLook)
        {
            // Studio's second-level navigation: plain names on a hairline, the picked one white with a ruby
            // underline as wide as its name; hover only brightens the name (instant, as the header)
            using (var hair = new Pen(Theme.Border)) g.DrawLine(hair, 0, Height - 1, Width, Height - 1);
            int line = Metrics.Px(this, 2);
            for (int i = 0; i < _rects.Length; i++)
            {
                var r = _rects[i];
                bool sel = i == _selected;
                TextRenderer.DrawText(g, _items[i], Font, r, sel || i == _hover ? Theme.Text : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (sel)
                {
                    int tw = TextRenderer.MeasureText(_items[i], Font).Width;
                    using var a = new SolidBrush(Theme.GoldSolid);
                    g.FillRectangle(a, r.X + (r.Width - tw) / 2, Height - line, tw, line);
                    if (Focused)
                    {
                        using var p = new Pen(Color.FromArgb(140, Theme.Text)) { DashStyle = DashStyle.Dot };
                        int inset = Metrics.Px(this, 4);
                        g.DrawRectangle(p, r.X + inset, r.Y + inset, r.Width - 2 * inset - 1, r.Height - 2 * inset - line);
                    }
                }
            }
            return;
        }
        using var border = new Pen(Theme.Border);
        int baseY = Height - 1, bar = Metrics.Px(this, 2), k = Metrics.Px(this, 4);
        for (int i = 0; i < _rects.Length; i++)
        {
            var r = _rects[i];
            bool sel = i == _selected;
            using (var b = new SolidBrush(sel ? Theme.Surface : Theme.Back)) g.FillRectangle(b, r.X, r.Y, r.Width, r.Height);
            g.DrawLine(border, r.Left, r.Top, r.Right - 1, r.Top);
            g.DrawLine(border, r.Left, r.Top, r.Left, baseY);
            g.DrawLine(border, r.Right - 1, r.Top, r.Right - 1, baseY);
            if (sel) using (var a = new SolidBrush(Theme.Accent)) g.FillRectangle(a, r.X + 1, r.Top + 1, r.Width - 2, bar);
            var color = sel ? Theme.Text : i == _hover ? Theme.Text : Theme.Muted;
            TextRenderer.DrawText(g, _items[i], Font, r, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (sel && Focused)
            {
                using var p = new Pen(Color.FromArgb(140, Theme.Text)) { DashStyle = DashStyle.Dot };
                g.DrawRectangle(p, r.X + k, r.Y + k + 1, r.Width - 2 * k - 1, r.Height - 2 * k - 2);
            }
        }
        // the box's top edge, open under the selected tab
        var s = _selected < _rects.Length ? _rects[_selected] : Rectangle.Empty;
        if (s.IsEmpty) g.DrawLine(border, 0, baseY, Width, baseY);
        else
        {
            g.DrawLine(border, 0, baseY, s.Left, baseY);
            g.DrawLine(border, s.Right - 1, baseY, Width, baseY);
        }
    }
}

/// The box under a <see cref="SubTabs"/> strip: draws its left, right and bottom edges (the tabs draw the top).
public sealed class TabBox : Panel
{
    public TabBox() { SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true); Padding = new Padding(1, 0, 1, 1); }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Theme.StudioLook) return;   // the sub-tabs' hairline is the only edge: Studio has no boxed tab pages
        using var p = new Pen(Theme.Border);
        e.Graphics.DrawLine(p, 0, 0, 0, Height - 1);
        e.Graphics.DrawLine(p, Width - 1, 0, Width - 1, Height - 1);
        e.Graphics.DrawLine(p, 0, Height - 1, Width - 1, Height - 1);
    }
}

/// A TabControl that shows no tab strip or border; the HeaderTabs control drives it.
public sealed class HeadlessTabs : TabControl
{
    /// The page coming into view is laid out once, after it is shown (LayoutHold), not once per control that turns
    /// visible: Settings' AutoSize cards took 0.4–1 s otherwise.
    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        // the whole window, once the page has been shown before: what the tab change sets off (the Activity panel's
        // height, the header) is laid out together with it
        if (SelectedTab is { } page) LayoutHold.Run(FindForm() ?? (Control)page, () => base.OnSelectedIndexChanged(e), shown: page);
        else base.OnSelectedIndexChanged(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x1328 && !DesignMode) { m.Result = 1; return; }   // TCM_ADJUSTRECT: content fills the control
        base.WndProc(ref m);
    }
}


/// The look shared by the small icon buttons on a card (Clear, Trash): 1.75 × 1.4 lines of the font, the icon drawn
/// to that size, the theme's colours, the hover colour given by the button.
public abstract class IconButton : Control
{
    bool _hover, _down;

    protected IconButton(string name)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand; BackColor = Color.Transparent;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = name;
        Fit();
    }

    protected abstract Color HoverColor { get; }

    void Fit()
    {
        int l = Metrics.L(this);
        var want = new Size((int)Math.Round(1.75 * l), (int)Math.Round(1.4 * l));
        if (Size != want) Size = want;
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Fit(); }
    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Fit(); }
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { base.ScaleControl(factor, specified); Fit(); }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var bg = new SolidBrush(_hover ? Color.FromArgb(40, HoverColor) : Theme.StudioLook ? Theme.SurfaceAlt : Theme.Surface)) g.FillRectangle(bg, rect);
        using (var border = new Pen(_hover ? HoverColor : Theme.StudioLook ? Theme.SurfaceAlt : Theme.Border)) g.DrawRectangle(border, rect);
        // the icon is drawn on a 24 px grid and scaled to the button's height
        float k = Height / 24f;
        var state = g.Save();
        g.TranslateTransform(Width / 2f, Height / 2f + (_down ? k : 0));
        g.ScaleTransform(k, k);
        DrawIcon(g, _hover ? HoverColor : Theme.Muted);
        g.Restore(state);
    }

    /// Draws the icon centred on (0, 0), at 24 px tall.
    protected abstract void DrawIcon(Graphics g, Color c);
}


/// The liquid-glass frame of the Studio design's 3D preview, in GDI+ (the placeholder; the live viewport's shader,
/// GlShaders.VignetteFs shape 1, draws the same): a rounded rectangle with a soft shadow under it, a stage lighter in
/// the middle, and a clear rim with a bright lip, a sheen where the light (top left) catches it, a shaded far edge and
/// a dark refraction line where the glass meets the stage. Every colour comes from the theme.
public static class Glass
{
    public static void Paint(Graphics g, Rectangle r, int radius, int rim)
    {
        if (r.Width < 4 || r.Height < 4) return;
        var was = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var outer = new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1);
        float rad = Math.Min(radius, Math.Min(outer.Width, outer.Height) / 2);
        // the shadow: three widening, fading rings below and right of the glass
        for (int i = 3; i >= 1; i--)
        {
            using var sp = GameButton.Rounded(new RectangleF(outer.X - i + 1, outer.Y - i + 3, outer.Width + 2 * i - 2, outer.Height + 2 * i - 2), rad + i);
            using var sb = new SolidBrush(Color.FromArgb(28, Color.Black));
            g.FillPath(sb, sp);
        }
        using var shape = GameButton.Rounded(outer, rad);
        // the stage: lighter in the middle
        // the stage: black, a touch lighter in the middle (every scheme: the model reads best on black)
        using (var stage = new PathGradientBrush(shape) { CenterColor = Color.FromArgb(28, 28, 28), SurroundColors = [Color.Black], FocusScales = new PointF(.55f, .45f) })
            g.FillPath(stage, shape);
        // the rim: a band between the outer edge and an inner rectangle rim px in
        var innerR = RectangleF.Inflate(outer, -rim, -rim);
        if (innerR.Width > 2 && innerR.Height > 2)
        {
            using var inner = GameButton.Rounded(innerR, Math.Max(1, rad - rim));
            using var band = new Region(shape);
            band.Exclude(inner);
            var clip = g.Clip;
            g.SetClip(band, CombineMode.Intersect);
            // glass body: the trim colour faintly, clearer toward the inside
            using (var tint = new SolidBrush(Color.FromArgb(46, Theme.Mix(Theme.GoldSolid, Color.White, .35f)))) g.FillPath(tint, shape);
            // sheen top-left, shade bottom-right
            using (var sheen = new LinearGradientBrush(outer, Color.FromArgb(90, Color.White), Color.FromArgb(0, Color.White), 60f))
            {
                sheen.InterpolationColors = new ColorBlend
                {
                    Colors = [Color.FromArgb(110, Color.White), Color.FromArgb(18, Color.White), Color.FromArgb(0, Color.Black), Color.FromArgb(60, Color.Black)],
                    Positions = [0f, .35f, .65f, 1f],
                };
                g.FillPath(sheen, shape);
            }
            g.Clip = clip;
            // where the glass meets the stage: a dark refraction line with a faint light line inside it
            using (var refr = new Pen(Color.FromArgb(120, ControlPaint.Dark(Theme.StageCenter, .5f)), 1.4f)) g.DrawPath(refr, inner);
            using var innerLight = GameButton.Rounded(RectangleF.Inflate(innerR, -1.5f, -1.5f), Math.Max(1, rad - rim - 1.5f));
            using (var glint = new LinearGradientBrush(innerR, Color.FromArgb(0, Color.White), Color.FromArgb(55, Color.White), 60f))
            using (var lp = new Pen(glint, 1f)) g.DrawPath(lp, innerLight);
        }
        // the lip: a bright hairline on the outer edge, brightest where the light falls
        using (var lipBrush = new LinearGradientBrush(outer, Color.FromArgb(220, Color.White), Color.FromArgb(50, Color.White), 60f))
        using (var lip = new Pen(lipBrush, 1.3f)) g.DrawPath(lip, shape);
        g.SmoothingMode = was;
    }
}
