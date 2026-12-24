using System.Diagnostics;
using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Gameplay;

/// One moment of the followed skeleton: its joints in model units (see <see cref="PoseFinder.Matrices"/>).
public sealed record LiveSample(PoseMatch Match, Matrix4x4[] Joints);

/// Finds the skeleton once, then re-reads only that place about 30 times a second, checking it each time. When it stops
/// matching or stops moving (a new area leaves the old copy behind) it searches again.
public static class LivePose
{
    /// The place the skeleton was last found, kept while the same game runs.
    public sealed class Spot { public PosePlace? Place { get; set; } }

    public static readonly TimeSpan Every = TimeSpan.FromMilliseconds(33);
    /// This many failed checks in a row and it is lost (one can be a picture half written).
    const int Misses = 10;
    /// In the app: this many searches in a row without a moving skeleton and it stops looking.
    public const int GiveUpAfter = 5;

    /// While the skeleton stands still (a pause, a menu): how often it is looked at, and when everything is searched all
    /// the same, in case the game has left an old copy behind and gone on elsewhere.
    public static readonly TimeSpan StillEvery = TimeSpan.FromMilliseconds(500), SearchAfter = TimeSpan.FromSeconds(30), SearchEvery = TimeSpan.FromSeconds(60);

    /// The time and the waiting (tests give their own, so that minutes pass at once).
    public class Clock
    {
        readonly Stopwatch _watch = Stopwatch.StartNew();
        public virtual TimeSpan Now => _watch.Elapsed;
        public virtual void Wait(TimeSpan time, CancellationToken off) => off.WaitHandle.WaitOne(time);
    }

    /// Runs until <paramref name="off"/>; the memory is closed when it returns. <paramref name="sample"/> gets null
    /// whenever the movement isn't being followed. It returns by itself after <paramref name="giveUp"/> fruitless searches
    /// in a row with no place known.
    public static void Run(Func<IMemory?> open, IReadOnlyList<PoseSkeleton> skeletons, CancellationToken off, Action<LiveSample?> sample,
        Action<ScanResult>? scanned = null, TimeSpan? still = null, TimeSpan? retry = null, int giveUp = int.MaxValue, ScanOptions? options = null, Spot? spot = null, Clock? clock = null)
    {
        var (stillFor, wait, time) = (still ?? TimeSpan.FromSeconds(3), retry ?? TimeSpan.FromSeconds(5), clock ?? new Clock());
        using var memory = open();
        if (memory == null || !skeletons.Any(PoseFinder.Usable)) { sample(null); return; }
        spot ??= new();
        var rest = wait;
        int fruitless = 0;

        PoseMatch? Search()
        {
            var scan = PoseFinder.Scan(memory, skeletons, off, options);
            if (off.IsCancellationRequested) return null;
            scanned?.Invoke(scan);
            return scan.Matches.FirstOrDefault(m => m.Moving);
        }

        while (!off.IsCancellationRequested)
        {
            // where it was last time, moving or not, before going through everything
            var match = spot.Place is { } place ? PoseFinder.At(memory, skeletons, place, off, options) : null;
            if (match == null)
            {
                spot.Place = null;
                if (!off.IsCancellationRequested) match = Search();
            }
            if (off.IsCancellationRequested) return;
            if (match != null)
            {
                (rest, fruitless) = (wait, 0);
                Follow(memory, match, spot, off, sample, stillFor, time, Search);
                if (off.IsCancellationRequested) return;
                spot.Place = null;   // gone from there
                sample(null);
                time.Wait(TimeSpan.FromSeconds(1), off);
            }
            else
            {
                sample(null);
                // a quarter of the cores for nothing, again and again, would slow the game
                if (++fruitless >= giveUp) return;
                time.Wait(rest, off);
                // nothing to find: don't keep a quarter of the PC busy
                rest = TimeSpan.FromTicks(Math.Min(rest.Ticks * 2, wait.Ticks * 6));
            }
        }
    }

    /// Returns when the place no longer holds the skeleton. A still one is waited for, not given up.
    static void Follow(IMemory memory, PoseMatch match, Spot spot, CancellationToken off, Action<LiveSample?> sample, TimeSpan stillFor,
        Clock time, Func<PoseMatch?> search)
    {
        float[]? last = null;
        TimeSpan moved = default, lookAll = default;
        int missed = 0;
        void Start(PoseMatch m)
        {
            match = m;
            spot.Place = new(m.RegionType, m.RegionSize, m.Offset, m.Layout, m.Skinning, m.Skeleton.File, m.Scale);
            // one found still (the known place, during a pause) counts as following only once it moves
            last = m.Moving ? null : PoseFinder.Check(memory, m);
            moved = m.Moving ? time.Now : time.Now - stillFor;
            lookAll = time.Now + SearchAfter;
        }
        Start(match);
        while (!off.IsCancellationRequested)
        {
            if (PoseFinder.Check(memory, match) is not { } now)
            {
                if (++missed >= Misses) return;
                time.Wait(Every, off);
                continue;
            }
            missed = 0;
            if (last == null || !last.AsSpan().SequenceEqual(now)) (moved, lookAll) = (time.Now, time.Now + SearchAfter);
            last = now;
            if (time.Now - moved < stillFor)
            {
                sample(new(match, LeaveOutMisread(PoseFinder.Matrices(now, match), match.Skeleton)));
                time.Wait(Every, off);
                continue;
            }
            sample(null);
            if (time.Now >= lookAll)
            {
                if (search() is { } other) { Start(other); continue; }
                lookAll = time.Now + SearchEvery;
            }
            time.Wait(StillEvery, off);
        }
    }

