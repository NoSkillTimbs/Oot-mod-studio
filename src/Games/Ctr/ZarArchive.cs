using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Games.Ctr;

public enum ZarVersion { Zar1, Gar2, Gar5 }

/// Grezzo's archives: ZAR v1 (Ocarina of Time 3D, codename "queen"), GAR v2 (Majora's Mask 3D, "jenkins"), and GAR v5
/// (Luigi's Mansion 3D; read only). Layout (little-endian):
///   0x00 magic, 0x04 file size, 0x08 type count u16, 0x0A file count u16, 0x0C type table, 0x10 file table,
///   0x14 data offset table, 0x18 codename (8 bytes)
///   types (0x10 each): file count, offset of the file-index list, offset of the type name (extension), -1
///   files: ZAR1 (size, name) 8 bytes; GAR2 (size, name without extension, full name) 12 bytes
///   data offsets: one u32 per file, absolute.
public sealed class ZarArchive
{
    public sealed class Entry
    {
        public required string Name { get; set; }
        public required byte[] Data { get; set; }
        public string Type => Path.GetExtension(Name).TrimStart('.').ToLowerInvariant() is { Length: > 0 } t ? t : "bin";
    }

    public ZarVersion Version { get; set; }
    public string Codename { get; set; } = "queen";
    public List<Entry> Files { get; } = [];
    /// How the file was compressed on disk (written back the same way).
    public CtrCompression Compression { get; set; }

    public Entry? Find(string name) => Files.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                                      ?? Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals(Path.GetFileName(name), StringComparison.OrdinalIgnoreCase));

    public static bool IsArchive(byte[] d) => d.Length >= 0x20 && (d[0] == 'Z' || d[0] == 'G') && d[1] == 'A' && d[2] == 'R';

    public static ZarArchive Load(string file) => Read(File.ReadAllBytes(file));

    public static ZarArchive Read(byte[] raw)
    {
        var d = Lz11.Unpack(raw, out var comp);
        if (!IsArchive(d)) throw new InvalidDataException("not a ZAR/GAR archive" + (comp != CtrCompression.None ? $" (after {comp} decompression)" : ""));
        var z = new ZarArchive { Compression = comp };
        string magic = Encoding.ASCII.GetString(d, 0, 3);
        int ver = d[3];
        z.Version = magic == "ZAR" ? ZarVersion.Zar1 : ver >= 5 ? ZarVersion.Gar5 : ZarVersion.Gar2;
        int numFiles = U16(d, 0x0A);
        int types = (int)U32(d, 0x0C), fileTable = (int)U32(d, 0x10), dataTable = (int)U32(d, 0x14);
        z.Codename = Str(d, 0x18, 8);
        if (z.Version == ZarVersion.Gar5)
        {
            int numTypes = U16(d, 0x08);
            for (int t = 0; t < numTypes; t++)
            {
                int te = types + t * 0x20;
                int count = (int)U32(d, te), first = (int)U32(d, te + 8);
                string ext = Str(d, (int)U32(d, te + 0x0C), 0x10);
                for (int j = 0; j < count; j++)
                {
                    int fe = fileTable + (first + j) * 0x10;
                    int size = (int)U32(d, fe), at = (int)U32(d, fe + 4);
                    z.Files.Add(new Entry { Name = Str(d, (int)U32(d, fe + 8), 0xFF) + "." + ext, Data = d.AsSpan(at, size).ToArray() });
                }
            }
            return z;
        }
        int stride = z.Version == ZarVersion.Gar2 ? 12 : 8, nameAt = z.Version == ZarVersion.Gar2 ? 8 : 4;
        for (int i = 0; i < numFiles; i++)
        {
            int size = (int)U32(d, fileTable + i * stride);
            string name = Str(d, (int)U32(d, fileTable + i * stride + nameAt), 0xFF);
            int at = (int)U32(d, dataTable + i * 4);
            if (at < 0 || at + size > d.Length) throw new InvalidDataException($"{name}: data outside the archive");
            z.Files.Add(new Entry { Name = name, Data = d.AsSpan(at, size).ToArray() });
        }
        return z;
    }

    /// Writes ZAR1 or GAR2 (GAR5 archives are written as GAR2), data aligned to 0x80, then compressed like the original.
    public byte[] Write(bool compress = true)
    {
        bool gar = Version != ZarVersion.Zar1;
        var typeNames = Files.Select(f => f.Type).Distinct().ToList();
        var o = new List<byte>(new byte[0x20]);
        void Align(int a) { while (o.Count % a != 0) o.Add(0); }
        void U32At(int at, uint v) { var b = BitConverter.GetBytes(v); for (int k = 0; k < 4; k++) o[at + k] = b[k]; }
        void AddU32(uint v) => o.AddRange(BitConverter.GetBytes(v));
        void AddStr(string s) { o.AddRange(Encoding.ASCII.GetBytes(s)); o.Add(0); }

        int typeTable = o.Count;
        o.AddRange(new byte[typeNames.Count * 0x10]);
        for (int t = 0; t < typeNames.Count; t++)
        {
            var idx = Files.Select((f, i) => (f, i)).Where(x => x.f.Type == typeNames[t]).Select(x => x.i).ToList();
            int nameOff = o.Count; AddStr(typeNames[t]); Align(4);
            int listOff = o.Count; foreach (var i in idx) AddU32((uint)i);
            int te = typeTable + t * 0x10;
            U32At(te, (uint)idx.Count); U32At(te + 4, (uint)listOff); U32At(te + 8, (uint)nameOff); U32At(te + 12, 0xFFFFFFFF);
        }
        int fileTable = o.Count, stride = gar ? 12 : 8;
        o.AddRange(new byte[Files.Count * stride]);
        for (int i = 0; i < Files.Count; i++)
        {
            int fe = fileTable + i * stride;
            U32At(fe, (uint)Files[i].Data.Length);
            int full = o.Count; AddStr(Files[i].Name);
            if (gar)
            {
                int shortName = o.Count; AddStr(Path.GetFileNameWithoutExtension(Files[i].Name));
                U32At(fe + 4, (uint)shortName); U32At(fe + 8, (uint)full);
            }
            else U32At(fe + 4, (uint)full);
            Align(4);
        }
        int dataTable = o.Count;
        o.AddRange(new byte[Files.Count * 4]);
        for (int i = 0; i < Files.Count; i++)
        {
            Align(0x80);
            U32At(dataTable + i * 4, (uint)o.Count);
            o.AddRange(Files[i].Data);
        }
        Align(4);
        var b = o.ToArray();
        Encoding.ASCII.GetBytes(gar ? "GAR\x02" : "ZAR\x01").CopyTo(b, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)b.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(8), (ushort)typeNames.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0x0A), (ushort)Files.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x0C), (uint)typeTable);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x10), (uint)fileTable);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x14), (uint)dataTable);
        var cn = Encoding.ASCII.GetBytes((Codename.Length > 0 ? Codename : gar ? "jenkins" : "queen").PadRight(8, '\0')[..8]);
        cn.CopyTo(b, 0x18);
        return compress ? Lz11.Pack(b, Compression) : b;
    }

    static ushort U16(byte[] d, int at) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at));
    static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));
    static string Str(byte[] d, int at, int max)
    {
        int e = at;
        while (e < d.Length && e < at + max && d[e] != 0) e++;
        return Encoding.ASCII.GetString(d, at, e - at);
    }
}
