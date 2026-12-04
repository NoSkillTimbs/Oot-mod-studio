using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// Characters › Equipment: "Wear the cap", shown only for a Link who wears one (<see cref="LinkCap"/>). Off takes the
/// cap off in the preview at once, the bare head with the hair he has in the opening; Save writes it into the mod.
public sealed partial class MainForm
{
    /// The row's state (one per catalog view).
    internal sealed class LinkCapState
    {
        public readonly ToggleField Wear = new("Wear the cap", true) { Margin = new Padding(0, 2, 8, 2) };
        public readonly Button Save = new() { AutoSize = true, Margin = new Padding(0, 2, 0, 2), Visible = false };
        public readonly WhyLine Why = new() { Margin = new Padding(0, 0, 0, 4) };
        public FlowLayoutPanel? Row;
        public LinkCap.Wearer? Wearer;
        /// The mod the switch is about: the one whose cap is off in view, else the working mod (null: a new one).
        public ModTarget? Mod;
        public bool Saved = true, Saving;
        /// Why there's no cap to take off (another character's model on Link).
        public string? No;
        public int Generation;
        public bool Changed => Wearer != null && No == null && Wear.Checked != Saved;
    }

    readonly Dictionary<CatalogView, LinkCapState> _linkCaps = [];

    LinkCapState Cap(CatalogView v)
    {
        if (!_linkCaps.TryGetValue(v, out var c)) _linkCaps[v] = c = new LinkCapState();
        return c;
    }

