using System.Numerics;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using OotModStudio.Import.Materials;

namespace OotModStudio.Import.Write;

/// What a texture is for. It decides the colour space of every stage:
/// colour (base colour, albedo) and emissive colour are sRGB-encoded bytes; normal maps, masks (roughness, metal,
/// AO, the game's _gn masks) and other data maps are linear values. The game agrees: its _Alb and _Emc textures are
/// *_SRGB formats, its _Nrm, _Rgh, _AO, _Gn, _Emm and _Trs are *_UNORM .
public enum TextureUse { Colour, Emissive, Normal, Mask, Data }

/// What the texture's alpha means. Every caller states it; one that can't know says <see cref="Data"/> (the safe
/// meaning: colour is never changed by an alpha whose meaning is unknown).
public enum AlphaUse
{
    /// Alpha is a data channel, or unused (an opaque material; Zora skin and tunic albedos keep other data there):
    /// every channel is box-filtered on its own in its colour space - no alpha weighting, no coverage rule.
    Data,
    /// The old name of <see cref="Data"/>.
    Opaque = Data,
    /// See-through (blended): colour is averaged weighted by alpha, so clear texels don't darken the edges.
    Blend,
    /// Cut-out at <see cref="TextureRequest.Cutoff"/>: alpha-weighted colour, and each smaller level's alpha is rescaled
    /// so the same share of texels passes the cut-off as at full size (strands and lashes don't thin out at distance).
    CutOut,
}

/// One texture to make: the image as stored (top row first), what it is, and how its material uses alpha.
/// <param name="Channels">the BNTX channel selectors to write (null: R,G,B,A). The pipeline works on the image as the
/// shader reads it; <paramref name="Store"/> (when given) turns each finished level into the stored layout.</param>
public sealed record TextureRequest(string Name, RgbaImage Image, TextureUse Use, AlphaUse Alpha = AlphaUse.Data, float Cutoff = 0.5f)
{
    /// False when the caller couldn't know what the alpha means and fell back to <see cref="AlphaUse.Data"/>: said in the note.
    public bool AlphaKnown { get; init; } = true;
    public byte[]? Channels { get; init; }
    public Func<byte[], byte[]>? Store { get; init; }
    public BntxBuilder.Format? Format { get; init; }
    public bool Mipmaps { get; init; } = true;
    public int Threads { get; init; }
    public bool Cache { get; init; }
    /// The use was guessed (from the name), not known: said in the notes.
    public bool UseGuessed { get; init; }
}

/// The written texture and what was done to it, in plain words (one note per texture, plus anything lossy).
public sealed record PreparedTexture(byte[] Bntx, uint Format, int Levels, string Note, IReadOnlyList<string> Lossy);

/// The import's one colour pipeline: every new texture the app encodes goes through <see cref="Prepare"/>
/// (3D import, N64 zobj/pak textures, swap tunic recolours and the CLI through <see cref="BntxBuilder.Build"/>, texture
/// files dropped on the Files tool or passed to the CLI through <see cref="Source.TextureFileImport"/>). Stages, each
/// with its colour space:
///   1. decode    stored bytes → working space: linear-light float. Colour and emissive: the sRGB curve undone, RGB
///                premultiplied by alpha. Normals: vectors in [-1, 1]. Masks and data: stored value / 255.
///   2. mip chain built here (the encoder is never asked for mips): 2x2 box in the working space; colour divided back by
///                the summed alpha (alpha-weighted: clear texels add nothing); a level with no alpha at all keeps
///                its plain average; cut-outs keep the full-size share of texels passing the cut-off on every level;
///                normals renormalised. Level 0 is the source as it is.
///   3. encode    each level on its own with the surface format of the use: BC7 *_SRGB for colour and emissive,
///                BC7 *_UNORM (BC4 for one-channel masks) for the rest; BC7 quality by the level's size
///                (<see cref="QualityFor"/>).
///   4. write     the game's BNTX layout (<see cref="BntxBuilder.BuildRaw"/>).
public static class ColourPipeline
{
    /// Encode a texture's full-size level and its smaller levels side by side (the bytes are the same either way).
    /// Off: measured on the 6-thread budget, 3 runs each, the levels one after another were as fast as the old
    /// encoder making its own mips (1024²: 92-129 s vs 107-124 s on a heavily loaded PC; 256²: 6.2 vs 6.1-8.0 s) and
    /// side by side 20-40 % slower (the encoder already spreads one level over every thread it is given).
    internal static bool ParallelLevels = false;

