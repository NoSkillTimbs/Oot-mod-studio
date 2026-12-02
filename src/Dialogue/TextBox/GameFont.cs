using System.Buffers.Binary;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;

namespace OotModStudio.Dialogue.TextBox;

/// One glyph: its outline in font units (y down, origin on the baseline) and its advance.
public sealed class GameGlyph
{
    public PointF[] Points = [];
    public byte[] Types = [];
    public float Advance;
    public bool Empty => Points.Length == 0;
}

/// A scalable font of the game (.bfotf / .bfttf), read from memory. The file is the classic Nintendo wrapper:
/// big-endian u32 words XORed with 0xA6018502; word 0 is the magic 0x7F9A0218, word 1 the payload length and the
/// rest an ordinary sfnt (OpenType/CFF "OTTO" or TrueType). Outlines come from GDI (which renders CFF, unlike
/// GDI+): the font is registered for this process only (AddFontMemResourceEx) and never written to disk.
public sealed class GameFont : IDisposable
{
    public const uint Key = 0xA6018502, Magic = 0x7F9A0218;

    /// Removes the wrapper. Throws when the data is not a wrapped sfnt.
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

    /// True for a plausible sfnt: known version tag and a table directory that lies inside the data.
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
    /// hhea ascender / descender (descender negative), in font units.
    public int Ascender { get; }
    public int Descender { get; }

    readonly byte[] _sfnt;
    readonly object _lock = new();
    readonly Dictionary<int, GameGlyph?> _glyphs = [];
    IntPtr _resource, _dc, _font, _oldFont;

