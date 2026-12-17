using System.Buffers.Binary;
using System.Globalization;
using OotModStudio.Schedule;
using RestblCalculator.Core;
using SarcSharp;
using ZsDicSharp;
using ZstdSharp;

namespace OotModStudio.Containers;

// The game's containers in one place: which zstd dictionaries a dump uses, .zs (de)compression, SARC archives and
// BYML documents. Everything that reads or writes the game's packed files goes through these, so the catalog, the
// RESTBL/deploy code and the editors agree byte for byte. ContainersGoldenTests holds them to the bytes the app
// produced before they were consolidated, on a sample of the real game files.

/// <summary>
/// Which zstd dictionary pack (Pack/ZsDic.pack.zs: zs.zsdic, pack.zsdic, bcett.byml.zsdic) is used for the active dump.
/// The rule, everywhere: <b>the dump's own Pack/ZsDic.pack.zs</b> (the base + update layering the dump reads, so an
/// update's pack wins); only when the dump has none (a Model-only folder, no dump set) the data folder's copy — the
/// RESTBL Calculator's &lt;DataRoot&gt;/oot/ZsDic.pack.zs, or the merged app-owned GameData copy for game versions the
/// Calculator doesn't ship. For OoT 1.0 and 1.1.1 all of these are the same bytes (ContainersGoldenTests).
/// </summary>
public static class ZsDictionaries
{
    /// Where a dump keeps its pack.
    public const string RomfsPath = "Pack/ZsDic.pack.zs";

    /// The pack's file name inside a data folder.
    public const string FileName = "ZsDic.pack.zs";

    /// The Calculator data folder's pack for a game (&lt;dataRoot&gt;/oot/ZsDic.pack.zs); null without a data root.
    public static string? DataPack(string? dataRoot, string gameId = Oot.OotId) =>
        string.IsNullOrWhiteSpace(dataRoot) ? null : Path.Combine(dataRoot, gameId, FileName);

    /// Applies the rule: the dump's own pack when it has one, else the first fallback file that exists; null = none.
    public static byte[]? Choose(byte[]? dumpPack, params string?[] fallbackFiles)
    {
        if (dumpPack != null) return dumpPack;
        foreach (var f in fallbackFiles)
            if (!string.IsNullOrEmpty(f) && File.Exists(f)) return File.ReadAllBytes(f);
        return null;
    }
}

/// <summary>
/// zstd for the game's .zs files with one dictionary pack (see <see cref="ZsDictionaries"/>). Thread-safe: each worker
/// thread keeps its own (de)compressors. A frame that names a dictionary the pack doesn't hold is an
/// <see cref="InvalidDataException"/> (never a silent guess).
/// </summary>
public sealed class GameZstd : IDisposable
{
    readonly ZsDic _zs;
    readonly Dictionary<uint, byte[]> _byId = [];
    readonly ThreadLocal<Dictionary<uint, Decompressor>> _workers = new(() => [], trackAllValues: true);

    /// A decoder with no dictionaries (plain zstd frames only).
    public static GameZstd Dictionaryless { get; } = new(null);

