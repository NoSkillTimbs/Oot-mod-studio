using System.Buffers.Binary;
using OotModStudio.Containers;
using RestblCalculator.Core;

namespace OotModStudio.Restbl;

/// How many bytes the game must set aside for a resource (its entry in the size table), worked out by the app itself.
///
/// Every file type but .bgyml follows from the file's own header: those formulas are adapted from BladesawStudios/RstbSharp's
/// OotSizeCalculator (AGPL-3.0, https://github.com/BladesawStudios/RstbSharp) and give the game's own value for every
/// vanilla file. A .bgyml's size depends on what it holds, type by type: RstbSharp ships a table fitted from game data
/// for that, which the app may not. Here it is learned from the user's own dump (<see cref="BgymlModel"/>), or, with no
/// dump, taken from a bound that is above every vanilla file.
/// The estimate is never meant to be under the true need (the game crashes then), so the unsure types get a margin.
public sealed class SizeModel(BgymlModel? bgyml)
{
    /// The model with nothing learned from a dump.
    public static SizeModel Fallback { get; } = new(null);

    /// For .bgyml: RstbSharp's 16384, and 4096 more, so that the estimate is above RstbSharp's for every vanilla file.
    internal const long BgymlMargin = 20480;
    const long Margin = 16384, BfresMargin = 65536;

    /// Names the model learned from a dump (results remembered with one aren't used with another).
    public static string Key(string? dump) => $"own-1-{BgymlModel.Format}-{dump ?? "bound"}";

    /// The resource's size-table value; 0: it has no entry.
    public uint Size(string path, byte[] data) => Size(path, data, margin: true);

    internal uint Size(string path, ReadOnlySpan<byte> data, bool margin)
    {
        string name = Game.Canonical(path), ext = Path.GetExtension(name).TrimStart('.');
        if (name == "Pack/ZsDic.pack" || ext is "webm" or "mc" or "zsdic" or "rsizetable") return 0;
        long extra = !margin ? 0 : ext switch { "bfres" => BfresMargin, "bgyml" => BgymlMargin, "asb" or "bphsc" or "bkprcb" => Margin, _ => 0 };
        return (uint)Math.Clamp(Align(data.Length, 32) + Offset(name, ext, data) + extra, 0, uint.MaxValue);
    }

    long Offset(string name, string ext, ReadOnlySpan<byte> d) => ext switch
    {
        "bgyml" => bgyml?.Offset(name, d.ToArray()) ?? BgymlModel.Bound(d.ToArray()),
        "bfres" => Bfres(d),
        "bcul" => 312 + 32L * U32(d, 16),
        "bbox" => 312 + 40L * U32(d, 4),
        "ainb" => 376 + Exb(d, (int)U32(d, 68)),
        "bkprb" => Probe(d),
        "bkprcb" => ProbeBound(d.Length),
        "bkres" => BakeResource(d),
        "asb" => Asb(d),
        "bphsc" => StaticCompound(d),
        "byml" => name.EndsWith(".casset.byml", StringComparison.Ordinal) ? 520 : name.EndsWith(".vsetb.byml", StringComparison.Ordinal) ? 4136
            : name.StartsWith("RSDB/ActorInfo.", StringComparison.Ordinal) ? 3064 : 264,
        "sarc" => name.EndsWith(".release.sarc", StringComparison.Ordinal) ? 4184 : 312,
        "bntx" => name.StartsWith("UI/", StringComparison.Ordinal) ? 8264 : 264,
        "bars" => 616,
        "bwav" => 202216,
        "bfsha" => 256,
        "baev" or "bfevfl" => 272,
        "bphhf" => 296,
        "bphnm" or "bklight" => 304,
        "pack" or "genvb" => 312,
        "bphsh" => 368,
        "bpheb" => 416,
        "blarc" => 4144,
        _ => 264,
    };

    static long Align(long size, long to) => (size + to - 1) / to * to;
    static uint U32(ReadOnlySpan<byte> d, int p) => BinaryPrimitives.ReadUInt32LittleEndian(d[p..]);
    static int U16(ReadOnlySpan<byte> d, int p) => BinaryPrimitives.ReadUInt16LittleEndian(d[p..]);
    static int Ptr(ReadOnlySpan<byte> d, int p) => checked((int)BinaryPrimitives.ReadUInt64LittleEndian(d[p..]));

    static long Probe(ReadOnlySpan<byte> d)
    {
        long fixedPart = U32(d, 16) switch { 8 => -169696, 16 => -1373920, 32 => -11007712, _ => 0 };
        return fixedPart != 0 ? Math.Max(16L * d.Length + fixedPart, 0) / 9 : ProbeBound(d.Length);
    }

