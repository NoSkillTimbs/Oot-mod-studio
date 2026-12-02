using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Catalog;

/// Writes the tree <see cref="Byml.Parse"/> returns back to a little-endian BYML (same node types: dictionaries,
/// arrays, string, bool, int, float, uint, long, ulong, double, binary, null). Hash dictionaries (0xC8/0xC9) are not
/// written: the reader turns them into hex-keyed dictionaries, so a document that had them can't be told apart and
/// callers should check <see cref="RoundTrips"/> before replacing a file.
public static class BymlWriter
{
    public static byte[] Write(object? root, ushort version = 7)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        var strs = new SortedSet<string>(StringComparer.Ordinal);
        Collect(root, keys, strs);
        var keyList = keys.ToList();
        var strList = strs.ToList();
        var keyIdx = keyList.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i, StringComparer.Ordinal);
        var strIdx = strList.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i, StringComparer.Ordinal);

        var o = new List<byte>(4096);
        o.AddRange("YB"u8.ToArray());
        AddU16(o, version);
        AddU32(o, 0); AddU32(o, 0); AddU32(o, 0);
        if (keyList.Count > 0) { Patch(o, 4, (uint)o.Count); StringTable(o, keyList); }
        if (strList.Count > 0) { Patch(o, 8, (uint)o.Count); StringTable(o, strList); }
        if (root is Dictionary<string, object?> or List<object?>)
        {
            Patch(o, 12, (uint)o.Count);
            Container(o, root, keyIdx, strIdx);
        }
        Align(o, 4);
        return o.ToArray();
    }

    /// True when writing the parsed document gives a file that parses to the same tree.
    public static bool RoundTrips(byte[] byml)
    {
        try
        {
            var a = Containers.GameByml.ParsePlain(byml);
            var b = Containers.GameByml.ParsePlain(Write(a, BinaryPrimitives.ReadUInt16LittleEndian(byml.AsSpan(2))));
            return Same(a, b);
        }
        catch { return false; }
    }

    public static bool Same(object? a, object? b) => (a, b) switch
    {
        (null, null) => true,
        (Dictionary<string, object?> x, Dictionary<string, object?> y) => x.Count == y.Count && x.All(kv => y.TryGetValue(kv.Key, out var v) && Same(kv.Value, v)),
        (List<object?> x, List<object?> y) => x.Count == y.Count && x.Zip(y).All(p => Same(p.First, p.Second)),
        (byte[] x, byte[] y) => x.AsSpan().SequenceEqual(y),
        (float x, float y) => BitConverter.SingleToInt32Bits(x) == BitConverter.SingleToInt32Bits(y),
        _ => a != null && b != null && a.GetType() == b.GetType() && a.Equals(b),
    };

    static void Collect(object? v, SortedSet<string> keys, SortedSet<string> strs)
    {
        switch (v)
        {
            case Dictionary<string, object?> d:
                foreach (var (k, x) in d)
                {
                    if (k.StartsWith('#')) throw new InvalidDataException($"unknown key {k}");
                    keys.Add(k); Collect(x, keys, strs);
                }
                break;
            case List<object?> l: foreach (var x in l) Collect(x, keys, strs); break;
            case string s:
                if (s.StartsWith("?node", StringComparison.Ordinal) || (s.Length > 1 && s[0] == '?' && s.Contains(':'))) throw new InvalidDataException($"unreadable value {s}");
                strs.Add(s); break;
        }
    }

    static void StringTable(List<byte> o, List<string> list)
    {
        int start = o.Count;
        AddU32(o, 0xC2u | ((uint)list.Count << 8));
        int offs = o.Count;
        for (int i = 0; i <= list.Count; i++) AddU32(o, 0);
        for (int i = 0; i < list.Count; i++)
        {
            Patch(o, offs + 4 * i, (uint)(o.Count - start));
            o.AddRange(Encoding.UTF8.GetBytes(list[i])); o.Add(0);
        }
        Patch(o, offs + 4 * list.Count, (uint)(o.Count - start));
        Align(o, 4);
    }

    static byte TypeOf(object? v) => v switch
    {
        null => 0xFF,
        string => 0xA0,
        byte[] => 0xA1,
        bool => 0xD0,
        int => 0xD1,
        float => 0xD2,
        uint => 0xD3,
        long => 0xD4,
        ulong => 0xD5,
        double => 0xD6,
        List<object?> => 0xC0,
        Dictionary<string, object?> => 0xC1,
        _ => throw new InvalidDataException($"can't write {v.GetType().Name}"),
    };

    /// Writes one container at the end of the buffer, then its child containers and 8-byte values after it.
    static void Container(List<byte> o, object? node, Dictionary<string, int> keyIdx, Dictionary<string, int> strIdx)
    {
        var pending = new List<(int Slot, object? Value)>();
        if (node is List<object?> l)
        {
            AddU32(o, 0xC0u | ((uint)l.Count << 8));
            foreach (var x in l) o.Add(TypeOf(x));
            Align(o, 4);
            foreach (var x in l) { pending.Add((o.Count, x)); AddU32(o, 0); }
        }
        else if (node is Dictionary<string, object?> d)
        {
            AddU32(o, 0xC1u | ((uint)d.Count << 8));
            foreach (var (k, x) in d.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                AddU32(o, (uint)keyIdx[k] | ((uint)TypeOf(x) << 24));
                pending.Add((o.Count, x)); AddU32(o, 0);
            }
        }
        foreach (var (slot, x) in pending)
        {
            switch (x)
            {
                case null: break;
                case string s: Patch(o, slot, (uint)strIdx[s]); break;
                case bool b: Patch(o, slot, b ? 1u : 0u); break;
                case int i: Patch(o, slot, (uint)i); break;
                case float f: Patch(o, slot, (uint)BitConverter.SingleToInt32Bits(f)); break;
                case uint u: Patch(o, slot, u); break;
                case long or ulong or double:
                    Align(o, 8);
                    Patch(o, slot, (uint)o.Count);
                    var eight = new byte[8];
                    if (x is long ll) BinaryPrimitives.WriteInt64LittleEndian(eight, ll);
                    else if (x is ulong ul) BinaryPrimitives.WriteUInt64LittleEndian(eight, ul);
                    else BinaryPrimitives.WriteDoubleLittleEndian(eight, (double)x);
                    o.AddRange(eight);
                    break;
                case byte[] bin:
                    Align(o, 4);
                    Patch(o, slot, (uint)o.Count);
                    AddU32(o, (uint)bin.Length); o.AddRange(bin); Align(o, 4);
                    break;
                default:
                    Align(o, 4);
                    Patch(o, slot, (uint)o.Count);
                    Container(o, x, keyIdx, strIdx);
                    break;
            }
        }
    }

    static void AddU16(List<byte> o, ushort v) { o.Add((byte)v); o.Add((byte)(v >> 8)); }
    static void AddU32(List<byte> o, uint v) { o.Add((byte)v); o.Add((byte)(v >> 8)); o.Add((byte)(v >> 16)); o.Add((byte)(v >> 24)); }
    static void Patch(List<byte> o, int at, uint v) { o[at] = (byte)v; o[at + 1] = (byte)(v >> 8); o[at + 2] = (byte)(v >> 16); o[at + 3] = (byte)(v >> 24); }
    static void Align(List<byte> o, int a) { while (o.Count % a != 0) o.Add(0); }
}
