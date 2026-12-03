using OotModStudio.Catalog;
using OotModStudio.Gui.Schedule;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Anim;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// Characters › Animations: "Swap animation…" replaces the animation highlighted in Base animations, for that
/// character's set, in the working mod; "Restore the game's animation" puts one replaced clip back. Both are on
/// the buttons over the list, in the row's right-click menu and (the swap) in the Ctrl+K palette.
/// The rules are <see cref="ClipSwap"/>'s (what is offered, when it is refused, the restore); the retarget and the
/// write are <see cref="AnimImporter"/>'s, inside a write session, backed up as every import is. Only the motion
/// changes: the clip keeps its name, its place in the set and its loop setting. Which set is written is
/// <see cref="PlayedSets"/>' answer: the set the character plays, a swap's copy when a swap redirects it.
public sealed partial class MainForm
{
    internal const string SwapAnimationText = "Swap animation…", RestoreAnimationText = "Restore the game's animation";

    bool _clipSwapping;
    readonly List<Action> _clipSwapSync = [];

    /// Tests: stands in for showing the chooser (drive it, then answer as its buttons would).
    internal Func<ClipSwapDialog, DialogResult>? ClipSwapDialogForTests { get; set; }

    /// The two buttons over a character's animation list. Swap is on with a base animation highlighted; Restore
    /// with a replaced one (marked ⇄).
    Control[] ClipSwapButtons(CatalogView v)
    {
        // (the lists' PlayedCopy, a swap's copy of a set where the swapped character plays it, is set in the Sets
        // initializer in MainForm.Catalog.cs)
        var swap = Btn(SwapAnimationText, async (_, _) => await SwapAnimation(v));
        var restore = Btn(RestoreAnimationText, async (_, _) => await RestoreAnimation(v));
        var tips = Ui.Tips;
        tips.SetToolTip(swap, "Replaces the animation highlighted in Base animations with another one (the game's, an imported one, or a file) in your working mod. Only the motion changes.");
        tips.SetToolTip(restore, "Puts the highlighted replaced animation (marked ⇄) back to the game's in your working mod. The mod's other animations stay; the previous copy is backed up.");
        void Sync()
        {
            var clip = v.Clips.SelectedBase;
            swap.Enabled = !_clipSwapping && clip != null;
            restore.Enabled = !_clipSwapping && clip != null && v.Clips.ReplacedBy(clip) != null;
        }
        v.Clips.SelectionChanged += Sync;
        _clipSwapSync.Add(Sync);
        swap.Disposed += (_, _) => { v.Clips.SelectionChanged -= Sync; _clipSwapSync.Remove(Sync); };
        v.Clips.ContextRequested += (clip, at, where) =>
        {
            bool isBase = !_clipSwapping && v.Clips.SelectedBase == clip;
            Popup(Menu((SwapAnimationText, isBase ? () => _ = SwapAnimation(v) : null),
                       (RestoreAnimationText, isBase && v.Clips.ReplacedBy(clip) != null ? () => _ = RestoreAnimation(v) : null),
                       (ExportAnimationText, () => _ = ExportAnimation(v)),
                       ("-", null),
                       ("Copy game name", () => CopyText($"{clip.Archive.Path} · {clip.Clip.Name}"))), at, where);
        };
        Sync();
        return [swap, restore];
    }

    void SetClipSwapping(bool on)
    {
        _clipSwapping = on;
        foreach (var sync in _clipSwapSync.ToArray()) sync();
    }

    /// A swap or a restore that isn't made: why, in the status line (and the Activity log); nothing was written.
    void RefuseClipSwap(string why)
    {
        Toast(Tone.Warn, why);
        _status.Text = why;
    }

    // ------------------------------------------------------------------ the set the character plays

    /// The set a character (<paramref name="actors"/>: its actors) plays in place of <paramref name="gameSet"/> in the load order (the working
    /// mod's copy of an actor's pack first, switched on or not, as the previews show it). Reads packs: pool thread.
    PlayedSets.Played PlayedInLoadOrder(IEnumerable<string> actors, string gameSet) =>
        PlayedSets.InLoadOrder(actors, gameSet, actor =>
            Winners.Winner(ResourcePaths.ActorPack(actor), workshopFirst: true) is { } hit ? PlayedSets.For(_studio, hit.Mod.Root) : null);

    // the lists' answer (ModSets.PlayedCopy): per set, worked out once per version of the load order in the
    // background, from the set's owners' actors; unknown (null) until then, and the lists fill again once a copy is found
    readonly object _playedGate = new();
    int _playedVersion = -1;
    readonly Dictionary<string, Task<string?>> _played = new(StringComparer.Ordinal);

