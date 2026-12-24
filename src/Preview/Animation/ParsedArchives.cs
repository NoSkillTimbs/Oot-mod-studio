using System.Collections.Concurrent;
using OotModStudio.Workspace;

namespace OotModStudio.Preview.Animation;

/// The one store of opened animation sets, for the previews, the checks and the fits. A set is known by its contents, so
/// the same set asked for under two names is opened and held once, and two askers at the same time wait for one opening.
/// The least recently used go when the sets together pass a budget: a small one while sets are only looked at, a larger
/// one while a fit goes over a whole character's sets (the player's take 2-3 GB). All are let go of before a build
/// unpacks its own (<see cref="Clear"/>) and when nothing has asked for one in a while (<see cref="DropUnused"/>).
public static class ParsedArchives
{
    /// An opened set takes about this many times its unpacked file (measured: 5 to 9).
    const int Opened = 6;

    /// What the sets may take together while they are only played.
    public static long ViewBudget { get; } = Throttle.MemoryBudget(32, 256L << 20, 512L << 20);
    /// What they may take while a fit or a check uses them.
    public static long FitBudget { get; } = Throttle.MemoryBudget(8, 1L << 30, 3L << 30);

    /// This long after the last use the sets are let go of: a position being tried out asks again within seconds.
    public static readonly TimeSpan Unused = TimeSpan.FromMinutes(2);

    sealed class Entry(byte[] bytes)
    {
        public readonly Lazy<AnimationArchive> Archive = new(() => AnimationArchive.Load(bytes));
        public readonly long Size = (long)bytes.Length * Opened;
        public long Used;
    }

    static readonly ConcurrentDictionary<string, Entry> Sets = new(StringComparer.Ordinal);
    /// What a name (a path and its version) last opened as: a set still held isn't read from the disk again.
    static readonly ConcurrentDictionary<string, string> Names = new(StringComparer.Ordinal);
    static long _use, _lastAsked, _lastFit = long.MinValue / 2;

    /// The set <paramref name="bytes"/> (unpacked) for a fit or a check.
    public static AnimationArchive Get(byte[] bytes)
    {
        Volatile.Write(ref _lastFit, Environment.TickCount64);
        return Open(KeyOf(bytes), bytes);
    }

    /// The set called <paramref name="name"/> (what identifies its version too) for playing; <paramref name="read"/>
    /// gives its unpacked bytes when it isn't held.
    public static AnimationArchive View(string name, Func<byte[]> read)
    {
        if (Names.TryGetValue(name, out var key) && Sets.TryGetValue(key, out var held)) return Use(key, held);
        var bytes = read();
        if (Names.Count > 500) Names.Clear();
        return Open(Names[name] = KeyOf(bytes), bytes);
    }

    static string KeyOf(byte[] bytes) => $"{bytes.Length}|{System.IO.Hashing.XxHash128.HashToUInt128(bytes):x32}";

    static AnimationArchive Open(string key, byte[] bytes) => Use(key, Sets.GetOrAdd(key, _ => new Entry(bytes)));

    static AnimationArchive Use(string key, Entry e)
    {
        long now = Environment.TickCount64;
        Volatile.Write(ref _lastAsked, now);
        Volatile.Write(ref e.Used, Interlocked.Increment(ref _use));
        AnimationArchive a;
        try { a = e.Archive.Value; }
        catch { Sets.TryRemove(new KeyValuePair<string, Entry>(key, e)); throw; }   // one that can't be opened isn't kept
        long budget = now - Volatile.Read(ref _lastFit) < Unused.TotalMilliseconds ? FitBudget : ViewBudget, held = Held;
        foreach (var (k, old) in Sets.OrderBy(kv => kv.Value.Used).ToList())
        {
            if (held <= budget || ReferenceEquals(old, e)) break;   // the one asked for stays, however big
            if (Sets.TryRemove(new KeyValuePair<string, Entry>(k, old))) held -= old.Size;
        }
        return a;
    }

    /// Lets go of every set (whoever uses one now keeps it until done).
    public static void Clear() { Sets.Clear(); Names.Clear(); Volatile.Write(ref _lastFit, long.MinValue / 2); }

    /// Lets go of them when nothing has asked for one in <paramref name="after"/> (null: <see cref="Unused"/>); whether there was anything to let go of.
    public static bool DropUnused(TimeSpan? after = null)
    {
        if (Sets.IsEmpty || Environment.TickCount64 - Volatile.Read(ref _lastAsked) < (after ?? Unused).TotalMilliseconds) return false;
        Clear();
        return true;
    }

    /// The sets held now, and about how much memory they take.
    public static int Count => Sets.Count;
    public static long Held => Sets.Values.Sum(e => e.Size);
}
