using System.Buffers.Binary;
using System.Numerics;

namespace OotModStudio.Import.Write;

/// nn::gfx attribute formats as stored in FVTX (big-endian u16: high byte = type, low byte = component layout).
/// Codes seen in OoT 1.1.1: 0518 (32x3 float), 0515 (16x4 half), 0512 (16x2 half), 0517 (32x2 float), 0519 (32x4 float),
/// 020E (10_10_10_2 snorm), 0112/0212 (16x2 unorm/snorm), 010B/020B (8x4 unorm/snorm), 0109 (8x2 unorm), 0102 (8 unorm),
/// 0302/0309/030B (8/8x2/8x4 uint), 030A/0312/0315 (16/16x2/16x4 uint).
public static class VertexCodec
{
    public const ushort F32x3 = 0x0518, F16x4 = 0x0515, F16x2 = 0x0512, F32x2 = 0x0517, F32x4 = 0x0519;
    public const ushort SNorm10x3_2 = 0x020E, UNorm16x2 = 0x0112, SNorm16x2 = 0x0212;
    public const ushort UNorm8x4 = 0x010B, SNorm8x4 = 0x020B, UNorm8x2 = 0x0109, UNorm8 = 0x0102;
    public const ushort UInt8 = 0x0302, UInt8x2 = 0x0309, UInt8x4 = 0x030B, UInt16 = 0x030A, UInt16x2 = 0x0312, UInt16x4 = 0x0315;

    enum Kind { UNorm = 1, SNorm = 2, UInt = 3, SInt = 4, Float = 5, UScaled = 8, SScaled = 9 }

    public static (int Comps, int Bits, bool Packed1010102) Layout(ushort fmt) => (fmt & 0xFF) switch
    {
        0x02 => (1, 8, false), 0x09 => (2, 8, false), 0x0B => (4, 8, false),
        0x0A => (1, 16, false), 0x12 => (2, 16, false), 0x15 => (4, 16, false),
        0x14 => (1, 32, false), 0x17 => (2, 32, false), 0x18 => (3, 32, false), 0x19 => (4, 32, false),
        0x0E => (4, 0, true),
        _ => throw new NotSupportedException($"Vertex attribute format {fmt:X4}"),
    };

    public static int Size(ushort fmt) { var (c, b, p) = Layout(fmt); return p ? 4 : c * b / 8; }

    public static Vector4 Decode(ReadOnlySpan<byte> s, ushort fmt)
    {
        var (comps, bits, packed) = Layout(fmt);
        var kind = (Kind)(fmt >> 8);
        Span<float> v = stackalloc float[4]; v[3] = 0;
        if (packed)
        {
            uint u = BinaryPrimitives.ReadUInt32LittleEndian(s);
            for (int i = 0; i < 3; i++) v[i] = Unpack10((u >> (i * 10)) & 0x3FF, kind);
            uint w = u >> 30;
            v[3] = kind == Kind.SNorm ? Math.Max(-1, (w >= 2 ? (int)w - 4 : (int)w)) : kind == Kind.UNorm ? w / 3f : w;
            return new Vector4(v[0], v[1], v[2], v[3]);
        }
        for (int i = 0; i < comps; i++)
        {
            switch (bits)
            {
                case 8:
                {
                    byte b = s[i];
                    v[i] = kind switch { Kind.UNorm => b / 255f, Kind.SNorm => Math.Max(-1, (sbyte)b / 127f), Kind.SInt or Kind.SScaled => (sbyte)b, _ => b };
                    break;
                }
                case 16:
                {
                    ushort h = BinaryPrimitives.ReadUInt16LittleEndian(s[(i * 2)..]);
                    v[i] = kind switch { Kind.Float => (float)BitConverter.UInt16BitsToHalf(h), Kind.UNorm => h / 65535f, Kind.SNorm => Math.Max(-1, (short)h / 32767f), Kind.SInt or Kind.SScaled => (short)h, _ => h };
                    break;
                }
                default:
                {
                    uint u = BinaryPrimitives.ReadUInt32LittleEndian(s[(i * 4)..]);
                    v[i] = kind switch { Kind.Float => BitConverter.UInt32BitsToSingle(u), Kind.SInt or Kind.SScaled => (int)u, _ => u };
                    break;
                }
            }
        }
        return new Vector4(v[0], v[1], v[2], v[3]);
    }

