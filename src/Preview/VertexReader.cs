using System.Buffers.Binary;
using System.Numerics;
using Syroot.NintenTools.NSW.Bfres;
using Syroot.NintenTools.NSW.Bfres.GFX;

namespace OotModStudio.Preview;

/// Reads single vertex attributes and the index list straight from a BFRES vertex buffer, the way Syroot's
/// VertexBufferHelper converts them but only for the attributes asked for. The helper decoded every attribute of the
/// buffer (tangents, colours, extra UV sets…) element by element and the preview then copied each through LINQ: 155 ms
/// of a model's 165 ms load. Formats it doesn't know return null, and the caller falls back to the helper.
internal static class VertexReader
{
    /// The attribute <paramref name="name"/> as one Vector4 per vertex (missing components 0); an empty array when the
    /// buffer has no such attribute; null when its format isn't one this reader converts.
    public static Vector4[]? Read(VertexBuffer vb, string name)
    {
        VertexAttrib? at = null;
        foreach (var a in vb.Attributes) if (a.Name == name) { at = a; break; }
        if (at == null) return [];
        int count = (int)vb.VertexCount;
        if (at.BufferIndex >= vb.Buffers.Count) return null;
        var buf = vb.Buffers[at.BufferIndex];
        var data = buf.Data;
        int stride = buf.Stride > 0 ? buf.Stride : at.BufferIndex < vb.StrideArray.Count ? (int)vb.StrideArray[at.BufferIndex].Stride : 0;
        int size = SizeOf(at.Format);
        if (data == null || stride <= 0 || size <= 0 || count < 0) return null;
        if (count > 0 && (long)(count - 1) * stride + at.Offset + size > data.Length) return null;
        var res = new Vector4[count];
        var span = data.AsSpan();
        int o = at.Offset;
        switch (at.Format)
        {
            case AttribFormat.Format_32_32_32_32_Single:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(F32(span, o), F32(span, o + 4), F32(span, o + 8), F32(span, o + 12));
                break;
            case AttribFormat.Format_32_32_32_Single:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(F32(span, o), F32(span, o + 4), F32(span, o + 8), 0);
                break;
            case AttribFormat.Format_32_32_Single:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(F32(span, o), F32(span, o + 4), 0, 0);
                break;
            case AttribFormat.Format_32_Single:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(F32(span, o), 0, 0, 0);
                break;
            case AttribFormat.Format_16_16_16_16_Single:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(F16(span, o), F16(span, o + 2), F16(span, o + 4), F16(span, o + 6));
                break;
            case AttribFormat.Format_16_16_Single:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(F16(span, o), F16(span, o + 2), 0, 0);
                break;
            case AttribFormat.Format_16_Single:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(F16(span, o), 0, 0, 0);
                break;
            case AttribFormat.Format_8_8_8_8_UNorm:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(span[o] / 255f, span[o + 1] / 255f, span[o + 2] / 255f, span[o + 3] / 255f);
                break;
            case AttribFormat.Format_8_8_UNorm:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(span[o] / 255f, span[o + 1] / 255f, 0, 0);
                break;
            case AttribFormat.Format_8_UNorm:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(span[o] / 255f, 0, 0, 0);
                break;
            case AttribFormat.Format_8_8_8_8_SNorm:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4((sbyte)span[o] / 127f, (sbyte)span[o + 1] / 127f, (sbyte)span[o + 2] / 127f, (sbyte)span[o + 3] / 127f);
                break;
            case AttribFormat.Format_8_8_SNorm:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4((sbyte)span[o] / 127f, (sbyte)span[o + 1] / 127f, 0, 0);
                break;
            case AttribFormat.Format_16_16_16_16_UNorm:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(U16(span, o) / 65535f, U16(span, o + 2) / 65535f, U16(span, o + 4) / 65535f, U16(span, o + 6) / 65535f);
                break;
            case AttribFormat.Format_16_16_UNorm:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(U16(span, o) / 65535f, U16(span, o + 2) / 65535f, 0, 0);
                break;
            case AttribFormat.Format_16_16_16_16_SNorm:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(S16(span, o) / 32767f, S16(span, o + 2) / 32767f, S16(span, o + 4) / 32767f, S16(span, o + 6) / 32767f);
                break;
            case AttribFormat.Format_16_16_SNorm:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(S16(span, o) / 32767f, S16(span, o + 2) / 32767f, 0, 0);
                break;
            case AttribFormat.Format_10_10_10_2_SNorm:
                for (int v = 0; v < count; v++, o += stride)
                {
                    int x = BinaryPrimitives.ReadInt32LittleEndian(span[o..]);
                    res[v] = new Vector4((x << 22 >> 22) / 511f, (x << 12 >> 22) / 511f, (x << 2 >> 22) / 511f, x >> 30);
                }
                break;
            case AttribFormat.Format_8_8_8_8_UInt:
            case AttribFormat.Format_8_8_8_8_UIntToSingle:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(span[o], span[o + 1], span[o + 2], span[o + 3]);
                break;
            case AttribFormat.Format_8_8_UInt:
            case AttribFormat.Format_8_8_UIntToSingle:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(span[o], span[o + 1], 0, 0);
                break;
            case AttribFormat.Format_8_UInt:
            case AttribFormat.Format_8_UIntToSingle:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(span[o], 0, 0, 0);
                break;
            case AttribFormat.Format_16_16_16_16_UInt:
            case AttribFormat.Format_16_16_16_16_UIntToSingle:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(U16(span, o), U16(span, o + 2), U16(span, o + 4), U16(span, o + 6));
                break;
            case AttribFormat.Format_16_16_UInt:
            case AttribFormat.Format_16_16_UIntToSingle:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(U16(span, o), U16(span, o + 2), 0, 0);
                break;
            case AttribFormat.Format_16_UInt:
            case AttribFormat.Format_16_UIntToSingle:
                for (int v = 0; v < count; v++, o += stride) res[v] = new Vector4(U16(span, o), 0, 0, 0);
                break;
            default:
                return null;
        }
        return res;
    }

