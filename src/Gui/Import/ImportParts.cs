using System.Text.RegularExpressions;
using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

/// One answer in the line across the top of an import window ("Replaces / Adult Link / Not recognised: check this").
/// The whole tile is the button that changes it: a click, Space or Enter.
public sealed class RouteTile : Panel
{
    readonly Label _caption = Line("muted"), _value = Line(null), _note = Line("muted");
    bool _hot, _changeable = true, _warn, _current;
    static Label Line(string? tag) => new() { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Tag = tag };

    public RouteTile(string caption)
    {
        Tag = "card";
        SetStyle(ControlStyles.Selectable | ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        TabStop = true; AccessibleRole = AccessibleRole.PushButton; Cursor = Cursors.Hand;
        _caption.Text = caption;
        _value.Font = Theme.UiFont(12f, FontStyle.Bold);
        Controls.AddRange([_caption, _value, _note]);
        foreach (Control c in Controls)
        {
            c.Click += (_, _) => Press();
            c.MouseEnter += (_, _) => Hot(true);
            c.MouseLeave += (_, _) => Hot(false);
            c.TextChanged += (_, _) => { Parent?.PerformLayout(); PerformLayout(); };   // a change of language changes how tall the lines are
        }
        Click += (_, _) => Press();
        MouseEnter += (_, _) => Hot(true); MouseLeave += (_, _) => Hot(false);
        GotFocus += (_, _) => Invalidate(); LostFocus += (_, _) => Invalidate();
        Say();
    }

    /// The tile was pressed (and can be changed).
    public event Action? Pressed;
    public void Press() { if (_changeable && Enabled) { Focus(); Pressed?.Invoke(); } }

    public string Caption { get => _caption.Text; set { _caption.Text = value; Say(); } }
    public string Value { get => _value.Text; set { _value.Text = value; Say(); } }
    public string Note { get => _note.Text; set { _note.Text = value; Say(); } }
    /// The note needs attention: it and the tile's edge are in the warning colour.
    public bool Warn { get => _warn; set { _warn = value; _note.Tag = value ? "warn" : "muted"; Theme.Apply(_note); Invalidate(); } }
    /// The window is asking for this one now: its edge is lit.
    public bool Current { get => _current; set { if (_current != value) { _current = value; Invalidate(); } } }
    /// False: it only says what is so (a swap's model).
    public bool Changeable { get => _changeable; set { _changeable = value; TabStop = value; Cursor = value ? Cursors.Hand : Cursors.Default; Invalidate(); } }

    void Say()
    {
        AccessibleName = $"{Caption}: {Value}"; AccessibleDescription = Note;
        foreach (var l in new Control[] { this, _value, _note }) Ui.Tip(l, Note.Length > 0 ? $"{Value}\r\n{Note}" : Value);
    }
    void Hot(bool on) { if (_hot != on) { _hot = on; Invalidate(); } }

    int Pad => Metrics.Px(this, 10);
    static int Tall(Label l) => Math.Max(Metrics.L(l), l.Text.Length == 0 ? 0 : System.Windows.Forms.TextRenderer.MeasureText(l.Text, l.Font).Height);
    public int WantedHeight => Tall(_caption) + Tall(_value) + Tall(_note) + 2 * Metrics.Px(this, 7) + Metrics.Px(this, 4);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int x = Pad, w = Math.Max(1, Width - 2 * Pad), y = Metrics.Px(this, 7), chevron = Metrics.Px(this, 18);
        _caption.SetBounds(x, y, w - chevron, Tall(_caption)); y += Tall(_caption) + Metrics.Px(this, 1);
        _value.SetBounds(x, y, w, Tall(_value) + Metrics.Px(this, 1)); y += Tall(_value) + Metrics.Px(this, 2);
        _note.SetBounds(x, y, w, Tall(_note) + Metrics.Px(this, 1));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        bool lit = _changeable && Enabled && (_hot || Focused || _current);
        using (var p = new Pen(lit ? Theme.Accent : _warn ? Theme.Warn : Theme.Border, Metrics.Px(this, lit || _warn ? 2 : 1)) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset })
            e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        if (!_changeable) return;
        // the chevron of every list that opens
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        float k = Metrics.Px(this, 4), cx = Width - Pad - k, cy = Metrics.Px(this, 7) + Metrics.L(_caption) / 2f;
        using var ink = new Pen(lit ? Theme.Accent : Theme.Muted, Metrics.Px(this, 2));
        e.Graphics.DrawLines(ink, [new PointF(cx - k, cy - k / 2), new PointF(cx, cy + k / 2), new PointF(cx + k, cy - k / 2)]);
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Space or Keys.Enter || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter) { e.Handled = true; Press(); }
    }
}

