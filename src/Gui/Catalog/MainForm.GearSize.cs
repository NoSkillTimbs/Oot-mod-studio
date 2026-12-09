using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.GameDraw;

namespace OotModStudio.Gui;

// OWNER: E
/// Characters › Equipment: the Gauntlets and Boots rows (preview only: what the player owns doesn't change) and the
/// Size section (<see cref="GearSizePanel"/>, <see cref="GearSize"/>, 2026-12-02). A size shows in the preview at once
/// (a rigid piece scaled about its attach point, the gauntlets and boots widened about the forearm and lower leg) and is
/// saved with the equipment's Save into the swap the section edits, kept beside its positions so a re-swap keeps it.
/// Adult characters only.
public sealed partial class MainForm
{
    /// The Size section's state, kept with the Position section's (one per catalog view).
    internal sealed class GearSizeState
    {
        public readonly GearSizePanel Panel = new() { Dock = DockStyle.Top };
        public readonly ComboBox Gauntlets = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Gauntlets (preview only)" };
        public readonly ComboBox Boots = new() { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Boots (preview only)" };
        /// The sizes being edited and the ones the swap has (actor -> size; 100 % left out).
        public Dictionary<string, float> Edit = new(StringComparer.Ordinal), Saved = new(StringComparer.Ordinal);
        public GearSize.Mode SavedMode = GearSize.Mode.Repoint;
        /// What this section put on the viewport (taken off again before the next).
        public List<BoundModel> Bound = [];
        public HashSet<string> Hidden = new(StringComparer.Ordinal);
        /// The rigid pieces shown: their actor, kind and the point they are scaled about (model space).
        public Dictionary<LiveAttachment, (string Actor, GearSize.Kind Kind, Vector3 Pivot)> Rigid = new(ReferenceEqualityComparer.Instance);
        /// The worn pieces shown (gauntlets, boots): their actor, the game's own model and its bound copy now drawn.
        public List<(string Actor, GearSize.Kind Kind, PreviewModel Own, BoundModel Bound)> Worn = [];
        /// The clip check of the shown swap's body (made once per body file).
        public string? CheckerKey; public Task<GearSize.Checker?>? Checker;
        public Dictionary<string, (float Mm, string Part, string Pose)> At100 = new(StringComparer.Ordinal);
        public System.Windows.Forms.Timer Settle = new() { Interval = 350 };
        public int ClipGeneration, BoundGeneration;
    }

    readonly Dictionary<CatalogView, GearSizeState> _gearSizes = [];

    GearSizeState Gear(CatalogView v)
    {
        if (!_gearSizes.TryGetValue(v, out var g))
        {
            _gearSizes[v] = g = new GearSizeState();
            g.Gauntlets.Items.AddRange(["None", "Silver Gauntlets", "Golden Gauntlets"]); g.Gauntlets.SelectedIndex = 0;
            g.Boots.Items.AddRange(["None", "Iron Boots", "Hover Boots"]); g.Boots.SelectedIndex = 0;
        }
        return g;
    }

    internal const string GearRowTip = "Shows them in the preview only: what the player owns doesn't change";

    /// The Gauntlets and Boots rows under Mask (the equipment grid): preview only.
    (string Label, ComboBox Pick)[] EquipGearRows(CatalogView v)
    {
        var g = Gear(v);
        foreach (var c in new[] { g.Gauntlets, g.Boots })
        {
            c.SelectedIndexChanged += async (_, _) => await UpdateEquipment(v);
            Ui.Tip(c, GearRowTip);
        }
        return [("Gauntlets", g.Gauntlets), ("Boots", g.Boots)];
    }

    /// Adds rows under the equipment grid's own (label | picker), its label column as wide as the longest label.
    internal static void AddGearRows(TableLayoutPanel grid, (string Label, ComboBox Pick)[] rows)
    {
        grid.SuspendLayout();
        foreach (var (label, pick) in rows)
        {
            pick.Dock = DockStyle.Fill; pick.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(new Label { Text = label });
            grid.Controls.Add(pick);
        }
        grid.ColumnStyles[0] = new ColumnStyle(SizeType.AutoSize);
        foreach (var l in grid.Controls.OfType<Label>())
        {
            l.Dock = DockStyle.None; l.Anchor = AnchorStyles.Left; l.AutoSize = true;
            l.Margin = new Padding(0, 2, 8, 2); l.TextAlign = ContentAlignment.MiddleLeft;
        }
        grid.ResumeLayout(true);
    }

