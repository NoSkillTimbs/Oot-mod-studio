using System.Numerics;

namespace OotModStudio.Import.Source.N64;

/// A vertex as the RSP loaded it: in its bone's space (N64 units), with raw texture coordinates and its colour or normal.
public sealed class DrawVertex
{
    public int Bone;
    public Vector3 Position;
    public Vector3 Normal;          // when Lit (bone space, unit length)
    public short S, T;              // S10.5
    public byte R, G, B, A;         // colour when not lit (alpha always)
    public bool Lit;
}

/// One tile's decoded image with the tile parameters that place the UVs on it.
public sealed class TileImage
{
    public required string Name { get; init; }
    public int W, H;                // the image as decoded (before mirroring)
    public byte[] Rgba = [];
    public int Uls, Ult;            // tile origin, 10.2
    public int ShiftS, ShiftT, MaskS, MaskT;
    public bool MirrorS, MirrorT, ClampS, ClampT;
    public bool Missing;            // the texture's data wasn't in the file: a grey stand-in
    public int TileW, TileH;        // the tile's size in texels (UVs are normalised by it; the image may be larger: HD)
    public string Format = "";
}

/// The RDP/RSP state a triangle was drawn with (what decides its material).
public sealed class MaterialState
{
    public uint CombineW0, CombineW1;
    public Vector4 Prim, Env;
    public float PrimLodFrac;
    public uint OtherL, OtherH, Geometry;
    public bool TextureOn;
    public float ScaleS = 1, ScaleT = 1;
    public TileImage? Tex0, Tex1;
    public bool TwoCycle => (OtherH >> 20 & 3) == 1;
    public bool TexGen => (Geometry & F3dex2.G_TEXTURE_GEN) != 0;
    public string Key = "";
}

public sealed class DrawTriangle
{
    public required DrawVertex A, B, C;
    public required MaterialState Material;
    public int Limb;                // the limb whose display list drew it (mesh grouping)
}

/// An F3DEX2 display-list interpreter that records triangles instead of rasterising them: vertices land in the bone
/// whose matrix was current when they were loaded (segment 0x0D matrices pick other limbs, like Link's joints), and
/// each triangle remembers the combiner, colours and decoded textures it was drawn with. Also reads the 128-bit
/// commands of Ship of Harkinian's display list resources (hashed DL/VTX/TIMG/MTX references).
public sealed class F3dex2
{
    public const uint G_LIGHTING = 0x00020000, G_TEXTURE_GEN = 0x00040000;

    /// SoH's 128-bit commands, whose second 8-byte word is a CRC64 resource path hash (libultraship's binary display
    /// list reader takes that word before it tests for G_ENDDL): G_SETTIMG_OTR_HASH, G_DL_OTR_HASH, G_VTX_OTR_HASH,
    /// G_MARKER, G_BRANCH_Z_OTR and G_MTX_OTR. <see cref="Otr.OtrResource.DisplayList"/> uses the same list, so a hash
    /// that happens to start with 0xDF never ends a list early. (G_MOVEMEM_OTR 0x42 is skipped as 128-bit by the
    /// interpreter below, but libultraship's reader doesn't treat it so; it never appears in player objects.)
    public static bool IsOtrWide(byte op) => op is 0x20 or 0x31 or 0x32 or 0x33 or 0x35 or 0x36;

    readonly IN64Memory _mem;
    readonly List<string> _warnings;
    readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    public List<DrawTriangle> Triangles { get; } = [];
    /// Segment 0x0D matrix slot -> bone (the limb whose matrix the game puts there); null = keep the current bone.
    public Func<int, int>? MatrixSlotBone { get; set; }
    /// The limb whose display list is being run (stored with every triangle).
    public int Limb { get; set; }
    public int CommandsRun { get; private set; }
    /// Highest-detail path at a G_BRANCH_Z (LOD switch): follow the branch.
    public bool FollowBranchZ { get; set; } = true;

