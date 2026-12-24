using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Hashing;
using System.Numerics;
using System.Runtime.InteropServices;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Gameplay;

/// What is known of a model's skeleton before looking: its joints, their parents, how far each is from its parent, and
/// where each rests (needed for skinning matrices and to tell a rest-pose copy).
public sealed record PoseSkeleton(string File, IReadOnlyList<string> Bones, int[] Parent, float[] Length, Matrix4x4[]? Bind = null)
{
    public int Count => Parent.Length;

    /// The joints looked at. A character's game model has hundreds more that physics and the face move freely (Ph_*,
    /// eyes, lips): the body's own are the ones that keep their distances. A skeleton without enough of those names is
    /// looked at whole.
    public (int[] Joints, int[] Linked) Rigid
    {
        get
        {
            // by the names it was made from: a copy made with other names picks again
            if (_rigid.Of != Bones) _rigid = (Bones, Pick());
            return _rigid.Picked;
        }
    }
    (IReadOnlyList<string>? Of, (int[], int[]) Picked) _rigid;

    (int[], int[]) Pick()
    {
        var body = Enumerable.Range(0, Count).Where(i => ClipBinding.IsMainBody(Bones[i])).ToArray();
        var set = body.ToHashSet();
        var linked = body.Where(i => Parent[i] >= 0 && set.Contains(Parent[i])).ToArray();
        if (linked.Length >= 20 && linked.Count(i => Length[i] >= PoseFinder.Apart) >= 12) return (body, linked);
        var all = Enumerable.Range(0, Count).ToArray();
        linked = all.Where(i => Parent[i] >= 0).ToArray();
        return linked.Length >= PoseFinder.MinBones && linked.Count(i => Length[i] >= PoseFinder.Apart) >= PoseFinder.MinApart ? (all, linked) : ([], []);
    }

    public static PoseSkeleton From(string file, PreviewModel m) => new(file, m.Bones.Select(b => b.Name).ToArray(), m.Bones.Select(b => b.Parent).ToArray(),
        m.Bones.Select(b => b.Parent < 0 ? 0 : Vector3.Distance(b.BindWorld.Translation, m.Bones[b.Parent].BindWorld.Translation)).ToArray(),
        m.Bones.Select(b => b.BindWorld).ToArray());

    /// The skeletons of the model files that can be read; the others are left out.
    public static IReadOnlyList<PoseSkeleton> Load(Studio studio, IEnumerable<string> files)
    {
        var found = new List<PoseSkeleton>();
        foreach (var file in files)
            try
            {
                if (!studio.EnsureExternalStrings()) break;
                var raw = System.IO.File.ReadAllBytes(file);
                var plain = raw.Length > 4 && raw[0] == 0x28 && raw[1] == 0xB5 ? studio.Game.Decompress(raw, "Model/" + Path.GetFileName(file)) : raw;
                found.Add(From(file, PreviewModelLoader.Load(plain, Path.GetFileName(file))));
            }
            catch (Exception) { }   // a damaged or unknown file: the model loader throws many kinds
        return found;
    }
}

/// How a skeleton may lie in memory: matrices of 48 or 64 bytes, rows or columns first (48 bytes of rows with a gap
/// after each are <see cref="Rows4x4"/>: the last row is never read). The difference that shows is where the joint's
/// position is among the floats.
public enum MatrixLayout { Rows3x4, Rows4x4, Columns4x4, Columns4x3, Columns4x3Gap }

/// A skeleton found at an address. <see cref="Scale"/> is memory's units per model unit, <see cref="Fraction"/> the
/// share of body joints at the expected distance from their parent. <see cref="Skinning"/>: the matrices are inverse
/// bind x world, as the renderer takes them.
public sealed record PoseMatch(long Address, MatrixLayout Layout, PoseSkeleton Skeleton, float Scale, float Fraction, bool Moving)
{
    public bool Skinning { get; init; }
    public uint RegionType { get; init; }
    public long RegionSize { get; init; }
    public long Offset { get; init; }
    /// The joints are where the model rests.
    public bool AtRest { get; init; }
}

