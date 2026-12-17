using System.Numerics;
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
///  3. eyes / mouth that still can't follow (Ruto's eyes) are kept still (FaceFreeze), as the user asked.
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
        // face joints the import's own face bones were mapped onto (Rig.FaceBoneMap) stay on its face: its clips are
        // baked onto the model (the player's sets and cutscenes, a character's sets and cutscenes), and the bake moves
        // each face bone from the model's own rest, so nothing pulls them to the target's layout (anime face rigs)
        var own = OwnFace(plan);
        int moved = 0;
        foreach (var (bone, pos) in fix)
            if (!own.Contains(bone) && !plan.JointOverrides.ContainsKey(bone)) { plan.JointOverrides[bone] = pos; moved++; }
        var clips = FaceClips(studio, plan.TargetName);
        var report = FaceCheck.Run(plan, clips);
        if (clips.Count == 0) report.Notes.Add($"no face clips known for {plan.TargetName}; her face follows its expressions unchecked");
        var advice = FaceFix.Advise(report);
        // a mapped own face is driven by the baked clips; the check reads the game's unbaked ones, so it isn't frozen unasked
        var parts = freeze ?? (clips.Count > 0 && own.Count == 0 ? advice.Freeze : FreezeParts.None);
        int frozen = parts != FreezeParts.None ? FaceFreeze.Apply(plan.Fitted, plan.Target, parts) : 0;
        var result = new FaceResult(advice, report, moved, frozen, parts);
        foreach (var l in result.Lines()) plan.Fitted.Notes.Add(l.Trim());
        return result;
    }

    /// The target's face bones (under Face_Root) that the import's own face bones were mapped onto, when the build bakes
    /// the clips onto the model (own shape, not a game model); empty otherwise.
    internal static HashSet<string> OwnFace(ImportPlan plan)
    {
        var res = new HashSet<string>(StringComparer.Ordinal);
        if (!plan.OwnShape || Rig.RigFitter.IsGameModel(plan.Source)) return res;
        foreach (int t in plan.Mapping.SourceToTarget)
            if (t >= 0 && InFace(plan.Target, t)) res.Add(plan.Target.Bones[t].Name);
        // and those the fit placed by the face's shape (Rig.FaceShape: eyes without lid bones)
        foreach (var name in plan.Fitted.Joints.Keys)
            if (plan.Target.Bone(name) is var f and >= 0 && InFace(plan.Target, f)) res.Add(name);
        // a game pivot or helper sitting on a mapped bone (a Ph_ brow helper on its brow, at the same point in the game's
        // rest) went with it in the fit (RigFitter) and stays with it: sent back to the target's layout, an anime model's
        // brow helpers sat 11 cm off her brows on Ganondorf's, and any skin on them swung up to 8 cm with a brow turn
        var t0 = plan.Target;
        var mapped = res.Select(t0.Bone).Where(b => b >= 0).ToList();
        for (int b = 0; b < t0.Bones.Count && mapped.Count > 0; b++)
            if (InFace(t0, b) && !res.Contains(t0.Bones[b].Name) && t0.Bones[b].Name != "Face_Root"
                && mapped.Any(m => Vector3.Distance(t0.Bones[b].BindWorld.Translation, t0.Bones[m].BindWorld.Translation) < 1e-3f))
                res.Add(t0.Bones[b].Name);
        return res;
    }

    static bool InFace(Preview.PreviewModel m, int b)
    {
        for (int i = b; i >= 0; i = m.Bones[i].Parent) if (m.Bones[i].Name == "Face_Root") return true;
        return false;
    }

    static List<SkeletalClip> FaceClips(Studio studio, string target)
    {
        if (!Clips.TryGetValue(target, out var names)) return [];
        if (ClipCache.TryGetValue(target, out var read)) return read;
        // a read that failed isn't kept: the next import tries again
        try { return ClipCache[target] = FaceCli.FindClips(studio, target, names, out _); }
        catch (Exception e) when (e is not OutOfMemoryException) { return []; }
    }
}
