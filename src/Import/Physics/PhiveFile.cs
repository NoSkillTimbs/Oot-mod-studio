using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Import.Physics;

/// The game's Phive wrapper around a Havok tagfile (Phive/Cloth/*.bphcl, Phive/Shape/*.bphsh, ...).
///
/// Header (0x30 bytes, little-endian):
///   0x00 "Phive\0"   0x06 u16 1   0x08 BOM FF FE   0x0A u8 3, u8 3
///   0x0C u32 tagfile offset (0x30)   0x10 u32 parameter-archive offset   0x14 u32 file size
///   0x18 u32 tagfile size (padded to 16)  0x1C u32 parameter-archive size     0x20..0x2F zero
/// then the TAG0 tagfile, then an AAMP v2 parameter archive of type "phcl" (cloth: per simulation mesh
/// Name/BaseBone/BoneCorrection/AxisOrder/KeepBoneLength/Twist*/Preset; per collidable Name/ForReplace).
/// The archive is kept as raw bytes.
public sealed class PhiveFile
{
    public byte[] Header { get; }
    public HavokTagFile Tag { get; }
    public byte[] Tail { get; }

    public PhiveFile(byte[] file)
    {
        if (file.Length < 0x30 || Encoding.ASCII.GetString(file, 0, 5) != "Phive") throw new InvalidDataException("Not a Phive file (Phive magic missing)");
        Header = file[..0x30];
        int tagOff = (int)U32(file, 0x0C), tailOff = (int)U32(file, 0x10), tagSize = (int)U32(file, 0x18), tailSize = (int)U32(file, 0x1C);
        if (tagOff + tagSize > file.Length || tailOff + tailSize > file.Length) throw new InvalidDataException("Phive header sizes run past the end of the file");
        Tag = new HavokTagFile(file.AsSpan(tagOff, tagSize));
        Tail = file.AsSpan(tailOff, tailSize).ToArray();
    }

    static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));

    public byte[] Write()
    {
        var tag = Tag.Write();
        int tagOff = (int)U32(Header, 0x0C);
        int tagSize = (tag.Length + 15) & ~15;      // the header counts the tagfile padded to 16 bytes
        int tailOff = tagOff + tagSize;
        var res = new byte[tailOff + Tail.Length];
        Header.CopyTo(res, 0);
        tag.CopyTo(res, tagOff);
        Tail.CopyTo(res, tailOff);
        BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(0x10), (uint)tailOff);
        BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(0x14), (uint)res.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(0x18), (uint)tagSize);
        BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(0x1C), (uint)Tail.Length);
        return res;
    }
}
