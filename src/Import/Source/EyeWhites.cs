using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Import.Materials;

namespace OotModStudio.Import.Source;

/// Some games draw an eye from two pictures: a white all characters share, and over it, small in the middle, the character's own
/// iris. A download has the iris only; laid over the whole ball it leaves no white from corner to corner. The two are put together
/// into one picture on the ball's own UVs (so the look holds when the eye turns), the iris as wide as the ball's cornea bulges.
static partial class EyeWhites
{
    /// What a material's own file says: the picture under the iris, where it lies (null: not in the download), and the iris.
    public readonly record struct Pair(string White, string? File, string Iris);

    /// The iris' half width where the ball has no bulge to measure, of the ball's radius: what the balls that have one show. Less
    /// than a real eye's 0.49, for figures have bigger balls behind their lids.
    const float UsualIris = 0.4f;
    /// The bulge runs out softly into the ball; the iris ends where this much of its height is left. At half its height the lids leave
    /// white all around the iris, which stares; at its very foot the iris fills the eye from corner to corner.
    const float Foot = 0.3f;
    /// A cornea rises at least this much over its ball (of the ball's radius); less is a plain ball. A real one: 0.1 to 0.2.
    const float LeastBulge = 0.03f;

    [GeneratedRegex(@"(^|[_\d ])eye(ball)?s?[LR]?(_|\d|\.|$)|iris", RegexOptions.IgnoreCase)] private static partial Regex Eye();
    [GeneratedRegex(@"lash|brow|lid|shadow|tear|high_?light", RegexOptions.IgnoreCase)] private static partial Regex Beside();
    public static bool IsEye(string name) => Eye().IsMatch(name) && !Beside().IsMatch(name);

    /// Puts the pictures of these materials together (<paramref name="pairs"/>: by material). An iris picture with white in it, or one that isn't
    /// laid over the whole ball, stays as it is.
    public static void Apply(SourceModel src, IReadOnlyDictionary<int, Pair> pairs)
    {
        foreach (var (mi, p) in pairs)
        {
            var sm = src.Materials[mi]; if (sm.EmbeddedAlbedo != null || sm.GameTexture != null) continue;
            var balls = src.Meshes.Where(m => m.Material == mi).SelectMany(Balls).ToList(); if (balls.Count == 0) continue;
            if (ImageFiles.Load(p.Iris, out _) is not { } iris || !IrisOnly(iris)) continue;
            var white = p.File != null ? ImageFiles.Load(p.File, out _) : null;
            var seen = balls.Where(b => b.Cornea != null).Select(b => b.Cornea!.Value).ToList(); bool measured = seen.Count > 0;
            var (uv, share) = measured ? (seen.Average(x => x.Uv), seen.Average(x => x.Share)) : (balls.Average(b => b.Usual), UsualIris);
            sm.EmbeddedAlbedo = Draw(iris, white, uv); sm.OpacityFile = null;
            sm.NormalFile = null; sm.EmbeddedNormal = null;   // the iris' own slopes, laid over the whole ball like its colours
            string name = Path.GetFileName(p.Iris), wide = $"{share * 100:0}%";
            src.Warnings.Add(white != null ? $"{sm.Name}: its iris {name} is laid on its white of the eye {Path.GetFileName(p.File)}, {wide} as wide as the eyeball"
                : $"{sm.Name}: its white of the eye {p.White} isn't in this download, and {name} is the iris alone; a white was made around it, the iris " + (measured ? $"as wide as the eyeball bulges ({wide} of the ball)" : $"as wide as eyes usually show it ({wide} of the ball)"));
        }
    }

    /// The picture is an iris up to its rim: dark in the middle (the pupil), and nowhere white where it ends.
    internal static bool IrisOnly(RgbaImage i)
    {
        double mid = 0, rim = 0; int nm = 0, nr = 0, white = 0;
        for (int y = 0; y < i.H; y += Math.Max(1, i.H / 128))
            for (int x = 0; x < i.W; x += Math.Max(1, i.W / 128))
            {
                float r = new Vector2((x + .5f) / i.W - .5f, (y + .5f) / i.H - .5f).Length(); if (r is > .04f and < .40f or > .5f) continue;
                int p = 4 * (y * i.W + x), hi = Math.Max(i.Rgba[p], Math.Max(i.Rgba[p + 1], i.Rgba[p + 2])), lo = Math.Min(i.Rgba[p], Math.Min(i.Rgba[p + 1], i.Rgba[p + 2]));
                if (r <= .04f) { mid += hi; nm++; } else { rim += hi; nr++; if (hi >= 165 && hi - lo < .22f * hi) white++; }
            }
        return nm > 0 && nr > 0 && white < .05f * nr && mid / nm < .6 * rim / nr;
    }

    /// An eyeball the picture's middle looks out of. <paramref name="Cornea"/>: where its bulge ends, in the picture (0.5: at its rim) and as a
    /// share of the ball's radius; null: it has none. <paramref name="Usual"/>: where <see cref="UsualIris"/> ends in the picture.
    internal readonly record struct Ball((float Uv, float Share)? Cornea, float Usual);

