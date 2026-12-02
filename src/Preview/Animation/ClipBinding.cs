using System.Numerics;
using System.Text.RegularExpressions;

namespace OotModStudio.Preview.Animation;

/// How a clip bone drives its target bone.
public enum BindMode
{
    /// Clip scale, rotation and translation as stored (same character).
    Full,
    /// Clip rotation; target bind scale and translation.
    RotationOnly,
    /// Clip rotation; clip translation multiplied by <see cref="ClipBinding.HeightRatio"/> (Root, Skl_Root).
    ScaledTranslation,
    /// Clip rotation; target bind translation plus the clip's offset from the source bind, scaled (shared face rigs).
    DeltaTranslation,
}

/// Maps the bones of a <see cref="SkeletalClip"/> onto a target <see cref="PreviewModel"/>.
public sealed partial class ClipBinding
{
    public struct Entry
    {
        public int TargetBone;            // -1 = unbound
        public BindMode Mode;
        public Vector3 FallbackScale;     // used when the clip does not store a component
        public Quaternion FallbackRotation;
        public Vector3 FallbackTranslation;
        public Vector3 SourceBindTranslation;
    }

    public SkeletalClip Clip { get; }
    public PreviewModel Target { get; }
    internal Entry[] Entries { get; }
    public IReadOnlyList<Entry> Bones => Entries;

    /// Multiplier applied to Root/Skl_Root translation (1 for <see cref="Same"/>).
    public float HeightRatio { get; private set; } = 1;
    /// Fraction of the clip's animated main-body bones (or, for <see cref="Same"/>, of all its bones) that exist in the target.
    public double MatchScore { get; private set; }
    /// Clip bones that were considered but have no counterpart in the target.
    public IReadOnlyList<string> Unmatched { get; private set; } = [];
    /// True when face bones were bound too (identical face rig, or <see cref="Same"/>).
    public bool FaceIncluded { get; private set; }

    ClipBinding(SkeletalClip clip, PreviewModel target)
    {
        Clip = clip; Target = target;
        Entries = new Entry[clip.BoneNames.Count];
        for (int i = 0; i < Entries.Length; i++) Entries[i].TargetBone = -1;
    }

    /// Exact-name binding of every clip bone (body, face and Ph_ helpers) for the character the clip was made for.
    public static ClipBinding Same(SkeletalClip clip, PreviewModel target)
    {
        var b = new ClipBinding(clip, target) { FaceIncluded = true };
        var unmatched = new List<string>();
        int matched = 0;
        for (int j = 0; j < b.Entries.Length; j++)
        {
            string name = clip.BoneNames[j];
            int ti = target.Bone(name);
            if (ti < 0) { unmatched.Add(name); continue; }
            matched++;
            b.Set(j, ti, BindMode.Full, default);
        }
        b.MatchScore = b.Entries.Length == 0 ? 0 : matched / (double)b.Entries.Length;
        b.Unmatched = unmatched;
        return b;
    }

