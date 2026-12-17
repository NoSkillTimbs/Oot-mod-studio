using System.Runtime.InteropServices;
using OotModStudio.Catalog;
using OotModStudio.Games;
using OotModStudio.Gui.Modes;
using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

// The window's navigation behaviour (a top bar with back / forward, search and a gear):
//  * back / forward through every place visited (a section, and its sub-tab), also on the mouse's side buttons and
//    Alt+Left / Alt+Right, as a browser;
//  * the search box is the command palette (review 3, card 7; CommandPalette.cs): Ctrl+K anywhere, it finds a
//    section, a sub-tab, a Settings card, a character, an item, a sound, a mod or an NPC, and runs actions (Install,
//    Swap model, Auto-fit, the Settings switches, the game), each row with its key;
//  * a breadcrumb in the bar under the banner for the sub-tabs ("Characters › Swap model", each part clickable);
//  * Settings as a gear at the bar's right end instead of a named section;
//  * the old page fades out over the new one (200 ms, InOutCubic).
// Everything the sections do is unchanged: these only call ShowTab and the pages' own methods, as their clicks do.
public sealed partial class MainForm
{
    /// A place in the window: a section and, where it has them, its sub-tab.
    internal readonly record struct NavPlace(int Tab, string? Sub);

    readonly List<NavPlace> _navBack = [], _navForward = [];
    NavPlace? _navHere;
    bool _navigating;

    /// The palette's index: every page's items and actions (built when the palette opens).
    readonly PaletteIndex _palette = new();

    /// Tests: what the palette runs to read the schedules, and the game's sounds, when no page has read them yet
    /// (null: the real reads, which need the game dump).
    [ThreadStatic] internal static Func<Gui.Schedule.SchedulePanel, Task>? PaletteScheduleReadForTests;
    [ThreadStatic] internal static Func<Task<Sound.Audio.AudioCatalog?>>? PaletteSoundReadForTests;
    NavSearch? _search;
    Breadcrumb? _crumbs;

    /// The palette's keys: Ctrl+K (as VS Code, GitHub, Slack) and Ctrl+Shift+F (the app's other searches are Ctrl+F).
    internal static readonly Keys[] PaletteKeys = [Keys.Control | Keys.K, Keys.Control | Keys.Shift | Keys.F];

    /// Wires the history, the palette and the gear to the header (called once the tabs and header exist).
    void InitNav(HeaderTabs header, HeadlessTabs tabs)
    {
        AddAudioTab(header, tabs);   // the Audio tab (1.5.2, MainForm.AudioTab.cs), after Items, built when first shown
        header.IconIndex = tabs.TabPages.Cast<TabPage>().ToList().FindIndex(p => p.Text == "Settings");
        AddPaletteSources();
        var search = _search = new NavSearch(_palette, go => go());
        header.Search = search;
        // the search keeps its right edge where the bar puts it; open, it may lie over the sections (only while
        // typing) but never over the brand's icon
        header.SearchPlaced += () => search.PlaceAt(header.SearchRight, header.Placed.BrandRight);
        foreach (var k in PaletteKeys) AddShortcut(k, () => OpenPalette());
        tabs.SelectedIndexChanged += (_, _) => NavRecord();
        if (_filesSub != null) _filesSub.SelectedChanged += _ => NavRecord();
        if (_charsView?.RightTabs is { } rightTabs) rightTabs.SelectedChanged += _ => NavRecord();
        else _onCatalogReady.Add(() => { if (_charsView?.RightTabs is { } rt) rt.SelectedChanged += _ => NavRecord(); });
        if (_itemsView?.RightTabs is { } itemTabs) itemTabs.SelectedChanged += _ => NavRecord();
        else _onCatalogReady.Add(() => { if (_itemsView?.RightTabs is { } it) it.SelectedChanged += _ => NavRecord(); });
        // what the palette offers follows the catalog, the schedules and the sounds (PAL-B1): the catalog's lists
        // are indexed again, off this thread, when it is read; the NPCs are published again when the Schedules
        // session reads them or follows another mod. PaletteSync checks the same on every open, so a
        // page built later (the Audio tab) is never missed. No handler goes on ModWrites.Changed (PAL-B2: it was
        // never removed and ran on the writer's thread): the mods are read again on every open.
        _onCatalogReady.Add(() => { PaletteChanged("Character"); PaletteChanged("Item"); });
        if (_schedules is { } schedules)
        {
            Action<OotModStudio.Schedule.SessionChange> read = c =>
            {
                if (c.Why == OotModStudio.Schedule.ChangeReason.Load || c.Touches(OotModStudio.Schedule.SessionParts.Mod)) UI(SyncPaletteNpcs);
            };
            schedules.Session.Changed += read;
            Disposed += (_, _) => schedules.Session.Changed -= read;
            // the breadcrumb and the back list follow the character and the page shown
            Action moved = () => UI(() => { if (_navigating) NavPlaceChanged(); else NavRecord(); });
            schedules.NavPartsChanged += moved;
            Disposed += (_, _) => schedules.NavPartsChanged -= moved;
        }
        // the breadcrumb: at the left of the bar under the banner (added once that bar is filled)
        _crumbs = new Breadcrumb { AccessibleName = "Where you are" };
        void AddCrumbs() { if (_crumbs.Parent == null) { _contextBar.AddLeft(_crumbs); NavPlaceChanged(); } }
        if (_chip is { } chip && chip.Parent == _contextBar) AddCrumbs();
        else _contextBar.ControlAdded += (_, e) => { if (e.Control is WorkingModChip) AddCrumbs(); };
        // the page fades as the section changes (the old page's picture over the new one)
        tabs.Deselecting += (_, _) => PageFade.Cover(tabs);
        // the mouse's back and forward buttons, and Alt+Left / Alt+Right, anywhere in the window
        Application.AddMessageFilter(new SideButtons(this));
        KeyDown += (_, e) =>
        {
            if (!e.Alt || e.KeyCode is not (Keys.Left or Keys.Right)) return;
            NavStep(back: e.KeyCode == Keys.Left);
            e.Handled = e.SuppressKeyPress = true;
        };
        OnTheme(() => { header.PerformLayout(); header.Invalidate(); _crumbs?.Invalidate(); });
        _navHere = PlaceNow();
        SyncNavButtons();
    }

    /// Opens the palette with <paramref name="text"/> typed (Ctrl+K; tests).
    internal void OpenPalette(string text = "") => _search?.OpenWith(text);

