using OotModStudio.Games;
using OotModStudio.Gui.Modes;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

// Which game the app edits: the Switch game (every tab as it is) or N64 Ocarina of Time / Majora's Mask, Ocarina of
// Time 3D / Majora's Mask 3D. The game button at the right end of the header picks it. The app keeps its tabs and
// layout; for a game other than the Switch one, each tab shows that game's part of ModesPanel over its own content:
// Mods = the game's library and installs, Characters = its characters, Workshop = building a mod, and the tabs that
// only exist for the Switch game say so and list what the game supports. Settings is one page, but its game cards
// follow the game: each game has its own files and emulator/port/recomp (MainForm.GameSettings.cs).
// Hook: MainForm's constructor calls InitGameSwitch(header, tabs) once the tabs and header exist.
// Files' two pages (Models, Workshop) each get their own host, under Files' sub-tabs, so the
// sub-tabs stay usable for another game; the game button is sized from its text and the header keeps room for it.
public sealed partial class MainForm
{
    readonly GameButton _gameButton = new() { BackColor = Color.Transparent, Anchor = AnchorStyles.Top | AnchorStyles.Right };
    ModesConfig _modesCfg = null!;
    ModesPanel? _modes;
    GameMode _game = GameModes.SwitchOot;

    /// The page registry (Gui\Modes\GamePages.cs): what every page shows per game. A page added
    /// after this was wired (Audio) gets its host too, and a page nobody registered shows "not for this game".
    GamePages _pages = null!;

    /// Tests: the window reads and saves the game choice here instead of the user's modes.json (null: a throwaway
    /// file per test run, so the Switch game is picked and nothing of the user's is written).
    [ThreadStatic] internal static string? ModesFileForTests;

    static string? ModesFile => !OotModStudio.Workspace.StudioConfig.RunningUnderTests ? null
        : ModesFileForTests ?? Path.Combine(Path.GetTempPath(), $"oms-test-modes-{Environment.ProcessId}-{Environment.CurrentManagedThreadId}.json");

    void InitGameSwitch(HeaderTabs header, HeadlessTabs tabs)
    {
        _modesCfg = ModesConfig.Load(ModesFile);
        _game = GameModes.Get(_modesCfg.CurrentMode) ?? GameModes.SwitchOot;
        header.Controls.Add(_gameButton);
        // 2S from the right edge (left of the window's caption buttons when the app draws its own frame), centred on
        // the header's line; the tabs keep that room free
        void Place()
        {
            int s = Metrics.S(_gameButton);
            header.RightReserve = _gameButton.Width + 4 * s;
            _gameButton.Location = new Point(header.ClientSize.Width - header.CaptionReserve - _gameButton.Width - 2 * s, Math.Max(2, (header.ClientSize.Height - _gameButton.Height) / 2));
        }
        header.Resize += (_, _) => Place();
        _gameButton.SizeChanged += (_, _) => Place();
        Place();
        Ui.Tip(_gameButton, "The game this app edits. Every tab follows it.");
        _gameButton.AccessibleName = "Game";
        _gameButton.Click += (_, _) => GameMenu().Show(_gameButton, new Point(0, _gameButton.Height + 2));
        _pages = new GamePages(ShowModesSection)
        {
            SwitchBack = () => SetGame(GameModes.SwitchOot),
            GoTo = page => ShowTab(page),
        };
        RegisterGamePages();
        // every page, now and added later (the Audio tab is inserted by InitStudioLookNav), gets its host
        _pages.Track(tabs);
        if (_filesInner != null) _pages.Track(_filesInner);
        tabs.SelectedIndexChanged += (_, _) => ShowGame();
        if (_filesInner != null) _filesInner.SelectedIndexChanged += (_, _) => ShowGame();
        // the first tab is never "changed to": show the chosen game on it once the window is up
        Shown += (_, _) => ShowGame();
        ShowGame();
    }

