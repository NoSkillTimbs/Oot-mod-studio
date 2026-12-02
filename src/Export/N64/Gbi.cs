namespace OotModStudio.Export.N64;

/// F3DEX2 / RDP command encoders (the gbi.h macros the game's display lists are built from). Every method returns the
/// two 32-bit words of one 64-bit command, big-endian order as the N64 reads them.
public static class Gbi
{
    // image formats and sizes
    public const int FmtRgba = 0, FmtYuv = 1, FmtCi = 2, FmtIa = 3, FmtI = 4;
    public const int Siz4 = 0, Siz8 = 1, Siz16 = 2, Siz32 = 3;

    // geometry mode (F3DEX2 values)
    public const uint G_ZBUFFER = 0x00000001, G_SHADE = 0x00000004, G_CULL_FRONT = 0x00000200, G_CULL_BACK = 0x00000400,
                      G_FOG = 0x00010000, G_LIGHTING = 0x00020000, G_TEXTURE_GEN = 0x00040000, G_TEXTURE_GEN_LINEAR = 0x00080000,
                      G_LOD = 0x00100000, G_SHADING_SMOOTH = 0x00200000, G_CLIPPING = 0x00800000;

    // tiles
    public const int G_TX_RENDERTILE = 0, G_TX_LOADTILE = 7;
    public const int G_TX_WRAP = 0, G_TX_MIRROR = 1, G_TX_CLAMP = 2;

    // combiner inputs (gbi.h G_CCMUX_* / G_ACMUX_*)
    public const int CC_COMBINED = 0, CC_TEXEL0 = 1, CC_TEXEL1 = 2, CC_PRIMITIVE = 3, CC_SHADE = 4, CC_ENVIRONMENT = 5, CC_1 = 6, CC_0 = 31;
    public const int AC_COMBINED = 0, AC_TEXEL0 = 1, AC_TEXEL1 = 2, AC_PRIMITIVE = 3, AC_SHADE = 4, AC_ENVIRONMENT = 5, AC_1 = 6, AC_0 = 7;

    // render modes (cycle 1 | cycle 2 halves of G_RM_*; FOG_SHADE_A for the first cycle as OoT's actors use)
    public const uint RM_FOG_SHADE_A = 0xC8000000;
    public const uint RM_AA_ZB_OPA_SURF2 = 0x00112078;
    public const uint RM_AA_ZB_TEX_EDGE2 = 0x00113078;
    public const uint RM_AA_ZB_XLU_SURF2 = 0x001049D8;

    // other mode H fields
    public const int MDSFT_TEXTLUT = 14, MDSFT_CYCLETYPE = 20, MDSFT_TEXTFILT = 12;
    public const uint TT_NONE = 0, TT_RGBA16 = 2u << 14, TT_IA16 = 3u << 14;
    public const uint CYC_2CYCLE = 1u << 20;

    public readonly record struct Cmd(uint W0, uint W1);

