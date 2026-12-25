using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// "Add a step at 15:00": the small box over the timeline a double-click (or its "+") opens. What plays, until when, and
/// what happens to the step that was there; Enter adds it, Esc closes it. It only asks: the panel makes the edit.
internal sealed class AddStepPanel : Panel
{
    readonly Label _title = new() { Tag = "gold", Font = Theme.TitleFont(11f), AutoSize = true, UseMnemonic = false };
    readonly Label _playsL = new() { Text = "Plays", Tag = "muted", AutoSize = true }, _untilL = new() { Text = "Until", Tag = "muted", AutoSize = true };
    readonly ComboBox _plays = new() { DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
    readonly ComboBox _until = new() { DropDownStyle = ComboBoxStyle.DropDown };
    readonly Label _note = new() { Tag = "muted", AutoEllipsis = true, UseMnemonic = false };
    readonly Button _add = new() { Text = "Add step", AutoSize = true, Tag = "primary" }, _cancel = new() { Text = "Cancel", AutoSize = true };
    string _was = "";

    public (string Schedule, int Table) Target { get; private set; }
    public int Start { get; private set; }
    int _end;
    /// Add was pressed: what plays, and for how many minutes.
    public event Action<string, int>? Accepted;

    public AddStepPanel()
    {
        Visible = false;
        AccessibleName = "Add a step";
        Controls.AddRange([_title, _playsL, _plays, _untilL, _until, _note, _cancel, _add]);
        _add.Click += (_, _) => Accept();
        _cancel.Click += (_, _) => Hide();
        _plays.TextChanged += (_, _) => Check();
        _until.TextChanged += (_, _) => Check();
        Paint += (_, e) => { using var p = new Pen(Theme.GoldSolid); e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1); };
    }

    /// Asks about a new step at a minute of a day, inside the step <paramref name="over"/>. names: what the character can
    /// play; was: the step there now, in words.
    public void Ask((string Schedule, int Table) target, int start, Segment over, IEnumerable<object> names, string was)
    {
        Target = target; Start = start; _was = was;
        _end = start + (over.Start + over.Minutes - start) % Timeline.Day;
        if (_end <= start) _end += Timeline.Day;
        _title.Text = $"Add a step at {ScheduleEntry.Clock(start)}";
        _plays.Items.Clear();
        _plays.Items.AddRange(names.ToArray());
        _plays.Text = "";
        _until.Items.Clear();
        for (int m = (start / 30 + 1) * 30; m < _end; m += 30) _until.Items.Add(ScheduleEntry.Clock(m % Timeline.Day));
        _until.Items.Add(ScheduleEntry.Clock(_end % Timeline.Day));
        _until.Text = ScheduleEntry.Clock(Math.Min(start + 60, _end) % Timeline.Day);
        Lay();
        Check();
        Show();
        BringToFront();
        _plays.Focus();
    }

    /// How long the step would be; null: the time is not one inside the step.
    int? Minutes()
    {
        int at;
        try { at = ScheduleCli.ParseClock(_until.Text.Trim()); } catch (Exception e) when (e is FormatException or ArgumentException or OverflowException) { return null; }
        int m = ((at - Start) % Timeline.Day + Timeline.Day) % Timeline.Day;
        if (m == 0) m = Timeline.Day;
        return Start + m <= _end ? m : null;
    }

    void Check()
    {
        int? m = Minutes();
        _add.Enabled = m != null && _plays.Text.Trim().Length > 0 && !_plays.Text.StartsWith('─');
        _note.Text = _plays.Text.Trim().Length == 0 ? "Pick what plays." : m is not { } len ? $"Pick a time up to {ScheduleEntry.Clock(_end % Timeline.Day)}, when the next step starts."
            : Start + len >= _end ? $"{_was} then ends at {ScheduleEntry.Clock(Start)}." : $"{_was} goes on at {ScheduleEntry.Clock((Start + len) % Timeline.Day)}.";
    }

    void Lay()
    {
        int s = Shell2.Metrics.S(this), line = _plays.PreferredHeight + s, x = 2 * s, y = 2 * s;
        int w = Math.Max(Shell2.Metrics.Lines(this, 18), 340);
        _title.Location = new Point(x, y); y += _title.PreferredHeight + s;
        int lw = Math.Max(_playsL.PreferredWidth, _untilL.PreferredWidth) + 2 * s;
        _playsL.Location = new Point(x, y + 3); _plays.SetBounds(x + lw, y, w - 2 * x - lw, _plays.PreferredHeight); y += line;
        _untilL.Location = new Point(x, y + 3); _until.SetBounds(x + lw, y, Shell2.Metrics.Px(this, 84), _until.PreferredHeight); y += line;
        _note.SetBounds(x, y, w - 2 * x, Font.Height + 4); y += Font.Height + 4 + s;
        var add = _add.GetPreferredSize(Size.Empty); var cancel = _cancel.GetPreferredSize(Size.Empty);
        _add.SetBounds(w - x - add.Width, y, add.Width, add.Height);
        _cancel.SetBounds(_add.Left - s - cancel.Width, y, cancel.Width, add.Height);
        Size = new Size(w, y + add.Height + 2 * s);
    }

    void Accept()
    {
        if (!_add.Enabled || Minutes() is not { } m) return;
        string plays = _plays.Text.Trim();
        Hide();
        Accepted?.Invoke(plays, m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (_plays.DroppedDown || _until.DroppedDown) return base.ProcessCmdKey(ref msg, key);
        if (key == Keys.Escape) { Hide(); return true; }
        if (key == Keys.Enter && !_cancel.Focused) { Accept(); return true; }
        return base.ProcessCmdKey(ref msg, key);
    }

    // tests
    internal string TitleText => _title.Text;
    internal string NoteText => _note.Text;
    internal void Fill(string plays, string until) { _plays.Text = plays; _until.Text = until; }
    internal bool Press() { bool can = _add.Enabled; Accept(); return can; }
}
