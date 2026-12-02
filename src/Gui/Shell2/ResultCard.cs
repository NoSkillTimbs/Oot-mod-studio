using System.Drawing.Drawing2D;

namespace OotModStudio.Gui.Shell2;

/// A finished job's card: gold frame, tone bar, title, summary, up
/// to 3 problems then "+N more · Details", a wrapping footer of actions and ×. It docks where the job started and
/// pushes the page down (never over a preview). It sizes itself from its text in OnLayout, OnFontChanged and
/// OnDpiChangedAfterParent only.
public sealed class ResultCard : Panel
{
    readonly Label _title = new() { AutoSize = false, UseMnemonic = false, Tag = "gold" };
    readonly Label _summary = new() { AutoSize = false, UseMnemonic = false };
    readonly Label _line = new() { AutoSize = false, UseMnemonic = false, Tag = "muted", Visible = false };
    readonly Label _problems = new() { AutoSize = false, UseMnemonic = false, Tag = "warn", Visible = false };
    readonly LinkLabel _more = new() { AutoSize = false, UseMnemonic = false, Visible = false };
    readonly FlowLayoutPanel _footer = new() { AutoSize = false, WrapContents = true, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty, Padding = Padding.Empty, Tag = "card" };
    readonly Button _close = new() { Text = "×", AutoSize = false, TabStop = true, AccessibleName = "Close the card" };
    readonly List<Button> _buttons = [];
    List<string> _problemTexts = [];
    bool _sizing;

    public JobResult? Result { get; private set; }

    /// A footer button was pressed (the host runs it).
    public event Action<ResultAction>? ActionClicked;
    /// × was pressed (the host takes the card away).
    public event Action? CloseClicked;

    public ResultCard()
    {
        Dock = DockStyle.Top;
        Tag = "card";
        AccessibleRole = AccessibleRole.Alert;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
        _close.FlatStyle = FlatStyle.Flat;
        _close.FlatAppearance.BorderSize = 0;
        _close.Click += (_, _) => CloseClicked?.Invoke();
        _more.LinkClicked += (_, _) => { if (Result?.Actions.FirstOrDefault(a => a.Verb == ResultVerb.Details) is { } d) Press(d); };
        Controls.AddRange([_title, _summary, _line, _problems, _more, _footer, _close]);
    }

    public IReadOnlyList<Button> Buttons => _buttons;
    public Button CloseButton => _close;
    public IReadOnlyList<string> ProblemTexts => _problemTexts;
    public string? MoreText => _more.Visible ? _more.Text : null;
    public string? LineText => _line.Visible ? _line.Text : null;

    public void Show(JobResult result)
    {
        Result = result;
        Text = result.Title;
        AccessibleName = result.Title;
        AccessibleDescription = result.Summary;
        _title.Text = result.Title;
        _summary.Text = result.Summary;
        var (shown, more) = ResultCards.ProblemLines(result.Problems);
        _problemTexts = [.. shown];
        _problems.Text = string.Join(Environment.NewLine, shown.Select(p => "⚠ " + p));
        _problems.Visible = shown.Count > 0;
        _more.Text = more ?? "";
        _more.Visible = more != null;
        if (more != null) _more.LinkArea = new LinkArea(more.IndexOf("Details", StringComparison.Ordinal) is int i and >= 0 ? i : 0, more.Length - (more.IndexOf("Details", StringComparison.Ordinal) is int j and >= 0 ? j : 0));
        _line.Visible = false;
        foreach (var b in _buttons) { _footer.Controls.Remove(b); b.Dispose(); }
        _buttons.Clear();
        for (int k = 0; k < result.Actions.Count; k++)
        {
            var a = result.Actions[k];
            bool primary = k == 0 && a.Verb is ResultVerb.TurnOnAndInstall or ResultVerb.InstallNow or ResultVerb.TryAgain;
            var b = new Button { Text = a.Text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, UseMnemonic = false, Tag = primary ? "primary" : null };
            b.Click += (_, _) => Press(a);
            _buttons.Add(b);
            _footer.Controls.Add(b);
        }
        Theme.Apply(this);
        Restyle();
        PerformLayout();
        Invalidate();
    }