    // RSP
    readonly DrawVertex?[] _vtx = new DrawVertex?[64];
    int _bone;
    Matrix4x4 _local = Matrix4x4.Identity;
    readonly Stack<(int Bone, Matrix4x4 Local)> _mtxStack = new();
    uint _geometry = G_LIGHTING;
    uint _rdpHalf1;
    // RDP
    uint _otherL, _otherH = 1u << 20 | 2u << 14;     // 2-cycle, RGBA16 TLUT (OoT's usual setup)
    uint _cw0 = 0xFC127E24 & 0xFFFFFF, _cw1 = 0xFFFFF3F9;   // G_CC_MODULATEIDECALA, G_CC_PASS2
    Vector4 _prim = Vector4.One, _env = Vector4.One;
    float _primLod;
    bool _texOn; int _texTile; float _scaleS = 1, _scaleT = 1;
    struct Tile { public int Fmt, Siz, Line, Tmem, Palette, Cmt, MaskT, ShiftT, Cms, MaskS, ShiftS, Uls, Ult, Lrs, Lrt; }
    readonly Tile[] _tiles = new Tile[8];
    (int Fmt, int Siz, int Width, N64Ptr? Ptr, ResourceTexture? Res, string Name) _timg;
    sealed record LoadRec(int TmemStart, int TmemEnd, N64Ptr? Src, bool Block, int RowStride, ResourceTexture? Res, string Name);
    readonly List<LoadRec> _loads = [];
    sealed record TlutRec(int Start, int Count, N64Ptr Src, string Name);
    readonly List<TlutRec> _tluts = [];
    MaterialState? _mat;
    readonly Dictionary<string, TileImage> _imageCache = new(StringComparer.Ordinal);

    public F3dex2(IN64Memory mem, List<string> warnings) { _mem = mem; _warnings = warnings; }

    /// The environment colour the game sets before drawing (Link: his tunic colour).
    public Vector4 EnvColor { get => _env; set { _env = value; _mat = null; } }
    /// Segments the game fills at run time whose absence is expected (no warning), e.g. Link's 0x0C.
    public HashSet<int> QuietSegments { get; } = [];

    void Warn(string w) { if (_warned.Add(w)) _warnings.Add(w); }

    /// Runs a display list with <paramref name="bone"/>'s matrix current.
    public void Run(N64Ptr dl, int bone)
    {
        _bone = bone; _local = Matrix4x4.Identity; _mtxStack.Clear();
        Execute(dl);
    }