    /// <param name="pack">Contents of ZsDic.pack.zs (zstd-compressed SARC of *.zsdic). Null = plain zstd only.</param>
    public GameZstd(byte[]? pack)
    {
        _zs = pack != null ? ZsDic.FromPack(pack) : ZsDic.Dictionaryless();
        if (pack != null)
            foreach (var (name, data) in GameSarc.Read(Dictionaryless.Decompress(pack)))
                if (name.EndsWith(".zsdic", StringComparison.OrdinalIgnoreCase) && data.Length > 8)
                {
                    _byId[BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4))] = data;
                    if (Path.GetFileName(name) == "zs.zsdic") _zsDictionary = data;
                }
    }

    internal static int LargeFile = 1 << 20;   // a test compares with files packed the slow way
    readonly byte[]? _zsDictionary;   // the one the game packs *.zs with

    /// How many dictionaries the pack held.
    public int DictionaryCount => _byId.Count;

    public static bool IsZstd(ReadOnlySpan<byte> d) => d.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(d) == 0xFD2FB528;

    /// The dictionary a frame names (0: none).
    public static uint FrameDictionaryId(ReadOnlySpan<byte> frame) => ZsDic.FrameDictionaryId(frame);

    /// File types the game stores as plain zstd, with no dictionary (every vanilla file checked, see
    /// DictionaryRuleTests: textures, sound banks, .bcul, the RESTBL, the RSDB tables (.rstbl.byml) and the System
    /// .atbl/.heapdef tables). Compressed with a dictionary the game can't read them: a texture then falls back to a
    /// default (flat grey, or glowing white in daylight), a sound bank goes silent.
    public static bool StoredWithoutDictionary(string path) =>
        path.EndsWith(".bntx.zs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".bars.zs", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".bcul.zs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".rsizetable.zs", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".rstbl.byml.zs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".atbl.byml.zs", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".heapdef.byml.zs", StringComparison.OrdinalIgnoreCase);

    /// Decompresses a .zs frame; other data comes back unchanged. A frame naming a dictionary is read with it. A frame
    /// naming none is plain zstd; with <paramref name="path"/> it is read the way the RESTBL Calculator reads that file
    /// type (its dictionary loaded: the same bytes for a plain frame, and it also opens a frame packed with the
    /// dictionary but without its id).
    public byte[] Decompress(byte[] data, string? path = null)
    {
        if (!IsZstd(data)) return data;
        uint id = FrameDictionaryId(data);
        if (id == 0 && path != null) return _zs.Decompress(data, path);
        if (id != 0 && !_byId.ContainsKey(id)) throw new InvalidDataException($"zstd frame needs dictionary {id:X8}, which ZsDic.pack.zs does not hold");
        var map = _workers.Value!;
        if (!map.TryGetValue(id, out var dec))
        {
            dec = new Decompressor();
            if (id != 0) dec.LoadDictionary(_byId[id]);
            map[id] = dec;
        }
        ulong size = Decompressor.GetDecompressedSize(data);
        if (size > 0 && size < int.MaxValue)
        {
            var dst = new byte[size];
            int n = dec.Unwrap((ReadOnlySpan<byte>)data, (Span<byte>)dst);
            return n == dst.Length ? dst : dst[..n];
        }
        return dec.Unwrap(data).ToArray();
    }

    /// Compresses the way the game does: plain (level 16, with its content size) for the types it stores without a
    /// dictionary, else zs.zsdic for *.zs, pack.zsdic for *.pack.zs, bcett.byml.zsdic for *.bcett.byml.zs.
    /// A large model or animation file is packed faster (<see cref="LargeFile"/>).
    public byte[] Compress(byte[] plain, string path)
    {
        if (StoredWithoutDictionary(path))
        {
            using var c = new Compressor(16);
            c.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_contentSizeFlag, 1);
            return c.Wrap(plain).ToArray();
        }
        // a fitted animation set (90 MB) took 15 seconds at level 16; at 9 it takes one and is 6 % bigger
        if (plain.Length > LargeFile && _zsDictionary != null && path.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase))
        {
            using var c = new Compressor(9);
            c.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_contentSizeFlag, 1);
            c.LoadDictionary(_zsDictionary);
            return c.Wrap(plain).ToArray();
        }
        return _zs.Compress(plain, path);
    }

    public void Dispose()
    {
        if (ReferenceEquals(this, Dictionaryless)) return;
        foreach (var m in _workers.Values) foreach (var d in m.Values) d.Dispose();
        _workers.Dispose();
        _zs.Dispose();
    }
}

/// <summary>
/// SARC archives, one implementation (SarcSharp): it writes the game's own archives back byte for byte (hash order,
/// the alignment each member had, hash key and byte order kept). New archives list members in name order with
/// SarcSharp's default 8-byte alignment.
/// </summary>
public static class GameSarc
{
    public static bool IsSarc(ReadOnlySpan<byte> d) => d.Length >= 0x20 && d[..4].SequenceEqual("SARC"u8);

    /// The archive as SarcSharp's model (members in file order, hash key, byte order, alignments).
    public static SarcFile Open(byte[] plain) => SarcFile.FromBinary(plain);

