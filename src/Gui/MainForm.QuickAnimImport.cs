using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import;
using OotModStudio.Import.Anim;
using OotModStudio.Mods;
using OotModStudio.Preview.Animation;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// Characters and Models tabs: "Import animation…" adds the picked files straight to the selected character's
/// animation list - one file picker, no import window. Each clip is retargeted onto the character, added to its
/// animation set and written into a mod through <see cref="ModWrites"/>. The set is the one picked in the Models
/// tab's set list when it is the character's own, else the character's biggest (the Characters tab lists every set
/// and has no picker). The mod is the working mod, through WorkingModOrAsk: none yet makes
/// "&lt;character&gt; animations" (or, when a mod of that name is there already, the chip menu asks); when another
/// mod already has the copy of the set the game loads, it says so and asks which mod gets the animations (QuickImportModFlow).
/// A mod made for the import is switched on so the list uses it, said in one toast with Undo; how it went is a toast
/// too (Install, Details). The new clips show in the list (＋) at once and the first plays.
/// One import runs at a time: the buttons are off until it has finished.
public sealed partial class MainForm
{
    static string AnimFileFilter => $"Animations ({FileIdentification.AnimationPatterns})|{FileIdentification.AnimationPatterns}|All files|*.*";

    readonly List<Button> _quickImportButtons = [];
    bool _quickImporting;

    /// The "Import animation…" button of a tab; off while an import runs.
    Button QuickImportButton(string text, ClipView v)
    {
        var b = Btn(text, async (_, _) => await QuickImportAnimations(v));
        _quickImportButtons.Add(b);
        b.Disposed += (_, _) => _quickImportButtons.Remove(b);
        return b;
    }

    void SetQuickImporting(bool on)
    {
        _quickImporting = on;
        foreach (var b in _quickImportButtons) b.Enabled = !on;
    }

    /// The mod a quick import writes into, why (for the log), and whether it was made for this import (null: none
    /// chosen). The working mod through WorkingModOrAsk; QuickImportModFlow has the rules. The flow's own "Made X"
    /// toast is held back: the import says it once, when it is done, with Undo.
    async Task<(ModTarget Mod, string Why, bool Made)?> QuickImportMod(CatalogEntry who, AnimArchive? catalogSet)
    {
        // another mod's copy of the set would hide what is written anywhere else (or be hidden by it)
        var holder = catalogSet != null && Sets.FileOf(catalogSet) is { } have ? have.Mod : null;
        var flow = new QuickImportModFlow(
            () => WorkingMod,
            (what, newModName) => WorkingModOrAsk(what, newModName),
            (h, w) => AskSetHolder(who.DisplayName, h, w),
            name => _studio.Library.Mods.Any(m => m.Name.Equals(ModLibrary.SafeName(name), StringComparison.OrdinalIgnoreCase)));
        (ModTarget Mod, string Why)? chosen = null;
        var (_, made) = await HoldingMadeNews(Flow, async () => (chosen = await flow.Choose(who.DisplayName, holder))?.Mod, RefreshMods);
        return chosen is { } c ? (c.Mod, c.Why, made) : null;
    }

    /// The set the import adds to is already in <paramref name="holder"/>, not in the working mod: which gets the
    /// new animations? Asked with verbs on a FooterDialog (Confirm.Ask).
    QuickImportHolderAnswer AskSetHolder(string who, ModTarget holder, ModTarget? working)
    {
        string imported = LibraryModAt(holder.Root) is { IsImported: true } ? $" (“{holder.Name}” is an imported mod: this changes that package)" : "";
        string useHolder = $"Add to “{holder.Name}”";
        if (working == null)
        {
            string text = $"{who}'s animation set is in “{holder.Name}”, and the game uses that copy. Add the new animations to it{imported}, or choose another mod?";
            return Confirm.Ask(this, "Animation set in another mod", text, useHolder, "Choose another mod") switch
            {
                null => QuickImportHolderAnswer.Cancel,
                var a when a == useHolder => QuickImportHolderAnswer.UseHolder,
                _ => QuickImportHolderAnswer.UseWorking,
            };
        }
        string ask = $"{who}'s animation set is in “{holder.Name}”, and the game uses that copy. You're working on “{working.Name}”: " +
                     $"a copy there would hide “{holder.Name}”'s animations of this set, or be hidden by them (the load order decides).\r\n\r\n" +
                     $"Add the new animations to “{holder.Name}”{imported}, or to “{working.Name}” anyway?";
        string useWorking = $"Add to “{working.Name}” anyway";
        return Confirm.Ask(this, "Animation set in another mod", ask, useHolder, useWorking) switch
        {
            null => QuickImportHolderAnswer.Cancel,
            var a when a == useHolder => QuickImportHolderAnswer.UseHolder,
            _ => QuickImportHolderAnswer.UseWorking,
        };
    }

