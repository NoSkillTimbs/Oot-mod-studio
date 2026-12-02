using System.IO.Compression;
using System.Text;

namespace OotModStudio.Import.Source.Otr;

/// A minimal MPQ reader (what StormLib writes for Ship of Harkinian .otr files): the header (v1/v2, also behind a
/// user-data header), the encrypted hash and block tables, the (listfile), and files stored plain, as one unit, or in
/// sectors compressed with zlib. Encrypted files are decrypted with the standard key. Not supported: PKWARE implode,
/// bzip2, LZMA, Huffman/ADPCM sectors and patch files (they report an error).
public sealed class MpqArchive : IResourceArchive
{
    readonly FileStream _fs;
    readonly long _base;
    readonly int _sectorSize;
    readonly HashEntry[] _hash;
    readonly BlockEntry[] _block;
    public string Name { get; }
    public IReadOnlyList<string> Files { get; }
    readonly Dictionary<string, string> _real = null!;   // listed name with '/' -> the name as stored

    readonly record struct HashEntry(uint A, uint B, ushort Locale, ushort Platform, uint Block);
    readonly record struct BlockEntry(long Pos, uint CSize, uint FSize, uint Flags);

    const uint FileImplode = 0x100, FileCompress = 0x200, FileEncrypted = 0x10000, FileFixKey = 0x20000, FilePatch = 0x100000,
               FileSingleUnit = 0x1000000, FileDeleteMarker = 0x2000000, FileSectorCrc = 0x4000000, FileExists = 0x80000000;