    /// A hanging joint this far (metres) from the joint before it, <paramref name="length"/> apart in the file, isn't
    /// believed: nothing can be said from it, neither that it is wrong nor that it is right. Link's own hair stays under
    /// twice its length 95% of the time, so three times is well clear of the usual, and the 2 cm keep short links
    /// from being dropped for a trifle. The one recording with such joints for longer has them in a skirt that draws
    /// nothing in that model, up to eight times their length: whether the game itself puts them there isn't known.
    public static bool Misread(float apart, float length) => apart > 3 * length + 0.02f;

    /// Takes the hanging joints that can't be where they were read (<see cref="Misread"/>) out of this one pose: they
    /// become like a joint that is no rotation, which every user of a pose already leaves alone. Only links within a
    /// strand are looked at; sleeve and knee helpers slide on their limb by design.
    public static Matrix4x4[] LeaveOutMisread(Matrix4x4[] joints, PoseSkeleton s)
    {
        var all = (Matrix4x4[])joints.Clone();
        for (int i = 0; i < Math.Min(all.Length, s.Count); i++)
            if (s.Parent[i] is var p and >= 0 && joints[i].M44 == 1 && joints[p].M44 == 1 && MotionCheck.Hanging(s.Bones[i]) is { } what && MotionCheck.Hanging(s.Bones[p]) == what
                && Misread(Vector3.Distance(joints[i].Translation, joints[p].Translation), s.Length[i])) all[i] = default;
        return all;
    }

    /// The joints with the character's own place and heading taken out: it stands where the model stands.
    public static Matrix4x4[] AtHome(PreviewModel m, Matrix4x4[] joints)
    {
        var all = new Matrix4x4[m.Bones.Count];
        var away = Matrix4x4.Identity;
        if (joints.Length > 0 && Matrix4x4.Invert(joints[0], out var inv)) away = inv * m.Bones[0].BindWorld;
        for (int i = 0; i < all.Length; i++)
        {
            var b = m.Bones[i];
            all[i] = i < joints.Length && joints[i].M44 == 1 ? joints[i] * away
                : PreviewModel.Local(b.Scale, b.Rotation, b.Translation) * (b.Parent >= 0 ? all[b.Parent] : Matrix4x4.Identity);
        }
        return all;
    }

    /// The pose that puts the preview's joints where the game's are.
    public static Pose ToPose(PreviewModel m, Matrix4x4[] joints)
    {
        var world = AtHome(m, joints);
        var pose = Pose.Bind(m);
        for (int i = 0; i < world.Length; i++)
        {
            int p = m.Bones[i].Parent;
            var local = world[i];
            if (p >= 0) { if (!Matrix4x4.Invert(world[p], out var inv)) continue; local *= inv; }
            if (i < joints.Length && joints[i].M44 == 1 && Matrix4x4.Decompose(local, out _, out var turn, out var move))
                (pose.Rotation[i], pose.Translation[i]) = (turn, move);
        }
        return pose;
    }
}

/// Records what is followed, for trying it on the real game: poses and search figures, never memory contents.
public static class LivePoseRecording
{
    /// <paramref name="Still"/>: a skeleton was found but its joints never moved, so there is nothing to look at.
    public sealed record Done(int Poses, int Searches, int Matches, bool Still = false);

    /// Farther than this between two poses (metres, about a twentieth of a second apart) is no movement of the character:
    /// the game moved its origin, or loaded another area. Link's fastest is about 10 m a second.
    public const float Jump = 2;

