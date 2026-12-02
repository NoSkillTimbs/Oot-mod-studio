using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

/// Items › right panel › "Swap model": the Characters swap for items, with items as the only sources. The same
/// <see cref="SwapPanel"/> (in its item words: "Give the Kokiri Sword another model"), the same source list (the same
/// kind first: a sword for a sword), the same preview of the picked source in the centre, the same button, card and
/// working-mod rule (none: a new mod "Master Sword as Kokiri Sword" is made). The swap itself is
/// <see cref="ItemModelSwap"/>: the character swap's, with the item's attach offsets and its sheath pair.
/// The Characters page's own wiring (MainForm.Import.cs) is left as it is; what both use (the working-mod menu, the
/// card, the flip back to the target) is shared.
public sealed partial class MainForm
{
    /// The Items sub-tab used last (this session): the page opens on it again.
    string _lastItemTab = SwapPanel.ItemTabs[0];

    /// Items › right panel: SubTabs "Item | Swap model" over the item's page (replace, add original, animate) and the
    /// Swap panel. On the swap page the side panel's title is the panel's heading.
    void BuildItemSwapTab(CatalogView v, SidePanel right, Panel itemPage)
    {
        var panel = v.Swap = new SwapPanel { Visible = false, ShowHeading = false, ForItems = true };
        string itemTitle = right.Title;
        var tabs = v.RightTabs = new SubTabs(SwapPanel.ItemTabs) { Dock = DockStyle.Top };
        right.Body.AutoScroll = false;
        // docked from the last added: the tabs on top, then whichever page is shown fills the rest
        right.Body.Controls.Add(panel);
        right.Body.Controls.Add(itemPage);
        right.Body.Controls.Add(tabs);
        string? lastSourcesKey = null;
        void ShowPage(int i)
        {
            itemPage.Visible = i == 0;
            panel.Visible = i == 1;
            right.Title = SwapTitle(i, itemTitle, panel.Heading);
            if (i == 1)
            {
                // worked out again only when what the list is made from changed since this page last filled it
                var key = SwapSourcesKey(v);
                if (key != lastSourcesKey) { FillItemSwapSources(v); lastSourcesKey = key; }
                if (panel.Sources.Selected is { } s && v.Selected is { } target) _ = PreviewItemSwapSource(v, s.Entry, target, v.SwapGen);
            }
            else _ = RestoreTargetPreview(v);
        }
        int start = Math.Max(0, Array.IndexOf(SwapPanel.ItemTabs, _lastItemTab));
        tabs.Selected = start;
        ShowPage(start);
        tabs.SelectedChanged += i => { ShowPage(i); _lastItemTab = SwapPanel.ItemTabs[i]; };
        panel.HeadingChanged += h => { if (tabs.Selected == 1) right.Title = h; };
        panel.SourceChanged += async s => await ItemSwapSourcePicked(v, s);
        panel.PrimaryClicked += async () => await RunItemSwap(v);
        panel.FromFileClicked += async () => await UseOwnModel(v.Selected);   // the item import (MainForm.ItemImport.cs)
        panel.IntoClicked += anchor => SwapIntoMenu(v, anchor);
        panel.SetUpDump = () => OpenSetup(SetupItem.GameDump);
        // "Only the same kind" (1.5.2): on by default, remembered
        panel.SetOnlyGood(_cfg.ItemSwapOnlyGood);
        var saveSoon = Ui.Debounce(this, 2000, _cfg.Save);
        panel.OnlyGoodChanged += on => { _cfg.ItemSwapOnlyGood = on; saveSoon(); };
        WorkingModChanged += _ => SyncSwapWorkingMod(v);
        _onCatalogChanged.Add(() => FillItemSwapSources(v));
    }

    /// Items' right panel at the sub-tab named ("Item" / "Swap model"); false when there is no such sub-tab.
    /// For ShowTab("Items", sub): MainForm.Integration.cs's ShowSubTab would call it (not wired there yet).
    internal bool ShowItemsSub(string sub)
    {
        if (_itemsView?.RightTabs is not { } tabs || Array.IndexOf(SwapPanel.ItemTabs, sub) is not (>= 0 and var i)) return false;
        tabs.Selected = i;
        return true;
    }

