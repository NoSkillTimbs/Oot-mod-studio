using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using OotModStudio.Catalog;
using OotModStudio.Import.Rig;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Check;

// Checks a swapped or imported model before it is built, by playing the target character's own animations on it:
//   stretch     a joint's distance to its parent changes by more than 10% (the game's clips carry the target's bone
//               lengths, so joints that sit elsewhere get pulled back to the target's positions);
//   clipping    limbs poking out through clothes (legs through a dress), measured like the cloth-sim harness: cloth
//               vertices binned by height and angle around the limb's axis, limb vertices outside the cloth radius;
//   loose parts mesh islands that come away from the body while animating, and vertices skinned to bones far from
//               where they sit.
// Everything works on PreviewModels (the fitted model with the joints the build writes, and the target's own model),
// so it runs off the UI thread and needs no GL.

public enum CheckKind { Stretch, Clipping, LoosePart }

/// One problem found by <see cref="SwapCheck.Run"/>.
public sealed class CheckFinding
{
    public required CheckKind Kind { get; init; }
    /// The line shown to the user, e.g. "Stretch: left knee up to 18% in Act_SitChair_Wait".
    public required string Text { get; init; }
    /// Stable identity across re-runs (for Ignore): kind plus the joint / part.
    public required string Key { get; init; }
    /// Where it is worst: clip name and archive (null = the bind pose) and frame.
    public string? Clip { get; init; }
    public string? Archive { get; init; }
    public float Frame { get; init; }
    /// Stretch / clipping: fraction (0.18 = 18%); loose parts: metres.
    public float Amount { get; init; }
    /// Stretch: the joints (game bone names) whose distance to their parent changes; the ones a correction moves.
    public IReadOnlyList<string> Bones { get; init; } = [];
    /// Vertices to tint when showing it (mesh index into the checked model, vertex indices).
    public List<(int Mesh, int[] Vertices)> Affected { get; } = [];

    public bool CanCorrect => Kind == CheckKind.Stretch && Bones.Count > 0;
    /// Why "Try to correct" isn't offered (null when it is).
    public string? NoCorrection => Kind switch
    {
        CheckKind.Clipping => "Clipping can't be corrected automatically: reshape or re-weight the clothes or legs in the 3D file, or pick a character whose animations fit.",
        CheckKind.LoosePart => "Loose parts can't be corrected automatically: weight the part to the bone it sits on in the 3D file.",
        _ => Bones.Count == 0 ? "No joint to move." : null,
    };

    /// Per mesh of <paramref name="model"/>, 1 for affected vertices (null for meshes with none).
    public float[]?[] Highlight(PreviewModel model)
    {
        var h = new float[]?[model.Meshes.Count];
        foreach (var (mi, verts) in Affected)
        {
            if (mi < 0 || mi >= h.Length) continue;
            var a = h[mi] ??= new float[model.Meshes[mi].Positions.Length];
            foreach (int v in verts) if (v >= 0 && v < a.Length) a[v] = 1;
        }
        return h;
    }

    public override string ToString() => Text;
}

public sealed class CheckResult
{
    public List<CheckFinding> Findings { get; } = [];
    public List<string> Clips { get; } = [];
    public int Frames { get; set; }
    public TimeSpan Elapsed { get; set; }
    public string Summary => Findings.Count == 0
        ? $"No stretch, clipping or loose parts in {Clips.Count} animations ({Frames} frames checked)."
        : $"{Findings.Count} finding(s) in {Clips.Count} animations ({Frames} frames checked, {Elapsed.TotalSeconds:0.0} s).";
}

public sealed record CheckOptions
{
    public int MaxClips { get; init; } = 16;
    public int FramesPerClip { get; init; } = 8;
    /// A joint's length to its parent may change this much (0.10 = 10%).
    public float StretchLimit { get; init; } = 0.10f;
    /// ... and must change this much more than on the target's own model to count (the game's own squash and stretch).
    public float StretchOverGame { get; init; } = 0.05f;
    /// Share of the covered limb that may poke out through the clothes, beyond what the bind pose already shows.
    public float ClippingLimit { get; init; } = 0.05f;
    /// A part may come this far (metres) away from what it touches at rest.
    public float LooseDistance { get; init; } = 0.03f;
    /// Vertices may sit this far (metres) from the nearest bone they are skinned to.
    public float FarDistance { get; init; } = 0.10f;
}

/// An animation the check plays: samples local bone transforms onto a pose of the given model.
public interface ICheckClip
{
    string Name { get; }
    string Archive { get; }
    int FrameCount { get; }
    /// Writes the pose at <paramref name="frame"/> for <paramref name="model"/> (start from any pose; unbound bones are reset to bind).
    void Sample(PreviewModel model, float frame, Pose pose);
}

/// A game clip played on a model the way the game plays it on the build: as stored, or, for a build whose clips ship
/// baked (<paramref name="baked"/>: the target's game model), as the build writes it for that model
/// (<see cref="Swap.CutsceneRetarget.Played"/>). <paramref name="skeleton"/>: the skeleton the clip's set was made for.
public sealed class GameCheckClip(SkeletalClip clip, string archive, PreviewModel? baked = null, PreviewModel? skeleton = null) : ICheckClip
{
    readonly ConditionalWeakTable<PreviewModel, ClipBinding> _bindings = new();
    readonly ConditionalWeakTable<PreviewModel, Swap.CutsceneRetarget.Played> _played = new();
    public SkeletalClip Clip => clip;
    public string Name => clip.Name;
    public string Archive => archive;
    /// The bones whose tracks the build leaves out of the clips it writes (an import's hair and tail hang on them): they stay at rest.
    public Func<IReadOnlyCollection<string>?>? Still { get; init; }
    public int FrameCount => Math.Max(1, clip.FrameCount);

    public void Sample(PreviewModel model, float frame, Pose pose)
    {
        if (baked != null && !ReferenceEquals(model, baked)) 
        {
            _played.GetValue(model, m => new(skeleton ?? baked, m)).Sample(clip, frame, pose);
            foreach (var name in Still?.Invoke() ?? [])
                if (model.Bone(name) is var i and >= 0) (pose.Scale[i], pose.Rotation[i], pose.Translation[i]) = (model.Bones[i].Scale, model.Bones[i].Rotation, model.Bones[i].Translation);
            return;
        }
        var b = _bindings.GetValue(model, m => GamePlayback.Bind(clip, m, BuildPlayback.Own));
        b.ResetUnbound(pose);
        clip.Sample(frame, pose, b);
    }
}

/// A clip with the joints the user turned by hand, as the build writes them (<see cref="ImportPlan.HandTurns"/>); the
/// target's own model plays without them.
public sealed class TurnedCheckClip(ICheckClip clip, PreviewModel target, IReadOnlyDictionary<string, Quaternion> turns) : ICheckClip
{
    public string Name => clip.Name;
    public string Archive => clip.Archive;
    public int FrameCount => clip.FrameCount;
    public void Sample(PreviewModel model, float frame, Pose pose)
    {
        clip.Sample(model, frame, pose);
        if (ReferenceEquals(model, target)) return;
        foreach (var (name, turn) in turns) if (model.Bone(name) is var b and >= 0) pose.Rotation[b] = Quaternion.Normalize(pose.Rotation[b] * turn);
    }
}

/// A clip given as code (tests, synthetic data).
public sealed class DelegateCheckClip(string name, int frames, Action<PreviewModel, float, Pose> sample) : ICheckClip
{
    public string Name => name;
    public string Archive => "";
    public int FrameCount => frames;
    public void Sample(PreviewModel model, float frame, Pose pose)
    {
        var bind = Pose.Bind(model);
        pose.CopyFrom(bind);
        sample(model, frame, pose);
    }
}

