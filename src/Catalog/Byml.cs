using System.Globalization;
using System.Text;

namespace OotModStudio.Catalog;

/// The plain view of a BYML document (<see cref="Containers.GameByml.ParsePlain"/>, read by the one BYML parser,
/// <see cref="Schedule.BymlDoc"/>): dictionaries are Dictionary&lt;string, object?&gt; (hash dictionaries keyed by the
/// hash in hex), arrays List&lt;object?&gt;, scalars their CLR type (string, bool, int, float, uint, long, ulong,
/// double); binary blobs byte[]. Plus helpers for actor-parameter documents.
public static class Byml
{
    // ---------- helpers for actor-parameter documents ----------

    public static Dictionary<string, object?>? AsDict(object? o) => o as Dictionary<string, object?>;

    public static string? Str(this Dictionary<string, object?> d, string key) => d.TryGetValue(key, out var v) ? v as string : null;

    public static float? Float(object? v) => v switch
    {
        float f => f, int i => i, uint u => u, double x => (float)x, long l => l, _ => null,
    };

    /// {"X":..,"Y":..,"Z":..} -> float[3]
    public static float[]? Vec3(object? v)
    {
        if (v is not Dictionary<string, object?> d) return null;
        return [Float(d.GetValueOrDefault("X")) ?? 0, Float(d.GetValueOrDefault("Y")) ?? 0, Float(d.GetValueOrDefault("Z")) ?? 0];
    }

    /// Overlays <paramref name="child"/> on <paramref name="parent"/> (nested dictionaries merge, everything else replaces).
    public static Dictionary<string, object?> Merge(Dictionary<string, object?> parent, Dictionary<string, object?> child)
    {
        var res = new Dictionary<string, object?>(parent, StringComparer.Ordinal);
        foreach (var (k, v) in child)
        {
            if (k == "$parent") continue;
            if (v is Dictionary<string, object?> cd && res.TryGetValue(k, out var pv) && pv is Dictionary<string, object?> pd) res[k] = Merge(pd, cd);
            else res[k] = v;
        }
        return res;
    }

    public static string Format(object? v) => v switch
    {
        null => "null",
        string s => s,
        float f => f.ToString("0.####", CultureInfo.InvariantCulture),
        double x => x.ToString("0.####", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        Dictionary<string, object?> d when d.Count <= 4 && d.Keys.All(k => k is "X" or "Y" or "Z" or "W") =>
            string.Join(", ", d.Values.Select(Format)),
        Dictionary<string, object?> d => "{" + string.Join(", ", d.Select(kv => kv.Key + ": " + Format(kv.Value))) + "}",
        List<object?> l => "[" + string.Join(", ", l.Select(Format)) + "]",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };
}
