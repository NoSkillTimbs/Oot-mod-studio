using System.Runtime.InteropServices;

namespace OotModStudio.Gui;

// OWNER: the frame (1.5.2). The main window draws its own frame: the banner (HeaderTabs) is the window's top edge,
// with minimize, maximize/restore and close drawn in its top-right corner. The window keeps every style Windows'
// own frame has (WS_CAPTION, WS_THICKFRAME, WS_SYSMENU, WS_MINIMIZEBOX, WS_MAXIMIZEBOX), so Windows keeps everything
// that comes with them: Aero Snap (Win+arrows, dragging to an edge, the snap-layout flyout over maximize), the
// taskbar button and Alt+Tab, the drop shadow and rounded corners, and the system menu (Alt+Space, a right-click on
// the banner). Only the caption is taken away (WM_NCCALCSIZE): the left, right and bottom keep Windows' invisible
// resize borders outside the window, and the top edge is a thin resize strip inside the banner.
// Everything that decides something lives here as a pure function (tests: WindowFrameTests); MainForm.Frame.cs
// wires it to the window's messages.

/// The window's own frame: where its parts are and what each point of it is.
internal static class WindowFrame
{
    // What a point is, for WM_NCHITTEST
    public const int HTTRANSPARENT = -1, HTNOWHERE = 0, HTCLIENT = 1, HTCAPTION = 2, HTMINBUTTON = 8, HTMAXBUTTON = 9,
        HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16,
        HTBOTTOMRIGHT = 17, HTCLOSE = 20;

    // WM_SYSCOMMAND's commands
    public const int SC_MINIMIZE = 0xF020, SC_MAXIMIZE = 0xF030, SC_CLOSE = 0xF060, SC_RESTORE = 0xF120;

    /// A caption button.
    public enum Part { None, Min, Max, Close }

    /// The three caption buttons in the banner's top-right corner, left to right: minimize, maximize/restore, close.
    public readonly record struct Buttons(Rectangle Min, Rectangle Max, Rectangle Close)
    {
        /// The room the three take.
        public Rectangle All => Rectangle.Union(Min, Close);

        public Rectangle Of(Part p) => p switch { Part.Min => Min, Part.Max => Max, Part.Close => Close, _ => Rectangle.Empty };

        public Buttons Offset(Point by)
        {
            var (a, b, c) = (Min, Max, Close);
            a.Offset(by); b.Offset(by); c.Offset(by);
            return new Buttons(a, b, c);
        }
    }

    /// A caption button's width for a banner <paramref name="bannerHeight"/> tall: as wide as the banner is tall (about
    /// Windows 11's 46 px at 100%; the banner is two lines and a bit of its title font, so it follows the DPI and the
    /// text size).
    public static int ButtonWidth(int bannerHeight) => Math.Max(24, bannerHeight);

    /// The buttons at the right end of a banner <paramref name="width"/> × <paramref name="height"/>, each
    /// <paramref name="buttonWidth"/> wide and the banner's full height (no gap at the top or the right: at a
    /// maximized window's screen corner, the corner pixel is still Close).
    public static Buttons Layout(int width, int height, int buttonWidth)
    {
        var close = new Rectangle(width - buttonWidth, 0, buttonWidth, height);
        var max = new Rectangle(close.X - buttonWidth, 0, buttonWidth, height);
        var min = new Rectangle(max.X - buttonWidth, 0, buttonWidth, height);
        return new Buttons(min, max, close);
    }

