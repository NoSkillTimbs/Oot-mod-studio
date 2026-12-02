using System.Buffers.Binary;

namespace OotModStudio.Games.Ctr;

public enum PicaFormat { RGBA8, RGB8, RGBA5551, RGB565, RGBA4444, LA8, HILO8, L8, A8, LA4, L4, A4, ETC1, ETC1A4 }

/// PICA200 (3DS GPU) texture formats: 8x8 tiles in Morton order (ETC1: four 4x4 blocks per tile), rows stored
/// bottom-up (GL style). Decode returns RGBA8 top row first; Encode takes the same.
public static class CtrTexture
{
    public static PicaFormat? FromGl(uint gl) => gl switch
    {
        0x0000675A => PicaFormat.ETC1, 0x0000675B => PicaFormat.ETC1A4, 0x14016754 => PicaFormat.RGB8, 0x14016752 => PicaFormat.RGBA8,
        0x80336752 => PicaFormat.RGBA4444, 0x80346752 => PicaFormat.RGBA5551, 0x83636754 => PicaFormat.RGB565, 0x14016756 => PicaFormat.A8,
        0x67616756 => PicaFormat.A4, 0x14016757 => PicaFormat.L8, 0x67616757 => PicaFormat.L4, 0x14016758 => PicaFormat.LA8,
        0x67606758 => PicaFormat.LA4, 0x14016759 => PicaFormat.HILO8, _ => null,
    };

    public static int ByteSize(PicaFormat f, int w, int h) => f switch
    {
        PicaFormat.RGBA8 => w * h * 4, PicaFormat.RGB8 => w * h * 3, PicaFormat.ETC1 => w * h / 2, PicaFormat.ETC1A4 => w * h,
        PicaFormat.RGBA4444 or PicaFormat.RGBA5551 or PicaFormat.RGB565 or PicaFormat.HILO8 or PicaFormat.LA8 => w * h * 2,
        PicaFormat.A8 or PicaFormat.L8 or PicaFormat.LA4 => w * h,
        _ => w * h / 2,
    };

    static int Morton(int i) => (i >> 2 & 4) | (i >> 1 & 2) | (i & 1);   // 0a0b0c -> abc

    /// Texel position (x, y in storage order) for each linear index in a tiled image.
    static IEnumerable<(int X, int Y)> Tiled(int w, int h)
    {
        for (int ty = 0; ty < h; ty += 8)
            for (int tx = 0; tx < w; tx += 8)
                for (int i = 0; i < 64; i++) yield return (tx + Morton(i), ty + Morton(i >> 1));
    }

    static byte E4(int n) => (byte)(n << 4 | n);
    static byte E5(int n) => (byte)(n << 3 | n >> 2);
    static byte E6(int n) => (byte)(n << 2 | n >> 4);

    public static byte[] Decode(PicaFormat f, int w, int h, ReadOnlySpan<byte> src)
    {
        var px = new byte[w * h * 4];
        if (f is PicaFormat.ETC1 or PicaFormat.ETC1A4) DecodeEtc1(px, w, h, src, f == PicaFormat.ETC1A4);
        else
        {
            int k = 0;
            foreach (var (x, y) in Tiled(w, h))
            {
                int o = (y * w + x) * 4;
                byte r = 255, g = 255, b = 255, a = 255;
                switch (f)
                {
                    case PicaFormat.RGBA8: a = src[k]; b = src[k + 1]; g = src[k + 2]; r = src[k + 3]; k += 4; break;
                    case PicaFormat.RGB8: b = src[k]; g = src[k + 1]; r = src[k + 2]; k += 3; break;
                    case PicaFormat.RGBA4444: { int p = src[k] | src[k + 1] << 8; r = E4(p >> 12 & 15); g = E4(p >> 8 & 15); b = E4(p >> 4 & 15); a = E4(p & 15); k += 2; break; }
                    case PicaFormat.RGBA5551: { int p = src[k] | src[k + 1] << 8; r = E5(p >> 11 & 31); g = E5(p >> 6 & 31); b = E5(p >> 1 & 31); a = (p & 1) != 0 ? (byte)255 : (byte)0; k += 2; break; }
                    case PicaFormat.RGB565: { int p = src[k] | src[k + 1] << 8; r = E5(p >> 11 & 31); g = E6(p >> 5 & 63); b = E5(p & 31); k += 2; break; }
                    case PicaFormat.LA8: a = src[k]; r = g = b = src[k + 1]; k += 2; break;
                    case PicaFormat.HILO8: r = src[k + 1]; g = src[k]; b = 255; k += 2; break;
                    case PicaFormat.L8: r = g = b = src[k]; k++; break;
                    case PicaFormat.A8: a = src[k]; k++; break;
                    case PicaFormat.LA4: r = g = b = E4(src[k] >> 4); a = E4(src[k] & 15); k++; break;
                    case PicaFormat.L4: { int n = (k & 1) != 0 ? src[k >> 1] >> 4 : src[k >> 1] & 15; r = g = b = E4(n); k++; break; }
                    case PicaFormat.A4: { int n = (k & 1) != 0 ? src[k >> 1] >> 4 : src[k >> 1] & 15; a = E4(n); k++; break; }
                }
                px[o] = r; px[o + 1] = g; px[o + 2] = b; px[o + 3] = a;
            }
        }
        return FlipRows(px, w, h);
    }

