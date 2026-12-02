using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Schedule;

/// Reader for the game's animation sequence files (AS/&lt;name&gt;.root.asb, "ASB " version 0x41B).
///
/// A file is a set of named <b>commands</b> (the animation sequences a schedule, an event or the AI asks for by
/// name: Wait, Rest, Act_Song …), each pointing at the root of a tree of <b>nodes</b>. Leaves that play something
/// are skeletal-animation nodes carrying a clip name; the nodes above them choose (by a blackboard value, by what
/// was playing before, at random), order (sequential) or blend.
///
/// The layout below was worked out from the 919 files of the game dump (TotK's 0x417 is the same family but its
/// header and tables differ). All values little-endian. "Verified" = holds in every file of the dump.
///
/// <code>
/// Header, 0x80 bytes
///   00 "ASB "            04 version 0x41B        08 file name (string offset)
///   0C command count     10 commands offset (always 0x80), 0x30 bytes each
///   14 node count        18 nodes offset, 0x24 bytes each
///   1C event-node count  20 node bodies offset
///   24 slot count        28 slots: 16 bytes (partial name, index, second name, flag)          [meaning partly known]
///   2C record count      30 records: 0x18 bytes (0, offset to (float, u32, u32), GUID)        [blend/interpolation
///   34 index array: u32 indices into the records; a node owns [base, base + count) of it        settings? unverified]
///   38 blackboard        3C string pool          40 (4 bytes, 0)                              60 string pool size
///   44, 64, 68, 70, 74, 78, 7C  further tables (0x70 names "ASMarking" values, 0x7C name + float)  [not read]
///   48 (count at 4C) 0x20-byte records (value shaping for float inputs?)                       [not read]
///   54 (count at 50) bone groups: (offset, name, count, 0) -> (bone name, weight)              [not read]
///   5C (count at 58) partials: (offset, name, count) -> (bone name, u16, u16)                  [not read]
///   6C tag list: count, then string offsets. Tag groups (count, string offsets) follow; commands, nodes and
///      previous-tag selectors point at a group by file offset.
///
/// Command, 0x30 bytes
///   00 name   04 tag group offset (0 = none)   08 float   0C float (-1 or a frame count)   10,14,18 u32
///   1C GUID   2C u16 root node index   2E u16 (always 0)
///
/// Node, 0x24 bytes
///   00 u16 type   02 u8 count into the index array (0x34)   03 u8 flags (0..3, meaning unknown)
///   04 tag group offset (0 = none)   08 body offset   0C,0E u16 (unknown)
///   10 u16 base into the index array (verified: running sum of the counts)   12 u16 (unknown)   14 GUID
///
/// Node body = parameters (fixed size per type) + link header + link offsets + link entries
///   A parameter is two u32: (flags, value). flags bit 31 = the value comes from a blackboard parameter, whose
///   index within its type is the low 16 bits; with flag bits 0x40000000 or 0x02000000 the index is often past the
///   file's own blackboard, so those refer to something else (kept raw). Otherwise the value is immediate (a string
///   offset, an int, a float).
///   Link header: 4 x (u8 count, u8 first index) = children, "next" links, event nodes, frame controllers.
///   Then one u32 file offset per link, then the entries:
///     child entry      = condition words (by parent type, see <see cref="AsbFile.ChildEntrySize"/>) + u32 node index
///     next entry       = u32 key (meaning unknown; kept raw) + u32 node index
///     event / frame    = u32 node index
///   Type 4 has 4 more bytes between the link header and the offsets; type 26 has data after its entries; four
///   nodes of Npc_Kokiri_WC have a gap between offsets and entries, so the offsets are followed, not assumed.
///
/// Blackboard (0x38): 7 x (u16 count, u16 first index, u16 value offset, u16 0) for string, int, (unknown type),
///   float, bool, vec3, (unknown type); then one u32 per parameter (name string offset, bit 31 = a flag); then values.
/// </code>
///
/// Node types (names follow the TotK community names where the data agrees; 26 and 27 are new here):
/// 1 float selector, 2 string selector, 3 skeletal animation (parameter 0 = clip name), 4 (unknown, one child),
/// 6 1-D blender, 7 sequential (children in play order), 8 int selector, 9 simultaneous, 10 event, 11 material
/// animation, 12 frame controller, 13 dummy animation, 14 random selector, 16 previous-tag selector (parameter 0:
/// 1 = by the tag of the animation that was playing, 0 = by the tag of the command before), 17 bone-position
/// selector, 18 bone-visibility animation, 19 initial frame, 20 bone blender, 21 bool selector, 22 alert (a
/// developer message), 23 subtract animation, 26 (2-D blend with a triangle list), 27 (partial blend, one child).
///
/// Clip names: 84,624 of the 84,685 skeletal-animation nodes hold the name as an immediate string, exactly as the
/// clip is named in the character's animation archives; 61 take it from a string blackboard parameter (set by code).
/// No name is built from parts. No file names another .asb.
///
/// Not interpreted: when a "next" link fires and what its key is; the order of a bool selector's two children;
/// every table marked [not read]; the u8/u16 fields marked unknown.
public sealed partial class AsbFile
{
    public const uint Magic = 0x20425341;   // "ASB "
    public const uint KnownVersion = 0x41B;

