using System.Text;

namespace OotModStudio.Import.Write;

/// Builds nn::util::ResDic Patricia-trie nodes (the "_DIC"-less dictionary BFRES uses for named arrays).
/// Node 0 is the root (reference bit -1, empty key); node i+1 is key i. Bits are numbered from the last byte's LSB.
public static class ResDictBuilder
{
    public sealed record Node(int Reference, ushort Left, ushort Right, string Key);

    static int Bit(byte[] key, int bit)
    {
        int byteIdx = bit >> 3;
        if (bit < 0 || byteIdx >= key.Length) return 0;
        return (key[key.Length - 1 - byteIdx] >> (bit & 7)) & 1;
    }

    static int FirstDifference(byte[] a, byte[] b)
    {
        int n = Math.Max(a.Length, b.Length) * 8;
        for (int i = 0; i < n; i++) if (Bit(a, i) != Bit(b, i)) return i;
        return -1;
    }

    public static List<Node> Build(IReadOnlyList<string> keys)
    {
        int n = keys.Count;
        var refBit = new int[n + 1];
        var child = new int[n + 1, 2];
        var bytes = new byte[n + 1][];
        refBit[0] = -1; child[0, 0] = 0; child[0, 1] = 0; bytes[0] = [];
        for (int k = 0; k < n; k++)
        {
            int idx = k + 1;
            var key = Encoding.UTF8.GetBytes(keys[k]);
            bytes[idx] = key;
            // search for the closest existing key
            int prev = 0, cur = child[0, 0];
            while (refBit[cur] > refBit[prev]) { prev = cur; cur = child[cur, Bit(key, refBit[cur])]; }
            int diff = FirstDifference(bytes[cur], key);
            if (diff < 0) throw new ArgumentException($"Duplicate dictionary key '{keys[k]}'");
            // walk again to the insertion point
            prev = 0; cur = child[0, 0];
            while (refBit[cur] > refBit[prev] && refBit[cur] < diff) { prev = cur; cur = child[cur, Bit(key, refBit[cur])]; }
            refBit[idx] = diff;
            int dir = Bit(key, diff);
            child[idx, dir] = idx;
            child[idx, 1 - dir] = cur;
            if (prev == 0) child[0, 0] = idx; else child[prev, Bit(key, refBit[prev])] = idx;
        }
        var res = new List<Node>(n + 1);
        for (int i = 0; i <= n; i++) res.Add(new Node(refBit[i], (ushort)child[i, 0], (ushort)child[i, 1], i == 0 ? "" : keys[i - 1]));
        return res;
    }
}
