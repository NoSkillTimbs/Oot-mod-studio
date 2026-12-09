using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

// OWNER: B
/// The one-line strip at the bottom of the window. Today's app: a chevron and "Terminal", the latest log line and the
/// load-order summary; clicking it (or Space / Enter) opens the Terminal and Load-order status panes under it.
/// In the prototype (<see cref="ActivityMode"/>, UI-PROTOTYPE-SPEC.md section 2, Activity): a chevron and "Activity",
/// the latest line, and while a job runs its Describe(), a MagicMeter and Cancel (when the job can be cancelled);
/// badges "⚠ 2" and "✕ 1" for problems not seen yet. 1.7L tall. The load-order summary has moved to the Mods page,
/// so <see cref="SetSummary"/> does nothing there.
public sealed class TerminalBar : Control
{
    bool _open, _hover, _activity;
    string _last = "";
    (string Text, bool Warn)[] _summary = [];
    IReadOnlyList<string> _badges = [];
    string? _job;
    readonly MagicMeter _meter = new() { Visible = false, TabStop = false };
    readonly LinkLabel _cancel = new() { Text = "Cancel", AutoSize = true, Visible = false, UseMnemonic = false, LinkBehavior = LinkBehavior.HoverUnderline };

    /// The user asked to open or close the panes (click, Space or Enter).
    public event Action? Toggled;
    /// Cancel was clicked (Activity mode, while a job that can be cancelled runs).
    public event Action? CancelClicked;

    public TerminalBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Height = 28;
        Dock = DockStyle.Top;
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
        _cancel.LinkClicked += (_, _) => CancelClicked?.Invoke();
        _cancel.Cursor = Cursors.Hand;
        Controls.Add(_meter);
        Controls.Add(_cancel);
        Describe();
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Open { get => _open; set { if (_open == value) return; _open = value; Describe(); Invalidate(); } }

    /// The prototype's Activity bar (true) or today's Terminal strip.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ActivityMode { get => _activity; set { if (_activity == value) return; _activity = value; if (value) _summary = []; Describe(); PerformLayout(); Invalidate(); } }

    /// The newest log line, shown while the panes are closed.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string LastLine { get => _last; set { _last = value; if (!_open || _activity) Invalidate(); } }

    /// The load-order summary, one part per count; parts marked Warn are drawn in the warning colour. A no-op in
    /// Activity mode (the load order is on the Mods page there).
    public void SetSummary(params (string Text, bool Warn)[] parts)
    {
        if (_activity) return;
        _summary = parts; Describe(); Invalidate();
    }

    /// The problems not seen yet ("⚠ 2", "✕ 1"); empty when there are none.
    public void SetBadges(IReadOnlyList<string> badges)
    {
        if (_badges.SequenceEqual(badges)) return;
        _badges = [.. badges];
        Describe(); PerformLayout(); Invalidate();
    }

    /// The running job: its words, its share (null: no share to report), and whether Cancel shows. Null text: none.
    public void SetJob(string? text, double? fraction, bool cancellable)
    {
        bool was = _job != null, changed = text != _job;
        _job = text;
        bool running = text != null;
        if (running && !was) { _meter.State = MagicMeter.MeterState.Running; _meter.Snap(fraction); }
        else if (running) _meter.Value = fraction;
        bool cancel = running && cancellable, relayout = _meter.Visible != running || _cancel.Visible != cancel;
        if (_meter.Visible != running) _meter.Visible = running;
        if (_cancel.Visible != cancel) _cancel.Visible = cancel;
        _meter.AccessibleName = text;
        if (relayout) PerformLayout();
        if (changed || relayout) Invalidate();   // called every 100 ms while a job runs: only what changed
    }

    /// For tests: whether Cancel is offered, and where the meter is.
    public bool CancelVisible => _cancel.Visible;
    public Rectangle MeterBounds => _meter.Bounds;

    void Describe()
    {
        if (_activity)
        {
            AccessibleName = (_open ? "Hide Activity" : "Show Activity") + (_badges.Count > 0 ? " (" + string.Join(", ", _badges) + ")" : "");
            AccessibleDescription = null;
        }
        else
        {
            AccessibleName = _open ? "Hide the Terminal and Load-order status" : "Show the Terminal and Load-order status";
            AccessibleDescription = string.Join(", ", _summary.Select(p => p.Text));
        }
    }

    protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); Toggled?.Invoke(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Space or Keys.Enter) { e.Handled = true; Toggled?.Invoke(); } }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); PerformLayout(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); }

    const TextFormatFlags Mid = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
    Font BodyFont => _activity ? Font : Theme.Shared(Theme.FontKind.Ui, 9f);
    Font TitleFontNow => _activity ? Theme.Shared(Theme.FontKind.Title, Math.Max(7f, Font.SizeInPoints)) : Theme.Shared(Theme.FontKind.Title, 10.5f);

    /// Where the badges start (Activity mode): left of the meter and Cancel.
    int _badgesRight;

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (!_activity) return;
        int l = Metrics.L(this), s = Metrics.S(this);
        int h = (int)Math.Round(1.7 * l);
        if (Height != h) Height = h;
        int right = Width - 2 * s;
        if (_cancel.Visible)
        {
            var cs = _cancel.GetPreferredSize(Size.Empty);
            _cancel.Bounds = new Rectangle(right - cs.Width, (Height - cs.Height) / 2, cs.Width, cs.Height);
            right = _cancel.Left - s;
        }
        if (_meter.Visible)
        {
            int mw = Math.Clamp(Width / 6, 4 * l, 10 * l), mh = Math.Max(Metrics.Px(this, 10), (int)Math.Round(0.6 * l));
            _meter.Bounds = new Rectangle(right - mw, (Height - mh) / 2, mw, mh);
            right = _meter.Left - 2 * s;
        }
        _badgesRight = right;
        _cancel.LinkColor = _cancel.ActiveLinkColor = Theme.Gold;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_hover ? Theme.Surface : Theme.Back);
        using (var line = new Pen(Theme.Border, Metrics.Px(this, 1))) g.DrawLine(line, 0, 0, Width, 0);
        int l = _activity ? Metrics.L(this) : 17, s = _activity ? Metrics.S(this) : 8;

        // chevron: points right when closed, down when open (in Activity mode: up when closed, the panel opens upwards)
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float cx = _activity ? 2 * s + l / 4f : 19, cy = Height / 2f + .5f, k = _activity ? l / 3.4f : 5;
        using (var gold = new SolidBrush(Theme.Gold))
            g.FillPolygon(gold, _open ? new PointF[] { new(cx - k, cy - k * .6f), new(cx + k, cy - k * .6f), new(cx, cy + k * .8f) }
                                      : _activity ? new PointF[] { new(cx - k, cy + k * .6f), new(cx + k, cy + k * .6f), new(cx, cy - k * .8f) }
                                      : new PointF[] { new(cx - k * .6f, cy - k), new(cx + k * .8f, cy), new(cx - k * .6f, cy + k) });
        g.SmoothingMode = SmoothingMode.None;
        var title = TitleFontNow;
        var body = BodyFont;
        string name = _activity ? "Activity" : "Terminal";
        int x = _activity ? 3 * s + l : 32;
        int tw = TextRenderer.MeasureText(g, name, title, Size.Empty, Mid).Width;
        TextRenderer.DrawText(g, name, title, new Rectangle(x, 0, tw, Height), Theme.Gold, Mid);
        if (Focused)
        {
            using var p = new Pen(Color.FromArgb(160, Theme.Gold), Metrics.Px(this, 1)) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(p, s, s / 2, x + tw - s / 2, Height - s);
        }
        x += tw + 2 * s;

        if (_activity)
        {
            // badges, then the job's words (or the latest line) in what is left
            int right = _badgesRight > 0 ? _badgesRight : Width - 2 * s;
            for (int i = _badges.Count - 1; i >= 0; i--)
            {
                int w = TextRenderer.MeasureText(g, _badges[i], body, Size.Empty, Mid).Width;
                var tone = _badges[i].StartsWith('✕') ? Tone.Bad : Tone.Warn;
                TextRenderer.DrawText(g, _badges[i], body, new Rectangle(right - w, 0, w, Height), Theme.ToneColor(tone), Mid);
                right -= w + s;
            }
            string words = _job ?? _last;
            if (right - x > 3 * l)
                TextRenderer.DrawText(g, words, body, new Rectangle(x, 0, right - s - x, Height), _job != null ? Theme.Text : Theme.Muted, Mid | TextFormatFlags.EndEllipsis);
            return;
        }

        // the summary is laid out from the right edge; the log line gets what is left
        int r = Width - 14;
        for (int i = _summary.Length - 1; i >= 0; i--)
        {
            int w = TextRenderer.MeasureText(g, _summary[i].Text, body, Size.Empty, Mid).Width;
            TextRenderer.DrawText(g, _summary[i].Text, body, new Rectangle(r - w, 0, w, Height), _summary[i].Warn ? Theme.Warn : Theme.Muted, Mid);
            r -= w;
            if (i > 0) { TextRenderer.DrawText(g, "·", body, new Rectangle(r - 14, 0, 14, Height), Theme.Muted, Mid | TextFormatFlags.HorizontalCenter); r -= 14; }
        }
        if (!_open && r - 24 - x > 60)
            TextRenderer.DrawText(g, _last, body, new Rectangle(x, 0, r - 24 - x, Height), Theme.Muted, Mid | TextFormatFlags.EndEllipsis);
    }
}

