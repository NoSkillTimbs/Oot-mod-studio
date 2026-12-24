using System.Numerics;

namespace OotModStudio.Gameplay;

/// What one picture says about one unit of the model. <paramref name="Colour"/> (wrong colour only): how the part's
/// colour is off, in words.
public sealed record PictureIssue(FindingKind Kind, int Mesh, string Where, string Colour = "", bool Redder = false);

/// One picture held against the model. <paramref name="Judged"/>: the parts and regions that could be seen well enough.
public sealed record PictureVerdict(ModelView View, float Score, IReadOnlyList<PictureIssue> Issues, IReadOnlyCollection<(int Mesh, string Where)> Judged);

/// Holds a picture of the game against the model in the same pose. It finds where the model is by its outline, then
/// compares each part's colour with the rest of the model's. When the model can't be found for certain it says nothing.
///
/// Where the limits come from (none is fitted to a recording):
/// - The place: the score is the share of the model's outline that lies on edges of the picture, less what a busy
///   picture gives to any outline laid anywhere (0: as good as chance, 1: all of it). It is lowered, at most by
///   half, for the share of the model whose colours don't fit there. The best of a million places in a busy scene without the
///   model reaches two thirds, so a little more is asked for, and nothing at another angle or place may come close.
/// - The colour: the scene's light multiplies every part alike, except that the sun is warm and the sky blue. A part
///   wholly in the sun (1, 0.9, 0.7) beside one wholly in the sky's light (0.5, 0.7, 1) differs by a factor of 1.6 in red against green
///   (0.44 in logarithms) and of 1.8 in green against blue (0.6). The limits lie half as much again beyond those.
/// - Shine: any cloth, leather or skin throws back about 4% of the light uncoloured, and up to 10% seen at a slant. On a
///   dark part that is most of what is seen, so its colour may lie anywhere between its own and its own with 10% white.
/// - Brightness is never a finding: sun and shade alone make more than a factor of four.
public static class PictureCompare
{
    public const int Width = 320;
    /// The colours are compared on a finer picture than the place is searched on: small parts have few pixels.
    const int Fine = 1280;
    /// The place must be this much better than chance, and this much better than the best other place.
    public const float MatchScore = 0.7f, Apart = 0.06f;
    public const float RedGreen = 0.7f, GreenBlue = 0.95f;
    /// Fewer pixels than this of a part, away from its edges, aren't judged.
    public const int LeastPixels = 40;
    /// Light too weak or too strong to tell a colour by (linear).
    const float Dark = 0.004f, Bright = 0.85f, Floor = 0.004f;

    /// The picture made small: its colours in linear light, and where its edges run (four directions).
    sealed class Scene
    {
        public readonly int W, H;
        public readonly Vector3[] Colour;
        public readonly float[][] Near = new float[4][];
        public readonly float[] Chance = new float[4];