    /// Closes the palette (tests).
    internal void ClosePalette() => _search?.Close();

    /// The palette's search (tests).
    internal NavSearch? Palette => _search;

    /// Adds an item source to the palette (a page's own items or actions; read when the palette next opens).
    internal void AddPaletteSource(string kind, Func<IEnumerable<PaletteItem>> items) => _palette.AddSource(kind, items);

    /// A page's items changed (from any thread): "Character", "Item" and "Sound" are indexed again now, off the
    /// window's thread (the big lists: an open never waits for them); any other kind ("NPC", a page's own) is read
    /// again when the palette next opens. The palette also checks on every open (<see cref="PaletteSync"/>), so a
    /// call here only makes the rows ready before the first open after the change.
    internal void PaletteChanged(string kind)
    {
        switch (kind)
        {
            case "Character": UI(() => PublishCatalog(_charsView, "Models", "Character")); break;
            case "Item": UI(() => PublishCatalog(_itemsView, "Models", "Item")); break;
            case "Sound": UI(PublishSounds); break;
            default: _palette.Invalidate(kind); break;
        }
    }

    /// What the published sources were last made from: the same again is not indexed again.
    (object? Catalog, object? View) _paletteChars, _paletteItems;
    object? _paletteSounds, _paletteNpcs;
    int _paletteNpcCount = -1;

    /// On every open (PaletteIndex.BeforeOpen, the window's thread): what the pages hold now against what the
    /// palette was last given. Three reference checks, so a palette opened before Schedules or Audio had read
    /// anything is not empty for the rest of the session (PAL-B1), whoever forgot to say so. What no page has read
    /// yet (the schedules, the game's sounds) the palette asks for itself, in the background, and the open list fills
    /// in when it lands (the window check of 1.5.3 test 2: "@Talon" and "Vo_" found nothing until the Schedules and
    /// Audio tabs had been opened).
    void PaletteSync()
    {
        if (IsDisposed) return;
        if (!ReferenceEquals(_paletteChars.Catalog, _catalog) || !ReferenceEquals(_paletteChars.View, _charsView)) PublishCatalog(_charsView, "Models", "Character");
        if (!ReferenceEquals(_paletteItems.Catalog, _catalog) || !ReferenceEquals(_paletteItems.View, _itemsView)) PublishCatalog(_itemsView, "Models", "Item");
        if (!ReferenceEquals(_paletteSounds, SoundCatalogNow)) PublishSounds();
        SyncPaletteNpcs();
        PaletteReadsSchedules();
        PaletteReadsSounds();
    }

    /// The NPC rows again when the Schedules session holds other characters than the palette was given.
    void SyncPaletteNpcs()
    {
        if (IsDisposed) return;
        var npcs = _schedules?.Session.All;
        if (ReferenceEquals(_paletteNpcs, npcs) && _paletteNpcCount == (npcs?.Count ?? -1)) return;
        _paletteNpcs = npcs;
        _paletteNpcCount = npcs?.Count ?? -1;
        _palette.Publish("NPC", NpcItems().ToList());   // a few hundred rows, read here as the open used to
    }

    Task? _paletteScheduleRead;

    /// The schedules, read for the palette when the Schedules tab hasn't read them (once at a time; a read that
    /// failed is tried again on a later open). The tab's own LoadAll, so the tab shows them as read when it opens.
    void PaletteReadsSchedules()
    {
        if (_schedules is not { IsDisposed: false } panel || panel.Session.Loaded || _paletteScheduleRead is { IsCompleted: false }) return;
        var read = PaletteScheduleReadForTests;
        if (read == null)
        {
            if (_studio.Vanilla == null) return;   // no game dump: nothing to read (the tab says so when opened)
            read = p => p.LoadAll();
        }
        var reading = _paletteScheduleRead = read(panel);
        _ = reading.ContinueWith(_ => UI(SyncPaletteNpcs), TaskScheduler.Default);
    }

    /// The game's sounds as far as read: the Audio editor's catalog, else the window's read once it has finished
    /// (for this dump).
    Sound.Audio.AudioCatalog? SoundCatalogNow =>
        AudioModel?.Catalog ?? (_audioCatalog is { IsCompletedSuccessfully: true } t && _audioCatalogDump == _studio.DumpGeneration ? t.Result : null);

    Task? _paletteSoundWait;

    /// The game's sounds, read for the palette when no audio place has read them: the window's own catalog read
    /// (AudioCatalogTask), so the Audio tab later joins it instead of reading again.
    void PaletteReadsSounds()
    {
        if (SoundCatalogNow != null) return;
        int dump = _studio.DumpGeneration;
        var reading = _audioCatalogDump == dump ? _audioCatalog : null;
        if (reading == null)
        {
            if (PaletteSoundReadForTests is { } fake) reading = _audioCatalog = fake();
            else if (_studio.Vanilla == null) return;   // no game dump: nothing to read
            else
            {
                _audioCatalog = null;
                reading = AudioCatalogTask();
            }
            _audioCatalogDump = dump;
        }
        if (ReferenceEquals(_paletteSoundWait, reading)) return;
        _paletteSoundWait = reading;
        _ = reading.ContinueWith(_ => UI(() => { if (!IsDisposed && !ReferenceEquals(_paletteSounds, SoundCatalogNow)) PublishSounds(); }), TaskScheduler.Default);
    }

    NavPlace PlaceNow()
    {
        int tab = Math.Max(0, _tabs?.SelectedIndex ?? 0);   // -1 before the window first shows
        string name = _tabs is { } t && tab < t.TabPages.Count ? t.TabPages[tab].Text : "";
        string? sub = name switch
        {
            "Files" when _filesSub != null => _filesSub.Items[_filesSub.Selected],
            "Models" when _modelsTab.ShownTabs is { } mt => mt.Items[mt.Selected],
            "Characters" when _charsView?.RightTabs is { } rt => rt.Items[rt.Selected],
            "Items" when _itemsView?.RightTabs is { } it => it.Items[it.Selected],
            "Schedules" when _schedules is { NavParts.Count: > 0 } sp => string.Join(" › ", sp.NavParts),
            _ => null,
        };
        return new NavPlace(tab, sub);
    }

    /// A place was reached by any means: the one left goes on the back list, forward is cleared (as a browser).
    void NavRecord()
    {
        if (_navigating) return;
        var now = PlaceNow();
        if (_navHere is { } was && was != now)
        {
            _navBack.Add(was);
            if (_navBack.Count > 50) _navBack.RemoveAt(0);
            _navForward.Clear();
        }
        _navHere = now;
        SyncNavButtons();
        NavPlaceChanged();
    }

