using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Schedule;

/// A hash-keyed BYML dictionary (node 0xC8 with u32 keys, 0xC9 with u64 keys), kept in file order.
public sealed class BymlHashDict
{
    public bool Wide;   // false: u32 keys (0xC8), true: u64 keys (0xC9)
    public readonly List<KeyValuePair<ulong, object?>> Items = [];
}

/// Type-preserving little-endian BYML (v2-v7) reader and writer, for files that are edited and written back.
///
/// Values: string (0xA0), byte[] (0xA1), bool (0xD0), int (0xD1), float (0xD2), uint (0xD3), long (0xD4),
/// ulong (0xD5), double (0xD6), null (0xFF); containers Dictionary&lt;string, object?&gt; (0xC1),
/// List&lt;object?&gt; (0xC0) and <see cref="BymlHashDict"/> (0xC8/0xC9).
///
/// The writer follows the layout of the game's own files (checked by writing every vanilla file back):
///   header "YB" + version, key table, string table (both sorted by UTF-8 bytes), then the 64-bit values and
///   binary blobs (each distinct value once, in first-use order), then the containers depth first, pre-order,
///   with identical containers written once and shared.
public static class BymlDoc
{
    public static object? Parse(byte[] b, out ushort version) => Parse(b, out version, lenient: false);

    public static object? Parse(byte[] b) => Parse(b, out _);

