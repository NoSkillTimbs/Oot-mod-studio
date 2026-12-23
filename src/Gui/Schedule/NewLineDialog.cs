using OotModStudio.Dialogue;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui.Schedule;

/// Asks for the label of a new line (pre-filled with the next free name of the file's pattern). For a character
/// placed somewhere new it first asks where the line is said: at one of those places (lines of its own there, the
/// default: a line no conversation uses is never shown in the game), or nowhere yet (a label in the file only).
internal sealed class NewLineDialog : FooterDialog
{
    readonly ComboBox _where = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly IReadOnlyList<(string Key, string Title)> _places;
    /// The place the line is said at (its section's key), or null: a new label in the file.
    public string? PlaceKey => _places.Count > 0 && _where.SelectedIndex >= 0 && _where.SelectedIndex < _places.Count ? _places[_where.SelectedIndex].Key : null;
    public const string Nowhere = "Nowhere yet: a new label in the file (no conversation says it)";
    readonly TextBox _label = new() { BorderStyle = BorderStyle.FixedSingle };
    readonly CheckBox _copy = new() { AutoSize = true };
    readonly Label _problem = new() { Tag = "warn", AutoEllipsis = true };
    readonly Button _ok, _cancel;
    readonly DialogueStore _store;
    readonly string _file;

    public string LabelText => _label.Text.Trim();
    public bool Copy => _copy.Checked;

    public NewLineDialog(DialogueStore store, string file, DialogueLine? selected, IReadOnlyList<(string Key, string Title)>? places = null)
    {
        _store = store; _file = file; _places = places ?? [];
        Text = "New line";

        string shortFile = file.EndsWith(".msbt", StringComparison.Ordinal) ? file[..^5] : file;
        var intro = new Label { Text = $"Label of the new line in {shortFile}", UseMnemonic = false };
        _label.Text = store.NextLabel(file, selected != null && selected.File == file ? selected.Label : null);

        _copy.Text = selected != null ? $"Start with a copy of {selected.Label}'s text" : "Start with a copy of the selected line";
        _copy.Enabled = selected != null;
        // what is wrong with the label, or what it may be, in the same place
        var note = new Label { Tag = "muted", Text = "Letters, digits and underscores.", Dock = DockStyle.Fill };
        _problem.Dock = DockStyle.Fill;
        var words = new Panel();
        words.Controls.AddRange([_problem, note]);
        List<(Control, double)> rows = [(intro, 0), (_label, 0), (_copy, 0), (words, 2.2)];
        if (_places.Count > 0)
        {
            rows.InsertRange(0, [(new Label { Text = "Where is it said?" }, 0), (_where, 0)]);
            foreach (var (_, title) in _places) _where.Items.Add(title.Replace("  ·  Experimental", ""));
            _where.Items.Add(Nowhere);
            _where.SelectedIndex = 0;
            _where.SelectedIndexChanged += (_, _) => Check();
        }
        Stack(28, [.. rows]);
        _ok = AddButton("Add line", primary: true); _ok.DialogResult = DialogResult.OK;
        _cancel = AddButton("Cancel"); _cancel.DialogResult = DialogResult.Cancel;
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
}
