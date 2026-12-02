using OotModStudio.Catalog;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using ClipInfo = OotModStudio.Catalog.ClipInfo;

namespace OotModStudio.Gui;

/// Animation sets as the mods change them: a mod's copy of a set (one an imported clip was added to) is read
/// instead of the game's, and the clips the game's copy doesn't have are the imported ones (marked ＋ in the lists).
/// Which copy counts is the load order's answer (<see cref="LoadOrderFiles"/>), the Workshop mod's copy first.
/// One instance serves every clip list; its members are for the UI thread except <see cref="Read"/>.
public sealed class ModSets
{
    readonly LoadOrderFiles _files;
    readonly Func<string, byte[]?> _readGame;
    readonly Func<byte[], string, byte[]> _unpack;
    readonly Action<string> _log;
    readonly Action<Action> _ui;
    /// Clip lists of mods' sets, by the file's stamp (read in the background, once per version of the file).
    readonly Dictionary<string, List<ClipInfo>> _lists = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _imported = new(StringComparer.Ordinal);
    readonly Dictionary<string, (string Stamp, long At)> _stamps = new(StringComparer.OrdinalIgnoreCase);
    /// Game clips a mod's set replaces (Swap animation…), by set path + "/" + clip.
    readonly Dictionary<string, ReplacedClip> _replaced = new(StringComparer.Ordinal);

    /// A game clip a mod's copy of its set replaces: the mod, and what it plays now when the mod's record says.
    public sealed record ReplacedClip(string Mod, string? Plays)
    {
        /// The mark's tooltip.
        public string Tip => Plays != null ? $"Now plays {Plays} · replaced in “{Mod}”" : $"Replaced in “{Mod}” (not the game's animation)";
    }

    /// Finds the game clips a mod's copy of a set replaces (set romfs path, the mod's file and name -> clip -> what
    /// it plays now). Called off the UI thread when a mod's set is read for a list.
    public Func<string, LoadOrderFiles.Hit, IReadOnlyDictionary<string, string?>>? FindReplaced { get; set; }

    public ModSets(LoadOrderFiles files, Func<string, byte[]?> readGame, Func<byte[], string, byte[]> unpack, Action<string> log, Action<Action> ui)
    {
        _files = files; _readGame = readGame; _unpack = unpack; _log = log; _ui = ui;
    }

    /// A mod's set finished reading (or was cleared): lists showing it fill again.
    public event Action? Changed;

    /// The copy of a set a swap makes its character play in place of the game's set (Import.Anim.PlayedSets):
    /// the winning file of that copy, or null when no swap in the load order redirects the set (or it isn't known
    /// yet; <see cref="Changed"/> follows once it is). Any thread.
    public Func<AnimArchive, LoadOrderFiles.Hit?>? PlayedCopy { get; set; }

    /// The mod copy of a set the game would load: a swap's copy played in its place (<see cref="PlayedCopy"/>), else
    /// the winning copy at the set's own path (the Workshop mod's first); null when no mod has one.
    public LoadOrderFiles.Hit? FileOf(AnimArchive set) => PlayedCopy?.Invoke(set) ?? _files.Winner(set.Path, workshopFirst: true);

    /// Identifies the bytes <see cref="Read"/> returns for the set: a cache key.
    public string KeyOf(AnimArchive set, bool useMods) => useMods && FileOf(set) is { } hit ? Stamp(hit.File) : set.Path;

    // a file's time and size, asked from the disk at most once a second per file: a list fill asks for every set
    string Stamp(string file)
    {
        long now = Environment.TickCount64;
        lock (_stamps)
        {
            if (_stamps.TryGetValue(file, out var s) && now - s.At < 1000) return s.Stamp;
            string stamp = LoadOrderFiles.StampOf(file);
            _stamps[file] = (stamp, now);
            return stamp;
        }
    }

