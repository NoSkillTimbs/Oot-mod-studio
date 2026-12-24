using System.Numerics;
using OotModStudio.Import.Anim;
using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Preview.Animation;

/// One bone's animation inside a <see cref="SkeletalClip"/>.
public sealed class BoneTrack
{
    // BoneAnimData layout (AnimDataOffset): 0 flags, 4/8/12 scale XYZ, 16/20/24 translate XYZ, 28 pad, 32/36/40/44 rotate XYZW.
    internal const int Channels = 10;     // sx sy sz tx ty tz rx ry rz rw
    internal readonly CurveTrack?[] Curves = new CurveTrack?[Channels];
    internal readonly float[] Base = new float[Channels];
    internal readonly bool[] HasBase = new bool[Channels];

    public string Name { get; }
    public bool HasScale { get; }
    public bool HasRotation { get; }
    public bool HasTranslation { get; }
    public bool AnimatesScale => Curves[0] != null || Curves[1] != null || Curves[2] != null;
    public bool AnimatesTranslation => Curves[3] != null || Curves[4] != null || Curves[5] != null;
    public bool AnimatesRotation => Curves[6] != null || Curves[7] != null || Curves[8] != null || Curves[9] != null;
    public bool IsAnimated => AnimatesScale || AnimatesTranslation || AnimatesRotation;
    public int CurveCount { get; }
    public bool SegmentScaleCompensate { get; }
    /// The track stores its rotation as a quaternion (x, y, z, w) although the clip's mode is Euler. OoT's mode 0x2000
    /// clips mix the two per bone: Link's clavicles keep a quaternion (base w 0.71, a RotateW curve) while his other
    /// bones are Euler XYZ with w = 1. Read as Euler, the clavicles came out about 50° off. Their one curve (target 0x20,
    /// flag RotateW) holds a whole quaternion per key (<see cref="RawCurveReader.Quaternions"/>); the cutscene re-fit
    /// copies such tracks unchanged onto a model whose bone rests like the old one, as both reference mods do.
    public bool QuaternionRotation { get; }

    /// Base (constant) values stored by the file; components without base data are NaN.
    public Vector3 BaseScale => new(B(0), B(1), B(2));
    public Vector3 BaseTranslation => new(B(3), B(4), B(5));
    float B(int i) => HasBase[i] ? Base[i] : float.NaN;

    /// The quaternion curve's keys and their frames (null: none, or it couldn't be read: the stored base holds).
    readonly (float[] Frames, Quaternion[] Keys)? _turn;

    Quaternion Turn(float frame)
    {
        var (f, k) = _turn!.Value;
        if (frame <= f[0]) return k[0];
        if (frame >= f[^1]) return k[^1];
        int i = Array.BinarySearch(f, frame);
        if (i >= 0) return k[i];
        i = ~i - 1;
        return Quaternion.Slerp(k[i], k[i + 1], (frame - f[i]) / (f[i + 1] - f[i]));
    }

    internal BoneTrack(BoneAnim b, RawCurveReader? raw, int clip, int bone)
    {
        Name = b.Name ?? "";
        var bd = b.BaseData;
        SegmentScaleCompensate = b.ApplySegmentScaleCompensate;
        if (b.FlagsBase.HasFlag(BoneAnimFlagsBase.Scale)) { Set(0, bd.Scale.X); Set(1, bd.Scale.Y); Set(2, bd.Scale.Z); HasScale = true; }
        else if (b.ApplyScaleOne) { Set(0, 1); Set(1, 1); Set(2, 1); HasScale = true; }
        if (b.FlagsBase.HasFlag(BoneAnimFlagsBase.Translate)) { Set(3, bd.Translate.X); Set(4, bd.Translate.Y); Set(5, bd.Translate.Z); HasTranslation = true; }
        else if (b.ApplyTranslateZero) { Set(3, 0); Set(4, 0); Set(5, 0); HasTranslation = true; }
        if (b.FlagsBase.HasFlag(BoneAnimFlagsBase.Rotate)) { Set(6, bd.Rotate.X); Set(7, bd.Rotate.Y); Set(8, bd.Rotate.Z); Set(9, bd.Rotate.W); HasRotation = true; }
        else if (b.ApplyRotateZero) { Set(6, 0); Set(7, 0); Set(8, 0); Set(9, 1); HasRotation = true; }
        int at = -1;
        foreach (var c in b.Curves ?? [])
        {
            at++;
            int ch = Channel(c.AnimDataOffset);
            if (ch < 0) continue;
            Curves[ch] = CurveTrack.FromCurve(c, raw);
            CurveCount++;
            if (ch >= 6 && raw?.Quaternions(clip, bone, at) is { } keys && keys.Length == c.Frames.Length) _turn = ((float[])c.Frames.Clone(), keys);
            if (ch <= 2) HasScale = true; else if (ch <= 5) HasTranslation = true; else HasRotation = true;
        }
        QuaternionRotation = HasRotation && (b.FlagsCurve.HasFlag(BoneAnimFlagsCurve.RotateW) || (HasBase[9] && MathF.Abs(Base[9] - 1f) > 1e-4f));
    }

