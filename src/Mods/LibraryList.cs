using System.Security.Cryptography;
using System.Text;

namespace OotModStudio.Mods;

/// The mod list as names: the load order (index 0 = highest priority) and which mods are on. Names compare without
/// case, as mod folders do.
public sealed class ListState
{
    public ListState(IEnumerable<string> order, IEnumerable<string> enabled)
    {
        Order = [.. order];
        Enabled = new HashSet<string>(enabled, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> Order { get; }
    public IReadOnlySet<string> Enabled { get; }

    public bool SameAs(ListState other) =>
        Order.SequenceEqual(other.Order, StringComparer.OrdinalIgnoreCase) && Enabled.SetEquals(other.Enabled);
}

/// What a merge made: the list to write, and a plain sentence for each change that no longer applied.
public sealed record ListMerge(ListState Result, IReadOnlyList<string> Notes);

/// The one rule for writing library.json when someone else changed it since this copy last read or wrote it
/// (architecture review D6): never write a stale copy. The file is read again and only THIS copy's own changes are
/// put on top of it: a mod switched on or off, moved, added or taken out. A merge of intents, not of whole files.
/// A change about a mod that is no longer there (removed underneath) is not brought back: it is said instead.
///
/// The intents are worked out from what this copy last read or wrote (<c>seen</c>) and what it holds now
/// (<c>mine</c>):
///  * on/off: a mod whose on/off differs from <c>seen</c> (or that is new in <c>mine</c>) is set to <c>mine</c>'s.
///  * taken out: a mod in <c>seen</c> but not in <c>mine</c> is taken out of the list.
///  * added or moved: the mods that keep their order relative to each other (the longest run in the same order in
///    both) stay put; each other one (moved, or new) is placed right after the mod before it in <c>mine</c>, or at
///    the top when none is before it.
/// Applied to <c>seen</c> itself, this gives exactly <c>mine</c>.
///
/// The read-apply-write step is made exclusive across processes by <see cref="Hold"/> (a named mutex keyed by the
/// library's full path), so two writers at the same instant can't both read the old file.
public static class LibraryList
{
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static ListMerge Merge(ListState seen, ListState mine, ListState disk)
    {
        var notes = new List<string>();
        var seenSet = new HashSet<string>(seen.Order, Names);
        var mineSet = new HashSet<string>(mine.Order, Names);
        var diskSet = new HashSet<string>(disk.Order, Names);

        // taken out by this copy
        var removed = new HashSet<string>(seen.Order.Where(n => !mineSet.Contains(n)), Names);
        var order = disk.Order.Where(n => !removed.Contains(n)).ToList();
        var on = new HashSet<string>(disk.Enabled.Where(n => diskSet.Contains(n) && !removed.Contains(n)), Names);

        // added or moved by this copy
        var common = mine.Order.Where(seenSet.Contains).ToList();
        var kept = new HashSet<string>(LongestRun(seen.Order.Where(mineSet.Contains).ToList(), common), Names);
        var unlisted = new HashSet<string>(Names);   // added or moved, but no longer in the library
        for (int i = 0; i < mine.Order.Count; i++)
        {
            string n = mine.Order[i];
            if (kept.Contains(n)) continue;
            bool added = !seenSet.Contains(n);
            if (!diskSet.Contains(n))
            {
                unlisted.Add(n);
                notes.Add(added ? $"“{n}” is no longer in the library folder, so it wasn't put back in the mod list."
                                : $"“{n}” was taken out of the library outside the app, so it wasn't moved.");
                continue;
            }
            int at = order.FindIndex(x => Names.Equals(x, n));
            if (at >= 0) order.RemoveAt(at);
            int place = 0;
            for (int j = i - 1; j >= 0; j--)
            {
                int p = order.FindIndex(x => Names.Equals(x, mine.Order[j]));
                if (p >= 0) { place = p + 1; break; }
            }
            order.Insert(place, Spelled(n, disk));
        }

        // switched on or off by this copy
        foreach (string n in mine.Order)
        {
            bool want = mine.Enabled.Contains(n);
            if (seenSet.Contains(n) && seen.Enabled.Contains(n) == want) continue;   // not changed here
            if (!diskSet.Contains(n))
            {
                if (!unlisted.Contains(n) && (seenSet.Contains(n) || want))
                    notes.Add($"“{n}” was taken out of the library outside the app, so it wasn't switched {(want ? "on" : "off")}.");
                continue;
            }
            if (want) on.Add(n); else on.Remove(n);
        }
        return new ListMerge(new ListState(order, order.Where(on.Contains)), notes);
    }

    /// The name as the file on disk spells it (a folder renamed only in case keeps the disk's spelling).
    static string Spelled(string n, ListState disk) => disk.Order.FirstOrDefault(x => Names.Equals(x, n)) ?? n;

    /// The longest run of names in the same order in both lists (both hold the same names).
    static List<string> LongestRun(List<string> a, List<string> b)
    {
        int n = a.Count, m = b.Count;
        var len = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                len[i, j] = Names.Equals(a[i], b[j]) ? len[i + 1, j + 1] + 1 : Math.Max(len[i + 1, j], len[i, j + 1]);
        var run = new List<string>();
        for (int i = 0, j = 0; i < n && j < m;)
        {
            if (Names.Equals(a[i], b[j])) { run.Add(b[j]); i++; j++; }
            else if (len[i + 1, j] >= len[i, j + 1]) i++;
            else j++;
        }
        return run;
    }

    // ------------------------------------------------------------------ one writer at a time, across processes

    /// How long a save waits for another writer of the same list (the window, the command line) to finish.
    internal static TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// The mutex's name for the library at <paramref name="root"/> (the session's Local\ namespace, like the
    /// single-instance claim: the window and the command line of one sign-in share it).
    internal static string LockName(string root) =>
        @"Local\OMS-library-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).TrimEnd('\\', '/').ToUpperInvariant())))[..24];

    /// Holds the library's list for one read-apply-write (keep it short). Throws <see cref="LibraryListBusyException"/>
    /// when another writer holds it for longer than <see cref="Wait"/>. Dispose on the same thread.
    public static IDisposable Hold(string root)
    {
        var m = new Mutex(false, LockName(root));
        try
        {
            if (!m.WaitOne(Wait)) { m.Dispose(); throw new LibraryListBusyException(); }
        }
        catch (AbandonedMutexException) { }   // a writer ended without letting go (it was closed): ours now; its write was atomic
        return new Held(m);
    }

    sealed class Held(Mutex m) : IDisposable
    {
        bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            m.ReleaseMutex();
            m.Dispose();
        }
    }
}

/// Another writer (the window, the command line) kept the mod list for longer than a save waits. Nothing was written.
public sealed class LibraryListBusyException : IOException
{
    public LibraryListBusyException()
        : base("The mod list is being saved by another copy of OoT Mod Studio (the window or the command line), so this change wasn't saved; try again in a moment. Nothing was changed.") { }
}