    static float Unpack10(uint x, Kind k) => k switch
    {
        Kind.SNorm => Math.Max(-1, (x >= 512 ? (int)x - 1024 : (int)x) / 511f),
        Kind.UNorm => x / 1023f,
        Kind.SInt or Kind.SScaled => x >= 512 ? (int)x - 1024 : (int)x,
        _ => x,
    };

    public static void Encode(Span<byte> d, ushort fmt, Vector4 value)
    {
        var (comps, bits, packed) = Layout(fmt);
        var kind = (Kind)(fmt >> 8);
        Span<float> v = [value.X, value.Y, value.Z, value.W];
        if (packed)
        {
            uint u = 0;
            for (int i = 0; i < 3; i++) u |= Pack10(v[i], kind) << (i * 10);
            uint w = kind switch
            {
                Kind.SNorm => (uint)((int)MathF.Round(Math.Clamp(v[3], -1, 1)) & 3),
                Kind.UNorm => (uint)MathF.Round(Math.Clamp(v[3], 0, 1) * 3),
                _ => (uint)v[3] & 3,
            };
            BinaryPrimitives.WriteUInt32LittleEndian(d, u | w << 30);
            return;
        }
        for (int i = 0; i < comps; i++)
        {
            float x = v[i];
            switch (bits)
            {
                case 8:
                    d[i] = kind switch
                    {
                        Kind.UNorm => (byte)MathF.Round(Math.Clamp(x, 0, 1) * 255),
                        Kind.SNorm => (byte)(sbyte)MathF.Round(Math.Clamp(x, -1, 1) * 127),
                        Kind.SInt or Kind.SScaled => (byte)(sbyte)Math.Clamp(MathF.Round(x), -128, 127),
                        _ => (byte)Math.Clamp(MathF.Round(x), 0, 255),
                    };
                    break;
                case 16:
                {
                    ushort h = kind switch
                    {
                        Kind.Float => BitConverter.HalfToUInt16Bits((Half)x),
                        Kind.UNorm => (ushort)MathF.Round(Math.Clamp(x, 0, 1) * 65535),
                        Kind.SNorm => (ushort)(short)MathF.Round(Math.Clamp(x, -1, 1) * 32767),
                        Kind.SInt or Kind.SScaled => (ushort)(short)Math.Clamp(MathF.Round(x), -32768, 32767),
                        _ => (ushort)Math.Clamp(MathF.Round(x), 0, 65535),
                    };
                    BinaryPrimitives.WriteUInt16LittleEndian(d[(i * 2)..], h);
                    break;
                }
                default:
                {
                    uint u = kind switch { Kind.Float => BitConverter.SingleToUInt32Bits(x), Kind.SInt or Kind.SScaled => (uint)(int)MathF.Round(x), _ => (uint)Math.Max(0, MathF.Round(x)) };
                    BinaryPrimitives.WriteUInt32LittleEndian(d[(i * 4)..], u);
                    break;
                }
            }
        }
    }

    static uint Pack10(float x, Kind k) => k switch
    {
        Kind.SNorm => (uint)((int)MathF.Round(Math.Clamp(x, -1, 1) * 511) & 0x3FF),
        Kind.UNorm => (uint)MathF.Round(Math.Clamp(x, 0, 1) * 1023),
        Kind.SInt or Kind.SScaled => (uint)((int)Math.Clamp(MathF.Round(x), -512, 511) & 0x3FF),
        _ => (uint)Math.Clamp(MathF.Round(x), 0, 1023),
    };

    public static bool IsUNorm(ushort fmt) => (fmt >> 8) == 1;
}
