using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// The size check every swap makes: the new model's body against the skeleton its animations were made for, and the
/// game's own fix for a big difference.
///
/// The game retargets a shared animation set onto a model of another size with a RetargetScale component
/// (Component/RetargetScale/…engine__component__RetargetScale.bgyml, named by the actor's RetargetScaleRef): a scale
/// [x, y, z] per clip name for the retargeted motion. Its value is the ratio of the two pelvis (Skl_Root) heights,
/// measured on the game's files:
///  * Npc_Goron_006_Child, GON animations on the big Goron: 1.043 / 0.802 = 1.30 (all 191 clips 1.3);
///  * Enemy_Stalchild_Big: 1.200 / 0.750 = 1.60 (1.6);
///  * Animal_Epona_Child, the adult horse's animations on the foal: 0.947 / 1.520 = 0.62 (0.62).
/// Every game actor that retargets a set with a skeleton file of another size has one (18 of 18: Nabooru 1.006 up to
/// Biggoron 15); the ones without match their skeleton exactly. The swap adds one beyond <see cref="Tolerance"/>, and
/// when the target already has one (Nabooru, the big Goron) its per-clip values are carried over to the new model's size.
public static class SwapSize
{
    /// Pelvis heights within this fraction of the animation skeleton's are left to the game's retargeting and foot IK:
    /// the young characters differ from young Link by 2.6%, and the reference mods (Playable Malon's young Malon) ship
    /// none there. Adults (adult Malon +9%, adult Zelda +15%, Impa +30%) and cross-age swaps (+74%) get one.
    public const double Tolerance = 0.05;

    /// The pelvis (Skl_Root, else Waist) height above the model's origin at rest, or 0 when it has neither.
    public static float PelvisHeight(PreviewModel m)
    {
        int b = m.Bone("Skl_Root");
        if (b < 0) b = m.Bone("Waist");
        return b < 0 ? 0 : m.World(Pose.Bind(m))[b].Translation.Y;
    }

    /// <inheritdoc cref="PelvisHeight(PreviewModel)"/>
    public static float PelvisHeight(byte[] plainBfres)
    {
        try { return PelvisHeight(PreviewModelLoader.Load(plainBfres)); } catch { return 0; }
    }

    /// The new model's pelvis height over the skeleton's, or null when either has no pelvis.
    public static double? Ratio(float model, float skeleton) => model > 0.05f && skeleton > 0.05f ? model / (double)skeleton : null;

    /// True when the ratio is far enough from 1 for the game to need a RetargetScale.
    public static bool Needs(double ratio) => Math.Abs(ratio - 1) > Tolerance;

    /// The member a RetargetScale written by the swap gets in the actor's pack.
    public static string Member(string name) => $"Component/RetargetScale/{name}.engine__component__RetargetScale.bgyml";

    /// The skeletal clip names of an animation archive (none when it can't be read).
    public static List<string> ClipNames(byte[] archivePlain)
    {
        try { return ResLoader.Load(archivePlain).SkeletalAnims.Select(a => a.Name).ToList(); } catch { return []; }
    }

    /// A RetargetScale document: every clip with its scale. A clip the target's own document lists keeps its value,
    /// times <paramref name="existingFactor"/> (the new model's pelvis over the old model's), so the game's per-clip
    /// tuning is kept; every other clip gets its set's ratio.
    public static Dictionary<string, object?> Document(IEnumerable<(string Clip, double Ratio)> clips, Dictionary<string, object?>? existing, double existingFactor)
    {
        var anims = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (existing?.GetValueOrDefault("Animations") is Dictionary<string, object?> old)
            foreach (var (name, v) in old)
                if (v is Dictionary<string, object?> e && e.GetValueOrDefault("Scale") is List<object?> s && s.Count == 3)
                    anims[name] = Entry(s.Select(x => Convert.ToDouble(x) * existingFactor).ToArray());
        foreach (var (clip, ratio) in clips)
            if (!anims.ContainsKey(clip)) anims[clip] = Entry([ratio, ratio, ratio]);
        return new Dictionary<string, object?>(StringComparer.Ordinal) { ["Animations"] = anims };
    }

