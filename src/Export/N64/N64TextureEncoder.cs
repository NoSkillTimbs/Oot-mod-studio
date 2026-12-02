using OotModStudio.Import.Materials;

namespace OotModStudio.Export.N64;

public enum N64TexFormat { Auto, Rgba16, Rgba32, Ci8, Ci4, I8, I4, Ia8, Ia4, Ia16 }

/// A texture in an N64 format, sized to fit the RDP's 4 KB texture memory in one load.
public sealed class EncodedTexture
{
    public required string Name { get; init; }
    public required int Fmt { get; init; }
    public required int Siz { get; init; }
    public required int W { get; init; }
    public required int H { get; init; }
    /// Texels as the N64 reads them (big-endian, rows top first, no TMEM interleave: LoadBlock does that).
    public required byte[] Data { get; init; }
    /// RGBA5551 palette (big-endian) for CI formats: 16 or 256 entries.
    public byte[]? Palette { get; init; }
    public string Format => (Fmt switch { Gbi.FmtRgba => "RGBA", Gbi.FmtCi => "CI", Gbi.FmtIa => "IA", Gbi.FmtI => "I", _ => "?" }) + Gbi.Bits(Siz);
    public int TmemBytes => Data.Length + (Palette != null ? 2048 : 0);
    /// libultraship TextureType (SoH Texture resource).
    public int LusType => (Fmt, Siz) switch
    {
        (Gbi.FmtRgba, Gbi.Siz32) => 1, (Gbi.FmtRgba, _) => 2, (Gbi.FmtCi, Gbi.Siz4) => 3, (Gbi.FmtCi, _) => 4,
        (Gbi.FmtI, Gbi.Siz4) => 5, (Gbi.FmtI, _) => 6, (Gbi.FmtIa, Gbi.Siz4) => 7, (Gbi.FmtIa, Gbi.Siz8) => 8, (Gbi.FmtIa, _) => 9, _ => 2,
    };
    public string? Note { get; init; }
}

/// Converts RGBA images to N64 texture formats: picks the format (palette, greyscale or direct colour), scales to a
/// power-of-two size that fits TMEM (4 KB; half of it with a palette), quantises palettes (median cut) and packs texels.
public static class N64TextureEncoder
{
    /// Texels that fit TMEM in one load, per format.
    public static int TexelLimit(int fmt, int siz) => (fmt, siz) switch
    {
        (Gbi.FmtRgba, Gbi.Siz32) => 1024,
        (Gbi.FmtCi, Gbi.Siz8) => 2048,     // the palette takes the upper half of TMEM
        (Gbi.FmtCi, Gbi.Siz4) => 4096,
        (_, Gbi.Siz16) => 2048,
        (_, Gbi.Siz8) => 4096,
        (_, Gbi.Siz4) => 8192,
        _ => 2048,
    };

    public static (int Fmt, int Siz) FormatOf(N64TexFormat f) => f switch
    {
        N64TexFormat.Rgba32 => (Gbi.FmtRgba, Gbi.Siz32), N64TexFormat.Ci8 => (Gbi.FmtCi, Gbi.Siz8), N64TexFormat.Ci4 => (Gbi.FmtCi, Gbi.Siz4),
        N64TexFormat.I8 => (Gbi.FmtI, Gbi.Siz8), N64TexFormat.I4 => (Gbi.FmtI, Gbi.Siz4), N64TexFormat.Ia8 => (Gbi.FmtIa, Gbi.Siz8),
        N64TexFormat.Ia4 => (Gbi.FmtIa, Gbi.Siz4), N64TexFormat.Ia16 => (Gbi.FmtIa, Gbi.Siz16), _ => (Gbi.FmtRgba, Gbi.Siz16),
    };

    /// What Auto picks for an image: few colours -> CI4 (largest size), grey -> I8 / IA8, soft alpha with colour ->
    /// RGBA32, everything else RGBA16 (32,768 colours at the same size as CI8, so it beats CI8 for photos).
    public static N64TexFormat Choose(RgbaImage img, bool seeThrough)
    {
        bool grey = true, alpha = false, softAlpha = false;
        var colours = new HashSet<ushort>();
        for (int i = 0; i < img.Rgba.Length; i += 4)
        {
            byte r = img.Rgba[i], g = img.Rgba[i + 1], b = img.Rgba[i + 2], a = img.Rgba[i + 3];
            if (Math.Abs(r - g) > 6 || Math.Abs(g - b) > 6 || Math.Abs(r - b) > 6) grey = false;
            if (a < 250) alpha = true;
            if (a is > 12 and < 243) softAlpha = true;
            if (colours.Count <= 16) colours.Add(To5551(r, g, b, a));
        }
        if (colours.Count <= 16 && !softAlpha) return N64TexFormat.Ci4;
        if (grey) return alpha ? N64TexFormat.Ia8 : N64TexFormat.I8;
        if (softAlpha && seeThrough) return N64TexFormat.Rgba32;
        return N64TexFormat.Rgba16;
    }