    void NavStep(bool back)
    {
        var from = back ? _navBack : _navForward;
        var to = back ? _navForward : _navBack;
        if (from.Count == 0 || _tabs == null) return;
        var place = from[^1];
        from.RemoveAt(from.Count - 1);
        if (_navHere is { } here) to.Add(here);
        _navigating = true;
        try
        {
            string tabName = _tabs.TabPages[place.Tab].Text;
            if (tabName == "Schedules")
            {
                // the page goes back with the section (the character stays as it is now)
                ShowTab(tabName);
                if (place.Sub?.Split(" › ") is [.., var page]) _schedules?.ShowSubPage(page);
            }
            else ShowTab(tabName, place.Sub);
        }
        finally { _navigating = false; }
        _navHere = PlaceNow();
        SyncNavButtons();
        NavPlaceChanged();
    }

    void SyncNavButtons()
    {
        // the history is the mouse's side buttons and Alt+Left / Alt+Right, with nothing on screen to update (the
        // banner's ‹ › arrows are gone since review 3: every section always shows)
    }

    // ------------------------------------------------------------------ the breadcrumb

    /// The breadcrumb for the place in view: "Characters › Swap model" on a page with sub-tabs (each part
    /// clickable: the section goes to its first sub-tab, the sub-tab lists its siblings); hidden elsewhere, where the
    /// banner already says it all. Another game's page shows no sub-tabs.
    void NavPlaceChanged()
    {
        if (_crumbs == null || _tabs == null) return;
        var place = PlaceNow();
        string tab = place.Tab < _tabs.TabPages.Count ? _tabs.TabPages[place.Tab].Text : "";
        var subs = tab switch
        {
            "Files" => _filesSub?.Items,
            "Models" => _modelsTab.ShownTabs?.Items,
            "Characters" => _charsView?.RightTabs?.Items,
            "Items" => _itemsView?.RightTabs?.Items,
            _ => null,
        };
        bool own = ShowsOwnPage;
        // Schedules: "Schedules › Malon Adult › Lines" (the character, then the page with its siblings)
        if (tab == "Schedules" && own && _schedules is { NavParts: [var who, var page] } sched)
        {
            var pages = Gui.Schedule.SchedulePanel.SubPages.Select(s => (s, (Action)(() => sched.ShowSubPage(s)))).ToList();
            _crumbs.SetParts([new Breadcrumb.Part(tab, () => ShowTab(tab), null), new Breadcrumb.Part(who, null, null), new Breadcrumb.Part(page, null, pages)]);
            if (!GamePages.OwnVisible(_crumbs)) _crumbs.Visible = true;
            _contextBar.PerformLayout();
            return;
        }
        if (place.Sub is not { } sub || subs is not { Count: > 1 } || !own)
        {
            if (GamePages.OwnVisible(_crumbs)) { _crumbs.Visible = false; _contextBar.PerformLayout(); }
            return;
        }
        var siblings = subs.Select(s => (s, (Action)(() => ShowTab(tab, s)))).ToList();
        _crumbs.SetParts([new Breadcrumb.Part(tab, () => ShowTab(tab, subs[0]), null), new Breadcrumb.Part(sub, null, siblings)]);
        if (!GamePages.OwnVisible(_crumbs)) _crumbs.Visible = true;
        _contextBar.PerformLayout();
    }

    /// The breadcrumb's text ("Characters › Swap model"; empty when hidden). Tests.
    internal string BreadcrumbText => _crumbs is { } c && GamePages.OwnVisible(c) ? c.Text : "";

    // ------------------------------------------------------------------ the palette's sources

    /// What every page offers the palette (PAL-B1, candidate 8):
    ///  * sections, commands, settings and mods are a few dozen rows that say a state ("Mods · on", "turn off"):
    ///    read again on every open;
    ///  * characters, items and sounds are thousands of rows: published when they change, built off this thread
    ///    (PublishCatalog, PublishSounds), never read on an open;
    ///  * the NPCs are published when the Schedules session reads them or follows another mod;
    ///  * what no page has read yet (the schedules, the game's sounds) the palette asks for itself on an open
    ///    (PaletteReadsSchedules, PaletteReadsSounds), and the open list fills in when it lands.
    void AddPaletteSources()
    {
        _palette.Post = UI;
        _palette.BeforeOpen = PaletteSync;
        _palette.AddSource("Section", SectionItems, everyOpen: true);
        _palette.AddSource("Command", CommandItems, everyOpen: true);
        _palette.AddSource("Setting", SettingItems, everyOpen: true);
        _palette.AddPublished("Character");
        _palette.AddPublished("Item");
        _palette.AddPublished("NPC");
        _palette.AddSource("Mod", ModItems, everyOpen: true);
        _palette.AddPublished("Sound");
    }

    static string? KeyOf(int tab) => tab < 9 ? $"Ctrl+{tab + 1}" : null;

