using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import;
using OotModStudio.Import.Source;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;
using ModelSwap = OotModStudio.Import.Swap.ModelSwap;

namespace OotModStudio.Gui;

/// Opening the model import screen (<see cref="ImportScreen"/>, over an <see cref="ImportSession"/>): from a file,
/// a dropped file the mod keeps a copy of, or another game character's model (Swap). And the Swap panel's work:
/// what a source does when picked (preview, Resolve), the swap into the working
/// mod (a new one made, no dialog, when there is none), its result card, and the fit through the import screen.
public sealed partial class MainForm
{
    /// Opens the import screen for a model file. Returns what the user built (null: nothing).
    /// <param name="sourceFile">The file read (for a drop, the copy the mod keeps under &lt;mod&gt;\source).</param>
    /// <param name="intoMod">The mod to build into; null: the working mod (the screen asks with its menu when there is none).</param>
    /// <param name="original">The user's own file when <paramref name="sourceFile"/> is a copy of it: that one is
    /// watched for saves.</param>
    /// <param name="preloaded">A source already read (a game model swapped in); <paramref name="sourceFile"/> is then its name.</param>
    /// <param name="showCard">The build's result card is shown by ShowResult (false: the caller shows it, the Swap panel).</param>
    async Task<ImportScreen.BuildResult?> OpenImportScreen(string sourceFile, string? targetId = null, LibraryMod? intoMod = null, SourceModel? preloaded = null, string? originRomfs = null, string? original = null, bool showCard = true)
    {
        if (_catalog == null) { Toast(Tone.Info, "The characters are still being read from the game dump; try again in a few seconds."); return null; }
        if (!_studio.EnsureExternalStrings()) { NeedSetup(SetupItem.GameDump, "Set your game dump first: the import screen reads the characters from it."); return null; }
        // a ModLoader64 .pak opened or dropped on the screen: the model inside it (the user picks one of several)
        if (preloaded == null && Import.Source.N64.Ml64Pak.IsPak(sourceFile))
        {
            if (await UnpackPakModel(sourceFile) is not { } unpacked) return null;
            sourceFile = unpacked; original = null;
        }
        var stages = new ImportSession.GameStages(_studio);

        // ---- read the source once (terminal progress bar)
        ImportSession session;
        if (preloaded != null) session = new ImportSession(stages, sourceFile, preloaded, fromFile: false);
        else
        {
            Log($"Reading {Path.GetFileName(sourceFile)}…");
            int bar = BeginProgress("Import");
            var progress = new SyncProgress<(double, string)>(p => UI(() => UpdateProgress(bar, "Import", p.Item1 * 0.5, p.Item2)));
            try { session = await Task.Run(() => ImportSession.Open(stages, sourceFile, original, progress)); }
            catch (Exception e)
            {
                UpdateProgress(bar, "Import", 0, "failed");
                // a file with only animations in it: imported as an animation instead (the animation import says what it did)
                if (ModelImporter.IsAnimationOnly(e) is { })
                {
                    Log($"{Path.GetFileName(sourceFile)} holds only animations: importing it as an animation.");
                    await ImportAnimationFile(original ?? sourceFile);
                    return null;
                }
                Log($"Couldn't read {Path.GetFileName(sourceFile)}: {e.Message}");
                Toast(Tone.Bad, $"Couldn't read {Path.GetFileName(sourceFile)}: {e.Message}", new ToastAction("Details", () => OpenActivity()));
                return null;
            }
            UpdateProgress(bar, "Import", 0.5, $"{session.Source.TriangleCount:N0} triangles, {session.Source.Bones.Count} bones");
        }

        var target = ImportScreen.DefaultTarget(_catalog, session.Source, sourceFile, targetId, _chars.Selected);
        // the working mod, unless the caller named one (a drop into a mod)
        var mod = intoMod != null ? ModWrites.For(_studio, intoMod.Folder) : WorkingMod;
        string? dropped, keepTarget;
        ImportScreen.BuildResult? result;
        // the screen builds into the mod while it is open: installs and the install check wait until it has closed;
        // closed without a build, an install asked for meanwhile doesn't run (a build may have failed part way).
        // For any mod: the screen can make a new one and build into it ("New mod…").
        using (var writing = await OpenModWriteAsync(null, $"the import of {Path.GetFileName(sourceFile)}"))
        using (var f = new ImportScreen(new ImportHost(this), session, Path.GetFileName(sourceFile), preloaded != null, target, mod, originRomfs))
        {
            f.ShowDialog(this);
            dropped = f.DroppedFile; keepTarget = f.TargetId; result = f.Result;
            if (result == null) writing.Fail(); else writing.Commit();
        }   // disposing releases the 3D view and everything the screen held
        if (dropped != null) return await OpenImportScreen(dropped, keepTarget, intoMod, showCard: showCard);
        if (result != null && showCard) ShowResult(result.Card(changesWaiting: result.ModOn));
        return result;
    }

    /// The window's services for the import screen.
    sealed class ImportHost(MainForm form) : IImportHost
    {
        public Studio Studio => form._studio;
        public GameCatalog Catalog => form._catalog!;
        public void Log(string text) => form.Log(text);
        public int BeginProgress(string label) => form.BeginProgress(label);
        public void UpdateProgress(int bar, string label, double fraction, string item) => form.UpdateProgress(bar, label, fraction, item);
        public ModelViewport? CreateViewport(PreviewFrame frame) => form.CreateViewport(frame);
        public Task ShowInViewport(ModelViewport viewport, PreviewModel? model) => form.ShowInViewport(viewport, model, null);
        public ITextureSource GameTextures => form.Textures;
        public Task<AnimationArchive?> LoadSet(AnimArchive set) => form.LoadArchive(set);
        /// No blocking chooser: the working mod (null when there is none; the screen asks through AskForModAsync).
        public ModTarget? AskForMod(string question) => form.WorkingMod;

