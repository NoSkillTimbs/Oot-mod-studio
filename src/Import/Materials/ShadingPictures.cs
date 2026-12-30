using System.Numerics;
using System.Text.RegularExpressions;

namespace OotModStudio.Import.Materials;

/// The pictures a download keeps beside a material's colours and the game can show too: ink lines, painted folds and
/// contact shadow, roughness. Many games paint a figure's shape there and not in the colours: without them it looks soft
/// and smooth. Read once per import (<see cref="Read"/>), before the parts take the game's own second UVs.
public sealed class FileShading
{
    /// Multiplied into the colours: 255 = nothing there, 0 = a line.
    public List<(RgbaImage Picture, string File)> Lines { get; } = [];
    /// Ambient occlusion on the first UVs, brightest places white, no darker on average than the game's own.
    public (RgbaImage Picture, string File)? Folds { get; private set; }
    /// A cel-shaded game's painted shadow, where its "occlusion" is one: 255 = in the light, 0 = one step darker. In the game's
    /// occlusion slot it would be next to black, so it goes into the colours.
    public (RgbaImage Picture, string File)? Shadow { get; private set; }
    /// Roughness as the file has it, with its mean over the parts; the resolver moves it to the game map's level.
    public (RgbaImage Picture, string File, float Mean)? Rough { get; private set; }
    /// Found beside the colours and not used, with the reason.
    public List<string> Unused { get; } = [];

    /// How dark an ink line makes the colour under it.
    public const float LineStrength = 0.7f;
    /// Folds that go into the colours, on a game material without a place for them: at most this much darker.
    public const float FoldStrength = 0.35f;
    /// How much darker a painted shadow makes the colour under it: the step a cel-shaded game draws, not the dark of a crevice.
    public const float ShadowStrength = 0.3f;
    // a painted shadow is black or white: this little of what the model shows lies between, and this much on each side
    const double MostBetween = 0.08, LeastSide = 0.2; const int Black = 32, White = 224;
    // the mean of the game's occlusion maps for cloth, leather and skin is 100-208 (measured on both Links); a darker one makes the whole figure dull
    const float FoldMean = 150;
    const int MapTexels = 1024 * 1024;   // the game's own are 256-768 a side

    enum Use { Lines, Detail, Folds, Rough, None }

    /// One kind of picture: the colours it goes with, its own word, the channel, whether it lies on the second UVs.
    sealed record Kind(string[] Colours, string Word, int Channel, Use Use, bool Second = false, string Why = "");

    static readonly Kind[] Kinds =
    [
        // Dragon Ball FighterZ, Guilty Gear: the alpha is the inner ink lines; the shade colours are no shadow
        new(["base"], "ilm", 3, Use.Lines), new(["base"], "detail", 0, Use.Detail, Second: true), new(["base"], "Sss", 0, Use.None, Why: "the colours in shade, which the game works out itself"),
        // names one mobile game uses
        new(["co"], "ao", 0, Use.Folds),
        // SoulCalibur VI: shine, roughness, metal, occlusion
        new(["color"], "SRMA", 3, Use.Folds), new(["color"], "SRMA", 1, Use.Rough),
        // an engine with an occlusion picture beside the others: the occlusion has a layout of its own; Mg is dark on buckles and leather, light on cloth: roughness
        new(["c"], "O", 0, Use.Folds, Second: true), new(["c"], "Mg", 0, Use.Rough),
        // plain names other rips use
        new(["base", "basecolor", "color", "colour", "col", "albedo", "alb", "diffuse", "diff"], "ao", 0, Use.Folds),
    ];

