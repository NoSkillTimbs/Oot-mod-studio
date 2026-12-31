using OotModStudio.Import;
using OotModStudio.Import.Check;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

/// The import screen's checks: stretch, clipping and loose parts under the target character's animations, one line
/// per finding with Show / Try to correct / Ignore, the ones the app can fix first and one button that fixes them all.
/// Saving is never blocked; a correction is undone as every other change (Undo, beside Save).
public sealed partial class ImportScreen
{
    FlowLayoutPanel _checksPanel = null!;
    Label _checksStatus = null!;
    readonly HashSet<string> _ignored = new(StringComparer.Ordinal);
    string? _ignoredFor, _lastFix;
    string? _surfaceFix;   // what was closed on the last built model, as the log has it
    readonly ComboBox _light = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110, AccessibleName = "Light" };

    void NewChecksPanel()
    {
        _checksPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Color.Transparent, Margin = new Padding(0, 6, 0, 0) };
        _checksStatus = new Label { AutoSize = true, MaximumSize = new Size(320, 0), Tag = "muted", UseMnemonic = false, Text = "Animation checks run after fitting." };
        _checksPanel.Controls.Add(_checksStatus);
        _checkStep.Controls.Add(_checksPanel);
        // under the preview: what the game draws, or every surface from both sides
        var bothSides = new ToggleField("Both sides");
        bothSides.CheckedChanged += (_, _) => { if (_vp != null) _vp.BothSides = bothSides.Checked; };
        Ui.Tip(bothSides, "Off: the preview draws what the game draws, so a surface facing inward shows as a hole. On: every surface is drawn from both sides.");
        // the light the model stands in, also on the L key
        var light = _light;
        light.Items.AddRange(["Usual light", "Day", "Indoors", "Night"]);   // in PreviewLight's order
        light.SelectedIndex = (int)Preview.Render.PreviewLight.Follows;
        light.SelectedIndexChanged += (_, _) => { if (_vp != null) _vp.Lighting = (Preview.Render.PreviewLight)light.SelectedIndex; };
        Ui.Tip(light, "The preview's light. Day, Indoors and Night are roughly like the game's places and stay put as you turn the model.");
        _play.Row(bothSides, light);
        NewFinishedPreview();
    }

    /// What every import is checked for (<see cref="ImportCheck"/>): what was put right and what to look at, then how many
    /// were fine. Under the animation checks' line, above their findings.
    List<Control> FileChecks()
    {
        var all = _session.Plan?.Checks ?? []; List<Control> r = [.. SizeNotice(), .. HangingNotice(), .. HairNotice(), .. SkirtNotice()]; if (all.Count == 0) return r;
        Label Line(string text, string? tag, int top) => new() { Text = text, AutoSize = true, MaximumSize = new Size(Px(320), 0), UseMnemonic = false, Tag = tag, Margin = new Padding(3, Px(top), 3, 0) };
        foreach (var c in all.Where(c => c.State != ImportCheck.State.Fine && c.Text != null).OrderByDescending(c => c.State))
            r.Add(Line((c.State == ImportCheck.State.Fixed ? "Fixed: " : "Look at this: ") + c.Text, c.State == ImportCheck.State.Fixed ? null : "warn", 6));
        int fine = all.Count(c => c.State == ImportCheck.State.Fine);
        var sum = Line($"{fine} of {all.Count} checks of the model itself found nothing.", "muted", 6); r.Add(sum);
        _checkTip.SetToolTip(sum, string.Join("\r\n", all.Select(c => $"{(c.State == ImportCheck.State.Fine ? "✓" : c.State == ImportCheck.State.Fixed ? "Fixed" : "Look")}  {c.Name}")));
        return r;
    }
    readonly OwnedToolTip _checkTip = new() { InitialDelay = 400, AutoPopDelay = 30000 };

    /// Plays the target's own animations on the built model (off the UI thread) and lists what it finds.
    async Task RunChecks()
    {
        if (Target is not { } target || _session.Preview == null) return;
        if (_ignoredFor != target.Id) { _ignored.Clear(); _lastFix = null; _ignoredFor = target.Id; }
        _checksStatus.Text = $"Checking with {target.DisplayName}'s animations…";
        _checking = true; _allFindings = false;
        ShowFindings(null); SayWait();
        int bar = _host.BeginProgress("Checks");
        try
        {
            var res = await _session.Check(_catalog, target, _host.LoadSet, Bar(bar, "Checks"));
            if (IsDisposed) return;
            if (res == null) { _host.UpdateProgress(bar, "Checks", 1, "replaced by a newer check"); return; }
            _host.UpdateProgress(bar, "Checks", 1, res.Summary);
            _checking = false;
            ShowFindings(res); SayWait(); SayChecks();
        }
        catch (Exception ex) { _checking = false; SayWait(); SayChecks(); _host.UpdateProgress(bar, "Checks", 0, "failed"); if (!IsDisposed) { _checksStatus.Text = $"The animation checks failed: {ex.Message}"; ShowStatus(); } }
    }

    void ShowFindings(CheckResult? res)
    {
        var c = _checksPanel;
        c.SuspendLayout();
        while (c.Controls.Count > 1) { var x = c.Controls[1]; c.Controls.RemoveAt(1); x.Dispose(); }
        var holes = res == null ? [] : _session.Holes.Where(x => !_ignored.Contains(x.Key)).ToList();
        _findingCount = (res?.Findings.Count(x => !_ignored.Contains(x.Key)) ?? 0) + holes.Count;
        ShowStatus();
        c.Controls.AddRange([.. FileChecks()]);
        if (res != null)
        {
            string who = Target?.DisplayName ?? "the character";
            var shown = res.Findings.Where(x => !_ignored.Contains(x.Key)).OrderByDescending(x => x.CanCorrect).ToList();   // what one press fixes first, the worst of each kind on top
            int ignored = res.Findings.Count - shown.Count + _session.Holes.Count - holes.Count;
            _checksStatus.Text = (shown.Count + holes.Count == 0 ? $"Nothing stretches or pokes through in {who}'s animations ({res.Clips.Count} tried)."
                                                   : $"Seen in {who}'s animations ({res.Clips.Count} tried). You can save either way.")
                                 + (ignored > 0 ? $" {ignored} ignored." : "") + (_lastFix != null ? "\r\n" + _lastFix : "")
                                 + (_session.Built?.Surfaces?.Words is { } closed ? "\r\n" + closed : "") + (_session.Built?.Once?.Words is { } once ? "\r\n" + once : "");
            // every correctable finding in one go (one Undo puts them all back)
            var correctable = shown.Where(x => x.CanCorrect).ToList();
            if (correctable.Count >= 2)
            {
                var all = Button($"Fix what can be fixed ({correctable.Count})", async () => await Correct(correctable));
                all.Tag = "accent";
                c.Controls.Add(all);
            }
            foreach (var part in holes)
            {
                var row = new FlowLayoutPanel { BackColor = Color.Transparent, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, Px(6), 0, 0) };
                row.Controls.Add(new Label { Text = part.Text, AutoSize = true, MaximumSize = new Size(Px(320), 0), UseMnemonic = false, Tag = "warn" });
                var buttons = new FlowLayoutPanel { BackColor = Color.Transparent, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                buttons.Controls.Add(Button("Show", () => ShowHole(part)));
                buttons.Controls.Add(Button("Ignore", () => { _ignored.Add(part.Key); ShowFindings(_session.Result); }));
                row.Controls.Add(buttons);
                c.Controls.Add(row);
            }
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

    /// Turns the camera to where the holes show most (rest pose) with the part tinted red.
    void ShowHole(SeeThroughPart part)
    {
        var model = _session.Preview;
        if (_vp == null || model == null || part.Mesh >= model.Meshes.Count) return;
        ShowingNow($"Showing \u201c{part.Name}\u201d");
        StopTestClip();
        _vp.SetPose(Pose.Bind(model));
        _vp.Camera.Yaw = MathF.Atan2(part.ToViewer.X, part.ToViewer.Z);
        _vp.Camera.Pitch = MathF.Asin(Math.Clamp(part.ToViewer.Y, -1f, 1f));
        var mark = new float[]?[model.Meshes.Count];
        Array.Fill(mark[part.Mesh] = new float[model.Meshes[part.Mesh].Positions.Length], 1f);
        _vp.SetHighlight(mark);
        _vp.Invalidate();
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
        await Make(Redo.Skeleton);
    }
}
