using OotModStudio.Gui.Shell2;
using OotModStudio.Import;

namespace OotModStudio.Gui;

/// ↻: the models that will be made again, where each one's file was found, and a way to say where a missing one is.
public sealed class ReimportDialog : FooterDialog
{
    readonly CheckedListBox _list = new() { CheckOnClick = true, IntegralHeight = false, HorizontalScrollbar = true };
    readonly Label _text = new() { AutoSize = false, UseMnemonic = false };
    readonly Button _go, _choose, _look;
    readonly List<ReimportPlan.Item> _items;
    readonly Func<string, string> _name;
    bool _filling;

    /// The models ticked, when the answer was yes.
    public IReadOnlyList<ReimportPlan.Item> Picked => [.. _items.Where((x, i) => x.Ready && _list.GetItemChecked(i))];
    internal CheckedListBox List => _list;
    internal Button Go => _go;
    internal string Said => _text.Text;

    /// <param name="name">what a model is called (its romfs path given)</param>
    /// <param name="pickFile">asks for one file; the choices (when several fit) may be empty</param>
    /// <param name="look">asks for a folder and looks again: the whole list, or null when cancelled</param>
    public ReimportDialog(List<ReimportPlan.Item> items, Func<string, string> name, Func<ReimportPlan.Item, string?> pickFile, Func<IWin32Window, Task<List<ReimportPlan.Item>?>> look)
    {
        // missing files first: they are what needs an answer
        _items = [.. items.OrderBy(x => x.Ready)]; _name = name; Text = "Reimport models";
        Stack(46, (_text, 4), (_list, Math.Clamp(items.Count + 1, 4, 14) * 1.3));
        _go = AddButton("Reimport", primary: true); _go.DialogResult = DialogResult.OK; AcceptButton = _go;
        var cancel = AddButton("Cancel"); cancel.DialogResult = DialogResult.Cancel; CancelButton = cancel;
        _choose = AddButton("Choose file…", () =>
        {
            int i = _list.SelectedIndex; if (i < 0 || _items[i].Source == null) return;
            if (pickFile(_items[i]) is not { } f) return;
            _items[i] = _items[i] with { Source = new(f, SourceFinder.Place.Folder, []) }; Fill(i);
        });
        _look = AddButton("Look in a folder…");
        _look.Click += async (_, _) =>
        {
            _look.Enabled = _go.Enabled = false;
            try { if (await look(this) is { } again && !IsDisposed) { var before = _items.ToList(); _items.Clear(); _items.AddRange(again.Select(n => before.FirstOrDefault(b => b.Ready && b.Folder == n.Folder && b.Target == n.Target) ?? n).OrderBy(x => x.Ready)); Fill(0); } }
            finally { if (!IsDisposed) { _look.Enabled = true; Count(); } }
        };
        _list.SelectedIndexChanged += (_, _) => Count();
        _list.ItemCheck += (_, e) => { if (!_filling && !_items[e.Index].Ready) e.NewValue = CheckState.Unchecked; if (IsHandleCreated && !_filling) BeginInvoke(Count); };
        Fill(0);
    }

    void Fill(int select)
    {
        var off = _list.Items.Count == _items.Count ? Enumerable.Range(0, _items.Count).Where(i => !_list.GetItemChecked(i) && _list.Items[i] is Row { Ready: true }).ToHashSet() : [];
        _filling = true; _list.Items.Clear();
        for (int i = 0; i < _items.Count; i++) _list.Items.Add(new Row(Line(_items[i]), _items[i].Ready), _items[i].Ready && !off.Contains(i));
        _filling = false; if (_items.Count > 0) _list.SelectedIndex = Math.Min(select, _items.Count - 1); Count();
    }

    sealed record Row(string Text, bool Ready) { public override string ToString() => Text; }

    string Line(ReimportPlan.Item x)
    {
        string who = $"{x.Mod}: {_name(x.Target)}", file = Path.GetFileName(x.Settings?.Source ?? "");
        return x.Source is not { } s ? $"{who}, from the game" : s.File != null ? $"{who}, from {Path.GetFileName(s.File)} ({s.Where})"
             : s.Choices.Count == 1 ? $"⚠ {who}: {Path.GetFileName(s.Choices[0])} in {Path.GetFileName(Path.GetDirectoryName(s.Choices[0]))} could be it, choose the file" : s.Choices.Count > 1 ? $"⚠ {who}: {s.Choices.Count} different files could be {(file.Length > 0 ? file : "its source")}" : $"⚠ {who}: {(file.Length > 0 ? file : "its file")} not found";
    }

    void Count()
    {
        if (IsDisposed) return;
        int n = Picked.Count, gone = _items.Count(x => !x.Ready);
        _text.Text = (gone == 0 ? "The files for every model were found." : gone == 1 ? "1 model's file wasn't found for certain. Select it and choose its file, or look in a folder. Without a file it is left as it is." : $"{gone} models' files weren't found for certain. Select one and choose its file, or look in a folder. Without a file they are left as they are.")
            + " Each ticked model is made again with this version of the app and the choices you made when you imported it. Changes made to these models afterwards are replaced; the files as they are now go to the mod's backups.";
        _go.Text = n == 1 ? "Reimport 1 model" : $"Reimport {n} models"; _go.Enabled = n > 0;
        _look.Visible = gone > 0; _choose.Enabled = _list.SelectedIndex is >= 0 and var i && i < _items.Count && _items[i].Source != null;
    }
}
