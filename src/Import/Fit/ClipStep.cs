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
        try
        {
            var model = o.Final(ch.Model)!;
            Func<string, byte[]?> read = p => o.Final(p) ?? i.Planned?.Invoke(p) ?? i.Current(p);
            // the check measures the body against the game's own gauntlets and boots: their packs as the game has them,
            // never this mod's repointed copies (a rebuild otherwise checked against the last build's fitted copies and
            // wrote a different model)
            var gearPacks = ClipShrink.Actors.Select(ResourcePaths.ActorPack).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Func<string, byte[]?> checkRead = p => gearPacks.Contains(p) ? i.Game(p) : read(p);
            var res = Check(model, ch.Model, i.Player, checkRead, i.Game, i.Adjust, fix && i.Policy.ClipHide, fix && i.Policy.ClipPull, i.Cancel, shrink: fix && i.Policy.ClipHide && i.Policy.ClipShrink);
            o.Clips = res;
            if (res == null) return;
            o.Notes.AddRange(res.Notes);
            var fits = res.Fits.Where(f => f.Vertices > 0).ToList();
            var notes = new List<string>();
            // the gauntlets and boots refitted to the model's own forearm, wrist, finger and leg bones (ArmourRebind):
            // bound by bone name to bones that rest elsewhere than Link's they stretch between joints
            var gameDocs = new PackActorDocs(i.Game);
            var rebound = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (fix)
            {
                var wearer = PreviewModelLoader.Load(model);
                foreach (var actor in ClipShrink.Actors)
                    try
                    {
                        if (GameDrawModel.ModelOf(gameDocs, actor) is not { } ap || i.Game(ap) is not { } armour) continue;
                        if (ArmourRebind.Fit(armour, wearer, notes, out float cm) is { } fitted)
                        { rebound[actor] = fitted; notes.Add($"gear rebind: {actor} fitted to the model's own bones (vertices between joints moved up to {cm:0.#} cm so they don't stretch)"); }
                    }
                    catch (Exception e) when (e is ArgumentException or InvalidDataException or IndexOutOfRangeException or NotSupportedException)
                    { o.Warnings.Add($"gear rebind: {actor} couldn't be fitted ({e.Message}); it may stretch on the model's joints"); }
            }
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
    }

    /// The check (and the fix's decision) on a model's bytes: <paramref name="read"/> is a romfs file as the
    /// operation sees it, <paramref name="game"/> the game's. Null when the model isn't one the player wears armour on.
    public static Checked? Check(byte[] model, string modelPath, string player, Func<string, byte[]?> read, Func<string, byte[]?> game, ImportAdjust.Record? adjust,
                                 bool hide, bool pull, CancellationToken cancel = default, bool items = true, bool shrink = false)
    {
        if (!GameDrawModel.WearsArmourActors(player)) return null;
        var body = PreviewModelLoader.Load(model, Path.GetFileName(modelPath).Split('.') is { Length: > 2 } p ? p[1] : modelPath);
        var docs = new PackActorDocs(read);
        var set = ClipPieces.For(docs, player, body, read, game, model, items);
        var notes = new List<string>(set.Notes);
        var poses = ClipPoses.Make(body, player, game, set.Helper, notes);
        var report = ClipCheck.Run(body, set.Pieces, poses, cancel);
        var opt = new ClipFix.Options { Hide = hide, Pull = pull, Removed = adjust?.Removed ?? [], Approved = adjust?.Approved ?? [], Ignored = adjust?.Ignored ?? [] };
        var plan = ClipFix.Decide(report, poses, opt, hide || pull ? (b, ps) => ClipCheck.Run(b, ps, poses, cancel) : null);
        var res = new Checked { Report = report, Poses = poses, Plan = plan, Pieces = set };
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
}
