using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OotModStudio.Workspace;

namespace OotModStudio.Mods;

/// The install check's memory that survives sessions (efficiency review 2026-11-26, candidate C3, INS-3/INS-4). One
/// module answers "what did a file give the last time it was read, if it is still the same file": the first bytes of
/// a mod's file (<see cref="InstallCache.FirstBytes"/>: is it zstd, with which dictionary) and what each installed
/// file adds to the size table (<see cref="Restbl.RestblScan"/>). It used to die with the process, so the first check
/// and the first install of every session read and decompressed every file again.
///
/// The key, every part of it, so a hit is never a different file's answer:
///  * the file's full path (the target is part of it: two targets never share an entry), its size and its time;
///  * the shelf's context: for the size table the game data's identity (<see cref="GameKey"/>: the RESTBL data folder
///    and the size and time of every file in it, which hold the vanilla tables, checksums and zstd dictionaries the
///    scan reads) and the game version; the file heads need none (they are the file's own bytes);
///  * the app: its version and build (<see cref="App"/>) and <see cref="Schema"/>: another build may read files
///    another way, so its memory is not used (it is rebuilt).
/// The load order is not a key part: it decides which file is installed, and that file's path, size and time are.
/// Nothing here reads the game dump.
///
/// Stored through <see cref="LibraryFile"/>: written atomically; a store that can't be parsed is set aside and rebuilt
/// from nothing, never trusted; one another build or context wrote is rebuilt the same way. Saves are gathered for a
/// moment (<see cref="SaveSoon"/>) and made at exit, so an install doesn't wait for them.
internal sealed class InstallMemory
{
    /// The layout of the stored files. Raise it when a stored row's meaning changes.
    internal const int Schema = 1;

    /// This build: its version and its module id (a new compile is a new build).
    internal static readonly string App = BuildId(typeof(InstallMemory).Assembly);

    static string BuildId(Assembly a) =>
        (a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? a.GetName().Version?.ToString() ?? "?")
        + "/" + a.ManifestModule.ModuleVersionId.ToString("N");

    /// Where the shared memory lives: %LOCALAPPDATA%\OotModStudio\install-memory. Tests point it at a temp folder for
    /// the whole run (OotModStudio.Tests' module initializer), so a test never writes into the user's profile.
    internal static string? FolderForTests;

    static string DefaultFolder => FolderForTests ?? Path.Combine(AppPaths.Local, "install-memory");

    static InstallMemory? _shared;
    static readonly object SharedLock = new();

    /// The memory the app uses (one per folder: a test that moves <see cref="FolderForTests"/> gets a new one).
    internal static InstallMemory Shared
    {
        get
        {
            lock (SharedLock)
            {
                string folder = DefaultFolder;
                if (_shared == null || !string.Equals(_shared.Folder, folder, StringComparison.OrdinalIgnoreCase))
                {
                    _shared?.Save();
                    _shared = new InstallMemory(folder);
                }
                return _shared;
            }
        }
    }