    public uint Version { get; private set; }
    public string Name { get; private set; } = "";
    /// The 32 header words as stored.
    public IReadOnlyList<uint> Header { get; private set; } = [];
    public IReadOnlyList<AsbCommand> Commands { get; private set; } = [];
    public IReadOnlyList<AsbNode> Nodes { get; private set; } = [];
    public IReadOnlyList<string> Tags { get; private set; } = [];
    /// Blackboard parameter names by type slot (0 string, 1 int, 3 float, 4 bool, 5 vec3; 2 and 6 unknown).
    public IReadOnlyList<IReadOnlyList<string>> Blackboard { get; private set; } = [];
    /// Things in the file that didn't fit the layout (a link to a node that doesn't exist, an unknown node type).
    public IReadOnlyList<string> Anomalies => _anomalies;

    readonly List<string> _anomalies = [];
    byte[] _d = [];
    int _pool, _poolSize;
    // read once per offset: a file that points many nodes at one group or string costs one read, not one each
    readonly Dictionary<uint, IReadOnlyList<string>> _tagGroups = [];
    readonly Dictionary<uint, string?> _strings = [];
    const int MaxString = 1024;
    readonly Dictionary<string, AsbCommand> _byName = new(StringComparer.Ordinal);

    public static bool IsAsb(ReadOnlySpan<byte> data) => data.Length >= 0x80 && BinaryPrimitives.ReadUInt32LittleEndian(data) == Magic;

    /// Bytes of the parameters before the link header, by node type.
    static readonly Dictionary<int, int> ParamBytes = new()
    {
        [1] = 24, [2] = 24, [3] = 36, [4] = 0, [6] = 16, [7] = 28, [8] = 24, [9] = 8, [10] = 8, [11] = 24, [12] = 124, [13] = 20, [14] = 36,
        [16] = 8, [17] = 36, [18] = 36, [19] = 56, [20] = 32, [21] = 24, [22] = 12, [23] = 4, [26] = 28, [27] = 28,
    };

    /// Bytes of a child entry (condition + node index) by parent type; 4 (just the index) for the others.
    public static int ChildEntrySize(int type) => type switch { 1 or 6 or 17 => 20, 2 or 8 or 14 => 12, 16 => 8, _ => 4 };

    /// Reads a sequence file. Whatever is wrong with the bytes (cut short, an offset or a count that points
    /// outside the file) is reported here, as an <see cref="InvalidDataException"/> saying what: nothing is read
    /// from the bytes after this returns, so no question asked later can fail on them.
    public static AsbFile Parse(byte[] data)
    {
        if (!IsAsb(data)) throw new InvalidDataException("Not an animation sequence file (no \"ASB \" header).");
        var f = new AsbFile { _d = data };
        f.Read();
        // every condition is worded now (it reads tag groups and strings), and kept on its link
        foreach (var n in f.Nodes) foreach (var l in n.ChildLinks) l.When = f.ReadCondition(n, l);
        return f;
    }