/// What is checked: the model as built (fitted meshes on the skeleton with the joints the build writes), the target
/// character's own model (its joints, and its own animation as the baseline), and which vertices are clothes.
public sealed class CheckSubject
{
    public PreviewModel Model { get; }
    public PreviewModel Target { get; }
    internal readonly bool[][] Cloth;
    internal readonly string[] ClothWord;
    internal readonly float[][] Reach;
    /// Carried in one piece on one bone (<see cref="FittedModel.Whole"/>): no part could come loose.
    internal bool Whole;

    /// <param name="cloth">Per mesh: which vertices are clothes (null = none).</param>
    /// <param name="clothWord">Per mesh: what to call the clothes ("dress"), null = "clothes".</param>
    /// <param name="reach">Per mesh, per vertex: how far (metres) the vertex already sat from the bones it was skinned
    /// to in the source (a big head rigidly on its head bone is the design, not a loose part). Null = 0.</param>
    public CheckSubject(PreviewModel model, PreviewModel target, Func<int, bool[]?>? cloth = null, Func<int, string?>? clothWord = null, Func<int, float[]?>? reach = null)
    {
        Model = model; Target = target;
        int n = model.Meshes.Count;
        Cloth = new bool[n][]; ClothWord = new string[n]; Reach = new float[n][];
        for (int i = 0; i < n; i++)
        {
            int vc = model.Meshes[i].Positions.Length;
            var c = cloth?.Invoke(i);
            Cloth[i] = c != null && c.Length == vc ? c : new bool[vc];
            ClothWord[i] = clothWord?.Invoke(i) ?? "clothes";
            var r = reach?.Invoke(i);
            Reach[i] = r != null && r.Length == vc ? r : new float[vc];
        }
    }

    CheckSubject(PreviewModel model, CheckSubject like)
    {
        Model = model; Target = like.Target; Cloth = like.Cloth; ClothWord = like.ClothWord; Reach = like.Reach; Whole = like.Whole;
    }

    /// The same meshes and cloth on another skeleton (after moving joints).
    public CheckSubject WithModel(PreviewModel model) => new(model, this);

    static readonly Regex ClothName = new("skirt|dress|robe|cloth|apron|cape|gown|kilt|frill|petticoat", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // physics bones of clothes; the game also names twist/assist helpers Ph_ (Ph_Knee_L, Ph_Calf_Assist_L), which are body
    static readonly Regex ClothBone = new("^Ph_.*(Skirt|Dress|Robe|Cloth|Apron|Cape|Mantle|Coat|Sleeve|Loincloth|Frill|Hem)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// Cloth meshes are parts named like clothes (skirt, dress, robe, cloth, ...) or mostly skinned to the source's
    /// cloth physics bones (Ph_Skirt_*, Ph_Robe_*, ...). Parts that mix body and cloth count vertex by vertex.
    public static CheckSubject For(ImportPlan plan, PreviewModel model)
    {
        const int K = MeshData.MaxInfluences;
        var src = plan.Source;
        bool[]? Cloth(int i)
        {
            var pm = model.Meshes[i];
            int n = pm.Positions.Length;
            string mat = pm.Material >= 0 && pm.Material < model.Materials.Count ? model.Materials[pm.Material].Name : "";
            var flags = new bool[n];
            if (ClothName.IsMatch(pm.Name + " " + mat)) { Array.Fill(flags, true); return flags; }
            var sm = i < src.Meshes.Count ? src.Meshes[i] : null;
            if (sm == null || sm.VertexCount * plan.Sides(pm.Name) != n || sm.Weights.Length < sm.VertexCount * K) return flags;
            int ph = 0;
            for (int v = 0; v < n; v++)
            {
                float w = 0;
                for (int k = 0; k < K; k++)
                {
                    int s = v % sm.VertexCount * K + k, b = sm.BoneIndices[s];
                    if (sm.Weights[s] > 0 && b >= 0 && b < src.Bones.Count && ClothBone.IsMatch(src.Bones[b].Name)) w += sm.Weights[s];
                }
                if (w >= 0.3f) { flags[v] = true; ph++; }
            }
            if (ph >= n / 2) Array.Fill(flags, true);   // a cloth part: its leg-weighted rim is cloth too
            return flags;
        }
        string? Word(int i)
        {
            var pm = model.Meshes[i];
            string mat = pm.Material >= 0 && pm.Material < model.Materials.Count ? model.Materials[pm.Material].Name : "";
            var m = ClothName.Match(pm.Name + " " + mat);
            return m.Success ? m.Value.ToLowerInvariant() switch { "cloth" or "frill" => "clothes", "petticoat" => "skirt", var w => w } : null;
        }
        // how far each vertex sat from its own bones in the source (scaled like the fit)
        var sj = src.Bones.Select(b => b.BindWorld.Translation).ToArray();
        var sk = Enumerable.Range(0, sj.Length).Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < sj.Length; i++) if (src.Bones[i].Parent is int p && p >= 0 && p < sj.Length) sk[p].Add(i);
        var hangs = Hanging(plan);
        float[]? Reach(int i)
        {
            var sm = i < src.Meshes.Count ? src.Meshes[i] : null;
            int n = model.Meshes[i].Positions.Length;
            if (sm == null || sm.VertexCount * plan.Sides(model.Meshes[i].Name) != n || sm.Weights.Length < sm.VertexCount * K || sj.Length == 0) return null;
            var r = new float[n];
            for (int v = 0; v < r.Length; v++)
            {
                float d = float.MaxValue, own = 0;
                for (int k = 0; k < K; k++)
                {
                    int s = v % sm.VertexCount * K + k, b = sm.BoneIndices[s];
                    if (b >= 0 && b < hangs.Length && hangs[b]) own += sm.Weights[s];
                    if (sm.Weights[s] >= 0.25f && b >= 0 && b < sj.Length) d = Math.Min(d, SwapCheck.SegmentDistance(sj, sk, b, sm.Positions[v % sm.VertexCount]));
                }
                r[v] = own >= 0.3f ? float.PositiveInfinity : d == float.MaxValue ? 0 : d * plan.Fitted.Scale;
            }
            return r;
        }
        return new CheckSubject(model, plan.Target, Cloth, Word, Reach) { Whole = plan.Fitted.Whole };
    }

    /// Source bones of scarves, cloaks, hair and other things that hang from the body: the game's skeleton has no bone for
    /// them or anything under them, so they ride on the body where they hang. None when a limb wasn't recognised: the bone
    /// left over may be that limb.
    static bool[] Hanging(ImportPlan plan)
    {
        var bones = plan.Source.Bones; var to = plan.Mapping.SourceToTarget;
        var found = to.Where(t => t >= 0 && t < plan.Target.Bones.Count).Select(t => plan.Target.Bones[t].Name).ToHashSet();
        string[] limbs = ["Arm_1", "Arm_2", "Wrist", "Leg_1", "Leg_2", "Ankle"];
        var hangs = new bool[bones.Count];
        if (limbs.SelectMany(l => new[] { l + "_L", l + "_R" }).Any(l => plan.Target.Bone(l) >= 0 && !found.Contains(l))) return hangs;
        for (int i = 0; i < hangs.Length; i++) hangs[i] = i >= to.Length || to[i] < 0;
        for (int i = 0; i < hangs.Length; i++)
            if (!hangs[i]) for (int p = bones[i].Parent, n = 0; p >= 0 && n++ < bones.Count; p = bones[p].Parent) hangs[p] = false;
        return hangs;
    }
}

public static class SwapCheck
{
    // ================================================================== joints the build writes

