using OotModStudio.Mods;
using OotModStudio.Restbl;

namespace OotModStudio.Gui;

/// Game update: scan the dump (or a newer dump) for a game version newer than the mods were made for, list what
/// changed by folder, then each mod's fixes with ticks, a dry run and Apply. All the work runs off the UI thread;
/// nothing reaches the emulator folders unless "Install now" runs the normal install afterwards.
public sealed class GameUpdateDialog : Form
{
    readonly Studio _studio;
    readonly GameUpdateService _svc;
    CancellationTokenSource? _cts;
    string? _newNup;
    GameUpdateReport? _report;
    List<ModFixPlan> _plans = [];
    bool _applied;

    readonly Label _title = new() { Text = "Game update", AutoSize = true, Tag = "gold", Font = Theme.TitleFont(13), Margin = new Padding(0, 0, 0, 4) };
    readonly Label _status = new() { AutoSize = false, Dock = DockStyle.Fill, Text = "Reading the game dump…" };
    readonly TextBox _dump = new() { ReadOnly = true, Width = 420 };
    readonly Button _pickDump = new() { Text = "Newer dump…", AutoSize = true, MinimumSize = new Size(110, 28) };
    readonly ComboBox _from = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    readonly Button _scan = new() { Text = "Scan", AutoSize = true, Tag = "primary", MinimumSize = new Size(96, 28), Enabled = false };
    readonly TreeView _changes = new() { Dock = DockStyle.Fill, HideSelection = false };
    readonly ListView _fixes = new() { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, ShowGroups = true };
    readonly TextBox _log = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false };
    readonly TabControl _right = new() { Dock = DockStyle.Fill };
    readonly MagicMeter _bar = new() { Dock = DockStyle.Fill, Height = 14 };   // the magic meter, as every other loading bar
    readonly Label _progress = new() { AutoSize = false, Dock = DockStyle.Fill, Tag = "muted", TextAlign = ContentAlignment.MiddleLeft };
    readonly Button _dry = new() { Text = "Dry run", AutoSize = true, MinimumSize = new Size(96, 30), Enabled = false };
    readonly Button _apply = new() { Text = "Apply", AutoSize = true, Tag = "primary", MinimumSize = new Size(96, 30), Enabled = false };
    readonly Button _install = new() { Text = "Install now", AutoSize = true, MinimumSize = new Size(110, 30), Enabled = false };
    readonly Button _close = new() { Text = "Close", AutoSize = true, MinimumSize = new Size(96, 30), DialogResult = DialogResult.Cancel };

    sealed record FromChoice(int? Version, string Text) { public override string ToString() => Text; }

    public GameUpdateDialog(Studio studio)
    {
        _studio = studio;
        _svc = new GameUpdateService(studio);
        Text = "Game update";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1180, 760);
        MinimumSize = new Size(820, 520);
        Font = Theme.UiFont(9);
        CancelButton = _close;

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(14, 12, 14, 6) };
        top.Controls.Add(_title);
        var statusHost = new Panel { Height = 64, Dock = DockStyle.Top, Width = 1100 };
        statusHost.Controls.Add(_status);
        top.Controls.Add(statusHost);
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Top, Margin = new Padding(0, 4, 0, 0) };
        row.Controls.AddRange([
            new Label { Text = "Game dump", AutoSize = true, Tag = "muted", Margin = new Padding(0, 7, 6, 0) }, _dump, _pickDump,
            new Label { Text = "Mods made for", AutoSize = true, Tag = "muted", Margin = new Padding(14, 7, 6, 0) }, _from, _scan]);
        top.Controls.Add(row);
        Ui.Tip(_pickDump, "Compare a newer dump (a game update) with the current one. The current dump stays set until you choose to switch.");
        Ui.Tip(_from, "The game version the mods were made for. Automatic: the old dump's newest version, or the newest version the RESTBL data knows.");

        _fixes.Columns.Add("Fix", 190);
        _fixes.Columns.Add("File", 380);
        _fixes.Columns.Add("What happens", 640);
        var fixesPage = new TabPage("Mod fixes");
        fixesPage.Controls.Add(_fixes);
        var logPage = new TabPage("Report");
        logPage.Controls.Add(_log);
        _right.TabPages.Add(fixesPage);
        _right.TabPages.Add(logPage);

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 380, Panel1MinSize = 220 };
        var changesLabel = new Label { Text = "What changed", Dock = DockStyle.Top, Tag = "gold", Height = 22, Font = Theme.UiFont(9.5f, FontStyle.Bold) };
        split.Panel1.Controls.Add(_changes);
        split.Panel1.Controls.Add(changesLabel);
        split.Panel1.Padding = new Padding(14, 0, 4, 0);
        split.Panel2.Controls.Add(_right);
        split.Panel2.Padding = new Padding(4, 0, 14, 0);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 76, ColumnCount = 5, RowCount = 2, Padding = new Padding(14, 6, 14, 10) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bottom.Controls.Add(_progress, 0, 0);
        bottom.SetColumnSpan(_progress, 5);
        bottom.Controls.Add(_bar, 0, 1);
        bottom.Controls.Add(_dry, 1, 1);
        bottom.Controls.Add(_apply, 2, 1);
        bottom.Controls.Add(_install, 3, 1);
        bottom.Controls.Add(_close, 4, 1);
        Ui.Tip(_dry, "Work every ticked fix out (merges included) without writing anything, and show what would happen.");
        Ui.Tip(_apply, "Back up each file, then do the ticked fixes. Each fixed mod's mod.json records the new game version.");
        Ui.Tip(_install, "Install the enabled mods into the emulator folders now (the normal install, with the merged RESTBL).");

        Controls.Add(split);
        Controls.Add(bottom);
        Controls.Add(top);
        Theme.Apply(this);

        _pickDump.Click += (_, _) => PickDump();
        _scan.Click += (_, _) => Scan();
        _dry.Click += (_, _) => Run(dryRun: true);
        _apply.Click += (_, _) => Run(dryRun: false);
        _install.Click += (_, _) => Install();
        _fixes.ItemCheck += (_, e) =>
        {
            if (_fixes.Items[e.Index].Tag is not GameFix { Automatic: true } f) { e.NewValue = CheckState.Unchecked; return; }   // notes and reviews are only reported
            f.Selected = e.NewValue == CheckState.Checked;
        };
        _changes.BeforeExpand += (_, e) => { if (e.Node != null) FillFolder(e.Node); };
        Load += (_, _) => Detect();
        FormClosing += (_, e) =>
        {
            if (_cts != null) { _cts.Cancel(); e.Cancel = true; _progress.Text = "Stopping…"; }
        };
        FormClosed += (_, _) => _svc.Dispose();
    }

    // ------------------------------------------------------------------ background work

    void Busy(bool on)
    {
        _scan.Enabled = !on && _from.Items.Count > 0;
        _pickDump.Enabled = !on;
        _from.Enabled = !on;
        _dry.Enabled = _apply.Enabled = !on && _plans.Any(p => p.NeedsWork);
        _install.Enabled = !on && _applied;
        _close.Text = on ? "Cancel" : "Close";
        if (on) _bar.State = MagicMeter.MeterState.Running;
        if (!on) { _bar.Snap(0); _cts?.Dispose(); _cts = null; }
    }

    void Work<T>(string what, Func<IProgress<UpdateProgress>, CancellationToken, T> work, Action<T> done)
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Busy(true);
        _progress.Text = what;
        var progress = new Progress<UpdateProgress>(p =>
        {
            _progress.Text = p.Text;
            if (p.Total > 0) _bar.Value = Math.Clamp((double)p.Done / p.Total, 0, 1);
        });
        Task.Run(() => work(progress, ct), ct).ContinueWith(t =>
        {
            if (IsDisposed) return;
            bool closing = ct.IsCancellationRequested;
            Busy(false);
            if (t.IsCanceled || t.Exception?.GetBaseException() is OperationCanceledException) _progress.Text = "Stopped.";
            else if (t.Exception != null) { _progress.Text = "Failed: " + t.Exception.GetBaseException().Message; Log("Failed: " + t.Exception.GetBaseException()); }
            else done(t.Result);
            if (closing) Close();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    void Log(string s) => _log.AppendText(s + Environment.NewLine);

    // ------------------------------------------------------------------ 1. detect

    void Detect()
    {
        string? nup = _newNup;
        Work("Reading the game dump…", (_, _) => _svc.Detect(nup), status =>
        {
            _status.Text = status.Text;
            _status.Tag = status.Newer ? "warn" : null;
            _status.ForeColor = status.Newer ? Theme.Warn : Theme.Text;
            _dump.Text = nup ?? status.Dump;
            _from.Items.Clear();
            _from.Items.Add(new FromChoice(null, "Automatic"));
            var older = new HashSet<int>(status.DumpVersions.Select(v => v.Version).Where(v => v < status.Highest));
            if (status.OldHighest is { } o) older.Add(o);
            foreach (var v in status.Known.Where(v => v < status.Highest)) older.Add(v);
            foreach (var v in older.OrderDescending()) _from.Items.Add(new FromChoice(v, GameData.VersionName(v)));
            _from.SelectedIndex = 0;
            Busy(false);
            Log(status.Text);
        });
    }

    void PickDump()
    {
        // the kind of dump that is set now: a romfs folder is replaced by a romfs folder
        string picked;
        var now = Workspace.GameFiles.Of(_studio.Config);
        if (now?.Romfs != null)
        {
            using var folder = new FolderBrowserDialog { Description = "The updated game's romfs folder", UseDescriptionForTitle = true };
            if (folder.ShowDialog(this) != DialogResult.OK) return;
            if (Workspace.RomfsDump.Find(folder.SelectedPath, out var why) is not { } romfs) { _status.Text = why; return; }
            picked = romfs.Folder;
        }
        else
        {
            using var dlg = new OpenFileDialog { Title = "The updated game dump", Filter = "Game dump (*.nup)|*.nup|All files|*.*" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            picked = dlg.FileName;
        }
        _newNup = now != null && Workspace.PathsEqual.Same(now.Path, picked) ? null : picked;
        _report = null; _plans = []; _applied = false;
        _changes.Nodes.Clear(); _fixes.Items.Clear();
        Detect();
    }

    // ------------------------------------------------------------------ 2. scan, 3. plan

    sealed record ScanResult(GameUpdateReport? Report, string Message, List<ModFixPlan> Plans);

    void Scan()
    {
        string? nup = _newNup;
        int? from = (_from.SelectedItem as FromChoice)?.Version;
        _changes.Nodes.Clear(); _fixes.Items.Clear(); _plans = []; _applied = false;
        Work("Scanning…", (p, ct) =>
        {
            var report = _svc.Scan(nup, from, out var msg, buildData: true, p, ct);
            var plans = report == null ? [] : _svc.Plan(report, null, p, ct);
            return new ScanResult(report, msg, plans);
        }, r =>
        {
            _report = r.Report;
            _plans = r.Plans;
            _progress.Text = r.Message;
            Log(r.Message);
            if (r.Report == null) return;
            foreach (var n in r.Report.Notes) Log("Note: " + n);
            if (r.Report.DataBuilt != null) Log("RESTBL data: " + r.Report.DataBuilt);
            ShowChanges(r.Report);
            ShowPlans();
            Busy(false);
        });
    }

    void ShowChanges(GameUpdateReport r)
    {
        _changes.BeginUpdate();
        _changes.Nodes.Clear();
        var root = _changes.Nodes.Add($"{r.FromName} → {r.ToName}: {r.Changes.Count:N0} files");
        foreach (var f in r.Folders())
        {
            var parts = new List<string>();
            if (f.Changed > 0) parts.Add($"{f.Changed:N0} changed");
            if (f.Added > 0) parts.Add($"{f.Added:N0} added");
            if (f.Removed > 0) parts.Add($"{f.Removed:N0} removed");
            if (f.Renamed > 0) parts.Add($"{f.Renamed:N0} renamed");
            var node = root.Nodes.Add($"{f.Folder}   ({string.Join(", ", parts)})");
            node.Tag = f.Folder;
            node.Nodes.Add("…");   // filled when opened
        }
        root.Expand();
        _changes.EndUpdate();
    }

    void FillFolder(TreeNode node)
    {
        if (node.Tag is not string folder || _report == null || node.Nodes.Count != 1 || node.Nodes[0].Tag != null) return;
        _changes.BeginUpdate();
        node.Nodes.Clear();
        foreach (var c in _report.Changes.Where(c => c.Folder == folder))
        {
            var n = node.Nodes.Add($"{c.Kind}: {c.Shown}{(c.ContentChanged ? " (contents changed)" : "")}");
            n.Tag = c;
            n.ForeColor = c.Kind switch { ChangeKind.Removed => Theme.Bad, ChangeKind.Added => Theme.Good, ChangeKind.Renamed => Theme.Gold, _ => Theme.Text };
        }
        _changes.EndUpdate();
    }

    void ShowPlans()
    {
        _fixes.BeginUpdate();
        _fixes.Items.Clear();
        _fixes.Groups.Clear();
        foreach (var p in _plans)
        {
            string head = p.Skipped != null ? $"{p.Mod.Name}: {p.Skipped}"
                : p.NeedsWork ? $"{p.Mod.Name}: {p.AutomaticCount} fix(es), {p.ReviewCount} to review" : $"{p.Mod.Name}: nothing to fix";
            var g = new ListViewGroup(head);
            _fixes.Groups.Add(g);
            foreach (var n in p.Notes) _fixes.Items.Add(new ListViewItem(["Note", "", n], g) { ForeColor = Theme.Muted });
            foreach (var f in p.Fixes)
            {
                var item = new ListViewItem([f.KindText, f.NewPath != null && f.NewPath != f.Path ? $"{f.Path} → {f.NewPath}" : f.Path, f.Detail], g) { Tag = f, Checked = f.Selected };
                item.ForeColor = f.Kind switch
                {
                    GameFixKind.Review or GameFixKind.Orphaned or GameFixKind.CodePatch => Theme.Warn,
                    GameFixKind.SizeTable => Theme.Muted,
                    _ => Theme.Text,
                };
                _fixes.Items.Add(item);
            }
        }
        _fixes.EndUpdate();
        _right.SelectedIndex = 0;
    }

    // ------------------------------------------------------------------ apply

    void Run(bool dryRun)
    {
        if (_report == null) return;
        var report = _report;
        var plans = _plans.Where(p => p.Skipped == null).ToList();
        if (!dryRun)
        {
            int n = plans.Sum(p => p.Fixes.Count(f => f.Selected));
            if (MessageBox.Show(this, $"Make {n} ticked fix(es) to {plans.Count(p => p.Fixes.Any(f => f.Selected))} mod(s)? Every file is backed up first (in each mod's .backups folder), and each mod's mod.json records {report.ToName}.\n\nNothing is installed until you press Install now.",
                    "Fix mods for " + report.ToName, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        }
        Work(dryRun ? "Trying the fixes…" : "Fixing mods…", (p, ct) => _svc.Apply(report, plans, dryRun, p, ct), results =>
        {
            Log("");
            Log(dryRun ? $"Dry run for {report.Summary} (nothing written):" : $"Fixed for {report.ToName}:");
            foreach (var r in results)
            {
                Log(r.Mod.Name);
                foreach (var d in r.Done) Log("  " + d);
                foreach (var c in r.Conflicts) Log("  conflict: " + c);
                foreach (var w in r.Warnings) Log("  warning: " + w);
                foreach (var v in r.Review) Log("  review: " + v);
                if (r.Backups.Count > 0) Log($"  {r.Backups.Count} file(s) backed up in {Path.Combine(r.Mod.Folder, Backups.FolderName)}");
            }
            _right.SelectedIndex = 1;
            if (dryRun) { _progress.Text = "Dry run done: see the report."; return; }
            _applied = true;
            if (_svc.AdoptVersion(report.To) is { } adopted) Log(adopted);
            _studio.ResetLibrary();
            if (_newNup is { } newDump && report.ToSource != null &&
                MessageBox.Show(this, $"Use {Path.GetFileName(newDump)} as the game dump from now on (Settings)?", "Game dump", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                if (Directory.Exists(newDump)) _studio.Config.GameRomfs = newDump; else _studio.Config.GameNup = newDump;
                _studio.Config.Save();
                _studio.ResetVanilla();
                Log("Game dump: " + newDump);
            }
            _progress.Text = $"Fixed {results.Count(r => r.Recorded)} mod(s). Install now puts them into the emulator.";
            // planned again from the fixed files: what is left to review
            Work("Checking the mods again…", (p, ct) => _svc.Plan(report, null, p, ct), plans2 => { _plans = plans2; ShowPlans(); Busy(false); });
        });
    }

    void Install()
    {
        Work("Installing…", (_, _) => _studio.DeployAll(forceSizeTable: true), r =>
        {
            foreach (var rep in r.Reports)
                Log($"{rep.Target.Name}: {rep.Copied} copied, {rep.Unchanged} unchanged, {rep.Removed} removed{(rep.Restbl != null ? "; merged RESTBL written" : "")}");
            foreach (var w in r.Plan.Warnings) Log("  " + w);
            // "Installed." was said with no emulator switched on, and with warnings only in the log
            _progress.Text = r.Reports.Count == 0 ? "Nothing was installed: no emulator is switched on (Settings › Mods)."
                : $"Installed into {string.Join(", ", r.Reports.Select(x => x.Target.Name))}" + (r.Plan.Warnings.Count > 0 ? $", with {r.Plan.Warnings.Count} warning(s): see the report." : ".");
            _right.SelectedIndex = 1;
        });
    }
}
