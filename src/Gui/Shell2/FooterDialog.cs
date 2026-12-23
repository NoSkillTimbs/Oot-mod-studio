namespace OotModStudio.Gui.Shell2;

// OWNER: B
/// A dialog whose buttons sit in a footer that wraps and can't be cut off (UI-PROTOTYPE-SPEC.md section 2):
/// AutoScaleMode.Dpi, a body that scrolls, a bottom footer laid out right to left that wraps onto more rows when the
/// window is narrow, a minimum size from the footer, and the whole window clamped to 90% of the work area.
/// Put the content in <see cref="Body"/> and the buttons through <see cref="AddButton"/>.
public class FooterDialog : Form
{
    readonly List<Button> _buttons = [];

    /// The content: it scrolls when it is taller than the room left above the footer.
    public Panel Body { get; } = new() { Dock = DockStyle.Fill, AutoScroll = true };
    /// The buttons, laid out right to left; it wraps.
    public FlowLayoutPanel Footer { get; } = new() { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, WrapContents = true, AutoSize = false };
    /// The buttons in the order they were added (the first is the one Enter presses).
    public IReadOnlyList<Button> FooterButtons => _buttons;
    /// How tall the body would like to be at a width (null: the body's own preferred size).
    public Func<int, Size>? MeasureBody { get; set; }
    /// The widest the window grows for its body, in lines of text (L).
    public double WidestInL { get; set; } = 48;