    /// Reads a set: the mod's copy with <paramref name="useMods"/> when there is one, else the game's. Any thread.
    public AnimationArchive Read(AnimArchive set, bool useMods)
    {
        var hit = useMods ? FileOf(set) : null;
        var raw = hit != null ? File.ReadAllBytes(hit.File) : _readGame(set.Path) ?? throw new FileNotFoundException($"{set.Path} isn't in the game dump.");
        return AnimationArchive.Load(_unpack(raw, set.Path), set.Name);
    }

    /// The clips of a set for a list: the mod copy's when there is one (read in the background the first time:
    /// <see cref="Changed"/> follows once they're in), else the catalog's.
    public IEnumerable<ClipRef> ClipsOf(AnimArchive set, bool useMods)
    {
        if (useMods && FileOf(set) is { } mod)
        {
            string key = Stamp(mod.File);
            if (_lists.TryGetValue(key, out var list)) return list.Select(c => new ClipRef(set, c));
            if (_loading.Add(key))
                _ = Task.Run(() =>
                {
                    try
                    {
                        var arc = AnimationArchive.Load(_unpack(File.ReadAllBytes(mod.File), set.Path), set.Name);
                        IReadOnlyDictionary<string, string?>? replaced = null;
                        try { replaced = FindReplaced?.Invoke(set.Path, mod); }
                        catch (Exception e) { string why = e.Message; _ui(() => _log($"Couldn't tell which of {mod.Mod.Name}'s {set.Name} animations are replaced: {why}")); }
                        _ui(() => { Remember(set, key, arc); if (replaced != null) SetReplaced(set, mod.Mod.Name, replaced); Changed?.Invoke(); });
                    }
                    catch (Exception e) { _ui(() => _log($"Couldn't read {mod.Mod.Name}'s {set.Name}: {e.Message}")); }   // once per version of the file
                });
        }
        return set.Clips.Select(c => new ClipRef(set, c));
    }

    /// Records a mod's set that was just written (from the archive the import loaded back), so the lists show
    /// it at once.
    public void RememberFile(AnimArchive set, string file, AnimationArchive arc)
    {
        lock (_stamps) _stamps.Remove(file);
        Remember(set, Stamp(file), arc);
    }

    void Remember(AnimArchive set, string stamp, AnimationArchive arc)
    {
        var known = set.Clips.ToDictionary(c => c.Name, StringComparer.Ordinal);
        // the game's clips keep their catalog info; new ones (imported) get theirs from the file, and so does a game
        // clip the mod replaced with a motion of another length (Swap animation…): the list says the frames it plays
        var clips = arc.Skeletal.Select(s => known.TryGetValue(s.Name, out var k)
            ? (k.Frames == s.FrameCount && k.Loop == s.Loop ? k : new ClipInfo { Name = s.Name, Frames = s.FrameCount, Loop = s.Loop, Baked = k.Baked, BoneSet = k.BoneSet })
            : new ClipInfo { Name = s.Name, Frames = s.FrameCount, Loop = s.Loop, BoneSet = -1 }).ToList();
        _lists[stamp] = clips;
        _imported.UnionWith(clips.Where(c => !known.ContainsKey(c.Name)).Select(c => set.Path + "/" + c.Name));
    }

    /// Clips a mod added to a set (not in the game's copy).
    public bool IsImported(ClipRef r) => _imported.Contains(r.Archive.Path + "/" + r.Clip.Name);

    /// The game clip a mod's set replaces with another motion (marked ⇄ in the lists); null: the game's own.
    public ReplacedClip? ReplacedBy(ClipRef r) => _replaced.GetValueOrDefault(r.Archive.Path + "/" + r.Clip.Name);

    /// The replaced clips of a mod's set, all at once (after it was read or written).
    public void SetReplaced(AnimArchive set, string mod, IReadOnlyDictionary<string, string?> clips)
    {
        foreach (var k in _replaced.Keys.Where(k => k.StartsWith(set.Path + "/", StringComparison.Ordinal)).ToList()) _replaced.Remove(k);
        foreach (var (clip, plays) in clips) _replaced[set.Path + "/" + clip] = new ReplacedClip(mod, plays);
    }

