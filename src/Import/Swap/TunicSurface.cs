using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// The colours of her clothes as they lie on her body: texels of her clothing textures sampled over the model's surface
/// (bind pose, LOD 0), each with the area it covers. What a tunic's recolour changes on her is measured on these
/// (<see cref="StrengthFor"/>): a texture's unused corners and a button's texels count for what they cover.
public sealed class TunicSurface
{
    /// One sampled texel: its texture, its colour and the share of her whole surface it stands for.
    public readonly record struct Sample(string Texture, byte R, byte G, byte B, float Area);

    public required IReadOnlyList<Sample> Samples { get; init; }
    /// Each texture's main hue (null: a grey one) and mean saturation, over the whole image.
    public required IReadOnlyDictionary<string, (double? Hue, double Saturation)> Colours { get; init; }

    readonly Dictionary<(double, double), PlayerTunics.DyeStrength?> _strength = [];

    /// The usual recolour is enough when this share of her clothes changes clearly...
    const double Shows = 0.25;
    /// ...and no more than this share is left in another hue.
    const double Strays = 0.25;
    /// ...and the change covers at least this share of her whole surface.
    const double Covers = 0.06;
    /// What a stronger dye must reach.
    const double Wanted = 0.5;
    /// The Goron and Zora tunics' hues: a character whose clothes hardly show one of them is dyed for the other too
    /// (unless that shows well by itself), and so is one whose clothes stay in two hues in either, so the two looks match.
    static readonly double[] Pair = [11, 220];

    /// How strongly her clothes are dyed for a tunic of this colour: null = the usual recolour shows well; else the
    /// gentlest of <see cref="PlayerTunics.Dyes"/> that does, or the one that shows most.
    public PlayerTunics.DyeStrength? StrengthFor(double hue, double saturation)
    {
        lock (_strength)
        {
            if (_strength.TryGetValue((hue, saturation), out var known)) return known;
            Change Usual(double to) => Measure((t, row) => PlayerTunics.RecolourAs(row, Colours[t].Hue ?? to, Colours[t].Saturation, to, saturation), to);
            bool Weak(Change c) => c.Seen < Shows || c.Seen * Samples.Sum(s => s.Area) < Covers;
            var usual = Usual(hue);
            PlayerTunics.DyeStrength? pick = null;
            if (Weak(usual) || usual.Off > Strays || Pair.Any(h => Usual(h) is var other && (other.Off > Strays || (usual.Seen < Wanted && Weak(other)))))
            {
                double best = -1;
                foreach (var d in PlayerTunics.Dyes)
                {
                    double seen = Measure((t, row) => PlayerTunics.Dye(row, d, Colours[t].Hue ?? hue, Colours[t].Saturation, hue, saturation), hue).Seen;
                    if (seen > best) (best, pick) = (seen, d);
                    if (seen >= Wanted) break;
                }
            }
            return _strength[(hue, saturation)] = pick;
        }
    }

    /// Her clothes are mostly the Goron tunic's red or the Zora tunic's blue already. Red is the narrower: brown leather isn't it.
    public bool LooksLikeATunic
    {
        get
        {
            double Share(double hue, double within, double chroma) => Samples.Where(s =>
            {
                var (_, a, b) = Lab(s.R, s.G, s.B);
                return Math.Sqrt(a * a + b * b) >= chroma && Apart(PlayerTunics.HueOf(s.R, s.G, s.B), hue) <= within;
            }).Sum(s => (double)s.Area) / Samples.Sum(s => (double)s.Area);
            return Share(5, 15, 28) > 0.5 || Share(220, 30, 18) > 0.5;
        }
    }

    /// How her clothes changed under a recolour.
    /// <param name="Seen">share of her clothes whose colour changed clearly (over <see cref="Clear"/>)</param>
    /// <param name="Off">share of her clothes left in a colour that isn't the tunic's (a clear colour over <see cref="OffHue"/> from its hue)</param>
    public readonly record struct Change(double Seen, double Off);

    /// A colour difference (CIE76) seen at a glance on a moving character.
    public const double Clear = 20;
    public const double OffHue = 18;