    public static bool IsSrgb(TextureUse use) => use is TextureUse.Colour or TextureUse.Emissive;

    /// Plain words for a use.
    public static string Describe(TextureUse use) => use switch
    {
        TextureUse.Colour => "colour (sRGB)", TextureUse.Emissive => "glow colour (sRGB)", TextureUse.Normal => "normal map (linear)",
        TextureUse.Mask => "mask (linear)", _ => "data (linear)",
    };

    /// The use a texture name suggests (Switch OoT suffixes and the usual tool suffixes): normal maps, masks and
    /// data maps are linear; anything else is taken as colour. <paramref name="known"/> is false when nothing in the
    /// name said so (the caller then says the use was assumed).
    public static TextureUse UseFromName(string name, out bool known)
    {
        string n = name.ToLowerInvariant();
        bool Ends(params string[] s) => s.Any(x => n.EndsWith(x, StringComparison.Ordinal) || n.Contains(x + "_", StringComparison.Ordinal));
        known = true;
        if (Ends("_nrm", "_norm", "_normal", "_n")) return TextureUse.Normal;
        if (Ends("_rgh", "_ao", "_mask", "_msk", "_mtl", "_metal", "_spm", "_orm", "_gn", "_gn0", "_gn1", "_gn2", "_gn3", "_thc",
                 // glow masks and transmission: every one the game ships is UNORM (_Emm 141 of 141, _Trs 57 of 57)
                 "_emm", "_trs")) return TextureUse.Mask;
        if (Ends("_hgt", "_disp")) return TextureUse.Data;
        // glow colour: every _Emc the game ships is sRGB (310 of 310)
        if (Ends("_emc", "_emi", "_emission", "_emissive", "_glow")) return TextureUse.Emissive;
        if (Ends("_alb", "_abd", "_albedo", "_basecolor", "_base_color", "_diffuse", "_col", "_color", "_colour")) return TextureUse.Colour;
        known = false;
        return TextureUse.Colour;
    }

    // ------------------------------------------------------------------ the BC7 quality rule (COL-BC7Q)

    /// Levels at or under this many texels (64x64: N64-size textures, and every texture's small levels) are encoded at
    /// BC7's best quality. Measured on one thread: best costs 0.8 s on 64x32 (balanced 0.3 s) but 3.1 s on 128²
    /// (0.5 s), 9.4 s on 256² (1.6 s) and 28 s on 512² (6.4 s), so larger levels stay balanced; the gain is on small,
    /// sharp, few-colour images (a synthetic 64x32 tile: p99 ΔE 6.4 -> 3.2, worst 10.2 -> 6.4).
    public const int BestQualityTexels = 64 * 64;

    public static CompressionQuality QualityFor(int width, int height) =>
        (long)width * height <= BestQualityTexels ? CompressionQuality.BestQuality : CompressionQuality.Balanced;

    /// Part of every cache key: a change of the pipeline never reuses old encodes.
    public const string Version = "bcn-2.2.1|app-mips-linear-v1|bc7-best<=4096";

    // ------------------------------------------------------------------ prepare

