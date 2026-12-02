using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// "Which enabled mod's copy does the game load for this path": the first enabled mod in the load order that has
/// the file wins. <see cref="ModdedRomfs"/> answers for one mod; this answers for the whole load order, from an
/// index of the enabled mods' files that is built once and kept until something changes it:
/// a write through <see cref="ModWrites"/>, a change to the library's order or switches, a mod's folder gaining,
/// losing or changing a file (seen by a folder watcher, <see cref="ModFacts.WatchedGeneration"/>; a folder that can't
/// be watched is checked on the disk at most once a second), or <see cref="Invalidate"/>.
/// For many questions in a row (a list of every catalog entry) take one <see cref="Snapshot"/> and ask it.
/// Safe to call from any thread.
public sealed class LoadOrderFiles : IDisposable
{
    /// The winning copy of a file: where it is and whose it is.
    public sealed record Hit(string File, ModTarget Mod);

    internal sealed record Index(string Signature, Dictionary<string, Hit> Winners, Dictionary<string, Hit> Workshop, List<(string Dir, long Stamp)> Folders, List<(string Root, int Gen)> Watched, int Version);

    /// The answers as they were when it was taken: nothing is read or checked again while it is asked.
    public sealed class View
    {
        readonly Index _ix;
        internal View(Index ix) => _ix = ix;
        public int Version => _ix.Version;
        public Hit? Winner(string romfsPath, bool workshopFirst = false)
        {
            string key = Key(romfsPath);
            if (workshopFirst && _ix.Workshop.TryGetValue(key, out var w)) return w;
            return _ix.Winners.GetValueOrDefault(key);
        }
        public IEnumerable<KeyValuePair<string, Hit>> Under(string folder)
        {
            string prefix = Key(folder).TrimEnd('/') + "/";
            return _ix.Winners.Where(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// The answers as they are now, checked once: for many questions in a row.
    public View Snapshot() => new(Current());

    /// How many times the index was checked against the library and the folders (tests and measurements).
    public int Checks { get; private set; }

    readonly Func<IReadOnlyList<(ModTarget Mod, bool Enabled)>> _mods;
    readonly Func<ModTarget?> _workshop;
    readonly object _lock = new();
    readonly Action<ModWrite> _onWrite;
    Index? _index;
    long _checkedAt;
    int _version;
    volatile bool _dirty;

    /// <param name="mods">The library's mods in load order (index 0 wins) with their switches.</param>
    /// <param name="workshop">The mod chosen in Workshop (it may be outside the library), or null.</param>
    public LoadOrderFiles(Func<IReadOnlyList<(ModTarget Mod, bool Enabled)>> mods, Func<ModTarget?>? workshop = null)
    {
        _mods = mods; _workshop = workshop ?? (() => null);
        _onWrite = _ => _dirty = true;
        ModWrites.Changed += _onWrite;
    }

    public static LoadOrderFiles For(Studio studio) => new(
        () => { try { return studio.Library.Mods.Select(m => (new ModTarget(m.Name, Path.GetFullPath(m.Folder)), m.Enabled)).ToList(); } catch { return []; } },
        () => ModWrites.Current(studio));

    public void Dispose() => ModWrites.Changed -= _onWrite;

    /// Forget the index: the next question reads the mods' folders again.
    public void Invalidate() => _dirty = true;

    /// Changes whenever the index was rebuilt: put it in the key of anything derived from several answers.
    public int Version { get { Current(); return _version; } }

    /// Told (once per problem) when a mod's folder couldn't be read; its files are then left out until it can.
    public Action<string>? Problem { get; set; }
    readonly HashSet<string> _told = new(StringComparer.Ordinal);

    /// How many times the mods' folders were read (tests and measurements).
    public int Builds { get; private set; }

    /// The copy the game loads, or null when no enabled mod has the file (the game's own is used).
    /// <paramref name="workshopFirst"/>: the Workshop mod's copy wins when it has one, switched on or not - edits
    /// in progress are shown where they are being made.
    public Hit? Winner(string romfsPath, bool workshopFirst = false) => Snapshot().Winner(romfsPath, workshopFirst);

    /// Every winning file under a romfs folder ("Model/"), by romfs path.
    public IEnumerable<KeyValuePair<string, Hit>> Under(string folder) => Snapshot().Under(folder);

    public static string StampOf(string file)
    {
        try { var fi = new FileInfo(file); return $"mod|{fi.FullName}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}"; }
        catch (IOException) { return "mod|" + file + "|gone"; }
    }

    static string Key(string romfsPath) => romfsPath.Replace('\\', '/');

    Index Current()
    {
        lock (_lock)
        {
            Checks++;
            var mods = _mods();
            var workshop = _workshop();
            string sig = string.Join("|", mods.Select(m => $"{m.Mod.Root}:{(m.Enabled ? 1 : 0)}")) + "||" + workshop?.Root;
            long now = Environment.TickCount64;
            bool stale = _index == null || _dirty || _index.Signature != sig || _index.Watched.Any(w => ModFacts.WatchedGeneration(w.Root) != w.Gen);
            if (!stale && _index!.Folders.Count > 0 && now - _checkedAt >= 1000)
            {
                _checkedAt = now;
                stale = _index!.Folders.Any(f => FolderStamp(f.Dir) != f.Stamp);
            }
            if (!stale) return _index!;
            _dirty = false; _checkedAt = now;
            return _index = Build(mods, workshop, sig);
        }
    }

    static long FolderStamp(string dir) { try { return Directory.Exists(dir) ? Directory.GetLastWriteTimeUtc(dir).Ticks : 0; } catch (IOException) { return -1; } }

    Index Build(IReadOnlyList<(ModTarget Mod, bool Enabled)> mods, ModTarget? workshop, string sig)
    {
        Builds++;
        var folders = new List<(string, long)>();
        var watched = new List<(string, int)>();
        Dictionary<string, Hit> Files(IEnumerable<ModTarget> from)
        {
            var res = new Dictionary<string, Hit>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in from)
            {
                string romfs = m.Romfs;
                // watched (taken before the walk, so a change during it is noticed); else its folders' stamps are kept
                int? gen = ModFacts.WatchedGeneration(m.Root);
                if (gen is { } g) watched.Add((m.Root, g)); else folders.Add((romfs, FolderStamp(romfs)));
                if (!Directory.Exists(romfs)) continue;
                try
                {
                    if (gen == null) foreach (var dir in Directory.EnumerateDirectories(romfs, "*", SearchOption.AllDirectories)) folders.Add((dir, FolderStamp(dir)));
                    foreach (var f in Directory.EnumerateFiles(romfs, "*", SearchOption.AllDirectories))
                    {
                        string rel = Path.GetRelativePath(romfs, f).Replace('\\', '/');
                        // IsIgnored leaves out the helper files of a write too (a ".writing" temp file: LibraryFile.IsHelperFile)
                        if (!ModLibrary.IsIgnored(rel)) res.TryAdd(rel, new Hit(f, m));   // first in the load order wins
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // the stamps notice when the folder can be read again
                    string text = $"Couldn't read the files of the mod \"{m.Name}\": {e.Message}";
                    if (_told.Add(text)) Problem?.Invoke(text);
                }
            }
            return res;
        }
        var winners = Files(mods.Where(m => m.Enabled).Select(m => m.Mod));
        var ws = workshop != null ? Files([workshop]) : new Dictionary<string, Hit>(StringComparer.OrdinalIgnoreCase);
        return new Index(sig, winners, ws, folders, watched, ++_version);
    }
}
