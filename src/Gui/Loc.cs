using System.Runtime.InteropServices;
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
public static partial class Loc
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

    /// The text in the current language; English (and anything unknown) comes back as it is. A text the app composed
    /// ("3 mods changed") is found by its pattern ("{0} mod{1} changed"), else part by part (lines, " · " pieces).
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(english))]
    public static string? T(string? english)
    {
        if (string.IsNullOrEmpty(english) || english == AppName) return english;
        if (Current == "en") return QuotedButtons(english, english);
        string lang = Current;
        if (_cache.TryGetValue((lang, english), out var had)) return had;
        string result = QuotedButtons(english, Translate(english, 0));
        if (_cache.Count > 20_000) _cache.Clear();
        _cache[(lang, english)] = result;
        return result;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), string> _cache = new();

    static string? Exact(string english)
    {
        int column = Column;
        return LocData.Table.TryGetValue(english, out var row) && column < row.Length && row[column].Length > 0 ? row[column] : null;
    }

    static string Translate(string s, int depth)
    {
        if (Exact(s) is { } hit) return hit;
        if (depth > 3 || s.Length < 2) return s;
        // a log line's time stays in front
        if (s.Length > 11 && s[0] == '[' && s[9] == ']' && s[10] == ' ') return s[..11] + Translate(s[11..], depth + 1);
        foreach (var p in Patterns.Value)
        {
            if (!s.Contains(p.Anchor, StringComparison.Ordinal) || p.Regex.Match(s) is not { Success: true } m) continue;
            if (Exact(p.English) is not { } form) continue;
            // words as few as "{0} to the {1}" are in any sentence: such a pattern takes short pieces only
            if (p.Loose && m.Groups.Cast<System.Text.RegularExpressions.Group>().Skip(1).Any(g => g.Value.Length > 30 || g.Value.Contains(": ", StringComparison.Ordinal) || g.Value.Contains(". ", StringComparison.Ordinal))) continue;
            for (int i = 0; i < p.Holes.Length; i++)
            {
                // the plural "s" of "{0} thing{1}": only French and Spanish words take it
                string piece = m.Groups[i + 1].Value;
                bool plural = piece is "s" or "es" && Current is not ("fr" or "es");
                form = form.Replace("{" + p.Holes[i] + "}", plural ? "" : Translate(piece, depth + 1));
            }
            return form;
        }
        string trimmed = s.Trim();
        if (trimmed.Length != s.Length && trimmed.Length > 0) { int at = s.IndexOf(trimmed, StringComparison.Ordinal); return s[..at] + Translate(trimmed, depth + 1) + s[(at + trimmed.Length)..]; }
        // a heading the window shows in capitals ("CHANGES"): found by its ordinary form
        if (s.Any(char.IsLetter) && s == s.ToUpperInvariant() && UpperKeys.Value.TryGetValue(s, out var plain) && Exact(plain) is { } cased) return cased.ToUpperInvariant();
        // symbols around a text ("✦ Guide", "Animations ▾", "Refresh…"): the words are translated, the symbols stay
        int lead = 0, tail = s.Length;
        while (lead < s.Length && !char.IsLetterOrDigit(s[lead]) && s[lead] != '{') lead++;
        while (tail > lead && !char.IsLetterOrDigit(s[tail - 1]) && s[tail - 1] != '}') tail--;
        if (lead > 0 && lead < s.Length && Translate(s[lead..], depth + 1) is var after && after != s[lead..]) return s[..lead] + after;
        if (tail > lead && (lead > 0 || tail < s.Length))
        {
            string core = s[lead..tail], suffix = s[tail..];
            string done = Translate(core, depth + 1);
            if (done == core && suffix.Length > 0 && Exact(core + suffix.TrimEnd()) is { } withSuffix) return s[..lead] + withSuffix;
            if (done != core) return s[..lead] + done + suffix;
        }
        // "Label: what it says" (Into: Player, Game: Ocarina of Time): the label and the rest each on their own
        if (s.IndexOf(": ", StringComparison.Ordinal) is int colon and > 1 && Exact(s[..(colon + 1)]) is { } label)
            return label + " " + Translate(s[(colon + 2)..], depth + 1);
        foreach (var separator in new[] { "\r\n", "\n", " · " })
            if (s.Contains(separator, StringComparison.Ordinal))
                return string.Join(separator, s.Split(separator).Select(part => Translate(part, depth + 1)));
        return s;
    }

    static readonly Lazy<Dictionary<string, string>> UpperKeys = new(() =>
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var k in LocData.Table.Keys) if (!k.Contains('{') && k.Length < 60) d.TryAdd(k.ToUpperInvariant(), k);
        return d;
    });

    sealed record Pattern(string English, System.Text.RegularExpressions.Regex Regex, string[] Holes, string Anchor, bool Loose);

    static readonly System.Text.RegularExpressions.Regex Hole = new(@"\{(\d+)\}");
    static readonly Lazy<Pattern[]> Patterns = new(() => LocData.Table.Keys
        .Select(k =>
        {
            var parts = Hole.Split(k);   // literal, number, literal, number…
            var literals = parts.Where((_, i) => i % 2 == 0).ToArray();
            if (literals.Length < 2 || literals.Sum(l => l.Count(char.IsLetter)) < 3) return null;   // a near-empty pattern would match anything
            var holes = parts.Where((_, i) => i % 2 == 1).ToArray();
            string rx = "^" + string.Join("(.*?)", literals.Select(System.Text.RegularExpressions.Regex.Escape)) + "$";
            return new Pattern(k, new System.Text.RegularExpressions.Regex(rx, System.Text.RegularExpressions.RegexOptions.Singleline), holes, literals.MaxBy(l => l.Length)!, literals.Sum(l => l.Count(char.IsLetter)) < 8);
        })
        .OfType<Pattern>().OrderByDescending(p => Hole.Replace(p.English, "").Length).ToArray());

    /// The control's text in English, whatever the language: code that finds a control by its words (a label, a status
    /// line) compares this, never <c>Text</c>, which is the translation while another language is on.
    public static string En(Control c) =>
        _orig.TryGetValue(c, out var o) && o.Text != null && c.Text == o.TextShown ? o.Text : c.Text;

    /// A menu item's English text, the same way.
    public static string En(ToolStripItem i) => _items.TryGetValue(i, out var e) && i.Text == e.Shown ? e.En : i.Text;

    // ---- controls ----
    sealed class ItemText { public string En = "", Shown = ""; }
    static readonly ConditionalWeakTable<ToolStripItem, ItemText> _items = new();

    /// A drop-down menu that is shown: its items (and theirs) are translated, each remembering its English text.
    static void Menu(ToolStripItemCollection items)
    {
        foreach (ToolStripItem i in items)
        {
            if (i is ToolStripSeparator) continue;
            if (!(_items.TryGetValue(i, out var e) && i.Text == e.Shown)) { _items.Remove(i); if (!string.IsNullOrEmpty(i.Text)) _items.Add(i, new ItemText { En = i.Text, Shown = i.Text }); }
            if (_items.TryGetValue(i, out var en)) { Seen(en.En); var t = T(en.En); if (i.Text != t) i.Text = t; en.Shown = t; }
            if (i is ToolStripDropDownItem d && d.HasDropDownItems) Menu(d.DropDownItems);
        }
    }
    sealed class Orig { public string? Text, Access, Placeholder, TextShown, AccessShown, PlaceShown; }
    static readonly ConditionalWeakTable<Control, Orig> _orig = new();
    static readonly HashSet<string> _seen = [];
    static bool _busy;

    /// Starts translating: the window and every control now in it, every one added later, and every window the app
    /// shows afterwards (dialogs). Call once, with the main window.
    public static void Attach(Control root)
    {
        Walk(root);
        Watch();
    }

    // WM_SHOWWINDOW is sent to a window, never posted, so a message filter doesn't see it: a hook on this thread does.
    delegate nint SentProc(int code, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential)] struct Sent { public nint LParam, WParam; public int Message; public nint Window; }
    [DllImport("user32.dll")] static extern nint SetWindowsHookEx(int hook, SentProc proc, nint module, uint thread);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [ThreadStatic] static SentProc? _watch;

    static void Watch()
    {
        if (_watch != null) return;
        _watch = (code, wParam, lParam) =>
        {
            const int WM_SHOWWINDOW = 0x18;
            if (code >= 0 && Marshal.PtrToStructure<Sent>(lParam) is { Message: WM_SHOWWINDOW, WParam: not 0 } m)
            {
                // Windows calls this: an error leaving it would end the app, and a window half translated is no reason to
                try
                {
                    var c = Control.FromHandle(m.Window);
                    if (c is Form f && !_orig.TryGetValue(f, out _)) Walk(f);
                    else if (c is ToolStripDropDown dd) Menu(dd.Items);
                }
                catch (Exception e) when (e is not OutOfMemoryException) { System.Diagnostics.Debug.WriteLine(e); }
            }
            return CallNextHookEx(0, code, wParam, lParam);
        };
        SetWindowsHookEx(4 /* WH_CALLWNDPROC */, _watch, 0, GetCurrentThreadId());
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
        if (c is ComboBox { DropDownStyle: ComboBoxStyle.DropDownList } combo)
        {
            combo.FormattingEnabled = true;
            combo.Format += (_, e) => { if (Current != "en" && (e.Value ?? e.ListItem)?.ToString() is { } item) e.Value = T(item); };
        }
        if (c is DataGridView grid)
            grid.CellFormatting += (_, e) => { if (Current != "en" && e.Value is string cell) { e.Value = T(cell); e.FormattingApplied = true; } };
        c.ControlAdded += (_, e) => { if (e.Control != null) Walk(e.Control); };
        if (Translatable(c)) c.TextChanged += (_, _) => { if (!_busy) Apply(c); };
        if (c is Label or Button)
        {
            c.TextChanged += (_, _) => Fit(c);
            c.SizeChanged += (_, _) => Fit(c);
        }
        if (c is Button) c.MouseEnter += (_, _) => Help(c);
        Apply(c);
        Fit(c);
    }

    /// A label or button of a fixed size whose words need more room than that gets a slightly smaller font (down to
    /// three quarters), and its own font back when they fit again.
    static readonly ConditionalWeakTable<Control, Sized> _sized = new();
    sealed class Sized { public Font? Own, Small; public int Height, Grown; }
    static bool _fitting;
    static readonly Dictionary<(Font, float), Font> _smallFonts = new();
    static void Fit(Control c)
    {
        if (_fitting || c.IsDisposed || c.AutoSize || c.Width <= 0 || c.Height <= 0 || c is not (Label or Button)) return;
        var s = _sized.GetOrCreateValue(c);
        if (s.Small == null || !ReferenceEquals(c.Font, s.Small)) { s.Own = c.Font; s.Small = null; }
        var own = s.Own!;
        bool Fits(Font f)
        {
            var need = System.Windows.Forms.TextRenderer.MeasureText(c.Text, f, new Size(c.Width, int.MaxValue), TextFormatFlags.WordBreak);
            return need.Width <= c.Width + 4 && need.Height <= c.Height + 4;
        }
        // a new font makes a label take the size it was given last, in the middle of the layout that has just docked it
        // (its 100 px default: titles read "Equip…"): the size it has stays
        void Set(Font f) { var size = c.Size; c.Font = f; if (c.Size != size) c.Size = size; }
        _fitting = true;
        try
        {
            // a description across the top of a card wraps: it gets taller, and keeps the same letters as its neighbours
            if (c is Label { Dock: DockStyle.Top } && !c.Text.Contains('\\'))
            {
                if (s.Height == 0 || c.Height != s.Grown) s.Height = s.Grown = c.Height;
                // the label's own measure: it wraps a little narrower than plain text does
                int height = Math.Max(s.Height, c.GetPreferredSize(new Size(c.Width, 0)).Height);
                if (c.Height != height) c.Height = s.Grown = height;
                return;
            }
            if (string.IsNullOrEmpty(c.Text) || Fits(own)) { if (s.Small != null) { Set(own); s.Small = null; } return; }
            Font? pick = null;
            for (float k = 0.95f; k >= 0.74f; k -= 0.05f)
            {
                // kept and never disposed: other controls may take a label's font as their own
                if (!_smallFonts.TryGetValue((own, k), out pick)) _smallFonts[(own, k)] = pick = new Font(own.FontFamily, own.Size * k, own.Style, own.Unit);
                if (Fits(pick)) break;
            }
            Set(s.Small = pick!);
        }
        finally { _fitting = false; }
    }

    /// Takes the control's text as English (unless it is the translation put there before) and shows it translated.
    /// Column headings of the lists and grids, each keeping its English.
    static readonly ConditionalWeakTable<object, ItemText> _headings = new();
    static void Columns(Control c)
    {
        if (c is DataGridView grid)
            foreach (DataGridViewColumn col in grid.Columns) col.HeaderText = Heading(col, col.HeaderText);
        else if (c is ListView list)
            foreach (ColumnHeader col in list.Columns) col.Text = Heading(col, col.Text);
    }
    static string Heading(object column, string now)
    {
        if (!(_headings.TryGetValue(column, out var h) && now == h.Shown)) { h = new ItemText { En = now }; _headings.AddOrUpdate(column, h); }
        return h.Shown = T(h.En);
    }

    static void Apply(Control c)
    {
        if (!_orig.TryGetValue(c, out var o) || c.IsDisposed) return;
        bool was = _busy; _busy = true;
        try
        {
            if (Translatable(c))
            {
                var now = c.Text ?? "";
                if (!(o.Text != null && now == o.TextShown)) o.Text = now;
                if (o.Text is { Length: > 0 } en) { Seen(en); var t = c is Button && ButtonFor(en) is { } b ? b.Label : T(en); if (c is Button btn && ButtonFor(en) != null) Shrinks(btn); if (c.Text != t) { c.Text = t; if (c is Button) c.Parent?.PerformLayout(c, "Text"); } o.TextShown = t; if (c is Button) Help(c); }
            }
            if (c is not LanguageButton && !string.IsNullOrEmpty(c.AccessibleName))
            {
                var an = c.AccessibleName;
                if (!(o.Access != null && an == o.AccessShown)) o.Access = an;
                Seen(o.Access!); var t = T(o.Access!); if (c.AccessibleName != t) c.AccessibleName = t; o.AccessShown = t;
            }
            if (c is TextBox tb && !string.IsNullOrEmpty(tb.PlaceholderText))
            {
                if (!(o.Placeholder != null && tb.PlaceholderText == o.PlaceShown)) o.Placeholder = tb.PlaceholderText;
                Seen(o.Placeholder!); var t = T(o.Placeholder!); if (tb.PlaceholderText != t) tb.PlaceholderText = t; o.PlaceShown = t;
            }
        }
        catch { /* a control that is going away */ }
        finally { _busy = was; }
    }

    static void ApplyAll(Control c) { Apply(c); Columns(c); foreach (Control ch in c.Controls) ApplyAll(ch); }

    /// Picks the language (a code from <see cref="Languages"/>), translates the open windows and tells the controls
    /// that paint their own words (the banner) through <see cref="Changed"/>.
    public static void Set(string code)
    {
        if (Languages.All(l => l.Code != code)) code = "en";
        if (code == Current) return;
        Current = code;
        foreach (Form f in Application.OpenForms) ApplyAll(f);
        Changed?.Invoke();
        // the controls that paint their own words measure and draw them again
        foreach (Form f in Application.OpenForms) { f.PerformLayout(); f.Invalidate(true); }
    }

    /// Only the start: sets the language without telling anyone (nothing exists yet).
    public static void Init(string? code) { if (code != null && Languages.Any(l => l.Code == code)) Current = code; }

    // ---- finding what is not translated yet ----
    static void Seen(string english) { lock (_seen) _seen.Add(english); }

    /// Every English text met so far that has no translation (one per line), for the data to be filled in.
    public static string Missing()
    {
        lock (_seen) return string.Join("\n", _seen.Where(s => s != AppName && !LocData.Table.ContainsKey(s) && T(s) == s).OrderBy(s => s, StringComparer.Ordinal));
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
