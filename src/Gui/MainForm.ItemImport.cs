using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import;
using OotModStudio.Import.Item;
using OotModStudio.Import.Source;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

/// Items › "Use my own 3D model…" (and Swap model › "From a 3D file…" for items, and a 3D file dropped on the Items
/// tab): one dialog (ItemImportDialog), then the item importer (Import.Item.ItemImport) into the working mod and the
/// same result card the item swap shows, with Undo.
public sealed partial class MainForm
{
    internal const string UseOwnModelText = "Use my own 3D model…";
    internal const string SourceModelFilter = "3D models (*.glb;*.gltf;*.fbx;*.obj;*.dae;*.blend)|*.glb;*.gltf;*.fbx;*.obj;*.dae;*.blend|All files|*.*";

    /// The question a 3D file dropped on the Items tab asks.
    internal const string WhichItemQuestion = "Which item is this for?";
    /// The question a prop-like file dropped anywhere else asks (never the character screen silently).
    internal const string PropQuestion = "This looks like an item, not a character. Use it for an item, or import it as a character anyway?";

    /// Opens the item import for <paramref name="item"/> (the selected item when null) with <paramref name="file"/>
    /// (asked for when null).
    internal async Task UseOwnModel(CatalogEntry? item, string? file = null, SourceModel? loaded = null)
    {
        item ??= _items.Selected;
        if (item == null) { Toast(Tone.Info, "Pick an item in the list first."); return; }
        if (_studio.Vanilla is not { } vanilla) { NeedSetup(SetupItem.GameDump, "Set your game dump first: your model is placed on the game's own item."); return; }
        if (CatalogRules.ModelPath(item) is not { } rp) { Toast(Tone.Warn, $"{item.DisplayName} has no model file to replace."); return; }
        file ??= PickFile(SourceModelFilter);
        if (file == null) return;
        SourceModel src; GameItemShape game; PreviewModel gameModel;
        try
        {
            (src, game, gameModel) = await Task.Run(() =>
            {
                if (!_studio.EnsureExternalStrings()) throw new InvalidOperationException("The game dump is needed to read OoT model names.");
                var s = loaded ?? ModelImporter.Load(file);
                var plain = _studio.Game.Decompress(vanilla.Read(rp) ?? throw new FileNotFoundException($"{rp} isn't in the game dump."), rp);
                return (s, ItemImport.ReadGame(plain), PreviewModelLoader.Load(plain, Path.GetFileName(rp).Split('.')[0]));
            });
        }
        catch (Exception e) { Log($"{Path.GetFileName(file)} couldn't be read: {e.Message}"); Toast(Tone.Bad, $"{Path.GetFileName(file)} couldn't be read: {e.Message}"); return; }
        if (src.Meshes.Count == 0) { Toast(Tone.Warn, $"{Path.GetFileName(file)} has no meshes to use."); return; }

        var working = PeekWorkingMod();
        var start = working != null ? ItemImport.Recorded(working.Root, rp) ?? ItemPlacement.For(src, rp) : ItemPlacement.For(src, rp);
        bool keep = working != null && BuildRecords.ForMod(working.Root).GetValueOrDefault(rp)?.Build is { Item: not null } rec && rec.KeepColours;
        string modWords = working?.Name ?? "a new mod";
        using var dlg = new ItemImportDialog(item.DisplayName, modWords, file, src, game, gameModel, start, keep, () =>
        {
            if (PickFile(SourceModelFilter) is not { } other) return null;
            try { return (other, ModelImporter.Load(other)); }
            catch (Exception e) { Toast(Tone.Bad, $"{Path.GetFileName(other)} couldn't be read: {e.Message}"); return null; }
        });
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        file = dlg.File;
        src = dlg.Source;
        var placement = dlg.Placement.Clone();
        bool keepColours = dlg.KeepColours;

        var into = await WorkingModOrAsk($"{item.DisplayName} made from {Path.GetFileName(file)}", $"{item.DisplayName} model");
        if (into == null) return;
        if (LibraryModAt(into) is not { } mod) { Toast(Tone.Warn, $"“{into.Name}” isn't in your mod library, so the item can't go into it. Make a library mod your working mod."); return; }
        string? sheath = item.Actors.Select(a => _catalog?.Actor(a)).OfType<ActorInfo>().Select(ItemModelSwap.SheathOf).FirstOrDefault(s => s != null);
        string modelFile = Path.Combine(mod.Romfs, rp.Replace('/', Path.DirectorySeparatorChar));
        string recordFile = Path.Combine(mod.Folder, ".imports.json");
        string target = Path.GetFileName(rp).Split('.')[0];
        string texDir = Path.Combine(mod.Romfs, "Tex");
        var looked = new List<string> { modelFile, recordFile };
        if (Directory.Exists(texDir)) looked.AddRange(Directory.EnumerateFiles(texDir, $"*{target}*"));
        var before = DropUndo.Snapshot(looked);
        ItemImport.Result? result = null;
        Exception? failure = null;
        using (var writing = await OpenModWriteAsync(into, $"{item.DisplayName}'s model from {Path.GetFileName(file)}"))
        {
            await RunJob($"{item.DisplayName} from {Path.GetFileName(file)}", (_, _) => Task.Run(() =>
            {
                try { result = ItemImport.Build(_studio, src, file, rp, placement, keepColours, mod.Romfs, null, sheath); }
                catch (Exception e) { failure = e; }
            }));
            if (result != null) writing.Commit(); else writing.Fail();
        }
        if (result == null)
        {
            string why = failure?.Message ?? "it didn't finish";
            Log($"{item.DisplayName} wasn't changed: {why}");
            ShowResult(new JobResult("item-import", Tone.Bad, $"{item.DisplayName} wasn't changed", why, mod.Name, mod.Enabled, [why], [new ResultAction("Details", ResultVerb.Details)]));
            return;
        }
        SaveLibraryList();
        var o = result.Output;
        var written = new List<string> { o.ModelFile, recordFile };
        written.AddRange(o.TextureFiles);
        foreach (var w in o.Warnings) Log("  " + w);
        foreach (var n in o.Notes) Log("  " + n);
        var flagged = result.Check.Where(n => n.Severity != SwapSeverity.Info).Select(n => n.Text).Concat(o.Warnings.Take(4)).ToList();
        var shown = new List<string>();
        if (result.PairedLine != null) shown.Add(result.PairedLine);
        shown.AddRange(flagged);
        Log($"{item.DisplayName} now uses {Path.GetFileName(file)} in {mod.Name} ({o.Triangles:N0} triangles, {o.Lods} detail levels).");
        ModFilesChanged();
        RefreshMods();
        var undo = new ResultAction("Undo", ResultVerb.Custom, () =>
        {
            try { DropUndo.Restore(before, written, _studio); Toast(Tone.Info, $"Undone: {item.DisplayName} is back as it was in {mod.Name}."); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Toast(Tone.Bad, "Couldn't undo it: " + e.Message); }
            ModFilesChanged(); RefreshMods(); RefreshInstallState();
            return Task.CompletedTask;
        });
        ShowResult(new JobResult("item-import", flagged.Count > 0 ? Tone.Warn : Tone.Good,
            flagged.Count > 0 ? $"{item.DisplayName} uses your model, {flagged.Count} thing{(flagged.Count == 1 ? "" : "s")} to check" : $"{item.DisplayName} uses your model ✓",
            $"Saved in {mod.Name} · {Path.GetFileName(file)} · {o.Triangles:N0} triangles, {o.Lods} detail levels",
            mod.Name, mod.Enabled, shown, [.. ResultCards.NextStep(mod.Enabled), undo, new("Open mod", ResultVerb.OpenMod), new("Details", ResultVerb.Details)]));
    }