        public Scene(GameFrame f, int w, bool edges = true)
        {
            W = w; H = Math.Max(8, (int)MathF.Round(f.Height * (float)w / f.Width));
            Colour = new Vector3[W * H];
            var soft = new Vector3[W * H];   // as stored: edges are as the eye sees them
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int x0 = x * f.Width / W, x1 = Math.Max(x0 + 1, (x + 1) * f.Width / W), y0 = y * f.Height / H, y1 = Math.Max(y0 + 1, (y + 1) * f.Height / H);
                    Vector3 line = default, stored = default; int n = 0;
                    for (int v = y0; v < y1; v++)
                        for (int u = x0; u < x1; u++, n++)
                        {
                            int i = (v * f.Width + u) * 4;
                            line += new Vector3(Light.Linear(f.Bgra[i + 2]), Light.Linear(f.Bgra[i + 1]), Light.Linear(f.Bgra[i]));
                            stored += new Vector3(f.Bgra[i + 2], f.Bgra[i + 1], f.Bgra[i]) / 255f;
                        }
                    (Colour[y * W + x], soft[y * W + x]) = (line / n, stored / n);
                }
            if (!edges) return;
            var strength = new float[W * H]; var way = new byte[W * H];
            for (int y = 1; y < H - 1; y++)
                for (int x = 1; x < W - 1; x++) (strength[y * W + x], way[y * W + x]) = Slope(soft, W, y * W + x);
            // the strongest eighth of the picture counts as edges, whatever its contrast; flat pictures have fewer
            float limit = MathF.Max(0.04f, strength.Order().ElementAt(strength.Length * 7 / 8));
            for (int d = 0; d < 4; d++) Near[d] = new float[W * H];
            for (int y = 2; y < H - 2; y++)
                for (int x = 2; x < W - 2; x++)
                {
                    int i = y * W + x;
                    if (strength[i] < limit) continue;
                    // only the ridge of an edge
                    int step = way[i] switch { 0 => 1, 1 => W + 1, 2 => W, _ => W - 1 };
                    if (strength[i - step] > strength[i] || strength[i + step] > strength[i]) continue;
                    foreach (var (d, much) in new[] { ((int)way[i], 1f), ((way[i] + 1) % 4, 0.5f), ((way[i] + 3) % 4, 0.5f) })
                        for (int v = -2; v <= 2; v++)
                            for (int u = -2; u <= 2; u++)
                            {
                                float worth = much * (u * u + v * v) switch { <= 2 => 1f, <= 5 => 0.5f, _ => 0f };
                                ref float at = ref Near[d][i + v * W + u];
                                at = MathF.Max(at, worth);
                            }
                }
            for (int d = 0; d < 4; d++)
            {
                Chance[d] = Near[d].Average();
                // with room round it, so that an outline that hangs over the picture's side needs no asking
                _wide[d] = new float[(W + 2 * Room) * (H + 2 * Room)];
                for (int y = 0; y < H; y++) Array.Copy(Near[d], y * W, _wide[d], (y + Room) * (W + 2 * Room) + Room, W);
            }
        }
        const int Room = 400;
        readonly float[][] _wide = new float[4][];

        /// Lays one outline over the whole picture at one size: the best score and where. A place where the first third
        /// of the points finds nearly nothing isn't gone through to the end.
        public (float Score, float X, float Y) Everywhere(List<(float X, float Y, int Way)> points, float scale)
        {
            int wide = W + 2 * Room, first = points.Count / 3;
            var off = new int[points.Count]; var on = new float[points.Count][];
            float chance = 0, chanceFirst = 0;
            // every third point first: a third of the outline from all round it
            var order = Enumerable.Range(0, off.Length).OrderBy(k => k % 3).Select(k => points[k]).ToArray();
            for (int k = 0; k < off.Length; k++)
            {
                var (px, py, d) = order[k];
                int dx = Math.Clamp((int)MathF.Round(px * scale), -Room, Room), dy = Math.Clamp((int)MathF.Round(py * scale), -Room, Room);
                (off[k], on[k]) = (dy * wide + dx, _wide[d]);
                chance += Chance[d];
                if (k < first) chanceFirst += Chance[d];
            }
            float enough = chanceFirst + 0.2f * (first - chanceFirst);
            (float, float, float) best = default;
            for (int y = (int)(H * 0.15f); y < H * 0.9f; y += 3)
                for (int x = (int)(W * 0.15f); x < W * 0.85f; x += 3)
                {
                    int at = (y + Room) * wide + x + Room;
                    float got = 0;
                    int k = 0;
                    for (; k < first; k++) got += on[k][at + off[k]];
                    if (got < enough) continue;
                    for (; k < off.Length; k++) got += on[k][at + off[k]];
                    if ((got - chance) / (off.Length - chance) is var s && s > best.Item1) best = (s, x, y);
                }
            return best;
        }

