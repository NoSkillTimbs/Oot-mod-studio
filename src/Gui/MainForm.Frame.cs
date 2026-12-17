using System.Runtime.InteropServices;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

// The window's own frame (1.5.2; the rules are WindowFrame.cs's): no Windows title bar, the banner is the window's top
// edge, with minimize, maximize/restore and close drawn in it. Settings › Appearance › "Use the Windows title bar"
// brings Windows' own frame back at once.
// Hook: MainForm's constructor calls InitFrame(header) once the header exists, and AddFrameSetting(settings) once the
// Settings page is built.
public sealed partial class MainForm
{
    /// Settings › Appearance › "Use the Windows title bar".
    readonly ToggleSwitch _titleBarToggle = new() { AccessibleName = "Use the Windows title bar" };

    internal const string TitleBarSetting = "Use the Windows title bar";
    internal const string TitleBarHint = "Windows' own title bar and frame, instead of the buttons in the banner.";

    /// The app draws its own frame: not when Settings asks for Windows' title bar, nor for a window that isn't a
    /// top-level one with a sizable border (the tests park the window, borderless, inside another one).
    bool OwnFrame => !_cfg.WindowsTitleBar && TopLevel && FormBorderStyle == FormBorderStyle.Sizable;

    /// The caption button the left button went down on (it acts when it comes up on the same one).
    WindowFrame.Part _captionDown;

    void InitFrame(HeaderTabs header)
    {
        header.CaptionButtons = !_cfg.WindowsTitleBar;
        header.FrameHit = FrameHitAt;
        // a screen reader's or UI Automation's press on a caption button: what a click does (GUI-UI3)
        header.CaptionAction = part =>
        {
            if (!IsHandleCreated) return;
            int command = WindowFrame.Command(part, IsZoomed(Handle));
            if (command != 0) PostMessage(Handle, WM_SYSCOMMAND, (IntPtr)command, IntPtr.Zero);
        };
        SizeChanged += (_, _) => header.Maximized = WindowState == FormWindowState.Maximized;
        HandleCreated += (_, _) => RefreshFrame();
    }

    /// Puts "Use the Windows title bar" at the end of the Settings page's Appearance card.
    void AddFrameSetting(TabPage settings)
    {
        static IEnumerable<Control> All(Control c) { foreach (Control ch in c.Controls) { yield return ch; foreach (var x in All(ch)) yield return x; } }
        var card = All(settings).OfType<CardPanel>().FirstOrDefault(c => c.Controls.OfType<Label>().Any(l => Loc.En(l) == "Appearance"));
        if (card == null) return;
        _titleBarToggle.SetQuiet(_cfg.WindowsTitleBar);
        _titleBarToggle.CheckedChanged += (_, _) => UseWindowsTitleBar(_titleBarToggle.Checked);
        var row = SwitchRow(TitleBarSetting, TitleBarHint, _titleBarToggle);
        card.Body.Controls.Add(row);
        card.Body.Controls.SetChildIndex(row, 0);   // docked last: the card's bottom row
    }

    /// Settings' switch: Windows' own title bar and frame (true) or the app's (false). Saved, and applied at once.
    internal void UseWindowsTitleBar(bool on)
    {
        if (_titleBarToggle.Checked != on) _titleBarToggle.SetQuiet(on);
        if (_cfg.WindowsTitleBar == on) return;
        _cfg.WindowsTitleBar = on;
        _cfg.Save();
        RefreshFrame();
    }