/// The Activity log (UI-PROTOTYPE-SPEC.md section 2): every line with its tone, the last 5,000 kept, and the problems
/// (Warn and Bad) not seen yet counted for the bar's badges. Pure: the view (<see cref="ActivityView"/>) shows it.
public sealed class ActivityLog
{
    public const int Cap = 5000;

    /// One line. <paramref name="Key"/>: the job it belongs to ("install", "swap"), so Details can find it.
    public sealed record Line(DateTime Time, string Text, Tone Tone, string? Key);

    readonly List<Line> _lines = [];
    readonly int _cap;
    int _warn, _bad;

    /// <param name="cap">how many lines are kept (5,000; tests use fewer)</param>
    public ActivityLog(int cap = Cap) { _cap = cap; }

    public IReadOnlyList<Line> Lines => _lines;
    public IEnumerable<Line> Problems => _lines.Where(l => l.Tone is Tone.Warn or Tone.Bad);

    /// A line was added (after the oldest went, when there were too many).
    public event Action<Line>? Added;
    /// The oldest line went.
    public event Action<Line>? Dropped;

    public Line Add(string text, Tone? tone = null, string? key = null)
    {
        var line = new Line(DateTime.Now, text, tone ?? ToneOf(text), key);
        _lines.Add(line);
        if (line.Tone == Tone.Warn) _warn++;
        else if (line.Tone == Tone.Bad) _bad++;
        if (_lines.Count > _cap) { var first = _lines[0]; _lines.RemoveAt(0); Dropped?.Invoke(first); }
        Added?.Invoke(line);
        return line;
    }

    /// "⚠ n" and "✕ n" for the problems added since <see cref="MarkSeen"/>.
    public IReadOnlyList<string> Badges => [.. new[] { _warn > 0 ? $"⚠ {_warn}" : null, _bad > 0 ? $"✕ {_bad}" : null }.OfType<string>()];

    /// The user has seen the log (the panel was open).
    public void MarkSeen() { _warn = _bad = 0; }

    /// The newest line of a job, or -1.
    public int LastIndexOf(string key) => _lines.FindLastIndex(l => l.Key == key);

    static readonly Regex Failed = new(@"\bfailed\b|^(couldn't|could not|can't|error\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Warned = new(@"^(warning\b|problem:)|didn't work|\bproblems? to look at\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Done = new(@"\bdone\.?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// The tone a plain log line reads as: failures Bad, warnings and problems Warn, finished jobs Good.
    public static Tone ToneOf(string text)
    {
        string t = text.Trim();
        if (t.StartsWith('✕') || Failed.IsMatch(t)) return Tone.Bad;
        if (t.StartsWith('⚠') || Warned.IsMatch(t)) return Tone.Warn;
        if (t.StartsWith('✓') || Done.IsMatch(t)) return Tone.Good;
        return Tone.Info;
    }
}

/// Whether the Activity panel is open: closed by default on every tab and never opened by itself (a failed job
/// raises a toast instead). The user's own click opens it, and so does Details on a card or a toast; a panel the
/// user opened closes on a tab switch.
public sealed class ActivityState
{
    public bool Open { get; private set; }