    /// The panel's sources for the selected item: every other item (never a character, never the item itself), the
    /// same kind first (ItemModelSwap.Candidates), "in your mods" from the load order, the ones that can't be used
    /// greyed with the reason. Grouped by the item's group in the Studio design.
    void FillItemSwapSources(CatalogView v)
    {
        if (v.Swap is not { } panel) return;
        var target = v.Selected;
        panel.SetTarget(target?.DisplayName, false, _studio.Vanilla != null);
        SyncSwapWorkingMod(v);
        if (_catalog == null || target == null) { panel.SetSources([]); return; }
        var candidates = ItemModelSwap.Candidates(_catalog, target);
        // look-alikes ("Bow And Arrow Fire"…): each says its model
        var which = SwapSourceList.TellApart(candidates.Select(c => c.Entry), _ => null);
        LoadOrderFiles.View? winners;
        try { winners = Winners.Snapshot(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { winners = null; }
        panel.SetSources(candidates
            .Select(c => new SwapSource(c.Entry, c.Entry.DisplayName, c.SameKind, c.FitLine, InYourMods(c.Entry, winners), c.Unusable,
                                        which.GetValueOrDefault(c.Entry), c.SameKind ? SwapSourceList.SameKindPlace : CatalogRules.GroupOf(c.Entry, false, true)))
            .ToList());
    }

    /// A source was picked: the centre previews it ("Master Sword → as the Kokiri Sword") and the item swap works out,
    /// for this source only, which actors change and whether the sheath goes with it (the button says "Checking…").
    async Task ItemSwapSourcePicked(CatalogView v, SwapSource? s)
    {
        if (v.Swap is not { } panel) return;
        int gen = ++v.SwapGen;
        v.ItemSwapReq = null;
        v.SwapRoute = SwapRoute.None;
        var target = v.Selected;
        if (s == null || target == null) { panel.SetRoute(SwapRoute.None); await RestoreTargetPreview(v); return; }
        if (panel.Visible) _ = PreviewItemSwapSource(v, s.Entry, target, gen);
        if (_studio.Vanilla == null) { panel.SetRoute(SwapRoute.None); return; }
        if (s.Unusable != null) { panel.SetRoute(SwapRoute.Refused, s.Unusable); return; }
        if (ItemModelSwap.ModelOf(s.Entry) is not { } sm || ItemModelSwap.ModelOf(target) is not { } tm) { panel.SetRoute(SwapRoute.Refused, $"{s.Name} has no model file to swap in"); return; }
        panel.SetRoute(SwapRoute.Checking);
        try
        {
            var index = await ActorIndex.ForAsync(_studio);
            var req = await Task.Run(() => ItemModelSwap.Resolve(index, sm, tm, s.Name, target.DisplayName));
            if (gen != v.SwapGen) return;   // another source (or item) was picked meanwhile
            v.ItemSwapReq = req;
            v.SwapRoute = req.CanSwap ? SwapRoute.Direct : SwapRoute.Refused;
            panel.SetRoute(v.SwapRoute, req.CanSwap ? null : req.WhyNot);
        }
        catch (Exception e)
        {
            if (gen != v.SwapGen) return;
            Log($"Couldn't read the game's actors: {e.Message}");
            v.SwapRoute = SwapRoute.Refused;
            panel.SetRoute(SwapRoute.Refused, $"The game's items couldn't be read ({e.Message})");
        }
    }

    /// The picked source in the centre as the game will show it on the target: its own model, its own size (the
    /// swap keeps both), titled "Master Sword → as the Kokiri Sword", with the two lengths.
    async Task PreviewItemSwapSource(CatalogView v, CatalogEntry source, CatalogEntry target, int gen)
    {
        v.Viewport ??= CreateViewport(v.Frame);
        if (v.Viewport == null) return;
        var (model, _) = await LoadCatalogModel(source, useMods: false);
        if (gen != v.SwapGen || v.Selected != target || v.Swap is not { Visible: true }) return;
        if (!v.SwapPreviewing) RememberShownTarget(v);   // put back as it was on the flip back (RestoreTargetPreview)
        v.SwapPreviewing = true;
        v.Player.SetPlaying(false);
        v.Viewport.Attachments.Clear();
        v.Frame.Title = $"{source.DisplayName} → as the {target.DisplayName}";
        v.Frame.Description = model != null ? PreviewWords(source.DisplayName, target.DisplayName, model, v.SourceModel)
                                            : $"{source.DisplayName}'s model couldn't be read for the preview.";
        bool keepSet = model != null && ScopeOfViewport(v.Viewport) == LoadOrderScope && NoModdedTextures(model);
        await ShowInViewport(v.Viewport, model, null, () => gen == v.SwapGen && v.Selected == target && v.Swap is { Visible: true }, loadOrderTextures: keepSet);
    }

    /// "Master Sword's own model at its own size: 1.05 m long (the Kokiri Sword: 0.62 m) · 3,210 triangles".
    internal static string PreviewWords(string source, string target, PreviewModel model, PreviewModel? targetModel)
    {
        float l = ModelLength(model), tl = targetModel != null ? ModelLength(targetModel) : 0;
        string size = l > 0 ? $"{Metres(l)} long" + (tl > 0 ? $" (the {target}: {Metres(tl)})" : "") : "";
        return $"{source}'s own model at its own size{(size.Length > 0 ? ": " + size : "")} · {model.Meshes.Sum(x => x.Indices.Length / 3):N0} triangles";
    }

    static string Metres(float m) => m >= 1 ? $"{m:0.00} m" : $"{m * 100:0} cm";

    /// The longest side of a model's bind-pose box (metres), 0 for no mesh.
    internal static float ModelLength(PreviewModel m)
    {
        var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
        bool any = false;
        foreach (var mesh in m.Meshes)
            foreach (var p in mesh.Positions) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); any = true; }
        if (!any) return 0;
        var d = hi - lo;
        return MathF.Max(d.X, MathF.Max(d.Y, d.Z));
    }

