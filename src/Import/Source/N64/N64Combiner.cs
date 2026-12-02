using System.Numerics;

namespace OotModStudio.Import.Source.N64;

/// The RDP colour combiner, (A - B) * C + D per cycle, evaluated over a material's texture to bake the constant
/// inputs (primitive / environment colours, a second texture) into one albedo image. Shade (lighting or vertex
/// colour) is taken as white: lighting is the game's job, vertex colours travel on the mesh.
public static class N64Combiner
{
    public readonly record struct Inputs(bool Texel0, bool Texel1, bool Shade, bool ShadeAlpha);

    readonly record struct Cycle(int A, int B, int C, int D, int Aa, int Ab, int Ac, int Ad);

    static (Cycle C0, Cycle C1) Decode(uint w0, uint w1) => (
        new Cycle((int)(w0 >> 20 & 0xF), (int)(w1 >> 28 & 0xF), (int)(w0 >> 15 & 0x1F), (int)(w1 >> 15 & 7),
                  (int)(w0 >> 12 & 7), (int)(w1 >> 12 & 7), (int)(w0 >> 9 & 7), (int)(w1 >> 9 & 7)),
        new Cycle((int)(w0 >> 5 & 0xF), (int)(w1 >> 24 & 0xF), (int)(w0 & 0x1F), (int)(w1 >> 6 & 7),
                  (int)(w1 >> 21 & 7), (int)(w1 >> 3 & 7), (int)(w1 >> 18 & 7), (int)(w1 & 7)));

    static IEnumerable<Cycle> Active(MaterialState m)
    {
        var (c0, c1) = Decode(m.CombineW0, m.CombineW1);
        yield return c0;
        if (m.TwoCycle) yield return c1;
    }

    public static Inputs Uses(MaterialState m)
    {
        bool t0 = false, t1 = false, sh = false, sha = false;
        foreach (var c in Active(m))
        {
            void Rgb(int v, bool isC)
            {
                if (v == 1 || isC && v == 8) t0 = true;
                if (v == 2 || isC && v == 9) t1 = true;
                if (v == 4) sh = true;
                if (isC && v == 11) sha = true;
            }
            void Alpha(int v, bool isC)
            {
                if (v == 1) t0 = true;
                if (v == 2) t1 = true;
                if (v == 4) sha = true;
            }
            bool mulZero = c.C is >= 16;   // (A - B) * 0 + D: A and B unused
            if (!mulZero) { Rgb(c.A, false); Rgb(c.B, false); Rgb(c.C, true); }
            Rgb(c.D, false);
            bool aMulZero = c.Ac == 7;
            if (!aMulZero) { Alpha(c.Aa, false); Alpha(c.Ab, false); Alpha(c.Ac, true); }
            Alpha(c.Ad, false);
        }
        return new Inputs(t0, t1, sh, sha);
    }

    /// True when the combiner's colour reads the environment colour (Link: the worn tunic's colour) in a term that
    /// counts: A, B or C of a cycle whose multiplier isn't zero, or D.
    public static bool UsesEnvironment(MaterialState m)
    {
        foreach (var c in Active(m))
        {
            bool mulZero = c.C is >= 16;
            if (!mulZero && (c.A == 5 || c.B == 5 || c.C == 5)) return true;
            if (c.D == 5) return true;
        }
        return false;
    }

    /// The material's albedo: its texture (mirrored copies laid out when the tile mirrors) run through the combiner.
    public static (int W, int H, byte[] Rgba) Bake(MaterialState m)
    {
        (int W, int H, byte[] Rgba)? I(TileImage? t) => t == null ? null : N64Texture.Mirror((t.W, t.H, t.Rgba), t.MirrorS, t.MirrorT);
        var t0 = I(m.Tex0); var t1 = I(m.Tex1);
        var basis = t0 ?? t1;
        int w = basis?.W ?? 4, h = basis?.H ?? 4;
        var o = new byte[w * h * 4];
        var cycles = Active(m).ToArray();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Vector4 s0 = Sample(t0, x, y, w, h), s1 = Sample(t1 ?? t0, x, y, w, h);
                Vector4 comb = Vector4.Zero;
                foreach (var c in cycles) comb = Eval(c, comb, s0, s1, m);
                comb = Vector4.Clamp(comb, Vector4.Zero, Vector4.One);
                int k = (y * w + x) * 4;
                o[k] = (byte)MathF.Round(comb.X * 255); o[k + 1] = (byte)MathF.Round(comb.Y * 255);
                o[k + 2] = (byte)MathF.Round(comb.Z * 255); o[k + 3] = (byte)MathF.Round(comb.W * 255);
            }
        return (w, h, o);
    }

    static Vector4 Sample((int W, int H, byte[] Rgba)? img, int x, int y, int w, int h)
    {
        if (img is not { } t) return Vector4.One;
        int sx = t.W == w ? x : x * t.W / w, sy = t.H == h ? y : y * t.H / h;
        int k = (sy * t.W + sx) * 4;
        return new Vector4(t.Rgba[k], t.Rgba[k + 1], t.Rgba[k + 2], t.Rgba[k + 3]) / 255f;
    }

    static Vector4 Eval(Cycle c, Vector4 comb, Vector4 t0, Vector4 t1, MaterialState m)
    {
        Vector3 shade = Vector3.One;
        Vector3 Col(int v) => v switch
        {
            0 => V3(comb), 1 => V3(t0), 2 => V3(t1), 3 => V3(m.Prim), 4 => shade, 5 => V3(m.Env), 6 => Vector3.One, _ => Vector3.Zero,
        };
        Vector3 ColB(int v) => v switch { 0 => V3(comb), 1 => V3(t0), 2 => V3(t1), 3 => V3(m.Prim), 4 => shade, 5 => V3(m.Env), _ => Vector3.Zero };
        Vector3 ColC(int v) => v switch
        {
            0 => V3(comb), 1 => V3(t0), 2 => V3(t1), 3 => V3(m.Prim), 4 => shade, 5 => V3(m.Env), 6 => Vector3.One,
            7 => new Vector3(comb.W), 8 => new Vector3(t0.W), 9 => new Vector3(t1.W), 10 => new Vector3(m.Prim.W), 11 => Vector3.One,
            12 => new Vector3(m.Env.W), 13 => Vector3.Zero, 14 => new Vector3(m.PrimLodFrac), 15 => Vector3.One, _ => Vector3.Zero,
        };
        Vector3 ColD(int v) => v switch { 0 => V3(comb), 1 => V3(t0), 2 => V3(t1), 3 => V3(m.Prim), 4 => shade, 5 => V3(m.Env), 6 => Vector3.One, _ => Vector3.Zero };
        float Al(int v) => v switch { 0 => comb.W, 1 => t0.W, 2 => t1.W, 3 => m.Prim.W, 4 => 1, 5 => m.Env.W, 6 => 1, _ => 0 };
        float AlC(int v) => v switch { 0 => 0, 1 => t0.W, 2 => t1.W, 3 => m.Prim.W, 4 => 1, 5 => m.Env.W, 6 => m.PrimLodFrac, _ => 0 };
        var rgb = (Col(c.A) - ColB(c.B)) * ColC(c.C) + ColD(c.D);
        float a = (Al(c.Aa) - Al(c.Ab)) * AlC(c.Ac) + Al(c.Ad);
        return new Vector4(rgb, a);
    }

    static Vector3 V3(Vector4 v) => new(v.X, v.Y, v.Z);
}
