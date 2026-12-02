using System.Numerics;

namespace OotModStudio.Preview.Animation;

/// Retargeting relative to each skeleton's rest pose. Copying a bone's local rotation from one skeleton to another
/// only works when both rest in the same pose; when they don't (Zelda's arms rest lower than Link's, for one), the
/// difference is added on top and the motion is exaggerated. Here each bone's rotation is taken as the change from the
/// SOURCE skeleton's rest pose, in world space, and applied to the TARGET skeleton's rest pose:
///   targetWorld = (sourceWorldAnimated · sourceWorldRest⁻¹) · targetWorldRest
/// so an arm swinging 20° forward from rest swings 20° forward from the target's own rest.
public sealed partial class ClipBinding
{
    PreviewModel? _worldSource;
    int[]? _sourceOfTrack;              // clip track → source bone (-1 none)
    Quaternion[]? _sourceRestWorld, _targetRestWorld;
    internal Quaternion[]? TrackRotation;   // filled by SkeletalClip.Sample for each track this frame
    internal bool[]? TrackAnimatesRotation;

    public bool RetargetsInWorldSpace => _worldSource != null;

    internal void EnableWorldRetarget(PreviewModel source)
    {
        _worldSource = source;
        _sourceOfTrack = Clip.BoneNames.Select(source.Bone).ToArray();
        _sourceRestWorld = RestWorld(source);
        _targetRestWorld = RestWorld(Target);
        TrackRotation = new Quaternion[Clip.BoneNames.Count];
        TrackAnimatesRotation = Clip.Tracks.Select(t => t.AnimatesRotation).ToArray();
    }

    /// A rotation normalised, or no turn when it has no length: some game skeletons and clips store a bone's rotation
    /// as (0,0,0,0), which the game reads as no turn; Quaternion.Normalize made NaN of it, and the NaN ran down the bone's
    /// chain (the swap stress test found it on 93 clips: Pierre, the Deku Tree sprout, Kaepora, the Guide Poe, eye scrolls).
    internal static Quaternion Unit(Quaternion q)
    {
        float l = q.LengthSquared();
        return l > 1e-12f && !float.IsNaN(l) ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    static Quaternion[] RestWorld(PreviewModel m)
    {
        var w = new Quaternion[m.Bones.Count];
        for (int i = 0; i < w.Length; i++)
        {
            int p = m.Bones[i].Parent;
            w[i] = Unit(p >= 0 ? w[p] * m.Bones[i].Rotation : m.Bones[i].Rotation);   // a·b applies b first
        }
        return w;
    }

    /// Rewrites the rotations of the bound target bones in <paramref name="pose"/> from rest-relative world deltas.
    internal void ApplyWorldRetarget(Pose pose)
    {
        var src = _worldSource!;
        var sMap = _sourceOfTrack!;
        // source local rotations this frame: the clip's where it animates them, the source's rest elsewhere
        var sl = new Quaternion[src.Bones.Count];
        for (int i = 0; i < sl.Length; i++) sl[i] = src.Bones[i].Rotation;
        for (int j = 0; j < sMap.Length; j++)
            if (sMap[j] >= 0 && TrackAnimatesRotation![j]) sl[sMap[j]] = TrackRotation![j];
        var sw = new Quaternion[sl.Length];
        for (int i = 0; i < sl.Length; i++) { int p = src.Bones[i].Parent; sw[i] = Unit(p >= 0 ? sw[p] * sl[i] : sl[i]); }

        // which target bones take a source bone's motion
        var fromSource = new int[Target.Bones.Count];
        Array.Fill(fromSource, -1);
        for (int j = 0; j < Entries.Length; j++)
            if (Entries[j].TargetBone >= 0 && sMap[j] >= 0) fromSource[Entries[j].TargetBone] = sMap[j];

        var tw = new Quaternion[Target.Bones.Count];
        for (int t = 0; t < tw.Length; t++)
        {
            int p = Target.Bones[t].Parent;
            var parentWorld = p >= 0 ? tw[p] : Quaternion.Identity;
            int s = fromSource[t];
            if (s >= 0)
            {
                var delta = sw[s] * Quaternion.Inverse(_sourceRestWorld![s]);
                var world = Unit(delta * _targetRestWorld![t]);
                pose.Rotation[t] = Unit(Quaternion.Inverse(parentWorld) * world);
                tw[t] = world;
            }
            else tw[t] = Unit(parentWorld * pose.Rotation[t]);
        }
    }
}