    public static PreparedTexture Prepare(TextureRequest r)
    {
        var img = r.Image;
        if (img.W <= 0 || img.H <= 0 || img.Rgba.Length < img.W * img.H * 4) throw new ArgumentException("RGBA buffer does not match the size");
        var format = r.Format ?? (IsSrgb(r.Use) ? BntxBuilder.Format.Bc7Srgb : BntxBuilder.Format.Bc7Unorm);
        bool bc7 = format is BntxBuilder.Format.Bc7Srgb or BntxBuilder.Format.Bc7Unorm;
        var lossy = new List<string>();
        var alpha = r.Alpha;
        bool anyAlpha = AnyAlpha(img);
        if (alpha != AlphaUse.Data && !anyAlpha) alpha = AlphaUse.Data;

        string? key = r.Cache && (bc7 || format == BntxBuilder.Format.Bc5Unorm) ? EncodedTextureCache.Key(img.Rgba, img.W, img.H, (int)format,
            $"{Version}|{r.Use}|{alpha}|{r.Cutoff:0.####}|{r.Mipmaps}|{(r.Channels == null ? "" : Convert.ToHexString(r.Channels))}|{(r.Store == null ? 0 : 1)}") : null;
        byte[][]? blocks = key != null ? EncodedTextureCache.Get(key) : null;
        var coverageNotes = new List<string>();
        int levels;
        if (blocks == null)
        {
            var chain = r.Mipmaps ? BuildMips(img, r.Use, alpha, r.Cutoff, coverageNotes) : [img];
            var levelBlocks = new byte[chain.Count][];
            int t = r.Threads > 0 ? r.Threads : EncodeThreads.Budget;
            void Encode(int m, int threads) => levelBlocks[m] = EncodeLevel(r.Store != null ? r.Store(chain[m].Rgba) : chain[m].Rgba, chain[m].W, chain[m].H, format, threads);
            // the full-size level on most of the threads while the smaller ones (a third of the texels, the small ones
            // at best quality) run beside it on the rest: each 4x4 block is encoded on its own, so the bytes are the
            // same whatever the split
            if (ParallelLevels && chain.Count > 1 && t > 1)
            {
                int side = Math.Max(1, t / 3);
                Parallel.Invoke(() => Encode(0, Math.Max(1, t - side)), () => { for (int m = 1; m < chain.Count; m++) Encode(m, side); });
            }
            else for (int m = 0; m < chain.Count; m++) Encode(m, t);
            blocks = levelBlocks;
            if (key != null) EncodedTextureCache.Put(key, blocks);
            lossy.AddRange(coverageNotes);
            if (IsSrgb(r.Use) && bc7 && r.Store == null) lossy.AddRange(TopLevelError(r.Name, img, blocks[0]));
        }
        levels = blocks.Length;
        int bpb = format is BntxBuilder.Format.Bc4Unorm or BntxBuilder.Format.Bc1Srgb ? 8 : 16;
        byte[] chans = r.Channels ?? (format == BntxBuilder.Format.Bc4Unorm ? [BntxBuilder.R, BntxBuilder.R, BntxBuilder.R, BntxBuilder.R] : format == BntxBuilder.Format.Bc5Unorm ? [BntxBuilder.R, BntxBuilder.G, BntxBuilder.Zero, BntxBuilder.One] : [BntxBuilder.R, BntxBuilder.G, BntxBuilder.B, BntxBuilder.A]);
        var bntx = BntxBuilder.BuildRaw(r.Name, img.W, img.H, (uint)format, 4, 4, bpb, blocks, chans);
        string q = bc7 ? (QualityFor(img.W, img.H) == CompressionQuality.BestQuality ? "BC7 best quality (small texture)" : "BC7 balanced, best quality from the levels of 64x64 down") : format.ToString();
        string a = alpha switch
        {
            AlphaUse.CutOut => $"; cut-out at {r.Cutoff:0.##}: each level keeps its coverage",
            AlphaUse.Blend => "; see-through: colour averaged by alpha",
            _ when anyAlpha => $"; its alpha is kept as data (filtered on its own, colour untouched){(r.AlphaKnown ? "" : " - what it means isn't known here")}",
            _ => "",
        };
        string note = $"{r.Name}: {Describe(r.Use)}{(r.UseGuessed ? " - assumed from its name" : "")}, {levels} level(s){(levels > 1 ? (IsSrgb(r.Use) ? " built in linear light" : r.Use == TextureUse.Normal ? " averaged and renormalised" : " averaged as stored") : "")}{a}; {q}";
        return new PreparedTexture(bntx, (uint)format, levels, note, lossy);
    }

    static bool AnyAlpha(RgbaImage img)
    {
        for (int i = 3; i < img.Rgba.Length; i += 4) if (img.Rgba[i] < 255) return true;
        return false;
    }

    // ------------------------------------------------------------------ the game's picture limit