    /// Shows the frame the setting asks for: the banner's buttons, and Windows works the frame out again.
    void RefreshFrame()
    {
        if (_header != null)
        {
            _header.CaptionButtons = !_cfg.WindowsTitleBar;
            _header.Maximized = WindowState == FormWindowState.Maximized;
            _header.CaptionHot = _header.CaptionPressed = WindowFrame.Part.None;
        }
        _captionDown = WindowFrame.Part.None;
        if (IsHandleCreated)
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE);
    }

    /// What a point on the screen is to the window's frame (WM_NCHITTEST; the banner asks the same).
    internal int FrameHitAt(Point screen)
    {
        if (!OwnFrame || !IsHandleCreated || _header is not { } header) return WindowFrame.HTCLIENT;
        GetWindowRect(Handle, out var w);
        var origin = PointToScreen(Point.Empty);   // the client area's top-left on the screen
        var client = ClientSize;
        var border = new Padding(origin.X - w.Left, origin.Y - w.Top, w.Right - origin.X - client.Width, w.Bottom - origin.Y - client.Height);
        var at = new Point(header.Left, header.Top);
        var live = header.Live.Select(r => { r.Offset(at); return r; }).ToList();
        return WindowFrame.HitTest(new Point(screen.X - w.Left, screen.Y - w.Top), new Size(w.Right - w.Left, w.Bottom - w.Top), border,
            IsZoomed(Handle), WindowFrame.TopGrip(DeviceDpi), header.Bounds, header.Captions.Offset(at), live);
    }

    protected override void WndProc(ref Message m)
    {
        if (!OwnFrame) { base.WndProc(ref m); return; }
        switch (m.Msg)
        {
            case WM_NCCALCSIZE when m.WParam != IntPtr.Zero:
            {
                // Windows works out its own frame first; then the caption is taken away (WindowFrame.ClientArea)
                var asked = Marshal.PtrToStructure<RECT>(m.LParam);   // rgrc[0]: the window's new place
                base.WndProc(ref m);
                var worked = Marshal.PtrToStructure<RECT>(m.LParam);   // rgrc[0]: Windows' client area
                var client = WindowFrame.ClientArea(asked.ToRectangle(), worked.ToRectangle(), IsZoomed(m.HWnd));
                Marshal.StructureToPtr(RECT.From(client), m.LParam, false);
                m.Result = IntPtr.Zero;
                return;
            }
            case WM_NCHITTEST:
                m.Result = FrameHitAt(PointOf(m.LParam));
                return;
            case WM_NCACTIVATE:
                // the window's look follows activation, but Windows mustn't paint its own caption into the banner
                m.LParam = new IntPtr(-1);
                break;
            case WM_NCMOUSEMOVE:
            {
                var part = WindowFrame.PartOf((int)m.WParam);
                if (_header != null) { _header.CaptionHot = part; _header.CaptionPressed = part == _captionDown ? part : WindowFrame.Part.None; }
                var track = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = TME_LEAVE | TME_NONCLIENT, hwndTrack = Handle };
                TrackMouseEvent(ref track);
                break;   // on to Windows (Windows 11 shows its snap layouts over the maximize button)
            }
            case WM_NCMOUSELEAVE:
                if (_header != null) _header.CaptionHot = _header.CaptionPressed = WindowFrame.Part.None;
                _captionDown = WindowFrame.Part.None;
                break;
            case WM_NCLBUTTONDOWN or WM_NCLBUTTONDBLCLK when WindowFrame.PartOf((int)m.WParam) is var down and not WindowFrame.Part.None:
                // the buttons are the app's: Windows' own button tracking would draw its old buttons over the banner
                _captionDown = down;
                if (_header != null) _header.CaptionPressed = down;
                m.Result = IntPtr.Zero;
                return;
            case WM_NCLBUTTONUP when WindowFrame.PartOf((int)m.WParam) is var up and not WindowFrame.Part.None:
            {
                bool act = up == _captionDown;
                _captionDown = WindowFrame.Part.None;
                if (_header != null) _header.CaptionPressed = WindowFrame.Part.None;
                int command = act ? WindowFrame.Command(up, IsZoomed(Handle)) : 0;
                if (command != 0) PostMessage(Handle, WM_SYSCOMMAND, (IntPtr)command, m.LParam);
                m.Result = IntPtr.Zero;
                return;
            }
            case WM_NCRBUTTONDOWN when (int)m.WParam is WindowFrame.HTCAPTION or WindowFrame.HTMINBUTTON or WindowFrame.HTMAXBUTTON or WindowFrame.HTCLOSE:
                m.Result = IntPtr.Zero;   // the menu comes on the button's release, once (below)
                return;
            case WM_NCRBUTTONUP when (int)m.WParam is WindowFrame.HTCAPTION or WindowFrame.HTMINBUTTON or WindowFrame.HTMAXBUTTON or WindowFrame.HTCLOSE:
            {
                // a right-click on the banner's caption or a button: the system menu, where it was clicked
                var at = PointOf(m.LParam);
                ShowSystemMenu(at);
                m.Result = IntPtr.Zero;
                return;
            }
        }
        base.WndProc(ref m);
    }

    /// Windows' system menu for the window (Restore, Move, Size, Minimize, Maximize, Close) at a point on the screen,
    /// with what the window's state allows enabled, as Windows' own caption shows it.
    void ShowSystemMenu(Point screen)
    {
        var menu = GetSystemMenu(Handle, false);
        if (menu == IntPtr.Zero) return;
        bool zoomed = IsZoomed(Handle);
        void Enable(int id, bool on) => EnableMenuItem(menu, (uint)id, MF_BYCOMMAND | (on ? MF_ENABLED : MF_GRAYED));
        Enable(WindowFrame.SC_RESTORE, zoomed);
        Enable(SC_MOVE, !zoomed);
        Enable(SC_SIZE, !zoomed);
        Enable(WindowFrame.SC_MINIMIZE, true);
        Enable(WindowFrame.SC_MAXIMIZE, !zoomed);
        Enable(WindowFrame.SC_CLOSE, true);
        SetMenuDefaultItem(menu, WindowFrame.SC_CLOSE, 0);
        int cmd = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, screen.X, screen.Y, 0, Handle, IntPtr.Zero);
        if (cmd != 0) PostMessage(Handle, WM_SYSCOMMAND, (IntPtr)cmd, IntPtr.Zero);
    }

    static Point PointOf(IntPtr lParam)
    {
        long lp = (long)lParam;
        return new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
    }

    const int WM_NCCALCSIZE = 0x0083, WM_NCHITTEST = 0x0084, WM_NCACTIVATE = 0x0086, WM_NCMOUSEMOVE = 0x00A0,
        WM_NCLBUTTONDOWN = 0x00A1, WM_NCLBUTTONUP = 0x00A2, WM_NCLBUTTONDBLCLK = 0x00A3, WM_NCRBUTTONDOWN = 0x00A4, WM_NCRBUTTONUP = 0x00A5,
        WM_SYSCOMMAND = 0x0112, WM_NCMOUSELEAVE = 0x02A2;
    const int SC_SIZE = 0xF000, SC_MOVE = 0xF010;
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020, SWP_NOOWNERZORDER = 0x0200;
    const uint TME_LEAVE = 0x0002, TME_NONCLIENT = 0x0010;
    const uint MF_BYCOMMAND = 0x0000, MF_ENABLED = 0x0000, MF_GRAYED = 0x0001, TPM_RIGHTBUTTON = 0x0002, TPM_RETURNCMD = 0x0100;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
        public static RECT From(Rectangle r) => new() { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetSystemMenu(IntPtr hWnd, bool revert);
    [DllImport("user32.dll")] static extern int EnableMenuItem(IntPtr menu, uint id, uint flags);
    [DllImport("user32.dll")] static extern bool SetMenuDefaultItem(IntPtr menu, int item, int byPosition);
    [DllImport("user32.dll")] static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hWnd, IntPtr rect);
}
