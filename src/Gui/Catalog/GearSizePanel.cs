using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;

namespace OotModStudio.Gui;

/// Characters › Equipment › Size (2026-12-02): how big each piece the character wears or carries is drawn — the sword,
/// shield and mask attached above and the gauntlets and boots picked above — 50-200 % of its own size. A pick of the
/// pieces, a slider with a number box (whole percents), Reset (100 %) and, for the gauntlets and boots, "Fit to this
/// character" (the smallest size with nothing through). Under them the clip line ("Left forearm through the Golden
/// Gauntlets: 39 mm → 0 mm at 118 %") and what the size changes in game. The window keeps the sizes, moves the preview
/// and saves (with the Position section's Save); this panel only holds and shows them. Sizes come from L and S.
public sealed class GearSizePanel : Panel
{
    public const int MinPercent = 50, MaxPercent = 200;

    /// A piece in the pick: its actor and its name in words.
    public sealed record Piece(string Actor, string Words) { public override string ToString() => Words; }

    readonly Label _heading = new() { Text = "Size", AutoSize = false, UseMnemonic = false, Font = Theme.UiFont(9.5f, FontStyle.Bold) };
    public readonly ComboBox Pick = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Piece to size", FormattingEnabled = true };
    public readonly AttachSlider Slider = new() { Minimum = MinPercent, Maximum = MaxPercent, Origin = 100, Percent = true, AccessibleName = "Size (percent)" };
    public readonly NumericUpDown Box = new() { Minimum = MinPercent, Maximum = MaxPercent, Value = 100, DecimalPlaces = 0, Increment = 1, AccessibleName = "Size in percent", TextAlign = HorizontalAlignment.Right };
    readonly Label _pc = new() { Text = "%", AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    public readonly Button Reset = new() { Text = "Reset", AutoSize = true, UseMnemonic = false, AccessibleName = "Reset the size to 100 percent" };
    public readonly Button Fit = new() { Text = "Fit to this character", AutoSize = true, UseMnemonic = false };
    readonly Label _clip = new() { AutoSize = false, UseMnemonic = false, AccessibleName = "What goes through the piece" };
    readonly Label _note = new() { AutoSize = false, Tag = "muted", UseMnemonic = false };
    readonly Label _empty = new() { Text = "Attach a sword, shield or mask, or pick gauntlets or boots above, to size it.", AutoSize = false, Tag = "muted", UseMnemonic = false };
    readonly List<Piece> _pieces = [];
    bool _setting;
    bool _any, _fit = true;   // what is shown (Control.Visible reads false on a page that is hidden)

    /// The size was changed by the user (slider, box, Reset): <see cref="Percent"/> holds it.
    public event Action? SizeChanged;
    /// Another piece picked.
    public event Action? PieceChanged;

    public GearSizePanel()
    {
        Controls.AddRange([_heading, Pick, Slider, Box, _pc, Reset, Fit, _clip, _note, _empty]);
        Slider.ValueChanged += () =>
        {
            if (_setting) return;
            _setting = true; try { Box.Value = Slider.Value; } finally { _setting = false; }
            SizeChanged?.Invoke();
        };
        Box.ValueChanged += (_, _) =>
        {
            if (_setting) return;
            _setting = true; try { Slider.Value = (int)Box.Value; } finally { _setting = false; }
            SizeChanged?.Invoke();
        };
        Reset.Click += (_, _) => { if (Percent != 100) { Percent = 100; SizeChanged?.Invoke(); } };
        Pick.SelectedIndexChanged += (_, _) => { if (!_setting) PieceChanged?.Invoke(); };
        ShowPieces();
    }

    /// The piece picked, or null.
    public Piece? Picked => Pick.SelectedItem as Piece;

    /// The pieces shown; the pick stays when it is still one of them.
    public void SetPieces(IReadOnlyList<Piece> pieces)
    {
        if (pieces.SequenceEqual(_pieces)) return;
        var keep = Picked?.Actor;
        _setting = true;
        try
        {
            _pieces.Clear(); _pieces.AddRange(pieces);
            Pick.Items.Clear();
            foreach (var p in pieces) Pick.Items.Add(p);
            if (pieces.Count > 0) Pick.SelectedItem = pieces.FirstOrDefault(p => p.Actor == keep) ?? pieces[0];
        }
        finally { _setting = false; }
        ShowPieces();
        if (Picked?.Actor != keep) PieceChanged?.Invoke();
    }

    internal IReadOnlyList<Piece> Pieces => _pieces;

    void ShowPieces()
    {
        bool any = _any = _pieces.Count > 0;
        _empty.Visible = !any;
        foreach (var c in new Control[] { Pick, Slider, Box, _pc, Reset, _clip, _note }) c.Visible = any;
        Fit.Visible = any && _fit;
        PerformLayout();
    }

    /// The size shown, whole percent (no event).
    public int Percent
    {
        get => Slider.Value;
        set
        {
            int v = Math.Clamp(value, MinPercent, MaxPercent);
            _setting = true;
            try { Slider.Value = v; Box.Value = v; }
            finally { _setting = false; }
        }
    }

    /// The clip line; empty hides it.
    public string ClipText { get => _clip.Text; set { if (_clip.Text == value) return; _clip.Text = value; PerformLayout(); } }

    /// What the size changes in game, for the picked piece.
    public string NoteText { get => _note.Text; set { if (_note.Text == value) return; _note.Text = value; PerformLayout(); } }

    int L => Metrics.L(this);
    int S => Metrics.S(this);

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); PerformLayout(); }

    static int Wrapped(Label l, int w, int min) =>
        l.Text.Length == 0 ? 0 : Math.Max(min, TextRenderer.MeasureText(l.Text, l.Font, new Size(Math.Max(1, w), 0), TextFormatFlags.WordBreak).Height);

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int l = L, s = S, w = ClientSize.Width, y = s;
        int row = l + s;
        _heading.SetBounds(0, y, w, l + s / 2); y += l + s;
        if (!_any)
        {
            int eh = Wrapped(_empty, w, l);
            _empty.SetBounds(0, y, w, eh); y += eh + s;
        }
        else
        {
            int combo = Pick.PreferredHeight;
            Pick.SetBounds(0, y, Math.Min(w, 16 * l), combo); y += combo + s / 2;
            int boxW = 4 * l, pcW = 3 * l / 2, sliderW = Math.Max(4 * l, w - boxW - pcW - s - s / 2);
            Slider.SetBounds(0, y, sliderW, row);
            Box.SetBounds(sliderW + s, y + Math.Max(0, (row - Box.PreferredHeight) / 2), boxW, Box.PreferredHeight);
            _pc.SetBounds(sliderW + s + boxW + s / 2, y, pcW, row);
            y += row + s / 2;
            int bh = (int)Math.Round(1.75 * l);
            Reset.SetBounds(0, y, Math.Max(Reset.PreferredSize.Width, 4 * l), bh);
            int x = Reset.Width + s;
            if (_fit) Fit.SetBounds(x, y, Math.Min(Math.Max(Fit.PreferredSize.Width, 8 * l), Math.Max(8 * l, w - x)), bh);
            y += bh + s / 2;
            int ch = Wrapped(_clip, w, l);
            _clip.Visible = ch > 0;
            if (ch > 0) { _clip.SetBounds(0, y, w, ch); y += ch + s / 2; }
            int nh = Wrapped(_note, w, l);
            _note.Visible = nh > 0;
            if (nh > 0) { _note.SetBounds(0, y, w, nh); y += nh + s / 2; }
        }
        if (Height != y) Height = y;
    }

    /// Shows or hides "Fit to this character" (gauntlets and boots only).
    public void ShowFit(bool on) { _fit = on; Fit.Visible = on && _any; PerformLayout(); }
}

/// The Equipment page's sections under the pickers (Size, then Position), one under the other at their own heights;
/// its height follows theirs, so the page grows with them.
public sealed class EquipSections : Panel
{
    readonly Control[] _sections;

    public EquipSections(params Control[] sections)
    {
        _sections = sections;
        foreach (var c in sections) { c.Dock = DockStyle.None; Controls.Add(c); c.Resize += (_, _) => PerformLayout(); }
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int y = 0;
        foreach (var c in _sections)
        {
            if (c.Width != ClientSize.Width || c.Top != y) c.SetBounds(0, y, ClientSize.Width, c.Height);
            y += c.Height;
        }
        if (Height != y) Height = y;
    }
}