    LoadOrderFiles.Hit? PlayedCopyOf(AnimArchive set)
    {
        if (_studio.Vanilla == null || _catalog is not { } catalog || set.Owners.Count == 0) return null;
        int version = Winners.Version;
        Task<string?> t;
        lock (_playedGate)
        {
            if (version != _playedVersion) { _played.Clear(); _playedVersion = version; }
            if (!_played.TryGetValue(set.Path, out t!))
            {
                var owners = set.Owners.ToHashSet(StringComparer.OrdinalIgnoreCase);
                _played[set.Path] = t = Task.Run(() =>
                {
                    var actors = catalog.Entries.Where(e => owners.Contains(e.Id)).SelectMany(e => e.Actors).ToList();
                    var p = actors.Count == 0 ? null : PlayedInLoadOrder(actors, set.Path);
                    return p is { Redirected: true } ? p.Path : null;
                });
                t.ContinueWith(done => { if (done.IsCompletedSuccessfully && done.Result != null) UI(() => Sets.RaiseChanged()); }, TaskScheduler.Default);
            }
        }
        return t.IsCompletedSuccessfully && t.Result is { } played ? Winners.Winner(played, workshopFirst: true) : null;
    }

    /// The character's set and model, the working mod, and the set the character plays there, when a swap or a
    /// restore of <paramref name="clip"/> can be made; else it is refused (said in the status line) and null is
    /// returned. The played set and its holder are worked out off the UI thread (they read actor packs).
    async Task<(CatalogEntry Who, ModTarget Mod, string Model, PlayedSets.Played Played)?> ClipSwapTarget(CatalogView v, ClipRef clip)
    {
        if (v.Selected is not { } who) { RefuseClipSwap("Pick a character first, then highlight one of its Base animations."); return null; }
        var working = WorkingMod;
        bool hasDump = _studio.Vanilla != null && _catalog != null;
        if (ClipSwap.WhyNot(hasDump, working, null, who.DisplayName, clip.Archive.Name) is { } why) { RefuseClipSwap(why); return null; }
        if (ClipSwap.ModelPath(who) is not { } model) { RefuseClipSwap($"{who.DisplayName} has no model to put animations on. Nothing was changed."); return null; }
        _ = Winners;   // the load-order index is made here, on the UI thread, before the pool thread reads it
        var (played, holder) = await Task.Run(() =>
        {
            var p = PlayedInLoadOrder(who.Actors, clip.Archive.Path);
            return (p, Winners.Winner(p.Path, workshopFirst: true)?.Mod);
        });
        if (played.Redirected && holder == null)
        { RefuseClipSwap(ClipSwap.NoPlayedCopyText(who.DisplayName, played)); return null; }
        if (ClipSwap.WhyNot(hasDump, working, holder, who.DisplayName, clip.Archive.Name) is { } no) { RefuseClipSwap(no); return null; }
        return (who, working!, model, played);
    }

    // ------------------------------------------------------------------ the swap