    /// The biggest picture any of the game's characters has: 1536x1536 in BC7 (Epona's leg hair; 2.36 MB, counted over
    /// every character texture). Past it the game keeps a character's picture at its smallest level: one flat colour.
    public const int MaxTexels = 1536 * 1536;
    /// An import's normal maps: twice as many pictures to encode, so smaller ones.
    public const int MaxNormalTexels = 1024 * 1024;

    /// The picture as it is, or shrunk evenly to <see cref="MaxTexels"/> (whole 4x4 blocks), averaged like the mips are.
    public static RgbaImage FitGame(RgbaImage img, TextureUse use, AlphaUse alpha, int most = MaxTexels)
    {
        if ((long)img.W * img.H <= most) return img;
        double s = Math.Sqrt(most / ((double)img.W * img.H));
        int nw = Math.Max(4, (int)(img.W * s + 1e-6) / 4 * 4), nh = Math.Max(4, (int)(img.H * s + 1e-6) / 4 * 4);
        var src = ToWorking(img, use); var o = new Texel[nw * nh];
        double fx = img.W / (double)nw, fy = img.H / (double)nh;
        Parallel.For(0, nh, y =>
        {
            double y0 = y * fy, y1 = Math.Min(img.H, y0 + fy);
            for (int x = 0; x < nw; x++)
            {
                // every source texel under the new one, by the share of it that lies there
                double x0 = x * fx, x1 = Math.Min(img.W, x0 + fx);
                Vector3 rgb = Vector3.Zero, plain = Vector3.Zero; float a = 0, all = 0;
                for (int sy = (int)y0; sy < y1; sy++)
                    for (int sx = (int)x0; sx < x1; sx++)
                    {
                        float part = (float)((Math.Min(y1, sy + 1) - Math.Max(y0, sy)) * (Math.Min(x1, sx + 1) - Math.Max(x0, sx)));
                        var t = src[sy * img.W + sx];
                        rgb += t.Rgb * part; plain += t.Plain * part; a += t.A * part; all += part;
                    }
                o[y * nw + x] = new Texel { Rgb = rgb / all, A = a / all, Plain = plain / all };
            }
        });
        return FromWorking(o, nw, nh, use, alpha);
    }

    // ------------------------------------------------------------------ stage 1 + 2: working space and the mip chain

    /// The mip chain of an image, every level as stored bytes in the use's colour space (level 0 is the image itself).
    /// <param name="notes">gets a line when a cut-out's coverage could not be kept within 2 % at some level</param>
    public static List<RgbaImage> BuildMips(RgbaImage img, TextureUse use, AlphaUse alpha, float cutoff, List<string>? notes = null)
    {
        var levels = new List<RgbaImage> { img };
        int w = img.W, h = img.H;
        var cur = ToWorking(img, use);
        int lim = (int)MathF.Ceiling(cutoff * 255 - 1e-3f);
        double target = alpha == AlphaUse.CutOut ? Coverage(cur, cutoff) : 0;
        double worst = 0; int worstLevel = 0;
        while (w > 1 || h > 1)
        {
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var next = Down(cur, w, h, nw, nh, use);
            bool[]? pass = alpha == AlphaUse.CutOut && target > 0 ? PassMask(next, nw, target) : null;
            var stored = FromWorking(next, nw, nh, use, alpha, pass, lim);
            if (alpha == AlphaUse.CutOut && target > 0)
            {
                int passed = 0;
                for (int i = 3; i < stored.Rgba.Length; i += 4) if (stored.Rgba[i] >= lim) passed++;
                double kept = passed / (double)(nw * nh) / target;
                // levels of 16 texels or fewer can't hold a share finely: only bigger ones are judged
                if (nw * nh > 16 && Math.Abs(kept - 1) > Math.Abs(worst)) { worst = kept - 1; worstLevel = levels.Count; }
            }
            levels.Add(stored);
            cur = next; w = nw; h = nh;
        }
        if (notes != null && Math.Abs(worst) > 0.02)
            notes.Add($"its cut-out coverage could only be kept within {Math.Abs(worst):P0} at mip {worstLevel} (too few texels show at that size)");
        return levels;
    }

