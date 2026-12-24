using System.Buffers.Binary;
using OotModStudio.Import.Anim;
using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Preview.Animation;

/// How a <see cref="CurveTrack"/> interpolates between keys.
public enum CurveInterpolation { Cubic, Linear, Step, Bool }

/// A BFRES animation curve compiled for fast evaluation.
///
/// Syroot converts every curve to the legacy layout on load, and this track evaluates that layout:
/// <list type="bullet">
/// <item>Cubic (incl. the value keyed Hermite curves of newer files, which Syroot turns into coefficients):
///   value = (c0 + c1 t + c2 t^2 + c3 t^3) * Scale + Offset, with t = (f - f[i]) / (f[i+1] - f[i]).</item>
/// <item>Linear (and BakedFloat / value keyed step float): value = (k0 + k1 t) * Scale + Offset.</item>
/// <item>StepInt / BakedInt: value = k0 + Offset (integer), held until the next key.</item>
/// <item>StepBool / BakedBool: the key's bit, held until the next key.</item>
/// </list>
/// Keys may share a frame (value keyed curves encode jumps that way): the last key at or before the frame wins,
/// which is what Switch Toolbox does as well. Frames outside the keyed range follow the curve's pre/post wrap mode
/// (every vanilla OoT curve uses Clamp).
public sealed class CurveTrack
{
    readonly float[] _frames;
    readonly float[] _c0, _c1, _c2, _c3;   // per key coefficients, already multiplied by Scale (c0 also has Offset)
    readonly bool[]? _bools;

    public CurveInterpolation Interpolation { get; }
    public uint Target { get; }               // AnimDataOffset
    public int KeyCount => _frames.Length;
    public WrapMode PreWrap { get; }
    public WrapMode PostWrap { get; }
    public ushort SourceFlags { get; }
    /// True when the key values were re-read from the file because Syroot decoded quantized values as signed.
    public bool RawCorrected { get; }

    public IReadOnlyList<float> Frames => _frames;

    CurveTrack(CurveInterpolation interp, uint target, float[] frames, float[] c0, float[] c1, float[] c2, float[] c3, bool[]? bools,
               WrapMode pre, WrapMode post, ushort sourceFlags, bool corrected)
    {
        Interpolation = interp; Target = target; _frames = frames; _c0 = c0; _c1 = c1; _c2 = c2; _c3 = c3; _bools = bools;
        PreWrap = pre; PostWrap = post; SourceFlags = sourceFlags; RawCorrected = corrected;
    }

    /// Compiles a Syroot curve. <paramref name="raw"/> (the decompressed file the curve came from) lets quantized,
    /// value keyed step/linear curves be re-decoded with unsigned quanta (see <see cref="RawCurveReader"/>).
    public static CurveTrack FromCurve(AnimCurve c, RawCurveReader? raw = null)
    {
        int n = c.Frames?.Length ?? 0;
        var frames = n > 0 ? (float[])c.Frames!.Clone() : [];
        float scale = c.Scale == 0 ? 1 : c.Scale;
        var pre = c.PreWrap; var post = c.PostWrap;
        // only a cubic curve has all four: the others keep the first two
        bool cubic = c.CurveType is not (AnimCurveType.StepBool or AnimCurveType.BakedBool or AnimCurveType.StepInt or AnimCurveType.BakedInt or AnimCurveType.Linear or AnimCurveType.BakedFloat);
        var c0 = new float[n]; var c1 = new float[n]; float[] c2 = cubic ? new float[n] : [], c3 = cubic ? new float[n] : [];
        var keys = c.Keys;
        int rows = keys?.GetLength(0) ?? 0, cols = keys?.GetLength(1) ?? 0;
        float K(int i, int j) => i < rows && j < cols ? keys![i, j] : 0f;

        switch (c.CurveType)
        {
            case AnimCurveType.StepBool:
            case AnimCurveType.BakedBool:
            {
                var bools = new bool[n];
                var src = c.KeyStepBoolData ?? [];
                for (int i = 0; i < n; i++) bools[i] = i < src.Length && src[i];
                return new CurveTrack(CurveInterpolation.Bool, c.AnimDataOffset, frames, c0, c1, c2, c3, bools, pre, post, c.SourceFlags, false);
            }
            case AnimCurveType.StepInt:
            case AnimCurveType.BakedInt:
            {
                var fixedVals = raw?.Requantize(c);
                int off = c.Offset.Int32;
                for (int i = 0; i < n; i++) c0[i] = fixedVals != null ? fixedVals[i] : K(i, 0) + off;
                return new CurveTrack(CurveInterpolation.Step, c.AnimDataOffset, frames, c0, c1, c2, c3, null, pre, post, c.SourceFlags, fixedVals != null);
            }
            case AnimCurveType.Linear:
            case AnimCurveType.BakedFloat:
            {
                var fixedVals = raw?.Requantize(c);
                float off = c.Offset.Single;
                if (fixedVals != null)
                {
                    // Value keyed linear: k1 is the step to the next key; step float holds the value (k1 = 0).
                    bool linear = (c.SourceFlags & 0x70) == 0x10;
                    for (int i = 0; i < n; i++) { c0[i] = fixedVals[i]; c1[i] = linear && i + 1 < n ? fixedVals[i + 1] - fixedVals[i] : 0; }
                }
                else
                    for (int i = 0; i < n; i++) { c0[i] = K(i, 0) * scale + off; c1[i] = K(i, 1) * scale; }
                return new CurveTrack(CurveInterpolation.Linear, c.AnimDataOffset, frames, c0, c1, c2, c3, null, pre, post, c.SourceFlags, fixedVals != null);
            }
            default:
            {
                float off = c.Offset.Single;
                for (int i = 0; i < n; i++) { c0[i] = K(i, 0) * scale + off; c1[i] = K(i, 1) * scale; c2[i] = K(i, 2) * scale; c3[i] = K(i, 3) * scale; }
                return new CurveTrack(CurveInterpolation.Cubic, c.AnimDataOffset, frames, c0, c1, c2, c3, null, pre, post, c.SourceFlags, false);
            }
        }
    }

