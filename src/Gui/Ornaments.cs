using System.Drawing.Drawing2D;

namespace OotModStudio.Gui;

/// The Studio design's Ocarina of Time ornaments (canvas "OoT Mod Studio – Hyrule Ornaments"), drawn in the
/// theme's own colours: spirals, the gold curls in a frame's corners, the curled rule under a title, the carving that
/// grows from a panel's corners, and the vine that converges on the 3D preview's glass frame. The carving is the
/// pause menu's carved wood, so the Dark scheme (the file-select sky) has none (<see cref="Carves"/>).
public static class Ornaments
{
    /// Whether the scheme carries carving (Hyrule; Dark has the sky instead).
    public static bool Carves => Theme.StudioLook && Theme.Current != Theme.Mode.Dark;

    /// Adds a spiral to <paramref name="p"/>: <paramref name="turns"/> turns from radius <paramref name="r"/> inward,
    /// turning one way or the other (<paramref name="dir"/> ±1), starting at angle <paramref name="start"/>.
    public static void Spiral(GraphicsPath p, float cx, float cy, float r, float turns, int dir, double start)
    {
        const int steps = 40;
        var pts = new PointF[steps + 1];
        for (int i = 0; i <= steps; i++)
        {
            double t = i / (double)steps, a = start + dir * t * turns * Math.PI * 2, rr = r * (1 - t * 0.82);
            pts[i] = new PointF(cx + (float)(rr * Math.Cos(a)), cy + (float)(rr * Math.Sin(a)));
        }
        p.StartFigure();
        p.AddLines(pts);
    }

    /// The gold curls in the four corners of a frame <paramref name="r"/>; <paramref name="k"/> scales them (DPI).
    public static GraphicsPath Corners(RectangleF r, float k)
    {
        var p = new GraphicsPath();
        void Corner(float x, float y, int sx, int sy)
        {
            p.StartFigure();
            p.AddLine(x + sx * 28 * k, y + sy * 6 * k, x + sx * 10 * k, y + sy * 6 * k);
            Spiral(p, x + sx * 12 * k, y + sy * 12 * k, 6 * k, 0.9f, sx * sy, sx > 0 ? Math.PI : 0);
            p.StartFigure();
            p.AddLine(x + sx * 6 * k, y + sy * 28 * k, x + sx * 6 * k, y + sy * 14 * k);
        }
        Corner(r.Left, r.Top, 1, 1); Corner(r.Right, r.Top, -1, 1); Corner(r.Left, r.Bottom, 1, -1); Corner(r.Right, r.Bottom, -1, -1);
        return p;
    }

    /// A rule with curled ends across <paramref name="r"/> (its middle line), curl radius <paramref name="curl"/>.
    public static GraphicsPath Rule(RectangleF r, float curl)
    {
        var p = new GraphicsPath();
        float y = r.Top + r.Height / 2;
        p.AddLine(r.Left + curl * 2.4f, y, r.Right - curl * 2.4f, y);
        Spiral(p, r.Left + curl * 1.4f, y, curl, 1.1f, -1, 0);
        Spiral(p, r.Right - curl * 1.4f, y, curl, 1.1f, 1, Math.PI);
        return p;
    }

