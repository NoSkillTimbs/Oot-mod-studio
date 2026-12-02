using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;

namespace OotModStudio.Gui;

/// The Studio design's Dark sky (canvas "OoT Mod Studio – Hyrule Ornaments"): the file-select screen's night,
/// near-black at the top through dark blue to a saturated blue along the bottom fifth, with brushed high cloud
/// (cirrus streaks round brighter, puffier cores) strung unevenly along a band in the upper half, all leaning the
/// same way. One picture the size of the window, made once per size; every control that shows the sky draws its own
/// part of it, so the sky reads as one behind them. The side panels lay their surface over it at 80%.
public static class Sky
{
    /// The sky is shown: the Studio design in the Dark scheme.
    public static bool On => Theme.StudioLook && Theme.Current == Theme.Mode.Dark;

    static Bitmap? _sky;
    static Size _size;

    /// Drops the picture (the theme changed); the next paint makes it again.
    public static void Reset() { _sky?.Dispose(); _sky = null; }

    static Bitmap Picture(Size size)
    {
        if (_sky != null && _size == size) return _sky;
        _sky?.Dispose();
        _size = size;
        // premultiplied: GDI+ copies it to the screen without converting each pixel (about twice as fast)
        var bmp = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        Draw(g, new Rectangle(Point.Empty, bmp.Size));
        _made++;
        return _sky = bmp;
    }

    /// The window size the picture was made for and the picture's version (it changes when it is made again).
    public static (Size Size, int Made) Stamp => (_size, _made);
    static int _made;

    /// Draws the part of the sky behind <paramref name="c"/> into its client area.
    public static void PaintBehind(Control c, Graphics g)
    {
        if (c.FindForm() is not { } form || form.ClientSize.Width <= 0 || form.ClientSize.Height <= 0) return;
        var pic = Picture(form.ClientSize);
        var at = form.PointToClient(c.PointToScreen(Point.Empty));
        // only the part being painted (a see-through label repaints just its own piece), copied without blending
        Backdrop.Copy(g, pic, new Rectangle(Point.Empty, c.ClientSize), at);
    }

    static readonly ConditionalWeakTable<Control, object> Hooked = new();

    /// Makes <paramref name="c"/> paint the sky under its contents while the sky is on (pages, the window).
    public static void Hook(Control c)
    {
        if (Hooked.TryGetValue(c, out _)) return;
        Hooked.Add(c, c);
        c.Paint += (_, e) => { if (On) PaintBehind(c, e.Graphics); };
        if (c is Form f) f.ResizeEnd += (_, _) => f.Invalidate(true);
    }

    static void Draw(Graphics g, Rectangle r)
    {
        using (var b = new LinearGradientBrush(r, Color.Black, Color.Black, 90f)
        {
            InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(0, 1, 6), Color.FromArgb(1, 3, 12), Color.FromArgb(4, 13, 52), Color.FromArgb(7, 22, 82), Color.FromArgb(21, 66, 200)],
                Positions = [0f, .30f, .52f, .80f, 1f],
            },
        })
            g.FillRectangle(b, r);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // drawn level on a 1366×768 plan, then tilted up to the right and scaled to the window
        float sx = r.Width / 1366f, sy = r.Height / 768f;
        var state = g.Save();
        g.ScaleTransform(sx, sy);
        g.TranslateTransform(683, 200); g.RotateTransform(-10); g.TranslateTransform(-683, -200);
        int seed = 23;
        double Rnd() { seed = (int)((seed * 16807L) % 2147483647); return (seed - 1) / 2147483646.0; }
        double Gauss() => (Rnd() + Rnd() + Rnd() - 1.5) / 1.5;
        void Puff(float cx, float cy, float rx, float ry, int alpha, Color c)
        {
            if (rx < 2 || ry < 1) return;
            using var p = new GraphicsPath();
            p.AddEllipse(cx - rx, cy - ry, 2 * rx, 2 * ry);
            using var br = new PathGradientBrush(p) { CenterColor = Color.FromArgb(Math.Clamp(alpha, 0, 255), c), SurroundColors = [Color.FromArgb(0, c)] };
            g.FillPath(br, p);
        }
        var body = Color.FromArgb(238, 243, 255);
        double mx = -120;
        while (mx < 1480)
        {
            double s = 0.5 + Rnd() * 1.0, my = 200 + Gauss() * 55;
            // the clump's soft body, smeared along the wind
            Puff((float)mx, (float)my, (float)(150 * s), (float)(30 * s), 70, body);
            // cirrus streaks: long thin feathered strokes trailing off it, a little ragged
            for (int k = 0, n = 4 + (int)(Rnd() * 6); k < n; k++)
            {
                float x = (float)(mx + (Rnd() - 0.35) * 240 * s), y = (float)(my + Gauss() * 26 * s);
                Puff(x, y, (float)((70 + Rnd() * 150) * s), (float)((2.5 + Rnd() * 5) * s), 60 + (int)(Rnd() * 60), body);
            }
            // the brighter, puffier core of most clumps
            if (Rnd() < 0.75)
                for (int k = 0, n = 2 + (int)(Rnd() * 4); k < n; k++)
                    Puff((float)(mx + Gauss() * 50 * s), (float)(my + Gauss() * 9 * s), (float)((22 + Rnd() * 32) * s), (float)((8 + Rnd() * 10) * s), 80 + (int)(Rnd() * 70), Color.White);
            mx += Rnd() < 0.22 ? 230 + Rnd() * 160 : 110 + Rnd() * 120;   // the odd wide gap
        }
        g.Restore(state);
    }
}