        /// "New mod…" in the screen: with no working mod, the working mod's way (a mod of that name, no dialog);
        /// with one, a new mod all the same (that is what was picked), which becomes the working mod.
        public async Task<ModTarget?> AskForModAsync(string newModName)
        {
            string name = SwapPanel.FreeName(newModName, form._studio.Library.Mods.Select(m => m.Name));
            if (form.WorkingMod == null) return await form.WorkingModOrAsk(newModName, name);
            try
            {
                var made = form._studio.Library.Create(name);
                form.Log($"Created mod {made.Name}");
                form.SetWorkingMod(made.Folder);
                form.RefreshMods();
                form.Toast(Tone.Good, $"Made \"{made.Name}\": you're working on it now.");
                return ModWrites.For(form._studio, made.Folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                form.Toast(Tone.Warn, $"Couldn't make the mod “{name}”: {e.Message}");
                return null;
            }
        }
        public void ModsChanged() => form.ModFilesChanged();
        public Task Reinstall() => form.DeployNow();
    }

    /// Runs one step that follows a write that worked (refreshing the lists, reloading the preview). The files are
    /// written, so a step that fails is only logged: it must never reach the user as the write having failed.
    internal static async Task AfterWrite(Func<Task> step, string what, Action<string> log)
    {
        try { await step(); }
        catch (Exception e) { log($"  The files are written, but {what} didn't work: {e.Message}"); }
    }

    /// After a mod's files changed: the load order is read again, and the Mods list and the Characters and Items
    /// lists' gold "modded" marks follow (RefreshMods leaves the catalog alone).
    void ModFilesChanged()
    {
        Winners.Invalidate();
        RefreshMods();
        RefillCatalogLists([_charsView, _itemsView], FillCatalogList, Log);
        if (_charsView is { Swap: not null } cv) { SyncSwapWorkingMod(cv); FillSwapSources(cv); }   // "in your mods"
        if (_itemsView is { Swap: not null } iv) FillItemSwapSources(iv);
    }

    /// Refills each list that is built (a tab not opened yet has none and fills when it is). One that fails is only
    /// logged and the others still refill: this runs after a write that worked.
    internal static void RefillCatalogLists<T>(IEnumerable<T?> views, Action<T> fill, Action<string> log) where T : class
    {
        foreach (var v in views)
        {
            if (v == null) continue;
            try { fill(v); }
            catch (Exception e) { log($"  Couldn't refresh the list's \"modded\" marks: {e.Message}"); }
        }
    }

    /// Logs what a swap wrote, per target.
    void LogSwap(CatalogEntry source, CatalogEntry target, ModelSwap.Request req, string modName, List<ModelSwap.Done> done)
    {
        int written = done.Sum(d => d.Result.Written.Count);
        Log(req.OntoPlayer
            ? $"{source.DisplayName} is now {target.DisplayName} in \"{modName}\": {written} files written, keeping {source.DisplayName}'s own model and cloth; Link's animations play through the game's retargeting."
            : $"{target.DisplayName} now shows {source.DisplayName}'s own model in \"{modName}\" ({written} files): its textures and colours are the game's own; {target.DisplayName}'s animations play through the game's retargeting.");
        foreach (var (p, r, problems) in done)
        {
            string pad = req.OntoPlayer ? "  " : "    ";
            if (!req.OntoPlayer) Log($"  {p.TargetActor}: {r.Written.Count} files{(r.Unchanged.Count > 0 ? $" ({r.Unchanged.Count} already as they should be)" : "")}{(p.AddedBones.Count > 0 ? $", {p.AddedBones.Count} bone(s) added" : "")}{(p.Cutscenes.Count > 0 ? $", {p.Cutscenes.Count} cutscene archive(s) retargeted" : "")}");
            foreach (var n in r.Notes) Log(pad + n);
            foreach (var w in r.Warnings) Log(pad + "warning: " + w);
            foreach (var x in problems) Log(pad + "problem: " + x);
        }
    }

    LibraryMod? LibraryModAt(ModTarget? mod) =>
        mod == null ? null : _studio.Library.Mods.FirstOrDefault(m => Path.GetFullPath(m.Folder).Equals(Path.GetFullPath(mod.Root), StringComparison.OrdinalIgnoreCase));

    // ================================================================== the Swap panel (Characters › Swap model)

    /// The working mod's name and state on the panel's footer, and the names a new mod must not take.
    void SyncSwapWorkingMod(CatalogView v)
    {
        if (v.Swap is not { } panel) return;
        var wm = WorkingMod;
        var lib = LibraryModAt(wm);
        panel.SetWorkingMod(wm?.Name, lib?.Enabled == true, lib?.IsImported == true);
        panel.NewModNameFor = (s, t) => SwapPanel.NewModName(s, t, _studio.Library.Mods.Select(m => m.Name));
        SyncModelRestore(v);   // the "Restore the game's model" line for this character and mod (MainForm.RestoreModel.cs)
    }

