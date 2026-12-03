using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// Characters › Swap model: "Restore the game's model" (1.5.4), the model page's counterpart of the Animations
/// page's "Restore the game's animation". The top of the page says when the "Into" mod (the working mod) changes the
/// selected character's model ("In “Player”, Young Malon uses Young Zelda's model.") with the button; when another
/// mod that is on changes it instead, it says which and offers to switch to it. What a restore takes out is
/// <see cref="SwapRestore"/>'s: what the swap's (or the 3D import's) record says it wrote, and nothing another swap
/// needs. One confirmation, then a toast with Undo.
/// Wiring (in files of other owners): BuildSwapTab calls <see cref="SetUpModelRestore"/>, SyncSwapWorkingMod calls
/// <see cref="SyncModelRestore"/>, and RunPanelSwap takes <see cref="SwapRestore.Begin"/> before the swap and calls
/// <see cref="RecordSwapForRestore"/> after it.
public sealed partial class MainForm
{
    readonly Dictionary<CatalogView, int> _modelNoteGen = [];

    /// The panel's two buttons (one line in BuildSwapTab).
    void SetUpModelRestore(CatalogView v)
    {
        if (v.Swap is not { } panel) return;
        panel.RestoreModelClicked += async () => await RestoreModelFromPanel(v);
        panel.SwitchModClicked += name => SwitchModelMod(v, name);
        // Ctrl+K: the same action, for the character picked on Characters (a source of its own kind, so it doesn't
        // replace the palette's own commands)
        if (v.Characters)
            AddPaletteSource("Restore model", () =>
                [new PaletteItem(RestoreModelMenuText, "Command", "Characters › Swap model", ["restore", "model", "default", "original", "undo swap", "game's model", "unswap"],
                                 () => { ShowTab("Characters", "Swap model"); _ = RestoreModelFromPanel(v); })]);
    }

    /// The right-click menu's and the palette's words (the page's button is the main way).
    internal const string RestoreModelMenuText = SwapPanel.RestoreModelText + "…";

    /// The Characters list's right-click menu (one line in MainForm.Catalog.cs): picks the character, opens the Swap
    /// model page (where the button is) and asks as the button does.
    async Task RestoreModelForEntry(CatalogView v, CatalogEntry entry)
    {
        if (v.Selected != entry) await SelectCatalogEntry(v, entry);
        ShowTab("Characters", "Swap model");
        await RestoreModelFromPanel(v);
    }

    /// The line at the top of the page for the selected character and the "Into" mod, worked out off the window's
    /// thread (one line in SyncSwapWorkingMod, which runs on a new character, a new working mod and after writes).
    async void SyncModelRestore(CatalogView v)
    {
        if (v.Swap is not { } panel) return;
        int gen = _modelNoteGen[v] = _modelNoteGen.GetValueOrDefault(v) + 1;
        var target = v.Selected;
        var into = WorkingMod;
        if (target == null || !v.Characters || panel.ForItems) { panel.SetModelNote(null); return; }
        var others = _studio.Library.Mods.Where(m => m.Enabled && (into == null || !PathsEqual.Same(Path.GetFullPath(m.Folder), Path.GetFullPath(into.Root))))
                                         .Select(m => new ModTarget(m.Name, Path.GetFullPath(m.Folder))).ToList();
        try
        {
            var (inInto, inOther, names) = await Task.Run(() =>
            {
                var t = ModelTarget(target);
                var a = into != null ? SwapRestore.Find(StudioForRestore, into, t) : null;
                SwapRestore.ModelChange? b = null;
                if (a == null) foreach (var m in others) if ((b = SwapRestore.Find(StudioForRestore, m, t)) != null) break;
                var known = new Dictionary<string, string?>(StringComparer.Ordinal);
                foreach (var actor in new[] { a?.SourceActor, b?.SourceActor }.OfType<string>()) known[actor] = SourceDisplayName(actor);
                return (a, b, known);
            });
            if (IsDisposed || gen != _modelNoteGen.GetValueOrDefault(v) || v.Selected != target) return;
            panel.SetModelNote(ModelNoteFor(into?.Name, target.DisplayName, inInto, inOther, a => names.GetValueOrDefault(a)));
        }
        catch (Exception e)
        {
            Log($"Couldn't tell whether a mod changes {target.DisplayName}'s model: {e.Message}");
            if (gen == _modelNoteGen.GetValueOrDefault(v)) panel.SetModelNote(null);
        }
    }