    /// The track as the file stores it (see <see cref="CurveTrack.FromStored"/>).
    internal BoneTrack(FskaBone b, RawCurveReader raw, int clip, int bone)
    {
        Name = b.Name;
        SegmentScaleCompensate = (b.Flags & FskaBone.SegmentScaleCompensate) != 0;
        int at = 0;
        float Next() => at < b.Base.Length ? b.Base[at++] : 0;
        if ((b.Flags & FskaBone.BaseScale) != 0) { Set(0, Next()); Set(1, Next()); Set(2, Next()); HasScale = true; }
        else if ((b.Flags & FskaBone.ScaleOne) == FskaBone.ScaleOne) { Set(0, 1); Set(1, 1); Set(2, 1); HasScale = true; }
        if ((b.Flags & FskaBone.BaseRotate) != 0) { Set(6, Next()); Set(7, Next()); Set(8, Next()); Set(9, Next()); HasRotation = true; }
        else if ((b.Flags & FskaBone.RotateZero) != 0) { Set(6, 0); Set(7, 0); Set(8, 0); Set(9, 1); HasRotation = true; }
        if ((b.Flags & FskaBone.BaseTranslate) != 0) { Set(3, Next()); Set(4, Next()); Set(5, Next()); HasTranslation = true; }
        else if ((b.Flags & FskaBone.TranslateZero) != 0) { Set(3, 0); Set(4, 0); Set(5, 0); HasTranslation = true; }
        for (int k = 0; k < b.Curves.Count; k++)
        {
            var c = b.Curves[k];
            int ch = Channel(c.Target);
            if (ch < 0) continue;
            var curve = Curves[ch] = CurveTrack.FromStored(c);
            CurveCount++;
            if (ch >= 6 && raw.Quaternions(clip, bone, k) is { } keys && keys.Length == curve.KeyCount) _turn = ([.. curve.Frames], keys);
            if (ch <= 2) HasScale = true; else if (ch <= 5) HasTranslation = true; else HasRotation = true;
        }
        QuaternionRotation = HasRotation && ((b.Flags & FskaBone.CurveBit(44)) != 0 || (HasBase[9] && MathF.Abs(Base[9] - 1f) > 1e-4f));
    }

    void Set(int i, float v) { Base[i] = v; HasBase[i] = true; }

    static int Channel(uint off) => off switch
    {
        4 => 0, 8 => 1, 12 => 2, 16 => 3, 20 => 4, 24 => 5, 32 => 6, 36 => 7, 40 => 8, 44 => 9, _ => -1,
    };

    internal float Value(int ch, float frame, float fallback) =>
        Curves[ch] is { } c ? c.Evaluate(frame) : HasBase[ch] ? Base[ch] : fallback;

