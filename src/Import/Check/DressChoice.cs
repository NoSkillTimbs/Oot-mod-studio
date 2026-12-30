using System.Collections.Concurrent;
using System.IO.Hashing;
using OotModStudio.Import.Swap;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Check;

/// Which limits an adult's long skirt gets when she is the player: each of <see cref="PlayerDress.AdultCuts"/> is played on
/// her own skirt and body through Link's moves (<see cref="DressCheck"/>), and the one that shows the least of her legs is
/// kept. The first of them (the young characters' limits) is the yardstick: one that shows more than it in an everyday
/// move, or much more in any, is out. Kept per character, so planning the same swap again costs nothing.
public static class DressChoice
{
    /// How much each move counts (the ones seen most: running, walking, standing).
    static double Weight(string move) => move switch { "run" => 3, "idle" or "walk" => 2, "jumpatk" or "fall" => 0.5, _ => 1 };

    /// One number for a skirt: the legs shown on average, and an eighth of the worst frame.
    static double Score(IReadOnlyList<DressCheck.Shown> r) => r.Sum(x => Weight(x.Move.Name) * (x.Mean + x.Worst / 8));

    /// Whether a skirt shows more of the legs than the yardstick in an everyday move, or much more in any (the same moves in the same order).
    internal static bool Worse(IReadOnlyList<DressCheck.Shown> r, IReadOnlyList<DressCheck.Shown> yard) =>
        r.Zip(yard).Any(x => x.First.Mean > x.Second.Mean + (x.First.Move.Name is "idle" or "walk" or "run" or "fall" ? 2 : 15));

    static readonly ConcurrentDictionary<string, PlayerDress.Settings?> Kept = new(StringComparer.Ordinal);

    /// The limits for the swap's cloth file, or null (<see cref="PlayerDress.Default"/>): a young character, no long skirt,
    /// or no legs under it to measure.
    internal static PlayerDress.Settings? For(byte[] cloth, SwapPlan plan, SwapBaseline b)
    {
        if (plan.Player is not { } player || plan.SourcePreview is not { } own || !DressCheck.IsAdult(own) || b.Current(plan.SourceModel) is not { } plain) return null;
        return Kept.GetOrAdd($"{player}|{XxHash64.HashToUInt64(cloth):x16}|{XxHash64.HashToUInt64(plain):x16}|{plan.AxisTurns.Count}", _ =>
        {
            // her skeleton as the player model has it
            var turned = plan.AxisTurns.Count > 0 ? PreviewModelLoader.Load(SwapAxes.Apply(plain, plan.AxisTurns, out var _)) : own;
            return Best(cloth, own, turned, player, b.Game);
        });
    }

    /// <param name="own">the character's own model (what the tuning measures)</param>
    /// <param name="turned">the same with the player's bone axes (what Link's clips play on)</param>
    public static PlayerDress.Settings? Best(byte[] cloth, PreviewModel own, PreviewModel turned, string player, Func<string, byte[]?> game)
    {
        if (!DressCheck.IsAdult(own) || !new GameCloth(cloth).Meshes.Any(m => PlayerDress.IsLong(m, own))) return null;
        var moves = DressCheck.Clips(player, game);
        var leftOut = game(Mods.ResourcePaths.Model(player, player)) is { } link ? SwapTracks.Garment(PreviewModelLoader.Load(link), turned) : [];
        List<DressCheck.Shown>? yard = null;
        PlayerDress.Settings? best = null; double least = double.MaxValue;
        foreach (var set in PlayerDress.AdultCuts)
        {
            if (PlayerDress.Tune(cloth, own, out _, set) is not { } tuned) return null;
            var r = DressCheck.Run(turned, [new GameCloth(tuned)], moves, leftOut, asBefore: true);
            if (r.Count == 0) return null;
            yard ??= r;
            if (Worse(r, yard)) continue;
            if (Score(r) is var s && s < least) (best, least) = (set, s);
        }
        return best;
    }
}
