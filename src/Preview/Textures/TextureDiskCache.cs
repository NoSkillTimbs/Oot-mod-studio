using System.Collections.Concurrent;
using System.Text;
using ZstdSharp;

namespace OotModStudio.Preview.Textures;

/// Decoded preview textures kept on disk between sessions, keyed by a hash of the texture file's bytes (and its name
/// and this format's version), so a texture is decoded once per content, not once per session. ASTC/BC decoding of a
/// 1536² texture takes 85–160 ms; reading it back (zstd level 1 over the RGBA) takes a few. Lossless: what comes back
/// is the decoded RGBA byte for byte.
///
/// Off until the app names a folder (<see cref="UseFolder"/>): tests and command-line tools don't write here. The
/// folder is bounded (<see cref="MaxBytes"/>): the least recently used files go first. Writes happen in the background
/// and never block a preview; a damaged or half-written file is simply a miss.
public static class TextureDiskCache
{
    const int Version = 1;
    const uint Magic = 0x43544D4F;   // "OMTC"
    /// The most the folder may hold.
    public static long MaxBytes { get; set; } = 1024L * 1024 * 1024;

    static string? _folder;
    static long _total = -1;   // bytes in the folder (-1: not counted yet)
    static readonly object Gate = new();
    static readonly ConcurrentDictionary<string, Task> Pending = new(StringComparer.Ordinal);

    /// The folder in use, or null when the cache is off.
    public static string? Folder => _folder;

    /// Turns the cache on (or moves it) for this process.
    public static void UseFolder(string? folder)
    {
        lock (Gate)
        {
            _folder = string.IsNullOrWhiteSpace(folder) ? null : folder;
            _total = -1;
        }
    }

    /// The key of a texture: its name and a hash of the file's bytes as read (compressed or not).
    public static string Key(string name, ReadOnlySpan<byte> fileBytes)
    {
        var h = System.IO.Hashing.XxHash128.Hash(fileBytes);
        var n = System.IO.Hashing.XxHash64.HashToUInt64(Encoding.UTF8.GetBytes(name));
        return $"{Convert.ToHexString(h)}{n:x16}v{Version}";
    }

    static string? PathOf(string key) => _folder is { } f ? Path.Combine(f, key + ".tex") : null;

    /// The decoded texture stored under <paramref name="key"/>, or null (not stored, cache off, unreadable).
    public static DecodedTexture? TryRead(string key, string name)
    {
        if (PathOf(key) is not { } path || Pending.ContainsKey(key)) return null;
        try
        {
            if (!File.Exists(path)) return null;
            byte[] file = File.ReadAllBytes(path);
            using var ms = new MemoryStream(file, writable: false);
            using var r = new BinaryReader(ms, Encoding.UTF8);
            if (r.ReadUInt32() != Magic || r.ReadInt32() != Version) return null;
            int w = r.ReadInt32(), h = r.ReadInt32();
            bool srgb = r.ReadBoolean();
            string format = r.ReadString();
            int len = r.ReadInt32();
            if (w <= 0 || h <= 0 || len != w * h * 4) return null;
            var rgba = new byte[len];
            using (var d = new Decompressor())
            {
                int got = d.Unwrap(file.AsSpan((int)ms.Position), rgba);
                if (got != len) return null;
            }
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // recently used
            return new DecodedTexture(name, w, h, rgba, srgb, format);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException or ZstdException or InvalidDataException) { return null; }
    }

    /// Stores a decoded texture in the background (once per key at a time).
    public static void WriteSoon(string key, DecodedTexture tex)
    {
        if (PathOf(key) is not { } path || File.Exists(path)) return;
        var task = new Task(() => { try { Write(path, tex); } finally { Pending.TryRemove(key, out _); } });
        if (!Pending.TryAdd(key, task)) return;
        task.Start(TaskScheduler.Default);
    }

    /// Waits for the writes still running (tests, measurements).
    public static void Flush() => Task.WaitAll(Pending.Values.ToArray());

    static void Write(string path, DecodedTexture tex)
    {
        string tmp = path + "." + Environment.CurrentManagedThreadId + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] packed;
            using (var c = new Compressor(1)) packed = c.Wrap(tex.Rgba).ToArray();
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var w = new BinaryWriter(fs, Encoding.UTF8))
            {
                w.Write(Magic); w.Write(Version); w.Write(tex.Width); w.Write(tex.Height); w.Write(tex.Srgb); w.Write(tex.Format ?? ""); w.Write(tex.Rgba.Length);
                w.Write(packed);
            }
            File.Move(tmp, path, overwrite: true);
            long size = new FileInfo(path).Length;
            lock (Gate)
            {
                if (_total < 0) _total = CountFolder();
                else _total += size;
                if (_total > MaxBytes) _total = Shrink((long)(MaxBytes * 0.8));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ZstdException)
        {
            try { File.Delete(tmp); } catch (Exception) { }
        }
    }

    static long CountFolder() => _folder is { } f && Directory.Exists(f) ? new DirectoryInfo(f).EnumerateFiles("*.tex").Sum(x => x.Length) : 0;

    /// Deletes the least recently used files until the folder holds at most <paramref name="target"/> bytes.
    static long Shrink(long target)
    {
        if (_folder is not { } f || !Directory.Exists(f)) return 0;
        var files = new DirectoryInfo(f).EnumerateFiles("*.tex").OrderBy(x => x.LastWriteTimeUtc).ToList();
        long total = files.Sum(x => x.Length);
        foreach (var x in files)
        {
            if (total <= target) break;
            try { x.Delete(); total -= x.Length; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return total;
    }
}