    /// The members by name (a name listed twice: the last one).
    public static Dictionary<string, byte[]> Read(byte[] plain)
    {
        if (!IsSarc(plain)) throw new InvalidDataException("Not a SARC archive");
        var sarc = SarcFile.FromBinary(plain);
        var res = new Dictionary<string, byte[]>(sarc.Entries.Count, StringComparer.Ordinal);
        foreach (var e in sarc.Entries) res[e.Name] = e.Data;
        return res;
    }

    /// The members as a SARC in name order: with the template's hash key and byte order, or the default header
    /// (a pack made from nothing) without one.
    public static byte[] Write(IReadOnlyDictionary<string, byte[]> files, byte[]? templatePlain = null)
    {
        var outSarc = new SarcFile();
        if (templatePlain != null) { var t = SarcFile.FromBinary(templatePlain); outSarc.HashKey = t.HashKey; outSarc.BigEndian = t.BigEndian; }
        foreach (var (name, data) in files.OrderBy(kv => kv.Key, StringComparer.Ordinal)) outSarc.Entries.Add(new SarcEntry(name, data));
        return outSarc.Write();
    }

    /// The archive with some members' bytes replaced (everything else as it was).
    public static byte[] ReplaceMembers(byte[] plainSarc, IReadOnlyDictionary<string, byte[]> members)
    {
        var sarc = SarcFile.FromBinary(plainSarc);
        foreach (var (member, data) in members)
        {
            int i = sarc.Entries.FindIndex(e => e.Name == member);
            if (i < 0) throw new ArgumentException($"The pack has no {member}.");
            sarc.Entries[i] = sarc.Entries[i] with { Data = data };
        }
        return sarc.Write();
    }
}

/// <summary>
/// BYML documents. One parser and one game-layout writer (<see cref="BymlDoc"/>: v2-v7, types kept, hash
/// dictionaries as <see cref="BymlHashDict"/>). <see cref="ParsePlain"/> is the simpler view the catalog code reads
/// (hash dictionaries as hex-keyed dictionaries). <see cref="WritePlain"/> is the older compact writer for that view,
/// kept for the callers that write with it (its bytes differ from the game's layout).
/// </summary>
public static class GameByml
{
    public static bool IsByml(ReadOnlySpan<byte> d) => d.Length >= 16 && d[0] == (byte)'Y' && d[1] == (byte)'B';

    /// The document read leniently (node types the reader doesn't know become "?TT:value" text, see
    /// <see cref="BymlDoc.Parse(byte[], out ushort, bool)"/>) with hash dictionaries turned into dictionaries keyed by
    /// the hash in hex ("1A2B"), as <c>Catalog.Byml</c> has always given it.
    public static object? ParsePlain(byte[] b)
    {
        if (!IsByml(b)) throw new InvalidDataException("Not a little-endian BYML");
        return Plain(BymlDoc.Parse(b, out _, lenient: true));
    }

    static object? Plain(object? v)
    {
        switch (v)
        {
            case Dictionary<string, object?> d:
                foreach (var k in d.Keys.ToList()) if (d[k] is Dictionary<string, object?> or List<object?> or BymlHashDict) d[k] = Plain(d[k]);
                return d;
            case List<object?> l:
                for (int i = 0; i < l.Count; i++) if (l[i] is Dictionary<string, object?> or List<object?> or BymlHashDict) l[i] = Plain(l[i]);
                return l;
            case BymlHashDict h:
                var res = new Dictionary<string, object?>(h.Items.Count, StringComparer.Ordinal);
                foreach (var (key, x) in h.Items) res[key.ToString("X", CultureInfo.InvariantCulture)] = Plain(x);
                return res;
            default: return v;
        }
    }

    /// The compact writer for the plain view (<see cref="Catalog.BymlWriter"/>), unchanged.
    public static byte[] WritePlain(object? root, ushort version = 7) => Catalog.BymlWriter.Write(root, version);

    /// True when writing the plain view back gives a file that reads the same.
    public static bool PlainRoundTrips(byte[] byml) => Catalog.BymlWriter.RoundTrips(byml);
}
