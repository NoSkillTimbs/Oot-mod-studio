using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.GameDraw;

namespace OotModStudio.Import.Fit;

/// The clip check as a step of <see cref="PlayerFinish"/> (after the equipment placement and the tunic variants,
/// before the body fit): the check on the model as it stands, and on an import (fix = true) the automatic correction
/// (<see cref="ClipFix"/>) written into the model, its tunic copies and the packs' hide groups. A swap of a game
/// character and the mod check run it check-only: the list, no change. Every sentence goes into the outcome's notes, so
/// the import screen, the command line and the mod check print the same words.
public static class ClipStep
{
    /// Checks (and on an import fixes) <paramref name="o"/>'s model. Never throws for the model's data: a failure is a
    /// warning and the model is left as it is.
    internal static void Run(PlayerFinish.Inputs i, PlayerFinish.Outcome o, IReadOnlyList<string> tunics, bool fix)
    {
        if (!i.Policy.ClipCheck || i.Player != "Player_Adult") return;
        var ch = i.Character;
        var before = o.Mark();
        try
        {
            var model = o.Final(ch.Model)!;
            Func<string, byte[]?> read = p => o.Final(p) ?? i.Planned?.Invoke(p) ?? i.Current(p);
            // the check measures the body against the game's own gauntlets and boots: their packs as the game has them,
            // never this mod's repointed copies (a rebuild otherwise checked against the last build's fitted copies and
            // wrote a different model)
            var gearPacks = ClipShrink.Actors.Select(ResourcePaths.ActorPack).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var gameDocs = new PackActorDocs(i.Game);
            Func<string, byte[]?> checkRead = p => gearPacks.Contains(p) ? i.Game(p) : read(p);
            // the gauntlets and boots are fitted to the model inside the check (FitGear), so it measures the body against
            // the pieces as the mod draws them
            var res = Check(model, ch.Model, i.Player, checkRead, i.Game, i.Adjust, fix && i.Policy.ClipHide, fix && i.Policy.ClipPull, i.Cancel, shrink: fix && i.Policy.ClipHide && i.Policy.ClipShrink, fitGear: fix);
            var notes = new List<string>(res?.GearNotes ?? []);
            if (res != null) o.Warnings.AddRange(res.GearWarnings);
            var rebound = res?.Gear ?? new Dictionary<string, byte[]>(StringComparer.Ordinal);
            o.Clips = res;
            if (res == null) return;
            o.Notes.AddRange(res.Notes);
            var fits = res.Fits.Where(f => f.Vertices > 0).ToList();
            if (fix && (res.Plan is { Any: true } || fits.Count > 0))
            {
                var plan = res.Plan ?? new ClipFix.Plan();
                var replaced = ClipShrink.Replaced(fits);
                var added = new List<(string Source, string Group, string Material)>();
                o.Set(ch.Model, ClipFix.Write(model, ch.Model, res.Report.Body, plan, added, notes, replaced));
                // the tunic copies (same shapes, the outfit's textures renamed): the same split; the piece's slimmer
                // copy (the main model's shapes) is drawn over a worn tunic too
                foreach (var t in tunics.Where(t => !t.Equals(ch.Model, StringComparison.OrdinalIgnoreCase)))
                    if (o.Final(t) is { } tp)
                        try { o.Set(t, ClipFix.Write(tp, t, res.Report.Body, plan, added, notes, replaced)); }
                        catch (Exception e) when (e is ArgumentException or InvalidDataException or IndexOutOfRangeException) { o.Warnings.Add($"clip fix: {t} couldn't be split like the model ({e.Message}); under a worn tunic the gauntlets may show the body through"); }
                string project = Path.GetFileName(ch.Model).Split('.')[0];
                foreach (var (p, b) in ClipFix.Groups(added, read, project, notes)) o.Set(p, b);
                // the gear fit: each piece's own model with the body's slimmer copy, named in its armour actor
                var poseWorlds = res.Poses.Select(p => res.Report.Body.World(p.Pose)).ToList();
                foreach (var f in fits)
                    try
                    {
                        var name = ClipShrink.CopyName(ch.Model, f.Actor);
                        if (GameDrawModel.ModelOf(gameDocs, f.Actor) is not { } armourPath || i.Game(armourPath) is not { } armour0) { notes.Add($"gear fit: {f.Piece.Name}: the game's model couldn't be read; not fitted"); continue; }
                        var armour = rebound.GetValueOrDefault(f.Actor) ?? armour0;
                        var faces = ClipShrink.CopyFaces(model, res.Report.Body, replaced.GetValueOrDefault(f.Group) ?? []);
                        if (ClipShrink.WriteCopy(armour, name, model, res.Report.Body, f, faces, notes, poseWorlds) is not { } copy) continue;
                        o.Set(name.Path, copy);
                        if (ClipShrink.Repoint(f.Actor, name, read, i.Game) is { } pack) o.Set(ResourcePaths.ActorPack(f.Actor), pack);
                        notes.Add($"gear fit: {f.Piece.Name}: {name.Path} is the game's {f.Piece.Name} with the body's slimmer copy ({f.Vertices} vertices moved in, up to {f.MaxMm:0} mm), drawn only while they are worn ({ResourcePaths.ActorPack(f.Actor)} names it)");
                    }
                    catch (Exception e) when (e is ArgumentException or InvalidDataException or IndexOutOfRangeException or NotSupportedException or KeyNotFoundException)
                    {
                        o.Warnings.Add($"gear fit: the slimmer copy for the {f.Piece.Name} couldn't be written ({e.Message}); while they are worn that skin is hidden, not drawn slimmer");
                    }
                res.Fixed = true;
            }
            // a piece with nothing to fit any more: its armour actor names the game's model again
            if (fix)
                foreach (var actor in ClipShrink.Actors.Where(a => !fits.Any(f => f.Actor == a)))
                    if (rebound.TryGetValue(actor, out var fitted))
                    {
                        // nothing to slim: the refitted piece alone, under the gear fit's copy name
                        var name = ClipShrink.CopyName(ch.Model, actor);
                        o.Set(name.Path, Swap.BfresNames.Rename(fitted, $"{name.Project}.{name.Fmdb}", name.Fmdb));
                        if (ClipShrink.Repoint(actor, name, read, i.Game) is { } pack) o.Set(ResourcePaths.ActorPack(actor), pack);
                    }
                    else if (ClipShrink.Repoint(actor, null, read, i.Game) is { } back) { o.Set(ResourcePaths.ActorPack(actor), back); notes.Add($"gear fit: {actor} draws the game's model again"); }
            o.Notes.AddRange(notes);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or InvalidOperationException or NullReferenceException or KeyNotFoundException)
        {
            o.Back(before);   // (the model without its hide groups would show the body through the gear)
            o.Warnings.Add($"The clip check couldn't run on the model ({e.Message}); nothing was hidden or moved for the worn gauntlets and boots.");
        }
    }