    /// Samples this track; components the file does not store fall back to the given bind values.
    public void Sample(float frame, bool euler, Vector3 bindS, Quaternion bindR, Vector3 bindT, out Vector3 s, out Quaternion r, out Vector3 t)
    {
        s = HasScale ? new Vector3(Value(0, frame, bindS.X), Value(1, frame, bindS.Y), Value(2, frame, bindS.Z)) : bindS;
        t = HasTranslation ? new Vector3(Value(3, frame, bindT.X), Value(4, frame, bindT.Y), Value(5, frame, bindT.Z)) : bindT;
        if (!HasRotation) { r = bindR; return; }
        if (euler && QuaternionRotation)
        {
            if (_turn != null) { r = Quaternion.Normalize(Turn(frame)); return; }
            var q = new Quaternion(HasBase[6] ? Base[6] : bindR.X, HasBase[7] ? Base[7] : bindR.Y, HasBase[8] ? Base[8] : bindR.Z, HasBase[9] ? Base[9] : bindR.W);
            float l = q.Length();
            r = l > 1e-8f ? Quaternion.Multiply(q, 1f / l) : bindR;
        }
        else if (euler)
            r = BfresMath.FromEulerXYZ(Value(6, frame, 0), Value(7, frame, 0), Value(8, frame, 0));
        else
        {
            var q = new Quaternion(Value(6, frame, bindR.X), Value(7, frame, bindR.Y), Value(8, frame, bindR.Z), Value(9, frame, bindR.W));
            float l = q.Length();
            r = l > 1e-8f ? Quaternion.Multiply(q, 1f / l) : bindR;
        }
    }
}

/// A skeletal animation (FSKA) ready to be sampled onto a <see cref="Pose"/>.
/// Metadata (name, frames, loop, bone names) is read immediately; curves are compiled on the first sample.
public sealed class SkeletalClip
{
    // where its curves are read from: the file as stored, or the loader's copy
    readonly SkeletalAnim? _anim;
    FskaClip? _stored;
    readonly RawCurveReader? _raw;
    readonly int _index;
    BoneTrack[]? _tracks;
    readonly string[] _boneNames;

    public string Name { get; }
    public int FrameCount { get; }
    public bool Loop { get; }
    public bool Euler { get; }
    /// Raw rotation mode bits (FlagsRotate & 0x7000) as stored.
    public uint RotationMode { get; }
    public bool Baked { get; }
    public IReadOnlyList<string> BoneNames => _boneNames;

    /// <param name="index">its place among the file's skeletal animations</param>
    public SkeletalClip(SkeletalAnim anim, RawCurveReader? raw = null, int index = -1)
    {
        _anim = anim;
        _raw = raw; _index = index;
        Name = anim.Name ?? "";
        FrameCount = anim.FrameCount;
        Loop = anim.Loop;
        Baked = anim.Baked;
        // Rotation mode bits 0x7000: 0 = quaternion, 0x1000 = Euler XYZ. OoT (newer BFRES) stores 0x2000 on every
        // skeletal anim, and its data is Euler XYZ radians with W = 1, so any non-zero mode is treated as Euler.
        // (Switch Toolbox only tests == EulerXYZ and would read these as quaternions.)
        RotationMode = (uint)anim.FlagsRotate;
        Euler = RotationMode != (uint)SkeletalAnimFlagsRotate.Quaternion;
        _boneNames = (anim.BoneAnims ?? []).Select(b => b.Name ?? "").ToArray();
    }

    /// The clip as the file stores it, every curve one <see cref="CurveTrack.Stored"/> takes.
    internal SkeletalClip(FskaClip clip, RawCurveReader raw, int index)
    {
        _stored = clip;
        _raw = raw; _index = index;
        Name = clip.Name;
        FrameCount = clip.FrameCount;
        Loop = clip.Loop;
        Baked = (clip.Flags & 1) != 0;
        RotationMode = clip.Flags & 0x7000;
        Euler = RotationMode != (uint)SkeletalAnimFlagsRotate.Quaternion;
        _boneNames = clip.Bones.Select(b => b.Name).ToArray();
    }