    /// "X_ilm.dds" for the colours "X_base.dds": in the same folder, or in the "Base" folder beside a colour set's own.
    static string? Beside(string colours, string word)
    {
        var m = Regex.Match(Path.GetFileNameWithoutExtension(colours), @"^(.+_)([A-Za-z]+)([\d_]*)$"); if (!m.Success) return null;
        string dir = Path.GetDirectoryName(colours)!, own = Path.GetExtension(colours);
        foreach (var d in new[] { dir, Path.Combine(Path.GetDirectoryName(dir) ?? dir, "Base") })
            foreach (var ext in ImageFiles.Extensions.Prepend(own).Distinct(StringComparer.OrdinalIgnoreCase))
                if (Path.Combine(d, m.Groups[1].Value + word + m.Groups[3].Value + ext) is var f && File.Exists(f)) return f;
        return null;
    }

    /// The pictures a cel-shaded game keeps beside its colours: where the shade falls (_ilm, also with the ink lines), the
    /// colours in shade (_Sss, _shad_c). A photo-like model has neither. Without them a file doesn't say, and it counts as not.
    /// <param name="file">the model: one with its colours inside may have the game's own pictures in a folder beside it</param>
    public static bool IsCelShaded(IReadOnlyList<SourceMaterial> materials, string? file = null) => materials.Any(m => m.AlbedoFile is { } f && m.EmbeddedAlbedo == null && ColourWord(f) switch
    {
        "base" => Beside(f, "ilm") != null || Beside(f, "Sss") != null, "diff" => Beside(f, "shad_c") != null, _ => false,
    }) || materials.Any(m => m.EmbeddedAlbedo != null) && Path.GetDirectoryName(file) is { Length: > 0 } at && new[] { "textures", "tex", Path.Combine("source", "tex"), Path.Combine("source", "textures") }.Select(d => Path.Combine(at, d))
        .Any(d => Directory.Exists(d) && Directory.EnumerateFiles(d).Any(f => Regex.IsMatch(Path.GetFileNameWithoutExtension(f), "_(ilm|Sss|shad_c)$")));

    static string ColourWord(string file) => Regex.Match(Path.GetFileNameWithoutExtension(file), @"_([A-Za-z]+)[\d_]*$").Groups[1].Value.ToLowerInvariant();

    /// Per material what its colour picture has beside it; null where that is nothing.
    public static IReadOnlyList<FileShading?> Read(IReadOnlyList<SourceMaterial> materials, IReadOnlyList<MeshData> parts, Func<string, RgbaImage?>? load = null)
    {
        load ??= f => ImageFiles.Load(f, out _);
        var pictures = new Dictionary<string, RgbaImage?>(StringComparer.OrdinalIgnoreCase); RgbaImage? Load(string f) => pictures.TryGetValue(f, out var p) ? p : pictures[f] = load(f);
        return [.. materials.Select((sm, i) => sm.AlbedoFile == null || sm.EmbeddedAlbedo != null || sm.GameTexture != null || sm.NoSheet ? null : One(sm.AlbedoFile, [.. parts.Where(p => p.Material == i && p.Uv0.Length == p.VertexCount)], () => Sharing(sm.AlbedoFile), Load))];
        List<MeshData> Sharing(string colours) => [.. parts.Where(p => p.Uv0.Length == p.VertexCount && p.Material >= 0 && p.Material < materials.Count && string.Equals(materials[p.Material].AlbedoFile, colours, StringComparison.OrdinalIgnoreCase))];
    }

