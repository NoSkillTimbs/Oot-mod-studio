namespace OotModStudio.Import.Source.N64;

/// A position inside some byte buffer (an object file, an archive resource): the N64 "pointer" after segment lookup.
public readonly record struct N64Ptr(byte[] Data, int Offset)
{
    public N64Ptr Add(int n) => new(Data, Offset + n);
    public byte U8(int at = 0) { int i = Offset + at; return (uint)i < (uint)Data.Length ? Data[i] : (byte)0; }
    public ushort U16(int at = 0) => (ushort)(U8(at) << 8 | U8(at + 1));
    public short S16(int at = 0) => (short)U16(at);
    public uint U32(int at = 0) => (uint)(U8(at) << 24 | U8(at + 1) << 16 | U8(at + 2) << 8 | U8(at + 3));
    public bool Valid => Offset >= 0 && Offset < Data.Length;
}

/// An OoT texture resource as Ship of Harkinian stores it (the image as the N64 has it, its size and format).
public sealed record ResourceTexture(int Type, int Width, int Height, byte[] Data, float HByteScale = 1, float VPixelScale = 1)
{
    /// libultraship TextureType -> N64 format/size (fmt: 0 RGBA, 2 CI, 3 IA, 4 I; siz: 0 4b .. 3 32b).
    public (int Fmt, int Siz) N64Format => Type switch
    {
        1 => (0, 3), 2 => (0, 2), 3 => (2, 0), 4 => (2, 1), 5 => (4, 0), 6 => (4, 1), 7 => (3, 0), 8 => (3, 1), 9 => (3, 2), _ => (0, 2),
    };
}

/// Where a display list's addresses point. Object files use segmented addresses (segment 06 = the object itself);
/// SoH archives use CRC64 hashes of resource paths. Return null for what can't be resolved (other game files).
public interface IN64Memory
{
    /// A segmented (or direct) address; null when the segment isn't known.
    N64Ptr? Segmented(uint address);
    /// SoH: a display list resource (big-endian commands) by path hash.
    N64Ptr? HashedDisplayList(ulong hash) => null;
    /// SoH: a vertex resource (big-endian 16-byte Vtx) by path hash.
    N64Ptr? HashedVertices(ulong hash) => null;
    /// SoH: a texture resource by path hash.
    ResourceTexture? HashedTexture(ulong hash) => null;
    /// SoH: a matrix resource (N64 Mtx layout, big-endian) by path hash.
    N64Ptr? HashedMatrix(ulong hash) => null;
    /// A readable name for an address (for warnings and material names).
    string Describe(uint address) => $"0x{address:X8}";
    string DescribeHash(ulong hash) => $"#{hash:X16}";
}

/// Segment table over byte buffers, like the N64's: segment number -> (buffer, base offset).
public sealed class SegmentMemory : IN64Memory
{
    readonly (byte[] Data, int Base)?[] _seg = new (byte[], int)?[16];
    public void Set(int segment, byte[] data, int baseOffset = 0) => _seg[segment & 15] = (data, baseOffset);
    public bool Has(int segment) => _seg[segment & 15] != null;

    public N64Ptr? Segmented(uint address)
    {
        int s = (int)(address >> 24) & 0x0F;
        if (address >> 28 != 0 && (address & 0xF0000000) != 0x80000000) return null;   // not a segmented address
        if ((address & 0xF0000000) == 0x80000000) return null;                          // KSEG0 (RAM): not in the object
        if (_seg[s] is not { } e) return null;
        int off = e.Base + (int)(address & 0x00FFFFFF);
        return off >= 0 && off < e.Data.Length ? new N64Ptr(e.Data, off) : null;
    }
}
