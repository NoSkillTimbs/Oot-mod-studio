using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using OotModStudio.Workspace;
using ZstdSharp;

namespace OotModStudio.Nup;

// Reader for the NUP1 Switch dump container, adapted from NUP Extractor (https://github.com/SPIN0ZAi/nup-extractor),
// MIT License, Copyright (c) 2026 ssola.
// Layout (little endian):
//   Superblock (128 B): "NUP\x01", u16 headerSize, u16 headerVersion, u64 tocOffset, u64 tocSize,
//                       byte[32] tocSha256, u64 blobOffset, u64 fileSize, u32 packageCount, u32 flags, byte[16] uuid
//   TOC: "TOC\x01", u32 pkgCount, u64 dirCount, u64 fileCount, u64 poolOffset, u64 poolSize (48 B header)
//        packages[pkgCount] (64 B), dirs[dirCount] (24 B), files[fileCount] (80 B), u32 children[], string pool
//   Children index into dirs when < dirCount, otherwise into files (index - dirCount).
//   File extents live in the blob area and are raw (codec 0) or a zstd frame (codec 1).
// An extracted romfs reads the same way (OfFolders): each folder is a package whose files are on disk.
public sealed class NupReader : IDisposable
{
    public const uint NoDir = uint.MaxValue;
    static readonly byte[] Magic = "NUP\x01"u8.ToArray();
    static readonly byte[] TocMagic = "TOC\x01"u8.ToArray();

    readonly FileStream? _file;
    FileStream _fs => _file ?? throw new InvalidOperationException("This is a romfs folder, not a .nup.");
    byte[] _pool = [];

    public string FilePath { get; }
    public NupSuperblock Super { get; } = new();
    public List<NupPackage> Packages { get; } = [];
    public List<NupDir> Dirs { get; } = [];
    public List<NupFile> Files { get; } = [];
    public List<uint> Children { get; } = [];

    public NupReader(string path)
    {
        FilePath = Path.GetFullPath(path.Trim().Trim('"', '\''));
        _file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
        try { ParseSuperblock(); ParseToc(); }
        catch { _fs.Dispose(); throw; }
    }

    NupReader(RomfsListing first) => FilePath = first.Folder;

    /// A romfs folder rather than a .nup.
    public bool IsFolder => _file == null;

    /// The romfs of an extracted dump, and a partial update's to lay over it, with the exefs beside each.
    public static NupReader OfFolders(IReadOnlyList<RomfsListing> layers)
    {
        var r = new NupReader(layers[0]);
        var children = new List<List<uint>>();
        var files = new List<(int Dir, NupFile File)>();
        uint Dir(string name, int parent)
        {
            uint i = (uint)r.Dirs.Count;
            r.Dirs.Add(new NupDir { Index = (int)i, Name = name });
            children.Add([]);
            if (parent >= 0) children[parent].Add(i);
            return i;
        }
        uint Tree(RomfsListing list, string name, uint root)
        {
            uint top = 0;
            for (int i = 0; i < list.Dirs.Count; i++)
                if (i == 0) top = Dir(name, (int)root); else Dir(list.Dirs[i].Name, (int)top + list.Dirs[i].Parent);
            var full = list.FullPaths();
            foreach (var f in list.Files)
                files.Add(((int)top + f.Dir, new NupFile { Index = files.Count, Name = f.Name, Size = (ulong)f.Size, ExtentSize = (ulong)f.Size, Folder = full[f.Dir], ModifiedTicks = f.Ticks }));
            return top;
        }
        foreach (var layer in layers)
        {
            int version = RomfsDump.TableVersion(layer.Folder) ?? 0;
            uint root = Dir("", -1), romfs = Tree(layer, "romfs", root), exefs = NoDir;
            if (Path.GetFileName(layer.Folder).Equals("romfs", StringComparison.OrdinalIgnoreCase) && Path.Combine(Path.GetDirectoryName(layer.Folder)!, "exefs") is var e && Directory.Exists(e))
                exefs = Tree(RomfsListing.Of(e), "exefs", root);
            r.Packages.Add(new NupPackage
            {
                Index = r.Packages.Count, Kind = (byte)(r.Packages.Count == 0 ? 0 : 1), IsWhole = layers.Count == 1, TitleId = Convert.ToUInt64(Mods.DeployTarget.TitleId, 16), RootDir = root, RomFsDir = romfs, ExeFsDir = exefs,
                Version = (uint)(version / 100 << 16 | version / 10 % 10 << 8 | version % 10),
            });
        }
        foreach (var (dir, f) in files) { children[dir].Add((uint)(r.Dirs.Count + f.Index)); r.Files.Add(f); }
        for (int i = 0; i < children.Count; i++)
        {
            (r.Dirs[i].FirstChild, r.Dirs[i].ChildCount) = ((uint)r.Children.Count, (uint)children[i].Count);
            r.Children.AddRange(children[i]);
        }
        return r;
    }