    /// The eyeballs of a part the picture lies over from rim to rim.
    internal static IEnumerable<Ball> Balls(MeshData m)
    {
        if (m.Uv0.Length != m.VertexCount) yield break;
        foreach (var piece in MarkLayers.Islands(m))
        {
            var at = piece.SelectMany(t => new[] { m.Indices[3 * t], m.Indices[3 * t + 1], m.Indices[3 * t + 2] }).Distinct().Select(v => (P: m.Positions[v], R: (m.Uv0[v] - new Vector2(.5f)).Length())).ToList();
            var front = at.MinBy(v => v.R); var outer = at.Where(v => v.R > .33f).Select(v => v.P).ToList();
            if (outer.Count < 12 || front.R > .06f || at.Max(v => v.R) is < .42f or > .75f || Sphere(outer) is not { } ball) continue;
            var axis = Vector3.Normalize(front.P - ball.At); float R = ball.R, top = (front.P - ball.At).Length() - R;
            // the angle from the middle of the view, and the place in the picture, of every corner
            var by = at.Select(v => (Off: v.P - ball.At, v.R)).Select(v => (Far: v.Off.Length(), Up: Vector3.Dot(v.Off, axis), v.R)).Select(v => (v.Far, v.Up, v.R, Angle: MathF.Acos(Math.Clamp(v.Up / v.Far, -1, 1)))).OrderBy(v => v.Angle).ToList();
            float Uv(float angle) { int k = by.FindIndex(v => v.Angle >= angle); if (k <= 0) return k < 0 ? .5f : by[0].R; var (a, b) = (by[k - 1], by[k]); return b.Angle - a.Angle < 1e-6f ? b.R : a.R + (b.R - a.R) * (angle - a.Angle) / (b.Angle - a.Angle); }
            (float, float)? cornea = null;
            if (top > LeastBulge * R)
            {
                int k = by.FindIndex(v => v.Up <= 0 || v.Far - R < top * Foot);
                if (k > 0)
                {
                    float hi = by[k - 1].Far - R - top * Foot, lo = top * Foot - (by[k].Far - R), angle = by[k - 1].Angle + (by[k].Angle - by[k - 1].Angle) * hi / Math.Max(1e-9f, hi + lo), share = MathF.Sin(angle);
                    if (share is > .15f and < .7f) cornea = (Uv(angle), share);
                }
            }
            yield return new Ball(cornea, Uv(MathF.Asin(UsualIris)));
        }
    }

    /// The sphere through these places; null when they don't lie on one (within 4% of its radius).
    static (Vector3 At, float R)? Sphere(List<Vector3> at)
    {
        var mid = at.Aggregate(Vector3.Zero, (a, b) => a + b) / at.Count; float size = at.Max(p => (p - mid).Length()); if (size <= 0) return null;
        // |p|² = 2 p·c + k, by least squares, about their middle
        var a = new double[4, 5];
        foreach (var p in at)
        {
            var q = (p - mid) / size; double[] row = [2 * q.X, 2 * q.Y, 2 * q.Z, 1, q.LengthSquared()];
            for (int i = 0; i < 4; i++) for (int j = 0; j < 5; j++) a[i, j] += row[i] * row[j];
        }
        for (int c = 0; c < 4; c++)
        {
            int top = Enumerable.Range(c, 4 - c).MaxBy(r => Math.Abs(a[r, c])); if (Math.Abs(a[top, c]) < 1e-9) return null;
            for (int j = 0; j < 5; j++) (a[c, j], a[top, j]) = (a[top, j], a[c, j]);
            for (int r = 0; r < 4; r++) if (r != c) { double f = a[r, c] / a[c, c]; for (int j = c; j < 5; j++) a[r, j] -= f * a[c, j]; }
        }
        double X(int i) => a[i, 4] / a[i, i]; var o = new Vector3((float)X(0), (float)X(1), (float)X(2)); double rr = X(3) + o.LengthSquared(); if (rr <= 0) return null;
        float R = (float)Math.Sqrt(rr) * size; var centre = mid + o * size;
        return Math.Sqrt(at.Average(p => Math.Pow((p - centre).Length() - R, 2))) < .04 * R ? (centre, R) : null;
    }

    /// One picture of both: the iris up to <paramref name="rim"/> from the middle, darker toward its edge as the cornea's rim is, and the
    /// white beyond, less bright toward the back of the ball, where the lids shade it.
    internal static (int W, int H, byte[] Rgba) Draw(RgbaImage iris, RgbaImage? white, float rim)
    {
        int n = Math.Clamp(Math.Max(Math.Min(iris.W, iris.H) * 2, white?.W ?? 0), 256, 1024); var px = new byte[n * n * 4];
        static float Step(float a, float b, float t) { t = Math.Clamp((t - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
        Parallel.For(0, n, y =>
        {
            for (int x = 0; x < n; x++)
            {
                float u = (x + .5f) / n, v = (y + .5f) / n, r = new Vector2(u - .5f, v - .5f).Length(); int p = 4 * (y * n + x);
                float beyond = Step(rim * .95f, rim * 1.06f, r), back = Step(MathF.Max(rim, .3f), .5f, r), ring = 1 - .6f * Step(rim * .78f, rim, r), s = .5f / rim; Vector3 made = Vector3.Lerp(new(212, 203, 197), new(158, 138, 131), back);
                for (int c = 0; c < 3; c++)
                {
                    float o = white != null ? FileShading.At(white, u, v, c) : made[c], i = beyond < 1 ? FileShading.At(iris, Math.Clamp(.5f + (u - .5f) * s, 0, 1), Math.Clamp(.5f + (v - .5f) * s, 0, 1), c) * ring : 0;
                    px[p + c] = (byte)Math.Clamp(MathF.Round(i + (o - i) * beyond), 0, 255);
                }
                px[p + 3] = 255;
            }
        });
        return (n, n, px);
    }
}