    public void UserToggle() => Open = !Open;
    public void Request() => Open = true;
    public void TabChanged() => Open = false;
    /// Follows a toggle made elsewhere (MainForm's own strip handler).
    internal void Sync(bool open) => Open = open;
    /// A job started: the panel stays as it is (the bar shows the job).
    public void JobStarted() { }
    /// A problem was logged: the panel stays as it is (the bar's badge counts it).
    public void Problem() { }

    /// The open body's height: 9 lines, but no more than 40% of the window (and at least 3 lines).
    public static int BodyHeight(int lineHeight, int clientHeight) => Math.Max(3 * lineHeight, Math.Min(9 * lineHeight, (int)(clientHeight * 0.4)));

    /// The open body's height once the user has dragged the splitter (<paramref name="userHeight"/>): theirs is kept,
    /// within 3 lines and 60% of the window. Null: not dragged, the 9-line rule.
    public static int BodyHeight(int lineHeight, int clientHeight, int? userHeight)
    {
        if (userHeight is not { } u) return BodyHeight(lineHeight, clientHeight);
        int min = 3 * lineHeight;
        return Math.Clamp(u, min, Math.Max(min, (int)(clientHeight * 0.6)));
    }
}

/// The open Activity panel's log: a coloured RichTextBox ("All" or "Problems" only), with a column at the right for
/// Activity › Recent and the job meters under the log. Lines are drawn once the box has a handle (the window's
/// constructor runs before that; nothing here forces a handle early).
public sealed class ActivityView : Panel
{
    readonly ActivityLog _log;
    readonly RichTextBox _box = new() { ReadOnly = true, BorderStyle = BorderStyle.None, DetectUrls = false, WordWrap = true, Dock = DockStyle.Fill, ScrollBars = RichTextBoxScrollBars.Vertical, HideSelection = false };
    readonly FlowLayoutPanel _filter = new() { Dock = DockStyle.Top, AutoSize = false, WrapContents = false, FlowDirection = FlowDirection.LeftToRight };
    readonly LinkLabel _all = new() { Text = "All", AutoSize = true, UseMnemonic = false, LinkBehavior = LinkBehavior.HoverUnderline };
    readonly LinkLabel _problems = new() { Text = "Problems", AutoSize = true, UseMnemonic = false, LinkBehavior = LinkBehavior.HoverUnderline };
    readonly Panel _logColumn = new() { Dock = DockStyle.Fill };
    readonly List<ActivityLog.Line> _shown = [];   // what the box shows, in order
    // where each of those lines starts in the box's text. Lines wrap (WordWrap), so the box's own line numbers
    // count rows on the screen, not log lines: these offsets are what Details and the cap go by.
    readonly List<int> _starts = [];
    bool _problemsOnly;

    /// The right-hand column (Activity › Recent goes in it; 22L wide).
    public Panel Side { get; } = new() { Dock = DockStyle.Right };

    public ActivityView(ActivityLog log)
    {
        _log = log;
        _all.LinkClicked += (_, _) => ProblemsOnly = false;
        _problems.LinkClicked += (_, _) => ProblemsOnly = true;
        _filter.Controls.AddRange([_all, _problems]);
        _logColumn.Controls.Add(_box);
        _logColumn.Controls.Add(_filter);
        Controls.Add(_logColumn);
        Controls.Add(Side);
        _log.Added += OnAdded;
        _log.Dropped += OnDropped;
        _box.HandleCreated += (_, _) => Rebuild();
        Theme.Changed += OnTheme;
        Recolour();
    }

    /// Each line keeps the colour it was drawn in: a theme change draws them again. Theme.Changed is one static event:
    /// a change made on another thread (another window) is done on this view's own thread, never from there.
    void OnTheme()
    {
        if (IsDisposed || Disposing) return;
        if (_box.IsHandleCreated && _box.InvokeRequired)
        {
            try { _box.BeginInvoke(() => { if (!IsDisposed && !Disposing) { Recolour(); Rebuild(); } }); }
            catch (InvalidOperationException) { }   // its window is going
            return;
        }
        Recolour();
        Rebuild();
    }

