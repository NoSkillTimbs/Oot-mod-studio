using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using OotModStudio.Import.Source.N64;

namespace OotModStudio.Import.Source.Otr;

/// Ship of Harkinian (libultraship) resources: a 0x40-byte header (byte order, custom flag, type as a four-character
/// code, version, id) then the payload; or, for packs made with newer tools, an XML document. Converted here into what
/// the F3DEX2 interpreter reads: big-endian N64 commands and vertices, N64 texel data.
public static class OtrResource
{
    public const uint TypeDisplayList = 0x4F444C54, TypeVertex = 0x4F565458, TypeTexture = 0x4F544558, TypeMatrix = 0x4F4D5458,
                      TypeSkeleton = 0x4F534B4C, TypeSkeletonLimb = 0x4F534C42, TypeArray = 0x4F415252, TypeBlob = 0x4F424C42;
    public const int HeaderSize = 0x40;

    public sealed record Header(bool BigEndian, uint Type, uint Version);

    public static bool IsXml(byte[] d)
    {
        int i = 0;
        if (d.Length >= 3 && d[0] == 0xEF && d[1] == 0xBB && d[2] == 0xBF) i = 3;
        while (i < d.Length && d[i] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t') i++;
        return i < d.Length && d[i] == '<';
    }

    public static Header? ReadHeader(byte[] d)
    {
        if (d.Length < HeaderSize || IsXml(d)) return null;
        bool be = d[0] == 1;
        uint type = be ? BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(4)) : BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(4));
        uint ver = be ? BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(8)) : BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(8));
        return new Header(be, type, ver);
    }

    /// The XML root element's name (Skeleton, SkeletonLimb, DisplayList, Vertex, Texture, ...), or null.
    public static XElement? Xml(byte[] d)
    {
        if (!IsXml(d)) return null;
        try { return XDocument.Parse(System.Text.Encoding.UTF8.GetString(d).TrimEnd('\0')).Root; }
        catch { return null; }
    }

    /// Resource paths are stored without the archive's "alt/" folder and sometimes with libultraship's "__OTR__" prefix.
    /// libultraship's shared empty display list: a limb that "draws" it has no geometry (and no matrix slot).
    public static bool IsEmptyDl(string? p) => string.IsNullOrEmpty(p) || p == "gEmptyDL" || p.EndsWith("/gEmptyDL", StringComparison.Ordinal);

    public static string CleanPath(string p)
    {
        p = p.Replace('\\', '/').Trim().TrimEnd('\0');
        if (p.StartsWith("__OTR__", StringComparison.Ordinal)) p = p[7..];
        if (p.StartsWith("alt/", StringComparison.Ordinal)) p = p[4..];
        return p;
    }

    sealed class Reader(byte[] d, int pos, bool be)
    {
        public int Pos = pos;
        public byte U8() => Pos < d.Length ? d[Pos++] : (byte)0;
        public ushort U16() { var v = Pos + 2 <= d.Length ? be ? BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(Pos)) : BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(Pos)) : (ushort)0; Pos += 2; return v; }
        public short S16() => (short)U16();
        public uint U32() { var v = Pos + 4 <= d.Length ? be ? BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(Pos)) : BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(Pos)) : 0u; Pos += 4; return v; }
        public float F32() => BitConverter.Int32BitsToSingle((int)U32());
        public string Str()
        {
            int n = (int)U32();
            if (n < 0 || Pos + n > d.Length) throw new InvalidDataException("bad string in a resource");
            var s = System.Text.Encoding.UTF8.GetString(d, Pos, n);
            Pos += n;
            return s;
        }
        public bool End => Pos >= d.Length;
    }

    // ====================================================================== display lists

    /// A display list as big-endian F3DEX2 commands (SoH's 128-bit hashed commands kept as two 64-bit words).
    public static byte[] DisplayList(byte[] d)
    {
        if (Xml(d) is { } x) return XmlDisplayList(x);
        var h = ReadHeader(d) ?? throw new InvalidDataException("not a display list resource");
        var r = new Reader(d, HeaderSize, h.BigEndian);
        r.U8();   // microcode
        while ((r.Pos - HeaderSize) % 8 != 0) r.U8();
        var o = new List<byte>(d.Length);
        while (!r.End)
        {
            uint w0 = r.U32(), w1 = r.U32();
            Put(o, w0, w1);
            byte op = (byte)(w0 >> 24);
            // a 128-bit command: its second word is a path hash, copied as is and never tested for G_ENDDL (SWP-B1)
            if (F3dex2.IsOtrWide(op)) { if (r.End) break; uint h0 = r.U32(), h1 = r.U32(); Put(o, h0, h1); continue; }
            if (op == 0xDF) break;
        }
        return o.ToArray();
    }

    static void Put(List<byte> o, uint w0, uint w1)
    {
        Span<byte> b = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(b, w0);
        BinaryPrimitives.WriteUInt32BigEndian(b[4..], w1);
        foreach (var x in b) o.Add(x);
    }

    static void PutHash(List<byte> o, uint w0, uint w1, string path)
    {
        ulong h = ResourceArchive.Crc64(CleanPath(path));
        Put(o, w0, w1);
        Put(o, (uint)(h >> 32), (uint)h);
    }

    static bool Seg(string path, out uint addr)
    {
        addr = 0;
        if (path.Length > 3 && path[0] == '>' && path[1] == '0' && (path[2] | 0x20) == 'x')
            return uint.TryParse(path.AsSpan(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out addr);
        return false;
    }

    static int I(XElement e, string a, int d = 0)
    {
        var v = (string?)e.Attribute(a);
        if (v == null) return d;
        v = v.Trim();
        if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && long.TryParse(v.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hx)) return (int)hx;
        return long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? (int)n
             : double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? (int)f : d;
    }

    static bool Has(XElement e, string a) => e.Attribute(a) is { } v && v.Value != "0" && !v.Value.Equals("false", StringComparison.OrdinalIgnoreCase);

    static int Fmt(string? s) => s switch { "G_IM_FMT_YUV" => 1, "G_IM_FMT_CI" => 2, "G_IM_FMT_IA" => 3, "G_IM_FMT_I" => 4, _ => 0 };
    static int Siz(string? s) => s switch
    {
        "G_IM_SIZ_4b" => 0, "G_IM_SIZ_8b" => 1, "G_IM_SIZ_16b" => 2, "G_IM_SIZ_32b" => 3,
        "G_IM_SIZ_4b_LOAD_BLOCK" or "G_IM_SIZ_8b_LOAD_BLOCK" or "G_IM_SIZ_16b_LOAD_BLOCK" => 2, "G_IM_SIZ_32b_LOAD_BLOCK" => 3, _ => 3,
    };
    static int Cm(string? a, string? b) => (a is "G_TX_MIRROR" || b is "G_TX_MIRROR" ? 1 : 0) | (a is "G_TX_CLAMP" || b is "G_TX_CLAMP" ? 2 : 0);

    // libultraship matches combiner names by prefix in this order (so *_ALPHA names after their colour read as the colour)
    static readonly (string Name, int Value)[] CombineNames =
    [
        ("G_CCMUX_COMBINED", 0), ("G_CCMUX_TEXEL0", 1), ("G_CCMUX_TEXEL1", 2), ("G_CCMUX_PRIMITIVE", 3), ("G_CCMUX_SHADE", 4),
        ("G_CCMUX_ENVIRONMENT", 5), ("G_CCMUX_1", 6), ("G_CCMUX_NOISE", 7), ("G_CCMUX_0", 31), ("G_CCMUX_CENTER", 6), ("G_CCMUX_K4", 7),
        ("G_CCMUX_SCALE", 6), ("G_CCMUX_COMBINED_ALPHA", 7), ("G_CCMUX_TEXEL0_ALPHA", 8), ("G_CCMUX_TEXEL1_ALPHA", 9),
        ("G_CCMUX_PRIMITIVE_ALPHA", 10), ("G_CCMUX_SHADE_ALPHA", 11), ("G_CCMUX_ENV_ALPHA", 12), ("G_CCMUX_LOD_FRACTION", 13),
        ("G_CCMUX_PRIM_LOD_FRAC", 14), ("G_CCMUX_K5", 15), ("G_ACMUX_COMBINED", 0), ("G_ACMUX_TEXEL0", 1), ("G_ACMUX_TEXEL1", 2),
        ("G_ACMUX_PRIMITIVE", 3), ("G_ACMUX_SHADE", 4), ("G_ACMUX_ENVIRONMENT", 5), ("G_ACMUX_1", 6), ("G_ACMUX_0", 7),
        ("G_ACMUX_LOD_FRACTION", 0), ("G_ACMUX_PRIM_LOD_FRAC", 6),
    ];
    static int Cc(XElement e, string a)
    {
        var v = (string?)e.Attribute(a) ?? "";
        foreach (var (n, val) in CombineNames) if (v.StartsWith(n, StringComparison.Ordinal)) return val;
        return 6;
    }

    /// Render mode names -> the other-mode L bits the material reader looks at (Z update, forced blend, coverage x alpha).
    static uint RenderBits(string? mode)
    {
        if (string.IsNullOrEmpty(mode)) return 0;
        if (mode.Contains("XLU")) return 0x4000 | 0x0800 | 0x0010 | 0x0008;     // FORCE_BL, ZMODE_XLU, Z_CMP, AA
        if (mode.Contains("TEX_EDGE")) return 0x1000 | 0x2000 | 0x0020 | 0x0010 | 0x0008;   // CVG_X_ALPHA
        if (mode.Contains("PASS") || mode.Contains("FOG")) return 0;
        return 0x2000 | 0x0020 | 0x0010 | 0x0008;                               // opaque
    }

    static uint GeoBits(XElement e)
    {
        uint f = 0;
        if (Has(e, "G_ZBUFFER")) f |= 0x1;
        if (Has(e, "G_SHADE")) f |= 0x4;
        if (Has(e, "G_CULL_FRONT")) f |= 0x200;
        if (Has(e, "G_CULL_BACK")) f |= 0x400;
        if (Has(e, "G_CULL_BOTH")) f |= 0x600;
        if (Has(e, "G_FOG")) f |= 0x10000;
        if (Has(e, "G_LIGHTING")) f |= 0x20000;
        if (Has(e, "G_TEXTURE_GEN")) f |= 0x40000;
        if (Has(e, "G_TEXTURE_GEN_LINEAR")) f |= 0x80000;
        if (Has(e, "G_SHADING_SMOOTH")) f |= 0x200000;
        if (Has(e, "G_CLIPPING")) f |= 0x800000;
        return f;
    }

    static uint OtherMode(byte cmd, int sft, int len, uint data) => (uint)(cmd << 24 | (32 - sft - len) << 8 | (len - 1));

    /// XML display list (libultraship's ResourceFactoryXMLDisplayListV0 vocabulary) -> binary commands.
    static byte[] XmlDisplayList(XElement root)
    {
        var o = new List<byte>();
        foreach (var e in root.Elements())
        {
            switch (e.Name.LocalName)
            {
                case "CallDisplayList":
                case "JumpToDisplayList":
                {
                    string p = (string?)e.Attribute("Path") ?? "";
                    bool branch = e.Name.LocalName == "JumpToDisplayList";
                    if (Seg(p, out uint a)) Put(o, 0xDE000000 | (branch ? 1u << 16 : 0), a);
                    else PutHash(o, 0x31000000 | (branch ? 1u << 16 : 0), 0, p);
                    if (branch) { Put(o, 0xDF000000, 0); return o.ToArray(); }
                    break;
                }
                case "EndDisplayList": Put(o, 0xDF000000, 0); return o.ToArray();
                case "LoadVertices":
                {
                    int n = I(e, "Count"), v0 = I(e, "VertexBufferIndex"), off = I(e, "VertexOffset");
                    string p = (string?)e.Attribute("Path") ?? "";
                    uint w0 = 0x32000000 | (uint)(n & 0xFF) << 12 | (uint)((v0 + n) & 0x7F) << 1;
                    if (Seg(p, out uint a)) Put(o, (w0 & 0x00FFFFFF) | 0x01000000, a + (uint)off * 16);
                    else PutHash(o, w0, (uint)off * 16, p);
                    break;
                }
                case "Triangle1":
                    Put(o, 0x05000000 | (uint)(I(e, "V00") * 2) << 16 | (uint)(I(e, "V01") * 2) << 8 | (uint)(I(e, "V02") * 2), 0);
                    break;
                case "Triangles2":
                    Put(o, 0x06000000 | (uint)(I(e, "V00") * 2) << 16 | (uint)(I(e, "V01") * 2) << 8 | (uint)(I(e, "V02") * 2),
                        (uint)(I(e, "V10") * 2) << 16 | (uint)(I(e, "V11") * 2) << 8 | (uint)(I(e, "V12") * 2));
                    break;
                case "Texture":
                    Put(o, 0xD7000000 | (uint)(I(e, "Level") & 7) << 11 | (uint)(I(e, "Tile") & 7) << 8 | (uint)(I(e, "On") & 0x7F) << 1,
                        (uint)(I(e, "S") & 0xFFFF) << 16 | (uint)(I(e, "T") & 0xFFFF));
                    break;
                case "SetPrimColor":
                    Put(o, 0xFA000000 | (uint)(I(e, "M") & 0xFF) << 8 | (uint)(I(e, "L") & 0xFF), Rgba(e));
                    break;
                case "SetEnvColor": Put(o, 0xFB000000, Rgba(e)); break;
                case "SetGeometryMode": Put(o, 0xD9FFFFFF, GeoBits(e)); break;
                case "ClearGeometryMode": Put(o, 0xD9000000 | ~GeoBits(e) & 0xFFFFFF, 0); break;
                case "SetCombineLERP":
                {
                    int a0 = Cc(e, "A0"), b0 = Cc(e, "B0"), c0 = Cc(e, "C0"), d0 = Cc(e, "D0"), aa0 = Cc(e, "Aa0"), ab0 = Cc(e, "Ab0"), ac0 = Cc(e, "Ac0"), ad0 = Cc(e, "Ad0");
                    int a1 = Cc(e, "A1"), b1 = Cc(e, "B1"), c1 = Cc(e, "C1"), d1 = Cc(e, "D1"), aa1 = Cc(e, "Aa1"), ab1 = Cc(e, "Ab1"), ac1 = Cc(e, "Ac1"), ad1 = Cc(e, "Ad1");
                    uint w0 = 0xFC000000 | (uint)(a0 & 0xF) << 20 | (uint)(c0 & 0x1F) << 15 | (uint)(aa0 & 7) << 12 | (uint)(ac0 & 7) << 9
                            | (uint)(a1 & 0xF) << 5 | (uint)(c1 & 0x1F);
                    uint w1 = (uint)(b0 & 0xF) << 28 | (uint)(d0 & 7) << 15 | (uint)(ab0 & 7) << 12 | (uint)(ad0 & 7) << 9
                            | (uint)(b1 & 0xF) << 24 | (uint)(aa1 & 7) << 21 | (uint)(ac1 & 7) << 18 | (uint)(d1 & 7) << 6 | (uint)(ab1 & 7) << 3 | (uint)(ad1 & 7);
                    Put(o, w0, w1);
                    break;
                }
                case "SetRenderMode":
                {
                    string? m2 = (string?)e.Attribute("Mode2"), m1 = (string?)e.Attribute("Mode1");
                    uint bits = RenderBits(string.IsNullOrEmpty(m2) || m2.Contains("PASS") ? m1 : m2);
                    Put(o, OtherMode(0xE2, 3, 29, 0), bits);
                    break;
                }
                case "SetOtherMode":
                {
                    string cmd = (string?)e.Attribute("Cmd") ?? "";
                    int sft = I(e, "Sft"), len = Math.Max(1, I(e, "Length"));
                    uint data = 0;
                    if (cmd == "G_SETOTHERMODE_H")
                    {
                        if (Has(e, "G_TT_RGBA16")) data |= 0x8000;
                        if (Has(e, "G_TT_IA16")) data |= 0xC000;
                        if (Has(e, "G_CYC_2CYCLE")) data |= 0x100000;
                        if (Has(e, "G_CYC_COPY")) data |= 0x200000;
                        if (Has(e, "G_CYC_FILL")) data |= 0x300000;
                        Put(o, OtherMode(0xE3, sft, len, 0), data);
                    }
                    else
                    {
                        if (Has(e, "G_AC_THRESHOLD")) data |= 1;
                        if (Has(e, "G_AC_DITHER")) data |= 3;
                        string? rm = e.Attributes().Select(a => a.Name.LocalName).LastOrDefault(n => n.StartsWith("G_RM_", StringComparison.Ordinal) && !n.Contains("FOG"));
                        data |= RenderBits(rm);
                        Put(o, OtherMode(0xE2, sft, len, 0), data);
                    }
                    break;
                }
                case "SetCycleType":
                    Put(o, OtherMode(0xE3, 20, 2, 0), Has(e, "G_CYC_2CYCLE") ? 0x100000u : Has(e, "G_CYC_COPY") ? 0x200000u : Has(e, "G_CYC_FILL") ? 0x300000u : 0);
                    break;
                case "SetTextureLUT":
                {
                    string m = (string?)e.Attribute("Mode") ?? "";
                    Put(o, OtherMode(0xE3, 14, 2, 0), m == "G_TT_RGBA16" ? 0x8000u : m == "G_TT_IA16" ? 0xC000u : 0);
                    break;
                }
                case "SetAlphaCompare": Put(o, OtherMode(0xE2, 0, 2, 0), (uint)(I(e, "Mode") & 3)); break;
                case "SetTextureImage":
                {
                    string p = (string?)e.Attribute("Path") ?? "";
                    uint w0 = (uint)(Fmt((string?)e.Attribute("Format")) & 7) << 21 | (uint)(Siz((string?)e.Attribute("Size")) & 3) << 19 | (uint)((I(e, "Width", 1) - 1) & 0xFFF);
                    if (Seg(p, out uint a)) Put(o, 0xFD000000 | w0, a);
                    else PutHash(o, 0x20000000 | w0, 0, p);
                    break;
                }
                case "SetTile":
                {
                    uint w0 = 0xF5000000 | (uint)(Fmt((string?)e.Attribute("Format")) & 7) << 21 | (uint)(Siz((string?)e.Attribute("Size")) & 3) << 19
                            | (uint)(I(e, "Line") & 0x1FF) << 9 | (uint)(I(e, "TMem") & 0x1FF);
                    int cms = Cm((string?)e.Attribute("Cms0"), (string?)e.Attribute("Cms1")), cmt = Cm((string?)e.Attribute("Cmt0"), (string?)e.Attribute("Cmt1"));
                    uint w1 = (uint)(I(e, "Tile") & 7) << 24 | (uint)(I(e, "Palette") & 0xF) << 20 | (uint)cmt << 18 | (uint)(I(e, "MaskT") & 0xF) << 14
                            | (uint)(I(e, "ShiftT") & 0xF) << 10 | (uint)cms << 8 | (uint)(I(e, "MaskS") & 0xF) << 4 | (uint)(I(e, "ShiftS") & 0xF);
                    Put(o, w0, w1);
                    break;
                }
                case "SetTileSize":
                    Put(o, 0xF2000000 | (uint)(I(e, "Uls") & 0xFFF) << 12 | (uint)(I(e, "Ult") & 0xFFF),
                        (uint)(I(e, "T") & 7) << 24 | (uint)(I(e, "Lrs") & 0xFFF) << 12 | (uint)(I(e, "Lrt") & 0xFFF));
                    break;
                case "LoadTile":
                    Put(o, 0xF4000000 | (uint)(I(e, "Uls") & 0xFFF) << 12 | (uint)(I(e, "Ult") & 0xFFF),
                        (uint)(I(e, "T") & 7) << 24 | (uint)(I(e, "Lrs") & 0xFFF) << 12 | (uint)(I(e, "Lrt") & 0xFFF));
                    break;
                case "LoadBlock":
                case "LoadBlockWide":
                    Put(o, 0xF3000000 | (uint)(I(e, "Uls") & 0xFFF) << 12 | (uint)(I(e, "Ult") & 0xFFF),
                        (uint)(I(e, "Tile") & 7) << 24 | (uint)(Math.Min(I(e, "Lrs"), 0xFFF) & 0xFFF) << 12 | (uint)(I(e, "Dxt") & 0xFFF));
                    break;
                case "LoadTLUTCmd":
                    Put(o, 0xF0000000, (uint)(I(e, "Tile") & 7) << 24 | (uint)(I(e, "Count") & 0x3FF) << 14);
                    break;
                case "LoadTextureBlock":
                {
                    // gsDPLoadTextureBlock: image -> load tile 7 -> render tile 0 with its size
                    string p = (string?)e.Attribute("Path") ?? "";
                    int fmt = I(e, "Format"), siz = I(e, "Size") & 3, w = Math.Max(1, I(e, "Width")), h = Math.Max(1, I(e, "Height"));
                    int cms = (Has(e, "CMS_TXMirror") ? 1 : 0) | (Has(e, "CMS_TXClamp") ? 2 : 0), cmt = (Has(e, "CMT_TXMirror") ? 1 : 0) | (Has(e, "CMT_TXClamp") ? 2 : 0);
                    uint timg = (uint)(fmt & 7) << 21 | (uint)siz << 19;
                    if (Seg(p, out uint a)) Put(o, 0xFD000000 | timg, a); else PutHash(o, 0x20000000 | timg, 0, p);
                    Put(o, 0xF5000000 | (uint)(fmt & 7) << 21 | (uint)siz << 19, 7u << 24);
                    Put(o, 0xF3000000, 7u << 24 | (uint)Math.Min(w * h - 1, 0xFFF) << 12);
                    int line = (w * (4 << siz) / 8 + 7) / 8 / (siz == 3 ? 2 : 1);
                    Put(o, 0xF5000000 | (uint)(fmt & 7) << 21 | (uint)siz << 19 | (uint)(line & 0x1FF) << 9,
                        (uint)cmt << 18 | (uint)(I(e, "MaskT") & 0xF) << 14 | (uint)(I(e, "ShiftT") & 0xF) << 10 | (uint)cms << 8 | (uint)(I(e, "MaskS") & 0xF) << 4 | (uint)(I(e, "ShiftS") & 0xF));
                    Put(o, 0xF2000000, (uint)((w - 1) << 2) << 12 | (uint)((h - 1) << 2));
                    break;
                }
                case "Matrix":
                {
                    string p = (string?)e.Attribute("Path") ?? "";
                    string param = (string?)e.Attribute("Param") ?? "";
                    uint pf = (param.Contains("G_MTX_PUSH") ? 1u : 0) | (param.Contains("G_MTX_LOAD") ? 2u : 0) | (param.Contains("G_MTX_PROJECTION") ? 4u : 0);
                    uint w0 = 0xDA380000 | (pf ^ 1);
                    if (Seg(p, out uint a)) Put(o, w0, a);
                    else PutHash(o, 0x36000000 | (w0 & 0xFFFFFF), 0, p);
                    break;
                }
                case "PopMatrix": Put(o, 0xD8380002, 64); break;
                default: break;   // syncs, fog, dithering, filters, lights, segments, ... don't shape the model
            }
        }
        Put(o, 0xDF000000, 0);
        return o.ToArray();
    }

    static uint Rgba(XElement e) => (uint)(I(e, "R") & 0xFF) << 24 | (uint)(I(e, "G") & 0xFF) << 16 | (uint)(I(e, "B") & 0xFF) << 8 | (uint)(I(e, "A", 255) & 0xFF);

    // ====================================================================== vertices, textures, matrices

    /// Vertices as N64 Vtx (16 bytes, big-endian).
    public static byte[] Vertices(byte[] d)
    {
        var o = new List<byte>();
        void V(int x, int y, int z, int flag, int s, int t, int r, int g, int b, int a)
        {
            Span<byte> v = stackalloc byte[16];
            BinaryPrimitives.WriteInt16BigEndian(v, (short)x); BinaryPrimitives.WriteInt16BigEndian(v[2..], (short)y);
            BinaryPrimitives.WriteInt16BigEndian(v[4..], (short)z); BinaryPrimitives.WriteUInt16BigEndian(v[6..], (ushort)flag);
            BinaryPrimitives.WriteInt16BigEndian(v[8..], (short)s); BinaryPrimitives.WriteInt16BigEndian(v[10..], (short)t);
            v[12] = (byte)r; v[13] = (byte)g; v[14] = (byte)b; v[15] = (byte)a;
            foreach (var x2 in v) o.Add(x2);
        }
        if (Xml(d) is { } x)
        {
            foreach (var e in x.Elements().Where(e => e.Name.LocalName == "Vtx"))
                V(I(e, "X"), I(e, "Y"), I(e, "Z"), 0, I(e, "S"), I(e, "T"), I(e, "R"), I(e, "G"), I(e, "B"), I(e, "A", 255));
            return o.ToArray();
        }
        var h = ReadHeader(d) ?? throw new InvalidDataException("not a vertex resource");
        var r = new Reader(d, HeaderSize, h.BigEndian);
        uint n = r.U32();
        for (uint i = 0; i < n && !r.End; i++)
        {
            short px = r.S16(), py = r.S16(), pz = r.S16(); ushort fl = r.U16(); short s = r.S16(), t = r.S16();
            V(px, py, pz, fl, s, t, r.U8(), r.U8(), r.U8(), r.U8());
        }
        return o.ToArray();
    }

    public static ResourceTexture? Texture(byte[] d)
    {
        var h = ReadHeader(d);
        if (h == null || h.Type != TypeTexture) return null;
        var r = new Reader(d, HeaderSize, h.BigEndian);
        int type = (int)r.U32(), w = (int)r.U32(), hh = (int)r.U32();
        float hs = 1, vs = 1;
        if (h.Version >= 1) { r.U32(); hs = r.F32(); vs = r.F32(); }
        int size = (int)r.U32();
        size = Math.Clamp(size, 0, Math.Max(0, d.Length - r.Pos));
        var img = new byte[size];
        Buffer.BlockCopy(d, r.Pos, img, 0, size);
        if (!(hs > 0) || !float.IsFinite(hs)) hs = 1;
        if (!(vs > 0) || !float.IsFinite(vs)) vs = 1;
        return new ResourceTexture(type, w, hh, img, hs, vs);
    }

    /// A matrix resource as the N64 Mtx bytes (big-endian).
    public static byte[]? Matrix(byte[] d)
    {
        var h = ReadHeader(d);
        if (h == null) return null;
        var r = new Reader(d, HeaderSize, h.BigEndian);
        var o = new byte[64];
        for (int i = 0; i < 16; i++) BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(i * 4), r.U32());
        return o;
    }

    // ====================================================================== skeletons

    public sealed record SkeletonInfo(string Type, int LimbCount, int DlCount, List<string> Limbs);

    public static SkeletonInfo? Skeleton(byte[] d)
    {
        if (Xml(d) is { } x)
        {
            if (x.Name.LocalName != "Skeleton") return null;
            var limbs = x.Elements().Where(e => e.Name.LocalName == "SkeletonLimb").Select(e => CleanPath((string?)e.Attribute("Path") ?? "")).ToList();
            return new SkeletonInfo((string?)x.Attribute("Type") ?? "Normal", I(x, "LimbCount", limbs.Count), I(x, "DisplayListCount"), limbs);
        }
        var h = ReadHeader(d);
        if (h == null || h.Type != TypeSkeleton) return null;
        var r = new Reader(d, HeaderSize, h.BigEndian);
        int type = r.U8(); r.U8();
        int count = (int)r.U32(), dlc = (int)r.U32();
        r.U8();
        int n = (int)r.U32();
        if (n < 0 || n > 255) return null;
        var list = new List<string>();
        for (int i = 0; i < n; i++) list.Add(CleanPath(r.Str()));
        return new SkeletonInfo(type switch { 1 => "Flex", 2 => "Curve", _ => "Normal" }, count, dlc, list);
    }

    public static N64Limb? Limb(byte[] d)
    {
        if (Xml(d) is { } x)
        {
            if (x.Name.LocalName != "SkeletonLimb") return null;
            string? Dl(string a) => (string?)x.Attribute(a) is { Length: > 0 } s && !IsEmptyDl(CleanPath(s)) ? CleanPath(s) : null;
            return new N64Limb
            {
                JointPos = new Vector3(I(x, "LegTransX"), I(x, "LegTransY"), I(x, "LegTransZ")),
                Child = I(x, "ChildIndex", 0xFF) & 0xFF, Sibling = I(x, "SiblingIndex", 0xFF) & 0xFF,
                DlPath = Dl("DisplayList1"), DlFarPath = Dl("DisplayList2"),
            };
        }
        var h = ReadHeader(d);
        if (h == null || h.Type != TypeSkeletonLimb) return null;
        var r = new Reader(d, HeaderSize, h.BigEndian);
        int limbType = r.U8(); int skinType = r.U8();
        string skinDl = r.Str();
        r.U16();
        uint modifs = r.U32();
        for (uint i = 0; i < modifs; i++)
        {
            r.U16();
            int nv = (int)r.U32(); r.Pos += nv * 10;
            int nt = (int)r.U32(); r.Pos += nt * 8;
        }
        string skinDl2 = r.Str();
        r.F32(); r.F32(); r.F32();
        r.U16(); r.U16(); r.U16();
        r.Str(); r.Str();
        string dl = r.Str(), dl2 = r.Str();
        short tx = r.S16(), ty = r.S16(), tz = r.S16();
        int child = r.U8(), sib = r.U8();
        if (limbType == 3 && dl.Length == 0) dl = skinType == 11 ? skinDl : skinDl2;   // skin limbs: their display list
        return new N64Limb
        {
            JointPos = new Vector3(tx, ty, tz), Child = child, Sibling = sib,
            DlPath = IsEmptyDl(CleanPath(dl)) ? null : CleanPath(dl), DlFarPath = IsEmptyDl(CleanPath(dl2)) ? null : CleanPath(dl2),
        };
    }
}
