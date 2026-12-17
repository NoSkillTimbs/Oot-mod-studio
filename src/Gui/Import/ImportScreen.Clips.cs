using OotModStudio.Import;
using OotModStudio.Import.Fit;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

/// The import screen's list of the clip check (import-fit design F3, the approved list): one row per body part and
/// worn piece, in plain words ("Left forearm through the Golden Gauntlets: 14 mm in the sword slash — hidden under
/// the gauntlet (fixed)"), with Show (the patch red in the preview, at rest), Fix (a fix that changes the look,
/// applied by rebuilding; kept in the mod's .import-adjust.json) and Ignore (kept there too). The automatic fixes'
/// steps are listed under it, each with Remove.
public sealed partial class ImportScreen
{
    FlowLayoutPanel? _clipPanel;

    /// The list describes the last save: another fit or file makes it wrong, so it goes.
    void ClearClipList()
    {
        _clipPanel?.Dispose();   // leaves its column too
        _clipPanel = null;
    }

    void ShowClipList(ImportOutput o, ModTarget mod)
    {
        if (IsDisposed) return;
        if (_clipPanel == null)
        {
            _clipPanel = new FlowLayoutPanel { BackColor = Color.Transparent, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Width = Px(330), Margin = new Padding(0, Px(6), 0, 0) };
            _checkStep.Controls.Add(_clipPanel);
        }
        var c = _clipPanel;
        c.SuspendLayout();
        while (c.Controls.Count > 0) { var x = c.Controls[0]; c.Controls.RemoveAt(0); x.Dispose(); }
        if (o.Clips is { } clips)
        {
            string modelKey = _session.Plan?.RomfsPath ?? "";
            var rows = clips.Clips.ToList();
            c.Controls.Add(new Label { Text = "What the game draws over the body", AutoSize = true, Tag = "heading", Margin = new Padding(0, Px(4), 0, Px(2)) });
            c.Controls.Add(new Label
            {
                Text = $"{string.Join(", ", clips.Pieces.Pieces.Select(p => p.Name))}; {clips.Poses.Count} poses (rest, idle, run, dash, slash, ocarina, menu)." +
                       (rows.Count == 0 ? " Nothing goes through." : ""),
                AutoSize = true, MaximumSize = new Size(Px(320), 0), Tag = "muted", UseMnemonic = false,
            });
            foreach (var clip in rows.Take(30))
            {
                var row = new FlowLayoutPanel { BackColor = Color.Transparent, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, Px(6), 0, 0) };
                bool open = clip.Verdict is ClipVerdict.TooDeep or ClipVerdict.UserFixable or ClipVerdict.LeftVisible;
                row.Controls.Add(new Label { Text = clip.Sentence, AutoSize = true, MaximumSize = new Size(Px(320), 0), UseMnemonic = false, Tag = open ? "warn" : null });
                var buttons = new FlowLayoutPanel { BackColor = Color.Transparent, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                buttons.Controls.Add(Button("Show", () => ShowClip(clips, clip)));
                if (clip.Verdict == ClipVerdict.UserFixable)
                    buttons.Controls.Add(Button("Fix", async () =>
                    {
                        if (!ImportAdjust.Approve(mod.Root, modelKey, clip.Id, out var why)) { _host.Log($"Couldn't keep the fix: {why}"); return; }
                        _host.Log($"Fix kept for {clip.Part} under the {clip.Piece}: rebuilding.");
                        await BuildInto(mod, quiet: true);
                    }));
                if (clip.Pullable)
                    buttons.Controls.Add(Button("Pull in", async () =>
                    {
                        if (!ImportAdjust.Approve(mod.Root, modelKey, ClipFix.PullId(clip.Id), out var why)) { _host.Log($"Couldn't keep the choice: {why}"); return; }
                        _host.Log($"Pulling the {clip.Part.ToLowerInvariant()} in under the {clip.Piece} (the model changes slightly when it is off): rebuilding.");
                        await BuildInto(mod, quiet: true);
                    }));
                if (open)
                    buttons.Controls.Add(Button("Ignore", () =>
                    {
                        if (!ImportAdjust.Ignore(mod.Root, modelKey, clip.Id, out var why)) { _host.Log($"Couldn't keep the choice: {why}"); return; }
                        clip.Verdict = ClipVerdict.Ignored; clip.Outcome = "ignored (your choice)";
                        ShowClipList(o, mod);
                    }));
                row.Controls.Add(buttons);
                c.Controls.Add(row);
            }
            if (rows.Count > 30) c.Controls.Add(new Label { Text = $"… and {rows.Count - 30} more.", AutoSize = true, Tag = "muted" });
            foreach (var s in clips.Steps)
            {
                var row = new FlowLayoutPanel { BackColor = Color.Transparent, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, Px(4), 0, 0) };
                row.Controls.Add(new Label { Text = (s.Automatic ? "Done by the app: " : "Your fix: ") + s.Sentence, AutoSize = true, MaximumSize = new Size(Px(320), 0), UseMnemonic = false, Tag = "muted" });
                row.Controls.Add(Button("Remove", async () =>
                {
                    if (!ImportAdjust.RemoveStep(mod.Root, modelKey, s.Id, out var why)) { _host.Log($"Couldn't remove the step: {why}"); return; }
                    _host.Log($"Step removed ({s.What}): rebuilding.");
                    await BuildInto(mod, quiet: true);
                }));
                c.Controls.Add(row);
            }
            c.Controls.Add(new Label { Text = "Fix hides only skin wholly under the worn piece (the game's own hide groups). Pull in moves skin less than 6 mm through in by up to 6 mm: the model changes slightly when the piece is off. Deeper than 15 mm goes to the Adjust tools or Blender.", AutoSize = true, MaximumSize = new Size(Px(320), 0), Tag = "muted", UseMnemonic = false });
        }
        Theme.Apply(c);
        c.ResumeLayout(true);
        c.Parent?.PerformLayout();
    }

    /// The patch in red on the preview, in the bind pose (matched to the preview's vertices by position).
    void ShowClip(ClipStep.Checked clips, Clip clip)
    {
        var model = _session.Preview;
        if (_vp == null || model == null) return;
        ShowingNow($"Showing {clip.Part.ToLowerInvariant()} through the {clip.Piece} (worst: {clip.WorstPose}), at rest");
        StopTestClip();
        static (int, int, int) Key(System.Numerics.Vector3 p) => ((int)MathF.Round(p.X * 5000), (int)MathF.Round(p.Y * 5000), (int)MathF.Round(p.Z * 5000));
        var body = clips.Report.Body;
        var want = clip.Patch.Select(x => Key(body.Meshes[x.K].Positions[x.V])).ToHashSet();
        var hl = model.Meshes.Select(me => (float[]?)me.Positions.Select(p => want.Contains(Key(p)) ? 1f : 0f).ToArray()).ToArray();
        _vp.SetPose(Pose.Bind(model));
        _vp.SetHighlight(hl);
    }
}
