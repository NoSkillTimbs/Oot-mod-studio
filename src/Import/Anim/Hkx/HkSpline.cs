using System.Buffers.Binary;
using System.Numerics;

namespace OotModStudio.Import.Anim.Hkx;

/// Decoder for hkaSplineCompressedAnimation (Havok 2010; the format nearly all Skyrim animations use).
///
/// The animation is split into blocks of up to maxFramesPerBlock frames (neighbouring blocks share their boundary
/// frame, so block b starts at frame b·(maxFramesPerBlock−1)). Each block (at blockOffsets[b] in data) holds:
///  * per transform track 4 mask bytes: quantization (bits 0-1 position: 0 = 8-bit, 1 = 16-bit; bits 2-5 rotation:
///    0 POLAR32, 1 THREECOMP40, 2 THREECOMP48, 3 THREECOMP24, 4 STRAIGHT16, 5 uncompressed; bits 6-7 scale), then
///    position, rotation and scale flags (bits 0-3 static x/y/z/w, bits 4-7 spline x/y/z/w); then a byte per float
///    track; the masks take maskAndQuantizationSize bytes;
///  * then per track: position, rotation, scale. A vector with any spline axis: u16 control point count − 1 (n),
///    u8 degree, n+degree+2 knot bytes (in frames), align 4, per axis (min, max) floats if spline or one float if
///    static, then n+1 points of the spline axes quantized to 8/16 bits, align 4. Otherwise only the static floats.
///    A rotation spline: n, degree, knots, align to the quantization's alignment, n+1 packed quaternions; a static
///    rotation: align, one packed quaternion; then align 4.
/// Alignment is relative to the block start. Splines are clamped B-splines evaluated with de Boor's algorithm,
/// quaternions component-wise then normalised.
public sealed class HkSpline
{
    public enum RotQuant { Polar32 = 0, ThreeComp40 = 1, ThreeComp48 = 2, ThreeComp24 = 3, Straight16 = 4, Uncompressed = 5 }
    static readonly int[] RotSize = [4, 5, 6, 3, 2, 16];
    static readonly int[] RotAlign = [4, 1, 2, 1, 2, 4];

    sealed class VecCurve
    {
        public int Degree;
        public byte[]? Knots;
        public Vector4[]? Points;
        public Vector3 Const;
        public Vector3 Eval(float t) => Knots == null ? Const : AsV3(DeBoor(Knots, Degree, Points!, t));
    }
    sealed class QuatCurve
    {
        public int Degree;
        public byte[]? Knots;
        public Vector4[]? Points;
        public Quaternion Const = Quaternion.Identity;
        public Quaternion Eval(float t)
        {
            if (Knots == null) return Const;
            var v = DeBoor(Knots, Degree, Points!, t);
            var q = new Quaternion(v.X, v.Y, v.Z, v.W);
            float l = q.Length();
            return l > 1e-12f ? Quaternion.Multiply(q, 1f / l) : Quaternion.Identity;
        }
    }
    sealed record Track(VecCurve Pos, QuatCurve Rot, VecCurve Scale);

    public int Frames { get; }
    public int Tracks { get; }
    public int FloatTracks { get; }
    public int Blocks { get; }
    public int MaxFramesPerBlock { get; }
    public float FrameDuration { get; }
    /// Rotation quantizations used (for the info listing).
    public SortedSet<RotQuant> RotationKinds { get; } = [];
    public int PositionSplines { get; private set; }
    public int RotationSplines { get; private set; }
    public int ScaleSplines { get; private set; }
    /// Blocks whose parsed size didn't match the next offset (should be 0; a non-zero count means a layout mismatch).
    public List<string> Warnings { get; } = [];
    readonly Track[][] _blocks;

