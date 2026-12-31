using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// The window of both imports, a model's and an animation's. Across the top: what goes where, each answer a tile that
/// changes it. On the left one column: whether it is ready and what to look at, then the few options, the rest folded.
/// On the right the preview with its play controls. Along the bottom: what is running, and Save.
public abstract class ImportWindow : Form
{
    protected const int ColumnWidth = 320;

    // ---- the column
    protected readonly FlowLayoutPanel Side = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Tag = "card", Padding = new Padding(12, 8, 0, 12) };
    /// "Ready to save", "2 things to look at": the first thing in the column.
    protected readonly Label Headline = new() { AutoSize = true, MaximumSize = new Size(ColumnWidth, 0), UseMnemonic = false, Font = Theme.UiFont(12f, FontStyle.Bold), Margin = new Padding(0, 2, 0, 4) };
    protected readonly Panel SideBox = new() { Dock = DockStyle.Left, Width = 382, Padding = new Padding(14, 12, 0, 0) };

    // ---- the preview
    protected readonly PreviewFrame Frame = new() { Dock = DockStyle.Fill, Captioned = false };

    // ---- over the preview: a step that failed, with Try again; a save that worked, with what to do next
    protected readonly FlowLayoutPanel Problem = NewNotice();
    readonly Label _problemText = new() { AutoSize = true, UseMnemonic = false, Tag = "warn" }, _problemHint = new() { AutoSize = true, UseMnemonic = false, Tag = "muted" };
    protected readonly Button TryAgain = new() { Text = "Try again", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    Func<Task>? _retry;
    protected readonly FlowLayoutPanel Saved = NewNotice();
    readonly Label _doneTitle = new() { AutoSize = true, UseMnemonic = false, Tag = "good", Font = Theme.UiFont(12f, FontStyle.Bold) }, _doneNext = new() { AutoSize = true, UseMnemonic = false };
    readonly TextBox _doneText = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = 110, BorderStyle = BorderStyle.FixedSingle };
    readonly SideSection _doneDetails;
    protected readonly FlowLayoutPanel DoneButtons = new() { AutoSize = true, WrapContents = false, BackColor = Color.Transparent, Margin = new Padding(0, 6, 0, 0) };

    // ---- the bottom bar
    protected readonly Panel Foot = new() { Dock = DockStyle.Bottom, Height = 56, Padding = new Padding(14, 10, 14, 10) };
    protected readonly FlowLayoutPanel Buttons = new() { Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, FlowDirection = FlowDirection.LeftToRight, BackColor = Color.Transparent };
    /// Why Save is greyed out, or what is running (Windows shows no tooltip on a disabled button, so it is said here).
    protected readonly Label Why = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Tag = "muted", UseMnemonic = false, AutoEllipsis = true };
    protected readonly Button SaveButton = new() { Text = "Save to…", AutoSize = true, Tag = "primary", UseMnemonic = false };
    protected readonly Button CloseButton = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };

    static FlowLayoutPanel NewNotice() => new() { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14, 8, 14, 8), Visible = false };
    protected static FlowLayoutPanel NewColumn() => new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, BackColor = Color.Transparent };
    protected static Label NewNote(string text = "") => new() { Text = text, AutoSize = true, MaximumSize = new Size(ColumnWidth, 0), Tag = "muted", UseMnemonic = false, Margin = new Padding(0, 2, 0, 2) };
    protected static Label NewHeading(string text) => new() { Text = text, AutoSize = true, Font = Theme.UiFont(9.5f, FontStyle.Bold), Margin = new Padding(0, 12, 0, 4), UseMnemonic = false };
    /// A line between two parts of the column.
    protected static Panel NewRule() => new Rule { Width = ColumnWidth, Height = 1, Margin = new Padding(0, 10, 0, 6), BackColor = Color.Transparent };
    sealed class Rule : Panel { protected override void OnPaint(PaintEventArgs e) { using var p = new Pen(Theme.Border); e.Graphics.DrawLine(p, 0, 0, Width, 0); } }

    protected ImportWindow()
    {
        // scaled by DPI (UI-PROTOTYPE-SPEC.md section 6): laid out at 96 dpi, scaled once on a bigger screen
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Width = 1180; Height = 860; StartPosition = FormStartPosition.CenterParent; MinimumSize = new Size(900, 600);
        // never bigger than the screen it opens on (the tightest is 1280×642 DIP): Save and Close stay reachable
        var (fit, min) = ClampSize(Size, MinimumSize, Screen.FromPoint(Cursor.Position).WorkingArea);
        MinimumSize = min; Size = fit;
        Font = Theme.UiFont(9.5f);
        _doneDetails = new SideSection("What was written", _doneText) { BackColor = Color.Transparent };
        Problem.Controls.AddRange([_problemText, _problemHint, TryAgain]);
        TryAgain.Click += async (_, _) => { if (_retry is { } again) await again(); };
        Saved.Controls.AddRange([_doneTitle, _doneNext, DoneButtons, _doneDetails]);
        // the messages wrap at the preview's width
        foreach (var panel in new[] { Problem, Saved })
            panel.SizeChanged += (_, _) =>
            {
                int w = Math.Max(200, panel.ClientSize.Width - panel.Padding.Horizontal - 6);
                foreach (var l in panel.Controls.OfType<Label>()) l.MaximumSize = new Size(w, 0);
                _doneText.Width = Math.Max(200, Saved.ClientSize.Width - Saved.Padding.Horizontal - 6);
            };
        SideBox.Controls.Add(Side);
        Foot.Controls.Add(Why); Foot.Controls.Add(Buttons);
        CancelButton = CloseButton;
    }

    /// Puts the window together once its parts are filled: docking goes from the last added.
    protected void Assemble(RouteLine route, Control play)
    {
        Controls.AddRange([Frame, play, Saved, Problem, SideBox, Foot, route]);
    }

    /// The theme, then the scaling, then the size against the screen again.
    protected void Finish()
    {
        Theme.Apply(this);
        ResumeLayout(false);
        PerformLayout();
        FitTo(Screen.FromPoint(Cursor.Position).WorkingArea);
    }

    // ------------------------------------------------------------------ sizes

    float _scale = 1f;   // how much the window has been scaled from its 96-dpi layout (controls made later follow it)
    /// A length laid out at 96 dpi, at the window's scale (for controls made after it was scaled).
    protected int Px(int px96) => (int)Math.Round(px96 * _scale);
    protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { _scale *= factor.Height; base.ScaleControl(factor, specified); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        int h = Buttons.GetPreferredSize(Size.Empty).Height + Foot.Padding.Vertical;
        if (Foot.Height != h) Foot.Height = h;
        base.OnLayout(e);
    }

    /// The window's size and minimum on a work area: at most 90% of it, so the bottom bar is never off screen at
    /// 1920×1080 and 150% (1280×642 DIP); the minimum shrinks with it.
    public static (Size Size, Size Min) ClampSize(Size wanted, Size min, Rectangle workArea)
    {
        int maxW = (int)(workArea.Width * 0.9), maxH = (int)(workArea.Height * 0.9);
        var size = new Size(Math.Min(wanted.Width, maxW), Math.Min(wanted.Height, maxH));
        return (size, new Size(Math.Min(min.Width, size.Width), Math.Min(min.Height, size.Height)));
    }

    /// Never bigger than the work area it opens on: after the DPI scaling, when it opens and after a DPI change.
    internal void FitTo(Rectangle workArea)
    {
        var (fit, min) = ClampSize(Size, MinimumSize, workArea);
        MinimumSize = min; Size = fit;
        if (StartPosition != FormStartPosition.Manual && Visible && !workArea.Contains(Bounds))
            Location = new Point(Math.Clamp(Left, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width)), Math.Clamp(Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height)));
    }

    protected override void OnLoad(EventArgs e)
    {
        FitTo(Screen.FromControl(Owner ?? (Control)this).WorkingArea);   // before the base centres it on its owner
        base.OnLoad(e);
    }
    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); FitTo(Screen.FromControl(this).WorkingArea); }

    /// A text box as tall as its words (no scroll bar inside the column's own).
    protected static void FitText(TextBox t) => t.Height = TextRenderer.MeasureText(t.Text + " ", t.Font, new Size(Math.Max(50, t.ClientSize.Width - 8), 0), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height + 6;

    // ------------------------------------------------------------------ what it says

    internal string HeadlineText => Headline.Text;
    internal string ProblemText => Problem.Visible ? _problemText.Text : "";
    internal string SaveText => SaveButton.Text;

    protected void ShowHeadline(string text, string tag)
    {
        Headline.Text = text;
        if (Headline.Tag as string == tag) return;
        Headline.Tag = tag; Theme.Apply(Headline);
    }

    protected void ShowProblem(string what, string hint, Func<Task>? retry, string again = "Try again")
    {
        _problemText.Text = what; _problemHint.Text = hint; _problemHint.Visible = hint.Length > 0;
        _retry = retry; TryAgain.Visible = retry != null; TryAgain.Text = again;
        Problem.Visible = true;
    }
    protected void HideProblem() { Problem.Visible = false; _retry = null; }

    /// A save that worked: where it went, what to do next, and folded what was written.
    protected void ShowDone(string title, string next, IEnumerable<string> written)
    {
        _doneTitle.Text = title; _doneNext.Text = next;
        _doneText.Text = string.Join("\r\n", written);
        _doneDetails.Visible = _doneText.TextLength > 0;
        Saved.Visible = true;
    }

    /// What to do next, said again with something found since.
    protected void SayNext(string next) => _doneNext.Text = next;

    // ------------------------------------------------------------------ a tile's list, opened under it

    Panel? _flyout; Control? _from; long _closedAt; Control? _closedFrom;
    readonly Outside _outside = new();
    readonly Dictionary<Panel, Size> _listSize = [];   // as first opened: a small window shortens it only while it is small

    /// Puts a list in the window, closed. It stays there: a pick by keyboard, a test and a screen reader find it.
    protected Panel NewFlyout(Control body, Size size)
    {
        var p = new Panel { Tag = "card", Size = size, Padding = new Padding(2), Visible = false };
        p.Paint += (_, e) => { using var pen = new Pen(Theme.Accent, Metrics.Px(p, 2)) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset }; e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1); };
        body.Dock = DockStyle.Fill;
        p.Controls.Add(body);
        Controls.Add(p);
        return p;
    }

    protected void OpenFlyout(Panel flyout, Control under)
    {
        // the click that closed it was on its own tile: that was the point of it
        if (_closedFrom == under && Environment.TickCount64 - _closedAt < 250) return;
        CloseFlyout();
        var at = PointToClient(under.PointToScreen(new Point(0, under.Height)));
        _listSize.TryAdd(flyout, flyout.Size);
        int w = Math.Min(Math.Max(_listSize[flyout].Width, under.Width), ClientSize.Width - Px(12)), h = Math.Min(_listSize[flyout].Height, ClientSize.Height - at.Y - Px(10));
        flyout.SetBounds(Math.Clamp(at.X, Px(6), Math.Max(Px(6), ClientSize.Width - w - Px(6))), at.Y + Px(2), w, h);
        flyout.Visible = true; flyout.BringToFront();
        _flyout = flyout; _from = under;
        (flyout.Controls.Cast<Control>().SelectMany(Deep).OfType<TextBox>().FirstOrDefault(t => t.Visible) as Control ?? flyout).Focus();
        _outside.Watch(flyout, () => CloseFlyout());
        static IEnumerable<Control> Deep(Control c) => c.Controls.Cast<Control>().SelectMany(Deep).Prepend(c);
    }

    protected internal bool CloseFlyout()
    {
        if (_flyout is not { } f) return false;
        _outside.Stop();
        bool inside = f.ContainsFocus;
        f.Visible = false;
        (_closedFrom, _closedAt) = (_from, Environment.TickCount64);
        if (inside && _from is { IsDisposed: false } t) t.Focus();
        _flyout = null; _from = null;
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) => keyData == Keys.Escape && CloseFlyout() || base.ProcessCmdKey(ref msg, keyData);
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); CloseFlyout(); }
    protected override void Dispose(bool disposing) { if (disposing) _outside.Stop(); base.Dispose(disposing); }

    /// Closes the open list when the mouse is pressed anywhere else.
    sealed class Outside : IMessageFilter
    {
        Control? _in; Action? _close;
        public void Watch(Control inside, Action close) { Stop(); _in = inside; _close = close; Application.AddMessageFilter(this); }
        public void Stop() { if (_in == null) return; Application.RemoveMessageFilter(this); _in = null; _close = null; }
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg is 0x201 or 0x204 or 0xA1 && _in is { IsDisposed: false } c && !c.RectangleToScreen(c.ClientRectangle).Contains(Cursor.Position)) _close?.Invoke();
            return false;
        }
    }
}
