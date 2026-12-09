using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// The Changes rail (day sheet R6, P19/P20): opened from "● N pending ▾", folded the rest of the time. Two views
/// (a switch): the waiting changes, listing every change Save will write, each with its kind, its plain words, whose it is (and which of the
/// character's location slots), what it is saved by ("Save to &lt;mod&gt;" / "Save text"), Go to and its own Undo (an
/// older one too: refused with the reason when a later change needs it); "What this mod changed" lists what the working
/// mod changes for the character shown. Esc or ✕ folds it back into the button.
public sealed class ChangesRail : Panel
{
    readonly Label _title = new() { Text = "CHANGES", Dock = DockStyle.Top, Height = 26, TextAlign = ContentAlignment.BottomLeft, Font = Theme.TitleFont(9f), Tag = "gold" };
    readonly Button _close = new() { Text = "✕", Width = 28, Height = 24, Dock = DockStyle.Right };
    /// Off: the changes waiting for Save; on: what the working mod changes for the character shown (a switch, not a third
    /// level of tabs).
    readonly ToggleField _view = new("What this mod changed") { Dock = DockStyle.Top };
    readonly Label _note = new() { Dock = DockStyle.Top, Height = 36, Tag = "muted", AutoEllipsis = true, UseMnemonic = false };
    readonly FlowLayoutPanel _list = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    readonly Label _result = new() { Dock = DockStyle.Bottom, Height = 40, Tag = "muted", AutoEllipsis = true, UseMnemonic = false };
    readonly Button _shown = new() { Text = "Show written files", AutoSize = true, Dock = DockStyle.Bottom, Visible = false };
    readonly OwnedToolTip _tips = new();

    /// One row the rail shows (tests read them): its kind, words, whose (slot), what saves it, and whether its Undo
    /// can run now (null) or why not.
    public sealed record RailRow(string Kind, string Words, string Who, string SavedBy, string? Key, string? UndoBlocked, PendingEntry? Entry);

    IReadOnlyList<RailRow> _rows = [];
    internal IReadOnlyList<RailRow> Rows => _rows;
    internal string Note => _note.Text;
    internal string Result => _result.Text;
    internal int View { get => _view.Checked ? 1 : 0; set => _view.Checked = value == 1; }

    /// Asks the tab: the pending list, the working mod's name, the slot words of a character (null: one slot),
    /// what this mod changed for the character shown (words and a go-to key each), Go to, and an undo of one entry.
    public required Func<PendingChanges> Pending { get; init; }
    public required Func<string?> WorkingMod { get; init; }
    public Func<PendingEntry, string?>? SlotOf { get; init; }
    public Func<(string Who, IReadOnlyList<(string Words, string? Key)> Items, string Covers)?>? ModChanged { get; init; }
    public required Action<string> GoTo { get; init; }
    public required Func<PendingEntry, UndoOutcome?> UndoOne { get; init; }
    public event Action? Closed;
    public Func<string?>? WrittenFolder { get; init; }
    public Action? ShowWritten { get; init; }

    public ChangesRail()
    {
        Padding = new Padding(10, 4, 6, 6);
        var head = new Panel { Dock = DockStyle.Top, Height = 26 };
        head.Controls.Add(_title);
        head.Controls.Add(_close);
        _list.SizeChanged += (_, _) => FitRows();
        Controls.Add(_list);
        Controls.Add(_note);
        Controls.Add(_view);
        Controls.Add(head);
        Controls.Add(_result);
        Controls.Add(_shown);
        _close.Click += (_, _) => Closed?.Invoke();
        _view.CheckedChanged += (_, _) => Refresh();
        _shown.Click += (_, _) => ShowWritten?.Invoke();
        _tips.SetToolTip(_close, "Fold the list back into its button (Esc)");
        Paint += (_, e) => { using var p = new Pen(Theme.Mix(Theme.Back, Theme.Gold, .35f)); e.Graphics.DrawLine(p, 0, 0, 0, Height); };
    }

