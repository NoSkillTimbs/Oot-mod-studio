using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

// OWNER: E
/// Characters › Equipment › Position: moving where the equipment sits on a swapped player. The shield on her back
/// and the sword in her hand follow attach bones (Pod_A, Weapon_L/Weapon_R) the swap gives Link's placement; on a
/// bigger or smaller character they sit wrong, and the equipment's own offsets are shared with Link. So the attach
/// bone moves in her model (<see cref="EquipmentOffsets"/>): the sliders move the preview at once, Save writes only
/// the model files of the working mod's swap (a few seconds) and keeps the offsets in the mod for the next swap.
/// Each point keeps what set it (auto-fitted, set by hand, reset): a swap made again never fits over a point set by
/// hand or reset (FIT-C1). Save, Auto-fit and Undo write inside a write session (FIT-B1): an install waits for them.
/// 1.5.4: a mask is a point too (Head_2, the face: hung by its own inverse bind as the game does, not on Head), every
/// point turns as well as moves (<see cref="EquipmentOffsets.Point.Turn"/>), and the player the equipment is for is
/// the one the working mod swaps the shown character onto (<see cref="SwappedOnto"/>: Save was off for Dampé).
/// 1.5.4 test 4: the swap is edited from either side (<see cref="EquipSwapChoice"/>): the player's own entry showing
/// a mod's body (Link › Adult with Dampé on him) edits that swap and saves it into the mod that holds it, as Dampé's
/// entry does; Save was off there with "pick Dampe_001 in the list to move Dampe_001's equipment".
public sealed partial class MainForm
{
    /// The Position section's state for one catalog view (Characters only).
    internal sealed class EquipPositionState
    {
        public readonly AttachPositionPanel Panel = new() { Dock = DockStyle.Top };
        /// The positions being edited and the ones the working mod has, bone -> metres in the character's model space.
        public Dictionary<string, Vector3> Edit = new(StringComparer.Ordinal), Saved = new(StringComparer.Ordinal);
        /// The turns being edited and the ones the working mod has, bone -> degrees about the model's axes (1.5.4).
        public Dictionary<string, Vector3> EditTurns = new(StringComparer.Ordinal), SavedTurns = new(StringComparer.Ordinal);
        /// The working mod's attach points with what set each (<see cref="EquipmentOffsets.Points"/>); Saved is their moves.
        public Dictionary<string, EquipmentOffsets.Point> SavedPoints = new(StringComparer.Ordinal);
        /// Why the working mod's offsets file couldn't be read (<see cref="EquipmentOffsets.ReadProblem"/>): what set
        /// each point is then not known, and the section says this instead of "Where the swap puts it". Null: it read.
        public string? ReadProblem;
        /// "mod root|player" the saved positions were read for.
        public string? SavedKey;
        /// The attachments shown and how each follows its attach bone (see <see cref="EquipFrame"/>).
        public List<LiveAttachment> Live = [];
        /// The equipment on each attach point ("shield", "sword"), for the toast.
        public Dictionary<string, List<string>> Items = new(StringComparer.Ordinal);
        /// The character's own directions in its model's axes: +1 or −1 for X to her right and Z to her front.
        public float Right = -1, Front = 1;
        public string User = "Player_Child";
        public bool Saving;
        /// The mods' player swaps (read from their packs), per "mod root|player", by "root|pack|pack time".
        public Dictionary<string, (string Key, SwappedPlayer? Swap)> Swaps = new(StringComparer.Ordinal);
        /// The swapped model as the mod has it (its attach bones where the game has them), by file and time.
        public string? SwapModelKey; public PreviewModel? SwapModel;
        /// The offsets the mod kept when that model was read: the file has its attach bones moved by these.
        public Dictionary<string, Vector3> SwapModelMoved = new(StringComparer.Ordinal);
        /// The turns the mod kept when that model was read: the file has its attach bones turned by these.
        public Dictionary<string, Vector3> SwapModelTurned = new(StringComparer.Ordinal);
        public bool Moved;   // Edit or EditTurns differs from Saved or SavedTurns (the Save gate is worked out again when this flips)
    }

    /// An attachment and how a move and turn of its attach bone moves it: Offset = Base * Pre * T(move in the frame's
    /// space) without a turn; with one, Base * Pre * Inv⁻¹ * (turn about Pivot, then the move) * Inv, the frame's
    /// space being Inv (model space -> the bone the attachment follows, or the attach bone's parent). Pivot: the attach
    /// bone's rest place in that model space, before any saved move.
    internal sealed record LiveAttachment(Attachment Attachment, Matrix4x4 Base, Matrix4x4 Pre, Matrix4x4 Inv, string Bone, Vector3 Pivot = default);

    readonly Dictionary<CatalogView, EquipPositionState> _equipPositions = [];

    EquipPositionState Pos(CatalogView v)
    {
        if (!_equipPositions.TryGetValue(v, out var p)) _equipPositions[v] = p = new EquipPositionState();
        return p;
    }

    static string PlayerWords(string player) => EquipSwapChoice.PlayerWords(player);

    /// The selected entry is the player himself (Link › Adult), not played on another body: with the mods' models
    /// shown it draws the body a mod swaps onto him, and the section edits that swap (1.5.4 test 4).
    static bool OnTargetEntry(CatalogView v, string player) =>
        v.PlayOnId.Length == 0 && v.Selected is { } s && (s.Id == player || s.Actors.Contains(player));

    EquipSwapChoice.Shown EquipShown(CatalogView v, string player) => new(player, OnTargetEntry(v, player), v.Selected?.Archive, v.ShowMods.Checked);

