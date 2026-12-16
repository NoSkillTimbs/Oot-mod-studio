using System.Runtime.CompilerServices;
namespace OotModStudio.Gui;

/// <summary>
/// The app's language (1.5.4): the languages Ocarina of Time has been released in, and the translation of the window's
/// own words into the one picked. The English text stays in the code and is the key: <see cref="T"/> looks it up in
/// <see cref="LocData"/>, and a word with no translation (yet) stays English. The app's name, "OoT Mod Studio", is a
/// name, not a word: it is never translated, in the banner, the window's title or any sentence.
/// Controls are translated in place (<see cref="Attach"/>): each keeps its English text, so switching language always
/// starts from English, and a text the app sets later is translated as it is set.
/// </summary>
public static class Loc
{
    /// Every language the game was released in (N64, GameCube, Wii, 3DS and Switch releases, the iQue Player's Chinese
    /// included). Code, the language's own name. The order is the data's column order (LocData.Table, English left out).
    public static readonly (string Code, string Name)[] Languages =
    [
        ("en", "English"), ("ja", "日本語"), ("fr", "Français"), ("de", "Deutsch"), ("es", "Español"),
        ("it", "Italiano"), ("ko", "한국어"), ("zh-Hans", "简体中文"), ("zh-Hant", "繁體中文"),
    ];

    /// The name that is never translated.
    public const string AppName = "OoT Mod Studio";

    public static string Current { get; private set; } = "en";
    public static event Action? Changed;

    static int Column => Math.Max(0, Array.FindIndex(Languages, l => l.Code == Current) - 1);   // data columns skip English

    /// The text in the current language; English (and anything unknown) comes back as it is.
    public static string T(string english)
    {
        if (Current == "en" || string.IsNullOrEmpty(english) || english == AppName) return english;
        if (LocData.Table.TryGetValue(english, out var row) && Column < row.Length && row[Column].Length > 0) return row[Column];
        return english;
    }

    /// The control's text in English, whatever the language: code that finds a control by its words (a label, a status
    /// line) compares this, never <c>Text</c>, which is the translation while another language is on.
    public static string En(Control c) =>
        _orig.TryGetValue(c, out var o) && o.Text != null && c.Text == T(o.Text) ? o.Text : c.Text;

    /// A menu item's English text, the same way.
    public static string En(ToolStripItem i) => _items.TryGetValue(i, out var e) && i.Text == T(e) ? e : i.Text;

    // ---- controls ----
    static readonly ConditionalWeakTable<ToolStripItem, string> _items = new();

    /// A drop-down menu that is shown: its items (and theirs) are translated, each remembering its English text.
    static void Menu(ToolStripItemCollection items)
    {
        foreach (ToolStripItem i in items)
        {
            if (i is ToolStripSeparator) continue;
            if (!(_items.TryGetValue(i, out var e) && i.Text == T(e))) { _items.Remove(i); if (!string.IsNullOrEmpty(i.Text)) _items.Add(i, i.Text); }
            if (_items.TryGetValue(i, out var en)) { Seen(en); var t = T(en); if (i.Text != t) i.Text = t; }
            if (i is ToolStripDropDownItem d && d.HasDropDownItems) Menu(d.DropDownItems);
        }
    }
    sealed class Orig { public string? Text, Access, Placeholder; }
    static readonly ConditionalWeakTable<Control, Orig> _orig = new();
    static readonly HashSet<string> _seen = [];
    static bool _busy;
    static Filter? _filter;

    /// Starts translating: the window and every control now in it, every one added later, and every window the app
    /// shows afterwards (dialogs). Call once, with the main window.
    public static void Attach(Control root)
    {
        Walk(root);
        if (_filter != null) return;
        _filter = new Filter();
        Application.AddMessageFilter(_filter);
    }