    static Gauntlets GauntletsOf(ComboBox c) => (Gauntlets)Math.Max(0, c.SelectedIndex);
    static Boots BootsOf(ComboBox c) => (Boots)Math.Max(0, c.SelectedIndex);

    /// The Size section, wired to the view.
    Control BuildGearSize(CatalogView v)
    {
        var g = Gear(v);
        var panel = g.Panel;
        panel.SizeChanged += () =>
        {
            if (panel.Picked is not { } piece) return;
            float s = panel.Percent / 100f;
            if (GearSize.IsOne(s)) g.Edit.Remove(piece.Actor); else g.Edit[piece.Actor] = s;
            GearEdited(v);
        };
        panel.PieceChanged += () => ShowGearPiece(v);
        panel.Fit.Click += async (_, _) => await FitGear(v);
        Ui.Tip(panel.Reset, "Back to the piece's own size (100 %)");
        Ui.Tip(panel.Fit, "The smallest size from 100 % up (at most 200 %) at which nothing of this character goes through the piece in Link's poses");
        g.Settle.Tick += (_, _) => { g.Settle.Stop(); _ = ShowGearClip(v); };
        return panel;
    }

    /// A size changed: the preview follows, the Save gate, and the clip line once the slider settles.
    void GearEdited(CatalogView v)
    {
        var g = Gear(v);
        ApplyGearSizes(v);
        ApplyEquipOffsets(v);
        var p = Pos(v);
        bool moved = !SameEdit(p) || !SameSizes(g);
        if (moved != p.Moved) { p.Moved = moved; Gate.RefreshAll(); }
        ShowGearState(v);
        g.Settle.Stop(); g.Settle.Start();
    }

    internal static bool SameSizes(GearSizeState g) =>
        g.Edit.Keys.Concat(g.Saved.Keys).Distinct().All(k => MathF.Abs(g.Edit.GetValueOrDefault(k, 1f) - g.Saved.GetValueOrDefault(k, 1f)) < 0.005f);

    /// The pick shows the piece's size; Fit only for the gauntlets and boots.
    void ShowGearPiece(CatalogView v)
    {
        var g = Gear(v);
        var piece = g.Panel.Picked;
        g.Panel.Percent = piece == null ? 100 : (int)MathF.Round(g.Edit.GetValueOrDefault(piece.Actor, 1f) * 100);
        bool radial = piece != null && GearSize.KindOf(piece.Actor) is { } k && GearSize.Radial(k);
        g.Panel.ShowFit(radial);
        g.Panel.NoteText = GearNote(piece?.Actor, g.SavedMode);
        g.Panel.ClipText = "";
        ShowGearState(v);
        if (radial) _ = ShowGearClip(v);
    }

    /// What a size changes in game, for the piece.
    internal static string GearNote(string? actor, GearSize.Mode mode)
    {
        if (actor == null) return "";
        string where = mode == GearSize.Mode.Replace
            ? "Written over the piece's own model, so the pickups and the inventory show it at this size too."
            : "Only what the character wears changes: the pickups and the inventory keep the game's model.";
        return GearSize.KindOf(actor) is { } k && GearSize.Radial(k)
            ? $"Widens or narrows it about the {(k == GearSize.Kind.Gauntlets ? "forearm" : "lower leg")}; the {(k == GearSize.Kind.Gauntlets ? "hand" : "foot")} keeps its own size. {where}"
            : $"Scaled about where it hangs{(actor.EndsWith("_Mask_", StringComparison.Ordinal) || actor.Contains("_Mask_", StringComparison.Ordinal) ? " (the face point)" : "")}{(GearSize.KindOf(actor) == GearSize.Kind.Sword ? "; its sheath with it" : "")}. {where}";
    }

