using System.Collections.Concurrent;
using System.Text.Json;
using OotModStudio.Containers;
using OotModStudio.Mods;
using OotModStudio.Schedule;
using OotModStudio.Workspace;

namespace OotModStudio.Restbl;

/// What a .bgyml needs in memory beyond its own bytes, learned from the user's own game dump: the game's size table
/// gives the real number for every vanilla file, and for each file type the number is a fixed part plus so much per
/// list or dictionary element of each kind. Nothing of it ships with the app; it is kept in %LOCALAPPDATA%.
/// It is fitted to lie on or above every file it was learned from.
public sealed class BgymlModel
{
    /// Raised when the way it learns or reads changes: an older saved model isn't used then.
    internal const int Format = 1;

    /// An element of a kind no vanilla file has (or that all have equally often) costs at least this much.
    const double LeastUnseen = 128;

    public sealed record Kind(double Cost, int Always);

    /// One file type ("game__component__X"): the fixed part, each kind of element, the dictionaries whose keys are names.
    public sealed record FileType(double Base, double Unseen, Dictionary<string, Kind> Kinds, HashSet<string> Maps);

    public Dictionary<string, FileType> Types { get; init; } = [];

    /// The dump it was learned from (its size table's hash).
    public string Id { get; init; } = "";

    /// The bytes a file needs beyond its own length.
    public long Offset(string name, byte[] data)
    {
        return OffsetOf(name, Elements(data));
    }

    internal long OffsetOf(string name, Dictionary<string, int> elements)
    {
        if (!Types.TryGetValue(TypeOf(name), out var t)) return Bound(elements);
        double size = t.Base;
        foreach (var (k, n) in Merge(elements, t.Maps))
            size += t.Kinds.TryGetValue(k, out var kind) ? kind.Always > 0 ? Math.Max(0, n - kind.Always) * t.Unseen : kind.Cost * n : k.EndsWith('}') ? 0 : t.Unseen * n;
        return ((long)Math.Ceiling(size) + 7) / 8 * 8;
    }

    /// With nothing learned for the type: a size above every vanilla file's.
    public static long Bound(byte[] data) => Bound(Elements(data));

    static long Bound(Dictionary<string, int> elements) => 49152 + 128 * elements.Values.Sum(n => (long)n);

    static string TypeOf(string name) => Path.GetFileName(name).Split('.') is { Length: >= 2 } p ? p[^2] : "";

    // ------------------------------------------------------------------ what a file holds

    /// How many elements each list ("path[]"), hash dictionary ("path#") and dictionary ("path{}") holds, by its path
    /// in the document; typed elements ("$type") also count under their type.
    static Dictionary<string, int> Elements(byte[] data)
    {
        var res = new Dictionary<string, int>(StringComparer.Ordinal);
        Walk(BymlDoc.Parse(data, out _, lenient: true), "", res, 0);
        return res;
    }

    static void Add(Dictionary<string, int> to, string key, int n) { if (n != 0) to[key] = to.GetValueOrDefault(key) + n; }

    static string Tag(object? v) => v is Dictionary<string, object?> d && d.GetValueOrDefault("$type") is string t ? "@" + t : "";

    static void Walk(object? node, string path, Dictionary<string, int> res, int depth)
    {
        if (depth > 64) return;
        switch (node)
        {
            case Dictionary<string, object?> d:
                Add(res, path + "{}", d.Count);
                foreach (var (k, v) in d)
                    if (v is Dictionary<string, object?> or List<object?> or BymlHashDict)
                    {
                        string tag = Tag(v);
                        Walk(v, path + "." + k + tag, res, depth + 1);
                        if (tag.Length > 0) Add(res, path + "." + k + tag, 1);
                    }
                break;
            case List<object?> l: Many(l, path + "[]"); break;
            case BymlHashDict h: Many(h.Items.Select(i => i.Value), path + "#"); break;
        }

        void Many(IEnumerable<object?> items, string at)
        {
            int n = 0;
            foreach (var v in items)
            {
                n++;
                string tag = Tag(v);
                if (tag.Length > 0) Add(res, at + tag, 1);
                if (v is Dictionary<string, object?> or List<object?> or BymlHashDict) Walk(v, at + tag, res, depth + 1);
            }
            Add(res, at, n);
        }
    }