    /// Largest power-of-two size within the format's TMEM limit and <paramref name="maxSide"/>, close to the source's
    /// aspect, never larger than the source (rounded up to a power of two).
    public static (int W, int H) ChooseSize(int srcW, int srcH, int fmt, int siz, int maxSide)
    {
        int limit = TexelLimit(fmt, siz);
        int minW = siz switch { Gbi.Siz4 => 16, Gbi.Siz8 => 8, Gbi.Siz16 => 4, _ => 2 };   // rows of at least 8 bytes
        int capW = Math.Max(minW, Math.Min(maxSide, Pow2Ceil(srcW))), capH = Math.Max(1, Math.Min(maxSide, Pow2Ceil(srcH)));
        double aspect = Math.Log2(Math.Max(1, srcW) / (double)Math.Max(1, srcH));
        (int, int) best = (minW, 4); double bestScore = double.MinValue;
        for (int w = minW; w <= capW; w *= 2)
            for (int h = 2; h <= capH; h *= 2)
            {
                if (w * h > limit) continue;
                double score = Math.Log2(w * h) * 10 - Math.Abs(Math.Log2(w / (double)h) - aspect) * 4;
                if (score > bestScore) { bestScore = score; best = (w, h); }
            }
        return best;
    }

    public static EncodedTexture Encode(string name, RgbaImage src, N64TexFormat format, int maxSide = 64, bool seeThrough = false)
    {
        if (format == N64TexFormat.Auto)
        {
            format = Choose(src, seeThrough);
            if (format == N64TexFormat.Rgba16)
            {
                // colour photos: RGBA16 at 2048 texels against a 16-colour palette at twice the texels; keep the closer one
                var a = Encode(name, src, N64TexFormat.Rgba16, maxSide, seeThrough);
                var b = Encode(name, src, N64TexFormat.Ci4, maxSide, seeThrough);
                return Error(b, src) < Error(a, src) * 0.9 ? b : a;
            }
        }
        string? note = null;
        var (fmt, siz) = FormatOf(format);
        var (w, h) = ChooseSize(src.W, src.H, fmt, siz, maxSide);
        if (w != src.W || h != src.H) note = $"{src.W}x{src.H} -> {w}x{h}";
        var img = Resize(src, w, h);
        byte[] data; byte[]? pal = null;
        switch (fmt, siz)
        {
            case (Gbi.FmtRgba, Gbi.Siz32):
                data = (byte[])img.Rgba.Clone();
                break;
            case (Gbi.FmtRgba, _):
                data = new byte[w * h * 2];
                for (int i = 0; i < w * h; i++)
                {
                    ushort c = To5551(img.Rgba[i * 4], img.Rgba[i * 4 + 1], img.Rgba[i * 4 + 2], img.Rgba[i * 4 + 3]);
                    data[i * 2] = (byte)(c >> 8); data[i * 2 + 1] = (byte)c;
                }
                break;
            case (Gbi.FmtCi, _):
            {
                int n = siz == Gbi.Siz4 ? 16 : 256;
                var (palette, idx) = Quantize(img, n);
                pal = new byte[n * 2];
                for (int i = 0; i < palette.Length && i < n; i++) { pal[i * 2] = (byte)(palette[i] >> 8); pal[i * 2 + 1] = (byte)palette[i]; }
                data = siz == Gbi.Siz4 ? Pack4(idx) : idx;
                break;
            }
            case (Gbi.FmtI, _):
            {
                var v = new byte[w * h];
                for (int i = 0; i < w * h; i++) v[i] = Luma(img.Rgba, i * 4);
                data = siz == Gbi.Siz4 ? Pack4(v.Select(x => (byte)(x * 15 / 255)).ToArray()) : v;
                break;
            }
            default:   // IA
            {
                if (siz == Gbi.Siz16)
                {
                    data = new byte[w * h * 2];
                    for (int i = 0; i < w * h; i++) { data[i * 2] = Luma(img.Rgba, i * 4); data[i * 2 + 1] = img.Rgba[i * 4 + 3]; }
                }
                else if (siz == Gbi.Siz8)
                {
                    data = new byte[w * h];
                    for (int i = 0; i < w * h; i++) data[i] = (byte)((Luma(img.Rgba, i * 4) * 15 + 127) / 255 << 4 | (img.Rgba[i * 4 + 3] * 15 + 127) / 255);
                }
                else
                {
                    var v = new byte[w * h];
                    for (int i = 0; i < w * h; i++) v[i] = (byte)((Luma(img.Rgba, i * 4) * 7 + 127) / 255 << 1 | (img.Rgba[i * 4 + 3] >= 128 ? 1 : 0));
                    data = Pack4(v);
                }
                break;
            }
        }
        return new EncodedTexture { Name = name, Fmt = fmt, Siz = siz, W = w, H = h, Data = data, Palette = pal, Note = note };
    }

