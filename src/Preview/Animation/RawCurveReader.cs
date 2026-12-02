using System.Buffers.Binary;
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
