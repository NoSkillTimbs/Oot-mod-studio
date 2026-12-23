using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

/// The one row of buttons: every button <see cref="Metrics.ButtonH"/> tall, dropdowns and boxes centred on it, one step
/// between the controls of a group and two between groups. In a group of buttons the primary one stands first and
/// Cancel or Close last. A line that is full goes on under the first control, never under the caption before it. With
/// <see cref="Folds"/> the row stays one line: what doesn't fit goes into its "⋯", as does a button that would stand
/// alone on a last line, and as <see cref="More"/> buttons always do. A folded button stays in the row, hidden: its handler,
/// its enabled state and its words are the menu item's.
/// Whether a control shows at all is said with <see cref="Show(Control, bool)"/>, not with its own Visible.
public sealed class ActionRow : Panel
{
    readonly List<Control[]> _groups = [];
    readonly List<Control> _end = [];
    readonly List<Button[]> _more = [];
    readonly HashSet<Control> _off = [], _spare = [], _hidden = [];
    /// The width a box was given, kept while a narrow row shows it narrower, and the width it is shown with.
    readonly Dictionary<Control, (int Given, int Shown)> _wide = [];
    List<Button> _folded = [];
    ActionRow[] _beside = [];
    bool _arranging;

    public ActionRow(params Control[] group)
    {
        Dock = DockStyle.Top; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = Padding.Empty;
        MoreButton = Theme.MoreButton("More actions");
        Reveal(MoreButton, false);
        MoreButton.Click += (_, _) => { if (IsHandleCreated) Menu().PopupAt(MoreButton, new Point(0, MoreButton.Height)); };
        Controls.Add(MoreButton);
        if (group.Length > 0) Group(group);
    }

    /// The "⋯" at the row's end (hidden while it has nothing).
    public Button MoreButton { get; }
    /// One line only: what doesn't fit goes into "⋯".
    public bool Folds { get; set; }
    /// The lines in the middle of the row, not at its left.
    public bool Centred { get; set; }
    /// A list of choices: none is put away, however the lines come out.
    public bool KeepAll { get; set; }
    /// Every button on a line of its own, as wide as the row.
    public bool Stacked { get; set; }
    /// The buttons that are in "⋯" now.
    public IReadOnlyList<Button> InMenu => [.. _folded, .. _more.SelectMany(g => g).Where(b => !_off.Contains(b) && _hidden.Contains(b))];
    /// Where the menu's tooltips come from (the window's own by default).
    public ToolTip? Tips { get; set; }

    /// A group after the others.
    public ActionRow Group(params Control[] controls)
    {
        // buttons only: the primary one first, Cancel or Close last; a caption keeps its place before its box
        if (controls.All(c => c is Button)) controls = [.. controls.OrderBy(c => c.Tag as string == "primary" ? 0 : IsClose((Button)c) ? 2 : 1)];
        _groups.Add(controls); Put(controls);
        return this;
    }

    /// Rows under each other with their captions in one column: what follows the captions starts at the same place.
    public static void Align(params ActionRow[] rows) { foreach (var r in rows) r._beside = rows; }

    /// Controls at the row's right edge, in the order given.
    public ActionRow End(params Control[] controls) { _end.AddRange(controls); Put(controls); return this; }

    /// Buttons that are always in "⋯", a line between each call's.
    public ActionRow More(params Button[] buttons)
    {
        _more.Add(buttons);
        foreach (var b in buttons) Reveal(b, false);
        Put(buttons);
        return this;
    }

    /// Of a row that <see cref="Folds"/>, the buttons to put away first (the last one named first).
    public ActionRow Spare(params Button[] buttons) { foreach (var b in buttons) _spare.Add(b); return this; }

    /// Whether the row has the control at all just now.
    public void Show(Control c, bool on)
    {
        if (on ? _off.Remove(c) : _off.Add(c)) Changed();
    }

    /// Does what a click on the button does, also while it is in "⋯".
    public void Press(Button b) { if (b.Enabled) InvokeOnClick(b, EventArgs.Empty); }

    // (Visible reads false for everything under a hidden parent: what was set is kept here)
    void Reveal(Control c, bool on) { if (on ? _hidden.Remove(c) : _hidden.Add(c)) c.Visible = on; }

