using StbImageSharp;
using StbImageWriteSharp;

namespace OotModStudio.Platform;

/// Cross-platform RGBA8 image decode, PNG encode, and downscaling backed by StbImageSharp / StbImageWriteSharp.
public static class ImageCodec
{
    public static (int Width, int Height, byte[] Rgba)? Decode(byte[] data, out string? error)
    {
        error = null;
        try
        {
            var img = ImageResult.FromMemory(data, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            if (img == null || img.Width <= 0 || img.Height <= 0)
            {
                error = "unreadable image";
                return null;
            }
            return (img.Width, img.Height, img.Data);
        }
        catch (Exception e)
        {
            error = $"unreadable image ({e.Message})";
            return null;
        }
    }

    public static byte[] EncodePng(int width, int height, byte[] rgba, bool opaque = false)
    {
        byte[] src = rgba;
        if (opaque)
        {
            src = (byte[])rgba.Clone();
            for (int i = 3; i < src.Length; i += 4) src[i] = 255;
        }
        using var ms = new MemoryStream();
        var writer = new ImageWriter();
        writer.WritePng(src, width, height, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, ms);
        return ms.ToArray();
    }

    /// Downscales RGBA8 so max(width, height) <= maxSize using area/bilinear sampling; returns input unchanged if already within bounds.
    public static (int Width, int Height, byte[] Rgba) DownscaleIfNeeded(int width, int height, byte[] rgba, int maxSize)
    {
        if (maxSize <= 0 || (width <= maxSize && height <= maxSize))
            return (width, height, rgba);

        double scale = Math.Min(maxSize / (double)width, maxSize / (double)height);
        int nw = Math.Max(1, (int)Math.Round(width * scale));
        int nh = Math.Max(1, (int)Math.Round(height * scale));
        var dst = new byte[nw * nh * 4];

        float sx = width / (float)nw;
        float sy = height / (float)nh;
        for (int y = 0; y < nh; y++)
        {
            float fy = (y + 0.5f) * sy - 0.5f;
            int y0 = Math.Clamp((int)MathF.Floor(fy), 0, height - 1);
            int y1 = Math.Clamp(y0 + 1, 0, height - 1);
            float wy = Math.Clamp(fy - y0, 0f, 1f);

            for (int x = 0; x < nw; x++)
            {
                float fx = (x + 0.5f) * sx - 0.5f;
                int x0 = Math.Clamp((int)MathF.Floor(fx), 0, width - 1);
                int x1 = Math.Clamp(x0 + 1, 0, width - 1);
                float wx = Math.Clamp(fx - x0, 0f, 1f);

                int i00 = (y0 * width + x0) * 4;
                int i10 = (y0 * width + x1) * 4;
                int i01 = (y1 * width + x0) * 4;
                int i11 = (y1 * width + x1) * 4;
                int o = (y * nw + x) * 4;

                float w00 = (1f - wx) * (1f - wy);
                float w10 = wx * (1f - wy);
                float w01 = (1f - wx) * wy;
                float w11 = wx * wy;

                for (int c = 0; c < 4; c++)
                {
                    float v = rgba[i00 + c] * w00 + rgba[i10 + c] * w10 + rgba[i01 + c] * w01 + rgba[i11 + c] * w11;
                    dst[o + c] = (byte)Math.Clamp((int)MathF.Round(v), 0, 255);
                }
            }
        }
        return (nw, nh, dst);
    }
}