    public static byte[] Encode(PicaFormat f, int w, int h, byte[] rgbaTopFirst)
    {
        var px = FlipRows(rgbaTopFirst, w, h);
        var o = new byte[ByteSize(f, w, h)];
        if (f is PicaFormat.ETC1 or PicaFormat.ETC1A4) { EncodeEtc1(o, px, w, h, f == PicaFormat.ETC1A4); return o; }
        int k = 0;
        foreach (var (x, y) in Tiled(w, h))
        {
            int i = (y * w + x) * 4;
            byte r = px[i], g = px[i + 1], b = px[i + 2], a = px[i + 3];
            byte l = (byte)((r * 299 + g * 587 + b * 114 + 500) / 1000);
            switch (f)
            {
                case PicaFormat.RGBA8: o[k] = a; o[k + 1] = b; o[k + 2] = g; o[k + 3] = r; k += 4; break;
                case PicaFormat.RGB8: o[k] = b; o[k + 1] = g; o[k + 2] = r; k += 3; break;
                case PicaFormat.RGBA4444: W16(o, k, r >> 4 << 12 | g >> 4 << 8 | b >> 4 << 4 | a >> 4); k += 2; break;
                case PicaFormat.RGBA5551: W16(o, k, r >> 3 << 11 | g >> 3 << 6 | b >> 3 << 1 | (a >= 128 ? 1 : 0)); k += 2; break;
                case PicaFormat.RGB565: W16(o, k, r >> 3 << 11 | g >> 2 << 5 | b >> 3); k += 2; break;
                case PicaFormat.LA8: o[k] = a; o[k + 1] = l; k += 2; break;
                case PicaFormat.HILO8: o[k] = g; o[k + 1] = r; k += 2; break;
                case PicaFormat.L8: o[k++] = l; break;
                case PicaFormat.A8: o[k++] = a; break;
                case PicaFormat.LA4: o[k++] = (byte)(l >> 4 << 4 | a >> 4); break;
                case PicaFormat.L4: o[k >> 1] |= (byte)((k & 1) != 0 ? (l >> 4) << 4 : l >> 4); k++; break;
                case PicaFormat.A4: o[k >> 1] |= (byte)((k & 1) != 0 ? (a >> 4) << 4 : a >> 4); k++; break;
            }
        }
        return o;
    }

    static void W16(byte[] o, int k, int v) { o[k] = (byte)v; o[k + 1] = (byte)(v >> 8); }

    public static byte[] FlipRows(byte[] px, int w, int h)
    {
        var o = new byte[px.Length];
        for (int y = 0; y < h; y++) Buffer.BlockCopy(px, y * w * 4, o, (h - 1 - y) * w * 4, w * 4);
        return o;
    }

    // ---------------------------------------------------------------------- ETC1

    static readonly int[][] Tables =
    [
        [2, 8, -2, -8], [5, 17, -5, -17], [9, 29, -9, -29], [13, 42, -13, -42],
        [18, 60, -18, -60], [24, 80, -24, -80], [33, 106, -33, -106], [47, 183, -47, -183],
    ];

