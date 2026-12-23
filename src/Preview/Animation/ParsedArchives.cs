namespace OotModStudio.Preview.Animation;

/// Parsed clip archives kept between checks and fits, one cache for the whole app: keyed on their contents, and only the
/// most recently used few are kept. The player's sets take 2-3 GB unpacked, so they are let go of before a build
/// unpacks its own (<see cref="Clear"/>) and when nothing has asked for one in a while (<see cref="DropUnused"/>).
public static class ParsedArchives
{
    /// How many parsed archives are kept (one age's four player sets and the other age's four).
    public const int Kept = 8;

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (AnimationArchive Archive, long Used)> Cache = new(StringComparer.Ordinal);
    static long _use;
    static long _lastAsked;

    /// This long after the last use the archives are let go of: a position being tried out asks again within seconds.
    public static readonly TimeSpan Unused = TimeSpan.FromMinutes(2);

    /// The parsed archive for <paramref name="bytes"/> (plain), from the cache when the same contents were parsed before.
    public static AnimationArchive Get(string key, byte[] bytes)
    {
        Volatile.Write(ref _lastAsked, Environment.TickCount64);
        string k = $"{key}|{bytes.Length}|{System.IO.Hashing.XxHash64.HashToUInt64(bytes):x16}";
        long use = Interlocked.Increment(ref _use);
        var hit = Cache.AddOrUpdate(k, _ => (AnimationArchive.Load(bytes), use), (_, v) => (v.Archive, use));
        if (Cache.Count > Kept)
            foreach (var old in Cache.OrderBy(kv => kv.Value.Used).Take(Cache.Count - Kept).Select(kv => kv.Key).ToList()) Cache.TryRemove(old, out _);
        return hit.Archive;
    }

    /// Lets go of every archive (whoever uses one now keeps it until done).
    public static void Clear() => Cache.Clear();

    /// Lets go of them when nothing has asked for one in <paramref name="after"/> (null: <see cref="Unused"/>); whether there was anything to let go of.
    public static bool DropUnused(TimeSpan? after = null)
    {
        if (Cache.IsEmpty || Environment.TickCount64 - Volatile.Read(ref _lastAsked) < (after ?? Unused).TotalMilliseconds) return false;
        Cache.Clear();
        return true;
    }

    /// The archives kept now.
    public static int Count => Cache.Count;
}
