using System.Numerics;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;

namespace OotModStudio.Import.Anim;

/// Writes the skeleton editor's joint edits into an animation as the game stores it: every frame of the edited joints is
/// worked out as the preview showed it (JointOffsets.Apply on the clip's own pose) and only those joints' tracks are
/// keyed again; every other track keeps its bytes. (Re-encoding the whole clip would also have lost the collarbones'
/// movement in the player's clips: their quaternion curve isn't decoded, see BoneTrack.QuaternionRotation.)
public static class JointClipBake
{
    /// <param name="Tracks">bone tracks changed</param>
    /// <param name="Skipped">joints whose edit couldn't be written, each with why</param>
    public sealed record Result(int Tracks, List<string> Skipped);

    /// <paramref name="raw"/>: the clip as stored, changed in place. <paramref name="clip"/>: the same clip as the preview
    /// reads it. <paramref name="edits"/>: by the bones of <paramref name="skeleton"/>, the model the clip is made for,
    /// with the clip named (JointOffsets.UseClip). <paramref name="unbound"/>: tracks a swap's set leaves out.
    /// <paramref name="onlyItsTracks"/>: a joint the clip has no track for is left out (clips the game plays over part of
    /// the body must not start moving the rest).
    public static Result Bake(FskaClip raw, SkeletalClip clip, PreviewModel skeleton, JointOffsets edits, IReadOnlySet<string>? unbound = null, bool onlyItsTracks = false)
    {
        var skipped = new List<string>();
        var bones = edits.Bones.Where(b => b >= 0 && b < skeleton.Bones.Count).ToHashSet();
        if (bones.Count == 0) return new Result(0, skipped);
        int n = skeleton.Bones.Count, nf = Math.Max(1, raw.FrameCount) + 1;
        // a moved joint's children are placed again (they keep their place), read through their parent's pose
        var write = bones.Concat(Enumerable.Range(0, n).Where(c => bones.Contains(skeleton.Bones[c].Parent))).ToHashSet();
        var tracks = new BoneTrack?[n];
        foreach (var t in clip.Tracks) if (skeleton.Bone(t.Name) is var b and >= 0 && write.Contains(b)) tracks[b] ??= t;

        var was = new Pose[nf]; var now = new Pose[nf];
        for (int f = 0; f < nf; f++)
        {
            var p = Pose.Bind(skeleton);
            foreach (int b in write)
            {
                if (tracks[b] is not { } t) continue;
                // the stored values at this frame: a looping clip's last frame isn't wrapped to its first
                t.Sample(f, clip.Euler, skeleton.Bones[b].Scale, skeleton.Bones[b].Rotation, skeleton.Bones[b].Translation, out var s, out var r, out var m);
                p.Scale[b] = s; p.Rotation[b] = r; p.Translation[b] = m;
            }
            was[f] = p; now[f] = edits.Apply(skeleton, p, f);
        }

        int changed = 0;
        foreach (int b in write.Order())
        {
            bool moves = false, turns = false;
            for (int f = 0; f < nf; f++)
            {
                moves |= Vector3.DistanceSquared(was[f].Translation[b], now[f].Translation[b]) > 1e-12f;
                turns |= Differ(was[f].Rotation[b], now[f].Rotation[b]);
            }
            if (!moves && !turns) continue;
            string name = skeleton.Bones[b].Name;
            if (unbound?.Contains(name) == true) { if (bones.Contains(b)) skipped.Add($"{JointNames.Words(name)}: this mod's copy of the set leaves the joint out"); continue; }
            if (turns && tracks[b] is { QuaternionRotation: true, AnimatesRotation: true })
            {
                skipped.Add($"{JointNames.Words(name)}'s turn: this animation moves that joint with a kind of key the app can't change");
                turns = false;
                if (!moves) continue;
            }
            var fb = raw.Bones.FirstOrDefault(x => x.Name == name);
            if (fb == null && onlyItsTracks) continue;
            if (fb == null) raw.Bones.Add(fb = new FskaBone { Name = name });
            FullBase(fb, was[0], b, clip.Euler);
            if (moves)
            {
                Clear(fb, 16, 20, 24);
                fb.Flags &= ~FskaBone.TranslateZero;
                for (int c = 0; c < 3; c++) Key(fb, (uint)(16 + 4 * c), 7 + c, Values(f => now[f].Translation[b][c]), 0.0002f);
            }
            if (turns)
            {
                Clear(fb, 32, 36, 40, 44);
                fb.Flags &= ~FskaBone.RotateZero;
                if (clip.Euler)
                {
                    var e = new Vector3[nf];
                    for (int f = 0; f < nf; f++) e[f] = FskaEncoder.ToEulerXYZ(now[f].Rotation[b], f == 0 ? null : e[f - 1]);
                    for (int c = 0; c < 3; c++) Key(fb, (uint)(32 + 4 * c), 3 + c, Values(f => e[f][c]), 0.0008f);
                    fb.Base[6] = 1;
                }
                else
                {
                    var q = new Quaternion[nf];
                    for (int f = 0; f < nf; f++) { q[f] = Quaternion.Normalize(now[f].Rotation[b]); if (f > 0 && Quaternion.Dot(q[f], q[f - 1]) < 0) q[f] = -q[f]; }
                    for (int c = 0; c < 4; c++) Key(fb, (uint)(32 + 4 * c), 3 + c, Values(f => c switch { 0 => q[f].X, 1 => q[f].Y, 2 => q[f].Z, _ => q[f].W }), 0.0004f);
                }
            }
            fb.Curves.Sort((x, y) => x.Target.CompareTo(y.Target));
            changed++;
        }
        if (changed > 0) raw.Finish();
        return new Result(changed, skipped);

        float[] Values(Func<int, float> at) { var v = new float[nf]; for (int f = 0; f < nf; f++) v[f] = at(f); return v; }
        void Key(FskaBone fb, uint target, int slot, float[] v, float tol)
        {
            fb.Base[slot] = v[0];
            if (v.Max() - v.Min() <= tol * 0.25f) return;
            fb.Curves.Add(FskaEncoder.MakeCurve(target, v, tol, raw.FrameCount, raw.FrameCount > FskaEncoder.MaxFrames));
            fb.Flags |= FskaBone.CurveBit(target);
        }
    }

