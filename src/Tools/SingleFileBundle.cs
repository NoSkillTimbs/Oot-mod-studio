using System.IO.Compression;

namespace OotModStudio.Tools;

/// Reads a .NET single-file app (like the RESTBL Calculator's restbl.exe) and lists or extracts the assemblies bundled
/// in it. The layout is the .NET host's bundle format: a 32-byte marker in the exe, preceded by the offset of the bundle
/// header; the header lists every file's offset, size and (version 6+) compressed size (raw deflate).
public static class SingleFileBundle
{
    static readonly byte[] Marker =
    [
        0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
        0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae,
    ];

    public sealed record Entry(string Path, long Offset, long Size, long CompressedSize, byte Type);

    public static List<Entry> List(string exe)
    {
        using var fs = File.OpenRead(exe);
        return Read(fs);
    }

    static List<Entry> Read(FileStream fs)
    {
        long markerAt = FindMarker(fs);
        if (markerAt < 8) throw new InvalidDataException($"{Path.GetFileName(fs.Name)} is not a .NET single-file app");
        var br = new BinaryReader(fs);
        fs.Position = markerAt - 8;
        long header = br.ReadInt64();
        if (header <= 0 || header >= fs.Length) throw new InvalidDataException("bundle header offset out of range");
        fs.Position = header;
        uint major = br.ReadUInt32(); br.ReadUInt32();
        int count = br.ReadInt32();
        br.ReadString();   // bundle id
        if (major >= 2) { br.ReadInt64(); br.ReadInt64(); br.ReadInt64(); br.ReadInt64(); br.ReadUInt64(); }
        if (count < 0 || count > 100_000) throw new InvalidDataException("bad bundle file count");
        var list = new List<Entry>(count);
        for (int i = 0; i < count; i++)
        {
            long off = br.ReadInt64(), size = br.ReadInt64(), comp = major >= 6 ? br.ReadInt64() : 0;
            byte type = br.ReadByte();
            list.Add(new Entry(br.ReadString(), off, size, comp, type));
        }
        return list;
    }

    public static byte[] ReadFile(string exe, Entry e)
    {
        using var fs = File.OpenRead(exe);
        fs.Position = e.Offset;
        if (e.CompressedSize == 0)
        {
            var b = new byte[e.Size];
            fs.ReadExactly(b);
            return b;
        }
        var packed = new byte[e.CompressedSize];
        fs.ReadExactly(packed);
        using var z = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress);
        var outp = new byte[e.Size];
        z.ReadExactly(outp);
        return outp;
    }

    /// The bundled file of that name (e.g. "RstbSharp.dll"), or null.
    public static byte[]? Extract(string exe, string fileName)
    {
        var e = List(exe).FirstOrDefault(x => Path.GetFileName(x.Path).Equals(fileName, StringComparison.OrdinalIgnoreCase));
        return e == null ? null : ReadFile(exe, e);
    }

    static long FindMarker(FileStream fs)
    {
        // the marker sits in the host's data section, near the start; scan in overlapping chunks
        const int chunk = 1 << 20;
        var buf = new byte[chunk + Marker.Length];
        long pos = 0;
        while (pos < fs.Length)
        {
            fs.Position = pos;
            int n = fs.Read(buf, 0, buf.Length);
            if (n < Marker.Length) break;
            int i = buf.AsSpan(0, n).IndexOf(Marker);
            if (i >= 0) return pos + i;
            pos += chunk;
        }
        return -1;
    }
}