    void Execute(N64Ptr start)
    {
        var stack = new Stack<N64Ptr>();
        var pc = start;
        int guard = 0;
        while (true)
        {
            if (++guard > 400_000) { Warn("a display list didn't end (over 400,000 commands); stopped"); return; }
            if (!pc.Valid || pc.Offset + 8 > pc.Data.Length) { if (stack.Count == 0) return; pc = stack.Pop(); continue; }
            uint w0 = pc.U32(), w1 = pc.U32(4);
            var next = pc.Add(8);
            byte op = (byte)(w0 >> 24);
            CommandsRun++;
            switch (op)
            {
                case 0x01:   // G_VTX
                {
                    int n = (int)(w0 >> 12 & 0xFF), end = (int)(w0 >> 1 & 0x7F), v0 = end - n;
                    if (_mem.Segmented(w1) is { } p) LoadVertices(p, n, v0);
                    else Warn($"vertices at {_mem.Describe(w1)} aren't in the file; those triangles are missing");
                    break;
                }
                case 0x32:   // G_VTX_OTR_HASH: w1 = byte offset, next word = hash
                {
                    ulong h = (ulong)next.U32() << 32 | next.U32(4);
                    next = next.Add(8);
                    int n = (int)(w0 >> 12 & 0xFF), end = (int)(w0 >> 1 & 0x7F), v0 = end - n;
                    if (_mem.HashedVertices(h) is { } p) LoadVertices(p.Add((int)w1), n, v0);
                    else Warn($"vertex resource {_mem.DescribeHash(h)} isn't in the archive; those triangles are missing");
                    break;
                }
                case 0x05: Tri((int)(w0 >> 16 & 0xFF) / 2, (int)(w0 >> 8 & 0xFF) / 2, (int)(w0 & 0xFF) / 2); break;   // G_TRI1
                case 0x06:   // G_TRI2
                case 0x07:   // G_QUAD
                    Tri((int)(w0 >> 16 & 0xFF) / 2, (int)(w0 >> 8 & 0xFF) / 2, (int)(w0 & 0xFF) / 2);
                    Tri((int)(w1 >> 16 & 0xFF) / 2, (int)(w1 >> 8 & 0xFF) / 2, (int)(w1 & 0xFF) / 2);
                    break;
                case 0x26: Tri((int)(w0 & 0xFFFF), (int)(w1 >> 16), (int)(w1 & 0xFFFF)); break;   // G_TRI1_OTR
                case 0x04:   // G_BRANCH_Z (address in the preceding RDPHALF_1)
                    if (FollowBranchZ && _mem.Segmented(_rdpHalf1) is { } bz) { next = bz; }
                    break;
                case 0x35:   // G_BRANCH_Z_OTR
                {
                    ulong h = (ulong)next.U32() << 32 | next.U32(4);
                    next = next.Add(8);
                    if (FollowBranchZ && _mem.HashedDisplayList(h) is { } bzh) next = bzh;
                    break;
                }
                case 0xD7:   // G_TEXTURE
                    _texOn = (w0 & 0xFE) != 0 || (w0 & 1) != 0;
                    _texTile = (int)(w0 >> 8 & 7);
                    _scaleS = (w1 >> 16) / 65536f; _scaleT = (w1 & 0xFFFF) / 65536f;
                    if (_scaleS == 0) _scaleS = 1 / 65536f;
                    if (_scaleT == 0) _scaleT = 1 / 65536f;
                    _mat = null;
                    break;
                case 0xD9:   // G_GEOMETRYMODE
                    _geometry = _geometry & (w0 & 0xFFFFFF | 0xFF000000) | w1;
                    _mat = null;
                    break;
                case 0xDA:   // G_MTX
                    Mtx(w0, w1, null);
                    break;
                case 0x36:   // G_MTX_OTR
                {
                    ulong h = (ulong)next.U32() << 32 | next.U32(4);
                    next = next.Add(8);
                    Mtx(w0, 0, _mem.HashedMatrix(h));
                    break;
                }
                case 0xD8:   // G_POPMTX
                {
                    int n = Math.Max(1, (int)(w1 / 64));
                    for (int i = 0; i < n && _mtxStack.Count > 0; i++) (_bone, _local) = _mtxStack.Pop();
                    break;
                }
                case 0xDE:   // G_DL
                {
                    if (_mem.Segmented(w1) is { } d)
                    {
                        if ((w0 >> 16 & 0xFF) == 0) { if (stack.Count > 32) { Warn("display lists nested too deep"); break; } stack.Push(next); }
                        next = d;
                    }
                    else Note(w1, "display list");
                    break;
                }
                case 0x31:   // G_DL_OTR_HASH
                {
                    ulong h = (ulong)next.U32() << 32 | next.U32(4);
                    next = next.Add(8);
                    if (_mem.HashedDisplayList(h) is { } d)
                    {
                        if ((w0 >> 16 & 1) == 0) { if (stack.Count > 32) { Warn("display lists nested too deep"); break; } stack.Push(next); }
                        next = d;
                    }
                    else Warn($"display list {_mem.DescribeHash(h)} isn't in the archive; skipped");
                    break;
                }
                case 0xDF:   // G_ENDDL
                    if (stack.Count == 0) return;
                    next = stack.Pop();
                    break;
                case 0x33: case 0x42: next = next.Add(8); break;   // G_MARKER, G_MOVEMEM_OTR (128-bit, ignored)
                case 0xE1: _rdpHalf1 = w1; break;
                case 0xE2:   // G_SETOTHERMODE_L
                case 0xE3:   // G_SETOTHERMODE_H
                {
                    int len = (int)(w0 & 0xFF) + 1, shift = 32 - (int)(w0 >> 8 & 0xFF) - len;
                    if (shift < 0 || len >= 32) { if (op == 0xE2) _otherL = w1; else _otherH = w1; }
                    else
                    {
                        uint mask = ((1u << len) - 1) << shift;
                        if (op == 0xE2) _otherL = _otherL & ~mask | w1 & mask; else _otherH = _otherH & ~mask | w1 & mask;
                    }
                    _mat = null;
                    break;
                }
                case 0xEF: _otherH = w0 & 0xFFFFFF; _otherL = w1; _mat = null; break;   // G_RDPSETOTHERMODE
                case 0xF0:   // G_LOADTLUT
                {
                    int t = (int)(w1 >> 24 & 7), count = (int)(w1 >> 14 & 0x3FF) + 1;
                    if (_timg.Ptr is { } src)
                    {
                        int ts = _tiles[t].Tmem;
                        _tluts.RemoveAll(r => r.Start < ts + count && ts < r.Start + r.Count);
                        _tluts.Add(new TlutRec(ts, count, src, _timg.Name));
                    }
                    _mat = null;
                    break;
                }
                case 0xF2:   // G_SETTILESIZE
                {
                    int t = (int)(w1 >> 24 & 7);
                    _tiles[t].Uls = (int)(w0 >> 12 & 0xFFF); _tiles[t].Ult = (int)(w0 & 0xFFF);
                    _tiles[t].Lrs = (int)(w1 >> 12 & 0xFFF); _tiles[t].Lrt = (int)(w1 & 0xFFF);
                    _mat = null;
                    break;
                }
                case 0xF3:   // G_LOADBLOCK
                {
                    int t = (int)(w1 >> 24 & 7), lrs = (int)(w1 >> 12 & 0xFFF);
                    int uls = (int)(w0 >> 12 & 0xFFF), ult = (int)(w0 & 0xFFF);
                    int bytes = ((lrs + 1) * N64Texture.Bits(_tiles[t].Siz) + 7) / 8;
                    // (a texture that isn't in the file still occupies TMEM: later tiles there show it as missing)
                    var s = _timg.Ptr?.Add(ult * N64Texture.RowBytes(_timg.Width, _timg.Siz) + uls * N64Texture.Bits(_tiles[t].Siz) / 8);
                    AddLoad(new LoadRec(_tiles[t].Tmem * 8, _tiles[t].Tmem * 8 + bytes, s, true, 0, _timg.Res, _timg.Name));
                    _mat = null;
                    break;
                }
                case 0xF4:   // G_LOADTILE
                {
                    int t = (int)(w1 >> 24 & 7);
                    int uls = (int)(w0 >> 12 & 0xFFF) >> 2, ult = (int)(w0 & 0xFFF) >> 2, lrt = (int)(w1 & 0xFFF) >> 2;
                    int rows = Math.Max(1, lrt - ult + 1);
                    int rowBytes = N64Texture.RowBytes(_timg.Width, _timg.Siz);
                    var s = _timg.Ptr?.Add(ult * rowBytes + uls * N64Texture.Bits(_timg.Siz) / 8);
                    int lineBytes = Math.Max(8, _tiles[t].Line * 8);
                    AddLoad(new LoadRec(_tiles[t].Tmem * 8, _tiles[t].Tmem * 8 + rows * lineBytes, s, false, rowBytes, _timg.Res, _timg.Name));
                    _mat = null;
                    break;
                }
                case 0xF5:   // G_SETTILE
                {
                    int t = (int)(w1 >> 24 & 7);
                    ref var tl = ref _tiles[t];
                    tl.Fmt = (int)(w0 >> 21 & 7); tl.Siz = (int)(w0 >> 19 & 3); tl.Line = (int)(w0 >> 9 & 0x1FF); tl.Tmem = (int)(w0 & 0x1FF);
                    tl.Palette = (int)(w1 >> 20 & 0xF); tl.Cmt = (int)(w1 >> 18 & 3); tl.MaskT = (int)(w1 >> 14 & 0xF); tl.ShiftT = (int)(w1 >> 10 & 0xF);
                    tl.Cms = (int)(w1 >> 8 & 3); tl.MaskS = (int)(w1 >> 4 & 0xF); tl.ShiftS = (int)(w1 & 0xF);
                    _mat = null;
                    break;
                }
                case 0xFA:   // G_SETPRIMCOLOR
                    _prim = Rgba(w1); _primLod = (w0 & 0xFF) / 255f; _mat = null; break;
                case 0xFB: _env = Rgba(w1); _mat = null; break;   // G_SETENVCOLOR
                case 0xFC: _cw0 = w0 & 0xFFFFFF; _cw1 = w1; _mat = null; break;   // G_SETCOMBINE
                case 0xFD:   // G_SETTIMG
                    _timg = ((int)(w0 >> 21 & 7), (int)(w0 >> 19 & 3), (int)(w0 & 0xFFF) + 1, _mem.Segmented(w1), null, _mem.Describe(w1));
                    if (_timg.Ptr == null) Note(w1, "texture");
                    break;
                case 0x20:   // G_SETTIMG_OTR_HASH
                {
                    ulong h = (ulong)next.U32() << 32 | next.U32(4);
                    next = next.Add(8);
                    var res = _mem.HashedTexture(h);
                    _timg = ((int)(w0 >> 21 & 7), (int)(w0 >> 19 & 3), (int)(w0 & 0xFFF) + 1, res != null ? new N64Ptr(res.Data, 0) : null, res, _mem.DescribeHash(h));
                    if (res == null) Warn($"texture {_mem.DescribeHash(h)} isn't in the archive; shown grey");
                    break;
                }
                case 0xDB:   // G_MOVEWORD
                    if ((w0 >> 16 & 0xFF) == 6) Warn("a display list sets a segment itself (G_MOVEWORD); ignored");
                    break;
                default: break;   // syncs, fog, fill colour, rects, culling, lights, ... don't change the geometry
            }
            pc = next;
        }
    }

