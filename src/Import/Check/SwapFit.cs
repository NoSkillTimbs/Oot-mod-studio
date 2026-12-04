using OotModStudio.Catalog;

namespace OotModStudio.Import.Check;

/// How well one game character's model suits a swap onto a target character: about the same height (head bone in
/// the bind pose within ±10%) and humanoid (both arms and both legs). Swaps keep the swapped-in character's own size,
/// so a much taller or shorter model, or one without arms and legs, can't follow the target's animations.
public static class SwapFit
{
    public const float HeightTolerance = 0.10f;

    public sealed record Fit(CatalogEntry Entry, bool Good, string? Reason, float HeightRatio);

    static readonly string[][] Limbs =
    [
        ["Leg_1_L", "Thigh_L", "UpperLeg_L", "Leg_L", "L_Thigh", "LeftUpLeg"],
        ["Leg_1_R", "Thigh_R", "UpperLeg_R", "Leg_R", "R_Thigh", "RightUpLeg"],
        ["Arm_1_L", "UpperArm_L", "Arm_L", "L_UpperArm", "LeftArm"],
        ["Arm_1_R", "UpperArm_R", "Arm_R", "R_UpperArm", "RightArm"],
    ];

    /// Has both legs and both arms (Leg_1_L/R and Arm_1_L/R, or the usual equivalents).
    public static bool IsHumanoid(GameCatalog catalog, CatalogEntry e)
    {
        var names = new HashSet<string>(e.BoneNameIds.Where(i => i >= 0 && i < catalog.Names.Count).Select(i => catalog.Names[i]), StringComparer.OrdinalIgnoreCase);
        return Limbs.All(alts => alts.Any(names.Contains));
    }

    /// Bind-pose head height (metres), or null when the skeleton has no head bone.
    public static float? Height(CatalogEntry e) => e.HeadBindPosition is { Length: >= 2 } h && h[1] > 0.05f ? h[1] : null;

    public static Fit Assess(GameCatalog catalog, CatalogEntry target, CatalogEntry candidate)
    {
        float? ht = Height(target), hc = Height(candidate);
        float ratio = ht is { } a && hc is { } b ? b / a : float.NaN;
        if (!IsHumanoid(catalog, candidate)) return new(candidate, false, "not humanoid", ratio);
        // one Link as the other: the same rig at another age
        if (Swap.ModelSwap.IsPlayer(target.Id) && Swap.ModelSwap.IsPlayer(candidate.Id)) return new(candidate, true, null, ratio);
        if (hc == null) return new(candidate, false, "no head bone", ratio);
        if (ht == null) return new(candidate, true, null, ratio);      // nothing to compare against
        if (MathF.Abs(ratio - 1) > HeightTolerance)
            return new(candidate, false, ratio > 1 ? $"{ratio - 1:P0} taller" : $"{1 - ratio:P0} shorter", ratio);
        return new(candidate, true, null, ratio);
    }

    /// Every candidate assessed against <paramref name="target"/> (the target itself left out), good fits first.
    public static List<Fit> Rank(GameCatalog catalog, CatalogEntry target, IEnumerable<CatalogEntry> candidates) =>
        candidates.Where(c => c != target).Select(c => Assess(catalog, target, c)).OrderBy(f => f.Good ? 0 : 1).ToList();
}
