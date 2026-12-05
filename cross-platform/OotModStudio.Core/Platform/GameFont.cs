using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Dialogue.TextBox;

/// Cross-platform glyph metrics (outline vectors are rendered by the browser/WebView via @font-face on SfntBytes).
public sealed class GameGlyph
{
    public float Advance;
    public bool Empty;
}

/// Cross-platform pure-C# OpenType/TrueType (.bfotf / .bfttf) wrapper and glyph-advance reader (cmap + hmtx).
/// Replaces Windows gdi32.dll font registration for TextFit and exposes raw deobfuscated sfnt bytes for WebView @font-face.
public sealed class GameFont : IDisposable
{
    public const uint Key = 0xA6018502, Magic = 0x7F9A0218;

    public static byte[] Deobfuscate(ReadOnlySpan<byte> file)
    {
        if (file.Length < 12) throw new InvalidDataException("font file too short");
        if ((BinaryPrimitives.ReadUInt32BigEndian(file) ^ Key) != Magic) throw new InvalidDataException("not a wrapped game font (magic mismatch)");
        uint len = BinaryPrimitives.ReadUInt32BigEndian(file[4..]) ^ Key;
        if (len > file.Length - 8) throw new InvalidDataException("font length field is larger than the file");
        var o = new byte[len];
        int i = 0;
        for (; i + 4 <= len; i += 4) BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(i), BinaryPrimitives.ReadUInt32BigEndian(file[(8 + i)..]) ^ Key);
        for (int k = 0; i < len; i++, k++) o[i] = (byte)(file[8 + i] ^ (byte)(Key >> (24 - 8 * k)));
        if (!IsSfnt(o)) throw new InvalidDataException("the unwrapped font is not an sfnt");
        return o;
    }

    public static bool IsSfnt(ReadOnlySpan<byte> f)
    {
        if (f.Length < 12) return false;
        uint tag = BinaryPrimitives.ReadUInt32BigEndian(f);
        if (tag != 0x4F54544F && tag != 0x00010000 && tag != 0x74727565) return false;
        int n = BinaryPrimitives.ReadUInt16BigEndian(f[4..]);
        if (n == 0 || 12 + n * 16 > f.Length) return false;
        for (int i = 0; i < n; i++)
        {
            uint off = BinaryPrimitives.ReadUInt32BigEndian(f[(12 + i * 16 + 8)..]), len = BinaryPrimitives.ReadUInt32BigEndian(f[(12 + i * 16 + 12)..]);
            if ((ulong)off + len > (ulong)f.Length) return false;
        }
        return true;
    }

    public string Name { get; }
    public int UnitsPerEm { get; } = 1000;
    public int Ascender { get; }
    public int Descender { get; }
    public byte[] SfntBytes => _sfnt;

    readonly byte[] _sfnt;
    readonly ushort[] _advances;
    readonly ushort _lastAdvance;
    readonly Dictionary<int, int> _cmap = [];

    public GameFont(string name, byte[] sfnt)
    {
        if (!IsSfnt(sfnt)) throw new InvalidDataException($"{name}: not an sfnt font");
        Name = name;
        _sfnt = sfnt;

        if (Table("head") is { Length: >= 20 } head)
            UnitsPerEm = Math.Max(16, (int)BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(18)));

        int numHMetrics = 0;
        if (Table("hhea") is { Length: >= 36 } hhea)
        {
            Ascender = BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(4));
            Descender = BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(6));
            numHMetrics = BinaryPrimitives.ReadUInt16BigEndian(hhea.AsSpan(34));
        }
        else
        {
            Ascender = (int)(UnitsPerEm * 0.8f);
            Descender = -(int)(UnitsPerEm * 0.2f);
        }

        if (Table("hmtx") is { } hmtx && numHMetrics > 0)
        {
            int count = Math.Min(numHMetrics, hmtx.Length / 4);
            _advances = new ushort[count];
            for (int i = 0; i < count; i++)
                _advances[i] = BinaryPrimitives.ReadUInt16BigEndian(hmtx.AsSpan(i * 4));
            _lastAdvance = count > 0 ? _advances[count - 1] : (ushort)(UnitsPerEm / 2);
        }
        else
        {
            _advances = [];
            _lastAdvance = (ushort)(UnitsPerEm / 2);
        }

        ParseCmap();
    }

    byte[]? Table(string tag)
    {
        int n = BinaryPrimitives.ReadUInt16BigEndian(_sfnt.AsSpan(4));
        for (int i = 0; i < n; i++)
        {
            int e = 12 + i * 16;
            if (Encoding.ASCII.GetString(_sfnt, e, 4) != tag) continue;
            int off = (int)BinaryPrimitives.ReadUInt32BigEndian(_sfnt.AsSpan(e + 8));
            int len = (int)BinaryPrimitives.ReadUInt32BigEndian(_sfnt.AsSpan(e + 12));
            return _sfnt.AsSpan(off, len).ToArray();
        }
        return null;
    }

    void ParseCmap()
    {
        var cmap = Table("cmap");
        if (cmap == null || cmap.Length < 4) return;
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(2));
        int format12Off = -1, format4Off = -1;

        for (int i = 0; i < numTables && 4 + (i + 1) * 8 <= cmap.Length; i++)
        {
            int e = 4 + i * 8;
            int platform = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(e));
            int encoding = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(e + 2));
            int off = (int)BinaryPrimitives.ReadUInt32BigEndian(cmap.AsSpan(e + 4));
            if (off < 0 || off + 2 > cmap.Length) continue;
            int fmt = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(off));
            if (fmt == 12 && (platform == 0 || (platform == 3 && encoding == 10))) format12Off = off;
            else if (fmt == 4 && (platform == 0 || (platform == 3 && encoding == 1)) && format4Off < 0) format4Off = off;
        }

        if (format12Off >= 0) ParseFormat12(cmap, format12Off);
        else if (format4Off >= 0) ParseFormat4(cmap, format4Off);
    }

    void ParseFormat12(byte[] cmap, int off)
    {
        if (off + 16 > cmap.Length) return;
        uint nGroups = BinaryPrimitives.ReadUInt32BigEndian(cmap.AsSpan(off + 12));
        for (uint i = 0; i < nGroups; i++)
        {
            int g = off + 16 + (int)i * 12;
            if (g + 12 > cmap.Length) break;
            uint start = BinaryPrimitives.ReadUInt32BigEndian(cmap.AsSpan(g));
            uint end = BinaryPrimitives.ReadUInt32BigEndian(cmap.AsSpan(g + 4));
            uint startGid = BinaryPrimitives.ReadUInt32BigEndian(cmap.AsSpan(g + 8));
            uint clampedEnd = Math.Min(end, 0xFFFFu);
            for (uint cp = start; cp <= clampedEnd; cp++)
                _cmap[(int)cp] = (int)(startGid + (cp - start));
        }
    }

    void ParseFormat4(byte[] cmap, int off)
    {
        if (off + 14 > cmap.Length) return;
        int segCount = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(off + 6)) / 2;
        int endCodeBase = off + 14;
        int startCodeBase = endCodeBase + segCount * 2 + 2;
        int idDeltaBase = startCodeBase + segCount * 2;
        int idRangeOffsetBase = idDeltaBase + segCount * 2;
        if (idRangeOffsetBase + segCount * 2 > cmap.Length) return;

        for (int s = 0; s < segCount; s++)
        {
            int end = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(endCodeBase + s * 2));
            int start = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(startCodeBase + s * 2));
            short delta = BinaryPrimitives.ReadInt16BigEndian(cmap.AsSpan(idDeltaBase + s * 2));
            int rangeOffPos = idRangeOffsetBase + s * 2;
            int rangeOff = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(rangeOffPos));
            if (start == 0xFFFF && end == 0xFFFF) break;

            for (int cp = start; cp <= end; cp++)
            {
                int gid;
                if (rangeOff == 0)
                {
                    gid = (cp + delta) & 0xFFFF;
                }
                else
                {
                    int idxPos = rangeOffPos + rangeOff + (cp - start) * 2;
                    if (idxPos + 2 > cmap.Length) continue;
                    int raw = BinaryPrimitives.ReadUInt16BigEndian(cmap.AsSpan(idxPos));
                    gid = raw == 0 ? 0 : (raw + delta) & 0xFFFF;
                }
                if (gid != 0) _cmap[cp] = gid;
            }
        }
    }

    public bool Has(int codepoint) => _cmap.ContainsKey(codepoint);

    public GameGlyph? Glyph(int codepoint)
    {
        if (!_cmap.TryGetValue(codepoint, out int gid)) return null;
        ushort adv = gid < _advances.Length ? _advances[gid] : _lastAdvance;
        return new GameGlyph { Advance = adv, Empty = codepoint == ' ' || codepoint == '\u00A0' || adv == 0 };
    }

    public void Dispose() { }
}
