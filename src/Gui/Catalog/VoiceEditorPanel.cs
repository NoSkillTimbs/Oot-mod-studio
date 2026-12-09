using System.Drawing.Drawing2D;
using System.Globalization;
using OotModStudio.Gui.Shell2;
using OotModStudio.Sound;

namespace OotModStudio.Gui;

/// One item of a voice list: a clip (<see cref="Cue"/>), the original sound (Cue null), or "Mixed" (the takes of a
/// row differ; picking it does nothing).
public sealed record VoicePick(string? Cue, string Text, bool Mixed = false)
{
    public override string ToString() => Text;
}

/// Characters › Swap model › Voices (VOICE-EDITOR-DECISIONS.md): which of the new character's clips plays for each of
/// the replaced character's actions, as Ship of Harkinian's audio editor does it. Top to bottom: the switch
/// "Give Young Link Dampé's voice" with Expand beside it; for an NPC whose voice others share, who else changes;
/// Randomize all, Reset all, Lock all, Unlock all and "Any character"; the group tabs and their own four buttons;
/// the rows (they scroll); Save choices and Save to <mod>.
/// A row: its action, the clip list (Original first), ▶ play, ↺ reset, shuffle, lock; a chevron opens its takes,
/// each with its own list and ▶. A pure view over <see cref="IVoiceEditor"/>: it calls the model, raises events for
/// what needs files (play, save, apply; MainForm.VoiceEditor.cs) and reads nothing itself. Sizes come from L and S,
/// worked out in OnLayout only.
public sealed class VoiceEditorPanel : Panel
{
    IVoiceEditor? _model;
    bool _on = true, _any, _expanded, _changedFired, _groups, _shared;
    string _summary = "";
    readonly Dictionary<string, IReadOnlyList<VoiceClipOption>> _options = new(StringComparer.Ordinal);
    readonly Dictionary<string, VoiceClipOption> _known = new(StringComparer.Ordinal);
    readonly HashSet<string> _openRows = new(StringComparer.Ordinal);
    readonly List<VoiceRowView> _rows = [];
    readonly Random _random = new();
    readonly OwnedToolTip _tips = new();
    readonly Label _tabLabel = new() { Text = "This tab:", AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Tag = "muted", TextAlign = ContentAlignment.MiddleLeft };

    static Button Make(string text, string tip, OwnedToolTip tips)
    {
        var b = new Button { Text = text, UseMnemonic = false, AutoSize = false };
        tips.SetToolTip(b, tip);
        return b;
    }

