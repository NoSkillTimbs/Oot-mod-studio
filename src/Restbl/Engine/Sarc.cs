using System.Buffers.Binary;
using System.Text;

// Adapted from BladesawStudios/SarcSharp (AGPL-3.0, https://github.com/BladesawStudios/SarcSharp). Source here, not the
// DLL out of the RESTBL Calculator, so the app reads archives with no RESTBL Calculator on the PC. The namespace is kept:
// every caller reads the same as before.
namespace SarcSharp;

public sealed record SarcEntry(string Name, byte[] Data, int Alignment = 8);

/// A SARC archive: members in file order, each with the alignment it had. Writing one of the game's back gives the same bytes.
public sealed class SarcFile
{
    const int Header = 20, FatHeader = 12, NameHeader = 8, Node = 16;

    public List<SarcEntry> Entries { get; } = [];
    public uint HashKey { get; set; } = 101;
    public bool BigEndian { get; set; }

    public SarcEntry? this[string name] => Entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.Ordinal));
    public bool Contains(string name) => this[name] != null;

    public static SarcFile FromBinary(ReadOnlySpan<byte> data)
    {
        if (data.Length < Header || !data.StartsWith("SARC"u8)) throw new InvalidDataException("Not a SARC archive.");
        bool big = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) != 0xFEFF;
        if (U16(data, 6, big) != 0xFEFF) throw new InvalidDataException("SARC byte-order mark is neither FEFF nor FFFE.");
        int dataAt = (int)U32(data, 12, big), fat = U16(data, 4, big);
        if (!data.Slice(fat, 4).SequenceEqual("SFAT"u8)) throw new InvalidDataException("SARC is missing its SFAT table.");
        int count = U16(data, fat + 6, big), nodes = fat + FatHeader, names = nodes + count * Node;
        if (!data.Slice(names, 4).SequenceEqual("SFNT"u8)) throw new InvalidDataException("SARC is missing its SFNT name table.");
        names += NameHeader;
        var sarc = new SarcFile { HashKey = U32(data, fat + 8, big), BigEndian = big };
        for (int i = 0; i < count; i++)
        {
            int node = nodes + i * Node;
            uint nameRef = U32(data, node + 4, big);
            int from = dataAt + (int)U32(data, node + 8, big), to = dataAt + (int)U32(data, node + 12, big);
            if (from < 0 || to > data.Length || to < from) throw new InvalidDataException($"SARC entry {i} runs outside the archive.");
            string name;
            if (nameRef >> 24 == 0) name = $"0x{U32(data, node, big):X8}";
            else
            {
                var s = data[(names + (int)((nameRef & 0xFFFFFF) * 4))..];
                int end = s.IndexOf((byte)0);
                name = Encoding.UTF8.GetString(end < 0 ? s : s[..end]);
            }
            sarc.Entries.Add(new SarcEntry(name, data[from..to].ToArray(), from == 0 ? 8192 : Math.Min(from & -from, 8192)));
        }
        return sarc;
    }

    public byte[] Write()
    {
        int least = BigEndian ? 4 : 8;
        var list = Entries.OrderBy(e => Hash(e.Name, HashKey)).ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
        int nodes = Header + FatHeader, names = nodes + list.Count * Node, text = names + NameHeader;
        var nameAt = new int[list.Count];
        int n = 0;
        for (int i = 0; i < list.Count; i++) { nameAt[i] = n; n = Align(n + Encoding.UTF8.GetByteCount(list[i].Name) + 1, 4); }
        int dataAt = Align(text + n, list.Count > 0 ? Math.Max(list[0].Alignment, least) : least);
        var fileAt = new int[list.Count];
        int at = dataAt;
        for (int i = 0; i < list.Count; i++) { fileAt[i] = at = Align(at, Math.Max(list[i].Alignment, least)); at += list[i].Data.Length; }

        var o = new byte[at];
        "SARC"u8.CopyTo(o);
        W16(4, Header); W16(6, 0xFEFF); W32(8, (uint)o.Length); W32(12, (uint)dataAt); W16(16, 0x100);
        "SFAT"u8.CopyTo(o.AsSpan(Header));
        W16(Header + 4, FatHeader); W16(Header + 6, (ushort)list.Count); W32(Header + 8, HashKey);
        "SFNT"u8.CopyTo(o.AsSpan(names));
        W16(names + 4, NameHeader);
        for (int i = 0; i < list.Count; i++)
        {
            int node = nodes + i * Node;
            W32(node, Hash(list[i].Name, HashKey));
            W32(node + 4, 0x1000000u | (uint)(nameAt[i] / 4));
            W32(node + 8, (uint)(fileAt[i] - dataAt));
            W32(node + 12, (uint)(fileAt[i] + list[i].Data.Length - dataAt));
            Encoding.UTF8.GetBytes(list[i].Name, o.AsSpan(text + nameAt[i]));
            list[i].Data.CopyTo(o, fileAt[i]);
        }
        return o;

        void W16(int p, ushort v) { if (BigEndian) BinaryPrimitives.WriteUInt16BigEndian(o.AsSpan(p), v); else BinaryPrimitives.WriteUInt16LittleEndian(o.AsSpan(p), v); }
        void W32(int p, uint v) { if (BigEndian) BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(p), v); else BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(p), v); }
    }

    public static uint Hash(string name, uint key = 101)
    {
        uint h = 0;
        foreach (char c in name) h = h * key + c;
        return h;
    }

    static int Align(int v, int to) => (v + to - 1) / to * to;
    static ushort U16(ReadOnlySpan<byte> d, int p, bool big) => big ? BinaryPrimitives.ReadUInt16BigEndian(d[p..]) : BinaryPrimitives.ReadUInt16LittleEndian(d[p..]);
    static uint U32(ReadOnlySpan<byte> d, int p, bool big) => big ? BinaryPrimitives.ReadUInt32BigEndian(d[p..]) : BinaryPrimitives.ReadUInt32LittleEndian(d[p..]);
}
