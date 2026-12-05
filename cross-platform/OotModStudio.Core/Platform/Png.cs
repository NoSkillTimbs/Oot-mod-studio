using OotModStudio.Platform;

namespace OotModStudio.Preview.Textures;

/// Cross-platform PNG writer for decoded BNTX textures (replaces Windows System.Drawing.Bitmap).
public static class Png
{
    public static byte[] Encode(DecodedTexture tex, bool opaque = false) =>
        ImageCodec.EncodePng(tex.Width, tex.Height, tex.Rgba, opaque);

    public static void Save(DecodedTexture tex, string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, Encode(tex));
    }
}
