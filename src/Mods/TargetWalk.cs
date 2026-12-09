using System.Diagnostics;
using OotModStudio.Workspace;

namespace OotModStudio.Mods;

/// The one drive walk of the startup look (1.5.3, review 3 card 5: it replaces the two walks TargetAutoscan and
/// RecompTargets each ran, one after the other, up to about 16 s on a day both were due). It only lists folders and
/// reads nothing else; it finds the folders that hold one of the exes looked for (every emulator, port and recomp the
/// studio installs into), and the callers say what each one is (<see cref="TargetAutoscan"/>: a portable Switch
/// emulator, a port or 3DS emulator of another game; <see cref="RecompTargets.At"/>: a recomp build).
///
/// How far it looks: every folder down to <c>depth</c> levels below a root; below that only the folder names installs
/// usually have (<see cref="Usual"/>, picked from one listing of the folder) and one level inside them (a port
/// unpacked as SoH\SoH-Ackbar-Win64, Longshot's version folders Longshot\v3.0.0). A folder of a usual name at the
/// last listed level is looked into one level too.
///
/// Speed (SCAN-P1):
///   - A folder is listed once per walk, even when two roots reach it (C:\ and C:\Program Files used to be walked
///     separately, each to depth 2): a folder already listed with as many levels left is skipped. The roots inside a
///     drive go first, so the drive's own root skips what they covered.
///   - Drives side by side; inside one drive the roots one at a time on a hard disk (<see cref="Throttle.Disk"/>),
///     where seeks between two walks fight each other. Below the window's priority.
///   - Below the last level a folder is listed once and the usual names picked from it, instead of asking for each
///     name (about 25 look-ups a folder, between the two old walks).
///   - One time budget for the whole walk (8 s at the startup look, where the two walks had 8 s each); what it
///     found by then is kept.
///
/// A walk the budget cuts picks up where it stopped (SCAN-N1, review of 2026-11-25 candidate 7): its outcome lists
/// the folders it had not looked at yet (<see cref="Outcome.Pending"/>: what was still queued, in the order it would
/// have gone on), and <see cref="Resume"/> walks exactly those. A cut walk used to count as a whole one, so on a slow
/// PC the same tail of drives was skipped every day. The resumed walk keeps to the same budget and the same rules
/// (one drive's folders one after the other on a hard disk, below the window's priority).
internal static class TargetWalk
{
    /// A folder a cut walk had not looked at yet, with the levels still to list below it. Kept as "2|C:\Games".
    internal sealed record Pending(string Dir, int Left)
    {
        public override string ToString() => $"{Left}|{Dir}";

        public static Pending? Parse(string? kept)
        {
            if (kept == null) return null;
            int bar = kept.IndexOf('|');
            return bar > 0 && bar + 1 < kept.Length && int.TryParse(kept.AsSpan(0, bar), out int left) ? new Pending(kept[(bar + 1)..], left) : null;
        }
    }

    /// What a walk found and did. <paramref name="Listings"/>: folder listings (each is a disk read; on a hard disk a
    /// seek). It looks nothing up by name: below the last level it lists a folder once and picks the usual names.
    /// <paramref name="OutOfTime"/>: the budget cut it (there are <see cref="Pending"/> folders).
    internal sealed record Outcome(List<string> Folders, int Listings, TimeSpan Took, bool OutOfTime)
    {
        /// The folders not looked at when the budget ran out, in the order the walk would have gone on (empty: it
        /// reached the end).
        public List<Pending> Pending { get; init; } = [];
        /// It went on from an earlier walk's <see cref="Pending"/> instead of starting at the roots.
        public bool Resumed { get; init; }
        /// It reached the end: nothing is left to look at.
        public bool Complete => Pending.Count == 0;
        /// The folders it listed, with the levels listed below each (for a walk that follows in the same look).
        internal IReadOnlyDictionary<string, int> Done { get; init; } = new Dictionary<string, int>();
    }

