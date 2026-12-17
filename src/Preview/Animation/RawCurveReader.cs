using System.Buffers.Binary;
using System.Numerics;
using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Preview.Animation;

/// Re-reads quantized key values of value keyed curves straight from the decompressed BFRES.
///
/// Newer BFRES files store "value keyed" curves (flag 0x4000) whose 8/16 bit keys are unsigned quanta:
/// value = q * quantScale + quantOffset, with q = 0 at the curve minimum. Syroot decodes Hermite curves that way
/// but reads the step/linear types as signed, so any key with q &gt;= 128 (or 32768) comes out wrong. Verified on
/// Npc_Hylia_MM_002.anim (Facial texture pattern: keys 00/80/00, quantScale 1/32, offset 3 → texture 3, 7, 3; the
/// signed read gives 3, -1, 3 — an index outside the 8 entry texture list).
///
/// Syroot keeps no file positions, so the curve header is found by its fields (flags, key count, target offset,
/// start/end frame) and confirmed by reproducing Syroot's signed decode from the raw bytes before the unsigned
/// decode is used. Curves that cannot be matched keep Syroot's values.
public sealed class RawCurveReader
{
    readonly byte[] _data;
    Dictionary<(ushort Flags, ushort Count, uint Target), List<int>>? _index;

    public RawCurveReader(byte[] plainBfres) => _data = plainBfres;

    /// True when Syroot's decode of this curve may be wrong (quantized, value keyed, step/linear/baked).
    public static bool NeedsRequantize(AnimCurve c)
    {
        ushort f = c.SourceFlags;
        if ((f & 0x4000) == 0) return false;
        int type = f & 0x70, key = f & 0xC;
        return key != 0 && type != 0 && type != 0x60 && type != 0x70;
    }

    /// The per key values (first element per key) decoded with unsigned quanta, or null when not applicable / not found.
    public float[]? Requantize(AnimCurve c)
    {
        if (!NeedsRequantize(c)) return null;
        int n = c.Frames?.Length ?? 0;
        if (n == 0) return null;
        _index ??= BuildIndex();
        if (!_index.TryGetValue((c.SourceFlags, (ushort)n, c.AnimDataOffset), out var cands)) return null;
        int type = c.SourceFlags & 0x70;
        bool int16 = (c.SourceFlags & 0xC) == 4;
        int perKey = type == 0x20 ? 2 : 1;
        int elem = int16 ? 2 : 1;
        foreach (int p in cands)
        {
            if (BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(p + 8)) != c.StartFrame) continue;
            if (BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(p + 12)) != c.EndFrame) continue;
            long keyOff = BinaryPrimitives.ReadInt64LittleEndian(_data.AsSpan(p - 8));
            if (keyOff <= 0 || keyOff + (long)n * perKey * elem > _data.Length) continue;
            float qScale = BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(p + 20));   // the "Offset" field
            float qOffset = BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(p + 24));  // the "Delta" field
            var vals = new float[n];
            bool match = true;
            for (int i = 0; i < n && match; i++)
            {
                int at = (int)keyOff + i * perKey * elem;
                int signed = int16 ? BinaryPrimitives.ReadInt16LittleEndian(_data.AsSpan(at)) : (sbyte)_data[at];
                int unsigned = int16 ? BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(at)) : _data[at];
                float syroot = signed * qScale + qOffset;
                if (type == 0x40 || type == 0x50) syroot = MathF.Round(syroot);
                float loaded = c.Keys.GetLength(0) > i ? c.Keys[i, 0] : float.NaN;
                if (!(MathF.Abs(loaded - syroot) <= 1e-4f * MathF.Max(1, MathF.Abs(syroot)))) match = false;
                float v = unsigned * qScale + qOffset;
                vals[i] = type == 0x40 || type == 0x50 ? MathF.Round(v) : v;
            }
            if (match) return vals;
        }
        return null;
    }

    /// The keys of a quaternion curve (flag 0x80: one x y z w key of four floats per key frame, the loader reads half of
    /// it), read at its place in the file: animation <paramref name="clip"/>, its bone track <paramref name="bone"/>, that
    /// track's curve <paramref name="curve"/>. Null when it isn't one.
    public Quaternion[]? Quaternions(int clip, int bone, int curve)
    {
        // FRES: animations at +0x58, 0x50 each, their bone tracks at +40; a track is 0x38 bytes, its curves at +8, 0x30 each
        int at = Ptr(0x58) + clip * 0x50;
        if (clip < 0 || at + 0x50 > _data.Length || BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(at)) != 0x414B5346) return null;   // "FSKA"
        int track = Ptr(at + 40) + bone * 0x38;
        if (track <= 0 || track + 0x38 > _data.Length) return null;
        int c = Ptr(track + 8) + curve * 0x30;
        if (c <= 0 || c + 0x30 > _data.Length) return null;
        int flags = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(c + 16)), n = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(c + 18)), keys = Ptr(c + 8);
        if ((flags & 0x80) == 0 || (flags & 0xC) != 0 || n == 0 || keys <= 0 || keys + 16L * n > _data.Length) return null;
        var q = new Quaternion[n];
        for (int i = 0; i < n; i++)
        {
            float F(int k) => BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(keys + 16 * i + 4 * k));
            q[i] = new Quaternion(F(0), F(1), F(2), F(3));
            if (MathF.Abs(q[i].Length() - 1) > 0.01f) return null;
            if (i > 0 && Quaternion.Dot(q[i], q[i - 1]) < 0) q[i] = -q[i];
        }
        return q;
    }
    int Ptr(int at) => (int)BinaryPrimitives.ReadInt64LittleEndian(_data.AsSpan(at));

    Dictionary<(ushort, ushort, uint), List<int>> BuildIndex()
    {
        var idx = new Dictionary<(ushort, ushort, uint), List<int>>();
        var d = _data.AsSpan();
        // Curve header: frameOffset(8) keyOffset(8) flags(2) count(2) target(4) start end scale offset delta (4 each) pad(4).
        for (int p = 16; p + 32 <= d.Length; p += 4)
        {
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(d[p..]);
            if ((flags & 0x4000) == 0 || (flags & 0xC) == 0 || (flags & 0x70) == 0) continue;
            ushort count = BinaryPrimitives.ReadUInt16LittleEndian(d[(p + 2)..]);
            if (count == 0) continue;
            long fo = BinaryPrimitives.ReadInt64LittleEndian(d[(p - 16)..]);
            long ko = BinaryPrimitives.ReadInt64LittleEndian(d[(p - 8)..]);
            if (fo <= 0 || ko <= 0 || fo >= d.Length || ko >= d.Length) continue;
            uint target = BinaryPrimitives.ReadUInt32LittleEndian(d[(p + 4)..]);
            var key = (flags, count, target);
            if (!idx.TryGetValue(key, out var list)) idx[key] = list = [];
            list.Add(p);
        }
        return idx;
    }
}