    public HkSpline(HkNode anim)
    {
        Frames = anim.Int("numFrames");
        Blocks = anim.Int("numBlocks");
        MaxFramesPerBlock = anim.Int("maxFramesPerBlock");
        Tracks = anim.Int("numberOfTransformTracks");
        FloatTracks = anim.Int("numberOfFloatTracks");
        FrameDuration = anim.Real("frameDuration");
        int maskSize = anim.Int("maskAndQuantizationSize");
        var blockOffsets = anim.U32Array("blockOffsets");
        var floatBlockOffsets = anim.U32Array("floatBlockOffsets");
        var data = anim.U8Array("data");
        if (anim.Int("endian") != 0) throw new NotSupportedException("big-endian spline data isn't supported");
        if (Frames <= 0 || Blocks <= 0 || MaxFramesPerBlock < 2) throw new InvalidDataException($"bad spline header (frames {Frames}, blocks {Blocks}, frames per block {MaxFramesPerBlock})");
        if (blockOffsets.Length < Blocks) throw new InvalidDataException($"{Blocks} blocks but {blockOffsets.Length} block offsets");
        if (Tracks < 0 || Tracks > 4096) throw new InvalidDataException($"bad track count {Tracks}");
        _blocks = new Track[Blocks][];
        for (int b = 0; b < Blocks; b++)
        {
            int bs = (int)blockOffsets[b];
            var r = new Reader(data, bs);
            if (bs + Tracks * 4 > data.Length) throw new InvalidDataException($"block {b} masks run past the data");
            var masks = new (byte Q, byte P, byte R, byte S)[Tracks];
            for (int t = 0; t < Tracks; t++) masks[t] = (data[bs + 4 * t], data[bs + 4 * t + 1], data[bs + 4 * t + 2], data[bs + 4 * t + 3]);
            r.P = bs + Math.Max(maskSize, Tracks * 4 + FloatTracks);
            r.Align(4);
            var tracks = new Track[Tracks];
            for (int t = 0; t < Tracks; t++)
            {
                var m = masks[t];
                var pos = ReadVec(r, m.Q & 3, m.P, Vector3.Zero);
                var rot = ReadQuat(r, (m.Q >> 2) & 0xF, m.R);
                var scl = ReadVec(r, (m.Q >> 6) & 3, m.S, Vector3.One);
                if (pos.Knots != null) PositionSplines++;
                if (rot.Knots != null) RotationSplines++;
                if (scl.Knots != null) ScaleSplines++;
                tracks[t] = new Track(pos, rot, scl);
            }
            _blocks[b] = tracks;
            // the transform data must end where the float data (or the next block) starts, give or take padding
            int end = r.P - bs;
            int? expect = b < floatBlockOffsets.Length && FloatTracks > 0 ? (int)floatBlockOffsets[b]
                        : b + 1 < Blocks ? (int)blockOffsets[b + 1] - bs
                        : b < floatBlockOffsets.Length ? (int)floatBlockOffsets[b] : data.Length - bs;
            if (expect is int e && (end > e || e - end >= 16)) Warnings.Add($"block {b}: transform data ends at {end}, expected {e}");
        }
    }

