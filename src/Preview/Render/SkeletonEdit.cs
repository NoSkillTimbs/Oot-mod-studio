using System.Numerics;

namespace OotModStudio.Preview.Render;

/// Screen-space picking of skeleton joints in the 3D preview (the skeleton editor).
public static class JointPick
{
    /// The joint nearest <paramref name="at"/> within <paramref name="radius"/> pixels, or -1 (nothing near: the drag
    /// orbits). Null points are behind the camera; <paramref name="skip"/> leaves joints out (hidden bones).
    public static int Nearest(IReadOnlyList<PointF?> points, PointF at, float radius, Func<int, bool>? skip = null)
    {
        int best = -1; float bestD = radius * radius;
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i] is not { } p || skip?.Invoke(i) == true) continue;
            float dx = p.X - at.X, dy = p.Y - at.Y, d = dx * dx + dy * dy;
            if (d <= bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// Whether <paramref name="p"/> is inside the polygon (even-odd rule).
    public static bool Inside(IReadOnlyList<PointF> poly, PointF p)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[i]; var b = poly[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// The joints inside a lasso (fewer than 3 points: none).
    public static List<int> InLasso(IReadOnlyList<PointF?> points, IReadOnlyList<PointF> poly, Func<int, bool>? skip = null)
    {
        var r = new List<int>();
        if (poly.Count < 3) return r;
        for (int i = 0; i < points.Count; i++)
            if (points[i] is { } p && skip?.Invoke(i) != true && Inside(poly, p)) r.Add(i);
        return r;
    }
}
