using System.Buffers.Binary;
using System.Globalization;
using System.IO.Hashing;
using System.Text;
using System.Text.Json;
using RSTBSharp;
using ZsDicSharp;

// Adapted from BladesawStudios/RSTBTool's RestblCalculator.Core (AGPL-3.0, https://github.com/BladesawStudios/RSTBTool):
// see Sarc.cs. The Ocarina of Time part only. How big a resource must be is the app's own Restbl.SizeModel, or the
// user's own RESTBL Calculator (Restbl.CalculatorSizes), never data inside the app.
namespace RestblCalculator.Core;

public sealed record ModRoots(string Main, string? Dlc);

public sealed record ModResult(string Mod, RestblResult? Result, string? Skipped, string? Error);

public sealed record RestblEntry(string Name, uint? Vanilla, uint Calculated, uint Size)
{
    public bool Removed => Size == 0;
    public bool Added => Vanilla == null && !Removed;
    public bool Grown => Size > Vanilla;
}

public sealed record RestblResult(int Version, string Romfs, string? Written, IReadOnlyList<RestblEntry> Entries, IReadOnlyList<string> Warnings, int Files, int Modified)
{
    public bool Changed => Entries.Any(e => e.Added || e.Grown || e.Removed);
}

/// The game as the size-table work sees it: its data folder (&lt;root&gt;/oot: &lt;version&gt;.json.zs, checksums.bin,
/// ZsDic.pack.zs), file names and compression.
public class Game(string id, string name, string? dataRoot)
{
    public string Id => id;
    public string Name => name;
    public string DataDir { get; } = Path.Combine(dataRoot ?? Path.Combine(AppContext.BaseDirectory, "Data"), id);

    readonly Lazy<ZsDic> _zs = new(() => ZsDic.FromPack(File.ReadAllBytes(Path.Combine(dataRoot ?? Path.Combine(AppContext.BaseDirectory, "Data"), id, "ZsDic.pack.zs"))));

    /// How big a resource must be (the canonical name or path, and its plain bytes); 0: it has no entry.
    internal Func<string, byte[], uint> Sizes { get; set; } = OotModStudio.Restbl.SizeModel.Fallback.Size;

    /// The folders a mod's romfs can have.
    static readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        "AI", "AISchedule", "AS", "ActorSystem", "AnimationEvent", "AoC1", "BSA", "Bake", "Banc", "CameraAnimation", "Chemical", "Component", "ELink2", "Effect",
        "Env", "Event", "Foliage", "Font2", "Game", "GameBalance", "GameData", "GameParameter", "Layout2Shader", "Lib", "Life", "Logic", "Mals", "Model", "Movie",
        "Pack", "Perception", "Phive", "PreComputedCulling", "RSDB", "Reaction", "Rumble", "SLink2", "Scene", "Sequence", "Shader", "Sound", "System", "TerrainArc",
        "Tex", "UI", "Voice", "VolumeStats", "WorldMgr", "agl", "gsys",
    };

    public static Game[] All(string? dataRoot = null) => [new Oot(dataRoot)];

    /// The other game a mod folder looks made for ("totk", "botw"), "oot", or null when its files don't say.
    public static string? Detect(string mod)
    {
        mod = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod));
        if (!Directory.Exists(mod)) return null;
        var names = Directory.GetDirectories(mod).Append(mod).Append(Path.GetDirectoryName(mod) ?? mod).Select(d => Path.GetFileName(d) ?? "").ToList();
        if (names.Any(n => n.Contains("0100F2C0115B6000", StringComparison.OrdinalIgnoreCase))) return "totk";
        if (names.Any(n => n.Contains("01007EF00011E000", StringComparison.OrdinalIgnoreCase) || n.Contains("01007EF00011F001", StringComparison.OrdinalIgnoreCase))) return "botw";
        foreach (var f in Directory.EnumerateFiles(mod, "*", SearchOption.AllDirectories).Take(5000).Select(Path.GetFileName))
        {
            if (f!.Contains("Nin_Ounce", StringComparison.Ordinal)) return Oot.OotId;
            if (f.EndsWith(".srsizetable", StringComparison.Ordinal)) return "botw";
            if (f.EndsWith(".rsizetable.zs", StringComparison.Ordinal) || f.Contains("Nin_NX_NVN", StringComparison.Ordinal)) return "totk";
        }
        return null;
    }

    /// The mods under a folder (three levels down), or the folder itself when it is one.
    public IReadOnlyList<string> FindMods(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder + " doesn't exist.");
        var mods = new List<string>();
        Walk(folder, 0);
        return mods.Count > 0 ? mods : IsModRoot(folder) ? [folder] : throw new DirectoryNotFoundException($"No {Name} mods in {folder}.");

        void Walk(string dir, int depth)
        {
            if (IsModRoot(dir) && HoldsGameFiles(FindRoots(dir).Main)) mods.Add(dir);
            else if (depth < 3)
                foreach (var d in Directory.EnumerateDirectories(dir).Order(StringComparer.OrdinalIgnoreCase))
                    if (!Path.GetFileName(d).StartsWith('.')) Walk(d, depth + 1);
        }
    }

    static bool HoldsGameFiles(string romfs) => Directory.Exists(romfs) && Directory.EnumerateDirectories(romfs).Where(d => Folders.Contains(Path.GetFileName(d)))
        .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
        .Any(f => !Path.GetFileName(f).Contains("sizetable", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).StartsWith('.'));

    static bool IsRomfs(string dir) => Path.GetFileName(dir).Equals("romfs", StringComparison.OrdinalIgnoreCase);

    public bool IsModRoot(string dir) => IsRomfs(dir) || Directory.Exists(Path.Combine(dir, "romfs"));

    public ModRoots FindRoots(string mod)
    {
        mod = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod));
        if (!Directory.Exists(mod)) throw new DirectoryNotFoundException(mod + " doesn't exist.");
        if (IsRomfs(mod)) return new(mod, null);
        if (Directory.Exists(Path.Combine(mod, "romfs"))) return new(Path.Combine(mod, "romfs"), null);
        var inside = Directory.GetDirectories(mod).Select(d => Path.Combine(d, "romfs")).Where(Directory.Exists).ToArray();
        return inside.Length switch
        {
            1 => new(inside[0], null),
            0 => throw new DirectoryNotFoundException("No romfs folder in " + mod + "."),
            _ => throw new InvalidDataException("More than one romfs folder in " + mod + "; pick one."),
        };
    }

    public string TableName(int version) => $"ResourceSizeTable.Product.{version}.Nin_Ounce_NVN2.rsizetable.zs";

    /// A file's name in the size table: its path without .zs.
    public static string Canonical(string path)
    {
        path = path.Replace('\\', '/');
        return path.EndsWith(".zs", StringComparison.Ordinal) ? path[..^3] : path;
    }

    public string CanonicalName(string path) => Canonical(path);

    public byte[] Decompress(byte[] data, string path) => ZsDic.IsCompressed(data) ? _zs.Value.Decompress(data, path) : data;

    public byte[] CompressTable(byte[] table)
    {
        using var z = ZsDic.Dictionaryless();
        return z.Compress(table, ZsDictionary.None);
    }

    public uint? Size(string path, byte[] raw, byte[] plain) => Sizes(path, plain) is > 0 and var s ? s : null;

    /// A pack whose members have entries of their own.
    public bool Opens(string path, byte[] plain, int depth) => Canonical(path) is var n && n.EndsWith(".pack", StringComparison.Ordinal) && n != "Pack/ZsDic.pack";

    public string[] EntryNames(string canonical, bool inDlcPack, ResourceSizeTable vanilla) => [canonical];
}