    static bool IsClose(Button b) => b.DialogResult == DialogResult.Cancel || Loc.En(b) is "Cancel" or "Close";
    static bool IsCaption(Control c) => c is Label and not LinkLabel;
    /// "+", "−", "?": as wide as high.
    static bool IsSign(Control c) => c is Button { Text.Length: 1 };
    static bool IsMain(Control c) => c.Tag as string == "primary";
    static bool IsBox(Control c) => c is ComboBox or TextBoxBase or UpDownBase;

    void Put(Control[] controls)
    {
        foreach (var c in controls)
        {
            if (c is Button b && !IsMore(b)) { b.AutoSize = true; b.AutoSizeMode = AutoSizeMode.GrowAndShrink; }
            c.Dock = DockStyle.None; c.Margin = Padding.Empty;
            // a caption's own padding was there to line it up by hand
            if (c is Label) c.Padding = Padding.Empty;
            c.TextChanged += (_, _) => Changed();
            if (c is ComboBox) c.HandleCreated += (_, _) => PerformLayout();   // (it is as high as Windows makes it)
            if (IsBox(c)) { _wide[c] = (c.Width, c.Width); c.SizeChanged += (_, _) => { if (!_arranging && _wide[c].Shown != c.Width) { _wide[c] = (c.Width, c.Width); Changed(); } }; }
        }
        Controls.AddRange(controls);
        MoreButton.TabIndex = Controls.Cast<Control>().Max(c => c.TabIndex) + 1;
        Changed();
    }

    static bool IsMore(Button b) => b.Text.Length == 0 && b.AccessibleName is { Length: > 0 };

    void Changed()
    {
        if (_arranging || IsDisposed) return;
        PerformLayout();
        Parent?.PerformLayout(this, nameof(PreferredSize));
    }

    // ------------------------------------------------------------------ the menu

    /// The menu "⋯" opens.
    internal ContextMenuStrip Menu()
    {
        var menu = new ContextMenuStrip();
        void Add(IEnumerable<Button> buttons)
        {
            var on = buttons.Where(b => !_off.Contains(b)).ToList();
            if (on.Count == 0) return;
            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            foreach (var b in on)
                menu.Items.Add(new ToolStripMenuItem(Loc.En(b).Replace("&", "&&"), null, (_, _) => Press(b)) { Enabled = b.Enabled, ToolTipText = (Tips ?? Ui.Tips).GetToolTip(b) });
        }
        Add(_folded);
        foreach (var g in _more) Add(g.Where(_hidden.Contains));
        return menu;
    }

    // ------------------------------------------------------------------ layout

    public override Size GetPreferredSize(Size proposed)
    {
        int w = proposed.Width is > 1 and < int.MaxValue ? proposed.Width : int.MaxValue;
        var (size, _) = Arrange(w);
        return new Size(Dock is DockStyle.Top or DockStyle.Bottom && w < int.MaxValue ? w : size.Width, size.Height);
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Changed(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); PerformLayout(); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        // (before it is in a window its width says nothing: boxes would be cut to it)
        if (_arranging || ClientSize.Width <= 1 || !IsHandleCreated) return;
        _arranging = true;
        SuspendLayout();
        try
        {
            var (_, lay) = Arrange(ClientSize.Width);
            _folded = lay.Folded;
            var shown = new HashSet<Control>();
            foreach (var (c, at) in lay.Places)
            {
                shown.Add(c);
                if (c is Button && !IsMore((Button)c)) { c.MinimumSize = at.Size; c.MaximumSize = at.Size; }
                else if (c is Label { AutoSize: true }) c.MaximumSize = at.Height > Words(c).Height * 7 / 4 ? new Size(at.Width, 0) : Size.Empty;
                c.Bounds = at;
                if (IsBox(c)) _wide[c] = _wide[c] with { Shown = c.Width };
            }
            foreach (Control c in Controls) Reveal(c, shown.Contains(c));
        }
        finally { ResumeLayout(false); _arranging = false; }
    }

    sealed record Laid(List<(Control C, Rectangle At)> Places, List<Button> Folded);
    /// A control with the caption in front of it; <paramref name="Gap"/>: the room before it on a line.
    sealed record Cell(Control[] Of, Size[] Sizes, int Width, int Gap);

