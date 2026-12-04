using OotModStudio.Catalog;
using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// Who swaps with whom when the user picks two catalog entries, and running a swap onto several characters.
public static partial class ModelSwap
{
    public static string PlayerActor(PlayerKind kind) => kind == PlayerKind.Adult ? "Player_Adult" : "Player_Child";

    /// The actors a swap picked in the app is made between.
    /// <param name="SourceActor">the game character whose model is put on (null: none uses the picked model)</param>
    /// <param name="Targets">the actors that show it: the player, or every character showing the target's model</param>
    /// <param name="WhyNot">when there is nothing to swap, why (for the user)</param>
    public sealed record Request(string? SourceActor, IReadOnlyList<string> Targets, string? WhyNot)
    {
        public bool CanSwap => SourceActor != null && Targets.Count > 0;
        public bool OntoPlayer => Targets.Count == 1 && IsPlayer(Targets[0]);
    }

    /// Works out the actors for a swap between two catalog entries: onto the player, the plain game character that
    /// shows the source's model (her own skeleton, cloth and animations go with it); onto anyone else, every
    /// character showing the target's model (all of them change, so they don't fall out of step).
    /// <param name="sourceId">the source entry's id (Player_Child for Link, else its model)</param>
    /// <param name="sourceModel">the source's model (romfs path)</param>
    /// <param name="targetId">the target entry's id (Player_Child / Player_Adult for the player)</param>
    /// <param name="targetModel">the target's model (romfs path), when it has one</param>
    public static Request Resolve(ActorIndex index, string sourceId, string sourceModel, string targetId, string? targetModel)
    {
        if (IsPlayer(targetId))
        {
            // the other Link: his own actor has the setup (no character shows Link's models)
            if (IsPlayer(sourceId) && sourceModel == Mods.ResourcePaths.Model(sourceId, sourceId))
                return sourceId == targetId ? new(null, [], "he already shows his own model") : new(sourceId, [targetId], null);
            var actor = index.CharacterFor(sourceModel, adult: targetId == "Player_Adult");
            return actor == null ? new(null, [], $"no character in the game uses this model ({sourceModel}), so there is no skeleton, cloth and animation setup to give the player")
                                 : new(actor, [targetId], null);
        }
        string? source = IsPlayer(sourceId) ? sourceId : index.CharacterFor(sourceModel, adult: sourceModel.Contains("Adult", StringComparison.Ordinal));
        var targets = targetModel == null ? [] : index.ActorsUsingModel(targetModel).Where(a => !IsPlayer(a) && a != source).ToList();
        string? why = source == null ? $"no character in the game uses this model ({sourceModel})"
                    : targets.Count == 0 ? "no character in the game shows the target's model" : null;
        return new(source, targets, why);
    }

    /// One swap made, written and read back.
    /// <param name="Problems">what the read-back found; empty and not read back when <see cref="Cancelled"/></param>
    public sealed record Done(SwapPlan Plan, SwapResult Result, List<string> Problems)
    {
        /// The write stopped at a Cancel part way (its Result says how far): it wasn't read back.
        public bool Cancelled => WasCancelled(Result);
    }

    /// Plans, writes and reads back <paramref name="sourceActor"/>'s model on each of <paramref name="targets"/> in
    /// turn. Characters sharing a model share its cutscene archives, so only the first retargets them.
    /// <param name="progress">fraction done over all the targets, and "target: file"</param>
    /// <param name="cancel">checked before each target and, in <see cref="Write"/>, before each file. A Cancel stops
    /// the run there: the list then holds the targets finished and the one stopped part way (Cancelled); the targets
    /// after it are neither planned nor written, so the list is shorter than <paramref name="targets"/>.</param>
    public static List<Done> Run(Studio studio, string sourceActor, IReadOnlyList<string> targets, ModTarget into, SwapOptions? options = null,
                                 IProgress<(double Fraction, string File)>? progress = null, CancellationToken cancel = default)
    {
        options ??= new SwapOptions();
        var done = new List<Done>();
        for (int i = 0; i < targets.Count; i++)
        {
            if (cancel.IsCancellationRequested) break;
            int k = i;
            var o = i == 0 ? options : options.ForOtherTarget();
            var plan = Plan(studio, targets[i], sourceActor, into.Root, o);
            var step = progress == null ? null : new SyncProgress<(double Fraction, string File)>(x => progress.Report(((k + x.Fraction) / targets.Count, $"{targets[k]}: {Path.GetFileName(x.File)}")));
            var res = Write(studio, plan, into, step, cancel);
            if (WasCancelled(res)) { done.Add(new Done(plan, res, [])); break; }
            done.Add(new Done(plan, res, Verify(studio, plan, into.Root)));
        }
        return done;
    }

    /// The run ended at a Cancel: a target stopped part way, or targets left unstarted.
    public static bool Stopped(IReadOnlyList<Done> done, int targets) => done.Count < targets || done.Any(d => d.Cancelled);
}