    /// The line under the summary while it installs ("Installing…", then "✓ In the game: restart it in Lichii").
    public void SetLine(string? text, Tone tone = Tone.Info)
    {
        _line.Text = text ?? "";
        _line.Visible = !string.IsNullOrEmpty(text);
        _line.Tag = tone switch { Tone.Good => "good", Tone.Warn => "warn", Tone.Bad => "bad", _ => "muted" };   // Theme.Apply keeps it
        _line.ForeColor = tone == Tone.Info ? Theme.Muted : Theme.ToneColor(tone);
        PerformLayout();
    }

    /// Presses a footer action (what its button does; also for tests, which never show the card).
    internal void Press(ResultAction a) => ActionClicked?.Invoke(a);

    /// For tests and the host: × is <paramref name="close"/>.
    internal void Press(ResultAction a, bool close) { if (close) CloseClicked?.Invoke(); else Press(a); }

    void Restyle()
    {
        _title.Font = Theme.Shared(Theme.FontKind.Title, Math.Max(8f, Font.SizeInPoints + 1.5f));
        _title.ForeColor = Theme.Gold;
        _summary.ForeColor = Theme.Text;
        _problems.ForeColor = Theme.Warn;
        _more.LinkColor = _more.ActiveLinkColor = _more.VisitedLinkColor = Theme.Gold;
        _more.ForeColor = Theme.Muted;
        _close.ForeColor = Theme.Muted;
        _close.BackColor = Theme.Surface;
        BackColor = Theme.Surface;
    }

    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

    static int TextHeight(Label l, int width) =>
        string.IsNullOrEmpty(l.Text) ? 0 : TextRenderer.MeasureText(l.Text, l.Font, new Size(Math.Max(1, width), 0), Wrap).Height;

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Restyle(); PerformLayout(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_sizing) return;
        _sizing = true;
        try
        {
            int l = Metrics.L(this), s = Metrics.S(this), bar = Metrics.Px(this, 4);
            int left = bar + 2 * s, right = Width - 2 * s;
            int w = Math.Max(4 * l, right - left);
            int closeW = (int)Math.Round(1.5 * l);
            _close.Bounds = new Rectangle(Width - s - closeW, s, closeW, closeW);
            int y = 2 * s;
            int tw = Math.Max(2 * l, w - closeW);
            _title.Bounds = new Rectangle(left, y, tw, Math.Max(l, TextHeight(_title, tw)));
            y = _title.Bottom + s / 2;
            _summary.Bounds = new Rectangle(left, y, w, TextHeight(_summary, w));
            y = _summary.Bottom;
            if (_line.Visible) { _line.Bounds = new Rectangle(left, y + s / 2, w, TextHeight(_line, w)); y = _line.Bottom; }
            if (_problems.Visible) { _problems.Bounds = new Rectangle(left, y + s, w, TextHeight(_problems, w)); y = _problems.Bottom; }
            if (_more.Visible) { _more.Bounds = new Rectangle(left, y, w, TextHeight(_more, w)); y = _more.Bottom; }
            int bh = (int)Math.Round(1.75 * l);
            // a button wider than the card (a very long verb) is narrowed to fit; the footer wraps at the card's width
            foreach (var b in _buttons) { b.MinimumSize = new Size(0, bh); b.MaximumSize = new Size(w, 0); b.Margin = new Padding(0, 0, s, s); b.Padding = new Padding(s, 0, s, 0); }
            if (_buttons.Count > 0)
            {
                var pref = _footer.GetPreferredSize(new Size(w, 0));
                _footer.Bounds = new Rectangle(left, y + 2 * s, w, Math.Max(bh + s, pref.Height));
                _footer.PerformLayout();
                y = _footer.Bottom - s;
            }
            else _footer.Bounds = new Rectangle(left, y, w, 0);
            int h = y + 2 * s;
            if (Dock is DockStyle.Top or DockStyle.Bottom or DockStyle.None && Height != h) Height = h;
        }
        finally { _sizing = false; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int bar = Metrics.Px(this, 4);
        var tone = Result?.Tone ?? Tone.Info;
        using (var b = new SolidBrush(Theme.ToneColor(tone))) g.FillRectangle(b, 0, 0, bar * 2, Height);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float pw = Metrics.Px(this, 2);
        using var pen = Theme.GoldPen(new RectangleF(0, 0, Width, Height), pw);
        g.DrawRectangle(pen, pw / 2, pw / 2, Width - pw, Height - pw);
    }
}

