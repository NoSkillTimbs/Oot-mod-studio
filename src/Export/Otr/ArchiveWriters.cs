using System.IO.Compression;
using System.Text;

namespace OotModStudio.Export.Otr;

/// .o2r: a ZIP of resources by path (Ship of Harkinian 8+, 2 Ship 2 Harkinian).
public static class O2rWriter
{
    public static void Write(string file, IReadOnlyDictionary<string, byte[]> resources)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        if (File.Exists(file)) File.Delete(file);
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (path, data) in resources.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var e = zip.CreateEntry(path, CompressionLevel.Optimal);
            using var s = e.Open();
            s.Write(data);
        }
    }
}

/// .otr: an MPQ archive (format 1 header, 4 KB sectors) as StormLib reads it: one block per file, zlib-compressed as
/// a single unit when that is smaller, encrypted hash and block tables, and a (listfile) with every name (SoH lists
/// archives through it).
public static class MpqWriter
{
    const uint FileExists = 0x80000000, FileCompress = 0x00000200, FileSingleUnit = 0x01000000;
    const int HeaderSize = 0x2C;

    public static void Write(string file, IReadOnlyDictionary<string, byte[]> resources)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var names = resources.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        var list = Encoding.UTF8.GetBytes(string.Join("\r\n", names.Append("(listfile)")) + "\r\n");
        var entries = names.Select(n => (Name: n, Data: resources[n])).Append((Name: "(listfile)", Data: list)).ToList();

        using var ms = new MemoryStream();
        ms.Write(new byte[HeaderSize]);
        var blocks = new List<(uint Pos, uint CSize, uint Size, uint Flags)>();
        foreach (var (_, data) in entries)
        {
            uint pos = (uint)ms.Position;
            var packed = Compress(data);
            if (packed != null && packed.Length + 1 < data.Length)
            {
                ms.WriteByte(0x02);   // zlib
                ms.Write(packed);
                blocks.Add((pos, (uint)(packed.Length + 1), (uint)data.Length, FileExists | FileCompress | FileSingleUnit));
            }
            else
            {
                ms.Write(data);
                blocks.Add((pos, (uint)data.Length, (uint)data.Length, FileExists | FileSingleUnit));
            }
        }
        // hash table: a power of two, at most 3/4 full
        int hashCount = 16;
        while (hashCount * 3 / 4 < entries.Count) hashCount *= 2;
        var hash = new uint[hashCount * 4];
        Array.Fill(hash, 0xFFFFFFFF);
        for (int b = 0; b < entries.Count; b++)
        {
            string n = entries[b].Name;
            int i = (int)(HashString(n, 0) & (uint)(hashCount - 1));
            while (hash[i * 4 + 3] != 0xFFFFFFFF) i = (i + 1) & (hashCount - 1);
            hash[i * 4] = HashString(n, 1); hash[i * 4 + 1] = HashString(n, 2);
            hash[i * 4 + 2] = 0;   // locale 0, platform 0
            hash[i * 4 + 3] = (uint)b;
        }
        var block = new uint[entries.Count * 4];
        for (int b = 0; b < blocks.Count; b++) { block[b * 4] = blocks[b].Pos; block[b * 4 + 1] = blocks[b].CSize; block[b * 4 + 2] = blocks[b].Size; block[b * 4 + 3] = blocks[b].Flags; }
        Encrypt(hash, HashString("(hash table)", 3));
        Encrypt(block, HashString("(block table)", 3));
        uint hashPos = (uint)ms.Position;
        foreach (var v in hash) ms.Write(BitConverter.GetBytes(v));
        uint blockPos = (uint)ms.Position;
        foreach (var v in block) ms.Write(BitConverter.GetBytes(v));
        uint archiveSize = (uint)ms.Length;

        ms.Position = 0;
        using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            w.Write(Encoding.ASCII.GetBytes("MPQ\x1A"));
            w.Write((uint)HeaderSize);
            w.Write(archiveSize);
            w.Write((ushort)1);         // format version 1 (the StormLib "v2" header, as SoH's own .otr files)
            w.Write((ushort)3);         // sector size 512 << 3
            w.Write(hashPos); w.Write(blockPos);
            w.Write((uint)hashCount); w.Write((uint)entries.Count);
            w.Write(0UL);               // hi-block table
            w.Write((ushort)0); w.Write((ushort)0);
        }
        File.WriteAllBytes(file, ms.ToArray());
    }

    static byte[]? Compress(byte[] d)
    {
        if (d.Length < 64) return null;
        using var o = new MemoryStream();
        using (var z = new ZLibStream(o, CompressionLevel.Optimal, leaveOpen: true)) z.Write(d);
        return o.ToArray();
    }

    // ------------------------------------------------------------------ StormLib's crypt table
    static readonly uint[] Crypt = BuildCrypt();
    static uint[] BuildCrypt()
    {
        var t = new uint[0x500];
        uint seed = 0x00100001;
        for (int i1 = 0; i1 < 0x100; i1++)
            for (int i2 = i1, k = 0; k < 5; k++, i2 += 0x100)
            {
                seed = (seed * 125 + 3) % 0x2AAAAB; uint a = (seed & 0xFFFF) << 16;
                seed = (seed * 125 + 3) % 0x2AAAAB; uint b = seed & 0xFFFF;
                t[i2] = a | b;
            }
        return t;
    }

    /// Upper-cased; '/' hashed as it is (like SoH's own .otr packs).
    public static uint HashString(string s, int type)
    {
        uint s1 = 0x7FED7FED, s2 = 0xEEEEEEEE;
        foreach (char c0 in s)
        {
            char c = char.ToUpperInvariant(c0);
            uint ch = (byte)c;
            s1 = Crypt[type * 0x100 + ch] ^ (s1 + s2);
            s2 = ch + s1 + s2 + (s2 << 5) + 3;
        }
        return s1;
    }

    static void Encrypt(uint[] data, uint key)
    {
        uint seed = 0xEEEEEEEE;
        for (int i = 0; i < data.Length; i++)
        {
            seed += Crypt[0x400 + (key & 0xFF)];
            uint plain = data[i];
            data[i] = plain ^ (key + seed);
            key = ((~key << 21) + 0x11111111) | (key >> 11);
            seed = plain + seed + (seed << 5) + 3;
        }
    }
}
