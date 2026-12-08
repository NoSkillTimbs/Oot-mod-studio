using System.Diagnostics;
using OotModStudio.Gui.Shell2;
using OotModStudio.Tools;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// What the required-tools window says for the tools' states (kept apart from the window so it can be tested).
internal static class RequiredToolsText
{
    public const string Title = "Two free tools are needed";
    public const string Intro = "OoT Mod Studio works with two free tools made by other people, which it doesn't include. " +
                                "It reads and writes the game's models and textures with Switch Toolbox, and works out the game's size table with the RESTBL Calculator. " +
                                "Download them here (about 160 MB), or choose your own copies if you have them.";

    /// The primary button: what pressing it does.
    public static string Primary(ToolState tb, ToolState rc, bool failed) =>
        tb.Ready && rc.Ready ? "Continue" : failed ? "Retry" : !tb.Ready && !rc.Ready ? "Download both" : tb.WrongBuild || rc.WrongBuild ? "Download the right build" : "Download it";

    /// The line under a tool's name.
    public static (string Text, string Tone) Line(ToolState s) =>
        s.Ready ? ("Ready: " + s.Path, "good") : s.WrongBuild ? (s.Problem!, "bad") : (s.Path != null ? s.Problem! : "Not on this PC yet.", "muted");

    public static string Credit(RequiredTool t) => t == RequiredTool.Toolbox
        ? $"Free, {RequiredTools.ToolboxCredit}.  {PageLink}"
        : $"Free, {RequiredTools.CalculatorCredit}.  {PageLink}";

    /// The link text at the end of <see cref="Credit"/>; it opens the tool's GitHub page.
    public const string PageLink = "Its page";

    public static string Progress(RequiredTool t, long got, long total) =>
        $"Downloading {RequiredTools.NameOf(t)}: {got / (1 << 20)} of {Math.Max(1, total / (1 << 20))} MB";
}

/// The window shown before the main window when a required tool is missing or unusable: download both, choose a copy
/// of each, or close. When both are ready it closes itself and the app goes on (no restart).
internal sealed class RequiredToolsWindow : FooterDialog
{
    readonly StudioConfig _cfg;
    readonly ToolRow _toolbox, _calculator;
    readonly Label _intro = new() { Text = RequiredToolsText.Intro, UseMnemonic = false };
    readonly Label _status = new() { Text = "", UseMnemonic = false, Tag = "muted" };
    readonly Button _primary, _close;
    ToolState _tb, _rc;
    bool _failed, _busy;
    CancellationTokenSource? _cancel;

    /// Downloads (tests give their own).
    internal Func<StudioConfig, IProgress<string>, IProgress<(RequiredTool, long, long)>, CancellationToken, Task<(ToolState, ToolState)>> Install { get; set; } =
        (cfg, say, bytes, ct) => RequiredTools.Install(cfg, say, bytes, ct);

    internal RequiredToolsWindow(StudioConfig cfg, ToolState toolbox, ToolState calculator)
    {
        _cfg = cfg; _tb = toolbox; _rc = calculator;
        Text = "OoT Mod Studio: " + RequiredToolsText.Title;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        WidestInL = 44;
        _toolbox = new ToolRow(RequiredTool.Toolbox, () => Choose(RequiredTool.Toolbox));
        _calculator = new ToolRow(RequiredTool.Calculator, () => Choose(RequiredTool.Calculator));
        var heading = new Label { Text = RequiredToolsText.Title, UseMnemonic = false, Tag = "gold", Font = Theme.TitleFont(13f) };
        Stack(44, (heading, 0), (_intro, 0), (_toolbox, 5), (_calculator, 5), (_status, 0));
        _primary = AddButton("", () => _ = Primary(), primary: true);
        _close = AddButton("Close", () => { _cancel?.Cancel(); DialogResult = DialogResult.Cancel; Close(); });
        CancelButton = _close;
        ShowStates(_tb, _rc);
    }

    /// Shows the tools' states (and closes with OK when both are ready and nothing is running).
    internal void ShowStates(ToolState tb, ToolState rc)
    {
        _tb = tb; _rc = rc;
        _toolbox.Show(tb); _calculator.Show(rc);
        _primary.Text = RequiredToolsText.Primary(tb, rc, _failed);
        _primary.Enabled = !_busy;
        _toolbox.Chooser.Enabled = _calculator.Chooser.Enabled = !_busy;
        if (IsHandleCreated) { Theme.Apply(this); FitTo(Screen.FromControl(this).WorkingArea); }
    }

    /// One line below the tools: progress, or what went wrong (<paramref name="bad"/>).
    internal void Say(string text, bool bad = false)
    {
        _status.Text = text;
        _status.Tag = bad ? "bad" : "muted";
        if (IsHandleCreated) { Theme.Apply(_status); FitTo(Screen.FromControl(this).WorkingArea); }
    }

    internal void ShowProgress(RequiredTool t, long got, long total)
    {
        (t == RequiredTool.Toolbox ? _toolbox : _calculator).Bar.Value = total <= 0 ? 0 : Math.Clamp((double)got / total, 0, 1);
        Say(RequiredToolsText.Progress(t, got, total));
    }

    /// Marks the window as downloading (buttons off, bars shown) or not.
    internal void Busy(bool busy)
    {
        _busy = busy;
        _toolbox.Bar.Visible = busy && !_tb.Ready;
        _calculator.Bar.Visible = busy && !_rc.Ready;
        ShowStates(_tb, _rc);
    }

    internal void Failed(string line) { _failed = true; Say(line, bad: true); ShowStates(_tb, _rc); }

