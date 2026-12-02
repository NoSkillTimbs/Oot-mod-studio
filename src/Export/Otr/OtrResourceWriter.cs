using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Export.Otr;

/// CRC-64/ECMA (MSB-first, init all ones, no final xor): libultraship's CRC64() over a resource path. Display lists
/// in .otr/.o2r refer to other resources by this hash.
public static class Crc64
{
    static readonly ulong[] Table = Build();
    static ulong[] Build()
    {
        const ulong poly = 0x42F0E1EBA9EA3693;
        var t = new ulong[256];
        for (ulong i = 0; i < 256; i++)
        {
            ulong c = i << 56;
            for (int k = 0; k < 8; k++) c = (c & 0x8000000000000000) != 0 ? c << 1 ^ poly : c << 1;
            t[i] = c;
        }
        return t;
    }

    public static ulong Hash(string path)
    {
        ulong crc = 0xFFFFFFFFFFFFFFFF;
        foreach (byte b in Encoding.UTF8.GetBytes(path)) crc = Table[(byte)(crc >> 56) ^ b] ^ crc << 8;
        return crc;
    }
}

/// Binary libultraship / Ship of Harkinian resources (little-endian, 0x40-byte header), as the OTRExporter writes them.
public static class OtrResourceWriter
{
    public const uint TypeDisplayList = 0x4F444C54, TypeVertex = 0x4F565458, TypeTexture = 0x4F544558,
                      TypeSkeleton = 0x4F534B4C, TypeSkeletonLimb = 0x4F534C42;
    public const int HeaderSize = 0x40;
    const byte UcodeF3dex2 = 4;

    public static void Header(BinaryWriter w, uint type, uint version)
    {
        w.Write((byte)0);              // little-endian
        w.Write((byte)0);              // not custom
        w.Write((ushort)0);
        w.Write(type);
        w.Write(version);
        w.Write(0xDEADBEEFDEADBEEFUL); // id
        while (w.BaseStream.Position < HeaderSize) w.Write(0u);
    }

    static byte[] Build(uint type, uint version, Action<BinaryWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true)) { Header(w, type, version); body(w); }
        return ms.ToArray();
    }

    /// Texture (v1): libultraship TextureType, size, flags, scales, then the texels exactly as the N64 has them.
    public static byte[] Texture(int lusType, int width, int height, byte[] n64Data) => Build(TypeTexture, 1, w =>
    {
        w.Write((uint)lusType); w.Write((uint)width); w.Write((uint)height);
        w.Write(0u); w.Write(1f); w.Write(1f);
        w.Write((uint)n64Data.Length); w.Write(n64Data);
    });

    /// Vertex array from big-endian N64 Vtx (16 bytes each): count, then the fields little-endian.
    public static byte[] Vertices(byte[] n64Vtx) => Build(TypeVertex, 0, w =>
    {
        int n = n64Vtx.Length / 16;
        w.Write((uint)n);
        for (int i = 0; i < n; i++)
        {
            var v = n64Vtx.AsSpan(i * 16);
            for (int k = 0; k < 6; k++) w.Write(BinaryPrimitives.ReadInt16BigEndian(v[(k * 2)..]));
            w.Write(v[12]); w.Write(v[13]); w.Write(v[14]); w.Write(v[15]);
        }
    });

    public readonly record struct Command(uint W0, uint W1, ulong? Hash = null);

    /// Display list: the ucode byte, padding to 8, a G_MARKER with the list's own path hash, then the commands; the
    /// expanded (128-bit) OTR commands carry a resource path hash in their second half.
    public static byte[] DisplayList(string ownPath, IEnumerable<Command> cmds) => Build(TypeDisplayList, 0, w =>
    {
        w.Write(UcodeF3dex2);
        while (w.BaseStream.Position % 8 != 0) w.Write((byte)0xFF);
        ulong self = Crc64.Hash(ownPath);
        w.Write(0x33u << 24); w.Write(0xBEEFBEEFu); w.Write((uint)(self >> 32)); w.Write((uint)self);
        foreach (var c in cmds)
        {
            w.Write(c.W0); w.Write(c.W1);
            if (c.Hash is ulong h) { w.Write((uint)(h >> 32)); w.Write((uint)h); }
        }
    });

    static void Str(BinaryWriter w, string s) { var b = Encoding.ASCII.GetBytes(s); w.Write(b.Length); w.Write(b); }

    /// Skeleton (binary): Flex skeleton of LOD limbs, the limb paths.
    public static byte[] Skeleton(IReadOnlyList<string> limbPaths, int dlCount) => Build(TypeSkeleton, 0, w =>
    {
        w.Write((byte)1);              // SkeletonType::Flex
        w.Write((byte)2);              // LimbType::LOD
        w.Write((uint)limbPaths.Count);
        w.Write((uint)dlCount);
        w.Write((byte)2);              // limb table type
        w.Write((uint)limbPaths.Count);
        foreach (var p in limbPaths) Str(w, p);
    });

    /// LOD limb (binary): joint offset, child and sibling, near and far display lists ("" = none).
    public static byte[] Limb(short x, short y, short z, byte child, byte sibling, string nearDl, string farDl) => Build(TypeSkeletonLimb, 0, w =>
    {
        w.Write((byte)2);              // LimbType::LOD
        w.Write((byte)0);              // skin segment type
        Str(w, "");                    // skin display list
        w.Write((ushort)0);            // skin vertex count
        w.Write(0u);                   // skin limb modifiers
        Str(w, "");                    // skin display list 2
        w.Write((float)x); w.Write((float)y); w.Write((float)z);   // legTrans
        w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0); // rotation
        Str(w, ""); Str(w, "");        // child / sibling pointers (legacy)
        Str(w, nearDl); Str(w, farDl);
        w.Write(x); w.Write(y); w.Write(z);
        w.Write(child); w.Write(sibling);
    });
}