    /// What each page shows for a game other than the Switch one (the Switch game: every page as it is).
    void RegisterGamePages()
    {
        _pages.Register("Mods", GameView.Section("Mods"));
        _pages.Register("Characters", GameView.Section("Characters"));
        _pages.Register("Items", GameView.Section("Items"));          // ModesPanel's note: what this game supports
        _pages.Register("Schedules", GameView.Section("Schedules"));
        // the Audio tab edits the Switch game's sound banks: it shows its own page for the other games, with nothing
        // of the editor behind it (MainForm.AudioTab.cs, ShowAudioForGame)
        _pages.Register("Audio", GameView.Own, follow: ShowAudioForGame);
        _pages.Register("Files", GameView.Own);                        // its two pages register their own
        _pages.Register("Models", GameView.Section("Models"));
        _pages.Register("Workshop", GameView.Section("Workshop"));
        // Settings is one page; its game cards follow the game (MainForm.GameSettings.cs)
        _pages.Register("Settings", GameView.Own, follow: _ => { ApplyGameToSettings(); SettleSettingsCards(); });
    }

    /// The page registry (tests).
    internal GamePages GamePagesForTests => _pages;

    /// The game chosen (tests).
    internal GameMode GameForTests => _game;

    /// The page in view shows its own content (not another game's panel over it).
    internal bool ShowsOwnPage => CurrentPage is not { } p || _pages == null || _pages.ShowsOwn(p);

    /// Puts ModesPanel into a page's host, arranged for <paramref name="section"/>.
    Control ShowModesSection(Panel host, GameMode game, string section)
    {
        if (_modes == null)
        {
            // its font set on it, not inherited: moving it to the next tab's host then changes no font (it laid the
            // whole panel out again per font change, ~50 ms a tab switch)
            _modes = new ModesPanel(_studio, _modesCfg) { Dock = DockStyle.Fill, Font = Font };
            FontChanged += (_, _) => { if (_modes != null) _modes.Font = Font; };
        }
        _modes.Game = game;
        // moved and arranged with the host's layout held: laid out once, not per section added (LayoutHold)
        var modes = _modes;
        LayoutHold.Run(host, () =>
        {
            if (modes.Parent != host) host.Controls.Add(modes);
            modes.Arrange(section);
        });
        return modes;
    }

    ContextMenuStrip GameMenu()
    {
        var items = new List<(string, Action?)>();
        Platform? last = null;
        foreach (var m in GameModes.All)
        {
            if (last != null && m.Platform != last) items.Add(("-", null));
            last = m.Platform;
            var mode = m;
            items.Add(($"{(m == _game ? "●" : "    ")}  {ModesPanel.ShortTitle(m)}", () => SetGame(mode)));
        }
        return Menu(items.ToArray());
    }

    void SetGame(GameMode m)
    {
        if (m == _game) return;
        _game = m;
        _modesCfg.CurrentMode = m.Id;
        try { _modesCfg.Save(); } catch (IOException) { }
        Say($"Now editing {ModesPanel.ShortTitle(m)}.");
        ShowGame();
    }

    /// The game button's top line: the game's name.
    internal static string GameLine(GameMode m) => (m.Game == GameId.OcarinaOfTime ? "Ocarina of Time" : "Majora's Mask") + (m.Platform == Platform.Ctr ? " 3D" : "");

    /// The game button's second line: the platform and what plays it.
    internal static string PlatformLine(GameMode m) => m.Platform switch
    {
        Platform.N64 => m.Game == GameId.OcarinaOfTime ? "N64 · Ship of Harkinian, ModLoader64" : "N64 · Recomp, 2 Ship 2 Harkinian",
        Platform.Ctr => "3DS · Citra, Azahar, Luma3DS",
        _ => "Switch 2 · Eden, Ryujinx",
    };

    /// Shows the chosen game's content on the open page (the Switch game: the page's own content), by the page
    /// registry's rules; Settings' game cards follow too.
    void ShowGame()
    {
        if (_tabs == null || _pages == null) return;
        bool sw = _game == GameModes.SwitchOot;
        _gameButton.Game = GameLine(_game);
        SyncGuidePill();
        _gameButton.Platform = PlatformLine(_game);
        Text = sw ? "OoT Mod Studio" : $"OoT Mod Studio — {ModesPanel.ShortTitle(_game)}";
        _pages.Apply(_game, CurrentPage);   // on Files: Models or Workshop
        NavPlaceChanged();
    }
}