    public static Cmd Vtx(int n, int v0, uint addr) => new(0x01000000u | (uint)n << 12 | (uint)(v0 + n) << 1, addr);
    public static Cmd Tri1(int a, int b, int c) => new(0x05000000u | (uint)(a * 2) << 16 | (uint)(b * 2) << 8 | (uint)(c * 2), 0);
    public static Cmd Tri2(int a, int b, int c, int d, int e, int f) =>
        new(0x06000000u | (uint)(a * 2) << 16 | (uint)(b * 2) << 8 | (uint)(c * 2), (uint)(d * 2) << 16 | (uint)(e * 2) << 8 | (uint)(f * 2));
    /// gsSPMatrix(addr, G_MTX_NOPUSH | G_MTX_LOAD | G_MTX_MODELVIEW).
    public static Cmd MtxLoad(uint addr) => new(0xDA380003, addr);
    public static Cmd Dl(uint addr) => new(0xDE000000, addr);
    public static Cmd Branch(uint addr) => new(0xDE010000, addr);
    public static Cmd EndDl() => new(0xDF000000, 0);
    public static Cmd PipeSync() => new(0xE7000000, 0);
    public static Cmd LoadSync() => new(0xE6000000, 0);
    public static Cmd TileSync() => new(0xE8000000, 0);
    public static Cmd GeometryMode(uint clear, uint set) => new(0xD9000000u | (~clear & 0x00FFFFFF), set);
    public static Cmd SetOtherModeH(int shift, int len, uint data) => new(0xE3000000u | (uint)(32 - shift - len) << 8 | (uint)(len - 1), data);
    public static Cmd SetOtherModeL(int shift, int len, uint data) => new(0xE2000000u | (uint)(32 - shift - len) << 8 | (uint)(len - 1), data);
    public static Cmd RenderMode(uint c0c1) => SetOtherModeL(3, 29, c0c1);
    public static Cmd TextureLut(uint tt) => SetOtherModeH(MDSFT_TEXTLUT, 2, tt);
    public static Cmd CycleType(uint cyc) => SetOtherModeH(MDSFT_CYCLETYPE, 2, cyc);
    public static Cmd Texture(int s, int t, int level, int tile, bool on) =>
        new(0xD7000000u | (uint)level << 11 | (uint)tile << 8 | (on ? 2u : 0u), (uint)s << 16 | (uint)t);
    public static Cmd SetTImg(int fmt, int siz, int width, uint addr) =>
        new(0xFD000000u | (uint)fmt << 21 | (uint)siz << 19 | (uint)(width - 1) & 0xFFF, addr);
    public static Cmd SetTile(int fmt, int siz, int line, int tmem, int tile, int palette, int cmt, int maskt, int shiftt, int cms, int masks, int shifts) =>
        new(0xF5000000u | (uint)fmt << 21 | (uint)siz << 19 | (uint)(line & 0x1FF) << 9 | (uint)(tmem & 0x1FF),
            (uint)tile << 24 | (uint)palette << 20 | (uint)cmt << 18 | (uint)maskt << 14 | (uint)shiftt << 10 | (uint)cms << 8 | (uint)masks << 4 | (uint)shifts);
    public static Cmd LoadBlock(int tile, int uls, int ult, int lrs, int dxt) =>
        new(0xF3000000u | (uint)uls << 12 | (uint)ult, (uint)tile << 24 | (uint)lrs << 12 | (uint)dxt);
    public static Cmd SetTileSize(int tile, int uls, int ult, int lrs, int lrt) =>
        new(0xF2000000u | (uint)uls << 12 | (uint)ult, (uint)tile << 24 | (uint)lrs << 12 | (uint)lrt);
    public static Cmd LoadTlutCmd(int tile, int count) => new(0xF0000000, (uint)tile << 24 | (uint)((count - 1) & 0x3FF) << 14);
    public static Cmd PrimColor(int m, int l, byte r, byte g, byte b, byte a) => new(0xFA000000u | (uint)m << 8 | (uint)l, Rgba(r, g, b, a));
    public static Cmd EnvColor(byte r, byte g, byte b, byte a) => new(0xFB000000, Rgba(r, g, b, a));
    static uint Rgba(byte r, byte g, byte b, byte a) => (uint)r << 24 | (uint)g << 16 | (uint)b << 8 | a;

    /// gsDPSetCombineLERP(a0,b0,c0,d0, Aa0,Ab0,Ac0,Ad0, a1,b1,c1,d1, Aa1,Ab1,Ac1,Ad1).
    public static Cmd Combine(int a0, int b0, int c0, int d0, int aa0, int ab0, int ac0, int ad0,
                              int a1, int b1, int c1, int d1, int aa1, int ab1, int ac1, int ad1)
    {
        uint w0 = 0xFC000000u | (uint)(a0 & 0xF) << 20 | (uint)(c0 & 0x1F) << 15 | (uint)(aa0 & 7) << 12 | (uint)(ac0 & 7) << 9
                  | (uint)(a1 & 0xF) << 5 | (uint)(c1 & 0x1F);
        uint w1 = (uint)(b0 & 0xF) << 28 | (uint)(b1 & 0xF) << 24 | (uint)(aa1 & 7) << 21 | (uint)(ac1 & 7) << 18 | (uint)(d0 & 7) << 15
                  | (uint)(ab0 & 7) << 12 | (uint)(ad0 & 7) << 9 | (uint)(d1 & 7) << 6 | (uint)(ab1 & 7) << 3 | (uint)(ad1 & 7);
        return new(w0, w1);
    }

    // ---------------------------------------------------------------------- gsDPLoadTextureBlock helpers

    public static int Bits(int siz) => 4 << siz;
    public static int LoadBlockSiz(int siz) => siz == Siz32 ? Siz32 : Siz16;
    /// Texels as the 16-bit (or 32-bit) LoadBlock counts them, minus one.
    public static int LoadBlockLrs(int w, int h, int siz) => siz switch
    {
        Siz4 => ((w * h + 3) >> 2) - 1,
        Siz8 => ((w * h + 1) >> 1) - 1,
        _ => w * h - 1,
    };
    /// CALC_DXT: 2048 / (64-bit words per row), rounded up.
    public static int Dxt(int w, int siz)
    {
        int words = siz == Siz4 ? Math.Max(1, w / 16) : Math.Max(1, w * (siz switch { Siz8 => 1, Siz16 => 2, _ => 4 }) / 8);
        return ((1 << 11) + words - 1) / words;
    }
    /// The render tile's line (64-bit words per row; 32-bit textures count half, their halves are split in TMEM).
    public static int Line(int w, int siz) => siz switch
    {
        Siz4 => ((w >> 1) + 7) >> 3,
        Siz8 => (w + 7) >> 3,
        Siz16 => (w * 2 + 7) >> 3,
        _ => (w * 2 + 7) >> 3,
    };
    public static int Log2(int v) { int n = 0; while ((1 << n) < v) n++; return n; }
}