    /// The Position section's state line names unsaved sizes too.
    void ShowGearState(CatalogView v)
    {
        var g = Gear(v);
        var p = Pos(v);
        p.Panel.StateText = p.Panel.Bone is { } bone ? EquipStateText(p, bone) + (SameSizes(g) ? "" : " · size changed, not saved yet") : SameSizes(g) ? "" : "Size changed, not saved yet";
    }

    /// The sizes the swap the section edits has (read with its positions, <see cref="SyncEquipSaved"/>).
    void SyncGearSaved(CatalogView v, ModTarget? mod, string? swapFmdb)
    {
        var g = Gear(v);
        var kept = mod != null && swapFmdb != null ? EquipmentOffsets.LoadSizes(mod.Root, swapFmdb) : EquipmentOffsets.SizeSet.None;
        g.Saved = new Dictionary<string, float>(kept.Pieces, StringComparer.Ordinal);
        g.SavedMode = kept.Mode;
        g.Edit = new Dictionary<string, float>(g.Saved, StringComparer.Ordinal);
        g.At100.Clear();
        ShowGearPiece(v);
    }

    /// After the equipment was attached: the rigid pieces' actors and pivots, the gauntlets and boots on the body (the
    /// game's own models at their size), and the pieces in the Size pick.
    async Task GearAttached(CatalogView v, List<(LiveAttachment Live, EquipmentSlot Slot)> live)
    {
        var g = Gear(v);
        var p = Pos(v);
        bool adult = p.User == "Player_Adult";
        g.Gauntlets.Enabled = adult; g.Boots.Enabled = adult;
        g.Rigid.Clear();
        var pieces = new List<GearSizePanel.Piece>();
        foreach (var (l, slot) in live)
        {
            string? actor = ActorOfSlot(v, slot, p.User);
            if (actor == null || GearSize.KindOf(actor) is not { } kind || GearSize.Radial(kind)) continue;
            g.Rigid[l] = (actor, kind, GearSize.Pivot(l.Attachment.Model, kind));
            if (!pieces.Exists(x => x.Actor == actor)) pieces.Add(new(actor, _catalog?.Get((slot == EquipmentSlot.Mask ? (v.Mask.SelectedItem as EquipItem)?.Id : null) ?? actor)?.DisplayName ?? FriendlyNames.For(actor)));
        }
        // the gauntlets and boots: the game's own models (never a size copy in a mod), bound to the body by bone name
        int mine = ++g.BoundGeneration;
        var gl = adult ? GauntletsOf(g.Gauntlets) : Gauntlets.None;
        var bt = adult ? BootsOf(g.Boots) : Boots.None;
        var holder = EquipHolder(v, p.User);
        List<(string Actor, GearSize.Kind Kind, PreviewModel Own, IReadOnlySet<string> Hidden)> worn = [];
        HashSet<string> body = new(StringComparer.Ordinal);
        if (gl != Gauntlets.None || bt != Boots.None)
        {
            try
            {
                (worn, body) = await Task.Run(() => WornGear(p2 => ModdedRomfs.Read(_studio, p2, holder?.Mod.Root)?.Plain, p2 => ModdedRomfs.ReadGame(_studio, p2)?.Plain, gl, bt));
            }
            catch (Exception e) { Log($"Couldn't load the gauntlets or boots for the preview: {e.Message}"); }
        }
        if (mine != g.BoundGeneration) return;
        g.Worn.Clear();
        foreach (var w in worn)
        {
            g.Worn.Add((w.Actor, w.Kind, w.Own, new BoundModel { Model = w.Own, HiddenMaterials = new HashSet<string>(w.Hidden, StringComparer.Ordinal) }));
            pieces.Add(new(w.Actor, GearSize.WornWords(w.Actor) ?? w.Actor));
        }
        if (v.Viewport is { } vp)
        {
            foreach (var b in g.Bound) vp.BoundModels.Remove(b);
            foreach (var h in g.Hidden) vp.HiddenMaterials.Remove(h);
            g.Bound = g.Worn.Select(w => w.Bound).ToList();
            g.Hidden = body;
            vp.BoundModels.AddRange(g.Bound);
            vp.HiddenMaterials.UnionWith(body);
        }
        g.Panel.Enabled = adult;
        g.Panel.SetPieces(adult ? pieces : []);
        if (!adult && pieces.Count > 0) g.Panel.NoteText = "Sizes are for adult characters only.";
        ShowGearPiece(v);
        ApplyGearSizes(v);
        ApplyEquipOffsets(v);
    }