    /// On: the swap gives the target the new character's voice. Off: it leaves the voices alone (and takes out a
    /// voice swap the mod already has for the target).
    public ToggleSwitch VoiceSwitch { get; } = new() { AccessibleName = "Change the voice" };
    /// "Give Young Link Dampé's voice".
    public Label VoiceLabel { get; } = new() { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
    /// "Expand" (the section takes the tab, the list hidden) / "Show the list".
    public Button ExpandButton { get; } = new() { Text = "Expand", UseMnemonic = false };
    /// "Also changes: A, B (they share Malon's voice)": an NPC's voice bank belongs to its voice type.
    public Label SharedWarning { get; } = new() { AutoSize = false, UseMnemonic = false, Tag = "warn", Visible = false };
    public Button RandomizeAll { get; }
    public Button ResetAll { get; }
    public Button LockAll { get; }
    public Button UnlockAll { get; }
    /// The lists offer every voice clip in the game (the new character's still first).
    public CheckBox AnyCharacter { get; } = new() { Text = "Any character", UseMnemonic = false, AutoSize = false };
    /// The groups (Attacks, Damage…); hidden when the model has none.
    public VoiceGroupTabs Tabs { get; } = new();
    public Button RandomizeGroup { get; }
    public Button ResetGroup { get; }
    public Button LockGroup { get; }
    public Button UnlockGroup { get; }
    /// The rows of the tab shown; it scrolls.
    public Panel RowsArea { get; } = new() { AutoScroll = true };
    public Button SaveChoices { get; }
    public Button ApplyNow { get; }

    /// ▶: the cue to play, and whether it is the target's own sound (Original), which plays as the game has it.
    public event Action<string, bool>? PlayRequested;
    public event Action? SaveClicked;
    public event Action? ApplyClicked;
    public event Action<bool>? VoiceOnChanged;
    public event Action? ExpandedChanged;
    public event Action? SummaryChanged;

    public VoiceEditorPanel()
    {
        RandomizeAll = Make("Randomize all", "A random clip for every action (locked ones stay).", _tips);
        ResetAll = Make("Reset all", "Every action back to the automatic match.", _tips);
        LockAll = Make("Lock all", "Randomize leaves every action alone.", _tips);
        UnlockAll = Make("Unlock all", "Randomize may change every action again.", _tips);
        RandomizeGroup = Make("Randomize", "A random clip for each action on this tab (locked ones stay).", _tips);
        ResetGroup = Make("Reset", "This tab's actions back to the automatic match.", _tips);
        LockGroup = Make("Lock", "Randomize leaves this tab's actions alone.", _tips);
        UnlockGroup = Make("Unlock", "Randomize may change this tab's actions again.", _tips);
        SaveChoices = Make("Save choices", "Keeps these choices in the mod (.voice-choices.json); the next swap uses them.", _tips);
        ApplyNow = Make("Save to…", "Saves the voice into the mod under Into: at the top, without swapping the model again.", _tips);
        _tips.SetToolTip(AnyCharacter, "List every voice clip in the game, not only the new character's.");
        _tips.SetToolTip(ExpandButton, "Give the voices the whole tab (the list is hidden), and back.");

        RandomizeAll.Click += (_, _) => Do(m => m.RandomizeGroup(null, _random.Next()));
        ResetAll.Click += (_, _) => Do(m => m.ResetGroup(null));
        LockAll.Click += (_, _) => Do(m => m.LockGroup(null, true));
        UnlockAll.Click += (_, _) => Do(m => m.LockGroup(null, false));
        RandomizeGroup.Click += (_, _) => Do(m => m.RandomizeGroup(CurrentGroup, _random.Next()));
        ResetGroup.Click += (_, _) => Do(m => m.ResetGroup(CurrentGroup));
        LockGroup.Click += (_, _) => Do(m => m.LockGroup(CurrentGroup, true));
        UnlockGroup.Click += (_, _) => Do(m => m.LockGroup(CurrentGroup, false));
        SaveChoices.Click += (_, _) => SaveClicked?.Invoke();
        ApplyNow.AutoEllipsis = true;
        ApplyNow.TextChanged += (_, _) => PerformLayout();   // its text names the mod
        ApplyNow.Click += (_, _) => ApplyClicked?.Invoke();
        ExpandButton.Click += (_, _) => Expanded = !Expanded;
        AnyCharacter.CheckedChanged += (_, _) => SetAny(AnyCharacter.Checked);
        VoiceSwitch.CheckedChanged += (_, _) =>
        {
            if (_on == VoiceSwitch.Checked) return;
            _on = VoiceSwitch.Checked;
            SyncEnabled();
            SyncSummary();
            VoiceOnChanged?.Invoke(_on);
        };
        Tabs.SelectedChanged += _ => { BuildRows(); PerformLayout(); };

        AutoScroll = true;   // only on a very short fold: SwapPanel gives it its minimum height when it can
        Controls.AddRange([VoiceSwitch, VoiceLabel, ExpandButton, SharedWarning, RandomizeAll, ResetAll, LockAll, UnlockAll, AnyCharacter,
                           Tabs, _tabLabel, RandomizeGroup, ResetGroup, LockGroup, UnlockGroup, RowsArea, SaveChoices, ApplyNow]);
        SetModel(null);
    }

    // ------------------------------------------------------------------ what it shows

    public IVoiceEditor? Model => _model;
    public bool VoiceOn => _on;
    public bool AnyCharacterOn => _any;
    /// The model's summary ("212 of 325 takes use Dampé's voice · 3 changed by hand"), or what Off means.
    public string SummaryText => _summary;
    /// The rows of the tab shown, in order.
    public IReadOnlyList<VoiceRowView> RowViews => _rows;

    /// The section takes the whole tab (SwapPanel hides the list).
    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            ExpandButton.Text = value ? "Show the list" : "Expand";
            ExpandButton.AccessibleName = value ? "Show the list again" : "Expand the voices";
            PerformLayout();
            ExpandedChanged?.Invoke();
        }
    }

    /// The tab shown (null: the model has no groups, every row shows).
    string? CurrentGroup => _groups && Tabs.Items.Count > 0 ? Tabs.Items[Math.Clamp(Tabs.Selected, 0, Tabs.Items.Count - 1)] : null;

    /// Shows <paramref name="model"/> (null: nothing), its switch <paramref name="on"/>. The tab shown and "Any
    /// character" stay; the same model keeps its open rows.
    public void SetModel(IVoiceEditor? model, bool on = true)
    {
        if (_model != null) _model.Changed -= ModelChanged;
        string? keepTab = CurrentGroup;
        bool same = ReferenceEquals(model, _model);
        if (!same) _openRows.Clear();
        _model = model;
        _options.Clear();
        _known.Clear();
        if (model != null) model.Changed += ModelChanged;
        _on = on;
        VoiceSwitch.SetQuiet(on);
        VoiceLabel.Text = model == null ? "" : $"Give {model.TargetName} {model.SourceName}'s voice";
        _tips.SetToolTip(VoiceLabel, model == null ? "" : $"On: the swap gives {model.TargetName} {model.SourceName}'s voice, as chosen below. Off: the voices are left alone (an earlier voice swap for {model.TargetName} is taken out).");
        bool shared = _shared = model is { Kind: VoiceTargetKind.Npc, SharedWith.Count: > 0 };
        SharedWarning.Visible = shared;
        SharedWarning.Text = shared ? SharedText(model!.SharedWith, model.TargetName) : "";
        var groups = model?.Groups ?? [];
        _groups = groups.Count > 0;
        int tab = keepTab != null ? Math.Max(0, groups.ToList().IndexOf(keepTab)) : 0;
        Tabs.SetItems(groups, tab);
        foreach (var c in new Control[] { Tabs, _tabLabel, RandomizeGroup, ResetGroup, LockGroup, UnlockGroup }) c.Visible = _groups;
        // the same model shown again (after Save or Apply): the list stays where it was scrolled
        BuildRows(keepScroll: same && model != null && CurrentGroup == keepTab);
        SyncEnabled();
        SyncSummary();
        PerformLayout();
    }

    /// "Also changes: A, B, C (they share Malon's voice)".
    public static string SharedText(IReadOnlyList<string> others, string target) => $"Also changes: {string.Join(", ", others)} (they share {target}'s voice)";

    /// "Angry #2 · Dampé · 1.2 s": what the clip is in plain words and its number among the bank's clips of that kind
    /// (NV_Dampe_Angry01 is Dampé's second Angry clip), whose it is, how long. The game's name is in the tooltip.
    public static string OptionText(VoiceClipOption o) => $"{VoiceNames.Clip(o)} · {o.Character} · {o.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s";

    internal VoicePick Original => new(null, $"Original ({_model?.TargetName ?? "the character"}'s own)");
    internal static readonly VoicePick MixedPick = new(null, "Mixed", true);

    /// A list's tooltip: the clip it plays and the game's name for it.
    internal static string ChoiceTip(VoicePick p) =>
        p.Mixed ? "The takes play different clips: open the row (›) to see each one"
        : p.Cue == null ? $"{p.Text}: the game's own sound"
        : $"{p.Text}\r\nIn the game: {p.Cue}";

    /// A row's tooltip line with the game's names: its cue family (or NPC category) and its takes' cues.
    internal static string GameNames(VoiceRowState row)
    {
        string takes = row.Takes.Count switch
        {
            0 => "",
            1 => $" ({row.Takes[0].Cue})",
            _ => $" ({row.Takes[0].Cue} … {row.Takes[^1].Cue}, {row.Takes.Count} takes)",
        };
        return $"In the game: {row.Key}{takes}";
    }

    void ModelChanged()
    {
        if (IsDisposed) return;
        if (IsHandleCreated && InvokeRequired) { BeginInvoke(ModelChanged); return; }
        _changedFired = true;
        RefreshRows();
    }

    /// Calls the model; when it says nothing (a model that doesn't raise Changed), the rows are read again anyway.
    void Do(Action<IVoiceEditor> act)
    {
        if (_model is not { } m) return;
        _changedFired = false;
        act(m);
        if (!_changedFired) RefreshRows();
    }

    internal void ChooseRow(string rowKey, string? cue) => Do(m => m.Choose(rowKey, cue));
    internal void ChooseTake(string takeCue, string? cue) => Do(m => m.ChooseTake(takeCue, cue));
    internal void ResetRow(string rowKey) => Do(m => m.Reset(rowKey));
    internal void RandomizeRow(string rowKey) => Do(m => m.Randomize(rowKey, _random.Next()));
    internal void LockRow(string rowKey, bool locked) => Do(m => m.SetLocked(rowKey, locked));
    internal void Play(string cue, bool original) => PlayRequested?.Invoke(cue, original);
    internal OwnedToolTip Tips => _tips;

    internal bool RowOpen(string key) => _openRows.Contains(key);

    /// Opens or closes a row's takes. Nothing moves but what is under the row: the list keeps its scroll (closing a row
    /// near the end leaves room below rather than pulling the rows down), and the section keeps its height (it asks
    /// for room for any row to open, see <see cref="PreferredHeightFor"/>), so the fold doesn't grow upwards.
    internal void SetRowOpen(string key, bool open)
    {
        if (open) _openRows.Add(key); else _openRows.Remove(key);
        RowsArea.SuspendLayout();
        foreach (var r in _rows) if (r.Key == key) r.ShowState(r.State);
        RowsArea.ResumeLayout(false);
        LayoutRows();
    }

    /// Another model or rows: the fold may give it another height (not when a row opens or another tab shows: the
    /// height the section asks for doesn't depend on those).
    public event Action? WantedHeightChanged;

    void SetAny(bool any)
    {
        if (_any == any) return;
        _any = any;
        _options.Clear();
        if (_model == null) return;
        // the lists are read again now (and filled again when opened): the choices shown stay
        foreach (var r in _rows) { OptionsFor(r.Key); r.ShowState(r.State); }
    }

    // ------------------------------------------------------------------ the lists

    /// The clips a row's list offers, as the switch says (read once per row and switch).
    internal IReadOnlyList<VoiceClipOption> OptionsFor(string rowKey)
    {
        if (_model == null) return [];
        if (!_options.TryGetValue(rowKey, out var list))
        {
            list = _model.Options(rowKey, _any);
            _options[rowKey] = list;
            foreach (var o in list) _known.TryAdd(o.Cue, o);
        }
        return list;
    }

    /// The list's items: Original, then the options.
    internal List<VoicePick> PicksFor(string rowKey) => [Original, .. OptionsFor(rowKey).Select(o => new VoicePick(o.Cue, OptionText(o)))];

    /// A clip as its list item; one not in the row's list (picked with "Any character" on) is looked up among every
    /// voice.
    internal VoicePick PickFor(string rowKey, string? cue) => cue == null ? Original : Find(rowKey, cue) is { } o ? new(cue, OptionText(o)) : new(cue, VoiceNames.FromCue(cue));

    VoiceClipOption? Find(string rowKey, string cue)
    {
        if (_known.TryGetValue(cue, out var o)) return o;
        OptionsFor(rowKey);
        if (_known.TryGetValue(cue, out o)) return o;
        if (_model == null) return null;
        foreach (var x in _model.Options(rowKey, true)) _known.TryAdd(x.Cue, x);
        return _known.GetValueOrDefault(cue);
    }

    /// What the row's own list shows: the first take's choice, or Mixed when its takes differ (some original and some
    /// not, or clips of more than one character).
    internal VoicePick RowPick(VoiceRowState row)
    {
        if (row.Takes.Count == 0) return Original;
        if (IsMixed(row)) return MixedPick;
        return PickFor(row.Key, row.Takes[0].Chosen);
    }

    internal bool IsMixed(VoiceRowState row)
    {
        if (row.Takes.Count < 2) return false;
        bool original = row.Takes.Any(t => t.Chosen == null), clip = row.Takes.Any(t => t.Chosen != null);
        if (original && clip) return true;
        return row.Takes.Where(t => t.Chosen != null).Select(t => Find(row.Key, t.Chosen!)?.Bank ?? BankGuess(t.Chosen!)).Distinct(StringComparer.Ordinal).Count() > 1;
    }

    static string BankGuess(string cue) => cue.LastIndexOf('_') is > 0 and var i ? cue[..i] : cue;

    // ------------------------------------------------------------------ the rows

    IEnumerable<VoiceRowState> RowsOfTab()
    {
        if (_model == null) return [];
        string? g = CurrentGroup;
        return _model.Rows.Where(r => g == null || string.Equals(r.Group, g, StringComparison.Ordinal));
    }

    /// The rows of the tab shown, made again. Another tab starts at its top; <paramref name="keepScroll"/> (the same
    /// list shown again) keeps the scroll.
    void BuildRows(bool keepScroll = false)
    {
        int was = keepScroll ? -RowsArea.AutoScrollPosition.Y : 0;
        RowsArea.SuspendLayout();
        foreach (var r in _rows) { RowsArea.Controls.Remove(r); r.Dispose(); }
        _rows.Clear();
        RowsArea.AutoScrollPosition = Point.Empty;
        _fold.Reset();
        foreach (var state in RowsOfTab())
        {
            var view = new VoiceRowView(this, state);
            _rows.Add(view);
            RowsArea.Controls.Add(view);
            Theme.Apply(view);
        }
        RowsArea.ResumeLayout(false);
        LayoutRows();
        if (was > 0)
        {
            RowsArea.AutoScrollPosition = new Point(0, was);
            LayoutRows();
        }
        WantedHeightChanged?.Invoke();
    }

    /// The model changed: each row shows its new state (the same rows: updated in place, so the scroll stays).
    void RefreshRows()
    {
        if (_model == null) return;
        var states = RowsOfTab().ToList();
        if (!states.Select(s => s.Key).SequenceEqual(_rows.Select(r => r.Key))) BuildRows(keepScroll: true);
        else for (int i = 0; i < states.Count; i++) _rows[i].ShowState(states[i]);
        SyncEnabled();
        SyncSummary();
        LayoutRows();
    }

    void SyncEnabled()
    {
        bool has = _model != null;
        foreach (var c in new Control[] { RandomizeAll, ResetAll, LockAll, UnlockAll, AnyCharacter, Tabs, _tabLabel, RandomizeGroup, ResetGroup, LockGroup, UnlockGroup, RowsArea })
            c.Enabled = has && _on;
        VoiceSwitch.Enabled = has;
        ApplyNow.Enabled = has;
        SaveChoices.Enabled = has && _model!.Dirty;
    }

    void SyncSummary()
    {
        string s = _model == null ? "" : _on ? _model.Summary() : $"Off: {_model.TargetName} keeps their own voice";
        if (s == _summary) return;
        _summary = s;
        SummaryChanged?.Invoke();
    }

    // ------------------------------------------------------------------ layout (L and S only)

    int L => Metrics.L(this);
    int S => Metrics.S(this);
    int ButtonH => (int)Math.Round(1.75 * L);

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); PerformLayout(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); }

    int WidthOf(Control c)
    {
        int l = L, s = S;
        int text = TextRenderer.MeasureText(c.Text, c.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
        return c switch
        {
            CheckBox => text + l + 8 + s,          // the box, its gap, a little air
            Label => text + s / 2,
            _ => text + 2 * l,
        };
    }

    /// Places <paramref name="items"/> left to right from <paramref name="y"/>, wrapping at <paramref name="w"/>;
    /// returns the height used. With <paramref name="place"/> false it only measures.
    int Flow(IEnumerable<Control> items, int y, int w, bool place)
    {
        int s = S, h = ButtonH, x = 0, lines = 0;
        foreach (var c in items)
        {
            // the panel's own flags, not Visible: that is false for every child while the fold is closed
            if (!_groups && GroupButtons.Contains(c)) continue;
            int cw = Math.Min(w, c == ExpandButton ? ExpandWidth : WidthOf(c));
            if (lines == 0) lines = 1;
            else if (x + cw > w) { x = 0; lines++; }
            if (place) c.SetBounds(x, y + (lines - 1) * (h + s / 2), cw, h);
            x += cw + s;
        }
        return lines == 0 ? 0 : lines * h + (lines - 1) * (s / 2);
    }

    int ExpandWidth => Math.Max(TextRenderer.MeasureText("Show the list", ExpandButton.Font).Width, TextRenderer.MeasureText("Expand", ExpandButton.Font).Width) + 2 * L;

    Control[] AllButtons => [RandomizeAll, ResetAll, LockAll, UnlockAll, AnyCharacter];
    Control[] GroupButtons => [_tabLabel, RandomizeGroup, ResetGroup, LockGroup, UnlockGroup];
    Control[] BottomButtons => [SaveChoices, ApplyNow];

    /// The height of everything but the rows, at width <paramref name="w"/>.
    int FixedHeight(int w)
    {
        int s = S, y = s / 2 + ButtonH + s / 2;
        if (_shared) y += WarningHeight(w) + s / 2;
        y += Flow(AllButtons, 0, w, false) + s / 2;
        if (_groups) y += Tabs.HeightFor(w) + s / 2 + Flow(GroupButtons, 0, w, false) + s / 2;
        y += s / 2 + Flow(BottomButtons, 0, w, false) + s / 2;
        return y;
    }

    int WarningHeight(int w) => TextRenderer.MeasureText(SharedWarning.Text, SharedWarning.Font, new Size(Math.Max(1, w), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;

    int RowsHeight(int w) => _rows.Sum(r => r.HeightFor(w));

    /// A closed row and a take's line at width <paramref name="w"/> (from a row shown; none: about two lines each).
    (int Row, int Take) RowSizes(int w) => _rows.Count > 0 ? (_rows[0].ClosedHeightFor(w), _rows[0].TakeHeight) : (2 * L, 2 * L);

    /// The most rows any tab has and the most takes any row has: the model's, not the tab's, so the height asked
    /// for stays the same on every tab and with any row open.
    (int Rows, int Takes) Most()
    {
        if (_model is not { Rows.Count: > 0 } m) return (0, 0);
        int rows = _groups ? m.Rows.GroupBy(r => r.Group, StringComparer.Ordinal).Max(g => g.Count()) : m.Rows.Count;
        int takes = m.Rows.Select(r => r.Takes.Count).Where(n => n > 1).DefaultIfEmpty(0).Max();
        return (rows, takes);
    }

    /// Everything shown: the longest tab's rows, closed, and room for any one row to open under them. It doesn't
    /// change with the tab shown or the rows open, so the fold (anchored at its bottom) never moves the rows: opening
    /// a row on a short tab fills the room below it.
    public int PreferredHeightFor(int width)
    {
        var (row, take) = RowSizes(width);
        var (rows, takes) = Most();
        return FixedHeight(width) + rows * row + takes * take + S;
    }

    /// Enough to use it: everything but the rows, and about three rows (closed: on every tab the same).
    public int MinimumHeightFor(int width)
    {
        var (row, _) = RowSizes(width);
        int most = Most().Rows;
        int rows = most == 0 ? 2 * L : Math.Min(3, most) * row;
        return FixedHeight(width) + rows + S;
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int l = L, s = S, button = ButtonH;
        int w = Math.Max(1, ClientSize.Width), h = ClientSize.Height;
        if (h <= 0) return;
        // on a fold too short for it, the whole section scrolls (the rows area keeps a few rows)
        int min = MinimumHeightFor(w);
        var wantMin = new Size(0, min);
        if (AutoScrollMinSize != wantMin) AutoScrollMinSize = wantMin;
        int oy = AutoScrollPosition.Y, y = s / 2;
        int height = Math.Max(h, min);

        // [switch] Give Young Link Dampé's voice            [Expand]
        int expandW = Math.Min(w / 2, ExpandWidth);
        VoiceSwitch.Location = new Point(0, oy + y + (button - VoiceSwitch.Height) / 2);
        ExpandButton.SetBounds(w - expandW, oy + y, expandW, button);
        int labelX = VoiceSwitch.Right + s;
        VoiceLabel.SetBounds(labelX, oy + y, Math.Max(1, ExpandButton.Left - s - labelX), button);
        y += button + s / 2;

        if (_shared)
        {
            int wh = WarningHeight(w);
            SharedWarning.SetBounds(0, oy + y, w, wh);
            y += wh + s / 2;
        }

        y += Flow(AllButtons, oy + y, w, true) + s / 2;

        if (_groups)
        {
            int th = Tabs.HeightFor(w);
            Tabs.SetBounds(0, oy + y, w, th);
            y += th + s / 2;
            y += Flow(GroupButtons, oy + y, w, true) + s / 2;
        }

        // Save choices and Save to <mod>, pinned to the bottom; the rows fill what is between
        int bottomH = Flow(BottomButtons, 0, w, false);
        int bottomY = height - s / 2 - bottomH;
        Flow(BottomButtons, oy + bottomY, w, true);
        RowsArea.SetBounds(0, oy + y, w, Math.Max(0, bottomY - s / 2 - y));
        LayoutRows();
    }

    /// The height the rows area scrolls over: the rows', or, when a row closed while the list was scrolled down, as
    /// much as keeps the rows where they are (the room left below goes as the list is scrolled back up). The same
    /// rule as the Audio list's (<see cref="FoldScroll"/>).
    readonly FoldScroll _fold = new();

    /// The rows top to bottom in the rows area, as wide as it is (less the scroll bar when they need one), at the
    /// current scroll. The scroll range is brought up to date here, so a row opened at the end can be scrolled to.
    void LayoutRows()
    {
        int w = RowsArea.Width;
        if (w <= 0) return;
        int scroll = -RowsArea.AutoScrollPosition.Y, view = RowsArea.Height;
        int total = RowsHeight(w);
        if (_fold.ExtentFor(total, scroll, view) > view) { w -= SystemInformation.VerticalScrollBarWidth; total = RowsHeight(w); }
        int extent = _fold.Layout(total, scroll, view);
        RowsArea.SuspendLayout();
        int y = -scroll;
        foreach (var r in _rows)
        {
            int rh = r.HeightFor(w);
            r.SetBounds(0, y, w, rh);
            y += rh;
        }
        var min = new Size(0, extent > total ? extent : 0);
        if (RowsArea.AutoScrollMinSize != min) RowsArea.AutoScrollMinSize = min;
        RowsArea.ResumeLayout(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_model != null) _model.Changed -= ModelChanged;
            _model = null;
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// One row of the voice editor: an action of Link's (or an NPC's voice category). Its list, ▶, ↺, shuffle and lock
/// on one line when there is room, else the action and the buttons on one line and the list under them; open, its
/// takes under it.
public sealed class VoiceRowView : Panel
{
    readonly VoiceEditorPanel _panel;
    readonly List<VoiceTakeView> _takes = [];

    public string Key { get; }
    public VoiceRowState State { get; private set; }
    public Label Label { get; } = new() { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
    public VoiceChoiceBox Choice { get; } = new();
    public VoiceIcon Chevron { get; } = new(VoiceGlyph.ChevronRight, "Show the takes");
    public VoiceIcon Play { get; } = new(VoiceGlyph.Play, "Play");
    public VoiceIcon Reset { get; } = new(VoiceGlyph.Reset, "Reset");
    public VoiceIcon Randomize { get; } = new(VoiceGlyph.Shuffle, "Randomize");
    public VoiceIcon Lock { get; } = new(VoiceGlyph.Unlock, "Lock");

    internal VoiceRowView(VoiceEditorPanel panel, VoiceRowState state)
    {
        _panel = panel;
        Key = state.Key;
        State = state;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
        AccessibleRole = AccessibleRole.Grouping;
        Choice.Picked += cue => _panel.ChooseRow(Key, cue);
        Chevron.Click += (_, _) => _panel.SetRowOpen(Key, !TakesOpen);
        Play.Click += (_, _) => { if (State.Takes.Count > 0) _panel.Play(State.Takes[0].Chosen ?? State.Takes[0].Cue, State.Takes[0].Chosen == null); };
        Reset.Click += (_, _) => _panel.ResetRow(Key);
        Randomize.Click += (_, _) => _panel.RandomizeRow(Key);
        Lock.Click += (_, _) => _panel.LockRow(Key, !State.Locked);
        Controls.AddRange([Chevron, Label, Choice, Play, Reset, Randomize, Lock]);
        ShowState(state);
    }

    public bool TakesOpen => _panel.RowOpen(Key) && State.Takes.Count > 1;
    public IReadOnlyList<VoiceTakeView> TakeViews => _takes;
    /// Changed from the automatic match: a gold mark at the left.
    public bool MarkedChanged => State.Changed;
    public bool Locked => State.Locked;

    /// Fills the list (it is filled when opened or focused).
    public void OpenList() => Choice.Fill();

    /// Shows <paramref name="state"/>.
    public void ShowState(VoiceRowState state)
    {
        State = state;
        string label = state.Label;
        Label.Text = label;
        AccessibleName = label;
        Choice.AccessibleName = $"Clip for {label}";
        var pick = _panel.RowPick(state);
        Choice.SetChoice(_panel.Original, pick, () => _panel.PicksFor(Key));
        Play.AccessibleName = $"Play {label}";
        Reset.AccessibleName = $"Reset {label}";
        Randomize.AccessibleName = $"Randomize {label}";
        Lock.Glyph = state.Locked ? VoiceGlyph.Lock : VoiceGlyph.Unlock;
        Lock.Active = state.Locked;
        Lock.AccessibleName = (state.Locked ? "Unlock " : "Lock ") + label;
        Chevron.Visible = state.Takes.Count > 1;
        Chevron.Glyph = TakesOpen ? VoiceGlyph.ChevronDown : VoiceGlyph.ChevronRight;
        Chevron.AccessibleName = (TakesOpen ? "Hide the takes of " : "Show the takes of ") + label;
        var tips = _panel.Tips;
        // the game's own names stay in the tooltips: the action's cue family (or category) and takes, the clip's cue
        tips.SetToolTip(Label, (state.Changed ? $"{label} · changed from the automatic match" : label) + "\r\n" + VoiceEditorPanel.GameNames(state));
        tips.SetToolTip(Choice, VoiceEditorPanel.ChoiceTip(pick));
        tips.SetToolTip(Play, "Play the chosen clip (Original: the character's own sound)");
        tips.SetToolTip(Reset, "Back to the automatic match");
        tips.SetToolTip(Randomize, "A random clip of the new character's");
        tips.SetToolTip(Lock, state.Locked ? "Locked: Randomize leaves it alone. Click to unlock." : "Lock it against Randomize");
        tips.SetToolTip(Chevron, "Set each take on its own");
        SyncTakes();
        Invalidate();
    }

    void SyncTakes()
    {
        bool open = TakesOpen;
        if (!open)
        {
            foreach (var t in _takes) { Controls.Remove(t); t.Dispose(); }
            _takes.Clear();
            return;
        }
        if (_takes.Count != State.Takes.Count || !_takes.Select(t => t.Cue).SequenceEqual(State.Takes.Select(t => t.Cue)))
        {
            foreach (var t in _takes) { Controls.Remove(t); t.Dispose(); }
            _takes.Clear();
            for (int i = 0; i < State.Takes.Count; i++)
            {
                var view = new VoiceTakeView(_panel, Key, i, State.Takes[i]);
                _takes.Add(view);
                Controls.Add(view);
                Theme.Apply(view);
            }
        }
        else for (int i = 0; i < _takes.Count; i++) _takes[i].ShowState(State.Takes[i]);
    }

    int L => Metrics.L(this);
    int S => Metrics.S(this);
    int Gap => Math.Max(2, S / 3);
    int Mark => Math.Max(3, Metrics.Px(this, 3));
    int LineH => Math.Max(Choice.PreferredHeight, Play.Height);
    /// One line for the label, the list and the buttons from this width on.
    bool Wide(int w) => w >= 30 * L;

    public int HeightFor(int width) => ClosedHeightFor(width) + (TakesOpen ? State.Takes.Count * TakeHeight : 0);

    /// The row with its takes closed.
    public int ClosedHeightFor(int width)
    {
        int line = LineH, gap = Gap;
        return (Wide(width) ? line : 2 * line + gap) + 2 * gap;
    }

    /// One take's line when the row is open.
    public int TakeHeight => LineH + Gap;

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); PerformLayout(); }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int w = ClientSize.Width;
        if (w <= 0) return;
        int l = L, gap = Gap, line = LineH, iconW = Play.Width, iconH = Play.Height;
        int x0 = Mark + gap, y = gap;
        int iconsW = 4 * iconW + 3 * gap;
        Chevron.Location = new Point(x0, y + (line - iconH) / 2);
        int labelX = x0 + iconW + gap;
        void Icons(int right, int top)
        {
            int x = right - iconsW;
            foreach (var b in new[] { Play, Reset, Randomize, Lock }) { b.Location = new Point(x, top + (line - iconH) / 2); x += iconW + gap; }
        }
        int comboH = Choice.PreferredHeight;
        if (Wide(w))
        {
            // [>] Sword slash (small)   [Attack01 · Dampé · 0.6 s ▾] [▶][↺][⤨][🔒]
            int labelW = Math.Min(9 * l, Math.Max(4 * l, (w - labelX) / 3));
            Label.SetBounds(labelX, y, labelW, line);
            int comboX = labelX + labelW + gap, comboW = Math.Max(1, w - gap - iconsW - gap - comboX);
            Choice.SetBounds(comboX, y + (line - comboH) / 2, comboW, comboH);
            Icons(w - gap, y);
            y += line + gap;
        }
        else
        {
            // [>] Sword slash (small)              [▶][↺][⤨][🔒]
            //     [Attack01 · Dampé · 0.6 s                   ▾]
            Label.SetBounds(labelX, y, Math.Max(1, w - gap - iconsW - gap - labelX), line);
            Icons(w - gap, y);
            y += line + gap;
            Choice.SetBounds(labelX, y + (line - comboH) / 2, Math.Max(1, w - gap - labelX), comboH);
            y += line + gap;
        }
        foreach (var t in _takes)
        {
            t.SetBounds(labelX, y, Math.Max(1, w - labelX), line + gap);
            y += line + gap;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!State.Changed) return;
        // changed by hand (or by Randomize): a thin gold mark at the left of its first line
        using var b = new SolidBrush(Color.FromArgb(Enabled ? 220 : 110, Theme.Gold));
        e.Graphics.FillRectangle(b, 0, Gap, Mark, LineH);
    }
}

/// One take of an opened row: "Take 2 · 0.6 s", its own list and ▶.
public sealed class VoiceTakeView : Panel
{
    readonly VoiceEditorPanel _panel;
    readonly string _rowKey;
    readonly int _index;

    public VoiceTakeState State { get; private set; }
    public string Cue => State.Cue;
    public Label Label { get; } = new() { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, Tag = "muted" };
    public VoiceChoiceBox Choice { get; } = new();
    public VoiceIcon Play { get; } = new(VoiceGlyph.Play, "Play");

    internal VoiceTakeView(VoiceEditorPanel panel, string rowKey, int index, VoiceTakeState state)
    {
        _panel = panel;
        _rowKey = rowKey;
        _index = index;
        State = state;
        Choice.Picked += cue => _panel.ChooseTake(Cue, cue);
        Play.Click += (_, _) => _panel.Play(State.Chosen ?? State.Cue, State.Chosen == null);
        Controls.AddRange([Label, Choice, Play]);
        ShowState(state);
    }

    public void OpenList() => Choice.Fill();

    public void ShowState(VoiceTakeState state)
    {
        State = state;
        Label.Text = $"Take {_index + 1} · {state.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s";
        Choice.AccessibleName = $"Clip for take {_index + 1}";
        Play.AccessibleName = $"Play take {_index + 1}";
        _panel.Tips.SetToolTip(Label, $"{state.Cue} ({state.Seconds.ToString("0.00", CultureInfo.InvariantCulture)} s){(state.Changed ? " · changed" : "")}");
        var pick = _panel.PickFor(_rowKey, state.Chosen);
        Choice.SetChoice(_panel.Original, pick, () => _panel.PicksFor(_rowKey));
        _panel.Tips.SetToolTip(Choice, VoiceEditorPanel.ChoiceTip(pick));
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int w = ClientSize.Width;
        if (w <= 0) return;
        int l = Metrics.L(this), gap = Math.Max(2, Metrics.S(this) / 3);
        int line = Math.Max(Choice.PreferredHeight, Play.Height), comboH = Choice.PreferredHeight;
        int labelW = Math.Clamp(w / 4, 4 * l, 7 * l);
        Label.SetBounds(0, 0, Math.Min(labelW, Math.Max(1, w / 3)), line);
        Play.Location = new Point(w - gap - Play.Width, (line - Play.Height) / 2);
        int comboX = Label.Right + gap;
        Choice.SetBounds(comboX, (line - comboH) / 2, Math.Max(1, Play.Left - gap - comboX), comboH);
    }
}

/// A row's clip list: a drop-down list that holds only Original and the choice until it is opened or focused (a
/// list of every voice in the game is thousands of items, and a tab has dozens of rows), and that leaves the mouse
/// wheel to the rows when closed (it would change the clip as the rows scroll past).
public sealed class VoiceChoiceBox : ComboBox
{
    VoicePick _original = new(null, "Original"), _current = new(null, "Original");
    Func<IReadOnlyList<VoicePick>>? _list;
    bool _filled, _quiet;

    /// The user picked a clip (null: the original sound).
    public event Action<string?>? Picked;

    public VoiceChoiceBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        IntegralHeight = false;
        MaxDropDownItems = 16;
        DropDown += (_, _) => Fill();
        Enter += (_, _) => Fill();
    }

    public VoicePick Current => _current;
    public bool Filled => _filled;

    /// Shows <paramref name="current"/>; <paramref name="list"/> gives the whole list (Original first) when it opens.
    public void SetChoice(VoicePick original, VoicePick current, Func<IReadOnlyList<VoicePick>> list)
    {
        _original = original;
        _current = current;
        _list = list;
        // the list being used (open, or focused for the keys) keeps its items: only the choice moves
        if (_filled && (DroppedDown || Focused)) { Quiet(SelectCurrent); return; }
        _filled = false;
        Quiet(() =>
        {
            BeginUpdate();
            Items.Clear();
            Items.Add(_original);
            if (_current != _original) Items.Add(_current);
            SelectedItem = _current;
            EndUpdate();
        });
    }

    /// The whole list, the choice selected.
    public void Fill()
    {
        if (_filled || _list == null) return;
        var picks = _list();
        Quiet(() =>
        {
            BeginUpdate();
            Items.Clear();
            foreach (var p in picks) Items.Add(p);
            if (Items.Count == 0 || !Equals(Items[0], _original)) Items.Insert(0, _original);
            EndUpdate();
            SelectCurrent();
        });
        _filled = true;
        int widest = Width;
        foreach (var p in picks.Take(400)) widest = Math.Max(widest, TextRenderer.MeasureText(p.Text, Font).Width + SystemInformation.VerticalScrollBarWidth + 8);
        DropDownWidth = Math.Min(widest, Math.Max(Width, 40 * Metrics.L(this)));
    }

    /// Selects the choice, adding it when the list hasn't got it (Mixed at the end, another clip after Original).
    void SelectCurrent()
    {
        if (!Items.Contains(_current))
        {
            if (_current.Mixed) Items.Add(_current);
            else Items.Insert(Math.Min(1, Items.Count), _current);
        }
        SelectedItem = _current;
    }

    void Quiet(Action a)
    {
        bool was = _quiet;
        _quiet = true;
        try { a(); }
        finally { _quiet = was; }
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        if (_quiet || SelectedItem is not VoicePick p || p.Mixed || p == _current) return;
        Picked?.Invoke(p.Cue);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (DroppedDown) { base.OnMouseWheel(e); return; }
        if (e is HandledMouseEventArgs h) h.Handled = true;
        // the rows scroll instead
        for (Control? p = Parent; p != null; p = p.Parent)
            if (p is ScrollableControl { AutoScroll: true } s && s.DisplayRectangle.Height > s.ClientSize.Height)
            {
                var at = s.AutoScrollPosition;
                int step = Math.Max(1, Math.Abs(e.Delta) / 120) * 3 * Metrics.L(this);
                s.AutoScrollPosition = new Point(-at.X, Math.Max(0, -at.Y - Math.Sign(e.Delta) * step));
                return;
            }
    }
}

public enum VoiceGlyph { Play, Reset, Shuffle, Lock, Unlock, ChevronRight, ChevronDown }

/// A row's small buttons, drawn (not font glyphs, so they look the same in every font and at every scale): play,
/// reset, shuffle, lock and open lock, and the chevron. Keys: Space or Enter click it.
public sealed class VoiceIcon : IconButton
{
    VoiceGlyph _glyph;
    bool _active;

    public VoiceIcon(VoiceGlyph glyph, string name) : base(name)
    {
        _glyph = glyph;
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
    }

    public VoiceGlyph Glyph { get => _glyph; set { if (_glyph == value) return; _glyph = value; Invalidate(); } }
    /// Drawn in gold (a locked row's lock).
    public bool Active { get => _active; set { if (_active == value) return; _active = value; Invalidate(); } }

    protected override Color HoverColor => Theme.Accent;

    /// Clicks it, as the mouse would (not when it is off or hidden).
    public void PerformClick() { if (Enabled && Visible) OnClick(EventArgs.Empty); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter) { e.Handled = true; OnClick(EventArgs.Empty); }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!Focused) return;
        using var p = new Pen(Color.FromArgb(160, Theme.Gold), Metrics.Px(this, 1)) { DashStyle = DashStyle.Dot };
        int k = Metrics.Px(this, 2);
        e.Graphics.DrawRectangle(p, k, k, Width - 2 * k - 1, Height - 2 * k - 1);
    }

    protected override void DrawIcon(Graphics g, Color c)
    {
        if (_active && c != HoverColor) c = Theme.Gold;
        if (!Enabled) c = Color.FromArgb(110, c);
        using var pen = new Pen(c, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var ink = new SolidBrush(c);
        switch (_glyph)
        {
            case VoiceGlyph.Play:
                g.FillPolygon(ink, new PointF[] { new(-3.5f, -6f), new(6f, 0f), new(-3.5f, 6f) });
                break;
            case VoiceGlyph.Reset:
            {
                // an open circle turning back (anticlockwise), its arrow head at the top left
                const float r = 6f;
                g.DrawArc(pen, -r, -r, 2 * r, 2 * r, -120, 300);
                double a = -120 * Math.PI / 180;
                var tip = new PointF(r * (float)Math.Cos(a), r * (float)Math.Sin(a));
                g.FillPolygon(ink, new PointF[] { new(tip.X - 3.5f, tip.Y - 1.5f), new(tip.X + 2.5f, tip.Y - 3.5f), new(tip.X - 0.5f, tip.Y + 3f) });
                break;
            }
            case VoiceGlyph.Shuffle:
                // two crossing paths, each ending in an arrow head at the right
                g.DrawLines(pen, new PointF[] { new(-7f, -4f), new(-3f, -4f), new(2f, 4f), new(5f, 4f) });
                g.DrawLines(pen, new PointF[] { new(-7f, 4f), new(-3f, 4f), new(2f, -4f), new(5f, -4f) });
                g.FillPolygon(ink, new PointF[] { new(4f, -7f), new(8f, -4f), new(4f, -1f) });
                g.FillPolygon(ink, new PointF[] { new(4f, 1f), new(8f, 4f), new(4f, 7f) });
                break;
            case VoiceGlyph.Lock:
            case VoiceGlyph.Unlock:
            {
                using (var body = new GraphicsPath())
                {
                    body.AddRectangle(new RectangleF(-5.5f, -1f, 11f, 8f));
                    g.FillPath(ink, body);
                }
                // the shackle: closed over the body, or swung open to the right
                float dx = _glyph == VoiceGlyph.Unlock ? 4.5f : 0f;
                g.DrawArc(pen, -3.5f + dx, -8f, 7f, 7f, 180, 180);
                g.DrawLine(pen, 3.5f + dx, -4.5f, 3.5f + dx, -1f);
                g.DrawLine(pen, -3.5f + dx, -4.5f, -3.5f + dx, _glyph == VoiceGlyph.Unlock ? -3f : -1f);
                break;
            }
            case VoiceGlyph.ChevronRight:
                g.DrawLines(pen, new PointF[] { new(-2.5f, -5f), new(2.5f, 0f), new(-2.5f, 5f) });
                break;
            case VoiceGlyph.ChevronDown:
                g.DrawLines(pen, new PointF[] { new(-5f, -2.5f), new(0f, 2.5f), new(5f, -2.5f) });
                break;
        }
    }
}

