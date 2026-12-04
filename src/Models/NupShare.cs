using OotModStudio.Nup;
using OotModStudio.Workspace;

namespace OotModStudio.Models;

/// One parsed copy of a game dump (.nup) for the whole app. Parsing the 186,808-file table takes 0.8–1.3 s and holds
/// ~180 MB, and the catalog, the game files (VanillaStore) and the Workshop's file tree each used to parse their own,
/// 2–3 times per start. They now take a lease on the one copy; it is let go when the last lease is.
/// The dump is identified by its path, size and time: a dump replaced on disk is parsed again.
public static class NupShare
{
    internal sealed class Shared
    {
        public required string Key { get; init; }
        public required Lazy<(NupSource Source, Dictionary<string, ModelEntry> Index)> Value { get; init; }
        public int Leases;
    }

    static readonly object Lock = new();
    static readonly Dictionary<string, Shared> Open = new(StringComparer.OrdinalIgnoreCase);

    /// A hold on the shared copy of a dump: <see cref="Source"/> (layered base + update romfs, every file) and an index
    /// by romfs path. Dispose it when done; the copy goes when nobody holds it.
    public sealed class Lease : IDisposable
    {
        readonly Shared _shared;
        readonly string _path;
        int _released;
        internal Lease(string path, Shared s) { _path = path; _shared = s; }
        /// Changes with the dump's files.
        public string Key => _shared.Key;
        public NupSource Source => _shared.Value.Value.Source;
        public IReadOnlyDictionary<string, ModelEntry> Index => _shared.Value.Value.Index;
        public void Dispose() { if (Interlocked.Exchange(ref _released, 1) == 0) Release(_path, _shared); }
    }

    static string KeyOf(string full, string? update)
    {
        if (Directory.Exists(full)) return RomfsListing.Of(full).Stamp + "|" + update + (update != null ? RomfsListing.Of(update).Stamp : "");
        var fi = new FileInfo(full);
        return $"{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
    }

    /// A lease on the parsed dump at <paramref name="nupPath"/> (parsed now when nobody holds it). Throws what parsing
    /// throws (a missing or broken dump); nothing is kept then.
    /// <param name="nupPath">the .nup, or a romfs folder</param>
    /// <param name="update">a partial update's romfs folder, laid over the first</param>
    public static Lease Acquire(string nupPath, string? update = null)
    {
        string full = Path.GetFullPath(nupPath.Trim().Trim('"', '\''));
        string key = KeyOf(full, update);
        Shared s;
        lock (Lock)
        {
            if (!Open.TryGetValue(full, out s!) || s.Key != key)
            {
                // a dump changed on disk: the old copy stays with its holders, new leases get the new one
                s = new Shared
                {
                    Key = key,
                    Value = new(() =>
                    {
                        var src = Directory.Exists(full)
                            ? new NupSource(NupReader.OfFolders([.. new[] { full, update }.OfType<string>().Select(RomfsListing.Of)]), modelsOnly: false)
                            : new NupSource(full, modelsOnly: false);
                        return (src, src.Entries.ToDictionary(e => e.RomfsPath, StringComparer.Ordinal));
                    }, LazyThreadSafetyMode.ExecutionAndPublication),
                };
                Open[full] = s;
            }
            s.Leases++;
        }
        try { _ = s.Value.Value; }   // parsed outside the lock: a second caller for the same dump waits on this one
        catch
        {
            Release(full, s);
            throw;
        }
        return new Lease(full, s);
    }

    static void Release(string full, Shared s)
    {
        bool dispose;
        lock (Lock)
        {
            dispose = --s.Leases == 0;
            if (dispose && Open.TryGetValue(full, out var now) && ReferenceEquals(now, s)) Open.Remove(full);
        }
        if (dispose && s.Value.IsValueCreated) s.Value.Value.Source.Dispose();
    }

    /// How many dumps are held now (tests).
    public static int HeldCount { get { lock (Lock) return Open.Count; } }
}
