using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// The Models tab (picture 2): Characters and Items in one tab.
/// Left: the chips (All / Characters / Creatures / Enemies / Items / Equipment, the choice remembered), one search
/// across every kind (each chip counts what it found), the modded-models switch, one list, and Parts as a fold under
/// it. Centre and right: the picked model's view — a character's (Animations | Swap model | Equipment) or an item's
/// (Item | Swap model) — each with its own preview, so both keep what they had (MainForm.Catalog.cs builds them).
/// Under the preview's title: "♪ Open in Audio ›" (characters) and Export ▾. The old tab names are aliases:
/// ShowTab("Characters" / "Items") opens Models on that chip.
public sealed partial class MainForm
{
    /// What the two views share on the Models tab.
    sealed class ModelsShared
    {
        public readonly ChipBar Chips = new() { Dock = DockStyle.Top };
        public readonly TextBox Search = new() { Dock = DockStyle.Fill, PlaceholderText = "Search everything (Malon, Goron, Hookshot…)" };
        public readonly ToggleField ShowMods = new("Show modded models (your enabled mods and the one you're working on)", true);
        public readonly FoldingTree List = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, AccessibleName = "Models" };
        public readonly Button OpenAudio = new() { Text = "♪ Open in Audio ›", AutoSize = true, UseMnemonic = false, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 8, 0) };
        public readonly Button Export = new() { Text = "Export ▾", AutoSize = true, UseMnemonic = false, Margin = Padding.Empty };
        /// The row under the preview's title (Open in Audio, Export): moved into the frame shown.
        public readonly FlowLayoutPanel Under = new() { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false, Padding = new Padding(0, 0, 0, 4) };
        public readonly Button PartsFold = new() { Text = "▸ Parts", Dock = DockStyle.Bottom, Height = 30, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, FlatStyle = FlatStyle.Flat };
        public Control? Parts;
        /// Characters › Equipment: Wear (sword / shield / mask, Drawn) and Position.
        public Control? EquipPage;
        public SidePanel? Right;
        public Panel CharHost = new() { Dock = DockStyle.Fill }, ItemHost = new() { Dock = DockStyle.Fill, Visible = false };
        public ViewRight? CharRight, ItemRight;
        /// The view shown (null until the tab is built: the characters').
        public CatalogView? Shown;
        public bool Filling;
        /// The right panel's sub-tabs of the view shown (tests, the breadcrumb).
        public SubTabs? ShownTabs => Shown?.RightTabs;
    }

    /// One view's part of the shared right panel: its own host, and a title shown when the view is.
    internal sealed class ViewRight(Func<bool> shown, Func<SidePanel?> panel, Panel body, string title)
    {
        string _title = title;
        public Panel Body => body;
        public string Title
        {
            get => _title;
            set { _title = value; if (shown() && panel() is { } p) p.Title = value; }
        }
    }

    ModelsShared? _modelsValue;
    ModelsShared _modelsTab => _modelsValue ??= new();

    /// The chip an old tab name stands for ("Characters", "Items"); null for any other name.
    internal static ModelChip? ChipForAlias(string name) => name switch { "Characters" => ModelChip.Characters, "Items" => ModelChip.Items, _ => null };

    /// The old tab name of the view shown on Models ("Characters" / "Items"), for the rules that still go by it.
    string ModelsSideName => _modelsTab.Shown == _itemsView ? "Items" : "Characters";

    TabPage BuildModelsCatalogTab()
    {
        var m = _modelsTab;
        var page = new TabPage("Models");
        var left = new SidePanel("Models", 304, DockStyle.Left);
        var right = m.Right = new SidePanel("Animations", 352, DockStyle.Right);
        var chars = _chars; var items = _items;
        m.Shown = chars;
        m.CharRight = new ViewRight(() => m.Shown == chars, () => m.Right, m.CharHost, "Animations");
        m.ItemRight = new ViewRight(() => m.Shown == items, () => m.Right, m.ItemHost, "Item");
        right.Body.AutoScroll = false;
        right.Body.Controls.Add(m.ItemHost);
        right.Body.Controls.Add(m.CharHost);
        BuildViewSides(chars, m.CharRight);
        BuildViewSides(items, m.ItemRight);
        items.Frame.Visible = false;

        // ---- left: search, chips, modded switch, the list, Parts
        m.Chips.Height = m.Chips.PreferredHeight;
        m.Chips.Selected = ModelChips.Parse(_cfg.ModelsChip);
        var saveSoon = Ui.Debounce(this, 2000, _cfg.Save);
        m.Chips.SelectedChanged += c => { _cfg.ModelsChip = c.ToString(); saveSoon(); FillModelsList(); };
        var searchTimer = new System.Windows.Forms.Timer { Interval = 200 };
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); FillModelsList(); };
        m.Search.TextChanged += (_, _) => { searchTimer.Stop(); searchTimer.Start(); };
        m.Search.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && m.Search.Text.Length > 0) { m.Search.Text = ""; e.SuppressKeyPress = true; } };
        m.List.Disposed += (_, _) => searchTimer.Dispose();
        m.List.SelectedChanged += async tag =>
        {
            if (m.Filling || tag is not CatalogEntry picked) return;
            await PickModel(picked);
        };
        m.List.ContextRequested += (tag, at) => { if (tag is CatalogEntry entry) ExportMenu(entry).Show(m.List, at); };
        _onCatalogChanged.Add(() => _ = LoadCharacterRegions(chars));
        m.ShowMods.CheckedChanged += async (_, _) =>
        {
            FillModelsList();
            if (m.Shown is { Selected: not null } v) await ReloadShown(v);
        };
        // the working mod counts as installed in the preview: another one picked shows its models (once the page is seen)
        WorkingModChanged += async _ =>
        {
            if (!m.ShowMods.Checked || m.Shown is not { Selected: not null, Viewport: not null } v || IsDisposed) return;
            await ReloadShown(v);
        };
        var searchRow = new Panel { Dock = DockStyle.Top, Height = 32, Padding = new Padding(0, 0, 0, 7) };
        searchRow.Controls.Add(m.Search);
        var ltop = new Panel { Dock = DockStyle.Top, AutoSize = true };
        Stack(ltop, searchRow, m.Chips, new Panel { Height = 4 }, m.ShowMods, new Panel { Height = 2 });
        left.Body.Controls.Add(m.List);
        left.Body.Controls.Add(ltop);
        left.Body.AutoScroll = false;

        // Parts: a fold under the list ("▸ Parts (12/16)"), shut until opened
        string partsCount = "";
        void PartsText() => m.PartsFold.Text = (m.Parts?.Visible == true ? "▾ Parts" : "▸ Parts") + (partsCount.Length > 0 ? $" ({partsCount})" : "");
        var parts = m.Parts = new Panel { Dock = DockStyle.Bottom, Height = 196, Visible = false };
        parts.Controls.Add(PreviewPartsPanel(() => m.Shown?.Viewport, fillBox: true, onCount: n => { partsCount = n; PartsText(); }));
        m.PartsFold.FlatAppearance.BorderSize = 0;
        m.PartsFold.AccessibleName = "Parts";
        m.PartsFold.Click += (_, _) => { parts.Visible = !parts.Visible; PartsText(); };
        left.Body.Controls.Add(parts);
        left.Body.Controls.Add(m.PartsFold);
        left.Body.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 6 });
        m.List.BringToFront();   // docks last: fills what the rest leave

        // ---- under the preview's title: Open in Audio (characters), Export ▾
        m.OpenAudio.FlatAppearance.BorderSize = 0;
        m.OpenAudio.Tag = "link";
        Ui.Tip(m.OpenAudio, "Change this character's sounds and voice in the Audio tab");
        m.OpenAudio.Click += (_, _) => OpenInAudio(m.Shown?.Selected);
        Ui.Tip(m.Export, "Export to Blender, or copy the model's game path");
        m.Export.Click += (_, _) => { if (m.Shown?.Selected is { } e) ExportMenu(e).Show(m.Export, new Point(0, m.Export.Height)); };
        m.Under.Controls.Add(m.OpenAudio);
        m.Under.Controls.Add(m.Export);
        m.Under.Visible = false;   // until a model is picked
        // centred under the title
        m.Under.Layout += (_, _) =>
        {
            int w = m.Under.Controls.Cast<Control>().Where(c => c.Visible).Sum(c => c.Width + c.Margin.Horizontal);
            int pad = Math.Max(0, (m.Under.Width - w) / 2);
            if (m.Under.Padding.Left != pad) m.Under.Padding = new Padding(pad, 0, 0, 4);
        };
        m.Under.AutoSize = false;
        m.Under.Height = 34;
        chars.Frame.Controls.Add(m.Under);
        chars.Frame.Controls.SetChildIndex(m.Under, 0);   // docked after the player bar: right above it

        page.Controls.Add(chars.Frame);
        page.Controls.Add(items.Frame);
        page.Controls.Add(right);
        page.Controls.Add(left);
        SidePanel.Yield(page, left, right, 380);
        _onCatalogChanged.Add(FillModelsList);
        return page;
    }

    /// Export ▾ and the list's right-click: Export to Blender, Copy game path (and for a character, Restore).
    ContextMenuStrip ExportMenu(CatalogEntry entry)
    {
        var path = CatalogRules.ModelPath(entry);
        bool character = !ModelChips.IsItemSide(entry);
        return Menu((ExportGlbText, path != null && _studio.Vanilla != null ? async () => await ExportShown(entry) : null),
            ("Copy game path", path != null ? () => Clipboard.SetText(path) : null),
            (RestoreModelMenuText, character ? () => _ = RestoreModelForEntry(_chars, entry) : null));
    }

    /// The Audio tab, its search set to the character (no sound editing on Models).
    void OpenInAudio(CatalogEntry? e)
    {
        ShowTab("Audio");
        if (e == null || _tabAudio?.Panel is not { } p) return;
        var (name, _) = CharacterNames.FromDisplay(e.DisplayName);
        p.Search.Text = name.Length > 0 ? name : e.DisplayName;
    }

    /// The view an entry is shown in: an item's (items, weapons, equipment) or a character's.
    CatalogView ViewFor(CatalogEntry e) => ModelChips.IsItemSide(e) ? _items : _chars;

    /// A model picked in the list (or by a lesson): its view comes forward and shows it.
    internal async Task PickModel(CatalogEntry e)
    {
        var v = ViewFor(e);
        ShowView(v);
        if (!ReferenceEquals(_modelsTab.List.SelectedTag, e))
        {
            _modelsTab.Filling = true;
            try { _modelsTab.List.SelectedTag = e; } finally { _modelsTab.Filling = false; }
        }
        await SelectCatalogEntry(v, e);
        _modelsTab.Under.Visible = true;
    }

    /// Brings a view forward: its preview, its right-panel pages and title, the Open in Audio link (characters only).
    void ShowView(CatalogView v)
    {
        var m = _modelsTab;
        if (m.Right == null) return;
        bool items = v == _itemsView;
        m.OpenAudio.Visible = !items;
        if (m.Shown == v) return;
        m.Shown = v;
        var page = v.Frame.Parent;
        page?.SuspendLayout();
        if (m.Under.Parent != v.Frame) { v.Frame.Controls.Add(m.Under); v.Frame.Controls.SetChildIndex(m.Under, 0); }
        v.Frame.Visible = true;
        (items ? _charsView : _itemsView)!.Frame.Visible = false;
        m.ItemHost.Visible = items;
        m.CharHost.Visible = !items;
        m.Right.Title = (items ? m.ItemRight : m.CharRight)!.Title;
        page?.ResumeLayout(true);
        if (v.Viewport is { } vp) FillPreviewParts(vp, v.Player.Model);
        NavRecord();
        NavPlaceChanged();
    }

    /// ShowTab with an old name: the chip it stands for, and that view forward.
    void ShowModelsAlias(ModelChip chip)
    {
        if (_modelsTab.Right == null) return;
        _modelsTab.Chips.Selected = chip;
        ShowView(chip == ModelChip.Items || chip == ModelChip.Equipment ? _items : _chars);
    }

    /// Models' right panel at the sub-tab named: "Item" is the item's, "Animations" / "Equipment" the character's,
    /// "Swap model" the one shown.
    bool ShowModelsSub(string sub)
    {
        if (_modelsTab.Right == null) return false;
        if (Array.IndexOf(ModelChips.ItemTabs, sub) >= 0 && (sub != "Swap model" || _modelsTab.Shown == _itemsView)) { ShowView(_items); return ShowItemsSub(sub); }
        if (Array.IndexOf(ModelChips.CharacterTabs, sub) < 0) return false;
        ShowView(_chars);
        return ShowCharactersSub(sub);
    }

    /// The list on the chip: an entry shown somewhere else (a lesson's, a command's) moves the chip to All first.
    void RevealInModels(CatalogEntry e)
    {
        if (!ModelChips.Shows(_modelsTab.Chips.Selected, e)) _modelsTab.Chips.Selected = ModelChip.All;
    }

    /// Fills the Models list from the search box and the chip. A search looks through every kind; each chip counts
    /// what it found (dim at none). Under All a gold line names each kind above its headings; found rows say their
    /// kind on the right. The picked entry stays picked when it is still listed.
    void FillModelsList()
    {
        if (_catalog == null) return;
        var m = _modelsTab;
        var chip = m.Chips.Selected;
        string search = m.Search.Text.Trim();
        var found = (search.Length > 0 ? _catalog.Search(search) : _catalog.Entries.OrderBy(e => e.DisplayName))
            .Where(e => e.Error == null && e.ModelPaths.Count > 0).ToList();
        m.Chips.SetCounts(search.Length > 0 ? ModelChips.Counts(found) : null);
        var shown = found.Where(e => ModelChips.Shows(chip, e)).ToList();
        if (_charsView != null) _charsView.Shown = shown.Where(e => !ModelChips.IsItemSide(e)).ToList();
        if (_itemsView != null) _itemsView.Shown = shown.Where(e => ModelChips.IsItemSide(e)).ToList();
        bool mods = m.ShowMods.Checked;
        var winners = Winners.Snapshot();
        _listVersion = winners.Version;
        var replaced = ReplacedModels(winners);
        var modded = new List<(ModelChip Kind, TreeEntry Row)>();
        var sections = new Dictionary<string, ModelChip>(StringComparer.Ordinal);
        var entries = new List<TreeEntry>(shown.Count);
        foreach (var e in shown)
        {
            var kind = ModelChips.ChipOf(e);
            string? changedBy = e.ModelPaths.Select(p => (replaced.GetValueOrDefault(p) ?? winners.Winner(p)?.Mod)?.Name).FirstOrDefault(n => n != null), mod = mods ? changedBy : null;
            if (changedBy != null) modded.Add((kind, new TreeEntry(ModdedHeading, e.DisplayName, "", e, "", Gold: true, Tip: $"{e.Id}\nChanged by {changedBy}")));
            var (name, variant) = CharacterNames.FromDisplay(e.DisplayName);
            if (name.Length == 0) name = e.DisplayName;
            string heading = ModelsHeading(e, kind);
            // a horse's tack (mane, reins, saddle) lists under its horse, as one of its variants
            if (CatalogRules.IsHorseTack(e) && CatalogRules.HorseOf(_catalog.Entries, e) is { } horse && !ReferenceEquals(horse, e) && !CatalogRules.IsHorseTack(horse))
            {
                var hn = CharacterNames.FromDisplay(horse.DisplayName).Name;
                variant = e.DisplayName;
                name = hn.Length > 0 ? hn : horse.DisplayName;
            }
            sections.TryAdd(heading, kind);
            string right = search.Length > 0 ? ModelChips.Label(kind) : mod != null ? "modded" : "";
            string tip = e.Id + (mod != null ? $"\nShown as {mod} changes it" : "") + (kind <= ModelChip.Enemies ? $"\n{CatalogRules.KindLabel(e, true, false)}" : "");
            entries.Add(new TreeEntry(heading, name, variant, e, right, Gold: mod != null, Tip: tip, Search: e.Id + " " + e.DisplayName));
        }
        // on top: what the mods that are on change (characters first), then what was worked on last. A search shows only what
        // it found
        if (search.Length == 0) entries.InsertRange(0, [.. modded.OrderBy(x => ModelChips.Rank(x.Kind)).ThenBy(x => x.Row.Name, CharacterTree.NaturalOrder.Instance).Select(x => x.Row), .. RecentRows(shown)]);
        m.List.KeptOrder = [ModdedHeading, RecentHeading];
        m.List.OpenAll = search.Length > 0;   // what a search found shows opened
        m.List.SectionOf = chip == ModelChip.All ? h => sections.TryGetValue(h, out var k) ? ModelChips.Label(k) : null : null;
        m.Filling = true;
        try
        {
            m.List.SetEntries(entries, h => h == ModdedHeading ? -2 : h == RecentHeading ? -1 : (sections.TryGetValue(h, out var k) ? ModelChips.Rank(k) * 1000 : 0) + HeadingOrder(h));
            var sel = m.Shown?.Selected;
            m.List.SelectedTag = sel != null && shown.Contains(sel) ? sel : null;
        }
        finally { m.Filling = false; }
    }

    (int Version, Dictionary<string, ModTarget> Of) _replacedModels = (-1, []);

    /// The characters shown with a model of another name (an import onto Link, a swap), read once per change to the mods.
    Dictionary<string, ModTarget> ReplacedModels(LoadOrderFiles.View winners)
    {
        if (_replacedModels.Version != winners.Version)
            _replacedModels = (winners.Version, RecentModels.Replaced(winners.Under("Model/").Where(kv => kv.Key.Contains(".bfres", StringComparison.OrdinalIgnoreCase)).Select(kv => (kv.Key, kv.Value.Mod))));
        return _replacedModels.Of;
    }

    internal const string ModdedHeading = "Currently modded", RecentHeading = "Recently edited";
    const int RecentShown = 8;

    /// The models among <paramref name="shown"/> edited last in the user's own mods, newest first, with when and where.
    List<TreeEntry> RecentRows(IReadOnlyList<CatalogEntry> shown)
    {
        var rows = new List<TreeEntry>();
        List<LibraryMod> mods;
        try { mods = [.. _studio.Library.Mods]; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return rows; }
        var byPath = new Dictionary<string, CatalogEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in shown) foreach (var p in e.ModelPaths) byPath.TryAdd(p, e);
        var had = new HashSet<CatalogEntry>();
        foreach (var edit in RecentModels.Of(mods))
        {
            if (!byPath.TryGetValue(edit.RomfsPath, out var e) || !had.Add(e)) continue;
            string ago = RecentModels.Ago(edit.At, DateTime.Now);
            rows.Add(new TreeEntry(RecentHeading, e.DisplayName, "", e, "", Gold: true, Tip: $"{e.Id}\nEdited {ago} in {edit.Mod}"));
            if (rows.Count == RecentShown) break;
        }
        return rows;
    }

    /// A row's heading: people by where the game places them (Link first); creatures as horses or animals; enemies,
    /// mini-bosses, bosses; items and equipment by their kind ("Weapon · Sword").
    string ModelsHeading(CatalogEntry e, ModelChip kind) => kind switch
    {
        ModelChip.Characters => RegionOrType(e) switch { "Creatures" or "Enemies" or "Mini-bosses" or "Bosses" => "Other people", var h => h },
        ModelChip.Creatures => e.Category.StartsWith("Horse", StringComparison.Ordinal) || CatalogRules.IsHorseTack(e) ? "Horses" : "Animals",
        ModelChip.Enemies => e.Category.StartsWith("Boss", StringComparison.Ordinal) ? "Bosses" : e.Category.StartsWith("MiniBoss", StringComparison.Ordinal) ? "Mini-bosses" : "Enemies",
        _ => CatalogRules.GroupOf(e, false, true),
    };
}
