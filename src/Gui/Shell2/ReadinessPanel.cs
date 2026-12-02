namespace OotModStudio.Gui.Shell2;

/// The checklist's rows (icon | text | actions), in the setup drop-down, the welcome card and the Settings "Setup"
/// card. Three columns: the state mark, the text (100%) and the buttons (AutoSize). Below 30 lines of width the
/// buttons go under the text instead of beside it. Sizes come from L and S (Metrics), worked out in OnLayout.
public sealed class ReadinessPanel : TableLayoutPanel
{
    sealed record RowParts(ReadinessRow Row, Label Mark, Panel Text, Label Title, Label Detail, Label? Found, FlowLayoutPanel Actions, MagicMeter Meter);

    readonly List<RowParts> _parts = [];
    readonly OwnedToolTip _tips = new();
    bool _arranging;

    public ReadinessPanel()
    {
        ColumnCount = 3;
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        // hosts dock it Top with AutoSize on: the width from the host, the height from the rows
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        GrowStyle = TableLayoutPanelGrowStyle.AddRows;
        BackColor = Color.Transparent;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "Setup checklist";
    }

    /// The rows shown, in order.
    public IReadOnlyList<ReadinessRow> Items { get; private set; } = [];

    /// The buttons sit under the text (the panel is narrower than 30 lines).
    public bool Narrow { get; private set; }

    /// A row's button was clicked.
    public event Action<ReadinessRow, ReadinessAction>? ActionClicked;

    /// Shows <paramref name="rows"/>, each with the buttons <paramref name="actions"/> gives it.
    public void SetRows(IReadOnlyList<ReadinessRow> rows, Func<ReadinessRow, IReadOnlyList<ReadinessAction>> actions)
    {
        SuspendLayout();
        try
        {
            var old = Controls.Cast<Control>().ToList();
            Controls.Clear();
            foreach (var c in old) c.Dispose();
            _parts.Clear();
            RowStyles.Clear();
            RowCount = rows.Count * 2;
            for (int i = 0; i < RowCount; i++) RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Items = rows;
            for (int i = 0; i < rows.Count; i++) AddRow(rows[i], actions(rows[i]), i);
            Narrow = !WideEnough();
            Arrange();
        }
        finally { ResumeLayout(true); }
    }