    byte[] ReadAt(long offset, int count)
    {
        var buf = new byte[count];
        int n = RandomAccess.Read(_fs.SafeFileHandle, buf, offset);
        if (n != count) throw new InvalidDataException($"Unexpected end of file at {offset}");
        return buf;
    }

    void ParseSuperblock()
    {
        long len = _fs.Length;
        if (len < 128) throw new InvalidDataException($"File too small for NUP header: {len} bytes");
        var h = ReadAt(0, 128).AsSpan();
        if (!h[..4].SequenceEqual(Magic)) throw new InvalidDataException("Not a NUP file (bad magic)");
        Super.HeaderSize = BinaryPrimitives.ReadUInt16LittleEndian(h[4..]);
        Super.HeaderVersion = BinaryPrimitives.ReadUInt16LittleEndian(h[6..]);
        Super.TocOffset = BinaryPrimitives.ReadUInt64LittleEndian(h[8..]);
        Super.TocSize = BinaryPrimitives.ReadUInt64LittleEndian(h[16..]);
        Super.TocSha256 = h.Slice(24, 32).ToArray();
        Super.BlobOffset = BinaryPrimitives.ReadUInt64LittleEndian(h[56..]);
        Super.FileSize = BinaryPrimitives.ReadUInt64LittleEndian(h[64..]);
        Super.PackageCount = BinaryPrimitives.ReadUInt32LittleEndian(h[72..]);
        Super.Flags = BinaryPrimitives.ReadUInt32LittleEndian(h[76..]);
        Super.Uuid = h.Slice(80, 16).ToArray();
        if (Super.FileSize != (ulong)len) throw new InvalidDataException($"NUP size mismatch: header {Super.FileSize} != actual {len}");
        if (Super.TocOffset < 128) throw new InvalidDataException("TOC offset is before header end");
        if (Super.BlobOffset < Super.TocOffset + Super.TocSize) throw new InvalidDataException("Blob offset overlaps TOC");
        if (Super.BlobOffset % 16 != 0) throw new InvalidDataException("Blob offset is not 16-byte aligned");
        if (Super.TocSize > int.MaxValue) throw new InvalidDataException("TOC too large");
    }

