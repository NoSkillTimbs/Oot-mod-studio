using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Models;

[Flags]
public enum BfresExternalFlags : byte
{
    None = 0,
    IsExternalModelUninitialized = 1,
    HasExternalString = 2,     // names live in Shader/ExternalBinaryString.bfres.zs, not in this file
    HoldsExternalStrings = 4,  // this file IS an external string table
    HasExternalGpu = 8,        // vertex/index buffers live in a separate file
}

/// Header-level facts about a decompressed BFRES (Switch, version 10.x as used by Ocarina of Time / TotK).
/// Offsets match Syroot.NintenTools.NSW.Bfres (ResFile.Load) and RstbSharp's OotSizeCalculator.
public sealed class BfresInfo
{
    public string Version = "";
    public int VersionMajor2;
    public BfresExternalFlags External;
    public bool MeshCodecResave;    // byte 239 == 1: written back by Switch Toolbox's mesh-codec path
    public string? Name;             // only resolvable when the file carries its own strings
    public int Models, SkeletalAnims, MaterialAnims, BoneVisibilityAnims, ShapeAnims, SceneAnims, ExternalFiles;
    public int Shapes, Materials, Bones, VertexBuffers;
    public List<BfresModelInfo> ModelList = [];
    public int Size;

    public bool UsesExternalStrings => External.HasFlag(BfresExternalFlags.HasExternalString);

    public static bool IsBfres(ReadOnlySpan<byte> d) => d.Length > 240 && d[..4].SequenceEqual("FRES"u8);

    public static BfresInfo Parse(ReadOnlySpan<byte> d)
    {
        if (!IsBfres(d)) throw new InvalidDataException("Not a BFRES (expected FRES magic)");
        uint v = BinaryPrimitives.ReadUInt32LittleEndian(d[8..]);
        var info = new BfresInfo
        {
            Size = d.Length,
            VersionMajor2 = (int)(v >> 16 & 0xFF),
            Version = $"{v >> 24}.{v >> 16 & 0xFF}.{v >> 8 & 0xFF}.{v & 0xFF}",
        };
        if (info.VersionMajor2 >= 10)
        {
            info.External = (BfresExternalFlags)d[238];
            info.MeshCodecResave = d[239] == 1;
        }
        // Counts block (v9+): u16 models @220, two reserved u16, then skeletal/material/bone-vis/shape/scene anims, external files.
        info.Models = U16(d, 220);
        info.SkeletalAnims = U16(d, 226);
        info.MaterialAnims = U16(d, 228);
        info.BoneVisibilityAnims = U16(d, 230);
        info.ShapeAnims = U16(d, 232);
        info.SceneAnims = U16(d, 234);
        info.ExternalFiles = U16(d, 236);
        if (!info.UsesExternalStrings) info.Name = Str(d, Ptr(d, 32));

        long models = Ptr(d, 40);
        for (int i = 0; i < info.Models && models > 0; i++)
        {
            long m = models + i * 120L;
            if (m + 120 > d.Length) break;
            var mi = new BfresModelInfo
            {
                Shapes = U16(d, (int)m + 106),
                Materials = U16(d, (int)m + 108),
                VertexBuffers = U16(d, (int)m + 104),
            };
            long skel = Ptr(d, (int)m + 24);
            if (skel > 0 && skel + 58 <= d.Length) mi.Bones = U16(d, (int)skel + 56);
            if (!info.UsesExternalStrings) mi.Name = Str(d, Ptr(d, (int)m + 8));
            info.ModelList.Add(mi);
            info.Shapes += mi.Shapes;
            info.Materials += mi.Materials;
            info.Bones += mi.Bones;
            info.VertexBuffers += mi.VertexBuffers;
        }
        return info;
    }

    static int U16(ReadOnlySpan<byte> d, int o) => o + 2 <= d.Length ? BinaryPrimitives.ReadUInt16LittleEndian(d[o..]) : 0;
    static long Ptr(ReadOnlySpan<byte> d, int o) => o + 8 <= d.Length ? (long)BinaryPrimitives.ReadUInt64LittleEndian(d[o..]) : 0;

    // BFRES NX strings: the pointer targets a u16 length followed by the UTF-8 bytes.
    static string? Str(ReadOnlySpan<byte> d, long p)
    {
        if (p <= 0 || p + 2 > d.Length) return null;
        int len = BinaryPrimitives.ReadUInt16LittleEndian(d[(int)p..]);
        if (p + 2 + len > d.Length || len > 512) return null;
        return Encoding.UTF8.GetString(d.Slice((int)p + 2, len));
    }
}

public sealed class BfresModelInfo
{
    public string? Name;
    public int Shapes, Materials, Bones, VertexBuffers;
}

/// Ocarina of Time ships a few models as ".bfres.mc": an MCPK container (version 0x00010000) holding an FMSH chunk
/// and a mesh-codec payload. This differs from the MCPK variant Switch Toolbox writes (version bytes 01 01 00 00),
/// and the payload is not a plain zstd frame, so only the header is decoded here.
public sealed class MeshCodecInfo
{
    public uint Version, FmshSize, FmshStored, DecodedSize, PayloadSize, Flags;
    public bool ToolboxVariant;

    public static bool IsMcpk(ReadOnlySpan<byte> d) => d.Length >= 28 && d[..4].SequenceEqual("MCPK"u8);

    public static MeshCodecInfo Parse(ReadOnlySpan<byte> d)
    {
        if (!IsMcpk(d)) throw new InvalidDataException("Not an MCPK file");
        var i = new MeshCodecInfo { Version = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]) };
        i.ToolboxVariant = d[4] == 1 && d[5] == 1;
        if (!i.ToolboxVariant)
        {
            i.FmshSize = BinaryPrimitives.ReadUInt32LittleEndian(d[8..]);
            i.FmshStored = BinaryPrimitives.ReadUInt32LittleEndian(d[12..]);
            i.DecodedSize = BinaryPrimitives.ReadUInt32LittleEndian(d[16..]);
            i.PayloadSize = BinaryPrimitives.ReadUInt32LittleEndian(d[20..]);
            i.Flags = BinaryPrimitives.ReadUInt32LittleEndian(d[24..]);
        }
        return i;
    }
}