    /// Folders never walked into (Windows' own, the recycle bin, package caches, and the huge trees no install is in).
    internal static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "$Recycle.Bin", "System Volume Information", "ProgramData", "Recovery", "PerfLogs", "$WinREAgent",
        "node_modules", ".git", "AppData", "WindowsApps", "WinSxS", "steamapps",
    };

    /// The exes looked for: the ports (Ship of Harkinian, 2 Ship 2 Harkinian), Zelda64Recomp, the 3DS emulators, the
    /// Switch emulators (portable copies) and the recomps (Ocarina Reborn, Hookshot, Longshot).
    internal static readonly string[] ShipExes = ["soh.exe"], TwoShipExes = ["2ship.exe"], RecompExes = ["Zelda64Recompiled.exe"],
                                      CtrExes = ["azahar.exe", "citra-qt.exe", "citra.exe", "lime3ds.exe", "lime3ds-gui.exe"];
    internal static readonly HashSet<string> Exes = new(
        [.. ShipExes, .. TwoShipExes, .. RecompExes, .. CtrExes, .. DeployTarget.KnownEmulators.SelectMany(e => e.Exes), .. RecompTargets.Known.Select(r => r.Exe)],
        StringComparer.OrdinalIgnoreCase);

    /// Folder names installs usually have: below the listed levels only these are looked for (and one level inside).
    internal static readonly string[] Usual =
    [
        .. new[]
        {
            "Emulators", "Games", "Ship of Harkinian", "SoH", "Shipwright", "2 Ship 2 Harkinian", "2Ship2Harkinian", "2ship",
            "Zelda64Recompiled", "Zelda64Recomp", "Azahar", "Citra", "Lime3DS",
        }
        .Concat(DeployTarget.KnownEmulators.Select(e => e.Name))
        .Concat(RecompTargets.Known.SelectMany(r => r.Folders))
        .Distinct(StringComparer.OrdinalIgnoreCase),
    ];
    static readonly HashSet<string> UsualSet = new(Usual, StringComparer.OrdinalIgnoreCase);

    /// The roots of the startup look: the user's own folders, %LOCALAPPDATA%\Programs, Program Files (both) and every
    /// fixed drive that is ready.
    internal static IEnumerable<string> DefaultRoots()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var f in new[] { "Desktop", "Downloads", "Documents", "Games" }) yield return Path.Combine(home, f);
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach (var d in DriveInfo.GetDrives())
        {
            bool ok;
            try { ok = d.DriveType == DriveType.Fixed && d.IsReady; } catch (IOException) { ok = false; }
            if (ok) yield return d.RootDirectory.FullName;
        }
    }

    /// Tests' fake slow drive: what one folder listing costs. When set, the walk's time is the sum of its listings'
    /// costs (nothing sleeps), so a walk is cut after the same listings on every PC.
    internal static Func<string, TimeSpan>? ListingCostForTests;

    /// Walks <paramref name="roots"/> from their start (see the class). Reads only. <paramref name="done"/>: folders
    /// a walk earlier in the same look listed already (<see cref="Outcome.Done"/>); they are not listed again.
    internal static Outcome Run(IEnumerable<string> roots, TimeSpan budget, int depth = 2, IReadOnlyDictionary<string, int>? done = null)
    {
        // one group per drive; inside a drive the deeper roots first (the drive root then skips what they listed)
        var list = roots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(Full).Where(r => r != null && Directory.Exists(r)).Cast<string>()
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var drives = list.GroupBy(r => Path.GetPathRoot(r) ?? r, StringComparer.OrdinalIgnoreCase)
                         .Select(g => g.OrderByDescending(r => r.Length).Select(r => new List<Pending> { new(Path.TrimEndingDirectorySeparator(r), depth) }).ToList())
                         .ToList();
        return Walk(drives, budget, resumed: false, done);
    }

    /// Goes on with the folders a cut walk left (<see cref="Outcome.Pending"/>), in their order: nothing that walk
    /// looked at is listed again. One drive's folders go one after the other, the drives side by side. The first
    /// folder of each drive is always finished, so a walk gets further however short the budget is. Reads only.
    internal static Outcome Resume(IEnumerable<Pending> from, TimeSpan budget)
    {
        var drives = from.Where(p => !string.IsNullOrWhiteSpace(p.Dir) && Full(p.Dir) != null)
                         .GroupBy(p => Path.GetPathRoot(Full(p.Dir)!) ?? p.Dir, StringComparer.OrdinalIgnoreCase)
                         .Select(g => new List<List<Pending>> { g.ToList() })
                         .ToList();
        return Walk(drives, budget, resumed: true, done: null);
    }

    /// The walk. <paramref name="drives"/>: per drive its lanes (a root of a new walk, or everything a cut walk left
    /// on that drive); a lane is a queue of folders, walked level by level.
    static Outcome Walk(List<List<List<Pending>>> drives, TimeSpan budget, bool resumed, IReadOnlyDictionary<string, int>? done)
    {
        var real = Stopwatch.StartNew();
        var cost = ListingCostForTests;
        long spent = 0;
        int listings = 0;
        void Listed(string dir)
        {
            Interlocked.Increment(ref listings);
            if (cost != null) Interlocked.Add(ref spent, cost(dir).Ticks);
        }
        var sync = new object();
        var found = new List<string>();
        var checkedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var expanded = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // folder → levels left it was listed with
        if (done != null) foreach (var (dir, levels) in done) expanded[dir] = levels;
        TimeSpan Elapsed() => cost != null ? TimeSpan.FromTicks(Interlocked.Read(ref spent)) : real.Elapsed;
        bool InTime() => Elapsed() < budget;

        // the exes in one folder (one listing)
        void Check(string dir)
        {
            lock (sync) if (!checkedDirs.Add(dir)) return;
            Listed(dir);
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.exe"))
                    if (Exes.Contains(Path.GetFileName(f))) { lock (sync) found.Add(dir); return; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }

        List<string> Subs(string dir)
        {
            Listed(dir);
            try { return new DirectoryInfo(dir).EnumerateDirectories().Where(s => !Skip.Contains(s.Name) && !s.Attributes.HasFlag(FileAttributes.ReparsePoint) && !s.Attributes.HasFlag(FileAttributes.System)).Select(s => s.FullName).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
        }

        // a folder of a usual name: it and one level inside it. False: the budget cut it
        bool CheckUsual(string dir, bool finish)
        {
            Check(dir);
            foreach (var sub in Subs(dir))
            {
                if (!finish && !InTime()) return false;
                Check(sub);
            }
            return true;
        }

        // a folder at the last level: the folder, and the usual names among its folders: one listing, not a look-up
        // per name (1.5.2 asked for each of its ~20 names, and the recomps' walk for 5 more, in every folder at this
        // level); a folder of a usual name itself (Longshot, holding v3.0.0): all of its folders. False: the budget
        // cut it part way (it is looked at again, whole, when the walk goes on)
        bool Leaf(string dir, bool finish)
        {
            Check(dir);
            bool usual = UsualSet.Contains(Path.GetFileName(dir));
            foreach (var sub in Subs(dir))
            {
                if (!finish && !InTime()) return false;
                if (usual) Check(sub);
                if (UsualSet.Contains(Path.GetFileName(sub)) && !CheckUsual(sub, finish)) return false;
            }
            return true;
        }

        // one lane; returns what it had not looked at when the budget ran out, in order. finishFirst: its first
        // folder is done whatever the time (a resumed walk: the folder the last walk was cut in)
        List<Pending> Lane(List<Pending> seeds, bool finishFirst)
        {
            var queue = new Queue<Pending>(seeds);
            bool finish = finishFirst;
            while (queue.Count > 0 && (finish || InTime()))
            {
                var (dir, levels) = queue.Peek();
                bool known;
                lock (sync)
                {
                    known = expanded.TryGetValue(dir, out int had) && had >= levels;   // listed already, as deep
                    if (!known) expanded[dir] = levels;
                }
                if (!known)
                {
                    if (levels <= 0)
                    {
                        if (!Leaf(dir, finish))
                        {
                            lock (sync) expanded.Remove(dir);   // cut inside it: it stays first in what is left
                            break;
                        }
                    }
                    else
                    {
                        Check(dir);
                        foreach (var sub in Subs(dir)) queue.Enqueue(new Pending(sub, levels - 1));
                    }
                }
                queue.Dequeue();
                finish = false;
            }
            return [.. queue];
        }

        drives = [.. drives.Select(lanes => lanes.Where(l => l.Count > 0).ToList()).Where(lanes => lanes.Count > 0)];
        var left = new List<Pending>[drives.Count];
        void Drive(int d)
        {
            var lanes = drives[d];
            var rest = new List<Pending>[lanes.Count];
            using (Throttle.Lowered())
            {
                int disk = Throttle.Disk(lanes[0][0].Dir);
                if (disk <= 1 || lanes.Count == 1)
                    for (int i = 0; i < lanes.Count; i++) rest[i] = Lane(lanes[i], resumed && i == 0);
                else
                    Parallel.For(0, lanes.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(disk, lanes.Count) },
                                 i => { using (Throttle.Lowered()) rest[i] = Lane(lanes[i], resumed && i == 0); });
            }
            left[d] = [.. rest.SelectMany(r => r)];
        }
        if (drives.Count == 1) Drive(0);
        else if (drives.Count > 1)
            Parallel.For(0, drives.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(drives.Count, Throttle.Cpu)) }, Drive);
        var pending = left.SelectMany(l => l).ToList();
        return new Outcome(found.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), listings, Elapsed(), pending.Count > 0) { Pending = pending, Resumed = resumed, Done = expanded };
    }

    static string? Full(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }
}
