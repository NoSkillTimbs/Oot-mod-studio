using OotModStudio.Dialogue;

namespace OotModStudio.Gui.Schedule;

/// The filter chips above the Lines list: All / Everyday / Masks / Quest steps / Changed lines, each with its count;
/// one is chosen at a time. Mouse: click; keyboard: Left/Right move, Space or Enter chooses. Painted from
/// <see cref="Theme"/> (the chosen one gold-edged with a tick).
internal sealed class LinesChips : Control
{
    public static readonly (LinesChip Chip, string Text)[] All =
        [(LinesChip.All, "All"), (LinesChip.Everyday, "Everyday"), (LinesChip.Masks, "Masks"), (LinesChip.QuestSteps, "Quest steps"), (LinesChip.Changed, "Changed lines")];

    LinesChip _chosen = LinesChip.All;
    int _focus;
    IReadOnlyDictionary<LinesChip, int> _counts = new Dictionary<LinesChip, int>();
    readonly List<Rectangle> _boxes = [];
    Font? _bold, _small;
    readonly OwnedToolTip _tip = new();

    /// Another chip was chosen.
    public event Action? ChosenChanged;

    public LinesChips()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        TabStop = true;
        Theme.Changed += Invalidate;
        _tip.SetToolTip(this, "Which lines are listed. Changed lines: the lines that read differently than in the game (the Characters list's switch lists characters with changes).");
    }

    public LinesChip Chosen
    {
        get => _chosen;
        set { if (_chosen == value) return; _chosen = value; _focus = Array.FindIndex(All, c => c.Chip == value); Invalidate(); ChosenChanged?.Invoke(); }
    }

    /// The counts after the words (Everyday and Masks: lines; Quest steps: steps; Changed lines: lines).
    public IReadOnlyDictionary<LinesChip, int> Counts { get => _counts; set { _counts = value; Invalidate(); } }

    /// What a chip reads ("Masks 13").
    public string TextOf(LinesChip chip) => All.First(c => c.Chip == chip).Text + (chip != LinesChip.All && _counts.TryGetValue(chip, out int n) ? " " + n : "");

    /// The width the chips need in one row.
    public int NeededWidth
    {
        get
        {
            _bold ??= new Font(Font, FontStyle.Bold);
            int w = 0;
            foreach (var (chip, _) in All) w += ChipWidth(chip) + 6;
            return w;
        }
    }

    int ChipWidth(LinesChip chip)
    {
        _bold ??= new Font(Font, FontStyle.Bold);
        _small ??= new Font(Font.FontFamily, Math.Max(6f, Font.Size - 0.8f));
        var word = All.First(c => c.Chip == chip).Text;
        int w = TextRenderer.MeasureText((chip == _chosen ? "✓ " : "") + word, chip == _chosen ? _bold : Font).Width + 14;
        if (chip != LinesChip.All && _counts.TryGetValue(chip, out int n)) w += TextRenderer.MeasureText(n.ToString(), _small).Width;
        return w;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var bg = new SolidBrush(Parent?.BackColor ?? Theme.Back)) g.FillRectangle(bg, ClientRectangle);
        _boxes.Clear();
        int x = 0, h = Math.Min(ClientSize.Height - 2, Font.Height + 8), y = (ClientSize.Height - h) / 2;
        for (int i = 0; i < All.Length; i++)
        {
            var (chip, word) = All[i];
            bool on = chip == _chosen;
            int w = ChipWidth(chip);
            var r = new Rectangle(x, y, w, h);
            _boxes.Add(r);
            using (var path = Round(r, h / 2))
            {
                using (var fill = new SolidBrush(on ? Theme.SurfaceAlt : Theme.Surface)) g.FillPath(fill, path);
                using var pen = new Pen(on ? Theme.GoldSolid : Theme.Border, on ? 1.5f : 1f);
                g.DrawPath(pen, path);
                if (Focused && i == _focus) { using var f = new Pen(Theme.Accent) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot }; g.DrawPath(f, Round(Rectangle.Inflate(r, -3, -3), Math.Max(2, h / 2 - 3))); }
            }
            string text = (on ? "✓ " : "") + word;
            var font = on ? _bold! : Font;
            int tw = TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(g, text, font, new Rectangle(r.X + 7, r.Y, tw + 2, r.Height), on ? Theme.Gold : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            if (chip != LinesChip.All && _counts.TryGetValue(chip, out int n))
                TextRenderer.DrawText(g, n.ToString(), _small!, new Rectangle(r.X + 7 + tw + 3, r.Y + 1, r.Right - (r.X + 7 + tw + 3), r.Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            x += w + 6;
        }
    }

    static System.Drawing.Drawing2D.GraphicsPath Round(Rectangle r, int radius)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath();
        int d = Math.Max(2, radius * 2);
        p.AddArc(r.X, r.Y, d, d, 90, 180);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 180);
        p.CloseFigure();
        return p;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        for (int i = 0; i < _boxes.Count; i++) if (_boxes[i].Contains(e.Location)) { _focus = i; Chosen = All[i].Chip; return; }
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Left: _focus = Math.Max(0, _focus - 1); Invalidate(); break;
            case Keys.Right: _focus = Math.Min(All.Length - 1, _focus + 1); Invalidate(); break;
            case Keys.Space or Keys.Enter: Chosen = All[_focus].Chip; break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnFontChanged(EventArgs e) { _bold?.Dispose(); _small?.Dispose(); _bold = _small = null; base.OnFontChanged(e); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= Invalidate; _bold?.Dispose(); _small?.Dispose(); _tip.Dispose(); }
        base.Dispose(disposing);
    }
}

/// The column heads above the Lines list ("WHEN · LINE · ID"), lined up with the list's columns.
internal sealed class LinesHeads : Control
{
    readonly LineList _list;
    Font? _font;

    public LinesHeads(LineList list)
    {
        _list = list;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        list.ColumnsChanged += Invalidate;
        Theme.Changed += Invalidate;
    }

    /// The heads, for tests.
    public static readonly string[] Words = ["WHEN", "LINE", "ID"];

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var bg = new SolidBrush(Parent?.BackColor ?? Theme.Back)) g.FillRectangle(bg, ClientRectangle);
        _font ??= new Font(Font.FontFamily, Math.Max(6f, Font.Size - 1.4f), FontStyle.Regular);
        var (when, line, idRight) = _list.ColumnsNow();
        if (line == 0) return;
        const TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        int off = _list.Left - Left;
        TextRenderer.DrawText(g, "W H E N", _font, new Rectangle(off + when, 0, line - when, Height), Theme.GoldSolid, f);
        TextRenderer.DrawText(g, "L I N E", _font, new Rectangle(off + line + 11, 0, 200, Height), Theme.GoldSolid, f);
        int iw = TextRenderer.MeasureText("I D", _font).Width;
        TextRenderer.DrawText(g, "I D", _font, new Rectangle(off + idRight - iw, 0, iw + 2, Height), Theme.GoldSolid, f);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _list.ColumnsChanged -= Invalidate; Theme.Changed -= Invalidate; _font?.Dispose(); }
        base.Dispose(disposing);
    }
}