    void Note(uint addr, string what)
    {
        int seg = (int)(addr >> 24);
        if (QuietSegments.Contains(seg)) return;
        Warn(seg switch
        {
            0x04 => $"a {what} in gameplay_keep (segment 04) isn't in this file; skipped (shown grey for textures)",
            0x08 or 0x09 => $"a {what} in segment {seg:X2} (the game's eye/mouth textures) isn't available; shown grey",
            0x0C => $"a {what} in segment 0C (set at run time by the game) isn't available; skipped",
            _ => $"a {what} at {_mem.Describe(addr)} isn't in the file; skipped",
        });
    }

    void AddLoad(LoadRec r)
    {
        _loads.RemoveAll(x => x.TmemStart < r.TmemEnd && r.TmemStart < x.TmemEnd);
        _loads.Add(r);
    }

    static Vector4 Rgba(uint c) => new((c >> 24) / 255f, (c >> 16 & 0xFF) / 255f, (c >> 8 & 0xFF) / 255f, (c & 0xFF) / 255f);

    void Mtx(uint w0, uint w1, N64Ptr? otr)
    {
        uint p = w0 & 0xFF;
        if ((p & 4) != 0) return;                         // projection
        bool push = (p & 1) == 0, load = (p & 2) != 0;
        if (push) _mtxStack.Push((_bone, _local));
        if (otr == null && w1 >> 24 == 0x0D)
        {
            int slot = (int)(w1 & 0xFFFFFF) / 0x40;
            if (MatrixSlotBone?.Invoke(slot) is int b && b >= 0) { _bone = b; _local = Matrix4x4.Identity; }
            else Warn($"matrix slot {slot} of segment 0D has no limb; vertices stay on the current limb");
            return;
        }
        var src = otr ?? _mem.Segmented(w1);
        if (src is not { } m) { Note(w1, "matrix"); return; }
        var mx = ReadMtx(m);
        _local = load ? mx : mx * _local;
    }

