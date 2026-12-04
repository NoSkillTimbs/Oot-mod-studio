using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace OotModStudio.Gui;

/// The two palettes, Hyrule and Dark, applied to the whole window, including owner-drawn tabs and list headers.
public static class Theme
{
    /// The palettes: Hyrule (the warm game-menu look, the app's light one) and Dark (the night-blue file-select look).
    /// 1.5.2 took the old neutral Light mode out: Hyrule is the light look. The numbers stay as they were.
    public enum Mode
    {
        /// The old Light mode, gone in 1.5.2. Kept only so code not yet updated still builds: <see cref="Set(Mode)"/>
        /// turns it into Hyrule, so <see cref="Current"/> is never Light.
        [Obsolete("There is no Light mode any more: Hyrule is the light look. Use Theme.Mode.Hyrule.")] Light = 0,
        Dark = 1,
        Hyrule = 2,
    }

    /// The palettes the app offers, in the order Settings shows them.
    public static IReadOnlyList<Mode> Modes { get; } = [Mode.Hyrule, Mode.Dark];

    /// The palette a saved or asked-for mode stands for: the old Light is Hyrule; anything unknown is Hyrule.
    public static Mode Normalize(Mode mode) => mode == Mode.Dark ? Mode.Dark : Mode.Hyrule;

    public static Mode Current { get => _borrowed ?? _current; private set => _current = value; }
    static Mode _current = Mode.Hyrule;
    [ThreadStatic] static Mode? _borrowed;

    /// The palette the app isn't using.
    public static Mode Other => _current == Mode.Dark ? Mode.Hyrule : Mode.Dark;

    /// Runs <paramref name="read"/> with every colour of this class as <paramref name="mode"/> has it, on this thread
    /// only (the guide's box is painted in the other palette). The palette in use stays as it is.
    public static T In<T>(Mode mode, Func<T> read)
    {
        var was = _borrowed;
        _borrowed = Normalize(mode);
        try { return read(); }
        finally { _borrowed = was; }
    }

    /// Both palettes are dark-grounded (Hyrule's brown, Dark's navy), so this is always true now. It was false only in
    /// the old Light mode; code that still picks a light-ground colour when it is false never takes that branch.
    public static bool Dark => true;
    static bool Warm => Current == Mode.Hyrule;

    /// Hyrule's colour or Dark's, by the palette in use.
    static Color Pick(Color hyrule, Color dark) => Warm ? hyrule : dark;

    /// The Studio menu design, over whichever palette is picked (its colours are never
    /// changed): underlined left-aligned navigation with back/forward and search, a gear for Settings, flat cards,
    /// slab buttons, fades between pages (200 ms out, InOutCubic). Off: the gold-framed design.
    public static bool StudioLook { get; private set; }

    /// Turns the Studio design on or off (repaints like a theme change).
    public static void SetDesign(bool studioLook) { if (StudioLook == studioLook) return; StudioLook = studioLook; Sky.Reset(); Changed?.Invoke(); }
    static Color C(int r, int g, int b) => Color.FromArgb(r, g, b);

    // Two palettes. Hyrule: warm brown pause-menu look with metallic gold trim.
    // Dark: deep-blue file-select look (navy backdrop, steel-blue bevels, white text, cyan highlights).
    // (The colours are the ones 1.5.1 had: ThemeListTests.HyruleAndDarkColoursAreUnchanged holds them.)
    public static Color Accent => Pick(C(16, 165, 160), C(64, 200, 190));   // toggle switches / primary buttons
    /// Ink for text on Accent (primary buttons): white was about 2:1 on the teal; this is 6:1 or better in every theme.
    public static Color OnAccent => C(6, 24, 28);
    /// Text in the accent colour ("accent" labels and buttons): the accent itself, 4.5:1 or better on Back and Surface.
    public static Color AccentText => Accent;
    public static Color Back => Pick(C(30, 22, 16), C(5, 12, 40));
    public static Color Surface => Pick(C(43, 33, 24), C(18, 36, 98));
    /// One small step off Surface (list group rows, column headers, arrow boxes): about 1.2:1 in every theme. Dark's
    /// used to be a bright blue (1.4:1) that made the Characters tree a block of its own.
    public static Color SurfaceAlt => Pick(C(58, 44, 31), C(24, 46, 118));
    public static Color Text => Pick(C(241, 230, 207), C(244, 247, 255));
    public static Color Muted => Pick(C(184, 168, 138), C(160, 182, 230));
    public static Color Border => Pick(C(90, 70, 48), C(70, 108, 200));
    /// The frame of a field (text boxes, lists, combos): the theme's Border.
    public static Color FieldBorder => Border;
    public static Color Off => Pick(C(92, 76, 60), C(44, 66, 130));
    public static Color Warn => C(255, 190, 90);
    public static Color Bad => C(255, 110, 120);
    public static Color Good => C(110, 230, 190);
    /// Headings, highlights, links and gold frames' text: 4.5:1 or better on Back and Surface.
    public static Color Gold => Pick(C(232, 196, 112), C(108, 232, 214));
    /// Section and panel titles (the theme's gold).
    public static Color Heading => Gold;
    public static Color Ornament => Pick(C(122, 90, 46), C(96, 140, 236));
    // Header gradient: darkest at the top.
    public static Color HeaderTop => Pick(C(14, 10, 6), C(2, 6, 24));
    public static Color HeaderBottom => Pick(C(56, 40, 25), C(16, 40, 120));
    public static Color TabActiveTop => Pick(C(92, 64, 38), C(44, 78, 176));
    public static Color StageCenter => Pick(C(36, 27, 19), C(14, 34, 104));
    /// The hover wash of the Studio design (grey at 1/8 over whatever is under it): the
    /// theme's text colour at 1/8 over Surface, so it suits every palette.
    public static Color Hover => Mix(Surface, Text, .10f);

    // ---- the Studio design's carved band (the header). Hyrule: the trim's gradient, top to bottom, with dark ink;
    // Dark: a rigid, see-through blue metal plate (the file-select screen's) with white ink outlined in black.

    /// The band's five stops, top to bottom (the trim's colours; Dark's are the metal's, with alpha).
    static Color[] BandStops => Current switch
    {
        Mode.Dark => [Color.FromArgb(219, 160, 186, 245), Color.FromArgb(204, 78, 110, 205), Color.FromArgb(194, 34, 62, 150), Color.FromArgb(224, 14, 30, 98), Color.FromArgb(224, 14, 30, 98)],
        _ => [C(122, 85, 32), C(201, 154, 72), C(242, 220, 158), C(210, 165, 84), C(124, 84, 32)],
    };