    /// The studio when the game dump is set (a pack pointing at another model is told from the game's own), else null.
    Studio? StudioForRestore => _studio.Vanilla != null ? _studio : null;

    SwapRestore.Target ModelTarget(CatalogEntry target) =>
        SwapRestore.TargetOf(_studio.Vanilla != null ? ActorIndex.For(_studio) : null, target.Id, target.ModelPaths);

    /// The list's name for a game character ("Young Zelda"), when the catalog has it.
    string? SourceDisplayName(string actor)
    {
        if (_catalog == null) return null;
        try
        {
            if (ModelSwap.IsPlayer(actor)) return _catalog.Entries.FirstOrDefault(e => e.Id == actor)?.DisplayName;
            if (ActorIndex.Read(_studio, actor)?.ModelPath is not { } mp) return null;
            return _catalog.Entries.FirstOrDefault(e => e.Kind == CatalogKind.Character && e.ModelPaths.Contains(mp, StringComparer.OrdinalIgnoreCase))?.DisplayName;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    /// The line for the page (null: nothing changes the model, so no line and no button). The button is absent rather
    /// than greyed when there is nothing to restore: most characters are unchanged, and a dead button on each of them
    /// says nothing the empty space doesn't.
    /// <param name="nameOf">the list's name for a game character, or null when it isn't known</param>
    internal static SwapPanel.ModelNote? ModelNoteFor(string? into, string target, SwapRestore.ModelChange? inInto, SwapRestore.ModelChange? inOther, Func<string, string?> nameOf)
    {
        string Uses(SwapRestore.ModelChange c) =>
            SwapPanel.UsesWords((c.SourceActor != null ? nameOf(c.SourceActor) : null) ?? c.SourceName ?? (c.SourceActor != null ? ModelSwap.SourceName(c.SourceActor) : null), c.FromFile);
        if (inInto != null) return SwapPanel.InIntoNote(into ?? inInto.Mod.Name, target, Uses(inInto));
        if (inOther != null) return SwapPanel.InOtherNote(inOther.Mod.Name, into, target, Uses(inOther));
        return null;
    }

    /// "Switch to “…”": that mod becomes the working mod, and the page follows.
    void SwitchModelMod(CatalogView v, string name)
    {
        var m = _studio.Library.Mods.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (m == null) { Toast(Tone.Warn, $"“{name}” isn't in your mods any more."); SyncModelRestore(v); return; }
        SetWorkingMod(m.Folder);
        SyncModelRestore(v);
    }

    // ------------------------------------------------------------------ the restore

    async Task RestoreModelFromPanel(CatalogView v)
    {
        if (v.Swap is not { } panel) return;
        if (v.Selected is not { } target) { Toast(Tone.Info, "Pick a character on the left first: its model is the one restored."); return; }
        if (WorkingMod is not { } into) { Toast(Tone.Info, "Pick the mod to restore it in first (Into: … under the list)."); return; }
        string who = target.DisplayName;
        SwapRestore.ModelChange? change;
        SwapRestore.RestorePlan? plan;
        try
        {
            (change, plan) = await Task.Run(() =>
            {
                var c = SwapRestore.Find(StudioForRestore, into, ModelTarget(target));
                return (c, c == null ? null : SwapRestore.Plan(StudioForRestore, c));
            });
        }
        catch (Exception e) { Toast(Tone.Bad, $"Couldn't work out what gave {who} this model: {e.Message}"); return; }
        if (change == null || plan == null)
        {
            Toast(Tone.Info, $"“{into.Name}” leaves {who}'s model as the game has it: there is nothing to restore.");
            SyncModelRestore(v);
            return;
        }
        if (plan.Refused)
        {
            if (Confirm.Ask(this, "No record of this change", RestoreRefusedText(who, into.Name, change), "Copy the list") != null)
                CopyText(string.Join(Environment.NewLine, change.Files));
            return;
        }
        bool on = LibraryModAt(into)?.Enabled == true;
        if (!plan.Changing.Any())
        {
            Toast(Tone.Warn, RestoreNothingText(who, into.Name, plan));
            return;
        }
        if (Confirm.Ask(this, SwapPanel.RestoreModelText, RestoreConfirmText(who, into.Name, plan, on), SwapPanel.RestoreModelText) == null) return;

        ModWriteSession writing;
        try { writing = await OpenModWriteAsync(into, $"restoring {who}'s model"); }
        catch (ModWriteRefusedException e) { Toast(Tone.Warn, e.Message); return; }
        SwapRestore.RestoreDone done;
        using (writing)
        {
            try
            {
                done = await Task.Run(() =>
                {
                    // the equipment sizes' copies and pack changes go too; in the Undo, before the swap's
                    var gear = StudioForRestore is { } st && change.Entry is { } entry ? EquipmentOffsets.TakeOutSizes(st, into, entry.Keys) : [];
                    var d = SwapRestore.Restore(writing, plan);
                    d.Writes.InsertRange(0, gear);
                    return d;
                });
                writing.Commit();
            }
            catch (Exception e)
            {
                writing.Fail();
                Toast(Tone.Bad, $"{who}'s model wasn't fully restored: {e.Message}. What was already changed is in the mod's backups.");
                await AfterModelRestore(v, target);
                return;
            }
        }
        foreach (var s in plan.Files) Log($"  {s.Kind}: {s.Path}{(s.Why != null ? $" ({s.Why})" : "")}");
        foreach (var c in plan.Conflicts) Log("  left: " + c);
        await AfterModelRestore(v, target);
        Toast(Tone.Good, RestoredText(who, into.Name, done.Count, on),
              [new ToastAction("Undo", () => _ = UndoModelRestore(v, target, done)), .. on ? new[] { new ToastAction("Install", () => _ = InstallClicked()) } : []]);
    }

    async Task UndoModelRestore(CatalogView v, CatalogEntry target, SwapRestore.RestoreDone done)
    {
        ModWriteSession writing;
        try { writing = await OpenModWriteAsync(done.Mod, $"putting {target.DisplayName}'s swap back"); }
        catch (ModWriteRefusedException e) { Toast(Tone.Warn, e.Message); return; }
        string? problem;
        using (writing)
        {
            try { problem = await Task.Run(() => SwapRestore.Undo(writing, done)); if (problem == null) writing.Commit(); else writing.Fail(); }
            catch (Exception e) { writing.Fail(); problem = e.Message; }
        }
        await AfterModelRestore(v, target);
        if (problem != null) { Toast(Tone.Warn, $"Undo didn't run: {problem}"); return; }
        bool on = LibraryModAt(done.Mod)?.Enabled == true;
        Toast(Tone.Good, $"{target.DisplayName}'s model is back as the swap made it in “{done.Mod.Name}”." + (on ? " Install so the game follows." : ""),
              on ? [new ToastAction("Install", () => _ = InstallClicked())] : []);
    }

    async Task AfterModelRestore(CatalogView v, CatalogEntry target)
    {
        await AfterWrite(() => { ModFilesChanged(); return Task.CompletedTask; }, "refreshing the lists", Log);
        SyncModelRestore(v);
        if (v.Selected == target) await AfterWrite(() => SelectCatalogEntry(v, target), "reloading the preview", Log);
    }

    /// After a panel swap (one line in RunPanelSwap): what it wrote is kept for "Restore the game's model".
    /// <param name="point">taken with <see cref="SwapRestore.Begin"/> before the swap</param>
    /// <param name="written">the write session's files (the swap's, its text pass's and its voice's)</param>
    internal void RecordSwapForRestore(ModTarget into, SwapRestore.RestorePoint point, IReadOnlyList<ModelSwap.Done> done, string sourceName, IEnumerable<ModWrite> written)
    {
        SwapRestore.Record(into, point, done.Select(d => d.Plan).ToList(), written, sourceName, out var problem);
        if (problem != null) Log(problem);
    }

    // ------------------------------------------------------------------ the words

    static string Files(int n) => n == 1 ? "1 file" : $"{n:N0} files";

    /// The confirmation: what changes, in plain words, that it goes to the backups, Undo, and the install.
    internal static string RestoreConfirmText(string target, string mod, SwapRestore.RestorePlan plan, bool modOn)
    {
        var changing = plan.Changing.ToList();
        int outN = changing.Count(s => s.Kind == SwapRestore.StepKind.TakeOut), back = changing.Count(s => s.Kind == SwapRestore.StepKind.PutBack),
            merged = changing.Count(s => s.Kind == SwapRestore.StepKind.Merge);
        bool import = plan.Change.Kind == SwapRestore.ChangeKind.Import;
        var parts = new List<string>();
        if (outN > 0) parts.Add($"{outN:N0} taken out");
        if (back > 0) parts.Add($"{back:N0} put back as the mod had {(back == 1 ? "it" : "them")} before the swap");
        if (merged > 0) parts.Add($"{merged:N0} changed since the swap, so only the swap's part goes back");
        var text = $"{target} gets the game's own model back in “{mod}”.\r\n\r\n" +
                   $"{Files(changing.Count)} change ({string.Join("; ", parts)})" +
                   (import ? ": what the 3D import wrote." : ".") +
                   " What they replace goes to the mod's backups, and Undo puts it all back.";
        var left = plan.Left.ToList();
        if (left.Count > 0)
            text += $"\r\n\r\nLeft as {(left.Count == 1 ? "it is" : "they are")}: " + string.Join("; ", left.Take(4).Select(s => $"{Path.GetFileName(s.Path)} ({s.Why})")) + (left.Count > 4 ? $"; and {left.Count - 4} more" : "") + ".";
        if (plan.Conflicts.Count > 0) text += $"\r\n\r\n{plan.Conflicts.Count} part(s) changed both by the swap and since are kept as they are now (the log lists them).";
        text += "\r\n\r\n" + (modOn ? "Install afterwards so the game shows it." : $"“{mod}” is off: turn it on and install to see it in the game.");
        return text;
    }

    /// A mod with no record: nothing is taken out by guesswork; the files that change the model are listed.
    internal static string RestoreRefusedText(string target, string mod, SwapRestore.ModelChange change) =>
        $"“{mod}” changes {target}'s model, but OoT Mod Studio has no record of how: the mod was made by hand, imported from a zip, " +
        "or swapped before version 1.5.4. So nothing is taken out by guesswork.\r\n\r\n" +
        $"These files in the mod change the model:\r\n{string.Join("\r\n", change.Files.Select(f => "  " + f))}\r\n\r\n" +
        "To go back to the game's model, take them out of the mod yourself (Workshop: right-click a file, Remove from mod…), or turn the mod off.";

    /// Every file the swap wrote is still needed elsewhere or changed since: nothing to take out.
    internal static string RestoreNothingText(string target, string mod, SwapRestore.RestorePlan plan) =>
        $"Nothing was taken out of “{mod}”: " + (plan.Left.Any()
            ? string.Join("; ", plan.Left.Take(3).Select(s => $"{Path.GetFileName(s.Path)} is {s.Why}")) + "."
            : $"{target}'s files are already as they were before the swap.");

    internal static string RestoredText(string target, string mod, int files, bool modOn) =>
        $"{target} has the game's model again in “{mod}”: {Files(files)} went to the mod's backups." + (modOn ? " Install so the game shows it." : "");
}