    public FooterDialog()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.UiFont(9.5f);
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = MaximizeBox = false;
        Controls.Add(Body);
        Controls.Add(Footer);
        ResumeLayout(false);
        PerformLayout();
    }

    /// Adds a footer button. The first one added sits furthest left of the group and is pressed by Enter.
    public Button AddButton(string text, Action? onClick = null, bool primary = false)
    {
        var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, UseMnemonic = false, Tag = primary ? "primary" : null };
        if (onClick != null) b.Click += (_, _) => onClick();
        _buttons.Add(b);
        // right to left: the buttons are put in again so the first added is on the left of the group
        Footer.SuspendLayout();
        Footer.Controls.Clear();
        for (int i = _buttons.Count - 1; i >= 0; i--) Footer.Controls.Add(_buttons[i]);
        Footer.ResumeLayout(false);
        if (_buttons.Count == 1) AcceptButton = b;
        return b;
    }

    int L => Metrics.L(this);
    int S => Metrics.S(this);

    void SizeButtons()
    {
        int l = L, s = S, bh = Metrics.ButtonH(this);
        Footer.Padding = new Padding(2 * s, s, 2 * s, s);
        int most = Math.Max(4 * l, ClientSize.Width - Footer.Padding.Horizontal - s);
        foreach (var b in _buttons)
        {
            b.Margin = new Padding(s, s / 2, 0, s / 2);
            b.Padding = new Padding(s, 0, s, 0);
            b.MinimumSize = new Size(Metrics.MainButtonW(this), bh);
            b.MaximumSize = new Size(most, bh);
        }
        Body.Padding = new Padding(2 * s, 2 * s, 2 * s, s);
    }

    int FooterHeight(int clientWidth) => Footer.GetPreferredSize(new Size(Math.Max(1, clientWidth), 0)).Height;

    /// Sizes the window for <paramref name="workArea"/>: as wide as the content wants (at least 30L), the footer on as
    /// few rows as fit, the body as tall as it wants up to what is left; never more than 90% of the work area.
    public void FitTo(Rectangle workArea)
    {
        SizeContent();
        SizeButtons();
        var chrome = SizeFromClientSize(Size.Empty);
        int maxW = (int)(workArea.Width * 0.9) - chrome.Width, maxH = (int)(workArea.Height * 0.9) - chrome.Height;
        int l = L, s = S;
        int oneRow = _buttons.Sum(b => b.GetPreferredSize(Size.Empty).Width + b.Margin.Horizontal) + Footer.Padding.Horizontal + s;
        int bodyWant = (MeasureBody?.Invoke(int.MaxValue) ?? Body.GetPreferredSize(Size.Empty)).Width + Body.Padding.Horizontal;
        int w = Math.Clamp(Math.Max(Math.Max(30 * l, oneRow), Math.Min(bodyWant, (int)Math.Round(WidestInL * l))), Math.Min(12 * l, maxW), Math.Max(1, maxW));
        ClientSize = new Size(w, ClientSize.Height);
        SizeButtons();   // the widest a button may be follows the width
        int foot = FooterHeight(w);
        int bodyW = w - Body.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;
        int bodyH = (MeasureBody?.Invoke(bodyW) ?? Body.GetPreferredSize(new Size(bodyW, 0))).Height + Body.Padding.Vertical;
        int h = Math.Min(foot + Math.Max(2 * l, bodyH), Math.Max(foot, maxH));
        ClientSize = new Size(w, h);
        Footer.Height = foot;
        int widest = _buttons.Count == 0 ? 0 : _buttons.Max(b => Math.Min(b.GetPreferredSize(Size.Empty).Width, b.MaximumSize.Width) + b.Margin.Horizontal);
        var min = SizeFromClientSize(new Size(Math.Min(w, widest + Footer.Padding.Horizontal + s), foot + Math.Min(2 * l, Math.Max(0, h - foot))));
        MinimumSize = new Size(Math.Min(min.Width, maxW + chrome.Width), Math.Min(min.Height, maxH + chrome.Height));
        PerformLayout();
    }

    /// Sizes the body's controls from the font (L and S) before the window is fitted: at first and after a DPI change.
    protected virtual void SizeContent() { }

    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

    /// Lays <paramref name="rows"/> down the body at its full width, S apart, and sets <see cref="MeasureBody"/>. A
    /// row's Lines: 0 sizes it to its content (a label to its wrapped text, a text box or list box to one line, a
    /// flow panel to its wrapped controls); more makes it that many lines of text (L) tall. <paramref name="widthInL"/>
    /// is the width the body would like, in L. Every row is shown (none is hidden later).
    public void Stack(double widthInL, params (Control Row, double Lines)[] rows)
    {
        foreach (var (row, _) in rows) Body.Controls.Add(row);
        int HeightOf(Control c, double lines, int w) => lines > 0 ? (int)Math.Round(lines * L) : c switch
        {
            Label lb => lb.Text.Length == 0 ? 0 : TextRenderer.MeasureText(lb.Text, lb.Font, new Size(Math.Max(1, w - lb.Padding.Horizontal), 0), Wrap).Height + lb.Padding.Vertical,
            TextBox t => t.PreferredHeight,
            ComboBox cb => cb.PreferredHeight,
            _ => c.GetPreferredSize(new Size(Math.Max(1, w), 0)).Height,
        };
        int Total(int w) => rows.Sum(r => HeightOf(r.Row, r.Lines, w)) + S * Math.Max(0, rows.Length - 1);
        Body.Layout += (_, _) =>
        {
            int w = Math.Max(1, Body.ClientSize.Width - Body.Padding.Horizontal), s = S;
            int x = Body.Padding.Left + Body.AutoScrollPosition.X, y = Body.Padding.Top + Body.AutoScrollPosition.Y;
            foreach (var (row, lines) in rows)
            {
                int h = HeightOf(row, lines, w);
                var r = new Rectangle(x, y, w, h);
                if (row.Bounds != r) row.Bounds = r;
                y += h + s;
            }
        };
        MeasureBody = width =>
        {
            int w = width == int.MaxValue ? (int)Math.Round(widthInL * L) : width;
            return new Size(w, Total(w));
        };
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        // the footer's rows follow the width (a narrower window wraps it onto more rows)
        int foot = FooterHeight(ClientSize.Width);
        if (Footer.Height != foot) Footer.Height = foot;
        base.OnLayout(e);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Theme.Apply(this);
        var screen = Owner != null ? Screen.FromControl(Owner) : Screen.FromPoint(Cursor.Position);
        FitTo(screen.WorkingArea);
        if (Owner == null || StartPosition == FormStartPosition.CenterScreen)
            Location = new Point(screen.WorkingArea.X + (screen.WorkingArea.Width - Width) / 2, screen.WorkingArea.Y + (screen.WorkingArea.Height - Height) / 2);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        FitTo(Screen.FromControl(this).WorkingArea);
    }
}

/// Asks with verbs ("Delete", "Keep it"), never Yes/No, on a <see cref="FooterDialog"/>.
public static class Confirm
{
    /// The dialog <see cref="Ask"/> shows: the text in the body, a button per verb (the first is the default) and
    /// Cancel. <see cref="ConfirmDialog.Answer"/> is the verb pressed, or null.
    public static ConfirmDialog Build(IWin32Window? owner, string title, string text, params string[] verbs) => Build(owner, title, text, withCancel: true, verbs);

