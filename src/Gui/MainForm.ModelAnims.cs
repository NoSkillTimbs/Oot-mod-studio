using OotModStudio.Catalog;
using OotModStudio.Models;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

/// Models tab: test the selected model with its character's game animations, like the Characters tab, and import new
/// ones. The clips are the catalog character's whose model this file replaces (a mod's Player_Child plays Young Link's),
/// played on the model as it is in the file, so a modded or imported model is checked with the animations the game
/// will give it. The same player and list as the Characters tab (<see cref="ClipPlayer"/>, <see cref="ClipList"/>).
public sealed partial class MainForm
{
    ClipView? _modelAnimsView;
    ClipView _modelAnims => _modelAnimsView ??= new() { Player = new ClipPlayer(_clipHost), Clips = NewClipList(fill: false, setPicker: true) };

    /// The animations section under the Models tab's file list: animation set, search, clips, Import animation.
    Control ModelAnimationsPanel()
    {
        var v = _modelAnims;
        v.Clips.Picked += async r => await v.Player.Play(r);
        v.Player.Measured += v.Clips.Measured;
        v.Player.PlayRequested += () =>
        {
            if (v.Clips.SelectFirst()) return;   // selecting plays it
            Log(v.Selected == null ? "Pick a character model in the list first (its game animations play on it)." : "No animations listed for this model (try another animation set).");
        };

        // compact: it shares the left panel with the file list
        v.Player.Note.Height = 20; v.Player.Note.AutoEllipsis = true;
        var panel = new Panel { Dock = DockStyle.Bottom, AutoSize = true };
        var import = QuickImportButton("Import animation (FBX / glTF / Blend / HKX)…", v);   // straight into the list
        var tips = Ui.Tips;   // the window's own tooltip (disposed with it), not one of its own per call
        tips.SetToolTip(import, "Puts an animation from another game or Blender onto the selected model's character and into a mod. You can also drop an .hkx file onto the window.");
        tips.SetToolTip(v.Clips.List, "The selected model's game animations, played on it (a mod's model plays the character it replaces). Click one, or ▶ under the preview.");
        Stack(panel, Heading("Animations"), v.Clips.SetPick!, v.Clips.Search, v.Clips.Box, v.Player.Note, v.Player.HairNote, FoldingRow(import).More(AnimImportOptionsButton(SelectedCharacterModel), ExportAnimationButton(v)).More(ClearAnimImportButtons(v)));
        return panel;
    }

    /// Play / pause, scrub, frame, speed and loop along the bottom of the Models tab's preview (as in Characters).
    void AddModelPlayerBar()
    {
        _modelFrame.Controls.Add(_modelAnims.Player.Bar);
        _modelFrame.BottomReserve = 38;
        _modelFrame.Hints = "";   // the play bar takes the bottom edge (the drag/zoom hints are the same as everywhere)
    }

    /// The selected Models-tab file when it is a character model (not an animation, skeleton or .mc file), else null.
    string? SelectedCharacterModel()
    {
        var sel = Selected().FirstOrDefault();
        return sel is { Kind: ModelKind.Model } && sel.RomfsPath.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase) && !sel.RomfsPath.Contains(".anim.") ? sel.RomfsPath : null;
    }

    /// After the Models tab shows a model: its character's animations, ready to play on it.
    void SetModelAnimations(ModelEntry e, PreviewModel? model)
    {
        var v = _modelAnims;
        v.Player.Attach(_modelViewport);
        v.Selected = model == null || _catalog == null ? null
            : _catalog.Entries.FirstOrDefault(c => c.Kind == CatalogKind.Character && c.ModelPaths.Any(p => p.Equals(e.RomfsPath, StringComparison.OrdinalIgnoreCase)))
              ?? _catalog.Entries.FirstOrDefault(c => c.ModelPaths.Any(p => p.Equals(e.RomfsPath, StringComparison.OrdinalIgnoreCase)));
        // a mod's file moves with that mod's cloth, the game's with the game's
        string? mod = e.DiskPath != null && e.Source is FolderSource fs ? fs.Root : null;
        var who = v.Selected is { Kind: CatalogKind.Character } c0 ? c0.Actors : null;
        v.Player.Show(model, v.UseMods, cloth: who == null ? null : () => Preview.Animation.GameClothPlayer.Files(who, p => Mods.ModdedRomfs.Read(_studio, p, mod)?.Plain));   // stops the clip of the previous model and drops one still loading for it
        v.Player.Note.Text = v.Selected == null ? (model == null ? "" : "No game animations for this model.") : $"{v.Selected.DisplayName}'s animations.";
        v.Clips.Search.Text = "";
        v.Clips.Show(v.Selected, model, model, v.UseMods);
    }
}