    /// The joints the build writes into the target's skeleton: for a swap, the source character's own joint positions;
    /// for an import that keeps its proportions, the model's own fitted joints (<see cref="FittedModel.Joints"/>); for
    /// other imports, the target's own joints. Bones with no position of their own follow their parent, except spine
    /// and neck bones between two placed joints, which keep their share of that stretch of the body. Then
    /// <see cref="ImportPlan.JointOverrides"/> on top. Empty when nothing differs from the target's skeleton.
    public static Dictionary<string, Vector3> BuildJoints(ImportPlan plan)
    {
        var d = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        var t = plan.Target;
        int n = t.Bones.Count;
        var src = new Vector3?[n];
        if (RigFitter.IsGameModel(plan.Source))
        {
            var s2t = plan.Mapping.SourceToTarget;
            for (int i = 0; i < s2t.Length && i < plan.Source.Bones.Count; i++)
                if (s2t[i] is int j and >= 0 && j < n && src[j] == null) src[j] = plan.Source.Bones[i].BindWorld.Translation;
        }
        else
            foreach (var (name, pos) in plan.Fitted.Joints)
                if (t.Bone(name) is int j and >= 0 && j < n) src[j] = pos;
        if (src.Any(p => p != null))
        {
            bool fitted = !RigFitter.IsGameModel(plan.Source);
            var children = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
            for (int i = 0; i < n; i++) if (t.Bones[i].Parent is int p && p >= 0 && p < n) children[p].Add(i);
            var w = new Matrix4x4[n];
            for (int i = 0; i < n; i++)
            {
                var b = t.Bones[i];
                var pos = src[i] ?? (fitted ? Between(i) : null) ?? (b.Parent >= 0 ? Vector3.Transform(b.Translation, w[b.Parent]) : b.BindWorld.Translation);
                w[i] = b.BindWorld; w[i].Translation = pos;     // rotations stay the target's
                if (Vector3.DistanceSquared(pos, b.BindWorld.Translation) > 1e-10f) d[b.Name] = pos;
            }

            // a spine or neck bone the model has no joint for (Spine_2, a neck the file lacks), between a placed joint
            // below and one above: at the same share of that stretch as on the target, so the chain doesn't kink
            Vector3? Between(int i)
            {
                if (!RigSlots.ByTarget.TryGetValue(t.Bones[i].Name, out var e) || e.Slot.Part is not (Part.Spine or Part.Neck)) return null;
                int a = t.Bones[i].Parent;
                while (a >= 0 && src[a] == null) a = t.Bones[a].Parent;
                if (a < 0) return null;
                // the nearest placed spine / neck / head bone above it
                int c = -1;
                var q = new Queue<int>(children[i]);
                while (q.Count > 0 && c < 0)
                {
                    int k = q.Dequeue();
                    if (!RigSlots.ByTarget.TryGetValue(t.Bones[k].Name, out var ek) || ek.Slot.Part is not (Part.Spine or Part.Neck or Part.Head)) continue;
                    if (src[k] != null) c = k;
                    else foreach (int g in children[k]) q.Enqueue(g);
                }
                if (c < 0) return null;
                Vector3 ta = t.Bones[a].BindWorld.Translation, tb = t.Bones[i].BindWorld.Translation, tc = t.Bones[c].BindWorld.Translation;
                float da = Vector3.Distance(ta, tb), dc = Vector3.Distance(tb, tc);
                float s = da + dc > 1e-6f ? da / (da + dc) : 0.5f;
                return src[a]!.Value + (src[c]!.Value - src[a]!.Value) * s;
            }
        }
        foreach (var (k, v) in plan.JointOverrides) d[k] = v;
        foreach (var (k, v) in plan.HandJoints) d[k] = v;   // the joints dragged by hand win
        return d;
    }


    /// A copy of <paramref name="m"/> whose listed joints sit at the given model-space positions. Every other joint
    /// keeps its model-space position; rotations and scales stay as they are (only bone translations change).
    /// Meshes and materials are shared with <paramref name="m"/>.
    public static PreviewModel WithJoints(PreviewModel m, IReadOnlyDictionary<string, Vector3> joints)
    {
        if (joints.Count == 0) return m;
        var pm = new PreviewModel { Name = m.Name };
        var world = new Matrix4x4[m.Bones.Count];
        for (int i = 0; i < m.Bones.Count; i++)
        {
            var b = m.Bones[i];
            var pos = joints.TryGetValue(b.Name, out var j) ? j : b.BindWorld.Translation;
            Vector3 t = pos;
            if (b.Parent >= 0 && Matrix4x4.Invert(world[b.Parent], out var ip)) t = Vector3.Transform(pos, ip);
            var local = PreviewModel.Local(b.Scale, b.Rotation, t);
            world[i] = b.Parent >= 0 ? local * world[b.Parent] : local;
            pm.Bones.Add(new PreviewBone
            {
                Name = b.Name, Parent = b.Parent, Scale = b.Scale, Rotation = b.Rotation, Translation = t,
                BindWorld = world[i], InverseBind = Matrix4x4.Invert(world[i], out var inv) ? inv : Matrix4x4.Identity, Visible = b.Visible,
            });
            pm.BoneIndex[b.Name] = i;
        }
        pm.Meshes.AddRange(m.Meshes);
        pm.Materials.AddRange(m.Materials);
        return pm;
    }

    // ================================================================== clips

