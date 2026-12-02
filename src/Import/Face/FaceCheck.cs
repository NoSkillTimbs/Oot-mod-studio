using System.Numerics;
using OotModStudio.Import.Check;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Face;

/// What happened to one of the target's face bones in a swap or import.
public enum FaceBoneStatus
{
    /// A made-from bone of the same name maps onto it: her face part follows it.
    Mapped,
    /// She has a bone of that name, but the mapper's step 4 dropped it (too far from the target's after fitting): her
    /// part follows the nearest mapped parent instead, so Link's clips don't move it.
    Dropped,
    /// She has no bone of that name (e.g. Link's Mouth_Root, Eyebrow_1): nothing of hers is weighted to it.
    NoSource,
}

/// One target face bone. Offsets are model space, in metres, from the skeleton's own Face_Root.
/// <param name="TargetOffset">where the target (Link) has it</param>
/// <param name="SourceOffset">where she has it (null when she has no bone of that name)</param>
/// <param name="WrittenOffset">where the skeleton the build writes has it (JointOverrides included)</param>
/// <param name="DrivesTranslation">some checked clip stores this bone's translation, so in the game the clip puts the
/// bone at the target's layout whatever the written rest position is</param>
/// <param name="Shift">worst over the checked clips and frames: how far her part, at her own joint, moves differently
/// from how the same part of the target moves (relative to the head), in metres. Rest layout mismatch shows here.</param>
public sealed record FaceBone(string Bone, string? SourceBone, FaceBoneStatus Status, string Reason,
                              Vector3 TargetOffset, Vector3? SourceOffset, Vector3 WrittenOffset, bool DrivesTranslation, float Shift)
{
    /// Her layout minus the target's, in metres (0 when she has no such bone).
    public float LayoutDifference => SourceOffset is { } s ? Vector3.Distance(s, TargetOffset) : 0;
}

public sealed class FaceReport
{
    public List<FaceBone> Bones { get; } = [];
    public List<string> Clips { get; } = [];
    public List<string> Notes { get; } = [];
    /// Worst <see cref="FaceBone.Shift"/> over the eye and eyelid bones / the mouth bones (metres).
    public float EyeShift => Bones.Where(b => FaceParts.IsEye(b.Bone)).Select(b => b.Shift).DefaultIfEmpty(0).Max();
    public float MouthShift => Bones.Where(b => FaceParts.IsMouth(b.Bone)).Select(b => b.Shift).DefaultIfEmpty(0).Max();

    public IEnumerable<string> Lines()
    {
        yield return $"face bones: {Bones.Count(b => b.Status == FaceBoneStatus.Mapped)} mapped, {Bones.Count(b => b.Status == FaceBoneStatus.Dropped)} dropped, {Bones.Count(b => b.Status == FaceBoneStatus.NoSource)} not in the made-from rig";
        yield return $"clips checked: {string.Join(", ", Clips)}";
        yield return $"worst shift: eyes {EyeShift * 100:0.0} cm, mouth {MouthShift * 100:0.0} cm";
        foreach (var b in Bones)
            yield return $"  {b.Bone,-22} {b.Status,-8} target {Cm(b.TargetOffset)}  hers {(b.SourceOffset is { } s ? Cm(s) : "-"),-22} written {Cm(b.WrittenOffset)}  diff {b.LayoutDifference * 100,4:0.0} cm  {(b.DrivesTranslation ? "clip sets T" : "           ")}  shift {b.Shift * 100,4:0.0} cm{(b.Status == FaceBoneStatus.Dropped ? "  (" + b.Reason + ")" : "")}";
        foreach (var n in Notes) yield return "  note: " + n;
    }

    static string Cm(Vector3 v) => $"({v.X * 100,5:0.0} {v.Y * 100,5:0.0} {v.Z * 100,5:0.0})";
}

/// Which face bones belong to which part.
public static class FaceParts
{
    public static bool IsEye(string b) => b.Contains("Eyelid", StringComparison.Ordinal) || b.Contains("Eyeball", StringComparison.Ordinal);
    public static bool IsMouth(string b) => b.StartsWith("Lip_", StringComparison.Ordinal) || b.StartsWith("Teeth_", StringComparison.Ordinal)
                                            || b.StartsWith("Tongue", StringComparison.Ordinal) || b.StartsWith("Cheek", StringComparison.Ordinal) || b == "Mouth_Root";

    /// Face_Root and everything under it (Ph_ helpers included: the eyelid and brow helpers carry the weights).
    public static List<int> Subtree(PreviewModel m)
    {
        var list = new List<int>();
        int root = m.Bone("Face_Root");
        if (root < 0) return list;
        var inFace = new bool[m.Bones.Count];
        for (int i = 0; i < m.Bones.Count; i++)
        {
            int p = m.Bones[i].Parent;
            inFace[i] = i == root || (p >= 0 && p < i && inFace[p]);
            if (inFace[i]) list.Add(i);
        }
        return list;
    }
}