    /// The gauntlets and boots the game draws on the adult player in this state: each piece's own game model and the
    /// materials of it the game hides, and the body materials the worn pieces hide (<paramref name="read"/>: the
    /// swap's mod over the game, so the body's hide groups are the swap's).
    internal static (List<(string Actor, GearSize.Kind Kind, PreviewModel Own, IReadOnlySet<string> Hidden)> Worn, HashSet<string> Body)
        WornGear(Func<string, byte[]?> read, Func<string, byte[]?> game, Gauntlets gl, Boots bt)
    {
        var res = new List<(string, GearSize.Kind, PreviewModel, IReadOnlySet<string>)>();
        var plan = GameDrawModel.Resolve(new PackActorDocs(read), "Player_Adult", new GameDrawState(Tunic.Kokiri, gl, bt));
        foreach (var d in plan.Models.Skip(1).Where(d => d.Role is DrawRole.Gauntlets or DrawRole.Boots))
        {
            if (GearSize.KindOf(d.Actor) is not { } kind || GearSize.GameModelOf(game, d.Actor) is not { } gm || game(gm) is not { } bytes) continue;
            res.Add((d.Actor, kind, PreviewModelLoader.Load(bytes, Path.GetFileName(gm)), d.HiddenMaterials));
        }
        return (res, new HashSet<string>(plan.Wearer.HiddenMaterials, StringComparer.Ordinal));
    }

    /// The actor of the sword, shield or mask picked above.
    string? ActorOfSlot(CatalogView v, EquipmentSlot slot, string user)
    {
        string? id = slot switch
        {
            EquipmentSlot.Sword => (v.Sword.SelectedItem as EquipItem)?.Id,
            EquipmentSlot.Shield => (v.Shield.SelectedItem as EquipItem)?.Id,
            EquipmentSlot.Mask => (v.Mask.SelectedItem as EquipItem)?.Id,
            _ => null,
        };
        if (string.IsNullOrEmpty(id)) return null;
        return _catalog?.BindingsFor(id, user).FirstOrDefault()?.EquipmentActor is { Length: > 0 } a ? a : id;
    }

    /// The gauntlets and boots drawn at their edited size (a copy of the game's model with its vertices moved).
    void ApplyGearSizes(CatalogView v)
    {
        var g = Gear(v);
        if (v.Viewport is not { } vp) return;
        for (int i = 0; i < g.Worn.Count; i++)
        {
            var w = g.Worn[i];
            var model = GearSize.Scaled(w.Own, w.Kind, g.Edit.GetValueOrDefault(w.Actor, 1f));
            if (ReferenceEquals(model, w.Bound.Model)) continue;
            var nb = new BoundModel { Model = model, HiddenMaterials = w.Bound.HiddenMaterials };
            int at = vp.BoundModels.IndexOf(w.Bound);
            if (at >= 0) vp.BoundModels[at] = nb;
            int gi = g.Bound.IndexOf(w.Bound);
            if (gi >= 0) g.Bound[gi] = nb;
            g.Worn[i] = (w.Actor, w.Kind, w.Own, nb);
        }
        vp.Invalidate();
    }

    /// The model-space scale of a rigid piece shown (before its placement), identity at 100 %.
    Matrix4x4 GearMatrix(CatalogView v, LiveAttachment l)
    {
        var g = Gear(v);
        return g.Rigid.TryGetValue(l, out var r) ? GearSize.RigidMatrix(r.Pivot, g.Edit.GetValueOrDefault(r.Actor, 1f)) : Matrix4x4.Identity;
    }

    // ------------------------------------------------------------------ the clip line and Fit

