using OotModStudio.Catalog;

namespace OotModStudio.Gui;

/// A character picked from a list that a search box narrows. Names, not engine names: two characters with the same
/// name are told apart by their model's.
public sealed class CharacterPicker : Panel
{
    readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "Search characters", AccessibleName = "Search characters" };
    readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle, AccessibleName = "Characters" };
    readonly Dictionary<CatalogEntry, string> _which;
    readonly List<CatalogEntry> _all;
    readonly System.Windows.Forms.Timer _settle = new() { Interval = 250 };   // the arrow keys run through the list: the one it stops on counts
    CatalogEntry? _selected;
    bool _filling;

    public CharacterPicker(IReadOnlyList<CatalogEntry> characters)
    {
        _all = [.. characters];
        _which = SwapSourceList.TellApart(_all, _ => null);
        Controls.Add(_list); Controls.Add(_search);
        _list.Format += (_, e) => { if (e.ListItem is CatalogEntry c) e.Value = Says(c); };
        _list.FormattingEnabled = true;
        RoomyRows.Attach(_list, o => (o is CatalogEntry c ? Says(c) : "", ""));
        _search.TextChanged += (_, _) => Fill();
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Down && _list.Items.Count > 0) { _list.Focus(); if (_list.SelectedIndex < 0) _list.SelectedIndex = 0; e.Handled = true; }
            else if (e.KeyCode == Keys.Enter && _list.Items.Count > 0) { Pick((CatalogEntry)_list.Items[Math.Max(0, _list.SelectedIndex)]); e.Handled = e.SuppressKeyPress = true; }
        };
        _list.SelectedIndexChanged += (_, _) => { if (!_filling) { _settle.Stop(); _settle.Start(); } };
        _list.MouseUp += (_, _) => Settle();
        _settle.Tick += (_, _) => Settle();
        Fill();
    }

    /// The user picked another character (a click, Enter, or the list coming to rest on one).
    public event Action<CatalogEntry>? Picked;

    string Says(CatalogEntry c) => _which.TryGetValue(c, out var w) ? $"{c.DisplayName}  ({w})" : c.DisplayName;

    /// The character picked; setting it raises nothing.
    public CatalogEntry? Selected
    {
        get => _selected;
        set
        {
            _selected = value != null && _all.Contains(value) ? value : null;
            if (_selected != null && !_list.Items.Contains(_selected)) _search.Text = "";   // a search that hides it would show none picked
            Show(_selected);
        }
    }

    public bool Has(CatalogEntry c) => _all.Contains(c);
    internal IReadOnlyList<CatalogEntry> Listed => _list.Items.Cast<CatalogEntry>().ToList();
    internal string Search { get => _search.Text; set => _search.Text = value; }

    /// Picks a character as the user does.
    public void Pick(CatalogEntry c)
    {
        _settle.Stop();
        if (c == _selected || !_all.Contains(c)) return;
        Selected = c;
        Picked?.Invoke(c);
    }

    void Settle() { _settle.Stop(); if (_list.SelectedItem is CatalogEntry c) Pick(c); }

    void Show(CatalogEntry? c)
    {
        _filling = true;
        _list.SelectedItem = c;
        _filling = false;
    }

    void Fill()
    {
        _filling = true;
        string f = _search.Text.Trim();
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Items.AddRange(_all.Where(c => f.Length == 0 || Says(c).Contains(f, StringComparison.OrdinalIgnoreCase) || c.Id.Contains(f, StringComparison.OrdinalIgnoreCase)).ToArray<object>());
        _list.EndUpdate();
        _filling = false;
        Show(_selected);
    }

    protected override void Dispose(bool disposing) { if (disposing) _settle.Dispose(); base.Dispose(disposing); }
}