    void ParseToc()
    {
        var toc = ReadAt((long)Super.TocOffset, (int)Super.TocSize);
        if (!SHA256.HashData(toc).AsSpan().SequenceEqual(Super.TocSha256))
            throw new InvalidDataException("TOC SHA-256 mismatch: container is corrupt or modified");
        var t = toc.AsSpan();
        if (t.Length < 48 || !t[..4].SequenceEqual(TocMagic)) throw new InvalidDataException("Invalid TOC magic");
        uint pkgCount = BinaryPrimitives.ReadUInt32LittleEndian(t[4..]);
        ulong dirCount = BinaryPrimitives.ReadUInt64LittleEndian(t[8..]);
        ulong fileCount = BinaryPrimitives.ReadUInt64LittleEndian(t[16..]);
        ulong poolOff = BinaryPrimitives.ReadUInt64LittleEndian(t[24..]);
        ulong poolSize = BinaryPrimitives.ReadUInt64LittleEndian(t[32..]);
        if (pkgCount != Super.PackageCount) throw new InvalidDataException("Package count mismatch between superblock and TOC");
        if (poolOff + poolSize > (ulong)t.Length) throw new InvalidDataException("String pool out of TOC bounds");
        _pool = t.Slice((int)poolOff, (int)poolSize).ToArray();

        int p = 48;
        for (int i = 0; i < pkgCount; i++, p += 64)
        {
            var r = t.Slice(p, 64);
            Packages.Add(new NupPackage
            {
                Index = i,
                TitleId = BinaryPrimitives.ReadUInt64LittleEndian(r),
                RootDir = BinaryPrimitives.ReadUInt32LittleEndian(r[8..]),
                ExeFsDir = BinaryPrimitives.ReadUInt32LittleEndian(r[12..]),
                RomFsDir = BinaryPrimitives.ReadUInt32LittleEndian(r[16..]),
                Version = BinaryPrimitives.ReadUInt32LittleEndian(r[20..]),
                Kind = r[24],
                Flags = r[25],
                MetaOffset = BinaryPrimitives.ReadUInt64LittleEndian(r[32..]),
                MetaSize = BinaryPrimitives.ReadUInt32LittleEndian(r[40..]),
            });
        }
        for (ulong i = 0; i < dirCount; i++, p += 24)
        {
            var r = t.Slice(p, 24);
            Dirs.Add(new NupDir
            {
                Index = (int)i,
                Name = Pool(BinaryPrimitives.ReadUInt32LittleEndian(r), BinaryPrimitives.ReadUInt32LittleEndian(r[4..])),
                FirstChild = BinaryPrimitives.ReadUInt32LittleEndian(r[8..]),
                ChildCount = BinaryPrimitives.ReadUInt32LittleEndian(r[12..]),
            });
        }
        for (ulong i = 0; i < fileCount; i++, p += 80)
        {
            var r = t.Slice(p, 80);
            Files.Add(new NupFile
            {
                Index = (int)i,
                Name = Pool(BinaryPrimitives.ReadUInt32LittleEndian(r), BinaryPrimitives.ReadUInt32LittleEndian(r[4..])),
                Size = BinaryPrimitives.ReadUInt64LittleEndian(r[8..]),
                ExtentOffset = BinaryPrimitives.ReadUInt64LittleEndian(r[16..]),
                ExtentSize = BinaryPrimitives.ReadUInt64LittleEndian(r[24..]),
                Sha256 = r.Slice(32, 32).ToArray(),
                Codec = r[64],
                CodecFlags = r[65],
            });
        }
        int childCount = ((int)poolOff - p) / 4;
        for (int i = 0; i < childCount; i++, p += 4)
            Children.Add(BinaryPrimitives.ReadUInt32LittleEndian(t[p..]));
    }

    string Pool(uint off, uint len) => off + (ulong)len > (ulong)_pool.Length ? "" : Encoding.UTF8.GetString(_pool, (int)off, (int)len);

    public IEnumerable<NupNode> GetChildren(uint dirIndex)
    {
        if (dirIndex >= (uint)Dirs.Count) yield break;
        var d = Dirs[(int)dirIndex];
        ulong end = (ulong)d.FirstChild + d.ChildCount;
        for (ulong i = d.FirstChild; i < end && i < (ulong)Children.Count; i++)
        {
            uint c = Children[(int)i];
            if (c < (uint)Dirs.Count) yield return new NupNode(true, (int)c, Dirs[(int)c].Name);
            else if (c - (uint)Dirs.Count < (uint)Files.Count) yield return new NupNode(false, (int)(c - (uint)Dirs.Count), Files[(int)(c - (uint)Dirs.Count)].Name);
        }
    }

    /// Resolves a '/'-separated directory path (case-insensitive) under <paramref name="root"/>.
    public uint? ResolveDir(uint root, string relPath)
    {
        uint cur = root;
        foreach (var part in relPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            var hit = GetChildren(cur).FirstOrDefault(c => c.IsDir && c.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (hit.Name == null) return null;
            cur = (uint)hit.Index;
        }
        return cur;
    }

    /// Every file under a directory, with its path relative to that directory ('/' separated).
    public List<(int FileIndex, string RelPath)> GatherFiles(uint dirIndex, string prefix = "")
    {
        var list = new List<(int, string)>();
        var stack = new Stack<(uint, string)>();
        stack.Push((dirIndex, prefix));
        while (stack.Count > 0)
        {
            var (d, pre) = stack.Pop();
            foreach (var c in GetChildren(d))
            {
                string rel = pre.Length == 0 ? c.Name : pre + "/" + c.Name;
                if (c.IsDir) stack.Push(((uint)c.Index, rel)); else list.Add((c.Index, rel));
            }
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Item2, b.Item2));
        return list;
    }

