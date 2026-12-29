using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;
using Choice = OotModStudio.Import.Swap.ModelColours.Choice;
using Shift = OotModStudio.Import.Swap.ModelColours.Shift;

namespace OotModStudio.Gui;

/// Characters › Equipment › Colours: a pick of what to colour (eyes, hair, skin, an outfit part), sliders with
/// number boxes, resets, Undo and Save. The window reads the model, moves the preview and saves; this panel only holds and
/// shows the choice. Sizes come from L and S.
public sealed class ColourPanel : Panel
{
    /// A part in the pick: its key and its name in words.
    public sealed record Group(string Key, string Words) { public override string ToString() => Words; }

    sealed class Row
    {
        public readonly Label Name;
        public readonly AttachSlider Slider;
        public readonly NumericUpDown Box;
        public Row(string name, int min, int max, int origin, bool percent)
        {
            Name = new() { Text = name, AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
            Slider = new() { Minimum = min, Maximum = max, Value = origin, Origin = origin, Percent = percent, AccessibleName = name };
            Box = new() { Minimum = min, Maximum = max, Value = origin, AccessibleName = name + " (number)", TextAlign = HorizontalAlignment.Right };
        }
        public void Set(int v) { Slider.Value = v; Box.Value = v; }
        public IEnumerable<Control> All => [Name, Slider, Box];
    }

    readonly Label _heading = new() { Text = "Colours", AutoSize = false, UseMnemonic = false, Font = Theme.UiFont(9.5f, FontStyle.Bold) };
    public readonly ComboBox Pick = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "What to colour", FormattingEnabled = true };
    readonly Row _tone = new("Skin tone", -100, 100, 0, false);
    readonly Row _hue = new("Hue", -180, 180, 0, false), _sat = new("Saturation", 0, 200, 100, true), _bright = new("Brightness", 0, 200, 100, true);
    public readonly Button More = new() { Text = "More", AccessibleName = "More skin sliders" };
    public readonly Button ResetPart = new() { Text = "Reset part" }, ResetAll = new() { Text = "Reset all" }, Undo = new() { Text = "Undo", Enabled = false }, SaveButton = new() { Text = "Save", Enabled = false, Tag = "primary" };
    readonly Label _note = new() { AutoSize = false, UseMnemonic = false, Tag = "muted" };
    bool _setting, _more;

    public Choice Choice { get; private set; } = new();
    /// A slider moved or a reset: the choice changed.
    public event Action? Changed;
    /// Another part picked.
    public event Action? PartChanged;

    public ColourPanel()
    {
        Controls.AddRange([_heading, Pick, More, ResetPart, ResetAll, Undo, SaveButton, _note]);
        foreach (var r in Rows)
        {
            Controls.AddRange([.. r.All]);
            r.Slider.ValueChanged += () => Moved(r, r.Slider.Value);
            r.Box.ValueChanged += (_, _) => Moved(r, (int)r.Box.Value);
        }
        Pick.SelectedIndexChanged += (_, _) => { if (_setting) return; ShowValues(); PartChanged?.Invoke(); };
        More.Click += (_, _) => { _more = !_more; ShowValues(); };
        ResetPart.Click += (_, _) =>
        {
            if (Picked is not { } g) return;
            var c = Choice.Copy(); c.Set(g.Key, Shift.None); if (g.Key == ModelColours.Skin) c.Tone = 0;
            Apply(c);
        };
        ResetAll.Click += (_, _) => Apply(new Choice());
    }

    Row[] Rows => [_tone, _hue, _sat, _bright];
    public Group? Picked => Pick.SelectedItem as Group;
    internal IReadOnlyList<Group> Groups => [.. Pick.Items.Cast<Group>()];

    void Apply(Choice c)
    {
        if (c.Same(Choice)) return;
        Choice = c;
        ShowValues();
        Changed?.Invoke();
    }