    public GameFont(string name, byte[] sfnt)
    {
        if (!IsSfnt(sfnt)) throw new InvalidDataException($"{name}: not an sfnt font");
        Name = name; _sfnt = sfnt;
        if (Table("head") is { Length: >= 20 } head) UnitsPerEm = Math.Max(16, (int)BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(18)));
        if (Table("hhea") is { Length: >= 10 } hhea)
        {
            Ascender = BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(4));
            Descender = BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(6));
        }
        else { Ascender = (int)(UnitsPerEm * 0.8f); Descender = -(int)(UnitsPerEm * 0.2f); }
        Open();
    }

    byte[]? Table(string tag)
    {
        int n = BinaryPrimitives.ReadUInt16BigEndian(_sfnt.AsSpan(4));
        for (int i = 0; i < n; i++)
        {
            int e = 12 + i * 16;
            if (Encoding.ASCII.GetString(_sfnt, e, 4) != tag) continue;
            int off = (int)BinaryPrimitives.ReadUInt32BigEndian(_sfnt.AsSpan(e + 8)), len = (int)BinaryPrimitives.ReadUInt32BigEndian(_sfnt.AsSpan(e + 12));
            return _sfnt.AsSpan(off, len).ToArray();
        }
        return null;
    }

    /// Family / full / PostScript names of the font (the names GDI may know it by), most likely first.
    List<string> FaceNames()
    {
        var names = new List<(int Rank, string Name)>();
        if (Table("name") is { Length: >= 6 } t)
        {
            int count = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(2)), strings = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(4));
            for (int i = 0; i < count && 6 + i * 12 + 12 <= t.Length; i++)
            {
                var r = t.AsSpan(6 + i * 12, 12);
                int platform = BinaryPrimitives.ReadUInt16BigEndian(r), nameId = BinaryPrimitives.ReadUInt16BigEndian(r[6..]);
                int len = BinaryPrimitives.ReadUInt16BigEndian(r[8..]), off = BinaryPrimitives.ReadUInt16BigEndian(r[10..]);
                int rank = nameId switch { 1 => 0, 16 => 1, 4 => 2, 6 => 3, _ => -1 };
                if (rank < 0 || strings + off + len > t.Length || len == 0) continue;
                var raw = t.AsSpan(strings + off, len);
                string s = platform is 0 or 3 ? Encoding.BigEndianUnicode.GetString(raw) : Encoding.Latin1.GetString(raw);
                if (s.Length is > 0 and < 32) names.Add((rank * 2 + (platform == 3 ? 0 : 1), s));
            }
        }
        var list = names.OrderBy(n => n.Rank).Select(n => n.Name).Distinct(StringComparer.Ordinal).ToList();
        if (!list.Contains(Name) && Name.Length < 32) list.Add(Name);
        return list;
    }

    void Open()
    {
        var mem = Marshal.AllocHGlobal(_sfnt.Length);
        try
        {
            Marshal.Copy(_sfnt, 0, mem, _sfnt.Length);
            _resource = AddFontMemResourceEx(mem, (uint)_sfnt.Length, IntPtr.Zero, out _);
        }
        finally { Marshal.FreeHGlobal(mem); }
        if (_resource == IntPtr.Zero) throw new InvalidOperationException($"Windows did not accept the game font {Name}.");
        _dc = CreateCompatibleDC(IntPtr.Zero);
        if (_dc == IntPtr.Zero) { Dispose(); throw new InvalidOperationException("No drawing context for the game font."); }
        foreach (string face in FaceNames())
        {
            // lfHeight = -unitsPerEm: one pixel per font unit, so unhinted outlines and advances are the design values
            var f = CreateFontW(-UnitsPerEm, 0, 0, 0, 400, 0, 0, 0, 1 /*DEFAULT_CHARSET*/, 0, 0, 4 /*ANTIALIASED*/, 0, face);
            if (f == IntPtr.Zero) continue;
            var old = SelectObject(_dc, f);
            if (IsOurs()) { _font = f; _oldFont = old; return; }
            SelectObject(_dc, old);
            DeleteObject(f);
        }
        Dispose();
        throw new InvalidOperationException($"Windows could not open the game font {Name}.");
    }

    /// The font selected into the DC is this file (GDI silently substitutes another face when a name is unknown).
    bool IsOurs()
    {
        uint size = GetFontData(_dc, 0, 0, null, 0);
        if (size != (uint)_sfnt.Length) return false;
        var head = new byte[Math.Min(256, _sfnt.Length)];
        if (GetFontData(_dc, 0, 0, head, (uint)head.Length) != (uint)head.Length) return false;
        return head.AsSpan().SequenceEqual(_sfnt.AsSpan(0, head.Length));
    }

    public bool Has(int codepoint) => Glyph(codepoint) != null;

    /// The glyph of a character (BMP only); null when the font has none.
    public GameGlyph? Glyph(int codepoint)
    {
        if (codepoint is < 0 or > 0xFFFF) return null;
        lock (_lock)
        {
            if (_glyphs.TryGetValue(codepoint, out var g)) return g;
            g = _dc == IntPtr.Zero ? null : Load((char)codepoint);
            _glyphs[codepoint] = g;
            return g;
        }
    }

    GameGlyph? Load(char ch)
    {
        var idx = new ushort[1];
        if (GetGlyphIndicesW(_dc, ch.ToString(), 1, idx, 1 /*GGI_MARK_NONEXISTING_GLYPHS*/) == 0xFFFFFFFF || idx[0] == 0xFFFF) return null;
        var mat = new MAT2 { eM11 = new FIXED { value = 1 }, eM22 = new FIXED { value = 1 } };
        const uint format = 3 /*GGO_BEZIER*/ | 0x0100 /*GGO_UNHINTED*/;
        uint size = GetGlyphOutlineW(_dc, ch, format, out var gm, 0, null, ref mat);
        if (size == 0xFFFFFFFF) return null;
        var glyph = new GameGlyph { Advance = gm.gmCellIncX };
        if (size == 0) return glyph;
        var buf = new byte[size];
        if (GetGlyphOutlineW(_dc, ch, format, out gm, size, buf, ref mat) == 0xFFFFFFFF) return glyph;
        using var path = new GraphicsPath(FillMode.Winding);
        int off = 0;
        while (off + 16 <= buf.Length)
        {
            int cb = BitConverter.ToInt32(buf, off);
            if (cb < 16 || off + cb > buf.Length) break;
            int end = off + cb, p = off + 16;
            var start = Pt(buf, off + 8);
            var cur = start;
            path.StartFigure();
            while (p + 4 <= end)
            {
                int type = BitConverter.ToUInt16(buf, p), n = BitConverter.ToUInt16(buf, p + 2);
                p += 4;
                if (p + n * 8 > end) break;
                if (type == 1)
                    for (int i = 0; i < n; i++) { var q = Pt(buf, p + i * 8); path.AddLine(cur, q); cur = q; }
                else if (type == 2)
                    for (int i = 0; i + 1 < n; i++)
                    {
                        var c = Pt(buf, p + i * 8); var b = Pt(buf, p + (i + 1) * 8);
                        var e = i + 2 == n ? b : new PointF((c.X + b.X) / 2, (c.Y + b.Y) / 2);
                        path.AddBezier(cur, new PointF(cur.X + (c.X - cur.X) * 2 / 3, cur.Y + (c.Y - cur.Y) * 2 / 3), new PointF(e.X + (c.X - e.X) * 2 / 3, e.Y + (c.Y - e.Y) * 2 / 3), e);
                        cur = e;
                    }
                else if (type == 3)
                    for (int i = 0; i + 2 < n; i += 3) { var e = Pt(buf, p + (i + 2) * 8); path.AddBezier(cur, Pt(buf, p + i * 8), Pt(buf, p + (i + 1) * 8), e); cur = e; }
                p += n * 8;
            }
            path.CloseFigure();
            off = end;
        }
        if (path.PointCount > 0) { glyph.Points = path.PathPoints; glyph.Types = path.PathTypes; }
        return glyph;
    }

    // GDI outlines are y up; glyphs are kept y down
    static PointF Pt(byte[] b, int at) => new(Fixed(b, at), -Fixed(b, at + 4));
    static float Fixed(byte[] b, int at) => BitConverter.ToInt16(b, at + 2) + BitConverter.ToUInt16(b, at) / 65536f;

    public void Dispose()
    {
        lock (_lock)
        {
            if (_dc != IntPtr.Zero)
            {
                if (_font != IntPtr.Zero) { SelectObject(_dc, _oldFont); DeleteObject(_font); _font = IntPtr.Zero; }
                DeleteDC(_dc); _dc = IntPtr.Zero;
            }
            if (_resource != IntPtr.Zero) { RemoveFontMemResourceEx(_resource); _resource = IntPtr.Zero; }
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct FIXED { public ushort fract; public short value; }
    [StructLayout(LayoutKind.Sequential)] struct MAT2 { public FIXED eM11, eM12, eM21, eM22; }
    [StructLayout(LayoutKind.Sequential)] struct GLYPHMETRICS { public uint gmBlackBoxX, gmBlackBoxY; public int gmptGlyphOriginX, gmptGlyphOriginY; public short gmCellIncX, gmCellIncY; }

    [DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr pbFont, uint cbFont, IntPtr pdv, out uint pcFonts);
    [DllImport("gdi32.dll")] static extern bool RemoveFontMemResourceEx(IntPtr h);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateFontW(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike, uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, string face);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern uint GetFontData(IntPtr hdc, uint table, uint offset, [Out] byte[]? buffer, uint cb);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern uint GetGlyphIndicesW(IntPtr hdc, string s, int c, [Out] ushort[] pgi, uint flags);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern uint GetGlyphOutlineW(IntPtr hdc, uint ch, uint format, out GLYPHMETRICS gm, uint cb, [Out] byte[]? buffer, ref MAT2 mat);
}