    static readonly string[] ClipWords = ["Wait", "Walk", "Run", "Jump", "Sit", "Attack", "Roll", "Climb", "Damage", "Crouch", "Squat", "Kick", "Land", "Fall", "Dash", "Swim", "Talk", "Turn", "Ladder", "Lift"];
    static readonly Regex NotBody = new(@"^(Face|Eye|Mouth|Voice|Upper|Lip|Blink)|Facial", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// A spread of the target character's own animations (idle, walk, run, jump, sit, attacks, ...), at most
    /// <paramref name="max"/>: per kind of motion the plainest clip (shortest name); cutscenes only when there is nothing else.
    public static List<ClipRef> PickClips(GameCatalog catalog, CatalogEntry target, int max = 16)
    {
        var arcs = catalog.ArchivesFor(target, includeCompatible: false).Where(a => a.Clips.Count > 0).ToList();
        var own = arcs.Where(a => !a.Name.StartsWith("Dm_", StringComparison.Ordinal)).ToList();
        if (own.Count == 0) own = arcs.Take(4).ToList();
        var all = own.SelectMany(a => a.Clips.Where(c => c.Frames > 1 && !NotBody.IsMatch(c.Name)).Select(c => new ClipRef(a, c)))
                     .OrderBy(r => r.Clip.Name.Length).ThenBy(r => r.Clip.Name, StringComparer.Ordinal).ToList();
        var picked = new List<ClipRef>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (int round = 0; round < 2 && picked.Count < max; round++)
            foreach (var w in ClipWords)
            {
                if (picked.Count >= max) break;
                var hit = all.FirstOrDefault(r => !used.Contains(r.Clip.Name) && r.Clip.Name.Contains(w, StringComparison.OrdinalIgnoreCase));
                if (hit != null) { picked.Add(hit); used.Add(hit.Clip.Name); }
            }
        foreach (var r in all.Where(r => !used.Contains(r.Clip.Name)).OrderByDescending(r => r.Clip.Frames))
        {
            if (picked.Count >= max) break;
            picked.Add(r); used.Add(r.Clip.Name);
        }
        return picked;
    }

    /// Turns picked clips into playable ones, dropping clips that don't fit the target character itself (the app hides those).
    /// <param name="baked">the build ships its clips baked (ImportPlan.ClipsBaked), so they play as it writes them.</param>
    /// <param name="skeletonOf">the skeleton a set was made for (null: the target's model)</param>
    public static List<ICheckClip> Bind(IEnumerable<ClipRef> clips, Func<AnimArchive, AnimationArchive?> load, PreviewModel target, bool baked = false, Func<AnimArchive, PreviewModel?>? skeletonOf = null)
    {
        var list = new List<ICheckClip>();
        foreach (var r in clips)
        {
            AnimationArchive? arc;
            try { arc = load(r.Archive); } catch { continue; }
            var c = arc?.FindSkeletal(r.Clip.Name);
            if (c == null) continue;
            var b = GamePlayback.Bind(c, target, BuildPlayback.Own);
            if (b.MatchScore < 0.5 || ClipHealth.Distortion(c, b, target) > ClipHealth.Threshold) continue;
            list.Add(new GameCheckClip(c, r.Archive.Name, baked ? target : null, baked ? skeletonOf?.Invoke(r.Archive) : null));
        }
        return list;
    }

    /// Reads animation archives from the game dump (a few kept in memory).
    public static Func<AnimArchive, AnimationArchive?> ArchiveLoader(Studio studio)
    {
        var cache = new Dictionary<string, AnimationArchive?>(StringComparer.Ordinal);
        return a =>
        {
            lock (cache)
            {
                if (cache.TryGetValue(a.Path, out var hit)) return hit;
                var raw = studio.Vanilla?.Read(a.Path);
                var arc = raw == null ? null : AnimationArchive.Load(studio.Game.Decompress(raw, a.Path), a.Name);
                if (cache.Count >= 4) cache.Clear();
                return cache[a.Path] = arc;
            }
        };
    }

    /// Frames sampled from a clip: evenly spread, first and last included.
    public static float[] SampleFrames(ICheckClip clip, int count)
    {
        int frames = Math.Max(1, clip.FrameCount);
        int n = Math.Clamp(count, 1, frames);
        if (n == 1) return [0];
        var f = new float[n];
        for (int i = 0; i < n; i++) f[i] = MathF.Round(i * (frames - 1) / (float)(n - 1));
        return f.Distinct().ToArray();
    }

    // ================================================================== the check

    sealed record Sample(int Clip, float Frame, Matrix4x4[] World, Matrix4x4[] Skin, Matrix4x4[]? TargetWorld);

    /// Plays <paramref name="clips"/> on the subject and reports stretch, clipping and loose parts.
    public static CheckResult Run(CheckSubject s, IReadOnlyList<ICheckClip> clips, CheckOptions? opt = null,
                                  IProgress<(double Fraction, string Step)>? progress = null, CancellationToken ct = default)
    {
        opt ??= new CheckOptions();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = new CheckResult();
        var m = s.Model;
        float scale = Scale(m);

        progress?.Report((0.02, "looking at the model"));
        var stretch = StretchBones(m, s.Target);
        var groups = ClipGroups(s);
        var islands = Islands(s, ct);
        foreach (var f in FarSkinned(s, opt)) res.Findings.Add(f);

        // sample the poses (sequential: clips compile their curves on first use)
        var samples = new List<Sample>();
        var bindPose = Pose.Bind(m);
        for (int c = 0; c < clips.Count && c < opt.MaxClips; c++)
        {
            ct.ThrowIfCancellationRequested();
            var clip = clips[c];
            res.Clips.Add(clip.Name);
            progress?.Report((0.05 + 0.35 * c / Math.Max(1, Math.Min(clips.Count, opt.MaxClips)), $"playing {clip.Name}"));
            foreach (float f in SampleFrames(clip, opt.FramesPerClip))
            {
                var pose = Pose.Bind(m);
                clip.Sample(m, f, pose);
                var w = m.World(pose);
                var sk = new Matrix4x4[w.Length];
                for (int i = 0; i < w.Length; i++) sk[i] = m.Bones[i].InverseBind * w[i];
                Matrix4x4[]? tw = null;
                if (stretch.Count > 0)
                {
                    var tPose = Pose.Bind(s.Target);
                    clip.Sample(s.Target, f, tPose);
                    tw = s.Target.World(tPose);
                }
                samples.Add(new Sample(c, f, w, sk, tw));
            }
        }
        res.Frames = samples.Count;

        // measure every sample (parallel: geometry only)
        progress?.Report((0.4, $"measuring {samples.Count} frames"));
        var bindWorld = m.World(bindPose);
        var bindSkin = m.Bones.Select(b => Matrix4x4.Identity).ToArray();
        var baseline = groups.Select(g => Exposed(s, g, bindWorld, bindSkin, null)).ToArray();
        var stretchAt = new float[samples.Count][];
        var stretchGame = new float[samples.Count][];
        var exposed = new float[samples.Count][];
        var sep = new float[samples.Count][];
        int done = 0;
        Parallel.For(0, samples.Count, new ParallelOptions { CancellationToken = ct }, k =>
        {
            var smp = samples[k];
            var st = new float[stretch.Count]; var sg = new float[stretch.Count];
            for (int b = 0; b < stretch.Count; b++)
            {
                var (i, p, len, ti, tp, tlen) = stretch[b];
                st[b] = Rel(smp.World, i, p, len, scale);
                sg[b] = smp.TargetWorld != null && ti >= 0 ? Rel(smp.TargetWorld, ti, tp, tlen, scale) : 0;
            }
            stretchAt[k] = st; stretchGame[k] = sg;
            exposed[k] = groups.Select(g => Exposed(s, g, smp.World, smp.Skin, null)).ToArray();
            var sp = new float[islands.Count];
            for (int q = 0; q < islands.Count; q++) sp[q] = Gap(s, islands[q], smp.Skin) - islands[q].RestGap;
            sep[k] = sp;
            int d = Interlocked.Increment(ref done);
            if (d % 16 == 0) progress?.Report((0.4 + 0.55 * d / samples.Count, $"measuring frame {d}/{samples.Count}"));
        });

        // ---- stretch: per joint, the worst sample beyond the limit (and beyond the game's own model)
        var worst = new Dictionary<string, (float Rel, int Sample, List<int> Bones)>(StringComparer.Ordinal);
        for (int b = 0; b < stretch.Count; b++)
        {
            float best = 0; int at = -1;
            for (int k = 0; k < samples.Count; k++)
            {
                float r = stretchAt[k][b];
                if (r > opt.StretchLimit && r - stretchGame[k][b] > opt.StretchOverGame && r > best) { best = r; at = k; }
            }
            if (at < 0) continue;
            string label = JointName(m.Bones[stretch[b].Bone].Name);
            if (worst.TryGetValue(label, out var w0)) { w0.Bones.Add(b); if (best > w0.Rel) worst[label] = (best, at, w0.Bones); }
            else worst[label] = (best, at, [b]);
        }
        foreach (var (label, (rel, at, bs)) in worst.OrderByDescending(x => x.Value.Rel))
        {
            var smp = samples[at]; var clip = clips[smp.Clip];
            var bones = bs.Select(b => m.Bones[stretch[b].Bone].Name).ToList();
            var f = new CheckFinding
            {
                Kind = CheckKind.Stretch, Key = "stretch:" + label, Clip = clip.Name, Archive = clip.Archive, Frame = smp.Frame, Amount = rel, Bones = bones,
                Text = $"Stretch: {label} up to {rel:P0} in {clip.Name}",
            };
            var set = new HashSet<int>(bs.SelectMany(b => new[] { stretch[b].Bone, stretch[b].Parent }));
            AddVertices(f, m, (mi, v, bone, w) => w >= 0.3f && set.Contains(bone));
            res.Findings.Add(f);
        }

        // ---- clipping: per limb group, the worst share poking out beyond what the bind pose shows
        for (int g = 0; g < groups.Count; g++)
        {
            float best = 0; int at = -1;
            for (int k = 0; k < samples.Count; k++)
            {
                float x = exposed[k][g] - baseline[g];
                if (x > opt.ClippingLimit && x > best) { best = x; at = k; }
            }
            if (at < 0) continue;
            var grp = groups[g]; var smp = samples[at]; var clip = clips[smp.Clip];
            var list = new List<(int, int)>();
            Exposed(s, grp, smp.World, smp.Skin, list);
            var f = new CheckFinding
            {
                Kind = CheckKind.Clipping, Key = "clip:" + grp.Limb, Clip = clip.Name, Archive = clip.Archive, Frame = smp.Frame, Amount = best,
                Text = $"Clipping: {grp.Limb} through the {grp.ClothWord} in {clip.Name} ({best:P0} of the {grp.LimbSingular})",
            };
            foreach (var mg in list.GroupBy(x => x.Item1)) f.Affected.Add((mg.Key, mg.Select(x => x.Item2).ToArray()));
            res.Findings.Add(f);
        }

        // ---- loose parts: islands that come away from what they touch at rest (worst per part name)
        var loose = new Dictionary<string, CheckFinding>(StringComparer.Ordinal);
        for (int q = 0; q < islands.Count; q++)
        {
            float best = 0; int at = -1;
            for (int k = 0; k < samples.Count; k++) if (sep[k][q] > opt.LooseDistance && sep[k][q] > best) { best = sep[k][q]; at = k; }
            if (at < 0) continue;
            var isl = islands[q]; var smp = samples[at]; var clip = clips[smp.Clip];
            if (loose.TryGetValue(isl.Name, out var had) && had.Amount >= best) continue;
            var f = new CheckFinding
            {
                Kind = CheckKind.LoosePart, Key = "loose:" + isl.Name, Clip = clip.Name, Archive = clip.Archive, Frame = smp.Frame, Amount = best,
                Text = $"Loose part: {isl.Name} moves {best * 100:0} cm away from {isl.Partner} in {clip.Name}",
            };
            foreach (var mg in isl.Members.GroupBy(x => x.Mesh)) f.Affected.Add((mg.Key, mg.Select(x => x.Vertex).ToArray()));
            loose[isl.Name] = f;
        }
        res.Findings.AddRange(loose.Values.OrderByDescending(f => f.Amount));
        // stretch first, then clipping, then loose parts; worst first
        var ordered = res.Findings.OrderBy(f => f.Kind).ThenByDescending(f => f.Amount).ToList();
        res.Findings.Clear(); res.Findings.AddRange(ordered);
        res.Elapsed = sw.Elapsed;
        progress?.Report((1, res.Summary));
        return res;
    }

    // ================================================================== correction

    /// New joint positions (model space, by bone name) for the over-stretched joints of <paramref name="findings"/>:
    /// each moves from where it is toward the target character's own joint, in steps of 10% of the way, until no
    /// sampled frame stretches it past the limit (all the way to the target's joint if nothing less does).
    /// Merge the result into <see cref="ImportPlan.JointOverrides"/>.
    public static Dictionary<string, Vector3> Correct(CheckSubject s, IReadOnlyList<ICheckClip> clips, IEnumerable<CheckFinding> findings, CheckOptions? opt = null)
    {
        opt ??= new CheckOptions();
        var m0 = s.Model;
        float scale = Scale(m0);
        var bones = findings.Where(f => f.CanCorrect).SelectMany(f => f.Bones).Distinct().Select(m0.Bone).Where(i => i >= 0).OrderBy(i => i).ToList();
        var result = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        if (bones.Count == 0) return result;

        // the target's own frames (fixed) for the baseline
        var frames = new List<(ICheckClip Clip, float Frame, Matrix4x4[] Target)>();
        foreach (var c in clips.Take(opt.MaxClips))
            foreach (float f in SampleFrames(c, opt.FramesPerClip))
            {
                var tp = Pose.Bind(s.Target); c.Sample(s.Target, f, tp);
                frames.Add((c, f, s.Target.World(tp)));
            }

        foreach (int i in bones)
        {
            string name = m0.Bones[i].Name;
            int p = m0.Bones[i].Parent, ti = s.Target.Bone(name);
            if (p < 0 || ti < 0) continue;
            int tpi = s.Target.Bones[ti].Parent;
            float tlen = tpi >= 0 ? Vector3.Distance(s.Target.Bones[ti].BindWorld.Translation, s.Target.Bones[tpi].BindWorld.Translation) : 0;
            var from = m0.Bones[i].BindWorld.Translation;
            var to = s.Target.Bones[ti].BindWorld.Translation;
            var chosen = to;
            for (int step = 1; step <= 10; step++)
            {
                var pos = Vector3.Lerp(from, to, step / 10f);
                var trial = new Dictionary<string, Vector3>(result, StringComparer.Ordinal) { [name] = pos };
                var m = WithJoints(m0, trial);
                float len = Vector3.Distance(m.Bones[i].BindWorld.Translation, m.Bones[p].BindWorld.Translation);
                bool ok = true;
                var pose = Pose.Bind(m);
                foreach (var (clip, f, tw) in frames)
                {
                    clip.Sample(m, f, pose);
                    var w = m.World(pose);
                    float r = Rel(w, i, p, len, scale);
                    float g = tpi >= 0 ? Rel(tw, ti, tpi, tlen, scale) : 0;
                    if (r > opt.StretchLimit && r - g > opt.StretchOverGame) { ok = false; break; }
                }
                if (ok) { chosen = pos; break; }
            }
            result[name] = chosen;
        }
        return result;
    }

    /// The largest stretch (fraction) of any of the given joints over the clips' sampled frames; for tests and reports.
    public static float WorstStretch(PreviewModel m, IReadOnlyList<ICheckClip> clips, IEnumerable<string> bones, int framesPerClip = 8)
    {
        float scale = Scale(m), worst = 0;
        var ids = bones.Select(m.Bone).Where(i => i >= 0 && m.Bones[i].Parent >= 0).ToList();
        var pose = Pose.Bind(m);
        foreach (var c in clips)
            foreach (float f in SampleFrames(c, framesPerClip))
            {
                c.Sample(m, f, pose);
                var w = m.World(pose);
                foreach (int i in ids)
                {
                    int p = m.Bones[i].Parent;
                    float len = Vector3.Distance(m.Bones[i].BindWorld.Translation, m.Bones[p].BindWorld.Translation);
                    worst = Math.Max(worst, Rel(w, i, p, len, scale));
                }
            }
        return worst;
    }

    // ================================================================== stretch helpers

    /// Size of the character relative to an adult (pelvis height / 0.9 m), at least 0.3.
    static float Scale(PreviewModel m)
    {
        int root = new[] { "Skl_Root", "Waist", "Root" }.Select(m.Bone).FirstOrDefault(b => b >= 0, -1);
        return root < 0 ? 1 : Math.Max(0.3f, m.Bones[root].BindWorld.Translation.Y / 0.9f);
    }

    /// Relative change of bone i's distance to p (a joint sitting on its parent counts against 2 cm).
    static float Rel(Matrix4x4[] w, int i, int p, float len, float scale)
    {
        float now = Vector3.Distance(w[i].Translation, w[p].Translation);
        return MathF.Abs(now - len) / Math.Max(len, 0.02f * scale);
    }

    /// Main body joints (not root, physics, weapons or face), with bind length, and the target's same bones.
    static List<(int Bone, int Parent, float Len, int TBone, int TParent, float TLen)> StretchBones(PreviewModel m, PreviewModel target)
    {
        var l = new List<(int, int, float, int, int, float)>();
        for (int i = 0; i < m.Bones.Count; i++)
        {
            var b = m.Bones[i];
            if (b.Parent < 0 || !ClipBinding.IsMainBody(b.Name) || ClipHealth.IsFree(b.Name) || ClipHealth.IsFace(b.Name) || ClipHealth.IsFree(m.Bones[b.Parent].Name)) continue;
            float len = Vector3.Distance(b.BindWorld.Translation, m.Bones[b.Parent].BindWorld.Translation);
            int ti = target.Bone(b.Name), tp = ti >= 0 ? target.Bones[ti].Parent : -1;
            float tlen = tp >= 0 ? Vector3.Distance(target.Bones[ti].BindWorld.Translation, target.Bones[tp].BindWorld.Translation) : 0;
            l.Add((i, b.Parent, len, tp >= 0 ? ti : -1, tp, tlen));
        }
        return l;
    }

    /// Plain words for a joint: "left knee", "spine", "right fingers".
    public static string JointName(string bone)
    {
        string side = bone.EndsWith("_L", StringComparison.Ordinal) ? "left " : bone.EndsWith("_R", StringComparison.Ordinal) ? "right " : "";
        string b = side.Length > 0 ? bone[..^2] : bone;
        string n = b switch
        {
            "Leg_1" => "hip", "Leg_2" => "knee", "Ankle" => "ankle", "Toe" => "toes",
            "Arm_1" => "shoulder", "Arm_2" => "elbow", "Wrist" => "wrist", "Clavicle" => "collarbone",
            "Neck" => "neck", "Head" or "Head_2" => "head", "Waist" => "waist", "Skl_Root" or "Root" => "hips",
            _ when b.StartsWith("Spine", StringComparison.Ordinal) => "spine",
            _ when b.StartsWith("Finger", StringComparison.Ordinal) || b.StartsWith("Wrist_Finger", StringComparison.Ordinal) => "fingers",
            _ => bone,
        };
        return n == bone ? bone : side + n;
    }

    static void AddVertices(CheckFinding f, PreviewModel m, Func<int, int, int, float, bool> pick)
    {
        for (int mi = 0; mi < m.Meshes.Count; mi++)
        {
            var me = m.Meshes[mi]; int k = me.Influences;
            var hit = new List<int>();
            for (int v = 0; v < me.Positions.Length; v++)
                for (int j = 0; j < k; j++)
                {
                    int x = v * k + j;
                    if (x < me.Weights.Length && pick(mi, v, me.Bones[x], me.Weights[x])) { hit.Add(v); break; }
                }
            if (hit.Count > 0) f.Affected.Add((mi, hit.ToArray()));
        }
    }

    static int Dominant(PreviewMesh me, int v)
    {
        int k = me.Influences, best = -1; float bw = 0;
        for (int j = 0; j < k; j++) { int x = v * k + j; if (x < me.Weights.Length && me.Weights[x] > bw) { bw = me.Weights[x]; best = me.Bones[x]; } }
        return best;
    }

    static Vector3 Skin(Matrix4x4[] sk, PreviewMesh me, int v)
    {
        var acc = Vector3.Zero; int k = me.Influences; float ws = 0;
        for (int j = 0; j < k; j++)
        {
            int x = v * k + j;
            float w = x < me.Weights.Length ? me.Weights[x] : 0;
            if (w <= 0) continue;
            int b = me.Bones[x];
            if (b < 0 || b >= sk.Length) continue;
            acc += Vector3.Transform(me.Positions[v], sk[b]) * w; ws += w;
        }
        return ws > 0 ? acc / ws : me.Positions[v];
    }

    // ================================================================== clipping helpers

    enum Region { None, Hips, ArmL, ArmR }

    sealed class ClipGroup
    {
        public required string Limb, LimbSingular, ClothWord;
        public int RefBone;
        public Vector3 Down, Ax1, Ax2;    // in the reference bone's space
        public float BinHeight, Margin;
        public List<(int Mesh, int Vertex)> Cloth = [], Limbs = [];
    }

    static Region DirectRegion(string n)
    {
        if (n is "Skl_Root" or "Waist" || n.StartsWith("Leg_", StringComparison.Ordinal) || n.StartsWith("Ankle_", StringComparison.Ordinal) || n.StartsWith("Toe_", StringComparison.Ordinal)) return Region.Hips;
        if (n.StartsWith("Spine", StringComparison.Ordinal) || n is "Neck" or "Head" or "Head_2" or "Face_Root" || n.StartsWith("Clavicle", StringComparison.Ordinal)) return Region.None;
        bool arm = n.StartsWith("Arm_", StringComparison.Ordinal) || n.StartsWith("Wrist", StringComparison.Ordinal) || n.StartsWith("Finger", StringComparison.Ordinal);
        if (arm && n.EndsWith("_L", StringComparison.Ordinal)) return Region.ArmL;
        if (arm && n.EndsWith("_R", StringComparison.Ordinal)) return Region.ArmR;
        return (Region)(-1);   // inherit from the parent
    }

    static bool LimbBone(string n, Region r) => r == Region.Hips
        ? n.StartsWith("Leg_", StringComparison.Ordinal) || n.StartsWith("Ankle_", StringComparison.Ordinal) || n.StartsWith("Toe_", StringComparison.Ordinal)
        // the upper arm only: a bent forearm folds back into the sleeve's height range and would read as poking out
        : n.StartsWith("Arm_1", StringComparison.Ordinal) && n.EndsWith(r == Region.ArmL ? "_L" : "_R", StringComparison.Ordinal);

    /// Legs inside skirts/dresses (pelvis axis) and arms inside sleeves (upper-arm axis): cloth and limb vertices of each.
    static List<ClipGroup> ClipGroups(CheckSubject s)
    {
        var m = s.Model;
        float scale = Scale(m);
        var region = new Region[m.Bones.Count];
        for (int i = 0; i < m.Bones.Count; i++)
        {
            var r = DirectRegion(m.Bones[i].Name);
            region[i] = (int)r >= 0 ? r : m.Bones[i].Parent >= 0 ? region[m.Bones[i].Parent] : Region.None;
        }
        var groups = new List<ClipGroup>();
        foreach (var r in new[] { Region.Hips, Region.ArmL, Region.ArmR })
        {
            int refBone; Vector3 axisWorld;
            if (r == Region.Hips)
            {
                refBone = new[] { "Skl_Root", "Waist" }.Select(m.Bone).FirstOrDefault(b => b >= 0, -1);
                axisWorld = -Vector3.UnitY;
            }
            else
            {
                string sd = r == Region.ArmL ? "L" : "R";
                refBone = m.Bone("Arm_1_" + sd); int el = m.Bone("Arm_2_" + sd);
                if (refBone < 0 || el < 0) continue;
                axisWorld = m.Bones[el].BindWorld.Translation - m.Bones[refBone].BindWorld.Translation;
            }
            if (refBone < 0 || axisWorld.LengthSquared() < 1e-10f) continue;
            Matrix4x4.Invert(m.Bones[refBone].BindWorld, out var inv);
            var down = Vector3.Normalize(Vector3.TransformNormal(Vector3.Normalize(axisWorld), inv));
            var ax1 = Vector3.Normalize(Vector3.Cross(down, MathF.Abs(down.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ));
            var g = new ClipGroup
            {
                Limb = r == Region.Hips ? "legs" : r == Region.ArmL ? "left arm" : "right arm",
                LimbSingular = r == Region.Hips ? "leg" : "arm", ClothWord = "clothes",
                RefBone = refBone, Down = down, Ax1 = ax1, Ax2 = Vector3.Cross(down, ax1),
                BinHeight = (r == Region.Hips ? 0.03f : 0.02f) * scale, Margin = 0.012f * scale,
            };
            var words = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int mi = 0; mi < m.Meshes.Count; mi++)
            {
                var me = m.Meshes[mi]; int k = me.Influences;
                var cloth = s.Cloth[mi];
                bool anyCloth = false;
                for (int v = 0; v < me.Positions.Length; v++)
                {
                    if (cloth[v])
                    {
                        int d = Dominant(me, v);
                        if (d >= 0 && d < region.Length && region[d] == r) { g.Cloth.Add((mi, v)); anyCloth = true; }
                        continue;
                    }
                    float wl = 0;
                    for (int j = 0; j < k; j++) { int x = v * k + j; if (x < me.Weights.Length && me.Weights[x] > 0 && me.Bones[x] >= 0 && me.Bones[x] < m.Bones.Count && LimbBone(m.Bones[me.Bones[x]].Name, r)) wl += me.Weights[x]; }
                    if (wl >= 0.6f) g.Limbs.Add((mi, v));
                }
                if (anyCloth) words[s.ClothWord[mi]] = words.GetValueOrDefault(s.ClothWord[mi]) + 1;
            }
            if (g.Cloth.Count < 20 || g.Limbs.Count < 20) continue;
            g.ClothWord = words.OrderByDescending(x => x.Value).First().Key;
            if (g.ClothWord == "clothes" && r != Region.Hips) g.ClothWord = "sleeve";
            // keep it fast on high-poly files: an even subset is plenty for bins of a few cm
            g.Cloth = Thin(g.Cloth, 20000); g.Limbs = Thin(g.Limbs, 8000);
            groups.Add(g);
        }
        return groups;
    }

    static List<T> Thin<T>(List<T> l, int max)
    {
        if (l.Count <= max) return l;
        var r = new List<T>(max);
        double step = l.Count / (double)max;
        for (int i = 0; i < max; i++) r.Add(l[(int)(i * step)]);
        return r;
    }

    /// Share of the group's covered limb vertices outside the cloth around them (0 when too little is covered).
    static float Exposed(CheckSubject s, ClipGroup g, Matrix4x4[] world, Matrix4x4[] skin, List<(int, int)>? exposedOut)
    {
        const int A = 36;
        var m = s.Model;
        Matrix4x4.Invert(world[g.RefBone], out var inv);
        var bins = new Dictionary<(int, int), float>();
        (int h, int a, float r) Polar(Vector3 p)
        {
            var l = Vector3.Transform(p, inv);
            float h = Vector3.Dot(l, g.Down); var rr = l - g.Down * h;
            float ang = MathF.Atan2(Vector3.Dot(rr, g.Ax2), Vector3.Dot(rr, g.Ax1));
            int a = ((int)MathF.Floor((ang + MathF.PI) / (2 * MathF.PI) * A) % A + A) % A;
            return ((int)MathF.Floor(h / g.BinHeight), a, rr.Length());
        }
        foreach (var (mi, v) in g.Cloth)
        {
            var (h, a, r) = Polar(Skin(skin, m.Meshes[mi], v));
            bins[(h, a)] = bins.TryGetValue((h, a), out var o) ? Math.Max(o, r) : r;
        }
        int cov = 0, exp = 0;
        foreach (var (mi, v) in g.Limbs)
        {
            var (h, a, r) = Polar(Skin(skin, m.Meshes[mi], v));
            float best = -1;
            for (int dh = -1; dh <= 1; dh++) for (int da = -1; da <= 1; da++) if (bins.TryGetValue((h + dh, (a + da + A) % A), out var dr)) best = Math.Max(best, dr);
            if (best < 0) continue;            // below the hem / no cloth here: meant to show
            cov++;
            if (r > best + g.Margin) { exp++; exposedOut?.Add((mi, v)); }
        }
        return cov < 20 ? 0 : (float)exp / cov;
    }

    // ================================================================== loose-part helpers

    sealed class Island
    {
        public required string Name, Partner;
        public List<(int Mesh, int Vertex)> Members = [];
        public List<((int Mesh, int Vertex) A, (int Mesh, int Vertex) B)> Pairs = [];
        public float RestGap;
    }

    /// Mesh islands (welded across parts by position), except the biggest (the body), each with the vertex pairs where
    /// it touches something else at rest.
    static List<Island> Islands(CheckSubject s, CancellationToken ct)
    {
        var m = s.Model;
        // weld by position (1 mm) so UV seams and part boundaries don't split islands
        var ids = new Dictionary<(int, int, int), int>();
        var vid = new int[m.Meshes.Count][];
        var pos = new List<Vector3>(); var first = new List<(int, int)>();
        for (int mi = 0; mi < m.Meshes.Count; mi++)
        {
            var me = m.Meshes[mi];
            vid[mi] = new int[me.Positions.Length];
            for (int v = 0; v < me.Positions.Length; v++)
            {
                var p = me.Positions[v];
                var key = ((int)MathF.Round(p.X * 1000), (int)MathF.Round(p.Y * 1000), (int)MathF.Round(p.Z * 1000));
                if (!ids.TryGetValue(key, out int id)) { id = pos.Count; ids[key] = id; pos.Add(p); first.Add((mi, v)); }
                vid[mi][v] = id;
            }
        }
        int n = pos.Count;
        var parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        for (int mi = 0; mi < m.Meshes.Count; mi++)
        {
            var me = m.Meshes[mi]; var idx = me.Indices;
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                if (idx[t] >= vid[mi].Length || idx[t + 1] >= vid[mi].Length || idx[t + 2] >= vid[mi].Length) continue;
                int a = Find(vid[mi][idx[t]]), b = Find(vid[mi][idx[t + 1]]), c = Find(vid[mi][idx[t + 2]]);
                if (a != b) parent[a] = b;
                b = Find(b);
                if (c != b) parent[c] = b;
            }
        }
        var root = new int[n];
        for (int i = 0; i < n; i++) root[i] = Find(i);
        var sizes = new Dictionary<int, int>();
        foreach (int r in root) sizes[r] = sizes.GetValueOrDefault(r) + 1;
        if (sizes.Count < 2) return [];
        int body = sizes.MaxBy(x => x.Value).Key;

        // spatial grid of welded positions (2 cm cells) for the nearest vertex of another island
        const float cell = 0.02f;
        var grid = new Dictionary<(int, int, int), List<int>>();
        (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));
        for (int i = 0; i < n; i++) { var c = Cell(pos[i]); if (!grid.TryGetValue(c, out var l)) grid[c] = l = []; l.Add(i); }

