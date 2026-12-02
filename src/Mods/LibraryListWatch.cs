namespace OotModStudio.Mods;

/// Watches one library's library.json for changes made by anyone (the command line, a text editor, the window's own
/// saves too) and calls <see cref="Changed"/> once things are quiet for <see cref="Debounce"/> (an atomic save is a
/// write and a rename; an editor may write twice). On a pool thread. Whether the change was someone else's is for the
/// caller to ask (<see cref="ModLibrary.ChangedOnDisk"/>: the library's own saves don't count).
public sealed class LibraryListWatcher : IDisposable
{
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(400);

    readonly FileSystemWatcher _w;
    readonly System.Threading.Timer _quiet;
    readonly Action _changed;
    int _disposed;

    public string Root { get; }

    public LibraryListWatcher(string root, Action changed)
    {
        Root = Path.GetFullPath(root);
        _changed = changed;
        _quiet = new System.Threading.Timer(_ => { if (Volatile.Read(ref _disposed) == 0) _changed(); }, null, Timeout.Infinite, Timeout.Infinite);
        _w = new FileSystemWatcher(Root, "library.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime };
        _w.Changed += (_, _) => Poke();
        _w.Created += (_, _) => Poke();
        _w.Deleted += (_, _) => Poke();
        _w.Renamed += (_, _) => Poke();   // the atomic save: library.json.writing moved over library.json
        _w.Error += (_, _) => Poke();     // too many changes at once: look anyway
        _w.EnableRaisingEvents = true;
    }

    void Poke()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try { _quiet.Change(Debounce, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _w.EnableRaisingEvents = false;
        _w.Dispose();
        _quiet.Dispose();
    }
}

/// What the window does when library.json changed (the seam: no window needed to test it). Called on the window's
/// thread, after <see cref="LibraryListWatcher"/>'s quiet time and again while it waits:
///  * nobody else changed the file (the window's own save): nothing;
///  * the user is in the middle of something (a drag, a rename or another question on screen): it waits, and the
///    caller calls again a little later;
///  * otherwise: the Mods tab is read and shown again, with a quiet note (<see cref="Said"/>).
public sealed class LibraryListRefresh(Func<bool> changedOnDisk, Func<bool> busy, Action refresh, Action<string> say)
{
    public const string Said = "The mod list was changed outside the app; showing the new list.";

    public enum Outcome { Nothing, Waiting, Refreshed }

    /// A change is waiting for the user to finish (call <see cref="Nudge"/> again).
    public bool Waiting { get; private set; }

    public Outcome Nudge()
    {
        if (!Waiting && !changedOnDisk()) return Outcome.Nothing;
        if (busy()) { Waiting = true; return Outcome.Waiting; }
        Waiting = false;
        refresh();
        say(Said);
        return Outcome.Refreshed;
    }
}