    void Moved(Row r, int value)
    {
        if (_setting || Picked is not { } g) return;
        var c = Choice.Copy();
        if (r == _tone) c.Tone = value;
        else
        {
            var s = c.Of(g.Key);
            c.Set(g.Key, r == _hue ? s with { Hue = value } : r == _sat ? s with { Saturation = value } : s with { Brightness = value });
        }
        _setting = true; try { r.Set(value); } finally { _setting = false; }
        if (c.Same(Choice)) return;
        Choice = c;
        Changed?.Invoke();
    }

    /// The parts of another model and its choice (no event); the pick stays when the part is still there.
    public void Show(IReadOnlyList<Group> groups, Choice choice)
    {
        var keep = Picked?.Key;
        Choice = choice.Copy();
        _setting = true;
        try
        {
            Pick.Items.Clear();
            foreach (var g in groups) Pick.Items.Add(g);
            if (groups.Count > 0) Pick.SelectedItem = groups.FirstOrDefault(g => g.Key == keep) ?? groups[0];
        }
        finally { _setting = false; }
        ShowValues();
    }

    /// Puts a choice back (Undo), with the event.
    public void Restore(Choice c) => Apply(c.Copy());

    /// The picked part's numbers and which rows it has.
    void ShowValues()
    {
        var key = Picked?.Key;
        bool skin = key == ModelColours.Skin, shifts = key != null && (!skin || _more);
        _setting = true;
        try
        {
            var s = key == null ? Shift.None : Choice.Of(key);
            _tone.Set(Choice.Tone); _hue.Set(s.Hue); _sat.Set(s.Saturation); _bright.Set(s.Brightness);
        }
        finally { _setting = false; }
        foreach (var c in _tone.All) c.Visible = skin;
        foreach (var r in new[] { _hue, _sat, _bright }) foreach (var c in r.All) c.Visible = shifts;
        More.Visible = skin;
        More.Text = _more ? "Less" : "More";
        PerformLayout();
    }

    /// The sliders that show (the guide points at them).
    internal Guide.GuideSpot? SlidersSpot => Guide.GuideSpot.Around([.. Rows.Where(r => r.Slider.Visible).SelectMany(r => r.All)]);

    /// What the save writes, what a part can't do, why something is left out.
    public string NoteText { get => _note.Text; set { if (_note.Text == value) return; _note.Text = value; PerformLayout(); } }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); PerformLayout(); }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int l = Metrics.L(this), s = Metrics.S(this), w = ClientSize.Width, y = s, row = l + s, bh = Metrics.ButtonH(this);
        _heading.SetBounds(0, y, w, l + s / 2); y += l + s;
        Pick.SetBounds(0, y, Math.Min(w, 16 * l), Pick.PreferredHeight); y += Pick.PreferredHeight + s / 2;
        bool skin = Picked?.Key == ModelColours.Skin;
        int nameW = 6 * l, boxW = 4 * l, sliderW = Math.Max(4 * l, w - nameW - boxW - s);
        void Put(Row r)
        {
            r.Name.SetBounds(0, y, nameW, row);
            r.Slider.SetBounds(nameW, y, sliderW, row);
            r.Box.SetBounds(nameW + sliderW + s, y + Math.Max(0, (row - r.Box.PreferredHeight) / 2), boxW, r.Box.PreferredHeight);
            y += row;
        }
        if (skin) { Put(_tone); More.SetBounds(0, y, 4 * l, bh); y += bh + s / 2; }
        if (Picked != null && (!skin || _more)) { Put(_hue); Put(_sat); Put(_bright); }
        y += s / 2;
        int x = 0;
        foreach (var b in new[] { ResetPart, ResetAll, Undo, SaveButton })
        {
            int bw = Math.Max(b.PreferredSize.Width, 4 * l);
            if (x > 0 && x + bw > w) { x = 0; y += bh + s / 2; }
            b.SetBounds(x, y, bw, bh); x += bw + s / 2;
        }
        y += bh + s / 2;
        int nh = _note.Text.Length == 0 ? 0 : Math.Max(l, TextRenderer.MeasureText(_note.Text, _note.Font, new Size(Math.Max(1, w), 0), TextFormatFlags.WordBreak).Height);
        _note.SetBounds(0, y, w, nh); if (nh > 0) y += nh + s;
        if (Height != y) Height = y;
    }
}