    /// The mod whose copy of the player's pack the game loads (the working mod first, switched on or not), as the
    /// list draws the player's entry (<see cref="SwappedModel"/>); null: none has it.
    ModTarget? PlayerPackWinner(string player)
    {
        try { return Winners.Winner(ResourcePaths.ActorPack(player), workshopFirst: true)?.Mod; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// The working mod and the enabled mods: the mods whose swaps are in view.
    List<ModTarget> ModsInView()
    {
        var list = new List<ModTarget>();
        if (PeekWorkingMod() is { } w) list.Add(w);
        try { list.AddRange(_studio.Library.Mods.Where(m => m.Enabled).Select(m => new ModTarget(m.Name, Path.GetFullPath(m.Folder)))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { }
        return list;
    }

    /// The swap the section edits for the selected entry and <paramref name="player"/> (<see cref="EquipSwapChoice.Find"/>):
    /// from the player's own entry the swap whose body it shows, from a source character's entry that character's
    /// swap. <paramref name="also"/>: say when another mod in view swaps onto the same player.
    EquipSwapChoice.Holder? EquipHolder(CatalogView v, string player, bool also = false) =>
        v.Selected == null ? null : EquipSwapChoice.Find(EquipShown(v, player), PeekWorkingMod(), PlayerPackWinner(player), (m, pl) => EquipSwap(v, m, pl), also ? ModsInView() : null);

    /// Save's label and the line saying which swap in which mod it writes.
    void ShowEquipHolder(CatalogView v, EquipSwapChoice.Holder? holder)
    {
        var panel = Pos(v).Panel;
        panel.Save.Text = WriteLabelFor("Save", holder?.Mod.Name ?? PeekWorkingMod()?.Name);
        panel.SwapText = holder != null ? EquipSwapChoice.Caption(holder) : "";
    }

    /// The Position section under the equipment pickers, wired to the view.
    Control BuildEquipPosition(CatalogView v)
    {
        var p = Pos(v);
        var panel = p.Panel;
        panel.Save.Text = WriteLabel("Save");
        panel.Reset.Text = "Reset all";   // all six sliders back at once (Models › Equipment)
        panel.Save.Click += async (_, _) => await SaveEquipPosition(v);
        panel.Reset.Click += (_, _) =>
        {
            if (panel.Bone is not { } bone) return;
            p.Edit.Remove(bone); p.EditTurns.Remove(bone);
            ShowEquipValue(v);
            EquipEdited(v);
        };
        Ui.Tip(panel.Reset, "Back to where the swap puts it (Link's place for it)");
        Ui.Tip(panel.Save, "Writes only the swapped model (a few seconds) and keeps the position in the mod, so swapping again keeps it");
        panel.AutoFit.Click += async (_, _) => await AutoFitEquipment(v);
        Ui.Tip(panel.AutoFit, "Moves every attach point just enough to keep the sword, shield and sheath out of the body in Link's idle, run, sword and shield poses, a mask on the face, " +
                                                "the grip in the character's own palm, and writes only the swapped model. Replaces positions set by hand (Undo puts them back).");
        panel.PointChanged += () => { ShowEquipValue(v); ShowEquipState(v); Gate.RefreshAll(); };
        panel.ValueChanged += () =>
        {
            if (panel.Bone is not { } bone) return;
            var s = panel.Value;
            var d = new Vector3(s.X * p.Right, s.Y, s.Z * p.Front);
            if (EquipmentOffsets.IsZero(d)) p.Edit.Remove(bone); else p.Edit[bone] = d;
            var r = ModelTurn(panel.Turn, p.Right, p.Front);
            if (EquipmentOffsets.IsZeroTurn(r)) p.EditTurns.Remove(bone); else p.EditTurns[bone] = r;
            EquipEdited(v);
        };
        WorkingModChanged += _ =>
        {
            panel.Save.Text = WriteLabel("Save");
            SyncEquipSaved(v, force: false);   // names the mod that holds the shown swap, when there is one
            Gate.RefreshAll();
        };
        Gate.Bind(panel.Save, panel.Why, () => EquipSaveGate(v));
        Gate.Bind(panel.AutoFit, null, () => EquipAutoFitGate(v));
        // the Gauntlets and Boots rows under Mask, and the Size section above this one: saved with the same Save
        if (v.Mask.Parent is TableLayoutPanel grid) { AddGearRows(grid, EquipGearRows(v)); AddLinkCapRow(grid, v); }
        return new EquipSections(BuildGearSize(v), panel) { Dock = DockStyle.Top };
    }

    /// The edit changed: the preview follows, and the Save gate when there is now (or no longer) something to save.
    void EquipEdited(CatalogView v)
    {
        var p = Pos(v);
        ApplyEquipOffsets(v);
        bool moved = !SameEdit(p) || !SameSizes(Gear(v));
        if (moved != p.Moved) { p.Moved = moved; Gate.RefreshAll(); }
        ShowEquipState(v);
    }

    /// Under the point's pick: what set its position ("Auto-fitted", "Set by hand"…), and whether it is changed.
    void ShowEquipState(CatalogView v)
    {
        ShowGearState(v);   // the point's state, with "size changed" when a size is (MainForm.GearSize)
    }

    internal static string EquipStateText(EquipPositionState p, string bone)
    {
        // the mod's offsets file couldn't be read: "Where the swap puts it" would be a guess (EQ-N1)
        if (p.ReadProblem is { } problem) return problem;
        var state = p.SavedPoints.TryGetValue(bone, out var pt) ? pt.State : EquipmentOffsets.State.Default;
        bool changed = Vector3.Distance(p.Edit.GetValueOrDefault(bone), p.Saved.GetValueOrDefault(bone)) >= 0.0001f ||
                       !EquipmentOffsets.SameTurn(p.EditTurns.GetValueOrDefault(bone), p.SavedTurns.GetValueOrDefault(bone));
        // a turn of a point Link's clips turn themselves shows here, not in game (EquipmentOffsets.TurnHeld)
        bool turnHere = !EquipmentOffsets.TurnHeld.Contains(bone) && !EquipmentOffsets.IsZeroTurn(p.EditTurns.GetValueOrDefault(bone));
        return EquipmentOffsets.Words(state) + (changed ? " · changed, not saved yet" : "") + (turnHere ? " · turn shows in the preview only" : "");
    }

    static bool SameOffsets(IReadOnlyDictionary<string, Vector3> a, IReadOnlyDictionary<string, Vector3> b) =>
        a.Keys.Concat(b.Keys).Distinct().All(k => Vector3.Distance(a.GetValueOrDefault(k), b.GetValueOrDefault(k)) < 0.0001f);

    static bool SameTurns(IReadOnlyDictionary<string, Vector3> a, IReadOnlyDictionary<string, Vector3> b) =>
        a.Keys.Concat(b.Keys).Distinct().All(k => EquipmentOffsets.SameTurn(a.GetValueOrDefault(k), b.GetValueOrDefault(k)));

    /// Nothing to save: the edited moves and turns are the saved ones.
    internal static bool SameEdit(EquipPositionState p) => SameOffsets(p.Edit, p.Saved) && SameTurns(p.EditTurns, p.SavedTurns);

    /// A turn in her own directions (tilt: her top forward; turn: her front to her right; lean: her top to her right;
    /// degrees) as degrees about the model's X, Y and Z (<see cref="EquipmentOffsets.Point.Turn"/>), and back.
    /// <paramref name="right"/>, <paramref name="front"/>: +1 or −1 for the model's X to her right and Z to her front.
    internal static Vector3 ModelTurn(Vector3 hers, float right, float front) => new(hers.X * front, hers.Y * right * front, -hers.Z * right);
    internal static Vector3 HerTurn(Vector3 model, float right, float front) => new(model.X * front, model.Y * right * front, -model.Z * right);

    /// The sliders show the picked attach point's position and turn (in her own directions).
    void ShowEquipValue(CatalogView v)
    {
        var p = Pos(v);
        var d = p.Panel.Bone is { } bone ? p.Edit.GetValueOrDefault(bone) : Vector3.Zero;
        p.Panel.Value = new Vector3(d.X * p.Right, d.Y, d.Z * p.Front);
        p.Panel.Turn = HerTurn(p.Panel.Bone is { } b ? p.EditTurns.GetValueOrDefault(b) : Vector3.Zero, p.Right, p.Front);
    }

    /// The saved positions of the swap the section edits (<see cref="EquipHolder"/>: the mod that holds it, for the
    /// player the equipment is for), read again when that mod or the player changed (or <paramref name="force"/>);
    /// the edit starts from them. The key is the same from the player's entry and the source's, so an edit made on
    /// one shows on the other.
    void SyncEquipSaved(CatalogView v, bool force)
    {
        var p = Pos(v);
        var holder = EquipHolder(v, p.User, also: true);
        ShowEquipHolder(v, holder);
        var mod = holder?.Mod;
        string key = holder?.Key ?? (PeekWorkingMod() is { } working ? EquipSwapChoice.KeyOf(working, p.User) : $"|{p.User}");
        // a file that couldn't be read is read again (it says "try again"), unless an edit would be lost by it
        if (!force && key == p.SavedKey && (p.ReadProblem == null || p.Moved)) return;
        p.SavedKey = key;
        // kept per swap (player and source): the holder's swap onto this player. With the file unreadable the
        // points are not known (none are shown as set) and the section says why
        string? was = p.ReadProblem;
        p.ReadProblem = null;
        p.SavedPoints = new Dictionary<string, EquipmentOffsets.Point>(StringComparer.Ordinal);
        if (mod != null && holder?.Swap is { } sw)
        {
            EquipmentOffsets.TryLoadAllPoints(mod.Root, out var all, out p.ReadProblem);
            if (all.GetValueOrDefault(sw.Fmdb) is { } points) p.SavedPoints = points;
            if (p.ReadProblem != null && p.ReadProblem != was) Log($"Equipment positions in “{mod.Name}”: {p.ReadProblem}");
        }
        p.Saved = EquipmentOffsets.Moves(p.SavedPoints);
        p.Edit = new Dictionary<string, Vector3>(p.Saved, StringComparer.Ordinal);
        p.SavedTurns = EquipmentOffsets.Turns(p.SavedPoints);
        p.EditTurns = new Dictionary<string, Vector3>(p.SavedTurns, StringComparer.Ordinal);
        p.Moved = false;
        SyncGearSaved(v, mod, holder?.Swap?.Fmdb);
        ShowEquipValue(v);
        ShowEquipState(v);
        ApplyEquipOffsets(v);
    }

    /// <paramref name="mod"/>'s swap onto <paramref name="player"/>, or null; read from its pack once per change of the pack.
    SwappedPlayer? EquipSwap(CatalogView v, ModTarget mod, string player)
    {
        var p = Pos(v);
        string? file = ModdedRomfs.Override(mod.Root, ResourcePaths.ActorPack(player));
        string key = $"{mod.Root}|{file}|{(file != null ? File.GetLastWriteTimeUtc(file).Ticks : 0)}";
        // kept per mod and player: the equipment user (EquipUserFor) asks for both players, the holder for several mods
        string slot = $"{mod.Root}|{player}";
        if (p.Swaps.TryGetValue(slot, out var kept) && kept.Key == key) return kept.Swap;
        SwappedPlayer? swap;
        try { swap = file != null ? EquipmentOffsets.FindPlayerSwap(_studio, mod.Root, player) : null; }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException) { swap = null; }
        p.Swaps[slot] = (key, swap);
        return swap;
    }

    /// The player whose equipment the shown character carries: the player the working mod swaps the selected
    /// character onto, else <paramref name="byHeight"/> (the "Play on" pick, or his height). Dampé is taller than
    /// Adult Link's 0.7 m pelvis line, so his height said Adult Link while the mod puts him on Young Link: the
    /// Position section then looked for a swap onto Adult Link, found none, and Save stayed off (1.5.4).
    /// <paramref name="swapProject"/>: the model project of the working mod's swap onto a player (null: none).
    internal static string SwappedOnto(string byHeight, string? archive, Func<string, string?> swapProject)
    {
        if (string.IsNullOrEmpty(archive) || swapProject(byHeight) == archive) return byHeight;
        foreach (var player in new[] { "Player_Child", "Player_Adult" })
            if (player != byHeight && swapProject(player) == archive) return player;
        return byHeight;
    }

    /// <see cref="SwappedOnto"/> for the view: the player the working mod swaps the selected character onto, when
    /// no "Play on" character is picked; else the player his height (or the pick) says.
    string EquipUserFor(CatalogView v)
    {
        string byHeight = EquipUser(v);
        if (v.PlayOnId.Length > 0 || v.Selected is not { } sel) return byHeight;
        var working = PeekWorkingMod();
        // the working mod's swap of this character, else the one the player's pack has (a mod enabled in view)
        string? Project(string player)
        {
            SwappedPlayer? first = null;
            foreach (var m in new[] { working, PlayerPackWinner(player) })
                if (m != null && EquipSwap(v, m, player) is { } s) { if (s.ModelProject == sel.Archive) return s.ModelProject; first ??= s; }
            return first?.ModelProject;
        }
        return SwappedOnto(byHeight, sel.Archive, Project);
    }

    /// The swap the section edits when the shown body is that swap's (from either side: the player's own entry
    /// showing the mod's body, or the swap's source character), else null.
    SwappedPlayer? EquipSwapForShown(CatalogView v, string player) => EquipHolder(v, player)?.Swap;

    GateState EquipSaveGate(CatalogView v) => EquipGate(v, forFit: false);

    /// Auto-fit needs what Save needs, except an edit: it works the positions out itself.
    GateState EquipAutoFitGate(CatalogView v) => EquipGate(v, forFit: true);

    GateState EquipGate(CatalogView v, bool forFit)
    {
        var p = Pos(v);
        if (p.Saving) return GateState.Closed("Saving…");
        return EquipSwapChoice.SaveGate(p.Saving, p.Panel.Bone ?? (!forFit ? Gear(v).Panel.Picked?.Actor : null),_studio.Vanilla != null, PeekWorkingMod(), EquipHolder(v, p.User), EquipShown(v, p.User),
                                        (m, pl) => EquipSwap(v, m, pl), p.Moved,
                                        pickMod: () => _ = PickWorkingMod(IntoWhich),
                                        setUp: () => OpenSetup(SetupItem.GameDump),
                                        showMods: () => { if (!v.ShowMods.Checked) v.ShowMods.PerformToggle(); },
                                        forFit: forFit);
    }

    /// Fits the equipment of the working mod's swap to the character's body (<see cref="EquipmentOffsets.AutoFit"/>),
    /// as a job, then saves it like Save does (only the model files; Undo puts the previous positions back) and shows it.
    /// The fit and the write are one write session (FIT-B1): the install countdown stands still for the whole ~9 s.
    async Task AutoFitEquipment(CatalogView v)
    {
        var p = Pos(v);
        // the swap shown, from either side, in the mod that holds it
        if (!EquipAutoFitGate(v).Open || EquipHolder(v, p.User) is not { } holder) return;
        var mod = holder.Mod; var swap = holder.Swap;
        string player = p.User;
        bool done = false;   // the fit ran and its result was said (written, or why not)
        // "Saving…" from here, off however this ends (B16): the session opens inside, so one that can't open (the
        // window closing, an install wait given up) is said instead of leaving the buttons on "Saving…"
        await WhileSaving(p, Gate.RefreshAll, async () =>
        {
            EquipmentFit.Result? fit = null; Exception? error = null;
            using var writing = await OpenModWriteAsync(mod, "the equipment auto-fit");
            try
            {
                await RunJob("Auto-fit equipment", (ct, progress) => Task.Run(() =>
                {
                    progress.Report((0, 1, swap.NewModel));
                    try { fit = EquipmentOffsets.AutoFit(_studio, mod, player, ct); }
                    catch (Exception e) { error = e; }
                    progress.Report((1, 1, ""));
                }));
            }
            finally { p.Saving = false; }   // the save below says "Saving…" itself
            done = true;
            if (fit == null)
            {
                writing.Commit();   // the fit writes nothing: a waiting install still runs
                // stopped by the user, or not started (the jobs already said another job runs): nothing went wrong
                if (error is OperationCanceledException || error == null) Toast(Tone.Info, $"The equipment on {swap.Name} wasn't fitted: nothing was changed.");
                else Toast(Tone.Bad, $"The equipment on {swap.Name} wasn't fitted: {error.Message}", new ToastAction("Try again", () => _ = AutoFitEquipment(v)));
                return;
            }
            foreach (var n in fit.Notes) Log("  " + n);
            foreach (var l in EquipmentFit.Describe(fit.Before)) Log("  before: " + l);
            foreach (var l in EquipmentFit.Describe(fit.After)) Log("  after: " + l);
            // the points the fit looked at are auto-fitted now; any other point keeps what set it
            var prev = new Dictionary<string, EquipmentOffsets.Point>(p.SavedPoints, StringComparer.Ordinal);
            var next = new Dictionary<string, EquipmentOffsets.Point>(p.SavedPoints, StringComparer.Ordinal);
            foreach (var (bone, pt) in EquipmentOffsets.FitPoints(fit)) next[bone] = pt;
            bool ok = await WriteEquipOffsets(v, mod, swap, player, prev, next, undo: false);
            if (ok) writing.Commit(); else writing.Fail();
            // the sliders and the preview follow what was saved
            var moves = EquipmentOffsets.Moves(next);
            var turns = EquipmentOffsets.Turns(next);
            if (ok && holder.Key == p.SavedKey && SameOffsets(p.Saved, moves) && SameTurns(p.SavedTurns, turns))
            {
                p.Edit = new(moves, StringComparer.Ordinal);
                p.EditTurns = new(turns, StringComparer.Ordinal);
                p.Moved = false;
                ShowEquipValue(v); ShowEquipState(v); ApplyEquipOffsets(v);
            }
        }, why =>
        {
            if (IsDisposed) return;   // the window is closing
            if (why != null) Toast(Tone.Warn, $"The equipment on {swap.Name} wasn't {(done ? "saved" : "fitted")}: {why}");
            else if (!done) Toast(Tone.Info, $"The equipment on {swap.Name} wasn't fitted: it was stopped before it started. Nothing was changed.");
        });
    }

    /// Before the equipment is attached: the player it is for, her directions, the saved positions, and the swapped
    /// model when the shown body is a swap's (<see cref="EquipHolder"/>, from either side), from the mod that holds
    /// it (loaded once per file version). On the player's own entry the shown model is that file: the equipment is
    /// placed through it the same way, so the moves the file already has aren't added again by the edit.
    async Task PrepareEquipPosition(CatalogView v, PreviewModel target, string user)
    {
        var p = Pos(v);
        p.User = user;
        (p.Right, p.Front) = Directions(target);
        SyncEquipSaved(v, force: false);
        p.SwapModel = null;
        if (EquipHolder(v, user) is not { } holder || ModdedRomfs.Override(holder.Mod.Root, holder.Swap.NewModel) is not { } file) return;
        var mod = holder.Mod; var swap = holder.Swap;
        string key = $"{file}|{File.GetLastWriteTimeUtc(file).Ticks}";
        if (key != p.SwapModelKey)
        {
            try
            {
                // an unreadable offsets file: how far the model's attach bones are moved isn't known (read as nothing).
                // The equipment is still shown where the mod's model has it (the edit starts from nothing too), and
                // the section says why the positions aren't known instead of "Where the swap puts it"
                EquipmentOffsets.TryLoadAllPoints(mod.Root, out var kept, out string? problem);
                if (problem != null) { p.ReadProblem = problem; ShowEquipState(v); }
                var moved = kept.GetValueOrDefault(swap.Fmdb) is { } points ? EquipmentOffsets.Moves(points) : new Dictionary<string, Vector3>(StringComparer.Ordinal);
                var turned = kept.GetValueOrDefault(swap.Fmdb) is { } tp ? EquipmentOffsets.Turns(tp) : new Dictionary<string, Vector3>(StringComparer.Ordinal);
                var model = await Task.Run(() => PreviewModelLoader.Load(_studio.ReadPlain(file, swap.NewModel)));
                // on an import the masks are moved, not the face point (MaskSeat): nothing of it to take off the model
                if (swap.Imported && Import.Swap.MaskSeat.AtHead(model)) { moved.Remove(Import.Swap.EquipmentFit.FaceBone); turned.Remove(Import.Swap.EquipmentFit.FaceBone); }
                p.SwapModelKey = key; _swapModelCache = model; _swapModelMoved = moved; _swapModelTurned = turned;
            }
            catch (Exception e) { Log($"Couldn't read {swap.NewModel} in “{mod.Name}” to place the equipment as the swap does: {e.Message}"); return; }
        }
        p.SwapModel = _swapModelCache;
        p.SwapModelMoved = _swapModelMoved;
        p.SwapModelTurned = _swapModelTurned;
    }

    PreviewModel? _swapModelCache;
    Dictionary<string, Vector3> _swapModelMoved = new(StringComparer.Ordinal), _swapModelTurned = new(StringComparer.Ordinal);

    /// +1/−1: does X point to her right, Z to her front? From her right-side bones and her toes (models face +Z and
    /// have their right at −X; a model built the other way still moves the way the sliders say).
    internal static (float Right, float Front) Directions(PreviewModel m)
    {
        float r = 0, l = 0; int nr = 0, nl = 0;
        foreach (var b in m.Bones)
        {
            if (b.Name.EndsWith("_R", StringComparison.Ordinal)) { r += b.BindWorld.Translation.X; nr++; }
            else if (b.Name.EndsWith("_L", StringComparison.Ordinal)) { l += b.BindWorld.Translation.X; nl++; }
        }
        float right = nr > 0 && nl > 0 && r / nr > l / nl ? 1 : -1;
        float front = 1;
        int toe = m.Bone("Toe_L"), ankle = m.Bone("Ankle_L");
        if (toe >= 0 && ankle >= 0 && m.Bones[toe].BindWorld.Translation.Z < m.Bones[ankle].BindWorld.Translation.Z) front = -1;
        return (right, front);
    }

    /// The bone an attachment follows and how a move of its attach bone (in model space) moves it. With the swapped
    /// model at hand it is placed as the swap places it: on the nearest of the attach bone's ancestors the shown
    /// model has, at the attach bone's place under it (Pre), the move in that ancestor's space, as the game does.
    /// Otherwise on the bone itself (or its stand-in), the move in that bone's space.
    /// <param name="swappedMoved">how far the swapped model's file has the attach bone moved already (the offsets it
    /// was saved with): taken off, so the edit (which starts from those) isn't added twice</param>
    internal static (string Bone, Matrix4x4 Pre, Matrix4x4 Inv, bool FromSwap) EquipFrame(PreviewModel target, PreviewModel? swapped, string bone, List<string> notes, Vector3 swappedMoved = default)
    {
        var f = EquipFrameAt(target, swapped, bone, notes, swappedMoved, default);
        return (f.Bone, f.Pre, f.Inv, f.FromSwap);
    }

    /// <see cref="EquipFrame"/> with the attach bone's turn the swapped model's file has already (taken off like the
    /// move), and the attach bone's rest place before them (the pivot a turn turns it about).
    internal static (string Bone, Matrix4x4 Pre, Matrix4x4 Inv, bool FromSwap, Vector3 Pivot) EquipFrameAt(PreviewModel target, PreviewModel? swapped, string bone, List<string> notes,
                                                                                                       Vector3 swappedMoved, Vector3 swappedTurned)
    {
        if (swapped != null && swapped.Bone(bone) is int sb and >= 0)
            for (int a = swapped.Bones[sb].Parent; a >= 0; a = swapped.Bones[a].Parent)
            {
                if (target.Bone(swapped.Bones[a].Name) < 0) continue;
                var anc = swapped.Bones[a].BindWorld;
                if (!Matrix4x4.Invert(anc, out var inv)) break;
                var file = swapped.Bones[sb].BindWorld;
                var pivot = file.Translation - swappedMoved;
                Matrix4x4 pre;
                if (EquipmentOffsets.IsZeroTurn(swappedTurned)) pre = file * inv * Matrix4x4.CreateTranslation(-Vector3.TransformNormal(swappedMoved, inv));
                else
                {
                    // the file's bone is the rest one turned about its place, then moved: both taken off
                    var undo = Matrix4x4.CreateTranslation(-(pivot + swappedMoved)) * Matrix4x4.Transpose(EquipmentOffsets.TurnMatrix(swappedTurned)) * Matrix4x4.CreateTranslation(pivot);
                    pre = file * undo * inv;
                }
                return (swapped.Bones[a].Name, pre, inv, true, pivot);
            }
        // a mask's face point (Head_2) is Link's own bone at his Head: a model without it wears the mask on Head
        string want = bone == "Head_2" && target.Bone(bone) < 0 && target.Bone("Head") >= 0 ? "Head" : bone;
        string on = CatalogRules.ResolveBone(target, want, notes);
        int i = target.Bone(on);
        var frame = i >= 0 && Matrix4x4.Invert(target.Bones[i].BindWorld, out var fi) ? fi : Matrix4x4.Identity;
        return (on, Matrix4x4.Identity, frame, false, i >= 0 ? target.Bones[i].BindWorld.Translation : Vector3.Zero);
    }

    /// The attachment of one piece of equipment, following its attach bone as <see cref="EquipFrame"/> says.
    LiveAttachment EquipAttach(CatalogView v, PreviewModel target, PreviewModel model, EquipmentBinding b, List<string> notes, ref bool fromSwap) =>
        EquipAttach(v, target, model, b.TargetBone!, b.Offset, notes, ref fromSwap);

    /// The attachment of <paramref name="model"/> on <paramref name="bone"/> placed by <paramref name="offset"/>.
    LiveAttachment EquipAttach(CatalogView v, PreviewModel target, PreviewModel model, string bone, Matrix4x4 offset, List<string> notes, ref bool fromSwap)
    {
        var p = Pos(v);
        var (on, pre, inv, swapPlaced, pivot) = EquipFrameAt(target, p.SwapModel, bone, notes, p.SwapModelMoved.GetValueOrDefault(bone), p.SwapModelTurned.GetValueOrDefault(bone));
        fromSwap |= swapPlaced;
        return new LiveAttachment(new Attachment { Model = model, TargetBone = on, Offset = offset * pre }, offset, pre, inv, bone, pivot);
    }

    /// A mask as the game wears it (SameBoneModelBindParam: each of its bones takes the player's bone of that name;
    /// its mesh is skinned to its Head_2): its vertices into its Head_2's space (that bone's inverse bind), then on the
    /// player's Head_2, the face point. Before 1.5.4 the preview hung the mask's model space straight on Head, which
    /// turned it a quarter turn onto the side of the face (the mask's Head_2 is turned like Link's head, not level).
    internal static (string Bone, Matrix4x4 Offset) MaskPlacement(PreviewModel mask)
    {
        foreach (var name in new[] { "Head_2", "Head" })
            if (mask.Bone(name) is int i and >= 0) return ("Head_2", mask.Bones[i].InverseBind);
        return ("Head_2", Matrix4x4.Identity);
    }

    /// The attachment placed as its attach bone with the move <paramref name="d"/> and turn <paramref name="turn"/>
    /// (model space) puts it.
    internal static Matrix4x4 LiveOffset(LiveAttachment l, Vector3 d, Vector3 turn)
    {
        if (EquipmentOffsets.IsZeroTurn(turn)) return l.Base * l.Pre * Matrix4x4.CreateTranslation(Vector3.TransformNormal(d, l.Inv));
        Matrix4x4.Invert(l.Inv, out var frame);
        var w = Matrix4x4.CreateTranslation(-l.Pivot) * EquipmentOffsets.TurnMatrix(turn) * Matrix4x4.CreateTranslation(l.Pivot + d);
        return l.Base * l.Pre * frame * w * l.Inv;
    }

    /// The attachments shown, with this view's edit applied: each moves and turns as its attach bone would.
    void ApplyEquipOffsets(CatalogView v)
    {
        var p = Pos(v);
        foreach (var l in p.Live)
            l.Attachment.Offset = l.Bone == OcarinaHold.Point ? OcarinaOffset(l, p.Edit.GetValueOrDefault(l.Bone), p.EditTurns.GetValueOrDefault(l.Bone))
                                : GearMatrix(v, l) * LiveOffset(l, p.Edit.GetValueOrDefault(l.Bone), p.EditTurns.GetValueOrDefault(l.Bone));
        v.Viewport?.Invalidate();
    }

    /// After the equipment was attached: the attach points it uses go in the pick, and the edit is applied.
    void EquipAttached(CatalogView v, List<(LiveAttachment Live, EquipmentSlot Slot)> live)
    {
        var p = Pos(v);
        p.Live = live.Select(x => x.Live).ToList();
        p.Items = live.GroupBy(x => x.Live.Bone).ToDictionary(g => g.Key, g => g.Select(x => x.Live.Bone == OcarinaHold.Point ? "ocarina" : SlotWord(x.Slot)).Distinct().ToList(), StringComparer.Ordinal);
        p.Panel.SetPoints(live.Select(x => x.Live.Bone).Distinct().ToList());
        ShowEquipValue(v);
        ApplyEquipOffsets(v);
        Gate.RefreshAll();
        _ = GearAttached(v, live);   // the sizes, and the gauntlets and boots picked above
    }

    static string SlotWord(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.Sword => "sword", EquipmentSlot.Shield => "shield", EquipmentSlot.Bow => "bow", EquipmentSlot.Slingshot => "slingshot",
        EquipmentSlot.Hookshot => "hookshot", EquipmentSlot.Hammer => "hammer", EquipmentSlot.Boomerang => "boomerang", EquipmentSlot.Mask => "mask", _ => "equipment",
    };

    /// Saves the edit into the shown swap (<see cref="EquipHolder"/>: from the player's own entry or the swap's
    /// source, in the mod that holds the swap; only its model files), as a job, then a toast with Undo. A point
    /// moved here is set by hand, one put back to zero (Reset) is reset, and the others keep what set them.
    async Task SaveEquipPosition(CatalogView v)
    {
        var p = Pos(v);
        if (!EquipSaveGate(v).Open || EquipHolder(v, p.User) is not { } holder) return;
        // the edit is for the swap it was read for (the section keeps it per mod and player)
        if (holder.Key != p.SavedKey)
        {
            SyncEquipSaved(v, force: false);
            Toast(Tone.Info, $"The equipment shown is now {holder.Swap.Name}'s in “{holder.Mod.Name}”: nothing was saved. Move it again here and save.");
            return;
        }
        var g = Gear(v);
        bool sizes = !SameSizes(g), points = !SameEdit(p);
        if (points || !sizes)
            if (!await WriteEquipOffsets(v, holder.Mod, holder.Swap, p.User, prev: new(p.SavedPoints, StringComparer.Ordinal), next: EquipmentOffsets.HandSet(p.SavedPoints, p.Edit, p.EditTurns), undo: false)) return;
        // the sizes: their copies and packs, kept beside the positions
        if (sizes && p.User == "Player_Adult")
            await WriteGearSizes(v, holder.Mod, holder.Swap, new(g.Saved, StringComparer.Ordinal), new(g.Edit, StringComparer.Ordinal), g.SavedMode, undo: false);
    }

    /// Writes <paramref name="next"/> into the mod's swap (its model files and the points with their states) in a
    /// write session (FIT-B1), then a toast with Undo, which puts <paramref name="prev"/> back (a point the undone
    /// change set that had never been set is reset: <see cref="EquipmentOffsets.UndoTo"/>). False when nothing was saved.
    async Task<bool> WriteEquipOffsets(CatalogView v, ModTarget mod, SwappedPlayer swap, string player, Dictionary<string, EquipmentOffsets.Point> prev, Dictionary<string, EquipmentOffsets.Point> next, bool undo)
    {
        var p = Pos(v);
        p.Saving = true; Gate.RefreshAll();
        SwapResult? res = null; Exception? error = null;
        try
        {
            await RunModWriteJob(mod, undo ? "putting the equipment back" : "the equipment position", undo ? "Put the equipment back" : "Save equipment position", (_, progress, _) =>
            {
                progress.Report((0, 1, swap.NewModel));
                try { res = (EquipApplyForTests ?? EquipmentOffsets.Apply)(_studio, mod, player, next); }
                catch (Exception e) { error = e; }
                progress.Report((1, 1, ""));
                return res != null;
            });
        }
        finally { p.Saving = false; }
        if (res == null)
        {
            if (error != null) Toast(Tone.Bad, $"The equipment position wasn't saved in “{mod.Name}”: {error.Message}");
            Gate.RefreshAll();
            return false;
        }
        var moves = EquipmentOffsets.Moves(next);
        var turns = EquipmentOffsets.Turns(next);
        if (EquipSwapChoice.KeyOf(mod, player) == p.SavedKey)
        {
            p.SavedPoints = new(next.Where(kv => kv.Value.State != EquipmentOffsets.State.Default), StringComparer.Ordinal);
            p.Saved = new(moves, StringComparer.Ordinal);
            p.SavedTurns = new(turns, StringComparer.Ordinal);
            if (undo) { p.Edit = new(moves, StringComparer.Ordinal); p.EditTurns = new(turns, StringComparer.Ordinal); ShowEquipValue(v); ApplyEquipOffsets(v); }
            p.Moved = !SameEdit(p) || !SameSizes(Gear(v));
            ShowEquipState(v);
        }
        // a mod made before the bone axis fix keeps its own axes (the model still matches its pack and cloth): say so
        foreach (var n in res.Notes.Where(SwapFrames.IsAxesMessage)) Log("  " + n);
        foreach (var w in res.Warnings) Log("  " + w, Tone.Warn);
        await AfterWrite(() => { ModFilesChanged(); return Task.CompletedTask; }, "refreshing the lists", Log);
        Gate.RefreshAll();
        string where = $"saved in “{mod.Name}”. Install (Ctrl+I) to see it in game.";
        // a move the model leaves out (a skinned or missing attach bone, FIT-B2) is said, not announced as made
        var leftOut = res.Warnings.Where(w => w.StartsWith("equipment offset for", StringComparison.Ordinal)).ToList();
        string text = undo ? $"Put the equipment on {swap.Name} back where it was: {where}"
                           : $"{EquipMoveText(p, swap.Name, EquipmentOffsets.Moves(prev), moves, EquipmentOffsets.Turns(prev), turns)}: {where}";
        if (leftOut.Count > 0) text += $" ({leftOut.Count} move{(leftOut.Count == 1 ? "" : "s")} left out: see Details)";
        ToastAction undoFit = new("Undo", () =>
        {
            // an older toast's Undo (B12): only while the mod still holds what this save wrote
            if (!UndoStillApplies(mod.Root, swap.Fmdb, next, out string? stale)) { Toast(Tone.Warn, stale!); return; }
            _ = WriteEquipOffsets(v, mod, swap, player, prev: next, next: EquipmentOffsets.UndoTo(prev, next), undo: true);
        });
        // "see Details" had no Details button
        Toast(leftOut.Count > 0 ? Tone.Warn : Tone.Good, text, leftOut.Count > 0 ? [undoFit, new ToastAction("Details", () => OpenActivity())] : [undoFit]);
        return true;
    }

    /// Whether a save's Undo still applies (B12): the mod's offsets file holds, for <paramref name="swap"/>, the
    /// points that save wrote (<paramref name="next"/>). A save's toast keeps its Undo for the whole session (a newer
    /// toast doesn't take an older one away, and Activity › Recent runs it too), so after a later save, Auto-fit or
    /// re-swap the older Undo would write over that change. False, with why in <paramref name="problem"/>, when the
    /// points differ or the file can't be read.
    internal static bool UndoStillApplies(string modRoot, string swap, IReadOnlyDictionary<string, EquipmentOffsets.Point> next, out string? problem)
    {
        if (!EquipmentOffsets.TryLoadAllPoints(modRoot, out var all, out var readProblem))
        {
            problem = $"Nothing was put back: {readProblem}";
            return false;
        }
        var now = all.GetValueOrDefault(swap) ?? new Dictionary<string, EquipmentOffsets.Point>(StringComparer.Ordinal);
        if (SamePoints(now, next)) { problem = null; return true; }
        problem = "This Undo is out of date: the equipment was changed again after it (a later save, Auto-fit or swap), so nothing was put back. Use the newest Undo, or move it here and save.";
        return false;
    }

    /// The same set points (a point never set counts as left out), to the precision the offsets file keeps.
    internal static bool SamePoints(IReadOnlyDictionary<string, EquipmentOffsets.Point> a, IReadOnlyDictionary<string, EquipmentOffsets.Point> b)
    {
        static Dictionary<string, EquipmentOffsets.Point> Set(IReadOnlyDictionary<string, EquipmentOffsets.Point> d) =>
            d.Where(kv => kv.Value.State != EquipmentOffsets.State.Default).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var x = Set(a); var y = Set(b);
        if (x.Count != y.Count) return false;
        foreach (var (bone, p) in x)
        {
            if (!y.TryGetValue(bone, out var q) || p.State != q.State) return false;
            if (p.State == EquipmentOffsets.State.Reset) continue;   // a reset has no offset or turn
            if (Vector3.Distance(p.Offset, q.Offset) >= 0.00005f || !EquipmentOffsets.SameTurn(p.Turn, q.Turn)) return false;
        }
        return true;
    }

    /// Runs <paramref name="work"/> (Auto-fit: opening its write session, the fit, the save) with the section's
    /// "Saving…" on; it goes off however the work ends (B16: it was set before the session opened, outside the try,
    /// so a session that couldn't open left Save and Auto-fit on "Saving…"). A stop that isn't a fault (the window
    /// closing, a cancelled wait: <paramref name="stopped"/> gets null) or a write that was refused (an install wait
    /// given up: its sentence) returns false instead of throwing out of the click.
    internal static async Task<bool> WhileSaving(EquipPositionState p, Action refresh, Func<Task> work, Action<string?> stopped)
    {
        p.Saving = true; refresh();
        try { await work(); return true; }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { stopped(null); return false; }
        catch (IOException e) { stopped(e.Message); return false; }   // ModWriteRefusedException, a session that couldn't open
        finally { p.Saving = false; refresh(); }
    }

    /// Tests: what Save, Auto-fit and Undo write with, in place of <see cref="EquipmentOffsets.Apply(Studio, ModTarget, string, IReadOnlyDictionary{string, EquipmentOffsets.Point})"/>.
    internal static Func<Studio, ModTarget, string, IReadOnlyDictionary<string, EquipmentOffsets.Point>, SwapResult>? EquipApplyForTests;

    /// "Moved the shield on Malon's back 4 cm down", one part per attach point that moved (in her own directions).
    /// A turn says how far it now tilts, turns and leans in all ("tilted 10° forward").
    internal static string EquipMoveText(EquipPositionState p, string name, IReadOnlyDictionary<string, Vector3> prev, IReadOnlyDictionary<string, Vector3> next,
                                         IReadOnlyDictionary<string, Vector3>? prevTurns = null, IReadOnlyDictionary<string, Vector3>? nextTurns = null)
    {
        var parts = new List<string>();
        prevTurns ??= new Dictionary<string, Vector3>(); nextTurns ??= new Dictionary<string, Vector3>();
        foreach (var bone in prev.Keys.Concat(next.Keys).Concat(prevTurns.Keys).Concat(nextTurns.Keys).Distinct().Order(StringComparer.Ordinal))
        {
            var d = next.GetValueOrDefault(bone) - prev.GetValueOrDefault(bone);
            bool turned = !EquipmentOffsets.SameTurn(prevTurns.GetValueOrDefault(bone), nextTurns.GetValueOrDefault(bone));
            if (EquipmentOffsets.IsZero(d) && !turned) continue;
            var items = p.Items.GetValueOrDefault(bone) is { Count: > 0 } it ? "the " + And(it) : "the equipment";
            var s = new Vector3(d.X * p.Right, d.Y, d.Z * p.Front);
            var moves = new List<string>();
            static string Cm(float m) => $"{MathF.Abs(m) * 100:0.#} cm";
            if (MathF.Abs(s.Y) >= 0.0005f) moves.Add($"{Cm(s.Y)} {(s.Y > 0 ? "up" : "down")}");
            if (MathF.Abs(s.X) >= 0.0005f) moves.Add($"{Cm(s.X)} to the {(s.X > 0 ? "right" : "left")}");
            if (MathF.Abs(s.Z) >= 0.0005f) moves.Add($"{Cm(s.Z)} {(s.Z > 0 ? "forward" : "back")}");
            if (turned)
            {
                var h = HerTurn(nextTurns.GetValueOrDefault(bone), p.Right, p.Front);
                var t = new List<string>();
                static string D(float x) => $"{MathF.Abs(x):0.#}°";
                if (MathF.Abs(h.X) >= 0.05f) t.Add($"tilted {D(h.X)} {(h.X > 0 ? "forward" : "back")}");
                if (MathF.Abs(h.Y) >= 0.05f) t.Add($"turned {D(h.Y)} to the {(h.Y > 0 ? "right" : "left")}");
                if (MathF.Abs(h.Z) >= 0.05f) t.Add($"leaning {D(h.Z)} to the {(h.Z > 0 ? "right" : "left")}");
                moves.Add(t.Count == 0 ? "turned back straight" : "now " + And(t));
            }
            parts.Add($"{items} {EquipmentOffsets.Where(bone, name + "'s")} {And(moves)}");
        }
        return parts.Count == 0 ? $"Kept the equipment on {name} where it was" : "Moved " + string.Join("; ", parts);
    }

    static string And(IReadOnlyList<string> words) => words.Count <= 1 ? string.Concat(words) : string.Join(", ", words.Take(words.Count - 1)) + " and " + words[^1];
}
