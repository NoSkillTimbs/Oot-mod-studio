using OotModStudio.Workspace;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// ↻ on every mod, and for the whole library: finds the files the models were made from and makes them all again with this
/// version of the app, with the choices each was made with.
public sealed partial class MainForm
{
    Button? _reimportAll;
    bool _reimporting, _reimportStop;

    /// The library toolbar's ↻ All.
    Button ReimportAllButton(Button like)
    {
        var b = AllModsButton("↻ All", "Reimport the models of every mod", like);
        Ui.Tip(b, "Finds the files your models were made from and reimports them all with this version of the app. You see the list first.");
        b.Click += async (_, _) => { if (_reimporting) { _reimportStop = true; Say("Reimporting stops after the model it is on."); } else await Reimport(_studio.Library.Mods); };
        return b;
    }

    /// A button of the toolbar's second row: as wide as its half of the row, as high as <paramref name="like"/>.
    static Button AllModsButton(string text, string name, Button like)
    {
        var b = new Button { Text = text, AutoSize = false, Anchor = AnchorStyles.Left | AnchorStyles.Right, Padding = Padding.Empty, AccessibleName = name };
        void Fit() { if (b.Height != like.Height) b.Height = like.Height; }
        b.Resize += (_, _) => Fit(); like.SizeChanged += (_, _) => Fit(); Fit();
        return b;
    }

    /// Finds the sources, shows the list, and makes the ticked models again one after the other.
    async Task Reimport(IReadOnlyList<LibraryMod> mods)
    {
        if (_reimporting) { Say("Models are being reimported already."); return; }
        _reimporting = true; _reimportStop = false;
        try
        {
            var who = mods.Select(m => (m.Name, m.Folder)).ToList();
            async Task<List<ReimportPlan.Item>?> Look()
            {
                List<ReimportPlan.Item>? found = null; List<string> folders = [.. _cfg.SourceFolders, .. _cfg.ModelSources]; string library = _studio.Library.Root;
                await _jobs.Run("reimport:look", "Looking for the source files", async job => found = await Task.Run(() => ReimportPlan.Of(who, folders, library, job.AsProgress(), shown: ReimportPlan.ShownBy(_studio))), new JobOptions(Terminal: true, Cancellable: false));
                return found;
            }
            if (await Look() is not { } items || IsDisposed) return;
            if (items.Count == 0) { Toast(Tone.Info, mods.Count == 1 ? $"{mods[0].Name} has no models that were imported or swapped here, so there's nothing to reimport." : "None of your mods has models that were imported or swapped here."); return; }
            using var d = new ReimportDialog(items, NameOfModel, PickSourceFor, async _ =>
            {
                if (PickFolder("Folder to look in for the model files") is not { } f) return null;
                if (!_cfg.SourceFolders.Contains(f, StringComparer.OrdinalIgnoreCase)) { _cfg.SourceFolders.Add(f); _cfg.Save(); }
                return await Look();
            });
            if (d.ShowDialog(this) != DialogResult.OK) return;
            await RunReimport(d.Picked);
        }
        finally { _reimporting = false; if (_reimportAll != null) _reimportAll.Text = "↻ All"; }
    }

    async Task RunReimport(IReadOnlyList<ReimportPlan.Item> items)
    {
        int done = 0, failed = 0, at = 0; var made = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase); var bad = new List<string>();
        foreach (var x in items)
        {
            if (_reimportStop || IsDisposed) break;
            at++; if (_reimportAll != null) _reimportAll.Text = $"Stop ({at}/{items.Count})";
            if (_studio.Library.Mods.FirstOrDefault(m => PathsEqual.Same(m.Folder, x.Folder)) is not { } mod) { failed++; bad.Add(x.Mod); continue; }
            var files = made.TryGetValue(x.Folder, out var f) ? f : made[x.Folder] = new(StringComparer.OrdinalIgnoreCase);
            if (files.Contains(x.Target)) { done++; continue; }   // a swap made this one along with another
            bool ok = false;
            try { ok = await RebuildModel(mod, x.Target, x.Settings, null, x.Source, files); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException) { Log($"  {x.Target}: {e.Message}", Tone.Warn); }
            if (ok) done++; else { failed++; bad.Add($"{x.Mod}: {NameOfModel(x.Target)}"); }
        }
        if (IsDisposed) return;
        _studio.Library.Reload(); RefreshMods();
        string said = $"{done} of {items.Count} model{(items.Count == 1 ? "" : "s")} reimported." + (failed > 0 ? $" Not reimported: {string.Join(", ", bad.Take(3))}{(bad.Count > 3 ? $" and {bad.Count - 3} more" : "")}; Activity says why." : "")
            + (_reimportStop && at < items.Count ? " Stopped as you asked; the rest are as they were." : "");
        bool on = done > 0 && _studio.Library.Mods.Any(m => m.Enabled && items.Any(x => PathsEqual.Same(m.Folder, x.Folder)));
        Toast(failed > 0 ? Tone.Warn : Tone.Good, said + (on ? " Install (Ctrl+I) to try them in the game." : ""));
    }

    /// "King Zora" for "Model/Npc_Zora_ZU_KingZora.Npc_Zora_ZU_KingZora.bfres.zs".
    string NameOfModel(string target)
    {
        string[] n = Path.GetFileName(target).Split('.'); string id = n.Length > 1 ? n[1] : n[0];
        string on = id.StartsWith("Swap_", StringComparison.Ordinal) ? id["Swap_".Length..] : id, who = _catalog?.Get(on)?.DisplayName ?? on.Replace('_', ' ');
        return on == n[0] ? who : $"{who} (as {_catalog?.Get(n[0])?.DisplayName ?? n[0].Replace('_', ' ')})";
    }

    string? PickSourceFor(ReimportPlan.Item x)
    {
        // several files fit: start where the first of them is
        using var d = new OpenFileDialog { Title = $"The file {NameOfModel(x.Target)} in {x.Mod} was made from", CheckFileExists = true, Filter = "Model files|" + FileIdentification.ModelPatterns + "|All files|*.*" };
        string? near = x.Source?.Choices.FirstOrDefault() ?? x.Settings?.Source; if (near != null && Path.GetDirectoryName(near) is { } dir && Directory.Exists(dir)) d.InitialDirectory = dir;
        return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
    }
}