    static InstallMemory() => AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { _shared?.Save(); } catch { } };

    public InstallMemory(string folder, string? app = null)
    {
        Folder = Path.GetFullPath(folder);
        _app = app ?? App;
        _saveTimer = new System.Threading.Timer(_ => { try { Save(); } catch { } });
    }

    public string Folder { get; }
    readonly string _app;
    readonly System.Threading.Timer _saveTimer;
    readonly ConcurrentDictionary<string, object> _shelves = new(StringComparer.Ordinal);

    /// How many restbl shelves (one per game data and version) are kept in the folder; older ones go.
    internal const int RestblShelvesKept = 4;

    // ------------------------------------------------------------------ the shelves

    /// The first 32 bytes of a file (null: it has fewer than 8).
    internal sealed record HeadRow(long L, long T, byte[]? B) : IStamped;

    /// What one file adds to the size table: (entry, size) pairs as two lists, the warnings it gave, and whether it
    /// differs from vanilla.
    internal sealed record RestblRow(long L, long T, string[] N, uint[] S, string[] F, bool M) : IStamped;

    internal interface IStamped { long L { get; } long T { get; } }

    public Shelf<HeadRow> Heads => (Shelf<HeadRow>)_shelves.GetOrAdd("heads", n => new Shelf<HeadRow>(this, n, "", 50_000, CheckHead));

    /// The size-table rows for one game data (<see cref="GameKey"/>) and version.
    public Shelf<RestblRow> Restbl(string gameKey, int version)
    {
        string context = $"{gameKey}|{version}";
        string name = "restbl-" + Hash(context);
        return (Shelf<RestblRow>)_shelves.GetOrAdd(name, n => new Shelf<RestblRow>(this, n, context, 200_000, CheckRestbl));
    }

    static void CheckHead(HeadRow r)
    {
        if (r.L < 0 || (r.B != null && r.B.Length != 32)) throw new InvalidDataException("a file head that isn't 32 bytes");
    }

    static void CheckRestbl(RestblRow r)
    {
        if (r.L < 0 || r.N == null || r.S == null || r.F == null || r.N.Length != r.S.Length || r.N.Any(n => n == null) || r.F.Any(f => f == null))
            throw new InvalidDataException("a size-table row that doesn't add up");
    }

    /// The identity of the game data a size-table scan reads: the game, its data folder, and the size and time of
    /// every file in it (vanilla tables, checksums, zstd dictionaries). A changed or added file is a new identity.
    public static string GameKey(string gameId, string dataDir)
    {
        var sb = new StringBuilder(gameId).Append('|').Append(Path.GetFullPath(dataDir).ToLowerInvariant());
        try
        {
            foreach (var f in new DirectoryInfo(dataDir).EnumerateFiles("*", SearchOption.AllDirectories).OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase))
                sb.Append('|').Append(Path.GetRelativePath(dataDir, f.FullName).ToLowerInvariant()).Append('*').Append(f.Length).Append('*').Append(f.LastWriteTimeUtc.Ticks);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { sb.Append("|unlisted:").Append(Guid.NewGuid().ToString("N")); }   // never matches: nothing is reused
        return Hash(sb.ToString());
    }

    /// <see cref="GameKey(string, string)"/> of a game data.
    public static string GameKey(Restbl.GameData game) => GameKey(game.Game.Id, game.Game.DataDir);

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..24].ToLowerInvariant();

    // ------------------------------------------------------------------ saving

    /// Saves what changed in a moment (changes come in bursts: a scan's 800 files).
    public void SaveSoon() { if (!_closed) try { _saveTimer.Change(1500, Timeout.Infinite); } catch (ObjectDisposedException) { } }

    volatile bool _closed;

    /// No more timed saves (a test's memory, before its folder is removed). <see cref="Save"/> still works.
    public void Close() { _closed = true; _saveTimer.Dispose(); }

    /// Saves every shelf that changed since its last save. Never throws for a file that can't be written (the
    /// memory is then kept for this session only).
    public void Save()
    {
        foreach (var shelf in _shelves.Values) ((IShelf)shelf).Save();
        PruneRestblShelves();
    }

    void PruneRestblShelves()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            // only this module's own files: restbl-<24 hex>.json (and the copies LibraryFile keeps beside them)
            var shelves = new DirectoryInfo(Folder).GetFiles("restbl-*.json").Where(f => f.Name.Length == "restbl-".Length + 24 + ".json".Length)
                .OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            foreach (var old in shelves.Skip(RestblShelvesKept))
            {
                if (_shelves.ContainsKey(Path.GetFileNameWithoutExtension(old.Name))) continue;   // in use now
                try { old.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    interface IShelf { void Save(); }

    /// One file of rows, each keyed by a file's full path and valid only while that file has the row's size and time.
    /// Thread-safe.
    internal sealed class Shelf<T> : IShelf where T : class, IStamped
    {
        sealed record Stored(int Schema, string App, string Context, Dictionary<string, T> Rows);

        readonly InstallMemory _owner;
        readonly string _context;
        readonly int _cap;
        readonly Action<T> _check;
        readonly object _lock = new();
        ConcurrentDictionary<string, T>? _rows;
        readonly ConcurrentDictionary<string, byte> _used = new(StringComparer.OrdinalIgnoreCase);
        LibraryRead? _read;   // the token a save needs; null: this session can't save (the file couldn't be opened)
        bool _dirty;

        internal Shelf(InstallMemory owner, string name, string context, int cap, Action<T> check)
        {
            _owner = owner; _context = context; _cap = cap; _check = check;
            File = Path.Combine(owner.Folder, name + ".json");
        }

        public string File { get; }

        /// Rows read from the store (tests and measurements): how many the last load found, and what it said.
        public int Loaded { get; private set; }
        public string LoadState { get; private set; } = "";

        ConcurrentDictionary<string, T> Rows
        {
            get
            {
                if (_rows is { } r) return r;
                lock (_lock) return _rows ??= Load();
            }
        }

        ConcurrentDictionary<string, T> Load()
        {
            var rows = new ConcurrentDictionary<string, T>(StringComparer.OrdinalIgnoreCase);
            var read = LibraryFile.Read(File, text =>
            {
                var s = JsonSerializer.Deserialize<Stored>(text) ?? throw new InvalidDataException("no content");
                if (s.Rows == null || s.App == null || s.Context == null) throw new InvalidDataException("not a memory file");
                foreach (var row in s.Rows.Values) { if (row == null) throw new InvalidDataException("an empty row"); _check(row); }
                return s;
            });
            if (read.Unreadable)
            {
                // damaged (or locked): nothing in it is trusted. A copy was set aside when its bytes could be read; then
                // it is replaced with what this session learns, else this session keeps its memory to itself
                _read = LibraryFile.ReplaceKept(read);
                LoadState = "unreadable";
                return rows;
            }
            _read = read;
            if (read.Found && read.Value is { } stored)
            {
                if (stored.Schema != Schema || stored.App != _owner._app || stored.Context != _context) { LoadState = "other build"; return rows; }   // rebuilt
                foreach (var (k, v) in stored.Rows) rows[k] = v;
                LoadState = "found";
            }
            else LoadState = "missing";
            Loaded = rows.Count;
            return rows;
        }

        /// The row for <paramref name="file"/> when it was made from the file as it is now (same size and time).
        public bool TryGet(string file, long length, long ticks, out T row)
        {
            if (Rows.TryGetValue(file, out var r) && r.L == length && r.T == ticks && length >= 0)
            {
                _used.TryAdd(file, 0);
                row = r;
                return true;
            }
            row = null!;
            return false;
        }

        public void Put(string file, T row)
        {
            if (row.L < 0) return;
            _check(row);
            Rows[file] = row;
            _used.TryAdd(file, 0);
            lock (_lock) _dirty = true;
            _owner.SaveSoon();
        }

        /// Forgets these files (they were just written or removed).
        public void Forget(IEnumerable<string> files)
        {
            bool any = false;
            foreach (var f in files) if (Rows.TryRemove(f, out _)) any = true;
            if (!any) return;
            lock (_lock) _dirty = true;
            _owner.SaveSoon();
        }

        public int Count => Rows.Count;

        public void Save()
        {
            lock (_lock)
            {
                if (!_dirty || _rows == null) return;
                if (_read == null) return;   // the file couldn't be opened at load: never written over blind
                var rows = new Dictionary<string, T>(_rows, StringComparer.OrdinalIgnoreCase);
                if (rows.Count > _cap)
                {
                    // the rows this session didn't use go first, then the rest down to the cap
                    foreach (var k in rows.Keys.Where(k => !_used.ContainsKey(k)).ToList()) { if (rows.Count <= _cap) break; rows.Remove(k); }
                    foreach (var k in rows.Keys.ToList()) { if (rows.Count <= _cap) break; rows.Remove(k); }
                    foreach (var k in _rows.Keys.Where(k => !rows.ContainsKey(k)).ToList()) _rows.TryRemove(k, out _);
                }
                string text = JsonSerializer.Serialize(new Stored(Schema, _owner._app, _context, rows));
                if (LibraryFile.TrySave(_read, text, out _)) _dirty = false;
            }
        }
    }
}