    static void DecodeEtc1(byte[] px, int w, int h, ReadOnlySpan<byte> src, bool alpha)
    {
        int offs = 0;
        for (int ty = 0; ty < h; ty += 8)
            for (int tx = 0; tx < w; tx += 8)
                for (int by = 0; by < 8; by += 4)
                    for (int bx = 0; bx < 8; bx += 4)
                    {
                        ulong a64 = ulong.MaxValue;
                        if (alpha) { a64 = BinaryPrimitives.ReadUInt64LittleEndian(src[offs..]); offs += 8; }
                        uint w2 = BinaryPrimitives.ReadUInt32LittleEndian(src[offs..]), w1 = BinaryPrimitives.ReadUInt32LittleEndian(src[(offs + 4)..]);
                        offs += 8;
                        var (c1, c2) = BaseColours(w1);
                        bool flip = (w1 & 1) != 0;
                        var t1 = Tables[w1 >> 5 & 7]; var t2 = Tables[w1 >> 2 & 7];
                        for (int i = 0; i < 16; i++)
                        {
                            int y = i & 3, x = i >> 2;
                            int look = (int)((w2 >> (16 + i) & 1) << 1 | (w2 >> i & 1));
                            bool second = flip ? (y & 2) != 0 : (x & 2) != 0;
                            var c = second ? c2 : c1; int m = (second ? t2 : t1)[look];
                            int X = tx + bx + x, Y = ty + by + y;
                            if (X >= w || Y >= h) continue;
                            int o = (Y * w + X) * 4;
                            px[o] = Clamp(c.R + m); px[o + 1] = Clamp(c.G + m); px[o + 2] = Clamp(c.B + m);
                            // alpha nibbles: column-major, 16 x 4 bits
                            int ai = x * 4 + y;
                            px[o + 3] = alpha ? E4((int)(a64 >> (ai * 4) & 15)) : (byte)255;
                        }
                    }
    }

    static byte Clamp(int v) => (byte)Math.Clamp(v, 0, 255);

    static ((int R, int G, int B), (int R, int G, int B)) BaseColours(uint w1)
    {
        if ((w1 & 2) != 0)
        {
            int r = (int)(w1 >> 27 & 31), g = (int)(w1 >> 19 & 31), b = (int)(w1 >> 11 & 31);
            int dr = (int)(w1 >> 24 & 7) << 29 >> 29, dg = (int)(w1 >> 16 & 7) << 29 >> 29, db = (int)(w1 >> 8 & 7) << 29 >> 29;
            return ((E5(r), E5(g), E5(b)), (E5(Math.Clamp(r + dr, 0, 31)), E5(Math.Clamp(g + dg, 0, 31)), E5(Math.Clamp(b + db, 0, 31))));
        }
        return ((E4((int)(w1 >> 28 & 15)), E4((int)(w1 >> 20 & 15)), E4((int)(w1 >> 12 & 15))),
                (E4((int)(w1 >> 24 & 15)), E4((int)(w1 >> 16 & 15)), E4((int)(w1 >> 8 & 15))));
    }