/// The voice editor's group tabs (Attacks, Damage, Falls…): folder tabs as <see cref="SubTabs"/> draws them, but
/// wrapping onto more lines when the panel is narrow. Left and Right move between them.
public sealed class VoiceGroupTabs : Control
{
    readonly List<string> _items = [];
    int _selected, _hover = -1;

    public event Action<int>? SelectedChanged;

    public VoiceGroupTabs()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.PageTabList;
        AccessibleName = "Voice groups";
    }

    public IReadOnlyList<string> Items => _items;

    public int Selected
    {
        get => _selected;
        set
        {
            if (value < 0 || value >= _items.Count || value == _selected) return;
            _selected = value;
            AccessibleDescription = _items[value];
            Invalidate();
            SelectedChanged?.Invoke(value);
        }
    }

    /// New tabs, <paramref name="selected"/> picked (no SelectedChanged: the owner builds its rows itself).
    public void SetItems(IReadOnlyList<string> items, int selected)
    {
        _items.Clear();
        _items.AddRange(items);
        _selected = Math.Clamp(selected, 0, Math.Max(0, _items.Count - 1));
        AccessibleDescription = _items.Count > 0 ? _items[_selected] : null;
        Invalidate();
    }

    Font TabFont => Theme.Shared(Theme.FontKind.Ui, Math.Max(6f, Font.SizeInPoints), FontStyle.Bold);
    int TabH => Metrics.Lines(this, 1.75);

    Rectangle[] Measure(int width)
    {
        var rects = new Rectangle[_items.Count];
        int pad = 3 * Metrics.S(this), top = Metrics.Px(this, 2), h = TabH, x = 0, y = top;
        for (int i = 0; i < _items.Count; i++)
        {
            int w = Math.Min(Math.Max(1, width), TextRenderer.MeasureText(_items[i], TabFont, Size.Empty, TextFormatFlags.NoPrefix).Width + pad);
            if (x > 0 && x + w > width) { x = 0; y += h; }
            rects[i] = new Rectangle(x, y, w, h);
            x += w - 1;
        }
        return rects;
    }

    /// The height its tabs take at <paramref name="width"/> (more lines when narrow).
    public int HeightFor(int width)
    {
        if (_items.Count == 0) return 0;
        var r = Measure(width);
        return r.Max(x => x.Bottom) + 1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = Array.FindIndex(Measure(Width), r => r.Contains(e.Location));
        if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { int h = Array.FindIndex(Measure(Width), r => r.Contains(e.Location)); if (h >= 0) Selected = h; Focus(); }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left) Selected = Math.Max(0, _selected - 1);
        if (e.KeyCode == Keys.Right) Selected = Math.Min(_items.Count - 1, _selected + 1);
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Back);
        var rects = Measure(Width);
        using var border = new Pen(Theme.Border);
        int bar = Metrics.Px(this, 2), k = Metrics.Px(this, 4);
        for (int i = 0; i < rects.Length; i++)
        {
            var r = rects[i];
            bool sel = i == _selected;
            int bottom = r.Bottom - 1;
            using (var b = new SolidBrush(sel ? Theme.Surface : Theme.Back)) g.FillRectangle(b, r.X, r.Y, r.Width, r.Height);
            g.DrawLine(border, r.Left, r.Top, r.Right - 1, r.Top);
            g.DrawLine(border, r.Left, r.Top, r.Left, bottom);
            g.DrawLine(border, r.Right - 1, r.Top, r.Right - 1, bottom);
            if (!sel) g.DrawLine(border, r.Left, bottom, r.Right - 1, bottom);
            if (sel) using (var a = new SolidBrush(Enabled ? Theme.Accent : Theme.Muted)) g.FillRectangle(a, r.X + 1, r.Top + 1, r.Width - 2, bar);
            var color = !Enabled ? Theme.Muted : sel || i == _hover ? Theme.Text : Theme.Muted;
            TextRenderer.DrawText(g, _items[i], TabFont, r, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            if (sel && Focused)
            {
                using var p = new Pen(Color.FromArgb(140, Theme.Text)) { DashStyle = DashStyle.Dot };
                g.DrawRectangle(p, r.X + k, r.Y + k + 1, r.Width - 2 * k - 1, r.Height - 2 * k - 2);
            }
        }
        // the rows' box starts under the last line of tabs
        int last = rects.Length > 0 ? rects.Max(r => r.Bottom) - 1 : Height - 1;
        var s = _selected < rects.Length && rects[_selected].Bottom - 1 == last ? rects[_selected] : Rectangle.Empty;
        if (s.IsEmpty) g.DrawLine(border, 0, last, Width, last);
        else
        {
            g.DrawLine(border, 0, last, s.Left, last);
            g.DrawLine(border, s.Right - 1, last, Width, last);
        }
    }
}
