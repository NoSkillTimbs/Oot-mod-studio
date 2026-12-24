using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OotModStudio.Gameplay;

/// One picture of the game's window: 4 bytes a pixel (blue, green, red, unused), rows top to bottom.
public sealed record GameFrame(int Width, int Height, byte[] Bgra);

public enum CaptureStatus { Ok, Minimised, CantSee }

public interface IWindowCapture
{
    /// A picture of that window only, if it still belongs to that program.
    CaptureStatus Capture(nint window, int pid, out GameFrame? frame);
}

/// The known game programs that have a window on screen. It asks Windows for names and windows, nothing inside them.
public sealed class SystemGameProcesses : IGameProcesses
{
    public IReadOnlyList<GameProcess> Find(IReadOnlySet<string> names)
    {
        var mine = new List<Process>();
        foreach (var p in Process.GetProcesses())
            if (names.Contains(p.ProcessName)) mine.Add(p); else p.Dispose();
        if (mine.Count == 0) return [];
        var windows = new Dictionary<int, (nint Window, long Area)>();
        var ids = mine.Select(p => p.Id).ToHashSet();
        Native.EnumWindows((h, _) =>
        {
            Native.GetWindowThreadProcessId(h, out int pid);
            if (!ids.Contains(pid) || !Native.IsWindowVisible(h)) return true;
            // a minimised window reports an empty inside: it still counts, so that it can be said to be paused
            long area = Native.IsIconic(h) ? 1 : Native.GetClientRect(h, out var r) ? (long)r.Right * r.Bottom : 0;
            if (area > 0 && (!windows.TryGetValue(pid, out var had) || area > had.Area)) windows[pid] = (h, area);
            return true;
        }, 0);
        var found = new List<GameProcess>();
        foreach (var p in mine)
            using (p)
            {
                if (!windows.TryGetValue(p.Id, out var w)) continue;
                string? exe = null;
                DateTime started = DateTime.MinValue;
                try { exe = p.MainModule?.FileName; started = p.StartTime; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
                found.Add(new GameProcess(p.Id, p.ProcessName, exe, started, w.Window, w.Area));
            }
        return found;
    }
}

/// Pictures of one window with PrintWindow: it works for a covered window and never sees anything but that window.
/// (Windows.Graphics.Capture isn't reachable from this target framework without another package.)
public sealed class GameWindowCapture : IWindowCapture, IDisposable
{
    public const int MaxWidth = 1280;
    readonly object _gate = new();
    Surface? _full, _small;
    volatile bool _closed;
    /// Tests: runs in the middle of a picture, holding the lock (a picture call that hangs).
    internal Action? During;

    public CaptureStatus Capture(nint window, int pid, out GameFrame? frame)
    {
        frame = null;
        lock (_gate)
        {
            try { return Picture(window, pid, out frame); }
            finally { if (_closed) Free(); }
        }
    }

    CaptureStatus Picture(nint window, int pid, out GameFrame? frame)
    {
        frame = null;
        if (_closed) return CaptureStatus.CantSee;
        During?.Invoke();
        if (!Native.IsWindow(window)) return CaptureStatus.CantSee;
        Native.GetWindowThreadProcessId(window, out int owner);
        if (owner != pid) return CaptureStatus.CantSee;   // the handle now belongs to something else
        if (Native.IsIconic(window)) return CaptureStatus.Minimised;
        // a hung window would hold the request up
        if (Native.IsHungAppWindow(window) || !Native.GetClientRect(window, out var r) || r.Right < 16 || r.Bottom < 16) return CaptureStatus.CantSee;
        int w = r.Right, h = r.Bottom;
        var full = Surface.For(ref _full, w, h);
        if (full == null || !Native.PrintWindow(window, full.Dc, Native.ClientOnly | Native.FullContent)) return CaptureStatus.CantSee;
        var use = full;
        if (w > MaxWidth)
        {
            if (Surface.For(ref _small, MaxWidth, Math.Max(1, (int)((long)h * MaxWidth / w))) is not { } small) return CaptureStatus.CantSee;
            Native.SetStretchBltMode(small.Dc, Native.ColorOnColor);
            Native.StretchBlt(small.Dc, 0, 0, small.Width, small.Height, full.Dc, 0, 0, w, h, Native.SrcCopy);
            use = small;
        }
        Native.GdiFlush();
        var bytes = new byte[use.Width * use.Height * 4];
        Marshal.Copy(use.Bits, bytes, 0, bytes.Length);
        frame = new GameFrame(use.Width, use.Height, bytes);
        return CaptureStatus.Ok;
    }

    /// Never waits: a picture call stuck in a frozen game keeps the lock, and the program is closing. That call frees
    /// the buffers if it ever returns.
    public void Dispose()
    {
        _closed = true;
        if (!Monitor.TryEnter(_gate)) return;
        try { Free(); } finally { Monitor.Exit(_gate); }
    }

    void Free() { _full?.Dispose(); _small?.Dispose(); _full = _small = null; }

    /// A picture buffer Windows can draw into, kept between pictures.
    sealed class Surface : IDisposable
    {
        public nint Dc, Bits;
        nint _bitmap, _old;
        public int Width, Height;

        public static Surface? For(ref Surface? had, int w, int h)
        {
            if (had != null && had.Width == w && had.Height == h) return had;
            had?.Dispose();
            var s = new Surface { Width = w, Height = h, Dc = Native.CreateCompatibleDC(0) };
            var info = new Native.BitmapInfoHeader { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
            s._bitmap = Native.CreateDIBSection(s.Dc, ref info, 0, out s.Bits, 0, 0);
            if (s._bitmap == 0) { s.Dispose(); return had = null; }
            s._old = Native.SelectObject(s.Dc, s._bitmap);
            return had = s;
        }

        public void Dispose()
        {
            if (_old != 0) Native.SelectObject(Dc, _old);
            if (_bitmap != 0) Native.DeleteObject(_bitmap);
            if (Dc != 0) Native.DeleteDC(Dc);
            _old = _bitmap = Dc = 0;
        }
    }
}

/// The Windows calls behind both: they ask about windows and copy one window's picture. None sends input.
file static class Native
{
    public const uint ClientOnly = 1, FullContent = 2, SrcCopy = 0x00CC0020;
    public const int ColorOnColor = 3;
    [StructLayout(LayoutKind.Sequential)] public struct BitmapInfoHeader
    {
        public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    public delegate bool WindowProc(nint window, nint data);
    [DllImport("user32.dll")] public static extern bool EnumWindows(WindowProc each, nint data);
    [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(nint window);
    [DllImport("user32.dll")] public static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")] public static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] public static extern nint CreateDIBSection(nint dc, ref BitmapInfoHeader info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] public static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32.dll")] public static extern bool StretchBlt(nint to, int x, int y, int w, int h, nint from, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("gdi32.dll")] public static extern bool GdiFlush();
}
