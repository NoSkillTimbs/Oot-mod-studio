using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Dialogue;

/// A whole event flow file (Event/EventFlow/&lt;Name&gt;.bfevfl, decompressed) as <see cref="EventFlowWriter"/> writes
/// it: every field the file carries, so that <c>Write(Read(file))</c> gives the file back byte for byte.
/// <see cref="EventFlowFile"/> is the reader the rest of Studio walks; this model is the writable twin.
///
/// Values of parameter containers (<see cref="FlowActorData.Params"/>, <see cref="FlowEventData.Params"/>, …) use
/// the same types <see cref="EventFlowFile"/> gives: int, bool, float, string, int[], bool[], float[], string[],
/// <see cref="FlowArgument"/>, <see cref="FlowActorRef"/>, or a dictionary (kept in file order) of those.
public sealed class FlowDocument
{
    /// The name in the file's header (in all the game's files: the file name without extensions).
    public string Name { get; set; } = "";
    /// The flowchart (a file has one or none).
    public FlowChartData? Flowchart { get; set; }
    /// The timelines (cutscene files; a file with a timeline has no flowchart).
    public List<FlowTimelineData> Timelines { get; set; } = [];
    /// The order of the file's string pool, as read. The game does not care about it; the writer follows it so a
    /// file it read comes back unchanged. Null (a new file): the strings in the order the writer first uses them.
    public List<string>? StringOrder { get; set; }
}

/// A bool parameter as its 32 bits. The game's files write false as 0 and true as 0x80000001 (every one of the
/// ~200,000 bools in the 914 files), which <see cref="bool"/> values stand for; this keeps any other value as it is.
/// <see cref="EventFlowFile"/> reads any non-zero value as true.
public readonly record struct FlowBoolBits(uint Bits)
{
    public const uint True = 0x80000001;
    public bool Value => Bits != 0;
}

public sealed class FlowChartData
{
    public string Name { get; set; } = "";
    public List<FlowActorData> Actors { get; set; } = [];
    public List<FlowEventData> Events { get; set; } = [];
    public List<FlowEntryData> EntryPoints { get; set; } = [];
}

public sealed class FlowActorData
{
    public string Name { get; set; } = "";
    public string SubName { get; set; } = "";
    /// The entry point argument that names this actor ("" = none).
    public string ArgumentName { get; set; } = "";
    public List<string> Actions { get; set; } = [];
    public List<string> Queries { get; set; } = [];
    /// The actor's own parameters (how it joins the event); a dictionary, or null.
    public object? Params { get; set; }
    /// Index of an entry point (0xFFFF: none).
    public ushort EntryPoint { get; set; } = 0xFFFF;
    public byte Cut { get; set; } = 1;
}

/// An event in file form: actors and verbs by index, links by event index (0xFFFF: none).
public sealed class FlowEventData
{
    public const ushort None = 0xFFFF;

    public string Name { get; set; } = "";
    /// 0 action, 1 switch, 2 fork, 3 join, 4 subflow, 5 subflow switch, 6 return.
    public byte Kind { get; set; }
    /// Action, join, subflow: the next event.
    public ushort Next { get; set; } = None;
    /// Action / switch: index of the actor, and of its action (action) or query (switch).
    public ushort Actor { get; set; }
    public ushort Verb { get; set; }
    /// Action, switch, subflow, subflow switch: the parameters (a dictionary, or null).
    public object? Params { get; set; }
    /// Switch, subflow switch.
    public List<(uint Value, ushort Event)> Cases { get; set; } = [];
    /// Fork: the branches, and where they meet.
    public List<ushort> Forks { get; set; } = [];
    public ushort Join { get; set; } = None;
    /// Subflow, subflow switch: the flowchart ("" = this file) and its entry point.
    public string Flow { get; set; } = "";
    public string Entry { get; set; } = "";
    /// Return: the value handed back.
    public uint ReturnValue { get; set; }
}

public sealed class FlowEntryData
{
    public string Name { get; set; } = "";
    public ushort Main { get; set; }
    public List<ushort> SubflowEvents { get; set; } = [];
    /// Variable definitions (a handful of the game's entry points have them), by name, in file order.
    public List<FlowVariableData> Variables { get; set; } = [];
}

/// An entry point's variable: a 16-byte record — a value (or a pointer to an array of <see cref="Count"/> values),
/// the count, and the type (the container type numbers).
public sealed class FlowVariableData
{
    public string Name { get; set; } = "";
    public byte Type { get; set; }
    public ushort Count { get; set; }
    /// The 8 value bytes of a single value; for an array type the values (int / float as 4 bytes each, …).
    public byte[] Value { get; set; } = new byte[8];
    public byte[]? Array { get; set; }
}