    /// Each section (with its Ctrl+N), each sub-tab and each Settings card, with the words that find them.
    IEnumerable<PaletteItem> SectionItems()
    {
        var pages = _tabs?.TabPages.Cast<TabPage>().Select(p => p.Text).ToList() ?? [];
        string[] Words(string tab) => tab switch
        {
            "Mods" => ["library", "install", "load order", "enable", "turn on", "clash", "import", "package"],
            "Models" => ["model", "character", "characters", "items", "npc", "link", "preview", "parts", "equipment", "animation", "creature", "enemy", "weapon", "sword", "shield", "item"],
            "Audio" => ["audio", "sound", "music", "voice", "sfx", "effect", "fanfare", "ocarina", "bgm", "replace sound"],
            "Schedules" => ["schedule", "day", "lines", "talk", "dialogue", "places", "where", "npc", "time"],
            "Files" => ["files", "dump", "romfs", "browse"],
            "Settings" => ["preferences", "options", "paths", "theme", "appearance"],
            _ => [],
        };
        for (int i = 0; i < pages.Count; i++)
        {
            string p = pages[i];
            yield return new(p, "Section", null, Words(p), () => ShowTab(p), KeyOf(i));
        }
        yield return new("Animations", "Section", "Models", ["animation", "clip", "pose", "play"], () => ShowTab("Characters", "Animations"));
        yield return new("Swap model", "Section", "Models", ["swap", "replace", "give another model", "fbx", "glb", "3d file"], () => ShowTab("Characters", "Swap model"));
        yield return new("Character sounds", "Section", "Audio", ["audio", "sound", "voice", "character sounds", "footsteps"], () => ShowTab("Audio"));
        yield return new("Equipment", "Section", "Models", ["equipment", "sword", "shield", "mask", "position", "attach"], () => ShowCharactersEquipment(focusAutoFit: false));
        // the Schedules sheet's views (Day | Lines), and its Move drawer: a step to another time, row or storage, and
        // the character to a new location (what the Places page was: "places" still finds it)
        foreach (var page in Gui.Schedule.SchedulePanel.SubPages)
        {
            string[] words = page switch { "Lines" => ["lines", "dialogue", "talk", "text", "masks", "quest steps", "conversation"], _ => ["day", "timeline", "schedule", "node", "inspector"] };
            string go = page;
            yield return new(page, "Section", "Schedules", words, () => { ShowTab("Schedules"); _schedules?.ShowSubPage(go); });
        }
        yield return new("New location", "Section", "Schedules › Move", ["places", "where", "move", "scene", "new place", "location", "pick a new place"], () => { ShowTab("Schedules"); _schedules?.ShowSubPage("Places"); });
        yield return new("Move this step", "Command", "Schedules › Move", ["move", "storage", "store", "step", "time", "row", "drawer"], () => { ShowTab("Schedules"); _schedules?.OpenDrawer(Gui.Schedule.SchedulePanel.MoveSide.Step); });
        yield return new("Model files", "Section", "Files", ["model", "bfres", "preview", "export", "gltf"], () => ShowTab("Files", "Model files"));
        yield return new("Workshop", "Section", "Files", ["workshop", "dump", "nup", "restbl", "size table", "toolbox"], () => ShowTab("Files", "Workshop"));
        foreach (var (card, words) in new (string, string[])[]
        {
            ("Game files", ["dump", "nup", "romfs", "restbl", "toolbox", "path"]),
            ("Mods", ["library", "folder", "emulator", "eden", "ryujinx", "lichii", "target"]),
            ("Appearance", ["theme", "dark", "light", "hyrule", "layout", "colour", "color", "menus", "look"]),
            ("Tool updates", ["update", "tools", "version"]),
            (RepairsCard, ["repair", "undo", "moved", "blender", "emulator update"]),
            ("App", ["desktop shortcut", "this copy", "version", "tray", "system tray", "close"]),
        })
            yield return new(card, "Section", "Settings", words, () => ShowSettingsCard(card));
        yield return new("Setup checklist", "Section", "Settings", ["setup", "readiness", "first run", "checklist"], () => ShowSettingsCard("Setup"));
        yield return new("Activity", "Section", "Panel", ["log", "terminal", "output", "jobs"], () => { _termUser = true; ApplyTerminal(); });
    }

    /// The actions: what the pages' buttons do, by name, with their keys.
    IEnumerable<PaletteItem> CommandItems()
    {
        yield return new("Install", "Command", "Mods", ["install changes", "deploy", "emulator", "apply"], () => _ = InstallClicked(), "Ctrl+I");
        if (_schedules is { SaveEnabled: true } edits)
            yield return new(edits.SaveText, "Command", "Schedules", ["save", "write", "save text", "keep"], () => { ShowTab("Schedules"); edits.ClickWrite(); });
        if (PeekWorkingMod() is { } into && _studio.Library.Mods.FirstOrDefault(x => Workspace.PathsEqual.Same(x.Folder, into.Root)) is { } open)
            yield return new("Export", "Command", open.Info.Name, ["export", "zip", "share", "send"], () => _ = ExportModZip(open));
        yield return new("New mod", "Command", "Mods", ["new", "create", "make a mod"], () => { ShowTab("Mods"); NewMod(); });
        yield return new("Swap model…", "Command", "Models › Swap model", ["swap", "replace", "give another model", "player swap"], () => ShowTab("Characters", "Swap model"));
        yield return new("Swap animation…", "Command", "Models › Animations", ["animation", "swap animation", "replace animation", "clip", "native"], () => { ShowTab("Characters", "Animations"); _ = SwapAnimation(_chars); });
        yield return new("Auto-fit equipment…", "Command", "Models › Equipment", ["auto-fit", "fit", "equipment", "sword", "shield", "position"], () => ShowCharactersEquipment(focusAutoFit: true));
        yield return new(FitLongHairText, "Command", "Mods", ["hair", "long hair", "ponytail", "equipment", "shield", "fit"], () => { if (PeekWorkingMod() is { } wm && _studio.Library.Mods.FirstOrDefault(x => Workspace.PathsEqual.Same(x.Folder, wm.Root)) is { } lm) _ = FitLongHair(lm); else Say("Choose a mod under Into: first."); });
        yield return new(FaceGhostText, "Command", "Mods", ["dlss", "ghosting", "blur", "trail", "face", "smear"], () => ShowFaceGhostFix(null));
        yield return new("Look for emulators and PC ports again", "Command", "Settings › Mods", ["scan", "look again", "emulator", "recomp", "port", "find"], () => { ShowSettingsCard("Mods"); _ = LookForTargets(lookAgain: true); });
        yield return new("Search all dialogue…", "Command", "Schedules › Lines", ["search", "replace", "find", "dialogue", "text", "lines", "words", "quotes", "rename"], () => { ShowTab("Schedules"); _schedules?.StartDialogueSearch(); });
        yield return new("Open Activity", "Command", "Panel", ["log", "activity", "terminal"], () => { _termUser = true; ApplyTerminal(); });
        yield return new("Back", "Command", null, ["back", "previous", "history"], () => NavStep(back: true), "Alt+←");
        yield return new("Forward", "Command", null, ["forward", "next", "history"], () => NavStep(back: false), "Alt+→");
        foreach (var g in GameModes.All)
        {
            var mode = g;
            yield return new($"Switch game: {ModesPanel.ShortTitle(g)}", "Command", "Game button", ["game", "switch game", "n64", "3ds", "switch 2", "mode"], () => SetGame(mode));
        }
        yield return new("Check the layout", "Command", null, ["layout", "dpi", "cut off"], () => RunDpiAudit(said: true), "Ctrl+Shift+D");
        yield return new("Exit OoT Mod Studio", "Command", null, ["exit", "quit", "close the app", "tray"], ExitApp);
    }