    /// Puts the job meters under the log.
    public void AddUnderLog(Control c) { c.Dock = DockStyle.Bottom; _logColumn.Controls.Add(c); }

    public bool ProblemsOnly
    {
        get => _problemsOnly;
        set { if (_problemsOnly == value) return; _problemsOnly = value; Recolour(); Rebuild(); }
    }

    /// The text shown (tests).
    public string LogText => _box.Text;

    /// The rows the box shows, wrapped lines counted (tests).
    public int DisplayLineCount => _box.TextLength == 0 ? 0 : _box.GetLineFromCharIndex(_box.TextLength) + 1;

    /// The logical line the caret is on (tests).
    public string CaretLineText
    {
        get
        {
            string t = _box.Text;
            int at = Math.Min(_box.SelectionStart, t.Length);
            int start = at == 0 ? 0 : t.LastIndexOf('\n', at - 1) + 1;
            int end = t.IndexOf('\n', at);
            return t[start..(end < 0 ? t.Length : end)];
        }
    }

    /// The colour line <paramref name="i"/> is drawn in (tests).
    public Color ColourOfLine(int i)
    {
        if (i < 0 || i >= _starts.Count) return Color.Empty;
        int start = _starts[i];
        _box.Select(start, 1);
        return _box.SelectionColor;
    }

    /// Shows everything and scrolls to the newest line of job <paramref name="key"/> (Details).
    public void ShowKey(string? key)
    {
        _problemsOnly = false;
        Recolour();
        Rebuild();
        if (key == null || !_box.IsHandleCreated) return;
        int i = _shown.FindLastIndex(l => l.Key == key);
        if (i < 0 || i >= _starts.Count) return;
        _box.Select(_starts[i], 0);
        _box.ScrollToCaret();
    }

    bool Shows(ActivityLog.Line l) => !_problemsOnly || l.Tone is Tone.Warn or Tone.Bad;

    void OnAdded(ActivityLog.Line l)
    {
        if (IsDisposed || !Shows(l)) return;
        if (_box.InvokeRequired) { _box.BeginInvoke(() => OnAdded(l)); return; }
        _shown.Add(l);
        if (_box.IsHandleCreated) Append(l);
    }

    void OnDropped(ActivityLog.Line l)
    {
        if (IsDisposed || _shown.Count == 0 || _shown[0] != l) return;
        if (_box.InvokeRequired) { _box.BeginInvoke(() => OnDropped(l)); return; }
        _shown.RemoveAt(0);
        if (!_box.IsHandleCreated || _starts.Count == 0) return;
        if (_starts.Count == 1) { _box.Clear(); _starts.Clear(); return; }
        // the whole first log line goes, however many rows it wraps to, with the line break after it
        int end = _starts[1];
        _box.ReadOnly = false;
        _box.Select(0, end);
        _box.SelectedText = "";
        _box.ReadOnly = true;
        _starts.RemoveAt(0);
        for (int i = 0; i < _starts.Count; i++) _starts[i] -= end;
        _box.Select(_box.TextLength, 0);
    }

    void Append(ActivityLog.Line l)
    {
        int length = _box.TextLength;
        _box.Select(length, 0);
        _box.SelectionColor = l.Tone == Tone.Info ? Theme.Text : Theme.ToneColor(l.Tone);
        _starts.Add(length > 0 ? length + 1 : 0);
        _box.AppendText((length > 0 ? "\n" : "") + $"[{l.Time:HH:mm:ss}] {l.Text.ReplaceLineEndings(" ")}");
    }

    void Rebuild()
    {
        if (IsDisposed) return;
        _shown.Clear();
        _shown.AddRange(_log.Lines.Where(Shows));
        if (!_box.IsHandleCreated) return;
        _box.SuspendLayout();
        _box.Clear();
        _starts.Clear();
        foreach (var l in _shown) Append(l);
        _box.Select(_box.TextLength, 0);
        _box.ScrollToCaret();
        _box.ResumeLayout();
    }