public sealed class FlowTimelineData
{
    public string Name { get; set; } = "";
    public float Duration { get; set; }
    public List<FlowActorData> Actors { get; set; } = [];
    public List<FlowClipData> Clips { get; set; } = [];
    public List<FlowOneshotData> Oneshots { get; set; } = [];
    public List<(ushort Clip, byte Type)> Triggers { get; set; } = [];
    public List<string> Subtimelines { get; set; } = [];
    public List<FlowCutData> Cuts { get; set; } = [];
    public object? Params { get; set; }
}

public sealed class FlowClipData
{
    public float Start { get; set; }
    public float Duration { get; set; }
    public ushort Actor { get; set; }
    public ushort Action { get; set; }
    public byte Unknown { get; set; }
    public object? Params { get; set; }
}

/// A timeline's one-shot action. None of the game's files has one: the layout (f32 time, u16 actor, u16 action,
/// u32, u64 parameters; 0x18 bytes) is the earlier games', unconfirmed for this one.
public sealed class FlowOneshotData
{
    public float Time { get; set; }
    public ushort Actor { get; set; }
    public ushort Action { get; set; }
    public uint Unknown { get; set; }
    public object? Params { get; set; }
}

public sealed class FlowCutData
{
    public float Start { get; set; }
    public uint Unknown { get; set; }
    public string Name { get; set; } = "";
    public object? Params { get; set; }
}

/// Reads a decompressed BFEVFL into a <see cref="FlowDocument"/> (every field; see <see cref="EventFlowFile"/> for the
/// layout). A file it cannot make sense of is an <see cref="InvalidDataException"/>.
public static class FlowDocumentReader
{
    public static FlowDocument Read(byte[] data)
    {
        if (!EventFlowFile.IsFlow(data)) throw new InvalidDataException("Event flow: not a BFEVFL file");
        try { return new R(data).Doc(); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException or InvalidCastException)
        {
            throw new InvalidDataException("Event flow: the file is damaged (" + e.Message + ")", e);
        }
    }

