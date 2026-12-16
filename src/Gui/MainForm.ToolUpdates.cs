using OotModStudio.Tools;

namespace OotModStudio.Gui;

// Settings > Tool updates (Switch game): checks GitHub for newer Switch Toolbox and RESTBL Calculator builds and data,
// and updates them in place (old copies kept beside them). Both are required downloads the studio loads at run time; a
// new build is used from the next start. Hook: BuildSettingsTab adds BuildToolUpdatesCard().
public sealed partial class MainForm
{
    readonly TextBox _toolStatus = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = 170, Width = 860, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 8.5f) };
    readonly List<Button> _toolButtons = [];
    List<ToolStatus> _toolScan = [];

    UpstreamTools Upstream() => new(_cfg.ToolboxExe, _cfg.DataRoot);

    Control BuildToolUpdatesCard()
    {
        var card = Card("Tool updates", "Switch Toolbox and the RESTBL Calculator, checked against their GitHub sources.");
        Button B(string text, Func<Task> run)
        {
            var b = Btn(text, async (_, _) => await RunToolJob(run));
            _toolButtons.Add(b);
            return b;
        }
        _toolStatus.Text = "Not checked yet. \"Check GitHub\" compares the copies here with the latest builds and data.";
        // with no copy set, these install one (into a folder of the studio's own) instead of failing with "isn't set":
        // Check GitHub used to send people to Update, and Update sent them back to Settings
        _toolboxButton = B(ToolboxButtonText(_cfg.ToolboxExe), InstallOrUpdateToolbox);
        _restblButton = B(RestblButtonText(_cfg.DataRoot), InstallOrUpdateRestbl);
        var auto = new CheckBox { Text = "Tell me at start-up when an update is out (checks GitHub once a day)", AutoSize = true, Checked = _cfg.CheckToolUpdates };
        auto.CheckedChanged += (_, _) => { _cfg.CheckToolUpdates = auto.Checked; _cfg.Save(); };
        Stack(card.Body,
            auto,
            Row(B("Check GitHub", ScanTools),
                _toolboxButton,
                _restblButton,
                B("Update RESTBL data", () => Update("the RESTBL data", p => Upstream().UpdateRestblData(p), data: true))),
            new Panel { Height = 6 },
            _toolStatus,
            Muted("Old copies are kept beside each folder (….backup-<time>). Toolbox's settings files are kept. A new build is used the next time the studio starts.", 22));
        // the Game update card sits above this one and shows with the Switch game's cards (MainForm.GameSettings.cs)
        var both = new Panel { Dock = DockStyle.Top, AutoSize = true };
        Stack(both, Spaced(BuildGameUpdateCard(OpenGameUpdate)), card);
        return both;
    }

    Button? _toolboxButton, _restblButton;

    internal static string ToolboxButtonText(string? toolboxExe) => HaveToolbox(toolboxExe) ? "Update Switch Toolbox" : "Install Switch Toolbox";
    internal static string RestblButtonText(string? dataRoot) => HaveRestbl(dataRoot) ? "Update RESTBL Calculator" : "Install RESTBL Calculator";

    static bool HaveToolbox(string? exe) => !string.IsNullOrWhiteSpace(exe) && File.Exists(exe);
    static bool HaveRestbl(string? dataRoot) => new UpstreamTools(null, dataRoot).RestblDir is { } d && File.Exists(Path.Combine(d, "restbl.exe"));

    // Install is also offered when a path is set but its file is gone, so the question says which one wasn't found
    internal static string ToolboxInstallQuestion(string? toolboxExe, string dir) =>
        (string.IsNullOrWhiteSpace(toolboxExe) ? "Switch Toolbox isn't set up yet." : $"Switch Toolbox wasn't found at {toolboxExe}.") +
        $" Download the latest build from GitHub into {dir} and use it?\n\nAlready have it? Pick its Toolbox.exe under Game files instead.";
    internal static string RestblInstallQuestion(string? dataRoot, string dir) =>
        (string.IsNullOrWhiteSpace(dataRoot) ? "The RESTBL Calculator isn't set up yet." : $"The RESTBL Calculator (restbl.exe) wasn't found next to your Data folder {dataRoot}.") +
        $" Download the latest release from GitHub into {dir} and use its data?\n\nAlready have it? Pick its Data folder under Game files instead.";

    async Task InstallOrUpdateToolbox()
    {
        if (HaveToolbox(_cfg.ToolboxExe)) { await Update("Switch Toolbox", p => Upstream().UpdateToolbox(p), toolbox: true); return; }
        string dir = UpstreamTools.DefaultToolboxDir;
        if (MessageBox.Show(this, ToolboxInstallQuestion(_cfg.ToolboxExe, dir),
                "Install Switch Toolbox", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        var progress = new Progress<string>(ToolSay);
        await Task.Run(() => Upstream().UpdateToolbox(progress, installTo: dir));
        _cfg.ToolboxExe = Path.Combine(dir, "Toolbox.exe");
        _cfg.Save();
        ToolSay("Switch Toolbox is set to " + _cfg.ToolboxExe);
        _studio.ResetToolbox(); WatchModForToolbox(); RefreshSettings();
        _toolboxButton!.Text = ToolboxButtonText(_cfg.ToolboxExe);
    }

    async Task InstallOrUpdateRestbl()
    {
        if (HaveRestbl(_cfg.DataRoot)) { await Update("the RESTBL Calculator", p => Upstream().UpdateRestbl(p), data: true); return; }
        string dir = UpstreamTools.DefaultRestblDir;
        if (MessageBox.Show(this, RestblInstallQuestion(_cfg.DataRoot, dir),
                "Install RESTBL Calculator", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        var progress = new Progress<string>(ToolSay);
        await Task.Run(() => Upstream().UpdateRestbl(progress, installTo: dir));
        _cfg.DataRoot = OotModStudio.Restbl.GameData.FindDataRoot(Path.Combine(dir, "Data")) ?? Path.Combine(dir, "Data");
        _cfg.Save();
        ToolSay("The RESTBL Calculator data is set to " + _cfg.DataRoot);
        _studio.ResetGame(); _reports.Clear(); QueueAnalysis(_sources.Entries); ApplyFilter(); RefreshSettings();
        _restblButton!.Text = RestblButtonText(_cfg.DataRoot);
    }

    async Task RunToolJob(Func<Task> run)
    {
        foreach (var b in _toolButtons) b.Enabled = false;
        try { await run(); }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException)
        { ToolSay("! " + e.Message); Say(e.Message); }
        finally { foreach (var b in _toolButtons) if (!b.IsDisposed) b.Enabled = true; }
    }

    void ToolSay(string line)
    {
        if (_toolStatus.IsDisposed) return;
        _toolStatus.AppendText(line + Environment.NewLine);
        Log(line);
    }

    async Task ScanTools()
    {
        _toolStatus.Clear();
        ToolSay("Checking GitHub…");
        _toolScan = await Upstream().ScanAsync();
        _toolStatus.Clear();
        foreach (var s in _toolScan)
        {
            ToolSay(s.ToString());
            foreach (var d in s.Details.Take(12)) ToolSay("    " + d);
            if (s.Details.Count > 12) ToolSay($"    … and {s.Details.Count - 12} more");
        }
        int n = _toolScan.Count(s => s.State == UpdateState.UpdateAvailable);
        Say(n == 0 ? "Switch Toolbox and the RESTBL Calculator are up to date." : $"{n} tool update(s) on GitHub (Settings > Tool updates).");
    }

    async Task Update(string what, Func<IProgress<string>, Task<List<string>>> run, bool toolbox = false, bool data = false)
    {
        if (MessageBox.Show(this, $"Update {what} from GitHub?\n\nThe current copy is kept beside it.", "Tool updates", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        var progress = new Progress<string>(ToolSay);
        var lines = await Task.Run(() => run(progress));
        foreach (var l in lines.Where(l => !_toolStatus.Text.Contains(l))) ToolSay(l);
        // what was read from the updated folders is read again
        if (data) { _studio.ResetGame(); _reports.Clear(); QueueAnalysis(_sources.Entries); ApplyFilter(); }
        if (toolbox) { _studio.ResetToolbox(); WatchModForToolbox(); RefreshSettings(); }
    }
}
