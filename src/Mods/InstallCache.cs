using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using OotModStudio.Workspace;

namespace OotModStudio.Mods;

/// What an install plan worked out from a mod's files, kept while those files stay as they are (same size and time),
/// so the install check (which plans again and again) reads nothing that hasn't changed:
///  * the first bytes of every file (is it zstd, with which dictionary);
///  * bytes the plan made: merged packs, files repacked or decompressed for the game, with their hash.
/// The made bytes are held within a memory budget (<see cref="Throttle.MemoryBudget"/>): the least recently used go
/// first. They live for the session only (their outcomes are Deployer's own types); the file heads are also kept
/// across sessions (<see cref="InstallMemory"/>).
internal static class InstallCache
{
    // ------------------------------------------------------------------ heads

    sealed record Head(long Length, long Ticks, byte[]? Bytes);

    static readonly ConcurrentDictionary<string, Head> Heads = new(StringComparer.OrdinalIgnoreCase);

    /// How many files were opened for their first bytes (tests and measurements).
    internal static int HeadsRead;

    /// The first 32 bytes of a file (null when it has fewer than 8), read once per size and time, and kept across
    /// sessions (<see cref="InstallMemory.Heads"/>): the first check of a session opens no file it knew. The stamp is
    /// the file's (size, time) from the walk the plan already made; null asks the disk.
    public static byte[]? FirstBytes(string file, (long Length, long Ticks)? stamp) => FirstBytes(file, stamp, InstallMemory.Shared);

    /// <see cref="FirstBytes(string, ValueTuple{long, long}?)"/> with a given memory (tests).
    internal static byte[]? FirstBytes(string file, (long Length, long Ticks)? stamp, InstallMemory memory)
    {
        var (len, ticks) = stamp ?? Stamp(file);
        if (Heads.TryGetValue(file, out var h) && h.Length == len && h.Ticks == ticks && len >= 0) return h.Bytes;
        if (len >= 0 && memory.Heads.TryGet(file, len, ticks, out var kept))
        {
            Heads[file] = new Head(len, ticks, kept.B);
            return kept.B;
        }
        Interlocked.Increment(ref HeadsRead);
        byte[]? bytes;
        using (var fs = File.OpenRead(file))
        {
            var b = new byte[32];
            int n = fs.Read(b, 0, b.Length);
            bytes = n >= 8 ? b : null;
        }
        if (Heads.Count > 50_000) Heads.Clear();   // a few MB at most; another library's files
        Heads[file] = new Head(len, ticks, bytes);
        memory.Heads.Put(file, new InstallMemory.HeadRow(len, ticks, bytes));
        return bytes;
    }

    static (long, long) Stamp(string file)
    {
        var fi = new FileInfo(file);
        return fi.Exists ? (fi.Length, fi.LastWriteTimeUtc.Ticks) : (-1, 0);
    }

    // ------------------------------------------------------------------ made bytes

    /// One result: the bytes (null: none could be made, e.g. a pack that couldn't be repacked) and their hash.
    internal sealed record Made(byte[]? Data, ulong Hash, object? Extra = null);

    static readonly Dictionary<string, (Made Made, LinkedListNode<string> Node)> MadeByKey = new(StringComparer.Ordinal);
    static readonly LinkedList<string> Order = new();   // least recently used first
    static long _bytes;

    static long Budget => Throttle.MemoryBudget(64, 16L << 20, 128L << 20);

    static long SizeOf(string key, Made made) => (made.Data?.Length ?? 0) + key.Length * 2 + 64;

    /// A hit counts as a use: the entry moves to the back of the line, so the budget lets go of the least recently
    /// used first (it used to let go of the oldest put, however often it was used since).
    public static bool TryGet(string key, out Made made)
    {
        lock (MadeByKey)
        {
            if (!MadeByKey.TryGetValue(key, out var e)) { made = null!; return false; }
            if (e.Node != Order.Last) { Order.Remove(e.Node); Order.AddLast(e.Node); }
            made = e.Made;
            return true;
        }
    }

    public static void Put(string key, Made made)
    {
        long size = SizeOf(key, made);
        long budget = Budget;
        if (size > budget / 4) return;   // one file that big isn't kept: it would push everything else out
        lock (MadeByKey)
        {
            if (MadeByKey.Remove(key, out var old)) { _bytes -= SizeOf(key, old.Made); Order.Remove(old.Node); }
            while (_bytes + size > budget && Order.First is { } first)
            {
                if (MadeByKey.Remove(first.Value, out var gone)) _bytes -= SizeOf(first.Value, gone.Made);
                Order.RemoveFirst();
            }
            MadeByKey[key] = (made, Order.AddLast(key));
            _bytes += size;
        }
    }

    /// Forgets everything (tests). The memory kept across sessions (<see cref="InstallMemory"/>) is not touched.
    internal static void Clear()
    {
        Heads.Clear();
        lock (MadeByKey) { MadeByKey.Clear(); Order.Clear(); _bytes = 0; }
    }

    /// Whether a made result is held (tests).
    internal static bool Holds(string key) { lock (MadeByKey) return MadeByKey.ContainsKey(key); }

    /// The budget's size (tests).
    internal static long BudgetBytes => Budget;

    // ------------------------------------------------------------------ keys

    static readonly ConditionalWeakTable<object, StrongBox<long>> Ids = new();
    static long _nextId;

    /// A number for an object (a GameData), never reused while it lives: a key part that tells two game data apart.
    public static long IdOf(object? o) => o == null ? 0 : Ids.GetValue(o, _ => new StrongBox<long>(Interlocked.Increment(ref _nextId))).Value;
}
