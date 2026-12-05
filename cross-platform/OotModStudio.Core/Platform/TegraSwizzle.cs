namespace OotModStudio.Platform;

/// Pure managed Tegra X1 (Switch 1) and Tegra Orin (Switch 2 / Ounce) block-linear deswizzler.
/// Eliminates the Windows-only tegra_swizzle_x64.dll native dependency across macOS arm64, Linux, and Windows.
public static class TegraSwizzle
{
    public static byte[] DeswizzleBlockLinear(
        byte[] swizzled,
        int widthInBlocks,
        int heightInBlocks,
        int depth,
        int blockHeight,
        int bytesPerBlock,
        bool isOrin)
    {
        if (widthInBlocks <= 0 || heightInBlocks <= 0 || depth <= 0 || bytesPerBlock <= 0)
            return [];

        int bh = Math.Max(1, blockHeight);
        int widthInBytes = widthInBlocks * bytesPerBlock;
        int widthInGobs = (widthInBytes + 63) / 64;
        int rowsPerTile = 8 * bh;
        int tilesY = (heightInBlocks + rowsPerTile - 1) / rowsPerTile;
        long gobRowStride = 512L * bh * widthInGobs;
        long sliceStride = tilesY * gobRowStride;

        long outLen = (long)widthInBlocks * heightInBlocks * depth * bytesPerBlock;
        var dst = new byte[outLen];
        bool alignedBlock = bytesPerBlock <= 16 && (16 % bytesPerBlock == 0);
        int srcLen = swizzled.Length;

        for (int z = 0; z < depth; z++)
        {
            long zBase = z * sliceStride;
            long dstZBase = (long)z * widthInBlocks * heightInBlocks * bytesPerBlock;

            for (int y = 0; y < heightInBlocks; y++)
            {
                long yTileBase = zBase + (long)(y / rowsPerTile) * gobRowStride + (long)((y % rowsPerTile) / 8) * 512L;
                int yOff = y & 7;
                int intraY = isOrin
                    ? ((yOff >> 2) * 128) + ((yOff & 3) * 16)
                    : ((yOff >> 1) * 64) + ((yOff & 1) * 16);
                long dstRowBase = dstZBase + (long)y * widthInBytes;

                if (alignedBlock)
                {
                    for (int x = 0; x < widthInBlocks; x++)
                    {
                        int xByte = x * bytesPerBlock;
                        int xOff = xByte & 63;
                        int intraX = isOrin
                            ? ((xOff >> 5) * 256) + (((xOff & 31) >> 4) * 64) + (xOff & 15)
                            : ((xOff >> 5) * 256) + (((xOff & 31) >> 4) * 32) + (xOff & 15);
                        long srcOff = yTileBase + (long)(xByte >> 6) * (512L * bh) + intraY + intraX;
                        if (srcOff >= 0 && srcOff + bytesPerBlock <= srcLen)
                            Buffer.BlockCopy(swizzled, (int)srcOff, dst, (int)(dstRowBase + xByte), bytesPerBlock);
                    }
                }
                else
                {
                    for (int xByte = 0; xByte < widthInBytes; xByte++)
                    {
                        int xOff = xByte & 63;
                        int intraX = isOrin
                            ? ((xOff >> 5) * 256) + (((xOff & 31) >> 4) * 64) + (xOff & 15)
                            : ((xOff >> 5) * 256) + (((xOff & 31) >> 4) * 32) + (xOff & 15);
                        long srcOff = yTileBase + (long)(xByte >> 6) * (512L * bh) + intraY + intraX;
                        if (srcOff >= 0 && srcOff < srcLen)
                            dst[dstRowBase + xByte] = swizzled[srcOff];
                    }
                }
            }
        }

        return dst;
    }
}
