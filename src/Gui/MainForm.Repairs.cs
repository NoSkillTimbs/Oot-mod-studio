using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Source;
using OotModStudio.Mods;
using OotModStudio.Repair;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

// Settings › Updates and repairs: what the app repaired after a tool, an emulator or a recomp was updated or moved
// (each with Undo), and what it can't repair, with the one thing to do (RepairLog). New ones are said in a toast.
// Hooks: BuildSettingsTab adds BuildRepairsCard(); StartupAsync calls StartRepairs(); the install check calls
// CheckRepairs / ApplyRepairs.
public sealed partial class MainForm
{
    internal const string RepairsCard = "Updates and repairs";
    const int RepairsShown = 8;

    readonly Panel _repairList = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.Transparent };
    readonly Label _blenderNow = new() { Dock = DockStyle.Top, Height = 22, AutoEllipsis = true, UseMnemonic = false, Tag = "muted" };
    readonly HashSet<string> _refilling = new(StringComparer.OrdinalIgnoreCase);

    Control BuildRepairsCard()
    {
        var card = Card(RepairsCard, "What changed when a tool, an emulator or a recomp was updated or moved.");
        Stack(card.Body, _repairList,
            Heading("Blender"), _blenderNow,
            Row(Btn("Choose…", (_, _) => ChooseBlender(pick: true)), Btn("Automatic", (_, _) => ChooseBlender(pick: false))));
        RepairLog.Changed += RepairsChanged;
        card.Disposed += (_, _) => RepairLog.Changed -= RepairsChanged;
        ShowRepairs();
        ShowBlender();
        return card;
    }

    void ShowBlender() => _blenderNow.Text = _cfg.BlenderExe ?? (StudioConfig.RunningUnderTests ? "Automatic" : "Automatic: " + (BlendConverter.FindBlender() ?? "none found"));

    void ChooseBlender(bool pick)
    {
        string? exe = pick ? PickFile("blender.exe|blender.exe", Path.GetDirectoryName(_cfg.BlenderExe)) : null;
        if (pick && exe == null) return;
        BlendConverter.BlenderExe = _cfg.BlenderExe = exe;
        _cfg.Save();
        RepairLog.Solved("blender");
        ShowBlender();
    }

    /// Any thread: the list, and a toast for what is new.
    void RepairsChanged(RepairEntry? added) => UI(() =>
    {
        ShowRepairs();
        if (added != null) SayRepair(added);
    });

    void SayRepair(RepairEntry e) =>
        Toast(e.NeedsYou ? Tone.Warn : Tone.Info, e.Text(), [.. e.CanUndo ? [new ToastAction("Undo", () => _ = UndoRepair(e.Id))] : Array.Empty<ToastAction>(),
              new ToastAction("Show", () => ShowSettingsCard(RepairsCard))]);

    /// After start-up: what was repaired or found before the window opened, and the tools' libraries kept for the day
    /// an update breaks them (background).
    void StartRepairs()
    {
        if (RepairPaths.Folder == null) return;
        DateTime began = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
        var fresh = RepairLog.All().Where(e => e.Utc >= began && e.ClosedUtc == null && e.UndoneUtc == null).ToList();
        if (fresh.Count is 1 or 2) fresh.ForEach(SayRepair);
        else if (fresh.Count > 2)
            Toast(fresh.Any(e => e.NeedsYou) ? Tone.Warn : Tone.Info, $"{fresh.Count} things changed outside the app since the last start: {fresh.Count(e => !e.NeedsYou)} repaired, {fresh.Count(e => e.NeedsYou)} to look at.",
                  new ToastAction("Show", () => ShowSettingsCard(RepairsCard)));
        _ = Throttle.Background(() => { ToolRepair.KeepAll(_cfg); return true; }, Life);
    }

    void ShowRepairs()
    {
        if (_repairList.IsDisposed) return;
        var all = RepairLog.All();
        var rows = new List<Control>();
        foreach (var e in all.Where(e => e.Open).OrderByDescending(e => e.Utc)) rows.Add(RepairRow(e));
        foreach (var e in all.Where(e => !e.NeedsYou).OrderByDescending(e => e.Utc).Take(RepairsShown)) rows.Add(RepairRow(e));
        if (rows.Count == 0) rows.Add(Muted("Nothing has needed a repair.", 22));
        _repairList.SuspendLayout();
        var old = _repairList.Controls.Cast<Control>().ToList();
        _repairList.Controls.Clear();
        foreach (var c in old) c.Dispose();
        Stack(_repairList, [.. rows]);
        _repairList.ResumeLayout(true);
        if (_repairList.IsHandleCreated) Theme.Apply(_repairList);
    }

    Control RepairRow(RepairEntry e)
    {
        string when = e.Utc.ToLocalTime().ToString("d MMM, HH:mm");
        var text = FitHeight(new Label
        {
            Text = e.NeedsYou ? e.Text() : $"{when}: {e.What}{(e.UndoneUtc != null ? " (undone)" : "")}",
            Dock = DockStyle.Top, Height = 22, UseMnemonic = false, Tag = e.NeedsYou ? "" : "muted",
        });
        var buttons = new List<Control>();
        if (e.NeedsYou)
        {
            if (e.Action == "install") buttons.Add(Btn("Install again", (_, _) => _ = DeployNow()));
            else if (e.Action?.StartsWith("turn-off:", StringComparison.Ordinal) == true) buttons.Add(Btn("Switch it off", (_, _) => TurnOffMod(e.Action["turn-off:".Length..])));
            buttons.Add(Btn("Dismiss", (_, _) => RepairLog.Dismiss(e.Id)));
        }
        else if (e.CanUndo) buttons.Add(Btn("Undo", (_, _) => _ = UndoRepair(e.Id)));
        var row = new Panel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0, 0, 0, 6), BackColor = Color.Transparent };
        Stack(row, buttons.Count > 0 ? [text, Row([.. buttons])] : [text]);
        return row;
    }

    void TurnOffMod(string name)
    {
        if (_studio.Library.Mods.FirstOrDefault(m => m.Name == name) is { } mod) _ = SwitchMod(mod, false);
    }

    internal async Task UndoRepair(string id)
    {
        if (_studio.Installing) { Toast(Tone.Warn, "Mods are being installed. Undo it when that is done."); return; }
        string said = "";
        bool done = await Task.Run(() => RepairLog.Undo(id, _cfg, out said));
        if (IsDisposed || Life.IsCancellationRequested) return;
        Toast(done ? Tone.Info : Tone.Warn, said);
        if (!done) return;
        // whatever it put back is read again
        BlendConverter.BlenderExe = _cfg.BlenderExe;
        _studio.ResetToolbox(); _studio.ResetGame(); _studio.ResetVanilla();
        ShowBlender(); RefreshSettings(); RefreshTargets(); RefreshInstallState();
    }

    // ------------------------------------------------------------------ the install check's part

    /// Background thread.
    TargetRepair.Result CheckRepairs(IReadOnlyList<DeployTarget> targets, IReadOnlyList<LibraryMod> enabled, IReadOnlyList<DeployTarget> found)
    {
        if (RepairPaths.Folder == null) return TargetRepair.Result.Nothing;
        CodeModCheck.Check(enabled, _cfg);
        return TargetRepair.Check(targets, enabled, found);
    }

    /// On the UI thread. True when a target moved (the install check compares again, against the new folder). A mod
    /// folder an update emptied is filled again by an ordinary install, once per folder and run of the app.
    bool ApplyRepairs(TargetRepair.Result r)
    {
        bool moved = TargetRepair.Apply(_cfg, r);
        if (moved) RefreshTargets();
        var fill = r.Reinstall.Where(t => _refilling.Add(t.Path)).ToList();
        if (fill.Count > 0)
        {
            Log($"{string.Join(", ", fill.Select(t => t.Name))}: an update emptied the mod folder, so your mods are installed again.", Tone.Info);
            _ = DeployNow();
        }
        return moved;
    }
}