    /// <see cref="Build(IWin32Window?, string, string, string[])"/>, with Cancel left out when
    /// <paramref name="withCancel"/> is false: then the last verb is what Esc and closing the window answer (a
    /// question whose answers already include "leave it").
    public static ConfirmDialog Build(IWin32Window? owner, string title, string text, bool withCancel, params string[] verbs)
    {
        var d = new ConfirmDialog { Text = title };
        var label = new Label { Text = text, AutoSize = false, UseMnemonic = false, Location = Point.Empty };
        d.Body.Controls.Add(label);
        const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
        d.MeasureBody = width => width == int.MaxValue
            ? TextRenderer.MeasureText(text, d.Font, Size.Empty, TextFormatFlags.NoPrefix)
            : TextRenderer.MeasureText(text, d.Font, new Size(Math.Max(1, width), 0), wrap);
        d.Body.Layout += (_, _) =>
        {
            int w = Math.Max(1, d.Body.ClientSize.Width - d.Body.Padding.Horizontal);
            label.Bounds = new Rectangle(d.Body.Padding.Left, d.Body.Padding.Top, w, TextRenderer.MeasureText(text, d.Font, new Size(w, 0), wrap).Height);
        };
        for (int i = 0; i < verbs.Length; i++) { var v = verbs[i]; var b = d.AddButton(v, primary: i == 0); b.Click += (_, _) => d.Press(b); }
        if (withCancel || verbs.Length == 0)
        {
            var cancel = d.AddButton("Cancel");
            cancel.Click += (_, _) => d.Press(cancel);
            d.CancelButton = d.Cancel = cancel;
        }
        else
        {
            d.CancelButton = d.FooterButtons[^1];
            d.ClosedAnswer = verbs[^1];
        }
        if (verbs.Length > 0) d.AcceptButton = d.FooterButtons[0];
        return d;
    }

    /// Returns the verb chosen, or null for Cancel / close.
    public static string? Ask(IWin32Window? owner, string title, string text, params string[] verbs) => Ask(owner, title, text, withCancel: true, verbs);

    /// <see cref="Ask(IWin32Window?, string, string, string[])"/>; without Cancel (<paramref name="withCancel"/>
    /// false) closing the window answers the last verb.
    public static string? Ask(IWin32Window? owner, string title, string text, bool withCancel, params string[] verbs)
    {
        if (verbs.Length == 0) return null;
        using var d = Build(owner, title, text, withCancel, verbs);
        d.ShowDialog(owner);
        return d.Answer ?? d.ClosedAnswer;
    }
}

/// A <see cref="Confirm"/> question.
public sealed class ConfirmDialog : FooterDialog
{
    /// The verb pressed (null: Cancel, or the window was closed).
    public string? Answer { get; private set; }
    /// The Cancel button (null: the question has none).
    internal Button? Cancel { get; set; }
    /// What closing the window without a press answers (null, or the last verb when there is no Cancel).
    public string? ClosedAnswer { get; internal set; }

    /// What a footer button does: its verb is the answer (Cancel answers null), then the window closes.
    public void Press(Button b)
    {
        Answer = ReferenceEquals(b, Cancel) ? null : b.Text;
        DialogResult = Answer == null ? DialogResult.Cancel : DialogResult.OK;
        if (Visible) Close();
    }
}

/// One line of text asked for on a <see cref="FooterDialog"/> (to replace the Prompt and AskName boxes).
public static class TextPrompt
{

    /// The question <c>Ask</c> shows, built but not shown: the label (it wraps), the box under it, then
    /// <paramref name="verb"/> (the default) and Cancel in the footer. <paramref name="box"/> holds the answer.
    public static FooterDialog Build(string title, string label, string value, string verb, out TextBox box)
    {
        var d = new FooterDialog { Text = title };
        var text = new Label { Text = label, AutoSize = false, UseMnemonic = false };
        box = new TextBox { Text = value };
        d.Stack(30, (text, 0), (box, 0));
        var ok = d.AddButton(verb, primary: true);
        ok.DialogResult = DialogResult.OK;
        var cancel = d.AddButton("Cancel");
        cancel.DialogResult = DialogResult.Cancel;
        d.AcceptButton = ok;
        d.CancelButton = cancel;
        var b = box;
        d.Shown += (_, _) => { b.Focus(); b.SelectAll(); };
        return d;
    }
}