    static long ProbeBound(long size) => Align(16 * size / 9 + 1, 8);

    static long BakeResource(ReadOnlySpan<byte> d)
    {
        long models = 0, materials = 0;
        var b = GameSarc.Read(d.ToArray()).GetValueOrDefault("bkdat.byaml") ?? throw new InvalidDataException("the bake resource has no bkdat.byaml");
        // a big-endian BYML (the one kind of file here that is): only its lists are counted, so they are walked in place
        if (!b.AsSpan().StartsWith("BY"u8)) throw new InvalidDataException("the bake resource's bkdat.byaml isn't a big-endian BYML");
        int keys = At(4), root = At(12);
        foreach (int e in Rows(root, "DataElements"u8))
            foreach (int m in Rows(e, "ModelElements"u8)) { models++; materials += Rows(m, "MaterialElements"u8).Count; }
        return 8760 + Align(84 * models + 56 * materials, 16);

        int At(int p) => BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(p));

        // the list under a dictionary's key: where its elements are
        List<int> Rows(int dict, ReadOnlySpan<byte> key)
        {
            if (dict == 0 || b[dict] != 0xC1) return [];
            for (int i = 0, n = At(dict) & 0xFFFFFF; i < n; i++)
            {
                int entry = dict + 4 + 8 * i, name = keys + At(keys + 4 + 4 * (At(entry) >>> 8)), list = At(entry + 4);
                if (b[entry + 3] != 0xC0 || !b.AsSpan(name).StartsWith(key) || b[name + key.Length] != 0) continue;
                int count = At(list) & 0xFFFFFF, first = list + 4 + ((count + 3) & ~3);
                return [.. Enumerable.Range(0, count).Select(j => b[list + 4 + j] == 0xC1 ? At(first + 4 * j) : 0)];
            }
            return [];
        }
    }

    static long Asb(ReadOnlySpan<byte> d) => Math.Max(544 + 40L * U32(d, 20), 858 + 39L * U32(d, 20) + 7L * U32(d, 12) + 132L * U32(d, 36) + 29L * U32(d, 76));

    static long StaticCompound(ReadOnlySpan<byte> d)
    {
        long n = 0;
        for (int i = 16; i < 512 && i + 4 <= d.Length; i += 4) if (U32(d, i) != 0) n++;
        return 12 + 1942 * n;
    }

    /// The compiled expressions an .ainb holds.
    static long Exb(ReadOnlySpan<byte> d, int at) => at == 0 ? 0 : 16 + (U32(d, at + (int)U32(d, at + 32)) + 1) / 2 * 8L;

    static long Bfres(ReadOnlySpan<byte> d)
    {
        long size = 6576;
        int models = Ptr(d, 40);
        for (int i = 0, n = U16(d, 220); i < n; i++) size += Model(d, models + i * 120);
        int anims = Ptr(d, 88);
        for (int i = 0, n = U16(d, 226); i < n; i++) size += 32 + Align(4L * U16(d, anims + i * 80 + 76), 8);
        size += 328L * U16(d, 228) + 48L * U16(d, 230) + 32L * (U16(d, 232) + U16(d, 234)) + 256L * U16(d, 236);
        return Align(size, 8);
    }

    static long Model(ReadOnlySpan<byte> d, int model)
    {
        long size = 4538 + Align(4L * U16(d, Ptr(d, model + 24) + 56), 8);
        int materials = Ptr(d, model + 56);
        for (int i = 0, n = U16(d, model + 108); i < n; i++) size += 4689 + 60L * d[materials + i * 176 + 162];
        int shapes = Ptr(d, model + 40);
        for (int i = 0, n = U16(d, model + 106); i < n; i++)
            size += 5882 + (Shared(d, shapes, i) ? 0 : 1872 + 624L * Lods(d, shapes + i * 96));
        return size;
    }

    /// A shape that uses another's vertex buffer.
    static bool Shared(ReadOnlySpan<byte> d, int shapes, int i)
    {
        int s = shapes + i * 96;
        if (i == 0 || d[s + 90] != 0) return false;
        for (int j = 0; j < i; j++)
        {
            int o = shapes + j * 96;
            if (U16(d, s + 82) == U16(d, o + 82)) return Ptr(d, s + 16) == Ptr(d, o + 16) && U16(d, s + 84) != U16(d, o + 84);
        }
        return false;
    }

    static int Lods(ReadOnlySpan<byte> d, int shape)
    {
        int n = d[shape + 91];
        return (d[shape + 4] & 0x10) != 0 ? d[Ptr(d, shape + 24) + n * 56 + 69] : n;
    }
}