    /// The clip check of the shown swap's body (from the mod that holds it), made once per body file; null: no
    /// swapped body to check.
    Task<GearSize.Checker?>? GearChecker(CatalogView v)
    {
        var g = Gear(v);
        var p = Pos(v);
        if (p.User != "Player_Adult" || p.SwapModel is not { } body || EquipHolder(v, p.User) is not { } holder) return null;
        string key = $"{p.SwapModelKey}|{holder.Mod.Root}";
        if (key != g.CheckerKey || g.Checker == null)
        {
            g.CheckerKey = key;
            g.At100.Clear();
            string root = holder.Mod.Root;
            g.Checker = Task.Run<GearSize.Checker?>(() =>
            {
                try { return GearSize.Checker.Make(body, "Player_Adult", x => ModdedRomfs.Read(_studio, x, root)?.Plain, x => ModdedRomfs.ReadGame(_studio, x)?.Plain); }
                catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException) { return null; }
            });
        }
        return g.Checker;
    }

    /// The clip line for the picked gauntlets or boots at the edited size.
    async Task ShowGearClip(CatalogView v)
    {
        var g = Gear(v);
        if (g.Panel.Picked is not { } piece || GearSize.KindOf(piece.Actor) is not { } kind || !GearSize.Radial(kind)) return;
        int mine = ++g.ClipGeneration;
        if (GearChecker(v) is not { } task) { g.Panel.ClipText = "The clip check needs this character swapped onto Adult Link in a mod."; return; }
        float s = g.Edit.GetValueOrDefault(piece.Actor, 1f);
        if (string.IsNullOrEmpty(g.Panel.ClipText)) g.Panel.ClipText = "Checking what goes through…";
        var checker = await task;
        if (mine != g.ClipGeneration) return;
        if (checker == null || !checker.Pieces.ContainsKey(piece.Actor)) { g.Panel.ClipText = "The clip check couldn't read this piece."; return; }
        var (at100, now) = await Task.Run(() =>
        {
            var a = g.At100.TryGetValue(piece.Actor, out var x) ? x : checker.Measure(piece.Actor, 1f);
            return (a, GearSize.IsOne(s) ? a : checker.Measure(piece.Actor, s));
        });
        g.At100[piece.Actor] = at100;
        if (mine != g.ClipGeneration) return;
        g.Panel.ClipText = GearSize.ClipLine(piece.Words, at100, now, s);
    }

    /// "Fit to this character": the smallest size with nothing through (up to 200 %), shown and kept as the edit.
    async Task FitGear(CatalogView v)
    {
        var g = Gear(v);
        if (g.Panel.Picked is not { } piece) return;
        if (GearChecker(v) is not { } task) { g.Panel.ClipText = "Fit needs this character swapped onto Adult Link in a mod."; return; }
        g.Panel.Fit.Enabled = false;
        try
        {
            g.Panel.ClipText = "Finding the size that fits…";
            var checker = await task;
            if (checker == null || !checker.Pieces.ContainsKey(piece.Actor)) { g.Panel.ClipText = "The clip check couldn't read this piece."; return; }
            var (size, left, part) = await Task.Run(() => checker.Fit(piece.Actor));
            if (g.Panel.Picked?.Actor != piece.Actor) return;
            g.Panel.Percent = (int)MathF.Round(size * 100);
            if (GearSize.IsOne(size)) g.Edit.Remove(piece.Actor); else g.Edit[piece.Actor] = size;
            GearEdited(v);
            g.Settle.Stop();
            await ShowGearClip(v);
            if (left > 0) g.Panel.ClipText += $". No size up to {GearSize.Percent(GearSize.Max)} clears all of it; this one clears the most without getting too big.";
        }
        finally { g.Panel.Fit.Enabled = true; }
    }

    // ------------------------------------------------------------------ saving