    /// A 3D file dropped (opened with, pasted) on the Items tab: which item it is for (the selected one picked first),
    /// then the item import. Null: cancelled.
    internal CatalogEntry? AskWhichItem(string file)
    {
        var items = _catalog?.Entries.Where(e => _items.Kinds.Contains(e.Kind) && CatalogRules.ModelPath(e) != null).OrderBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList() ?? [];
        if (items.Count == 0) return null;
        using var d = BuildItemPicker(Path.GetFileName(file), items, _items.Selected, out var list, Headwear.Named(file) && _items.Selected is not { } ? "Mask" : null);
        return d.ShowDialog(this) == DialogResult.OK && list.SelectedIndex >= 0 ? (CatalogEntry)list.SelectedItem! : null;
    }

    /// "Which item is this for?" built but not shown (tests): the items with a model, the selected one picked.
    internal static FooterDialog BuildItemPicker(string fileName, IReadOnlyList<CatalogEntry> items, CatalogEntry? selected, out ListBox list, string? first = null)
    {
        var d = new FooterDialog { Text = WhichItemQuestion };
        var text = new Label { Text = $"{WhichItemQuestion} {fileName} will replace the item's model; the game's item stays as it is everywhere else.", AutoSize = false, UseMnemonic = false };
        var filter = new TextBox { PlaceholderText = "Type part of a name to filter" };
        var box = list = new ListBox { IntegralHeight = false, DisplayMember = nameof(CatalogEntry.DisplayName) };
        void Fill()
        {
            string f = filter.Text.Trim();
            var keep = box.SelectedItem;
            box.BeginUpdate(); box.Items.Clear();
            foreach (var e in items.Where(e => f.Length == 0 || e.DisplayName.Contains(f, StringComparison.CurrentCultureIgnoreCase))) box.Items.Add(e);
            box.EndUpdate();
            if (keep != null && box.Items.Contains(keep)) box.SelectedItem = keep; else if (box.Items.Count > 0) box.SelectedIndex = 0;
        }
        Fill();
        if (selected != null && box.Items.Contains(selected)) box.SelectedItem = selected;
        filter.TextChanged += (_, _) => Fill();
        if (first != null && items.Any(e => e.DisplayName.Contains(first, StringComparison.CurrentCultureIgnoreCase))) filter.Text = first;
        d.Stack(36, (text, 0), (filter, 0), (box, 12));
        var ok = d.AddButton("Use it for this item", primary: true);
        ok.DialogResult = DialogResult.OK;
        var cancel = d.AddButton("Cancel");
        cancel.DialogResult = DialogResult.Cancel;
        d.AcceptButton = ok; d.CancelButton = cancel;
        box.DoubleClick += (_, _) => { d.DialogResult = DialogResult.OK; d.Close(); };
        return d;
    }

