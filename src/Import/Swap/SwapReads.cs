using System.Collections.Concurrent;
using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// Where a swap's file bytes come from (the seam under <see cref="SwapReads"/>): the game dump and mod folders, as
/// the app has them (<see cref="StudioFileSource"/>), or a counting fake in tests.
public interface ISwapFileSource
{
    /// The game dump's identity (<see cref="Studio.DumpKey"/>): every game read is kept under it.
    string GameKey { get; }
    /// The game's own copy, decompressed; null when the game has no such file.
    byte[]? ReadGame(string romfsPath);
    /// Every romfs path the game ships.
    IEnumerable<string> GamePaths { get; }
    /// The mod's copy's stamp (full path, time, size) without reading it; null when the mod has no copy.
    string? ModStamp(string modRoot, string romfsPath);
    /// The mod's copy, decompressed (only asked after <see cref="ModStamp"/> said it is there).
    byte[]? ReadMod(string modRoot, string romfsPath);
}

/// The app's files: the game dump through <see cref="ModdedRomfs"/>'s rules (a mod file is its own copy when it is
/// there; zstd is unpacked), without reading the game's copy to answer "does the mod have one" (SWP-1).
public sealed class StudioFileSource(Studio studio) : ISwapFileSource
{
    public string GameKey => studio.DumpKey;
    public byte[]? ReadGame(string romfsPath) => ModdedRomfs.ReadGame(studio, romfsPath)?.Plain;
    public IEnumerable<string> GamePaths => studio.Vanilla?.Paths ?? [];

    public string? ModStamp(string modRoot, string romfsPath)
    {
        if (ModdedRomfs.Override(modRoot, romfsPath) is not { } f) return null;
        var fi = new FileInfo(f);
        return fi.Exists ? $"{fi.FullName}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}" : null;
    }

    public byte[]? ReadMod(string modRoot, string romfsPath) =>
        ModdedRomfs.Override(modRoot, romfsPath) is { } f ? studio.ReadPlain(f, romfsPath) : null;
}

/// One game-file read module for the swap (review candidate C1): every read a swap, a Position-panel Save or a fit
/// makes of the game's files and the working mod's goes through here, so each (file, stamp) is read and unpacked
/// once and shared by every step of an operation and the operations after it.
///  * Keyed by stamp: a game file by (dump key, path); a mod file by its full path, time and size, which a write
///    (ModWrites: a temp file moved over it) always changes. A changed mod file is read again; nothing stale is
///    handed out.
///  * Immutable results: what is kept is never handed out; each read gets its own copy (a memory copy, against a
///    read from the dump on the hard disk and an unpack), so a caller that changes the bytes it got (several steps
///    patch in place) can't change what the next caller reads.
///  * A byte budget (<see cref="Workspace.Throttle.MemoryBudget"/>): the least recently used go first; a file
///    bigger than an eighth of it is read and not kept.
///  * <see cref="Recorder"/>: what one operation read, with stamps (the built-swap memory keys on it).
public static class SwapReads
{
    /// The store every <see cref="StudioSwapFiles"/> shares.
    public static Store Shared { get; } = new(Workspace.Throttle.MemoryBudget(16, 96L << 20, 768L << 20));

    /// What an operation read: (kind "g"/"m", romfs path) -> the stamp it saw (null: the file wasn't there).
    public sealed class Recorder
    {
        readonly ConcurrentDictionary<(char Kind, string Path), string?> _seen = new();
        internal void Saw(char kind, string path, string? stamp) => _seen.TryAdd((kind, path), stamp);
        public IReadOnlyDictionary<(char Kind, string Path), string?> Seen => _seen;
    }

    /// Bytes kept by stamp within a budget. Thread-safe; a file being read is read once for everyone asking.
    public sealed class Store(long budget)
    {
        sealed class Entry
        {
            public required Lazy<byte[]?> Bytes;
            public long Used;
            public long Size;
        }

        readonly ConcurrentDictionary<string, Entry> _map = new(StringComparer.Ordinal);
        long _bytes, _tick;
        public long Budget { get; set; } = budget;
        /// Reads that went to the source (not kept, or not yet): tests count these.
        public int SourceReads;

        /// The bytes for <paramref name="key"/> (a copy), read with <paramref name="read"/> when they aren't kept.
        public byte[]? Get(string key, Func<byte[]?> read) => Kept(key, read)?.ToArray();

        /// Whether there are bytes for <paramref name="key"/>: read (and kept) as <see cref="Get"/> does, without the copy.
        public bool Has(string key, Func<byte[]?> read) => Kept(key, read) != null;

        byte[]? Kept(string key, Func<byte[]?> read)
        {
            var e = _map.GetOrAdd(key, _ => new Entry { Bytes = new Lazy<byte[]?>(() => { Interlocked.Increment(ref SourceReads); return read(); }, LazyThreadSafetyMode.ExecutionAndPublication) });
            byte[]? b;
            try { b = e.Bytes.Value; }
            catch { _map.TryRemove(new KeyValuePair<string, Entry>(key, e)); throw; }   // a failed read isn't kept
            e.Used = Interlocked.Increment(ref _tick);
            // counted once, and only while it is kept (two callers get a new one at once; a trim may have let go of it)
            if (e.Size == 0 && b != null)
            lock (_map)
            {
                if (e.Size != 0 || !_map.TryGetValue(key, out var kept) || !ReferenceEquals(kept, e)) return b;
                if (b.Length > Budget / 8) { _map.TryRemove(new KeyValuePair<string, Entry>(key, e)); return b; }   // too big to keep
                e.Size = b.Length;
                if (Interlocked.Add(ref _bytes, b.Length) > Budget) Trim();
            }
            return b;
        }

        void Trim()
        {
            lock (_map)
                foreach (var (k, e) in _map.OrderBy(kv => kv.Value.Used).ToList())
                {
                    if (Interlocked.Read(ref _bytes) <= Budget * 3 / 4) break;
                    if (_map.TryRemove(new KeyValuePair<string, Entry>(k, e))) Interlocked.Add(ref _bytes, -e.Size);
                }
        }

        /// Forgets everything (tests; a game dump reset).
        public void Clear() { lock (_map) { _map.Clear(); Interlocked.Exchange(ref _bytes, 0); } }
        public long Bytes => Interlocked.Read(ref _bytes);
    }
}
