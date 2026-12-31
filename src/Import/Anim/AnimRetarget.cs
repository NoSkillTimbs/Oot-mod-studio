using System.Numerics;
using OotModStudio.Import.Rig;
using OotModStudio.Preview;

namespace OotModStudio.Import.Anim;

/// The space two characters of one animation share. Each of them alone is moved from its own rest pose, which loses
/// where the other stands; here both are placed from one origin, turned and scaled alike: a point of the source is
/// World · (point − Origin) · Scale + Shift in the game (heights stay each character's own, so both stand on the floor).
/// <param name="Moves">what is added to Shift in each frame (null: nothing): two who turn round each other are kept apart
/// along the line between them, wherever it points then</param>
public sealed record DuoSpace(Quaternion World, Vector3 Origin, float Scale, Vector3 Shift, IReadOnlyList<Vector3>? Moves = null)
{
    public Vector3 ShiftAt(int frame) => Moves is { Count: > 0 } m ? Shift + m[Math.Min(frame, m.Count - 1)] : Shift;
}

public sealed class RetargetOptions
{
    /// Set for one of two characters animated together.
    public DuoSpace? Duo { get; set; }
    /// Remove horizontal travel (keep the clip on the spot); vertical motion (jumps, crouches) stays.
    public bool InPlace { get; set; }
    /// Overrides the root-motion scale (default: target pelvis height / source pelvis height).
    public float? HeightRatio { get; set; }
    /// Make each game limb point where the source limb points, instead of moving it by the source's change from its
    /// own rest pose. Use it when the two rest poses differ (an A-pose source on a T-pose character): rest-relative
    /// motion then keeps the difference (arms too high or too low).
    public bool MatchRestPose { get; set; }
    /// Also drive face and helper bones that map by name (only sensible between identical face rigs).
    public bool IncludeFace { get; set; }
    /// Source bone → game bone overrides (by name), applied on top of the automatic mapping.
    public Dictionary<string, string> Overrides { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// A clip retargeted onto a game skeleton: each target bone's local rotation and translation per frame.
public sealed class RetargetResult
{
    public required PreviewModel Target { get; init; }
    public required int FrameCount { get; init; }
    public required float Fps { get; init; }
    public required Quaternion[][] Rotation { get; init; }    // [frame][target bone]
    public required Vector3[][] Translation { get; init; }
    public required bool[] Driven { get; init; }              // the clip moves this bone
    /// A constant scale per target bone written in place of its rest scale (null: rest scales).
    public Vector3[]? BaseScale { get; init; }
    public required RigMapping Mapping { get; init; }
    public float HeightRatio { get; init; }
    public Quaternion Facing { get; init; } = Quaternion.Identity;
    public int Pelvis { get; init; } = -1;
    /// Fraction of the game's main-body bones that got a source bone.
    public double Coverage { get; init; }
    public List<string> Notes { get; } = [];
    public string SourceClip { get; init; } = "";
}

/// Rest-pose-relative retargeting (the formula the Characters tab uses between game skeletons, here from a
/// foreign skeleton): every mapped game bone takes its source bone's rotation as a change from the source rest pose,
/// in world space, turned into the game's facing, and applies it to its own rest pose:
///   targetWorld = R · (sourceWorldAnim · sourceWorldRest⁻¹) · R⁻¹ · targetWorldRest     (R = facing difference)
/// The pelvis (Skl_Root) travels by the source pelvis's offset from rest, scaled by target/source pelvis height.
/// Bone lengths stay the game's; bones without a source hold their rest pose.
public static class AnimRetarget
{
    public static RetargetResult Retarget(SourceSkeleton sk, SourceClip clip, PreviewModel target, RetargetOptions? o = null)
    {
        o ??= new RetargetOptions();
        var sm = sk.AsSourceModel();
        var mapping = BoneMapper.Map(sm, target);
        foreach (var (src, dst) in o.Overrides)
        {
            int si = sk.Joints.FindIndex(j => j.Name.Equals(src, StringComparison.OrdinalIgnoreCase));
            int ti = target.Bone(dst);
            if (si >= 0) mapping.SourceToTarget[si] = ti;
        }
        var map = mapping.SourceToTarget;
        var align = RigAlign.Compute(sm, map, target);
        var R = align.Valid ? Quaternion.Normalize(align.Rotation) : Quaternion.Identity;
        var Rinv = Quaternion.Inverse(R);

        int nt = target.Bones.Count;
        // the top-most source joint for each game bone (twist/roll helpers mapped to the same bone are skipped)
        var srcOf = Enumerable.Repeat(-1, nt).ToArray();
        for (int s = 0; s < map.Length; s++) if (map[s] >= 0 && srcOf[map[s]] < 0) srcOf[map[s]] = s;
        // only the main body is driven (as between game characters); face rigs differ and keep their rest
        if (!o.IncludeFace)
            for (int t = 0; t < nt; t++)
                if (srcOf[t] >= 0 && !Preview.Animation.ClipBinding.IsMainBody(target.Bones[t].Name)) srcOf[t] = -1;
        for (int s = 0; s < map.Length; s++) if (map[s] >= 0 && srcOf[map[s]] < 0 && !(o.IncludeFace || Preview.Animation.ClipBinding.IsMainBody(target.Bones[map[s]].Name))) map[s] = -1;

        var srcRest = sk.Joints.Select(j => Rot(j.RestWorld)).ToArray();
        var tgtRest = new Quaternion[nt];
        for (int i = 0; i < nt; i++) { int p = target.Bones[i].Parent; tgtRest[i] = Quaternion.Normalize(p >= 0 ? tgtRest[p] * target.Bones[i].Rotation : target.Bones[i].Rotation); }

        // match-rest: per game bone, the turn that makes its rest direction the source's (leaves inherit their parent's)
        var restFix = Enumerable.Repeat(Quaternion.Identity, nt).ToArray();
        if (o.MatchRestPose)
        {
            for (int b = 0; b < nt; b++)
            {
                int p = target.Bones[b].Parent;
                restFix[b] = p >= 0 ? restFix[p] : Quaternion.Identity;
                if (srcOf[b] < 0) continue;
                int c = -1;
                for (int k = b + 1; k < nt && c < 0; k++)
                {
                    if (srcOf[k] < 0) continue;
                    int q = target.Bones[k].Parent;
                    while (q >= 0 && q != b && srcOf[q] < 0) q = target.Bones[q].Parent;
                    if (q == b) c = k;
                }
                if (c < 0) continue;
                var dt = target.Bones[c].BindWorld.Translation - target.Bones[b].BindWorld.Translation;
                var ds = Vector3.Transform(sk.Joints[srcOf[c]].RestWorld.Translation - sk.Joints[srcOf[b]].RestWorld.Translation, R);
                if (dt.LengthSquared() < 1e-8f || ds.LengthSquared() < 1e-8f) continue;
                restFix[b] = Arc(Vector3.Normalize(dt), Vector3.Normalize(ds));
            }
        }

        int pelvis = target.Bone("Skl_Root");
        int srcPelvis = pelvis >= 0 ? srcOf[pelvis] : -1;
        if (srcPelvis < 0 && target.Bone("Waist") is int w and >= 0) srcPelvis = srcOf[w];
        float tgtH = pelvis >= 0 ? target.Bones[pelvis].BindWorld.Translation.Y : 0;
        float srcH = srcPelvis >= 0 ? sk.Joints[srcPelvis].RestWorld.Translation.Y : 0;
        float ratio = o.HeightRatio ?? (tgtH > 1e-3f && srcH > 1e-3f ? tgtH / srcH : align.Valid ? align.Scale : 1);

        var driven = new bool[nt];
        for (int t = 0; t < nt; t++) driven[t] = srcOf[t] >= 0 && clip.Animated.Contains(srcOf[t]) || srcOf[t] >= 0 && AnyAncestorAnimated(sk, clip, srcOf[t]);
        if (pelvis >= 0 && srcPelvis >= 0) driven[pelvis] = true;

        int nf = clip.FrameCount + 1;
        var W = o.Duo?.World ?? R;
        var rot = new Quaternion[nf][]; var tr = new Vector3[nf][];
        var pelvisRest = srcPelvis >= 0 ? sk.Joints[srcPelvis].RestWorld.Translation : Vector3.Zero;
        for (int f = 0; f < nf; f++)
        {
            var sw = clip.World(sk, f);
            var r = new Quaternion[nt]; var t = new Vector3[nt];
            var tw = new Quaternion[nt];
            var twPos = new Vector3[nt];
            for (int b = 0; b < nt; b++)
            {
                var bone = target.Bones[b];
                int p = bone.Parent;
                var parentWorld = p >= 0 ? tw[p] : Quaternion.Identity;
                int s = srcOf[b];
                Quaternion local = bone.Rotation;
                if (s >= 0)
                {
                    var delta = Rot(sw[s]) * Quaternion.Inverse(srcRest[s]);
                    var world = Quaternion.Normalize(W * delta * Rinv * restFix[b] * tgtRest[b]);
                    local = Quaternion.Normalize(Quaternion.Inverse(parentWorld) * world);
                }
                r[b] = local;
                tw[b] = Quaternion.Normalize(parentWorld * local);
                var lt = bone.Translation;
                if (b == pelvis && srcPelvis >= 0)
                {
                    var d = Vector3.Transform(sw[srcPelvis].Translation - pelvisRest, R) * ratio;
                    if (o.InPlace) { d.X = 0; d.Z = 0; }
                    var wantWorld = bone.BindWorld.Translation + d;
                    if (o.Duo is { } duo)
                    {
                        var at = Vector3.Transform(sw[srcPelvis].Translation - duo.Origin, W) * duo.Scale + duo.ShiftAt(f);
                        wantWorld = new(at.X, wantWorld.Y, at.Z);
                    }
                    // into the parent's (posed) space
                    var parentPos = p >= 0 ? twPos[p] : Vector3.Zero;
                    lt = Vector3.Transform(wantWorld - parentPos, Quaternion.Inverse(parentWorld));
                    if (p >= 0 && target.Bones[p].Scale is var ps && ps != Vector3.One && ps.X != 0 && ps.Y != 0 && ps.Z != 0) lt /= ps;
                }
                t[b] = lt;
                twPos[b] = (p >= 0 ? twPos[p] + Vector3.Transform(lt, parentWorld) : lt);
            }
            rot[f] = r; tr[f] = t;
        }

        var main = target.Bones.Select((b, i) => (b, i)).Where(x => Preview.Animation.ClipBinding.IsMainBody(x.b.Name) && x.b.Name is not "Root").ToList();
        double coverage = main.Count == 0 ? 0 : main.Count(x => srcOf[x.i] >= 0) / (double)main.Count;
        var res = new RetargetResult
        {
            Target = target, FrameCount = clip.FrameCount, Fps = clip.Fps, Rotation = rot, Translation = tr, Driven = driven,
            Mapping = mapping, HeightRatio = ratio, Facing = R, Pelvis = pelvis, Coverage = coverage, SourceClip = clip.Name,
        };
        res.Notes.Add($"{map.Count(x => x >= 0)} of {map.Length} source joints mapped; {coverage:P0} of the game's body bones driven");
        res.Notes.Add($"root motion scaled by {ratio:0.###} (pelvis height {tgtH:0.###} m / {srcH:0.###} m){(o.InPlace ? ", horizontal travel removed" : "")}");
        if (o.MatchRestPose) res.Notes.Add("rest poses matched: limbs point where the source's point");
        if (align.Valid && Math.Abs(2 * Math.Acos(Math.Clamp(Math.Abs(R.W), 0, 1))) > 0.05) res.Notes.Add($"source faces another way: turned {2 * Math.Acos(Math.Clamp(Math.Abs(R.W), 0, 1)) * 180 / Math.PI:0}° to face like the game skeleton");
        res.Notes.Add("mapping: " + string.Join(", ", Enumerable.Range(0, map.Length).Where(i => map[i] >= 0).Select(i => sk.Joints[i].Name + "→" + target.Bones[map[i]].Name)));
        var missing = main.Where(x => srcOf[x.i] < 0 && !(x.i == pelvis && srcPelvis >= 0)).Select(x => x.b.Name).ToList();
        if (missing.Count > 0) res.Notes.Add("game bones without a source (held at rest): " + string.Join(", ", missing.Take(12)) + (missing.Count > 12 ? "…" : ""));
        return res;
    }

    /// How a source stands to a game character: the turn into the game's facing, the scale of its travel, and the joint
    /// that is its pelvis (-1: none found).
    public static (Quaternion Facing, float Ratio, int Pelvis) Stance(SourceSkeleton sk, PreviewModel target)
    {
        var sm = sk.AsSourceModel();
        var map = BoneMapper.Map(sm, target).SourceToTarget;
        var align = RigAlign.Compute(sm, map, target);
        int pelvis = target.Bone("Skl_Root"), from = pelvis >= 0 ? Array.IndexOf(map, pelvis) : -1;
        if (from < 0 && target.Bone("Waist") is int w and >= 0) from = Array.IndexOf(map, w);
        float t = pelvis >= 0 ? target.Bones[pelvis].BindWorld.Translation.Y : 0, s = from >= 0 ? sk.Joints[from].RestWorld.Translation.Y : 0;
        return (align.Valid ? Quaternion.Normalize(align.Rotation) : Quaternion.Identity, t > 1e-3f && s > 1e-3f ? t / s : align.Valid ? align.Scale : 1, from);
    }

    /// The shortest rotation taking direction a onto b.
    static Quaternion Arc(Vector3 a, Vector3 b)
    {
        var axis = Vector3.Cross(a, b);
        float s = axis.Length(), c = Vector3.Dot(a, b);
        if (s < 1e-6f)
        {
            if (c > 0) return Quaternion.Identity;
            var side = MathF.Abs(a.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, side)), MathF.PI);
        }
        return Quaternion.CreateFromAxisAngle(axis / s, MathF.Atan2(s, c));
    }