    /// One clip was replaced (<paramref name="plays"/>: what it plays now) or put back to the game's (mod null).
    public void MarkReplaced(AnimArchive set, string clip, string? mod, string? plays = null)
    {
        if (mod == null) _replaced.Remove(set.Path + "/" + clip);
        else _replaced[set.Path + "/" + clip] = new ReplacedClip(mod, plays);
    }

    /// A mod's file was written outside the lists (the import window): it is read again, and the lists fill again.
    public void FileChanged(string file)
    {
        lock (_stamps) _stamps.Remove(file);
        Changed?.Invoke();
    }

    /// A mod's copy of a set was removed: its imported clips are gone.
    public void Forget(string setRomfsPath)
    {
        _imported.RemoveWhere(k => k.StartsWith(setRomfsPath + "/", StringComparison.Ordinal));
        foreach (var k in _replaced.Keys.Where(k => k.StartsWith(setRomfsPath + "/", StringComparison.Ordinal)).ToList()) _replaced.Remove(k);
        lock (_stamps) _stamps.Clear();
    }

    public void RaiseChanged() => Changed?.Invoke();
}

/// The list of a character's clips, shared by the Characters, Items and Models tabs: search, the two tabs
/// (the game's clips / ones mods added), hiding clips that stretch the model, and the background check that finds
/// those. The tab tells it whose clips to list (<see cref="Show"/>) and plays what is picked (<see cref="Picked"/>).
public sealed class ClipList
{
    public sealed record Services(Func<GameCatalog?> Catalog, ClipHealthStore Health, ModSets Sets, Action<string> Log, Action<Action> Ui);

    const int FoldedRows = 5, OpenRows = 15;
    /// The mark of a game clip a mod replaced with another motion (as ＋ marks an imported one).
    public const string ReplacedMark = "⇄";

    readonly Services _s;
    readonly SubTabs _tabs = new("Base animations", "Imported animations");
    readonly FoldingList? _fold;   // the gold-framed design's folding header (the Studio design shows two columns)
    readonly System.Windows.Forms.Timer _searchTimer = new() { Interval = 200 };
    readonly HashSet<string> _scanFailed = new(StringComparer.Ordinal);
    List<ClipRef> _rows = [];
    List<ClipRef> _rowsImp = [];          // the Studio design's second column: the imported clips
    ListView? _picked;                     // the column the selection is in (Studio design)
    readonly Label _nativeHead = new() { Dock = DockStyle.Top, AutoSize = false, UseMnemonic = false, Tag = "gold" };
    readonly Label _importHead = new() { Dock = DockStyle.Top, AutoSize = false, UseMnemonic = false, Tag = "gold" };
    PreviewModel? _playedOn, _madeFor;
    ClipPlayback _playback = ClipPlayback.Own;
    bool _useMods, _quiet;
    int _base, _imported, _bad;
    CancellationTokenSource? _scanCts; string _scanKey = "";