    /// "Swap animation…": the chooser for the highlighted base animation; the picked animation plays on the
    /// character first, and Replace writes it over the clip in the set the character plays in the working mod.
    async Task SwapAnimation(CatalogView v)
    {
        if (_clipSwapping) return;
        if (v.Clips.SelectedBase is not { } clip) { RefuseClipSwap(v.Selected == null ? "Pick a character first, then highlight one of its Base animations." : ClipSwap.NoClipText); return; }
        SetClipSwapping(true);
        try
        {
            if (await ClipSwapTarget(v, clip) is not (var who, var working, var model, var played)) return;
            var catalog = _catalog!;
            string name = clip.Clip.Name;
            var actors = who.Actors.ToList();

            // the chooser's rows off the UI thread: every character's sets (the catalog's, in memory), and the load
            // order's copies of hers (the index of the mods' files may be read again)
            var (game, held, others) = await Task.Run(() => (
                ClipSwap.GameChoices(catalog, who, clip),
                catalog.ArchivesFor(who).Select(a => (Set: a, Hit: Sets.FileOf(a))).Where(h => h.Hit != null).ToList(),
                ClipSwap.AlsoPlaysFor(catalog, clip.Archive, who)));
            var imported = ClipSwap.ImportedChoices(who, held.SelectMany(h => Sets.ClipsOf(h.Set, true).Where(Sets.IsImported).Select(r => (r, h.Hit!.File, h.Hit.Mod.Name))));

            DialogResult answer;
            ClipSwap.Choice? ready;
            AnimImportResult? result;
            using (var d = new ClipSwapDialog(name, who.DisplayName, working.Name, game, imported, others))
            {
                d.Preview = async (c, token) =>
                {
                    AnimImportResult r;
                    // built on the set the character plays in the working mod (its other imports stay), below normal
                    // priority; nothing is written here. A build for a row no longer highlighted is cancelled.
                    try { r = await Task.Run(() => { using (Throttle.Lowered()) return ClipSwap.Build(_studio, model, clip, c, working, actors, token); }, token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception e) { return new ClipSwapDialog.Built(false, $"{c.Clip} can't be put on {who.DisplayName}: {e.Message}"); }
                    if (ClipSwap.WhyNotRetargeted(r, c.Clip, who.DisplayName) is { } no) return new ClipSwapDialog.Built(false, no);
                    return new ClipSwapDialog.Built(true, ClipSwap.NotesText(r), r);
                };
                // only the highlighted row's preview plays, and only while the chooser is open
                d.Play = (c, built) =>
                {
                    if (built is AnimImportResult r && v.Selected == who)
                        v.Player.PlayClip(r.Loaded, $"Preview: {name} replaced with {c.Plays}. Nothing is written yet.", clip.Archive.Cutscene != null);
                };
                answer = ClipSwapDialogForTests?.Invoke(d) ?? d.ShowDialog(this);
                ready = d.Ready;
                result = d.ReadyResult as AnimImportResult;
                if (d.FromFile) answer = DialogResult.Retry;
            }

            if (answer == DialogResult.Retry)
            {
                await ReplayClip(v, clip);
                if (PickFile(AnimFileFilter) is { } file) OpenClipSwapImport(model, clip, file, played.Path);
                return;
            }
            if (answer != DialogResult.OK || ready == null || result == null)
            {
                await ReplayClip(v, clip);   // the preview goes back to the animation as it is
                return;
            }

            ModWriteSession writing;
            try { writing = await OpenModWriteAsync(working, $"the animation swap of {name}"); }
            catch (ModWriteRefusedException e) { RefuseClipSwap(e.Message); await ReplayClip(v, clip); return; }
            string? unrecorded;
            using (writing)
            {
                try
                {
                    unrecorded = await Task.Run(() => ClipSwap.Write(_studio, result, working));
                    writing.Commit();
                }
                catch (Exception e)
                {
                    writing.Fail();
                    RefuseClipSwap($"{name} wasn't replaced: {e.Message}");
                    await ReplayClip(v, clip);
                    return;
                }
            }
            // the lists show the mod's set at once, with the mark (a clip the record doesn't name gets none)
            if (result.WrittenTo != null) Sets.RememberFile(clip.Archive, result.WrittenTo, result.Archive);
            if (unrecorded == null) Sets.MarkReplaced(clip.Archive, name, working.Name, ready.Plays);
            Winners.Invalidate();
            RefreshMods();
            Sets.RaiseChanged();
            await ReplayClip(v, clip);
            bool on = _studio.Library.Mods.Any(m => m.Enabled && PathsEqual.Same(m.Folder, working.Root));
            var (tone, text, actions) = ClipSwappedToast(name, ready.Plays, who.DisplayName, working.Name, others.Count, on, v.UseMods, () => _ = InstallClicked(), played);
            Log($"Replaced {name} of {Path.GetFileName(played.Path).Split('.')[0]} with {ready.Plays} in \"{working.Name}\"{(result.BackedUp != null ? $" (previous copy backed up to {result.BackedUp})" : "")}. {ClipSwap.NotesText(result)}");
            Toast(tone, text, actions);
            _status.Text = text;
            if (unrecorded != null)
            {
                Log($"{name} was replaced, but the record of it wasn't written: {unrecorded}");
                Toast(Tone.Warn, $"{name} was replaced, but it won't show as replaced (⇄): {unrecorded}");
            }
        }
        finally { SetClipSwapping(false); }
    }

    /// What is said after a swap: what the clip plays now and where, who else it changed for, and what is next.
    /// <paramref name="played"/>: the set written; a swap's copy is named, with what re-copies it.
    internal static (Tone Tone, string Text, ToastAction[] Actions) ClipSwappedToast(string clip, string plays, string who, string mod, int alsoFor, bool modOn, bool modsShown, Action install, PlayedSets.Played? played = null)
    {
        string text = $"{clip} now plays {plays} for {who} in “{mod}”." +
                      (played is { Redirected: true } ? " " + ClipSwap.WrittenToCopyText(who, played) : "") +
                      (alsoFor > 0 ? $" The set is shared: it changed for {alsoFor} other character{(alsoFor == 1 ? "" : "s")} too." : "") +
                      (modsShown ? "" : " Turn on Show modded models to see it here.") +
                      (modOn ? " Install to use it in the game." : $" “{mod}” is off: switch it on to use it.");
        return (Tone.Good, text, modOn ? [new ToastAction("Install", install)] : []);
    }

    /// Highlights the clip again, which plays it as the list has it now (the replaced motion, or the game's).
    async Task ReplayClip(CatalogView v, ClipRef clip)
    {
        bool Same(ClipRef r) => r.Archive.Path == clip.Archive.Path && r.Clip.Name == clip.Clip.Name;
        if (v.Clips.Selected is { } now && Same(now)) await v.Player.Play(now, v.UseMods);
        else v.Clips.Select(Same);
    }

    /// "From a file…": the Import animation window for <paramref name="file"/>, set to replace the clip in the set
    /// the character plays (<paramref name="setPath"/>: a swap's copy, else the clip's own set). When it writes, the
    /// lists read the mod's set again (and mark the clip).
    internal AnimImportForm OpenClipSwapImport(string model, ClipRef clip, string file, string? setPath = null)
    {
        var f = new AnimImportForm(_studio, () => string.IsNullOrWhiteSpace(_cfg.ModRoot) ? null : _cfg.ModRoot, s => UI(() => Log(s)), model, file,
                                   new AnimImportForm.ReplacePreset(setPath ?? clip.Archive.Path, clip.Clip.Name, clip.Clip.Loop));
        f.Wrote += (written, _, _) => UI(() =>
        {
            Winners.Invalidate();
            Sets.FileChanged(written);
            RefreshMods();
        });
        f.Show(this);
        return f;
    }

    // ------------------------------------------------------------------ the restore

    /// "Restore the game's animation": the highlighted replaced clip goes back to the game's in the working mod's
    /// copy of the set it plays (the copy is removed when nothing else in it differs from the game's, never when it
    /// is a swap's copy), with a backup.
    async Task RestoreAnimation(CatalogView v)
    {
        if (_clipSwapping) return;
        if (v.Clips.SelectedBase is not { } clip) { RefuseClipSwap("Highlight a replaced animation (marked ⇄) in Base animations first."); return; }
        string name = clip.Clip.Name;
        if (v.Clips.ReplacedBy(clip) == null) { RefuseClipSwap($"{name} is the game's own animation already: nothing to restore."); return; }

        SetClipSwapping(true);
        try
        {
            if (await ClipSwapTarget(v, clip) is not (var who, var working, _, _)) return;
            var actors = who.Actors.ToList();
            ClipSwap.Restored res;
            ModWriteSession writing;
            try { writing = await OpenModWriteAsync(working, $"restoring the game's {name}"); }
            catch (ModWriteRefusedException e) { RefuseClipSwap(e.Message); return; }
            using (writing)
            {
                try
                {
                    res = await Task.Run(() => ClipSwap.Restore(_studio, working, clip.Archive.Path, name, actors));
                    writing.Commit();
                }
                catch (Exception e)
                {
                    writing.Fail();
                    RefuseClipSwap($"{name} wasn't restored: {e.Message}");
                    return;
                }
            }
            Winners.Invalidate();
            if (res.RemovedSet) Sets.Forget(clip.Archive.Path);
            else
            {
                Sets.MarkReplaced(clip.Archive, name, null);
                if (res.File != null) Sets.FileChanged(res.File);   // read again: the game's clip is back in it
            }
            RefreshMods();
            Sets.RaiseChanged();
            await ReplayClip(v, clip);
            bool on = _studio.Library.Mods.Any(m => m.Enabled && PathsEqual.Same(m.Folder, working.Root));
            var (tone, text, actions) = ClipRestoredToast(name, who.DisplayName, working.Name, CatalogRules.ShortArchive(clip.Archive.Name), res.RemovedSet, on, () => _ = InstallClicked());
            Log($"Restored the game's {name} of {clip.Archive.Name} in \"{working.Name}\"{(res.Backup != null ? $" (previous copy backed up to {res.Backup})" : "")}.");
            Toast(tone, text, actions);
            _status.Text = text;
        }
        finally { SetClipSwapping(false); }
    }

    /// What is said after a restore.
    internal static (Tone Tone, string Text, ToastAction[] Actions) ClipRestoredToast(string clip, string who, string mod, string setName, bool removedSet, bool modOn, Action install)
    {
        string text = $"{clip} is the game's animation again for {who} in “{mod}”." +
                      (removedSet ? $" Nothing else in its copy of {setName} differed from the game's, so the copy was removed." : " The mod's other animations are kept.") +
                      " The previous copy is in the mod's backups." + (modOn ? " Install so the game follows." : "");
        return (Tone.Good, text, modOn ? [new ToastAction("Install", install)] : []);
    }
}
