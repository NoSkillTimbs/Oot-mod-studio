using System.Globalization;
using System.Numerics;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;

namespace OotModStudio.Gui;

/// Characters › Equipment › Position: where an attach point (the bone the shield on her back, the sword in her hand or
/// a mask on her face follows) sits on a swapped player. A pick of the attach points the attached equipment uses, three
/// sliders in the character's own directions (right, up, front; −30…+30 cm in 0.5 cm steps), three that turn it
/// (tilt forward, turn and lean to her right; −90…+90° in 1° steps, 1.5.4), Reset, Auto-fit and Save. The window
/// turns the values into the model's axes, moves the preview and saves; this panel only holds and shows them.
/// Sizes come from L and S, worked out in OnLayout only.
public sealed class AttachPositionPanel : Panel
{
    public const int StepsPerCm = 2, MaxCm = 30, MaxDeg = 90;

    readonly Label _heading = new() { Text = "Position", AutoSize = false, UseMnemonic = false, Font = Theme.UiFont(9.5f, FontStyle.Bold) };
    public readonly ComboBox Point = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Attach point", FormattingEnabled = true };
    readonly (Label Name, AttachSlider Slider, Label Value)[] _rows;
    public readonly Button Reset = new() { Text = "Reset", AutoSize = true, UseMnemonic = false };
    /// Fits every attach point to the character's body (EquipmentFit) and saves it, in place of the positions set here.
    public readonly Button AutoFit = new() { Text = "Auto-fit", AutoSize = true, UseMnemonic = false, AccessibleName = "Auto-fit equipment" };
    public readonly Button Save = new() { Text = "Save…", AutoSize = true, UseMnemonic = false, Tag = "primary" };
    public readonly WhyLine Why = new();
    readonly Label _empty = new() { Text = "Attach a sword, shield, mask or ocarina above to move where it sits.", AutoSize = false, Tag = "muted", UseMnemonic = false };
    /// What set the picked point's position ("Auto-fitted", "Set by hand", "Reset to Link's place"…): card 6.
    readonly Label _state = new() { AutoSize = false, Tag = "muted", UseMnemonic = false, AccessibleName = "How this attach point was set" };
    /// Which swap in which mod Save writes ("Editing Dampe_001 on Adult Link in “Player”"), the same from the
    /// player's entry and the source character's (1.5.4 test 4).
    readonly Label _swap = new() { AutoSize = false, Tag = "muted", UseMnemonic = false, AccessibleName = "Which swap this edits" };
    readonly List<string> _bones = [];
    bool _setting;

    /// A slider moved (by the user): <see cref="Value"/> holds the new position.
    public event Action? ValueChanged;
    /// Another attach point picked.
    public event Action? PointChanged;