    /// <param name="fillWhenOpen">Unfolded, the list takes the rest of its panel; else 15 rows.</param>
    /// <param name="setPicker">Show a picker to list one animation set only (the Models tab).</param>
    public ClipList(Services services, bool fillWhenOpen, bool setPicker = false)
    {
        _s = services;
        bool split = Theme.StudioLook;
        if (split)
        {
            // the Studio design: the game's clips and the imported ones side by side, in a smaller type, each
            // column with its own header and count; a clip picked in one column clears the other
            foreach (var lv in new[] { List, ImportedList })
            {
                lv.Font = Theme.UiFont(8.5f);
                lv.Columns.Add("Animation", 150); lv.Columns.Add("Frames", 52);
                ListColumns.Fill(lv);
            }
            List.RetrieveVirtualItem += (_, e) => e.Item = RowItem(e.ItemIndex, _rows);
            ImportedList.RetrieveVirtualItem += (_, e) => e.Item = RowItem(e.ItemIndex, _rowsImp);
            void PickedIn(ListView lv, ListView other)
            {
                if (_quiet || lv.SelectedIndices.Count == 0) return;
                _picked = lv;
                _quiet = true;
                try { other.SelectedIndices.Clear(); } finally { _quiet = false; }
                if (Selected is { } r) Picked?.Invoke(r);
            }
            List.SelectedIndexChanged += (_, _) => { PickedIn(List, ImportedList); SelectionChanged?.Invoke(); };
            ImportedList.SelectedIndexChanged += (_, _) => { PickedIn(ImportedList, List); SelectionChanged?.Invoke(); };
        }
        else
        {
            List.Columns.Add("Animation", 220); List.Columns.Add("Frames", 60); List.Columns.Add("Set", 110);
            ListColumns.Fill(List);
            List.RetrieveVirtualItem += (_, e) => e.Item = RowItem(e.ItemIndex, _rows);
            List.SelectedIndexChanged += (_, _) => { if (!_quiet && Selected is { } r) Picked?.Invoke(r); SelectionChanged?.Invoke(); };
        }
        // rows say the game's names (and what a replaced clip plays now) in a tooltip; a right-click picks the row
        // and asks the tab for its menu
        foreach (var lv in new[] { List, ImportedList })
        {
            var list = lv;
            list.ShowItemToolTips = true;
            list.MouseUp += (_, e) =>
            {
                if (e.Button != MouseButtons.Right || list.GetItemAt(e.X, e.Y) is not { } item) return;
                var rows = list == ImportedList ? _rowsImp : _rows;
                if (item.Index < 0 || item.Index >= rows.Count) return;
                if (!list.SelectedIndices.Contains(item.Index)) { list.SelectedIndices.Clear(); list.SelectedIndices.Add(item.Index); }
                ContextRequested?.Invoke(rows[item.Index], list, e.Location);
            };
        }
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); Refill(); };
        Search.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
        HideStretched.CheckedChanged += (_, _) => Refill();
        if (setPicker)
        {
            SetPick = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
            SetPick.SelectedIndexChanged += (_, _) => { if (!_quiet) Refill(); };
        }

        if (split)
        {
            // two columns: "Native (n)" over the game's clips, "Imported (n)" over the ones mods added
            var grid = new TableLayoutPanel { Dock = fillWhenOpen ? DockStyle.Fill : DockStyle.Top, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            if (!fillWhenOpen) grid.Height = 26 + OpenRows * 22;
            foreach (var (lv, head, col) in new[] { (List, _nativeHead, 0), (ImportedList, _importHead, 1) })
            {
                var cell = new Panel { Dock = DockStyle.Fill, Margin = new Padding(col == 0 ? 0 : 2, 0, col == 0 ? 2 : 0, 0) };
                head.Height = Shell2.Metrics.Lines(head, 1.5);
                head.TextAlign = ContentAlignment.MiddleLeft;
                cell.Controls.Add(lv);
                cell.Controls.Add(head);
                grid.Controls.Add(cell, col, 0);
            }
            Box = grid;
            UpdateHeads();
        }
        else
        {
        // the box: two tabs on top (the game's clips / imported ones), then a header that folds the list to 5 rows
        var box = new Panel { Dock = DockStyle.Top };
        var inner = new TabBox { Dock = DockStyle.Fill };
        _fold = new FoldingList(List, open: false) { Dock = DockStyle.Fill, SizesItself = false };
        _fold.Header.Padding = new Padding(4, 5, 0, 0);
        _fold.Caption = open => $"{_rows.Count:N0} animation{(_rows.Count == 1 ? "" : "s")}  — click to {(open ? "show 5" : "show more")}";
        _fold.BodyHeight = open => 26 + (open ? OpenRows : FoldedRows) * RowHeight() + 4;   // the column header, the rows
        _fold.Relaid += () =>
        {
            _tabs.SetText(0, $"Base animations ({_base:N0})");
            _tabs.SetText(1, $"Imported animations ({_imported:N0})");
            if (_fold.Open && fillWhenOpen) box.Dock = DockStyle.Fill;
            else { box.Dock = DockStyle.Top; box.Height = _tabs.Height + _fold.ContentHeight + 1; }
        };
        _tabs.SelectedChanged += i => { Tab = i; List.SelectedIndices.Clear(); Refill(); };
        inner.Controls.Add(_fold);
        box.Controls.Add(inner);
        box.Controls.Add(_tabs);
        Box = box;
        _fold.Relayout();
        }

        Action changed = () => { if (Character != null) Refill(); };
        Action repaint = List.Invalidate;   // rows take their colours from the theme when they are drawn
        _s.Sets.Changed += changed;
        Theme.Changed += repaint;
        List.Disposed += (_, _) => { _s.Sets.Changed -= changed; Theme.Changed -= repaint; _searchTimer.Dispose(); _scanCts?.Cancel(); };
    }

    // ------------------------------------------------------------------ what the tab places

    public TextBox Search { get; } = new() { Dock = DockStyle.Top, PlaceholderText = "Search animations (e.g. Wait, Walk, Attack, Ocarina)" };
    public ToggleField HideStretched { get; } = new("Hide animations that stretch this model", true);
    public Label HealthNote { get; } = new() { Dock = DockStyle.Top, Height = 20, Tag = "muted", AutoEllipsis = true };
    public ListView List { get; } = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable, VirtualMode = true };
    /// The Studio design's second column: the clips mods added.
    public ListView ImportedList { get; } = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable, VirtualMode = true };

    /// The tabs, the folding header and the list (Studio design: the two columns).
    public Control Box { get; }

    void UpdateHeads()
    {
        _nativeHead.Text = $"Native ({_base:N0})";
        _importHead.Text = $"Imported ({_imported:N0})";
    }
    /// The "one animation set only" picker; null on the tabs that don't offer it (Characters, Items).
    public ComboBox? SetPick { get; }

    // ------------------------------------------------------------------ state

    public CatalogEntry? Character { get; private set; }
    public IReadOnlyList<ClipRef> Rows => _rows;
    public int RowCount => _rows.Count;
    /// 0 = the game's clips, 1 = ones mods added.
    public int Tab { get; private set; }
    /// The set picked in <see cref="SetPick"/>; null when every set is listed (always, without a picker).
    public AnimArchive? PickedSet => (SetPick?.SelectedItem as SetItem)?.Set;
    public ClipRef? Selected =>
        _picked == ImportedList && ImportedList.SelectedIndices.Count > 0 && ImportedList.SelectedIndices[0] < _rowsImp.Count ? _rowsImp[ImportedList.SelectedIndices[0]]
        : List.SelectedIndices.Count > 0 && List.SelectedIndices[0] < _rows.Count ? _rows[List.SelectedIndices[0]] : null;
    /// The background check of the current character, while it runs (tests and the screenshot probe).
    public bool Scanning => _scanCts is { IsCancellationRequested: false } && _scanRunning;
    bool _scanRunning;

    /// A row was picked (by the user or <see cref="Select"/>).
    public event Action<ClipRef>? Picked;
    /// The highlighted row changed (to another row or to none), or the list was filled again.
    public event Action? SelectionChanged;
    /// A row was right-clicked (it is highlighted first): the row, the list it is in and where.
    public event Action<ClipRef, Control, Point>? ContextRequested;

    /// The highlighted clip when it is one of the game's (the Base animations list), else null.
    public ClipRef? SelectedBase => Selected is { } r && !_s.Sets.IsImported(r) ? r : null;
    /// What a mod replaces the clip with, as the list marks it (⇄); null for the game's own, and with mods not shown.
    public ModSets.ReplacedClip? ReplacedBy(ClipRef r) => _useMods ? _s.Sets.ReplacedBy(r) : null;

    sealed record SetItem(AnimArchive Set) { public override string ToString() => $"{CatalogRules.ShortArchive(Set.Name)}  ({Set.Clips.Count})"; }

    // ------------------------------------------------------------------ operations

    /// Lists a character's clips. <paramref name="playedOn"/> is the model they play on (stretch is judged on
    /// it), <paramref name="madeFor"/> the character's own model when that is another one; <paramref name="playback"/>
    /// how the game plays them there (by default worked out from the two models, as the clip player does).
    public void Show(CatalogEntry? who, PreviewModel? playedOn, PreviewModel? madeFor, bool useMods, ClipPlayback? playback = null)
    {
        Character = who; _playedOn = playedOn; _madeFor = madeFor ?? playedOn; _useMods = useMods;
        _playback = playback ?? ClipPlayback.For(playedOn, _madeFor, ClipPlayback.IsPlayer(who));
        if (SetPick != null)
        {
            _quiet = true;
            try
            {
                SetPick.Items.Clear();
                if (who != null && _s.Catalog() is { } catalog)
                {
                    var sets = catalog.ArchivesFor(who).Where(a => a.Clips.Count > 0).ToList();
                    SetPick.Items.Add($"All animation sets ({sets.Sum(a => a.Clips.Count):N0} clips)");
                    foreach (var a in sets) SetPick.Items.Add(new SetItem(a));
                    SetPick.SelectedIndex = 0;
                }
            }
            finally { _quiet = false; }
        }
        Refill();
    }

    /// The model the clips play on changed (Play on another character): stretch is judged again.
    public void PlayOn(PreviewModel? playedOn, PreviewModel? madeFor, ClipPlayback? playback = null)
    {
        _playedOn = playedOn; _madeFor = madeFor ?? playedOn;
        _playback = playback ?? ClipPlayback.For(playedOn, _madeFor, ClipPlayback.IsPlayer(Character));
        Refill();
    }

    /// Fills the list from the search box, the tab and the switches, and starts the stretch check when this
    /// character hasn't been checked on this model.
    public void Refill()
    {
        if (Character == null || _s.Catalog() == null)
        {
            _rows = []; _rowsImp = []; _base = _imported = _bad = 0;
            List.VirtualListSize = 0; ImportedList.VirtualListSize = 0;
            List.Invalidate(); ImportedList.Invalidate();
            _fold?.Relayout(); UpdateHeads();
            HealthNote.Text = "";
            SelectionChanged?.Invoke();
            return;
        }
        _rows = Compose(null);
        List.VirtualListSize = _rows.Count;
        ImportedList.VirtualListSize = _rowsImp.Count;
        List.Invalidate(); ImportedList.Invalidate();
        _fold?.Relayout();   // the header's and the tabs' counts
        UpdateHeads();
        StartScan();
        ShowHealthNote();
        SelectionChanged?.Invoke();
    }

    /// Selects a row, which plays it. False when the clip isn't listed.
    public bool Select(Func<ClipRef, bool> which)
    {
        int at = _rows.FindIndex(r => which(r));
        if (at < 0)
        {
            // the Studio design: an imported clip is in the second column
            int imp = _rowsImp.FindIndex(r => which(r));
            if (imp < 0) return false;
            ImportedList.SelectedIndices.Clear(); ImportedList.SelectedIndices.Add(imp); ImportedList.EnsureVisible(imp);
            return true;
        }
        List.SelectedIndices.Clear(); List.SelectedIndices.Add(at); List.EnsureVisible(at);
        return true;
    }

    public bool SelectFirst() => _rows.Count > 0 && Select(r => r == _rows[0]);

    /// A clip's stretch was measured by playing it.
    public void Measured(ClipRef r, float stretch)
    {
        if (ModelKey() is { } mk) _s.Health.Set(mk, r.Archive.Path, r.Clip.Name, stretch);
    }

    /// Stretch of a clip on the model it plays on; -1 while not checked.
    public float StretchOf(ClipRef r) => ModelKey() is { } mk ? _s.Health.Get(mk, r.Archive.Path, r.Clip.Name) : -1;

    // stretch measured by the game's retarget (a swap, another body) is kept apart from stretch measured as stored
    string? ModelKey() => _playedOn == null ? null
        : ClipHealthStore.ModelKey(_playedOn.Name, ReferenceEquals(_playedOn, _madeFor) ? null : _madeFor?.Name) + (_playback.HealthTag is { } tag ? "~" + tag : "");

    // ------------------------------------------------------------------ rows

    /// The one place rows are worked out: every clip of the listed sets, filtered and sorted, then split by tab.
    List<ClipRef> Compose(ClipRef? keep)
    {
        var catalog = _s.Catalog()!;
        var sets = PickedSet is { } one ? [one] : catalog.ArchivesFor(Character!).ToList();
        var all = sets.SelectMany(a => _s.Sets.ClipsOf(a, _useMods)).ToList();
        var bad = new HashSet<ClipRef>();
        if (ModelKey() is { } mk)
            foreach (var r in all) if (_s.Health.Get(mk, r.Archive.Path, r.Clip.Name) > ClipHealth.Threshold) bad.Add(r);
        _bad = bad.Count;
        var rows = CatalogRules.ClipRows(all, Search.Text, _s.Sets.IsImported, HideStretched.Checked && bad.Count > 0 ? bad.Contains : null, keep);
        if (Theme.StudioLook && _fold == null)
        {
            // both columns at once: the game's clips here, the imported ones beside them
            (_rowsImp, _, _) = CatalogRules.OnTab(rows, 1, _s.Sets.IsImported);
            (rows, _base, _imported) = CatalogRules.OnTab(rows, 0, _s.Sets.IsImported);
            return rows;
        }
        (rows, _base, _imported) = CatalogRules.OnTab(rows, Tab, _s.Sets.IsImported);
        return rows;
    }

    /// Filters again after new check results, without interrupting the clip that's playing.
    void Refresh()
    {
        if (Character == null || _s.Catalog() == null) return;
        var playing = Selected;
        var rows = Compose(playing);
        ImportedList.VirtualListSize = _rowsImp.Count; ImportedList.Invalidate(); UpdateHeads();
        if (rows.Count == _rows.Count) { _rows = rows; List.Invalidate(); _fold?.Relayout(); return; }
        _rows = rows;
        _quiet = true;
        try
        {
            List.SelectedIndices.Clear();
            List.VirtualListSize = rows.Count;
            if (playing != null) { int i = rows.IndexOf(playing); if (i >= 0) List.SelectedIndices.Add(i); }
        }
        finally { _quiet = false; }
        List.Invalidate();
        _fold?.Relayout();
    }

    ListViewItem RowItem(int index, List<ClipRef> rows)
    {
        if (index < 0 || index >= rows.Count) { var blank = new ListViewItem("") { BackColor = Theme.Surface }; blank.SubItems.Add(""); blank.SubItems.Add(""); return blank; }
        var c = rows[index];
        bool imported = _s.Sets.IsImported(c), stretches = StretchOf(c) > ClipHealth.Threshold;
        var replaced = imported ? null : ReplacedBy(c);   // a game clip a mod replaced: marked as the imported ones are
        var item = new ListViewItem((imported ? "＋ " : replaced != null ? ReplacedMark + " " : "") + (stretches ? "⚠ " : "") + c.Clip.Name) { BackColor = Theme.Surface, ForeColor = imported || replaced != null ? Theme.Gold : stretches ? Theme.Muted : Theme.Text };
        item.ToolTipText = (replaced != null ? replaced.Tip + "\n" : "") + $"{c.Archive.Path} · {c.Clip.Name}";
        item.SubItems.Add($"{c.Clip.Frames}{(c.Clip.Loop ? " ↻" : "")}");
        item.SubItems.Add(CatalogRules.ShortArchive(c.Archive.Name));
        return item;
    }

    // the list's real row height when it has rows, else an estimate from the font
    int RowHeight() => List.VirtualListSize > 0 && List.IsHandleCreated ? Math.Max(16, List.GetItemRect(0).Height) : Math.Max(19, List.Font.Height + 6);

    void ShowHealthNote(string? progress = null)
    {
        string a = _bad > 0 ? $"{_bad} animation(s) stretch or pull this model apart {(HideStretched.Checked ? "(hidden)" : "(marked ⚠)")}" : "";
        HealthNote.Text = a + (progress != null ? (a.Length > 0 ? " · " : "") + progress : "");
    }

    // ------------------------------------------------------------------ animations that stretch the model

    /// Checks every clip of the character against the model it plays on, in the background, one set at a time.
    /// The list is told at most a few times a second, and re-filtered only when a batch found a stretching clip.
    /// A set that couldn't be read is logged once and tried again the next time the list is filled.
    void StartScan()
    {
        if (Character == null || _playedOn == null || _s.Catalog() is not { } catalog) return;
        string mk = ModelKey()!;
        string key = $"{mk}#{Character.Id}#{_useMods}";
        if (key == _scanKey) return;
        _scanCts?.Cancel();
        _scanRunning = false;
        _scanKey = key;
        var cts = _scanCts = new CancellationTokenSource();
        var target = _playedOn; var playback = _playback; bool useMods = _useMods;
        var todo = catalog.ArchivesFor(Character).Where(a => a.Clips.Any(c => !_s.Health.Has(mk, a.Path, c.Name))).ToList();
        if (todo.Count == 0) return;
        _scanRunning = true;
        _ = Task.Run(() =>
        {
            int done = 0, failed = 0; bool newBad = false; long toldAt = 0;
            foreach (var a in todo)
            {
                if (cts.IsCancellationRequested) return;
                try
                {
                    var arc = _s.Sets.Read(a, useMods);
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var clip in arc.Skeletal)
                    {
                        if (cts.IsCancellationRequested) return;
                        var b = playback.Bind(clip, target, a);
                        float d = b.MatchScore < 0.3 ? 0 : ClipHealth.Distortion(clip, b, target);
                        _s.Health.Set(mk, a.Path, clip.Name, d);
                        seen.Add(clip.Name);
                        newBad |= d > ClipHealth.Threshold;
                    }
                    // names the catalog lists that the set has no skeletal clip for: nothing to stretch, and not asked again
                    foreach (var c in a.Clips) if (!seen.Contains(c.Name) && !_s.Health.Has(mk, a.Path, c.Name)) _s.Health.Set(mk, a.Path, c.Name, 0);
                }
                catch (Exception e)
                {
                    failed++;
                    string why = e.Message;
                    _s.Ui(() => { if (_scanFailed.Add(a.Path)) _s.Log($"Couldn't check {a.Name} for stretching: {why} (it is tried again the next time this list is filled)"); });
                }
                int dn = ++done; bool last = dn == todo.Count;
                long now = Environment.TickCount64;
                if (!last && now - toldAt < 400) continue;
                toldAt = now;
                bool refilter = newBad || last; newBad = false; int bad = failed;
                _s.Ui(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    if (refilter) Refresh(); else List.Invalidate();
                    ShowHealthNote(last ? null : $"checking animations: {dn}/{todo.Count} sets");
                    if (!last) return;
                    _scanRunning = false;
                    _ = _s.Health.SaveSoon();
                    if (bad > 0 && _scanKey == key) _scanKey = "";   // not done: the next fill checks the sets that failed again
                });
            }
        }, cts.Token);
    }
}