/// Puts a result card where the job started: docked at the top of <c>host</c>, before the page's own content, so
/// it pushes the page down. A second result there replaces the first.
public static class ResultHost
{
    public static ResultCard Place(Control host, JobResult result)
    {
        var card = host.Controls.OfType<ResultCard>().FirstOrDefault();
        if (card == null)
        {
            card = new ResultCard { Dock = DockStyle.Top, Font = host.Font };
            card.CloseClicked += () => { host.Controls.Remove(card); card.Dispose(); };
            host.Controls.Add(card);
            card.SendToBack();   // docked first: above the page's Fill content
        }
        card.Show(result);
        host.PerformLayout();
        return card;
    }

    /// The tab page a host sits on (null: none).
    public static TabPage? PageOf(Control? c)
    {
        for (; c != null; c = c.Parent) if (c is TabPage p) return p;
        return null;
    }
}

/// The pure builders of result cards, and their words. ForSwap / ForSwapFailed are for a swap, ForImport for an import.
/// Card titles say what is true now ("Malon now shows Ruto's model ✓"); the summary says where it went and how much;
/// the first button is the next step (Turn on & install when the mod is off, Install now when changes wait).
public static class ResultCards
{
    static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";

    static string Sentence(string s) => s.Length == 0 || ".!?…".Contains(s[^1]) ? s : s + ".";

    /// The next step for a mod that was written to: turn it on (and install), or install the changes.
    static IEnumerable<ResultAction> NextStep(bool modOn, bool changesWaiting)
    {
        if (!modOn) yield return new("Turn on & install", ResultVerb.TurnOnAndInstall);
        else if (changesWaiting) yield return new("Install now", ResultVerb.InstallNow);
    }

    /// A swap that wrote its files. <paramref name="changesWaiting"/>: the mod is on and not installed yet.
    public static JobResult ForSwap(string source, string target, bool ontoPlayer, string modName, bool modOn, bool changesWaiting,
                                    int written, IReadOnlyList<string> problems, int warnings)
    {
        string what = ontoPlayer ? $"{target} is now {source}" : $"{target} now shows {source}'s model";
        string title = problems.Count == 0 ? what + " ✓" : $"{what}, with {Count(problems.Count, "problem", "problems")}";
        string summary = $"Saved in {modName} · {Count(written, "file", "files")}" + (warnings > 0 ? " · " + Count(warnings, "warning", "warnings") : "");
        return new("swap", problems.Count > 0 ? Tone.Warn : Tone.Good, title, summary, modName, modOn, problems,
                   [.. NextStep(modOn, changesWaiting), new("Open mod", ResultVerb.OpenMod), new("Details", ResultVerb.Details)]);
    }

    /// A swap that failed before writing (or part way). The reason is in the summary; Details has the log.
    public static JobResult ForSwapFailed(string source, string target, string reason) =>
        new("swap", Tone.Bad, "Swap failed", Sentence($"{target} couldn't be given {source}'s model: {reason.Trim()}"), null, false, [],
            [new("Try again", ResultVerb.TryAgain), new("Details", ResultVerb.Details)]);

    /// A mod package imported into the library.
    public static JobResult ForImport(string modName, int files, int fixes, bool modOn, bool installed, IReadOnlyList<string> problems)
    {
        var parts = new List<string> { Count(files, "file", "files") };
        if (fixes > 0) parts.Add(Count(fixes, "fix", "fixes"));
        parts.Add(!modOn ? "off" : installed ? "on & installed ✓" : "on · not installed yet");
        return new("import", problems.Count > 0 ? Tone.Warn : Tone.Good, $"Imported {modName}", string.Join(" · ", parts), modName, modOn, problems,
                   [.. NextStep(modOn, !installed), new("Open mod", ResultVerb.OpenMod), new("Details", ResultVerb.Details)]);
    }

    /// The problems a card lists (up to <paramref name="max"/>), and "+N more · Details" for the rest.
    public static (IReadOnlyList<string> Shown, string? More) ProblemLines(IReadOnlyList<string> problems, int max = 3) =>
        problems.Count <= max ? (problems, null) : ([.. problems.Take(max)], $"+{problems.Count - max} more · Details");

    /// The card's line once the install has finished: where to see it.
    public static string InstalledLine(IReadOnlyList<string> targets)
    {
        if (targets.Count == 0) return "✓ Installed";
        return "✓ In the game: restart it in " + (targets.Count == 1 ? targets[0] : string.Join(", ", targets.Take(targets.Count - 1)) + " or " + targets[^1]);
    }
}