    /// The texture as the N64 shows it (decoded by the importer's decoder), RGBA8.
    public static byte[] Decode(EncodedTexture t)
    {
        var src = new Import.Source.N64.N64Ptr(t.Data, 0);
        Import.Source.N64.N64Ptr? pal = t.Palette != null ? new Import.Source.N64.N64Ptr(t.Palette, 0) : null;
        return Import.Source.N64.N64Texture.Decode(src, Import.Source.N64.N64Texture.RowBytes(t.W, t.Siz), t.W, t.H, t.Fmt, t.Siz, pal);
    }

    /// Mean squared colour error of the encoded texture against the source, compared on a 64x64 grid.
    public static double Error(EncodedTexture t, RgbaImage src)
    {
        const int G = 64;
        var reference = Resize(src, G, G);
        var dec = Decode(t);
        double e = 0;
        for (int y = 0; y < G; y++)
            for (int x = 0; x < G; x++)
            {
                int k = (y * G + x) * 4, sx = x * t.W / G, sy = y * t.H / G, j = (sy * t.W + sx) * 4;
                for (int c = 0; c < 3; c++) { double d = reference.Rgba[k + c] - dec[j + c]; e += d * d; }
            }
        return e / (G * G * 3);
    }

    static int Pow2Ceil(int v) { int p = 1; while (p < v) p <<= 1; return p; }
    static byte Luma(byte[] rgba, int k) => (byte)Math.Clamp((rgba[k] * 299 + rgba[k + 1] * 587 + rgba[k + 2] * 114 + 500) / 1000, 0, 255);
    public static ushort To5551(byte r, byte g, byte b, byte a) => (ushort)((r >> 3) << 11 | (g >> 3) << 6 | (b >> 3) << 1 | (a >= 128 ? 1 : 0));

    static byte[] Pack4(byte[] v)
    {
        var o = new byte[(v.Length + 1) / 2];
        for (int i = 0; i < v.Length; i++) o[i >> 1] |= (byte)((i & 1) == 0 ? (v[i] & 15) << 4 : v[i] & 15);
        return o;
    }