    protected override void Dispose(bool disposing) { if (disposing) _tips.Dispose(); base.Dispose(disposing); }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Closed?.Invoke(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// Fills the rail again from the pending list (or the mod's changes).
    public new void Refresh()
    {
        if (IsDisposed) return;
        _list.SuspendLayout();
        foreach (Control c in _list.Controls.Cast<Control>().ToList()) { _list.Controls.Remove(c); c.Dispose(); }
        if (!_view.Checked) FillWaiting(); else FillModChanged();
        Theme.Apply(_list);
        _list.ResumeLayout();
        FitRows();
        string? folder = WrittenFolder?.Invoke();
        _shown.Visible = folder != null;
    }

    void FillWaiting()
    {
        var pending = Pending();
        string? mod = WorkingMod();
        var entries = pending.Entries;
        _rows = entries.Select(e => new RailRow(PendingChanges.KindWord(e.Kind), e.Description,
            e.Character == null ? "several characters" : PeopleNames.Name(e.Character) + (SlotOf?.Invoke(e) is { } slot ? " — " + slot : ""),
            PendingChanges.SavedBy(e, mod), e.Key,
            !e.CanUndo ? "kept from before: Save writes it" : pending.Blocker(e), e)).ToList();
        _note.Text = entries.Count == 0 ? "Nothing is waiting to be saved." : $"{entries.Count} change{(entries.Count == 1 ? "" : "s")} wait for Save, newest last. Each has its own Undo.";
        foreach (var r in _rows) _list.Controls.Add(Row(r));
    }

    void FillModChanged()
    {
        var m = ModChanged?.Invoke();
        if (m is not { } mc) { _rows = []; _note.Text = "Choose a character."; return; }
        _note.Text = $"What {mc.Covers} changes for {mc.Who}:";
        _rows = mc.Items.Select(i => new RailRow("Mod", i.Words, mc.Who, "already in the mod", i.Key, "it is in the mod's files, not a waiting change", null)).ToList();
        if (_rows.Count == 0) { _list.Controls.Add(new Label { Text = "Nothing: the game's own files decide this character's day.", AutoSize = true, Tag = "muted", Margin = new Padding(0, 6, 0, 0) }); return; }
        foreach (var r in _rows) _list.Controls.Add(Row(r, undo: false));
    }

    Control Row(RailRow r, bool undo = true)
    {
        var card = new Panel { Margin = new Padding(0, 0, 0, 6), Padding = new Padding(8, 4, 6, 4), Tag = r };
        var kind = new Label { Text = r.Kind.ToUpperInvariant(), Dock = DockStyle.Top, Height = 18, Font = Theme.TitleFont(8f), Tag = "gold", UseMnemonic = false };
        var words = new Label { Text = r.Words, Dock = DockStyle.Top, Height = 36, UseMnemonic = false, AutoEllipsis = true };
        var who = new Label { Text = r.Who + "  ·  " + r.SavedBy, Dock = DockStyle.Top, Height = 18, Tag = "muted", UseMnemonic = false, AutoEllipsis = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30, WrapContents = false };
        var go = new Button { Text = "Go to", AutoSize = true, Enabled = r.Key != null };
        go.Click += (_, _) => { if (r.Key != null) GoTo(r.Key); };
        buttons.Controls.Add(go);
        if (undo && r.Entry != null)
        {
            var un = new Button { Text = "Undo", AutoSize = true, Enabled = r.Entry.CanUndo };
            if (r.UndoBlocked != null) _tips.SetToolTip(un, "Can't be undone alone now: " + r.UndoBlocked);
            un.Click += (_, _) =>
            {
                var o = UndoOne(r.Entry);
                _result.Text = o == null ? "" : o.Done ? $"Undone: {o.Entry.Description}." : $"Not undone: \"{o.Entry.Description}\" — {o.Refused}";
                Refresh();
            };
            buttons.Controls.Add(un);
        }
        _tips.SetToolTip(words, r.Words);
        card.Controls.Add(buttons);
        card.Controls.Add(who);
        card.Controls.Add(words);
        card.Controls.Add(kind);
        card.Height = card.Padding.Vertical + kind.Height + words.Height + who.Height + buttons.Height;
        card.Paint += (_, e) => { using var p = new Pen(Theme.Mix(Theme.Surface, Theme.Text, .18f)); e.Graphics.DrawRectangle(p, 0, 0, card.Width - 1, card.Height - 1); };
        return card;
    }

    void FitRows()
    {
        int w = Math.Max(120, _list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4);
        foreach (Control c in _list.Controls) if (c.Width != w) c.Width = w;
    }
}