    /// <paramref name="lenient"/>: read what can be read instead of failing — a node type this reader doesn't know
    /// becomes the text "?TT:value" ("?nodeTT" for a container), a string or key index out of range null / "#index",
    /// a container past the end (or nested deeper than 64) null. Such a tree is for reading only: it can't be
    /// written back (the plain view, <see cref="Containers.GameByml.ParsePlain"/>, reads this way).
    public static object? Parse(byte[] b, out ushort version, bool lenient)
    {
        if (b.Length < 16 || b[0] != 'Y' || b[1] != 'B') throw new InvalidDataException("Not a little-endian BYML");
        version = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(2));
        var r = new Reader(b, lenient);
        return r.Root();
    }

    sealed class Reader(byte[] b, bool lenient)
    {
        string[] _keys = [], _strs = [];
        uint U32(int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));

        string[] StrTab(int o)
        {
            if (o == 0) return [];
            int n = (int)(U32(o) >> 8);
            var res = new string[n];
            for (int i = 0; i < n; i++)
            {
                int s = o + (int)U32(o + 4 + 4 * i);
                int z = Array.IndexOf(b, (byte)0, s);
                res[i] = Encoding.UTF8.GetString(b, s, z - s);
            }
            return res;
        }

        public object? Root()
        {
            _keys = StrTab((int)U32(4));
            _strs = StrTab((int)U32(8));
            int root = (int)U32(12);
            return root == 0 ? null : Node(root, 0);
        }

        object? Value(byte t, uint v, int depth) => t switch
        {
            0xA0 => lenient && v >= _strs.Length ? null : _strs[v],
            0xA1 => b.AsSpan((int)v + 4, (int)U32((int)v)).ToArray(),
            0xD0 => v != 0,
            0xD1 => (int)v,
            0xD2 => BitConverter.UInt32BitsToSingle(v),
            0xD3 => v,
            0xD4 => BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan((int)v)),
            0xD5 => BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan((int)v)),
            0xD6 => BitConverter.UInt64BitsToDouble(BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan((int)v))),
            0xFF => null,
            0xC0 or 0xC1 or 0xC8 or 0xC9 => Node((int)v, depth + 1),
            _ => lenient ? $"?{t:X2}:{v}" : throw new InvalidDataException($"Unsupported BYML node type 0x{t:X2}"),
        };

        object? Node(int o, int depth)
        {
            if (lenient && (depth > 64 || o <= 0 || o >= b.Length)) return null;
            if (depth > 128) throw new InvalidDataException("BYML nesting too deep");
            byte t = b[o];
            int n = (int)(U32(o) >> 8);
            switch (t)
            {
                case 0xC0:
                {
                    var list = new List<object?>(n);
                    int p = o + 4 + ((n + 3) & ~3);
                    for (int i = 0; i < n; i++) list.Add(Value(b[o + 4 + i], U32(p + 4 * i), depth));
                    return list;
                }
                case 0xC1:
                {
                    var dict = new Dictionary<string, object?>(n, StringComparer.Ordinal);
                    for (int i = 0; i < n; i++)
                    {
                        int e = o + 4 + 8 * i;
                        int k = (int)(U32(e) & 0xFFFFFF);
                        dict[lenient && k >= _keys.Length ? $"#{k}" : _keys[k]] = Value(b[e + 3], U32(e + 4), depth);
                    }
                    return dict;
                }
                case 0xC8 or 0xC9:
                {
                    var h = new BymlHashDict { Wide = t == 0xC9 };
                    int ks = h.Wide ? 8 : 4, es = ks + 4, types = o + 4 + n * es;
                    for (int i = 0; i < n; i++)
                    {
                        int e = o + 4 + i * es;
                        ulong key = h.Wide ? BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(e)) : U32(e);
                        h.Items.Add(new(key, Value(b[types + i], U32(e + ks), depth)));
                    }
                    return h;
                }
                default: return lenient ? $"?node{t:X2}" : Value(t, U32(o + 4), depth);   // scalar root (not used by the game)
            }
        }
    }

    // ------------------------------------------------------------------ writer

    public static byte[] Write(object? root, ushort version = 7)
    {
        var keys = new SortedSet<string>(Utf8Order.Instance);
        var strs = new SortedSet<string>(Utf8Order.Instance);
        Collect(root, keys, strs);
        var keyList = keys.ToList(); var strList = strs.ToList();
        var keyIdx = keyList.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i, StringComparer.Ordinal);
        var strIdx = strList.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i, StringComparer.Ordinal);

        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write((byte)'Y'); w.Write((byte)'B'); w.Write(version);
        w.Write(0u); w.Write(0u); w.Write(0u);
        if (keyList.Count > 0) { Patch(ms, 4, (uint)ms.Length); WriteStrTab(w, keyList); }
        if (strList.Count > 0) { Patch(ms, 8, (uint)ms.Length); WriteStrTab(w, strList); }

        // 64-bit values and blobs, each distinct value once, first-use order
        var big = new Dictionary<(byte, ulong), uint>();
        var blobs = new Dictionary<string, uint>(StringComparer.Ordinal);
        void Big(object? v)
        {
            switch (v)
            {
                case long or ulong or double:
                {
                    var (t, bits) = Bits(v);
                    if (big.ContainsKey((t, bits))) return;
                    Align(w, 4);
                    big[(t, bits)] = (uint)ms.Length;
                    w.Write(bits);
                    return;
                }
                case byte[] bin:
                {
                    string k = Convert.ToBase64String(bin);
                    if (blobs.ContainsKey(k)) return;
                    Align(w, 4);
                    blobs[k] = (uint)ms.Length;
                    w.Write((uint)bin.Length); w.Write(bin);
                    return;
                }
                case Dictionary<string, object?> d: foreach (var kv in Sorted(d)) Big(kv.Value); return;
                case List<object?> l: foreach (var x in l) Big(x); return;
                case BymlHashDict h: foreach (var kv in h.Items) Big(kv.Value); return;
            }
        }
        Big(root);

        // containers: depth first, pre-order, identical containers shared
        var written = new Dictionary<string, uint>(StringComparer.Ordinal);
        uint Container(object c)
        {
            string sig = Signature(c);
            if (written.TryGetValue(sig, out var at)) return at;
            Align(w, 4);
            uint pos = (uint)ms.Length;
            written[sig] = pos;
            var children = new List<(long Slot, object Child)>();
            switch (c)
            {
                case List<object?> l:
                {
                    w.Write((byte)0xC0);
                    WriteU24(w, l.Count);
                    foreach (var x in l) w.Write(TypeOf(x));
                    Align(w, 4);
                    foreach (var x in l) Slot(x);
                    break;
                }
                case Dictionary<string, object?> d:
                {
                    w.Write((byte)0xC1); WriteU24(w, d.Count);
                    foreach (var kv in Sorted(d))
                    {
                        int ki = keyIdx[kv.Key];
                        w.Write((byte)ki); w.Write((byte)(ki >> 8)); w.Write((byte)(ki >> 16)); w.Write(TypeOf(kv.Value));
                        Slot(kv.Value);
                    }
                    break;
                }
                case BymlHashDict h:
                {
                    w.Write((byte)(h.Wide ? 0xC9 : 0xC8)); WriteU24(w, h.Items.Count);
                    foreach (var kv in h.Items)
                    {
                        if (h.Wide) w.Write(kv.Key); else w.Write((uint)kv.Key);
                        Slot(kv.Value);
                    }
                    foreach (var kv in h.Items) w.Write(TypeOf(kv.Value));
                    Align(w, 4);
                    break;
                }
            }
            foreach (var (slot, child) in children) Patch(ms, slot, Container(child));
            return pos;

            void Slot(object? v)
            {
                switch (v)
                {
                    case null: w.Write(0u); break;
                    case string s: w.Write((uint)strIdx[s]); break;
                    case bool bo: w.Write(bo ? 1u : 0u); break;
                    case int i: w.Write(i); break;
                    case float f: w.Write(BitConverter.SingleToUInt32Bits(f)); break;
                    case uint u: w.Write(u); break;
                    case long or ulong or double: w.Write(big[Bits(v)]); break;
                    case byte[] bin: w.Write(blobs[Convert.ToBase64String(bin)]); break;
                    case Dictionary<string, object?> or List<object?> or BymlHashDict:
                        children.Add((ms.Length, v)); w.Write(0u); break;
                    default: throw new NotSupportedException($"BYML can't store a {v.GetType().Name}");
                }
            }
        }
        if (root is Dictionary<string, object?> or List<object?> or BymlHashDict) Patch(ms, 12, Container(root));
        Align(w, 4);
        return ms.ToArray();
    }

    static IEnumerable<KeyValuePair<string, object?>> Sorted(Dictionary<string, object?> d) => d.OrderBy(kv => kv.Key, Utf8Order.Instance);

    static (byte, ulong) Bits(object v) => v switch
    {
        long l => ((byte)0xD4, (ulong)l),
        ulong u => ((byte)0xD5, u),
        double x => ((byte)0xD6, BitConverter.DoubleToUInt64Bits(x)),
        _ => throw new ArgumentException(),
    };

    public static byte TypeOf(object? v) => v switch
    {
        null => 0xFF, string => 0xA0, byte[] => 0xA1, bool => 0xD0, int => 0xD1, float => 0xD2, uint => 0xD3,
        long => 0xD4, ulong => 0xD5, double => 0xD6,
        List<object?> => 0xC0, Dictionary<string, object?> => 0xC1, BymlHashDict h => h.Wide ? (byte)0xC9 : (byte)0xC8,
        _ => throw new NotSupportedException($"BYML can't store a {v.GetType().Name}"),
    };

    /// A canonical text form: equal for structurally identical values of identical types.
    public static string Signature(object? v)
    {
        var sb = new StringBuilder();
        Sig(v, sb);
        return sb.ToString();
    }

    static void Sig(object? v, StringBuilder sb)
    {
        switch (v)
        {
            case null: sb.Append('n'); break;
            case string s: sb.Append("s").Append(s.Length).Append(':').Append(s); break;
            case byte[] b: sb.Append("b").Append(Convert.ToBase64String(b)).Append(';'); break;
            case bool b: sb.Append(b ? 'T' : 'F'); break;
            case int i: sb.Append('i').Append(i).Append(';'); break;
            case float f: sb.Append('f').Append(BitConverter.SingleToUInt32Bits(f)).Append(';'); break;
            case uint u: sb.Append('u').Append(u).Append(';'); break;
            case long l: sb.Append('l').Append(l).Append(';'); break;
            case ulong u: sb.Append('U').Append(u).Append(';'); break;
            case double x: sb.Append('d').Append(BitConverter.DoubleToUInt64Bits(x)).Append(';'); break;
            case List<object?> l: sb.Append('[').Append(l.Count).Append(':'); foreach (var x in l) Sig(x, sb); sb.Append(']'); break;
            case Dictionary<string, object?> d:
                sb.Append('{').Append(d.Count).Append(':');
                foreach (var kv in Sorted(d)) { sb.Append(kv.Key.Length).Append(':').Append(kv.Key); Sig(kv.Value, sb); }
                sb.Append('}');
                break;
            case BymlHashDict h:
                sb.Append(h.Wide ? "H" : "h").Append(h.Items.Count).Append(':');
                foreach (var kv in h.Items) { sb.Append(kv.Key).Append('='); Sig(kv.Value, sb); }
                sb.Append('>');
                break;
            default: throw new NotSupportedException(v.GetType().Name);
        }
    }

    /// Structural equality (types and raw bits), ignoring dictionary order.
    public static bool DeepEqual(object? a, object? b) => Signature(a) == Signature(b);

    static void Collect(object? v, SortedSet<string> keys, SortedSet<string> strs)
    {
        switch (v)
        {
            case string s: strs.Add(s); break;
            case Dictionary<string, object?> d: foreach (var kv in d) { keys.Add(kv.Key); Collect(kv.Value, keys, strs); } break;
            case List<object?> l: foreach (var x in l) Collect(x, keys, strs); break;
            case BymlHashDict h: foreach (var kv in h.Items) Collect(kv.Value, keys, strs); break;
        }
    }

    static void WriteStrTab(BinaryWriter w, List<string> list)
    {
        var bytes = list.Select(Encoding.UTF8.GetBytes).ToList();
        w.Write((byte)0xC2); WriteU24(w, list.Count);
        uint off = (uint)(4 + 4 * (list.Count + 1));
        foreach (var b in bytes) { w.Write(off); off += (uint)b.Length + 1; }
        w.Write(off);
        foreach (var b in bytes) { w.Write(b); w.Write((byte)0); }
        Align(w, 4);
    }

    static void WriteU24(BinaryWriter w, int v) { w.Write((byte)v); w.Write((byte)(v >> 8)); w.Write((byte)(v >> 16)); }

    static void Align(BinaryWriter w, int a) { while (w.BaseStream.Length % a != 0) w.Write((byte)0); }

    static void Patch(MemoryStream ms, long at, uint v)
    {
        long keep = ms.Position;
        ms.Position = at;
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        ms.Write(b);
        ms.Position = keep;
    }

    sealed class Utf8Order : IComparer<string>
    {
        public static readonly Utf8Order Instance = new();
        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x == null) return -1;
            if (y == null) return 1;
            return Encoding.UTF8.GetBytes(x).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(y));
        }
    }
}
