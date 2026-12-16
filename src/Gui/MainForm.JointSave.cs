using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Anim;
using OotModStudio.Mods;
using OotModStudio.Preview.Render;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// Saving the skeleton editor's joint edits from the Models and Files tabs' previews into the working mod:
/// into the animation on screen or every animation of its set (JointClipBake: plays exactly what the preview shows), or
/// into the model's shape (JointModelBake: every animation shows it). The import window has no save of its own: its moves
/// are the built skeleton's.
public sealed partial class MainForm
{
    JointSaveHost JointSaves(ModelViewport vp) => new()
    {
        Clip = () => JointView(vp)?.Player.Current?.Clip.Name,
        Mod = () => WorkingMod?.Name,
        Save = kind => SaveJoints(vp, kind),
        Say = text => { _status.Text = text; Log(text); },
    };

    /// The clip view a preview belongs to (null: one without animations).
    ClipView? JointView(ModelViewport vp) =>
        ReferenceEquals(_charsView?.Viewport, vp) ? _charsView : ReferenceEquals(_itemsView?.Viewport, vp) ? _itemsView : ReferenceEquals(_modelViewport, vp) ? _modelAnimsView : null;

    void RefuseJointSave(string why) { Toast(Tone.Warn, why); _status.Text = why; }

    internal async Task SaveJoints(ModelViewport vp, JointSaveKind kind)
    {
        if (vp.Model is not { } model || vp.JointEdits.IsEmpty) { RefuseJointSave("No joint has been edited yet: drag one in the preview first."); return; }
        if (JointView(vp) is not { } v) { RefuseJointSave("Open this model in the Models tab to save joint edits."); return; }
        if (v.Player.Retargeted) { RefuseJointSave("This is another character's body (“Play on”). Set Play on back to this character to save joint edits."); return; }
        if (kind == JointSaveKind.Model) await SaveJointsToModel(vp, v, model);
        else await SaveJointsToClips(vp, v, model, kind == JointSaveKind.AnimationSet);
    }

    async Task SaveJointsToClips(ModelViewport vp, ClipView v, Preview.PreviewModel model, bool wholeSet)
    {
        if (v.Player.Current is not { } clip) { RefuseJointSave("Play an animation first: the joint edits are saved into it."); return; }
        if (await ClipSwapTarget(v, clip) is not (var who, var working, _, var played)) return;
        // a swapped model plays the character's clips retargeted: the clip belongs to the character's own skeleton, gives the
        // swap its turns only, and the joints keep the swap's own places
        bool swapped = v.Player.Playback is { Mode: ClipPlayback.Kind.Swapped, Skeleton: not null } && clip.Archive.Cutscene == null;
        var skeleton = swapped ? v.Player.Playback.Skeleton! : model;
        var missing = new List<string>();
        var edits = vp.JointEdits.For(model, skeleton, moves: !swapped, missing);
        bool movesLeft = swapped && vp.JointEdits.HasMoves;
        string name = clip.Clip.Name;
        if (edits.IsEmpty)
        {
            RefuseJointSave(movesLeft ? $"{who.DisplayName} is a swapped model here: the game keeps its joints in place and takes only turns from an animation. Save the moves into the model's shape instead."
                                      : "None of the edited joints is in the skeleton this animation is made for. Nothing was changed.");
            return;
        }
        var notes = new List<string>();
        if (missing.Count > 0) notes.Add($"left out, not in the animation's skeleton: {string.Join(", ", missing)}");
        JointSave.Clips? built;
        _status.Text = $"Saving joint edits into {(wholeSet ? "the set" : name)}…";
        try { built = await Task.Run(() => JointSave.BuildClips(_studio, working, played.Path, wholeSet ? null : name, skeleton, edits, c => ClipPlayer.JointKey(clip.Archive.Path, c), notes)); }
        catch (Exception e) when (e is not OutOfMemoryException) { RefuseJointSave($"The joint edits weren't saved: {e.Message}"); return; }
        if (built == null) { RefuseJointSave($"The joint edits don't change {(wholeSet ? "any animation of the set" : name)}, so nothing was written.{(notes.Count > 0 ? " " + string.Join("; ", notes) + "." : "")}"); return; }

        ModWrite written; string? unrecorded;
        ModWriteSession writing;
        try { writing = await OpenModWriteAsync(working, $"the joint edits of {name}"); }
        catch (ModWriteRefusedException e) { RefuseJointSave(e.Message); return; }
        using (writing)
        {
            try { (written, unrecorded) = await Task.Run(() => JointSave.Write(_studio, working, built)); writing.Commit(); }
            catch (Exception e) when (e is not OutOfMemoryException) { writing.Fail(); RefuseJointSave($"The joint edits weren't saved: {e.Message}"); return; }
        }
        Sets.RememberFile(clip.Archive, written.File, built.Archive);
        if (unrecorded == null) foreach (var c in built.Names) Sets.MarkReplaced(clip.Archive, c, working.Name, JointSave.Plays);
        Winners.Invalidate();
        RefreshMods();
        Sets.RaiseChanged();
        // what was saved is in the animation now: the preview layer lets go of it (else it would show twice)
        if (ReferenceEquals(vp.Model, model))
        {
            if (movesLeft) vp.JointEdits.KeepMoves(); else vp.JointEdits.Clear();
            vp.RefreshJoints();
            await ReplayClip(v, clip);
        }
        string what = wholeSet ? $"{built.Names.Count} animations of {CatalogRules.ShortArchive(clip.Archive.Name)}" : name;
        string text = $"Joint edits saved into {what} for {who.DisplayName} in “{working.Name}”." + After(working, v) +
                      (movesLeft ? " The moves are still here, not saved: a swapped model takes only turns from an animation. Save them into the model's shape." : "");
        Toast(notes.Count > 0 || movesLeft ? Tone.Warn : Tone.Good, text);
        _status.Text = text;
        foreach (var n in notes) Log("  " + n);
        if (written.Backup != null) Log($"  previous copy backed up to {written.Backup}");
        if (unrecorded != null) Toast(Tone.Warn, $"The animation was saved, but it won't show as replaced (⇄): {unrecorded}");
    }

