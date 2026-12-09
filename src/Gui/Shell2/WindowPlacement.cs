using System.Runtime.InteropServices;
using OotModStudio.Workspace;

namespace OotModStudio.Gui.Shell2;

// OWNER: A
/// Where the main window opens (UI-PROTOTYPE-SPEC.md section 1, Window): where it was last time when that is still
/// on a screen; else 1400×900 DIP centred on the work area, or maximised when the screen is smaller than that.
/// On a desk with screens of different DPI each screen has its own scale: the size is worked out with the scale of
/// the screen the window opens on (not the one its handle was made on), and after Windows moves it there and
/// changes its DPI, <see cref="Settle"/> puts it back where it was meant to be (WinForms scales it a second time).
public static class WindowPlacement
{
    /// The size the window opens at on a big enough screen, in DIP.
    public static readonly Size Preferred = new(1400, 900);

    /// A screen's work area and its scale (its DPI / 96). Each screen has its own on a mixed-DPI desk.
    public readonly record struct ScreenArea(Rectangle Work, float Scale);

    /// The window's place in pixels and whether it opens maximised. <paramref name="workArea"/>: the work area of the
    /// screen it opens on; <paramref name="screens"/>: every screen's work area (a saved place must still be on one);
    /// <paramref name="scale"/>: the screen's DPI / 96.
    public static (Rectangle Bounds, bool Maximized) Initial(SavedWindow? saved, Rectangle workArea, IReadOnlyList<Rectangle> screens, float scale)
    {
        if (saved is { Width: > 0, Height: > 0 } && OnAScreen(Rect(saved), screens)) return (Rect(saved), saved.Maximized);
        return Fresh(workArea, scale);
    }

    /// The window's place in pixels, whether it opens maximised, and which of <paramref name="screens"/> it opens on:
    /// the screen most of the saved place is on, else the one under <paramref name="cursor"/> (else the first).
    /// The saved place is in that screen's own pixels and comes back as it was; a fresh one is 1400×900 DIP at that
    /// screen's scale.
    public static (Rectangle Bounds, bool Maximized, int Screen) Initial(SavedWindow? saved, IReadOnlyList<ScreenArea> screens, Point cursor)
    {
        if (screens.Count == 0) throw new ArgumentException("There has to be at least one screen.", nameof(screens));
        var works = screens.Select(s => s.Work).ToList();
        if (saved is { Width: > 0, Height: > 0 } && OnAScreen(Rect(saved), works))
            return (Rect(saved), saved.Maximized, MostOf(Rect(saved), works));
        int i = works.FindIndex(w => w.Contains(cursor));
        if (i < 0) i = 0;
        var (b, max) = Fresh(screens[i].Work, screens[i].Scale);
        return (b, max, i);
    }

    /// Where the window goes after a DPI change moved or scaled it while it was being placed: back to
    /// <paramref name="wanted"/>, made no bigger than <paramref name="work"/> and moved inside it.
    public static Rectangle Settle(Rectangle wanted, Rectangle work)
    {
        int w = Math.Min(wanted.Width, work.Width), h = Math.Min(wanted.Height, work.Height);
        int x = Math.Clamp(wanted.X, work.X, work.Right - w), y = Math.Clamp(wanted.Y, work.Y, work.Bottom - h);
        return new Rectangle(x, y, w, h);
    }

    /// Every screen (in Screen.AllScreens order) with its own scale, read from Windows per monitor.
    public static IReadOnlyList<ScreenArea> Screens() =>
        Screen.AllScreens.Select(s => new ScreenArea(s.WorkingArea, ScaleOf(s.Bounds))).ToList();

    /// The smallest the window can be made: 64 × 34 lines (pixels, for a line of <paramref name="l"/> px).
    public static Size Minimum(int l) => new(64 * l, 34 * l);

    /// What to save on close: the normal (not maximised) bounds and whether it was maximised.
    public static SavedWindow Save(Rectangle normalBounds, bool maximized) =>
        new() { X = normalBounds.X, Y = normalBounds.Y, Width = normalBounds.Width, Height = normalBounds.Height, Maximized = maximized };

    static Rectangle Rect(SavedWindow s) => new(s.X, s.Y, s.Width, s.Height);

    /// Still on a screen: at least a good part of the title bar can be reached.
    static bool OnAScreen(Rectangle r, IReadOnlyList<Rectangle> screens)
    {
        var grip = new Rectangle(r.X + 40, r.Y, Math.Max(1, r.Width - 80), 30);
        return screens.Any(s => s.IntersectsWith(grip));
    }

    static int MostOf(Rectangle r, List<Rectangle> screens)
    {
        int best = 0; long most = -1;
        for (int i = 0; i < screens.Count; i++)
        {
            var o = Rectangle.Intersect(r, screens[i]);
            long area = o.IsEmpty ? 0 : (long)o.Width * o.Height;
            if (area > most) { most = area; best = i; }
        }
        return best;
    }

    static (Rectangle, bool) Fresh(Rectangle workArea, float scale)
    {
        var size = new Size((int)Math.Round(Preferred.Width * scale), (int)Math.Round(Preferred.Height * scale));
        if (size.Width > workArea.Width || size.Height > workArea.Height) return (workArea, true);
        return (new Rectangle(workArea.X + (workArea.Width - size.Width) / 2, workArea.Y + (workArea.Height - size.Height) / 2, size.Width, size.Height), false);
    }

    // ---------------------------------------------------------------- a monitor's own DPI

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    const uint MonitorDefaultToNearest = 2;
    const int EffectiveDpi = 0;

    /// The scale (DPI / 96) of the monitor under <paramref name="area"/>; the system's when Windows can't say.
    static float ScaleOf(Rectangle area)
    {
        try
        {
            var r = new RECT { Left = area.Left, Top = area.Top, Right = area.Right, Bottom = area.Bottom };
            var monitor = MonitorFromRect(ref r, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, EffectiveDpi, out _, out uint dpi) == 0 && dpi > 0) return dpi / 96f;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        return g.DpiY / 96f;
    }
}