/// Face check for a swap or import: which of the target's face bones her face follows, which the mapper dropped, and
/// how far her eyes and mouth would slide when the target's clips play.
///
/// Why it matters: in this game expressions are bones (eyelids, eyeballs, lips, teeth, tongue under Face_Root) driven
/// by the target's ordinary skeletal clips, not texture swaps. Those clips store each face bone's local translation
/// too, so in the game every face bone sits at the target's layout while a clip plays, whatever rest position the
/// written skeleton gives it. Her face mesh is bound at the written rest positions; where those differ from the
/// target's layout her eyes and lips are pushed by the difference.
public static class FaceCheck
{
    /// The check for a prepared import (joints as the build writes them, JointOverrides included).
    public static FaceReport Run(ImportPlan plan, IEnumerable<SkeletalClip> clips) =>
        Run(plan.Source, plan.Mapping, plan.Target, SwapCheck.BuildJoints(plan), clips);

    /// <param name="source">the made-from model (or the imported file's skeleton)</param>
    /// <param name="writtenJoints">model-space joints the build writes (SwapCheck.BuildJoints); missing = target's</param>
    /// <param name="clips">the target's clips to measure with (face clips such as Ocarina_Child_Face_CloseEye)</param>
    public static FaceReport Run(SourceModel source, RigMapping mapping, PreviewModel target, IReadOnlyDictionary<string, Vector3> writtenJoints, IEnumerable<SkeletalClip> clips)
    {
        var rep = new FaceReport();
        var face = FaceParts.Subtree(target);
        if (face.Count == 0) { rep.Notes.Add($"{target.Name} has no Face_Root: no face rig to check"); return rep; }
        var written = SwapCheck.WithJoints(target, writtenJoints);
        var srcIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < source.Bones.Count; i++) srcIndex.TryAdd(source.Bones[i].Name, i);
        int srcFace = srcIndex.GetValueOrDefault("Face_Root", -1);
        var srcRoot = srcFace >= 0 ? source.Bones[srcFace].BindWorld.Translation : (Vector3?)null;
        if (srcRoot == null) rep.Notes.Add("the made-from model has no Face_Root: her offsets are not comparable");
        var tRoot = target.Bones[face[0]].BindWorld.Translation;
        var wRoot = written.Bones[face[0]].BindWorld.Translation;
        var clipList = clips.ToList();
        rep.Clips.AddRange(clipList.Select(c => c.Name));

        // her joint positions in the written model's space (game swaps keep their own space; imports are fitted)
        var herPos = new Vector3?[target.Bones.Count];
        bool gameSwap = Rig.RigFitter.IsGameModel(source);
        if (!gameSwap) rep.Notes.Add("imported file: shifts are measured at the written joints (the file's own joints are not in game space)");
        foreach (int t in face.Where(_ => gameSwap))
        {
            string n = target.Bones[t].Name;
            if (srcIndex.TryGetValue(n, out int s)) herPos[t] = source.Bones[s].BindWorld.Translation;
        }
        var shift = Shift(target, written, herPos, clipList, out var drives);