/// The tiles across the top with an arrow between each: what goes where, read left to right.
public sealed class RouteLine : Panel
{
    readonly RouteTile[] _tiles;
    readonly Label[] _arrows;

    public RouteLine(params RouteTile[] tiles)
    {
        _tiles = tiles;
        _arrows = [.. tiles.Skip(1).Select(_ => new Label { Text = "→", AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Tag = "gold", Font = Theme.UiFont(13f, FontStyle.Bold), UseMnemonic = false })];
        BackColor = Color.Transparent;
        Dock = DockStyle.Top;
        Controls.AddRange(tiles); Controls.AddRange(_arrows);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int edge = Metrics.Px(this, 14), gap = Metrics.Px(this, 30), top = Metrics.Px(this, 12);
        int h = _tiles.Max(t => t.WantedHeight), w = Math.Max(1, (ClientSize.Width - 2 * edge - gap * _arrows.Length) / _tiles.Length), x = edge;
        for (int i = 0; i < _tiles.Length; i++)
        {
            _tiles[i].SetBounds(x, top, w, h); x += w;
            if (i < _arrows.Length) { _arrows[i].SetBounds(x, top, gap, h); x += gap; }
        }
        if (Height != top + h) Height = top + h;
    }
}

/// A part of the side column that opens and closes with a click on its name.
public sealed class SideSection : FlowLayoutPanel
{
    readonly Button _toggle = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 6, 0, 4) };
    string _title;
    bool _open;
    public Control Body { get; }

    public SideSection(string title, Control body)
    {
        _title = title; Body = body;
        FlowDirection = FlowDirection.TopDown; WrapContents = false; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = Padding.Empty; BackColor = Color.Transparent;
        Controls.AddRange([_toggle, body]);
        _toggle.Click += (_, _) => Open = !Open;
        Open = false;
    }
    /// The words after the arrow; they may count what is inside.
    public string Title { get => _title; set { _title = value; Open = _open; } }
    public bool Open { get => _open; set { _open = value; Body.Visible = value; _toggle.Text = (value ? "▾ " : "▸ ") + _title; } }
}

/// Draws a list's rows as the app's own lists: room to click, the picked row a step lighter with a bar at its edge, and
/// an optional muted second text at the right.
static class RoomyRows
{
    public static void Attach(ListBox list, Func<object, (string Text, string Side)> words)
    {
        list.DrawMode = DrawMode.OwnerDrawFixed;
        void Fit() => list.ItemHeight = Math.Min(255, Metrics.Lines(list, 1.6));
        Fit(); list.FontChanged += (_, _) => Fit(); list.HandleCreated += (_, _) => Fit();
        list.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || e.Index >= list.Items.Count) return;
            bool picked = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(picked ? Theme.SurfaceAlt : Theme.Surface)) e.Graphics.FillRectangle(b, e.Bounds);
            if (picked) using (var a = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(a, e.Bounds.X, e.Bounds.Y, Metrics.Px(list, 3), e.Bounds.Height);
            var (text, side) = words(list.Items[e.Index]);
            int pad = Metrics.Px(list, 8);
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            var r = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - 2 * pad, e.Bounds.Height);
            if (side.Length > 0)
            {
                int w = Math.Min(r.Width * 2 / 5, TextRenderer.MeasureText(side, list.Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width);
                TextRenderer.DrawText(e.Graphics, side, list.Font, new Rectangle(r.Right - w, r.Y, w, r.Height), Theme.Muted, flags | TextFormatFlags.Right);
                r.Width -= w + pad;
            }
            TextRenderer.DrawText(e.Graphics, text, list.Font, r, Theme.Text, flags);
        };
    }
}

/// What a game animation's name means, in plain words.
static partial class ClipWords
{
    static readonly (string Word, string Says)[] Known =
    [
        ("Wait", "Standing"), ("Idle", "Standing"), ("Stand", "Standing"), ("Walk", "Walking"), ("Run", "Running"), ("Dash", "Dashing"), ("Jump", "Jumping"), ("Land", "Landing"),
        ("Fall", "Falling"), ("Swim", "Swimming"), ("Dive", "Diving"), ("Climb", "Climbing"), ("Ride", "Riding"), ("Attack", "Attacking"), ("Cut", "Attacking"), ("Slash", "Attacking"),
        ("Guard", "Guarding"), ("Damage", "Getting hit"), ("Dead", "Dying"), ("Down", "Knocked down"), ("Throw", "Throwing"), ("Carry", "Carrying"), ("Push", "Pushing"), ("Pull", "Pulling"),
        ("Talk", "Talking"), ("Sit", "Sitting"), ("Sleep", "Sleeping"), ("Ocarina", "Playing the ocarina"), ("Turn", "Turning"), ("Roll", "Rolling"), ("Crouch", "Crouching"),
    ];
    [GeneratedRegex("[A-Z]?[a-z]+|[A-Z]+")] private static partial Regex Words();

