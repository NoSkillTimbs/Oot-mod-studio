using System.Diagnostics;
using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// Characters and Items: browse the game catalog, preview with textures, play any animation on any character,
/// and attach equipment at the bones the game uses. Playing clips is <see cref="ClipPlayer"/>'s job and listing
/// them <see cref="ClipList"/>'s; the rules of the lists are in <see cref="CatalogRules"/>.
public sealed partial class MainForm
{
    GameCatalog? _catalog;
    /// The dump (and data folder) <see cref="_catalog"/> was read from: another one set in Settings reads it again.
    string? _catalogFor;
    /// Run once, when the first catalog is up.
    readonly List<Action> _onCatalogReady = [];
    /// Run whenever a catalog is up (the first, and one of another dump): the lists fill from it.
    readonly List<Action> _onCatalogChanged = [];

    /// Loads (or builds, ~10 s the first time) the catalog in the background, for the game dump set now; does
    /// nothing when the catalog is of that dump already. A failure keeps nothing, so the next call tries again.
    async Task LoadCatalog()
    {
        // no dump (or its file gone): the tabs say so, with a way to set it, instead of "Loading" for ever
        if (GameFiles.Of(_cfg) is not { } files)
        {
            string? set = string.IsNullOrWhiteSpace(_cfg.GameNup) ? _cfg.GameRomfs : _cfg.GameNup;
            ShowCatalogWait(DumpProblem(set) ?? CatalogWait.DumpMissing, set);
            return;
        }
        string key = $"{files.Stamp}|{_cfg.DataRoot}";
        if (_catalog != null && _catalogFor == key) return;
        try
        {
            string? zsDic = Containers.ZsDictionaries.DataPack(_cfg.DataRoot);
            var sw = Stopwatch.StartNew();
            ShowCatalogWait(CatalogWait.Loading);
            var prog = new Progress<(int done, int total, string item)>(p =>
            {
                _status.Text = CatalogProgressText(p.done, p.total);
                ShowCatalogWait(CatalogWait.Loading, _status.Text);
            });
            var catalog = await Task.Run(() =>
            {
                using var src = CatalogSource.For(files, zsDic);
                return GameCatalog.LoadOrBuild(src, prog);
            });
            _status.Text = "";
            if (catalog.Incomplete is { } why) Log($"Catalog: built without being kept ({why}); it is built again next time.");
            // a catalog that read nothing is no catalog: the tabs keep waiting rather than show an empty list
            if (catalog.Entries.Count == 0)
            {
                Log("Catalog couldn't be built: no models could be read from the game dump.");
                ShowCatalogWait(CatalogWait.Failed, "No models could be read from the game dump. Check that it is a full dump of the game.");
                return;
            }
            bool first = _catalog == null;
            if (!first) { _modelCache.Clear(); _archiveCache.Clear(); _archiveLru.Clear(); }   // read from the other dump
            _catalog = catalog;
            _catalogFor = catalog.Incomplete == null ? key : null;
            Log($"Catalog: {_catalog.Entries.Count:N0} characters/items, {_catalog.Archives.Count:N0} animation archives ({_catalog.Archives.Sum(a => a.Clips.Count):N0} clips) in {sw.Elapsed.TotalSeconds:F1} s");
            // the game's actor index (a player swap's character, the Schedules picture) is read now, in the background
            _ = ActorIndex.ForAsync(_studio).ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            foreach (var a in _onCatalogChanged) a();
            if (first) foreach (var a in _onCatalogReady) a();
        }
        catch (Exception e) { _status.Text = ""; Log("Catalog couldn't be built: " + e.Message); ShowCatalogWait(CatalogWait.Failed, CatalogFailedText(e.Message)); }
    }

    /// Why the Characters and Items tabs have no list yet.
    internal enum CatalogWait { NoDump, DumpMissing, Loading, Failed }
    /// What the preview says while it waits: its title, the line under it and the button (null: none).
    internal readonly record struct CatalogNoticeText(string Title, string Description, string? Button);

    /// Why there can be no catalog with this dump setting (none set, or its file is gone); null when the file is there.
    internal static CatalogWait? DumpProblem(string? nup) =>
        string.IsNullOrWhiteSpace(nup) ? CatalogWait.NoDump : !File.Exists(nup) ? CatalogWait.DumpMissing : null;

    /// The Failed state's line when the build threw: the reason is the exception's own text (a decompressor's, a
    /// file's), so a plain sentence comes first.
    internal static string CatalogFailedText(string reason) => $"Reading the game dump stopped: {reason}";

    internal static string CatalogProgressText(int done, int total) => $"Reading characters and animations: {done:N0} of {total:N0}…";

    /// <param name="detail">DumpMissing: the dump's path; Loading: the progress (null: not counted yet); Failed: why</param>
    internal static CatalogNoticeText CatalogNoticeFor(CatalogWait state, bool characters, string? detail = null)
    {
        string what = characters ? "Characters" : "Items";
        return state switch
        {
            CatalogWait.NoDump => new("Set your game dump first", $"{what} are read from your game dump. Set it and they show up here.", "Set game dump…"),
            CatalogWait.DumpMissing => new("The game dump wasn't found", $"Nothing is at {detail} any more. Set the game dump again in Settings.", "Set game dump…"),
            CatalogWait.Failed => new($"{what} couldn't be loaded", detail ?? "Something went wrong reading the game dump.", "Retry"),
            _ => new("Loading the catalog…", detail ?? "Characters and animations are indexed once (about ten seconds), then load instantly.", null),
        };
    }

    /// The preview's stage while the catalog isn't up: the placeholder, or the one button that gets the user further
    /// (set the dump, try again). The frame's title and description say why.
    internal sealed class CatalogNotice : Panel
    {
        readonly Label _placeholder = new() { Text = "3D preview", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "muted" };
        public readonly Button Action = new() { AutoSize = true, Visible = false, Tag = "primary", Margin = new Padding(3) };
        Action? _onClick;

        public CatalogNotice()
        {
            Dock = DockStyle.Fill;
            BackColor = Color.Transparent;   // the stage's oval shows through (Theme keeps a transparent back)
            Controls.Add(Action);
            Controls.Add(_placeholder);
            Action.Click += (_, _) => _onClick?.Invoke();
        }

        public void Show(CatalogNoticeText text, Action? onClick)
        {
            _onClick = text.Button != null ? onClick : null;
            Action.Text = text.Button ?? "";
            Action.Visible = _onClick != null;
            _placeholder.Visible = !Action.Visible;
            PerformLayout();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            Action.Location = new Point(Math.Max(0, (ClientSize.Width - Action.Width) / 2), Math.Max(0, (ClientSize.Height - Action.Height) / 2));
        }
    }

    /// What the Characters and Items tabs say until the first catalog is up (kept, so a tab built later says it too).
    CatalogWait _catalogWait = CatalogWait.Loading;
    string? _catalogWaitDetail;

    void ShowCatalogWait(CatalogWait state, string? detail = null)
    {
        _catalogWait = state; _catalogWaitDetail = detail;
        foreach (var v in new[] { _charsView, _itemsView })
            if (v != null) ApplyCatalogWait(v);
    }