    /// Records for <paramref name="length"/> from the first movement (searching and waiting up to two minutes more for
    /// it: a skeleton found on a loading screen stands still for a while), and writes the file whether or not one was found. <paramref name="about"/> goes into the file as it is.
    public static Done Record(Func<IMemory?> open, IReadOnlyList<PoseSkeleton> skeletons, TimeSpan length, string outFile, Func<bool> stillOn,
        Action<string> say, CancellationToken cancel = default, object? about = null, TimeSpan? searching = null, int printed = 20, ScanOptions? options = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stop.CancelAfter(length + (searching ?? TimeSpan.FromMinutes(2)));
        using var watch = new System.Threading.Timer(_ => { if (!stillOn()) stop.Cancel(); }, null, 500, 500);
        var clock = Stopwatch.StartNew();
        var scans = new List<object>();
        var poses = new List<object>();
        double? first = null;
        int matches = 0, piece = 0;
        LiveSample? before = null;
        bool told = false;
        if (!stop.IsCancellationRequested && skeletons.Count > 0) LivePose.Run(open, skeletons, stop.Token, s =>
        {
            if (s == null) { if (first != null && before != null) piece++; before = null; return; }
            double t = clock.Elapsed.TotalSeconds;
            if (first == null)
            {
                if (!told) { told = true; say("Found. Waiting for it to move."); }
                bool moves = before != null && !before.Joints.AsSpan().SequenceEqual(s.Joints);
                if (!moves) { before = s; return; }
                first = t;
                stop.CancelAfter(length);
                say("It moves. Recording.");
            }
            else if (before != null && Jumped(before.Joints, s.Joints)) piece++;
            before = s;
            // "piece": poses of one piece follow each other; between two the place jumped or the skeleton was away
            poses.Add(new { t = Math.Round(t, 3), piece, model = Path.GetFileName(s.Match.Skeleton.File), joints = s.Joints.Select(Joint).ToArray() });
        }, scan =>
        {
            scans.Add(new
            {
                seconds = scan.Seconds, megabytes = scan.Bytes / 1048576.0, megabytesPerSecond = scan.MbPerSecond,
                matches = scan.Matches.Select(Found).ToArray(), nearMisses = scan.Near.Select(Found).ToArray(),
                mirroredMegabytes = scan.MirroredBytes / 1048576.0, stoppedForMemory = scan.LowMemory,
            });
            matches = scan.Matches.Count;
            say($"Search {scans.Count} took {scan.Seconds:0.0} s for {scan.Bytes / 1048576.0:0} MB ({scan.MbPerSecond:0} MB/s): {matches} skeleton(s), {scan.Matches.Count(m => m.Moving)} moving.");
            if (scan.MirroredBytes > 0) say($"  {scan.MirroredBytes / 1048576.0:0} MB skipped as second views of the same memory.");
            foreach (var m in scan.Matches.Take(printed))
                say($"  {Line(m, !scan.Matches.Any(x => x.Moving))}");
            if (matches > printed) say($"  and {matches - printed} more (all in the file)");
            if (scan.Near.Count > 0 && !scan.Matches.Any(x => x.Moving))
            {
                say("  Near misses (some body joints fit):");
                foreach (var m in scan.Near) say($"  {Line(m, true)}");
            }
            if (scan.LowMemory) say("  The search stopped early: the PC was nearly out of memory. Close other programs and run it again.");
        }, options: options);
        var bones = skeletons.DistinctBy(s => Path.GetFileName(s.File)).ToDictionary(s => Path.GetFileName(s.File), s => s.Bones);
        System.IO.File.WriteAllText(outFile, System.Text.Json.JsonSerializer.Serialize(new { about, bones, scans, poses }));
        return new(poses.Count, scans.Count, matches, told && poses.Count == 0);
    }

    /// Whether the character's place jumped from one pose to the next (see <see cref="Jump"/>).
    public static bool Jumped(Matrix4x4[] a, Matrix4x4[] b)
    {
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            if (a[i].M44 == 1 && b[i].M44 == 1) return Vector3.Distance(a[i].Translation, b[i].Translation) > Jump;
        return false;
    }

    static object Found(PoseMatch m) => new
    {
        model = Path.GetFileName(m.Skeleton.File), layout = m.Layout.ToString(), skinning = m.Skinning, m.Scale, m.Fraction, m.Moving, m.AtRest,
        address = "0x" + m.Address.ToString("X"), regionType = Kind(m.RegionType), m.RegionSize, offset = m.Offset,
    };

    /// One find in words; <paramref name="where"/> adds what helps the next try when nothing moved.
    static string Line(PoseMatch m, bool where) =>
        $"{Path.GetFileName(m.Skeleton.File)}: {m.Fraction * 100:0}% of the body fits, scale {m.Scale:0.###}, layout {m.Layout}{(m.Skinning ? " (skinning)" : "")}, {(m.Moving ? "moving" : "still")}"
        + (where ? $", at 0x{m.Address:X} in {Kind(m.RegionType)} memory of {m.RegionSize / 1048576.0:0.#} MB, {(m.AtRest ? "in" : "not in")} the rest pose" : "");

    static string Kind(uint type) => type switch { 0x20000 => "private", 0x40000 => "mapped", 0x1000000 => "program", _ => "other" };

    /// Position (model units) and rotation; null for a joint that isn't a rotation.
    static float[]? Joint(Matrix4x4 m)
    {
        if (m.M44 != 1) return null;
        var r = Quaternion.CreateFromRotationMatrix(m);
        return new[] { m.M41, m.M42, m.M43, r.X, r.Y, r.Z, r.W }.Select(v => MathF.Round(v, 4)).ToArray();
    }
}
