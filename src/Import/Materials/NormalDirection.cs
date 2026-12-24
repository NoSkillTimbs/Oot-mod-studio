namespace OotModStudio.Import.Materials;

/// A model's own normal maps, made ready for the game. Red is a surface's slope to the right; green its slope up the picture
/// (the game's way, "OpenGL") or down it ("DirectX"), and no file says which. The two slopes belong to one surface, so how red
/// changes down the picture goes with how green changes along it, or against it: the picture itself tells.
public static class NormalDirection
{
    /// Below this one picture says too little (flat, noise): the model's other maps decide.
    const float Sure = 0.15f;

    /// -1..1: above 0 green points down, below 0 up.
    public static float Measure(RgbaImage img)
    {
        int w = img.W, h = img.H, step = Math.Max(1, Math.Max(w, h) / 1024), row = w * 4 * step, col = 4 * step; var d = img.Rgba;
        double same = 0, all = 0;
        for (int y = step; y < h - step; y += step * 2)
            for (int x = step; x < w - step; x += step * 2)
            {
                int i = (y * w + x) * 4;
                double r = d[i + row] - d[i - row], g = d[i + col + 1] - d[i - col + 1];
                same += r * g; all += r * r + g * g;
            }
        return all > 0 ? (float)(2 * same / all) : 0;
    }

    /// The pictures as normal maps of the game's kind; null for one that is none (a grey bump map linked as one, a flat one).
    public static RgbaImage?[] ForGame(IReadOnlyList<RgbaImage?> maps)
    {
        var read = maps.Select(m => m == null ? null : Slopes(m)).ToArray();
        var way = read.Select(m => m == null ? 0 : Measure(m)).ToArray(); float model = way.Sum();
        for (int i = 0; i < read.Length; i++)
        {
            if (read[i] is not { } m || (Math.Abs(way[i]) >= Sure ? way[i] : model) <= 0) continue;
            for (int k = 1; k < m.Rgba.Length; k += 4) m.Rgba[k] = (byte)(255 - m.Rgba[k]);
        }
        return read;
    }

    /// Across in red, up or down in green, a copy; null when the picture holds no slopes. Some games keep the one across in
    /// alpha ("DXT5nm").
    static RgbaImage? Slopes(RgbaImage img)
    {
        var d = img.Rgba; int step = Math.Max(1, img.W * img.H / 65536) * 4, n = 0; Span<double> sum = stackalloc double[4]; double spread = 0, grey = 0;
        for (int i = 0; i + 3 < d.Length; i += step, n++)
        {
            for (int c = 0; c < 4; c++) sum[c] += d[i + c];
            spread += Math.Abs(d[i + 1] - 128); grey += Math.Abs(d[i] - d[i + 1]) + Math.Abs(d[i + 1] - d[i + 2]);
        }
        if (n == 0) return null;
        static bool Middle(double v) => v is > 100 and < 156;
        bool across = Middle(sum[0] / n), alpha = !across && Middle(sum[3] / n);
        if (!Middle(sum[1] / n) || !across && !alpha || spread / n < 0.75 || across && grey / n < 6) return null;
        var o = (byte[])d.Clone();
        for (int i = 0; i + 3 < o.Length; i += 4)
        {
            if (alpha) o[i] = d[i + 3];
            double x = o[i] / 127.5 - 1, y = o[i + 1] / 127.5 - 1;
            o[i + 2] = (byte)Math.Round((Math.Sqrt(Math.Max(0, 1 - x * x - y * y)) + 1) * 127.5); o[i + 3] = 255;
        }
        return new RgbaImage(img.W, img.H, o);
    }
}