        var members = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++) if (root[i] != body) { if (!members.TryGetValue(root[i], out var l)) members[root[i]] = l = []; l.Add(i); }
        var list = new List<Island>();
        foreach (var (r, mem) in members.Where(x => x.Value.Count >= 4).OrderByDescending(x => x.Value.Count).Take(400))
        {
            ct.ThrowIfCancellationRequested();
            var found = new List<(int A, int B, float D)>();
            (int B, float D) Nearest(int a, int reach)
            {
                var pa = pos[a]; var (cx, cy, cz) = Cell(pa);
                int bestB = -1; float bestD = float.MaxValue;
                for (int dx = -reach; dx <= reach; dx++) for (int dy = -reach; dy <= reach; dy++) for (int dz = -reach; dz <= reach; dz++)
                    if (grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var l))
                        foreach (int b in l)
                        {
                            if (root[b] == r) continue;
                            float d = Vector3.DistanceSquared(pa, pos[b]);
                            if (d < bestD) { bestD = d; bestB = b; }
                        }
                return (bestB, MathF.Sqrt(bestD));
            }
            // touching (within 2 cm) first; a part hovering a little off the body (up to 6 cm) from fewer samples
            int stride = Math.Max(1, mem.Count / 100);
            for (int q = 0; q < mem.Count; q += stride) { var (b, d) = Nearest(mem[q], 1); if (b >= 0) found.Add((mem[q], b, d)); }
            if (found.Count == 0)
            {
                stride = Math.Max(1, mem.Count / 24);
                for (int q = 0; q < mem.Count; q += stride) { var (b, d) = Nearest(mem[q], 3); if (b >= 0) found.Add((mem[q], b, d)); }
            }
            if (found.Count == 0) continue;        // floats on its own (nothing within 6 cm): not attached to anything
            float dmin = found.Min(x => x.D);
            var pairs = found.Where(x => x.D <= dmin + 0.01f).OrderBy(x => x.D).Take(24).ToList();
            var meshVotes = mem.Select(i => first[i].Item1).GroupBy(x => x).MaxBy(g => g.Count())!.Key;
            var partnerBones = pairs.Select(p => Dominant(m.Meshes[first[p.B].Item1], first[p.B].Item2)).Where(b => b >= 0).GroupBy(b => b).MaxBy(g => g.Count());
            var isl = new Island
            {
                Name = m.Meshes[meshVotes].Name.Split("__")[0],
                Partner = partnerBones == null ? "the body" : "the " + JointName(m.Bones[partnerBones.Key].Name),
                RestGap = dmin,
            };
            foreach (var p in pairs) isl.Pairs.Add((first[p.A], first[p.B]));
            // every vertex (not just the welded representative) for the highlight
            var inIsland = new HashSet<int>(mem);
            for (int mi = 0; mi < m.Meshes.Count; mi++)
                for (int v = 0; v < vid[mi].Length; v++) if (inIsland.Contains(vid[mi][v])) isl.Members.Add((mi, v));
            list.Add(isl);
        }
        return list;
    }

    static float Gap(CheckSubject s, Island isl, Matrix4x4[] skin)
    {
        float best = float.MaxValue;
        foreach (var (a, b) in isl.Pairs)
        {
            var pa = Skin(skin, s.Model.Meshes[a.Mesh], a.Vertex);
            var pb = Skin(skin, s.Model.Meshes[b.Mesh], b.Vertex);
            best = Math.Min(best, Vector3.Distance(pa, pb));
        }
        return best == float.MaxValue ? 0 : best;
    }

    /// Body vertices (not clothes or hair, which hang off their bones by design) skinned to bones far from where they sit.
    static IEnumerable<CheckFinding> FarSkinned(CheckSubject s, CheckOptions opt)
    {
        var m = s.Model;
        var joint = m.Bones.Select(b => b.BindWorld.Translation).ToArray();
        var kids = Enumerable.Range(0, m.Bones.Count).Select(_ => new List<int>()).ToArray();
        for (int i = 0; i < m.Bones.Count; i++) if (m.Bones[i].Parent >= 0) kids[m.Bones[i].Parent].Add(i);
        float DistTo(int b, Vector3 p) => SegmentDistance(joint, kids, b, p);
        // the head is rigid: hair, lids and lashes riding on the head bone stay put however far they reach
        var onHead = new bool[m.Bones.Count];
        for (int i = 0; i < m.Bones.Count; i++) onHead[i] = m.Bones[i].Name is "Head" or "Head_2" || m.Bones[i].Parent >= 0 && onHead[m.Bones[i].Parent];
        if (s.Whole) yield break;
        for (int mi = 0; mi < m.Meshes.Count; mi++)
        {
            var me = m.Meshes[mi]; int k = me.Influences;
            var far = new Dictionary<int, (List<int> Verts, float Max)>();
            for (int v = 0; v < me.Positions.Length; v++)
            {
                if (s.Cloth[mi][v]) continue;
                float d = float.MaxValue; int bone = -1, dom = Dominant(me, v);
                for (int j = 0; j < k; j++)
                {
                    int x = v * k + j;
                    if (x >= me.Weights.Length || me.Weights[x] < 0.25f || me.Bones[x] < 0 || me.Bones[x] >= joint.Length) continue;
                    float dd = DistTo(me.Bones[x], me.Positions[v]);
                    if (dd < d) { d = dd; bone = me.Bones[x]; }
                }
                // far from its bones, and further than the source had it (weights moved to a distant bone in the fit)
                if (bone < 0 || d <= opt.FarDistance || d <= s.Reach[mi][v] + 0.05f || dom >= 0 && onHead[dom]) continue;
                if (!far.TryGetValue(dom, out var e)) far[dom] = e = ([], 0);
                e.Verts.Add(v); far[dom] = (e.Verts, Math.Max(e.Max, d));
            }
            foreach (var (bone, (verts, max)) in far)
            {
                if (verts.Count < Math.Max(8, me.Positions.Length / 200)) continue;
                string part = me.Name.Split("__")[0];
                var f = new CheckFinding
                {
                    Kind = CheckKind.LoosePart, Key = $"far:{part}:{m.Bones[bone].Name}", Amount = max,
                    Text = $"Loose part: {part} has {verts.Count:N0} vertices skinned to the {JointName(m.Bones[bone].Name)} up to {max * 100:0} cm away from it",
                };
                f.Affected.Add((mi, verts.ToArray()));
                yield return f;
            }
        }
    }

    /// Distance from <paramref name="p"/> to bone <paramref name="b"/>: to its joint, or to the segments to its children.
    internal static float SegmentDistance(Vector3[] joint, List<int>[] kids, int b, Vector3 p)
    {
        float best = Vector3.Distance(p, joint[b]);
        foreach (int c in kids[b])
        {
            var ab = joint[c] - joint[b];
            float L = ab.LengthSquared();
            float t = L > 1e-12f ? Math.Clamp(Vector3.Dot(p - joint[b], ab) / L, 0, 1) : 0;
            best = Math.Min(best, Vector3.Distance(p, joint[b] + ab * t));
        }
        return best;
    }

    // ================================================================== one call for the CLI

    /// Loads the catalog and the target's animations and runs the check on a prepared plan; prints the findings.
    public static CheckResult Report(Studio studio, ImportPlan plan, TextWriter output, CheckOptions? opt = null)
    {
        opt ??= new CheckOptions();
        var cfg = studio.Config;
        var dump = Workspace.GameFiles.Of(cfg) ?? throw new InvalidOperationException("Set the game dump first.");
        string? zsDic = Containers.ZsDictionaries.DataPack(cfg.DataRoot);
        var cat = GameCatalog.LoadOrBuild(CatalogSource.For(dump, zsDic));
        var entry = cat.Entries.FirstOrDefault(e => e.ModelPaths.Contains(plan.RomfsPath, StringComparer.OrdinalIgnoreCase)) ?? cat.Get(plan.TargetName)
                    ?? throw new InvalidOperationException($"{plan.TargetName} isn't in the catalog.");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var clips = Bind(PickClips(cat, entry, opt.MaxClips), ArchiveLoader(studio), plan.Target, plan.ClipsBaked, a => ImportSession.GameStages.SkeletonOf(studio, a.Name, plan.RomfsPath));
        double load = sw.Elapsed.TotalSeconds;
        var preview = Build.BuiltModel.Make(studio, plan).Preview();   // exactly what the build writes
        var res = Run(CheckSubject.For(plan, preview), clips, opt);
        output.WriteLine($"checks ({entry.DisplayName}'s animations; loading {load:0.0} s, checking {res.Elapsed.TotalSeconds:0.0} s): {res.Summary}");
        output.WriteLine($"  clips: {string.Join(", ", res.Clips)}");
        foreach (var f in res.Findings) output.WriteLine($"  {f.Text}{(f.Clip != null ? $"  [frame {f.Frame:0}]" : "")}");
        return res;
    }
}