    Control? First => _groups.SelectMany(g => g).FirstOrDefault(c => !_off.Contains(c));

    static Size Words(Control c, int room = 0) => TextRenderer.MeasureText(c.Text, c.Font, new Size(room, 0), room > 0 ? TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix : TextFormatFlags.NoPrefix);

    Size SizeOf(Control c, int room)
    {
        // words longer than the row go on in a second line
        if (c is Label { AutoSize: true })
        {
            static Size One(Control c) => c.MaximumSize.IsEmpty ? c.PreferredSize : Words(c);
            var one = One(c);
            if (IsCaption(c) && c == First) one.Width = Math.Max(one.Width, _beside.Select(r => r.First is { } f && IsCaption(f) ? One(f).Width : 0).DefaultIfEmpty(0).Max());
            return one.Width <= room ? one : new Size(room, Words(c, room).Height);
        }
        if (IsBox(c)) return new Size(Math.Min(room, _wide[c].Given), c is ComboBox { IsHandleCreated: false } box ? box.PreferredHeight : c.Height);
        if (c is not Button b) return c.AutoSize ? c.GetPreferredSize(Size.Empty) : c.Size;
        int h = Metrics.ButtonH(this);
        if (IsMore(b) || IsSign(b)) return new Size(h, h);
        int text = TextRenderer.MeasureText(b.Text, b.Font, Size.Empty, b.UseMnemonic ? TextFormatFlags.Default : TextFormatFlags.NoPrefix).Width;
        return new Size(Math.Min(room, Math.Max(text + 2 * Metrics.S(this), IsMain(b) || IsClose(b) ? Metrics.MainButtonW(this) : Metrics.ButtonW(this))), h);
    }

    List<Cell> CellsOf(IEnumerable<Control[]> groups, int room)
    {
        int s = Metrics.S(this);
        var cells = new List<Cell>();
        foreach (var g in groups)
        {
            var with = new List<Control>(); bool first = true;
            foreach (var c in g)
            {
                if (_off.Contains(c)) continue;
                with.Add(c);
                if (IsCaption(c) && c != g[^1]) continue;   // goes with the control after it
                var sizes = with.Select(x => SizeOf(x, room)).ToArray();
                cells.Add(new([.. with], sizes, sizes.Sum(x => x.Width) + (with.Count - 1) * s, cells.Count == 0 ? 0 : first ? 2 * s : s));
                with.Clear(); first = false;
            }
        }
        return cells;
    }

