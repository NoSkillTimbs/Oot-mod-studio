using System.Numerics;
using OotModStudio.Import.Rig;
using OotModStudio.Preview;

namespace OotModStudio.Import.Check;

/// Whether a model's size and build suit the character it replaces, read beside the fit (the fit itself is unchanged).
public static class SizeFit
{
    /// Head top above the floor (metres), and shoulder width, leg and head length as shares of that height.
    public readonly record struct Body(float Height, float Shoulders, float Legs, float Head);

    /// <param name="Own">the file's own height, head top above the floor (metres); null when the file doesn't say for sure</param>
    public sealed record Reading(float? Own, Body Model, Body Target);

    /// Past this share of the character's height (either way) the model is much taller or shorter. The game's Link is
    /// 1.17 m as a child and 1.67 m as an adult; Uma figures (1.60) and Pokémon trainers (1.63) stay inside it on the
    /// adult and go past it on the child.
    public const float Height = 0.15f;
    /// Times the character's share past which a build is "very" different. Joint places differ from rig to rig (the test
    /// models' shoulders run from 0.6 to 1.3 of Link's), so shoulders need the most.
    public const float Broad = 1.5f, BigHead = 1.4f, ShortLegs = 0.8f;

    /// The game's Link as a child and as an adult, head top measured as here.
    const float ChildLink = 1.17f, AdultLink = 1.67f;

    public static bool Taller(float own, float than) => own > than * (1 + Height);
    public static bool Shorter(float own, float than) => own < than / (1 + Height);

    /// Whether the file's own height and the character's differ enough to offer the choice.
    public static bool HeightDiffers(Reading r) => r.Own is { } own && (Taller(own, r.Target.Height) || Shorter(own, r.Target.Height));

    /// The other age's Link when the file's height suits it and not this one (its file name); else null.
    public static string? OtherAge(Reading r, string target)
    {
        var (other, height) = target == "Player_Child" ? ("Player_Adult", AdultLink) : target == "Player_Adult" ? ("Player_Child", ChildLink) : (null, 0f);
        return other != null && HeightDiffers(r) && !Taller(r.Own!.Value, height) && !Shorter(r.Own!.Value, height) ? other : null;
    }

    /// The height sentence, with both heights.
    public static string HeightText(Reading r, string who) =>
        $"This model is much {(Taller(r.Own!.Value, r.Target.Height) ? "taller" : "shorter")} than {who} ({r.Own * 100:0} cm and {r.Target.Height * 100:0} cm).";

    /// The differences of build, one sentence per line; empty when it suits.
    public static List<string> BuildTexts(Reading r, string who)
    {
        var res = new List<string>(); var (m, t) = (r.Model, r.Target);
        if (t.Shoulders > 0 && m.Shoulders > t.Shoulders * Broad) res.Add($"Compared with {who}, its shoulders are much broader.");
        if (t.Head > 0 && m.Head > t.Head * BigHead) res.Add($"Compared with {who}, its head is much bigger.");
        if (t.Legs > 0 && m.Legs > 0 && m.Legs < t.Legs * ShortLegs) res.Add($"Compared with {who}, its legs are much shorter.");
        return res;
    }

    /// The joints of an own-shape fit against the game character's; null when either has no head to measure.
    public static Reading? Of(SourceModel src, FittedModel fit, PreviewModel target)
    {
        if (fit.Meshes.Count == 0 || target.Meshes.Count == 0 || target.Bone("Head") is not (>= 0 and var th) || !fit.Joints.TryGetValue("Head", out var head)) return null;
        float floor = target.Bounds().Min.Y;
        if (Measure(n => target.Bone(n) is >= 0 and var b ? target.Bones[b].BindWorld.Translation : null, HeadCrown.Of(target, target.Bones[th].BindWorld.Translation.Y), floor) is not { } its
            || Measure(n => fit.Joints.TryGetValue(n, out var p) ? p : null, HeadCrown.Of(fit, target, head.Y, name => src.WhyLeftOut(src.ObjectOf(name)) != null), floor) is not { } mine) return null;
        float? own = src.UnitsKnown ? OwnHeight(fit, target, name => src.WhyLeftOut(src.ObjectOf(name)) != null) : null;
        return new(own, mine, its);
    }

    /// The head top above the floor at the file's own size (metres), of a file whose units are known; null when the fit
    /// can't be measured or the size says nothing. The question states it and "Own height" gives it (RigFitter.SizeTo).
    internal static float? OwnHeight(FittedModel fit, PreviewModel target, Func<string, bool>? leftOut)
    {
        if (fit.Scale <= 1e-6f || !fit.Joints.TryGetValue("Head", out var head) || HeadCrown.Of(fit, target, head.Y, leftOut) is not { } top
            || top - target.Bounds().Min.Y is not (>= 0.05f and var above)) return null;
        // a file exactly one or two units tall was made to fit a box; outside a person's range it is no real size either
        float h = above / fit.Scale;
        var ys = fit.Meshes.SelectMany(m => m.Positions).Select(p => p.Y).ToList();
        float all = ys.Count == 0 ? 0 : (ys.Max() - ys.Min()) / fit.Scale;
        return h is >= 0.2f and <= 3f && !(all >= 0.99f && MathF.Abs(all - MathF.Round(all)) < 0.002f) ? h : null;
    }

    static Body? Measure(Func<string, Vector3?> joint, float? top, float floor)
    {
        if (top is not { } t || t - floor < 0.05f || joint("Head") is not { } head) return null;
        float h = t - floor;
        float shoulders = joint("Arm_1_L") is { } l && joint("Arm_1_R") is { } r ? Vector3.Distance(l, r) / h : 0;
        float legs = joint("Leg_1_L") is { } a && joint("Leg_1_R") is { } b ? ((a.Y + b.Y) / 2 - floor) / h : 0;
        return new(h, shoulders, legs, (t - head.Y) / h);
    }
}