    async Task QuickImportAnimations(ClipView v, string[]? files = null)
    {
        if (_quickImporting) { Toast(Tone.Info, "An animation import is still running; wait for it to finish."); return; }
        if (v.Selected is not { } who) { Toast(Tone.Warn, "Pick a character first: the animation goes onto its skeleton and into its animation list."); return; }
        string? model = who.ModelPaths.FirstOrDefault(p => p.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase) && !p.Contains(".anim.", StringComparison.OrdinalIgnoreCase));
        if (model == null) { Toast(Tone.Warn, $"{who.DisplayName} has no model to put animations on."); return; }
        if (files == null)
        {
            using var d = new OpenFileDialog { Title = $"Animations for {who.DisplayName}", Multiselect = true, Filter = AnimFileFilter };
            if (d.ShowDialog(this) != DialogResult.OK) return;
            files = d.FileNames;
        }
        if (files.Length == 0) return;

        SetQuickImporting(true);
        try
        {
            // the set: the one picked in the list (Models tab) when it's the character's own, else its biggest
            // (Malon's first set by name holds only her bind pose; her 141 clips are in ..._Animation)
            var sets = AnimImporter.ArchivesFor(_studio, model);
            int ClipCount(string p) => _catalog?.Archives.FirstOrDefault(a => a.Path.Equals(p, StringComparison.OrdinalIgnoreCase))?.Clips.Count ?? 0;
            string? set = v.Clips.PickedSet is { } picked && sets.Contains(picked.Path) ? picked.Path : sets.OrderByDescending(ClipCount).FirstOrDefault();
            if (set == null) { Toast(Tone.Warn, $"{who.DisplayName} has no animation set of its own to add to."); return; }
            var catalogSet = _catalog?.Archives.FirstOrDefault(a => a.Path.Equals(set, StringComparison.OrdinalIgnoreCase));
            string setName = ShortArchive(Path.GetFileName(set).Split('.')[0]);

            bool hadWorking = WorkingMod != null;
            (ModTarget Mod, string Why, bool Made)? chosen;
            try { chosen = await QuickImportMod(who, catalogSet); }
            catch (Exception e) { Toast(Tone.Bad, $"Couldn't choose a mod for the animations: {e.Message}", new ToastAction("Details", () => OpenActivity())); return; }
            if (chosen == null) return;
            var mod = chosen.Value.Mod;
            // the set the character plays in that mod: a swap there plays a renamed copy of the game's set in its
            // place, and clips added to the game-path set would never play (as Swap animation… asks, PlayedSets)
            string writeSet = set;
            PlayedSets.Played played;
            try { played = await Task.Run(() => PlayedSets.For(_studio, mod.Root).Where(set, who.Actors)); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { played = PlayedSets.Played.AsIs(set); Log($"Couldn't read which set {who.DisplayName} plays in \"{mod.Name}\" ({e.Message}); adding to {setName}."); }
            if (played.Redirected)
            {
                if (ModdedRomfs.Override(mod.Root, played.Path) == null)
                {
                    Toast(Tone.Warn, $"{who.DisplayName} plays {ShortArchive(Path.GetFileName(played.Path).Split('.')[0])} in “{mod.Name}” instead of {setName}, and that set isn't in the mod, so the animations weren't added. Nothing was changed.");
                    return;
                }
                Log($"{who.DisplayName} plays {Path.GetFileName(played.Path)} in \"{mod.Name}\" in place of {setName} (a swap): the animations go into that set.");
                writeSet = played.Path;
            }
            Log($"Importing {files.Length} animation{(files.Length == 1 ? "" : "s")} into {who.DisplayName}'s {setName} in \"{mod.Name}\" ({chosen.Value.Why}).");
            // a mod made (or picked from the chip menu) for this import is switched on, so the list uses it
            Action? turnBackOff = !hadWorking ? SwitchedOnForAnimations(mod, v, set, say: !chosen.Value.Made) : null;

            // named after the file (an FBX's take is usually "Scene" or "Take 001"); a taken name gets _2, _3…
            var taken = new HashSet<string>((catalogSet?.Clips.Select(c => c.Name) ?? []).Concat(v.Clips.Rows.Where(c => c.Archive.Path == set).Select(c => c.Clip.Name)), StringComparer.Ordinal);
            int bar = BeginProgress("Animation");
            string? first = null;
            var added = new List<string>();
            var failed = new List<(string File, string Why)>();
            // one write session for the batch: each set is written whole; installs wait until the last one is
            using var writing = await OpenModWriteAsync(mod, $"the animation import into {setName}");
            for (int i = 0; i < files.Length; i++)
            {
                string f = files[i]; int at = i, count = files.Length;
                var prog = new SyncProgress<(double, string)>(p => UI(() => UpdateProgress(bar, "Animation", (at + p.Item1) / count, $"{Path.GetFileName(f)}: {p.Item2}")));
                string stem = AnimImporter.Sanitize(Path.GetFileNameWithoutExtension(f)), clipName = stem;
                for (int n = 2; taken.Contains(clipName); n++) clipName = $"{stem}_{n}";
                taken.Add(clipName);   // two files of the same name in one batch get two names
                try
                {
                    var r = await Task.Run(() =>
                    {
                        var q = new AnimImportRequest
                        {
                            Source = f, TargetModel = model, TargetArchive = writeSet, Name = clipName,
                            // other games' rest poses differ (Skyrim's above all): follow the source's limbs
                            MatchRestPose = f.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase),
                        };
                        // built on the mod's copy of the set (its earlier imports stay), then written back into it
                        var res = AnimImporter.Build(_studio, q, mod.Root, prog);
                        AnimImporter.Write(_studio, res, writeSet, mod);
                        return res;
                    });
                    first ??= r.Clip.Name;
                    added.Add(r.Clip.Name);
                    Log($"Added {r.Clip.Name} ({r.Loaded.FrameCount} frames) to {who.DisplayName}'s {setName} in \"{mod.Name}\"{(r.Stretch > ClipHealth.Threshold ? $" (stretches the model by up to {r.Stretch:P0})" : "")}");
                    // the list shows the mod's set straight away (no background read)
                    if (catalogSet != null && r.WrittenTo != null) Sets.RememberFile(catalogSet, r.WrittenTo, r.Archive);
                }
                catch (Exception e)
                {
                    failed.Add((Path.GetFileName(f), e.Message));
                    Log($"Couldn't import {Path.GetFileName(f)}: {e.Message}", Tone.Bad);
                }
            }
            writing.Commit();   // every file is whole (a failed one wrote nothing)
            UpdateProgress(bar, "Animation", 1, first != null ? "done" : "failed");
            bool on = _studio.Library.Mods.Any(m => m.Enabled && PathsEqual.Same(m.Folder, mod.Root));
            if (first != null)
            {
                Log("  " + AnimImportNote);
                RefreshMods();
                v.Clips.Refill();
                // select (and so play) the first new clip
                v.Clips.Select(r => r.Clip.Name == first && r.Archive.Path == set);
            }
            var (tone, text, actions) = QuickImportToast(who.DisplayName, setName, mod.Name, added, failed, on, () => _ = InstallClicked(), () => OpenActivity());
            Toast(tone, text, actions);
            if (chosen.Value.Made) SayMadeForAnimations(mod, v, set, switchedOn: turnBackOff != null);
        }
        finally { SetQuickImporting(false); }
    }

    /// Switches <paramref name="mod"/> on when it is a library mod that is off, so the list uses its animations;
    /// with <paramref name="say"/>, a toast with Undo says so. Returns how to turn it off again (null: nothing switched).
    Action? SwitchedOnForAnimations(ModTarget mod, ClipView v, string set, bool say)
    {
        if (LibraryModAt(mod.Root) is not { Enabled: false } lib) return null;
        lib.Enabled = true;
        SaveLibraryList();
        Log($"Switched \"{lib.Name}\" on, so its animations are used.");
        void Off()
        {
            if (LibraryModAt(mod.Root) is not { Enabled: true } now) return;
            now.Enabled = false;
            SaveLibraryList();
            Sets.Forget(set);
            Winners.Invalidate();
            RefreshMods();
            if (v.Selected != null) v.Clips.Refill();
            Toast(Tone.Info, $"“{now.Info.Name}” is off again: its animations aren't used until it's on.");
        }
        if (say)
        {
            var (tone, text, actions) = SwitchedOnToast(lib.Info.Name, Off);
            Toast(tone, text, actions);
        }
        return Off;
    }

    /// The one toast for a mod made for an import: made, (switched on,) you're working on it, with [Undo] (the mod
    /// is put aside, animations and all, and no mod is worked on) and [Change mod].
    void SayMadeForAnimations(ModTarget made, ClipView v, string set, bool switchedOn)
    {
        var (tone, text, actions) = MadeForAnimationsToast(made.Name, switchedOn,
            () =>
            {
                UndoNewSwapMod(null, made);
                Sets.Forget(set);
                Winners.Invalidate();
                if (v.Selected != null) v.Clips.Refill();
            },
            () => _ = PickWorkingMod("Work on which mod?"));
        Toast(tone, text, actions);
    }

    /// The toast for a mod made for imported animations.
    internal static (Tone Tone, string Text, ToastAction[] Actions) MadeForAnimationsToast(string name, bool switchedOn, Action undo, Action change) =>
        (Tone.Good, $"Made \"{name}\"{(switchedOn ? " and switched it on" : "")}: you're working on it now.", [new ToastAction("Undo", undo), new ToastAction("Change mod", change)]);

    /// The toast for a mod switched on so imported animations are used, with Undo (off again).
    internal static (Tone Tone, string Text, ToastAction[] Actions) SwitchedOnToast(string modName, Action undo) =>
        (Tone.Info, $"Switched “{modName}” on, so its animations are used.", [new ToastAction("Undo", undo)]);

    /// How a quick import went, as one toast: Good when every file was added, Warn when some were, Bad when none
    /// were. [Install] when the mod is on and something was added; [Details] opens Activity.
    internal static (Tone Tone, string Text, ToastAction[] Actions) QuickImportToast(string who, string setName, string modName,
        IReadOnlyList<string> added, IReadOnlyList<(string File, string Why)> failed, bool modOn, Action install, Action details)
    {
        static string And(IReadOnlyList<string> names) => names.Count switch
        {
            0 => "",
            1 => names[0],
            <= 4 => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
            _ => $"{string.Join(", ", names.Take(3))} and {names.Count - 3} more",
        };
        string Failures() => string.Join("; ", failed.Take(3).Select(f => $"{f.File}: {f.Why.TrimEnd('.')}")) + (failed.Count > 3 ? $"; and {failed.Count - 3} more" : "") + ".";
        var actions = new List<ToastAction>();
        if (added.Count == 0)
        {
            string text = failed.Count == 1 ? $"Couldn't import {failed[0].File} into “{modName}”: {failed[0].Why.TrimEnd('.')}."
                : $"Couldn't import {failed.Count} animations into “{modName}”: {Failures()}";
            return (Tone.Bad, text, [new ToastAction("Details", details)]);
        }
        string done = $"Added {And(added)} to {who}'s {setName} set in “{modName}”.";
        if (failed.Count > 0) done += " Couldn't import " + Failures();
        if (modOn) { done += failed.Count > 0 ? "" : $" Install to use {(added.Count == 1 ? "it" : "them")} in the game."; actions.Add(new ToastAction("Install", install)); }
        else done += $" “{modName}” is off: switch it on to use {(added.Count == 1 ? "it" : "them")}.";
        actions.Add(new ToastAction("Details", details));
        return (failed.Count > 0 ? Tone.Warn : Tone.Good, done, [.. actions]);
    }

    /// A clip under a new name plays only where a sequence names it: where to go for that.
    const string AnimImportNote = "A new animation plays in a schedule once a sequence names it: on the Schedules tab, pick the character, open Imported in Storage and use New node (it binds the animation to a spare sequence).";

    /// A small button opening the full Import animation window (clip choice, rest-pose and loop options, HKX skeleton,
    /// Convert HKX to FBX / Blend).
    Button AnimImportOptionsButton(Func<string?> model) => Btn("Options…", (_, _) => OpenAnimationImport(model()));

    /// The two "clear imports" buttons under an animation list: the selected character's imported animations, and
    /// every character's.
    Control[] ClearAnimImportButtons(ClipView v)
    {
        var one = Btn("Clear this character's imports…", async (_, _) => await ClearAnimImports(v, everyone: false));
        var all = Btn("Clear all imports…", async (_, _) => await ClearAnimImports(v, everyone: true));
        var tips = Ui.Tips;   // the window's own tooltip (disposed with it)
        tips.SetToolTip(one, "Removes every imported animation of the selected character from your mods, so it plays the game's animations again. Each removed file is backed up in its mod first.");
        tips.SetToolTip(all, "Removes the imported animations of every character from your mods. Each removed file is backed up in its mod first.");
        return [one, all];
    }

    bool _clearingImports;

    /// Removes the mods' copies of animation sets that have imports in them: the selected character's sets, or every
    /// character's. Asks first (with verbs), naming each mod and set; every removed file is backed up in its mod
    /// (.backups). Finding and removing run in the background; how it went is a toast.
    async Task ClearAnimImports(ClipView v, bool everyone)
    {
        if (_clearingImports) return;
        if (_quickImporting) { Toast(Tone.Info, "An animation import is still running; clear the imports when it has finished."); return; }
        List<string>? only = null;
        string whose = "every character";
        if (!everyone)
        {
            if (v.Selected is not { } who) { Toast(Tone.Warn, "Pick a character first: its imported animations are the ones cleared."); return; }
            string? model = who.ModelPaths.FirstOrDefault(p => p.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase) && !p.Contains(".anim.", StringComparison.OrdinalIgnoreCase));
            if (model == null) { Toast(Tone.Info, $"{who.DisplayName} has no model, so it has no animation sets of its own."); return; }
            only = AnimImporter.ArchivesFor(_studio, model);
            whose = who.DisplayName;
            if (only.Count == 0) { Toast(Tone.Info, $"{who.DisplayName} has no animation set of its own, so nothing was imported for it."); return; }
        }
        _clearingImports = true;
        try
        {
            List<ImportedSet> found;
            try { found = await Task.Run(() => AnimImports.Find(_studio, AnimImports.Mods(_studio), only)); }
            catch (Exception e) { Toast(Tone.Bad, "Couldn't look for imported animations: " + e.Message); return; }
            if (found.Count == 0) { Toast(Tone.Info, $"No imported animations for {whose} in your mods."); return; }

            string text = AnimImports.ClearPrompt(whose, found);
            if (Confirm.Ask(this, "Clear imported animations", text, "Clear them") == null) return;

            List<AnimImports.Cleared> cleared; List<(ImportedSet Set, string Why)> failed;
            // the sets of several mods are removed: one session for any mod; installs wait until it is done
            using (var writing = await OpenModWriteAsync(null, "clearing the imported animations"))
            {
                try { (cleared, failed) = await Task.Run(() => { var c = AnimImports.Clear(found, out var f); return (c, f); }); writing.Commit(); }
                catch (Exception e) { writing.Fail(); Toast(Tone.Bad, "Couldn't clear the imported animations: " + e.Message, new ToastAction("Details", () => OpenActivity())); return; }
            }
            foreach (var c in cleared) Log($"Cleared {c.Set.Describe()} (backup: {c.Backup})");
            foreach (var (set, why) in failed) Log($"Couldn't clear {set.Mod}'s {Path.GetFileName(set.RomfsPath)}: {why}", Tone.Bad);
            // the lists forget what those files held
            foreach (var c in cleared) Sets.Forget(c.Set.RomfsPath);
            Winners.Invalidate();   // the files were removed outside ModWrites
            RefreshMods();
            foreach (var view in new ClipView[] { _chars, _items, _modelAnims }) if (view.Selected != null) view.Clips.Refill();
            bool install = cleared.Any(c => _studio.Library.Mods.Any(m => m.Enabled && m.Name == c.Set.Mod));
            var (tone, said, actions) = ClearedImportsToast(whose, cleared.Count, failed.Count, install, () => _ = InstallClicked(), () => OpenActivity());
            Toast(tone, said, actions);
        }
        finally { _clearingImports = false; }
    }

    /// How clearing imported animations went: Good (all cleared), Warn (some couldn't be), Bad (none could), with
    /// [Install] when a mod that is on changed and [Details] when something failed.
    internal static (Tone Tone, string Text, ToastAction[] Actions) ClearedImportsToast(string whose, int cleared, int failed, bool modOn, Action install, Action details)
    {
        string sets(int n) => n == 1 ? "1 set" : $"{n} sets";
        var actions = new List<ToastAction>();
        if (cleared > 0 && modOn) actions.Add(new ToastAction("Install", install));
        if (failed > 0) actions.Add(new ToastAction("Details", details));
        if (cleared == 0) return (Tone.Bad, $"Couldn't clear the imported animations of {whose}: {sets(failed)} couldn't be removed.", [.. actions]);
        string text = $"Cleared the imported animations of {whose}: {sets(cleared)} back to the game's." +
                      (failed > 0 ? $" {sets(failed)} couldn't be cleared." : "") + (modOn ? " Install so the game drops them too." : "");
        return (failed > 0 ? Tone.Warn : Tone.Good, text, [.. actions]);
    }
}

