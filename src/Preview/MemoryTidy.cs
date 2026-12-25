using System.Runtime;
using System.Runtime.InteropServices;

namespace OotModStudio.Preview;

/// Hands memory the app no longer uses back to Windows. Loading models, textures and maps leaves hundreds of MB of
/// garbage; on a PC with plenty of RAM .NET collects it late, so an idle app showed several GB (measured:
/// 2.5-4 GB after browsing, 0.9-1.2 GB after a full collection). Every few seconds this looks once: when the garbage
/// since the last tidy passes <see cref="Garbage"/> and nobody has used the app for <see cref="Quiet"/>, it runs
/// one full, compacting collection that also gives the freed memory back. Started with the app's window.
public static class MemoryTidy
{
    /// How much more than was held after the last tidy has to be held.
    public static long Garbage { get; } = GarbageFor(PreviewBudget.Ram);
    /// RAM/32, at least 128 MB, at most 512 MB: on a small PC half a gigabyte of garbage is what the game next to the app needs.
    public static long GarbageFor(long ram) => Math.Clamp(ram / 32, 128L << 20, 512L << 20);
    /// No input for this long first, so the short pause of the collection is never felt while working. Input into another
    /// program doesn't count: someone playing the game with the app behind it wants the memory most.
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(3);
    /// At most one tidy this often.
    public static readonly TimeSpan Between = TimeSpan.FromSeconds(15);

    static System.Threading.Timer? _timer;
    static long _inUse;
    static long _lastTidy = Environment.TickCount64 - (long)Between.TotalMilliseconds;
    static int _busy;

    static int _working;

    /// Until disposed no tidy runs: a save or a swap makes gigabytes of garbage on its way, and a full collection in the
    /// middle of it stops every thread for a second or more.
    public static IDisposable Working() { Interlocked.Increment(ref _working); return new Work(); }
    sealed class Work : IDisposable { int _done; public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) Interlocked.Decrement(ref _working); } }

    /// Tidies made since the app started (tests).
    public static int Count { get; private set; }

    /// Starts looking (once; later calls do nothing).
    public static void Start()
    {
        if (_timer != null) return;
        var t = new System.Threading.Timer(_ => Check(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2));
        if (Interlocked.CompareExchange(ref _timer, t, null) != null) t.Dispose();
    }

    /// Whether a tidy is due: enough garbage, nobody working, not too soon after the last.
    public static bool Due(long held, long heldAfterLast, TimeSpan quiet, TimeSpan sinceLast, long? garbage = null) =>
        held - heldAfterLast >= (garbage ?? Garbage) && quiet >= Quiet && sinceLast >= Between;

    /// Looks once, and tidies when it is due. Any thread.
    public static void Check(TimeSpan? quietForTests = null)
    {
        if (Volatile.Read(ref _working) > 0 || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            long now = Environment.TickCount64;
            var quiet = quietForTests ?? QuietFor(InFront(), SinceInput());
            if (quiet >= Quiet && Animation.ParsedArchives.DropUnused()) { Tidy(); return; }   // gigabytes, held and not garbage until now
            if (!Due(Held(), Volatile.Read(ref _inUse), quiet, TimeSpan.FromMilliseconds(now - _lastTidy))) return;
            Tidy();
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    /// One full collection, the large textures' heap compacted, and the freed memory given back.
    internal static void Tidy()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        Volatile.Write(ref _inUse, Held());
        _lastTidy = Environment.TickCount64;
        Count++;
    }

    /// The memory the app's objects hold from Windows now, garbage included.
    static long Held() => GC.GetGCMemoryInfo().TotalCommittedBytes;

    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public uint Size; public uint Time; }

    [DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LastInput info);

    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);

    /// Whether one of the app's windows is the one being used.
    static bool InFront() => GetWindowThreadProcessId(GetForegroundWindow(), out uint process) != 0 && process == (uint)Environment.ProcessId;

    /// How long nobody has used the app: since the last input while it is in front, for good while it isn't.
    internal static TimeSpan QuietFor(bool inFront, TimeSpan sinceInput) => inFront ? sinceInput : TimeSpan.MaxValue;

    /// How long since the last key or mouse input anywhere on the desktop (zero when Windows can't say).
    static TimeSpan SinceInput()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : TimeSpan.Zero;
    }
}
