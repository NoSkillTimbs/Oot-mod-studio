using System.Drawing.Drawing2D;

namespace OotModStudio.Gui.Shell2;

// OWNER: C
/// The first-run card on the Mods tab: "Welcome to OoT Mod Studio", one line, the readiness checklist, [Done]
/// (MainForm sets StudioConfig.WelcomeSeen). Docked Top above the preview, a 2 px gold frame; nothing modal.
public sealed class WelcomeCard : Panel
{
    readonly Label _title, _line;
    readonly FlowLayoutPanel _footer;

    public WelcomeCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Dock = DockStyle.Top;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Tag = "card";
        AccessibleRole = AccessibleRole.Grouping;
        AccessibleName = Title;
        _title = new Label { Text = Title, AutoSize = true, Dock = DockStyle.Top, Font = Theme.TitleFont(13f), Tag = "gold", UseMnemonic = false };
        _line = new Label { Text = Line, AutoSize = true, Dock = DockStyle.Top, Tag = "muted", UseMnemonic = false };
        Checklist = new ReadinessPanel { Dock = DockStyle.Top, AutoSize = true };
        DoneButton = new Button { Text = "Done", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Tag = "primary" };
        DoneButton.Click += (_, _) => Done?.Invoke();
        _footer = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = true, BackColor = Color.Transparent };
        _footer.Controls.Add(DoneButton);
        // docked Top from the last added: title, line, checklist, footer
        Controls.Add(_footer);
        Controls.Add(Checklist);
        Controls.Add(_line);
        Controls.Add(_title);
        Spacing();
    }

    public string Title => "Welcome to OoT Mod Studio";
    public string Line => "It found what it could; nothing here stops you looking around. Set up the rest whenever you like.";

    /// The readiness rows (MainForm fills them and handles their buttons).
    public ReadinessPanel Checklist { get; }

    public Button DoneButton { get; }

    /// [Done] was clicked.
    public event Action? Done;

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Spacing(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Spacing(); }

    void Spacing()
    {
        int s = Metrics.S(this), px = Metrics.Px(this, 2);
        Padding = new Padding(2 * s + px, 2 * s + px, 2 * s + px, s + px);
        _line.Padding = new Padding(0, s / 2, 0, s);
        _footer.Padding = new Padding(0, s, 0, 0);
        DoneButton.Padding = new Padding(s, 0, s, 0);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        int w = Math.Max(100, ClientSize.Width - Padding.Horizontal);
        if (_line.MaximumSize.Width != w) _line.MaximumSize = new Size(w, 0);
        base.OnLayout(levent);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float px = Metrics.Px(this, 2);
        var r = new RectangleF(px / 2, px / 2, Width - px - 1, Height - px - 1);
        using var pen = Theme.GoldPen(r, px);
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
    }
}
