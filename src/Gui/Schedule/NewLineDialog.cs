using OotModStudio.Dialogue;

namespace OotModStudio.Gui.Schedule;

/// Asks for the label of a new line (pre-filled with the next free name of the file's pattern). For a character
/// placed somewhere new it first asks where the line is said: at one of those places (lines of its own there, the
/// default: a line no conversation uses is never shown in the game), or nowhere yet (a label in the file only).
internal sealed class NewLineDialog : Form
{
    readonly ComboBox _where = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly IReadOnlyList<(string Key, string Title)> _places;
    /// The place the line is said at (its section's key), or null: a new label in the file.
    public string? PlaceKey => _places.Count > 0 && _where.SelectedIndex >= 0 && _where.SelectedIndex < _places.Count ? _places[_where.SelectedIndex].Key : null;
    public const string Nowhere = "Nowhere yet: a new label in the file (no conversation says it)";
    readonly TextBox _label = new() { BorderStyle = BorderStyle.FixedSingle };
    readonly CheckBox _copy = new() { AutoSize = true };
    readonly Label _problem = new() { Tag = "warn", AutoEllipsis = true };
    readonly Button _ok = new() { Text = "Add line", Tag = "primary", DialogResult = DialogResult.OK };
    readonly Button _cancel = new() { Text = "Cancel", DialogResult = DialogResult.Cancel };
    readonly DialogueStore _store;
    readonly string _file;

    public string LabelText => _label.Text.Trim();
    public bool Copy => _copy.Checked;

    public NewLineDialog(DialogueStore store, string file, DialogueLine? selected, IReadOnlyList<(string Key, string Title)>? places = null)
    {
        _store = store; _file = file; _places = places ?? [];
        Text = "New line";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = Theme.UiFont(9.5f);
        ClientSize = new Size(440, 176);
        string shortFile = file.EndsWith(".msbt", StringComparison.Ordinal) ? file[..^5] : file;
        var intro = new Label { Text = $"Label of the new line in {shortFile}", AutoEllipsis = true, Bounds = new Rectangle(14, 12, 412, 20) };
        _label.Bounds = new Rectangle(14, 36, 412, 24);
        _label.Text = store.NextLabel(file, selected != null && selected.File == file ? selected.Label : null);
        _copy.Location = new Point(14, 68);
        _copy.Text = selected != null ? $"Start with a copy of {selected.Label}'s text" : "Start with a copy of the selected line";
        _copy.Enabled = selected != null;
        _problem.Bounds = new Rectangle(14, 94, 412, 36);
        var note = new Label { Tag = "muted", Text = "Letters, digits and underscores.", Bounds = new Rectangle(14, 94, 412, 36) };
        _ok.Bounds = new Rectangle(232, 136, 96, 28);
        _cancel.Bounds = new Rectangle(334, 136, 92, 28);
        Controls.AddRange([intro, _label, _copy, _problem, note, _ok, _cancel]);
        if (_places.Count > 0)
        {
            // "Where is it said?" above the rest, which moves down
            int dy = 58;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + dy);
            foreach (Control c in Controls) c.Top += dy;
            var ask = new Label { Text = "Where is it said?", Bounds = new Rectangle(14, 12, 412, 20) };
            _where.Bounds = new Rectangle(14, 34, 412, 24);
            foreach (var (_, title) in _places) _where.Items.Add(title.Replace("  ·  Experimental", ""));
            _where.Items.Add(Nowhere);
            _where.SelectedIndex = 0;
            Controls.AddRange([ask, _where]);
            _where.SelectedIndexChanged += (_, _) => Check();
        }
        AcceptButton = _ok; CancelButton = _cancel;
        _label.TextChanged += (_, _) => Check();
        void Check()
        {
            // a line said at a place is named by the place's lines (the next free Talk_nn): no label to type
            bool atPlace = PlaceKey != null;
            intro.Enabled = !atPlace;
            _label.Enabled = !atPlace;
            _copy.Enabled = !atPlace && selected != null;
            if (atPlace) { _problem.Visible = false; note.Visible = true; note.Text = "Said when the character is talked to there; everywhere else it keeps its usual talk."; _ok.Enabled = true; return; }
            note.Text = "Letters, digits and underscores.";
            string? p = _store.LabelProblem(_file, LabelText);
            _problem.Text = p ?? "";
            _problem.Visible = p != null;
            note.Visible = p == null;
            _ok.Enabled = p == null;
        }
        Theme.Apply(this);
        Check();
        Shown += (_, _) => { _label.Focus(); _label.SelectAll(); };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Font.Dispose();
        base.Dispose(disposing);
    }
}