    void Recolour()
    {
        if (IsDisposed) return;
        _box.BackColor = Theme.Surface;
        _box.ForeColor = Theme.Text;
        foreach (var (link, on) in new[] { (_all, !_problemsOnly), (_problems, _problemsOnly) })
        {
            link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = on ? Theme.Text : Theme.Gold;
            link.Font = Theme.Shared(Theme.FontKind.Ui, Math.Max(7f, Font.SizeInPoints - 0.5f), on ? FontStyle.Bold : FontStyle.Regular);
            link.AccessibleName = (on ? "Showing " : "Show ") + link.Text;
        }
    }

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Recolour(); PerformLayout(); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        int l = Metrics.L(this), s = Metrics.S(this);
        if (Side.Width != 22 * l) Side.Width = 22 * l;
        int fh = (int)Math.Round(1.4 * l);
        if (_filter.Height != fh) _filter.Height = fh;
        foreach (Control c in _filter.Controls) c.Margin = new Padding(0, s / 2, 2 * s, 0);
        Side.Padding = new Padding(2 * s, 0, 0, 0);
        _logColumn.Padding = new Padding(s, 0, 0, 0);
        base.OnLayout(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _log.Added -= OnAdded; _log.Dropped -= OnDropped; Theme.Changed -= OnTheme; }
        base.Dispose(disposing);
    }
}

/// Activity › Recent: every toast and result card of the session, newest first, each with its links (Undo, View,
/// Details…). An action runs at most once, here or on its toast (ToastQueue.Run).
public sealed class RecentList : Panel
{
    readonly ToastHost _host;
    readonly FlowLayoutPanel _rows = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    readonly Label _heading = new() { Text = "Recent", Dock = DockStyle.Top, AutoSize = false, UseMnemonic = false, Tag = "gold" };
    readonly Label _empty = new() { Text = "Nothing yet: notes and finished jobs are kept here for this session.", AutoSize = true, UseMnemonic = false, Tag = "muted" };

    public RecentList(ToastHost host)
    {
        _host = host;
        Controls.Add(_rows);
        Controls.Add(_heading);
        _host.Queue.Changed += Rebuild;
        Theme.Changed += Recolour;
        Rebuild();
    }

    static string Mark(Tone t) => t switch { Tone.Good => "✓ ", Tone.Warn => "⚠ ", Tone.Bad => "✕ ", _ => "" };
    static string? ToneTag(Tone t) => t switch { Tone.Good => "good", Tone.Warn => "warn", Tone.Bad => "bad", _ => null };

    /// The rows' texts (tests).
    public IReadOnlyList<string> RowTexts => [.. _rows.Controls.OfType<LinkLabel>().Select(r => r.Text)];
    /// The rows' links: text and whether it can still be clicked (tests).
    public IReadOnlyList<(string Text, bool Enabled)> RowLinks => [.. _rows.Controls.OfType<LinkLabel>().SelectMany(r => r.Links.Cast<LinkLabel.Link>().Select(l => (r.Text.Substring(l.Start, l.Length), l.Enabled)))];