    static Dictionary<string, object?> Entry(double[] xyz) =>
        new(StringComparer.Ordinal) { ["Scale"] = xyz.Select(v => (object?)(float)Math.Round(v, 3)).ToList() };

    /// Writes the actor's RetargetScale into its pack, or takes out one an earlier swap wrote.
    /// <param name="files">the pack's members being written</param>
    /// <param name="template">the members the pack started from (for the BYML version)</param>
    /// <param name="components">the Components of the actor's own ActorParam in <paramref name="files"/> (edited)</param>
    /// <param name="gameFiles">the game's copy of the pack: its RetargetScale members are kept, any other is an earlier swap's</param>
    /// <param name="gameRef">the game's RetargetScaleRef for the actor (merged), or null</param>
    /// <param name="clips">every retargeted clip with its set's ratio</param>
    /// <param name="existing">the game's RetargetScale document for the actor, or null</param>
    /// <param name="existingFactor">new model's pelvis over the old model's, for <paramref name="existing"/>'s values</param>
    /// <param name="name">the name a new member gets</param>
    internal static Check Apply(bool enabled, Dictionary<string, byte[]> files, IReadOnlyDictionary<string, byte[]> template, Dictionary<string, object?> components,
                                Dictionary<string, byte[]> gameFiles, string? gameRef, List<(string Clip, double Ratio)> clips,
                                float model, float skeleton, Dictionary<string, object?>? existing, double existingFactor, string name)
    {
        double ratio = Ratio(model, skeleton) ?? 1;
        bool scaled = enabled && clips.Count > 0 && (existing != null || Needs(ratio));
        string? member = null;
        // an earlier swap's member (the game's own are kept)
        foreach (var k in files.Keys.Where(k => k.StartsWith("Component/RetargetScale/", StringComparison.Ordinal) && !gameFiles.ContainsKey(k)).ToList()) files.Remove(k);
        if (scaled)
        {
            member = gameRef != null ? Mods.ResourcePaths.Member(gameRef) : Member(name);
            Catalog.ActorPacks.Put(files, member, Document(clips, existing, existingFactor), template);
            components["RetargetScaleRef"] = Mods.ResourcePaths.PackRef(member);
        }
        else if (gameRef != null)
        {
            // the game's own stays as the game has it
            if (gameFiles.TryGetValue(Mods.ResourcePaths.Member(gameRef), out var g)) files[Mods.ResourcePaths.Member(gameRef)] = g;
            components["RetargetScaleRef"] = gameRef;
        }
        else components.Remove("RetargetScaleRef");
        return new Check(model, skeleton, ratio, scaled, scaled ? clips.Select(c => c.Clip).Distinct().Count() : 0, member);
    }

    /// The player's line for the plan: the game fits Link's animations to the player model's height itself.
    public static string DescribePlayer(string what, float model, float skeleton, double ratio) =>
        $"Size: {what}'s pelvis is {model * 100:0} cm high, Link's {skeleton * 100:0} cm ({(ratio >= 1 ? "+" : "")}{(ratio - 1) * 100:0}%). " +
        "The game fits Link's animations to the player's height by itself, so nothing is scaled (a RetargetScale on the player is ignored; checked in game); cutscenes are fitted by the swap";

    /// The size check of one swap: the new model's pelvis against its animations' skeleton, and whether the swap writes
    /// a RetargetScale (with how many clips).
    public sealed record Check(float Model, float Skeleton, double Ratio, bool Scaled, int Clips, string? Member);

    /// One line for the plan: the two heights and what the swap does about them.
    public static string Describe(string what, float model, string against, float skeleton, double ratio, bool scaled) =>
        $"Size: {what}'s pelvis is {model * 100:0} cm high, {against}'s {skeleton * 100:0} cm ({(ratio >= 1 ? "+" : "")}{(ratio - 1) * 100:0}%). " +
        (scaled ? $"Its animations are scaled by {ratio:0.00} (RetargetScale, as the game does for the big Goron, the big Stalchild and the foal)"
         : Needs(ratio) ? $"Size matching is switched off: the animations play at the old size (they'd be scaled by {ratio:0.00})"
         : $"Within {Tolerance * 100:0}%: the game's retargeting and foot IK fit the animations to it, as for its own characters");
}