    /// Windows' resize border at <paramref name="dpi"/>: the sizing frame and its padding (8 px at 100% with Windows'
    /// default metrics), the same thickness Windows gives the left, right and bottom.
    public static int FrameThickness(int dpi)
    {
        try
        {
            int t = GetSystemMetricsForDpi(SM_CXSIZEFRAME, (uint)dpi) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, (uint)dpi);
            if (t > 0) return t;
        }
        catch (EntryPointNotFoundException) { }
        return (int)Math.Round(8 * dpi / 96.0);
    }

    /// The resize strip along the top, inside the banner (there is no frame above it): 5 px at 100%, at the DPI.
    public static int TopGrip(int dpi) => Math.Max(2, (int)Math.Round(5 * dpi / 96.0));

    /// What point <paramref name="p"/> of the window is (WM_NCHITTEST).
    /// <param name="p">the point, from the window's top-left corner (window coordinates)</param>
    /// <param name="window">the window's size, its invisible resize borders included</param>
    /// <param name="border">the frame around the client area: Windows' invisible resize borders at the left, right
    /// and bottom; none at the top</param>
    /// <param name="maximized">a maximized window can't be resized, so it has no edges</param>
    /// <param name="topGrip">the resize strip along the client area's top (inside the banner)</param>
    /// <param name="banner">the banner, in client coordinates: its empty room is the caption</param>
    /// <param name="buttons">the caption buttons, in client coordinates</param>
    /// <param name="live">what can be clicked in the banner (tabs, arrows, search, the gear, the game button), in
    /// client coordinates: those stay the window's own</param>
    public static int HitTest(Point p, Size window, Padding border, bool maximized, int topGrip, Rectangle banner, Buttons buttons, IReadOnlyList<Rectangle> live)
    {
        if (p.X < 0 || p.Y < 0 || p.X >= window.Width || p.Y >= window.Height) return HTNOWHERE;
        if (!maximized)
        {
            // the edges and corners; a corner reaches a little way along both of its edges (easier to catch)
            int corner = 2 * Math.Max(Math.Max(border.Left, border.Right), Math.Max(border.Bottom, topGrip));
            bool left = p.X < border.Left, right = p.X >= window.Width - border.Right;
            bool top = p.Y < border.Top + topGrip, bottom = p.Y >= window.Height - border.Bottom;
            if (top || bottom)
            {
                if (p.X < corner) left = true;
                else if (p.X >= window.Width - corner) right = true;
            }
            if (left || right)
            {
                if (p.Y < corner) top = true;
                else if (p.Y >= window.Height - corner) bottom = true;
            }
            if (top) return left ? HTTOPLEFT : right ? HTTOPRIGHT : HTTOP;
            if (bottom) return left ? HTBOTTOMLEFT : right ? HTBOTTOMRIGHT : HTBOTTOM;
            if (left) return HTLEFT;
            if (right) return HTRIGHT;
        }
        var c = new Point(p.X - border.Left, p.Y - border.Top);
        if (c.X < 0 || c.Y < 0 || c.X >= window.Width - border.Horizontal || c.Y >= window.Height - border.Vertical) return HTNOWHERE;   // a maximized window's frame, off the screen
        if (!banner.Contains(c)) return HTCLIENT;
        if (buttons.Close.Contains(c)) return HTCLOSE;
        if (buttons.Max.Contains(c)) return HTMAXBUTTON;   // also what brings up Windows 11's snap layouts
        if (buttons.Min.Contains(c)) return HTMINBUTTON;
        foreach (var r in live) if (r.Contains(c)) return HTCLIENT;
        return HTCAPTION;
    }

    /// The caption button a hit-test code names.
    public static Part PartOf(int hit) => hit switch { HTMINBUTTON => Part.Min, HTMAXBUTTON => Part.Max, HTCLOSE => Part.Close, _ => Part.None };

    /// What a click on a caption button does (WM_SYSCOMMAND, as Windows' own buttons send it): 0 for none.
    public static int Command(Part part, bool maximized) => part switch
    {
        Part.Min => SC_MINIMIZE,
        Part.Max => maximized ? SC_RESTORE : SC_MAXIMIZE,
        Part.Close => SC_CLOSE,
        _ => 0,
    };

    /// The client area (WM_NCCALCSIZE) from the one Windows worked out for its own frame (<paramref name="defaultClient"/>:
    /// inside the frame and under the caption): the caption goes, so the client reaches the window's top, and the
    /// left, right and bottom keep Windows' invisible resize borders. Maximized, Windows places the frame outside the
    /// screen on every side (the window is the monitor's work area plus the frame), so the top stays the frame's
    /// thickness down, as the bottom is: the client is then exactly the work area, never under the taskbar, at the
    /// monitor's own DPI (Windows sizes the frame for it).
    public static Rectangle ClientArea(Rectangle window, Rectangle defaultClient, bool maximized)
    {
        int top = window.Top + (maximized ? Math.Max(0, window.Bottom - defaultClient.Bottom) : 0);
        return Rectangle.FromLTRB(defaultClient.Left, top, defaultClient.Right, Math.Max(top, defaultClient.Bottom));
    }

    const int SM_CXSIZEFRAME = 32, SM_CXPADDEDBORDER = 92;
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
