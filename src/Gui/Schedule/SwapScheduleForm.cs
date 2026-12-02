using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// Chooses who a character trades schedules with, and how much: the whole schedule, a one-way copy, or one table.
public sealed class SwapScheduleForm : Form
{
    public enum Kind { Trade, CopyFrom, TradeTable }

    public CharacterSchedule? Other { get; private set; }
    public Kind Choice { get; private set; }
    /// The two tables of a table trade, by index (-1 = Default): the caller looks the live tables up when it
    /// acts, so nothing here outlives an edit as an object.
    public int? MineTable { get; private set; }
    public int? TheirTable { get; private set; }

    /// What the window's choices come to. <paramref name="mine"/>, <paramref name="theirs"/>: the positions picked
    /// in the two table lists (-1 = nothing picked, as for a schedule without tables).
    public sealed record Decision(bool CanSwap, int? MineTable, int? TheirTable, string Summary);

    /// The rule behind the Swap button, without the window: a whole trade or copy needs another character; a table
    /// trade needs a table on each side (a schedule with no tables has none to trade) and, within one schedule,
    /// two different tables.
    public static Decision Decide(CharacterSchedule current, CharacterSchedule? other, Kind choice, int mine, int theirs)
    {
        if (other == null) return new(false, null, null, "Choose a character. Places and step times travel with a whole schedule; each character keeps its own conversations.");
        bool self = other == current;
        int? mt = mine >= 0 && mine < current.Tables.Count ? current.Tables[mine].Index : null;
        int? tt = theirs >= 0 && theirs < other.Tables.Count ? other.Tables[theirs].Index : null;
        string Label(CharacterSchedule s, int? index) => s.Tables.FirstOrDefault(t => t.Index == index)?.Label ?? "no table";
        if (choice != Kind.TradeTable)
        {
            if (self) return new(false, mt, tt, "Choose another character, or trade one table with another of its own.");
            return new(true, mt, tt, choice == Kind.Trade
                ? $"{current.Name} gets {other.Name}'s {other.StepCount} steps, and {other.Name} gets {current.Name}'s {current.StepCount}. Each keeps its own conversations. Undo brings both back."
                : $"{current.Name} gets a copy of {other.Name}'s {other.StepCount} steps. {other.Name} doesn't change.");
        }
        if (mt == null || tt == null) return new(false, mt, tt, current.Tables.Count == 0 || other.Tables.Count == 0 ? "One of the two has no table to trade." : "Choose the two tables.");
        if (self && mt == tt) return new(false, mt, tt, "Choose two different tables.");
        return new(true, mt, tt, $"The steps of [{Label(current, mt)}] and {(self ? "" : other.Name + "'s ")}[{Label(other, tt)}] trade places. Conditions stay where they are.");
    }

    readonly CharacterSchedule _current;
    readonly IReadOnlyList<CharacterSchedule> _all;
    readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "Search characters" };
    readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    readonly RadioButton _trade = new() { AutoSize = true, Checked = true };
    readonly RadioButton _copy = new() { AutoSize = true };
    readonly RadioButton _table = new() { AutoSize = true, Text = "Trade one table only:" };
    readonly ComboBox _mine = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Enabled = false };
    readonly ComboBox _theirs = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Enabled = false };
    readonly Label _summary = new() { Dock = DockStyle.Bottom, Height = 40, Tag = "muted" };
    readonly Button _ok = new() { Text = "Swap", AutoSize = true, Tag = "primary", Enabled = false, MinimumSize = new Size(96, 30) };
    readonly Button _cancel = new() { Text = "Cancel", AutoSize = true, MinimumSize = new Size(96, 30) };

    sealed record Item(CharacterSchedule S)
    {
        public override string ToString() => $"{S.Name}  ({S.Tables.Count} table{(S.Tables.Count == 1 ? "" : "s")}, {S.StepCount} steps)";
    }

    /// <paramref name="currentTable"/>: the index of the table to offer first for a table trade.
    public SwapScheduleForm(CharacterSchedule current, IReadOnlyList<CharacterSchedule> all, CharacterSchedule? preselect, int? currentTable)
    {
        _current = current; _all = all;
        Text = "Swap schedule";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;
        ClientSize = new Size(560, 600);
        MinimumSize = new Size(480, 480);
        Padding = new Padding(14);
        Font = Theme.UiFont(9f);

        var title = new Label { Text = $"Swap {current.Name}'s schedule with", Dock = DockStyle.Top, Height = 30, Font = Theme.TitleFont(11f), Tag = "gold" };
        _trade.Text = $"Trade whole schedules (both characters change)";
        _copy.Text = $"Copy theirs onto {current.Name} (they stay as they are)";
        foreach (var t in current.Tables) _mine.Items.Add(t.Label);
        if (_mine.Items.Count > 0) _mine.SelectedIndex = Math.Max(0, currentTable == null ? 0 : current.Tables.FindIndex(t => t.Index == currentTable));

        var options = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.TopDown, WrapContents = false, Height = 122, Padding = new Padding(0, 8, 0, 0) };
        var tableRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        tableRow.Controls.AddRange([_table, _mine, new Label { Text = "⇄", AutoSize = true, Padding = new Padding(2, 6, 2, 0) }, _theirs]);
        options.Controls.AddRange([_trade, _copy, tableRow]);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 40, Padding = new Padding(0, 6, 0, 0) };
        buttons.Controls.AddRange([_ok, _cancel]);

        Controls.Add(_list);
        Controls.Add(_search);
        Controls.Add(title);
        Controls.Add(options);
        Controls.Add(_summary);
        Controls.Add(buttons);
        AcceptButton = _ok; CancelButton = _cancel;

        _search.TextChanged += (_, _) => Fill(null);
        _list.SelectedIndexChanged += (_, _) => Picked();
        _list.DoubleClick += (_, _) => { if (_ok.Enabled) _ok.PerformClick(); };
        foreach (var rb in new[] { _trade, _copy, _table }) rb.CheckedChanged += (_, _) => Picked();
        _mine.SelectedIndexChanged += (_, _) => Picked();
        _theirs.SelectedIndexChanged += (_, _) => Picked();
        _ok.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        _cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Theme.Apply(this);
        Fill(preselect);
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); _search.Focus(); }

    void Fill(CharacterSchedule? select)
    {
        string q = _search.Text.Trim();
        select ??= (_list.SelectedItem as Item)?.S;
        // the character itself is offered too: its own tables can trade with each other
        var items = _all.Where(s => !s.InPack || s == select || q.Length > 0)
            .Where(s => q.Length == 0 || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.HasClock).ThenBy(s => s.Name, StringComparer.Ordinal).Select(s => new Item(s)).ToArray();
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Items.AddRange(items);
        _list.EndUpdate();
        if (select != null) _list.SelectedItem = items.FirstOrDefault(i => i.S == select);
        Picked();
    }

    bool _busy;

    void Picked()
    {
        if (_busy) return;
        _busy = true;
        try { Recompute(); } finally { _busy = false; }
    }

    void Recompute()
    {
        Other = (_list.SelectedItem as Item)?.S;
        bool self = Other == _current;
        if (self && !_table.Checked) _table.Checked = true;
        _trade.Enabled = _copy.Enabled = !self;
        _mine.Enabled = _theirs.Enabled = _table.Checked;
        object? keep = _theirs.SelectedItem;
        _theirs.Items.Clear();
        if (Other != null) foreach (var t in Other.Tables) _theirs.Items.Add(t.Label);
        if (_theirs.Items.Count > 0) _theirs.SelectedIndex = Math.Max(0, keep == null ? (self && _theirs.Items.Count > 1 ? 1 : 0) : _theirs.Items.IndexOf(keep));
        Choice = _table.Checked ? Kind.TradeTable : _copy.Checked ? Kind.CopyFrom : Kind.Trade;
        var d = Decide(_current, Other, Choice, _mine.SelectedIndex, _theirs.SelectedIndex);
        MineTable = d.MineTable; TheirTable = d.TheirTable;
        _ok.Enabled = d.CanSwap;
        _ok.Text = Choice == Kind.CopyFrom ? "Copy" : "Swap";
        _summary.Text = d.Summary;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // the combos are read once more: the last change may not have gone through Picked
        if (DialogResult == DialogResult.OK)
        {
            var d = Decide(_current, Other, Choice, _mine.SelectedIndex, _theirs.SelectedIndex);
            MineTable = d.MineTable; TheirTable = d.TheirTable;
            if (!d.CanSwap) { DialogResult = DialogResult.None; e.Cancel = true; }
        }
        base.OnFormClosing(e);
    }
}
