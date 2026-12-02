using OotModStudio.Containers;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// Whether a swap already in a mod has the target's bone axes (<see cref="SwapAxes"/>, since 1.5.0). A mod built before
/// that, or with --keep-axes, has the source's own frames in its model, its helper bone settings and its cloth, and all
/// three have to agree: a turned model beside helper settings and cloth made for the old frames brings the tented,
/// turned dress back. So a swap that is planned again for a mod (to write its model alone, <see cref="EquipmentOffsets.Apply"/>;
/// to know its files, <see cref="StandaloneExport.Detect"/>) is planned the way the mod has it, and the read-back
/// (<see cref="ModelSwap.Verify"/>) checks the frames the plan says.
public static class SwapFrames
{
    /// How the mod's model has the plan's turned bones.
    public enum Layout
    {
        /// The plan turns no bone: nothing to tell.
        NotTurned,
        /// The mod has no readable copy of the new model (not built yet).
        NoModel,
        /// Every turned bone rests in the target's axes (<see cref="SwapAxes.Turn.World"/>).
        Turned,
        /// Every turned bone rests in the source's own axes: built before the axis fix, or with --keep-axes.
        OwnAxes,
        /// Some of each.
        Mixed,
    }

    /// How the mod's model (<paramref name="modModel"/>, unpacked; null: none) has <paramref name="plan"/>'s turned
    /// bones: each is nearer its turned rest or its own. <paramref name="ownAxes"/> lists those in their own axes.
    public static Layout ModelLayout(SwapPlan plan, byte[]? modModel, out List<string> ownAxes)
    {
        ownAxes = [];
        if (plan.AxisTurns.Count == 0 || plan.AxisFrames is not { } f) return Layout.NotTurned;
        if (modModel == null) return Layout.NoModel;
        PreviewModel m;
        try { m = PreviewModelLoader.Load(modModel); }
        catch (Exception) { return Layout.NoModel; }
        int turned = 0;
        foreach (var t in plan.AxisTurns)
        {
            int i = m.Bone(t.Bone), k = f.Index(t.Bone);
            if (i < 0 || k < 0) continue;
            var r = SwapAxes.Rot(m.Bones[i].BindWorld);
            if (SwapAxes.Angle(r, t.World) <= SwapAxes.Angle(r, f.OldWorld[k])) turned++;
            else ownAxes.Add(t.Bone);
        }
        return turned + ownAxes.Count == 0 ? Layout.NoModel : ownAxes.Count == 0 ? Layout.Turned : turned == 0 ? Layout.OwnAxes : Layout.Mixed;
    }

    /// The helper bone documents <paramref name="plan"/> re-expresses for its turned bones (Phive/HelperBoneParam/&lt;Fmdb&gt;…,
    /// <see cref="SwapAxes.Helper"/>) in the pack it writes as <paramref name="planned"/> that <paramref name="modPack"/>
    /// (the mod's copy, its members) lacks.
    internal static IEnumerable<string> MissingHelpers(SwapPlan plan, byte[] planned, IReadOnlyDictionary<string, byte[]>? modPack)
    {
        if (plan.AxisTurns.Count == 0) yield break;
        string prefix = $"Phive/HelperBoneParam/{plan.Fmdb}";
        foreach (var n in GameSarc.Read(planned).Keys.Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
            if (modPack == null || !modPack.ContainsKey(n)) yield return n;
    }

    /// The helper bone documents of the turned axes that the mod's copies of the plan's packs lack ("pack: member").
    public static List<string> MissingHelpers(SwapPlan plan, Func<string, byte[]?> modFile)
    {
        var res = new List<string>();
        if (plan.AxisTurns.Count == 0) return res;
        foreach (var f in plan.Files)
            if (f.Source is SwapSource.Built b && f.RomfsPath.EndsWith(".pack.zs", StringComparison.Ordinal))
            {
                var mine = modFile(f.RomfsPath) is { } p ? GameSarc.Read(p) : null;
                res.AddRange(MissingHelpers(plan, b.Plain, mine).Select(n => $"{f.RomfsPath}:{n}"));
            }
        return res;
    }

    /// A note or warning <see cref="PlanAsBuilt"/> gave about the mod's bone axes ("bone axes: the mod's …").
    public static bool IsAxesMessage(string message) => message.StartsWith("bone axes: the mod's ", StringComparison.Ordinal);

    /// The swap of <paramref name="sourceActor"/> onto <paramref name="targetActor"/> that the mod holds, planned the way
    /// the mod has it: with the target's axes (as <paramref name="options"/> asks) when its model rests in them, or there
    /// is nothing to turn, or no model yet; else without them (FixAxes off), as it was built, with a note saying so. A
    /// model with some bones turned and some not, or a turned model whose packs lack the helper settings for it, gets a
    /// warning: the swap should be made again. Those messages start "bone axes: the mod's" (<see cref="IsAxesMessage"/>).
    public static SwapPlan PlanAsBuilt(Studio studio, string targetActor, string sourceActor, string modRoot, SwapOptions? options = null)
    {
        options ??= new SwapOptions();
        var plan = ModelSwap.Plan(studio, targetActor, sourceActor, modRoot, options);
        if (!options.FixAxes || plan.AxisTurns.Count == 0) return plan;
        var files = new StudioSwapFiles(studio, modRoot);
        var layout = ModelLayout(plan, files.Mod(plan.NewModel), out var own);
        string who = plan.IsPlayer ? "Link's" : "the target's";
        switch (layout)
        {
            case Layout.OwnAxes:
                var kept = ModelSwap.Plan(studio, targetActor, sourceActor, modRoot, options with { FixAxes = false });
                kept.Notes.Add($"bone axes: the mod's {plan.NewModel} has {string.Join(", ", own)} in the character's own axes (made before the axis fix, or with --keep-axes), " +
                               $"and its helper bone settings and cloth go with them, so the swap is planned that way. Make the swap again to give them {who} axes.");
                return kept;
            case Layout.Mixed:
                plan.Warnings.Add($"bone axes: the mod's {plan.NewModel} has {string.Join(", ", own)} in the character's own axes but its other turned bones in {who}: make the swap again.");
                break;
            case Layout.Turned when MissingHelpers(plan, files.Mod) is { Count: > 0 } missing:
                plan.Warnings.Add($"bone axes: the mod's {plan.NewModel} rests in {who} axes, but its packs lack the helper bone settings for them ({string.Join(", ", missing.Take(3))}): make the swap again.");
                break;
        }
        return plan;
    }
}
