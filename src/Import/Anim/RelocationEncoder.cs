namespace OotModStudio.Import.Anim;

/// Groups relocated pointer slots into nn::util relocation entries (position, structCount, offsetCount, paddingCount)
/// the way the game's toolchain does for animation archives (reproduces every vanilla _RLT byte for byte):
///   the slots are split into maximal runs of consecutive 8-byte slots (at most 255); each run not yet used takes
///   the first later unused run of the same length within reach (gap ≤ 255 slots) as its repeat stride, and every
///   further run of that length at the same stride joins the entry.
public static class RelocationEncoder
{
    public static List<(uint Pos, ushort Structs, byte Offsets, byte Padding)> Encode(IReadOnlyList<int> sortedSlots)
    {
        var runs = new List<(int Start, int Len)>();
        for (int i = 0; i < sortedSlots.Count;)
        {
            int start = sortedSlots[i], len = 1;
            while (i + len < sortedSlots.Count && sortedSlots[i + len] == start + len * 8 && len < 255) len++;
            runs.Add((start, len));
            i += len;
        }
        var byStart = new Dictionary<int, int>();
        for (int i = 0; i < runs.Count; i++) byStart[runs[i].Start] = i;
        var done = new bool[runs.Count];
        var res = new List<(uint, ushort, byte, byte)>();
        for (int i = 0; i < runs.Count; i++)
        {
            if (done[i]) continue;
            var (s, len) = runs[i];
            done[i] = true;
            int stride = 0;
            for (int j = i + 1; j < runs.Count; j++)
            {
                if ((runs[j].Start - s) / 8 - len > 255) break;
                if (done[j] || runs[j].Len != len) continue;
                stride = runs[j].Start - s;
                break;
            }
            int count = 1;
            if (stride > 0)
                while (count < 65535 && byStart.TryGetValue(s + count * stride, out int k) && !done[k] && runs[k].Len == len) { done[k] = true; count++; }
            res.Add(((uint)s, (ushort)count, (byte)len, (byte)(count > 1 ? stride / 8 - len : 0)));
        }
        return res;
    }
}
