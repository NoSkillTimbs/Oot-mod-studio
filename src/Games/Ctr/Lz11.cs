namespace OotModStudio.Games.Ctr;

public enum CtrCompression { None, Lz11, Lzs }

/// The 3DS games' file compressions: LZ11 (Nintendo LZ77, header 0x11), and the "LzS" LZSS variant some Grezzo
/// files carry. Archives may also be stored plain under a .lzs name (mods often do that).
public static class Lz11
{
    public static CtrCompression Detect(byte[] d)
    {
        if (d.Length >= 4 && d[0] == 0x11 && !(d[1] == 'A' && d[2] == 'R')) return CtrCompression.Lz11;
        if (d.Length >= 16 && d[0] == 'L' && d[1] == 'z' && d[2] == 'S') return CtrCompression.Lzs;
        return CtrCompression.None;
    }

    /// Decompresses whatever <see cref="Detect"/> finds (plain data is returned as it is).
    public static byte[] Unpack(byte[] d, out CtrCompression kind)
    {
        kind = Detect(d);
        return kind switch { CtrCompression.Lz11 => Decompress(d), CtrCompression.Lzs => DecompressLzs(d), _ => d };
    }

    public static byte[] Pack(byte[] d, CtrCompression kind) => kind == CtrCompression.Lz11 ? Compress(d) : d;

    public static byte[] Decompress(byte[] d)
    {
        if (d.Length < 4 || d[0] != 0x11) throw new InvalidDataException("not LZ11 data");
        int size = d[1] | d[2] << 8 | d[3] << 16, p = 4;
        if (size == 0) { size = BitConverter.ToInt32(d, 4); p = 8; }
        var o = new byte[size];
        int n = 0;
        while (n < size)
        {
            if (p >= d.Length) throw new InvalidDataException("LZ11 data ends early");
            int flags = d[p++];
            for (int b = 0; b < 8 && n < size; b++)
            {
                if ((flags & 0x80 >> b) == 0) { o[n++] = d[p++]; continue; }
                int b0 = d[p], len, disp;
                switch (b0 >> 4)
                {
                    case 0: len = ((b0 & 0xF) << 4 | d[p + 1] >> 4) + 0x11; disp = ((d[p + 1] & 0xF) << 8 | d[p + 2]) + 1; p += 3; break;
                    case 1: len = ((b0 & 0xF) << 12 | d[p + 1] << 4 | d[p + 2] >> 4) + 0x111; disp = ((d[p + 2] & 0xF) << 8 | d[p + 3]) + 1; p += 4; break;
                    default: len = (b0 >> 4) + 1; disp = ((b0 & 0xF) << 8 | d[p + 1]) + 1; p += 2; break;
                }
                if (disp > n) throw new InvalidDataException("LZ11 back-reference before the start");
                for (int i = 0; i < len && n < size; i++, n++) o[n] = o[n - disp];
            }
        }
        return o;
    }

    /// Greedy LZ11 with hash chains (window 4 KB, matches 3..65808).
    public static byte[] Compress(byte[] src)
    {
        var o = new List<byte>(src.Length / 2 + 16) { 0x11 };
        if (src.Length is > 0 and <= 0xFFFFFF) { o.Add((byte)src.Length); o.Add((byte)(src.Length >> 8)); o.Add((byte)(src.Length >> 16)); }
        else { o.AddRange([0, 0, 0]); o.AddRange(BitConverter.GetBytes(src.Length)); }
        var head = new int[1 << 15]; Array.Fill(head, -1);
        var prev = new int[src.Length];
        int Key(int i) => (src[i] << 10 ^ src[i + 1] << 5 ^ src[i + 2]) & 0x7FFF;
        void Insert(int i) { if (i + 2 < src.Length) { int k = Key(i); prev[i] = head[k]; head[k] = i; } }
        int pos = 0;
        while (pos < src.Length)
        {
            int flagAt = o.Count; o.Add(0);
            byte flags = 0;
            for (int b = 0; b < 8 && pos < src.Length; b++)
            {
                int bestLen = 0, bestDisp = 0;
                if (pos + 2 < src.Length)
                {
                    int cand = head[Key(pos)], tries = 0;
                    int maxLen = Math.Min(0x10110, src.Length - pos);
                    while (cand >= 0 && pos - cand <= 0x1000 && tries++ < 96)
                    {
                        int l = 0;
                        while (l < maxLen && src[cand + l] == src[pos + l]) l++;
                        if (l > bestLen) { bestLen = l; bestDisp = pos - cand; if (l == maxLen) break; }
                        cand = prev[cand];
                    }
                }
                if (bestLen >= 3)
                {
                    flags |= (byte)(0x80 >> b);
                    int d = bestDisp - 1;
                    if (bestLen <= 0x10) { o.Add((byte)((bestLen - 1) << 4 | d >> 8)); o.Add((byte)d); }
                    else if (bestLen <= 0x110) { int l = bestLen - 0x11; o.Add((byte)(l >> 4)); o.Add((byte)((l & 0xF) << 4 | d >> 8)); o.Add((byte)d); }
                    else { int l = bestLen - 0x111; o.Add((byte)(0x10 | l >> 12)); o.Add((byte)(l >> 4)); o.Add((byte)((l & 0xF) << 4 | d >> 8)); o.Add((byte)d); }
                    for (int i = 0; i < bestLen; i++) Insert(pos + i);
                    pos += bestLen;
                }
                else { o.Add(src[pos]); Insert(pos); pos++; }
            }
            o[flagAt] = flags;
        }
        while (o.Count % 4 != 0) o.Add(0);
        return o.ToArray();
    }

    /// "LzS\x01", decompressed size, compressed size, then Okumura LZSS (4 KB ring starting at 0xFEE, flags LSB first).
    public static byte[] DecompressLzs(byte[] d)
    {
        int size = BitConverter.ToInt32(d, 8), csize = BitConverter.ToInt32(d, 12);
        var o = new byte[size];
        var ring = new byte[4096];
        int r = 0xFEE, p = 16, n = 0, end = Math.Min(d.Length, 16 + Math.Max(0, csize));
        uint flags = 0;
        while (n < size && p < end)
        {
            if (((flags >>= 1) & 0x100) == 0) { flags = (uint)d[p++] | 0xFF00; if (p >= end) break; }
            if ((flags & 1) != 0) { byte c = d[p++]; o[n++] = c; ring[r] = c; r = (r + 1) & 0xFFF; }
            else
            {
                if (p + 1 >= end) break;
                int i = d[p] | (d[p + 1] & 0xF0) << 4, j = (d[p + 1] & 0x0F) + 3; p += 2;
                for (int k = 0; k < j && n < size; k++) { byte c = ring[(i + k) & 0xFFF]; o[n++] = c; ring[r] = c; r = (r + 1) & 0xFFF; }
            }
        }
        return o;
    }
}