    /// The Settings switches and choices, set straight from the palette.
    IEnumerable<PaletteItem> SettingItems()
    {
        yield return new("Look: Hyrule", "Setting", "Settings › Appearance", ["theme", "hyrule", "light", "warm", "look", "colour"], () => PickLook(Theme.Mode.Hyrule));
        yield return new("Look: Dark", "Setting", "Settings › Appearance", ["theme", "dark", "night", "look", "colour"], () => PickLook(Theme.Mode.Dark));
        yield return new($"Windows title bar: {(_cfg.WindowsTitleBar ? "turn off" : "turn on")}", "Setting", "Settings › Appearance", ["title bar", "frame", "borderless", "caption"],
            () => UseWindowsTitleBar(!_cfg.WindowsTitleBar));
        yield return new($"{HairSetting}: {(_cfg.HairOverEquipment ? "turn off" : "turn on")}", "Setting", "Settings › Mods", ["hair", "long hair", "ponytail", "equipment", "shield"],
            () => UseHairOverEquipment(!_cfg.HairOverEquipment));
        yield return new($"Close to the system tray: {(_cfg.CloseToTray ? "turn off" : "turn on")}", "Setting", "Settings › App", ["tray", "system tray", "notification area", "close", "minimize", "background"],
            () => UseCloseToTray(!_cfg.CloseToTray));
        for (int i = 0; i < Light3DChoices.Length; i++)
        {
            int pick = i;
            yield return new($"3D preview: {Light3DChoices[i]}", "Setting", "Settings › Appearance", ["3d", "preview", "quality", "light", "full", "speed"], () => _light3D.SelectedIndex = pick);
        }
    }

    /// The Characters or Items list's entries (picking one opens the tab with it selected), indexed off this
    /// thread: the catalog's entries and the list's kinds are taken here, the filter and the lower-casing of a few
    /// thousand names run on a pool thread, and the rows are handed back to this thread.
    void PublishCatalog(CatalogView? v, string tab, string kind)
    {
        var catalog = _catalog;
        if (kind == "Character") _paletteChars = (catalog, v); else _paletteItems = (catalog, v);
        if (catalog == null || v == null) { _palette.Publish(kind, []); return; }
        var entries = catalog.Entries.ToArray();   // this thread's copy: the pool thread never reads the catalog's own list
        var kinds = v.Kinds;
        bool characters = v.Characters;
        _ = _palette.PublishAsync(kind, () => CatalogRules.Filter(entries, kinds, CatalogRules.AllGroups, characters)
            .Select(e => new PaletteItem(e.DisplayName, kind, tab, [e.Id, e.ModelName ?? "", e.Archive ?? ""], () => ShowCatalogEntry(v, tab, e))).ToList());
    }

    /// Opens <paramref name="tab"/> with <paramref name="e"/> selected in its list (the list's filter is cleared
    /// when it hides it).
    void ShowCatalogEntry(CatalogView v, string tab, CatalogEntry e)
    {
        ShowTab(tab);
        if (!v.Shown.Contains(e))
        {
            v.Search.Text = "";
            RevealInModels(e);
            FillModelsList();
        }
        _modelsTab.Filling = true;
        try { v.List.SelectedTag = e; } finally { _modelsTab.Filling = false; }
        _ = PickModel(e);
    }

    /// The Schedules tab's characters (once it has read them).
    IEnumerable<PaletteItem> NpcItems()
    {
        if (_schedules is not { } panel) yield break;
        foreach (var s in panel.Session.All.Where(s => !s.InPack).DistinctBy(s => s.Name))
        {
            string name = s.Character.Length > 0 ? s.Character : s.Name;
            var stem = s.Name;
            yield return new(name, "NPC", "Schedules", [s.Name, "schedule", "npc"], () => { ShowTab("Schedules"); _ = panel.ShowCharacter(stem); });
        }
    }

    /// The library's mods (read again on every open: on or off, renamed, added, removed): picking one opens Mods
    /// with its details.
    IEnumerable<PaletteItem> ModItems()
    {
        foreach (var m in _studio.Library.Mods)
        {
            string folder = m.Folder, name = m.Name;
            yield return new(m.Name, "Mod", m.Enabled ? "Mods · on" : "Mods · off", [m.Info.Description ?? "", "mod"], () => ShowModFromPalette(folder, name));
        }
    }

    /// Opens Mods at the mod in <paramref name="folder"/>, as it is in the library now. A mod removed or renamed
    /// since the row was made (the palette left open meanwhile): Mods opens and a toast says so (PAL-B1: the row
    /// held the mod as it was, and its details were shown for a folder that had gone).
    void ShowModFromPalette(string folder, string name)
    {
        ShowTab("Mods");
        var now = _studio.Library.Mods.FirstOrDefault(m => Workspace.PathsEqual.Same(m.Folder, folder));
        if (now == null || !Directory.Exists(now.Folder))
        {
            RefreshMods();
            Toast(Tone.Warn, PaletteModGone(name));
            return;
        }
        ShowModDetails(now);
        RefreshMods();
    }

    /// The toast for a palette row whose mod has gone.
    internal static string PaletteModGone(string name) => $"“{name}” isn't in your mod library any more (renamed or removed). The Mods list shows what is there now.";

    /// The Audio tab's sounds (picking one opens Audio with it selected), indexed off this thread: the catalog's
    /// list (never changed once read) is taken here, and the few thousand names are lower-cased on a pool thread.
    void PublishSounds()
    {
        var catalog = SoundCatalogNow;
        _paletteSounds = catalog;
        if (catalog == null) { _palette.Publish("Sound", []); return; }
        var entries = catalog.Entries;
        _ = _palette.PublishAsync("Sound", () => entries
            .Select(e => new PaletteItem(e.Name, "Sound", "Audio · " + e.Group, [e.Cue, e.Category.ToString(), e.Group], () => _ = ShowSoundFromPalette(e))).ToList());
    }

    /// Opens Audio with <paramref name="e"/> selected; the tab is built and its editor read first when the palette
    /// found the sound before the tab had ever been opened.
    async Task ShowSoundFromPalette(Sound.Audio.AudioEntry e)
    {
        ShowTab("Audio");
        if (_tabAudio?.Panel is not { } panel) return;
        if (panel.Model == null) await LoadAudio();
        if (!panel.IsDisposed && panel.Model != null) panel.List.Select(e);
    }

