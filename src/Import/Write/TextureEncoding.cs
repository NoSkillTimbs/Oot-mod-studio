using System.Buffers.Binary;
using System.Security.Cryptography;

namespace OotModStudio.Import.Write;

/// How many threads the import's texture encoding may use, by the low-spec rule: at most one fewer than the
/// processor count (the window keeps a core), and fewer on machines with little memory, where each image being
/// encoded at once holds its own mip chain and encoder buffers (under 6 GB: 2; under 3 GB: 1).
/// The app's shared thread policy (<see cref="Workspace.Throttle.Cpu"/>: at most 6, 2 under 8 GB) caps it too, so an
/// import doesn't take more of a weak PC than the rest of the app's background work.
public static class EncodeThreads
{
    public static int Budget => Math.Min(Workspace.Throttle.Cpu, For(Environment.ProcessorCount, TotalMemoryBytes()));

    public static int For(int processors, long memoryBytes)
    {
        int n = Math.Max(1, processors - 1);
        const long GB = 1L << 30;
        if (memoryBytes > 0 && memoryBytes < 3 * GB) return 1;
        if (memoryBytes > 0 && memoryBytes < 6 * GB) return Math.Min(n, 2);
        return n;
    }

    static long TotalMemoryBytes()
    {
        try { return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes; } catch { return 0; }
    }
}

/// Encoded BC7 mip chains kept on disk by content (the image's bytes, size and format, the encoder settings), so
/// importing again with the same textures skips the encoding: about 85% of an import's time. A hit gives back the
/// very bytes the encoder gave (the file stores a SHA-256 of them and is checked on every read; a damaged or cut
/// short file is a miss and is made again). Files are written to a temporary name and moved into place. The folder is
/// kept under <see cref="MaxBytes"/> by removing the least recently used files.
public static class EncodedTextureCache
{
    const uint Magic = 0x43374342;   // "BC7C"
    /// The encoder and its settings: part of every key, so a change of either never reuses old results.
    /// (v2, 11-27: the mips are built by <see cref="ColourPipeline"/>, which adds its own version and the request to the key.)
    public const string Version = "bcn-2.2.1|levels-encoded-one-by-one|v2";

    /// Where the files go; null = off (tests set their own folder).
    public static string? Folder { get; set; } = Path.Combine(Workspace.AppPaths.Local, "texture_cache");
    public static long MaxBytes { get; set; } = 512L << 20;

    /// <param name="variant">everything else that decides the bytes (the colour pipeline's version, the texture's use,
    /// alpha rule, cut-off and channel layout)</param>
    public static string Key(byte[] rgba, int width, int height, int format, string variant = "")
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> head = stackalloc byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(head, width);
        BinaryPrimitives.WriteInt32LittleEndian(head[4..], height);
        BinaryPrimitives.WriteInt32LittleEndian(head[8..], format);
        h.AppendData(System.Text.Encoding.ASCII.GetBytes(Version + "|" + variant));
        h.AppendData(head);
        h.AppendData(rgba, 0, Math.Min(rgba.Length, width * height * 4));
        return Convert.ToHexString(h.GetHashAndReset())[..32];
    }

    public static byte[][]? Get(string key)
    {
        if (Folder is not { } dir) return null;
        string path = Path.Combine(dir, key + ".bc7");
        try
        {
            if (!File.Exists(path)) return null;
            var b = File.ReadAllBytes(path);
            if (b.Length < 40 || BinaryPrimitives.ReadUInt32LittleEndian(b) != Magic) return null;
            int count = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4));
            var stored = b.AsSpan(8, 32);
            var body = b.AsSpan(40);
            if (!SHA256.HashData(body).AsSpan().SequenceEqual(stored)) return null;
            var mips = new byte[count][];
            int at = 0;
            for (int i = 0; i < count; i++)
            {
                if (at + 4 > body.Length) return null;
                int len = BinaryPrimitives.ReadInt32LittleEndian(body[at..]); at += 4;
                if (len < 0 || at + len > body.Length) return null;
                mips[i] = body.Slice(at, len).ToArray(); at += len;
            }
            if (at != body.Length) return null;
            try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch { }
            return mips;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Put(string key, byte[][] mips)
    {
        if (Folder is not { } dir) return;
        try
        {
            Directory.CreateDirectory(dir);
            int bodyLen = mips.Sum(m => 4 + m.Length);
            var b = new byte[40 + bodyLen];
            BinaryPrimitives.WriteUInt32LittleEndian(b, Magic);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), mips.Length);
            int at = 40;
            foreach (var m in mips) { BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at), m.Length); at += 4; m.CopyTo(b, at); at += m.Length; }
            SHA256.HashData(b.AsSpan(40)).CopyTo(b, 8);
            string path = Path.Combine(dir, key + ".bc7"), tmp = path + $".{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try { File.WriteAllBytes(tmp, b); File.Move(tmp, path, overwrite: true); }
            finally { try { File.Delete(tmp); } catch { } }
            Trim(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // a cache: never fails the build
    }

    static readonly object TrimLock = new();

    /// Removes the least recently used files while the folder is over <see cref="MaxBytes"/>.
    static void Trim(string dir)
    {
        lock (TrimLock)
        {
            var files = new DirectoryInfo(dir).GetFiles("*.bc7");
            long total = files.Sum(f => f.Length);
            if (total <= MaxBytes) return;
            foreach (var f in files.OrderBy(f => f.LastAccessTimeUtc > f.LastWriteTimeUtc ? f.LastAccessTimeUtc : f.LastWriteTimeUtc))
            {
                if (total <= MaxBytes * 3 / 4) break;
                try { long l = f.Length; f.Delete(); total -= l; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