    /// Cross-character binding: main-body bones only (plus the face when both rigs share the same face bone names).
    /// Rotations come from the clip; bone lengths stay the target's. Root/Skl_Root translation is scaled by
    /// target pelvis height / source pelvis height (source = <paramref name="source"/>'s Skl_Root bind height, or the
    /// clip's own Skl_Root base translation Y when the source model is unknown).
    public static ClipBinding Retarget(SkeletalClip clip, PreviewModel target, PreviewModel? source)
    {
        var b = new ClipBinding(clip, target);
        float targetH = PelvisHeight(target);
        float sourceH = source != null ? PelvisHeight(source) : 0;
        if (sourceH <= 1e-4f) sourceH = ClipPelvisHeight(clip);
        b.HeightRatio = targetH > 1e-4f && sourceH > 1e-4f ? targetH / sourceH : 1;

        var targetFace = FaceBoneNames(target);
        var sourceFace = source != null ? FaceBoneNames(source) : clip.BoneNames.Where(n => IsFaceName(n)).ToHashSet(StringComparer.Ordinal);
        b.FaceIncluded = targetFace.Count > 0 && targetFace.SetEquals(sourceFace);

        var unmatched = new List<string>();
        int considered = 0, matched = 0;
        var tracks = clip.Tracks;
        for (int j = 0; j < b.Entries.Length; j++)
        {
            string name = clip.BoneNames[j];
            bool main = IsMainBody(name);
            bool face = !main && b.FaceIncluded && !name.StartsWith("Ph_", StringComparison.Ordinal) && (targetFace.Contains(name) || IsFaceName(name));
            if (!main && !face) continue;
            int ti = target.Bone(name);
            if (main && (tracks[j].IsAnimated || !tracks.Any(t => t.IsAnimated)))
            {
                considered++;
                if (ti >= 0) matched++; else unmatched.Add(name);
            }
            else if (ti < 0 && face) unmatched.Add(name);
            if (ti < 0) continue;
            BindMode mode = name is "Root" or "Skl_Root" ? BindMode.ScaledTranslation
                : face && source != null && source.Bone(name) >= 0 && tracks[j].AnimatesTranslation ? BindMode.DeltaTranslation
                : BindMode.RotationOnly;
            var srcBind = source != null && source.Bone(name) is var si and >= 0 ? source.Bones[si].Translation : default;
            b.Set(j, ti, mode, srcBind);
        }
        if (considered == 0 && b.FaceIncluded)
        {
            // Face-only clip (e.g. Face_* expressions): score over its animated face bones instead.
            for (int j = 0; j < b.Entries.Length; j++)
            {
                string name = clip.BoneNames[j];
                if (!tracks[j].IsAnimated || name.StartsWith("Ph_", StringComparison.Ordinal) || !(targetFace.Contains(name) || IsFaceName(name))) continue;
                considered++;
                if (target.Bone(name) >= 0) matched++;
            }
        }
        b.MatchScore = considered == 0 ? 0 : matched / (double)considered;
        b.Unmatched = unmatched;
        if (source != null && !ReferenceEquals(source, target)) b.EnableWorldRetarget(source);
        return b;
    }

    /// The binding the game itself uses for a set it retargets (IsRetarget: a swapped player or character plays the
    /// target's sets this way): each clip rotation goes on the model's bone of the same name as it is (LOCAL rotation:
    /// main body and helper bones alike, which is why the swap leaves out the tracks of bones that rest turned around,
    /// see Import.Swap.SwapTracks), every bone keeps the model's own length and scale, and the pelvis motion (Root,
    /// Skl_Root) is scaled to the model's pelvis height over the skeleton's. A T-pose arm therefore takes Link's A-pose,
    /// and a bone whose axes are laid out differently shows the turn it gets in game (the swap gives such bones the
    /// skeleton's axes, Import.Swap.SwapAxes, so on a swapped model it plays right).
    /// <paramref name="skeleton"/>: the skeleton the set is retargeted from (the character's own game model); without it
    /// the pelvis height is read from the clip. <paramref name="leftOut"/>: tracks the swap's set copies leave out
    /// (renamed so they bind to nothing in game): those bones keep their rest.
    /// <see cref="Retarget"/> with a source model keeps each bone's own rest pose instead (a look, not the game's rule).
    public static ClipBinding Engine(SkeletalClip clip, PreviewModel target, PreviewModel? skeleton = null, IReadOnlyCollection<string>? leftOut = null)
    {
        var b = new ClipBinding(clip, target);
        float targetH = PelvisHeight(target);
        float sourceH = skeleton != null ? PelvisHeight(skeleton) : 0;
        if (sourceH <= 1e-4f) sourceH = ClipPelvisHeight(clip);
        b.HeightRatio = targetH > 1e-4f && sourceH > 1e-4f ? targetH / sourceH : 1;
        var unmatched = new List<string>();
        int considered = 0, matched = 0;
        var tracks = clip.Tracks;
        bool anyAnimated = tracks.Any(t => t.IsAnimated);
        for (int j = 0; j < b.Entries.Length; j++)
        {
            string name = clip.BoneNames[j];
            if (leftOut != null && leftOut.Contains(name)) continue;
            int ti = target.Bone(name);
            if (IsMainBody(name) && (tracks[j].IsAnimated || !anyAnimated))
            {
                considered++;
                if (ti >= 0) matched++; else unmatched.Add(name);
            }
            if (ti < 0) continue;
            if (IsFaceName(name)) b.FaceIncluded = true;
            b.Set(j, ti, name is "Root" or "Skl_Root" ? BindMode.ScaledTranslation : BindMode.RotationOnly, default);
        }
        if (considered == 0)
        {
            // no main body (face or helper clips): score over the animated tracks it binds
            for (int j = 0; j < b.Entries.Length; j++)
            {
                if (!tracks[j].IsAnimated || (leftOut != null && leftOut.Contains(clip.BoneNames[j]))) continue;
                considered++;
                if (b.Entries[j].TargetBone >= 0) matched++;
            }
        }
        b.MatchScore = considered == 0 ? 0 : matched / (double)considered;
        b.Unmatched = unmatched;
        return b;
    }