    /// Characters with its Equipment box open (under the list); <paramref name="focusAutoFit"/>: its Auto-fit button
    /// takes the focus (the palette goes there; the fit itself is the button's, which writes the mod).
    void ShowCharactersEquipment(bool focusAutoFit)
    {
        // the right panel's Equipment sub-tab (the sword / shield / mask pickers and Position)
        ShowTab("Characters", "Equipment");
        static IEnumerable<Control> All(Control c) { foreach (Control ch in c.Controls) { yield return ch; foreach (var x in All(ch)) yield return x; } }
        if (focusAutoFit && _modelsTab.EquipPage is { } page && All(page).OfType<AttachPositionPanel>().FirstOrDefault() is { } pos && pos.AutoFit.CanFocus) pos.AutoFit.Focus();
    }

    // ------------------------------------------------------------------ Settings cards

    /// The Settings cards that only the Switch game has (MainForm.GameSettings.cs hides them for the others).
    static readonly string[] SwitchOnlyCards = ["Setup", "Game files", "Mods", "Tool updates", "Game update", RepairsCard];

    /// Opens Settings at the card titled <paramref name="title"/>. A Switch-only card (Mods: the install targets)
    /// switches the game button to the Switch game first, and says so (SCAN-UI1: the autoscan's Show landed on a
    /// page without that card when another game was chosen).
    internal void ShowSettingsCard(string title)
    {
        if (_game != GameModes.SwitchOot && SwitchOnlyCards.Contains(title, StringComparer.OrdinalIgnoreCase)) SetGame(GameModes.SwitchOot);
        ShowTab("Settings");
        ScrollToSettingsCard(title);
    }

    /// Opens Settings at <paramref name="game"/>'s own card (its files, what it runs on, its install targets),
    /// switching the game button to it first. For a toast about another game's found emulators.
    internal void ShowGameSettings(GameMode game)
    {
        if (_game != game) SetGame(game);
        ShowTab("Settings");
        if (_modeCard?.Controls.OfType<Label>().FirstOrDefault(l => l.Tag as string == "gold") is { } title) ScrollToSettingsCard(title.Text);
    }

    /// Brings the Settings card titled <paramref name="title"/> into view. A Switch-only card while another game is
    /// chosen: the game button goes to the Switch game first (the card is hidden otherwise).
    void ScrollToSettingsCard(string title)
    {
        var page = _tabs?.TabPages.Cast<TabPage>().FirstOrDefault(p => p.Text == "Settings");
        if (page == null) return;
        Control? Find(Control c)
        {
            foreach (Control ch in c.Controls)
            {
                if (ch is Label { Tag: "gold" } l && (l.Text.Equals(title, StringComparison.OrdinalIgnoreCase) || Loc.En(l).Equals(title, StringComparison.OrdinalIgnoreCase))) return l.Parent;
                if (Find(ch) is { } hit) return hit;
            }
            return null;
        }
        if (Find(page) is not { } card) return;
        if (_game != GameModes.SwitchOot && _switchSettings.Any(w => w == card || w.Contains(card)))
        {
            SetGame(GameModes.SwitchOot);
            ShowTab("Settings");
        }
        for (var p = card.Parent; p != null; p = p.Parent)
            if (p is ScrollableControl { AutoScroll: true } sc) { sc.ScrollControlIntoView(card); return; }

    }

    /// The mouse's side buttons (XBUTTON1 back, XBUTTON2 forward) over this window.
    sealed class SideButtons(MainForm form) : IMessageFilter
    {
        const int WM_XBUTTONUP = 0x020C, WM_NCXBUTTONUP = 0x00AC;
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg is not (WM_XBUTTONUP or WM_NCXBUTTONUP) || form.IsDisposed || !form.ContainsFocus && Form.ActiveForm != form) return false;
            int button = (int)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            form.NavStep(back: button == 1);
            return true;
        }
    }
}