    /// The swap: every actor showing the item's model shows the source's own model, written into the working mod.
    /// With none, a mod "Master Sword as Kokiri Sword" is made and becomes the working mod, no dialog (as the
    /// Characters swap does). The button gives its place to a meter with Cancel; a card replaces the list.
    async Task RunItemSwap(CatalogView v)
    {
        if (v.Swap is not { } panel || v.Selected is not { } target || panel.Sources.Selected is not { } s) return;
        if (v.SwapRoute != SwapRoute.Direct || v.ItemSwapReq is not { CanSwap: true } req) return;
        var source = s.Entry;
        bool hadMod = WorkingMod != null;
        string newName = SwapPanel.NewModName(source.DisplayName, target.DisplayName, _studio.Library.Mods.Select(m => m.Name));
        string what = $"the {target.DisplayName} with the {source.DisplayName}'s model";
        var (into, made) = hadMod ? (await WorkingModOrAsk(what), false) : await HoldingMadeNews(Flow, () => WorkingModOrAsk(what, newName), RefreshMods);
        if (into == null) return;
        SyncSwapWorkingMod(v);
        using var cancel = new CancellationTokenSource();
        panel.BeginRun(() => { cancel.Cancel(); Log("Cancel: the swap stops after the file it is making…"); });
        Log($"Swapping the {source.DisplayName}'s model onto the {target.DisplayName}, into \"{into.Name}\"…");
        List<ModelSwap.Done> done;
        // installs and the install check wait while the mod is half-written (after an install copying the mods now)
        using var writing = await OpenModWriteAsync(into, "the item swap");
        try
        {
            var progress = new SyncProgress<(double Fraction, string File)>(x => UI(() => panel.Progress(x.Fraction, x.File)));
            done = await Task.Run(() => ItemModelSwap.Run(_studio, req, into, ItemModelSwap.Options(), progress, cancel.Token));
        }
        catch (Exception e)
        {
            writing.Fail();
            panel.EndRun();
            Log($"The swap failed: {e.Message}");
            ShowSwapCard(v, SwapPanel.WithRetry(ResultCards.ForSwapFailed(source.DisplayName, target.DisplayName, e.Message), () => RunItemSwap(v)));
            if (made) SayMadeForSwap(v, into);
            return;
        }
        // the files are written from here on: what follows reports and refreshes, and nothing in it may say the swap failed
        panel.EndRun();
        bool stopped = done.Count < req.TargetCount || done.Any(d => d.Cancelled);
        if (stopped) writing.Fail(); else writing.Commit();
        LogItemSwap(source, target, req, into.Name, done);
        await AfterWrite(() => { ModFilesChanged(); FillItemSwapSources(v); return Task.CompletedTask; }, "refreshing the lists", Log);
        bool on = LibraryModAt(into)?.Enabled == true;
        int written = done.Sum(d => d.Result.Written.Count);
        if (stopped)
        {
            Log($"The swap was cancelled: {written} file(s) kept in \"{into.Name}\". Swap again to finish it.");
            ShowSwapCard(v, SwapPanel.WithRetry(SwapCancelledCard(source.DisplayName, target.DisplayName, into.Name, on, written), () => RunItemSwap(v)));
        }
        else
        {
            var result = ResultCards.ForSwap(source.DisplayName, target.DisplayName, false, into.Name, on, changesWaiting: on,
                written, done.SelectMany(d => d.Problems).ToList(), done.Sum(d => d.Result.Warnings.Count));
            if (req.Sheath != null) result = result with { Summary = result.Summary + " · its sheath too" };
            ShowSwapCard(v, SwapPanel.WithSwapAnother(result, () => { SwapAnother(v); return Task.CompletedTask; }));
        }
        if (made) SayMadeForSwap(v, into);
        // the preview shows the item as the mod now has it (on or off)
        v.SwapPreviewing = false;
        if (v.Selected == target) await AfterWrite(() => ShowItemAsModHasIt(v, target, into), "reloading the preview", Log);
    }