    void Rebuild()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(Rebuild); return; }
        _rows.SuspendLayout();
        foreach (Control c in _rows.Controls.Cast<Control>().ToList()) { _rows.Controls.Remove(c); if (c != _empty) c.Dispose(); }
        var items = _host.Queue.Recent;
        if (items.Count == 0) _rows.Controls.Add(_empty);
        foreach (var item in items.Take(60))
        {
            string head = $"{item.When:HH:mm}  {Mark(item.Tone)}{item.Text}";
            // the tone as a Style tag, so Theme.Apply keeps the colour on a theme change
            var row = new LinkLabel { AutoSize = true, UseMnemonic = false, LinkBehavior = LinkBehavior.HoverUnderline, Tag = ToneTag(item.Tone) };
            var text = head;
            var spans = new List<(int Start, int Length, ToastAction Action)>();
            foreach (var a in item.Actions) { text += "   "; spans.Add((text.Length, a.Text.Length, a)); text += a.Text; }
            row.Text = text;
            row.Links.Clear();
            foreach (var (start, length, action) in spans)
            {
                var link = row.Links.Add(start, length, action);
                link.Enabled = !item.Used(action);
            }
            row.LinkClicked += (_, e) => { if (e.Link?.LinkData is ToastAction a) _host.Queue.Run(item, a, _host.Now); };
            _rows.Controls.Add(row);
        }
        Recolour();
        _rows.ResumeLayout();
        PerformLayout();
    }

    void Recolour()
    {
        _heading.ForeColor = Theme.Gold;
        _empty.ForeColor = Theme.Muted;
        foreach (var row in _rows.Controls.OfType<LinkLabel>())
        {
            row.ForeColor = row.Tag switch { "good" => Theme.Good, "warn" => Theme.Warn, "bad" => Theme.Bad, _ => Theme.Text };
            row.LinkColor = row.ActiveLinkColor = row.VisitedLinkColor = Theme.Gold;
            row.DisabledLinkColor = Theme.Muted;
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        int l = Metrics.L(this), s = Metrics.S(this);
        _heading.Font = Theme.Shared(Theme.FontKind.Title, Math.Max(7f, Font.SizeInPoints));
        if (_heading.Height != (int)Math.Round(1.4 * l)) _heading.Height = (int)Math.Round(1.4 * l);
        base.OnLayout(e);   // docks the rows' list first: their width comes from it
        int w = Math.Max(4 * l, _rows.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - s);
        foreach (Control c in _rows.Controls) { if (c.MaximumSize.Width != w) c.MaximumSize = new Size(w, 0); c.Margin = new Padding(0, 0, 0, s / 2); }
    }

    protected override void Dispose(bool disposing) { if (disposing) { _host.Queue.Changed -= Rebuild; Theme.Changed -= Recolour; } base.Dispose(disposing); }
}

/// The Load-order status list: the summary, the clashes, and the warnings grouped so one mod's 45 stray files are
/// one line. A group opens (click, Enter or the arrow keys) to list its files; Ctrl+C copies the selected line with
/// everything under it, the right-click menu copies the lot.
public sealed class LoadOrderList : ListBox
{
    public sealed class Entry(string text, IReadOnlyList<string>? children = null)
    {
        public string Text { get; } = text;
        public IReadOnlyList<string>? Children { get; } = children;
    }

    sealed record Line(string Text, Entry? Group, bool Child);

    List<Entry> _entries = [];
    readonly HashSet<string> _openGroups = new(StringComparer.Ordinal);   // by text, so groups stay open across refreshes

    public LoadOrderList()
    {
        DrawMode = DrawMode.OwnerDrawVariable;
        IntegralHeight = false;
        BorderStyle = BorderStyle.None;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Copy line", null, (_, _) => CopySelected());
        menu.Items.Add("Copy everything", null, (_, _) => Copy(_entries));
        ContextMenuStrip = menu;
    }

    public void SetEntries(List<Entry> entries)
    {
        _entries = entries;
        Rebuild();
    }

    static IEnumerable<string> Flat(Entry e) => (e.Children ?? []).Select(c => "    " + c).Prepend(e.Text);

    void Rebuild()
    {
        int top = TopIndex, sel = SelectedIndex;
        BeginUpdate();
        Items.Clear();
        foreach (var e in _entries)
        {
            Items.Add(new Line(e.Text, e.Children != null ? e : null, false));
            if (e.Children != null && _openGroups.Contains(e.Text)) foreach (var c in e.Children) Items.Add(new Line(c, null, true));
        }
        EndUpdate();
        if (sel >= 0 && sel < Items.Count) SelectedIndex = sel;
        if (top >= 0 && top < Items.Count) TopIndex = top;
    }

    void Toggle(int index, bool? open = null)
    {
        if (index < 0 || index >= Items.Count || Items[index] is not Line { Group: { } g }) return;
        bool on = open ?? !_openGroups.Contains(g.Text);
        if (on == _openGroups.Contains(g.Text)) return;
        if (on) _openGroups.Add(g.Text); else _openGroups.Remove(g.Text);
        Rebuild();
        SelectedIndex = index;
    }

    void CopySelected()
    {
        if (SelectedItem is not Line l) return;
        try { Clipboard.SetText(l.Group != null ? string.Join(Environment.NewLine, Flat(l.Group)) : l.Text); } catch (System.Runtime.InteropServices.ExternalException) { }
    }