/// The search at the header's right end, which is also the command palette (review 3, card 7): a magnifier until it
/// is clicked (or Ctrl+K), then it stretches out to the left into a box (220 ms, ease-out) and takes the focus. The
/// list under it (PaletteList) starts with the sections and commands; typing narrows it to the places, objects and
/// actions that match (PaletteIndex). ↑ ↓ pick, Enter runs, Esc (or leaving it empty) folds it back.
public sealed class NavSearch : Control
{
    readonly TextBox _box = new() { BorderStyle = BorderStyle.None, PlaceholderText = "Search or run a command", Visible = false };
    readonly PaletteIndex _index;
    readonly Action<Action> _go;
    readonly PaletteList _list = new();
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };
    bool _hover, _open;
    int _right, _leftLimit;
    float _shown;          // 0 closed … 1 open
    float _from, _to;
    long _start;

    public NavSearch(PaletteIndex index, Action<Action> go)
    {
        _index = index; _go = go;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleName = "Search and commands (Ctrl+K)";
        _box.AccessibleName = "Search and commands";
        _box.AccessibleDescription = "Type to find a page, a character, an item, a sound, a mod or a command. > commands, @ characters, # mods, ? help.";
        Controls.Add(_box);
        _list.Picked += Pick;
        _index.Published += SourceArrived;
        _box.TextChanged += (_, _) => ShowResults();
        _box.KeyDown += (_, e) =>
        {
            switch (e.KeyCode)
            {
                case Keys.Escape: Close(); e.SuppressKeyPress = true; break;
                case Keys.Down: _list.MoveSelection(1); e.SuppressKeyPress = true; break;
                case Keys.Up: _list.MoveSelection(-1); e.SuppressKeyPress = true; break;
                case Keys.PageDown: _list.MoveSelection(PaletteList.Rows); e.SuppressKeyPress = true; break;
                case Keys.PageUp: _list.MoveSelection(-PaletteList.Rows); e.SuppressKeyPress = true; break;
                case Keys.Enter: if (_list.SelectedItem is { } it) Pick(it); e.SuppressKeyPress = true; break;
            }
        };
        _box.LostFocus += (_, _) =>
        {
            // a click on a row runs before the focus moves on; anywhere else closes the palette
            if (IsHandleCreated && !KeepOpenForShots) BeginInvoke(() => { if (!_box.Focused && !_list.ContainsFocus) Close(); });
        };
        MouseEnter += (_, _) => { _hover = true; Invalidate(); };
        MouseLeave += (_, _) => { _hover = false; Invalidate(); };
        _anim.Tick += (_, _) =>
        {
            float t = Math.Min(1f, (Environment.TickCount64 - _start) / 220f);
            float k = 1 - MathF.Pow(1 - t, 3);   // ease-out
            _shown = _from + (_to - _from) * k;
            ApplyWidth();
            if (t >= 1) { _anim.Stop(); if (_open) { _box.Visible = true; _box.Focus(); PlaceList(); } }
        };
        Fit();
    }

    protected override void OnClick(EventArgs e) { base.OnClick(e); SetOpen(!_open); }
    protected override bool IsInputKey(Keys k) => k is Keys.Enter or Keys.Space || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode is Keys.Enter or Keys.Space && !_open) { SetOpen(true); e.Handled = true; } base.OnKeyDown(e); }

    /// Opens or closes, animated (instant when Windows' animations are off).
    public void SetOpen(bool open)
    {
        if (_open == open) return;
        _open = open;
        if (!open) { _box.Visible = false; HideList(); }
        else
        {
            _index.Open();   // the tiny sources are read here, on every open, not on a keystroke; the big ones were published
            ShowResults();
        }
        AccessibleRole = open ? AccessibleRole.Text : AccessibleRole.PushButton;
        _from = _shown; _to = open ? 1 : 0; _start = Environment.TickCount64;
        if (!SystemInformation.UIEffectsEnabled || !IsHandleCreated || !Visible) { _shown = _to; ApplyWidth(); if (open) { _box.Visible = true; _box.Focus(); PlaceList(); } return; }
        _anim.Start();
    }

    /// Opens with <paramref name="text"/> typed (Ctrl+K opens it empty; the caret goes to the end).
    public void OpenWith(string text)
    {
        SetOpen(true);
        if (_box.Text != text) _box.Text = text;   // TextChanged shows the results
        else ShowResults();
        _box.SelectionStart = _box.TextLength;
        if (_box.CanFocus) _box.Focus();
    }

    /// Clears and closes.
    public void Close()
    {
        if (_box.TextLength > 0) _box.Clear();
        SetOpen(false);
    }

    /// Open (the box shown) or closed (the magnifier alone).
    public bool IsOpen => _open;

    /// The screenshot harness: a parked window has no real focus, so the palette stays open without it.
    internal static bool KeepOpenForShots;

    /// What the list shows now, and the row Enter would run (tests).
    public IReadOnlyList<PaletteItem> Results => _list.Items;
    public PaletteItem? Highlighted => _list.SelectedItem;
    internal PaletteList List => _list;

    /// Types into the box (tests).
    internal string Typed { get => _box.Text; set => _box.Text = value; }

    /// Runs the highlighted row, as Enter does (tests).
    internal void RunHighlighted() { if (_list.SelectedItem is { } it) Pick(it); }

    /// Where the bar wants the right edge, and how far left it may open.
    public void PlaceAt(int right, int leftLimit) { _right = right; _leftLimit = leftLimit; ApplyWidth(); }

    int ClosedWidth => Height;
    int OpenWidth => Math.Max(ClosedWidth, Math.Min(18 * Metrics.L(this), _right - _leftLimit));

    void ApplyWidth()
    {
        if (_right <= 0) return;
        int w = (int)Math.Round(ClosedWidth + (OpenWidth - ClosedWidth) * _shown);
        var want = new Rectangle(_right - w, Math.Max(0, ((Parent?.ClientSize.Height ?? Height) - Height) / 2), w, Height);
        if (Bounds != want) Bounds = want;
        Invalidate();
        if (_open) PlaceList();
    }

    void Fit()
    {
        int h = (int)Math.Round(1.7 * Metrics.L(this));
        if (Height != h) Height = h;
        Place();
    }

    void Place()
    {
        int pad = Height / 2 + Metrics.S(this);
        _box.SetBounds(pad, (Height - _box.PreferredHeight) / 2, Math.Max(1, Width - pad - Height), _box.PreferredHeight);
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); _box.Font = Font; _list.Font = Font; Fit(); }
    protected override void OnResize(EventArgs e) { base.OnResize(e); Place(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Fit(); }

    void ShowResults()
    {
        if (!_open) return;
        _list.SetItems(_index.Query(_box.Text, 40));
        PlaceList();
    }

    /// A published source's rows arrived (the sounds, the characters, built off this thread) while the palette is
    /// open: the list is filtered again, with the highlight kept where it was.
    void SourceArrived(string kind)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { try { BeginInvoke(() => SourceArrived(kind)); } catch (InvalidOperationException) { } return; }
        if (!_open) return;
        _list.SetItems(_index.Query(_box.Text, 40), _list.SelectedItem);
        PlaceList();
    }

    /// The list under the box, in the window (over the page): as wide as the box, at least 34 lines, inside the
    /// window's right edge.
    void PlaceList()
    {
        if (!_open || FindForm() is not { } form) return;
        if (_list.Parent != form) { form.Controls.Add(_list); }
        _list.Font = Font;
        var at = form.PointToClient(PointToScreen(new Point(0, Height + Metrics.S(this) / 2)));
        int w = Math.Max(Width, Math.Min(34 * Metrics.L(this), form.ClientSize.Width - 2 * Metrics.S(this)));
        int x = Math.Max(Metrics.S(this), Math.Min(at.X + Width - w, form.ClientSize.Width - w - Metrics.S(this)));
        var want = new Rectangle(x, at.Y, w, _list.WantHeight);
        if (_list.Bounds != want) _list.Bounds = want;
        _list.Visible = true;
        _list.BringToFront();
        _list.Invalidate();
    }

    void HideList() { _list.Visible = false; }

    void Pick(PaletteItem e)
    {
        if (e.Kind == "Help") { _box.Text = e.Name[..1]; _box.SelectionStart = 1; return; }   // a prefix row types it
        Close();
        _go(e.Go);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var r = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
        _box.BackColor = Theme.Mix(Theme.Surface, Theme.Back, .3f);
        _box.ForeColor = Theme.Text;
        if (_shown > 0.01f)
        {
            // the open box: a pill in the theme's field colours, fading in with the stretch
            int a = (int)(255 * Math.Min(1f, _shown * 1.4f));
            using var path = Theme.Pill(r);
            using (var fill = new SolidBrush(Color.FromArgb(a, _box.BackColor))) g.FillPath(fill, path);
            using var rim = new Pen(Color.FromArgb(a, _box.Focused ? Theme.GoldSolid : Theme.FieldBorder), _box.Focused ? 1.6f : 1f);
            g.DrawPath(rim, path);
        }
        else if (_hover || Focused)
        {
            using var wash = new SolidBrush(Color.FromArgb(36, Theme.BandInk));
            g.FillEllipse(wash, r);
        }
        // the magnifier, at the right end (where the closed button is)
        float d = Height * .36f, cx = Width - Height / 2f - d * .12f, cy = Height / 2f - d * .12f;
        bool onBand = _shown < 0.5f;
        var ink = onBand ? Theme.BandInk : Theme.Muted;
        float pw = Math.Max(1.6f, Height / 14f);
        if (onBand && Theme.BandOutlined)
            using (var o = new Pen(Color.Black, pw + 2f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
            { g.DrawEllipse(o, cx - d / 2, cy - d / 2, d, d); g.DrawLine(o, cx + d * .35f, cy + d * .35f, cx + d * .75f, cy + d * .75f); }
        using var p = new Pen(ink, pw) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
        g.DrawEllipse(p, cx - d / 2, cy - d / 2, d, d);
        g.DrawLine(p, cx + d * .35f, cy + d * .35f, cx + d * .75f, cy + d * .75f);
    }

    protected override void Dispose(bool disposing) { if (disposing) { _index.Published -= SourceArrived; _anim.Dispose(); if (!_list.IsDisposed) _list.Dispose(); } base.Dispose(disposing); }
}

/// The page change (the old page's opacity to 0 over 200 ms, InOutCubic, while the new one
/// comes in under it): a picture of the old page, in a borderless click-through window over the content, fades away.
/// Off when Windows' animations are off and when the window isn't on screen (tests, minimised).
/// The picture is taken straight into a bitmap the layered window shows (UpdateLayeredWindow): no Form is made per
/// change, nothing is painted with GDI+, and each step of the fade only changes the window's alpha. One window per
/// main window, kept hidden between changes. (It was a new Form per change: ~55 ms before the page changed, then
/// ~45 ms painting the picture.)
public static class PageFade
{
    const int Duration = 200;
    [ThreadStatic] static Layer? _layer;

    public static void Cover(Control area)
    {
        if (!SystemInformation.UIEffectsEnabled) return;
        if (area.FindForm() is not { } form || !form.TopLevel || !form.Visible || form.WindowState == FormWindowState.Minimized || !area.IsHandleCreated) return;
        var screen = area.RectangleToScreen(area.ClientRectangle);
        if (screen.Width < 8 || screen.Height < 8) return;
        if (_layer is not { } layer || layer.Owner != form || layer.Handle == IntPtr.Zero)
        {
            _layer?.Dispose();
            try { _layer = layer = new Layer(form); }
            catch (System.ComponentModel.Win32Exception) { _layer = null; return; }
        }
        layer.Show(screen);
    }

    /// The fade window: a layered, click-through, never-activated popup owned by the main window.
    sealed class Layer : NativeWindow, IDisposable
    {
        const int WS_POPUP = unchecked((int)0x80000000), WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, ULW_ALPHA = 2, SRCCOPY = 0x00CC0020;

        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int Cx, Cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant; }

        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref POINT pos, ref SIZE size, IntPtr src, ref POINT srcPos, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, IntPtr pos, IntPtr size, IntPtr src, IntPtr srcPos, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

        readonly System.Windows.Forms.Timer _tick = new() { Interval = 15 };
        IntPtr _memDc, _dib, _oldBmp;
        Size _size;
        long _start;

        public Form Owner { get; }

        public Layer(Form owner)
        {
            Owner = owner;
            CreateHandle(new CreateParams
            {
                Style = WS_POPUP,
                ExStyle = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,   // clicks go through to the new page
                Parent = owner.Handle,   // a popup's parent is its owner: it stays above the window
            });
            owner.HandleDestroyed += (_, _) => Dispose();
            _tick.Tick += (_, _) => Step();
        }

        public void Show(Rectangle screen)
        {
            _tick.Stop();
            if (_size != screen.Size) MakeBitmap(screen.Size);
            var sdc = GetDC(IntPtr.Zero);
            try
            {
                // what is on screen now: the old page (the fade window itself, being layered, isn't in the copy)
                BitBlt(_memDc, 0, 0, screen.Width, screen.Height, sdc, screen.X, screen.Y, SRCCOPY);
                var pos = new POINT { X = screen.X, Y = screen.Y };
                var size = new SIZE { Cx = screen.Width, Cy = screen.Height };
                var zero = new POINT();
                var blend = Blend(255);
                if (!UpdateLayeredWindow(Handle, sdc, ref pos, ref size, _memDc, ref zero, 0, ref blend, ULW_ALPHA)) return;
            }
            finally { ReleaseDC(IntPtr.Zero, sdc); }
            if (!IsWindowVisible(Handle)) ShowWindow(Handle, SW_SHOWNOACTIVATE);
            _start = Environment.TickCount64;
            _tick.Start();
        }

        void Step()
        {
            double t = Math.Min(1, (Environment.TickCount64 - _start) / (double)Duration);
            // InOutCubic
            double k = t < .5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            if (t >= 1 || Handle == IntPtr.Zero) { Hide(); return; }
            var blend = Blend((byte)Math.Round(255 * (1 - k)));
            UpdateLayeredWindow(Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, ULW_ALPHA);   // the alpha only
        }

        void Hide()
        {
            _tick.Stop();
            if (Handle != IntPtr.Zero) ShowWindow(Handle, SW_HIDE);
        }

        static BLENDFUNCTION Blend(byte alpha) => new() { Op = 0, Flags = 0, Alpha = alpha, Format = 0 };   // no per-pixel alpha: the copy is opaque

        void MakeBitmap(Size size)
        {
            FreeBitmap();
            var sdc = GetDC(IntPtr.Zero);
            try
            {
                _memDc = CreateCompatibleDC(sdc);
                var bmi = new BITMAPINFOHEADER { Size = Marshal.SizeOf<BITMAPINFOHEADER>(), Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32 };
                _dib = CreateDIBSection(sdc, ref bmi, 0, out _, IntPtr.Zero, 0);
                _oldBmp = SelectObject(_memDc, _dib);
                _size = size;
            }
            finally { ReleaseDC(IntPtr.Zero, sdc); }
        }

        void FreeBitmap()
        {
            if (_memDc != IntPtr.Zero) { SelectObject(_memDc, _oldBmp); DeleteDC(_memDc); _memDc = IntPtr.Zero; }
            if (_dib != IntPtr.Zero) { DeleteObject(_dib); _dib = IntPtr.Zero; }
            _size = Size.Empty;
        }

        public void Dispose()
        {
            _tick.Stop();
            _tick.Dispose();
            if (Handle != IntPtr.Zero) DestroyHandle();
            FreeBitmap();
            if (_layer == this) _layer = null;
        }
    }
}