    async Task Primary()
    {
        if (_tb.Ready && _rc.Ready) { DialogResult = DialogResult.OK; Close(); return; }
        _cancel = new CancellationTokenSource();
        _failed = false;
        Busy(true);
        Say("Starting the download…");
        try
        {
            var say = new Progress<string>(l => { if (!l.StartsWith("  downloaded", StringComparison.Ordinal)) Say(l.Trim()); });
            var bytes = new Progress<(RequiredTool Tool, long Got, long Total)>(p => ShowProgress(p.Tool, p.Got, p.Total));
            var (tb, rc) = await Install(_cfg, say, bytes, _cancel.Token);
            Busy(false);
            ShowStates(tb, rc);
            if (tb.Ready && rc.Ready) { DialogResult = DialogResult.OK; Close(); return; }
            Failed(new[] { tb, rc }.First(s => !s.Ready).Problem!);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (IsDisposed) return;
            Busy(false);
            Failed(e is IOException or InvalidDataException or UnauthorizedAccessException ? e.Message : RequiredTools.DownloadProblem(e));
        }
    }

    void Choose(RequiredTool t)
    {
        using var d = new OpenFileDialog
        {
            Title = "Choose " + RequiredTools.NameOf(t),
            Filter = t == RequiredTool.Toolbox ? "Switch Toolbox (Toolbox.exe)|Toolbox.exe" : "RESTBL Calculator (restbl.exe)|restbl.exe",
        };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (t == RequiredTool.Toolbox) _cfg.ToolboxExe = d.FileName;
        else { _cfg.RestblTool = d.FileName; _cfg.DataRoot = RequiredTools.DataFolder(Path.GetDirectoryName(d.FileName)) ?? _cfg.DataRoot; }
        var (tb, rc) = RequiredTools.Check(_cfg);
        var mine = t == RequiredTool.Toolbox ? tb : rc;
        if (mine.Ready) { _cfg.Save(); Say(""); } else Say(mine.Problem!, bad: true);
        ShowStates(tb, rc);
        if (tb.Ready && rc.Ready) { DialogResult = DialogResult.OK; Close(); }
    }

    /// Shows the window when a tool isn't ready; true when both are ready afterwards (the app goes on).
    public static bool Ask(StudioConfig cfg)
    {
        var (tb, rc) = RequiredTools.Check(cfg);
        if (tb.Ready && rc.Ready) return true;
        using var w = new RequiredToolsWindow(cfg, tb, rc);
        return w.ShowDialog() == DialogResult.OK && RequiredTools.Ready(cfg);
    }

    /// One tool: its name, its state, who made it (with a link) and Choose…; a bar while it downloads.
    internal sealed class ToolRow : Panel
    {
        readonly Label _name = new() { UseMnemonic = false, Tag = "gold", AutoSize = false };
        readonly Label _line = new() { UseMnemonic = false, AutoSize = false, AutoEllipsis = true };
        readonly LinkLabel _credit = new() { UseMnemonic = false, AutoSize = false };
        public Button Chooser { get; }
        public ProgressLine Bar { get; } = new() { Visible = false };

        public ToolRow(RequiredTool tool, Action choose)
        {
            _name.Text = RequiredTools.NameOf(tool);
            _name.Font = Theme.UiFont(10.5f, FontStyle.Bold);
            string credit = RequiredToolsText.Credit(tool), url = tool == RequiredTool.Toolbox ? RequiredTools.ToolboxPage : RequiredTools.CalculatorPage;
            _credit.Text = credit;
            _credit.LinkArea = new LinkArea(credit.LastIndexOf(RequiredToolsText.PageLink, StringComparison.Ordinal), RequiredToolsText.PageLink.Length);
            _credit.LinkClicked += (_, _) => { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { } };
            Chooser = new Button { Text = "Choose…", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, UseMnemonic = false };
            Chooser.Click += (_, _) => choose();
            Controls.AddRange([_name, _line, _credit, Chooser, Bar]);
            Layout += (_, _) => Place();
        }

        public void Show(ToolState s)
        {
            var (text, tone) = RequiredToolsText.Line(s);
            _line.Text = text;
            _line.Tag = tone;
            if (IsHandleCreated) Theme.Apply(_line);
        }

        void Place()
        {
            int l = Metrics.L(this), s = Metrics.S(this), w = ClientSize.Width;
            var cs = Chooser.GetPreferredSize(Size.Empty);
            int bh = (int)Math.Round(1.75 * l), right = w - Math.Max(5 * l, cs.Width) - s;
            Chooser.Bounds = new Rectangle(w - Math.Max(5 * l, cs.Width), 0, Math.Max(5 * l, cs.Width), bh);
            _name.Bounds = new Rectangle(0, 0, right, bh);
            _line.Bounds = new Rectangle(0, bh, w, l + 2);
            _credit.Bounds = new Rectangle(0, bh + l + 2, w, l + 2);
            Bar.Bounds = new Rectangle(0, bh + 2 * l + 4 + s / 2, w, Math.Max(4, s));
        }
    }

    /// A thin progress bar in the theme's colours (WinForms' own ignores them).
    internal sealed class ProgressLine : Control
    {
        double _value;
        public double Value { get => _value; set { _value = value; Invalidate(); } }

        public ProgressLine() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var back = new SolidBrush(Theme.SurfaceAlt)) e.Graphics.FillRectangle(back, ClientRectangle);
            using var fill = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(fill, 0, 0, (int)Math.Round(ClientSize.Width * _value), ClientSize.Height);
        }
    }
}
