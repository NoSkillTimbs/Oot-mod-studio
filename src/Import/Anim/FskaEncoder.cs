using System.Buffers.Binary;
using System.Numerics;

namespace OotModStudio.Import.Anim;

/// Turns per-frame bone transforms into an FSKA in the game's own encoding: Euler XYZ rotations (rotation mode
/// 0x1000, W = 1 in the base data), value-keyed Hermite curves (flags 0x4805: s16 frames in 1/32 frame steps,
/// u16 quantized values and slopes), keys reduced to what the motion needs.
public static class FskaEncoder
{
    public sealed class Options
    {
        public float RotationTolerance { get; set; } = 0.0015f;    // radians (~0.09°)
        public float TranslationTolerance { get; set; } = 0.0005f; // metres
        public bool Loop { get; set; }
        /// Clips longer than <see cref="MaxFrames"/> are written with float key frames (frame type 0, as the game's
        /// own long cutscene clips) instead of being refused. Off by default: imports keep their 1023-frame limit.
        public bool AllowLongClips { get; set; }
        /// Tracks without segment scale compensation, so a scale on a bone carries down to the bones under it (cutscene
        /// clips sized to the model they were made for: <see cref="Swap.CutsceneRetarget.Bake"/>).
        public bool NoSegmentScaleCompensate { get; set; }
    }

    public const int MaxFrames = 1023;   // s16 frames at 1/32 frame: 1023.97

    /// <paramref name="template"/>: a clip of the same archive; its flags, bone list/order and per-bone constants
    /// (segment scale compensate, begin offsets) are followed. Without it every skeleton bone is written.
    public static FskaClip Encode(RetargetResult r, string name, FskaClip? template, Options? o = null)
    {
        o ??= new Options();
        bool floatFrames = r.FrameCount > MaxFrames && o.AllowLongClips;
        if (r.FrameCount > MaxFrames && !floatFrames) throw new ArgumentException($"The clip is {r.FrameCount} frames; the game's curve format holds at most {MaxFrames} (34 s at 30 fps). Trim it first.");
        var target = r.Target;
        var clip = new FskaClip { Name = name, Path = template?.Path ?? "", Flags = template != null ? template.Flags : 0x1204, FrameCount = Math.Max(1, r.FrameCount) };
        clip.Loop = o.Loop;
        if ((clip.Flags & 0x7000) != 0x1000) clip.Flags = (clip.Flags & ~0x7000u) | 0x1000;   // always Euler XYZ (the template may be a quaternion cutscene clip)

        var order = template != null ? template.Bones.Select(b => b.Name).Where(n => target.Bone(n) >= 0).ToList() : target.Bones.Select(b => b.Name).ToList();
        foreach (var b in target.Bones) if (r.Driven[target.Bone(b.Name)] && !order.Contains(b.Name)) order.Add(b.Name);
        int nf = r.FrameCount + 1;
        // per frame values of one bone: rotation as continuous Euler XYZ, translation (written whole for every bone)
        var ex = new float[nf]; var ey = new float[nf]; var ez = new float[nf];
        var tx = new float[nf]; var ty = new float[nf]; var tz = new float[nf];
        var slope = new float[nf];
        foreach (var bn in order)
        {
            int ti = target.Bone(bn);
            var tb = target.Bones[ti];
            var tplBone = template?.Bones.FirstOrDefault(x => x.Name == bn);
            var fb = new FskaBone
            {
                Name = bn,
                BeginRotate = tplBone?.BeginRotate ?? 3, BeginTranslate = tplBone?.BeginTranslate ?? 6, BeginBaseTranslate = tplBone?.BeginBaseTranslate ?? 7,
            };
            Vector3 prev = default;
            for (int f = 0; f < nf; f++)
            {
                var q = r.Driven[ti] ? r.Rotation[f][ti] : tb.Rotation;
                var e = ToEulerXYZ(q, f == 0 ? (Vector3?)null : prev);
                prev = e;
                ex[f] = e.X; ey[f] = e.Y; ez[f] = e.Z;
                var t = r.Driven[ti] ? r.Translation[f][ti] : tb.Translation;
                tx[f] = t.X; ty[f] = t.Y; tz[f] = t.Z;
            }
            var s = r.BaseScale?[ti] ?? tb.Scale;
            fb.Base = [s.X, s.Y, s.Z, ex[0], ey[0], ez[0], 1, tx[0], ty[0], tz[0]];
            uint flags = FskaBone.BaseScale | FskaBone.BaseRotate | FskaBone.BaseTranslate;
            void Channel(uint target32, float[] v, float tol)
            {
                if (Range(v) <= tol * 0.25f) return;
                fb.Curves.Add(MakeCurve(target32, v, tol, r.FrameCount, floatFrames, slope));
                flags |= FskaBone.CurveBit(target32);
            }
            Channel(16, tx, o.TranslationTolerance); Channel(20, ty, o.TranslationTolerance); Channel(24, tz, o.TranslationTolerance);
            Channel(32, ex, o.RotationTolerance); Channel(36, ey, o.RotationTolerance); Channel(40, ez, o.RotationTolerance);
            fb.Curves.Sort((a, b) => a.Target.CompareTo(b.Target));
            // transform flags as the toolchain sets them from the base values
            if (s == Vector3.One) flags |= FskaBone.ScaleOne;
            if (ex[0] == 0 && ey[0] == 0 && ez[0] == 0 && (flags & 0x1E00) == 0) flags |= FskaBone.RotateZero;
            if (tx[0] == 0 && ty[0] == 0 && tz[0] == 0 && (flags & 0xE000) == 0) flags |= FskaBone.TranslateZero;
            if (tplBone != null && !o.NoSegmentScaleCompensate) flags |= tplBone.Flags & FskaBone.SegmentScaleCompensate;
            fb.Flags = flags;
            clip.Bones.Add(fb);
        }
        clip.BindIndices = Enumerable.Repeat((ushort)0xFFFF, clip.Bones.Count).ToArray();
        clip.Finish();
        return clip;
    }

