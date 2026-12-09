using OotModStudio.Games;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui.Modes;

// Review 3, card 4 (AUD-B6): the page registry for the game button. Every top tab (and each of Files' two pages)
// says what it shows per game: its own content, a part of ModesPanel, a "not for this game" panel, or a control of
// its own for that game. The game switch applies the rule to every page, including pages added after it was wired
// (Track watches the tab controls), so a new tab can't miss the game switch again: a page nobody registered shows
// "not for this game" for the other games instead of the Switch editor.
//
// How a page registers (from any MainForm part, at any time, before or after its page exists):
//     _pages.Register("Audio", GameView.NotForGame("…"));                     // the other games: the generic panel
//     _pages.Register("Audio", game => game == GameModes.SwitchOot ? GameView.Own
//                                       : GameView.Custom(g => AudioFor(g)));  // the page's own control per game
//     _pages.Register("Settings", GameView.Own, follow: g => ApplyGameToSettings());   // the page follows the game itself
// A page is known by its id, not by what its tab says now (retest 2026-11-25, GP-N1): its Name when a rule is
// registered for that, else the text it had when the registry first saw it. A tab whose text changes later (a count,
// a rename, a translation) keeps its rule.
// OWNER: review 3 shell and nav.

/// What a page shows for a game.
public abstract record GameView
{
    GameView() { }

    /// The page's own content (the Switch game; or a page that follows the game by itself, as Settings).
    public sealed record OwnView : GameView;
    /// That part of ModesPanel (Mods, Characters, Workshop); any other name gets ModesPanel's note on what the game
    /// supports.
    public sealed record SectionView(string Part) : GameView;
    /// The generic "not for this game" panel, with an optional line on why or what's coming.
    public sealed record NotForGameView(string? Note) : GameView;
    /// A control of the page's own for that game, made once per game (the page's owner builds it).
    public sealed record CustomView(Func<GameMode, Control> Make) : GameView;

    public static readonly GameView Own = new OwnView();
    public static GameView Section(string section) => new SectionView(section);
    public static GameView NotForGame(string? note = null) => new NotForGameView(note);
    public static GameView Custom(Func<GameMode, Control> make) => new CustomView(make);
}

/// The registry: each page's rule, a host over each page, and the one Apply the game switch calls.
public sealed class GamePages
{
    public delegate GameView ViewFor(GameMode game);

    sealed record Rule(ViewFor View, Action<GameMode>? Follow);

    sealed class Host(TabPage page)
    {
        public readonly TabPage Page = page;
        /// The text the page had when it was first tracked (taken later when it had none yet): its id when no rule
        /// is registered for its Name.
        public string FirstText = page.Text;
        /// Made the first time the page is covered: a page that always shows itself (Audio, Settings) never gets
        /// one, so nothing of the registry's sits in a page that manages its own children.
        public Panel? Panel;
        /// The page's own controls hidden while the host covers it (shown again when it goes): keyboard and screen
        /// readers can't reach the Switch editor under another game's panel.
        public readonly List<Control> Hidden = [];
        public bool Covering;
        public Control? Content;
    }

    readonly Dictionary<string, Rule> _rules = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<TabPage, Host> _hosts = [];
    readonly Dictionary<(string Page, string Game), Control> _custom = [];
    readonly Func<Panel, GameMode, string, Control> _showSection;
    NotForGamePanel? _notFor;
    bool _applied;
    int _themed = -1;

    /// <param name="showSection">puts ModesPanel, arranged for a section, into a host and returns it (MainForm owns
    /// the panel)</param>
    public GamePages(Func<Panel, GameMode, string, Control> showSection) => _showSection = showSection;

    /// "Switch back to the Switch game" on the not-for-this-game panel.
    public Action? SwitchBack { get; set; }
    /// "Go to Mods" (or another page) on the not-for-this-game panel.
    public Action<string>? GoTo { get; set; }

    /// The game the pages were last shown for.
    public GameMode Game { get; private set; } = GameModes.SwitchOot;