    public Dictionary<ushort, byte[]> GetPackageMetadata(NupPackage pkg)
    {
        var dict = new Dictionary<ushort, byte[]>();
        if (pkg.MetaSize == 0 || pkg.MetaOffset + pkg.MetaSize > (ulong)_fs.Length) return dict;
        var m = ReadAt((long)pkg.MetaOffset, (int)pkg.MetaSize).AsSpan();
        int p = 0;
        while (p + 8 <= m.Length)
        {
            ushort key = BinaryPrimitives.ReadUInt16LittleEndian(m[p..]);
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(m[(p + 4)..]);
            p += 8;
            if (p + len > m.Length) break;
            dict[key] = m.Slice(p, (int)len).ToArray();
            p += (int)len;
        }
        return dict;
    }

    public Stream OpenFile(int fileIndex)
    {
        var f = Files[fileIndex];
        if (f.OnDisk is { } path) return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        if (f.ExtentOffset + f.ExtentSize > (ulong)_fs.Length) throw new InvalidDataException("Extent out of bounds for " + f.Name);
        Stream s = new SubStream(_fs.SafeFileHandle, (long)f.ExtentOffset, (long)f.ExtentSize);
        return f.Codec switch
        {
            0 => s,
            1 => new DecompressionStream(s),
            _ => throw new NotSupportedException($"Unknown NUP codec {f.Codec} for {f.Name}"),
        };
    }

    public byte[] ReadFile(int fileIndex)
    {
        var f = Files[fileIndex];
        if (f.OnDisk is { } path) return File.ReadAllBytes(path);
        if (f.Size == 0) return [];
        if (f.Size > int.MaxValue - 64) throw new InvalidOperationException($"{f.Name} is too large to load into memory; extract it instead.");
        using var s = OpenFile(fileIndex);
        var buf = new byte[f.Size];
        s.ReadExactly(buf);
        return buf;
    }

    public void ExtractTo(int fileIndex, Stream dest)
    {
        if (Files[fileIndex].Size == 0) return;
        using var s = OpenFile(fileIndex);
        s.CopyTo(dest, 1 << 17);
    }

    public void Dispose() => _file?.Dispose();
}

public sealed class NupSuperblock
{
    public ushort HeaderSize, HeaderVersion;
    public ulong TocOffset, TocSize, BlobOffset, FileSize;
    public byte[] TocSha256 = new byte[32];
    public uint PackageCount, Flags;
    public byte[] Uuid = new byte[16];
    public string FormattedUuid => new Guid(Uuid, bigEndian: true).ToString();
}

public sealed class NupPackage
{
    public int Index;
    public ulong TitleId;
    public uint RootDir, ExeFsDir, RomFsDir, Version;
    public byte Kind, Flags;
    public ulong MetaOffset;
    public uint MetaSize;
    /// A whole romfs folder: the base game, or its update with everything in it.
    public bool IsWhole;
    public string KindName => IsWhole ? "game" : Kind switch { 0 => "base", 1 => "update", 2 => "addon", 3 => "addon_update", 4 => "system", _ => $"kind{Kind}" };
    public string TitleIdHex => $"{TitleId:X16}";
    public string VersionStr => $"{Version >> 16}.{(Version >> 8) & 0xFF}.{Version & 0xFF}";
    public bool HasRomFs => RomFsDir != NupReader.NoDir;
    public bool HasExeFs => ExeFsDir != NupReader.NoDir;
}

public sealed class NupDir { public int Index; public string Name = ""; public uint FirstChild, ChildCount; }

public sealed class NupFile
{
    public int Index;
    public string Name = "";
    public ulong Size, ExtentOffset, ExtentSize;
    public byte[] Sha256 = [];   // none for a file on disk
    public byte Codec, CodecFlags;
    /// The folder on disk an extracted romfs' file is in (null: the file is in the .nup), and when it was written.
    public string? Folder;
    public long ModifiedTicks;
    public string? OnDisk => Folder == null ? null : Path.Combine(Folder, Name);
    public string CodecName => Codec == 1 ? "zstd" : "raw";
}

public readonly record struct NupNode(bool IsDir, int Index, string Name);

/// Read-only window over a region of a file, using positional reads so several can share one handle.
sealed class SubStream(Microsoft.Win32.SafeHandles.SafeFileHandle handle, long start, long length) : Stream
{
    long _pos;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => _pos; set => _pos = Math.Clamp(value, 0, length); }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        long left = length - _pos;
        if (left <= 0) return 0;
        if (buffer.Length > left) buffer = buffer[..(int)left];
        int n = RandomAccess.Read(handle, buffer, start + _pos);
        _pos += n;
        return n;
    }
    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset, SeekOrigin.Current => _pos + offset, _ => length + offset,
    };
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
