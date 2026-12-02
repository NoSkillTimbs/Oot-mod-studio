namespace OotModStudio.Gui.Schedule;

/// The Schedules tab's "Tags" page: every option that can be written inside a line of dialogue, as the game's lines
/// use them, the shown character's first. Double-click or Enter copies the token. Nothing is written anywhere.
public sealed class TagsPanel : UserControl
{
    readonly Studio _studio;
    readonly Func<string?> _modRoot;
    readonly Action<string> _status;
    readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "Search tags (anim, pause, Sad, colour …)" };
    readonly Label _info = new() { Dock = DockStyle.Top, Height = 22, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Tag = "muted" };
    readonly ListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.None };
    DialogueTags? _tags;
    string? _tagsMod;               // the mod whose text _tags was read from ("": the game's own)
    string? _character;
    int _asked;

    /// Puts text on the clipboard (tests replace it).
    internal Action<string> CopyText { get; set; } = Clipboard.SetText;
    /// The language whose lines are scanned.
    public string Language { get; set; } = Dialogue.DialogueStore.DefaultLanguage;

    public TagsPanel(Studio studio, Func<string?> modRoot, Action<string> status)
    {
        _studio = studio; _modRoot = modRoot; _status = status;
        _list.Columns.Add("Write", 190);
        _list.Columns.Add("Here", 46, HorizontalAlignment.Right);
        _list.Columns.Add("In all", 56, HorizontalAlignment.Right);
        _list.Columns.Add("What it does", 300);
        Controls.Add(_list);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 4 });
        Controls.Add(_info);
        Controls.Add(_search);
        _search.TextChanged += (_, _) => Fill();
        _search.KeyDown += (_, e) => { if (e.KeyCode == Keys.Down && _list.Items.Count > 0) { _list.Focus(); _list.Items[0].Selected = true; e.Handled = true; } if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Copy(); } };
        _list.DoubleClick += (_, _) => Copy();
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Copy(); } };
        // the description takes what is left, so the list never scrolls sideways at the lower pane's default size
        _list.Resize += (_, _) => FitColumns();
        _info.Text = "Choose the tab to read the tags the game's dialogue uses.";
        Theme.Apply(this);
        OnTheme();
        Theme.Changed += OnTheme;
    }

    void FitColumns()
    {
        int w = _list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2;
        _list.Columns[0].Width = Math.Clamp(w * 30 / 100, 120, 220);
        _list.Columns[3].Width = Math.Max(80, w - _list.Columns[0].Width - _list.Columns[1].Width - _list.Columns[2].Width);
    }

    void OnTheme() { _list.BackColor = Theme.Surface; _list.ForeColor = Theme.Text; }

    protected override void Dispose(bool disposing) { if (disposing) Theme.Changed -= OnTheme; base.Dispose(disposing); }

    /// The mod whose text is read ("": the game's own). Given the Dialogue page's "Text from" (DialoguePanel.TextSource),
    /// the tags are those of the text they are copied into.
    string ModKey() => _modRoot() is { } m && !string.IsNullOrWhiteSpace(m) ? Path.GetFullPath(m).TrimEnd('\\', '/') : "";

    /// Shows the options for a character (its own lines' tags first). The first call starts the scan; so does
    /// another language, or another mod's text (before, the tags of the first text read stayed whatever was shown).
    public void ShowCharacter(string? character)
    {
        _character = character;
        string mod = ModKey();
        if (_tags != null && _tags.Language == Language && string.Equals(_tagsMod, mod, StringComparison.OrdinalIgnoreCase)) { Fill(); return; }
        int ask = ++_asked;
        _info.Text = $"Reading the {Language} dialogue for its tags…";
        // the answer is brought back to this control's thread by hand: offscreen (pictures, tests) there may be no
        // Windows Forms context for an await to come back to
        DialogueTags.For(_studio, Language, mod.Length == 0 ? null : mod).ContinueWith(t =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                if (IsDisposed || ask != _asked) return;
                if (t.IsFaulted) { _info.Text = "Couldn't read the dialogue: " + t.Exception!.InnerException!.Message; return; }
                _tags = t.Result; _tagsMod = mod;
                Fill();
            });
        }, TaskScheduler.Default);
    }

    /// The options shown now (tests).
    internal IReadOnlyList<TagOption> Shown => _list.Items.Cast<ListViewItem>().Select(i => (TagOption)i.Tag!).ToList();
    internal void Search(string text) => _search.Text = text;
    internal Task Ready => _tags != null && string.Equals(_tagsMod, ModKey(), StringComparison.OrdinalIgnoreCase) ? Task.CompletedTask : DialogueTags.For(_studio, Language, _modRoot());

    void Fill()
    {
        if (_tags == null) return;
        string? file = _character == null ? null : Dialogue.DialogueStore.CharacterFile(_character);
        var all = _tags.Options(file);
        var shown = DialogueTags.Filter(all, _search.Text.Trim()).ToList();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var o in shown)
        {
            var it = new ListViewItem([o.Token, o.Here > 0 ? o.Here.ToString() : "", o.Count.ToString(), o.Description]) { Tag = o };
            if (o.Here > 0) it.ForeColor = Theme.Gold;
            _list.Items.Add(it);
        }
        _list.EndUpdate();
        FitColumns();
        int here = all.Count(o => o.Here > 0);
        _info.Text = $"{all.Count} tags in {_tags.Lines:N0} {_tags.Language} lines" + (_character != null ? $", {here} in this character's (gold, first)" : "") +
                     (shown.Count < all.Count ? $", {shown.Count} shown" : "") + ".  Double-click or Enter: copy.";
    }

    void Copy()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not TagOption o) return;
        try { CopyText(o.Token); _status($"{o.Token} copied — paste it into the line."); }
        catch (Exception e) { _status("Couldn't copy: " + e.Message); }
    }

    /// Copies the option at a row (tests).
    internal void CopyAt(int row) { _list.SelectedIndices.Clear(); _list.SelectedIndices.Add(row); Copy(); }
}