    static void EncodeEtc1(byte[] o, byte[] px, int w, int h, bool alpha)
    {
        int offs = 0;
        Span<int> blk = stackalloc int[16 * 4];
        for (int ty = 0; ty < h; ty += 8)
            for (int tx = 0; tx < w; tx += 8)
                for (int by = 0; by < 8; by += 4)
                    for (int bx = 0; bx < 8; bx += 4)
                    {
                        // block texels by ETC index i (x = i >> 2, y = i & 3)
                        ulong a64 = 0;
                        for (int i = 0; i < 16; i++)
                        {
                            int x = Math.Min(w - 1, tx + bx + (i >> 2)), y = Math.Min(h - 1, ty + by + (i & 3));
                            int k = (y * w + x) * 4;
                            blk[i * 4] = px[k]; blk[i * 4 + 1] = px[k + 1]; blk[i * 4 + 2] = px[k + 2]; blk[i * 4 + 3] = px[k + 3];
                            a64 |= (ulong)(px[k + 3] >> 4) << ((i >> 2) * 4 + (i & 3)) * 4;
                        }
                        if (alpha) { BinaryPrimitives.WriteUInt64LittleEndian(o.AsSpan(offs), a64); offs += 8; }
                        var (pw, cw) = EncodeBlock(blk);
                        BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(offs), pw);
                        BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(offs + 4), cw);
                        offs += 8;
                    }
    }

    /// Brute-force ETC1 block: both split directions, individual (4-bit) and differential (5+3-bit) base colours,
    /// every intensity table per half; the lowest squared error wins.
    static (uint Pixels, uint Control) EncodeBlock(ReadOnlySpan<int> blk)
    {
        long bestErr = long.MaxValue; uint bestP = 0, bestC = 0;
        Span<int> idx = stackalloc int[16];
        for (int flip = 0; flip < 2; flip++)
        {
            // the two halves' average colours
            Span<int> sum = stackalloc int[6];
            for (int i = 0; i < 16; i++)
            {
                int x = i >> 2, y = i & 3;
                int half = flip == 1 ? y >> 1 : x >> 1;
                sum[half * 3] += blk[i * 4]; sum[half * 3 + 1] += blk[i * 4 + 1]; sum[half * 3 + 2] += blk[i * 4 + 2];
            }
            for (int diff = 0; diff < 2; diff++)
            {
                int[] q1 = new int[3], q2 = new int[3];
                (int, int, int) b1, b2;
                if (diff == 0)
                {
                    for (int c = 0; c < 3; c++) { q1[c] = Math.Clamp((sum[c] / 8 * 15 + 127) / 255, 0, 15); q2[c] = Math.Clamp((sum[3 + c] / 8 * 15 + 127) / 255, 0, 15); }
                    b1 = (E4(q1[0]), E4(q1[1]), E4(q1[2])); b2 = (E4(q2[0]), E4(q2[1]), E4(q2[2]));
                }
                else
                {
                    bool ok = true;
                    for (int c = 0; c < 3; c++)
                    {
                        q1[c] = Math.Clamp((sum[c] / 8 * 31 + 127) / 255, 0, 31); q2[c] = Math.Clamp((sum[3 + c] / 8 * 31 + 127) / 255, 0, 31);
                        int d = q2[c] - q1[c];
                        if (d < -4 || d > 3) ok = false;
                    }
                    if (!ok) continue;
                    b1 = (E5(q1[0]), E5(q1[1]), E5(q1[2])); b2 = (E5(q2[0]), E5(q2[1]), E5(q2[2]));
                }
                long err = 0; int t1 = 0, t2 = 0;
                Span<int> sel = stackalloc int[16];
                for (int half = 0; half < 2; half++)
                {
                    var bc = half == 0 ? b1 : b2;
                    long bestH = long.MaxValue; int bestT = 0;
                    Span<int> hs = stackalloc int[16];
                    for (int t = 0; t < 8; t++)
                    {
                        long e = 0;
                        for (int i = 0; i < 16; i++)
                        {
                            int x = i >> 2, y = i & 3;
                            if ((flip == 1 ? y >> 1 : x >> 1) != half) continue;
                            long be = long.MaxValue; int bs = 0;
                            for (int s = 0; s < 4; s++)
                            {
                                int m = Tables[t][s];
                                long dr = Clamp(bc.Item1 + m) - blk[i * 4], dg = Clamp(bc.Item2 + m) - blk[i * 4 + 1], db = Clamp(bc.Item3 + m) - blk[i * 4 + 2];
                                long ee = dr * dr * 3 + dg * dg * 4 + db * db * 2;
                                if (ee < be) { be = ee; bs = s; }
                            }
                            e += be; hs[i] = bs;
                        }
                        if (e < bestH) { bestH = e; bestT = t; for (int i = 0; i < 16; i++) if ((flip == 1 ? (i & 3) >> 1 : (i >> 2) >> 1) == half) sel[i] = hs[i]; }
                    }
                    err += bestH;
                    if (half == 0) t1 = bestT; else t2 = bestT;
                }
                if (err < bestErr)
                {
                    bestErr = err;
                    uint c = (uint)flip | (uint)diff << 1 | (uint)t2 << 2 | (uint)t1 << 5;
                    if (diff == 0)
                        c |= (uint)q1[0] << 28 | (uint)q2[0] << 24 | (uint)q1[1] << 20 | (uint)q2[1] << 16 | (uint)q1[2] << 12 | (uint)q2[2] << 8;
                    else
                        c |= (uint)q1[0] << 27 | (uint)((q2[0] - q1[0]) & 7) << 24 | (uint)q1[1] << 19 | (uint)((q2[1] - q1[1]) & 7) << 16
                             | (uint)q1[2] << 11 | (uint)((q2[2] - q1[2]) & 7) << 8;
                    uint p = 0;
                    for (int i = 0; i < 16; i++) { int s = sel[i]; p |= (uint)(s & 1) << i | (uint)(s >> 1) << (16 + i); }
                    bestP = p; bestC = c;
                }
            }
        }
        return (bestP, bestC);
    }
}