/// Where a skeleton was found, to look there first the next time (the address itself changes between runs).
public sealed record PosePlace(uint Type, long RegionSize, long Offset, MatrixLayout Layout, bool Skinning, string File, float Scale);

public sealed record ScanResult(IReadOnlyList<PoseMatch> Matches, long Bytes, double Seconds)
{
    /// Places that fit at least 60% of the body joints but not enough to be a match, best first.
    public IReadOnlyList<PoseMatch> Near { get; init; } = [];
    public long MirroredBytes { get; init; }
    /// The search gave way because the PC was running out of memory.
    public bool LowMemory { get; init; }
    public double MbPerSecond => Seconds > 0 ? Bytes / 1048576.0 / Seconds : 0;
}

/// How hard a search may push. Its threads always run in Windows' background mode (low processor, disk and memory
/// priority), so the game comes first.
public sealed record ScanOptions
{
    public int Workers { get; init; } = PoseFinder.Workers;
    /// After each piece.
    public TimeSpan Rest { get; init; }
    /// Never read memory that isn't in use now; else it is read when nothing was found in what is.
    public bool ResidentOnly { get; init; }
    /// Free memory of the PC, and the least that is left alone.
    public Func<long> Free { get; init; } = SystemMemory.Free;
    public long Floor { get; init; } = 2L << 30;
    public TimeSpan WaitForMemory { get; init; } = TimeSpan.FromSeconds(10);
    /// How long the best finds are watched to tell moving from still.
    public TimeSpan Watch { get; init; } = PoseFinder.Watch;

    /// Beside a game, unasked: one thread with a pause, only what is in use.
    public static ScanOptions Gentle => new() { Workers = 1, Rest = TimeSpan.FromMilliseconds(8), ResidentOnly = true };
}

/// Looks through memory for runs of matrices in bone order whose body joints are rotations and as far apart as the
/// model's. The overall size is free (games scale their characters), so what counts is that the distances agree on it.
public static class PoseFinder
{
    /// A skeleton without body names needs this many joints with a parent, and this many of them apart from it.
    public const int MinBones = 40, MinApart = 20;
    internal const float Apart = 0.01f;
    const float Share = 0.9f, NearShare = 0.6f;
    const int Chunk = 4 << 20, Page = 4096, MaxCandidates = 4000, NearKept = 10;
    static readonly MatrixLayout[] Layouts = Enum.GetValues<MatrixLayout>();
    /// How long the best finds are watched to tell moving from still.
    public static readonly TimeSpan Watch = TimeSpan.FromSeconds(2);

    /// Floats from one matrix to the next.
    public static int Step(MatrixLayout l) => l is MatrixLayout.Rows3x4 or MatrixLayout.Columns4x3 ? 12 : 16;
    static int Size(MatrixLayout l) => l switch { MatrixLayout.Rows4x4 or MatrixLayout.Columns4x4 => 15, _ => 12 };
    static bool Packed(MatrixLayout l) => l is MatrixLayout.Columns4x3 or MatrixLayout.Columns4x3Gap;
    static bool Rows(MatrixLayout l) => l is MatrixLayout.Rows3x4 or MatrixLayout.Rows4x4;

    /// A quarter of the cores, at least one.
    public static int Workers => Math.Max(1, Environment.ProcessorCount / 4);

    public static bool Usable(PoseSkeleton s) => s.Rigid.Linked.Length > 0;

    /// One part of a region to look through, with the other addresses the same memory has.
    sealed record Piece(long Start, int Own, int Read, List<long> Mirrors, long Offset, MemoryRegion Region);

