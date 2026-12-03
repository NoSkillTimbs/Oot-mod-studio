using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;

// Adapted from BladesawStudios/RstbSharp (AGPL-3.0, https://github.com/BladesawStudios/RstbSharp): see Sarc.cs. Only the
// table's file format: RstbSharp's bgyml size model (fitted from game data, inside its DLL) is not part of the app.
namespace RSTBSharp;

/// The game's resource size table (RESTBL): how many bytes it sets aside for each resource, by the name's CRC32, or by
/// name for the few whose CRC32s clash.
public sealed class ResourceSizeTable
{
    const int HeaderSize = 22;

    public uint Version { get; set; } = 1;
    public int NameSize { get; set; } = 160;
    public SortedDictionary<uint, uint> Hashes { get; } = [];
    public SortedDictionary<string, uint> Names { get; } = new(StringComparer.Ordinal);

    public static ResourceSizeTable FromBinary(ReadOnlySpan<byte> d)
    {
        if (!d.StartsWith("RESTBL"u8)) throw new InvalidDataException("Not a resource size table: expected RESTBL magic.");
        if (d.Length < HeaderSize) throw new InvalidDataException("Resource size table header is truncated.");
        var t = new ResourceSizeTable { Version = U32(d, 6), NameSize = (int)U32(d, 10) };
        uint hashes = U32(d, 14), names = U32(d, 18);
        if (t.NameSize < 0 || HeaderSize + hashes * 8L + names * (t.NameSize + 4L) != d.Length) throw new InvalidDataException("Resource size table counts don't match its length.");
        int at = HeaderSize;
        for (uint i = 0; i < hashes; i++, at += 8) t.Hashes[U32(d, at)] = U32(d, at + 4);
        for (uint i = 0; i < names; i++, at += t.NameSize + 4)
        {
            var s = d.Slice(at, t.NameSize);
            int end = s.IndexOf((byte)0);
            t.Names[Encoding.UTF8.GetString(end < 0 ? s : s[..end])] = U32(d, at + t.NameSize);
        }
        return t;
    }

    public byte[] ToBinary()
    {
        int size = NameSize, longest = Names.Count == 0 ? 0 : Names.Keys.Max(Encoding.UTF8.GetByteCount);
        if (longest >= size) size = (longest + 2) & -2;
        var o = new byte[HeaderSize + Hashes.Count * 8 + Names.Count * (size + 4)];
        "RESTBL"u8.CopyTo(o);
        W32(o, 6, Version); W32(o, 10, (uint)size); W32(o, 14, (uint)Hashes.Count); W32(o, 18, (uint)Names.Count);
        int at = HeaderSize;
        foreach (var (h, v) in Hashes) { W32(o, at, h); W32(o, at + 4, v); at += 8; }
        foreach (var (n, v) in Names) { Encoding.UTF8.GetBytes(n, o.AsSpan(at, size)); W32(o, at + size, v); at += size + 4; }
        return o;
    }

    public bool TryGetSize(string name, out uint size) => Names.TryGetValue(name, out size) || Hashes.TryGetValue(Hash(name), out size);

    public void SetSize(string name, uint size)
    {
        uint hash = Hash(name);
        if (Names.Keys.Any(n => Hash(n) == hash)) Names[name] = size;
        else Hashes[hash] = size;
    }

    public bool Remove(string name) => Names.Remove(name) || Hashes.Remove(Hash(name));

    static uint Hash(string name) => Crc32.HashToUInt32(Encoding.UTF8.GetBytes(name));
    static uint U32(ReadOnlySpan<byte> d, int p) => BinaryPrimitives.ReadUInt32LittleEndian(d[p..]);
    static void W32(byte[] d, int p, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(p), v);
}
