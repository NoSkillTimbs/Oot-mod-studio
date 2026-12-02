using System.Numerics;

namespace OotModStudio.Import.Write;

/// Bounding volumes the way vanilla OoT shapes store them (see BfresBuilder).
public static class BoundingMath
{
    /// Smallest enclosing sphere (Welzl, iterative move-to-front, randomised order). Exact for the given points.
    public static (Vector3 Center, float Radius) MinSphere(IReadOnlyList<Vector3> input)
    {
        if (input.Count == 0) return (Vector3.Zero, 0);
        var pts = input.ToArray();
        var rng = new Random(1234);
        for (int i = pts.Length - 1; i > 0; i--) { int j = rng.Next(i + 1); (pts[i], pts[j]) = (pts[j], pts[i]); }
        var c = pts[0]; float r2 = 0;
        const float eps = 1e-7f;
        for (int i = 1; i < pts.Length; i++)
        {
            if (Vector3.DistanceSquared(pts[i], c) <= r2 * (1 + eps) + 1e-12f) continue;
            c = pts[i]; r2 = 0;
            for (int j = 0; j < i; j++)
            {
                if (Vector3.DistanceSquared(pts[j], c) <= r2 * (1 + eps) + 1e-12f) continue;
                c = (pts[i] + pts[j]) / 2; r2 = Vector3.DistanceSquared(pts[i], c);
                for (int k = 0; k < j; k++)
                {
                    if (Vector3.DistanceSquared(pts[k], c) <= r2 * (1 + eps) + 1e-12f) continue;
                    (c, r2) = Circum(pts[i], pts[j], pts[k]);
                    for (int l = 0; l < k; l++)
                    {
                        if (Vector3.DistanceSquared(pts[l], c) <= r2 * (1 + eps) + 1e-12f) continue;
                        (c, r2) = Circum(pts[i], pts[j], pts[k], pts[l]);
                    }
                }
            }
        }
        return (c, MathF.Sqrt(r2));
    }

    // Sphere through three points with its centre on their plane.
    static (Vector3, float) Circum(Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a; var ac = c - a;
        var n = Vector3.Cross(ab, ac);
        float d = 2 * n.LengthSquared();
        if (d < 1e-20f)
        {
            // collinear: use the farthest pair
            var (p, q) = Vector3.DistanceSquared(a, b) > Vector3.DistanceSquared(a, c) ? (a, b) : (a, c);
            if (Vector3.DistanceSquared(b, c) > Vector3.DistanceSquared(p, q)) (p, q) = (b, c);
            var m = (p + q) / 2; return (m, Vector3.DistanceSquared(p, m));
        }
        var o = (Vector3.Cross(n, ab) * ac.LengthSquared() + Vector3.Cross(ac, n) * ab.LengthSquared()) / d;
        return (a + o, o.LengthSquared());
    }

    // Sphere through four points.
    static (Vector3, float) Circum(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        var ab = b - a; var ac = c - a; var ad = d - a;
        float det = 2 * Vector3.Dot(ab, Vector3.Cross(ac, ad));
        if (MathF.Abs(det) < 1e-20f)
        {
            // degenerate: best of the 3-point spheres that contains the fourth
            var best = Circum(a, b, c); float br = float.MaxValue;
            foreach (var (s, r) in new[] { Circum(a, b, c), Circum(a, b, d), Circum(a, c, d), Circum(b, c, d) })
            {
                bool ok = new[] { a, b, c, d }.All(p => Vector3.DistanceSquared(p, s) <= r * 1.0001f + 1e-12f);
                if (ok && r < br) { best = (s, r); br = r; }
            }
            return best;
        }
        var o = (Vector3.Cross(ac, ad) * ab.LengthSquared() + Vector3.Cross(ad, ab) * ac.LengthSquared() + Vector3.Cross(ab, ac) * ad.LengthSquared()) / det;
        return (a + o, o.LengthSquared());
    }
}
