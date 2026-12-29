using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace OotModStudio.Preview.Textures;

/// Debug/export helpers for decoded textures (System.Drawing, Windows only).
public static class Png
{
    /// Windows' PNG encoder, looked up once. Bitmap.Save(..., ImageFormat.Png) fills .NET's list of encoders on first use without
    /// a lock: of several pictures saved side by side, one could find it half filled ("Value cannot be null (encoder)").
    internal static readonly ImageCodecInfo Encoder = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Png.Guid);

    /// Saves an RGBA8 texture as a 32-bit PNG.
    public static void Save(DecodedTexture tex, string path)
    {
        using var bmp = ToBitmap(tex);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        bmp.Save(path, Encoder, null);
    }

    /// Converts an RGBA8 texture to a 32bpp ARGB bitmap (caller disposes). Set <paramref name="opaque"/> to ignore alpha.
    public static Bitmap ToBitmap(DecodedTexture tex, bool opaque = false)
    {
        var bmp = new Bitmap(tex.Width, tex.Height, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, tex.Width, tex.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[tex.Width * 4];
            for (int y = 0; y < tex.Height; y++)
            {
                int s = y * tex.Width * 4;
                for (int x = 0; x < tex.Width; x++)
                {
                    int i = s + x * 4, o = x * 4;
                    row[o] = tex.Rgba[i + 2]; row[o + 1] = tex.Rgba[i + 1]; row[o + 2] = tex.Rgba[i]; row[o + 3] = opaque ? (byte)255 : tex.Rgba[i + 3];
                }
                Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
            }
        }
        finally { bmp.UnlockBits(data); }
        return bmp;
    }
}
