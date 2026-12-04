namespace OotModStudio.Gui.Guide;

/// Where the guide's box is at one moment (client coordinates of the window it is over), how solid it is, and how much
/// of the new text shows over the old one (0 to 1).
public readonly record struct GuidePose(RectangleF Box, float Opacity, float Ink);

/// One movement of the guide's box, read with a given time: fading in while it glides to its place, gliding from one
/// step's place to the next, or fading out. A new movement starts from where the one before it is.
public sealed class GuideMotion
{
    public const int InMs = 230, StepMs = 230, OutMs = 150, ShortMs = 90;
    /// How far the box glides while it fades in, at 100%.
    public const int GlidePx = 16;

    readonly GuidePose _from, _to;
    readonly long _start;
    readonly int _ms;

    GuideMotion(GuidePose from, GuidePose to, long now, int ms) => (_from, _to, _start, _ms) = (from, to, now, ms);

    /// How much of the old text shows when this movement starts (an interrupted change of text had faded it already).
    public float OldInk { get; private init; } = 1;

    public Rectangle Target => Rectangle.Round(_to.Box);
    public bool Leaving => _to.Opacity == 0;

    /// Fades in while gliding <paramref name="glide"/> pixels up to <paramref name="box"/>.
    public static GuideMotion Enter(Rectangle box, int glide, long now, bool effects)
    {
        var from = box;
        if (effects) from.Y += glide;
        return new(new(from, 0, 1), new(box, 1, 1), now, effects ? InMs : ShortMs);
    }

    /// Goes on to <paramref name="box"/> with new text, from where the box is now.
    public GuideMotion Next(Rectangle box, long now, bool effects)
    {
        var at = At(now);
        return new(new(effects ? at.Box : box, at.Opacity, 0), new(box, 1, 1), now, effects ? StepMs : ShortMs) { OldInk = at.Ink };
    }

    /// Fades out where it is.
    public GuideMotion Leave(long now, bool effects)
    {
        var at = At(now);
        return new(at, at with { Opacity = 0 }, now, effects ? OutMs : ShortMs) { OldInk = OldInk };
    }

    /// The same movement to another place (the window was resized, or the target moved): no new fade.
    public GuideMotion Toward(Rectangle box, long now)
    {
        int left = (int)Math.Max(0, _start + _ms - now);
        return new(left == 0 ? _to with { Box = box } : At(now), _to with { Box = box }, now, left) { OldInk = OldInk };
    }

    public bool Done(long now) => now - _start >= _ms;

    public GuidePose At(long now)
    {
        if (Done(now)) return _to;
        float x = Math.Clamp((now - _start) / (float)_ms, 0, 1), t = 1 - (1 - x) * (1 - x) * (1 - x);
        float Mix(float a, float b) => a + (b - a) * t;
        return new(new RectangleF(Mix(_from.Box.X, _to.Box.X), Mix(_from.Box.Y, _to.Box.Y), Mix(_from.Box.Width, _to.Box.Width), Mix(_from.Box.Height, _to.Box.Height)),
                   Mix(_from.Opacity, _to.Opacity), Mix(_from.Ink, _to.Ink));
    }
}

/// Where the box goes: as near the middle of the window as it can be without it or the fairy at its top right corner
/// touching the control the step is about.
public static class GuidePlace
{
    /// The fairy's picture over a box, at 100%: where it starts from the box's top right corner, and its size.
    static readonly Rectangle Fairy = new(-46, -184, 188, 292);
    /// The part of that picture that isn't clear.
    static readonly Rectangle Solid = new(-46, -183, 183, 287);

    static Rectangle At(Rectangle r, Rectangle box, float scale) =>
        new(box.Right + (int)MathF.Round(r.X * scale), box.Y + (int)MathF.Round(r.Y * scale), (int)MathF.Round(r.Width * scale), (int)MathF.Round(r.Height * scale));

    public static Rectangle FairyPicture(Rectangle box, float scale) => At(Fairy, box, scale);
    public static Rectangle FairyBounds(Rectangle box, float scale) => At(Solid, box, scale);

    /// <param name="clear">kept free too when there is room (what the user may want to read beside the target)</param>
    public static Rectangle Find(Size window, Size box, Rectangle? target, float scale, Rectangle clear = default)
    {
        var all = new Rectangle(Point.Empty, window);
        int step = Math.Max(4, (int)(8 * scale)), edge = (int)(12 * scale);
        var middle = new Point((window.Width - box.Width) / 2, (window.Height - box.Height) / 2);
        var keep = target is { } t ? Rectangle.Inflate(t, edge, edge) : Rectangle.Empty;
        var best = new Rectangle(middle, box);
        double bestCost = double.MaxValue;
        for (int y = edge; y + box.Height <= window.Height - edge; y += step)
            for (int x = edge; x + box.Width <= window.Width - edge; x += step)
            {
                var r = new Rectangle(x, y, box.Width, box.Height);
                var f = FairyBounds(r, scale);
                double dx = x - middle.X, dy = y - middle.Y, cost = dx * dx + dy * dy;
                // over the target only when there is no room at all; the fairy may go past the window's edge before that
                cost += 1e9 * Area(r, keep) + 1e7 * Area(f, keep) + 1e5 * Area(r, clear);
                cost += 40d * (f.Width * (double)f.Height - Area(f, all));
                if (cost < bestCost) (best, bestCost) = (r, cost);
            }
        return best;
    }

    static double Area(Rectangle a, Rectangle b)
    {
        a.Intersect(b);
        return (double)a.Width * a.Height;
    }
}