    void AddRow(ReadinessRow row, IReadOnlyList<ReadinessAction> actions, int index)
    {
        var mark = new Label
        {
            Text = row.Done ? "✓" : row.Optional ? "○" : "⚠",
            Tag = row.Done ? "good" : row.Optional ? "muted" : "warn",
            AutoSize = true,
            Font = Theme.Shared(Theme.FontKind.Ui, Font.SizeInPoints - 0.5f, FontStyle.Bold),
            AccessibleName = row.Done ? "Done" : row.Optional ? "Optional" : "Needed",
        };
        var title = new Label { Text = row.Title, AutoSize = true, UseMnemonic = false, Font = Theme.Shared(Theme.FontKind.Ui, Font.SizeInPoints - 0.5f, FontStyle.Bold), Dock = DockStyle.Top };
        var detail = new Label { Text = row.Detail, AutoSize = true, UseMnemonic = false, Tag = "muted", Dock = DockStyle.Top };
        Label? found = row.Found != null ? new Label { Text = row.Found, AutoSize = true, UseMnemonic = false, Tag = "gold", Dock = DockStyle.Top } : null;
        var meter = new MagicMeter { Visible = false, Dock = DockStyle.Top };
        var text = new Panel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, BackColor = Color.Transparent, Margin = new Padding(0) };
        // docked Top from the last added: title, detail, found, meter
        text.Controls.Add(meter);
        if (found != null) text.Controls.Add(found);
        text.Controls.Add(detail);
        text.Controls.Add(title);
        var acts = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, BackColor = Color.Transparent, Margin = new Padding(0), AccessibleName = row.Title + " actions" };
        bool first = true;
        foreach (var a in actions)
        {
            var b = new Button { Text = a.Text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, UseMnemonic = false, Tag = first && !row.Done ? "primary" : null };
            b.Click += (_, _) => ActionClicked?.Invoke(row, a);
            acts.Controls.Add(b);
            first = false;
        }
        if (row.Tip is { } tip) { _tips.SetToolTip(title, tip); _tips.SetToolTip(detail, tip); _tips.SetToolTip(mark, tip); }
        Controls.Add(mark, 0, index * 2);
        Controls.Add(text, 1, index * 2);
        Controls.Add(acts, 2, index * 2);
        _parts.Add(new RowParts(row, mark, text, title, detail, found, acts, meter));
    }

    /// The buttons of <paramref name="item"/>'s row (null: no such row).
    public Control? ActionsOf(SetupItem item) => _parts.FirstOrDefault(p => p.Row.Item == item)?.Actions;

    /// Shows a meter in <paramref name="item"/>'s row (the catalog being read after the dump was chosen).
    public void SetBusy(SetupItem item, bool busy, double? share = null)
    {
        if (_parts.FirstOrDefault(p => p.Row.Item == item) is not { } p) return;
        p.Meter.Visible = busy;
        if (busy) p.Meter.Value = share;
    }

    /// Draws the eye to <paramref name="item"/>'s row for a moment (OpenSetup).
    public void Flash(SetupItem item)
    {
        if (_parts.FirstOrDefault(p => p.Row.Item == item) is not { } p) return;
        var was = p.Text.BackColor;
        p.Text.BackColor = Theme.Mix(Theme.Surface, Theme.GoldSolid, .35f);
        int ticks = 0;
        var t = new System.Windows.Forms.Timer { Interval = 120 };
        t.Tick += (_, _) =>
        {
            if (p.Text.IsDisposed || ++ticks > 10) { t.Dispose(); if (!p.Text.IsDisposed) p.Text.BackColor = was; return; }
            p.Text.BackColor = Theme.Mix(Theme.Surface, Theme.GoldSolid, .35f * (1 - ticks / 10f));
        };
        t.Start();
        if (Parent is ScrollableControl sc && sc.AutoScroll) sc.ScrollControlIntoView(p.Text);
    }

    bool WideEnough() => Width >= 30 * Metrics.L(this);

    protected override void OnLayout(LayoutEventArgs levent)
    {
        if (!_arranging && _parts.Count > 0)
        {
            bool narrow = !WideEnough();
            if (narrow != Narrow) { Narrow = narrow; Arrange(); }
            FitText();
        }
        base.OnLayout(levent);
    }

    /// Its rows turn visible one control at a time: each would lay out the panel and every AutoSize parent above it
    /// (Settings' Setup card, the setup drop-down). Held, the panel is laid out once.
    protected override void OnVisibleChanged(EventArgs e) => LayoutHold.Run(this, () => base.OnVisibleChanged(e));

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Spacing(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Spacing(); }

    /// Puts each row's buttons beside the text (wide) or under it (narrow), and sets the gaps from S.
    void Arrange()
    {
        _arranging = true;
        try
        {
            for (int i = 0; i < _parts.Count; i++)
            {
                var acts = _parts[i].Actions;
                // beside the text the buttons stay on one line (a wrapping AutoSize panel stacks them one per line);
                // under it they wrap at the column's width
                acts.WrapContents = Narrow;
                acts.MaximumSize = Narrow ? new Size(Math.Max(1, Width - Padding.Horizontal - 3 * Metrics.L(this)), 0) : Size.Empty;
                SetCellPosition(acts, Narrow ? new TableLayoutPanelCellPosition(1, i * 2 + 1) : new TableLayoutPanelCellPosition(2, i * 2));
                SetColumnSpan(_parts[i].Text, 1);
            }
            Spacing();
        }
        finally { _arranging = false; }
    }

    void Spacing()
    {
        int s = Metrics.S(this);
        Padding = new Padding(2 * s, s, 2 * s, s);
        foreach (var p in _parts)
        {
            p.Mark.Margin = new Padding(0, s, s, 0);
            p.Text.Margin = new Padding(0, s, s, Narrow ? 0 : s);
            p.Actions.Margin = new Padding(0, Narrow ? s / 2 : s, 0, s);
            foreach (Control b in p.Actions.Controls) { b.Margin = new Padding(0, 0, s, s / 2); b.Padding = new Padding(s / 2, 0, s / 2, 0); }
            p.Meter.Height = Math.Max(4, Metrics.L(this) / 3);
        }
    }

    /// The text column's labels wrap at the column's width.
    void FitText()
    {
        int s = Metrics.S(this);
        int mark = _parts.Count > 0 ? _parts.Max(p => p.Mark.PreferredWidth + p.Mark.Margin.Horizontal) : 0;
        int acts = Narrow ? 0 : _parts.Max(p => p.Actions.PreferredSize.Width + p.Actions.Margin.Horizontal);
        int w = Math.Max(8 * Metrics.L(this), Width - Padding.Horizontal - mark - acts - 2 * s);
        foreach (var p in _parts)
            foreach (var l in new[] { p.Title, p.Detail, p.Found })
                if (l != null && l.MaximumSize.Width != w) l.MaximumSize = new Size(w, 0);
    }

    protected override void Dispose(bool disposing) { if (disposing) _tips.Dispose(); base.Dispose(disposing); }
}