    /// The band's ink (names, icons, arrows): dark brown on the gold, white on Dark's metal.
    public static Color BandInk => Current == Mode.Dark ? Color.White : C(42, 26, 11);

    /// Dark's band outlines its ink in black (the file-select screen's lettering).
    public static bool BandOutlined => Current == Mode.Dark;

    /// The picked section's recessed tab: a dark well under the band.
    public static Color TabRecess => Current == Mode.Dark ? C(14, 31, 92) : C(58, 42, 26);

    /// Paints the band over <paramref name="r"/>: the gradient (or metal), and the carved line along its bottom.
    public static void PaintBand(Graphics g, Rectangle r)
    {
        if (r.Width < 1 || r.Height < 4) return;
        var stops = BandStops;
        using (var b = new LinearGradientBrush(r, Color.Black, Color.Black, 90f) { InterpolationColors = new ColorBlend { Colors = stops, Positions = [0f, .28f, .52f, .78f, 1f] } })
            g.FillRectangle(b, r);
        if (Current == Mode.Dark)
        {
            // the metal: a faint diagonal sheen, a bright top edge, a dark bottom edge, a thin blue rim
            using (var sheen = new LinearGradientBrush(r, Color.Transparent, Color.Transparent, 10f)
                   { InterpolationColors = new ColorBlend { Colors = [Color.FromArgb(0, 255, 255, 255), Color.FromArgb(26, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)], Positions = [0f, .34f, 1f] } })
                g.FillRectangle(sheen, r);
            using (var top = new Pen(Color.FromArgb(217, 225, 236, 255))) g.DrawLine(top, r.Left, r.Top, r.Right, r.Top);
            using (var top2 = new Pen(Color.FromArgb(90, 140, 170, 240))) g.DrawLine(top2, r.Left, r.Top + 1, r.Right, r.Top + 1);
        }
        // the carved line along the bottom
        int e = Math.Max(2, r.Height / 20);
        var edge = new Rectangle(r.Left, r.Bottom - e, r.Width, e);
        using (var eb = Current == Mode.Dark ? (Brush)new LinearGradientBrush(new Rectangle(edge.X, edge.Y - 1, edge.Width, edge.Height + 2), Color.FromArgb(230, 10, 22, 70), Color.FromArgb(140, 120, 150, 230), 90f)
                                            : new SolidBrush(C(74, 50, 20)))
            g.FillRectangle(eb, edge);
    }