    void ApplyCatalogWait(CatalogView v)
    {
        // once a catalog is up its lists stay (a dump set later that fails to read keeps the one there is)
        if (_catalog != null) return;
        var t = CatalogNoticeFor(_catalogWait, v.Characters, _catalogWaitDetail);
        v.Frame.Title = t.Title;
        v.Frame.Description = t.Description;
        v.Notice.Show(t, _catalogWait == CatalogWait.Failed ? () => _ = EnsureCatalog() : () => OpenSetup(SetupItem.GameDump));
    }

    /// What a tab that plays clips has: whose clips (the selected character), the player and the list.
    class ClipView
    {
        public required ClipPlayer Player { get; init; }
        public required ClipList Clips { get; init; }
        /// The character whose clips are listed (Models tab: the character the selected file is the model of).
        public CatalogEntry? Selected;
        /// Clips and models as the enabled mods change them, or the game's own.
        public virtual bool UseMods => true;
    }

    /// One browse section (Characters or Items): the list on the left and what is per-tab about the selection.
    sealed class CatalogView : ClipView
    {
        public required CatalogKind[] Kinds { get; init; }
        public required bool Characters { get; init; }
        public readonly TextBox Search = new() { Dock = DockStyle.Fill };
        public readonly ComboBox Category = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Right, Width = 120 };
        // headings (where characters are / what kind an item is), then names, then variants (FoldingTree)
        public readonly FoldingTree List = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None };
        public readonly PreviewFrame Frame = new() { Title = "Loading the catalog…", Description = "Characters and animations are indexed once (about ten seconds), then load instantly." };
        /// The stage until the catalog is up (the viewport replaces it).
        public readonly CatalogNotice Notice = new();
        public ModelViewport? Viewport;
        public List<CatalogEntry> Shown = [];
        public bool Filling;                 // the list is being refilled: selection changes are not the user's
        public PreviewModel? SourceModel;    // the selected entry's model
        // play on another character (characters): "" and null = this character
        public string PlayOnId = "";
        public PreviewModel? PlayOnModel;
        public readonly ComboBox PlayOn = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
        public int PlayOnGeneration, EquipGeneration;
        // equipment (characters)
        public readonly ComboBox Sword = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 }, Shield = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 }, Mask = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        public readonly ToggleField Drawn = new("Drawn (in hand)", false);
        public readonly Label EquipNote = new() { Dock = DockStyle.Top, Height = 30, Tag = "muted", AutoEllipsis = true };
        // modded models: the selected entry as the enabled mods change it (first in the load order wins)
        public readonly ToggleField ShowMods = new("Show modded models (your enabled mods and the one you're working on)", true);
        public string? ModName;              // the mod the shown model comes from
        public override bool UseMods => ShowMods.Checked;
        // the Swap panel (right panel › Swap model: characters' and, with item sources only, items' (MainForm.ItemSwap.cs))
        public SwapPanel? Swap;
        public SubTabs? RightTabs;           // "Animations | Swap model" (items: "Item | Swap model")
        public int SwapGen;                  // the newest source pick: an older preview or Resolve that ends later says nothing
        public Import.Swap.ModelSwap.Request? SwapReq;   // what Resolve said for the selected source
        public Import.Swap.ItemModelSwap.Request? ItemSwapReq;   // items: what ItemModelSwap.Resolve said for it
        public SwapRoute SwapRoute;
        public bool SwapPreviewing;          // the centre shows the picked source, not the character
        public readonly IndexWatch<ActorIndex> SwapIndex = new();   // the list refills once the game's actors are read (Link's greyed rows)
    }

    // the views need this window (its log, its loaders), so they are made on first use rather than with the fields
    CatalogView? _charsView, _itemsView;
    CatalogView _chars => _charsView ??= new() { Kinds = [CatalogKind.Character], Characters = true, Player = new ClipPlayer(_clipHost), Clips = NewClipList(fillWhenOpen: true) };
    CatalogView _items => _itemsView ??= new() { Kinds = [CatalogKind.Item, CatalogKind.Weapon, CatalogKind.Equipment], Characters = false, Player = new ClipPlayer(_clipHost), Clips = NewClipList(fillWhenOpen: true) };

    /// Models shown in the previews, kept by size: clamp(RAM/32, 64-256 MB) (a Link model is 40+ MB, most are 5-15).
    readonly PreviewModelCache _modelCache = new(PreviewBudget.ModelBytes);

    TabPage BuildCharactersTab() => BuildCatalogTab("Characters", _chars, "Characters", "Animations");
    TabPage BuildItemsTab() => BuildCatalogTab("Items", _items, "Items & Gear", "Item");

    TabPage BuildCatalogTab(string title, CatalogView v, string leftTitle, string rightTitle)
    {
        bool characters = v.Characters;
        var page = new TabPage(title);
        // the Studio design thins both menus (about 80%) so the preview gets the room
        var left = new SidePanel(leftTitle, Theme.StudioLook ? 304 : 380, DockStyle.Left);
        var right = new SidePanel(rightTitle, Theme.StudioLook ? 352 : 440, DockStyle.Right);

        v.Category.SelectedIndexChanged += (_, _) => FillCatalogList(v);
        var searchTimer = new System.Windows.Forms.Timer { Interval = 200 };
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); FillCatalogList(v); };
        v.Search.TextChanged += (_, _) => { searchTimer.Stop(); searchTimer.Start(); };
        v.List.SelectedChanged += async tag => { if (!v.Filling && tag is CatalogEntry picked) await SelectCatalogEntry(v, picked); };
        v.List.ContextRequested += (tag, at) =>
        {
            if (tag is not CatalogEntry entry) return;
            var path = CatalogRules.ModelPath(entry);
            Menu((ExportGlbText, path != null && _studio.Vanilla != null ? async () => await ExportToBlender(path, () => _studio.Vanilla!.Read(path) ?? throw new FileNotFoundException($"{path} isn't in the game dump."), null) : null),
                 ("Copy game path", path != null ? () => Clipboard.SetText(path) : null),
                 (RestoreModelMenuText, characters ? () => _ = RestoreModelForEntry(v, entry) : null))
                .Show(v.List, at);
        };
        v.List.Disposed += (_, _) => searchTimer.Dispose();
        // characters: grouped by where the game places them, once that has been read (a few seconds, in the background)
        if (characters) _onCatalogChanged.Add(() => _ = LoadCharacterRegions(v));
        left.Body.Controls.Add(v.List);
        // search and the category filter share one line; the modded-models switch sits under it
        var searchRow = new Panel { Dock = DockStyle.Top, Height = 28, Padding = new Padding(0, 1, 0, 3) };
        v.Search.PlaceholderText = characters ? "Search (Zelda, Goron, Keaton…)" : "Search (Hookshot, Bow…)";
        Ui.Tip(v.Category, "Show only one group");
        searchRow.Controls.Add(v.Search);
        searchRow.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 6 });
        searchRow.Controls.Add(v.Category);
        var ltop = new Panel { Dock = DockStyle.Top, AutoSize = true };
        Stack(ltop, searchRow, v.ShowMods, new Panel { Height = 2 });
        // switching between modded and original: refresh the marks (the row stays selected) and show the selected one again, once
        v.ShowMods.CheckedChanged += async (_, _) =>
        {
            FillCatalogList(v);
            if (v.Selected is { } sel) await SelectCatalogEntry(v, sel);
        };
        // the working mod counts as installed in the preview: another one picked shows its models (once the page is seen)
        WorkingModChanged += async _ =>
        {
            if (!v.ShowMods.Checked || v.Selected is not { } sel || v.Viewport == null || IsDisposed) return;
            await SelectCatalogEntry(v, sel);
        };
        left.Body.Controls.Add(ltop);
        left.Body.AutoScroll = false;

        // ---- right: animations (+ equipment for characters, + replace for items)
        v.Clips.Picked += async r => await v.Player.Play(r, v.UseMods);
        v.Player.Measured += v.Clips.Measured;
        v.Player.PlayOnName = () => v.PlayOn.SelectedItem as string ?? "";
        v.Player.PlayerCharacter = () => ClipPlayback.IsPlayer(v.Selected);
        v.Player.PlayRequested += () =>
        {
            if (v.Clips.SelectFirst()) return;   // selecting plays it
            Log(v.Selected == null ? (characters ? "Pick a character first, then an animation." : "Pick an item first, then an animation.")
                : v.Clips.Tab == 1 ? "No imported animations for this character yet (Import animation… adds one)."
                : $"No animations listed for this {(characters ? "character" : "item")} (try turning off \"Hide animations that stretch this model\").");
        };
        v.PlayOn.SelectedIndexChanged += async (_, _) => await ChangePlayOn(v);

        // Characters: the right panel is "Animations | Swap model" (the last one used opens); Items: "Item | Swap
        // model". The animations scroll in their own page.
        var animHost = new Panel { Dock = DockStyle.Fill };
        animHost.Controls.Add(v.Clips.Box);   // 5 rows until its header is clicked
        var rtop = new Panel { Dock = DockStyle.Top, AutoSize = true };
        // Player bar under the preview (like a video player): play/pause, scrub, frame, speed, loop.
        v.Frame.Controls.Add(v.Player.Bar);
        v.Frame.BottomReserve = 38;
        var playback = new List<Control> { Heading("Animate"), v.Player.AnimateSwitches, v.Player.BallForm };
        if (characters)
        {
            playback.Insert(0, Row(new Label { Text = "Play on", AutoSize = true, Padding = new Padding(0, 6, 4, 0) }, v.PlayOn));
            playback.Insert(1, v.Player.Note);
            foreach (var c in new[] { v.Sword, v.Shield, v.Mask }) c.SelectedIndexChanged += async (_, _) => await UpdateEquipment(v);
            v.Drawn.CheckedChanged += async (_, _) => await UpdateEquipment(v);

            // Everything about the selected character lives in one tabbed box under the list (one thing at a time),
            // so the list keeps most of the height. The swap is on the right panel (Swap model).
            var tabs = new SubTabs("Parts", "Equipment");
            var box = new TabBox { Dock = DockStyle.Bottom, Height = 196 };
            var parts = new Panel { Dock = DockStyle.Fill };
            parts.Controls.Add(PreviewPartsPanel(() => v.Viewport, fillBox: true, onCount: n => tabs.SetText(0, n.Length == 0 ? "Parts" : $"Parts ({n})")));


            // Equipment: label | picker, one per line, then the in-hand switch and the note
            var equip = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 8, 4), Visible = false, AutoScroll = true };
            var grid = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var (label, pick) in new[] { ("Sword", v.Sword), ("Shield", v.Shield), ("Mask", v.Mask) })
            {
                pick.Dock = DockStyle.Fill; pick.Margin = new Padding(0, 2, 0, 2);
                grid.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft });
                grid.Controls.Add(pick);
            }
            // then where the attached equipment sits on a swapped player (its attach bones), saved into the working mod's swap
            var position = BuildEquipPosition(v);
            Stack(equip, grid, v.Drawn, v.EquipNote, position);

            var pages = new Control[] { parts, equip };
            box.Controls.AddRange(pages);
            tabs.Dock = DockStyle.Bottom;
            // the Equipment page is taller than the others (its Position section): the box grows for it, up to
            // three fifths of the panel, and scrolls past that
            int boxHeight = box.Height;
            tabs.SelectedChanged += i => { for (int k = 0; k < pages.Length; k++) pages[k].Visible = k == i; FitBox(); };
            void FitBox()
            {
                int want = boxHeight;
                if (equip.Visible) want = Math.Max(boxHeight, equip.Padding.Vertical + grid.Height + v.Drawn.Height + v.EquipNote.Height + position.Height + 4);
                want = Math.Min(want, Math.Max(boxHeight, left.Body.ClientSize.Height * 3 / 5));
                if (box.Height != want) box.Height = want;
            }
            position.Resize += (_, _) => FitBox();
            left.Body.Resize += (_, _) => FitBox();
            // docked from the bottom: the box, then its tabs right above it, then a gap from the list
            left.Body.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 8 });
            left.Body.Controls.Add(tabs);
            left.Body.Controls.Add(box);
            // the list should fill what's left; bring it to the front so it docks last
            v.List.BringToFront();
        }
        else
        {
            // the original's copy goes into the working mod, and the button says which
            var addOriginal = Btn(WriteLabel("Add original"), async (_, _) => await AddCatalogEntryToMod(v));
            WorkingModChanged += _ => addOriginal.Text = WriteLabel("Add original");
            playback.InsertRange(0, [Row(Primary(UseOwnModelText, async (_, _) => await UseOwnModel(v.Selected)), Btn(ReplaceItemText, async (_, _) => await ReplaceItem(v)), addOriginal),
                Muted("Use my own 3D model: an FBX, glTF/GLB, OBJ or DAE file, placed on the item (you can adjust it) and kept in its own shape. A game model file (.bfres.zs or .bfres) made for this item is checked against the original (bones, size, textures); one saved by Switch Toolbox is repaired on the way in. Both go into your working mod.", 50)]);
        }
        // no set picker here: the list below has every set, in two tabs (the game's and imported)
        playback.AddRange([Heading("Animations"), v.Clips.Search, v.Clips.HideStretched, v.Clips.HealthNote, new Panel { Height = 4 }]);
        if (characters)
        {
            playback.Insert(playback.Count - 1, Row(
                QuickImportButton("Import animation…", v),   // straight into the list
                AnimImportOptionsButton(() => v.Selected?.ModelPaths.FirstOrDefault(p => p.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase))), ExportAnimationButton(v)));
            playback.Insert(playback.Count - 1, Row(ClearAnimImportButtons(v)));
            // the highlighted base animation replaced by another one, and put back (MainForm.ClipSwap.cs)
            playback.Insert(playback.Count - 1, Row(ClipSwapButtons(v)));
        }
        else playback.Insert(playback.Count - 1, Row(ExportAnimationButton(v)));   // MainForm.AnimExport.cs
        Stack(rtop, playback.ToArray());
        animHost.Controls.Add(rtop);
        // the animation list fills what the controls above leave; on a short window that was nothing (no clip to
        // pick, so Play did nothing). Keep it at least ~10 rows tall and let the side panel scroll instead.
        animHost.AutoScroll = true;
        void KeepClipRoom() => animHost.AutoScrollMinSize = new Size(0, rtop.Height + 230);
        rtop.SizeChanged += (_, _) => KeepClipRoom();
        KeepClipRoom();
        if (characters) BuildSwapTab(v, right, animHost);
        else BuildItemSwapTab(v, right, animHost);   // MainForm.ItemSwap.cs

        v.Frame.Stage.Controls.Add(v.Notice);
        ApplyCatalogWait(v);
        page.Controls.Add(v.Frame);
        page.Controls.Add(right);
        page.Controls.Add(left);
        SidePanel.Yield(page, left, right, 380);
        _onCatalogChanged.Add(() => { FillCategories(v); FillCatalogList(v); v.Frame.Title = characters ? "Pick a character" : "Pick an item"; v.Frame.Description = $"{_catalog!.Entries.Count(e => v.Kinds.Contains(e.Kind)):N0} available"; FillPlayOn(v); });
        return page;
    }

    /// Characters › right panel: SubTabs "Animations | Swap model" over the animations page and the Swap panel;
    /// the last one used opens (StudioConfig.LastCharTab). On the swap page the side panel's title is the panel's
    /// heading ("Give Malon another model"), not the sub-tab's name again under it.
    void BuildSwapTab(CatalogView v, SidePanel right, Panel animPage)
    {
        var panel = v.Swap = new SwapPanel { Visible = false, ShowHeading = false };
        string animTitle = right.Title;
        var tabs = v.RightTabs = new SubTabs(SwapPanel.Tabs) { Dock = DockStyle.Top };
        right.Body.AutoScroll = false;
        // docked from the last added: the tabs on top, then whichever page is shown fills the rest
        right.Body.Controls.Add(panel);
        right.Body.Controls.Add(animPage);
        right.Body.Controls.Add(tabs);
        string? lastSourcesKey = null;
        void ShowPage(int i)
        {
            animPage.Visible = i == 0;
            panel.Visible = i == 1;
            right.Title = SwapTitle(i, animTitle, panel.Heading);
            if (i == 1)
            {
                // the list is worked out again only when what it is made from changed since this page last filled it
                // (ranking every catalog entry and asking the load order about each took tens of ms per flip)
                var key = SwapSourcesKey(v);
                if (key != lastSourcesKey) { FillSwapSources(v); lastSourcesKey = key; }
                if (panel.Sources.Selected is { } s && v.Selected is { } target) _ = PreviewSwapSource(v, s.Entry, target, v.SwapGen);
            }
            else _ = RestoreTargetPreview(v);
        }
        int start = SwapPanel.TabIndexFor(_cfg.LastCharTab);
        tabs.Selected = start;
        ShowPage(start);
        // remembered when the user changes it (not at startup)
        // saved a moment after the last click (and on close), not on every click
        var saveSoon = Ui.Debounce(this, 2000, _cfg.Save);
        tabs.SelectedChanged += i => { ShowPage(i); _cfg.LastCharTab = SwapPanel.Tabs[i]; saveSoon(); };
        // the picked sub-tab, not panel.Visible: that is false while the Characters page is hidden, and the target can
        // change then (nothing sets the title again when the page comes back)
        panel.HeadingChanged += h => { if (tabs.Selected == 1) right.Title = h; };
        panel.SourceChanged += async s => await SwapSourcePicked(v, s);
        panel.PrimaryClicked += async () => await SwapFromPanel(v);
        panel.FromFileClicked += async () => await FromFileOnPanel(v);
        panel.IntoClicked += anchor => SwapIntoMenu(v, anchor);
        panel.SetUpDump = () => OpenSetup(SetupItem.GameDump);
        // "Only good fits" (1.5.2, in place of the folded poor fits): on by default, remembered
        panel.SetOnlyGood(_cfg.SwapOnlyGood);
        panel.OnlyGoodChanged += on => { _cfg.SwapOnlyGood = on; saveSoon(); };
        // onto Link: "Change the English dialogue (name and pronouns)" (SwapOptions.Dialogue), on by default, remembered
        panel.SetDialogue(_cfg.SwapDialogue);
        panel.DialogueChanged += on => { _cfg.SwapDialogue = on; saveSoon(); };
        SetUpVoices(v);   // the Voices section (MainForm.VoiceEditor.cs)
        SetUpModelRestore(v);   // "Restore the game's model" (MainForm.RestoreModel.cs)
        SetUpAudio(v, right, tabs);   // the Audio sub-tab (MainForm.AudioEditor.cs)
        WorkingModChanged += _ => SyncSwapWorkingMod(v);
        _onCatalogChanged.Add(() => FillSwapSources(v));
    }

    /// What the Swap page's source list is made from (FillSwapSources): the character, the catalog, the dump, the
    /// regions, the working mod, which mods are on, and a count of writes into mods / mod folders changed outside.
    string SwapSourcesKey(CatalogView v)
    {
        if (!_swapKeyHooked)
        {
            _swapKeyHooked = true;
            Action<string> folder = _ => Interlocked.Increment(ref _modChanges);
            Action<ModWrite> write = _ => Interlocked.Increment(ref _modChanges);
            ModWrites.Changed += write;
            ModFacts.Changed += folder;
            Disposed += (_, _) => { ModWrites.Changed -= write; ModFacts.Changed -= folder; };
        }
        string mods;
        try { mods = string.Join("|", _studio.Library.Mods.Where(m => m.Enabled).Select(m => m.Folder)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { mods = "?"; }
        return string.Join("¦", v.Selected?.Id ?? "", System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_catalog ?? new object()) * (_catalog == null ? 0 : 1),
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_studio.Vanilla ?? new object()) * (_studio.Vanilla == null ? 0 : 1),
            _actorRegions == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_actorRegions), _cfg.ModRoot ?? "", mods, Volatile.Read(ref _modChanges));
    }

    bool _swapKeyHooked;
    int _modChanges;

    /// The Characters side panel's title on sub-tab <paramref name="tab"/>: the animations' own title, or the swap
    /// panel's heading.
    internal static string SwapTitle(int tab, string animTitle, string swapHeading) => tab == 1 ? swapHeading : animTitle;

    /// Characters' right panel at the sub-tab named ("Animations" / "Swap model"): for ShowTab("Characters", sub).
    /// False when there is no such sub-tab.
    internal bool ShowCharactersSub(string sub)
    {
        if (_charsView?.RightTabs is not { } tabs || Array.IndexOf(SwapPanel.Tabs, sub) is not (>= 0 and var i)) return false;
        tabs.Selected = i;
        return true;
    }

    static string ShortArchive(string name) => CatalogRules.ShortArchive(name);

    void FillCategories(CatalogView v)
    {
        v.Category.Items.Clear();
        foreach (var g in CatalogRules.Groups(_catalog!.Entries, v.Kinds, v.Characters)) v.Category.Items.Add(g);
        v.Category.SelectedIndex = 0;
    }

    /// Fills the list from the search box and the group filter. The selected entry stays selected when it is
    /// still listed (without being loaded again).
    void FillCatalogList(CatalogView v)
    {
        if (_catalog == null) return;
        string group = v.Category.SelectedItem as string ?? CatalogRules.AllGroups;
        string search = v.Search.Text.Trim();
        v.Shown = CatalogRules.Filter(search.Length > 0 ? _catalog.Search(search) : _catalog.Entries.OrderBy(e => e.DisplayName), v.Kinds, group, v.Characters);
        bool mods = v.ShowMods.Checked;
        var entries = new List<TreeEntry>(v.Shown.Count);
        var winners = mods ? Winners.Snapshot() : null;   // checked once for the whole list, not once per entry
        foreach (var e in v.Shown)
        {
            // the mod whose copy of the model the game loads (first in the load order), when one changes it: gold
            string? mod = winners != null ? e.ModelPaths.Select(p => winners.Winner(p)?.Mod.Name).FirstOrDefault(n => n != null) : null;
            var (name, variant) = CharacterNames.FromDisplay(e.DisplayName);
            if (name.Length == 0) name = e.DisplayName;
            string heading = v.Characters ? RegionOrType(e) : CatalogRules.GroupOf(e, false, v.Kinds.Length > 1);
            string tip = e.Id + (mod != null ? $"\nShown as {mod} changes it" : "") + (v.Characters ? $"\n{CatalogRules.KindLabel(e, true, false)}" : "");
            entries.Add(new TreeEntry(heading, name, variant, e, mod != null ? "modded" : "", Gold: mod != null, Tip: tip, Search: e.Id + " " + e.DisplayName));
        }
        v.Filling = true;
        try
        {
            v.List.SetEntries(entries, v.Characters ? HeadingOrder : null);
            v.List.SelectedTag = v.Selected != null && v.Shown.Contains(v.Selected) ? v.Selected : null;
        }
        finally { v.Filling = false; }
    }

    // ------------------------------------------------------------------ where characters are (for the list's headings)
    /// actor -> the region it is placed in most (Kakariko Village, Market…); null until read.
    Dictionary<string, string>? _actorRegions;
    Task? _regionsLoading;

    /// Reads where the game places its characters (every scene file; the first time takes a few seconds) and fills the
    /// list again grouped by region. Characters it doesn't place (Link, enemies, bosses) stay under their type.
    async Task LoadCharacterRegions(CatalogView v)
    {
        try
        {
            _regionsLoading ??= Task.Run(() =>
            {
                var placed = Scene.NpcPlaces.ScanAll(_studio);
                _actorRegions = placed.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key,
                    kv => kv.Value.GroupBy(pl => CharacterNames.Region(pl.Scene)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).First().Key,
                    StringComparer.Ordinal);
            });
            await _regionsLoading;
            if (!v.List.IsDisposed) FillCatalogList(v);
            if (v.Swap is { IsDisposed: false }) FillSwapSources(v);   // look-alike sources now say where they are
        }
        catch (Exception e) { _regionsLoading = null; Log("Couldn't read where characters are placed (the list stays grouped by type): " + e.Message); }
    }

    /// The region the game places a character in (via its actors), or null: not placed, or not read yet.
    string? PlacedRegion(CatalogEntry e)
    {
        if (_actorRegions == null) return null;
        foreach (var a in e.Actors)
            if (_actorRegions.TryGetValue(a, out var region)) return region;
        return null;
    }

    /// A character's heading: the region it is placed in (via its actors), else its type ("Enemies", "Link"…).
    string RegionOrType(CatalogEntry e)
    {
        if (IsLinkEntry(e)) return "Link";
        // a horse's tack (mane, reins, saddle) is listed with its horse, wherever that horse is listed
        if (CatalogRules.IsHorseTack(e) && CatalogRules.HorseOf(_catalog?.Entries, e) is { } horse && !ReferenceEquals(horse, e) && !CatalogRules.IsHorseTack(horse))
            return RegionOrType(horse);
        if (PlacedRegion(e) is { } region) return region;
        var (_, group) = CatalogRules.CharacterGroup(e);
        return e.Category == "Player" ? "Link" : e.Category switch { "Boss" => "Bosses", "MiniBoss" => "Mini-bosses", _ => group switch { "Enemy" => "Enemies", "Humanoid" => "Other people", var g => g + "s" } };
    }

    static bool IsLinkEntry(CatalogEntry e) => CatalogRules.IsLinkEntry(e);

    /// Link first, then the regions (by name), other people, creatures, enemies, mini-bosses, bosses.
    static int HeadingOrder(string h) => h switch
    {
        "Link" => -100, "Other people" => 2, "Creatures" => 3, "Others" => 3, "Enemies" => 4, "Mini-bosses" => 5, "Bosses" => 6, _ => 0,
    };

    /// An entry's model: the copy the game loads from the enabled mods when <paramref name="useMods"/> and a mod
    /// replaces it (<c>From</c> says which), else the game's.
    async Task<(PreviewModel? Model, LoadOrderFiles.Hit? From)> LoadCatalogModel(CatalogEntry e, bool useMods = false)
    {
        var path = CatalogRules.ModelPath(e)!;
        LoadOrderFiles.Hit? from = null;
        bool isSwap = false;
        if (useMods)
        {
            // what the game draws: a mod whose copy of the character's pack points it at another model (a model swap,
            // the player's included) decides first, as the merged pack does; else a mod's copy of its own model file.
            // The load-order index is made here, on the UI thread, before the pool thread reads it.
            _ = Winners;
            // the working mod counts as installed (switched on or not): a swap or edit just made there shows at once
            if (await Task.Run(() => SwappedModel(e)) is { } swapped) { path = swapped; from = Winners.Winner(swapped, workshopFirst: true); isSwap = true; }
            else from = e.ModelPaths.Where(p => p.EndsWith(".zs", StringComparison.Ordinal)).Select(p => Winners.Winner(p, workshopFirst: true)).FirstOrDefault(h => h != null);
        }
        // the cache knows the mod file by its time and size, so a rebuilt mod shows its new model
        string key = (from == null ? e.Id : $"{e.Id}|{LoadOrderFiles.StampOf(from.File)}") + (path == CatalogRules.ModelPath(e) ? "" : "|" + path);
        if (!_modelCache.TryGet(key, out var model))
        {
            byte[]? raw;
            try { raw = await Task.Run(() => from != null ? File.ReadAllBytes(from.File) : _studio.Vanilla?.Read(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"Couldn't read {from?.Mod.Name}'s copy of {path}: {ex.Message}"); return (null, from); }
            if (raw == null) { Log($"{path} isn't in the game dump."); return (null, from); }
            var loaded = await LoadPreviewModel(from?.File, path, raw);
            if (loaded == null) return (null, from);
            model = loaded;
            _modelCache.Add(key, model);   // the least recently shown go first once the models pass the budget
        }
        // a swap plays the character's clips the way the game retargets them (ClipPlayback), measured against the
        // character's own game model
        if (isSwap && ClipPlayback.For(model, null, false).Mode != ClipPlayback.Kind.Swapped
            && (await LoadCatalogModel(e, useMods: false)).Model is { } game)
            ClipPlayback.MarkSwapped(model, ClipPlayback.Swap(game, model, ClipPlayback.IsPlayer(e)));
        return (model, from);
    }

    /// The model a mod makes <paramref name="e"/> draw through its actor pack (the load-order winner of
    /// Pack/Actor/&lt;actor&gt;.pack.zs, the working mod first, switched on or not: what it will look like once that mod
    /// is installed, as edits in progress are shown), when that differs from the game's; null when no mod swaps it.
    string? SwappedModel(CatalogEntry e)
    {
        foreach (var actor in e.Actors)
        {
            if (Winners.Winner(ActorIndex.PackPath(actor), workshopFirst: true) is not { } pack) continue;
            if (ModModels.RedirectedModel(_studio, actor, pack.Mod.Root) is { } model) return model;
        }
        return null;
    }

    /// "Play on" another character's body, as a swap of that body would give it: bones laid out with other axes than
    /// the character's skeleton take its axes (SwapAxes, what ModelSwap does with FixAxes on) before the game's
    /// retarget puts the character's clip rotations on them. Kept in the model cache per body and character.
    async Task<PreviewModel> PlayOnBody(string bodyId, PreviewModel body, PreviewModel madeFor)
    {
        if (ReferenceEquals(body, madeFor) || _catalog?.Get(bodyId) is not { } be || CatalogRules.ModelPath(be) is not { } path) return body;
        string key = $"playon|{bodyId}|{madeFor.Name}|{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(madeFor)}";
        if (_modelCache.TryGet(key, out var hit)) return hit;
        PreviewModel turned;
        try
        {
            turned = await Task.Run(() =>
            {
                var turns = Import.Swap.SwapAxes.Plan(madeFor, body);
                if (turns.Count == 0) return body;
                var raw = _studio.Vanilla?.Read(path);
                if (raw == null) return body;
                var plain = raw.Length > 4 && raw[0] == 0x28 && raw[1] == 0xB5 ? _studio.Game.Decompress(raw, path) : raw;
                turns = Import.Swap.SwapAxes.Applicable(plain, turns);
                return turns.Count == 0 ? body : PreviewModelLoader.Load(Import.Swap.SwapAxes.Apply(plain, turns, out _), body.Name);
            });
        }
        catch (Exception ex) { Log($"Play on {be.DisplayName}: its bone axes couldn't be matched to this character's ({ex.Message}); it plays on its own axes."); turned = body; }
        if (!ReferenceEquals(turned, body)) _modelCache.Add(key, turned);
        return turned;
    }

    async Task SelectCatalogEntry(CatalogView v, CatalogEntry e)
    {
        bool newTarget = v.Selected != e;
        v.Selected = e;
        v.SwapPreviewing = false;   // the centre shows the character again
        if (v.Swap is { } swapPanel && newTarget && swapPanel.State != SwapPanel.Mode.Running)
        {
            // another character: the sources are ranked for it, nothing is picked, a card about the last one goes
            v.SwapGen++; v.SwapReq = null; v.ItemSwapReq = null; v.SwapRoute = SwapRoute.None;
            if (swapPanel.State == SwapPanel.Mode.Card) swapPanel.BackToList();
            swapPanel.Sources.Selected = null;
            swapPanel.Sources.ScrollToTop();
            if (v.Characters) FillSwapSources(v); else FillItemSwapSources(v);
        }
        v.Player.SetPlaying(false);
        v.Frame.Title = e.DisplayName;
        v.Frame.Description = $"{e.Id}   ·   {e.Bones} bones · {e.Shapes} meshes · {e.Materials} materials";
        if (v.Characters) await SyncLinkCap(v, e, keepEdit: !newTarget);   // "Wear the cap" (MainForm.LinkCap.cs)
        if (v.Selected != e) return;
        v.Viewport ??= CreateViewport(v.Frame);
        if (v.Viewport == null) return;
        v.Player.Attach(v.Viewport);
        bool mods = v.ShowMods.Checked;
        var (model, from) = await LoadCatalogModel(e, mods);
        if (v.Characters) model = await WithLinkCap(v, e, model, from);
        if (v.Selected != e) return;   // the selection moved on while it loaded
        v.ModName = from?.Mod.Name;
        v.SourceModel = model;
        // played on this character, or on the one picked in "Play on" (given this character's axes, as a swap would)
        var target = v.PlayOnId.Length > 0 && v.PlayOnModel != null && model != null ? await PlayOnBody(v.PlayOnId, v.PlayOnModel, model) : model;
        if (v.Selected != e) return;
        // with modded models shown, textures are the ones the game would load too (the load order's)
        await ShowInViewport(v.Viewport, target, null, () => v.Selected == e, loadOrderTextures: mods && target == model);
        if (v.Selected != e) return;
        v.Player.Show(target, model);
        v.Clips.Show(e, target, model, mods);
        if (v.Characters) FillEquipment(v);
        if (target != null)
            v.Frame.Description = $"{target.Meshes.Sum(x => x.Indices.Length / 3):N0} triangles · {target.Bones.Count} bones · {e.Id}" + (v.ModName != null && target == model ? $" · from mod {v.ModName}" : "");
    }

    // ------------------------------------------------------------------ animation sets
    readonly Dictionary<string, AnimationArchive> _archiveCache = new(StringComparer.Ordinal);
    readonly LinkedList<string> _archiveLru = new();
    readonly ClipHealthStore _clipHealth = new(ClipHealthStore.DefaultPath);

    LoadOrderFiles? _winners;
    /// Which enabled mod's copy of a game file the game loads (one cached index for every list and preview).
    LoadOrderFiles Winners => _winners ??= NewWinners();
    LoadOrderFiles NewWinners()
    {
        var files = LoadOrderFiles.For(_studio);
        files.Problem = s => UI(() => Log(s));
        Disposed += (_, _) => files.Dispose();
        // files changed while another program had the focus are seen by the folder watchers (ModFacts), so the index
        // is no longer thrown away on every focus
        return files;
    }

    ModSets? _sets;
    /// Animation sets as the mods change them (shared by the three clip lists).
    ModSets Sets => _sets ??= new ModSets(Winners, p => _studio.Vanilla?.Read(p), (raw, p) => _studio.Game.Decompress(raw, p), Log, UI)
    {
        // which game clips a mod's set replaces (Swap animation…): the lists mark them
        FindReplaced = (set, hit) => Import.Anim.ClipSwap.Replaced(_studio, hit.Mod.Root, set),
        // a swap's copy played in place of a game set (PlayedSets): the lists read and mark that copy, from the
        // first list made (it was set only once the clip swap buttons were made)
        PlayedCopy = PlayedCopyOf,
    };

    ClipList NewClipList(bool fillWhenOpen, bool setPicker = false) =>
        new(new ClipList.Services(() => _catalog, _clipHealth, Sets, Log, UI), fillWhenOpen, setPicker);

    /// The window's services for the clip players.
    sealed class ClipHost(MainForm form) : IClipHost
    {
        public Task<AnimationArchive?> LoadSet(AnimArchive set, bool useMods) => form.LoadArchive(set, useMods);
        public void Log(string text) => form.Log(text);
        public void Status(string text) => form._status.Text = text;
    }
    ClipHost? _clipHostValue;
    ClipHost _clipHost => _clipHostValue ??= new ClipHost(this);

    /// An animation set, read once per version: a mod's copy (with its imported clips) when <paramref name="useMods"/>
    /// and the load order has one, else the game's. A few are kept (they are big).
    async Task<AnimationArchive?> LoadArchive(AnimArchive a, bool useMods = true)
    {
        string cacheKey = Sets.KeyOf(a, useMods);
        if (_archiveCache.TryGetValue(cacheKey, out var hit)) { _archiveLru.Remove(cacheKey); _archiveLru.AddFirst(cacheKey); return hit; }
        try
        {
            var arc = await Task.Run(() => Sets.Read(a, useMods));
            if (!_archiveCache.ContainsKey(cacheKey)) _archiveLru.AddFirst(cacheKey);
            _archiveCache[cacheKey] = arc;
            while (_archiveLru.Count > 4) { _archiveCache.Remove(_archiveLru.Last!.Value); _archiveLru.RemoveLast(); }
            return arc;
        }
        catch (Exception e) { Log($"Couldn't load {a.Name}: {e.Message}"); return null; }
    }

    // ------------------------------------------------------------------ play on another character
    static readonly (string Id, string Label)[] PlayOnChoices = [("", "This character"), ("Player_Adult", "Adult Link"), ("Player_Child", "Young Link"), ("Npc_Hylia_WU_Zelda_Adult", "Adult Zelda")];

    void FillPlayOn(CatalogView v)
    {
        v.PlayOn.Items.Clear();
        foreach (var (_, label) in PlayOnChoices) v.PlayOn.Items.Add(label);
        v.PlayOn.SelectedIndex = 0;
    }

    async Task ChangePlayOn(CatalogView v)
    {
        if (_catalog == null) return;
        int i = v.PlayOn.SelectedIndex;
        string id = i > 0 ? PlayOnChoices[i].Id : "";
        int mine = ++v.PlayOnGeneration;
        var selected = v.Selected;
        var playing = v.Clips.Selected;
        var other = id.Length == 0 ? null : _catalog.Get(id) is { } e ? (await LoadCatalogModel(e)).Model : null;
        // another choice was made, or another character picked, while that one loaded
        if (mine != v.PlayOnGeneration || v.Selected != selected) return;
        if (id.Length > 0 && other == null) return;
        v.PlayOnId = id; v.PlayOnModel = other;
        var target = other != null && v.SourceModel != null ? await PlayOnBody(id, other, v.SourceModel) : other ?? v.SourceModel;
        if (target == null || mine != v.PlayOnGeneration || v.Selected != selected) return;
        if (v.Viewport != null)
        {
            await ShowInViewport(v.Viewport, target, null, () => mine == v.PlayOnGeneration && v.Selected == selected, loadOrderTextures: other == null && v.ShowMods.Checked);
            if (mine != v.PlayOnGeneration || v.Selected != selected) return;
        }
        v.Player.Show(target, v.SourceModel);
        if (v.Characters) FillEquipment(v);
        v.Clips.PlayOn(target, v.SourceModel);   // re-check which animations suit the new body
        if (playing != null && v.Clips.Selected == playing) await v.Player.Play(playing, v.UseMods);
    }

    // ------------------------------------------------------------------ equipment
    static string EquipUser(CatalogView v) =>
        CatalogRules.EquipUser(v.PlayOnId, v.Selected?.Id, v.Player.Model != null ? ClipBinding.PelvisHeight(v.Player.Model) : null);

    sealed record EquipItem(string Id, string Name) { public override string ToString() => Name; }

    void FillEquipment(CatalogView v)
    {
        if (_catalog == null) return;
        string user = EquipUserFor(v);
        void Fill(ComboBox box, Func<EquipmentBinding, bool> pick)
        {
            var prev = (box.SelectedItem as EquipItem)?.Id;
            box.Items.Clear();
            box.Items.Add(new EquipItem("", "None"));
            foreach (var g in _catalog.Bindings.Where(b => b.User == user && b.EquipmentId != null && pick(b)).GroupBy(b => b.EquipmentId!))
                box.Items.Add(new EquipItem(g.Key, _catalog.Get(g.Key)?.DisplayName ?? g.Key));
            box.SelectedItem = box.Items.Cast<EquipItem>().FirstOrDefault(x => x.Id == prev) ?? box.Items[0];
        }
        Fill(v.Sword, b => b.Slot == EquipmentSlot.Sword && b.Method == BindMethod.Bone);
        Fill(v.Shield, b => b.Slot == EquipmentSlot.Shield && b.Method == BindMethod.Bone);
        var prevMask = (v.Mask.SelectedItem as EquipItem)?.Id;
        v.Mask.Items.Clear();
        v.Mask.Items.Add(new EquipItem("", "None"));
        foreach (var m in _catalog.Masks.Where(m => m.Variant == "Worn")) v.Mask.Items.Add(new EquipItem(m.EquipmentId, m.DisplayName));
        v.Mask.SelectedItem = v.Mask.Items.Cast<EquipItem>().FirstOrDefault(x => x.Id == prevMask) ?? v.Mask.Items[0];
    }

    /// Attaches the picked sword, shield and mask. Filling the pickers changes them several times in a row and
    /// each change loads models: only the newest call, for the model still on screen, attaches anything.
    async Task UpdateEquipment(CatalogView v)
    {
        var target = v.Player.Model;
        if (_catalog == null || v.Viewport == null || target == null) return;
        int mine = ++v.EquipGeneration;
        bool Stale() => mine != v.EquipGeneration || !ReferenceEquals(target, v.Player.Model);
        string user = EquipUserFor(v);
        var notes = new List<string>();
        var list = new List<Attachment>();
        bool drawn = v.Drawn.Checked;
        var state = drawn ? BindState.Drawn : BindState.Sheathed;
        string? maskId = (v.Mask.SelectedItem as EquipItem)?.Id;
        await PrepareEquipPosition(v, target, user);
        if (Stale()) return;
        var live = new List<(LiveAttachment Live, EquipmentSlot Slot)>();
        bool fromSwap = false;
        foreach (var id in new[] { v.Sword, v.Shield }.Select(b => (b.SelectedItem as EquipItem)?.Id).ToList())
        {
            if (string.IsNullOrEmpty(id)) continue;
            var b = _catalog.BindingsFor(id, user).FirstOrDefault(x => x.State == state && x.Method == BindMethod.Bone)
                    ?? _catalog.BindingsFor(id, user).FirstOrDefault(x => x.Method == BindMethod.Bone);
            if (b?.TargetBone == null || _catalog.Get(id) is not { } entry) continue;
            var model = (await LoadCatalogModel(entry)).Model;
            if (Stale()) return;
            if (model == null) continue;
            var la = EquipAttach(v, target, model, b, notes, ref fromSwap);
            list.Add(la.Attachment);
            live.Add((la, b.Slot));
        }
        if (!string.IsNullOrEmpty(maskId) && _catalog.Get(maskId) is { } me)
        {
            var mm = (await LoadCatalogModel(me)).Model;
            if (Stale()) return;
            if (mm != null)
            {
                // as the game wears it: the mask's mesh in its Head_2's space, on the player's Head_2 (the face point),
                // which the swap's model places (and the Position section moves and turns)
                var (maskBone, maskOffset) = MaskPlacement(mm);
                var la = EquipAttach(v, target, mm, maskBone, maskOffset, notes, ref fromSwap);
                list.Add(la.Attachment);
                live.Add((la, EquipmentSlot.Mask));
                if (user == "Player_Adult") notes.Add("Masks are made for Young Link's head.");
                else if (!(v.Selected?.Id ?? "").StartsWith("Player_Child") && EquipSwapForShown(v, user) == null)
                    notes.Add("Masks are made for Young Link's head; swapped onto him, Position moves and turns it on the face.");
            }
        }
        v.Viewport.Attachments.Clear();
        v.Viewport.Attachments.AddRange(list);
        EquipAttached(v, live);
        if (fromSwap && EquipSwapForShown(v, user) is { } swap) notes.Insert(0, $"Placed as {swap.Name}'s swap onto {PlayerWords(user)} places them ({(drawn ? "drawn" : "sheathed")}).");
        v.EquipNote.Text = notes.Count == 0 ? (list.Count > 0 ? $"Attached at Link's {(drawn ? "drawn" : "sheathed")} positions from the game data." : "") : string.Join(" ", notes.Distinct());
    }

    // ------------------------------------------------------------------ items: replace / add to mod

    /// A game model file for the item; the button says which kind before the click (a 3D file is "Use my own 3D model…").
    internal const string ReplaceItemText = "Use a game model file… (.bfres)";

    /// A game model file in place of the selected item, checked against the original, into the working mod (a new
    /// "<item> replacement" mod when there is none, no chooser). Problems found ask once; the result is a card.
    async Task ReplaceItem(CatalogView v)
    {
        if (v.Selected is not { } e) { Toast(Tone.Info, "Pick an item in the list first."); return; }
        if (_studio.Vanilla is not { } vanilla) { NeedSetup(SetupItem.GameDump, "Set your game dump first: the replacement is checked against the game's own item."); return; }
        string rp = CatalogRules.ModelPath(e)!;
        if (PickFile("Game models (*.bfres.zs;*.bfres)|*.bfres.zs;*.bfres|All files|*.*") is not { } file) return;
        List<SwapNote> notes = [];
        bool checkedOk = false;
        await RunJob("Check replacement", (_, _) => Task.Run(() =>
        {
            if (!_studio.EnsureExternalStrings()) throw new InvalidOperationException("The game dump is needed to read OoT model names.");
            var original = vanilla.Read(rp) ?? throw new FileNotFoundException($"{rp} isn't in the game dump.");
            notes = ItemSwap.Check(_studio.Game.Decompress(original, rp), _studio.ReadPlain(file, rp), vanilla.Exists);
            checkedOk = true;
        }));
        if (!checkedOk) return;   // the check failed (logged) or another job was running
        var problems = notes.Where(n => n.Severity == SwapSeverity.Problem).Select(n => n.Text).ToList();
        if (problems.Count > 0 && Confirm.Ask(this, $"Replace {e.DisplayName}?",
                $"{Path.GetFileName(file)} doesn't match {e.DisplayName} everywhere:\r\n\r\n" + string.Join("\r\n", problems.Take(8).Select(p => "• " + p)) +
                (problems.Count > 8 ? $"\r\n… and {problems.Count - 8} more" : "") + "\r\n\r\nIt may look wrong in game.", "Replace anyway", "Keep the original") != "Replace anyway") return;
        var into = await WorkingModOrAsk($"{e.DisplayName} replaced with {Path.GetFileName(file)}", $"{e.DisplayName} replacement");
        if (into == null) return;
        if (LibraryModAt(into) is not { } mod) { Toast(Tone.Warn, $"“{into.Name}” isn't in your mod library, so the item can't go into it. Make a library mod your working mod."); return; }
        // a write session: installs and the install check wait while the item is written into the mod
        using var writing = await OpenModWriteAsync(into, $"the replacement of {e.DisplayName}");
        try
        {
            ItemSwap.Apply(_studio.Library, mod.Name, rp, file, _studio.Game, vanilla, notes);
            SaveLibraryList();
            writing.Commit();
        }
        catch (Exception ex)
        {
            writing.Fail();
            Log($"{e.DisplayName} wasn't replaced: {ex.Message}");
            ShowResult(new JobResult("replace-item", Tone.Bad, $"{e.DisplayName} wasn't replaced", ex.Message, mod.Name, mod.Enabled, [ex.Message], [new ResultAction("Details", ResultVerb.Details)]));
            return;
        }
        var flagged = notes.Where(n => n.Severity != SwapSeverity.Info).Select(n => n.Text).ToList();
        foreach (var n in notes.Where(n => n.Severity != SwapSeverity.Info)) Log($"  [{n.Severity}] {n.Text}");
        // a Switch Toolbox file repaired on the way in: said on the card too (ToolboxRepair), not counted as a problem
        var shown = notes.Where(n => n.Severity == SwapSeverity.Info && ToolboxRepair.IsRepairLine(n.Text)).Select(n => n.Text).Concat(flagged).ToList();
        Log($"{e.DisplayName} is replaced in {mod.Name}.");
        ModFilesChanged();
        ResultAction first = mod.Enabled ? new("Install now", ResultVerb.InstallNow) : new("Turn on & install", ResultVerb.TurnOnAndInstall);
        ShowResult(new JobResult("replace-item", flagged.Count > 0 ? Tone.Warn : Tone.Good, flagged.Count > 0 ? $"{e.DisplayName} replaced, {flagged.Count} thing{(flagged.Count == 1 ? "" : "s")} to check" : $"{e.DisplayName} replaced ✓", $"Saved in {mod.Name} · {Path.GetFileName(file)}",
            mod.Name, mod.Enabled, shown, [first, new("Open mod", ResultVerb.OpenMod), new("Details", ResultVerb.Details)]));
    }

    /// The selected entry's original files copied into the working mod (a new "<item> edit" mod when there is none),
    /// to edit them in the Workshop. A toast says what was copied.
    async Task AddCatalogEntryToMod(CatalogView v)
    {
        if (v.Selected is not { } e) { Toast(Tone.Info, "Pick an item in the list first."); return; }
        if (_studio.Vanilla is not { } vanilla) { NeedSetup(SetupItem.GameDump, "Set your game dump first: the original files are copied from it."); return; }
        var into = await WorkingModOrAsk($"{e.DisplayName}'s original files", $"{e.DisplayName} edit");
        if (into == null) return;
        int n = 0;
        using (var writing = await OpenModWriteAsync(into, $"{e.DisplayName}'s original files"))
        {
            foreach (var p in e.ModelPaths)
            {
                if (File.Exists(into.FileFor(p))) continue;
                if (vanilla.Read(p) is not { } bytes) { Log($"  {p} couldn't be read from the game dump; skipped"); continue; }
                writing.WriteRaw(p, bytes);
                n++;
            }
            writing.Commit();   // a throw above leaves it failed (Dispose): a waiting install doesn't run
        }
        Winners.Invalidate();
        Log($"Copied {n} file(s) of {e.DisplayName} into {into.Name}; edit them from Workshop.");
        RefreshModFiles();
        Toast(n > 0 ? Tone.Good : Tone.Info,
            n > 0 ? $"Copied {e.DisplayName}'s original ({n} file{(n == 1 ? "" : "s")}) into “{into.Name}”." : $"“{into.Name}” already has {e.DisplayName}'s files.",
            new ToastAction("Open in Workshop", () => ShowTab("Files", "Workshop")));
    }
}