    /// Draws a curled rule in the trim colour.
    public static void DrawRule(Graphics g, RectangleF r, float k)
    {
        var was = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Rule(r, 6 * k);
        using var pen = new Pen(Theme.GoldSolid, Math.Max(1.2f, 1.6f * k)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawPath(pen, path);
        g.SmoothingMode = was;
    }

    /// A panel's frame: a rounded hairline in the border colour, an inset line in the ornament colour, gold curls in
    /// the corners.
    public static void DrawFrame(Graphics g, RectangleF r, float k)
    {
        var was = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var outer = GameButton.Rounded(new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), 6 * k))
        using (var pen = new Pen(Theme.Border, Math.Max(1f, 1.5f * k))) g.DrawPath(pen, outer);
        float i = 5 * k;
        using (var inner = GameButton.Rounded(new RectangleF(r.X + i, r.Y + i, r.Width - 2 * i, r.Height - 2 * i), 3 * k))
        using (var pen = new Pen(Theme.Ornament, Math.Max(1f, k))) g.DrawPath(pen, inner);
        using (var curls = Corners(r, k))
        using (var pen = new Pen(Theme.GoldSolid, Math.Max(1.4f, 2 * k)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            g.DrawPath(pen, curls);
        g.SmoothingMode = was;
    }

    // ---- the carving that grows from a panel's corners: seven branches per corner reaching into the panel at
    // different lengths, each rolling into a spiral, the longer ones budding a curl; mirrored so the corners match.

    static readonly (float A, float L, float Bend, float R)[] Fan =
        [(0.10f, 120, 16, 8), (0.32f, 96, -14, 7), (0.55f, 165, 24, 11), (0.785f, 200, -22, 13), (1.02f, 165, 24, 11), (1.25f, 96, -14, 7), (1.47f, 120, 16, 8)];

    /// The corner carving for a panel <paramref name="r"/>: the branches and the curls (drawn with different weights).
    public static (GraphicsPath Branches, GraphicsPath Curls) CornerCarving(RectangleF r, float dpiK)
    {
        var branches = new GraphicsPath();
        var curls = new GraphicsPath();
        float reach = Math.Min(1f, r.Width / (368f * dpiK)) * dpiK;
        foreach (var (ox, oy, sx, sy) in new[] { (r.Left + 10 * dpiK, r.Top + 10 * dpiK, 1, 1), (r.Right - 10 * dpiK, r.Top + 10 * dpiK, -1, 1), (r.Left + 10 * dpiK, r.Bottom - 10 * dpiK, 1, -1), (r.Right - 10 * dpiK, r.Bottom - 10 * dpiK, -1, -1) })
        {
            PointF P(float lx, float ly) => new(ox + sx * lx, oy + sy * ly);
            int turn = sx * sy;
            for (int i = 0; i < Fan.Length; i++)
            {
                var (a, len, bend0, rad0) = Fan[i];
                float dx = MathF.Cos(a), dy = MathF.Sin(a), px = -dy, py = dx, L = len * reach, bend = bend0 * reach, rad = Math.Max(5 * dpiK, rad0 * (0.5f + reach / dpiK / 2) * dpiK);
                var s0 = P(dx * 8 * dpiK, dy * 8 * dpiK);
                var c1 = P(dx * L * 0.3f + px * bend, dy * L * 0.3f + py * bend);
                var c2 = P(dx * L * 0.7f - px * bend * 0.5f, dy * L * 0.7f - py * bend * 0.5f);
                var e = P(dx * L, dy * L);
                branches.StartFigure();
                branches.AddBezier(s0, c1, c2, e);
                int roll = (i % 2 == 1 ? 1 : -1) * turn;
                double endAng = Math.Atan2(sy * dy, sx * dx);
                Spiral(curls, e.X + sx * dx * rad * 0.8f, e.Y + sy * dy * rad * 0.8f, rad, 1.2f, roll, endAng + Math.PI);
                if (L > 110 * reach)
                {
                    var bud = P(dx * L * 0.5f + px * bend * 0.85f, dy * L * 0.5f + py * bend * 0.85f);
                    Spiral(curls, bud.X, bud.Y, 5.5f * dpiK, 1, -roll, Math.Atan2(sy * py * Math.Sign(bend), sx * px * Math.Sign(bend)));
                }
            }
        }
        return (branches, curls);
    }

    /// Draws a panel's corner carving, fading toward its middle (where its list is).
    public static void DrawCornerCarving(Graphics g, RectangleF r, float k)
    {
        if (!Carves || r.Width < 40 || r.Height < 40) return;
        var (branches, curls) = CornerCarving(r, k);
        using (branches) using (curls)
        {
            var was = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var ellipse = new GraphicsPath();
            ellipse.AddEllipse(RectangleF.Inflate(r, r.Width * 0.18f, r.Height * 0.08f));
            using var fade = new PathGradientBrush(ellipse)
            {
                CenterColor = Color.FromArgb(0, Theme.Ornament),
                SurroundColors = [Color.FromArgb(150, Theme.Ornament)],
                FocusScales = new PointF(0.25f, 0.45f),
            };
            using (var pb = new Pen(fade, 4.5f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawPath(pb, branches);
            using (var pc = new Pen(fade, 3.5f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawPath(pc, curls);
            g.SmoothingMode = was;
        }
    }

    // ---- the vine converging on the glass frame: a line hugging the glass, a carved vine waving round it with curls
    // budding off it, and tendrils sweeping in from all round, each starting in a small spiral. Fades with distance.

    /// Points round a rounded rectangle grown by <paramref name="d"/> (a superellipse stands in), with the outward
    /// direction there.
    static (float X, float Y, float Nx, float Ny) Ring(RectangleF frame, double th, float d)
    {
        const double se = 8;
        double c = Math.Cos(th), s = Math.Sin(th), a = frame.Width / 2 + d, b = frame.Height / 2 + d;
        double x = Math.Sign(c) * Math.Pow(Math.Abs(c), 2 / se) * a, y = Math.Sign(s) * Math.Pow(Math.Abs(s), 2 / se) * b;
        double nx = Math.Sign(x) * Math.Pow(Math.Abs(x / a), se - 1) / a, ny = Math.Sign(y) * Math.Pow(Math.Abs(y / b), se - 1) / b;
        double nl = Math.Max(1e-9, Math.Sqrt(nx * nx + ny * ny));
        return ((float)(frame.X + frame.Width / 2 + x), (float)(frame.Y + frame.Height / 2 + y), (float)(nx / nl), (float)(ny / nl));
    }

    /// Draws the converging vine round <paramref name="frame"/> (the glass), fading out within <paramref name="area"/>.
    public static void DrawConvergingVine(Graphics g, RectangleF frame, RectangleF area, float k)
    {
        if (!Carves || frame.Width < 40 || frame.Height < 40) return;
        using var hug = new GraphicsPath();
        using var vine = new GraphicsPath();
        using var curls = new GraphicsPath();
        using var tendrils = new GraphicsPath();
        var hp = new PointF[241]; var vp = new PointF[241];
        for (int i = 0; i <= 240; i++)
        {
            double th = i / 240.0 * Math.PI * 2;
            var h = Ring(frame, th, 7 * k); var v = Ring(frame, th, 20 * k); float w = 5 * k * (float)Math.Sin(th * 26);
            hp[i] = new PointF(h.X, h.Y); vp[i] = new PointF(v.X + v.Nx * w, v.Y + v.Ny * w);
        }
        hug.AddLines(hp); vine.AddLines(vp);
        for (int i = 0; i < 26; i++)
        {
            var q = Ring(frame, (i + 0.25) / 26 * Math.PI * 2, 34 * k);
            Spiral(curls, q.X, q.Y, 9 * k, 1.15f, i % 2 == 1 ? 1 : -1, Math.Atan2(q.Ny, q.Nx) + Math.PI);
        }
        for (int i = 0; i < 16; i++)
        {
            double th = (i + 0.5) / 16 * Math.PI * 2;
            var far = Ring(frame, th, 190 * k); var mid = Ring(frame, th + (i % 2 == 1 ? 0.16 : -0.16), 100 * k); var near = Ring(frame, th, 40 * k);
            float tx = -far.Ny, ty = far.Nx, sw = (i % 2 == 1 ? 1 : -1) * 46 * k;
            tendrils.StartFigure();
            tendrils.AddBezier(new PointF(far.X, far.Y), new PointF(far.X - far.Nx * 40 * k + tx * sw, far.Y - far.Ny * 40 * k + ty * sw),
                new PointF(mid.X + tx * sw * 0.6f, mid.Y + ty * sw * 0.6f), new PointF(mid.X, mid.Y));
            tendrils.AddBezier(new PointF(mid.X, mid.Y), new PointF(mid.X - tx * sw * 0.6f, mid.Y - ty * sw * 0.6f),
                new PointF(near.X - tx * sw * 0.5f, near.Y - ty * sw * 0.5f), new PointF(near.X, near.Y));
            Spiral(tendrils, far.X + far.Nx * 10 * k, far.Y + far.Ny * 10 * k, 10 * k, 1.1f, i % 2 == 1 ? -1 : 1, Math.Atan2(-far.Ny, -far.Nx));
        }
        var was = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var clip = g.Clip;
        g.SetClip(area, CombineMode.Intersect);
        using var ell = new GraphicsPath();
        var c = new PointF(frame.X + frame.Width / 2, frame.Y + frame.Height / 2);
        float rx = Math.Max(frame.Width, frame.Height) * 0.75f * 1.35f, ry = Math.Max(frame.Width, frame.Height) * 0.75f;
        ell.AddEllipse(c.X - rx, c.Y - ry, 2 * rx, 2 * ry);
        Brush Fade(int alpha, Color col) => new PathGradientBrush(ell) { CenterColor = Color.FromArgb(alpha, col), SurroundColors = [Color.FromArgb(0, col)], FocusScales = new PointF(0.45f, 0.45f) };
        using (var b = Fade(140, Theme.Ornament)) using (var pen = new Pen(b, 5 * k) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawPath(pen, tendrils);
        using (var b = Fade(180, Theme.Ornament)) using (var pen = new Pen(b, 4 * k) { LineJoin = LineJoin.Round }) g.DrawPath(pen, vine);
        using (var b = Fade(190, Theme.Ornament)) using (var pen = new Pen(b, 3.5f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawPath(pen, curls);
        using (var pen = new Pen(Color.FromArgb(115, Theme.GoldSolid), 1.5f * k)) g.DrawPath(pen, hug);
        g.Clip = clip;
        g.SmoothingMode = was;
    }
}