    /// The row under the equipment pickers, across both columns; hidden it takes no room.
    void AddLinkCapRow(TableLayoutPanel grid, CatalogView v)
    {
        var c = Cap(v);
        c.Row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = Padding.Empty, Visible = false };
        c.Row.Controls.AddRange([c.Wear, c.Save, c.Why]);
        grid.Controls.Add(c.Row);
        grid.SetColumnSpan(c.Row, 2);
        void Wrap() => c.Why.MaximumSize = new Size(Math.Max(80, grid.ClientSize.Width - c.Why.Margin.Horizontal), 0);   // the reason wraps
        grid.SizeChanged += (_, _) => Wrap();
        Wrap();
        Ui.Tip(c.Wear, "Off: no cap, and the hair Link has in the opening. His body and clothes stay as they are.");
        c.Wear.CheckedChanged += async (_, _) => { ShowLinkCap(c); await ReshowLinkCap(v); };
        c.Save.Click += async (_, _) => await SaveLinkCap(v);
        Gate.Bind(c.Wear, c.Why, () => c.No != null ? GateState.Closed(c.No) : c.Saving ? new GateState(false) : GateState.Ready);
        Gate.Bind(c.Save, null, () => c.Saving ? new GateState(false) : GateState.Ready);
        WorkingModChanged += async _ => { if (!IsDisposed && v.Selected is { } e) await SyncLinkCap(v, e, keepEdit: true); };
    }

    void ShowLinkCap(LinkCapState c)
    {
        if (c.Row == null) return;
        c.Save.Text = WriteLabelFor("Save", c.Mod?.Name ?? PeekWorkingMod()?.Name);
        c.Save.Visible = c.Changed;
        c.Row.Visible = c.Wearer != null;
        Gate.RefreshAll();
    }

    /// The switch for the entry selected: whether there is one, and what the mod has.
    async Task SyncLinkCap(CatalogView v, CatalogEntry e, bool keepEdit)
    {
        var c = Cap(v);
        if (c.Row == null) return;
        int mine = ++c.Generation;
        var w = CapWearerOf(e);
        if (w == null) { c.Wearer = null; c.No = null; ShowLinkCap(c); return; }
        bool edited = keepEdit && ReferenceEquals(c.Wearer, w) && c.Changed, wanted = c.Wear.Checked;
        var working = PeekWorkingMod();
        var files = Winners;
        var (mod, no) = await Task.Run(() =>
        {
            ModTarget? Won(string path) => files.Winner(path, workshopFirst: true)?.Mod;
            var shown = Won(w.Model);
            var m = shown != null && !LinkCap.Worn(shown.Root, w) ? shown : working;
            string? why = LinkCap.WhyNot(_studio, m?.Root, w);
            if (why == null && Won(ResourcePaths.ActorPack(w.Actors[0])) is { } pack && pack.Root != m?.Root) why = LinkCap.WhyNot(_studio, pack.Root, w);
            return (m, why);
        });
        if (mine != c.Generation || IsDisposed) return;
        c.Wearer = w; c.Mod = mod; c.No = no;
        c.Saved = LinkCap.Worn(mod?.Root, w);
        c.Wear.Checked = edited && no == null ? wanted : c.Saved;
        ShowLinkCap(c);
    }

    internal static LinkCap.Wearer? CapWearerOf(CatalogEntry e) => LinkCap.For(e.Id) ?? e.Actors.Select(LinkCap.For).FirstOrDefault(w => w != null);

    /// The model to show for the entry with the switch as it stands: <paramref name="model"/> itself, or a copy with the
    /// cap off (or back on).
    async Task<PreviewModel?> WithLinkCap(CatalogView v, CatalogEntry e, PreviewModel? model, LoadOrderFiles.Hit? from)
    {
        var c = Cap(v);
        if (model == null || c.No != null || c.Wearer is not { } w || CapWearerOf(e) != w) return model;
        bool wear = c.Wear.Checked;
        string? root = from?.Mod.Root;
        string key = $"cap|{w.Key}|{wear}|{(from == null ? "" : LoadOrderFiles.StampOf(from.File))}";
        if (_modelCache.TryGet(key, out var hit)) return hit;
        try
        {
            var made = await Task.Run(() => LinkCap.Shown(_studio, root, w, wear) is { } plain ? PreviewModelLoader.Load(plain, model.Name) : null);
            if (made == null) return model;
            _modelCache.Add(key, made);
            return made;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException)
        {
            Log($"The cap couldn't be shown {(wear ? "on" : "off")}: {ex.Message}", Tone.Warn);
            return model;
        }
    }

    /// Shows the character again with the switch as it is now, from where he was looked at.
    async Task ReshowLinkCap(CatalogView v)
    {
        if (v.Selected is not { } e || v.Viewport is not { } vp) return;
        var cam = vp.Camera;
        var at = (cam.Target, cam.Yaw, cam.Pitch, cam.Distance);
        await SelectCatalogEntry(v, e);
        if (v.Selected != e || vp.IsDisposed) return;
        (cam.Target, cam.Yaw, cam.Pitch, cam.Distance) = at;
        vp.Invalidate();
    }

    async Task SaveLinkCap(CatalogView v)
    {
        var c = Cap(v);
        if (!c.Changed || c.Saving || c.Wearer is not { } w) return;
        if (_studio.Vanilla == null) { NeedSetup(SetupItem.GameDump, "Set your game dump first: Link's hair comes from the game."); return; }
        bool wear = c.Wear.Checked;
        var mod = c.Mod ?? await WorkingModOrAsk($"{w.Words}'s cap", $"{w.Words} without his cap");
        if (mod == null) return;
        await WriteLinkCap(v, mod, w, wear, undo: false);
    }

    /// Writes the cap on or off into the mod, then a toast with Undo.
    async Task WriteLinkCap(CatalogView v, ModTarget mod, LinkCap.Wearer w, bool wear, bool undo)
    {
        var c = Cap(v);
        c.Saving = true; Gate.RefreshAll();
        LinkCap.Result? res = null; Exception? error = null;
        try
        {
            await RunModWriteJob(mod, $"{w.Words}'s cap", wear ? "Put the cap on" : "Take the cap off", (_, progress, writing) =>
            {
                progress.Report((0, 1, w.Words));
                try { res = wear ? LinkCap.On(_studio, writing, w) : LinkCap.Off(_studio, writing, w); }
                catch (Exception e) when (e is not OutOfMemoryException) { error = e; }
                progress.Report((1, 1, ""));
                return res != null;
            });
        }
        finally { c.Saving = false; Gate.RefreshAll(); }
        if (res == null)
        {
            if (error != null) Toast(Tone.Bad, $"{w.Words}'s cap wasn't changed in “{mod.Name}”: {error.Message}");
            return;
        }
        foreach (var s in res.Said) Log("  " + s);
        // what the switch shows is saved now
        if (c.Wearer == w) { c.Wear.Checked = wear; c.Saved = wear; c.Mod = mod; ShowLinkCap(c); }
        await AfterWrite(async () =>
        {
            ModFilesChanged();
            if (v.Selected is not { } e) return;
            if (v.Viewport != null) await ReshowLinkCap(v); else await SyncLinkCap(v, e, keepEdit: false);
        }, "refreshing the lists", Log);
        ToastAction back = new("Undo", () =>
        {
            if (LinkCap.Worn(mod.Root, w) != wear) { Toast(Tone.Warn, "This Undo is out of date: the cap was changed again after it, so nothing was put back."); return; }
            _ = WriteLinkCap(v, mod, w, !wear, undo: true);
        });
        Toast(Tone.Good, $"{w.Words} {(wear ? "wears the cap" + (undo ? " again" : "") : "wears no cap")}: saved in “{mod.Name}”. Install (Ctrl+I) to see it in game.", undo ? [] : [back]);
    }
}
