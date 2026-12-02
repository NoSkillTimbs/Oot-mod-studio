using System.Collections.Concurrent;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Face;

/// What the face step did to an import, shown in the import screen's Checks and the CLI.
public sealed record FaceResult(FaceAdvice Advice, FaceReport Report, int JointsMoved, int VerticesFrozen, FreezeParts Frozen)
{
    public IEnumerable<string> Lines()
    {
        yield return $"Face: {Advice.Why}.";
        if (JointsMoved > 0) yield return $"  {JointsMoved} face joint(s) placed in the target's face layout under her head, so its expressions move her face as they move its own";
        if (VerticesFrozen > 0) yield return $"  {VerticesFrozen:N0} vertices of the {Frozen.ToString().ToLowerInvariant()} kept still (weighted to the face, not to the moving bones)";
        foreach (var n in Report.Notes) yield return "  " + n;
    }
}

/// The face part of an import or swap, run once at the end of <see cref="ImportPipeline.Prepare"/>:
///  1. her face joints go to the target's own face layout (FaceFix.TargetLayoutJoints, merged into JointOverrides),
///     because the target's clips set every face bone's translation and would pull them there anyway;
///  2. the result is measured with the target's face clips (FaceCheck);
///  3. eyes / mouth that still can't follow (Ruto's eyes) are kept still (FaceFreeze).
public static class FaceStep
{
    /// Face clips per target (Young Link's; other targets: none known yet, so nothing is frozen without evidence).
    static readonly Dictionary<string, string[]> Clips = new(StringComparer.Ordinal)
    {
        ["Player_Child"] = FaceCli.DefaultClips,
    };

    static readonly ConcurrentDictionary<string, List<SkeletalClip>> ClipCache = new(StringComparer.Ordinal);

    /// <param name="freeze">null = follow the advice; otherwise exactly these parts are kept still</param>
    public static FaceResult? Apply(Studio studio, ImportPlan plan, FreezeParts? freeze = null)
    {
        if (plan.Target.Bone("Face_Root") < 0) return null;            // no face rig on the target
        var fix = FaceFix.TargetLayoutJoints(plan.Target, Check.SwapCheck.BuildJoints(plan));
        int moved = 0;
        foreach (var (bone, pos) in fix)
            if (!plan.JointOverrides.ContainsKey(bone)) { plan.JointOverrides[bone] = pos; moved++; }
        var clips = FaceClips(studio, plan.TargetName);
        var report = FaceCheck.Run(plan, clips);
        if (clips.Count == 0) report.Notes.Add($"no face clips known for {plan.TargetName}; her face follows its expressions unchecked");
        var advice = FaceFix.Advise(report);
        var parts = freeze ?? (clips.Count > 0 ? advice.Freeze : FreezeParts.None);
        int frozen = parts != FreezeParts.None ? FaceFreeze.Apply(plan.Fitted, plan.Target, parts) : 0;
        var result = new FaceResult(advice, report, moved, frozen, parts);
        foreach (var l in result.Lines()) plan.Fitted.Notes.Add(l.Trim());
        return result;
    }

    static List<SkeletalClip> FaceClips(Studio studio, string target)
    {
        if (!Clips.TryGetValue(target, out var names)) return [];
        return ClipCache.GetOrAdd(target, t =>
        {
            try { return FaceCli.FindClips(studio, t, names, out _); }
            catch { return []; }
        });
    }
}
