using System.IO.Compression;

namespace OotModStudio.Import.Source.Otr;

/// A Ship of Harkinian resource archive: .o2r (ZIP) or .otr (MPQ). Paths use '/'.
public interface IResourceArchive : IDisposable
{
    string Name { get; }
    IReadOnlyList<string> Files { get; }
    byte[]? Read(string path);
}

public static class ResourceArchive
{
    public static bool IsArchive(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".otr" or ".o2r";

    /// Opens by content (a .otr renamed .o2r still opens): "PK" = ZIP, "MPQ" = MPQ.
    public static IResourceArchive Open(string file)
    {
        var head = new byte[4];
        using (var fs = File.OpenRead(file)) _ = fs.Read(head, 0, 4);
        if (head[0] == 'P' && head[1] == 'K') return new ZipResourceArchive(file);
        return new MpqArchive(file);
    }

    /// libultraship's CRC64 of a resource path (no final inversion): display lists name other resources by it.
    public static ulong Crc64(string s)
    {
        ulong crc = ulong.MaxValue;
        foreach (char ch in s) crc = Table[(byte)(crc >> 56) ^ (byte)ch] ^ crc << 8;
        return crc;
    }

    static readonly ulong[] Table = MakeTable();
    static ulong[] MakeTable()
    {
        const ulong poly = 0x42F0E1EBA9EA3693;
        var t = new ulong[256];
        for (int i = 0; i < 256; i++)
        {
            ulong c = (ulong)i << 56;
            for (int k = 0; k < 8; k++) c = (c & 0x8000000000000000) != 0 ? c << 1 ^ poly : c << 1;
            t[i] = c;
        }
        return t;
    }
}

public sealed class ZipResourceArchive : IResourceArchive
{
    readonly ZipArchive _zip;
    readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.Ordinal);
    public string Name { get; }
    public IReadOnlyList<string> Files { get; }

    public ZipResourceArchive(string file)
    {
        Name = Path.GetFileName(file);
        _zip = ZipFile.OpenRead(file);
        foreach (var e in _zip.Entries)
        {
            if (e.FullName.EndsWith('/')) continue;
            _entries.TryAdd(e.FullName.Replace('\\', '/'), e);
        }
        Files = _entries.Keys.ToList();
    }

    public byte[]? Read(string path)
    {
        if (!_entries.TryGetValue(path, out var e)) return null;
        lock (_zip)
        {
            using var s = e.Open();
            var ms = new MemoryStream((int)Math.Max(0, e.Length));
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    public void Dispose() => _zip.Dispose();
}