    public MpqArchive(string file)
    {
        Name = Path.GetFileName(file);
        _fs = File.OpenRead(file);
        try
        {
            _base = FindHeader();
            var h = ReadAt(_base, 0x2C);
            uint headerSize = U32(h, 4);
            ushort version = U16(h, 0x0C);
            _sectorSize = 512 << U16(h, 0x0E);
            long hashPos = U32(h, 0x10), blockPos = U32(h, 0x14);
            int hashCount = (int)U32(h, 0x18), blockCount = (int)U32(h, 0x1C);
            if (version >= 1 && headerSize >= 0x2C)
            {
                hashPos |= (long)U16(h, 0x28) << 32;
                blockPos |= (long)U16(h, 0x2A) << 32;
            }
            if (hashCount <= 0 || blockCount < 0 || hashCount > 1 << 24 || blockCount > 1 << 24) throw new InvalidDataException("MPQ tables have impossible sizes");
            var ht = Decrypt(ReadAt(_base + hashPos, hashCount * 16), HashString("(hash table)", 3));
            _hash = new HashEntry[hashCount];
            for (int i = 0; i < hashCount; i++)
                _hash[i] = new HashEntry(U32(ht, i * 16), U32(ht, i * 16 + 4), U16(ht, i * 16 + 8), U16(ht, i * 16 + 10), U32(ht, i * 16 + 12));
            var bt = Decrypt(ReadAt(_base + blockPos, blockCount * 16), HashString("(block table)", 3));
            _block = new BlockEntry[blockCount];
            for (int i = 0; i < blockCount; i++)
                _block[i] = new BlockEntry(U32(bt, i * 16), U32(bt, i * 16 + 4), U32(bt, i * 16 + 8), U32(bt, i * 16 + 12));
            var list = ReadByName("(listfile)") ?? throw new InvalidDataException("the MPQ has no (listfile); its file names can't be listed");
            var names = Encoding.UTF8.GetString(list).Split(['\r', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            _real = new(StringComparer.Ordinal);
            foreach (var n in names)
                if (Find(n) >= 0) _real.TryAdd(n.Replace('\\', '/'), n);
            Files = _real.Keys.ToList();
        }
        catch { _fs.Dispose(); throw; }
    }

    long FindHeader()
    {
        for (long off = 0; off + 32 <= _fs.Length && off < 1L << 30; off += 512)
        {
            var m = ReadAt(off, 16);
            if (m[0] == 'M' && m[1] == 'P' && m[2] == 'Q')
            {
                if (m[3] == 0x1A) return off;
                if (m[3] == 0x1B) return off + U32(m, 8);      // user data header -> archive header
            }
        }
        throw new InvalidDataException("not an MPQ archive (no MPQ header)");
    }

    public byte[]? Read(string path)
    {
        if (_real.TryGetValue(path, out var stored)) path = stored;
        var r = ReadByName(path);
        if (r == null && path.Contains('/')) r = ReadByName(path.Replace('/', '\\'));
        if (r == null && path.Contains('\\')) r = ReadByName(path.Replace('\\', '/'));
        return r;
    }

    byte[]? ReadByName(string name)
    {
        int bi = Find(name);
        if (bi < 0) return null;
        var b = _block[bi];
        if ((b.Flags & FileExists) == 0 || (b.Flags & FileDeleteMarker) != 0) return null;
        if ((b.Flags & FilePatch) != 0) throw new NotSupportedException($"{name}: MPQ patch files aren't supported");
        uint key = 0;
        if ((b.Flags & FileEncrypted) != 0)
        {
            string bare = name[(Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/')) + 1)..];
            key = HashString(bare, 3);
            if ((b.Flags & FileFixKey) != 0) key = (key + (uint)b.Pos) ^ b.FSize;
        }
        long pos = _base + b.Pos;
        bool compressed = (b.Flags & (FileCompress | FileImplode)) != 0;
        if ((b.Flags & FileSingleUnit) != 0 || !compressed && (b.Flags & FileEncrypted) == 0)
        {
            if (!compressed && (b.Flags & FileSingleUnit) == 0) return ReadAt(pos, (int)b.FSize);
            var raw = ReadAt(pos, (int)b.CSize);
            if (key != 0) raw = Decrypt(raw, key);
            return compressed && b.CSize < b.FSize ? Decompress(raw, (int)b.FSize, b.Flags, name) : raw;
        }
        // sectors
        int sectors = (int)((b.FSize + _sectorSize - 1) / _sectorSize);
        var output = new byte[b.FSize];
        if (!compressed)
        {
            for (int s = 0; s < sectors; s++)
            {
                int len = (int)Math.Min(_sectorSize, b.FSize - (long)s * _sectorSize);
                var data = Decrypt(ReadAt(pos + (long)s * _sectorSize, len), key + (uint)s);
                Buffer.BlockCopy(data, 0, output, s * _sectorSize, len);
            }
            return output;
        }
        int tableLen = (sectors + 1 + ((b.Flags & FileSectorCrc) != 0 ? 1 : 0)) * 4;
        var table = ReadAt(pos, tableLen);
        if (key != 0) table = Decrypt(table, key - 1);
        for (int s = 0; s < sectors; s++)
        {
            uint start = U32(table, s * 4), end = U32(table, s * 4 + 4);
            int want = (int)Math.Min(_sectorSize, b.FSize - (long)s * _sectorSize);
            if (end < start || end - start > _sectorSize * 2) throw new InvalidDataException($"{name}: bad MPQ sector table");
            var data = ReadAt(pos + start, (int)(end - start));
            if (key != 0) data = Decrypt(data, key + (uint)s);
            var plain = data.Length < want ? Decompress(data, want, b.Flags, name) : data;
            Buffer.BlockCopy(plain, 0, output, s * _sectorSize, Math.Min(want, plain.Length));
        }
        return output;
    }

    static byte[] Decompress(byte[] data, int size, uint flags, string name)
    {
        if ((flags & FileImplode) != 0) throw new NotSupportedException($"{name}: PKWARE-imploded MPQ files aren't supported");
        byte mask = data[0];
        if (mask == 0x02)
        {
            using var z = new ZLibStream(new MemoryStream(data, 1, data.Length - 1), CompressionMode.Decompress);
            var o = new byte[size];
            int got = 0, n;
            while (got < size && (n = z.Read(o, got, size - got)) > 0) got += n;
            return o;
        }
        string what = mask switch { 0x08 => "PKWARE", 0x10 => "bzip2", 0x12 => "LZMA", 0x01 => "Huffman", 0x40 or 0x80 => "ADPCM", _ => $"0x{mask:X2}" };
        throw new NotSupportedException($"{name}: MPQ {what} compression isn't supported (only zlib); re-save the pack as .o2r");
    }

    int Find(string name)
    {
        if (_hash.Length == 0) return -1;
        uint start = HashString(name, 0), a = HashString(name, 1), b = HashString(name, 2);
        int n = _hash.Length;
        for (int k = 0, i = (int)(start & (uint)(n - 1)); k < n; k++, i = (i + 1) % n)
        {
            var h = _hash[i];
            if (h.Block == 0xFFFFFFFF) return -1;
            if (h.A == a && h.B == b && h.Block != 0xFFFFFFFE && h.Block < _block.Length) return (int)h.Block;
        }
        return -1;
    }

    byte[] ReadAt(long pos, int len)
    {
        var b = new byte[Math.Max(0, len)];
        lock (_fs)
        {
            _fs.Position = pos;
            int got = 0, n;
            while (got < len && (n = _fs.Read(b, got, len - got)) > 0) got += n;
        }
        return b;
    }

    static uint U32(byte[] b, int o) => o + 4 <= b.Length ? BitConverter.ToUInt32(b, o) : 0;
    static ushort U16(byte[] b, int o) => o + 2 <= b.Length ? BitConverter.ToUInt16(b, o) : (ushort)0;

    // ------------------------------------------------------------------ MPQ crypto

    static readonly uint[] Crypt = MakeCrypt();
    static uint[] MakeCrypt()
    {
        var t = new uint[0x500];
        uint seed = 0x00100001;
        for (int i = 0; i < 0x100; i++)
            for (int j = 0, idx = i; j < 5; j++, idx += 0x100)
            {
                seed = (seed * 125 + 3) % 0x2AAAAB;
                uint t1 = (seed & 0xFFFF) << 16;
                seed = (seed * 125 + 3) % 0x2AAAAB;
                t[idx] = t1 | seed & 0xFFFF;
            }
        return t;
    }

    public static uint HashString(string s, int type)
    {
        uint s1 = 0x7FED7FED, s2 = 0xEEEEEEEE;
        foreach (char c0 in s)
        {
            char c = char.ToUpperInvariant(c0);   // SoH's archives hash '/' as it is (not as '\'): checked on real packs
            s1 = Crypt[type * 0x100 + (c & 0xFF)] ^ (s1 + s2);
            s2 = (c & 0xFFu) + s1 + s2 + (s2 << 5) + 3;
        }
        return s1;
    }

    static byte[] Decrypt(byte[] data, uint key)
    {
        if (key == 0) return data;
        var o = (byte[])data.Clone();
        uint s2 = 0xEEEEEEEE;
        for (int i = 0; i + 4 <= o.Length; i += 4)
        {
            s2 += Crypt[0x400 + (key & 0xFF)];
            uint v = BitConverter.ToUInt32(o, i) ^ (key + s2);
            key = ((~key << 0x15) + 0x11111111) | key >> 0x0B;
            s2 = v + s2 + (s2 << 5) + 3;
            BitConverter.TryWriteBytes(o.AsSpan(i), v);
        }
        return o;
    }

    public void Dispose() => _fs.Dispose();
}