    /// What an item swap wrote, per actor.
    void LogItemSwap(CatalogEntry source, CatalogEntry target, ItemModelSwap.Request req, string modName, List<ModelSwap.Done> done)
    {
        Log($"The {target.DisplayName} now shows the {source.DisplayName}'s own model in \"{modName}\" ({done.Sum(d => d.Result.Written.Count)} files): " +
            $"its look and size are the {source.DisplayName}'s; only where it sits in the hand and on the back follows the {source.DisplayName}" +
            (req.Sheath != null ? $", and its sheath shows the {source.DisplayName}'s sheath." : "."));
        foreach (var (p, r, problems) in done)
        {
            Log($"  {p.TargetActor}: {r.Written.Count} files{(r.Unchanged.Count > 0 ? $" ({r.Unchanged.Count} already as they should be)" : "")}");
            foreach (var n in r.Notes) Log("    " + n);
            foreach (var w in r.Warnings) Log("    warning: " + w);
            foreach (var x in problems) Log("    problem: " + x);
        }
    }

    /// After a swap: the item selected again (as the enabled mods show it), then, when the mod the swap went into
    /// isn't what the game shows yet (it is off, or another mod wins), the item as that mod has it, through its
    /// pack's ModelInfo (ItemModelSwap.ShownModel, ModModels.RedirectedModel), titled with the mod's name.
    async Task ShowItemAsModHasIt(CatalogView v, CatalogEntry target, ModTarget into)
    {
        await SelectCatalogEntry(v, target);
        if (v.Selected != target || v.Viewport is not { } vp) return;
        if (v.ShowMods.Checked && v.ModName == into.Name) return;   // the enabled mods already show it
        var shown = await Task.Run(() => ItemModelSwap.ShownModel(_studio, target, into.Root));
        if (shown == null || ModdedRomfs.Override(into.Root, shown) is not { } file || v.Selected != target) return;
        var model = await LoadPreviewModel(file, shown);
        if (model == null || v.Selected != target) return;
        await ShowInViewport(vp, model, into.Root, () => v.Selected == target && !v.SwapPreviewing);
        if (v.Selected != target || !ReferenceEquals(vp.Model, model)) return;
        v.SourceModel = model;
        v.Player.Show(model, model);
        v.Frame.Title = $"{target.DisplayName} in “{into.Name}”";
        v.Frame.Description = $"As the game shows it once “{into.Name}” is on: {model.Meshes.Sum(x => x.Indices.Length / 3):N0} triangles · {model.Bones.Count} bones · {shown}";
    }
}