    /// N64 Mtx: 16 signed integer halves then 16 fraction halves, row-major (row vectors, like System.Numerics).
    public static Matrix4x4 ReadMtx(N64Ptr p)
    {
        Span<float> f = stackalloc float[16];
        for (int i = 0; i < 16; i++) f[i] = (p.S16(i * 2) * 65536 + p.U16(32 + i * 2)) / 65536f;
        return new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
    }

    void LoadVertices(N64Ptr p, int n, int v0)
    {
        bool lit = (_geometry & G_LIGHTING) != 0;
        for (int i = 0; i < n; i++)
        {
            int slot = v0 + i;
            if (slot < 0 || slot >= _vtx.Length) continue;
            var q = p.Add(i * 16);
            var pos = new Vector3(q.S16(0), q.S16(2), q.S16(4));
            var v = new DrawVertex
            {
                Bone = _bone, Position = Vector3.Transform(pos, _local), S = q.S16(8), T = q.S16(10),
                R = q.U8(12), G = q.U8(13), B = q.U8(14), A = q.U8(15), Lit = lit,
            };
            if (lit)
            {
                var nn = new Vector3((sbyte)v.R, (sbyte)v.G, (sbyte)v.B);
                nn = Vector3.TransformNormal(nn, _local);
                v.Normal = nn.LengthSquared() > 1e-6f ? Vector3.Normalize(nn) : Vector3.UnitY;
            }
            _vtx[slot] = v;
        }
    }