    /// The characters a model can come from: skinned characters with a packed model file.
    List<CatalogEntry> SwapCandidates() =>
        _catalog!.Entries.Where(e => e.Kind == CatalogKind.Character && e.Skinned && e.ModelPaths.Any(p => p.EndsWith(".zs")))
            .OrderBy(e => CatalogRules.CharacterGroup(e)).ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

    /// The panel's sources for the selected character: ranked by fit (SwapFit), "in your mods" from the load order,
    /// and onto Link the ones that can't become him greyed with the reason ("checking…" until the actors are read).
    void FillSwapSources(CatalogView v)
    {
        if (v.Swap is not { } panel) return;
        var target = v.Selected;
        bool hasDump = _studio.Vanilla != null;
        panel.SetTarget(target?.DisplayName, target != null && ModelSwap.IsPlayer(target.Id), hasDump);
        SyncSwapWorkingMod(v);
        if (_catalog == null || target == null) { panel.SetSources([]); return; }
        bool player = ModelSwap.IsPlayer(target.Id);
        Func<CatalogEntry, string?> unusable = _ => null;
        if (player)
        {
            var (index, pending) = v.SwapIndex.Get((target.Id, _studio.Vanilla), () => _studio.Vanilla != null ? ActorIndex.ForAsync(_studio) : null,
                a => UI(a), () => FillSwapSources(v));
            if (index != null) unusable = e => SwapSourceList.PlayerUnusable(index, e, target.Id, target.DisplayName);
            else if (pending) unusable = e => SwapSourceList.PlayerUnusable(null, e, target.Id, target.DisplayName);
            // the actors couldn't be read: nothing is greyed, and the swap says why when it is tried
        }
        string tname = target.DisplayName;
        var ranked = Import.Check.SwapFit.Rank(_catalog, target, SwapCandidates());
        // the game has look-alikes ("Hylian Man 001" four times): each says where it is, else its model
        var which = SwapSourceList.TellApart(ranked.Select(f => f.Entry), PlacedRegion);
        // one look at the load order for the whole list (each Winner call used to check the index again)
        LoadOrderFiles.View? winners;
        try { winners = Winners.Snapshot(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { winners = null; }
        var rows = ranked
            .Select(f => new SwapSource(f.Entry, f.Entry.DisplayName, f.Good, SwapSourceList.FitLine(f, tname), InYourMods(f.Entry, winners), unusable(f.Entry), which.GetValueOrDefault(f.Entry), RegionOrType(f.Entry)))
            .ToList();
        panel.SetSources(rows);
    }

    /// One of the user's mods that are on changes this character's model.
    static bool InYourMods(CatalogEntry e, LoadOrderFiles.View? winners)
    {
        if (winners == null) return false;
        try { return e.ModelPaths.Any(p => p.EndsWith(".zs", StringComparison.Ordinal) && winners.Winner(p) != null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// A source was picked: the centre previews it ("Ruto → onto Malon") and Resolve works out, for this source
    /// only, whether it is the swap itself or a fit (the button says "Checking…" meanwhile).
    async Task SwapSourcePicked(CatalogView v, SwapSource? s)
    {
        if (v.Swap is not { } panel) return;
        int gen = ++v.SwapGen;
        v.SwapReq = null;
        v.SwapRoute = SwapRoute.None;
        var target = v.Selected;
        if (s == null || target == null) { panel.SetRoute(SwapRoute.None); await RestoreTargetPreview(v); return; }
        if (panel.Visible) _ = PreviewSwapSource(v, s.Entry, target, gen);
        if (_studio.Vanilla == null) { panel.SetRoute(SwapRoute.None); return; }
        if (s.Entry.ModelPaths.FirstOrDefault(p => p.EndsWith(".zs")) is not { } rp) { panel.SetRoute(SwapRoute.Refused, $"{s.Name} has no model file to swap in"); return; }
        panel.SetRoute(SwapRoute.Checking);
        try
        {
            var index = await ActorIndex.ForAsync(_studio);
            var req = await Task.Run(() => ModelSwap.Resolve(index, s.Entry.Id, rp, target.Id, target.ModelPaths.FirstOrDefault(p => p.EndsWith(".zs"))));
            if (gen != v.SwapGen) return;   // another source (or character) was picked meanwhile
            v.SwapReq = req;
            // onto Link it is always the swap: fitting a game model onto his skeleton renders as a glowing blob in game
            v.SwapRoute = req.CanSwap ? SwapRoute.Direct : ModelSwap.IsPlayer(target.Id) ? SwapRoute.Refused : SwapRoute.Fit;
            panel.SetRoute(v.SwapRoute, v.SwapRoute == SwapRoute.Refused ? $"Can't become {target.DisplayName}: no game character wears this model" : null);
        }
        catch (Exception e)
        {
            if (gen != v.SwapGen) return;
            Log($"Couldn't read the game's actors: {e.Message}");
            v.SwapRoute = ModelSwap.IsPlayer(target.Id) ? SwapRoute.Refused : SwapRoute.Fit;   // the import screen still works without them
            panel.SetRoute(v.SwapRoute, v.SwapRoute == SwapRoute.Refused ? $"The game's characters couldn't be read ({e.Message})" : null);
        }
    }

    /// The picked source in the centre, as the game has it, titled "Ruto → onto Malon".
    async Task PreviewSwapSource(CatalogView v, CatalogEntry source, CatalogEntry target, int gen)
    {
        v.Viewport ??= CreateViewport(v.Frame);
        if (v.Viewport == null) return;
        var (model, _) = await LoadCatalogModel(source, useMods: false);
        if (gen != v.SwapGen || v.Selected != target || v.Swap is not { Visible: true }) return;
        if (!v.SwapPreviewing) RememberShownTarget(v);   // put back as it is on the flip back (RestoreTargetPreview)
        v.SwapPreviewing = true;
        v.Player.SetPlaying(false);
        v.Viewport.Attachments.Clear();
        v.Frame.Title = $"{source.DisplayName} → onto {target.DisplayName}";
        v.Frame.Description = model != null
            ? $"{source.DisplayName}'s own model: {model.Meshes.Sum(x => x.Indices.Length / 3):N0} triangles · {model.Bones.Count} bones"
            : $"{source.DisplayName}'s model couldn't be read for the preview.";
        // the source's own (game) textures: through the texture set the centre already uses when no enabled mod
        // replaces any of them (the same pixels), since switching sets makes the view upload every texture again
        bool keepSet = model != null && ScopeOfViewport(v.Viewport) == LoadOrderScope && NoModdedTextures(model);
        await ShowInViewport(v.Viewport, model, null, () => gen == v.SwapGen && v.Selected == target && v.Swap is { Visible: true }, loadOrderTextures: keepSet);
    }

    /// What the centre showed for the selected character when a swap source replaced it: put back as it was on the
    /// flip back to Animations, instead of selecting the character again (loading, the clip list, the equipment).
    sealed record ShownTarget(CatalogEntry Entry, PreviewModel Model, PreviewModel? Own, List<Attachment> Attachments, List<string> Hidden,
                              string Title, string Description, bool LoadOrderTextures, string Key);
    readonly Dictionary<CatalogView, ShownTarget> _shownTargets = [];

    /// Everything the shown target depends on: when any changed, the flip back selects the character again.
    string ShownTargetKey(CatalogView v) =>
        $"{v.Selected?.Id}|{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_catalog)}|{Winners.Version}|{WorkingMod?.Root}|{v.ShowMods.Checked}|{v.PlayOnId}|{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(v.PlayOnModel)}";

    void RememberShownTarget(CatalogView v)
    {
        _shownTargets.Remove(v);
        if (v.Viewport is not { } vp || v.Selected is not { } e || vp.Model is not { } shown || v.SourceModel == null) return;
        // only a finished selection (the model it ends with is on screen)
        var expected = v.PlayOnId.Length > 0 && v.PlayOnModel != null ? v.PlayOnModel : v.SourceModel;
        if (!ReferenceEquals(shown, expected)) return;
        _shownTargets[v] = new ShownTarget(e, shown, v.SourceModel, [.. vp.Attachments], [.. vp.HiddenBones], v.Frame.Title, v.Frame.Description,
                                           ScopeOfViewport(vp) == LoadOrderScope, ShownTargetKey(v));
    }

    string? ScopeOfViewport(ModelViewport vp) => _viewports.Find(x => x.Viewport == vp)?.Scope;

    /// True when no enabled mod has its own copy of any of the model's textures.
    bool NoModdedTextures(PreviewModel model)
    {
        try
        {
            var w = Winners.Snapshot();
            return model.Materials.Select(m => m.Albedo).OfType<string>().Distinct()
                .All(n => w.Winner("Tex/" + n + ".bntx.zs") == null && w.Winner("Tex/" + n + ".bntx") == null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// The centre back on the selected character (it was showing a swap source).
    async Task RestoreTargetPreview(CatalogView v)
    {
        if (!v.SwapPreviewing) return;
        v.SwapPreviewing = false;
        if (v.Selected is not { } target) return;
        if (_shownTargets.Remove(v, out var s) && s.Entry == target && v.Viewport is { } vp && s.Key == ShownTargetKey(v))
        {
            // nothing it depends on changed: the same model, parts, equipment and title back, no reselection
            await ShowInViewport(vp, s.Model, null, () => v.Selected == target && !v.SwapPreviewing, loadOrderTextures: s.LoadOrderTextures);
            if (v.Selected != target || v.SwapPreviewing || !ReferenceEquals(vp.Model, s.Model)) return;
            vp.HiddenBones.Clear();
            foreach (var b in s.Hidden) vp.HiddenBones.Add(b);
            vp.Attachments.Clear();
            vp.Attachments.AddRange(s.Attachments);
            v.Player.Show(s.Model, s.Own);
            v.Frame.Title = s.Title; v.Frame.Description = s.Description;
            vp.Invalidate();
            return;
        }
        await SelectCatalogEntry(v, target);
    }

    /// The panel's primary button (or Enter / a double-click on a source): the swap, or the fit.
    async Task SwapFromPanel(CatalogView v)
    {
        if (v.Swap is not { } panel || v.Selected is not { } target || panel.Sources.Selected is not { } s) return;
        if (v.SwapRoute == SwapRoute.Direct && v.SwapReq is { CanSwap: true } req) await RunPanelSwap(v, s.Entry, target, req);
        else if (v.SwapRoute == SwapRoute.Fit) await FitFromPanel(v, s.Entry, target);
    }

    /// The swap: the target (the player, or every character showing its model) shows the source's own model,
    /// written into the working mod. With none, a mod "Ruto as Malon" is made and becomes the working mod, no
    /// dialog: WorkingModOrAsk makes it, with the flow's own "Made X" held back, and one toast says so when the
    /// swap is done or failed, with [Undo] [Change mod] (SayMadeForSwap).
    /// The button gives its place to a meter with Cancel beside it (it stops after the file being made, and the card
    /// says what was kept), then a card replaces the list. The build
    /// doesn't install: the card offers it.
    async Task RunPanelSwap(CatalogView v, CatalogEntry source, CatalogEntry target, ModelSwap.Request req)
    {
        if (v.Swap is not { } panel) return;
        bool hadMod = WorkingMod != null;
        string newName = SwapPanel.NewModName(source.DisplayName, target.DisplayName, _studio.Library.Mods.Select(m => m.Name));
        string what = $"{target.DisplayName} with {source.DisplayName}'s model";
        var (into, made) = hadMod ? (await WorkingModOrAsk(what), false) : await HoldingMadeNews(Flow, () => WorkingModOrAsk(what, newName), RefreshMods);
        if (into == null) return;
        SyncSwapWorkingMod(v);
        // the voice as the Voices section says now, taken at the click (nothing during the run can lose it)
        var voiceIntent = VoiceIntentFor(v, source, target);
        // Cancel beside the meter: the swap stops after the file it is making (cutscene archives take seconds each)
        using var cancel = new CancellationTokenSource();
        panel.BeginRun(() => { cancel.Cancel(); Log("Cancel: the swap stops after the file it is making…"); });
        Log($"Swapping {source.DisplayName}'s model onto {target.DisplayName}, into \"{into.Name}\"…");
        List<ModelSwap.Done> done;
        // installs and the install check wait while the mod is half-written (a check at 13:02:24 saw Malon's new model
        // and animation sets before the packs naming them were written, and warned "not a game file"): until the
        // voice banks are written too, and never after a failed swap. The session waits for an install that
        // is copying the mods now, so the swap never writes under it.
        using var writing = await OpenModWriteAsync(into, "the swap");
        var restorePoint = Import.Swap.SwapRestore.Begin(into);   // what the mod held before, for "Restore the game's model"
        try
        {
            var progress = new SyncProgress<(double Fraction, string File)>(x => UI(() => panel.Progress(x.Fraction, x.File)));
            var options = SwapOptionsFor(req.OntoPlayer, panel.ChangeDialogue, _cfg.HairOverEquipment);   // the dialogue switch (a player swap only); Settings' long hair switch
            done = await Task.Run(() => ModelSwap.Run(_studio, req.SourceActor!, req.Targets, into, options, progress, cancel.Token));
        }
        catch (Exception e)
        {
            writing.Fail();   // the install asked for meanwhile is dropped; the state is checked again
            panel.EndRun();
            Log($"The swap failed: {e.Message}");
            ShowSwapCard(v, SwapPanel.WithRetry(ResultCards.ForSwapFailed(source.DisplayName, target.DisplayName, e.Message), () => RunPanelSwap(v, source, target, req)));
            if (made) SayMadeForSwap(v, into);
            return;
        }
        // the files are written from here on: what follows reports and refreshes, and nothing in it may say the swap failed
        panel.EndRun();
        LogSwap(source, target, req, into.Name, done);
        bool stopped = ModelSwap.Stopped(done, req.Targets.Count);
        // the voice as the Voices section says (MainForm.VoiceEditor.cs): never throws, a failure is a warning
        VoiceOutcome? voice;
        try { voice = stopped ? null : await VoicesAfterSwap(v, source, target, into, voiceIntent); }
        finally
        {
            // stopped with Cancel: part of the swap is written, so an install asked for meanwhile doesn't run;
            // otherwise the model, packs and voice banks are all written: a waiting install runs now
            if (stopped) writing.Fail(); else writing.Commit();
        }
        // kept for "Restore the game's model" (what it wrote, and what the mod held before); never fails the swap
        try { RecordSwapForRestore(into, restorePoint, done, source.DisplayName, writing.Written); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { Log($"The swap is done, but what it changed couldn't be noted for Restore the game's model: {e.Message}"); }
        await AfterWrite(() => { ModFilesChanged(); return Task.CompletedTask; }, "refreshing the lists", Log);
        bool on = LibraryModAt(into)?.Enabled == true;
        if (stopped)
        {
            // stopped with Cancel: what was written stays (each file whole, with its backup); Try again finishes it
            int kept = done.Sum(d => d.Result.Written.Count);
            Log($"The swap was cancelled: {kept} file(s) kept in \"{into.Name}\". Swap again to finish it.");
            ShowSwapCard(v, SwapPanel.WithRetry(SwapCancelledCard(source.DisplayName, target.DisplayName, into.Name, on, kept), () => RunPanelSwap(v, source, target, req)));
        }
        else
        {
            var problems = done.SelectMany(d => d.Problems).ToList();
            var result = ResultCards.ForSwap(source.DisplayName, target.DisplayName, req.OntoPlayer, into.Name, on, changesWaiting: on,
                done.Sum(d => d.Result.Written.Count), problems, done.Sum(d => d.Result.Warnings.Count));
            ShowSwapCard(v, SwapPanel.WithSwapAnother(WithVoice(WithDialogue(result, done.SelectMany(d => d.Result.Notes)), voice), () => { SwapAnother(v); return Task.CompletedTask; }));
        }
        if (made) SayMadeForSwap(v, into);
        // the preview shows the target as the mods now change it (and the gold marks followed above)
        v.SwapPreviewing = false;
        if (v.Selected == target) await AfterWrite(() => SelectCatalogEntry(v, target), "reloading the preview", Log);
    }

    /// The options a panel swap passes: onto Link, the dialogue switch (SwapOptions.Dialogue) and Settings' "Lay long
    /// hair over the equipment" (StudioConfig.HairOverEquipment); otherwise the defaults.
    /// The fit policy is built here once for the swap (Import.Swap.FitPolicy: the settings' switch; arm covers off).
    internal static Import.Swap.SwapOptions? SwapOptionsFor(bool ontoPlayer, bool dialogue, bool hairOverEquipment = true) =>
        ontoPlayer ? new Import.Swap.SwapOptions { Dialogue = dialogue, Fit = Import.Swap.FitPolicy.Default with { HairOverEquipment = hairOverEquipment } } : null;

    /// The swap's card with the dialogue step's lines ("Dialogue: 412 lines now call Malon \"she\"…") under its
    /// summary, as the voice line is (the log has them with the swap's other notes).
    internal static JobResult WithDialogue(JobResult result, IEnumerable<string> notes)
    {
        var lines = notes.Where(n => n.StartsWith("Dialogue:", StringComparison.Ordinal)).Distinct().ToList();
        return lines.Count == 0 ? result : result with { Summary = result.Summary + "\r\n" + string.Join("\r\n", lines) };
    }

    // The write sessions (installs and the install check wait for them) and WritesEnded live in
    // MainForm.ModWrites.cs.

    /// The card for a swap stopped with Cancel: what was kept (each file whole, with its backup), and [Try again],
    /// which swaps again (the files already as they should be are left alone) to finish it.
    internal static JobResult SwapCancelledCard(string source, string target, string modName, bool modOn, int written) =>
        new("swap", Tone.Warn, "Swap stopped part way",
            $"{target} doesn't show {source}'s model yet: {(written == 1 ? "1 file was" : $"{written:N0} files were")} written to {modName} before Cancel, " +
            "each whole with its backup. Try again to finish it.",
            modName, modOn, [],
            [new("Try again", ResultVerb.TryAgain), new("Open mod", ResultVerb.OpenMod), new("Details", ResultVerb.Details)]);

    /// No game character wears the source's model: it is fitted onto the target's skeleton in the import screen,
    /// which starts on the working mod. What it builds comes back as the same card.
    async Task FitFromPanel(CatalogView v, CatalogEntry source, CatalogEntry target)
    {
        if (v.Swap is not { } panel) return;
        if (source.ModelPaths.FirstOrDefault(p => p.EndsWith(".zs")) is not { } rp) return;
        Log($"Reading {source.DisplayName} to fit onto {target.DisplayName}…");
        panel.BeginRun();
        panel.Working(null, $"Reading {source.DisplayName}…");
        SourceModel src;
        try
        {
            var progress = new SyncProgress<(double frac, string step)>(p => UI(() => panel.Working(p.frac, $"Reading {source.DisplayName}: {p.step}")));
            src = await Task.Run(() => GameModelSource.Load(_studio, rp, progress));
        }
        catch (Exception e)
        {
            panel.EndRun();
            Log($"Couldn't read {source.DisplayName}: {e.Message}");
            ShowSwapCard(v, SwapPanel.WithRetry(ResultCards.ForSwapFailed(source.DisplayName, target.DisplayName, $"its model couldn't be read ({e.Message})"), () => FitFromPanel(v, source, target)));
            return;
        }
        panel.EndRun();
        var built = await OpenImportScreen(source.DisplayName, target.Id, null, src, rp, showCard: false);
        if (built == null) return;
        ShowSwapCard(v, SwapPanel.WithSwapAnother(built.Card(changesWaiting: built.ModOn), () => { SwapAnother(v); return Task.CompletedTask; }));
        v.SwapPreviewing = false;
        if (v.Selected == target) await AfterWrite(() => SelectCatalogEntry(v, target), "reloading the preview", Log);
    }

    /// "From a 3D file…": a model file onto the selected character, through the import screen.
    async Task FromFileOnPanel(CatalogView v)
    {
        using var d = new OpenFileDialog { Title = v.Selected != null ? $"A model for {v.Selected.DisplayName}" : "Import a model", Filter = ImportScreen.ModelFileFilter };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var built = await OpenImportScreen(d.FileName, v.Selected?.Id, showCard: v.Swap == null);
        if (built == null || v.Swap == null) return;
        ShowSwapCard(v, SwapPanel.WithSwapAnother(built.Card(changesWaiting: built.ModOn), () => { SwapAnother(v); return Task.CompletedTask; }));
        if (v.Selected is { } target) await AfterWrite(() => SelectCatalogEntry(v, target), "reloading the preview", Log);
    }

    /// The card in place of the list: the result card (ShowResult puts it in the panel's card host, with its Recent copy
    /// and a "View" toast when the user has left the tab), else the panel's own plain one.
    void ShowSwapCard(CatalogView v, JobResult result)
    {
        if (v.Swap is not { } panel) { ShowResult(result); return; }
        ShowResult(result, panel.CardHost);
        panel.ShowCard(result, a => RunSwapAction(v, a, result));
    }

    /// A card button: the standard verbs go to the app; the others run their own action.
    async Task RunSwapAction(CatalogView v, ResultAction a, JobResult r)
    {
        var mod = r.ModName == null ? null : _studio.Library.Mods.FirstOrDefault(m => m.Name.Equals(r.ModName, StringComparison.OrdinalIgnoreCase));
        switch (a.Verb)
        {
            case ResultVerb.TurnOnAndInstall:
                if (mod != null && !mod.Enabled) await TurnOnFromCard(v, mod);   // the switch installs
                else await DeployNow();
                break;
            case ResultVerb.InstallNow:
                await DeployNow();
                break;
            case ResultVerb.OpenMod:
                if (mod != null) { ShowTab("Mods"); ShowModDetails(mod); RefreshMods(); }
                break;
            case ResultVerb.Details:
                OpenActivity(r.Key);
                break;
            default:
                if (a.Run != null) await a.Run();
                break;
        }
    }

    /// [Turn on &amp; install] on a swap card: through the Mods tab's switch (ToggleMod), so its clash check runs and
    /// it installs; then a toast with [Undo] turns the mod off again. If the Mods tab's toggle path gives its own
    /// Undo toast, call that path here and drop this toast, so there is one.
    async Task TurnOnFromCard(CatalogView v, LibraryMod mod)
    {
        using (var sw = new ToggleSwitch())
        {
            sw.SetQuiet(true);
            await ToggleMod(mod, sw);
        }
        RefreshMods();
        SyncSwapWorkingMod(v);
        if (!mod.Enabled) return;   // the clash check was cancelled, or couldn't run (it said why)
        // the install can fail: "and installed it" was said either way
        Toast(_lastInstallFailed ? Tone.Warn : Tone.Good, _lastInstallFailed ? $"Turned on “{mod.Name}”, but the install didn't finish: the game may not have it yet. The install pill says why." : $"Turned on “{mod.Name}” and installed it.",
              new ToastAction("Undo", () => _ = TurnOffAgain(v, mod)));
    }

    async Task TurnOffAgain(CatalogView v, LibraryMod mod)
    {
        if (!mod.Enabled) return;
        mod.Enabled = false;
        SaveLibraryList();
        Log($"{mod.Name} turned off");
        RefreshMods();
        SyncSwapWorkingMod(v);
        await DeployNow();
    }

    /// [Swap another]: back to the list, the centre on the character.
    void SwapAnother(CatalogView v)
    {
        if (v.Swap is not { } panel) return;
        panel.BackToList();
        panel.Sources.Selected = null;
    }

    /// Takes a mod folder out of the library without a dialog: renamed into &lt;library&gt;\.studio-trash (ModLibrary
    /// skips dot-folders), where D's start-up sweep clears it. Returns where it went.
    internal static string StashFolder(string folder)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string trash = Path.Combine(Path.GetDirectoryName(full)!, ModUndo.TrashFolder);
        Directory.CreateDirectory(trash);
        string name = Path.GetFileName(full), to;
        long ticks = DateTime.UtcNow.Ticks;
        while (Directory.Exists(to = Path.Combine(trash, $"{name}~{ticks}")) || File.Exists(to)) ticks++;
        Directory.Move(full, to);
        return to;
    }

    /// Runs <paramref name="ask"/> (WorkingModOrAsk with a new mod's name) with the flow's own "Made X: you're
    /// working on it now" held back: a mod made for the swap is said once, when the swap is done, with [Undo]
    /// (SayMadeForSwap). The rest of what the flow does then (<paramref name="refresh"/>: the lists) still happens.
    /// Made: a mod was made. The flow's Made is given back afterwards, whatever happens.
    internal static async Task<(ModTarget? Into, bool Made)> HoldingMadeNews(WorkingModFlow flow, Func<Task<ModTarget?>> ask, Action refresh)
    {
        bool made = false;
        var was = flow.Made;
        flow.Made = _ => { made = true; refresh(); };
        try
        {
            var into = await ask();
            return (into, made && into != null);
        }
        finally { flow.Made = was; }
    }

    /// The one toast for a mod made for a swap: the words of WorkingModFlow.Made (MainForm.Shell.cs), with the
    /// [Undo] [Change] buttons (the swap with no working mod).
    internal static (Tone Tone, string Text, ToastAction[] Actions) MadeForSwapToast(string name, Action undo, Action change) =>
        (Tone.Good, $"Made \"{name}\": you're working on it now.", [new ToastAction("Undo", undo), new ToastAction("Change mod", change)]);

    /// Says that <paramref name="made"/> was made for the swap: [Undo] puts it aside (no dialog, no working mod,
    /// back to the list); [Change mod] opens the working-mod menu under the Into button (the chip's when it is hidden).
    void SayMadeForSwap(CatalogView v, ModTarget made)
    {
        var (tone, text, actions) = MadeForSwapToast(made.Name, () => UndoNewSwapMod(v, made),
            () => { if (v.Swap is { Into.Visible: true } p) SwapIntoMenu(v, p.Into); else _ = PickWorkingMod("Work on which mod?"); });
        Toast(tone, text, actions);
    }

    void UndoNewSwapMod(CatalogView? v, ModTarget made)
    {
        var lib = LibraryModAt(made);
        bool wasOn = lib?.Enabled == true;
        if (Directory.Exists(made.Root))
        {
            // put aside, not deleted (no shell dialog can come up)
            try { StashFolder(made.Root); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Toast(Tone.Bad, $"Couldn't take “{made.Name}” away: {e.Message} Close whatever has its files open and delete it on the Mods tab.");
                return;
            }
        }
        if (WorkingMod is { } wm && wm.Root.Equals(made.Root, StringComparison.OrdinalIgnoreCase)) SetWorkingMod(null);
        _studio.Library.Reload();
        SaveLibraryList();
        ModFilesChanged();
        if (v is { Swap.State: SwapPanel.Mode.Card }) SwapAnother(v);
        Toast(Tone.Info, $"“{made.Name}” is gone.");
        if (wasOn) _ = DeployNow();   // it was installed: the emulator loses it too
    }

    /// "Into: … ▾": the working-mod menu under <paramref name="anchor"/> (the Into button). With the chip, the
    /// menu opened at the button ("No mod" offered: a swap with no working mod makes one); with --classic-chip, a plain one: your mods
    /// (✓ the current one, ● on), imported mods, a "New mod" box (Enter makes it the working mod), Show in Mods.
    void SwapIntoMenu(CatalogView v, Control anchor)
    {
        if (_chip != null) { OpenChipMenu("Swap into which mod?", _ => SyncSwapWorkingMod(v), anchor, offerNoMod: true); return; }
        var menu = new ContextMenuStrip { ShowImageMargin = false, BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Font };
        var lib = _studio.Library;
        var cur = WorkingMod;
        bool Is(LibraryMod m) => cur != null && Path.GetFullPath(m.Folder).Equals(Path.GetFullPath(cur.Root), StringComparison.OrdinalIgnoreCase);
        void Pick(LibraryMod m) { SetWorkingMod(m.Folder); SyncSwapWorkingMod(v); }
        ToolStripLabel Head(string text) => new(text) { ForeColor = Theme.Muted, Font = Theme.Shared(Theme.FontKind.Ui, Font.SizeInPoints - 0.5f, FontStyle.Bold) };
        menu.Items.Add(Head("Your mods"));
        foreach (var m in lib.Mods.Where(m => !m.IsImported))
            menu.Items.Add(new ToolStripMenuItem($"{(Is(m) ? "✓" : "  ")}  {m.Name}{(m.Enabled ? "  ●" : "")}", null, (_, _) => Pick(m)) { ForeColor = Theme.Text, ToolTipText = m.Enabled ? "On" : "Off" });
        var imported = lib.Mods.Where(m => m.IsImported).ToList();
        if (imported.Count > 0)
        {
            menu.Items.Add(Head("Imported mods (writing changes that package)"));
            foreach (var m in imported)
                menu.Items.Add(new ToolStripMenuItem($"{(Is(m) ? "✓" : "  ")}  {m.Name}{(m.Enabled ? "  ●" : "")}", null, (_, _) => Pick(m)) { ForeColor = Theme.Muted });
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Head("New mod… (type a name, then Enter)"));
        var s = v.Swap?.Sources.Selected;
        var box = new ToolStripTextBox { AutoSize = false, Width = Math.Max(10 * Metrics.L(anchor), anchor.Width - 2 * Metrics.S(anchor)), BackColor = Theme.Surface, ForeColor = Theme.Text,
            Text = s != null && v.Selected != null ? SwapPanel.NewModName(s.Name, v.Selected.DisplayName, lib.Mods.Select(m => m.Name)) : "" };
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            string name = box.Text.Trim();
            if (name.Length == 0) return;
            try
            {
                var madeMod = lib.Create(name);
                Log($"Created mod {madeMod.Name}");
                menu.Close();
                Pick(madeMod);
                RefreshMods();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Toast(Tone.Warn, $"Couldn't make the mod “{name}”: {ex.Message}"); }
        };
        menu.Items.Add(box);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("No working mod (a swap makes one)", null, (_, _) => { SetWorkingMod(null); SyncSwapWorkingMod(v); }) { ForeColor = Theme.Text, Enabled = cur != null });
        menu.Items.Add(new ToolStripMenuItem("Show in Mods", null, (_, _) => { if (LibraryModAt(cur) is { } m) { ShowTab("Mods"); ShowModDetails(m); RefreshMods(); } }) { ForeColor = Theme.Text, Enabled = LibraryModAt(cur) != null });
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(anchor, new Point(0, anchor.Height));
    }
}

/// Onto Link the swap list waits for the game's actors (<see cref="OotModStudio.Catalog.ActorIndex"/>) to grey the
/// sources that can't become him: one refill when the read ends. A read that fails is not started again by the
/// refill (ActorIndex.ForAsync drops a failed build, so asking again would start another, for ever): for the same
/// key (character and dump) the list just stops waiting; picking another character tries once more.
internal sealed class IndexWatch<T> where T : class
{
    bool _waiting;
    object? _failedFor;

    /// The index when it is read; Pending while a read is under way (one refill is armed through
    /// <paramref name="post"/>); neither when there is no dump or the read failed for this key.
    public (T? Index, bool Pending) Get(object key, Func<Task<T>?> start, Action<Action> post, Action refill)
    {
        if (Equals(_failedFor, key)) return (null, false);
        var task = start();
        if (task == null) return (null, false);
        if (task.IsCompletedSuccessfully) { _failedFor = null; return (task.Result, false); }
        if (task.IsCompleted) { _failedFor = key; return (null, false); }
        if (!_waiting)
        {
            _waiting = true;
            task.ContinueWith(t => post(() =>
            {
                _waiting = false;
                if (!t.IsCompletedSuccessfully) _failedFor = key;
                refill();
            }), TaskScheduler.Default);
        }
        return (null, true);
    }
}
