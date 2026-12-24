namespace OotModStudio.Import.Rig;

/// What the one uniform scale of an own-shape fit matches on the game character .
public enum SizeRule
{
    /// The hip joints (Leg_1) at the game character's hip height: the stride, sitting and steps match its clips (default).
    HipHeight,
    /// The top of the head at the game character's head top (Link's includes his cap).
    StandingHeight,
    /// The rule the fit had before (an N64 model: OoT Link's size to the game's, so it stays as tall or short as it was
    /// next to Link in OoT; any other file: its ankles-to-head height to the game character's).
    OotRelative,
    /// Its own height from the file, in metres, kept (the game's units are about a metre): a 1.97 m character stands
    /// taller than Link, a short one shorter. Only for files whose units are real sizes (not N64 models).
    RealHeight,
    /// The head joint (the neck) at the game character's. Mods saved with it keep it; a model with a smaller or bigger head
    /// than the game's ends up shorter or taller (a lifelike head up to 10 cm), so new imports take <see cref="ExactHeight"/>.
    GameHeight,
    /// The top of the skull with its ordinary hair (<see cref="HeadCrown"/>) at the game character's: exactly as tall as the
    /// character it replaces; ears, horns, single locks and hats stand out above ("Keep its own height" off).
    ExactHeight,
}

/// The import's fit choices, in one place (the seam the import screen, the command line, the build record and the
/// pipeline go through): an imported file onto the player keeps its own shape and proportions (design A): one uniform
/// scale (<see cref="SizeRule"/>), limbs turned rigidly into the game's bind pose, the game's joints moved to the
/// model's own (<see cref="RigFitter.Options.KeepProportions"/>); written like a player swap so the game retargets the
/// player's clips onto those joints (ImportPipeline.Build, Swap.ModelSwap.Import). The round-5 reshape (joints snapped
/// to the game's, limbs stretched, N64 parts reshaped per axis: <see cref="N64Proportions"/>) is an off-by-default
/// option (<see cref="Reshape"/>).
public static class ImportFit
{
    /// What a fit matches when nothing is said (an N64 model; a rebuild of a build made before the size was recorded).
    public const SizeRule DefaultSize = SizeRule.HipHeight;
    /// The size a new import starts with, in the window and on the command line: exactly as tall as the character it
    /// replaces (an N64 model: hip height, as for its own height).
    public const SizeRule NewImport = SizeRule.ExactHeight;

    /// The own-shape fit at a size.
    public static RigFitter.Options OwnShape(SizeRule size = DefaultSize) => new() { SnapJoints = false, StretchLimbs = false, Size = size };

    /// The round-5 fit, asked for: joints on the game's, limbs stretched, an N64 model reshaped toward the game
    /// character's at <paramref name="strength"/> (0..1).
    public static RigFitter.Options Reshape(float strength = RigFitter.Options.DefaultN64Proportions) => new() { MatchN64Proportions = Math.Clamp(strength, 0, 1) };

    /// The build record's word for a size (<see cref="BuildSettings.Size"/>), and back (null: an unknown word or none).
    public static string Word(SizeRule s) => s switch { SizeRule.StandingHeight => "height", SizeRule.OotRelative => "oot", SizeRule.RealHeight => "real", SizeRule.GameHeight => "game", SizeRule.ExactHeight => "exact", _ => "hip" };
    public static SizeRule? Parse(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "hip" or "hips" or "hip-height" or "hipheight" => SizeRule.HipHeight,
        "height" or "standing" or "standing-height" or "standingheight" or "head" => SizeRule.StandingHeight,
        "oot" or "relative" or "oot-relative" or "ootrelative" => SizeRule.OotRelative,
        "real" or "real-height" or "realheight" or "own-height" => SizeRule.RealHeight,
        "game" or "game-height" or "gameheight" or "neck" => SizeRule.GameHeight,
        "exact" or "exact-height" or "exactheight" => SizeRule.ExactHeight,
        _ => null,
    };

    /// Plain words for a size choice (notes, the CLI's help).
    public static string Words(SizeRule s) => s switch
    {
        SizeRule.StandingHeight => "standing height (its head top at the game character's)",
        SizeRule.OotRelative => "OoT's relative size (as tall as it was next to Link in OoT)",
        SizeRule.RealHeight => "real height (its own height from the file, taller or shorter than the game character)",
        SizeRule.GameHeight => "the game character's height (its neck where the game character's is)",
        SizeRule.ExactHeight => "exactly the game character's height (the top of its head, without ears, horns or hats, where the game character's is)",
        _ => "hip height (its hips at the game character's, so its stride matches the clips)",
    };
}
