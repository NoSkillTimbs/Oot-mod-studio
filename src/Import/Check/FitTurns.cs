namespace OotModStudio.Import.Check;

/// What the turns a fit gives the limbs say about the bones it was told to use.
public static class FitTurns
{
    /// No rest pose has its shins this far from upright: past it the toes were taken for the ankle, or the ankle for the knee.
    public const float MostShin = 40;

    /// The shins that were turned too far, in words; null when none was.
    public static string? Shins(IEnumerable<(string Bone, float Deg)> turns)
    {
        var bad = turns.Where(t => t.Bone.StartsWith("Leg_2_", StringComparison.Ordinal) && t.Deg > MostShin).ToList();
        return bad.Count == 0 ? null : $"the shins had to be turned {bad.Max(t => t.Deg):0} degrees, so the feet may point the wrong way: check the knee and ankle in the Bones list";
    }
}
