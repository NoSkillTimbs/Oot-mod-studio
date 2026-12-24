namespace OotModStudio.Import.Physics;

/// Old and low-detail models get no moving hair (and, when they have it, no moving clothes): theirs are a few large
/// triangles, which fold or tear when cloth moves them. Anything that gives an import physics of its own asks here first.
public static class LowDetail
{
    /// A whole model with fewer triangles than this is too coarse. Measured: models from the oldest consoles (256 to 773)
    /// lie under it; one of 1,374, whose hair moves well enough to be tested,
    /// lies over it, and the leanest model with a head of real hair (4,799) far over. One of 1,490 without movable hair is not caught:
    /// no limit can leave it out and keep the other.
    public const int FewTriangles = 1000;
    /// A strand with fewer rows of vertices along it than this can't bend. The locks of a coarse model have 4, the fewest measured;
    /// real hair mostly has 9 or more.
    public const int FewRows = 4;

    /// Why the whole model is left still; null when it has the detail to move.
    public static string? Why(ImportPlan plan) =>
        plan.Source.FromN64 ? "an N64 model" : plan.SourceTriangles < FewTriangles ? $"only {plan.SourceTriangles:N0} triangles" : null;

    /// Why this strand is left still: the model, or too few rows of its own.
    public static string? Why(ImportPlan plan, HairStrands.Strand strand) =>
        Why(plan) ?? (strand.Rows < FewRows ? $"only {strand.Rows} rows of vertices along it" : null);
}