    string After(ModTarget working, ClipView v)
    {
        bool on = _studio.Library.Mods.Any(m => m.Enabled && PathsEqual.Same(m.Folder, working.Root));
        return (v.UseMods ? "" : " Turn on Show modded models to see it here.") + (on ? " Install to use it in the game." : $" “{working.Name}” is off: switch it on to use it.");
    }

    async Task SaveJointsToModel(ModelViewport vp, ClipView v, Preview.PreviewModel model)
    {
        if (vp.JointEdits.AllEdits.Count == 0) { RefuseJointSave("Only edits made for every frame can go into the model. This one is for a single frame: save it into the animation."); return; }
        if (WorkingMod is not { } working) { RefuseJointSave(ClipSwap.NoWorkingModText); return; }
        if (_studio.Vanilla == null) { RefuseJointSave(ClipSwap.NoDumpText); return; }

        // the file the preview shows: whose copy, and its romfs path
        string path; string? owner = null, ownerRoot = null;
        var cat = v as CatalogView; var file = cat == null ? Selected().FirstOrDefault() : null;
        if (cat?.Selected is { } who)
        {
            path = CatalogRules.ModelPath(who)!;
            if (v.UseMods)
            {
                _ = Winners;   // made on this thread, read on the pool
                var swap = await Task.Run(() => SwappedModel(who));
                foreach (var p in swap != null ? [swap] : who.ModelPaths.Where(p => p.EndsWith(".zs", StringComparison.Ordinal)))
                    if (Winners.Winner(p, workshopFirst: true) is { } hit) { path = p; owner = hit.Mod.Name; ownerRoot = hit.Mod.Root; break; }
                if (swap != null) path = swap;
            }
        }
        else if (file != null)
        {
            path = file.RomfsPath;
            if (file.DiskPath != null && !PathsEqual.Same(file.DiskPath, working.FileFor(path))) { owner = ShortName(file.Source.Description); ownerRoot = ""; }
        }
        else { RefuseJointSave("Pick a model first."); return; }
        if (ownerRoot != null && !PathsEqual.Same(ownerRoot.Length > 0 ? ownerRoot : "?", working.Root))
        { RefuseJointSave($"This model comes from “{owner}”. Make that mod your working mod to save joint edits into it. Nothing was changed."); return; }

        var notes = new List<string>();
        List<(string Path, byte[] Plain)> files;
        _status.Text = "Saving joint edits into the model…";
        var edits = vp.JointEdits;
        try { files = await Task.Run(() => JointSave.BuildModel(_studio, working, path, model, edits, notes)); }
        catch (Exception e) when (e is not OutOfMemoryException) { RefuseJointSave($"The joint edits weren't saved: {e.Message}"); return; }
        if (files.Count == 0) { RefuseJointSave($"The joint edits can't be written into this model: {string.Join("; ", notes)}. Nothing was changed."); return; }

        ModWriteSession writing;
        try { writing = await OpenModWriteAsync(working, "joint edits"); }
        catch (ModWriteRefusedException e) { RefuseJointSave(e.Message); return; }
        using (writing)
        {
            try
            {
                var written = await Task.Run(() => files.Select(f => ModWrites.Write(_studio, working, f.Path, f.Plain)).ToList());
                writing.Commit();
                foreach (var w in written) Log($"  wrote {w.RomfsPath}{(w.Backup != null ? $" (previous copy backed up to {w.Backup})" : "")}");
            }
            catch (Exception e) when (e is not OutOfMemoryException) { writing.Fail(); RefuseJointSave($"The joint edits weren't saved: {e.Message}"); return; }
        }
        Winners.Invalidate();
        RefreshMods();
        if (ReferenceEquals(vp.Model, model))
        {
            vp.JointEdits.KeepFrames();
            vp.RefreshJoints();
            var playing = v.Player.Current;
            if (cat?.Selected is { } shown) { await SelectCatalogEntry(cat, shown); if (playing != null) await ReplayClip(cat, playing); }
            else if (file != null) await PreviewSelectedModel();
        }
        string text = $"Joint edits saved into the model's shape in “{working.Name}”." + After(working, v);
        Toast(notes.Count > 0 ? Tone.Warn : Tone.Good, text + (notes.Count > 0 ? " " + string.Join("; ", notes) + "." : ""));
        _status.Text = text;
    }
}