    public AttachPositionPanel()
    {
        // three moves (cm), then three turns (degrees)
        _rows = new[] { ("X", "left / right", false), ("Y", "down / up", false), ("Z", "back / front", false),
                        ("Tilt", "back / forward", true), ("Turn", "left / right", true), ("Lean", "left / right", true) }.Select(a =>
        {
            bool deg = a.Item3;
            var s = deg ? new AttachSlider { Minimum = -MaxDeg, Maximum = MaxDeg, AccessibleName = $"{a.Item1}: {a.Item2} (degrees)", Degrees = true }
                        : new AttachSlider { Minimum = -MaxCm * StepsPerCm, Maximum = MaxCm * StepsPerCm, AccessibleName = $"{a.Item1}: {a.Item2}" };
            var name = new Label { Text = $"{a.Item1}  {a.Item2}", AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            var value = new Label { Text = deg ? Deg(0) : Cm(0), AutoSize = false, TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false };
            s.ValueChanged += () => { value.Text = deg ? Deg(s.Value) : Cm(s.Value); if (!_setting) ValueChanged?.Invoke(); };
            return (name, s, value);
        }).ToArray();
        Controls.Add(_heading); Controls.Add(_swap); Controls.Add(Point); Controls.Add(_state); Controls.Add(_empty);
        foreach (var (n, s, v) in _rows) { Controls.Add(n); Controls.Add(s); Controls.Add(v); }
        Controls.Add(Reset); Controls.Add(AutoFit); Controls.Add(Save); Controls.Add(Why);
        Point.Format += (_, e) => { if (e.ListItem is string b) e.Value = EquipmentOffsets.PlainName(b); };
        Point.SelectedIndexChanged += (_, _) => { if (!_setting) PointChanged?.Invoke(); };
        Why.VisibleChanged += (_, _) => PerformLayout();
        ShowPoints();
    }

    static string Cm(int steps) => (steps / (float)StepsPerCm).ToString("+0.0;−0.0;0.0", CultureInfo.InvariantCulture) + " cm";
    static string Deg(int degrees) => degrees.ToString("+0;−0;0", CultureInfo.InvariantCulture) + "°";

    /// What set the picked point, in words ("Auto-fitted · not saved yet"); empty hides the line.
    public string StateText
    {
        get => _state.Text;
        set { if (_state.Text == value) return; _state.Text = value; PerformLayout(); }
    }

    /// Which swap in which mod the section edits and Save writes; empty hides the line.
    public string SwapText
    {
        get => _swap.Text;
        set { if (_swap.Text == value) return; _swap.Text = value; PerformLayout(); }
    }

    /// The attach point picked (Pod_A, Weapon_L…), or null when no equipment is attached.
    public string? Bone => Point.SelectedItem as string;

    /// The attach points the attached equipment uses; the pick stays when it is still one of them.
    public void SetPoints(IReadOnlyList<string> bones)
    {
        if (bones.SequenceEqual(_bones)) return;
        var keep = Bone;
        _setting = true;
        try
        {
            _bones.Clear(); _bones.AddRange(bones);
            Point.Items.Clear();
            foreach (var b in bones) Point.Items.Add(b);
            if (bones.Count > 0) Point.SelectedItem = keep != null && bones.Contains(keep) ? keep : bones[0];
        }
        finally { _setting = false; }
        ShowPoints();
        if (Bone != keep) PointChanged?.Invoke();
    }

    void ShowPoints()
    {
        bool any = _bones.Count > 0;
        Point.Visible = any; _empty.Visible = !any;
        foreach (var (n, s, v) in _rows) { n.Visible = any; s.Visible = any; v.Visible = any; }
        Reset.Visible = any; AutoFit.Visible = any;
        PerformLayout();
    }

    /// The position in the character's own directions, metres: X to her right, Y up, Z to her front.
    public Vector3 Value
    {
        get => new Vector3(_rows[0].Slider.Value, _rows[1].Slider.Value, _rows[2].Slider.Value) / (StepsPerCm * 100f);
        set
        {
            _setting = true;
            try
            {
                for (int i = 0; i < 3; i++) _rows[i].Slider.Value = (int)MathF.Round(value[i] * 100 * StepsPerCm);
            }
            finally { _setting = false; }
        }
    }

    /// The turn in the character's own directions, degrees: tilt (top forward), turn (front to her right), lean (top
    /// to her right).
    public Vector3 Turn
    {
        get => new(_rows[3].Slider.Value, _rows[4].Slider.Value, _rows[5].Slider.Value);
        set
        {
            _setting = true;
            try
            {
                for (int i = 0; i < 3; i++) _rows[3 + i].Slider.Value = (int)MathF.Round(value[i]);
            }
            finally { _setting = false; }
        }
    }

    /// The sliders, moves first (tests).
    internal IReadOnlyList<AttachSlider> Sliders => _rows.Select(r => r.Slider).ToList();

    int L => Metrics.L(this);
    int S => Metrics.S(this);

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); PerformLayout(); }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int l = L, s = S, w = ClientSize.Width, y = s;
        int row = l + s;                       // a line of text and half a line
        _heading.SetBounds(0, y, w, l + s / 2); y += l + s;
        if (_empty.Visible) { _state.Visible = false; _swap.Visible = false; _empty.SetBounds(0, y, w, 2 * l + s); y += 2 * l + s; }
        else
        {
            _swap.Visible = _swap.Text.Length > 0;
            if (_swap.Visible)
            {
                // wrapped: a second mod on the same player makes it two lines
                int sh = Math.Max(l, TextRenderer.MeasureText(_swap.Text, _swap.Font, new Size(Math.Max(1, w), 0), TextFormatFlags.WordBreak).Height);
                _swap.SetBounds(0, y, w, sh); y += sh + s / 2;
            }
            int combo = Point.PreferredHeight;
            Point.SetBounds(0, y, Math.Min(w, 16 * l), combo); y += combo + s / 2;
            _state.Visible = _state.Text.Length > 0;
            if (_state.Visible) { _state.SetBounds(0, y, w, l + s / 2); y += l + s / 2; }
            y += s / 2;
            int nameW = Math.Max(7 * l, _rows.Max(r => TextRenderer.MeasureText(r.Name.Text, r.Name.Font).Width) + s / 2), valueW = 4 * l, sliderW = Math.Max(4 * l, w - nameW - valueW - s);
            for (int i = 0; i < _rows.Length; i++)
            {
                var (n, sl, v) = _rows[i];
                if (i == 3) y += s / 2;   // the turns a little apart from the moves
                n.SetBounds(0, y, nameW, row);
                sl.SetBounds(nameW, y, sliderW, row);
                v.SetBounds(nameW + sliderW + s, y, valueW, row);
                y += row;
            }
            y += s / 2;
        }
        int bh = (int)Math.Round(1.75 * l);
        int x = 0;
        if (Reset.Visible) { Reset.SetBounds(0, y, Math.Max(Reset.PreferredSize.Width, 4 * l), bh); x = Reset.Width + s; }
        if (AutoFit.Visible) { AutoFit.SetBounds(x, y, Math.Max(AutoFit.PreferredSize.Width, 5 * l), bh); x += AutoFit.Width + s; }
        Save.SetBounds(x, y, Math.Min(Math.Max(Save.PreferredSize.Width, 6 * l), Math.Max(6 * l, w - x)), bh);
        y += bh + s / 2;
        if (Why.Visible) { Why.MaximumSize = new Size(Math.Max(1, w), 0); Why.Location = new Point(0, y); y += Why.PreferredSize.Height + s / 2; }
        if (Height != y) Height = y;
    }
}