    Guid GuidAt(long o)
    {
        if (o < 0 || o + 16 > _d.Length) throw new InvalidDataException($"The sequence file is cut short (an id at 0x{o:X} of 0x{_d.Length:X}).");
        return new Guid(_d.AsSpan((int)o, 16));
    }

    /// A table of <paramref name="count"/> entries of <paramref name="size"/> bytes must lie inside the file.
    void Inside(string what, long offset, long count, int size)
    {
        if (offset < 0 || count < 0 || offset + count * size > _d.Length)
            throw new InvalidDataException($"The {what} ({count} of {size} bytes at 0x{offset:X}) lie outside the file (0x{_d.Length:X} bytes).");
    }

    uint U32(long o)
    {
        if (o < 0 || o + 4 > _d.Length) throw new InvalidDataException($"The sequence file is cut short (reading at 0x{o:X} of 0x{_d.Length:X}).");
        return BinaryPrimitives.ReadUInt32LittleEndian(_d.AsSpan((int)o));
    }
    ushort U16(long o)
    {
        if (o < 0 || o + 2 > _d.Length) throw new InvalidDataException($"The sequence file is cut short (reading at 0x{o:X} of 0x{_d.Length:X}).");
        return BinaryPrimitives.ReadUInt16LittleEndian(_d.AsSpan((int)o));
    }
    byte U8(long o) => o >= 0 && o < _d.Length ? _d[o] : throw new InvalidDataException($"The sequence file is cut short (reading at 0x{o:X}).");

    /// A string of the pool; null when the offset isn't inside it.
    public string? String(uint offset)
    {
        if (offset >= (uint)_poolSize) return null;
        if (_strings.TryGetValue(offset, out var known)) return known;
        int p = _pool + (int)offset, end = _pool + _poolSize, e = p;
        while (e < end && _d[e] != 0) e++;
        if (e - p > MaxString) throw new InvalidDataException($"A name at 0x{p:X} runs {e - p} bytes without an end.");
        return _strings[offset] = Encoding.UTF8.GetString(_d, p, e - p);
    }

    IReadOnlyList<string> TagGroup(uint offset)
    {
        if (offset == 0 || offset == 0xFFFFFFFF) return [];
        if (_tagGroups.TryGetValue(offset, out var known)) return known;
        uint n = U32(offset);
        if (n > 4096) throw new InvalidDataException($"A tag group at 0x{offset:X} claims {n} tags.");
        Inside("tags of a group", offset + 4L, n, 4);
        var res = new string[n];
        for (int i = 0; i < n; i++) res[i] = String(U32(offset + 4L + 4L * i)) ?? "?";
        return _tagGroups[offset] = res;
    }