    /// Writes the edited sizes into the swap (<see cref="EquipmentOffsets.ApplySizes"/>) in a write session, then a
    /// toast with Undo (the sizes before). False when nothing was saved.
    async Task<bool> WriteGearSizes(CatalogView v, ModTarget mod, SwappedPlayer swap, Dictionary<string, float> prev, Dictionary<string, float> next, GearSize.Mode mode, bool undo)
    {
        var p = Pos(v);
        var g = Gear(v);
        p.Saving = true; Gate.RefreshAll();
        GearSize.Result? res = null; Exception? error = null;
        try
        {
            await RunModWriteJob(mod, undo ? "putting the equipment sizes back" : "the equipment size", undo ? "Put the sizes back" : "Save equipment size", (_, progress, _) =>
            {
                progress.Report((0, 1, swap.NewModel));
                try { res = (GearApplyForTests ?? EquipmentOffsets.ApplySizes)(_studio, mod, "Player_Adult", new EquipmentOffsets.SizeSet(next, mode)); }
                catch (Exception e) { error = e; }
                progress.Report((1, 1, ""));
                return res != null;
            });
        }
        finally { p.Saving = false; }
        if (res == null)
        {
            if (error != null) Toast(Tone.Bad, $"The equipment size wasn't saved in “{mod.Name}”: {error.Message}");
            Gate.RefreshAll();
            return false;
        }
        if (EquipSwapChoice.KeyOf(mod, "Player_Adult") == p.SavedKey)
        {
            g.Saved = next.Where(kv => !res.Failed.Contains(kv.Key) && !GearSize.IsOne(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            g.SavedMode = mode;
            if (undo) { g.Edit = new(g.Saved, StringComparer.Ordinal); ShowGearPiece(v); ApplyGearSizes(v); ApplyEquipOffsets(v); }
            p.Moved = !SameEdit(p) || !SameSizes(g);
            ShowGearState(v);
        }
        foreach (var n in res.Notes) Log("  " + n);
        foreach (var w in res.Warnings) Log("  " + w, Tone.Warn);
        await AfterWrite(() => { ModFilesChanged(); return Task.CompletedTask; }, "refreshing the lists", Log);
        Gate.RefreshAll();
        string where = $"saved in “{mod.Name}”. Install (Ctrl+I) to see it in game.";
        string text = undo ? $"Put the equipment sizes on {swap.Name} back: {where}" : $"{GearSizeText(swap.Name, prev, next)}: {where}";
        var kept = EquipmentOffsets.LoadSizes(mod.Root, swap.Fmdb);
        ToastAction undoIt = new("Undo", () =>
        {
            // an older toast's Undo: only while the mod still holds the sizes this save kept
            var now = EquipmentOffsets.LoadSizes(mod.Root, swap.Fmdb);
            if (now.Mode != kept.Mode || now.Pieces.Count != kept.Pieces.Count || kept.Pieces.Any(kv => now.Pieces.GetValueOrDefault(kv.Key) != kv.Value))
            { Toast(Tone.Warn, "This Undo is out of date: the sizes were changed again after it, so nothing was put back."); return; }
            _ = WriteGearSizes(v, mod, swap, next, prev, mode, undo: true);
        });
        Toast(res.Warnings.Count > 0 ? Tone.Warn : Tone.Good, text + (res.Warnings.Count > 0 ? " (see Details)" : ""),
              res.Warnings.Count > 0 ? [undoIt, new ToastAction("Details", () => OpenActivity())] : [undoIt]);
        return true;
    }

    /// Tests: what Save writes the sizes with, in place of <see cref="EquipmentOffsets.ApplySizes"/>.
    internal static Func<Studio, ModTarget, string, EquipmentOffsets.SizeSet, GearSize.Result>? GearApplyForTests;

    /// "Sized the Golden Gauntlets to 118 % and the Mirror Shield back to 100 % on Ruto".
    internal static string GearSizeText(string name, IReadOnlyDictionary<string, float> prev, IReadOnlyDictionary<string, float> next)
    {
        var parts = new List<string>();
        foreach (var a in prev.Keys.Concat(next.Keys).Distinct().Order(StringComparer.Ordinal))
        {
            float was = prev.GetValueOrDefault(a, 1f), now = next.GetValueOrDefault(a, 1f);
            if (MathF.Abs(was - now) < 0.005f) continue;
            string words = GearSize.WornWords(a) ?? FriendlyNames.For(a);
            parts.Add(GearSize.IsOne(now) ? $"the {words} back to 100 %" : $"the {words} to {GearSize.Percent(now)}");
        }
        return parts.Count == 0 ? $"Kept the equipment sizes on {name}" : $"Sized {And(parts)} on {name}";
    }
}