    /// <param name="sharing">every part with these colours, whatever its material: one picture is of one kind</param>
    static FileShading? One(string colours, List<MeshData> parts, Func<List<MeshData>> sharing, Func<string, RgbaImage?> load)
    {
        var res = new FileShading(); string word = ColourWord(colours); if (parts.Count == 0) return null;
        foreach (var k in Kinds)
        {
            if (!k.Colours.Contains(word) || k.Use == Use.Folds && (res.Folds ?? res.Shadow) != null || Beside(colours, k.Word) is not { } file) continue;
            string name = Path.GetFileName(file); void Not(string why) => res.Unused.Add($"{name} ({why})");
            if (k.Use == Use.None) { Not(k.Why); continue; }
            // sixteen expressions of one face on a sheet, their one shadow laid out for another size: a hard edge across the forehead
            if (k.Word == "ao" && word == "co" && Path.GetFileNameWithoutExtension(colours).Contains("_face", StringComparison.OrdinalIgnoreCase)) { Not("a face's expressions lie elsewhere than its shadow"); continue; }
            if (load(file) is not { } img) { Not("it couldn't be read"); continue; }
            var grey = Channel(img, k.Channel);
            if (k.Second)
            {
                if (Bake(grey, parts, k.Use == Use.Detail) is not { } baked) { Not("it lies on UVs of its own, and places that share their colours differ in it"); continue; }
                grey = baked;
            }
            else if (k.Use != Use.Lines) grey = Write.ColourPipeline.FitGame(grey, Write.TextureUse.Data, Write.AlphaUse.Data, MapTexels);
            var (mean, low, high) = Levels(grey, parts);
            if (k.Use is Use.Lines or Use.Detail)
            {
                // a line runs along the triangles' edges, past the few places looked at on each: closer before it is said to have none
                if (low > 230 && mean > 254.5f && Levels(grey, parts, close: true).Mean > 254.5f) Not("no lines in it where the model shows it"); else if (high < 128) Not("dark all over, so no lines"); else res.Lines.Add((grey, name));
            }
            else if (high - low < 8) Not("the same all over");
            else if (k.Use == Use.Rough) res.Rough = (grey, name, mean);
            else if (high < 40) Not("dark all over");
            else if (k.Word == "ao" && IsPaintedShadow(Spread(grey, sharing()))) res.Shadow = (grey, name);
            else res.Folds = (Lift(grey, mean, high), name);
        }
        return res.Lines.Count > 0 || res.Folds != null || res.Shadow != null || res.Rough != null || res.Unused.Count > 0 ? res : null;
    }

    /// The brightest places white, then lightened evenly until the mean is one the game's own maps have.
    static RgbaImage Lift(RgbaImage grey, float mean, float high)
    {
        float up = 255 / high, m = Math.Min(254, mean * up), keep = Math.Min(1, (255 - FoldMean) / (255 - m));
        return Map(grey, v => 255 - (255 - Math.Min(255, v * up)) * keep);
    }

    /// The file's roughness around the level of the game's map it takes the place of, never far from it: a mirror or a
    /// chalky figure is worse than a flat one.
    public static RgbaImage Level(RgbaImage rough, float mean, byte game) => Map(rough, v => Math.Clamp(game + (v - mean) * 0.6f, Math.Max(90, game - 60), Math.Min(250, game + 50)));