    void Read()
    {
        var h = new uint[32];
        for (int i = 0; i < 32; i++) h[i] = U32(i * 4);
        Header = h;
        Version = h[1];
        // compared as the unsigned numbers they are: a size above int.MaxValue must not turn negative and pass
        if (h[15] < 0x80 || (long)h[15] + h[24] > _d.Length) throw new InvalidDataException($"The string pool (0x{h[24]:X} bytes at 0x{h[15]:X}) lies outside the file (0x{_d.Length:X} bytes).");
        _pool = (int)h[15]; _poolSize = (int)h[24];
        Name = String(h[2]) ?? "";
        if (h[3] > 0x10000 || h[5] > 0x100000) throw new InvalidDataException($"The command or node count is not believable ({h[3]} sequences, {h[5]} nodes).");
        int cmdCount = (int)h[3], nodeCount = (int)h[5];
        long cmdOff = h[4], nodeOff = h[6];
        Inside("sequence entries", cmdOff, cmdCount, 0x30);
        Inside("node entries", nodeOff, nodeCount, 0x24);

        // tags
        if (h[27] != 0)
        {
            uint n = U32(h[27]);
            if (n > 0x10000) throw new InvalidDataException($"The tag count is not believable ({n}).");
            Inside("tag names", h[27] + 4L, n, 4);
            var tags = new string[n];
            for (int i = 0; i < n; i++) tags[i] = String(U32(h[27] + 4L + 4L * i)) ?? "?";
            Tags = tags;
        }

        // blackboard
        var bb = new List<IReadOnlyList<string>>();
        if (h[14] != 0)
        {
            long names = h[14] + 56L;
            for (int t = 0; t < 7; t++)
            {
                int count = U16(h[14] + 8L * t), first = U16(h[14] + 8L * t + 2);
                Inside("blackboard names", names + 4L * first, count, 4);
                var list = new string[count];
                for (int i = 0; i < count; i++) list[i] = String(U32(names + 4 * (first + i)) & 0x7FFFFFFF) ?? "?";
                bb.Add(list);
            }
        }
        else for (int t = 0; t < 7; t++) bb.Add([]);
        Blackboard = bb;

        // nodes: headers first (bodies need the node count and each other's offsets)
        var nodes = new AsbNode[nodeCount];
        var bodies = new SortedSet<uint>();
        for (int i = 0; i < nodeCount; i++)
        {
            long o = nodeOff + i * 0x24L;
            var n = new AsbNode
            {
                Index = i, TypeId = U16(o), AttachCount = U8(o + 2), Flags = U8(o + 3), Tags = TagGroup(U32(o + 4)), BodyOffset = U32(o + 8),
                U0C = U16(o + 0xC), U0E = U16(o + 0xE), AttachBase = U16(o + 0x10), U12 = U16(o + 0x12), Id = GuidAt(o + 0x14),
            };
            nodes[i] = n;
            bodies.Add(n.BodyOffset);
        }
        // where the bodies end: the first table after them
        uint lastBody = bodies.Count > 0 ? bodies.Max : 0, end = (uint)_d.Length;
        for (int k = 9; k < 32; k++) if (h[k] > lastBody && h[k] < end && k is not (9 or 11 or 19 or 20 or 22 or 24)) end = h[k];
        var order = bodies.ToList();
        for (int i = 0; i < nodeCount; i++)
        {
            int at = order.BinarySearch(nodes[i].BodyOffset);
            ReadBody(nodes[i], at + 1 < order.Count ? order[at + 1] : end, nodeCount);
        }
        Nodes = nodes;

        var cmds = new AsbCommand[cmdCount];
        for (int i = 0; i < cmdCount; i++)
        {
            long o = cmdOff + i * 0x30L;
            var c = new AsbCommand(String(U32(o)) ?? "?", U16(o + 0x2C), TagGroup(U32(o + 4)), BitConverter.UInt32BitsToSingle(U32(o + 8)), BitConverter.UInt32BitsToSingle(U32(o + 0xC)),
                U32(o + 0x10), U32(o + 0x14), U32(o + 0x18), GuidAt(o + 0x1C), U16(o + 0x2E));
            cmds[i] = c;
            if (c.Root >= nodeCount && nodeCount > 0) _anomalies.Add($"command {c.Name}: root node {c.Root} doesn't exist");
            _byName.TryAdd(c.Name, c);
        }
        Commands = cmds;
    }