    /// Two rotations more than about a thousandth of a degree apart (a dot product near 1 can't tell that in floats).
    static bool Differ(Quaternion a, Quaternion b)
    {
        a = Quaternion.Normalize(a); b = Quaternion.Normalize(b);
        return MathF.Min((a - b).LengthSquared(), (a + b).LengthSquared()) > 1e-10f;
    }

    static void Clear(FskaBone fb, params uint[] targets)
    {
        fb.Curves.RemoveAll(c => targets.Contains(c.Target));
        foreach (var t in targets) fb.Flags &= ~FskaBone.CurveBit(t);
    }

    /// The bone's base values laid out in full (scale, rotation, translation), the ones it lacks from the pose.
    static void FullBase(FskaBone fb, Pose p, int b, bool euler)
    {
        const uint full = FskaBone.BaseScale | FskaBone.BaseRotate | FskaBone.BaseTranslate;
        if ((fb.Flags & full) == full && fb.Base.Length == 10) return;
        var v = new float[10]; int at = 0;
        bool Take(uint bit, int slot, int count)
        {
            if ((fb.Flags & bit) == 0) return false;
            Array.Copy(fb.Base, at, v, slot, count); at += count;
            return true;
        }
        if (!Take(FskaBone.BaseScale, 0, 3)) { v[0] = p.Scale[b].X; v[1] = p.Scale[b].Y; v[2] = p.Scale[b].Z; }
        if (!Take(FskaBone.BaseRotate, 3, 4))
        {
            var q = p.Rotation[b]; var e = FskaEncoder.ToEulerXYZ(q);
            (v[3], v[4], v[5], v[6]) = euler ? (e.X, e.Y, e.Z, 1) : (q.X, q.Y, q.Z, q.W);
        }
        if (!Take(FskaBone.BaseTranslate, 7, 3)) { v[7] = p.Translation[b].X; v[8] = p.Translation[b].Y; v[9] = p.Translation[b].Z; }
        fb.Base = v; fb.Flags |= full;
        fb.BeginRotate = 3; fb.BeginTranslate = 6; fb.BeginBaseTranslate = 7;
    }
}