    sealed class Filter : IMessageFilter
    {
        const int WM_SHOWWINDOW = 0x18;
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_SHOWWINDOW || m.WParam == 0) return false;
            var c = Control.FromHandle(m.HWnd);
            if (c is Form f && !_orig.TryGetValue(f, out _)) Walk(f);
            else if (c is ToolStripDropDown dd) Menu(dd.Items);
            return false;
        }
    }

    static void Walk(Control c)
    {
        if (c.IsDisposed) return;
        Hook(c);
        foreach (Control ch in c.Controls) Walk(ch);
    }

    /// Text the user types or picks (and the tab pages, which the code finds by their English names) is left alone;
    /// so is the main window's own title.
    static bool Translatable(Control c) => c is not (TextBoxBase or ComboBox or ListControl or UpDownBase or TabPage or LanguageButton or MainForm);

    static void Hook(Control c)
    {
        if (_orig.TryGetValue(c, out _)) return;
        _orig.Add(c, new Orig());
        c.ControlAdded += (_, e) => { if (e.Control != null) Walk(e.Control); };
        if (Translatable(c)) c.TextChanged += (_, _) => { if (!_busy) Apply(c); };
        Apply(c);
    }

    /// Takes the control's text as English (unless it is the translation put there before) and shows it translated.
    static void Apply(Control c)
    {
        if (!_orig.TryGetValue(c, out var o) || c.IsDisposed) return;
        bool was = _busy; _busy = true;
        try
        {
            if (Translatable(c))
            {
                var now = c.Text ?? "";
                if (!(o.Text != null && now == T(o.Text))) o.Text = now;
                if (o.Text is { Length: > 0 } en) { Seen(en); var t = T(en); if (c.Text != t) c.Text = t; }
            }
            if (c is not LanguageButton && !string.IsNullOrEmpty(c.AccessibleName))
            {
                var an = c.AccessibleName;
                if (!(o.Access != null && an == T(o.Access))) o.Access = an;
                Seen(o.Access!); var t = T(o.Access!); if (c.AccessibleName != t) c.AccessibleName = t;
            }
            if (c is TextBox tb && !string.IsNullOrEmpty(tb.PlaceholderText))
            {
                if (!(o.Placeholder != null && tb.PlaceholderText == T(o.Placeholder))) o.Placeholder = tb.PlaceholderText;
                Seen(o.Placeholder!); var t = T(o.Placeholder!); if (tb.PlaceholderText != t) tb.PlaceholderText = t;
            }
        }
        catch { /* a control that is going away */ }
        finally { _busy = was; }
    }

    static void ApplyAll(Control c) { Apply(c); foreach (Control ch in c.Controls) ApplyAll(ch); }

    /// Picks the language (a code from <see cref="Languages"/>), translates the open windows and tells the controls
    /// that paint their own words (the banner) through <see cref="Changed"/>.
    public static void Set(string code)
    {
        if (Languages.All(l => l.Code != code)) code = "en";
        if (code == Current) return;
        Current = code;
        foreach (Form f in Application.OpenForms) ApplyAll(f);
        Changed?.Invoke();
    }

    /// Only the start: sets the language without telling anyone (nothing exists yet).
    public static void Init(string? code) { if (code != null && Languages.Any(l => l.Code == code)) Current = code; }

    // ---- finding what is not translated yet ----
    static void Seen(string english) { lock (_seen) _seen.Add(english); }

    /// Every English text met so far that has no translation (one per line), for the data to be filled in.
    public static string Missing()
    {
        lock (_seen) return string.Join("\n", _seen.Where(s => s != AppName && !LocData.Table.ContainsKey(s)).OrderBy(s => s, StringComparer.Ordinal));
    }
}

/// <summary>The banner's language button: a globe and the language's own name; click for the list.</summary>
public sealed class LanguageButton : Control
{
    bool _hover;
    public LanguageButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = "Language";
        Loc.Changed += OnLoc;
        Fit();
    }
    void OnLoc() { Invalidate(); }
    protected override void Dispose(bool disposing) { if (disposing) Loc.Changed -= OnLoc; base.Dispose(disposing); }

    static string Glyph => HeaderTabs.IconFamily != null ? "" : "";   // globe

    /// The width the longest language name needs (so the banner doesn't shift when the language changes).
    public void Fit()
    {
        var f = Font;
        int w = Loc.Languages.Max(l => TextRenderer.MeasureText(l.Name, f).Width) + (Glyph.Length > 0 ? TextRenderer.MeasureText(Glyph, f).Width + 8 : 0) + 20;
        int h = TextRenderer.MeasureText("Ag", f).Height + 8;
        if (Size != new Size(w, h)) Size = new Size(w, h);
    }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnClick(EventArgs e) { base.OnClick(e); Open(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Enter or Keys.Space) Open(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    void Open()
    {
        var m = new ContextMenuStrip();
        foreach (var (code, name) in Loc.Languages)
        {
            var item = new ToolStripMenuItem(name) { Checked = code == Loc.Current };
            var c = code;
            item.Click += (_, _) => LanguagePicked?.Invoke(c);
            m.Items.Add(item);
        }
        m.Closed += (_, _) => BeginInvoke(m.Dispose);
        m.Show(this, new Point(0, Height));
    }

    /// The code the user picked (the window saves it and applies it).
    public event Action<string>? LanguagePicked;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var r = ClientRectangle;
        if (_hover || Focused) using (var b = new SolidBrush(Color.FromArgb(_hover ? 36 : 20, Theme.BandInk))) g.FillRectangle(b, r);
        var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        var name = Loc.Languages.First(l => l.Code == Loc.Current).Name;
        int x = r.X + 10;
        if (Glyph.Length > 0 && HeaderTabs.IconFamily is { } fam)
        {
            using var icon = new Font(fam, Font.SizeInPoints);
            var gs = TextRenderer.MeasureText(Glyph, icon);
            Theme.BandText(g, Glyph, icon, new Rectangle(x, 0, gs.Width, Height), Theme.BandInk, flags);
            x += gs.Width + 8;
        }
        Theme.BandText(g, name, Font, new Rectangle(x, 0, r.Right - x, Height), Theme.BandInk, flags);
    }
}