    void ReadBody(AsbNode n, uint bodyEnd, int nodeCount)
    {
        long b = n.BodyOffset;
        if (b < 0x80 || b + 8 > _d.Length || bodyEnd > _d.Length || bodyEnd < b) throw new InvalidDataException($"Node {n.Index}: its body lies outside the file.");
        long hdr;
        if (ParamBytes.TryGetValue(n.TypeId, out int pb)) hdr = b + pb;
        else
        {
            hdr = FindLinkHeader(b, bodyEnd);
            _anomalies.Add($"node {n.Index}: type {n.TypeId} isn't one this reader knows" + (hdr < 0 ? "; its links weren't found" : ""));
            if (hdr < 0) { n.Params = Words(b, (int)(bodyEnd - b) / 4); return; }
        }
        n.Params = Words(b, (int)(hdr - b) / 4);
        Span<int> count = stackalloc int[4], first = stackalloc int[4];
        int total = 0;
        for (int g = 0; g < 4; g++) { count[g] = U8(hdr + 2 * g); first[g] = U8(hdr + 2 * g + 1); total = Math.Max(total, first[g] + count[g]); }
        long list = hdr + 8 + (n.TypeId == 4 ? 4 : 0);
        var offsets = new uint[total];
        for (int i = 0; i < total; i++) offsets[i] = U32(list + 4 * i);
        for (int g = 0; g < 4; g++)
            for (int k = first[g]; k < first[g] + count[g]; k++)
            {
                uint at = offsets[k];
                long size = g == 1 ? 8 : 4;
                if (g == 0)
                {
                    if (ParamBytes.ContainsKey(n.TypeId)) size = ChildEntrySize(n.TypeId);
                    else
                    {
                        // a type this reader doesn't know: the entry runs to the next one, or to the end of the body.
                        // Worked out in 64 bits: an offset behind the next one must not wrap round to a huge size.
                        long next = k + 1 < total ? offsets[k + 1] : bodyEnd;
                        size = next - at;
                        if (size < 4 || size > 64) throw new InvalidDataException($"Node {n.Index} (type {n.TypeId}): a link entry at 0x{at:X} would be {size} bytes.");
                    }
                }
                var words = Words(at, (int)(size / 4));
                int target = (int)words[^1];
                if (target < 0 || target >= nodeCount) { _anomalies.Add($"node {n.Index}: a link points at node {words[^1]}, which doesn't exist"); continue; }
                var link = new AsbLink(target, words[..^1]);
                (g switch { 0 => n.ChildLinks, 1 => n.NextLinks, 2 => n.EventLinks, _ => n.FrameLinks }).Add(link);
            }

        if (n.TypeId == 3 && n.Params.Length >= 2)
        {
            if ((n.Params[0] & 0x80000000) == 0) n.Animation = String(n.Params[1]);
            else n.AnimationParameter = ParameterName(n.Params[0], 0) ?? $"parameter 0x{n.Params[0]:X8}";
        }
    }

    uint[] Words(long at, int n)
    {
        if (n <= 0) return [];
        Inside("words read", at, n, 4);   // checked before anything is allocated
        var w = new uint[n];
        for (int i = 0; i < w.Length; i++) w[i] = U32(at + 4L * i);
        return w;
    }

    /// For a node type without a known layout: the one place in the body that reads as a link header followed by
    /// offsets into the same body.
    long FindLinkHeader(long b, long e)
    {
        long found = -1;
        for (long p = b; p + 8 <= e; p += 4)
        {
            int c0 = _d[p], c1 = _d[p + 2], c2 = _d[p + 4], c3 = _d[p + 6], n = c0 + c1 + c2 + c3;
            if (_d[p + 1] != 0 || _d[p + 3] != c0 || _d[p + 5] != c0 + c1 || _d[p + 7] != c0 + c1 + c2) continue;
            if (n == 0) { if (p == e - 8 && found < 0) found = p; continue; }
            if (p + 8 + 4L * n > e) continue;
            bool ok = true; uint prev = (uint)(p + 8 + 4 * n - 1);
            for (int i = 0; i < n && ok; i++) { uint o = U32(p + 8 + 4 * i); ok = o > prev && o < e; prev = o; }
            if (ok) return p;
        }
        return found;
    }

    /// The blackboard parameter a flags word refers to (slot: 0 string, 1 int, 3 float, 4 bool); null when the word
    /// is an immediate or refers past this file's blackboard.
    public string? ParameterName(uint flags, int slot)
    {
        if ((flags & 0x80000000) == 0 || (flags & 0x4F000000) != 0) return null;
        int i = (int)(flags & 0xFFFF);
        return slot < Blackboard.Count && i < Blackboard[slot].Count ? Blackboard[slot][i] : null;
    }

    public AsbCommand? Command(string name) => _byName.GetValueOrDefault(name);

    /// The text of a child link's condition ("Emotion = 2", "after cmd_Rest", "random"), null when it has none.
    /// Worked out when the file was read.
    public string? Condition(AsbNode parent, AsbLink link) => link.When;