    (Size Size, Laid Lay) Arrange(int width)
    {
        int s = Metrics.S(this), h = Metrics.ButtonH(this), room = width == int.MaxValue ? width : Math.Max(1, width - Padding.Horizontal);
        var cells = CellsOf(_groups, room);
        var end = CellsOf(_end.Count > 0 ? [[.. _end]] : [], room);
        int endW = end.Sum(c => c.Width + c.Gap);
        var kept = _more.SelectMany(g => g).Where(b => !_off.Contains(b)).ToList();
        bool always = kept.Count > 0;
        var folded = new List<Button>();
        // a menu of one thing is no menu: the button itself stands there when it has the room (never one that deletes)
        if (kept is [{ Tag: not "danger" } only] && new Cell([only], [SizeOf(only, room)], SizeOf(only, room).Width, cells.Count == 0 ? 0 : 2 * s) is var lone
            && cells.Sum(c => c.Width) + cells.Skip(1).Sum(c => c.Gap) + lone.Gap + lone.Width + (endW > 0 ? endW + 2 * s : 0) <= room) { cells.Add(lone); always = false; }

        if (Stacked)
        {
            if (width == int.MaxValue) room = cells.Concat(end).SelectMany(c => c.Sizes).Select(z => z.Width).DefaultIfEmpty(0).Max();
            var all = cells.Concat(end).SelectMany(c => c.Of).Select((c, i) => (c, new Rectangle(Padding.Left, Padding.Top + i * (h + s / 2), room, h))).ToList();
            return (new Size(room + Padding.Horizontal, all.Count == 0 ? 0 : all[^1].Item2.Bottom + Padding.Bottom), new Laid(all, folded));
        }

        int Total() => cells.Sum(c => c.Width) + cells.Skip(1).Sum(c => c.Gap) + (always || folded.Count > 0 ? h + s : 0) + (endW > 0 ? endW + 2 * s : 0);
        void Fold(Cell c)
        {
            int i = cells.IndexOf(c);
            // the button after it starts the group in its place
            if (i + 1 < cells.Count && c.Gap > cells[i + 1].Gap || i == 0 && cells.Count > 1) cells[i + 1] = cells[i + 1] with { Gap = c.Gap };
            cells.RemoveAt(i);
            folded.Add((Button)c.Of[0]);
        }
        // a dropdown gives way first, where that keeps everything on one line
        if (Total() - room is > 0 and var over && room < int.MaxValue && !KeepAll
            && cells.FindIndex(c => c.Of[^1] is ComboBox && c.Sizes[^1].Width - over >= Metrics.Lines(this, 6)) is >= 0 and var at)
            cells[at] = cells[at] with { Width = cells[at].Width - over, Sizes = [.. cells[at].Sizes[..^1], new Size(cells[at].Sizes[^1].Width - over, cells[at].Sizes[^1].Height)] };
        static bool CanFold(Cell c) => c.Of is [Button b] && !IsMain(b) && !IsClose(b) && !IsMore(b) && !IsSign(b);
        if (Folds)
            while (Total() > room && (cells.FindLast(c => CanFold(c) && _spare.Contains(c.Of[0])) ?? cells.FindLast(CanFold)) is { } next) Fold(next);

        List<List<Cell>> lines;
        int indent;
        while (true)
        {
            // the caption in front of everything: wrapped lines start beside it, not under it
            indent = cells.Count > 0 && cells[0].Of is [var lead, _, ..] && IsCaption(lead) ? cells[0].Sizes[0].Width + s : 0;
            var tail = always || folded.Count > 0 ? new Cell([MoreButton], [new Size(h, h)], h, s) : null;
            lines = [[]]; int x = 0;
            foreach (var c in tail == null ? cells : cells.Append(tail))
            {
                int most = room - (lines.Count == 1 && endW > 0 ? endW + 2 * s : 0), need = (lines[^1].Count == 0 ? 0 : c.Gap) + c.Width;
                if (lines[^1].Count > 0 && x + need > most) { lines.Add([]); x = indent; need = c.Width; }
                lines[^1].Add(c); x += need;
            }
            // one button left over on a line of its own: put away (with a "⋯" there already, the button before that)
            if (KeepAll || lines.Count < 2 || !(lines[^1] is [var alone] && (alone.Of[0] == MoreButton || CanFold(alone)) || lines[^1] is [var a, var m] && m.Of[0] == MoreButton && CanFold(a))) break;
            if (cells.FindLast(CanFold) is not { } put) break;
            Fold(put);
        }

        var places = new List<(Control, Rectangle)>();
        int y = Padding.Top, widest = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            int used = lines[i].Sum(c => c.Width) + lines[i].Skip(1).Sum(c => c.Gap) + (i > 0 ? indent : 0);
            int x = Padding.Left + (Centred && width < int.MaxValue ? Math.Max(0, (room - used) / 2) : 0) + (i > 0 ? indent : 0), high = Math.Max(h, lines[i].Concat(i == 0 ? end : []).SelectMany(c => c.Sizes).Select(z => z.Height).DefaultIfEmpty(0).Max());
            void Place(Cell c)
            {
                for (int k = 0; k < c.Of.Length; k++)
                {
                    places.Add((c.Of[k], new Rectangle(x, y + (high - c.Sizes[k].Height) / 2, c.Sizes[k].Width, c.Sizes[k].Height)));
                    x += c.Sizes[k].Width + s;
                }
                x -= s;
            }
            foreach (var (c, n) in lines[i].Select((c, n) => (c, n))) { if (n > 0) x += c.Gap; Place(c); }
            if (i == 0 && end.Count > 0)
            {
                x = width == int.MaxValue ? x + 2 * s : Math.Max(Padding.Left, Padding.Left + room - endW);
                foreach (var c in end) { x += c.Gap; Place(c); }
            }
            widest = Math.Max(widest, x);
            y += high + s;
        }
        folded.Reverse();
        bool empty = places.Count == 0;
        return (new Size(widest + Padding.Right, empty ? 0 : y - s + Padding.Bottom), new Laid(places, folded));
    }
}
