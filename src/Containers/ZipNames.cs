using System.IO.Compression;
using System.Text;

namespace OotModStudio.Containers;

/// The names in a zip. A zip made on Chinese or Japanese Windows writes them in that system's code page without saying
/// so; read as UTF-8 they'd be garbled, and a model in it wouldn't find its textures.
public static class ZipNames
{
    public static ZipArchive Open(string zip) => ZipFile.Open(zip, ZipArchiveMode.Read, EncodingOf(zip));
    public static void Extract(string zip, string dest) => ZipFile.ExtractToDirectory(zip, dest, EncodingOf(zip));

    /// What names not marked as UTF-8 are written in: UTF-8 when they all read as that, else simplified Chinese or Japanese.
    static Encoding EncodingOf(string zip)
    {
        List<byte[]> names;
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Read, Encoding.Latin1))   // one character per byte
            names = z.Entries.Select(e => e.FullName).Where(n => n.Any(c => c > 127) && n.All(c => c < 256)).Select(Encoding.Latin1.GetBytes).ToList();
        if (names.Count == 0 || Reads(new UTF8Encoding(false, true), names) != null) return Encoding.UTF8;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding Strict(int page) => Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        // the wrong one of the two shows itself: Chinese read as Japanese is full of half-width katakana, Japanese read as
        // Chinese of characters outside the everyday set (GB 2312: both bytes A1 and up)
        var gbk = Reads(Strict(936), names); var sjis = Reads(Strict(932), names);
        int oddGbk = gbk == null ? int.MaxValue : gbk.Where(c => c > 127).Count(c => Strict(936).GetBytes([c]) is not [>= 0xA1, >= 0xA1]);
        int oddSjis = sjis == null ? int.MaxValue : sjis.Count(c => c is >= '｡' and <= 'ﾟ');
        return gbk == null && sjis == null ? Encoding.UTF8 : Encoding.GetEncoding(oddSjis < oddGbk ? 932 : 936);
    }

    static string? Reads(Encoding strict, List<byte[]> names)
    {
        try { return string.Concat(names.Select(strict.GetString)); } catch (DecoderFallbackException) { return null; }
    }
}
