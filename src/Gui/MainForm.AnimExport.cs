using OotModStudio.Catalog;
using OotModStudio.Export.Anim;

namespace OotModStudio.Gui;

/// "Export animation…" (Characters, Items and Models, at the animation list, and in its right-click menu): the clips
/// listed for what the preview shows, written as the preview plays them (<see cref="AnimExport"/>).
public sealed partial class MainForm
{
    internal const string ExportAnimationText = "Export animation…";

    /// Tests: stands in for showing the window.
    internal Action<AnimExportDialog>? AnimExportDialogForTests { get; set; }

    Button ExportAnimationButton(ClipView v)
    {
        var b = Btn(ExportAnimationText, async (_, _) => await ExportAnimation(v));
        Ui.Tip(b, "Saves animations to a folder: as .glb for Blender and other 3D programs, or as the game's own animation file.");
        return b;
    }

    async Task ExportAnimation(ClipView v)
    {
        if (v.Selected is not { } who || _catalog is not { } catalog || _studio.Vanilla == null)
        {
            _status.Text = _studio.Vanilla == null ? "Set the game dump in Settings first." : "Pick a character or item first, then export its animations.";
            return;
        }
        bool mods = v.UseMods;
        // what the preview shows, played its way; without a 3D view, the character's own model
        var model = v.Player.Model;
        var playback = v.Player.Playback;
        if (model == null)
        {
            model = (await LoadCatalogModel(who, mods)).Model;
            if (model == null || v.Selected != who) return;
            playback = ClipPlayback.For(model, null, ClipPlayback.IsPlayer(who));
        }
        AnimExportDialog.Row Row(ClipRef r) => new(new AnimExportClip(r.Archive.Path, r.Clip.Name, r.Archive.Cutscene != null), r.Clip.Frames, r.Clip.Loop,
            Sets.IsImported(r) ? "＋" : v.Clips.ReplacedBy(r) != null ? ClipList.ReplacedMark : "");
        var archives = catalog.ArchivesFor(who).Where(a => a.Clips.Count > 0).GroupBy(a => a.Path).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var rows = archives.Values.SelectMany(a => Sets.ClipsOf(a, mods)).Select(Row).Distinct().ToList();
        if (rows.Count == 0) { _status.Text = $"{who.DisplayName} has no animations."; return; }
        var picked = v.Clips.Selected is { } s ? rows.Find(r => r.Clip.SetPath == s.Archive.Path && r.Clip.Clip == s.Clip.Name) : null;

        _ = Winners;   // the load-order index is made here, on the UI thread, before the pool thread reads it
        var sets = Sets;
        var source = new AnimExportSource
        {
            Model = model,
            ReadSet = path => (mods ? sets.FileOf(archives[path]) : null) is { } hit ? File.ReadAllBytes(hit.File)
                : _studio.Vanilla?.Read(path) ?? throw new FileNotFoundException($"{path} isn't in the game dump."),
            Unpack = (d, p) => _studio.Game.Decompress(d, p),
            Bind = playback.Bind,
            Textures = CreateTextureLibrary(rel => mods ? Winners.Winner(rel, workshopFirst: true)?.File : null),   // full size, whatever the preview's light mode says
        };
        using var dialog = new AnimExportDialog(who.DisplayName, rows, picked, _cfg.AnimExportFolder, (clips, o, progress, cancel) =>
        {
            var r = AnimExport.Run(source, clips, o, progress, cancel);
            UI(() => { Log($"Exported {r.Files.Count:N0} animation file(s) of {who.DisplayName} to {o.Folder}{(r.Cancelled ? " (cancelled)" : "")}."); foreach (var n in r.Notes) Log("  " + n); });
            return r;
        });
        dialog.FolderChosen = f => { if (_cfg.AnimExportFolder != f) { _cfg.AnimExportFolder = f; _cfg.Save(); } };
        if (AnimExportDialogForTests is { } test) test(dialog);
        else dialog.ShowDialog(this);
    }
}
