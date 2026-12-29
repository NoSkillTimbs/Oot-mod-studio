namespace OotModStudio.Import.Physics;

/// How a tail moves, by name. Told by its shape (<see cref="TailMove.Of"/>), or chosen.
public enum TailKind
{
    /// Of hair: light and soft, as long hair is.
    Hair,
    /// Thin and bare, a mouse's or a cat's: a light whip, whose end lags and swings over a little.
    Thin,
    /// Thick and fleshy, a lizard's: slow, swings little, hardly minds the wind; the bigger the more.
    Heavy,
    /// Flat and standing: nods at its root and settles, without bending.
    Stiff,
    /// A band of cloth that isn't a tail at all: light and soft, and the wind takes it.
    Cloth,
}

/// The numbers a tail moves by. Between the kinds they run smoothly: a tail that is a little of each gets what lies between.
/// Nothing here belongs to one player character: the shape and the body's height come from the caller.
/// <param name="Weight">0 (weighs nothing) to 1 (a good part of the body's own weight)</param>
/// <param name="Swing">how far its end may go from its rest, as a share of its length. A tail that isn't hanging lies at the
/// bottom of that room like a ball in a bowl, so more of it also means slower</param>
/// <param name="Free">how the room grows along it: with this power of the way (1 evenly, more: a stiffer root)</param>
/// <param name="Firm">how firmly it holds its curve: 0 folds freely, 1 hardly bends</param>
/// <param name="Damp">the share of its speed it loses in a second</param>
/// <param name="Density">kilograms per square metre as the wind and the air see it: more is moved less by them</param>
public sealed record TailMove(TailKind Kind, float Weight, float Swing, float Free, float Firm, float Damp, float Density)
{
    /// Bends nowhere but at its root.
    public bool Rigid => Kind == TailKind.Stiff;

    static readonly TailMove Hair = new(TailKind.Hair, 0, 0.27f, 1.2f, 0.4f, 0.7f, 15), Thin = new(TailKind.Thin, 0, 0.2f, 1.5f, 0.4f, 0.7f, 25),
                             Heavy = new(TailKind.Heavy, 1, 0.15f, 1.5f, 0.9f, 0.99999f, 120), Stiff = new(TailKind.Stiff, 0, 0.06f, 1, 1, 0.98f, 60);
    /// Never told by the shape of a tail: what hangs a band knows it for one (<see cref="Rig.HangingParts"/>).
    static readonly TailMove Band = new(TailKind.Cloth, 0, 0.3f, 1.1f, 0.25f, 0.6f, 8);

    /// <param name="height">of the body it hangs on: what is heavy for a child is not for a giant</param>
    /// <param name="chosen">the kind when somebody chose it; null: told by the shape</param>
    public static TailMove Of(TailShape s, float height, TailKind? chosen = null)
    {
        if (chosen == TailKind.Cloth) return Band;
        // a body holds about 14 litres for each cubic metre of its height (70 at 1.7 m); from 1/160 of that a tail begins to
        // weigh, at as much as the body it is as heavy as it gets
        float weight = Rise(MathF.Log10(MathF.Max(s.Litres, 1e-6f) / (14 * MathF.Max(height * height * height, 1e-6f))), -2.2f, 0);
        // hair: drawn as the hair is, or a tuft that hangs, thin where it starts and widest further down. Flesh starts thick
        float hair = MathF.Max(Rise(s.Hair, 0.4f, 0.8f), Rise(s.Down, 0.6f, 0.9f) * MathF.Max(Rise(s.Tuft, 1.2f, 1.8f), Rise(s.Loose, 0.3f, 0.6f)));
        // a board: flat, short for its thickness, not hanging
        float stiff = Rise(s.Flat, 0.4f, 0.6f) * Rise(s.Slim, 0.05f, 0.09f) * Rise(-s.Down, -0.5f, 0) * (1 - hair);
        if (chosen is { } kind) (hair, stiff, weight) = (kind == TailKind.Hair ? 1 : 0, kind == TailKind.Stiff ? 1 : 0, kind == TailKind.Thin ? 0 : kind == TailKind.Heavy ? MathF.Max(weight, 0.6f) : weight);
        float flesh = 1 - hair - stiff;
        float Mix(Func<TailMove, float> of) => hair * of(Hair) + stiff * of(Stiff) + flesh * ((1 - weight) * of(Thin) + weight * of(Heavy));
        var most = hair >= 0.5f ? TailKind.Hair : stiff >= 0.5f ? TailKind.Stiff : weight >= 0.5f ? TailKind.Heavy : TailKind.Thin;
        return new(chosen ?? most, weight, Mix(m => m.Swing), Mix(m => m.Free), Mix(m => m.Firm), 1 - MathF.Exp(Mix(m => MathF.Log(1 - m.Damp))), Mix(m => m.Density));
    }

    /// For a tail held out from where it would fall: it only swings outwards from there, so its room is smaller (a whip may lash); and as it can't
    /// fall in after a run, one of hair minds the wind more, which carries it out and lets it come back.
    public TailMove Held() => this with { Swing = Kind == TailKind.Thin ? Swing : 0.8f * Swing, Density = Kind == TailKind.Hair ? 0.2f * Density : Density };

    /// 0 up to <paramref name="from"/>, 1 from <paramref name="to"/>, smooth between.
    static float Rise(float x, float from, float to) { float t = Math.Clamp((x - from) / (to - from), 0, 1); return t * t * (3 - 2 * t); }
}