public sealed class Oot(string? dataRoot) : Game(OotId, "Ocarina of Time", dataRoot)
{
    public const string OotId = "oot";
}

/// A version's vanilla size table as kept in a data folder: &lt;version&gt;.json.zs.
public static class TableData
{
    const string Extension = ".json.zs";

    public static string PathFor(string dataDir, int version) => Path.Combine(dataDir, version + Extension);

    /// The versions a data folder has, newest first.
    public static int[] Versions(string dataDir) => !Directory.Exists(dataDir) ? []
        : [.. Directory.GetFiles(dataDir, "*" + Extension).Select(f => int.TryParse(Path.GetFileName(f)[..^Extension.Length], out int v) ? v : -1).Where(v => v >= 0).OrderDescending()];

    public static ResourceSizeTable Load(Game game, int version)
    {
        using var z = ZsDic.Dictionaryless();
        using var doc = JsonDocument.Parse(z.Decompress(File.ReadAllBytes(PathFor(game.DataDir, version)), ZsDictionary.None));
        var t = new ResourceSizeTable();
        foreach (var p in doc.RootElement.GetProperty("Hash Table").EnumerateObject()) t.Hashes[uint.Parse(p.Name, CultureInfo.InvariantCulture)] = p.Value.GetUInt32();
        foreach (var p in doc.RootElement.GetProperty("Collision Table").EnumerateObject()) t.Names[p.Name] = p.Value.GetUInt32();
        return t;
    }

    public static void Save(string dataDir, int version, ResourceSizeTable table, int level = 19)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteStartObject("Hash Table");
            foreach (var (h, v) in table.Hashes) w.WriteNumber(h.ToString(CultureInfo.InvariantCulture), v);
            w.WriteEndObject();
            w.WriteStartObject("Collision Table");
            foreach (var (n, v) in table.Names) w.WriteNumber(n, v);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        using var z = ZsDic.Dictionaryless();
        File.WriteAllBytes(PathFor(dataDir, version), z.Compress(ms.ToArray(), ZsDictionary.None, level));
    }
}

/// The vanilla files' checksums (checksums.bin: every key, then every value), to tell a changed file from the game's own.
public static class Checksums
{
    public static Dictionary<ulong, ulong> Load(string dataDir)
    {
        string file = Path.Combine(dataDir, "checksums.bin");
        if (!File.Exists(file)) return [];
        var b = File.ReadAllBytes(file);
        int n = b.Length / 16;
        var d = new Dictionary<ulong, ulong>(n);
        for (int i = 0; i < n; i++) d[BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(i * 8))] = BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan((n + i) * 8));
        return d;
    }

    public static void Save(string dataDir, Dictionary<ulong, ulong> sums)
    {
        var b = new byte[sums.Count * 16];
        int i = 0;
        foreach (var (k, v) in sums.OrderBy(p => p.Key))
        {
            BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(i * 8), k);
            BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan((sums.Count + i++) * 8), v);
        }
        File.WriteAllBytes(Path.Combine(dataDir, "checksums.bin"), b);
    }

    /// The checksum of a file as it was in <paramref name="version"/>: the newest version's up to it, else the first one's.
    public static ulong? Find(Dictionary<ulong, ulong> sums, string path, int version, int[] versions)
    {
        foreach (int v in versions) if (v <= version && sums.TryGetValue(Key($"{path}#{v}"), out var newer)) return newer;
        return sums.TryGetValue(Key(path), out var first) ? first : null;
    }

    public static ulong Key(string path) => XxHash64.HashToUInt64(Encoding.Unicode.GetBytes(path));
    public static ulong Hash(byte[] data) => XxHash64.HashToUInt64(data);
}
