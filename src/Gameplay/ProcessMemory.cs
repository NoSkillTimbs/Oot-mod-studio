using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OotModStudio.Gameplay;

/// One part of a process's memory. <see cref="Type"/> is Windows' (private, mapped, image).
public readonly record struct MemoryRegion(long Start, long Size, uint Type = 0);

/// Memory the pose finder can look through.
public interface IMemory : IDisposable
{
    /// The parts that can be read, lowest address first.
    IEnumerable<MemoryRegion> Regions();
    /// Which 4 KB pages from that address are in use now, so that reading them brings nothing back from disk.
    void Resident(long address, Span<bool> pages) => pages.Fill(true);
    /// Bytes read from that address into the start of <paramref name="into"/>; less than all of it when part can't be read.
    int Read(long address, Span<byte> into);
}

/// The game's memory, read only: the handle is opened with no right but to look, and there is nothing here that writes.
public sealed class ProcessMemory : IMemory
{
    const int VmRead = 0x10, QueryInformation = 0x400, QueryLimited = 0x1000;
    const uint Committed = 0x1000, NoAccess = 0x01, Guard = 0x100;
    readonly SafeProcessHandle _process;

    /// Handles open now (tests: turning inspection mode off closes them).
    internal static int OpenHandles;

    ProcessMemory(SafeProcessHandle process) { _process = process; Interlocked.Increment(ref OpenHandles); }

    /// The process <see cref="GameWatcher"/> found, and no other. Null when Windows doesn't let us look (nothing is
    /// done to get more rights).
    public static ProcessMemory? Open(GameState game) => Open(game.Pid);

    internal static ProcessMemory? Open(int pid)
    {
        foreach (int query in new[] { QueryInformation, QueryLimited })
        {
            var h = OpenProcess(VmRead | query, false, pid);
            if (!h.IsInvalid) return new(h);
            h.Dispose();
        }
        return null;
    }

    public IEnumerable<MemoryRegion> Regions()
    {
        long at = 0;
        while (!_process.IsClosed && VirtualQueryEx(_process, (nint)at, out var r, Marshal.SizeOf<Region>()) != 0)
        {
            long start = r.BaseAddress, size = r.RegionSize;
            if (r.State == Committed && r.Protect != 0 && (r.Protect & (NoAccess | Guard)) == 0) yield return new(start, size, r.Type);
            if (start + size <= at) yield break;
            at = start + size;
        }
    }

    public unsafe void Resident(long address, Span<bool> pages)
    {
        var asked = new WorkingSet[pages.Length];
        for (int i = 0; i < pages.Length; i++) asked[i].Address = (nint)(address + i * 4096L);
        bool told;
        fixed (WorkingSet* a = asked) told = !_process.IsClosed && K32QueryWorkingSetEx(_process, a, asked.Length * sizeof(WorkingSet));
        // not told: everything counts, as before
        for (int i = 0; i < pages.Length; i++) pages[i] = !told || (asked[i].Attributes & 1) != 0;
    }

    public int Read(long address, Span<byte> into)
    {
        if (into.Length == 0 || _process.IsClosed) return 0;
        return ReadProcessMemory(_process, (nint)address, ref MemoryMarshal.GetReference(into), into.Length, out nint got) ? (int)got : 0;
    }

    public void Dispose()
    {
        if (_process.IsClosed) return;
        _process.Dispose();
        Interlocked.Decrement(ref OpenHandles);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Region
    {
        public nint BaseAddress, AllocationBase;
        public uint AllocationProtect;
        public ushort Partition;
        public nint RegionSize;
        public uint State, Protect, Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WorkingSet { public nint Address; public nint Attributes; }

    [DllImport("kernel32.dll")] static extern unsafe bool K32QueryWorkingSetEx(SafeProcessHandle process, WorkingSet* pages, int bytes);
    [DllImport("kernel32.dll", SetLastError = true)] static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern nint VirtualQueryEx(SafeProcessHandle process, nint address, out Region region, nint length);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(SafeProcessHandle process, nint address, ref byte into, nint size, out nint read);
}

/// What the PC itself says, and the calling thread's place in the queue.
public static class SystemMemory
{
    const int BackgroundBegin = 0x10000, BackgroundEnd = 0x20000;

    public static long Free()
    {
        var s = new Status { Length = Marshal.SizeOf<Status>() };
        return GlobalMemoryStatusEx(ref s) ? (long)s.AvailablePhysical : long.MaxValue;
    }

    /// Windows' background mode for this thread: low processor, disk and memory priority.
    public static void Background(bool on) => SetThreadPriority(GetCurrentThread(), on ? BackgroundBegin : BackgroundEnd);

    [StructLayout(LayoutKind.Sequential)]
    struct Status
    {
        public int Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, AvailableExtended;
    }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Status status);
    [DllImport("kernel32.dll")] static extern nint GetCurrentThread();
    [DllImport("kernel32.dll")] static extern bool SetThreadPriority(nint thread, int priority);
}
