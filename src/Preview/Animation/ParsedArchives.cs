namespace OotModStudio.Preview.Animation;

/// Parsed clip archives kept between checks and fits, one cache for the whole app: keyed on their contents, and only the most recently used few are kept.
public static class ParsedArchives
{
    /// How many parsed archives are kept (one age's four player sets and the other age's four).
    public const int Kept = 8;

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (AnimationArchive Archive, long Used)> Cache = new(StringComparer.Ordinal);
    static long _use;

    /// The parsed archive for <paramref name="bytes"/> (plain), from the cache when the same contents were parsed before.
    public static AnimationArchive Get(string key, byte[] bytes)
    {
        string k = $"{key}|{bytes.Length}|{System.IO.Hashing.XxHash64.HashToUInt64(bytes):x16}";
        long use = Interlocked.Increment(ref _use);
        var hit = Cache.AddOrUpdate(k, _ => (AnimationArchive.Load(bytes), use), (_, v) => (v.Archive, use));
        if (Cache.Count > Kept)
            foreach (var old in Cache.OrderBy(kv => kv.Value.Used).Take(Cache.Count - Kept).Select(kv => kv.Key).ToList()) Cache.TryRemove(old, out _);
        return hit.Archive;
    }

    /// The archives kept now.
    public static int Count => Cache.Count;
}