/// The readiness pill's drop-down: the checklist, 34 lines wide, in a ToolStripDropDown (a top-level window, so it
/// never covers a 3D preview with a child control), inside a gold frame. It sizes itself as it opens, when its font
/// or DPI changes, and when its rows change while it is open.
public sealed class SetupDropDown : ToolStripDropDown
{
    readonly ToolStripControlHost _host;
    bool _fitting;

    public SetupDropDown(Font font)
    {
        Panel = new ReadinessPanel { Font = font, Dock = DockStyle.Top, AutoSize = true };
        Frame = new GoldFrame { Font = font };
        var inner = new Panel { Dock = DockStyle.Fill, Tag = "card", BackColor = Theme.Surface, AutoScroll = true };
        inner.Controls.Add(Panel);
        Frame.Controls.Add(inner);
        _host = new ToolStripControlHost(Frame) { AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty };
        Items.Add(_host);
        Padding = Padding.Empty;
        BackColor = Theme.Surface;
        AccessibleName = "Setup";
        Panel.Layout += (_, _) => { if (Visible) Fit(); };
    }

    public ReadinessPanel Panel { get; }

    /// The gold frame round the checklist (MainForm themes it before showing).
    public Panel Frame { get; }

    /// The screen area it must fit in (MainForm: the pill's screen); at most 80% of its height is used.
    public Rectangle WorkingArea { get; set; } = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 642);

    /// Its width: 34 lines of the checklist's font.
    public int FitWidth => 34 * Metrics.L(Panel);

    protected override void OnOpening(System.ComponentModel.CancelEventArgs e) { Fit(); base.OnOpening(e); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Fit(); }

    /// 34 lines wide and as tall as its rows (at most 80% of the working area's height).
    void Fit()
    {
        if (_fitting) return;
        _fitting = true;
        try
        {
            int w = FitWidth;
            int panelW = w - Frame.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;
            if (Panel.Width != panelW) { Panel.Width = panelW; Panel.PerformLayout(); }
            int h = Math.Min(Panel.PreferredSize.Height + Frame.Padding.Vertical + Metrics.Px(Panel, 4), (int)(WorkingArea.Height * .8));
            var size = new Size(w, h);
            if (_host.Size != size) _host.Size = size;
            if (Frame.Size != size) Frame.Size = size;
        }
        finally { _fitting = false; }
    }
}

/// A Surface panel with a 2 px gold rim painted on its edge (the rim stays through Theme.Apply and theme changes).
public sealed class GoldFrame : Panel
{
    public GoldFrame()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Tag = "card";
        BackColor = Theme.Surface;
        Rim();
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Rim(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Rim(); }

    void Rim() { int px = Metrics.Px(this, 2); if (Padding.All != px) Padding = new Padding(px); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        float px = Metrics.Px(this, 2);
        var r = new RectangleF(px / 2, px / 2, Width - px, Height - px);
        using var pen = Theme.GoldPen(r, px);
        // on the very edge whatever the pen's width (the Studio design draws its frames as hairlines)
        float w = pen.Width;
        e.Graphics.DrawRectangle(pen, w / 2, w / 2, Width - w, Height - w);
    }
}