    public sealed class Checked
    {
        public required ClipReport Report { get; init; }
        public required IReadOnlyList<CheckPose> Poses { get; init; }
        public ClipFix.Plan? Plan { get; init; }
        public ClipPieces.Set Pieces { get; init; } = new();
        public List<string> Notes { get; } = [];
        public bool Fixed { get; set; }
        public IEnumerable<Clip> Clips => Report.Clips;
        public IEnumerable<ImportAdjust.Step> Steps => (Plan?.Steps ?? []).Concat(FitSteps);
        /// The gear fit's decision per gauntlet and boot (empty when it didn't run).
        public List<ClipShrink.PieceFit> Fits { get; } = [];
        public List<ImportAdjust.Step> FitSteps { get; } = [];
        /// The gauntlets and boots fitted to the model (FitGear), per armour actor; empty when the check didn't fit them.
        public Dictionary<string, byte[]> Gear { get; } = new(StringComparer.Ordinal);
        public List<string> GearNotes { get; } = [];
        public List<string> GearWarnings { get; } = [];
    }

    /// The check (and the fix's decision) on a model's bytes: <paramref name="read"/> is a romfs file as the
    /// operation sees it, <paramref name="game"/> the game's. Null when the model isn't one the player wears armour on.
    public static Checked? Check(byte[] model, string modelPath, string player, Func<string, byte[]?> read, Func<string, byte[]?> game, ImportAdjust.Record? adjust,
                                 bool hide, bool pull, CancellationToken cancel = default, bool items = true, bool shrink = false, bool? fitGear = null)
    {
        if (!GameDrawModel.WearsArmourActors(player)) return null;
        // a fix (hide or the gear fit; or fitGear) measures the body against the gauntlets and boots fitted to it, as the
        // fixed mod draws them: the game's armour model read through the packs is swapped for its fitted copy
        Dictionary<string, byte[]> gear = new(StringComparer.Ordinal), gearAt = new(StringComparer.OrdinalIgnoreCase);
        List<string> gearNotes = [], gearWarnings = [];
        if (fitGear ?? (hide || shrink)) (gear, gearAt) = FitGear(model, player, game, gearNotes, gearWarnings);
        if (gearAt.Count > 0) { var inner = read; read = p => gearAt.TryGetValue(p, out var f) ? f : inner(p); }
        var body = PreviewModelLoader.Load(model, Path.GetFileName(modelPath).Split('.') is { Length: > 2 } p ? p[1] : modelPath);
        var docs = new PackActorDocs(read);
        var set = ClipPieces.For(docs, player, body, read, game, model, items);
        var notes = new List<string>(set.Notes);
        var poses = ClipPoses.Make(body, player, game, set.Helper, notes);
        var report = ClipCheck.Run(body, set.Pieces, poses, cancel);
        var opt = new ClipFix.Options { Hide = hide, Pull = pull, Removed = adjust?.Removed ?? [], Approved = adjust?.Approved ?? [], Ignored = adjust?.Ignored ?? [] };
        var plan = ClipFix.Decide(report, poses, opt, hide || pull ? (b, ps) => ClipCheck.Run(b, ps, poses, cancel) : null);
        var res = new Checked { Report = report, Poses = poses, Plan = plan, Pieces = set };
        foreach (var kv in gear) res.Gear[kv.Key] = kv.Value;
        res.GearNotes.AddRange(gearNotes); res.GearWarnings.AddRange(gearWarnings);
        if (shrink)
        {
            res.Fits.AddRange(ClipShrink.Decide(report, plan, (b, p) => ClipCheck.Run(b, [p], poses, cancel).Pieces[0], opt.Removed));
            ClipShrink.Say(report, res.Fits, res.FitSteps);
        }
        res.Notes.AddRange(notes);
        res.Notes.Add($"clip check: {set.Pieces.Count} worn piece(s) ({string.Join(", ", set.Pieces.Select(x => x.Name))}) in {poses.Count} pose(s){(set.Helper != null ? ", helper bones by the game's rule" : "")}; {report.Clips.Count(c => c.Verdict != ClipVerdict.HandReplaced)} clip(s) found ({report.Seconds:0.0} s)");
        foreach (var c in report.Clips) res.Notes.Add("clip check: " + c.Sentence);
        foreach (var s in res.Steps) res.Notes.Add("clip fix step: " + s.Sentence);
        return res;
    }

    /// The gauntlets and boots fitted to <paramref name="model"/> (ArmourFit: sized to its limbs and hand so each piece
    /// keeps Link's clearance as the limb bends; ArmourRebind: on its own forearm, wrist, finger and leg bones), from the
    /// game's own armour models: per armour actor, and per the game's model path.
    public static (Dictionary<string, byte[]> ByActor, Dictionary<string, byte[]> ByPath) FitGear(byte[] model, string player, Func<string, byte[]?> game, List<string> notes, List<string> warnings)
    {
        var byActor = new Dictionary<string, byte[]>(StringComparer.Ordinal); var byPath = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var gameDocs = new PackActorDocs(game);
        var wearer = PreviewModelLoader.Load(model);
        var linkPlain = game($"Model/{player}.{player}.bfres.zs");
        var link = linkPlain != null ? PreviewModelLoader.Load(linkPlain) : null;
        // the check's poses on the model (its rest first): a cuff or boot leg is sized to clear the limb as it bends
        var poses = link != null ? ClipPoses.Make(wearer, player, game, null).Select(p => wearer.World(p.Pose)).ToList() : [];
        foreach (var actor in ClipShrink.Actors)
            try
            {
                if (GameDrawModel.ModelOf(gameDocs, actor) is not { } ap || game(ap) is not { } armour) continue;
                byte[]? sized = null; string how = "";
                if (link != null && (sized = ArmourFit.Fit(armour, wearer, link, notes, out how, poses)) != null) notes.Add($"gear size: {actor} sized to the model ({how})");
                var fitted = ArmourRebind.Fit(sized ?? armour, wearer, notes, out float cm);
                if (fitted != null) notes.Add($"gear rebind: {actor} fitted to the model's own bones (vertices between joints moved up to {cm:0.#} cm so they don't stretch)");
                if ((fitted ?? sized) is { } f) { byActor[actor] = f; byPath[ap] = f; }
}
            catch (Exception e) when (e is ArgumentException or InvalidDataException or IndexOutOfRangeException or NotSupportedException)
            { warnings.Add($"gear rebind: {actor} couldn't be fitted ({e.Message}); it may stretch on the model's joints"); }
        return (byActor, byPath);
    }
}