    string? ReadCondition(AsbNode parent, AsbLink link)
    {
        var c = link.Condition;
        string Param(int slot) => parent.Params.Length > 0 ? ParameterName(parent.Params[0], slot) ?? ((parent.Params[0] & 0x80000000) != 0 ? $"parameter 0x{parent.Params[0]:X8}" : "value") : "value";
        static string F(uint w) => BitConverter.UInt32BitsToSingle(w).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        switch (parent.Type)
        {
            case AsbNodeType.PreviousTagSelector when c.Length >= 1:
                if (c[0] == 0xFFFFFFFF) return null;
                return "after " + string.Join("/", TagGroup(c[0]));
            case AsbNodeType.IntSelector when c.Length >= 2: return $"{Param(1)} = {(int)c[1]}";
            case AsbNodeType.StringSelector when c.Length >= 2: return $"{Param(0)} = \"{String(c[1])}\"";
            case AsbNodeType.RandomSelector when c.Length >= 2: return "random";
            case AsbNodeType.FloatSelector or AsbNodeType.Blender1D or AsbNodeType.BonePositionSelector when c.Length >= 4:
                if (parent.Type == AsbNodeType.FloatSelector && c[3] == 0 && String(c[1]) == "その他") return null;   // the "other" entry
                return $"{(parent.Type == AsbNodeType.BonePositionSelector ? "bone position" : Param(3))} {F(c[1])}..{F(c[3])}";
            case AsbNodeType.BoolSelector: return $"{Param(4)} (branch {parent.ChildLinks.IndexOf(link) + 1})";
            default: return null;
        }
    }

    /// True for the "anything else" child of a previous-tag selector.
    public static bool IsDefaultBranch(AsbNode parent, AsbLink link) => parent.Type == AsbNodeType.PreviousTagSelector && link.Condition.Length >= 1 && link.Condition[0] == 0xFFFFFFFF;
}

public enum AsbNodeType
{
    Unknown = 0, FloatSelector = 1, StringSelector = 2, SkeletalAnimation = 3, Type4 = 4, Blender1D = 6, Sequential = 7, IntSelector = 8, Simultaneous = 9,
    Event = 10, MaterialAnimation = 11, FrameController = 12, DummyAnimation = 13, RandomSelector = 14, PreviousTagSelector = 16, BonePositionSelector = 17,
    BoneVisibilityAnimation = 18, InitialFrame = 19, BoneBlender = 20, BoolSelector = 21, Alert = 22, SubtractAnimation = 23, Type26 = 26, Type27 = 27,
}

/// A named entry point: the animation sequence a schedule step asks for. The unnamed fields are kept as stored.
public sealed record AsbCommand(string Name, int Root, IReadOnlyList<string> Tags, float F08, float F0C, uint U10, uint U14, uint U18, Guid Id, ushort U2E);

/// A link to another node. <paramref name="Condition"/> holds the words before the node index: a child's
/// selection condition, or a "next" link's key (meaning unknown).
public sealed record AsbLink(int Node, uint[] Condition)
{
    /// The condition in words (see <see cref="AsbFile.Condition"/>), set when the file is read.
    internal string? When { get; set; }
}

public sealed class AsbNode
{
    public int Index { get; init; }
    public ushort TypeId { get; init; }
    public AsbNodeType Type => Enum.IsDefined(typeof(AsbNodeType), (int)TypeId) ? (AsbNodeType)TypeId : AsbNodeType.Unknown;
    /// How many entries of the header's index array (0x34) the node owns, from <see cref="AttachBase"/>.
    public byte AttachCount { get; init; }
    public ushort AttachBase { get; init; }
    /// Unknown (0..3).
    public byte Flags { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public uint BodyOffset { get; init; }
    public ushort U0C { get; init; }
    public ushort U0E { get; init; }
    public ushort U12 { get; init; }
    public Guid Id { get; init; }
    /// The parameter words before the links, as stored (pairs of flags, value for most types).
    public uint[] Params { get; internal set; } = [];
    /// Skeletal animation: the clip it plays, when the name is written in the file.
    public string? Animation { get; internal set; }
    /// Skeletal animation: the blackboard parameter the clip name comes from, when it isn't written in the file.
    public string? AnimationParameter { get; internal set; }
    public List<AsbLink> ChildLinks { get; } = [];
    /// "Next" links: (key, node). When they fire is not known.
    public List<AsbLink> NextLinks { get; } = [];
    public List<AsbLink> EventLinks { get; } = [];
    public List<AsbLink> FrameLinks { get; } = [];
}