    /// A curve as the file stores it, when it is the kind the game's skeletal clips are made of (value keyed Hermite,
    /// <see cref="Stored"/>): the same values, to the bit, as <see cref="FromCurve"/> gives for the loader's.
    internal static CurveTrack FromStored(FskaCurve c)
    {
        int n = c.Count;
        var frames = new float[n];
        var fd = c.FrameData.AsSpan(); var kd = c.KeyData.AsSpan();
        bool scaled = (c.Flags & 0x400) != 0;
        for (int i = 0; i < n; i++)
            frames[i] = (c.Flags & 3) switch
            {
                0 => BinaryPrimitives.ReadSingleLittleEndian(fd[(i * 4)..]),
                1 => scaled ? BinaryPrimitives.ReadUInt16LittleEndian(fd[(i * 2)..]) * c.Scale : BinaryPrimitives.ReadInt16LittleEndian(fd[(i * 2)..]) / 32f,
                _ => scaled ? fd[i] * c.Scale : fd[i],
            };
        var v = new float[n]; var s = new float[n];
        float slopeScale = c.KeyType != 0 ? BinaryPrimitives.ReadSingleLittleEndian(kd) : 0, slopeOffset = c.KeyType != 0 ? BinaryPrimitives.ReadSingleLittleEndian(kd[4..]) : 0;
        for (int i = 0; i < n; i++)
            (v[i], s[i]) = c.KeyType switch
            {
                0 => (BinaryPrimitives.ReadSingleLittleEndian(kd[(i * 8)..]), BinaryPrimitives.ReadSingleLittleEndian(kd[(i * 8 + 4)..])),
                1 => (BinaryPrimitives.ReadUInt16LittleEndian(kd[(8 + i * 4)..]) * c.Offset + c.Delta, BinaryPrimitives.ReadUInt16LittleEndian(kd[(8 + i * 4 + 2)..]) * slopeScale + slopeOffset),
                _ => (kd[8 + i * 2] * c.Offset + c.Delta, kd[8 + i * 2 + 1] * slopeScale + slopeOffset),
            };
        var c0 = new float[n]; var c1 = new float[n]; var c2 = new float[n]; var c3 = new float[n];
        for (int i = 0; i < n; i++)
        {
            c0[i] = v[i] + 0f;
            if (i + 1 >= n) continue;
            float span = frames[i + 1] - frames[i];
            if (span <= 0f) continue;
            float a = s[i] * span, b = s[i + 1] * span;
            c1[i] = a; c2[i] = 3f * (v[i + 1] - v[i]) - 2f * a - b; c3[i] = 2f * (v[i] - v[i + 1]) + a + b;
        }
        return new CurveTrack(CurveInterpolation.Cubic, c.Target, frames, c0, c1, c2, c3, null, (WrapMode)((c.Flags >> 8) & 3), (WrapMode)((c.Flags >> 12) & 3), c.Flags, false);
    }

    /// <see cref="FromStored"/> reads this curve.
    internal static bool Stored(FskaCurve c) => (c.Flags & 0x4000) != 0 && c.CurveType == 0;

    /// Value at <paramref name="frame"/> (bool curves return 0 or 1).
    public float Evaluate(float frame)
    {
        int n = _frames.Length;
        if (n == 0) return 0;
        if (n == 1) return _bools != null ? (_bools[0] ? 1 : 0) : _c0[0];
        frame = Wrap(frame);
        int i = Segment(frame);
        if (_bools != null) return _bools[i] ? 1 : 0;
        if (i >= n - 1 || Interpolation == CurveInterpolation.Step) return _c0[i];
        float span = _frames[i + 1] - _frames[i];
        float t = span > 0 ? (frame - _frames[i]) / span : 0;
        if (t < 0) t = 0;
        return Interpolation == CurveInterpolation.Linear
            ? _c0[i] + _c1[i] * t
            : ((_c3[i] * t + _c2[i]) * t + _c1[i]) * t + _c0[i];
    }

    public bool EvaluateBool(float frame) => Evaluate(frame) >= 0.5f;

    /// The key index whose segment contains the frame: the last key with Frames[i] &lt;= frame (0 before the first key).
    int Segment(float frame)
    {
        int lo = 0, hi = _frames.Length - 1;
        if (frame < _frames[0]) return 0;
        if (frame >= _frames[hi]) return hi;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (_frames[mid] <= frame) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    float Wrap(float frame)
    {
        float a = _frames[0], b = _frames[^1], len = b - a;
        if (len <= 0) return a;
        if (frame < a) return Apply(PreWrap, frame);
        if (frame > b) return Apply(PostWrap, frame);
        return frame;

        float Apply(WrapMode mode, float f)
        {
            switch (mode)
            {
                case WrapMode.Repeat:
                case WrapMode.RelativeRepeat:   // the relative offset is not applied (no vanilla curve uses it)
                    return a + Mod(f - a, len);
                case WrapMode.Mirror:
                {
                    float m = Mod(f - a, 2 * len);
                    return a + (m <= len ? m : 2 * len - m);
                }
                default:
                    return f < a ? a : b;
            }
        }
    }

    static float Mod(float x, float m) { float r = x % m; return r < 0 ? r + m : r; }
}