    /// The pelvis height a clip was made for: its Skl_Root (plus Root) base translation, or frame 0 when animated.
    static float ClipPelvisHeight(SkeletalClip clip)
    {
        int k = clip.TrackIndex("Skl_Root");
        if (k < 0) return 0;
        var tr = clip.Tracks[k];
        float y = tr.BaseTranslation.Y, h = 0;
        if (float.IsNaN(y) && tr.Curves[4] is { } cy) y = cy.Evaluate(0);
        if (!float.IsNaN(y)) h = y;
        int r = clip.TrackIndex("Root");   // Skl_Root is normally Root's child at the origin
        if (r >= 0 && !float.IsNaN(clip.Tracks[r].BaseTranslation.Y)) h += clip.Tracks[r].BaseTranslation.Y;
        return h;
    }

    void Set(int j, int ti, BindMode mode, Vector3 sourceBindT)
    {
        var tb = Target.Bones[ti];
        Entries[j] = new Entry
        {
            TargetBone = ti, Mode = mode,
            FallbackScale = tb.Scale, FallbackRotation = tb.Rotation, FallbackTranslation = tb.Translation,
            SourceBindTranslation = sourceBindT,
        };
    }

    /// Puts every target bone that this binding does not drive back to its bind transform.
    public void ResetUnbound(Pose pose)
    {
        var bound = new bool[Target.Bones.Count];
        foreach (var e in Entries) if (e.TargetBone >= 0) bound[e.TargetBone] = true;
        for (int i = 0; i < bound.Length; i++)
        {
            if (bound[i]) continue;
            var tb = Target.Bones[i];
            pose.Scale[i] = tb.Scale; pose.Rotation[i] = tb.Rotation; pose.Translation[i] = tb.Translation;
        }
    }

    /// World-space height of the model's pelvis bone (Skl_Root) in bind pose.
    public static float PelvisHeight(PreviewModel m)
    {
        int i = m.Bone("Skl_Root");
        return i >= 0 ? m.Bones[i].BindWorld.Translation.Y : 0;
    }

    [GeneratedRegex(@"^(Root|Skl_Root|Waist|Spine_\w+|Neck|Head|Head_2|Clavicle_[LR]|Arm_[12]_[LR]|Wrist_[LR]|Finger_\w+|Wrist_Finger_\w+|Leg_[12]_[LR]|Ankle_[LR]|Toe_[LR])$")]
    private static partial Regex MainBodyRegex();

    [GeneratedRegex(@"^(Face_Root|Eye\w*|Lip\w*|Mouth\w*|Teeth\w*|Tongue\w*|Cheek\w*|Chin\w*|Nose\w*|Ear\w*|SmileLine\w*|Eyebrow\w*|Eyelid\w*)$")]
    private static partial Regex FaceRegex();

    /// Main-body bones that are retargeted between characters.
    public static bool IsMainBody(string bone) => MainBodyRegex().IsMatch(bone);

    /// Face bones by name (Face_Root, Eye*, Lip*, Mouth*, Teeth*, Tongue*, Cheek*, Chin*, Nose, Ear*, SmileLine*, Eyebrow*, Eyelid*).
    public static bool IsFaceName(string bone) => FaceRegex().IsMatch(bone);

    /// The model's face rig: Face_Root, its non-Ph_ descendants and any other bone named like a face bone.
    public static HashSet<string> FaceBoneNames(PreviewModel m)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var inFace = new bool[m.Bones.Count];
        for (int i = 0; i < m.Bones.Count; i++)
        {
            var b = m.Bones[i];
            inFace[i] = b.Name == "Face_Root" || (b.Parent >= 0 && inFace[b.Parent]);
            if (b.Name.StartsWith("Ph_", StringComparison.Ordinal)) continue;
            if (inFace[i] || IsFaceName(b.Name)) set.Add(b.Name);
        }
        return set;
    }
}
