using OotModStudio.Gui.Shell2;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// The install check's part for emulator updates (<see cref="EmulatorUpdates"/>): after an emulator updates, the
/// log says what changed; a moved load folder moves the target there (the check then installs into it); mods the
/// emulator switched off in its own add-on list are named. The recomps' builds are followed in MainForm.RecompBuilds.cs.
public sealed partial class MainForm
{
    internal sealed record EmulatorCheck(List<(DeployTarget Target, EmulatorUpdates.Result Result)> Results)
    {
        public static readonly EmulatorCheck None = new([]);
    }

    readonly HashSet<string> _emulatorNoted = new(StringComparer.Ordinal);

    /// Reads each emulator target's user folder and compares with what was seen last (background thread).
    internal static EmulatorCheck CheckEmulators(IReadOnlyList<DeployTarget> targets, string? storeFile = null, string? appData = null)
    {
        storeFile ??= EmulatorUpdates.StoreFile;
        var seen = EmulatorUpdates.LoadSeen(storeFile);
        var check = new EmulatorCheck([]);
        foreach (var t in targets)
        {
            if (EmulatorUpdates.UserFolderOf(t, appData) is not { } user) continue;
            IReadOnlyCollection<string> installed;
            try { installed = Directory.Exists(t.Path) ? Directory.GetDirectories(t.Path).Select(Path.GetFileName).OfType<string>().ToList() : []; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { installed = []; }
            var r = EmulatorUpdates.Check(t, EmulatorUpdates.Read(user), seen, installed, user);
            if (r.Report != null || r.MoveTo != null) check.Results.Add((t, r));
        }
        try { EmulatorUpdates.SaveSeen(storeFile, seen); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return check;
    }

    /// On the UI thread. True when a target moved (the install check has to compare again, against the new folder).
    bool ApplyEmulatorCheck(EmulatorCheck check)
    {
        bool moved = false;
        foreach (var (t, r) in check.Results)
        {
            bool listed = false;   // the repair list says it, with Undo (MainForm.Repairs.cs)
            if (r.MoveTo is { } to && !PathsEqual.Same(t.Path, to) && !_cfg.Targets.Any(o => PathsEqual.Same(o.Path, to))
                && !Repair.RepairLog.WasUndone("target:" + t.Path, t.Path + ">" + to))
            {
                string from = t.Path;
                t.Path = to;
                Repair.TargetRepair.NoteMove(t, from);
                listed = Repair.RepairPaths.Folder != null;
                moved = true;
            }
            if (r.Report is { } line && _emulatorNoted.Add(line))
            {
                Log(line, r.SwitchedOff.Count > 0 ? Tone.Warn : Tone.Info);
                if (!listed && (r.Updated != null || r.MoveTo != null)) Toast(r.SwitchedOff.Count > 0 ? Tone.Warn : Tone.Info, line);
            }
        }
        if (moved) { _cfg.Save(); RefreshTargets(); }
        return moved;
    }
}