    /// Where a dropped 3D file goes: "item" (the item import), "character" (the character import screen) or null
    /// (cancelled). On the Items tab it is an item; elsewhere a file that looks like a prop asks first
    /// (<see cref="PropQuestion"/>); a real character goes to the character screen as before.
    internal static string? RouteSourceModel(string? tab, PropClassifier.Verdict? kind, Func<string?> askProp) =>
        tab == "Items" ? "item"
        : kind is { LooksLikeProp: true } ? askProp()
        : "character";

    // (the Swap model sub-tab's "From a 3D file…" for items: MainForm.ItemSwap.cs wires FromFileClicked here)

    /// The prop question, built but not shown (tests): "Use it for an item" / "Import as a character" / Cancel.
    internal static ConfirmDialog BuildPropQuestion(IWin32Window? owner, string fileName, PropClassifier.Verdict kind) =>
        Confirm.Build(owner, $"Import {fileName}", PropText(fileName, kind), PropVerbs);

    internal static readonly string[] PropVerbs = ["Use it for an item", "Import as a character"];
    internal static string PropText(string fileName, PropClassifier.Verdict kind) =>
        $"{PropQuestion}\r\n\r\n{fileName}: {kind.Why}. Imported as a character it would become that character's whole body.";

    /// Which way a dropped 3D file goes (see <see cref="RouteSourceModel"/>); the file is read once to tell a prop from
    /// a character, except on the Characters tab (a character is picked there) and for files only the character import
    /// reads (.blend through Blender, N64 data). Null: cancelled. <paramref name="read"/> is the model read, if it was.
    async Task<(string? Route, SourceModel? Read)> RouteDroppedModel(string path)
    {
        string tab = CurrentTabName == "Models" ? ModelsSideName : CurrentTabName;   // the side shown: Characters or Items
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (tab == "Characters" || ext is ".blend" or ".zobj" or ".pak" or ".o2r" or ".otr") return ("character", null);
        SourceModel? read = null;
        if (tab != "Items")
            try { read = await Task.Run(() => ModelImporter.Load(path)); }
            catch (Exception e) when (e is not OutOfMemoryException) { Log($"{Path.GetFileName(path)}: couldn't tell whether it is an item or a character ({e.Message}); importing it as a character."); }
        var kind = read is { FromN64: false } ? PropClassifier.Classify(read) : null;
        string name = Path.GetFileName(path);
        var route = RouteSourceModel(tab, kind, () => Confirm.Ask(this, $"Import {name}", PropText(name, kind!), PropVerbs) switch
        {
            "Use it for an item" => "item",
            "Import as a character" => "character",
            _ => null,
        });
        return (route, read);
    }
}
