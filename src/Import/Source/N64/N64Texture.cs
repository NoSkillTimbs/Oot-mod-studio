namespace OotModStudio.Import.Source.N64;

/// N64 texel formats decoded to RGBA8 (row 0 = top, like the texture's own t = 0).
public static class N64Texture
{
    public const int FmtRgba = 0, FmtYuv = 1, FmtCi = 2, FmtIa = 3, FmtI = 4;
    public const int Siz4 = 0, Siz8 = 1, Siz16 = 2, Siz32 = 3;

    public static int Bits(int siz) => 4 << siz;

    public static string Name(int fmt, int siz) =>
        (fmt switch { FmtRgba => "RGBA", FmtYuv => "YUV", FmtCi => "CI", FmtIa => "IA", FmtI => "I", _ => "?" }) + Bits(siz);

    /// Decodes w x h texels. <paramref name="rowStride"/> = bytes from one row to the next in the source.
    /// CI formats read their colours from <paramref name="tlut"/> (16-bit entries, RGBA5551 or IA88 by
    /// <paramref name="tlutIa"/>); without a palette they show as grey ramps.
    public static byte[] Decode(N64Ptr src, int rowStride, int w, int h, int fmt, int siz, N64Ptr? tlut = null, bool tlutIa = false)
    {
        var o = new byte[w * h * 4];
        // formats the RDP treats as something else
        if (fmt == FmtRgba && siz < Siz16) fmt = FmtI;
        if (fmt == FmtCi && siz >= Siz16) fmt = FmtRgba;
        if (fmt == FmtIa && siz == Siz32) fmt = FmtRgba;
        if (fmt == FmtI && siz >= Siz16) fmt = FmtIa;
        if (fmt == FmtYuv) fmt = FmtRgba;
        for (int y = 0; y < h; y++)
        {
            var row = src.Add(y * rowStride);
            for (int x = 0; x < w; x++)
            {
                byte r, g, b, a;
                switch (fmt, siz)
                {
                    case (FmtRgba, Siz16):
                    {
                        ushort c = row.U16(x * 2);
                        (r, g, b, a) = Rgba5551(c);
                        break;
                    }
                    case (FmtRgba, _):
                    {
                        uint c = row.U32(x * 4);
                        r = (byte)(c >> 24); g = (byte)(c >> 16); b = (byte)(c >> 8); a = (byte)c;
                        break;
                    }
                    case (FmtCi, Siz4):
                    case (FmtCi, Siz8):
                    {
                        int idx = siz == Siz4 ? Nibble(row, x) : row.U8(x);
                        if (tlut is { } p)
                        {
                            ushort c = p.U16(idx * 2);
                            if (tlutIa) { r = g = b = (byte)(c >> 8); a = (byte)c; }
                            else (r, g, b, a) = Rgba5551(c);
                        }
                        else { r = g = b = (byte)(siz == Siz4 ? idx * 17 : idx); a = 255; }
                        break;
                    }
                    case (FmtIa, Siz4):
                    {
                        int v = Nibble(row, x);
                        r = g = b = (byte)((v >> 1) * 255 / 7); a = (v & 1) != 0 ? (byte)255 : (byte)0;
                        break;
                    }
                    case (FmtIa, Siz8):
                    {
                        int v = row.U8(x);
                        r = g = b = (byte)((v >> 4) * 17); a = (byte)((v & 15) * 17);
                        break;
                    }
                    case (FmtIa, _):
                    {
                        ushort v = row.U16(x * 2);
                        r = g = b = (byte)(v >> 8); a = (byte)v;
                        break;
                    }
                    case (FmtI, Siz4):
                    {
                        int v = Nibble(row, x) * 17;
                        r = g = b = a = (byte)v;
                        break;
                    }
                    default:   // I8
                    {
                        r = g = b = a = row.U8(x);
                        break;
                    }
                }
                int k = (y * w + x) * 4;
                o[k] = r; o[k + 1] = g; o[k + 2] = b; o[k + 3] = a;
            }
        }
        return o;
    }

    static int Nibble(N64Ptr row, int x) { int v = row.U8(x >> 1); return (x & 1) == 0 ? v >> 4 : v & 15; }

    static (byte, byte, byte, byte) Rgba5551(ushort c)
    {
        int r = c >> 11 & 31, g = c >> 6 & 31, b = c >> 1 & 31;
        return ((byte)(r << 3 | r >> 2), (byte)(g << 3 | g >> 2), (byte)(b << 3 | b >> 2), (c & 1) != 0 ? (byte)255 : (byte)0);
    }

    /// Bytes per row of a w-texel line of the given size.
    public static int RowBytes(int w, int siz) => (w * Bits(siz) + 7) / 8;

    /// Doubles an image along an axis with a mirrored copy (N64 mirror wrap = repeat over twice the size).
    public static (int W, int H, byte[] Rgba) Mirror((int W, int H, byte[] Rgba) img, bool s, bool t)
    {
        var (w, h, src) = img;
        int nw = s ? w * 2 : w, nh = t ? h * 2 : h;
        var o = new byte[nw * nh * 4];
        for (int y = 0; y < nh; y++)
            for (int x = 0; x < nw; x++)
            {
                int sx = x < w ? x : 2 * w - 1 - x, sy = y < h ? y : 2 * h - 1 - y;
                Buffer.BlockCopy(src, (sy * w + sx) * 4, o, (y * nw + x) * 4, 4);
            }
        return (nw, nh, o);
    }
}