    /// Registers (or replaces) what <paramref name="page"/> shows per game. <paramref name="follow"/>: called with
    /// the game when it changes, and once when registered after the first Apply (a page that adapts itself to the
    /// game: Settings' game cards, the Audio tab's own other-game page).
    public void Register(string page, ViewFor view, Action<GameMode>? follow = null)
    {
        _rules[page] = new Rule(view, follow);
        if (_applied) follow?.Invoke(Game);
        // the views the old rule made for this page are the registry's (GameView.Custom: "made once per game"):
        // dropped here, so disposed here (GP-N1: they were only forgotten, and their controls stayed alive)
        foreach (var k in _custom.Keys.Where(k => k.Page.Equals(page, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            if (!_custom.Remove(k, out var old)) continue;
            foreach (var h in _hosts.Values) if (h.Content == old) h.Content = null;
            if (old.IsDisposed) continue;
            old.Parent?.Controls.Remove(old);
            old.Dispose();
        }
    }

    /// Registers <paramref name="otherGames"/> for every game but the Switch one, which shows the page itself.
    public void Register(string page, GameView otherGames, Action<GameMode>? follow = null) =>
        Register(page, g => g == GameModes.SwitchOot ? GameView.Own : otherGames, follow);

    /// The page names registered.
    public IReadOnlyCollection<string> Registered => _rules.Keys;

    /// The pages tracked that no one registered (a test keeps this empty).
    public IReadOnlyList<string> Unregistered => _hosts.Values.Select(IdOf).Where(t => !_rules.ContainsKey(t)).ToList();

    /// The page's stable id: its Name when a rule is registered for it, else the text it had when first tracked.
    /// Never what its tab says now.
    string IdOf(Host h)
    {
        if (h.Page.Name is { Length: > 0 } name && _rules.ContainsKey(name)) return name;
        if (h.FirstText.Length == 0) h.FirstText = h.Page.Text;   // tracked before it was given its text
        return h.FirstText;
    }

    /// What the page with the id <paramref name="page"/> shows for <paramref name="game"/>. A page with no rule:
    /// itself for the Switch game, "not for this game" for the others.
    public GameView ViewOf(string page, GameMode game) =>
        _rules.TryGetValue(page, out var r) ? r.View(game) : game == GameModes.SwitchOot ? GameView.Own : GameView.NotForGame();

    /// Makes a host over every page of <paramref name="tabs"/>, now and whenever a page is added later.
    public void Track(TabControl tabs)
    {
        foreach (TabPage p in tabs.TabPages) Add(p);
        tabs.ControlAdded += (_, e) => { if (e.Control is TabPage p) Add(p); };
        tabs.ControlRemoved += (_, e) => { if (e.Control is TabPage p && _hosts.Remove(p, out var h)) Uncover(h); };
    }

    void Add(TabPage page)
    {
        if (_hosts.ContainsKey(page)) return;
        var host = new Host(page);
        // a page that builds its content later (on first show) while another game's panel covers it
        page.ControlAdded += (_, e) =>
        {
            if (e.Control is not { } c || c == host.Panel || !host.Covering) return;
            if (OwnVisible(c)) { c.Visible = false; host.Hidden.Add(c); }
            host.Panel?.BringToFront();
        };
        _hosts[page] = host;
    }

    /// The page's host, made the first time it is needed.
    static Panel PanelOf(Host host)
    {
        if (host.Panel is { } made) return made;
        var page = host.Page;
        // not docked: a docked Fill panel only gets what the tab's own side panels leave; anchored to every edge it
        // covers the whole tab
        var panel = host.Panel = new Panel { Visible = false, Bounds = page.ClientRectangle, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, Name = "GameHost" };
        page.Controls.Add(panel);
        panel.BringToFront();
        page.Resize += (_, _) => { if (panel.Size != page.ClientSize) panel.Bounds = page.ClientRectangle; };
        return panel;
    }

    /// Shows <paramref name="game"/>'s view of <paramref name="current"/> (the leaf page in view) and takes every
    /// other host away; every registered page's follow is told the game.
    public void Apply(GameMode game, TabPage? current)
    {
        bool changed = !_applied || game != Game;
        Game = game;
        _applied = true;
        if (changed) foreach (var r in _rules.Values.ToList()) r.Follow?.Invoke(game);
        foreach (var h in _hosts.Values) if (h.Page != current) Uncover(h);
        if (current == null || !_hosts.TryGetValue(current, out var host)) return;
        string id = IdOf(host);
        var view = ViewOf(id, game);
        if (view is GameView.OwnView) { Uncover(host); return; }
        var panel = PanelOf(host);
        switch (view)
        {
            case GameView.SectionView s:
                host.Content = _showSection(panel, game, s.Part);
                break;
            case GameView.NotForGameView n:
            {
                var notFor = _notFor ??= new NotForGamePanel { Dock = DockStyle.Fill };
                notFor.SwitchBack = SwitchBack;
                notFor.GoTo = GoTo;
                LayoutHold.Run(panel, () =>
                {
                    if (notFor.Parent != panel) panel.Controls.Add(notFor);
                    notFor.Show(current.Text, game, n.Note);
                });
                host.Content = notFor;
                break;
            }
            case GameView.CustomView c:
            {
                var key = (id, game.Id);
                if (!_custom.TryGetValue(key, out var made) || made.IsDisposed) _custom[key] = made = c.Make(game);
                made.Dock = DockStyle.Fill;
                if (made.Parent != panel) LayoutHold.Run(panel, () => panel.Controls.Add(made));
                foreach (Control other in panel.Controls) if (other != made) other.Visible = false;
                made.Visible = true;
                host.Content = made;
                break;
            }
        }
        if (host.Content != null) foreach (Control other in panel.Controls) other.Visible = other == host.Content;
        Cover(host);
        if (_themed != Theme.Version) { _themed = Theme.Version; _themedHosts.Clear(); }
        if (_themedHosts.Add(panel)) Theme.Apply(panel);
    }

    readonly HashSet<Panel> _themedHosts = [];

    static void Cover(Host h)
    {
        var panel = PanelOf(h);
        if (panel.Bounds != h.Page.ClientRectangle) panel.Bounds = h.Page.ClientRectangle;
        if (!h.Covering)
        {
            h.Covering = true;
            foreach (Control c in h.Page.Controls)
                if (c != panel && OwnVisible(c)) { c.Visible = false; h.Hidden.Add(c); }
        }
        panel.Visible = true;
        panel.BringToFront();
    }

    static void Uncover(Host h)
    {
        if (h.Panel != null) h.Panel.Visible = false;
        if (!h.Covering) return;
        h.Covering = false;
        foreach (var c in h.Hidden) if (!c.IsDisposed) c.Visible = true;
        h.Hidden.Clear();
    }

    static readonly System.Reflection.MethodInfo? GetState = typeof(Control).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
        .FirstOrDefault(m => m.Name == "GetState" && m.GetParameters().Length == 1);

    /// The control's own Visible setting: Visible says false for everything on a page that isn't on screen (the
    /// window before it shows, a tab not picked), and the cover has to know what the page itself shows.
    internal static bool OwnVisible(Control c)
    {
        if (GetState == null) return c.Visible;
        try
        {
            var p = GetState.GetParameters()[0].ParameterType;
            return (bool)GetState.Invoke(c, [p.IsEnum ? Enum.ToObject(p, 0x00000002) : 0x00000002])!;   // STATE_VISIBLE
        }
        catch (Exception e) when (e is System.Reflection.TargetInvocationException or ArgumentException or InvalidCastException) { return c.Visible; }
    }

    /// The page's own content is what shows (no other game's panel over it).
    public bool ShowsOwn(TabPage page) => !_hosts.TryGetValue(page, out var h) || !h.Covering;

    /// What covers <paramref name="page"/> now (null: the page itself shows). Tests.
    public Control? CoverOf(TabPage page) => _hosts.TryGetValue(page, out var h) && h.Covering ? h.Content : null;

    /// The pages tracked (tests).
    public IEnumerable<TabPage> Pages => _hosts.Keys;
}

/// The generic "not for this game" page: what the tab is, that the chosen game doesn't have it (yet), and the ways
/// on: back to the Switch game, or to the pages that do work for this game.
public sealed class NotForGamePanel : Panel
{
    readonly Label _title = new() { Dock = DockStyle.Top, AutoSize = false, Tag = "gold", UseMnemonic = false };
    readonly Label _text = new() { Dock = DockStyle.Top, AutoSize = false, Tag = "muted", UseMnemonic = false };
    readonly Label _note = new() { Dock = DockStyle.Top, AutoSize = false, UseMnemonic = false };
    readonly FlowLayoutPanel _buttons = new() { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
    readonly Button _switchBack = new() { AutoSize = true };
    readonly Button _mods = new() { Text = "Go to Mods", AutoSize = true };
    readonly Button _workshop = new() { Text = "Go to Workshop", AutoSize = true };

    public Action? SwitchBack { get; set; }
    public Action<string>? GoTo { get; set; }

    /// The page shown (tests).
    public string PageName { get; private set; } = "";
    public string Title => _title.Text;

    public NotForGamePanel()
    {
        AutoScroll = true;
        AccessibleRole = AccessibleRole.Pane;
        _title.Font = Theme.TitleFont(15f);
        _switchBack.Click += (_, _) => SwitchBack?.Invoke();
        _mods.Click += (_, _) => GoTo?.Invoke("Mods");
        _workshop.Click += (_, _) => GoTo?.Invoke("Workshop");
        _switchBack.Tag = "primary";
        _buttons.Controls.AddRange([_switchBack, _mods, _workshop]);
        // docked top: the last added is the top one
        Controls.AddRange([_buttons, _note, _text, _title]);
        Resize += (_, _) => Fit();
    }

    /// Fills the panel for <paramref name="page"/> in <paramref name="game"/>.
    public void Show(string page, GameMode game, string? note)
    {
        PageName = page;
        string name = ModesPanel.ShortTitle(game);
        _title.Text = $"{page} isn't available for {name}";
        AccessibleName = _title.Text;
        _text.Text = Explain(page, game);
        _note.Text = note ?? "";
        _note.Visible = _note.Text.Length > 0;
        _switchBack.Text = $"Switch to {ModesPanel.ShortTitle(GameModes.SwitchOot)}";
        Fit();
    }

    /// The line under the title: what the tab is for, and what this game does have. Only the parts the game has
    /// are named (GP-N1's wording: every game was told "Characters shows who can be replaced" and "Files › Workshop
    /// builds a mod", also one with no characters listed or nothing the studio can build for it).
    internal static string Explain(string page, GameMode game)
    {
        string name = ModesPanel.ShortTitle(game);
        var parts = new List<string> { "Mods installs your mods" };
        if (game.Characters.Count > 0) parts.Add("Characters shows who can be replaced");
        // Workshop for the other games is ModesPanel's build panel: "Make a Link replacement" with its Build mod
        // button (N64), or "3DS character files" (a character file's textures changed and added to the library)
        if (game.Platform == Platform.Ctr) parts.Add("Files › Workshop changes a character file's textures for a mod");
        else if (game.FeatureOf(Feature.ModelImport).Support != Support.No) parts.Add("Files › Workshop builds a mod");
        string has = parts.Count switch
        {
            1 => parts[0],
            2 => parts[0] + " and " + parts[1],
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + ", and " + parts[^1],
        };
        return $"The {page} tab edits the Switch game's files. For {name}, {has}. The game button at the top right switches games.";
    }

    void Fit()
    {
        int s = Metrics.S(this), l = Metrics.L(this);
        var pad = new Padding(4 * l, 3 * l / 2, 4 * l, l);
        if (Padding != pad) Padding = pad;
        int w = Math.Max(200, ClientSize.Width - Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
        foreach (var lab in new[] { _title, _text, _note })
        {
            int h = lab.Text.Length == 0 ? 0 : TextRenderer.MeasureText(lab.Text, lab.Font, new Size(w, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + s;
            if (lab.Height != h) lab.Height = h;
        }
        var m = new Padding(0, s, s, 0);
        foreach (Control b in _buttons.Controls) if (b.Margin != m) b.Margin = m;
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); _title.Font = Theme.TitleFont(15f); Fit(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Fit(); }
}