    void Tri(int a, int b, int c)
    {
        if ((uint)a >= _vtx.Length || (uint)b >= _vtx.Length || (uint)c >= _vtx.Length) return;
        var va = _vtx[a]; var vb = _vtx[b]; var vc = _vtx[c];
        if (va == null || vb == null || vc == null || a == b || b == c || a == c) return;
        _mat ??= Snapshot();
        Triangles.Add(new DrawTriangle { A = va, B = vb, C = vc, Material = _mat, Limb = Limb });
    }

    // ------------------------------------------------------------------ material snapshot

    MaterialState Snapshot()
    {
        var m = new MaterialState
        {
            CombineW0 = _cw0, CombineW1 = _cw1, Prim = _prim, Env = _env, PrimLodFrac = _primLod, OtherL = _otherL, OtherH = _otherH,
            Geometry = _geometry, TextureOn = _texOn, ScaleS = _scaleS, ScaleT = _scaleT,
        };
        var uses = N64Combiner.Uses(m);
        if (_texOn && (uses.Texel0 || uses.Texel1 || m.TexGen))
        {
            m.Tex0 = DecodeTile(_texTile);
            if (uses.Texel1) m.Tex1 = DecodeTile((_texTile + 1) & 7);
        }
        m.Key = $"{m.CombineW0:X6}{m.CombineW1:X8}|{m.Prim}|{m.Env}|{m.PrimLodFrac}|{m.OtherL:X8}|{m.OtherH >> 20 & 3}|{m.TexGen}|{m.Tex0?.Name}|{m.Tex1?.Name}";
        return m;
    }