    static float Range(float[] v) { float lo = v.Min(), hi = v.Max(); return hi - lo; }

    /// BFRES Euler XYZ (the inverse of BfresMath.FromEulerXYZ: q = qz · qy · qx), choosing among the two equivalent
    /// solutions and 2π turns the one closest to <paramref name="near"/> so curves don't jump.
    public static Vector3 ToEulerXYZ(Quaternion q, Vector3? near = null)
    {
        q = Quaternion.Normalize(q);
        float x = q.X, y = q.Y, z = q.Z, w = q.W;
        float r00 = 1 - 2 * (y * y + z * z), r10 = 2 * (x * y + w * z), r20 = 2 * (x * z - w * y);
        float r21 = 2 * (y * z + w * x), r22 = 1 - 2 * (x * x + y * y);
        float ry = MathF.Asin(Math.Clamp(-r20, -1f, 1f));
        float rx, rz;
        if (MathF.Abs(r20) < 0.999999f) { rx = MathF.Atan2(r21, r22); rz = MathF.Atan2(r10, r00); }
        else
        {
            // gimbal lock: put it all in X
            rz = 0;
            rx = MathF.Atan2(2 * (x * w - y * z), 1 - 2 * (x * x + z * z));
        }
        var a = new Vector3(rx, ry, rz);
        if (near is not { } n) return a;
        var b = new Vector3(rx + MathF.PI, MathF.PI - ry, rz + MathF.PI);
        a = Unwrap(a, n); b = Unwrap(b, n);
        return Vector3.DistanceSquared(a, n) <= Vector3.DistanceSquared(b, n) ? a : b;
    }

