using System.Numerics;

namespace OotModStudio.Import.Materials;

/// Where to cut hair made of many soft cards. The file's own program blends them: faint layers add up to dense hair. A cut drops
/// each layer fainter than itself, so at the usual half the scalp showed. Only for parts measured to be such hair: soft on a real
/// share of what they show, and several cards over each other. Everything else (hard-edged sheets, a brow, a lash, lace, solid
/// hair) keeps the cut it had.
public static class StrandCut
{
    /// The bounds of the measured cut: below, whole cards show their outline; above, strands lose their ends.
    public const float LeastCut = 0.15f, MostCut = 0.5f;
    /// Fainter than this (of 255) a place shows nothing; between the two it is soft.
    const int Faint = 26, Full = 229;
    /// What makes strands, measured over 804 downloads: the soft share of what the parts show, the cards over each other where they
    /// show anything, and enough triangles. A simple model's blurred small picture is soft too, on a few hundred of them; brows,
    /// frayed hems, glasses and wings lie less than two and a half deep.
    public const float SoftShare = 0.1f, LeastLayers = 2.5f;
    public const int LeastTriangles = 1000;
    /// Strands have gaps and full places: 79% of the finest fur's sheet is soft. A sheet soft nearly all over (94%, a cartoon
    /// animal's coat) holds something else, how long its fur is.
    public const float MostSoft = 0.9f;
    const double Lost = 2;

    /// The cut for these parts, or null where they aren't soft layered hair (the cheap looks come first).
    /// <paramref name="behind"/>: the solid parts, which hide what lies behind them.
    public static float? For(RgbaImage sheet, IReadOnlyList<MeshData> parts, Func<IReadOnlyList<MeshData>> behind)
    {
        if (parts.Sum(p => p.TriangleCount) < LeastTriangles || SoftTexels(sheet) is < 0.02f or > MostSoft || Soft(sheet, parts) < SoftShare) return null;
        var (cut, layers) = Measure(sheet, parts, behind()); return layers >= LeastLayers ? cut : null;
    }

    /// The soft share of the texels that show at all.
    internal static float SoftTexels(RgbaImage sheet)
    {
        long soft = 0, shown = 0; for (int i = 3; i < sheet.Rgba.Length; i += 4) if (sheet.Rgba[i] >= Faint) { shown++; if (sheet.Rgba[i] <= Full) soft++; }
        return shown > 0 ? soft / (float)shown : 0;
    }