/// A themed horizontal slider (track, the part from 0 filled, a round thumb), keyboard and mouse: Left/Right a step,
/// Page Up/Down ten, Home/End the ends, double-click back to 0. Its size comes from the font.
public sealed class AttachSlider : Control
{
    int _value, _min = -60, _max = 60;
    bool _dragging;

    public event Action? ValueChanged;

    public AttachSlider()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.Slider;
        Theme.Changed += Invalidate;
    }

    /// The value is whole degrees (its accessible value says so), not half centimetres.
    public bool Degrees { get; init; }

    /// The value is a whole percent (the Size slider).
    public bool Percent { get; init; }

    /// The value the fill starts from and a double-click goes back to (0; the Size slider's is 100 %).
    public int Origin { get; init; }

    public int Minimum { get => _min; set { _min = value; Value = _value; } }
    public int Maximum { get => _max; set { _max = value; Value = _value; } }

    public int Value
    {
        get => _value;
        set
        {
            int v = Math.Clamp(value, _min, _max);
            if (v == _value) return;
            _value = v;
            AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            Invalidate();
            ValueChanged?.Invoke();
        }
    }

    int Thumb => Math.Max(Metrics.Px(this, 8), Metrics.L(this) * 2 / 3);
    int Usable => Math.Max(1, ClientSize.Width - Thumb);
    int X(int value) => Thumb / 2 + (int)Math.Round((value - _min) / (double)Math.Max(1, _max - _min) * Usable);
    int ValueAt(int x) => _min + (int)Math.Round((x - Thumb / 2) / (double)Usable * (_max - _min));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        Theme.ClearToParent(this, g);
        int cy = ClientSize.Height / 2, track = Math.Max(2, Metrics.Px(this, 3)), t = Thumb;
        using (var off = new SolidBrush(Theme.Off)) g.FillRectangle(off, t / 2, cy - track / 2, Usable, track);
        int x0 = X(Math.Clamp(Origin, _min, _max)), x1 = X(_value);
        using (var on = new SolidBrush(Enabled ? Theme.Accent : Theme.Muted)) g.FillRectangle(on, Math.Min(x0, x1), cy - track / 2, Math.Abs(x1 - x0), track);
        using (var tick = new Pen(Theme.Muted, Metrics.Px(this, 1))) g.DrawLine(tick, x0, cy - t / 2, x0, cy + t / 2);
        using (var thumb = new SolidBrush(Enabled ? Theme.Accent : Theme.Muted)) g.FillEllipse(thumb, x1 - t / 2, cy - t / 2, t, t);
        if (Focused) using (var ring = new Pen(Theme.Text, Metrics.Px(this, 1))) g.DrawEllipse(ring, x1 - t / 2 - 2, cy - t / 2 - 2, t + 3, t + 3);
    }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; Focus(); _dragging = true; Value = ValueAt(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_dragging) Value = ValueAt(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _dragging = false; }
    protected override void OnDoubleClick(EventArgs e) { base.OnDoubleClick(e); Value = Origin; }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Left or Keys.Down: Value--; break;
            case Keys.Right or Keys.Up: Value++; break;
            case Keys.PageDown: Value -= 10; break;
            case Keys.PageUp: Value += 10; break;
            case Keys.Home: Value = _min; break;
            case Keys.End: Value = _max; break;
            default: return;
        }
        e.Handled = true;
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new SliderAccessible(this);

    sealed class SliderAccessible(AttachSlider owner) : ControlAccessibleObject(owner)
    {
        public override string Value => owner.Percent ? owner.Value.ToString(CultureInfo.InvariantCulture) + " percent" : owner.Degrees ? owner.Value.ToString(CultureInfo.InvariantCulture) + " degrees"
                                                      : (owner.Value / (float)AttachPositionPanel.StepsPerCm).ToString("0.0", CultureInfo.InvariantCulture) + " cm";
    }

    protected override void Dispose(bool disposing) { if (disposing) Theme.Changed -= Invalidate; base.Dispose(disposing); }
}