        /// How well outline points lie on the edges: 0 as by chance, 1 all of them.
        public float Score(List<(float X, float Y, int Way)> points, float scale, float midX, float midY)
        {
            float got = 0, chance = 0;
            foreach (var (px, py, d) in points)
            {
                int x = (int)MathF.Floor(midX + px * scale), y = (int)MathF.Floor(midY + py * scale);
                chance += Chance[d];
                if (x >= 0 && y >= 0 && x < W && y < H) got += Near[d][y * W + x];
            }
            return points.Count < 20 ? 0 : (got - chance) / (points.Count - chance);
        }
    }

    /// The strongest slope of the three colours at a pixel, and which way it goes (0: across, 1, 2: down, 3).
    static (float Strength, byte Way) Slope(Vector3[] c, int w, int i)
    {
        var dx = (c[i + 1] - c[i - 1]) * 2 + c[i + 1 - w] - c[i - 1 - w] + c[i + 1 + w] - c[i - 1 + w];
        var dy = (c[i + w] - c[i - w]) * 2 + c[i + w - 1] - c[i - w - 1] + c[i + w + 1] - c[i - w + 1];
        float best = 0, bx = 0, by = 0;
        for (int k = 0; k < 3; k++)
        {
            float s = dx[k] * dx[k] + dy[k] * dy[k];
            if (s > best) (best, bx, by) = (s, dx[k], dy[k]);
        }
        return (MathF.Sqrt(best) / 8, Way(bx, by));
    }

    static byte Way(float x, float y) => (byte)((int)MathF.Round(MathF.Atan2(y, x) / (MathF.PI / 4) + 8) % 4);

    /// The outline of a drawing (and the borders between clearly different colours in it), seen from the model's middle.
    static List<(float X, float Y, int Way)> Outline(ModelDrawing.Drawn d, float midX, float midY, int most)
    {
        int w = d.Width, h = d.Height;
        var body = new Vector3[w * h];
        var tone = new Vector3[w * h];
        for (int i = 0; i < body.Length; i++)
            if (d.Unit[i] != -1) (body[i], tone[i]) = (Vector3.One, Vector3.SquareRoot(d.Colour[i]));
        var all = new List<(float, float, int)>();
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                if (d.Unit[i] == -1) continue;
                bool edge = d.Unit[i - 1] == -1 || d.Unit[i + 1] == -1 || d.Unit[i - w] == -1 || d.Unit[i + w] == -1;
                var (strength, way) = Slope(edge ? body : tone, w, i);
                if (edge || strength > 0.12f && d.Unit[i - 1] != -1 && Math.Max(d.Unit[i + 1], Math.Max(d.Unit[i - w], d.Unit[i + w])) != -1) all.Add((x + 0.5f - midX, y + 0.5f - midY, way));
            }
        if (all.Count <= most) return all;
        return [.. Enumerable.Range(0, most).Select(k => all[(int)((long)k * all.Count / most)])];
    }

    /// Finds the model in the picture and compares; null when it can't be found for certain, or the picture is stopped.
    /// The model must already stand in the pose the picture was taken in.
    public static PictureVerdict? Compare(ModelDrawing model, GameFrame frame, CancellationToken stop = default) => Compare(model, frame, out _, stop);

    /// <paramref name="best"/>: the best place, whether it was good enough or not (for the tests' lists).
    internal static PictureVerdict? Compare(ModelDrawing model, GameFrame frame, out (ModelView View, float Score, float Other)? best, CancellationToken stop = default)
    {
        best = null;
        if (model.Units.Count == 0 || frame.Width < Width) return null;
        var scene = new Scene(frame, Width);
        best = Search(model, scene, stop);
        return best is var (view, score, other) && score >= MatchScore && score - other >= Apart ? Judge(model, new Scene(frame, Math.Min(Fine, frame.Width), edges: false), view, score) : null;
    }

    static (ModelView View, float Score, float Other)? Search(ModelDrawing model, Scene scene, CancellationToken stop)
    {
        // first every direction and size, coarsely: the outline is drawn once and laid over the picture everywhere
        var found = new List<(ModelView View, float Score)>();
        int w = scene.W, h = scene.H;
        const int Turns = 24;
        foreach (float pitch in new[] { -0.1f, 0.2f, 0.5f })
            for (int turn = 0; turn < Turns; turn++)
            {
                if (stop.IsCancellationRequested) return null;
                float yaw = turn * MathF.Tau / Turns;
                const float Base = 0.5f;
                var outline = Outline(model.Draw(new(yaw, pitch, Base, 0, 0), w, h), w / 2f, h / 2f, 90);
                if (outline.Count < 20) continue;
                // from a figure a quarter of the picture high to one that fills it
                for (float size = 0.25f; size < 1.05f; size *= 1.12f)
                    if (scene.Everywhere(outline, size / Base) is var (s, x, y) && s > 0) found.Add((new(yaw, pitch, size, (x - w / 2f) / h, (y - h / 2f) / h), s));
            }
        // then the best few, each drawn again as it is moved about
        var tried = new List<(ModelView View, float Score)>();
        foreach (var f in found.OrderByDescending(f => f.Score))
        {
            if (stop.IsCancellationRequested) return null;
            if (tried.Count >= 14) break;
            if (tried.Any(t => !Elsewhere(t.View, f.View, 0.3f))) continue;
            tried.Add(f);
        }
        // an outline alone is found by chance in a busy picture: the parts' colours must fit there too
        (ModelView View, float Score) WithColour((ModelView View, float Score) t) => (t.View, t.Score * (0.5f + 0.5f * Agreement(model, scene, t.View)));
        // the best to the end, and the two best others too, so that the comparison between them is fair
        tried = [.. tried.Select(WithColour).OrderByDescending(t => t.Score).Take(7).Select(t => WithColour(Refine(model, scene, t.View, stop, 1, 0.4f))).OrderByDescending(t => t.Score)];
        if (stop.IsCancellationRequested || tried.Count == 0) return null;
        var top = WithColour(Refine(model, scene, tried[0].View, stop, 0.5f, 0.1f));
        float other = 0;
        foreach (var t in tried.Skip(1).Where(t => Elsewhere(t.View, tried[0].View, 0.45f)).Take(2))
        {
            var o = WithColour(Refine(model, scene, t.View, stop, 0.5f, 0.1f));
            if (!Elsewhere(o.View, top.View, 0.45f)) { if (o.Score > top.Score) top = o; continue; }
            if (o.Score > top.Score) (top, o) = (o, top);
            other = MathF.Max(other, o.Score);
        }
        return stop.IsCancellationRequested ? null : (top.View, top.Score, other);
    }

    /// How much of the model, by area, has its own colours at this place, once one light for all of it is allowed for.
    static float Agreement(ModelDrawing model, Scene scene, ModelView view)
    {
        var d = model.Draw(view, scene.W, scene.H);
        var sums = new Dictionary<int, (Vector3 Seen, Vector3 Own, int Area)>();
        for (int i = 0; i < d.Unit.Length; i++)
            if (d.Unit[i] is var u and >= 0)
            {
                int m = model.Units[u].Mesh;
                var s = sums.GetValueOrDefault(m);
                sums[m] = (s.Seen + scene.Colour[i], s.Own + d.Colour[i], s.Area + 1);
            }
        var parts = sums.Values.Where(p => p.Area >= 10).Select(p => new Part(p.Seen / p.Area, p.Own / p.Area, p.Area)).ToList();
        if (parts.Count < 3) return 0;
        var light = Middle([.. parts.Select(p => (p.Shift(0.03f), p.Area))]);
        // brightness counts too here: lit parts beside each other differ by less than a factor of four
        var off = parts.Where(p => Off(Differs(p.Seen, p.Own, light)) || p.Shift(0.03f) - light is var s && MathF.Abs((s.X + s.Y + s.Z) / 3) >= 1.4f).Select(p => p.Area).ToList();
        // one part that doesn't fit is what is looked for: it doesn't speak against the place
        float all = parts.Sum(p => p.Area), wrong = off.Sum();
        if (off.Count > 0 && parts.Count - off.Count >= 3 && off.Max() < all * 0.4f) (wrong, all) = (wrong - off.Max(), all - off.Max());
        return 1 - wrong / all;
    }

    static bool Elsewhere(ModelView a, ModelView b, float turn)
    {
        float yaw = MathF.Abs(MathF.IEEERemainder(a.Yaw - b.Yaw, MathF.Tau)), far = MathF.Max(MathF.Abs(a.X - b.X), MathF.Abs(a.Y - b.Y));
        return yaw > turn || MathF.Abs(a.Pitch - b.Pitch) > turn || far > 0.12f || MathF.Abs(MathF.Log(a.Size / b.Size)) > 0.2f;
    }

    static (ModelView View, float Score) Refine(ModelDrawing model, Scene scene, ModelView v, CancellationToken stop, float from, float to)
    {
        float Score(ModelView at)
        {
            if (at.Size is < 0.22f or > 1.3f || MathF.Abs(at.Pitch) > 1.2f) return 0;
            float mx = scene.W / 2f + at.X * scene.H, my = scene.H / 2f + at.Y * scene.H;
            return scene.Score(Outline(model.Draw(at, scene.W, scene.H), mx, my, 400), 1, mx, my);
        }
        float best = Score(v);
        for (float step = from; step > to && !stop.IsCancellationRequested; step /= 2)
            for (int round = 0; round < 2; round++)
            {
                bool better = false;
                foreach (var next in new Func<float, ModelView>[] { s => v with { X = v.X + 0.012f * s }, s => v with { Y = v.Y + 0.012f * s }, s => v with { Size = v.Size * (1 + 0.05f * s) },
                    s => v with { Yaw = v.Yaw + 0.12f * s }, s => v with { Pitch = v.Pitch + 0.12f * s } })
                    foreach (float way in new[] { step, -step })
                        if (next(way) is var there && Score(there) is var s && s > best + 1e-4f) { (best, v, better) = (s, there, true); break; }
                if (!better) break;
            }
        return (v, best);
    }

    // ------------------------------------------------------------------ the parts' colours

    /// The shine to allow for, from none to the most.
    static readonly float[] Shine = [0, 0.03f, 0.1f];
    static Vector3 With(Vector3 own, float shine) => own + new Vector3(shine);

    static Vector3 Log(Vector3 c) => new(MathF.Log(c.X + Floor), MathF.Log(c.Y + Floor), MathF.Log(c.Z + Floor));
    /// Red against green, green against blue: what is left of a colour when its brightness is taken away.
    static Vector2 Hue(Vector3 log) => new(log.X - log.Y, log.Y - log.Z);
    static bool Off(Vector2 hue) => MathF.Abs(hue.X) > RedGreen || MathF.Abs(hue.Y) > GreenBlue;

    static PictureVerdict Judge(ModelDrawing model, Scene scene, ModelView view, float score)
    {
        int w = scene.W, h = scene.H;
        var d = model.Draw(view, w, h);
        // a unit's own pixels, away from anything else: the fit is good to about that
        var pixels = model.Units.Select(_ => new List<int>()).ToArray();
        for (int y = 3; y < h - 3; y++)
            for (int x = 3; x < w - 3; x++)
            {
                int i = y * w + x, u = d.Unit[i];
                if (u < 0) continue;
                int mesh = model.Units[u].Mesh;
                bool inside = true;
                foreach (int n in (ReadOnlySpan<int>)[i - 2, i + 2, i - 2 * w, i + 2 * w, i - 2 * w - 2, i + 2 * w + 2, i - 2 * w + 2, i + 2 * w - 2])
                    if (d.Unit[n] is var o && (o < 0 || o != u && model.Units[o].Mesh != mesh)) { inside = false; break; }
                if (inside && d.Unit[i - 3] != -1 && d.Unit[i + 3] != -1 && d.Unit[i - 3 * w] != -1 && d.Unit[i + 3 * w] != -1) pixels[u].Add(i);
            }
        // each part (all its regions together): its colour in the picture and its own
        var parts = new Dictionary<int, Part>();
        foreach (var g in Enumerable.Range(0, pixels.Length).GroupBy(u => model.Units[u].Mesh))
        {
            var at = g.SelectMany(u => pixels[u]).ToList();
            if (at.Count < LeastPixels) continue;
            Vector3 seen = default, own = default;
            foreach (int i in at) { seen += scene.Colour[i]; own += d.Colour[i]; }
            (seen, own) = (seen / at.Count, own / at.Count);
            if (seen.Y * 0.7f + seen.X * 0.2f + seen.Z * 0.1f > Dark && MathF.Max(seen.X, MathF.Max(seen.Y, seen.Z)) < Bright) parts[g.Key] = new(seen, own, at.Count);
        }
        var issues = new List<PictureIssue>();
        var judged = new HashSet<(int, string)>();
        foreach (var (mesh, part) in parts)
        {
            // the scene's light, from the other parts: they must cover as much as this one and agree with each other
            var rest = parts.Where(p => p.Key != mesh).Select(p => p.Value).ToList();
            int area = rest.Sum(p => p.Area);
            if (rest.Count < 2 || area < part.Area) continue;
            var light = Middle([.. rest.Select(p => (p.Shift(0.03f), p.Area))]);
            var agree = rest.Where(p => !Off(Differs(p.Seen, p.Own, light) * 1.4f)).ToList();
            if (agree.Count < 2 || agree.Sum(p => p.Area) < area * 0.75f) continue;

            // what the shield or sword may cover is good enough to know the light by, not to call a part wrong
            var missing = false;
            var clean = Enumerable.Range(0, pixels.Length).Where(u => model.Units[u].Mesh == mesh).Select(u => (Units: (int[])[u], At: pixels[u].Where(i => !d.Covered[i]).ToList())).Where(u => u.At.Count > 0).OrderByDescending(u => u.At.Count).ToList();
            // a small part that lies across two regions (a neck) is judged whole
            var units = clean.Where(u => u.At.Count >= LeastPixels).ToList();
            if (units.Count == 0 && clean.Sum(u => u.At.Count) >= LeastPixels) units = [([.. clean.SelectMany(u => u.Units)], clean.SelectMany(u => u.At).ToList())];
            foreach (var (us, at) in units)
            {
                string where = model.Units[us[0]].Where;
                judged.Add((mesh, where));
                if (!Missing(model, scene, view, d, us, at, light)) continue;
                missing = true;
                issues.Add(new(FindingKind.MissingArea, mesh, where));
            }
            if (missing || units.Count == 0) continue;
            var mine = units.SelectMany(u => u.At).ToList();
            Vector3 seen = default, own = default;
            foreach (int i in mine) { seen += scene.Colour[i]; own += d.Colour[i]; }
            var hue = Differs(seen / mine.Count, own / mine.Count, light);
            if (!Off(hue)) continue;
            // all of it, not a splash of something in front
            if (mine.Count(i => Differs(scene.Colour[i], d.Colour[i], light) is var p && Off(p * 1.2f) && Vector2.Dot(p, hue) > 0) < mine.Count * 0.7f) continue;
            bool red = hue.X > RedGreen;
            string words = red ? "redder" : hue.X < -RedGreen ? "greener" : hue.Y > 0 ? "yellower" : "bluer";
            issues.Add(new(FindingKind.WrongColour, mesh, model.Units[units[0].Units[0]].Where, words, red));
        }
        return new(view, score, issues, judged);
    }

    /// A part's colour in the picture and its own, and how many pixels it has.
    readonly record struct Part(Vector3 Seen, Vector3 Own, int Area) { public Vector3 Shift(float shine) => Log(Seen) - Log(With(Own, shine)); }

    /// How far a colour's hue is from its own under this light, with the shine that suits it best.
    static Vector2 Differs(Vector3 seen, Vector3 own, Vector3 light)
    {
        Vector2 best = default; float least = float.MaxValue;
        foreach (float shine in Shine)
            if (Hue(Log(seen) - Log(With(own, shine)) - light) is var h && MathF.Max(MathF.Abs(h.X) / RedGreen, MathF.Abs(h.Y) / GreenBlue) is var far && far < least) (best, least) = (h, far);
        return best;
    }

    /// The middle shift of several parts, each counted by its area, colour by colour.
    static Vector3 Middle(List<(Vector3 Shift, int Area)> parts)
    {
        float Of(Func<Vector3, float> channel)
        {
            int half = parts.Sum(p => p.Area) / 2, sum = 0;
            foreach (var p in parts.OrderBy(p => channel(p.Shift))) if ((sum += p.Area) > half) return channel(p.Shift);
            return 0;
        }
        return new(Of(v => v.X), Of(v => v.Y), Of(v => v.Z));
    }

    /// Whether some units aren't there in the picture: their place doesn't have their colour, and does have the colour of what
    /// lies behind them (another part, or the scene right beside the model).
    static bool Missing(ModelDrawing model, Scene scene, ModelView view, ModelDrawing.Drawn d, int[] units, List<int> pixels, Vector3 light)
    {
        // fits: their hue under the scene's light, and no more than sun and shade away in brightness
        bool Like(Vector3 seen, Vector3 own) => !Off(Differs(seen, own, light)) && Log(seen) - Log(With(own, 0.03f)) - light is var s && MathF.Abs((s.X + s.Y + s.Z) / 3) < 1.6f;
        // it may also be just beside: a thin part a few pixels off its place is there all the same, but
        // then half of it has to fit (what borders on a hole fits a little as well)
        const int Beside = 4;
        foreach (int shift in (ReadOnlySpan<int>)[0, -Beside, Beside, -Beside * scene.W, Beside * scene.W])
            if (pixels.Count(i => i + shift >= 0 && i + shift < scene.Colour.Length && Like(scene.Colour[i + shift], d.Colour[i])) > pixels.Count * (shift == 0 ? 0.35f : 0.5f)) return false;
        var behind = model.Draw(view, scene.W, scene.H, without: units);
        // the scene beside the model, near them
        int w = scene.W, h = scene.H;
        int x0 = pixels.Min(i => i % w) - 24, x1 = pixels.Max(i => i % w) + 24, y0 = pixels.Min(i => i / w) - 24, y1 = pixels.Max(i => i / w) + 24;
        var beside = new List<Vector3>();
        for (int y = Math.Max(2, y0); y <= Math.Min(h - 3, y1); y += 2)
            for (int x = Math.Max(2, x0); x <= Math.Min(w - 3, x1); x += 2)
                if (d.Unit[y * w + x] == -1 && d.Unit[y * w + x - 2] == -1 && d.Unit[y * w + x + 2] == -1) beside.Add(Log(scene.Colour[y * w + x]));
        int through = 0;
        foreach (int i in pixels)
        {
            var seen = scene.Colour[i];
            // (what is drawn behind may be a surface the game leaves out as well: the scene counts there too)
            if (behind.Unit[i] >= 0 && Like(seen, behind.Colour[i])) through++;
            else { var s = Log(seen); if (beside.Any(b => Vector3.Abs(b - s) is var a && MathF.Max(a.X, MathF.Max(a.Y, a.Z)) < 0.25f)) through++; }
        }
        return through >= pixels.Count * 0.85f;
    }
}