        foreach (int t in face)
        {
            var tb = target.Bones[t];
            if (tb.Name.StartsWith("Ph_", StringComparison.Ordinal) && !IsWeighted(target, t) && !srcIndex.ContainsKey(tb.Name)) continue;
            FaceBoneStatus status; string reason; string? sname = null; Vector3? soff = null;
            if (srcIndex.TryGetValue(tb.Name, out int s))
            {
                sname = source.Bones[s].Name;
                if (srcRoot is { } r) soff = source.Bones[s].BindWorld.Translation - r;
                int mapped = s < mapping.SourceToTarget.Length ? mapping.SourceToTarget[s] : -1;
                var m = mapping.Matches.FirstOrDefault(x => x.SourceBone == s);
                if (mapped == t) { status = FaceBoneStatus.Mapped; reason = m?.Reason ?? "same name"; }
                else { status = FaceBoneStatus.Dropped; reason = m?.Reason ?? (mapped >= 0 ? $"mapped to {target.Bones[mapped].Name} instead" : "unmapped"); }
            }
            else { status = FaceBoneStatus.NoSource; reason = "no bone of this name in the made-from rig"; }
            rep.Bones.Add(new FaceBone(tb.Name, sname, status, reason, tb.BindWorld.Translation - tRoot, soff,
                written.Bones[t].BindWorld.Translation - wRoot, drives[t], shift[t]));
        }
        int dropped = rep.Bones.Count(b => b.Status == FaceBoneStatus.Dropped && (FaceParts.IsEye(b.Bone) || FaceParts.IsMouth(b.Bone)));
        if (dropped > 0) rep.Notes.Add($"{dropped} eye/mouth bone(s) dropped by the bone mapper: those parts of her face won't move with the target's clips");
        return rep;
    }

    static bool IsWeighted(PreviewModel m, int bone) => m.Meshes.Any(me => me.Bones.Contains(bone));

    /// Per target bone: worst displacement difference (metres) between her part at her joint on <paramref name="written"/>
    /// and the target's part at its joint on <paramref name="target"/>, both relative to Face_Root's parent (the head),
    /// over a few frames of each clip. <paramref name="drives"/>: a clip stores the bone's translation.
    public static float[] Shift(PreviewModel target, PreviewModel written, Vector3?[] herPos, IReadOnlyList<SkeletalClip> clips, out bool[] drives)
    {
        int n = target.Bones.Count;
        var worst = new float[n];
        drives = new bool[n];
        int root = target.Bone("Face_Root");
        int head = root >= 0 ? target.Bones[root].Parent : -1;
        if (head < 0) return worst;
        var face = FaceParts.Subtree(target);
        foreach (var clip in clips)
        {
            foreach (int t in face)
            {
                int k = clip.TrackIndex(target.Bones[t].Name);
                if (k >= 0 && clip.Tracks[k].HasTranslation) drives[t] = true;
            }
            var bt = ClipBinding.Same(clip, target);
            var bw = ClipBinding.Same(clip, written);
            int frames = Math.Max(1, Math.Min(clip.FrameCount, 24));
            for (int fi = 0; fi <= frames; fi++)
            {
                float f = clip.FrameCount * fi / (float)frames;
                var st = SkinRelative(target, clip.SamplePose(f, bt), head);
                var sw = SkinRelative(written, clip.SamplePose(f, bw), head);
                foreach (int t in face)
                {
                    var qT = target.Bones[t].BindWorld.Translation;
                    var qW = herPos[t] ?? written.Bones[t].BindWorld.Translation;
                    var dT = Vector3.Transform(qT, st[t]) - qT;
                    var dW = Vector3.Transform(qW, sw[t]) - qW;
                    worst[t] = Math.Max(worst[t], Vector3.Distance(dT, dW));
                }
            }
        }
        return worst;
    }

    /// Skinning matrices relative to the head's: what a vertex bound to each bone does as seen from the head.
    static Matrix4x4[] SkinRelative(PreviewModel m, Pose pose, int head)
    {
        var w = m.World(pose);
        var skin = new Matrix4x4[w.Length];
        for (int i = 0; i < w.Length; i++) skin[i] = m.Bones[i].InverseBind * w[i];
        Matrix4x4.Invert(skin[head], out var ih);
        for (int i = 0; i < w.Length; i++) skin[i] *= ih;
        return skin;
    }
}

/// What to do with her face, from the check run with <see cref="FaceFix.TargetLayoutJoints"/> applied.
public sealed record FaceAdvice(bool UseTargetLayout, FreezeParts Freeze, string Why);

/// Proposed corrections, as pure functions over joints and weights.
public static class FaceFix
{
    /// Above this (metres) her eyelids miss her eyes when they close: her eyes sit too far from the target's pivots
    /// (Ruto's Zora eyes, 2 cm forward of Link's, leave 3–4 cm gaps; Malon's 0.7 cm closes cleanly).
    public const float EyeLimit = 0.015f;
    /// Above this the lips tear away from the teeth (Malon 1.7 cm and Ruto 1.2 cm still look right).
    public const float MouthLimit = 0.03f;

    /// Advice from the check of the fixed joints (<paramref name="fixedReport"/>).
    public static FaceAdvice Advise(FaceReport fixedReport)
    {
        var freeze = FreezeParts.None;
        var why = new List<string>();
        if (fixedReport.Bones.Count == 0) return new FaceAdvice(false, FreezeParts.None, "no face rig");
        if (fixedReport.EyeShift > EyeLimit) { freeze |= FreezeParts.Eyes; why.Add($"her eyelids would miss her eyes by up to {fixedReport.EyeShift * 100:0.0} cm when they close: eyes kept still"); }
        else why.Add($"her eyes follow the target's blinks (up to {fixedReport.EyeShift * 100:0.0} cm off)");
        if (fixedReport.MouthShift > MouthLimit) { freeze |= FreezeParts.Mouth; why.Add($"her mouth would tear by up to {fixedReport.MouthShift * 100:0.0} cm: mouth kept still"); }
        else why.Add($"her mouth follows the target's (up to {fixedReport.MouthShift * 100:0.0} cm off)");
        return new FaceAdvice(true, freeze, string.Join("; ", why));
    }