    /// Samples <paramref name="textures"/> (name to its pixels) over the parts of <paramref name="model"/> that draw them
    /// as their base colour; null when nothing does.
    public static TunicSurface? Of(PreviewModel model, IReadOnlyDictionary<string, (int W, int H, byte[] Rgba)> textures)
    {
        var bins = new Dictionary<(string, int), float>();
        double all = 0;
        foreach (var mesh in model.Meshes)
        {
            string? name = mesh.Material >= 0 && mesh.Material < model.Materials.Count ? model.Materials[mesh.Material].Albedo : null;
            var tex = name != null && textures.TryGetValue(name, out var t) ? t : default;
            for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                uint a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                float area = Vector3.Cross(mesh.Positions[b] - mesh.Positions[a], mesh.Positions[c] - mesh.Positions[a]).Length() / 2;
                all += area;
                if (tex.Rgba == null || mesh.Uv0.Length <= Math.Max(a, Math.Max(b, c))) continue;
                // the middle and three points half way to the corners
                var m = (mesh.Uv0[a] + mesh.Uv0[b] + mesh.Uv0[c]) / 3;
                foreach (var uv in new[] { m, (m + mesh.Uv0[a]) / 2, (m + mesh.Uv0[b]) / 2, (m + mesh.Uv0[c]) / 2 })
                {
                    int x = Wrap(uv.X, tex.W), y = Wrap(uv.Y, tex.H), p = (y * tex.W + x) * 4;
                    var key = (name!, tex.Rgba[p] >> 2 << 12 | tex.Rgba[p + 1] >> 2 << 6 | tex.Rgba[p + 2] >> 2);
                    bins[key] = bins.GetValueOrDefault(key) + area / 4;
                }
            }
        }
        if (bins.Count == 0 || all <= 0) return null;
        return new TunicSurface
        {
            Colours = textures.ToDictionary(t => t.Key, t => (PlayerTunics.MainHue(t.Value.Rgba), PlayerTunics.MeanSaturation(t.Value.Rgba)), StringComparer.Ordinal),
            Samples = bins.OrderBy(b => b.Key.Item1, StringComparer.Ordinal).ThenBy(b => b.Key.Item2)
                          .Select(b => new Sample(b.Key.Item1, (byte)((b.Key.Item2 >> 12) * 4 + 2), (byte)((b.Key.Item2 >> 6 & 63) * 4 + 2), (byte)((b.Key.Item2 & 63) * 4 + 2), (float)(b.Value / all))).ToList(),
        };
    }

    /// Where a texture draws what the bones <paramref name="bone"/> names move: one value per pixel (0..1, from the
    /// vertices' weights, so it fades where they do), a few pixels wider than the parts' edges. Null when less than
    /// <paramref name="atLeast"/> of what the texture draws is moved by them.
    public static float[]? Region(PreviewModel model, string texture, int w, int h, Func<string, bool> bone, double atLeast)
    {
        var mine = model.Bones.Select(b => bone(b.Name)).ToArray();
        var map = new float[w * h];
        Array.Fill(map, -1);
        double all = 0, part = 0;
        foreach (var mesh in model.Meshes)
        {
            if (mesh.Material < 0 || mesh.Material >= model.Materials.Count || model.Materials[mesh.Material].Albedo != texture) continue;
            float Weight(uint v)
            {
                float f = 0;
                for (int i = 0; i < mesh.Influences; i++) { int b = mesh.Bones[v * mesh.Influences + i]; if (b >= 0 && b < mine.Length && mine[b]) f += mesh.Weights[v * mesh.Influences + i]; }
                return Math.Clamp(f, 0, 1);
            }
            for (int i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                uint a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                float fa = Weight(a), fb = Weight(b), fc = Weight(c);
                double area = Vector3.Cross(mesh.Positions[b] - mesh.Positions[a], mesh.Positions[c] - mesh.Positions[a]).Length();
                all += area; part += area * (fa + fb + fc) / 3;
                var size = new Vector2(w, h);
                Fill(mesh.Uv0[a] * size, mesh.Uv0[b] * size, mesh.Uv0[c] * size, fa, fb, fc);
            }
        }
        if (all <= 0 || part / all < atLeast) return null;
        // the gaps round the parts take their neighbours' value (texture filtering reads past the edges)
        for (int pass = 0; pass < 6; pass++)
        {
            var from = (float[])map.Clone();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (from[y * w + x] >= 0) continue;
                    float best = -1;
                    for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                        if (x + dx >= 0 && x + dx < w && y + dy >= 0 && y + dy < h) best = Math.Max(best, from[(y + dy) * w + x + dx]);
                    map[y * w + x] = best;
                }
        }
        for (int i = 0; i < map.Length; i++) map[i] = Math.Max(0, map[i]);
        return map;

        void Fill(Vector2 p, Vector2 q, Vector2 r, float fp, float fq, float fr)
        {
            float d = (q.Y - r.Y) * (p.X - r.X) + (r.X - q.X) * (p.Y - r.Y);
            if (Math.Abs(d) < 1e-9f || !float.IsFinite(d)) return;
            int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(p.X, MathF.Min(q.X, r.X)))), x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(p.X, MathF.Max(q.X, r.X))));
            int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(p.Y, MathF.Min(q.Y, r.Y)))), y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(p.Y, MathF.Max(q.Y, r.Y))));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float u = ((q.Y - r.Y) * (px - r.X) + (r.X - q.X) * (py - r.Y)) / d, v = ((r.Y - p.Y) * (px - r.X) + (p.X - r.X) * (py - r.Y)) / d, t = 1 - u - v;
                    if (u < -0.001f || v < -0.001f || t < -0.001f) continue;
                    float f = u * fp + v * fq + t * fr;
                    // a pixel two parts share keeps the lower value: a face's pixel is never the fin's
                    ref float at = ref map[y * w + x];
                    at = at < 0 ? f : Math.Min(at, f);
                }
        }
    }

    static int Wrap(float u, int n) { if (!float.IsFinite(u)) return 0; u -= MathF.Floor(u); return Math.Clamp((int)(u * n), 0, n - 1); }

    /// The samples as an image of one row (a recolour's input), for one texture.
    public byte[] Row(string texture)
    {
        var l = Samples.Where(s => s.Texture == texture).ToList();
        var o = new byte[l.Count * 4];
        for (int i = 0; i < l.Count; i++) { o[i * 4] = l[i].R; o[i * 4 + 1] = l[i].G; o[i * 4 + 2] = l[i].B; o[i * 4 + 3] = 255; }
        return o;
    }

    /// The change from her own colours to <paramref name="recoloured"/> (a texture's row to its new colours), for a tunic of <paramref name="hue"/>.
    public Change Measure(Func<string, byte[], byte[]> recoloured, double hue)
    {
        double all = 0, seen = 0, off = 0;
        foreach (var g in Samples.GroupBy(s => s.Texture))
        {
            var l = g.ToList();
            var from = Row(g.Key);
            var to = recoloured(g.Key, from);
            for (int i = 0; i < l.Count; i++)
            {
                var (l0, a0, b0) = Lab(from[i * 4], from[i * 4 + 1], from[i * 4 + 2]);
                var (l1, a1, b1) = Lab(to[i * 4], to[i * 4 + 1], to[i * 4 + 2]);
                all += l[i].Area;
                if (Math.Sqrt((l1 - l0) * (l1 - l0) + (a1 - a0) * (a1 - a0) + (b1 - b0) * (b1 - b0)) >= Clear) seen += l[i].Area;
                if (Math.Sqrt(a1 * a1 + b1 * b1) >= 18 && Apart(PlayerTunics.HueOf(to[i * 4], to[i * 4 + 1], to[i * 4 + 2]), hue) > OffHue) off += l[i].Area;
            }
        }
        return all > 0 ? new(seen / all, off / all) : default;
    }

    static double Apart(double a, double b) => Math.Abs((a - b + 540) % 360 - 180);

    /// CIE L*a*b* (D65) of an sRGB colour.
    internal static (double L, double A, double B) Lab(byte r8, byte g8, byte b8)
    {
        static double Lin(byte c) { double x = c / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
        double r = Lin(r8), g = Lin(g8), b = Lin(b8);
        double x = F((0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.95047), y = F(0.2126 * r + 0.7152 * g + 0.0722 * b), z = F((0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.08883);
        return (116 * y - 16, 500 * (x - y), 200 * (y - z));
    }
}
