using System.Buffers.Binary;
using System.Text;
using OotModStudio.Import.Materials;

namespace OotModStudio.Import.Write;

/// Reads every mip level of a plain (unpacked) .bntx back to RGBA8 as stored (no channel selectors applied), for the
/// colour round-trip harness and the mod check's mip detector (<see cref="MipCheck"/>). The level offsets come from the
/// BRTI mip table; each level is deswizzled with its own block height (the Tegra rule: halve the mip-0 block height
/// while the level is no taller than half of it).
public static class TextureLevels
{
    public sealed record Levels(string Name, uint Format, bool Srgb, byte[] Channels, IReadOnlyList<RgbaImage> Images);

    public static Levels Decode(byte[] plainBntx)
    {
        var d = plainBntx;
        if (!Preview.Textures.TextureDecoder.IsBntx(d)) throw new InvalidDataException("not a BNTX file");
        long P(int o) => BinaryPrimitives.ReadInt64LittleEndian(d.AsSpan(o));
        uint U(int o) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o));
        int texArr = (int)P(0x28), brti = (int)P(texArr);
        if (Encoding.ASCII.GetString(d, brti, 4) != "BRTI") throw new InvalidDataException("BNTX texture header not found");
        int tile = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(brti + 0x12));   // 0 block-linear, 1 linear
        int mips = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(brti + 0x16));
        uint format = U(brti + 0x1C);
        int w = (int)U(brti + 0x24), h = (int)U(brti + 0x28);
        int bhLog2 = (int)(U(brti + 0x34) & 7);
        int imageSize = (int)U(brti + 0x50);
        var chans = d.AsSpan(brti + 0x58, 4).ToArray();
        int mipTable = (int)P(brti + 0x70);
        long first = P(mipTable);
        var (bw, bh, bpb) = Block(format);
        var images = new List<RgbaImage>();
        for (int m = 0; m < mips; m++)
        {
            int lw = Math.Max(1, w >> m), lh = Math.Max(1, h >> m);
            int bx = (lw + bw - 1) / bw, by = (lh + bh - 1) / bh;
            long start = P(mipTable + m * 8);
            long end = m + 1 < mips ? P(mipTable + (m + 1) * 8) : first + imageSize;
            var data = d.AsSpan((int)start, (int)Math.Min(end - start, d.Length - start)).ToArray();
            byte[] linear;
            if (tile == 1) linear = data;   // linear tiling (not used by the game's textures)
            else
            {
                int blockH = 1 << Math.Min(bhLog2, 5);
                while (blockH > 1 && by <= blockH / 2 * 8) blockH /= 2;
                linear = Preview.Textures.TextureDecoder.Deswizzle(data, bx, by, 1, blockH, bpb, true);
            }
            var rgba = Preview.Textures.TextureDecoder.DecodeLinear(linear, format, lw, lh, out var err)
                       ?? throw new InvalidDataException($"mip {m}: {err}");
            images.Add(new RgbaImage(lw, lh, rgba));
        }
        string name = "";
        try { name = Preview.Textures.TextureDecoder.ParseBntx(d).Textures[0].Name ?? ""; } catch (Exception) { }
        return new Levels(name, format, (format & 0xFF) == 0x06, chans, images);
    }

    static (int W, int H, int Bpb) Block(uint fmt)
    {
        uint type = fmt >> 8;
        (int, int)[] astc = [(4, 4), (5, 4), (5, 5), (6, 5), (6, 6), (8, 5), (8, 6), (8, 8), (10, 5), (10, 6), (10, 8), (10, 10), (12, 10), (12, 12)];
        if (type is >= 0x2D and <= 0x3A) { var b = astc[type - 0x2D]; return (b.Item1, b.Item2, 16); }
        return type switch
        {
            0x1A or 0x1D => (4, 4, 8),
            0x1B or 0x1C or 0x1E or 0x1F or 0x20 => (4, 4, 16),
            0x02 => (1, 1, 1), 0x09 or 0x07 or 0x08 or 0x05 or 0x06 or 0x03 or 0x04 or 0x0A or 0x3B => (1, 1, 2),
            0x0B or 0x0C or 0x0E => (1, 1, 4),
            _ => throw new NotSupportedException($"format 0x{fmt:X4} not read here"),
        };
    }
}