    /// The counts with the names inside the <paramref name="maps"/> dictionaries read as "*".
    static Dictionary<string, int> Merge(Dictionary<string, int> raw, HashSet<string> maps)
    {
        if (maps.Count == 0) return raw;
        var res = new Dictionary<string, int>(raw.Count, StringComparer.Ordinal);
        foreach (var (k, n) in raw) Add(res, Generic(k, maps), n);
        return res;
    }

    /// The path with every key under a map replaced: ".Cells.Grass[]" -> ".Cells.*[]".
    static string Generic(string key, HashSet<string> maps)
    {
        var sb = new System.Text.StringBuilder(key.Length);
        int i = 0;
        while (i < key.Length)
        {
            if (key[i] == '.' && maps.Contains(sb.ToString()))
            {
                sb.Append(".*");
                i++;
                while (i < key.Length && key[i] is not ('.' or '[' or '#' or '{' or '@')) i++;
            }
            else
            {
                // up to the next key
                sb.Append(key[i++]);
                while (i < key.Length && key[i] != '.') sb.Append(key[i++]);
            }
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ learning

    internal readonly record struct Sample(string Name, long Offset, Dictionary<string, int> Elements);

    internal static Sample Read(string name, byte[] data, uint tableSize) => new(name, tableSize - (data.Length + 31L) / 32 * 32, Elements(data));

    internal static BgymlModel Learn(IEnumerable<Sample> samples, string id) => new()
    {
        Id = id,
        Types = samples.GroupBy(s => TypeOf(s.Name)).AsParallel().WithDegreeOfParallelism(Throttle.Cpu).Select(g => (g.Key, Type: Fit([.. g]))).ToDictionary(p => p.Key, p => p.Type),
    };

    /// The dictionaries whose keys are names (a new one in nearly every file), not the type's own fields.
    static HashSet<string> Maps(List<Sample> files)
    {
        var maps = new HashSet<string>(StringComparer.Ordinal);
        for (int round = 0; round < 4; round++)   // a map inside a map shows once the outer one is read as "*"
        {
            var keys = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            foreach (var f in files)
                foreach (var full in Merge(f.Elements, maps).Keys.Where(k => k.EndsWith('}') || k.EndsWith(']') || k.EndsWith('#')).Select(k => k.TrimEnd('{', '}', '[', ']', '#')))
                {
                    int dot = full.LastIndexOf('.');
                    if (dot < 0 || full.EndsWith(".*", StringComparison.Ordinal)) continue;
                    var inside = keys.TryGetValue(full[..dot], out var d) ? d : keys[full[..dot]] = new(StringComparer.Ordinal);
                    inside[full[dot..]] = inside.GetValueOrDefault(full[dot..]) + 1;
                }
            int before = maps.Count;
            foreach (var (path, names) in keys) if (names.Count > 12 && names.Values.Average() < Math.Max(2, files.Count * 0.2)) maps.Add(path);
            if (maps.Count == before) break;
        }
        return maps;
    }

    static FileType Fit(List<Sample> files)
    {
        var maps = Maps(files);
        var rows = files.Select(f => (f.Offset, E: Merge(f.Elements, maps))).ToList();
        var kinds = new Dictionary<string, Kind>(StringComparer.Ordinal);
        var vary = new List<string>();
        foreach (var k in rows.SelectMany(r => r.E.Keys).Distinct().Order(StringComparer.Ordinal).ToList())
        {
            int lo = int.MaxValue, hi = 0;
            foreach (var r in rows) { int n = r.E.GetValueOrDefault(k); lo = Math.Min(lo, n); hi = Math.Max(hi, n); }
            if (lo != hi) vary.Add(k);
            else if (!k.EndsWith('}')) kinds[k] = new(0, lo);   // the same in every file: what one more costs isn't known
            else kinds[k] = new(0, 0);
        }
        long min = rows.Min(r => r.Offset), max = rows.Max(r => r.Offset);
        if (min == max) { foreach (var k in vary) kinds[k] = new(0, 0); return new(min, LeastUnseen, kinds, maps); }

        // costs per element, none below zero: least squares, one kind at a time (files that hold the same count once)
        var cols = vary.Select(k => rows.Select(r => (double)r.E.GetValueOrDefault(k)).ToArray()).ToList();
        var y = rows.Select(r => (double)r.Offset).ToArray();
        int m = rows.Count, p = cols.Count;
        var cost = new double[p];
        double fixedPart = min;
        var left = y.Select(v => v - fixedPart).ToArray();
        var norm = cols.Select(c => c.Sum(v => v * v)).ToArray();
        for (int sweep = 0; sweep < 400; sweep++)
        {
            double moved = 0;
            double shift = Math.Max(-fixedPart, left.Average());
            fixedPart += shift;
            for (int i = 0; i < m; i++) left[i] -= shift;
            for (int j = 0; j < p; j++)
            {
                var c = cols[j];
                double g = 0;
                for (int i = 0; i < m; i++) g += c[i] * left[i];
                double step = Math.Max(-cost[j], g / norm[j]);
                if (step == 0) continue;
                cost[j] += step;
                for (int i = 0; i < m; i++) left[i] -= step * c[i];
                moved = Math.Max(moved, Math.Abs(step));
            }
            if (moved < 0.02 && Math.Abs(shift) < 0.5) break;
        }
        for (int j = 0; j < p; j++) kinds[vary[j]] = new(Math.Ceiling(cost[j] * 8) / 8, 0);
        double unseen = Math.Max(LeastUnseen, kinds.Values.Max(k => k.Cost));
        // on or above every file it was learned from
        double under = rows.Max(r => r.Offset - fixedPart - r.E.Sum(e => kinds[e.Key].Cost * e.Value));
        return new(fixedPart + Math.Max(0, under), unseen, kinds, maps);
    }

    // ------------------------------------------------------------------ the user's dump

    /// The model learned from this dump before, or null.
    internal static BgymlModel? Saved(string id, string folder)
    {
        try
        {
            string file = FileOf(id, folder);
            return File.Exists(file) ? JsonSerializer.Deserialize<BgymlModel>(File.ReadAllBytes(file)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }   // learned again
    }

    static string FileOf(string id, string folder) => Path.Combine(folder, $"sizes-{Format}-{id}.json");

    internal void Save(string folder)
    {
        string file = FileOf(Id, folder);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp = file + "." + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(this));
        File.Move(tmp, file, overwrite: true);
    }

    /// Every .bgyml of the dump with its size in the game's own table.
    internal static List<Sample> Samples(GameData game, VanillaStore dump, RSTBSharp.ResourceSizeTable table, CancellationToken ct = default)
    {
        var seen = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var res = new ConcurrentBag<Sample>();
        void One(string path, byte[] plain)
        {
            string name = game.CanonicalName(path);
            if (name.EndsWith(".bgyml", StringComparison.Ordinal) && seen.TryAdd(name, 0) && table.TryGetSize(name, out var size)) res.Add(Read(name, plain, size));
        }
        Parallel.ForEach(dump.Paths.Where(p => p.EndsWith(".bgyml", StringComparison.Ordinal) || p.EndsWith(".bgyml.zs", StringComparison.Ordinal) || p.EndsWith(".pack.zs", StringComparison.Ordinal)).ToList(),
            new ParallelOptions { MaxDegreeOfParallelism = Throttle.Cpu, CancellationToken = ct }, p =>
        {
            using var below = Throttle.Lowered();
            if (p == ZsDictionaries.RomfsPath) return;
            try
            {
                var plain = game.Decompress(dump.Read(p)!, p);
                if (p.EndsWith(".pack.zs", StringComparison.Ordinal)) foreach (var (n, d) in GameSarc.Read(plain)) One(n, d);
                else One(p, plain);
            }
            catch (Exception e) when (e is InvalidDataException or ZstdSharp.ZstdException or ArgumentException) { }   // a file that can't be read teaches nothing
        });
        return [.. res.OrderBy(s => s.Name, StringComparer.Ordinal)];
    }
}