    /// Linear-light working texel: RGB (premultiplied for colour), alpha, and the plain (not alpha-weighted) RGB for
    /// texels where alpha sums to nothing.
    public struct Texel { public Vector3 Rgb; public float A; public Vector3 Plain; }

    public static Texel[] ToWorking(RgbaImage img, TextureUse use)
    {
        var lut = ColourMath.LinearLut;
        var o = new Texel[img.W * img.H];
        for (int i = 0; i < o.Length; i++)
        {
            int k = i * 4;
            float a = img.Rgba[k + 3] / 255f;
            Vector3 v;
            if (IsSrgb(use)) v = new Vector3(lut[img.Rgba[k]], lut[img.Rgba[k + 1]], lut[img.Rgba[k + 2]]);
            else
            {
                v = new Vector3(img.Rgba[k], img.Rgba[k + 1], img.Rgba[k + 2]) / 255f;
                if (use == TextureUse.Normal)
                {
                    v = v * 2 - Vector3.One;
                    // a two-channel normal (no Z stored): Z from X and Y
                    if (v.LengthSquared() < 0.25f) v.Z = MathF.Sqrt(MathF.Max(0, 1 - v.X * v.X - v.Y * v.Y));
                }
            }
            o[i] = new Texel { Rgb = IsSrgb(use) ? v * a : v, A = a, Plain = v };
        }
        return o;
    }

    static Texel[] Down(Texel[] src, int w, int h, int nw, int nh, TextureUse use)
    {
        var o = new Texel[nw * nh];
        int fx = w > 1 ? 2 : 1, fy = h > 1 ? 2 : 1;
        Parallel.For(0, nh, y =>
        {
            for (int x = 0; x < nw; x++)
            {
                Vector3 rgb = Vector3.Zero, plain = Vector3.Zero; float a = 0; int n = 0;
                for (int dy = 0; dy < fy; dy++)
                    for (int dx = 0; dx < fx; dx++)
                    {
                        var t = src[Math.Min(h - 1, y * fy + dy) * w + Math.Min(w - 1, x * fx + dx)];
                        rgb += t.Rgb; plain += t.Plain; a += t.A; n++;
                    }
                o[y * nw + x] = new Texel { Rgb = rgb / n, A = a / n, Plain = plain / n };
            }
        });
        return o;
    }