    static bool AnyAncestorAnimated(SourceSkeleton sk, SourceClip clip, int j)
    {
        for (int p = j; p >= 0; p = sk.Joints[p].Parent) if (clip.Animated.Contains(p)) return true;
        return false;
    }

    static Quaternion Rot(Matrix4x4 m)
    {
        var r = Source.ModelImporter.Rigid(m);
        r.Translation = Vector3.Zero;
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(r));
    }

    /// Same-skeleton "retarget" of a game clip sampled through the preview (for converting a game clip of one
    /// character into a clip of another, or for tests): the result of ClipBinding.Retarget, frame by frame.
    public static RetargetResult FromGameClip(Preview.Animation.SkeletalClip clip, PreviewModel source, PreviewModel target)
    {
        var binding = source == target ? Preview.Animation.ClipBinding.Same(clip, target) : Preview.Animation.ClipBinding.Retarget(clip, target, source);
        int nf = clip.FrameCount + 1, nt = target.Bones.Count;
        var rot = new Quaternion[nf][]; var tr = new Vector3[nf][];
        for (int f = 0; f < nf; f++)
        {
            var p = Pose.Bind(target);
            clip.Sample(f, p, binding);
            rot[f] = (Quaternion[])p.Rotation.Clone(); tr[f] = (Vector3[])p.Translation.Clone();
        }
        var driven = new bool[nt];
        foreach (var e in binding.Bones) if (e.TargetBone >= 0) driven[e.TargetBone] = true;
        var res = new RetargetResult
        {
            Target = target, FrameCount = clip.FrameCount, Fps = 30, Rotation = rot, Translation = tr, Driven = driven,
            Mapping = new RigMapping { SourceToTarget = [] }, HeightRatio = binding.HeightRatio, Pelvis = target.Bone("Skl_Root"),
            Coverage = binding.MatchScore, SourceClip = clip.Name,
        };
        res.Notes.Add(source == target ? "same skeleton" : $"game clip retargeted: {binding.MatchScore:P0} of body bones match, height ratio {binding.HeightRatio:0.###}");
        return res;
    }
}
