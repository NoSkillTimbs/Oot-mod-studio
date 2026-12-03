using System.Buffers.Binary;
using ZstdSharp;

// Adapted from BladesawStudios/ZsDicSharp (AGPL-3.0, https://github.com/BladesawStudios/ZsDicSharp): see Sarc.cs.
namespace ZsDicSharp;

public enum ZsDictionary { None, Common, Pack, BcettByml }

/// zstd with the game's dictionaries (Pack/ZsDic.pack.zs): zs.zsdic, pack.zsdic, bcett.byml.zsdic and any other by its
/// own name. Thread-safe: each thread keeps its own (de)compressors, with the dictionary loaded.
public sealed class ZsDic : IDisposable
{
    const uint DictionaryMagic = 0xEC30A437;

    readonly byte[]?[] _dictionaries = new byte[4][];
    readonly Dictionary<uint, byte[]> _byId = [];
    readonly Dictionary<string, byte[]> _extra = new(StringComparer.OrdinalIgnoreCase);

    sealed record Workers(Dictionary<object, Decompressor> D, Dictionary<(object, int), Compressor> C);
    readonly ThreadLocal<Workers> _workers = new(() => new([], []), trackAllValues: true);

    ZsDic() { }

    public static ZsDic Dictionaryless() => new();

    public static ZsDic FromPack(ReadOnlySpan<byte> pack)
    {
        var z = new ZsDic();
        var plain = IsCompressed(pack) ? z.Decompress(pack, ZsDictionary.None) : pack.ToArray();
        if (!plain.AsSpan().StartsWith("SARC"u8)) return z;
        foreach (var e in SarcSharp.SarcFile.FromBinary(plain).Entries)
        {
            if (e.Data.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(e.Data) == DictionaryMagic
                && BinaryPrimitives.ReadUInt32LittleEndian(e.Data.AsSpan(4)) is > 0 and var id) z._byId[id] = e.Data;
            switch (e.Name)
            {
                case "zs.zsdic": z._dictionaries[(int)ZsDictionary.Common] = e.Data; break;
                case "pack.zsdic": z._dictionaries[(int)ZsDictionary.Pack] = e.Data; break;
                case "bcett.byml.zsdic": z._dictionaries[(int)ZsDictionary.BcettByml] = e.Data; break;
                default: if (e.Name.EndsWith(".zsdic", StringComparison.OrdinalIgnoreCase)) z._extra[e.Name[..^6]] = e.Data; break;
            }
        }
        return z;
    }

    public static bool IsCompressed(ReadOnlySpan<byte> d) => d.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(d) == 0xFD2FB528;

    public static ZsDictionary DictionaryFor(string path)
    {
        bool Ends(string s) => path.EndsWith(s, StringComparison.OrdinalIgnoreCase);
        return Ends("ZsDic.pack.zs") ? ZsDictionary.None : Ends(".bcett.byml.zs") ? ZsDictionary.BcettByml
            : Ends(".pack.zs") ? ZsDictionary.Pack : Ends(".zs") ? ZsDictionary.Common : ZsDictionary.None;
    }

    /// The dictionary id a frame's header names (0: none).
    public static uint FrameDictionaryId(ReadOnlySpan<byte> f)
    {
        if (!IsCompressed(f) || f.Length < 5) return 0;
        int at = (f[4] & 0x20) != 0 ? 5 : 6;
        int size = (f[4] & 3) switch { 1 => 1, 2 => 2, 3 => 4, _ => 0 };
        if (size == 0 || f.Length < at + size) return 0;
        return size switch { 1 => f[at], 2 => BinaryPrimitives.ReadUInt16LittleEndian(f[at..]), _ => BinaryPrimitives.ReadUInt32LittleEndian(f[at..]) };
    }

    public byte[] Decompress(ReadOnlySpan<byte> data, string path)
    {
        uint id = FrameDictionaryId(data);
        if (_byId.TryGetValue(id, out var own)) return Worker(id, own).Unwrap(data, int.MaxValue).ToArray();
        var d = DictionaryFor(path);
        try { return Decompress(data, d); }
        catch (ZstdException) when (d != ZsDictionary.Common && _dictionaries[(int)ZsDictionary.Common] != null)
        {
            try { return Decompress(data, ZsDictionary.Common); }
            catch (ZstdException) when (d != ZsDictionary.Pack && path.EndsWith(".pack.zs", StringComparison.OrdinalIgnoreCase) && _dictionaries[(int)ZsDictionary.Pack] != null)
            { return Decompress(data, ZsDictionary.Pack); }
        }
    }

    public byte[] Decompress(ReadOnlySpan<byte> data, ZsDictionary dictionary) => Worker(dictionary, Loaded(dictionary)).Unwrap(data, int.MaxValue).ToArray();

    public byte[] Compress(ReadOnlySpan<byte> data, string path, int level = 16)
    {
        // a dictionary of the file type's own (the longest name that fits) goes before the common rule
        string file = Path.GetFileName(path);
        var extra = !file.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) ? null
            : _extra.Keys.Where(k => file.EndsWith("." + k + ".zs", StringComparison.OrdinalIgnoreCase)).MaxBy(k => k.Length);
        return extra != null ? Packer(extra, _extra[extra], level).Wrap(data).ToArray() : Compress(data, DictionaryFor(path), level);
    }

    public byte[] Compress(ReadOnlySpan<byte> data, ZsDictionary dictionary, int level = 16) => Packer(dictionary, Loaded(dictionary), level).Wrap(data).ToArray();

    byte[]? Loaded(ZsDictionary d) =>
        d == ZsDictionary.None ? null : _dictionaries[(int)d] ?? throw new InvalidOperationException($"The {d} dictionary was not loaded: the game's Pack/ZsDic.pack.zs wasn't found.");

    Decompressor Worker(object key, byte[]? dictionary)
    {
        var map = _workers.Value!.D;
        if (map.TryGetValue(key, out var w)) return w;
        w = new Decompressor();
        if (dictionary != null) w.LoadDictionary(dictionary);
        return map[key] = w;
    }

    Compressor Packer(object key, byte[]? dictionary, int level)
    {
        var map = _workers.Value!.C;
        if (map.TryGetValue((key, level), out var w)) return w;
        w = new Compressor(level);
        if (dictionary != null) w.LoadDictionary(dictionary);
        return map[(key, level)] = w;
    }

    public void Dispose()
    {
        try
        {
            foreach (var w in _workers.Values) { foreach (var x in w.D.Values) x.Dispose(); foreach (var x in w.C.Values) x.Dispose(); }
            _workers.Dispose();
        }
        catch (ObjectDisposedException) { }
    }
}
