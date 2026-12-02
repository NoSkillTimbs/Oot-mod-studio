using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

/// The Mods tab preview's model picker, a row under the caption: ‹ [the model's name ▾] › 2 of 7. It lists every model
/// the selected mod changes or adds (<see cref="ModModelChoices"/>); the arrows step through them (stopping at the
/// ends), the dropdown jumps to any. Hidden when the mod has fewer than two models (the caption names the one there is).
/// It only says which model was picked (<see cref="Picked"/>); the form loads it.
public sealed class ModModelPicker : Panel
{
    readonly Button _back = new() { Text = "‹", AccessibleName = "Previous model", FlatStyle = FlatStyle.Flat, Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, TabStop = true };
    readonly Button _next = new() { Text = "›", AccessibleName = "Next model", FlatStyle = FlatStyle.Flat, Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, TabStop = true };
    readonly ComboBox _list = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Model shown in the preview", IntegralHeight = false, MaxDropDownItems = 16 };
    readonly Label _count = new() { AutoSize = true, Tag = "muted", UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
    IReadOnlyList<ModModelChoice> _choices = [];
    bool _filling;

    public ModModelPicker()
    {
        Dock = DockStyle.Bottom;
        BackColor = Color.Transparent;
        Visible = false;
        Controls.AddRange([_back, _list, _next, _count]);
        _back.Click += (_, _) => Step(-1);
        _next.Click += (_, _) => Step(+1);
        _list.SelectedIndexChanged += (_, _) => { if (!_filling && _list.SelectedIndex >= 0 && _list.SelectedIndex != Index) Pick(_list.SelectedIndex); };
        Ui.Tip(_back, "Previous model this mod changes");
        Ui.Tip(_next, "Next model this mod changes");
        Ui.Tip(_list, "Which of the mod's models the preview shows");
    }

    /// Every model offered, in the list's order.
    public IReadOnlyList<ModModelChoice> Choices => _choices;

    /// The model shown (-1: none).
    public int Index { get; private set; } = -1;

    public ModModelChoice? Current => Index >= 0 && Index < _choices.Count ? _choices[Index] : null;

    /// The user picked another model (an arrow, the dropdown, or <see cref="Pick"/>).
    public event Action<ModModelChoice>? Picked;

    /// A mod's models, <paramref name="index"/> shown; nothing is raised. Hidden when there are fewer than two.
    public void Show(IReadOnlyList<ModModelChoice> choices, int index)
    {
        _choices = choices;
        Index = choices.Count == 0 ? -1 : Math.Clamp(index, 0, choices.Count - 1);
        _filling = true;
        try
        {
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var c in choices) _list.Items.Add(c);
            _list.SelectedIndex = Index;
            _list.EndUpdate();
        }
        finally { _filling = false; }
        Visible = choices.Count > 1;
        Sync();
    }

    /// Shows the model at <paramref name="index"/> and says so (<see cref="Picked"/>); the same one again does nothing.
    public void Pick(int index)
    {
        if (index < 0 || index >= _choices.Count || index == Index) { Sync(); return; }
        Index = index;
        Sync();
        Picked?.Invoke(_choices[index]);
    }

    /// One model back or forward, stopping at the ends.
    public void Step(int by) => Pick(Math.Clamp(Index + by, 0, Math.Max(0, _choices.Count - 1)));

    /// "2 of 7".
    public string CountText => _choices.Count == 0 ? "" : $"{Index + 1} of {_choices.Count}";

    void Sync()
    {
        if (_list.SelectedIndex != Index) { _filling = true; try { _list.SelectedIndex = Index; } finally { _filling = false; } }
        _back.Enabled = Index > 0;
        _next.Enabled = Index >= 0 && Index < _choices.Count - 1;
        _count.Text = CountText;
        PerformLayout();
    }

    // ------------------------------------------------------------------ sizes from the font (Metrics), set in OnLayout only

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int l = Metrics.L(this), s = Metrics.S(this);
        int h = Math.Max(_list.PreferredHeight, Metrics.Lines(this, 1.75));
        int rowH = h + s;
        if (Height != rowH) { Height = rowH; return; }   // the frame lays out again (its oval keeps clear of this row)
        int btn = h;
        int countW = TextRenderer.MeasureText($"{_choices.Count} of {_choices.Count}", _count.Font).Width + s;
        int room = Math.Max(0, ClientSize.Width - 2 * btn - countW - 4 * s);
        int listW = Math.Max(Math.Min(10 * l, room), Math.Min(26 * l, room));
        int total = btn + s / 2 + listW + s / 2 + btn + s + countW;
        int x = Math.Max(0, (ClientSize.Width - total) / 2), y = (rowH - h) / 2;
        _back.Bounds = new Rectangle(x, y, btn, h); x += btn + s / 2;
        _list.Bounds = new Rectangle(x, y + (h - _list.Height) / 2, listW, _list.Height); _list.DropDownWidth = Math.Max(listW, Math.Min(36 * l, DropDownWidthWanted()));
        x += listW + s / 2;
        _next.Bounds = new Rectangle(x, y, btn, h); x += btn + s;
        _count.Location = new Point(x, y + (h - _count.Height) / 2);
    }

    int DropDownWidthWanted()
    {
        int w = 0;
        foreach (var c in _choices) w = Math.Max(w, TextRenderer.MeasureText(c.Name, _list.Font).Width);
        return w + SystemInformation.VerticalScrollBarWidth + Metrics.S(this) * 2;
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); PerformLayout(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); }
}
