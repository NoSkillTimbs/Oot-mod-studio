using System.Buffers.Binary;
using System.Text;



namespace OotModStudio.Import.Write;

/// Writes single-texture .bntx files laid out exactly like Ocarina of Time's (platform "Ounc", BNTX 0.4.1.1):
/// header + memory pool storage, _STR, _DIC, BRTI (flags 9, 2D, access 0x21, layout2 0x100C9, alignment 512),
/// mip pointers, BRTD data at a 4096-aligned offset, then the _RLT table. Image data is Orin block-linear with a
/// block height of one GOB (BlockHeightLog2 0, as vanilla albedos), each mip padded to 64 bytes x 8 block rows.
/// Swizzling is the exact inverse of the decoder's deswizzle (TegraSwizzle), so what the app's
/// TextureDecoder shows is what the game reads.
public static class BntxBuilder
{
    public enum Format
    {
        Bc7Srgb = 0x2006,   // vanilla albedo (e.g. Mt_Cloth_*_Alb)
        Bc7Unorm = 0x2001,
        Bc5Unorm = 0x1E01,  // normal maps: X and Y, as the game's (ASTC there, R,A,0,1); far faster to encode than BC7
        Bc4Unorm = 0x1D01,  // vanilla roughness / AO masks
        Bc1Srgb = 0x1A06,
    }

    // nn::gfx channel selectors
    public const byte Zero = 0, One = 1, R = 2, G = 3, B = 4, A = 5;