    /// Stops soon after <paramref name="off"/> is cancelled and then returns nothing.
    public static ScanResult Scan(IMemory memory, IReadOnlyList<PoseSkeleton> skeletons, CancellationToken off, ScanOptions? options = null)
    {
        var o = options ?? new();
        var clock = Stopwatch.StartNew();
        var use = skeletons.Where(Usable).ToArray();
        if (use.Length == 0) return new([], 0, 0);
        int overlap = use.Max(s => s.Count) * 64;
        var regions = Unmirrored(memory, off, out long mirrored);
        var pieces = new List<Piece>();
        foreach (var (r, mirrors) in regions)
            for (long at = 0; at < r.Size; at += Chunk)
                pieces.Add(new(r.Start + at, (int)Math.Min(Chunk, r.Size - at), (int)Math.Min(Chunk + overlap, r.Size - at), mirrors.Select(m => m + at).ToList(), at, r));
        var found = new ConcurrentBag<PoseMatch>();
        var near = new List<PoseMatch>();
        var rest = new ConcurrentQueue<Piece>();
        long bytes = 0;
        int count = 0;
        bool low = false;
        Exception? failed = null;

        void Take(PoseMatch m)
        {
            if (m.Fraction >= Share) { if (Interlocked.Increment(ref count) <= MaxCandidates) found.Add(m); return; }
            lock (near)
            {
                if (near.Count == NearKept && near[^1].Fraction >= m.Fraction) return;
                near.RemoveAll(k => Overlap(k, m) && k.Fraction <= m.Fraction);
                if (near.Any(k => Overlap(k, m))) return;
                near.Insert(near.TakeWhile(k => k.Fraction >= m.Fraction).Count(), m);
                if (near.Count > NearKept) near.RemoveAt(NearKept);
            }
        }

        /// False when there isn't memory enough to go on.
        bool Room()
        {
            var waited = Stopwatch.StartNew();
            while (o.Free() < o.Floor)
            {
                if (waited.Elapsed >= o.WaitForMemory || off.WaitHandle.WaitOne(100)) return false;
            }
            return true;
        }

        void Pass(ConcurrentQueue<Piece> queue, bool residentPass)
        {
            var buffer = new byte[Chunk + overlap];
            var rows = new byte[buffer.Length / 4];
            var packed = new byte[buffer.Length / 4];
            var ratios = new float[use.Max(s => s.Count)];
            var pages = new bool[buffer.Length / Page + 1];
            var other = new bool[pages.Length];
            int unrested = 0;
            SystemMemory.Background(true);
            try
            {
                while (!off.IsCancellationRequested && !low && Volatile.Read(ref count) < MaxCandidates && queue.TryDequeue(out var p))
                {
                    if (!Room()) { low = !off.IsCancellationRequested; break; }
                    int got;
                    if (residentPass)
                    {
                        int n = (p.Read + Page - 1) / Page;
                        memory.Resident(p.Start, pages.AsSpan(0, n));
                        foreach (long mirror in p.Mirrors)
                        {
                            memory.Resident(mirror, other.AsSpan(0, n));
                            for (int i = 0; i < n; i++) pages[i] |= other[i];
                        }
                        if (pages.AsSpan(0, n).IndexOf(false) >= 0) rest.Enqueue(p);
                        if (pages.AsSpan(0, n).IndexOf(true) < 0) continue;
                        got = ReadInUse(memory, p.Start, buffer.AsSpan(0, p.Read), pages);
                        Interlocked.Add(ref bytes, Math.Min(p.Own, pages.AsSpan(0, (p.Own + Page - 1) / Page).Count(true) * (long)Page));
                    }
                    else
                    {
                        got = ReadPiece(memory, p.Start, buffer.AsSpan(0, p.Read));
                        Interlocked.Add(ref bytes, Math.Min(got, p.Own));
                    }
                    var floats = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, got & ~3));
                    if (Flag(floats, rows, packed, off))
                        foreach (var layout in Layouts)
                            foreach (var s in use)
                                Search(floats, Packed(layout) ? packed : rows, layout, s, p, ratios, off, Take);
                    // by what was read, not by piece: an emulator has thousands of small regions
                    if (o.Rest > TimeSpan.Zero && (unrested += got) >= Chunk) { unrested = 0; off.WaitHandle.WaitOne(o.Rest); }
                }
            }
            catch (Exception e) { failed = e; }
            finally { SystemMemory.Background(false); }
        }

        void Run(ConcurrentQueue<Piece> queue, bool residentPass)
        {
            var threads = Enumerable.Range(0, Math.Max(1, o.Workers)).Select(_ => new Thread(() => Pass(queue, residentPass)) { IsBackground = true, Name = "Pose finder" }).ToArray();
            foreach (var t in threads) t.Start();
            foreach (var t in threads) t.Join();
        }

        // what the game is using now first: nothing is paged back in for it, and a skeleton that moves is in use
        Run(new(pieces), true);
        if (!o.ResidentOnly && found.IsEmpty && !low && !off.IsCancellationRequested) Run(new(rest), false);
        if (failed != null) throw new InvalidOperationException("The search failed: " + failed.Message, failed);
        double seconds = clock.Elapsed.TotalSeconds;
        if (off.IsCancellationRequested) return new([], bytes, seconds);
        var ranked = Rank(memory, found, off, o.Watch);
        return new(ranked, bytes, seconds)
        {
            Near = near.Where(n => !ranked.Any(m => Overlap(m, n))).Select(n => n with { AtRest = Check(memory, n, NearShare) is { } f && AtRest(f, n) }).ToList(),
            MirroredBytes = mirrored, LowMemory = low,
        };
    }

    static bool Overlap(PoseMatch a, PoseMatch b) =>
        a.Address < b.Address + b.Skeleton.Count * Step(b.Layout) * 4L && b.Address < a.Address + a.Skeleton.Count * Step(a.Layout) * 4L;

    /// An emulator shows the game's memory at several addresses. A region counts as such a second view only when one of
    /// the same size and type reads the same at several pages that hold something.
    static List<(MemoryRegion Region, List<long> Mirrors)> Unmirrored(IMemory memory, CancellationToken off, out long mirrored)
    {
        const int Samples = 16, Needed = 4;
        var keep = new List<(MemoryRegion Region, List<long> Mirrors)>();
        // by one of its pages, so that a region is set against the few that could be it, not against every other
        var known = new Dictionary<(long Size, uint Type, long At, ulong Hash), List<(int Keep, List<(long At, ulong Hash)> Pages)>>();
        var firsts = new Dictionary<(long, uint), HashSet<long>>();
        var page = new byte[Page];
        var one = new bool[1];
        mirrored = 0;
        var all = memory.Regions().ToList();
        // only a size and type that comes more than once can have a second view: the rest isn't sampled
        var twice = all.GroupBy(r => (r.Size, r.Type)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        foreach (var r in all)
        {
            if (off.IsCancellationRequested) break;
            var key = (r.Size, r.Type);
            if (r.Size < Samples * Page || !twice.Contains(key)) { keep.Add((r, [])); continue; }
            (int Keep, List<(long At, ulong Hash)>? Pages) same = default;
            if (firsts.TryGetValue(key, out var offsets))
                foreach (long at in offsets)
                {
                    if (memory.Read(r.Start + at, page) != Page || !known.TryGetValue((r.Size, r.Type, at, XxHash64.HashToUInt64(page)), out var could)) continue;
                    same = could.FirstOrDefault(k => k.Pages.All(s => memory.Read(r.Start + s.At, page) == Page && XxHash64.HashToUInt64(page) == s.Hash));
                    if (same.Pages != null) break;
                }
            if (same.Pages != null) { keep[same.Keep].Mirrors.Add(r.Start); mirrored += r.Size; continue; }
            var sample = new List<(long, ulong)>();
            for (int i = 0; i < Samples; i++)
            {
                long at = r.Size / Samples * i / Page * Page;
                memory.Resident(r.Start + at, one);
                if (one[0] && memory.Read(r.Start + at, page) == Page && page.AsSpan().IndexOfAnyExcept((byte)0) >= 0) sample.Add((at, XxHash64.HashToUInt64(page)));
            }
            if (sample.Count >= Needed && sample.Select(s => s.Item2).Distinct().Count() >= Needed)
            {
                // the first page of an allocation often holds its own bookkeeping: the last sample tells more apart
                var (at, hash) = sample[^1];
                if (!known.TryGetValue((r.Size, r.Type, at, hash), out var list)) known[(r.Size, r.Type, at, hash)] = list = [];
                list.Add((keep.Count, sample));
                if (!firsts.TryGetValue(key, out var seen)) firsts[key] = seen = [];
                seen.Add(at);
            }
            keep.Add((r, []));
        }
        return keep;
    }

    /// The pages in use; the others are left zero.
    static int ReadInUse(IMemory memory, long at, Span<byte> into, bool[] pages)
    {
        into.Clear();
        int end = 0;
        for (int i = 0; i * Page < into.Length;)
        {
            if (!pages[i]) { i++; continue; }
            int j = i;
            while (j * Page < into.Length && pages[j]) j++;
            int from = i * Page, length = Math.Min(j * Page, into.Length) - from;
            end = from + ReadPiece(memory, at + from, into.Slice(from, length));
            i = j;
        }
        return end;
    }

    /// Memory can go away between being listed and being read: what can't be read in one go is read page run by page run.
    static int ReadPiece(IMemory memory, long at, Span<byte> into)
    {
        int got = memory.Read(at, into);
        if (got == into.Length) return got;
        int done = 0;
        while (done < into.Length)
        {
            int want = Math.Min(65536, into.Length - done);
            if (memory.Read(at + done, into.Slice(done, want)) != want) break;
            done += want;
        }
        return done;
    }

    /// Marks each place a rotation starts: rows four floats apart, or three. False when there is none.
    static bool Flag(ReadOnlySpan<float> f, byte[] rows, byte[] packed, CancellationToken off)
    {
        // only as far as this piece: most are far smaller than the buffers
        Array.Clear(rows, 0, f.Length);
        Array.Clear(packed, 0, f.Length);
        bool any = false;
        var bytes = MemoryMarshal.AsBytes(f);
        for (int block = 0; block < f.Length; block += 1024)
        {
            if (off.IsCancellationRequested) return false;
            // untouched pages: most of a game's memory
            if (bytes.Slice(block * 4, Math.Min(Page, bytes.Length - block * 4)).IndexOfAnyExcept((byte)0) < 0) continue;
            int end = Math.Min(block + 1024, f.Length - 8);
            for (int q = block; q < end; q++)
            {
                float a = f[q], b = f[q + 1], c = f[q + 2], n = a * a + b * b + c * c;
                if (!(n > 1e-6f && n < 1e7f)) continue;
                if (q + 10 < f.Length && Rotation(f, q, 4, n)) { rows[q] = 1; any = true; }
                if (Rotation(f, q, 3, n)) { packed[q] = 1; any = true; }
            }
        }
        return any;
    }

    /// Three rows of one length (n is the first's, squared), at right angles to each other.
    static bool Rotation(ReadOnlySpan<float> f, int q, int row, float n)
    {
        float d = f[q + row], e = f[q + row + 1], g = f[q + row + 2], m = d * d + e * e + g * g;
        if (!(MathF.Abs(m - n) <= 0.04f * n)) return false;
        float h = f[q + 2 * row], i = f[q + 2 * row + 1], j = f[q + 2 * row + 2], k = h * h + i * i + j * j;
        if (!(MathF.Abs(k - n) <= 0.04f * n)) return false;
        float a = f[q], b = f[q + 1], c = f[q + 2], most = 0.03f * n;
        return MathF.Abs(a * d + b * e + c * g) <= most && MathF.Abs(a * h + b * i + c * j) <= most && MathF.Abs(d * h + e * i + g * j) <= most;
    }

    static void Search(ReadOnlySpan<float> f, byte[] flags, MatrixLayout layout, PoseSkeleton s, Piece p, float[] ratios, CancellationToken off, Action<PoseMatch> match)
    {
        var joints = s.Rigid.Joints;
        int step = Step(layout), size = Size(layout), own = p.Own / 4, spare = (int)(joints.Length * (1 - NearShare));
        int end = Math.Min(f.Length, own + joints[spare] * step);
        for (int q = 0; q < end; q++)
        {
            if (flags[q] == 0) continue;
            if (off.IsCancellationRequested) return;
            // q may be the first body joint, or a later one with those before it not rotations
            for (int k = 0; k <= spare; k++)
            {
                int b = q - joints[k] * step;
                if (b < 0) continue;
                bool first = true;
                for (int j = 0; j < k && first; j++) first = flags[b + joints[j] * step] == 0;
                if (!first || b >= own || b + (s.Count - 1) * step + size > f.Length) continue;
                int bad = 0;
                for (int i = 0; i < joints.Length && bad <= spare; i++) if (flags[b + joints[i] * step] == 0) bad++;
                if (bad > spare) continue;
                bool skin = false;
                if (!Fits(f.Slice(b), flags.AsSpan(b), layout, s, false, ratios, out float scale, out float fraction) || fraction < Share)
                    if (s.Bind != null && Fits(f.Slice(b), flags.AsSpan(b), layout, s, true, ratios, out float other, out float better) && better > fraction)
                        (skin, scale, fraction) = (true, other, better);
                if (fraction >= NearShare)
                    match(new(p.Start + b * 4L, layout, s, scale, fraction, false)
                    { Skinning = skin, RegionType = p.Region.Type, RegionSize = p.Region.Size, Offset = p.Offset + b * 4L });
            }
        }
    }

    static Vector3 Position(ReadOnlySpan<float> f, int m, MatrixLayout l) => l switch
    {
        MatrixLayout.Columns4x4 => new(f[m + 12], f[m + 13], f[m + 14]),
        MatrixLayout.Columns4x3 or MatrixLayout.Columns4x3Gap => new(f[m + 9], f[m + 10], f[m + 11]),
        _ => new(f[m + 3], f[m + 7], f[m + 11]),
    };

    /// The 3x3 at <paramref name="q"/> applied to a point.
    static Vector3 Turned(ReadOnlySpan<float> f, int q, MatrixLayout l, Vector3 p)
    {
        int row = Packed(l) ? 3 : 4;
        Vector3 x = new(f[q], f[q + 1], f[q + 2]), y = new(f[q + row], f[q + row + 1], f[q + row + 2]), z = new(f[q + 2 * row], f[q + 2 * row + 1], f[q + 2 * row + 2]);
        return Rows(l) ? new(Vector3.Dot(x, p), Vector3.Dot(y, p), Vector3.Dot(z, p)) : x * p.X + y * p.Y + z * p.Z;
    }

    /// Where joint i is, from a world matrix, or from a skinning matrix applied to where it rests.
    static Vector3 Joint(ReadOnlySpan<float> f, int i, MatrixLayout l, PoseSkeleton s, bool skin)
    {
        int q = i * Step(l);
        return skin ? Turned(f, q, l, s.Bind![i].Translation) + Position(f, q, l) : Position(f, q, l);
    }

    /// Whether the body joints are as far apart as the model's, at one scale. False when not even the near share is.
    static bool Fits(ReadOnlySpan<float> f, ReadOnlySpan<byte> flags, MatrixLayout l, PoseSkeleton s, bool skin, float[] ratios, out float scale, out float fraction)
    {
        var linked = s.Rigid.Linked;
        int step = Step(l), apart = 0, known = 0, still = 0, differ = 0;
        scale = fraction = 0;
        foreach (int i in linked)
        {
            if (s.Length[i] < Apart) continue;
            apart++;
            int p = s.Parent[i];
            if (flags[i * step] == 0 || flags[p * step] == 0) continue;
            float r = Vector3.Distance(Joint(f, i, l, s, skin), Joint(f, p, l, s, skin)) / s.Length[i];
            if (!float.IsFinite(r)) continue;
            if (r <= 1e-4f) still++;
            ratios[known++] = r;
        }
        // rows of identical matrices (cleared skeletons) are common: out before sorting
        if (known < apart * NearShare || still > apart * (1 - NearShare)) return false;
        // skinning matrices that are all one and the same put every joint where it rests, whatever they are of
        if (skin)
        {
            foreach (int i in linked)
                if (!f.Slice(i * step, Size(l)).SequenceEqual(f.Slice(s.Parent[i] * step, Size(l)))) differ++;
            if (differ < linked.Length * 0.3f) return false;
        }
        Array.Sort(ratios, 0, known);
        scale = ratios[known / 2];
        if (!(scale > 1e-3f && scale < 1e4f)) return false;
        int good = 0, goodApart = 0;
        foreach (int i in linked)
        {
            int p = s.Parent[i];
            if (flags[i * step] == 0 || flags[p * step] == 0) continue;
            float want = s.Length[i] * scale, got = Vector3.Distance(Joint(f, i, l, s, skin), Joint(f, p, l, s, skin));
            if (!(MathF.Abs(got - want) <= 0.05f * want + 0.005f * scale)) continue;
            good++;
            if (s.Length[i] >= Apart) goodApart++;
        }
        fraction = good / (float)linked.Length;
        if (fraction >= Share && goodApart < apart * Share) fraction = Share - 0.01f;
        return fraction >= NearShare;
    }

    /// Reads a match again: its floats when it is still that skeleton, else null.
    public static float[]? Check(IMemory memory, PoseMatch m) => Check(memory, m, Share);

    static float[]? Check(IMemory memory, PoseMatch m, float share)
    {
        var s = m.Skeleton;
        int step = Step(m.Layout), length = (s.Count - 1) * step + Size(m.Layout);
        var floats = new float[length];
        if (memory.Read(m.Address, MemoryMarshal.AsBytes(floats.AsSpan())) != length * 4) return null;
        var flags = new byte[length];
        int row = Packed(m.Layout) ? 3 : 4, bad = 0;
        for (int i = 0; i < s.Count; i++)
        {
            int q = i * step;
            float norm = floats[q] * floats[q] + floats[q + 1] * floats[q + 1] + floats[q + 2] * floats[q + 2];
            if (norm > 1e-6f && norm < 1e7f && Rotation(floats, q, row, norm)) flags[q] = 1;
        }
        foreach (int i in s.Rigid.Joints) if (flags[i * step] == 0) bad++;
        return bad <= (int)(s.Rigid.Joints.Length * (1 - share)) && Fits(floats, flags, m.Layout, s, m.Skinning, new float[s.Count], out _, out float fraction) && fraction >= share ? floats : null;
    }

    /// The joints of checked floats as world matrices (row vectors, position in the fourth row), in model units. A joint
    /// that isn't a rotation is left all zero.
    public static Matrix4x4[] Matrices(float[] f, PoseMatch m)
    {
        int step = Step(m.Layout);
        var all = new Matrix4x4[m.Skeleton.Count];
        for (int i = 0; i < all.Length; i++)
        {
            int q = i * step, row = Packed(m.Layout) ? 3 : 4;
            Vector3 x = new(f[q], f[q + 1], f[q + 2]), y = new(f[q + row], f[q + row + 1], f[q + row + 2]), z = new(f[q + 2 * row], f[q + 2 * row + 1], f[q + 2 * row + 2]);
            float norm = x.LengthSquared();
            if (!(norm > 1e-6f && norm < 1e7f && Rotation(f, q, row, norm))) continue;
            (x, y, z) = (Vector3.Normalize(x), Vector3.Normalize(y), Vector3.Normalize(z));
            // positions in the fourth column: the rotation is written for column vectors, so turn it over
            if (Rows(m.Layout)) (x, y, z) = (new(x.X, y.X, z.X), new(x.Y, y.Y, z.Y), new(x.Z, y.Z, z.Z));
            var t = Joint(f, i, m.Layout, m.Skeleton, m.Skinning) / m.Scale;
            var world = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
            if (m.Skinning) { var bind = m.Skeleton.Bind![i]; bind.Translation = default; world = bind * world; }
            world.Translation = t;
            all[i] = world;
        }
        return all;
    }

    /// The body joints sit, seen from the root, where the model rests.
    static bool AtRest(float[] floats, PoseMatch m)
    {
        if (m.Skeleton.Bind is not { } bind) return false;
        var now = Matrices(floats, m);
        int root = m.Skeleton.Rigid.Joints[0];
        if (now[root].M44 != 1 || !Matrix4x4.Invert(now[root], out var away) || !Matrix4x4.Invert(bind[root], out var home)) return false;
        return m.Skeleton.Rigid.Joints.All(i => now[i].M44 != 1 || Vector3.Distance(Vector3.Transform(now[i].Translation, away), Vector3.Transform(bind[i].Translation, home)) <= 0.005f);
    }

    /// Looks only where a skeleton was found before: the one there (a moving one first), or null when none is.
    public static PoseMatch? At(IMemory memory, IReadOnlyList<PoseSkeleton> skeletons, PosePlace place, CancellationToken off, ScanOptions? options = null)
    {
        var skeleton = skeletons.FirstOrDefault(s => s.File == place.File && Usable(s));
        if (skeleton == null) return null;
        var there = memory.Regions().Where(r => r.Type == place.Type && r.Size == place.RegionSize).Select(r =>
            new PoseMatch(r.Start + place.Offset, place.Layout, skeleton, place.Scale, 1, false)
            { Skinning = place.Skinning, RegionType = r.Type, RegionSize = r.Size, Offset = place.Offset }).Take(64).ToList();
        return there.Count == 0 ? null : Rank(memory, there, off, (options ?? new()).Watch).FirstOrDefault();
    }

    /// Best first: a skeleton that moves, then the closest fit. Overlapping finds are one.
    static List<PoseMatch> Rank(IMemory memory, IEnumerable<PoseMatch> found, CancellationToken off, TimeSpan watch)
    {
        var kept = new List<PoseMatch>();
        foreach (var m in found.OrderByDescending(m => m.Fraction).ThenBy(m => m.Skinning).ThenBy(m => m.Address))
        {
            if (!kept.Any(k => Overlap(k, m))) kept.Add(m);
            if (kept.Count == 256) break;
        }
        var first = kept.Select(m => Check(memory, m)).ToArray();
        var moving = new bool[kept.Count];
        var watched = Stopwatch.StartNew();
        // until the best have all moved, or the time is up: a game may change a pose only now and then
        // all of them: a game has many still copies, and the moving one may come after dozens
        while (watched.Elapsed < watch && first.Where((f, i) => f != null && !moving[i]).Any() && !off.WaitHandle.WaitOne((int)Math.Min(100, watch.TotalMilliseconds)))
            for (int i = 0; i < kept.Count && watched.Elapsed < watch + watch; i++)
                if (!moving[i] && first[i] is { } was && Check(memory, kept[i]) is { } now) moving[i] = !was.AsSpan().SequenceEqual(now);
        return kept.Select((m, i) => first[i] is { } f ? m with { Moving = moving[i], AtRest = AtRest(f, m) } : null).OfType<PoseMatch>()
            .OrderByDescending(m => m.Moving).ThenByDescending(m => m.Fraction).ThenBy(m => MathF.Abs(MathF.Log(m.Scale))).ToList();
    }
}