    static Vector3 Unwrap(Vector3 v, Vector3 n) => new(U(v.X, n.X), U(v.Y, n.Y), U(v.Z, n.Z));
    static float U(float v, float n) { const float T = MathF.PI * 2; while (v - n > MathF.PI) v -= T; while (v - n < -MathF.PI) v += T; return v; }

    /// A value-keyed Hermite curve (flags 0x4805) through the frame values, with keys added until it stays within
    /// <paramref name="tol"/> of every frame.
    /// <param name="slopes">room for the slopes (as long as <paramref name="v"/>), when the caller makes many curves</param>
    /// <param name="floatFrames">key frames as f32 (flags 0x4804) instead of s16 1/32-frame steps (0x4805), for clips
    /// longer than <see cref="MaxFrames"/></param>
    public static FskaCurve MakeCurve(uint target, float[] v, float tol, int frameCount, bool floatFrames = false, float[]? slopes = null)
    {
        int n = v.Length;
        var slope = slopes?.Length == n ? slopes : new float[n];
        for (int i = 0; i < n; i++)
            slope[i] = n == 1 ? 0 : i == 0 ? v[1] - v[0] : i == n - 1 ? v[n - 1] - v[n - 2] : (v[i + 1] - v[i - 1]) * 0.5f;
        var keys = new List<int> { 0 }; if (n > 1) keys.Add(n - 1);   // each is found once: a split lies strictly between its ends
        var stack = new Stack<(int, int)>();
        stack.Push((0, n - 1));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            if (b - a < 2) continue;
            int worst = -1; float err = tol;
            for (int f = a + 1; f < b; f++)
            {
                float e = MathF.Abs(Hermite(v[a], slope[a], v[b], slope[b], b - a, f - a) - v[f]);
                if (e > err) { err = e; worst = f; }
            }
            if (worst < 0) continue;
            keys.Add(worst);
            stack.Push((a, worst)); stack.Push((worst, b));
        }
        keys.Sort();
        var k = keys.ToArray();
        float lo = k.Min(i => v[i]), hi = k.Max(i => v[i]);
        float slo = k.Min(i => slope[i]), shi = k.Max(i => slope[i]);
        float qs = hi > lo ? (hi - lo) / 65535f : 0, ss = shi > slo ? (shi - slo) / 65535f : 0;
        var frames = new byte[k.Length * (floatFrames ? 4 : 2)];
        var data = new byte[8 + k.Length * 4];
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(0), ss);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(4), slo);
        for (int i = 0; i < k.Length; i++)
        {
            if (floatFrames) BinaryPrimitives.WriteSingleLittleEndian(frames.AsSpan(i * 4), k[i]);
            else BinaryPrimitives.WriteInt16LittleEndian(frames.AsSpan(i * 2), (short)(k[i] * 32));
            ushort qv = qs > 0 ? (ushort)Math.Clamp(MathF.Round((v[k[i]] - lo) / qs), 0, 65535) : (ushort)0;
            ushort qd = ss > 0 ? (ushort)Math.Clamp(MathF.Round((slope[k[i]] - slo) / ss), 0, 65535) : (ushort)0;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8 + i * 4), qv);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8 + i * 4 + 2), qd);
        }
        return new FskaCurve
        {
            Flags = (ushort)(floatFrames ? 0x4804 : 0x4805), Target = target, Count = k.Length, Start = 0, End = frameCount, Scale = 0, Offset = qs, Delta = lo,
            FrameData = frames, KeyData = data,
        };
    }

    /// Cubic Hermite between two keys with per-frame slopes (what the game evaluates for value-keyed curves).
    public static float Hermite(float v0, float s0, float v1, float s1, float span, float t)
    {
        float u = t / span, m0 = s0 * span, m1 = s1 * span;
        float u2 = u * u, u3 = u2 * u;
        return (2 * u3 - 3 * u2 + 1) * v0 + (u3 - 2 * u2 + u) * m0 + (-2 * u3 + 3 * u2) * v1 + (u3 - u2) * m1;
    }
}