    /// Encodes RGBA8 (top row first) with mipmaps and returns the plain .bntx bytes: an adapter onto
    /// <see cref="ColourPipeline"/>, which builds the mips in linear light. The format says the
    /// use: sRGB formats are colour, BC7 UNORM data, BC4 a mask. alpha: what the image's alpha means; left out, it is
    /// kept as data (filtered on its own, colour never weighted by it) and the note says it wasn't known.
    /// <param name="threads">threads the encoder may use (0 = <see cref="EncodeThreads.Budget"/>); the bytes are the
    /// same whatever the count (each 4x4 block is encoded on its own)</param>
    /// <param name="cache">reuse and keep the encoded mips in <see cref="EncodedTextureCache"/> (BC7)</param>
    public static byte[] Build(string name, int width, int height, byte[] rgba, Format format = Format.Bc7Srgb, bool mipmaps = true, int threads = 0, bool cache = false,
                               AlphaUse? alpha = null, float cutoff = 0.5f)
    {
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4) throw new ArgumentException("RGBA buffer does not match the size");
        var use = format switch { Format.Bc7Srgb or Format.Bc1Srgb => TextureUse.Colour, Format.Bc4Unorm => TextureUse.Mask, _ => TextureUse.Data };
        return ColourPipeline.Prepare(new TextureRequest(name, new Materials.RgbaImage(width, height, rgba), use, alpha ?? AlphaUse.Data, cutoff)
        { Format = format, Mipmaps = mipmaps, Threads = threads, Cache = cache, AlphaKnown = alpha != null }).Bntx;
    }

    /// A texture of one colour in ASTC 5x5 (void-extent blocks), e.g. a flat normal map (R=X, A=Y) like vanilla's *_Nrm.
    public static byte[] BuildConstantAstc5x5(string name, int width, int height, byte r, byte g, byte b, byte a, byte[] channels, bool srgb = false)
    {
        var block = new byte[16];
        // void-extent block: 0xDFC header bits, all extents = 1 (no extent), then 4 x 16-bit UNORM colour
        BinaryPrimitives.WriteUInt64LittleEndian(block, 0xFFFFFFFFFFFFFDFCUL);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(8), (ushort)(r * 257));
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(10), (ushort)(g * 257));
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(12), (ushort)(b * 257));
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(14), (ushort)(a * 257));
        var mips = new List<byte[]>();
        for (int w = width, h = height; ; w = Math.Max(1, w / 2), h = Math.Max(1, h / 2))
        {
            int n = ((w + 4) / 5) * ((h + 4) / 5);
            var m = new byte[n * 16];
            for (int i = 0; i < n; i++) block.CopyTo(m, i * 16);
            mips.Add(m);
            if (w == 1 && h == 1) break;
        }
        return BuildRaw(name, width, height, srgb ? 0x2F06u : 0x2F01u, 5, 5, 16, mips.ToArray(), channels);
    }

    /// Colours as half floats (R16G16B16A16), for what goes beyond white: one level, as they are.
    public static byte[] BuildHalfFloats(string name, int width, int height, byte[] texels) => BuildRaw(name, width, height, 0x1505, 1, 1, 8, [texels], [R, G, B, A]);

    /// Writes the file from linear (not yet swizzled) block data per mip.
    public static byte[] BuildRaw(string name, int width, int height, uint format, int blockW, int blockH, int bpb, byte[][] linearMips, byte[] channels)
    {
        var swz = new byte[linearMips.Length][];
        for (int m = 0; m < linearMips.Length; m++)
        {
            int w = Math.Max(1, width >> m), h = Math.Max(1, height >> m);
            int bx = (w + blockW - 1) / blockW, by = (h + blockH - 1) / blockH;
            swz[m] = Swizzle(linearMips[m], bx, by, bpb);
        }
        return Assemble(name, width, height, format, swz, channels);
    }

    /// Size of one swizzled mip with a block height of one GOB (64 bytes x 8 rows).
    public static int SwizzledSize(int widthInBlocks, int heightInBlocks, int bpb) => (widthInBlocks * bpb + 63) / 64 * 64 * ((heightInBlocks + 7) / 8 * 8);

    /// Linear blocks -> Orin block-linear (block height 1), built as the inverse of the decoder's deswizzle.
    public static byte[] Swizzle(byte[] linear, int bx, int by, int bpb)
    {
        int size = SwizzledSize(bx, by, bpb);
        int units = size / bpb;
        var tags = new byte[size];
        for (int u = 0; u < units; u++) BinaryPrimitives.WriteInt32LittleEndian(tags.AsSpan(u * bpb), u);
        var map = Preview.Textures.TextureDecoder.Deswizzle(tags, bx, by, 1, 1, bpb, true);
        var outp = new byte[size];
        int blocks = bx * by;
        for (int i = 0; i < blocks; i++)
        {
            int u = BinaryPrimitives.ReadInt32LittleEndian(map.AsSpan(i * bpb));
            if (u < 0 || u >= units) throw new InvalidOperationException("swizzle map out of range");
            Buffer.BlockCopy(linear, i * bpb, outp, u * bpb, bpb);
        }
        return outp;
    }

    /// <param name="brtiHeader">BRTI bytes 0x10..0x60 of a game texture to keep as they are (Rename); null = defaults</param>
    /// <param name="blob">swizzled image data of all mips with <paramref name="blobMipStart"/> offsets (Rename); null = <paramref name="mips"/> back to back</param>
    static byte[] Assemble(string name, int width, int height, uint format, byte[][] mips, byte[] channels,
                           byte[]? brtiHeader = null, byte[]? blob = null, int[]? blobMipStart = null)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        const int strPos = 0x1A0, texArr = 0x198, memPool = 0x58;
        int namePos = strPos + 0x18;
        int dicPos = (namePos + 2 + nameBytes.Length + 1 + 7) & ~7;
        int brti = dicPos + 8 + 2 * 16;
        int texView = brti + 0xA0, descSlot = brti + 0x1A0, mipOfs = brti + 0x2A0;
        int sec0End = mipOfs + mips.Length * 8;
        int data = (sec0End + 0x10 + 4095) & ~4095;
        int brtd = data - 0x10;
        var mipStart = new int[mips.Length];
        int imageSize = 0;
        if (blob != null) { blobMipStart!.CopyTo(mipStart, 0); imageSize = blob.Length; }
        else for (int m = 0; m < mips.Length; m++) { mipStart[m] = imageSize; imageSize += mips[m].Length; }
        int dataSize = (imageSize + 4095) & ~4095;
        int rlt = data + dataSize;
        var ptr0 = new List<int>(); var ptr1 = new List<int>();
        var f = new byte[rlt + 16 + 2 * 24 + 64];
        void P64(int o, long v, List<int> sec) { BinaryPrimitives.WriteInt64LittleEndian(f.AsSpan(o), v); sec.Add(o); }
        void W32(int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(o), v);
        void W16(int o, int v) => BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(o), (ushort)v);

        "BNTX"u8.CopyTo(f); W32(8, 0x00040101); W16(12, 0xFEFF); f[14] = 0x0C; f[15] = 0x40;
        W32(16, (uint)(namePos + 2)); W16(22, strPos);
        "Ounc"u8.CopyTo(f.AsSpan(0x20)); W32(0x24, 1);
        P64(0x28, texArr, ptr0); P64(0x30, brtd, ptr1); P64(0x38, dicPos, ptr0); P64(0x40, memPool, ptr0);
        P64(texArr, brti, ptr0);
        // _STR
        "_STR"u8.CopyTo(f.AsSpan(strPos)); W32(strPos + 4, (uint)(brti - strPos)); W32(strPos + 8, (uint)(brti - strPos)); W32(strPos + 0x10, 1);
        W16(namePos, nameBytes.Length); nameBytes.CopyTo(f, namePos + 2);
        // _DIC with one key
        var nodes = ResDictBuilder.Build([name]);
        "_DIC"u8.CopyTo(f.AsSpan(dicPos)); W32(dicPos + 4, 1);
        for (int i = 0; i < 2; i++)
        {
            int o = dicPos + 8 + i * 16;
            W32(o, (uint)nodes[i].Reference); W16(o + 4, nodes[i].Left); W16(o + 6, nodes[i].Right);
            P64(o + 8, i == 0 ? strPos + 0x14 : namePos, ptr0);
        }
        // BRTI
        "BRTI"u8.CopyTo(f.AsSpan(brti)); W32(brti + 4, (uint)(brtd - brti)); W32(brti + 8, (uint)(brtd - brti));
        f[brti + 0x10] = 9; f[brti + 0x11] = 2; W16(brti + 0x12, 0); W16(brti + 0x14, 0); W16(brti + 0x16, mips.Length);
        W32(brti + 0x18, 1); W32(brti + 0x1C, format); W32(brti + 0x20, 0x21);
        W32(brti + 0x24, (uint)width); W32(brti + 0x28, (uint)height); W32(brti + 0x2C, 1); W32(brti + 0x30, 1);
        W32(brti + 0x34, 0); W32(brti + 0x38, 0x100C9);
        W32(brti + 0x50, (uint)imageSize); W32(brti + 0x54, 512);
        for (int i = 0; i < 4; i++) f[brti + 0x58 + i] = channels[i];
        f[brti + 0x5C] = 1;
        if (brtiHeader != null) { brtiHeader.CopyTo(f, brti + 0x10); W32(brti + 0x50, (uint)imageSize); }
        P64(brti + 0x60, namePos, ptr0); P64(brti + 0x68, 0x20, ptr0); P64(brti + 0x70, mipOfs, ptr0);
        P64(brti + 0x80, texView, ptr0); P64(brti + 0x88, descSlot, ptr0);
        for (int m = 0; m < mips.Length; m++) P64(mipOfs + m * 8, data + mipStart[m], ptr1);
        // BRTD
        "BRTD"u8.CopyTo(f.AsSpan(brtd)); W32(brtd + 8, (uint)(dataSize + 0x10));
        if (blob != null) blob.CopyTo(f, data);
        else for (int m = 0; m < mips.Length; m++) mips[m].CopyTo(f, data + mipStart[m]);
        // _RLT
        // grouped exactly like the game's files (one entry per struct pattern)
        var e0 = new List<(uint, ushort, byte, byte)>
        {
            (0x28, 2, 1, (byte)((texArr - 0x28) / 8 - 1)),
            (0x38, 2, 2, (byte)((brti + 0x80 - 0x38) / 8 - 2)),
            ((uint)(dicPos + 0x10), 2, 1, 1),
            ((uint)(brti + 0x60), 1, 3, 0),
        };
        var e1 = new List<(uint, ushort, byte, byte)> { (0x30, 1, 1, 0), ((uint)mipOfs, 1, (byte)mips.Length, 0) };
        // sanity: the grouping covers exactly the pointers written
        var cover = new HashSet<int>();
        foreach (var (pos, sc, oc, pc) in e0.Concat(e1)) for (int x = 0; x < sc; x++) for (int y = 0; y < oc; y++) cover.Add((int)pos + (x * (oc + pc) + y) * 8);
        if (!cover.SetEquals(ptr0.Concat(ptr1))) { e0 = BfresImage.EncodeEntries(ptr0.OrderBy(x => x).ToList()); e1 = BfresImage.EncodeEntries(ptr1.OrderBy(x => x).ToList()); }
        "_RLT"u8.CopyTo(f.AsSpan(rlt)); W32(rlt + 4, (uint)rlt); W32(rlt + 8, 2);
        int s = rlt + 16;
        W32(s + 8, 0); W32(s + 12, (uint)sec0End); W32(s + 16, 0); W32(s + 20, (uint)e0.Count);
        W32(s + 24 + 8, (uint)brtd); W32(s + 24 + 12, (uint)(dataSize + 0x10)); W32(s + 24 + 16, (uint)e0.Count); W32(s + 24 + 20, (uint)e1.Count);
        int eo = s + 48;
        int total = eo + (e0.Count + e1.Count) * 8;
        if (total > f.Length) Array.Resize(ref f, total);
        foreach (var (pos, sc, oc, pc) in e0.Concat(e1)) { W32(eo, pos); W16(eo + 4, sc); f[eo + 6] = oc; f[eo + 7] = pc; eo += 8; }
        Array.Resize(ref f, total);
        W32(0x18, (uint)rlt); W32(0x1C, (uint)total);
        return f;
    }

    /// A game texture file (plain .bntx, one texture) under another name: the image data, mip layout and every
    /// surface setting (format, block height, channel selectors) are copied byte for byte; only the name changes.
    public static byte[] Rename(byte[] plainBntx, string newName)
    {
        var d = plainBntx;
        if (!Preview.Textures.TextureDecoder.IsBntx(d)) throw new InvalidDataException("not a BNTX file");
        long P(int o) => BinaryPrimitives.ReadInt64LittleEndian(d.AsSpan(o));
        int texArr = (int)P(0x28), brti = (int)P(texArr);
        if (Encoding.ASCII.GetString(d, brti, 4) != "BRTI") throw new InvalidDataException("BNTX texture header not found");
        int mips = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(brti + 0x16));
        int imageSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(brti + 0x50));
        int alignment = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(brti + 0x54));
        if (alignment > 4096) throw new NotSupportedException($"texture alignment {alignment} is above 4096");
        int mipTable = (int)P(brti + 0x70);
        var start = new int[mips];
        long first = P(mipTable);
        for (int m = 0; m < mips; m++) start[m] = (int)(P(mipTable + m * 8) - first);
        if (first + imageSize > d.Length) throw new InvalidDataException("BNTX image data ends early");
        var blob = d.AsSpan((int)first, imageSize).ToArray();
        var header = d.AsSpan(brti + 0x10, 0x50).ToArray();
        int w = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(brti + 0x24)), h = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(brti + 0x28));
        uint format = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(brti + 0x1C));
        byte[] chans = d.AsSpan(brti + 0x58, 4).ToArray();
        return Assemble(newName, w, h, format, new byte[mips][], chans, header, blob, start);
    }
}