    sealed class Reader(byte[] d, int blockStart)
    {
        public int P;
        public byte U8() { Check(1); return d[P++]; }
        public int U16() { Check(2); int v = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(P)); P += 2; return v; }
        public float F32() { Check(4); float v = BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(P)); P += 4; return v; }
        public ReadOnlySpan<byte> Bytes(int n) { Check(n); var s = d.AsSpan(P, n); P += n; return s; }
        public void Align(int a) { int rel = P - blockStart; int pad = (a - rel % a) % a; P += pad; }
        void Check(int n) { if (P < 0 || P + n > d.Length) throw new InvalidDataException("spline data runs past the end of the block data"); }
    }

    static VecCurve ReadVec(Reader r, int quant, byte mask, Vector3 dflt)
    {
        var c = new VecCurve { Const = dflt };
        if ((mask & 0x70) != 0)
        {
            int n = r.U16(), deg = r.U8();
            c.Knots = r.Bytes(n + deg + 2).ToArray();
            c.Degree = deg;
            r.Align(4);
            Span<float> mn = [dflt.X, dflt.Y, dflt.Z], mx = [dflt.X, dflt.Y, dflt.Z], st = [dflt.X, dflt.Y, dflt.Z];
            for (int a = 0; a < 3; a++)
            {
                if ((mask & (0x10 << a)) != 0) { mn[a] = r.F32(); mx[a] = r.F32(); }
                else if ((mask & (1 << a)) != 0) st[a] = r.F32();
            }
            var pts = new Vector4[n + 1];
            float scale = quant == 0 ? 1f / 255f : 1f / 65535f;
            for (int i = 0; i <= n; i++)
            {
                Span<float> v = [st[0], st[1], st[2]];
                for (int a = 0; a < 3; a++)
                    if ((mask & (0x10 << a)) != 0)
                    {
                        int raw = quant == 0 ? r.U8() : r.U16();
                        v[a] = mn[a] + (mx[a] - mn[a]) * (raw * scale);
                    }
                pts[i] = new Vector4(v[0], v[1], v[2], 0);
            }
            c.Points = pts;
            r.Align(4);
        }
        else
        {
            Span<float> v = [dflt.X, dflt.Y, dflt.Z];
            for (int a = 0; a < 3; a++) if ((mask & (1 << a)) != 0) v[a] = r.F32();
            c.Const = new Vector3(v[0], v[1], v[2]);
        }
        return c;
    }

    QuatCurve ReadQuat(Reader r, int quant, byte mask)
    {
        var c = new QuatCurve();
        if (quant > 5) throw new InvalidDataException($"unknown rotation quantization {quant}");
        if ((mask & 0xFF) != 0) RotationKinds.Add((RotQuant)quant);
        if ((mask & 0xF0) != 0)
        {
            int n = r.U16(), deg = r.U8();
            c.Knots = r.Bytes(n + deg + 2).ToArray();
            c.Degree = deg;
            r.Align(RotAlign[quant]);
            var pts = new Vector4[n + 1];
            for (int i = 0; i <= n; i++) { var q = DecodeQuat(r.Bytes(RotSize[quant]), (RotQuant)quant); pts[i] = new Vector4(q.X, q.Y, q.Z, q.W); }
            // keep neighbouring control points in the same hemisphere so the blend doesn't pass through zero
            for (int i = 1; i <= n; i++) if (Vector4.Dot(pts[i - 1], pts[i]) < 0) pts[i] = -pts[i];
            c.Points = pts;
        }
        else if ((mask & 0x0F) != 0)
        {
            r.Align(RotAlign[quant]);
            c.Const = DecodeQuat(r.Bytes(RotSize[quant]), (RotQuant)quant);
        }
        r.Align(4);
        return c;
    }

    /// Unpacks one quantized quaternion.
    public static Quaternion DecodeQuat(ReadOnlySpan<byte> b, RotQuant kind)
    {
        switch (kind)
        {
            case RotQuant.ThreeComp40:
            {
                // three 12-bit components (the three smallest, offset by 2047, scaled by 1/(2047·√2)), 2 bits: which
                // component was dropped, 1 bit: its sign
                ulong v = b[0] | (ulong)b[1] << 8 | (ulong)b[2] << 16 | (ulong)b[3] << 24 | (ulong)b[4] << 32;
                const float frac = 0.70710678f / 2047f;
                float x = ((int)(v & 0xFFF) - 2047) * frac, y = ((int)((v >> 12) & 0xFFF) - 2047) * frac, z = ((int)((v >> 24) & 0xFFF) - 2047) * frac;
                int shift = (int)((v >> 36) & 3);
                bool neg = ((v >> 38) & 1) != 0;
                return Assemble(x, y, z, shift, neg);
            }
            case RotQuant.ThreeComp48:
            {
                // three 16-bit values: 15 bits each (offset by 16383, scaled by 1/(16383·√2)); the top bits of x and y
                // give the dropped component, the top bit of z its sign
                int x = BinaryPrimitives.ReadUInt16LittleEndian(b), y = BinaryPrimitives.ReadUInt16LittleEndian(b[2..]), z = BinaryPrimitives.ReadUInt16LittleEndian(b[4..]);
                int shift = ((y >> 14) & 2) | ((x >> 15) & 1);
                bool neg = ((z >> 15) & 1) != 0;
                const float frac = 0.70710678f / 16383f;
                return Assemble(((x & 0x7FFF) - 16383) * frac, ((y & 0x7FFF) - 16383) * frac, ((z & 0x7FFF) - 16383) * frac, shift, neg);
            }
            case RotQuant.Polar32:
            {
                // 10 bits r (w = 1 − r²), 18 bits phi/theta packed on a spiral, 4 sign bits
                uint v = BinaryPrimitives.ReadUInt32LittleEndian(b);
                const float rFrac = 1f / 1023f;
                float r = ((v >> 18) & 0x3FF) * rFrac;
                r = 1f - r * r;
                float phiTheta = v & 0x3FFFF;
                float phi = MathF.Floor(MathF.Sqrt(phiTheta));
                float theta = 0;
                if (phi > 0)
                {
                    theta = MathF.PI / 4 * (phiTheta - phi * phi) / phi;
                    phi = MathF.PI / 2 / 511f * phi;
                }
                float mag = MathF.Sqrt(MathF.Max(0, 1 - r * r));
                float x = MathF.Sin(phi) * MathF.Cos(theta) * mag, y = MathF.Sin(phi) * MathF.Sin(theta) * mag, z = MathF.Cos(phi) * mag;
                if ((v & 0x10000000) != 0) x = -x;
                if ((v & 0x20000000) != 0) y = -y;
                if ((v & 0x40000000) != 0) z = -z;
                if ((v & 0x80000000) != 0) r = -r;
                return Quaternion.Normalize(new Quaternion(x, y, z, r));
            }
            case RotQuant.Uncompressed:
                return new Quaternion(BinaryPrimitives.ReadSingleLittleEndian(b), BinaryPrimitives.ReadSingleLittleEndian(b[4..]),
                                      BinaryPrimitives.ReadSingleLittleEndian(b[8..]), BinaryPrimitives.ReadSingleLittleEndian(b[12..]));
            default:
                throw new NotSupportedException($"rotation quantization {kind} isn't decoded (no reference for its bit layout)");
        }
    }

    /// Rebuilds the dropped (largest) component from the other three and puts it back at its index.
    static Quaternion Assemble(float a, float b, float c, int shift, bool neg)
    {
        float w = MathF.Sqrt(MathF.Max(0, 1 - a * a - b * b - c * c));
        if (neg) w = -w;
        Span<float> q = stackalloc float[4];
        int k = 0;
        Span<float> src = [a, b, c];
        for (int i = 0; i < 4; i++) q[i] = i == shift ? w : src[k++];
        return new Quaternion(q[0], q[1], q[2], q[3]);
    }

    /// Clamped B-spline value at t (knots in frames within the block).
    static Vector4 DeBoor(byte[] knots, int p, Vector4[] pts, float t)
    {
        int n = pts.Length - 1;
        if (n == 0 || p == 0) return pts[Math.Clamp(Span(knots, Math.Max(p, 0), n, t), 0, n)];
        int k = Span(knots, p, n, t);
        Span<Vector4> d = stackalloc Vector4[p + 1];
        for (int j = 0; j <= p; j++) d[j] = pts[Math.Clamp(j + k - p, 0, n)];
        for (int r = 1; r <= p; r++)
            for (int j = p; j >= r; j--)
            {
                float lo = knots[j + k - p], hi = knots[j + 1 + k - r];
                float alpha = hi > lo ? (t - lo) / (hi - lo) : 0;
                d[j] = (1 - alpha) * d[j - 1] + alpha * d[j];
            }
        return d[p];
    }

    static int Span(byte[] knots, int p, int n, float t)
    {
        if (t >= knots[n + 1]) return n;
        if (t <= knots[p]) return p;
        int lo = p, hi = n + 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (t < knots[mid]) hi = mid; else lo = mid;
        }
        return lo;
    }

    static Vector3 AsV3(Vector4 v) => new(v.X, v.Y, v.Z);

    /// Each track's transform at a frame (0 … Frames−1, fractional frames interpolate along the spline).
    public void Sample(float frame, QsTransform[] tracks)
    {
        frame = Math.Clamp(frame, 0, Frames - 1);
        int per = MaxFramesPerBlock - 1;
        int b = Math.Min((int)(frame / per), Blocks - 1);
        float local = frame - b * per;
        var blk = _blocks[b];
        for (int t = 0; t < Tracks && t < tracks.Length; t++)
        {
            var tr = blk[t];
            tracks[t] = new QsTransform(tr.Pos.Eval(local), tr.Rot.Eval(local), tr.Scale.Eval(local));
        }
    }
}