    /// Working texels back to stored bytes.
    /// <param name="pass">a cut-out level: which texels pass the cut-off (<see cref="PassMask"/>); their alpha is set at
    /// least <see cref="AlphaMargin"/> above the limit <paramref name="cutLimit"/>, the others as far below it. A cut-out
    /// shader only tests alpha, and BC7's small alpha errors would otherwise flip texels that sit at the cut-off.</param>
    static RgbaImage FromWorking(Texel[] px, int w, int h, TextureUse use, AlphaUse alpha, bool[]? pass = null, int cutLimit = 128)
    {
        var o = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i++)
        {
            var t = px[i];
            Vector3 v;
            if (IsSrgb(use))
            {
                // alpha-weighted (premultiplied) colour divided back; with no alpha at all, the plain average
                v = alpha is AlphaUse.Blend or AlphaUse.CutOut ? (t.A > 1e-5f ? t.Rgb / t.A : t.Plain) : t.Plain;
                o[i * 4] = ColourMath.SrgbByte(v.X); o[i * 4 + 1] = ColourMath.SrgbByte(v.Y); o[i * 4 + 2] = ColourMath.SrgbByte(v.Z);
            }
            else
            {
                v = t.Rgb;
                if (use == TextureUse.Normal) { v = v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitZ; v = (v + Vector3.One) * 0.5f; }
                o[i * 4] = Unorm(v.X); o[i * 4 + 1] = Unorm(v.Y); o[i * 4 + 2] = Unorm(v.Z);
            }
            byte a8 = Unorm(MathF.Min(1, t.A));
            if (pass != null)
                a8 = pass[i] ? Math.Max(a8, (byte)Math.Min(255, cutLimit + AlphaMargin)) : Math.Min(a8, (byte)Math.Max(0, cutLimit - 1 - AlphaMargin));
            o[i * 4 + 3] = a8;
        }
        return new RgbaImage(w, h, o);
    }

    /// Levels a cut-out's smaller mips keep their alpha away from the cut-off (BC7 alpha error is a few levels).
    public const int AlphaMargin = 32;

    static byte Unorm(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255), 0, 255);

    static double Coverage(Texel[] px, float cutoff) => CoverageScaled(px, cutoff, 1f);

    /// Which texels of a cut-out level pass: the <paramref name="target"/> share of them with the highest averaged
    /// alpha (coverage-preserving mips, like Castaño's alpha rescale, but exact: texels with the same alpha - many, where
    /// thin strands average to exactly half - are split by a 4x4 ordered-dither pattern instead of all passing or none).
    static bool[] PassMask(Texel[] px, int w, double target)
    {
        int n = px.Length, keep = (int)Math.Round(target * n);
        var idx = new int[n];
        var key = new float[n];
        for (int i = 0; i < n; i++) { idx[i] = i; key[i] = -(px[i].A + Bayer[(i / w & 3) * 4 + (i % w & 3)] * 1e-4f); }
        Array.Sort(key, idx);
        var pass = new bool[n];
        for (int k = 0; k < keep && k < n; k++) if (px[idx[k]].A > 0) pass[idx[k]] = true;
        return pass;
    }

    static readonly float[] Bayer = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];

    static double CoverageScaled(Texel[] px, float cutoff, float s)
    {
        float lim = MathF.Ceiling(cutoff * 255 - 1e-3f);
        int n = 0;
        foreach (var t in px) if (MathF.Round(MathF.Min(1, t.A * s) * 255) >= lim) n++;
        return n / (double)px.Length;
    }

    // ------------------------------------------------------------------ stage 3: encode one level

    static byte[] EncodeLevel(byte[] rgba, int w, int h, BntxBuilder.Format format, int threads)
    {
        var enc = new BcEncoder(format switch
        {
            BntxBuilder.Format.Bc4Unorm => CompressionFormat.Bc4,
            BntxBuilder.Format.Bc5Unorm => CompressionFormat.Bc5,
            BntxBuilder.Format.Bc1Srgb => CompressionFormat.Bc1,
            _ => CompressionFormat.Bc7,
        });
        enc.OutputOptions.GenerateMipMaps = false;
        enc.OutputOptions.Quality = format is BntxBuilder.Format.Bc7Srgb or BntxBuilder.Format.Bc7Unorm ? QualityFor(w, h) : CompressionQuality.Balanced;
        enc.Options.IsParallel = threads > 1;
        enc.Options.TaskCount = Math.Max(1, threads);
        return enc.EncodeToRawBytes(rgba, w, h, PixelFormat.Rgba32)[0];
    }

    /// The written top level against the source (colour textures): a line when BC7 moved some colours noticeably
    /// (p99 ΔE above 6 or a worst ΔE above 20, sampled on up to 65,536 texels that show).
    static IEnumerable<string> TopLevelError(string name, RgbaImage img, byte[] blocks)
    {
        var px = new BCnEncoder.Decoder.BcDecoder().DecodeRaw(blocks, img.W, img.H, CompressionFormat.Bc7);
        var lut = ColourMath.LinearLut;
        int n = img.W * img.H, step = Math.Max(1, n / 65536);
        var de = new List<float>(Math.Min(n, 65536));
        for (int i = 0; i < n; i += step)
        {
            if (img.Rgba[i * 4 + 3] < 8) continue;
            var a = ShadingMatch.Lab(new Vector3(lut[img.Rgba[i * 4]], lut[img.Rgba[i * 4 + 1]], lut[img.Rgba[i * 4 + 2]]));
            var b = ShadingMatch.Lab(new Vector3(lut[px[i].r], lut[px[i].g], lut[px[i].b]));
            de.Add(Vector3.Distance(a, b));
        }
        if (de.Count == 0) yield break;
        de.Sort();
        float p99 = de[Math.Min(de.Count - 1, (int)(de.Count * 0.99))], max = de[^1];
        if (p99 > 6 || max > 20)
            yield return $"{name}: BC7 compression changed some colours noticeably (p99 ΔE {p99:0.#}, worst {max:0.#})";
    }
}