    /// "Running" for "Run_F_Sword"; null when the name says nothing known.
    public static string? Says(string clip)
    {
        foreach (Match m in Words().Matches(clip))
            foreach (var (word, says) in Known)
                if (m.Value.Equals(word, StringComparison.OrdinalIgnoreCase)) return says;
        return null;
    }
    /// Where it goes in a list: the everyday moves first (standing, walking, running…), names that say nothing last.
    public static int Rank(string clip) => Says(clip) is { } s ? Array.FindIndex(Known, k => k.Says == s) : Known.Length;
    /// "Running · Run_F_Sword", or the name alone.
    public static string Text(string clip) => Says(clip) is { } s ? $"{s} · {clip}" : clip;
}

/// One of a character's animations, from a list a search box narrows ("run" finds Run_F and everything that is running).
public sealed class ClipPicker : Panel
{
    readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "Search animations (run, wait, jump…)", AccessibleName = "Search animations" };
    readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle, AccessibleName = "Animations" };
    /// "All moves", then the kinds of move the character has (standing, walking, running…).
    readonly ComboBox _groups = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList, Visible = false, AccessibleName = "Kind of move" };
    List<string> _kinds = [];
    List<ClipRef> _all = [];
    bool _filling;

    public ClipPicker()
    {
        Controls.Add(_list); Controls.Add(_search); Controls.Add(_groups);
        _groups.SelectedIndexChanged += (_, _) => { if (!_filling) Fill(); };
        RoomyRows.Attach(_list, o => o is ClipRef r ? (ClipWords.Text(r.Clip.Name), CatalogRules.ShortArchive(r.Archive.Name).Replace('_', ' ')) : ("", ""));
        _search.TextChanged += (_, _) => Fill();
        _search.KeyDown += (_, e) =>
        {
            if (_list.Items.Count == 0) return;
            if (e.KeyCode == Keys.Down) { _list.Focus(); if (_list.SelectedIndex < 0) _list.SelectedIndex = 0; e.Handled = true; }
            else if (e.KeyCode == Keys.Enter) { Take(_list.Items[Math.Max(0, _list.SelectedIndex)]); e.Handled = e.SuppressKeyPress = true; }
        };
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { Take(_list.SelectedItem); e.Handled = true; } };
        _list.MouseClick += (_, e) => { int i = _list.IndexFromPoint(e.Location); if (i >= 0 && i < _list.Items.Count) Take(_list.Items[i]); };
    }

    public event Action<ClipRef>? Picked;
    void Take(object? o) { if (!_filling && o is ClipRef r) Picked?.Invoke(r); }

    internal string Search { get => _search.Text; set => _search.Text = value; }
    internal IReadOnlyList<ClipRef> Listed => [.. _list.Items.Cast<ClipRef>()];
    /// Set: a list of the kinds of move stands over the search box.
    public bool Grouped { get; set; }
    /// The kind of move listed; null, or one the character doesn't have: all.
    internal string? Group
    {
        get => _groups.SelectedIndex > 0 ? _kinds[_groups.SelectedIndex - 1] : null;
        set { if (_groups.Items.Count > 0) _groups.SelectedIndex = value == null ? 0 : _kinds.IndexOf(value) + 1; }
    }

    /// The character's animations, in this order.
    public void Show(IEnumerable<ClipRef> clips)
    {
        _all = [.. clips];
        _filling = true;
        _search.Text = "";
        _groups.Items.Clear();
        _kinds = Grouped ? [.. _all.Select(r => ClipWords.Says(r.Clip.Name)).OfType<string>().Distinct()] : [];
        if (_kinds.Count > 1) { _groups.Items.Add("All moves"); _groups.Items.AddRange([.. _kinds]); _groups.SelectedIndex = 0; }
        _groups.Visible = _kinds.Count > 1;
        _filling = false;
        Fill();
    }
    internal void Pick(ClipRef r) => Take(r);

    void Fill()
    {
        _filling = true;
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Items.AddRange([.. _all.Where(r => Group is not { } g || ClipWords.Says(r.Clip.Name) == g).Where(r => { string t = $"{ClipWords.Text(r.Clip.Name)} {r.Archive.Name}"; return words.All(w => t.Contains(w, StringComparison.OrdinalIgnoreCase)); })]);
        _list.EndUpdate();
        _filling = false;
    }
}