    static void Copy(List<Entry> entries)
    {
        if (entries.Count == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, entries.SelectMany(Flat))); } catch (System.Runtime.InteropServices.ExternalException) { }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        int i = IndexFromPoint(e.Location);
        if (e.Button == MouseButtons.Left) Toggle(i);
        else if (e.Button == MouseButtons.Right && i >= 0) SelectedIndex = i;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Enter or Keys.Space) { Toggle(SelectedIndex); e.Handled = true; }
        else if (e.KeyCode == Keys.Right) { Toggle(SelectedIndex, true); e.Handled = true; }
        else if (e.KeyCode == Keys.Left) { Toggle(SelectedIndex, false); e.Handled = true; }
        else if (e.KeyData == (Keys.Control | Keys.C)) { CopySelected(); e.Handled = true; }
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Enter || base.IsInputKey(k);

    // lines wrap, so their heights depend on the width
    protected override void OnResize(EventArgs e) { base.OnResize(e); if (IsHandleCreated && Items.Count > 0) Rebuild(); }

    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
    static int Inset(Line l) => l.Child ? 34 : 20;

    protected override void OnMeasureItem(MeasureItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count || Items[e.Index] is not Line l) return;
        int w = Math.Max(60, ClientSize.Width - Inset(l) - 6);
        e.ItemHeight = Math.Min(255, TextRenderer.MeasureText(e.Graphics, l.Text, Font, new Size(w, 0), Wrap).Height + 4);   // 255: the list box's limit
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count || Items[e.Index] is not Line l) return;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var b = new SolidBrush(sel ? Theme.SurfaceAlt : Theme.Surface)) e.Graphics.FillRectangle(b, e.Bounds);
        if (l.Group != null)
        {
            bool open = _openGroups.Contains(l.Group.Text);
            float cx = e.Bounds.X + 10, cy = e.Bounds.Y + 2 + Font.Height / 2f;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var m = new SolidBrush(Theme.Warn);
            e.Graphics.FillPolygon(m, open ? new PointF[] { new(cx - 4, cy - 2), new(cx + 4, cy - 2), new(cx, cy + 4) }
                                           : new PointF[] { new(cx - 2, cy - 4), new(cx + 4, cy), new(cx - 2, cy + 4) });
        }
        var r = new Rectangle(e.Bounds.X + Inset(l), e.Bounds.Y + 2, e.Bounds.Width - Inset(l) - 6, e.Bounds.Height - 2);
        TextRenderer.DrawText(e.Graphics, l.Text, Font, r, l.Child ? Theme.Muted : Theme.Text, Wrap);
        if (sel && Focused) ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds, Theme.Text, Theme.SurfaceAlt);
    }

    static readonly Regex NotGameFile = new(@"^(?<mod>.+?): (?<path>romfs/\S+) is not a game file, so the game will probably never load it\.(?: Did you mean (?<hint>\S+)\?)?$", RegexOptions.Compiled);

    /// Groups the install plan's warnings: a mod's files that aren't game files become one line per folder with the
    /// files listed under it (and the "did you mean" path kept beside each); every other warning stays as it is.
    public static List<Entry> GroupWarnings(IEnumerable<string> warnings)
    {
        var result = new List<Entry>();
        var groups = new Dictionary<(string Mod, string Folder), (int At, List<string> Files, List<string> Original)>();
        foreach (var w in warnings)
        {
            var m = NotGameFile.Match(w);
            if (!m.Success) { result.Add(new Entry("Warning: " + w)); continue; }
            string path = m.Groups["path"].Value;
            int slash = path.LastIndexOf('/');
            var key = (m.Groups["mod"].Value, path[..slash]);
            if (!groups.TryGetValue(key, out var g)) { groups[key] = g = (result.Count, [], []); result.Add(new Entry("")); }
            g.Files.Add(path[(slash + 1)..] + (m.Groups["hint"].Success ? $"   (did you mean {m.Groups["hint"].Value}?)" : ""));
            g.Original.Add(w);
        }
        foreach (var ((mod, folder), g) in groups)
            result[g.At] = g.Files.Count == 1
                ? new Entry("Warning: " + g.Original[0])
                : new Entry($"{mod}: {g.Files.Count} files under {folder} aren't game files, so the game will probably never load them.", g.Files);
        return result;
    }
}
