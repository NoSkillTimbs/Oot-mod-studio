using OotModStudio.Import.Check;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

/// The import screen's checks: stretch, clipping and loose parts under the target character's animations, one line
/// per finding with Show / Try to correct / Ignore, Correct all when several can be corrected, and Undo after a
/// correction. Building is never blocked.
public sealed partial class ImportScreen
{
    FlowLayoutPanel _checksPanel = null!;
    Label _checksStatus = null!;
    readonly HashSet<string> _ignored = new(StringComparer.Ordinal);
    string? _ignoredFor, _lastFix;

    void NewChecksPanel()
    {
        _checksPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Color.Transparent, Margin = new Padding(0, 6, 0, 0) };
        _checksStatus = new Label { AutoSize = true, MaximumSize = new Size(320, 0), Tag = "muted", UseMnemonic = false, Text = "Animation checks run after fitting." };
        _checksPanel.Controls.Add(_checksStatus);
        _checkStep.Controls.Add(_checksPanel);
    }

    /// Plays the target's own animations on the built model (off the UI thread) and lists what it finds.
    async Task RunChecks()
    {
        if (Target is not { } target || _session.Preview == null) return;
        if (_ignoredFor != target.Id) { _ignored.Clear(); _lastFix = null; _ignoredFor = target.Id; }
        _checksStatus.Text = $"Checking with {target.DisplayName}'s animations…";
        _checking = true; _allFindings = false;
        ShowFindings(null);
        int bar = _host.BeginProgress("Checks");
        try
        {
            var res = await _session.Check(_catalog, target, _host.LoadSet, Bar(bar, "Checks"));
            if (IsDisposed) return;
            if (res == null) { _host.UpdateProgress(bar, "Checks", 1, "replaced by a newer check"); return; }
            _host.UpdateProgress(bar, "Checks", 1, res.Summary);
            _checking = false;
            ShowFindings(res);
        }
        catch (Exception ex) { _checking = false; _host.UpdateProgress(bar, "Checks", 0, "failed"); if (!IsDisposed) { _checksStatus.Text = $"The animation checks failed: {ex.Message}"; ShowStatus(); } }
    }

    void ShowFindings(CheckResult? res)
    {
        var c = _checksPanel;
        c.SuspendLayout();
        while (c.Controls.Count > 1) { var x = c.Controls[1]; c.Controls.RemoveAt(1); x.Dispose(); }
        _findingCount = res?.Findings.Count(x => !_ignored.Contains(x.Key)) ?? 0;
        ShowStatus();
        if (res != null)
        {
            string who = Target?.DisplayName ?? "the character";
            var shown = res.Findings.Where(x => !_ignored.Contains(x.Key)).ToList();
            int ignored = res.Findings.Count - shown.Count;
            _checksStatus.Text = (shown.Count == 0 ? $"Nothing stretches or pokes through in {who}'s animations ({res.Clips.Count} tried)."
                                                   : $"Seen in {who}'s animations ({res.Clips.Count} tried). You can save either way.")
                                 + (ignored > 0 ? $" {ignored} ignored." : "") + (_lastFix != null ? "\r\n" + _lastFix : "");
            if (_session.UndoJoints != null) c.Controls.Add(Button("Undo correction", async () => await UndoCorrection()));
            // every correctable finding in one go (one Undo puts them all back)
            var correctable = shown.Where(x => x.CanCorrect).ToList();
            if (correctable.Count >= 2) c.Controls.Add(Button($"Correct all ({correctable.Count})", async () => await Correct(correctable)));
            var said = new HashSet<string>(StringComparer.Ordinal);   // why something can't be corrected, once
            foreach (var finding in shown.Take(_allFindings ? shown.Count : FindingsShown))
            {
                // made after the screen was scaled: sized at its scale (Px), as the rest of the column is
                var row = new FlowLayoutPanel { BackColor = Color.Transparent, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, Px(6), 0, 0) };
                row.Controls.Add(new Label { Text = finding.Text, AutoSize = true, MaximumSize = new Size(Px(320), 0), UseMnemonic = false, Tag = finding.Kind == CheckKind.Stretch ? "warn" : null });
                var buttons = new FlowLayoutPanel { BackColor = Color.Transparent, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                buttons.Controls.Add(Button("Show", () => ShowFinding(finding)));
                if (finding.CanCorrect) buttons.Controls.Add(Button("Try to correct", async () => await Correct(finding)));
                buttons.Controls.Add(Button("Ignore", () => { _ignored.Add(finding.Key); ShowFindings(_session.Result); }));
                row.Controls.Add(buttons);
                if (!finding.CanCorrect && finding.NoCorrection is { } why && said.Add(why))
                    row.Controls.Add(new Label { Text = why, AutoSize = true, MaximumSize = new Size(Px(320), 0), UseMnemonic = false, Tag = "muted" });
                c.Controls.Add(row);
            }
            if (!_allFindings && shown.Count > FindingsShown) c.Controls.Add(Button($"Show all {shown.Count}", () => { _allFindings = true; ShowFindings(_session.Result); }));
        }
        Theme.Apply(c);
        c.ResumeLayout(true);
        c.Parent?.PerformLayout();   // the left column scrolls far enough to reach every finding
    }

    Button Button(string text, Action click)
    {
        var b = new Button { Text = text, AutoSize = true, Margin = new Padding(Px(3)) };
        b.Click += (_, _) => click();
        return b;
    }

    /// Puts the preview on the finding's animation frame (paused) with the affected vertices tinted red.
    void ShowFinding(CheckFinding finding)
    {
        var model = _session.Preview;
        if (_vp == null || model == null) return;
        var clip = finding.Clip == null ? null : _session.CheckClips?.FirstOrDefault(x => x.Name == finding.Clip && x.Archive == finding.Archive);
        ShowingNow(clip != null ? $"Showing {finding.Clip}, frame {finding.Frame:0} (paused)" : "Showing the rest pose");
        StopTestClip();
        var pose = Pose.Bind(model);
        clip?.Sample(model, finding.Frame, pose);
        _vp.SetPose(pose);
        _vp.SetHighlight(finding.Highlight(model));
    }

    /// Moves the over-stretched joints partway toward the target character's own, re-checks, and offers Undo.
    Task Correct(CheckFinding finding) => Correct([finding]);

    async Task Correct(IReadOnlyList<CheckFinding> findings)
    {
        if (Target is not { } target) return;
        _checksStatus.Text = findings.Count > 1 ? $"Correcting {findings.Count} findings…" : "Correcting…";
        var fix = await _session.Correct(findings);
        if (IsDisposed) return;
        if (fix == null) { _checksStatus.Text = "Nothing to correct."; return; }
        _lastFix = $"Corrected {string.Join(", ", fix.Value.Joints.Keys.Select(SwapCheck.JointName).Distinct())}: moved up to {fix.Value.Moved * 100:0.0} cm toward {target.DisplayName}'s joints.";
        _host.Log(_lastFix);
        await RebuildBuilt();
        await RunChecks();
    }

    async Task UndoCorrection()
    {
        if (!_session.UndoCorrection()) return;
        _lastFix = "Correction undone.";
        _host.Log(_lastFix);
        await RebuildBuilt();
        await RunChecks();
    }
}