    /// The colours with a grey picture multiplied in, as sharp as the finer of the two; the alpha stays.
    public static RgbaImage Into(RgbaImage colours, RgbaImage shade, float strength)
    {
        var (w, h) = (long)shade.W * shade.H > (long)colours.W * colours.H ? (shade.W, shade.H) : (colours.W, colours.H); var o = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w, v = (y + 0.5f) / h, dark = 1 - strength * (1 - At(shade, u, v, 0) / 255f); int i = (y * w + x) * 4;
                for (int c = 0; c < 4; c++) o[i + c] = (byte)MathF.Round(At(colours, u, v, c) * (c < 3 ? dark : 1));
            }
        });
        return new RgbaImage(w, h, o);
    }

    static RgbaImage Channel(RgbaImage img, int channel) { var o = new byte[img.Rgba.Length]; for (int i = 0; i + 3 < o.Length; i += 4) { o[i] = o[i + 1] = o[i + 2] = img.Rgba[i + channel]; o[i + 3] = 255; } return new(img.W, img.H, o); }
    static RgbaImage Map(RgbaImage grey, Func<float, float> f)
    {
        var to = Enumerable.Range(0, 256).Select(v => (byte)Math.Clamp(MathF.Round(f(v)), 0, 255)).ToArray(); var o = new byte[grey.Rgba.Length];
        for (int i = 0; i + 3 < o.Length; i += 4) { o[i] = o[i + 1] = o[i + 2] = to[grey.Rgba[i]]; o[i + 3] = 255; }
        return new(grey.W, grey.H, o);
    }

    /// Between the four nearest texels, going on past the edges.
    internal static float At(RgbaImage img, float u, float v, int c)
    {
        float x = (u - MathF.Floor(u)) * img.W - 0.5f, y = (v - MathF.Floor(v)) * img.H - 0.5f; int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y); float fx = x - x0, fy = y - y0;
        float T(int a, int b) => img.Rgba[((b + img.H) % img.H * img.W + (a + img.W) % img.W) * 4 + c];
        return (T(x0, y0) * (1 - fx) + T(x0 + 1, y0) * fx) * (1 - fy) + (T(x0, y0 + 1) * (1 - fx) + T(x0 + 1, y0 + 1) * fx) * fy;
    }

    /// Mean, 5 % and 95 % value over the parts' surface: what lies unused in a picture (black between the pieces) says nothing.
    static (float Mean, float Low, float High) Levels(RgbaImage grey, List<MeshData> parts, bool close = false)
    {
        var at = Spread(grey, parts, close); double all = at.Sum(); if (all <= 0) return (255, 255, 255);
        float Share(double s) { double sum = 0; for (int i = 0; i < 256; i++) if ((sum += at[i]) >= s * all) return i; return 255; }
        return ((float)(at.Select((n, i) => n * i).Sum() / all), Share(0.05), Share(0.95));
    }

    /// Black and white with next to nothing between: a shadow painted with a hard edge. Occlusion fades.
    static bool IsPaintedShadow(double[] at)
    {
        double all = at.Sum(), dark = at.Take(Black).Sum(), light = at.Skip(White).Sum();
        return all > 0 && dark >= LeastSide * all && light >= LeastSide * all && all - dark - light <= MostBetween * all;
    }

    /// How much of the parts' surface has each of the 256 values.
    /// <param name="close">as many places per triangle as its size in the picture asks for: thin lines are met too</param>
    static double[] Spread(RgbaImage grey, List<MeshData> parts, bool close = false)
    {
        // closer together on a model of few big triangles, whose lines would fall between them
        var at = new double[256]; int k = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(4000f / Math.Max(1, parts.Sum(p => p.Indices.Length / 3)))), 2, 40);
        var grids = new (float U, float V)[Closest + 1][]; (float U, float V)[] Places(int n) => grids[n] ??= [.. Enumerable.Range(0, n).SelectMany(i => Enumerable.Range(0, n - i).Select(j => ((i + 1 / 3f) / n, (j + 1 / 3f) / n)))];
        // close: every second texel along the longest edge
        var size = new Vector2(grey.W, grey.H);
        float Side(MeshData m, int t)
        {
            Vector2 a = m.Uv0[m.Indices[t]] * size, b = m.Uv0[m.Indices[t + 1]] * size, c = m.Uv0[m.Indices[t + 2]] * size;
            float edge = MathF.Max(Vector2.Distance(a, b), MathF.Max(Vector2.Distance(b, c), Vector2.Distance(c, a))); return float.IsFinite(edge) ? Math.Clamp(edge / 2, 8, Closest) : 8;
        }
        // all of them fewer where that would take long
        double places = 0; if (close) foreach (var m in parts) for (int t = 0; t + 2 < m.Indices.Length; t += 3) { float s = Side(m, t); places += s * (s + 1) / 2; }
        float less = (float)Math.Min(1, Math.Sqrt(MostPlaces / Math.Max(1, places)));
        foreach (var m in parts)
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                uint a = m.Indices[t], b = m.Indices[t + 1], c = m.Indices[t + 2]; double area = Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]).Length();
                var at3 = Places(close ? Math.Max(2, (int)(Side(m, t) * less)) : k); if (close) area /= at3.Length;
                foreach (var (u, v) in at3) { var uv = m.Uv0[a] * (1 - u - v) + m.Uv0[b] * u + m.Uv0[c] * v; if (float.IsFinite(uv.X + uv.Y)) at[(int)At(grey, uv.X, uv.Y, 0)] += area; }
            }
        return at;
    }
    const int Closest = 64; const double MostPlaces = 4_000_000;   // about a tenth of a second

    /// A picture on the second UVs drawn onto the first ones. Where several places of the model share a texel (mirrored
    /// halves), the lightest counts: a shadow only where all of them have it. Null: no second UVs, or too much of it would
    /// differ from place to place.
    /// <param name="lines">thin lines on white: how much of them survives decides, not how much of the picture</param>
    static RgbaImage? Bake(RgbaImage grey, List<MeshData> parts, bool lines)
    {
        if (parts.Any(m => m.Uv1?.Length != m.VertexCount || m.Origins.GetValueOrDefault("_u1", AttributeOrigin.Source) != AttributeOrigin.Source || m.Uv1.AsSpan().SequenceEqual(m.Uv0))) return null;
        const int S = 1024; var lo = new short[S * S]; var hi = new short[S * S]; Array.Fill(hi, (short)-1); long work = 0;
        foreach (var m in parts)
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                uint i0 = m.Indices[t], i1 = m.Indices[t + 1], i2 = m.Indices[t + 2]; Vector2 a = m.Uv0[i0] * S, b = m.Uv0[i1] * S, c = m.Uv0[i2] * S;
                float det = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y); if (!(MathF.Abs(det) > 1e-4f)) continue;
                int x0 = (int)MathF.Floor(Math.Min(a.X, Math.Min(b.X, c.X)) - 0.5f), x1 = (int)MathF.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)) - 0.5f), y0 = (int)MathF.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5f), y1 = (int)MathF.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 0.5f);
                if ((work += (long)(x1 - x0 + 1) * (y1 - y0 + 1)) > 600_000_000) return null;   // tiled many times over: nothing is one place's own
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float px = x + 0.5f - a.X, py = y + 0.5f - a.Y, u = (px * (c.Y - a.Y) - (c.X - a.X) * py) / det, v = ((b.X - a.X) * py - px * (b.Y - a.Y)) / det;
                        if (u < 0 || v < 0 || u + v > 1) continue;
                        var uv = m.Uv1![i0] * (1 - u - v) + m.Uv1[i1] * u + m.Uv1[i2] * v; short s = (short)At(grey, uv.X, uv.Y, 0); int i = ((y % S + S) % S) * S + (x % S + S) % S;
                        if (hi[i] < 0) lo[i] = hi[i] = s; else { lo[i] = Math.Min(lo[i], s); hi[i] = Math.Max(hi[i], s); }
                    }
            }
        int seen = 0, differ = 0;
        for (int i = 0; i < hi.Length; i++) if (hi[i] >= 0 && (!lines || lo[i] < 230)) { seen++; if (hi[i] - lo[i] > 40) differ++; }
        if (seen == 0 || differ > seen * (lines ? 0.1f : 0.35f)) return null;
        // a few texels on past the pieces' edges, so the smaller copies of the texture don't take the white between them
        for (int pass = 0; pass < 8; pass++)
        {
            var was = (short[])hi.Clone();
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                    if (was[y * S + x] < 0)
                    {
                        int sum = 0, n = 0; foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }) if (was[(y + dy + S) % S * S + (x + dx + S) % S] is >= 0 and var s) { sum += s; n++; }
                        if (n > 0) hi[y * S + x] = (short)(sum / n);
                    }
        }
        var o = new byte[S * S * 4]; for (int i = 0; i < hi.Length; i++) { o[i * 4] = o[i * 4 + 1] = o[i * 4 + 2] = (byte)(hi[i] < 0 ? 255 : hi[i]); o[i * 4 + 3] = 255; }
        return new RgbaImage(S, S, o);
    }
}