    /// Compiled per bone tracks, in the clip's bone order (same order as <see cref="BoneNames"/>).
    public IReadOnlyList<BoneTrack> Tracks
    {
        get
        {
            if (_tracks == null)
            {
                if (_released) throw new InvalidOperationException($"{Name}: its curves were let go of");
                var t = new BoneTrack[_boneNames.Length];
                for (int i = 0; i < t.Length; i++) t[i] = _stored != null ? new BoneTrack(_stored.Bones[i], _raw!, _index, i) : new BoneTrack(_anim!.BoneAnims[i], _raw, _index, i);
                _tracks = t;
            }
            return _tracks;
        }
    }

    /// Lets go of the clip's curves, for a caller that is done with it and still holds the archive: unpacked, the clips of a
    /// set take about ten times the file. Its name, length and bones stay; it can't be sampled any more.
    internal void Release()
    {
        _tracks = null;
        _stored = null;
        foreach (var b in _anim?.BoneAnims ?? []) b.Curves = null;
        _released = true;
    }
    bool _released;

    public int TrackIndex(string boneName) => Array.IndexOf(_boneNames, boneName);

    /// Maps any time value onto the clip: looping clips wrap into [0, FrameCount), others clamp to [0, FrameCount].
    /// Exactly FrameCount stays the clip's own last key, looping or not: a run's Root is a whole cycle ahead there, and
    /// copies baked with the first frame in its place threw the player forward on every loop.
    public float WrapFrame(float frame)
    {
        if (float.IsNaN(frame)) return 0;
        if (FrameCount <= 0) return 0;
        if (frame == FrameCount) return frame;
        if (Loop) { float r = frame % FrameCount; return r < 0 ? r + FrameCount : r; }
        return Math.Clamp(frame, 0, FrameCount);
    }

    /// Writes the local S/R/T of every bound bone into <paramref name="pose"/> (indexed like the binding's target model).
    /// Unbound bones are not touched; start from <see cref="Pose.Bind"/> (or call <see cref="ClipBinding.ResetUnbound"/>)
    /// so they stay at bind.
    public void Sample(float frame, Pose pose, ClipBinding binding)
    {
        if (!ReferenceEquals(binding.Clip, this)) throw new ArgumentException("The binding was made for a different clip.", nameof(binding));
        float f = WrapFrame(frame);
        var tracks = Tracks;
        var target = binding.Target;
        var entries = binding.Entries;
        for (int j = 0; j < entries.Length; j++)
        {
            ref readonly var e = ref entries[j];
            if (e.TargetBone < 0) continue;
            var tb = target.Bones[e.TargetBone];
            tracks[j].Sample(f, Euler, e.FallbackScale, e.FallbackRotation, e.FallbackTranslation, out var s, out var r, out var t);
            if (binding.TrackRotation != null) binding.TrackRotation[j] = r;
            switch (e.Mode)
            {
                case BindMode.Full:
                    pose.Scale[e.TargetBone] = s; pose.Rotation[e.TargetBone] = r; pose.Translation[e.TargetBone] = t;
                    break;
                case BindMode.RotationOnly:
                    pose.Scale[e.TargetBone] = tb.Scale; pose.Rotation[e.TargetBone] = r; pose.Translation[e.TargetBone] = tb.Translation;
                    break;
                case BindMode.ScaledTranslation:
                    pose.Scale[e.TargetBone] = tb.Scale; pose.Rotation[e.TargetBone] = r; pose.Translation[e.TargetBone] = t * binding.HeightRatio;
                    break;
                case BindMode.DeltaTranslation:
                    pose.Scale[e.TargetBone] = tb.Scale; pose.Rotation[e.TargetBone] = r;
                    pose.Translation[e.TargetBone] = tb.Translation + (t - e.SourceBindTranslation) * binding.HeightRatio;
                    break;
            }
        }
        // another skeleton: rotations become changes from each skeleton's own rest pose (no exaggerated arms)
        if (binding.RetargetsInWorldSpace) binding.ApplyWorldRetarget(pose);
    }

    /// Convenience: a fresh bind pose of the binding's target with this clip sampled onto it.
    public Pose SamplePose(float frame, ClipBinding binding)
    {
        var p = Pose.Bind(binding.Target);
        Sample(frame, p, binding);
        return p;
    }
}