/// What to do when the animation set a quick import adds to is already in another mod than the working mod.
internal enum QuickImportHolderAnswer { Cancel, UseHolder, UseWorking }

/// Which mod a quick animation import writes into, apart from the window so it can be tested:
/// - the working mod, through WorkingModOrAsk (<paramref name="orAsk"/>: an imported working mod asks there once);
/// - when another mod has the copy of the set the game loads (<c>holder</c>), it says so and asks
///   (<paramref name="askHolder"/>): that mod (the working mod stays as it is), the working mod anyway (or another mod
///   with none), or nothing;
/// - with no working mod, "&lt;character&gt; animations" is made through WorkingModOrAsk; when a mod of that name is
///   there already the chip menu asks (it lists that mod), so an existing mod is never taken over by itself.
internal sealed class QuickImportModFlow(Func<ModTarget?> working, Func<string, string?, Task<ModTarget?>> orAsk,
    Func<ModTarget, ModTarget?, QuickImportHolderAnswer> askHolder, Func<string, bool> nameTaken)
{
    /// The mod for <paramref name="who"/>'s imported animations and why (null: the user backed out).
    public async Task<(ModTarget Mod, string Why)?> Choose(string who, ModTarget? holder)
    {
        var w = working();
        if (holder != null && (w == null || !PathsEqual.Same(holder.Root, w.Root)))
        {
            switch (askHolder(holder, w))
            {
                case QuickImportHolderAnswer.UseHolder: return (holder, "it has the copy of this set the game loads");
                case QuickImportHolderAnswer.Cancel: return null;
            }
        }
        string name = $"{who} animations";
        string? newName = w == null && nameTaken(name) ? null : name;
        var into = await orAsk($"{who}'s imported animations", newName);
        if (into == null) return null;
        string why = w != null && PathsEqual.Same(into.Root, w.Root) ? "it is your working mod" : w == null && newName != null ? "a new mod for them" : "you chose it";
        return (into, why);
    }
}