    sealed class R(byte[] d)
    {
        int _depth;
        Exception Bad(string what) => new InvalidDataException("Event flow: " + what);
        void Need(long o, int n) { if (o < 0 || o + n > d.Length) throw Bad($"0x{o:X} is outside the file"); }
        byte U8(long o) { Need(o, 1); return d[o]; }
        ushort U16(long o) { Need(o, 2); return BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan((int)o)); }
        uint U32(long o) { Need(o, 4); return BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan((int)o)); }
        ulong U64(long o) { Need(o, 8); return BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan((int)o)); }
        long Ptr(long o) { ulong v = U64(o); if (v > (ulong)d.Length) throw Bad($"pointer 0x{v:X} at 0x{o:X} is outside the file"); return (long)v; }
        string Str(long o)
        {
            if (o == 0) return "";
            int n = U16(o); Need(o + 2, n);
            return Encoding.UTF8.GetString(d, (int)o + 2, n);
        }
        string StrAt(long at) => Str(Ptr(at));

        List<string> Dic(long o)
        {
            if (o == 0) return [];
            Need(o, 24);
            if (!d.AsSpan((int)o, 4).SequenceEqual("DIC "u8)) throw Bad($"no dictionary at 0x{o:X}");
            int n = (int)U32(o + 4);
            if (n is < 0 or > 0xFFFF) throw Bad("dictionary size");
            var res = new List<string>(n);
            for (int i = 0; i < n; i++) res.Add(StrAt(o + 24 + 16L * i + 8));
            return res;
        }

        object? Container(long o)
        {
            if (o == 0) return null;
            if (++_depth > 16) throw Bad("parameters nested too deep");
            try
            {
                int type = U8(o), n = U16(o + 2);
                long at = o + 16;
                switch (type)
                {
                    case 0: return new FlowArgument(StrAt(at));
                    case 1:
                    {
                        var names = Dic(Ptr(o + 8));
                        if (names.Count != n) throw Bad($"container at 0x{o:X}: {n} values, {names.Count} names");
                        var res = new Dictionary<string, object?>(n, StringComparer.Ordinal);
                        for (int i = 0; i < n; i++) res[names[i]] = Container(Ptr(at + 8L * i));
                        return res;
                    }
                    case 2: return (int)U32(at);
                    case 3: return Bool(U32(at));
                    case 4: return BitConverter.UInt32BitsToSingle(U32(at));
                    case 5: return StrAt(at);
                    case 7: { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = (int)U32(at + 4L * i); return a; }
                    case 8:
                    {
                        var raw = new uint[n]; for (int i = 0; i < n; i++) raw[i] = U32(at + 4L * i);
                        if (raw.Any(v => v is not (0 or FlowBoolBits.True))) return raw.Select(v => new FlowBoolBits(v)).ToArray();
                        return raw.Select(v => v != 0).ToArray();
                    }
                    case 9: { var a = new float[n]; for (int i = 0; i < n; i++) a[i] = BitConverter.UInt32BitsToSingle(U32(at + 4L * i)); return a; }
                    case 10: { var a = new string[n]; for (int i = 0; i < n; i++) a[i] = StrAt(at + 8L * i); return a; }
                    case 12: return new FlowActorRef(StrAt(at), StrAt(at + 8));
                    default: throw Bad($"parameter type {type} at 0x{o:X}");
                }
            }
            finally { _depth--; }
        }

        static object Bool(uint v) => v switch { 0 => false, FlowBoolBits.True => true, _ => new FlowBoolBits(v) };

        List<string> Names(long at, int n) { var r = new List<string>(n); for (int j = 0; j < n; j++) r.Add(StrAt(at + 8L * j)); return r; }

        FlowActorData Actor(long a) => new()
        {
            Name = StrAt(a), SubName = StrAt(a + 8), ArgumentName = StrAt(a + 0x10),
            Actions = Names(Ptr(a + 0x18), U16(a + 0x30)), Queries = Names(Ptr(a + 0x20), U16(a + 0x32)),
            Params = Container(Ptr(a + 0x28)), EntryPoint = U16(a + 0x34), Cut = U8(a + 0x36),
        };

        List<(uint, ushort)> Cases(long at, int n)
        {
            var res = new List<(uint, ushort)>(n);
            for (int i = 0; i < n; i++) res.Add((U32(at + 8L * i), U16(at + 8L * i + 4)));
            return res;
        }

        public FlowDocument Doc()
        {
            uint nameAt = U32(0x10);
            var doc = new FlowDocument { Name = nameAt >= 2 ? Str(nameAt - 2) : "" };
            int nfc = U16(0x20), ntl = U16(0x22);
            if (nfc > 1) throw Bad($"{nfc} flowcharts in one file");
            if (nfc == 1) doc.Flowchart = Chart(Ptr(Ptr(0x28)));
            for (int i = 0; i < ntl; i++) doc.Timelines.Add(Timeline(Ptr(Ptr(0x38) + 8L * i)));
            if (nfc + ntl == 0) throw Bad("neither a flowchart nor a timeline");
            doc.StringOrder = Pool(nfc == 1 ? Ptr(Ptr(0x28)) : Ptr(Ptr(0x38)));
            return doc;
        }

        List<string> Pool(long block)
        {
            long s = block + U32(block + 4);
            Need(s, 0x18);
            if (!d.AsSpan((int)s, 4).SequenceEqual("STR "u8)) throw Bad("no string pool");
            int n = (int)U32(s + 0x10);
            long p = s + 0x14;
            p += 2 + U16(p) + 1; p += p & 1;                   // the empty string
            var res = new List<string>(n);
            for (int i = 0; i < n; i++)
            {
                int len = U16(p); Need(p + 2, len);
                res.Add(Encoding.UTF8.GetString(d, (int)p + 2, len));
                p += 2 + len + 1; p += p & 1;
            }
            return res;
        }

        FlowChartData Chart(long f)
        {
            Need(f, 0x48);
            if (!d.AsSpan((int)f, 4).SequenceEqual("EVFL"u8)) throw Bad("no EVFL block");
            int nActors = U16(f + 0x10), nEvents = U16(f + 0x16), nEntries = U16(f + 0x18);
            var c = new FlowChartData { Name = StrAt(f + 0x20) };
            long actorsAt = Ptr(f + 0x28), eventsAt = Ptr(f + 0x30), entriesAt = Ptr(f + 0x40);
            for (int i = 0; i < nActors; i++) c.Actors.Add(Actor(actorsAt + 0x38L * i));
            for (int i = 0; i < nEvents; i++)
            {
                long e = eventsAt + 0x30L * i;
                var ev = new FlowEventData { Name = StrAt(e), Kind = U8(e + 8) };
                switch (ev.Kind)
                {
                    case 0: ev.Next = U16(e + 0xA); ev.Actor = U16(e + 0xC); ev.Verb = U16(e + 0xE); ev.Params = Container(Ptr(e + 0x10)); break;
                    case 1: ev.Actor = U16(e + 0xC); ev.Verb = U16(e + 0xE); ev.Params = Container(Ptr(e + 0x10)); ev.Cases = Cases(Ptr(e + 0x18), U16(e + 0xA)); break;
                    case 2:
                    {
                        int n = U16(e + 0xA); long at = Ptr(e + 0x10);
                        for (int j = 0; j < n; j++) ev.Forks.Add(U16(at + 2L * j));
                        ev.Join = U16(e + 0xC);
                        break;
                    }
                    case 3: ev.Next = U16(e + 0xA); break;
                    case 4: ev.Next = U16(e + 0xA); ev.Params = Container(Ptr(e + 0x10)); ev.Flow = StrAt(e + 0x18); ev.Entry = StrAt(e + 0x20); break;
                    case 5: ev.Params = Container(Ptr(e + 0x10)); ev.Cases = Cases(Ptr(e + 0x18), U16(e + 0xA)); ev.Flow = StrAt(e + 0x20); ev.Entry = StrAt(e + 0x28); break;
                    case 6: ev.Next = U16(e + 0xA); ev.ReturnValue = U32(e + 0xC); break;
                    default: throw Bad($"event {i} has unknown kind {ev.Kind}");
                }
                c.Events.Add(ev);
            }
            var names = Dic(Ptr(f + 0x38));
            if (names.Count != nEntries) throw Bad($"{nEntries} entry points, {names.Count} names");
            for (int i = 0; i < nEntries; i++)
            {
                long x = entriesAt + 0x20L * i;
                var ep = new FlowEntryData { Name = names[i], Main = U16(x + 0x1C) };
                int ns = U16(x + 0x18), nv = U16(x + 0x1A);
                long sa = Ptr(x);
                for (int j = 0; j < ns; j++) ep.SubflowEvents.Add(U16(sa + 2L * j));
                if (nv > 0)
                {
                    var vn = Dic(Ptr(x + 8));
                    long va = Ptr(x + 0x10);
                    if (vn.Count != nv) throw Bad("variable names");
                    for (int j = 0; j < nv; j++)
                    {
                        long v = va + 0x10L * j;
                        var vd = new FlowVariableData { Name = vn[j], Value = d.AsSpan((int)v, 8).ToArray(), Count = U16(v + 8), Type = U8(v + 0xA) };
                        if (vd.Type is 7 or 8 or 9) { long a = Ptr(v); vd.Array = d.AsSpan((int)a, 4 * vd.Count).ToArray(); vd.Value = new byte[8]; }
                        ep.Variables.Add(vd);
                    }
                }
                c.EntryPoints.Add(ep);
            }
            return c;
        }

        FlowTimelineData Timeline(long t)
        {
            Need(t, 0x60);
            if (!d.AsSpan((int)t, 4).SequenceEqual("TLIN"u8)) throw Bad("no TLIN block");
            var tl = new FlowTimelineData { Name = StrAt(t + 0x20), Duration = BitConverter.UInt32BitsToSingle(U32(t + 0x10)) };
            int na = U16(t + 0x14), ncl = U16(t + 0x18), nos = U16(t + 0x1A), nst = U16(t + 0x1C), ncut = U16(t + 0x1E);
            long aa = Ptr(t + 0x28), ca = Ptr(t + 0x30), oa = Ptr(t + 0x38), ta = Ptr(t + 0x40), sa = Ptr(t + 0x48), cu = Ptr(t + 0x50);
            for (int i = 0; i < na; i++) tl.Actors.Add(Actor(aa + 0x38L * i));
            for (int i = 0; i < ncl; i++)
            {
                long c = ca + 0x18L * i;
                tl.Clips.Add(new FlowClipData
                {
                    Start = BitConverter.UInt32BitsToSingle(U32(c)), Duration = BitConverter.UInt32BitsToSingle(U32(c + 4)),
                    Actor = U16(c + 8), Action = U16(c + 0xA), Unknown = U8(c + 0xC), Params = Container(Ptr(c + 0x10)),
                });
            }
            for (int i = 0; i < nos; i++)
            {
                long o = oa + 0x18L * i;
                tl.Oneshots.Add(new FlowOneshotData
                {
                    Time = BitConverter.UInt32BitsToSingle(U32(o)), Actor = U16(o + 4), Action = U16(o + 6), Unknown = U32(o + 4 + 4),
                    Params = Container(Ptr(o + 0x10)),
                });
            }
            for (int i = 0; i < 2 * ncl && ta != 0; i++) tl.Triggers.Add((U16(ta + 4L * i), U8(ta + 4L * i + 2)));
            for (int i = 0; i < nst; i++) tl.Subtimelines.Add(StrAt(sa + 8L * i));
            for (int i = 0; i < ncut; i++)
            {
                long c = cu + 0x18L * i;
                tl.Cuts.Add(new FlowCutData { Start = BitConverter.UInt32BitsToSingle(U32(c)), Unknown = U32(c + 4), Name = StrAt(c + 8), Params = Container(Ptr(c + 0x10)) });
            }
            tl.Params = Container(Ptr(t + 0x58));
            return tl;
        }
    }
}