    TileImage? DecodeTile(int t)
    {
        var tl = _tiles[t];
        int tileW = ((tl.Lrs - tl.Uls) >> 2) + 1, tileH = ((tl.Lrt - tl.Ult) >> 2) + 1;
        if (tl.Lrs < tl.Uls || tileW <= 0) tileW = tl.MaskS > 0 ? 1 << tl.MaskS : 32;
        if (tl.Lrt < tl.Ult || tileH <= 0) tileH = tl.MaskT > 0 ? 1 << tl.MaskT : 32;
        bool clampS = (tl.Cms & 2) != 0 || tl.MaskS == 0, clampT = (tl.Cmt & 2) != 0 || tl.MaskT == 0;
        int w = tl.MaskS > 0 ? Math.Min(tileW, 1 << tl.MaskS) : tileW;
        int h = tl.MaskT > 0 ? Math.Min(tileH, 1 << tl.MaskT) : tileH;
        w = Math.Clamp(w, 1, 1024); h = Math.Clamp(h, 1, 1024);
        int at = tl.Tmem * 8;
        var rec = _loads.LastOrDefault(r => at >= r.TmemStart && at < r.TmemEnd);
        bool mirrorS = (tl.Cms & 1) != 0 && tl.MaskS > 0, mirrorT = (tl.Cmt & 1) != 0 && tl.MaskT > 0;
        TileImage Make(string name, int iw, int ih, byte[] rgba, bool missing, string fmt) => new()
        {
            Name = name, W = iw, H = ih, Rgba = rgba, Uls = tl.Uls, Ult = tl.Ult, ShiftS = tl.ShiftS, ShiftT = tl.ShiftT, MaskS = tl.MaskS, MaskT = tl.MaskT,
            MirrorS = mirrorS, MirrorT = mirrorT, ClampS = clampS && !mirrorS, ClampT = clampT && !mirrorT, Missing = missing, Format = fmt,
            TileW = w, TileH = h,
        };
        if (rec?.Src == null)
        {
            var grey = new byte[w * h * 4];
            for (int i = 0; i < grey.Length; i += 4) { grey[i] = grey[i + 1] = grey[i + 2] = 160; grey[i + 3] = 255; }
            return Make($"missing_{rec?.Name ?? _timg.Name}", w, h, grey, true, "");
        }
        var recSrc = rec.Src.Value;
        // palette
        N64Ptr? tlut = null;
        int fmt = tl.Fmt, siz = tl.Siz;
        if (rec.Res != null) (fmt, siz) = rec.Res.N64Format.Fmt == N64Texture.FmtCi || tl.Fmt != N64Texture.FmtCi ? rec.Res.N64Format : (tl.Fmt, tl.Siz);
        string palName = "";
        if (fmt == N64Texture.FmtCi)
        {
            int want = 256 + (siz == N64Texture.Siz4 ? tl.Palette * 16 : 0);
            var pr = _tluts.LastOrDefault(r => want >= r.Start && want < r.Start + r.Count) ?? _tluts.LastOrDefault();
            if (pr != null) { tlut = pr.Src.Add(Math.Max(0, want - pr.Start) * 2); palName = pr.Name + (want > pr.Start ? $"+{want - pr.Start}" : ""); }
            else Warn("a colour-indexed texture has no palette loaded; shown as grey levels");
        }
        bool tlutIa = (_otherH >> 14 & 3) == 3;
        int dw = w, dh = h, stride;
        var src = recSrc;
        if (rec.Res != null && (rec.Res.Width * rec.Res.Height > w * h || rec.Res.HByteScale != 1 || rec.Res.VPixelScale != 1))
        {
            // a SoH texture (possibly a high-resolution replacement): decode it whole at its own size
            dw = Math.Max(1, rec.Res.Width); dh = Math.Max(1, rec.Res.Height);
            stride = N64Texture.RowBytes(dw, siz);
            src = new N64Ptr(rec.Res.Data, 0);
        }
        else if (rec.Block)
        {
            src = recSrc.Add(at - rec.TmemStart);
            stride = tl.Line > 0 ? tl.Line * 8 * (siz == N64Texture.Siz32 ? 2 : 1) : N64Texture.RowBytes(w, siz);
        }
        else stride = rec.RowStride;
        string key = $"{rec.Name}@{RuntimeHelpers(src)}:{fmt}:{siz}:{dw}x{dh}:{stride}:{palName}:{tlutIa}";
        if (!_imageCache.TryGetValue(key, out var cached))
        {
            var rgba = N64Texture.Decode(src, stride, dw, dh, fmt, siz, tlut, tlutIa);
            cached = Make(rec.Name + (palName.Length > 0 && palName != rec.Name ? "_pal" + palName : ""), dw, dh, rgba, false, N64Texture.Name(fmt, siz));
            _imageCache[key] = cached;
        }
        // same image, this tile's placement
        return Make(cached.Name, cached.W, cached.H, cached.Rgba, false, cached.Format);
    }

    static string RuntimeHelpers(N64Ptr p) => $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p.Data):X}:{p.Offset:X}";
}