    /// The soft share of the surface the parts show with it.
    internal static float Soft(RgbaImage sheet, IReadOnlyList<MeshData> parts)
    {
        const int K = 5; double soft = 0, shown = 0;
        foreach (var m in parts.Where(m => m.Uv0.Length == m.VertexCount))
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                uint a = m.Indices[t], b = m.Indices[t + 1], c = m.Indices[t + 2]; float area = Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]).Length(); if (!(area > 0)) continue;
                for (int i = 0; i < K; i++) for (int j = 0; j < K - i; j++)
                {
                    float u = (i + 1 / 3f) / K, v = (j + 1 / 3f) / K; var uv = m.Uv0[a] * (1 - u - v) + m.Uv0[b] * u + m.Uv0[c] * v; if (!float.IsFinite(uv.X + uv.Y)) continue;
                    int g = sheet.Rgba[Texel(sheet, uv) + 3]; if (g < Faint) continue; shown += area; if (g <= Full) soft += area;
                }
            }
        return shown > 0 ? (float)(soft / shown) : 0;
    }

    /// The parts are looked at from all sides, and the cut is the one that strays least from what all the soft layers cover
    /// together. Cover lost counts <see cref="Lost"/> times: it shows skin, cover won only looks denser. With it, how many
    /// layers lie over each other on average.
    public static (float Cut, float Layers) Measure(RgbaImage sheet, IReadOnlyList<MeshData> parts, IReadOnlyList<MeshData> behind)
    {
        const int N = 384; var worn = parts.Where(m => m.Uv0.Length == m.VertexCount && m.Indices.Length > 0).ToList(); if (worn.Count == 0) return (MostCut, 0);
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var m in worn) foreach (var i in m.Indices) { lo = Vector3.Min(lo, m.Positions[i]); hi = Vector3.Max(hi, m.Positions[i]); }
        var mid = (lo + hi) / 2; float half = (hi - lo).Length() / 2; if (!(half > 0)) return (MostCut, 0);
        var ways = new List<Vector3>(); for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++) if (Math.Abs(x) + Math.Abs(y) + Math.Abs(z) is 1 or 3) ways.Add(Vector3.Normalize(new(x, y, z)));
        var count = new long[256]; var cover = new double[256]; long seen = 0, places = 0; var gate = new object();
        Parallel.ForEach(ways, way =>
        {
            var side = Vector3.Normalize(Vector3.Cross(way, MathF.Abs(way.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY)); var up = Vector3.Cross(side, way);
            var solid = new float[N * N]; Array.Fill(solid, float.MaxValue); var through = new float[N * N]; Array.Fill(through, 1f); var top = new int[N * N]; Array.Fill(top, -1); long shown = 0;
            void Draw(MeshData m, Action<int, float, uint, uint, uint, float, float> put)
            {
                Vector3 At(uint v) { var d = m.Positions[v] - mid; return new((Vector3.Dot(d, side) / half + 1) * N / 2, (Vector3.Dot(d, up) / half + 1) * N / 2, Vector3.Dot(d, way)); }
                for (int t = 0; t + 2 < m.Indices.Length; t += 3)
                {
                    uint ia = m.Indices[t], ib = m.Indices[t + 1], ic = m.Indices[t + 2]; Vector3 a = At(ia), b = At(ib), c = At(ic); float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y); if (!(MathF.Abs(area) > 1e-9f)) continue;
                    int x0 = Math.Max(0, (int)MathF.Ceiling(MathF.Min(a.X, MathF.Min(b.X, c.X)) - 0.5f)), x1 = Math.Min(N - 1, (int)MathF.Floor(MathF.Max(a.X, MathF.Max(b.X, c.X)) - 0.5f)), y0 = Math.Max(0, (int)MathF.Ceiling(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - 0.5f)), y1 = Math.Min(N - 1, (int)MathF.Floor(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) - 0.5f));
                    for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                    {
                        float px = x + 0.5f, py = y + 0.5f, u = ((px - a.X) * (c.Y - a.Y) - (c.X - a.X) * (py - a.Y)) / area, v = ((b.X - a.X) * (py - a.Y) - (px - a.X) * (b.Y - a.Y)) / area; if (u < 0 || v < 0 || u + v > 1) continue;
                        put(y * N + x, a.Z + u * (b.Z - a.Z) + v * (c.Z - a.Z), ia, ib, ic, u, v);
                    }
                }
            }
            foreach (var m in behind) Draw(m, (i, z, _, _, _, _, _) => { if (z < solid[i]) solid[i] = z; });
            foreach (var m in worn) Draw(m, (i, z, a, b, c, u, v) =>
            {
                if (z > solid[i]) return; var uv = m.Uv0[a] * (1 - u - v) + m.Uv0[b] * u + m.Uv0[c] * v; if (!float.IsFinite(uv.X + uv.Y)) return;
                int g = sheet.Rgba[Texel(sheet, uv) + 3]; through[i] *= 1 - g / 255f; top[i] = Math.Max(top[i], g); if (g >= Faint) shown++;
            });
            lock (gate) { seen += shown; for (int i = 0; i < top.Length; i++) if (top[i] >= 0) { count[top[i]]++; cover[top[i]] += 1 - through[i]; if (top[i] >= Faint) places++; } }
        });
        // by the strongest layer of each place: cut above it, all it covered is lost; at or below it, the place is covered whole
        var stray = new double[257]; for (int g = 0; g < 256; g++) stray[0] += count[g] - cover[g]; for (int g = 0; g < 256; g++) stray[g + 1] = stray[g] + Lost * cover[g] - (count[g] - cover[g]);
        double least = stray.Min() + 0.0002 * cover.Sum(); int at = 255; while (stray[at] > least) at--;   // (the highest of those as good)
        // steps of a twentieth: parts that differ less share one picture
        return (Math.Clamp(MathF.Round(at / 255f * 20) / 20, LeastCut, MostCut), places > 0 ? seen / (float)places : 0);
    }

    /// Where the texel at <paramref name="uv"/> begins.
    internal static int Texel(RgbaImage p, Vector2 uv) => (Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * p.H), 0, p.H - 1) * p.W + Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * p.W), 0, p.W - 1)) * 4;
}
