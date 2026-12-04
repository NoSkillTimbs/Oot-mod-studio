using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace OotModStudio.Gui.Guide;

/// A picture with see-through pixels shown over a window: owned by it, never active, and every click goes through.
/// Offscreen (tests) it is only the picture.
public sealed unsafe class GuideSurface : IDisposable
{
    sealed class Glass : Form
    {
        public Glass() { FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None; }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= GuideNative.Layered | GuideNative.Transparent | GuideNative.NoActivate | GuideNative.ToolWindow; return p; } }
    }

    readonly Glass? _glass;
    IntPtr _dc, _dib, _was;
    public Bitmap Picture { get; private set; } = null!;
    public float Opacity { get; private set; }
    public Point At { get; private set; }

    /// <paramref name="owner"/> null: offscreen.
    public GuideSurface(Form? owner, Size size)
    {
        if (owner != null) _glass = new Glass { Owner = owner };
        Make(size);
    }

    public Size Size => Picture.Size;
    internal IntPtr Handle => _glass is { IsHandleCreated: true } g ? g.Handle : IntPtr.Zero;

    public void Resize(Size size) { if (size != Size) { Free(); Make(size); } }

    void Make(Size size)
    {
        size = new Size(Math.Max(1, size.Width), Math.Max(1, size.Height));
        var info = new GuideNative.BitmapInfo { Size = 40, Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32 };
        _dc = GuideNative.CreateCompatibleDC(IntPtr.Zero);
        _dib = GuideNative.CreateDIBSection(_dc, ref info, 0, out var bits, IntPtr.Zero, 0);
        if (_dib == IntPtr.Zero) throw new OutOfMemoryException("the guide's picture");
        _was = GuideNative.SelectObject(_dc, _dib);
        Picture = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
    }

    void Free()
    {
        Picture?.Dispose();
        if (_dc == IntPtr.Zero) return;
        GuideNative.SelectObject(_dc, _was);
        GuideNative.DeleteObject(_dib);
        GuideNative.DeleteDC(_dc);
        _dc = IntPtr.Zero;
    }

    /// Shows the picture at <paramref name="screen"/>; <paramref name="changed"/>: the only part drawn again since.
    public void Show(Point screen, float opacity, Rectangle? changed = null)
    {
        (At, Opacity) = (screen, opacity);
        if (_glass is not { IsDisposed: false } g) return;
        var size = new GuideNative.Pair(Size.Width, Size.Height);
        var to = new GuideNative.Pair(screen.X, screen.Y);
        var from = new GuideNative.Pair(0, 0);
        var blend = new GuideNative.Blend { SourceAlpha = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255), AlphaFormat = 1 };
        var dirty = changed is { } c ? new GuideNative.Rect { L = c.Left, T = c.Top, R = c.Right, B = c.Bottom } : default;
        var info = new GuideNative.UpdateInfo { Size = sizeof(GuideNative.UpdateInfo), To = &to, Extent = &size, Source = _dc, From = &from, Blend = &blend, Flags = 2, Dirty = changed != null ? &dirty : null };
        GuideNative.UpdateLayeredWindowIndirect(g.Handle, &info);
        if (!g.Visible) g.Show();
    }

    public void Hide() { Opacity = 0; if (_glass is { IsDisposed: false, Visible: true } g) g.Hide(); }

    public void Dispose() { _glass?.Dispose(); Free(); }
}

/// The dimming over the whole window, with a hole and a glowing outline around the control a step is about.
static class GuideDim
{
    public const int Alpha = 140;

    /// How far the outline's glow reaches.
    public static int Reach(float scale) => (int)Math.Ceiling(24 * scale);

    /// Draws the part <paramref name="part"/> of the dimming into <paramref name="g"/> (whose origin is the part's corner).
    public static void Draw(Graphics g, Rectangle part, Rectangle? hole, bool ringOnly, Color accent, float scale)
    {
        g.CompositingMode = CompositingMode.SourceCopy;
        g.Clear(Color.FromArgb(Alpha, 0, 0, 0));
        if (hole is not { } h) return;
        h.Offset(-part.X, -part.Y);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.CompositingMode = CompositingMode.SourceOver;
        if (!ringOnly)
        {
            // the glow: thin rings, fainter the further out
            int reach = (int)(20 * scale);
            for (int i = reach; i >= 1; i--)
            {
                float far = i / (float)reach;
                using var p = new Pen(Color.FromArgb((int)(64 * (1 - far) * (1 - far)), accent), i * 2 + 6 * scale) { LineJoin = LineJoin.Round };
                using var path = Round(h, 6 * scale);
                g.DrawPath(p, path);
            }
        }
        using (var p = new Pen(ringOnly ? Color.FromArgb(0x88, accent) : accent, 6 * scale) { LineJoin = LineJoin.Round })
        using (var path = Round(h, ringOnly ? h.Height / 2f : 6 * scale))
            g.DrawPath(p, path);
        // the hole itself, through which the control is seen as it is
        g.CompositingMode = CompositingMode.SourceCopy;
        g.SmoothingMode = SmoothingMode.None;
        using var clear = new SolidBrush(ringOnly ? Color.FromArgb(Alpha, 0, 0, 0) : Color.Transparent);
        using var inside = Round(h, ringOnly ? h.Height / 2f : 5 * scale);
        g.FillPath(clear, inside);
    }

    static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(Math.Min(r.Width, r.Height), radius * 2);
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// Fades the part of <paramref name="onto"/> at <paramref name="part"/> from one drawing of it to another.
    public static unsafe void Fade(Bitmap onto, Rectangle part, Bitmap from, Bitmap to, float t)
    {
        int mix = (int)(Math.Clamp(t, 0, 1) * 256);
        var all = new Rectangle(Point.Empty, part.Size);
        var d = onto.LockBits(part, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        var a = from.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        var b = to.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        for (int y = 0; y < part.Height; y++)
        {
            byte* pd = (byte*)d.Scan0 + y * d.Stride, pa = (byte*)a.Scan0 + y * a.Stride, pb = (byte*)b.Scan0 + y * b.Stride;
            for (int x = 0; x < part.Width * 4; x++) pd[x] = (byte)(pa[x] + (((pb[x] - pa[x]) * mix) >> 8));
        }
        onto.UnlockBits(d); from.UnlockBits(a); to.UnlockBits(b);
    }
}

static unsafe class GuideNative
{
    public const int Layered = 0x80000, Transparent = 0x20, NoActivate = 0x08000000, ToolWindow = 0x80;

    [StructLayout(LayoutKind.Sequential)] public struct Pair(int x, int y) { public int X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct Blend { public byte Op, Flags, SourceAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] public struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important, Colors; }
    [StructLayout(LayoutKind.Sequential)]
    public struct UpdateInfo { public int Size; public IntPtr Screen; public Pair* To, Extent; public IntPtr Source; public Pair* From; public int Key; public Blend* Blend; public int Flags; public Rect* Dirty; }

    [DllImport("user32")] public static extern bool UpdateLayeredWindowIndirect(IntPtr window, UpdateInfo* info);
    [DllImport("user32")] public static extern bool SetLayeredWindowAttributes(IntPtr window, int key, byte alpha, int flags);
    [DllImport("user32")] public static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("gdi32")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] public static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, int usage, out IntPtr bits, IntPtr section, int offset);
    [DllImport("gdi32")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32")] public static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32")] public static extern bool DeleteDC(IntPtr dc);
}