    /// The mesh's index list with FirstVertex added; null when the index data can't be read directly.
    public static uint[]? Indices(Mesh mesh)
    {
        var data = mesh.Data;
        int n = (int)mesh.IndexCount;
        if (data == null || n < 0) return null;
        uint first = mesh.FirstVertex;
        var res = new uint[n];
        var span = data.AsSpan();
        switch (mesh.IndexFormat)
        {
            case IndexFormat.UInt16:
                if ((long)n * 2 > span.Length) return null;
                for (int i = 0; i < n; i++) res[i] = BinaryPrimitives.ReadUInt16LittleEndian(span[(i * 2)..]) + first;
                break;
            case IndexFormat.UInt32:
                if ((long)n * 4 > span.Length) return null;
                for (int i = 0; i < n; i++) res[i] = BinaryPrimitives.ReadUInt32LittleEndian(span[(i * 4)..]) + first;
                break;
            case IndexFormat.UnsignedByte:
                if (n > span.Length) return null;
                for (int i = 0; i < n; i++) res[i] = span[i] + first;
                break;
            default:
                return null;
        }
        return res;
    }

    static int SizeOf(AttribFormat f) => f switch
    {
        AttribFormat.Format_32_32_32_32_Single => 16,
        AttribFormat.Format_32_32_32_Single => 12,
        AttribFormat.Format_32_32_Single or AttribFormat.Format_16_16_16_16_Single or AttribFormat.Format_16_16_16_16_UNorm or AttribFormat.Format_16_16_16_16_SNorm
            or AttribFormat.Format_16_16_16_16_UInt or AttribFormat.Format_16_16_16_16_UIntToSingle => 8,
        AttribFormat.Format_32_Single or AttribFormat.Format_16_16_Single or AttribFormat.Format_8_8_8_8_UNorm or AttribFormat.Format_8_8_8_8_SNorm
            or AttribFormat.Format_16_16_UNorm or AttribFormat.Format_16_16_SNorm or AttribFormat.Format_10_10_10_2_SNorm or AttribFormat.Format_8_8_8_8_UInt
            or AttribFormat.Format_8_8_8_8_UIntToSingle or AttribFormat.Format_16_16_UInt or AttribFormat.Format_16_16_UIntToSingle => 4,
        AttribFormat.Format_16_Single or AttribFormat.Format_8_8_UNorm or AttribFormat.Format_8_8_SNorm or AttribFormat.Format_8_8_UInt or AttribFormat.Format_8_8_UIntToSingle
            or AttribFormat.Format_16_UInt or AttribFormat.Format_16_UIntToSingle => 2,
        AttribFormat.Format_8_UNorm or AttribFormat.Format_8_UInt or AttribFormat.Format_8_UIntToSingle => 1,
        _ => 0,
    };

    static float F32(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadSingleLittleEndian(s[o..]);
    static float F16(ReadOnlySpan<byte> s, int o) => (float)BinaryPrimitives.ReadHalfLittleEndian(s[o..]);
    static ushort U16(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadUInt16LittleEndian(s[o..]);
    static short S16(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadInt16LittleEndian(s[o..]);
}