    /// Area-average resample (alpha-weighted colour, so cut-out edges don't go dark).
    public static RgbaImage Resize(RgbaImage src, int w, int h)
    {
        if (src.W == w && src.H == h) return src;
        var o = new byte[w * h * 4];
        double sx = src.W / (double)w, sy = src.H / (double)h;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double x0 = x * sx, x1 = (x + 1) * sx, y0 = y * sy, y1 = (y + 1) * sy;
                double r = 0, g = 0, b = 0, a = 0, wsum = 0, csum = 0;
                for (int yy = (int)y0; yy < Math.Min(src.H, (int)Math.Ceiling(y1)); yy++)
                {
                    double wy = Math.Min(y1, yy + 1) - Math.Max(y0, yy);
                    if (wy <= 0) continue;
                    for (int xx = (int)x0; xx < Math.Min(src.W, (int)Math.Ceiling(x1)); xx++)
                    {
                        double wx = Math.Min(x1, xx + 1) - Math.Max(x0, xx);
                        if (wx <= 0) continue;
                        double wgt = wx * wy;
                        int k = (yy * src.W + xx) * 4;
                        double al = src.Rgba[k + 3] / 255.0;
                        r += src.Rgba[k] * wgt * al; g += src.Rgba[k + 1] * wgt * al; b += src.Rgba[k + 2] * wgt * al;
                        a += src.Rgba[k + 3] * wgt; wsum += wgt; csum += wgt * al;
                    }
                }
                int o4 = (y * w + x) * 4;
                if (csum > 1e-9) { o[o4] = (byte)Math.Round(r / csum); o[o4 + 1] = (byte)Math.Round(g / csum); o[o4 + 2] = (byte)Math.Round(b / csum); }
                o[o4 + 3] = wsum > 0 ? (byte)Math.Round(a / wsum) : (byte)0;
            }
        return new RgbaImage(w, h, o);
    }

    /// Median-cut palette (RGBA5551 entries) and per-texel indices. Exact when the image has no more colours than slots.
    public static (ushort[] Palette, byte[] Indices) Quantize(RgbaImage img, int n)
    {
        int count = img.W * img.H;
        var px = new ushort[count];
        for (int i = 0; i < count; i++) px[i] = To5551(img.Rgba[i * 4], img.Rgba[i * 4 + 1], img.Rgba[i * 4 + 2], img.Rgba[i * 4 + 3]);
        var hist = px.GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
        ushort[] palette;
        if (hist.Count <= n) palette = hist.Keys.OrderBy(c => c).ToArray();
        else
        {
            // boxes over (r,g,b,a) of the distinct colours, weighted by use; split the box with the widest weighted range
            var boxes = new List<List<(int R, int G, int B, int A, int N)>> { hist.Select(kv => (kv.Key >> 11 & 31, kv.Key >> 6 & 31, kv.Key >> 1 & 31, (kv.Key & 1) * 31, kv.Value)).ToList() };
            while (boxes.Count < n)
            {
                int bi = -1, axis = 0; long bestRange = 0;
                for (int i = 0; i < boxes.Count; i++)
                {
                    if (boxes[i].Count < 2) continue;
                    for (int ax = 0; ax < 4; ax++)
                    {
                        int lo = int.MaxValue, hi = int.MinValue; long wsum = 0;
                        foreach (var c in boxes[i]) { int v = Axis(c, ax); lo = Math.Min(lo, v); hi = Math.Max(hi, v); wsum += c.N; }
                        long range = (long)(hi - lo) * (long)Math.Sqrt(wsum) * (ax == 3 ? 2 : 1);
                        if (range > bestRange) { bestRange = range; bi = i; axis = ax; }
                    }
                }
                if (bi < 0) break;
                var box = boxes[bi].OrderBy(c => Axis(c, axis)).ToList();
                long total = box.Sum(c => (long)c.N), acc = 0; int cut = 1;
                for (int i = 0; i < box.Count - 1; i++) { acc += box[i].N; if (acc * 2 >= total) { cut = i + 1; break; } }
                cut = Math.Clamp(cut, 1, box.Count - 1);
                boxes[bi] = box.Take(cut).ToList();
                boxes.Add(box.Skip(cut).ToList());
            }
            palette = boxes.Select(b =>
            {
                double tn = b.Sum(c => (double)c.N);
                int r = (int)Math.Round(b.Sum(c => c.R * (double)c.N) / tn), g = (int)Math.Round(b.Sum(c => c.G * (double)c.N) / tn);
                int bl = (int)Math.Round(b.Sum(c => c.B * (double)c.N) / tn), a = b.Sum(c => c.A * (double)c.N) / tn >= 15.5 ? 1 : 0;
                return (ushort)(r << 11 | g << 6 | bl << 1 | a);
            }).Distinct().ToArray();
        }
        var map = new Dictionary<ushort, byte>();
        var idx = new byte[count];
        for (int i = 0; i < count; i++)
        {
            if (!map.TryGetValue(px[i], out byte k)) map[px[i]] = k = Nearest(palette, px[i]);
            idx[i] = k;
        }
        return (palette, idx);

        static int Axis((int R, int G, int B, int A, int N) c, int ax) => ax switch { 0 => c.R, 1 => c.G, 2 => c.B, _ => c.A };
    }

    static byte Nearest(ushort[] pal, ushort c)
    {
        int r = c >> 11 & 31, g = c >> 6 & 31, b = c >> 1 & 31, a = c & 1;
        int best = 0; long bd = long.MaxValue;
        for (int i = 0; i < pal.Length; i++)
        {
            int pr = pal[i] >> 11 & 31, pg = pal[i] >> 6 & 31, pb = pal[i] >> 1 & 31, pa = pal[i] & 1;
            long d = (pr - r) * (pr - r) * 3L + (pg - g) * (pg - g) * 4L + (pb - b) * (pb - b) * 2L + (pa != a ? 4000 : 0);
            if (d < bd) { bd = d; best = i; }
        }
        return (byte)best;
    }
}