    /// Fills <paramref name="c"/> with what is behind it: its parent's colour, or, when the parent is see-through (the
    /// Studio design's carved panels and Dark sky), the parent's own painting (carving, sky) under it.
    public static void ClearToParent(Control c, Graphics g)
    {
        var parent = c.Parent;
        if (parent == null || parent.BackColor.A == 255) { g.Clear(parent?.BackColor ?? Back); return; }
        g.Clear(Back);
        try { ButtonRenderer.DrawParentBackground(g, c.ClientRectangle, c); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { }
    }

    /// Text on the band: in the band's ink, outlined in black on Dark's metal.
    public static void BandText(Graphics g, string text, Font font, Rectangle r, Color ink, TextFormatFlags flags)
    {
        if (BandOutlined)
            foreach (var (dx, dy) in new[] { (-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1) })
                TextRenderer.DrawText(g, text, font, new Rectangle(r.X + dx, r.Y + dy, r.Width, r.Height), Color.Black, flags);
        TextRenderer.DrawText(g, text, font, r, ink, flags);
    }

    /// A stroked shape on the band (arrows): in the band's ink at <paramref name="alpha"/>, outlined on Dark.
    public static void BandLines(Graphics g, PointF[] pts, float width, int alpha)
    {
        var was = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (BandOutlined) using (var o = new Pen(Color.FromArgb(alpha, Color.Black), width + 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawLines(o, pts);
        using (var p = new Pen(Color.FromArgb(alpha, BandInk), width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawLines(p, pts);
        g.SmoothingMode = was;
    }

    /// The picked section's recessed tab: a dark well, shaded at the top, with the trim along its bottom edge.
    public static void PaintRecess(Graphics g, Rectangle r, Control scaleFrom)
    {
        using (var b = new LinearGradientBrush(r, TabRecess, Surface, 90f)) g.FillRectangle(b, r);
        int shade = Math.Max(3, Shell2.Metrics.Px(scaleFrom, 6));
        using (var top = new LinearGradientBrush(new Rectangle(r.X, r.Y, r.Width, shade + 1), Color.FromArgb(115, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90f))
            g.FillRectangle(top, r.X, r.Y, r.Width, shade);
        int line = Math.Max(2, Shell2.Metrics.Px(scaleFrom, 3));
        using (var gold = new SolidBrush(GoldSolid)) g.FillRectangle(gold, r.X, r.Bottom - line, r.Width, line);
    }

    /// Metallic trim: gold with a bright sheen band (Hyrule) or bevelled steel-blue (Dark).
    public static LinearGradientBrush GoldBrush(RectangleF area, float angle = 35f)
    {
        var r = area.Width < 1 || area.Height < 1 ? new RectangleF(area.X, area.Y, Math.Max(1, area.Width), Math.Max(1, area.Height)) : area;
        var b = new LinearGradientBrush(r, Color.Black, Color.Black, angle);
        b.InterpolationColors = Current switch
        {
            Mode.Dark => new ColorBlend { Colors = [C(20, 40, 110), C(84, 128, 230), C(200, 220, 255), C(110, 150, 240), C(34, 62, 150), C(130, 170, 250), C(20, 40, 110)], Positions = [0f, .2f, .36f, .5f, .7f, .86f, 1f] },
            _ => new ColorBlend { Colors = [C(110, 74, 24), C(196, 150, 62), C(255, 236, 170), C(214, 170, 80), C(132, 92, 34), C(222, 182, 98), C(110, 74, 24)], Positions = [0f, .22f, .38f, .5f, .68f, .84f, 1f] },
        };
        return b;
    }

    /// A pen of the trim. The pen keeps its own copy of the brush, so the one made here is released at once
    /// (it used to be left for the finalizer on every paint).
    public static Pen GoldPen(RectangleF area, float width = 2.6f, float angle = 35f)
    {
        // Studio frames are hairlines: half the trim's width, never under 1 px
        if (StudioLook) width = Math.Max(1f, width * 0.5f);
        using var brush = GoldBrush(area, angle);
        return new Pen(brush, width);
    }

    /// A pen of the trim <paramref name="px96"/> wide at 96 dpi, at <paramref name="c"/>'s DPI (frames and rims of
    /// new controls: the one spacing rule).
    public static Pen GoldPen(Control c, RectangleF area, float px96 = 2.6f, float angle = 35f) =>
        GoldPen(area, px96 * c.DeviceDpi / 96f, angle);

    /// Solid colour approximating the trim (for places that can't take a gradient, e.g. the GL viewport rim).
    public static Color GoldSolid => Current == Mode.Dark ? C(120, 162, 250) : C(214, 172, 86);

    /// The rim of the 3D preview's stage (the trim colour).
    public static Color StageRim => GoldSolid;

    /// The program's typeface: an Optima-style humanist sans like the file-select menu's lettering.
    /// Gill Sans is the closest installed match.
    /// Gill Sans first (humanist like the menu, with lining numerals so 0 never reads as "o"), then Candara, then Segoe UI.
    public static readonly string Family = new[] { "Gill Sans", "Gill Sans MT", "Candara", "Segoe UI" }.First(n => FontFamily.Families.Any(f => f.Name == n) || n == "Segoe UI");
    public static Font TitleFont(float size) => Make(FontKind.Title, size, FontStyle.Bold, 1f);
    public static Font UiFont(float size, FontStyle style = FontStyle.Regular) => Make(FontKind.Ui, size, style, 1f);

    // DPI-aware forms of the same: for a font made after the window was scaled (a row built when a mod is picked, a
    // font asked for while painting). WinForms scales the fonts a window already has when it moves to a screen of
    // another DPI (and the screenshot harness does the same for 150%); a font made later in points would come out at
    // the old size. These make it at the window's scale now. Pass the window, or the control the font is for once it
    // is in the window (a control not in a window yet is at scale 1). A font made in a constructor needs none of this.
    public static Font TitleFont(Control scaleFrom, float size) => Make(FontKind.Title, size, FontStyle.Bold, FontScale(scaleFrom));
    public static Font BodyFont(Control scaleFrom, float size) => Make(FontKind.Body, size, FontStyle.Regular, FontScale(scaleFrom));
    public static Font UiFont(Control scaleFrom, float size, FontStyle style = FontStyle.Regular) => Make(FontKind.Ui, size, style, FontScale(scaleFrom));

    static Font Make(FontKind kind, float size, FontStyle style, float scale) => kind switch
    {
        FontKind.Title => new(Family, (size + 1) * scale, FontStyle.Bold),
        FontKind.Body => new(Family, (size + 0.5f) * scale),
        _ => new(Family, (size + 0.5f) * scale, style),
    };

    public enum FontKind { Ui, Title, Body }
    static readonly Dictionary<(FontKind, float, FontStyle, float), Font> SharedFonts = [];

    /// The same typefaces as <see cref="UiFont(float, FontStyle)"/>, <see cref="TitleFont(float)"/> and
    /// <see cref="BodyFont(float)"/>, but one shared instance per size: for painting and for controls that are rebuilt
    /// often. Never dispose what this returns.
    public static Font Shared(FontKind kind, float size, FontStyle style = FontStyle.Regular) => SharedAt(kind, size, style, 1f);

    /// The same, at the scale of <paramref name="scaleFrom"/>'s window now (see <see cref="FontScale"/>): what a
    /// control that paints its own text asks for (the preview frame's title and hints).
    public static Font Shared(Control scaleFrom, FontKind kind, float size, FontStyle style = FontStyle.Regular) => SharedAt(kind, size, style, FontScale(scaleFrom));

    static Font SharedAt(FontKind kind, float size, FontStyle style, float scale)
    {
        if (kind == FontKind.Title) style = FontStyle.Bold;
        lock (SharedFonts)
        {
            if (!SharedFonts.TryGetValue((kind, size, style, scale), out var f))
                SharedFonts[(kind, size, style, scale)] = f = Make(kind, size, style, scale);
            return f;
        }
    }

    /// Each window's font when it was made (MainForm remembers its own in its constructor; Apply remembers any other
    /// form it styles first).
    static readonly ConditionalWeakTable<Control, StrongBox<float>> FontBase = new();

    /// Remembers <paramref name="form"/>'s font as it is now, before anything scales it: the scale of a font made
    /// later is the window's font now over this one. Remembering it again does nothing.
    public static void RememberFontBase(Form form)
    {
        if (!FontBase.TryGetValue(form, out _)) FontBase.Add(form, new StrongBox<float>(form.Font.SizeInPoints));
    }

    /// How many times its size in points a font made now must be to match the fonts already in
    /// <paramref name="c"/>'s window: 1 until the window was scaled after it was made (a move to a screen of another
    /// DPI; the 150% emulation in the screenshot tests), then the window's font now over its font when it was made.
    /// 1 for a control that is not in a window whose font was remembered.
    public static float FontScale(Control c)
    {
        var root = c;
        while (root.Parent != null) root = root.Parent;
        if (!FontBase.TryGetValue(root, out var made) || made.Value <= 0) return 1f;
        return MathF.Round(root.Font.SizeInPoints / made.Value, 2);
    }

    // ---- the "⋯" button (more actions)

    /// The text a "more actions" button is made with; Theme draws three dots instead (the font's glyph is tiny).
    public const string MoreGlyph = "⋯";
    static readonly ConditionalWeakTable<Button, object> MoreButtons = new();

    /// A "more actions" button: a square 1.75 lines of its font, with three dots drawn from the line (the "⋯" glyph
    /// is a few pixels in every font the program uses). Sized only from its font, so AutoScale's pass can't make it
    /// bigger. Any button Theme styles whose text is "⋯" becomes one too. It keeps its own size: put it where the
    /// layout leaves a control its size (a flow panel, an AutoSize cell, no Dock and not anchored to opposite
    /// sides). A layout that stretches it would be undone on every resize.
    public static Button MoreButton(string accessibleName)
    {
        var b = new Button { Text = MoreGlyph, AccessibleName = accessibleName, Margin = Padding.Empty };
        AdoptMore(b);
        return b;
    }

    static void AdoptMore(Button b)
    {
        if (MoreButtons.TryGetValue(b, out _)) return;
        MoreButtons.Add(b, b);
        if (string.IsNullOrEmpty(b.AccessibleName)) b.AccessibleName = "More actions";
        b.Text = "";   // the dots are drawn instead
        b.AutoSize = false;
        b.Padding = Padding.Empty;
        void Fit()
        {
            int side = Shell2.Metrics.Lines(b, 1.75);
            if (b.Size != new Size(side, side)) b.Size = new Size(side, side);
        }
        b.FontChanged += (_, _) => Fit();
        b.DpiChangedAfterParent += (_, _) => Fit();
        b.Resize += (_, _) => Fit();   // after AutoScale's pass, or a layout that stretched it
        b.Paint += PaintMoreDots;
        Fit();
    }

    static void PaintMoreDots(object? sender, PaintEventArgs e)
    {
        if (sender is not Button b) return;
        int l = Shell2.Metrics.L(b), d = Math.Max(2, (int)Math.Round(l / 5.0));
        float step = 2f * d, cx = b.Width / 2f, cy = b.Height / 2f;
        var g = e.Graphics;
        var was = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var ink = new SolidBrush(b.Enabled ? b.ForeColor : Muted))
            for (int i = -1; i <= 1; i++) g.FillEllipse(ink, cx + i * step - d / 2f, cy - d / 2f, d, d);
        g.SmoothingMode = was;
    }

    public static event Action? Changed;

    /// Counts theme changes: a picture cached from the theme's colours (Backdrop) is made again when it moves on.
    public static int Version { get; private set; }

    /// Sets the palette. The old Light mode (and anything else unknown) is Hyrule: see <see cref="Normalize"/>.
    public static void Set(Mode mode)
    {
        Current = Normalize(mode);
        Version++;
        Sky.Reset();
        // every pop-up menu that doesn't bring its own renderer (right-click menus, the game picker, the Schedules
        // menus) draws through this one: the Studio design in the theme's colours, Windows' look otherwise
        if (ToolStripManager.Renderer is not MenuLook) ToolStripManager.Renderer = new MenuLook();
        Changed?.Invoke();
    }

    /// Sets the palette and the design together, with one repaint (startup, the tests).
    public static void Set(Mode mode, bool studioLook) { StudioLook = studioLook; Set(mode); }

    public static void Apply(Control root)
    {
        if (root is Form form)
        {
            RememberFontBase(form);
            if (MainForm.AppIcon is { } icon) { form.Icon = icon; form.ShowIcon = true; }
        }
        Style(root);
        foreach (Control c in root.Controls) Apply(c);
    }

    /// The colour of a tone (toast and card tone bars, log lines, pills).
    public static Color ToneColor(Shell2.Tone tone) => tone switch
    {
        Shell2.Tone.Good => Good,
        Shell2.Tone.Warn => Warn,
        Shell2.Tone.Bad => Bad,
        _ => Gold,
    };

    /// The WCAG contrast ratio of two colours, from 1:1 (the same) to 21:1 (black on white). Text needs 4.5.
    public static double Contrast(Color a, Color b)
    {
        static double Lum(Color c)
        {
            static double Ch(int v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }
        double la = Lum(a), lb = Lum(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// A colour part of the way from <paramref name="a"/> (t = 0) to <paramref name="b"/> (t = 1).
    public static Color Mix(Color a, Color b, float t) =>Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    // Native scrollbars (lists, trees, multi-line text, scrolling panels) are drawn by Windows: without this they stay
    // light grey on the dark themes. "DarkMode_Explorer" is Windows' own dark variant; null gives the default back.
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string? app, string? idList);
    static readonly ConditionalWeakTable<Control, object> NativeHooked = new();

    static void NativeScrollbars(Control c)
    {
        if (!NativeHooked.TryGetValue(c, out _)) { NativeHooked.Add(c, c); c.HandleCreated += (_, _) => SetNative(c); }   // handles are recreated (and created late)
        if (c.IsHandleCreated) SetNative(c);
    }

    static void SetNative(Control c)
    {
        try { SetWindowTheme(c.Handle, Dark ? "DarkMode_Explorer" : null, null); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    /// A flat button that is off: WinForms draws its text in a fixed grey that vanishes on the dark themes and leaves
    /// a primary button full teal, so the whole face is drawn over here.
    static void PaintDisabledButton(object? sender, PaintEventArgs e)
    {
        if (sender is not Button { Enabled: false } b) return;
        bool primary = b.Tag as string == "primary";
        var r = b.ClientRectangle;
        using (var bg = new SolidBrush(primary ? Mix(Surface, Accent, .16f) : Mix(Surface, Back, .55f))) e.Graphics.FillRectangle(bg, r);
        using (var p = new Pen(Mix(primary ? Accent : Border, Back, .5f))) e.Graphics.DrawRectangle(p, 0, 0, r.Width - 1, r.Height - 1);
        TextRenderer.DrawText(e.Graphics, b.Text, b.Font, r, Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | (b.UseMnemonic ? 0 : TextFormatFlags.NoPrefix));
    }

    /// A label's colour by its Style tag: "muted", "warn", "gold", "good", "bad", and for the new shell "link" (gold,
    /// a clickable line), "danger" (a destructive action) and "accent".
    static Color TagColor(object? tag) => (tag as string) switch
    {
        "muted" => Muted, "warn" => Warn, "gold" => Heading, "link" => Gold, "good" => Good, "bad" or "danger" => Bad, "accent" => AccentText, _ => Text,
    };

    /// The link colour WinForms gives a LinkLabel nobody has coloured.
    static readonly Color StockLinkColor = new LinkLabel().LinkColor;

    /// The gold each link was given here last time (so a theme switch can tell it from a colour of its own).
    static readonly ConditionalWeakTable<LinkLabel, object> LinkGold = new();

    static void Style(Control c)
    {
        if (c is ScrollableControl { AutoScroll: true } scroll and not Form) DragScroll.Enable(scroll);   // click and drag to scroll
        if (c is ListView or ListBox or TreeView or TextBoxBase { Multiline: true } or (ScrollableControl { AutoScroll: true } and not Form)) NativeScrollbars(c);
        switch (c)
        {
            case ToggleSwitch t: t.BackColor = t.Parent?.BackColor ?? Back; t.Invalidate(); return;
            case TextBox tb: tb.BackColor = Surface; tb.ForeColor = Text; if (tb.BorderStyle == BorderStyle.Fixed3D) tb.BorderStyle = BorderStyle.FixedSingle; PlaceholderPainter.Attach(tb); FieldFrame.Attach(tb); tb.Invalidate(); return;
            case FoldingTree ft when StudioLook: ft.BackColor = Surface; ft.ForeColor = Text; ft.BorderStyle = BorderStyle.None; return;   // the Studio dropdown: no box
            case ListBox lb: lb.BackColor = Surface; lb.ForeColor = Text; lb.BorderStyle = BorderStyle.FixedSingle; FieldFrame.Attach(lb); return;
            case RichTextBox: c.BackColor = Surface; c.ForeColor = Text; return;
            case ComboBox cb: cb.BackColor = Surface; cb.ForeColor = Text; cb.FlatStyle = FlatStyle.Flat; FieldFrame.Attach(cb); cb.Invalidate(); return;
            case TreeView tv: tv.BackColor = Surface; tv.ForeColor = Text; tv.LineColor = Muted; return;
            case ListView lv:
                lv.BackColor = Surface; lv.ForeColor = Text;
                if (!lv.OwnerDraw)
                {
                    lv.OwnerDraw = true;
                    lv.DrawColumnHeader += (_, e) =>
                    {
                        using var b = new SolidBrush(SurfaceAlt);
                        e.Graphics.FillRectangle(b, e.Bounds);
                        using var p = new Pen(Border);
                        e.Graphics.DrawLine(p, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 4);
                        TextRenderer.DrawText(e.Graphics, e.Header?.Text, lv.Font, Rectangle.Inflate(e.Bounds, -4, 0), Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                    };
                    // selected rows are drawn here: Windows' own highlight (dark or light) leaves the text unreadable on these palettes
                    bool Own(int index) => lv.View == View.Details && !lv.CheckBoxes && lv.SelectedIndices.Contains(index);
                    lv.DrawItem += (_, e) => e.DrawDefault = !Own(e.ItemIndex);
                    lv.DrawSubItem += (_, e) =>
                    {
                        if (!Own(e.ItemIndex)) { e.DrawDefault = true; return; }
                        using (var b = new SolidBrush(SurfaceAlt)) e.Graphics.FillRectangle(b, e.Bounds);
                        if (e.ColumnIndex == 0) using (var a = new SolidBrush(Accent)) e.Graphics.FillRectangle(a, e.Bounds.X, e.Bounds.Y, 3, e.Bounds.Height);
                        var ink = e.Item?.ForeColor ?? Text;
                        if (ink.IsEmpty || ink.IsSystemColor) ink = Text;
                        int pad = e.ColumnIndex == 0 ? 5 : 6;
                        TextRenderer.DrawText(e.Graphics, e.SubItem?.Text, lv.Font, new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - pad - 2, e.Bounds.Height), ink,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                    };
                }
                return;
            case Button b:
                string? tag = b.Tag as string;
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = tag switch { "primary" or "accent" => Accent, "danger" => Bad, _ => Border };
                b.BackColor = tag == "primary" ? Accent : Surface;
                b.ForeColor = tag switch { "primary" => OnAccent, "danger" => Bad, "accent" => AccentText, _ => Text };
                if (StudioLook)
                {
                    // Studio's buttons: filled slabs with no visible frame (the theme's own colours: SurfaceAlt, the
                    // primary one Accent); hover lifts the fill a step and a press a step more (instant)
                    // an accent button keeps Surface under it: its teal text is 4.4:1 on Hyrule's SurfaceAlt
                    var fill = tag == "primary" ? Accent : tag == "accent" ? Surface : SurfaceAlt;
                    b.BackColor = fill;
                    b.FlatAppearance.BorderColor = tag switch { "primary" => Accent, "accent" => AccentText, "danger" => Bad, _ => SurfaceAlt };
                    b.FlatAppearance.BorderSize = 1;
                    b.FlatAppearance.MouseOverBackColor = Mix(fill, Text, .10f);
                    b.FlatAppearance.MouseDownBackColor = Mix(fill, Text, .20f);
                }
                else
                {
                    b.FlatAppearance.MouseOverBackColor = Color.Empty;
                    b.FlatAppearance.MouseDownBackColor = Color.Empty;
                }
                b.Paint -= PaintDisabledButton; b.Paint += PaintDisabledButton;
                if (b.Text == MoreGlyph) AdoptMore(b);
                if (MoreButtons.TryGetValue(b, out _)) { b.Paint -= PaintMoreDots; b.Paint += PaintMoreDots; }   // dots over a disabled face too
                return;
            case LinkLabel link:
                // a link reads gold in every theme (WhyLine fixes, toast actions, "Set it up"); its plain text by tag.
                // A link that sets its own colour keeps it (the Schedules DialoguePanel's teal links): only a link
                // still in WinForms' colour, or in the gold this gave it last time, is coloured here.
                if (link.LinkColor == StockLinkColor || (LinkGold.TryGetValue(link, out var given) && link.LinkColor == (Color)given))
                {
                    link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = Gold;
                    LinkGold.AddOrUpdate(link, Gold);
                    link.LinkBehavior = LinkBehavior.HoverUnderline;
                }
                link.DisabledLinkColor = Muted;
                link.ForeColor = link.Tag is null ? Muted : TagColor(link.Tag);
                link.BackColor = Color.Transparent;
                return;
            case CheckBox or Label or RadioButton:
                c.ForeColor = TagColor(c.Tag);
                c.BackColor = Color.Transparent;
                return;
            case HeadlessTabs: c.BackColor = Back; return;
            case TabControl tc:
                tc.DrawMode = TabDrawMode.OwnerDrawFixed;
                tc.SizeMode = TabSizeMode.Fixed;
                tc.ItemSize = new Size(230, 30);
                tc.DrawItem -= DrawTab;
                tc.DrawItem += DrawTab;
                tc.Invalidate();
                return;
            case Panel card when card.Tag as string is "card" or "result": card.BackColor = Surface; card.ForeColor = Text; card.Invalidate(); return;
            // the Studio design's carved panels show their carving through the body (its own controls stay solid)
            case SidePanel side: side.BackColor = Back; side.Body.BackColor = Ornaments.Carves || Sky.On ? Color.Transparent : Back; side.ForeColor = Text; side.Invalidate(); return;
            case HeaderTabs or PreviewFrame or SubTabs or TerminalBar: c.Invalidate(); return;
            case TabBox box: box.BackColor = Back; box.ForeColor = Text; box.Invalidate(); return;
            case StatusStrip ss: ss.BackColor = SurfaceAlt; ss.ForeColor = Text; foreach (ToolStripItem i in ss.Items) i.ForeColor = Text; return;
            default:
                c.BackColor = c is TabPage or Form or SplitContainer or SplitterPanel ? Back : c is Splitter ? Border : c.BackColor == Color.Transparent ? c.BackColor : Back;
                c.ForeColor = Text;
                // the Studio design's Dark sky: pages and the window paint it, plain containers let it show through
                // (a scrolling one stays solid: a see-through one smears as it scrolls)
                if (c is TabPage or Form) Sky.Hook(c);
                if (Sky.On && c.GetType() is var ty && (ty == typeof(Panel) || ty == typeof(FlowLayoutPanel) || ty == typeof(TableLayoutPanel) || c is Shell2.ContextBar)
                    && c is not ScrollableControl { AutoScroll: true }) c.BackColor = Color.Transparent;
                // a slider over the sky: see-through where Windows allows it (else it keeps the page colour)
                if (Sky.On && c is TrackBar) try { c.BackColor = Color.Transparent; } catch (ArgumentException) { }
                return;
        }
    }

    static void DrawTab(object? sender, DrawItemEventArgs e)
    {
        var tc = (TabControl)sender!;
        bool sel = e.Index == tc.SelectedIndex;
        var r = tc.GetTabRect(e.Index);
        using (var bg = new SolidBrush(Back)) e.Graphics.FillRectangle(bg, new Rectangle(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4));
        using (var b = new SolidBrush(sel ? Surface : Back)) e.Graphics.FillRectangle(b, r);
        if (sel) using (var a = new SolidBrush(Accent)) e.Graphics.FillRectangle(a, r.X, r.Bottom - 3, r.Width, 3);
        TextRenderer.DrawText(e.Graphics, tc.TabPages[e.Index].Text.Replace("&&", "&"), tc.Font, r, sel ? Text : Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    public static GraphicsPath Pill(RectangleF r)
    {
        float d = r.Height;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 90, 180);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 180);
        p.CloseFigure();
        return p;
    }
}

/// The pop-up menus (every right-click menu, the game picker, the working-mod menu): in Studio a dark slab with a
/// hairline frame, the hovered item a step lighter with a ruby bar at its left edge (as the Studio design's own lists mark the
/// picked row), white text, grey for what is off. A short fade in from 70% (menus are opened constantly). In the other
/// themes it is Windows' professional renderer with the colours each menu set, as before.
internal sealed class MenuLook : ToolStripProfessionalRenderer
{
    public MenuLook() : base(MenuColorTable.StudioLook()) { RoundedEdges = false; }

    static bool On => Theme.StudioLook;

    // ---- the fade in: pop-ups come in by opacity (hotkey pop-up, tooltips). Menus are opened often, so the menu is
    // there on its first frame (from 70%) and full within 80 ms (ease-out); closing is instant. (It came in from 0 over
    // 120 ms: the first frame showed nothing, and the menu read as late.)
    static readonly ConditionalWeakTable<ToolStrip, object> Hooked = new();
    internal const double StartOpacity = .7, FadeMs = 80;

    protected override void Initialize(ToolStrip toolStrip)
    {
        base.Initialize(toolStrip);
        Hook(toolStrip);
    }

    static void Hook(ToolStrip strip)
    {
        if (strip is not ToolStripDropDown dd || Hooked.TryGetValue(dd, out _)) return;
        Hooked.Add(dd, dd);
        System.Windows.Forms.Timer? timer = null;
        long start = 0;
        dd.Opening += (_, e) =>
        {
            if (!On || !SystemInformation.UIEffectsEnabled || e.Cancel) return;
            try { dd.Opacity = StartOpacity; } catch (Exception x) when (x is InvalidOperationException or System.ComponentModel.Win32Exception) { return; }
            start = Environment.TickCount64;
            timer?.Dispose();
            timer = new System.Windows.Forms.Timer { Interval = 15 };
            timer.Tick += (_, _) =>
            {
                double t = Math.Min(1, (Environment.TickCount64 - start) / FadeMs);
                double k = 1 - Math.Pow(1 - t, 3);   // ease-out
                try { dd.Opacity = StartOpacity + (1 - StartOpacity) * k; } catch (Exception x) when (x is InvalidOperationException or System.ComponentModel.Win32Exception or ObjectDisposedException) { t = 1; }
                if (t >= 1) { timer!.Stop(); timer.Dispose(); timer = null; }
            };
            timer.Start();
        };
        dd.Closed += (_, _) => { timer?.Stop(); timer?.Dispose(); timer = null; try { if (!dd.IsDisposed) dd.Opacity = 1; } catch (Exception x) when (x is InvalidOperationException or System.ComponentModel.Win32Exception) { } };
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        Hook(e.ToolStrip);   // a strip that took this renderer without Initialize (the manager's) fades from its next opening
        if (!On || e.ToolStrip is not ToolStripDropDown) { base.OnRenderToolStripBackground(e); return; }
        using var b = new SolidBrush(Theme.Surface);
        e.Graphics.FillRectangle(b, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        if (!On || e.ToolStrip is not ToolStripDropDown) { base.OnRenderToolStripBorder(e); return; }
        using var p = new Pen(Theme.Border);
        e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!On || e.ToolStrip is not ToolStripDropDown) { base.OnRenderMenuItemBackground(e); return; }
        if (!e.Item.Selected || !e.Item.Enabled) return;
        var r = new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height);
        using (var b = new SolidBrush(Theme.Hover)) e.Graphics.FillRectangle(b, r);
        int bar = Math.Max(2, (int)Math.Round(3 * e.ToolStrip.DeviceDpi / 96f));
        using (var a = new SolidBrush(Theme.GoldSolid)) e.Graphics.FillRectangle(a, r.X, r.Y + 2, bar, r.Height - 4);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (On)
        {
            var own = e.Item.ForeColor;
            bool unset = own.IsSystemColor || own.IsEmpty || own == SystemColors.ControlText;
            // an item coloured for another theme (made before a switch) reads in this one's text colour too
            e.TextColor = !e.Item.Enabled ? Theme.Muted : unset || Theme.Contrast(own, Theme.Surface) < 3 ? Theme.Text : own;
        }
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        if (On) e.ArrowColor = e.Item?.Enabled == false ? Theme.Muted : Theme.Text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        if (!On || e.ToolStrip is not ToolStripDropDown) { base.OnRenderSeparator(e); return; }
        int y = e.Item.Height / 2;
        using var p = new Pen(Theme.Border);
        e.Graphics.DrawLine(p, 8, y, e.Item.Width - 8, y);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        if (!On) { base.OnRenderItemCheck(e); return; }
        // a ruby tick, no box
        var r = e.ImageRectangle;
        var g = e.Graphics;
        var was = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float w = Math.Max(1.5f, r.Height / 8f);
        using var p = new Pen(Theme.AccentText, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(p, [new PointF(r.Left + r.Width * .2f, r.Top + r.Height * .52f), new PointF(r.Left + r.Width * .42f, r.Top + r.Height * .74f), new PointF(r.Left + r.Width * .8f, r.Top + r.Height * .28f)]);
        g.SmoothingMode = was;
    }
}

/// Draws a field's frame in <see cref="Theme.FieldBorder"/>, in every theme: Windows draws a bordered text box's or
/// list's frame in its own colours (Windows' light grey around a dark field), and WinForms draws a flat combo's
/// frame in Windows' white and its arrow box in Windows' grey, whatever the theme. Painted over after Windows, on
/// screen (WM_NCPAINT, WM_PAINT, and again after focus, hover and enable changes and a combo's list closing) and in
/// pictures of the window (WM_PRINT / WM_PRINTCLIENT, used by DrawToBitmap). The on-screen paths are tested through
/// <see cref="LiveSurfaceForTests"/>; how they look on a real screen still wants a look in the running app.
/// <see cref="Theme"/> attaches it to every text box, list and combo it styles; attaching again redraws.
internal sealed class FieldFrame : NativeWindow
{
    const int WM_PAINT = 0x000F, WM_NCPAINT = 0x0085, WM_PRINT = 0x0317, WM_PRINTCLIENT = 0x0318, PRF_NONCLIENT = 0x2, PRF_CLIENT = 0x4;
    const uint RDW_INVALIDATE = 0x1, RDW_FRAME = 0x400;

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, FieldFrame> Frames = new();
    readonly Control _c;

    /// Tests only: the on-screen paths draw here instead of on the window, so they can be checked without
    /// showing one (pictures go through WM_PRINT, a different path).
    [ThreadStatic] internal static Bitmap? LiveSurfaceForTests;

    public static void Attach(Control c)
    {
        if (Frames.TryGetValue(c, out var frame)) frame.Redraw();
        else Frames.Add(c, new FieldFrame(c));
    }

    FieldFrame(Control c)
    {
        _c = c;
        if (c.IsHandleCreated) AssignHandle(c.Handle);
        // a border change makes a new handle: the frame follows it
        c.HandleCreated += (_, _) => { if (Handle == IntPtr.Zero) AssignHandle(c.Handle); };
        c.HandleDestroyed += (_, _) => ReleaseHandle();
    }

    void Redraw()
    {
        if (_c.IsHandleCreated) RedrawWindow(_c.Handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_FRAME);
    }

    /// A text box or list with a one-pixel border of Windows' (FixedSingle): the frame is that border.
    bool Bordered => _c is TextBoxBase { BorderStyle: BorderStyle.FixedSingle } or ListBox { BorderStyle: BorderStyle.FixedSingle };

    /// A flat drop-down combo: WinForms paints its frame and arrow box in the client area.
    bool FlatCombo => _c is ComboBox { FlatStyle: FlatStyle.Flat } cb && cb.DropDownStyle != ComboBoxStyle.Simple;

    /// Messages after which Windows or WinForms may have painted the frame again outside WM_PAINT / WM_NCPAINT
    /// (focus and hover looks, a field turned on or off, a combo's list closing: WinForms reflects CBN_CLOSEUP back to
    /// the combo as WM_REFLECT + WM_COMMAND). The theme's frame is drawn again after each; it costs one rectangle.
    const int WM_SETFOCUS = 0x0007, WM_KILLFOCUS = 0x0008, WM_ENABLE = 0x000A, WM_MOUSELEAVE = 0x02A3, WM_REFLECT_COMMAND = 0x2000 + 0x0111;

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        try
        {
            switch (m.Msg)
            {
                case WM_NCPAINT when Bordered:
                case WM_PAINT when FlatCombo:
                case WM_SETFOCUS or WM_KILLFOCUS or WM_ENABLE or WM_MOUSELEAVE:
                case WM_REFLECT_COMMAND when FlatCombo:
                    DrawLive();
                    return;
                case WM_PRINTCLIENT when SingleLine && m.WParam != IntPtr.Zero:
                    {
                        using var g = Graphics.FromHdc(m.WParam);
                        PrintText(g);
                        return;
                    }
                case WM_PRINTCLIENT when FlatCombo && m.WParam != IntPtr.Zero:
                    {
                        using var g = Graphics.FromHdc(m.WParam);
                        ComboText(g);
                        Combo(g);
                        return;
                    }
                case WM_PRINT when m.WParam != IntPtr.Zero:
                    {
                        long what = m.LParam.ToInt64();
                        // after the children: an editable combo's own edit box prints blank over the text
                        if (FlatCombo && (what & PRF_CLIENT) != 0) { using var g = Graphics.FromHdc(m.WParam); ComboText(g); Combo(g); }
                        else if (Bordered && (what & PRF_NONCLIENT) != 0) { using var g = Graphics.FromHdc(m.WParam); Frame(g); }
                        return;
                    }
            }
        }
        catch (Exception e) when (e is ArgumentException or ExternalException or InvalidOperationException) { }   // a field going away mid-paint
    }

    /// On screen: a bordered field's frame on its window (the non-client border), a flat combo's on its client area
    /// (it has no non-client border); in a test, on <see cref="LiveSurfaceForTests"/>.
    void DrawLive()
    {
        if (!FlatCombo && !Bordered) return;
        if (LiveSurfaceForTests is { } surface)
        {
            using var g = Graphics.FromImage(surface);
            if (FlatCombo) Combo(g); else Frame(g);
            return;
        }
        if (FlatCombo) { using var g = Graphics.FromHwnd(Handle); Combo(g); return; }
        var dc = GetWindowDC(Handle);
        if (dc == IntPtr.Zero) return;
        try { using var g = Graphics.FromHdc(dc); Frame(g); }
        finally { ReleaseDC(Handle, dc); }
    }

    // ---- text in pictures. Windows' single-line edit control paints only its background when asked to print itself
    // (WM_PRINTCLIENT, what DrawToBitmap sends); its text it draws only on screen. A combo's selected text, and an
    // editable combo's edit box, print blank the same way. So every picture of the window (the screenshot checks)
    // showed these fields empty, themed or not; on screen Windows draws them itself and none of this runs.

    const int EM_GETRECT = 0x00B2, EM_GETFIRSTVISIBLELINE = 0x00CE;
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, ref RECT l);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

    /// A one-line text box (the Details Name box, Settings' paths, the Workshop's dump path).
    bool SingleLine => _c is TextBox { Multiline: false };

    /// A one-line box's text, printed where the box draws it: in its formatting rectangle, from its first visible
    /// character, as dots for a password. An empty box is left to the placeholder (PlaceholderPainter).
    void PrintText(Graphics g)
    {
        var tb = (TextBox)_c;
        if (tb.TextLength == 0) return;
        var rc = new RECT();
        SendMessage(Handle, EM_GETRECT, IntPtr.Zero, ref rc);
        var area = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
        if (area.Width <= 0 || area.Height <= 0) area = Rectangle.Inflate(tb.ClientRectangle, -1, 0);
        int first = Math.Clamp((int)SendMessage(Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero), 0, tb.TextLength);
        string text = tb.PasswordChar != '\0' ? new string(tb.PasswordChar, tb.TextLength) : tb.Text;
        var flags = TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        flags |= tb.TextAlign switch
        {
            HorizontalAlignment.Center => TextFormatFlags.HorizontalCenter,
            HorizontalAlignment.Right => TextFormatFlags.Right,
            _ => TextFormatFlags.Left,
        };
        using (var back = new SolidBrush(tb.BackColor)) g.FillRectangle(back, tb.ClientRectangle);
        TextRenderer.DrawText(g, text[first..], tb.Font, area, tb.Enabled ? tb.ForeColor : Theme.Muted, tb.BackColor, flags);
    }

    /// A flat combo's text (its selected item's, or what is typed in an editable one), printed left of the arrow box.
    /// An owner-drawn combo draws its own.
    void ComboText(Graphics g)
    {
        var cb = (ComboBox)_c;
        if (cb.DrawMode != DrawMode.Normal) return;
        var r = cb.ClientRectangle;
        int btn = SystemInformation.GetHorizontalScrollBarArrowWidthForDpi(cb.DeviceDpi);
        var area = Rectangle.FromLTRB(r.Left + 2, r.Top + 2, r.Right - btn - 2, r.Bottom - 2);
        if (area.Width <= 0 || area.Height <= 0) return;
        using (var back = new SolidBrush(cb.BackColor)) g.FillRectangle(back, area);
        if (cb.Text.Length == 0) return;
        TextRenderer.DrawText(g, cb.Text, cb.Font, area, cb.Enabled ? cb.ForeColor : Theme.Muted, cb.BackColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    /// The one-pixel frame around the whole window of the field.
    void Frame(Graphics g)
    {
        using var pen = new Pen(Theme.FieldBorder);
        g.DrawRectangle(pen, 0, 0, _c.Width - 1, _c.Height - 1);
    }

    /// Over WinForms' flat combo (FlatComboAdapter): the frame, the line before the arrow box, the arrow box and
    /// its arrow, where WinForms put them (the box is a scroll-bar arrow wide at the combo's DPI).
    void Combo(Graphics g)
    {
        var cb = (ComboBox)_c;
        var r = cb.ClientRectangle;
        if (r.Width < 4 || r.Height < 4) return;
        int btn = SystemInformation.GetHorizontalScrollBarArrowWidthForDpi(cb.DeviceDpi);
        var box = new Rectangle(r.Right - btn - 1, r.Top + 1, btn, r.Height - 2);
        using (var fill = new SolidBrush(cb.Enabled ? Theme.SurfaceAlt : Theme.Mix(Theme.Surface, Theme.Back, .55f))) g.FillRectangle(fill, box);
        if (!cb.Enabled)
        {
            // the ring WinForms leaves in Windows' grey around a combo that is off
            using var ring = new Pen(Theme.Mix(Theme.Surface, Theme.Back, .55f));
            g.DrawRectangle(ring, r.Left + 1, r.Top + 1, box.Left - r.Left - 2, r.Height - 3);
        }
        float a = Math.Max(2f, btn / 4f), cx = box.Left + box.Width / 2f, cy = box.Top + box.Height / 2f;
        var was = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var ink = new SolidBrush(cb.Enabled ? Theme.Text : Theme.Muted))
            g.FillPolygon(ink, [new PointF(cx - a, cy - a / 2), new PointF(cx + a, cy - a / 2), new PointF(cx, cy + a / 2)]);
        g.SmoothingMode = was;
        using var pen = new Pen(Theme.FieldBorder);
        g.DrawLine(pen, box.Left, r.Top + 1, box.Left, r.Bottom - 2);
        g.DrawRectangle(pen, r.Left, r.Top, r.Width - 1, r.Height - 1);
    }
}

/// An iOS-style on/off switch: teal track with a white knob when on, grey when off. Animates between states.
public sealed class ToggleSwitch : Control
{
    bool _checked;
    float _pos;  // 0 = off, 1 = on
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 12 };

    public event EventHandler? CheckedChanged;

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand;
        TabStop = true;
        Fit();
        _anim.Tick += (_, _) =>
        {
            // ease-out: move a fixed share of the remaining distance each tick (fast start, gentle settle, ~120 ms)
            float target = _checked ? 1 : 0;
            _pos += (target - _pos) * 0.35f;
            if (Math.Abs(_pos - target) < 0.02f) { _pos = target; _anim.Stop(); }
            Invalidate();
        };
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; _anim.Start(); CheckedChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// 2.7 lines wide and 1.5 lines tall in its font. Sized only here (layout, font, DPI), so AutoScale's pass
    /// can't scale it a second time.
    void Fit()
    {
        int l = Shell2.Metrics.L(this);
        var want = new Size((int)Math.Round(2.7 * l), (int)Math.Round(1.5 * l));
        if (Size != want) Size = want;
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Fit(); }
    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); Fit(); }
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { base.ScaleControl(factor, specified); Fit(); }

    /// Changes the state without raising CheckedChanged (used when the program, not the user, sets it).
    public void SetQuiet(bool value) { _checked = value; _pos = value ? 1 : 0; Invalidate(); }

    protected override void OnClick(EventArgs e) { base.OnClick(e); if (Enabled) Checked = !Checked; }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Space or Keys.Enter) Checked = !Checked; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new RectangleF(1, 1, Width - 3, Height - 3);
        Color on = Theme.Accent, off = Theme.Off;
        Color c = Color.FromArgb((int)(off.R + (on.R - off.R) * _pos), (int)(off.G + (on.G - off.G) * _pos), (int)(off.B + (on.B - off.B) * _pos));
        if (!Enabled) c = Color.FromArgb(120, c);
        using (var path = Theme.Pill(track)) using (var b = new SolidBrush(c)) g.FillPath(b, path);
        float k = track.Height - 4;
        float x = track.X + 2 + (track.Width - k - 4) * _pos;
        using (var kb = new SolidBrush(Color.White)) g.FillEllipse(kb, x, track.Y + 2, k, k);
        if (Focused) using (var p = new Pen(Color.FromArgb(90, Theme.Accent), 1.5f)) using (var path = Theme.Pill(RectangleF.Inflate(track, 0.5f, 0.5f))) g.DrawPath(p, path);
    }

    protected override void Dispose(bool disposing) { if (disposing) _anim.Dispose(); base.Dispose(disposing); }
}