    /// JointOverrides-style face joints: every bone under (and including) Face_Root placed at the target's own local
    /// offset from its written parent, so the written rest layout is the layout the target's clips put the face in.
    /// Merge into ImportPlan.JointOverrides. The head and body keep the joints already written (her proportions).
    /// Her face mesh then stays where it is at rest and is moved only by the clips' own motion, around the target's
    /// pivots: the eyelids and eyeballs turn about points up to the layout difference away from hers.
    public static Dictionary<string, Vector3> TargetLayoutJoints(PreviewModel target, IReadOnlyDictionary<string, Vector3> writtenJoints)
    {
        var written = SwapCheck.WithJoints(target, writtenJoints);
        var world = new Matrix4x4[target.Bones.Count];
        for (int i = 0; i < world.Length; i++) world[i] = written.Bones[i].BindWorld;
        var result = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        foreach (int i in FaceParts.Subtree(target))
        {
            var b = target.Bones[i];
            if (b.Parent < 0) continue;
            world[i] = PreviewModel.Local(b.Scale, b.Rotation, b.Translation) * world[b.Parent];
            result[b.Name] = world[i].Translation;
        }
        return result;
    }
}

/// Which face parts to freeze.
[Flags]
public enum FreezeParts { None = 0, Eyes = 1, Mouth = 2 }

/// Fallback for a face that can't follow the target's clips: her eye (and optionally mouth) vertices are re-weighted
/// from the eye bones to Face_Root, so her eyes stay still and open (or her mouth stays closed) whatever the clip does.
public static class FaceFreeze
{
    /// Bones whose weights move to Face_Root for these parts (target skeleton indices).
    public static HashSet<int> Bones(PreviewModel target, FreezeParts parts)
    {
        var set = new HashSet<int>();
        foreach (int i in FaceParts.Subtree(target))
        {
            string n = target.Bones[i].Name;
            if (n == "Face_Root") continue;
            if ((parts.HasFlag(FreezeParts.Eyes) && FaceParts.IsEye(n)) || (parts.HasFlag(FreezeParts.Mouth) && FaceParts.IsMouth(n))) set.Add(i);
        }
        return set;
    }

    /// New bone index / weight arrays for one mesh (MeshData layout: MaxInfluences per vertex), the frozen bones'
    /// weights summed onto <paramref name="toBone"/>. Returns the number of vertices changed.
    public static int Reweight(int[] boneIndices, float[] weights, ISet<int> frozen, int toBone, out int[] newIndices, out float[] newWeights)
    {
        const int K = MeshData.MaxInfluences;
        var ni = (int[])boneIndices.Clone();
        var nw = (float[])weights.Clone();
        newIndices = ni; newWeights = nw;
        int changed = 0;
        for (int v = 0; v * K < newIndices.Length; v++)
        {
            float moved = 0; int slot = -1;
            for (int k = 0; k < K; k++)
            {
                int i = v * K + k;
                if (i >= newIndices.Length || i >= newWeights.Length) break;
                if (newWeights[i] > 0 && frozen.Contains(newIndices[i])) { moved += newWeights[i]; newWeights[i] = 0; newIndices[i] = 0; }
                else if (newWeights[i] > 0 && newIndices[i] == toBone) slot = i;
            }
            if (moved <= 0) continue;
            changed++;
            if (slot < 0)
                for (int k = 0; k < K; k++) { int i = v * K + k; if (i < newWeights.Length && newWeights[i] <= 0) { slot = i; break; } }
            newIndices[slot] = toBone;
            newWeights[slot] += moved;
            // keep the vertex's influences sorted by weight (largest first), as the fitter writes them
            int vv = v;
            var pairs = Enumerable.Range(0, K).Select(k => (I: ni[vv * K + k], W: nw[vv * K + k])).OrderByDescending(p => p.W).ToArray();
            for (int k = 0; k < K; k++) { newIndices[v * K + k] = pairs[k].W > 0 ? pairs[k].I : 0; newWeights[v * K + k] = pairs[k].W; }
        }
        return changed;
    }

    /// Applies <see cref="Reweight"/> to every mesh of a fitted model, in place. Returns the vertices changed.
    public static int Apply(FittedModel fit, PreviewModel target, FreezeParts parts)
    {
        int root = target.Bone("Face_Root");
        if (root < 0 || parts == FreezeParts.None) return 0;
        var frozen = Bones(target, parts);
        int total = 0;
        foreach (var m in fit.Meshes)
        {
            total += Reweight(m.BoneIndices, m.Weights, frozen, root, out var bi, out var w);
            m.BoneIndices = bi; m.Weights = w;
        }
        return total;
    }
}
