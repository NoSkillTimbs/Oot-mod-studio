using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Dialogue;

/// What an event of a flowchart does.
public enum FlowEventKind
{
    /// An actor does something (talks, waits, sets a flag); then the flow goes on at <see cref="FlowEvent.Next"/>.
    Action,
    /// An actor is asked something; the answer (a number) picks one of <see cref="FlowEvent.Cases"/>. An answer
    /// without a case ends the flow (returns to the caller).
    Switch,
    /// Several branches (<see cref="FlowEvent.Forks"/>) run side by side until each reaches the <see cref="FlowEvent.Join"/> event.
    Fork,
    /// Where the branches of a fork meet; goes on at <see cref="FlowEvent.Next"/>.
    Join,
    /// Runs another entry point (<see cref="FlowEvent.Flow"/>, empty = this file; <see cref="FlowEvent.Entry"/>) with
    /// <see cref="FlowEvent.Params"/> as its arguments, then goes on at <see cref="FlowEvent.Next"/>.
    Subflow,
    /// Runs another entry point like <see cref="Subflow"/>, then picks one of <see cref="FlowEvent.Cases"/> by the
    /// value that entry point returned (see <see cref="Return"/>). It has no "next" of its own.
    SubflowSwitch,
    /// Ends the entry point and hands <see cref="FlowEvent.ReturnValue"/> (a 32-bit hash of a name the files do not
    /// carry) back to the <see cref="SubflowSwitch"/> that called it.
    Return,
}

/// A parameter whose value is "whatever the caller passed as argument <see cref="Name"/>".
public sealed record FlowArgument(string Name);

/// A parameter that names an actor of the flow.
public sealed record FlowActorRef(string Name, string SubName);

public sealed class FlowEvent
{
    static readonly IReadOnlyDictionary<string, object?> NoParams = new Dictionary<string, object?>();

    public required string Name { get; init; }
    public required FlowEventKind Kind { get; init; }
    /// Index of the event that follows; -1: none (the entry point ends here).
    public int Next { get; init; } = -1;
    /// Action / Switch: the actor asked ("Npc_EventStarter", "GameDataActor", …).
    public string? Actor { get; init; }
    /// Action: the action's name ("EventTalk"); Switch: the query's name ("EventQueryIsGameDataBool").
    public string? Verb { get; init; }
    /// Values: int, bool, float, string, int[], bool[], float[], string[], <see cref="FlowArgument"/>,
    /// <see cref="FlowActorRef"/>, or a nested dictionary.
    public IReadOnlyDictionary<string, object?> Params { get; init; } = NoParams;
    public IReadOnlyList<(uint Value, int Event)> Cases { get; init; } = [];
    public IReadOnlyList<int> Forks { get; init; } = [];
    public int Join { get; init; } = -1;
    public string? Flow { get; init; }
    public string? Entry { get; init; }
    public uint ReturnValue { get; init; }
}

public sealed record FlowEntryPoint(string Name, int Main, IReadOnlyList<int> SubflowEvents);

/// A reader for this game's event flows (Event/EventFlow/&lt;Name&gt;.bfevfl.zs, decompressed), far enough to walk
/// them. The files are never written.
///
/// The layout, as established from the game's 914 files (little-endian, offsets absolute from the start of the
/// file, strings are a u16 length + bytes + NUL):
/// <code>
/// header   00 "BFEVFL\0\0"   08 version bytes 00 04 00 00   0C BOM FF FE   0E alignment, pad
///          10 u32 file name (its characters)   14 u16 relocated?, u16 first block   18 u32 RELT offset   1C u32 file size
///          20 u16 flowcharts (0 or 1)   22 u16 timelines   28 u64 flowchart pointer array   30 u64 flowchart DIC
///          38 u64 timeline pointer array   40 u64 timeline DIC
/// EVFL     00 "EVFL"   04 u32 string pool (relative)   10 u16 actors, actions, queries, events, entry points
///          20 u64 name   28 u64 actors   30 u64 events   38 u64 entry point DIC   40 u64 entry points
/// actor    38 bytes: u64 name, u64 sub name, u64 argument name, u64 actions (u64 names), u64 queries (u64 names),
///          u64 parameters (container), u16 actions, u16 queries, u16 entry point (FFFF), u8 cut, pad
/// event    30 bytes (older games: 28): u64 name, u8 kind, pad, then by kind
///            0 action          0A u16 next   0C u16 actor   0E u16 action   10 u64 parameters
///            1 switch          0A u16 cases  0C u16 actor   0E u16 query    10 u64 parameters   18 u64 cases
///            2 fork            0A u16 forks  0C u16 join                    10 u64 fork event indices (u16)
///            3 join            0A u16 next
///            4 subflow         0A u16 next                  10 u64 parameters   18 u64 flowchart name   20 u64 entry point name
///            5 subflow switch  0A u16 cases                 10 u64 parameters   18 u64 cases   20 u64 flowchart name   28 u64 entry point name
///            6 return          0C u32 value
///          a case is 8 bytes (older games: 16): u32 value, u16 event, pad
/// entry    20 bytes: u64 subflow event indices (u16), u64, u64 (variable definitions, unused here),
///          18 u16 subflow events   1A u16 variables   1C u16 main event
/// container  u8 type, pad, u16 count, pad, u64 DIC, then the data:
///          0 argument (u64 name of the caller's parameter)   1 container (count × u64 child, names in the DIC)
///          2 int   3 bool (u32)   4 float   5 string (u64)   7 int[]   8 bool[] (u32)   9 float[]   10 string[]
///          12 actor (u64 name, u64 sub name)
/// DIC      "DIC ", u32 entries, a 16-byte root, then 16 bytes per entry whose last u64 points at the name
///          (entries are in index order; the radix-tree fields are not needed to read)
/// </code>
/// Kinds 5 and 6 and the two sizes are this game's; the rest is the layout the community documented for earlier
/// games. Not interpreted: timelines (the "TLIN" blocks of cutscene files — they hold no message references the
/// reader could place), the actors' own parameter containers beyond reading them, the entry points' variable
/// definitions (5 entry points in the game have any), wide strings (type 6/11: none in the game), and the names
/// behind the return hashes.
public sealed class EventFlowFile
{
    public required string Name { get; init; }
    public required IReadOnlyList<FlowEvent> Events { get; init; }
    public required IReadOnlyList<FlowEntryPoint> EntryPoints { get; init; }
    /// Names of the actors the flow uses.
    public required IReadOnlyList<string> Actors { get; init; }
    /// Timelines in the file (not read).
    public int Timelines { get; init; }
    /// Every message reference ("Folder/File:Label") the file names, once each: first those of the flowchart's
    /// events in event order, then those found only in the file's bytes — the lines of a cutscene's timeline,
    /// which this reader does not decode (see <see cref="TimelineReferences"/>).
    public IReadOnlyList<string> References { get; init; } = [];
    /// How many of <see cref="References"/> (the last ones) are named outside the flowchart's events.
    public int TimelineReferences { get; init; }

    public FlowEntryPoint? EntryPoint(string name)
    {
        foreach (var e in EntryPoints) if (e.Name == name) return e;
        return null;
    }

    public static bool IsFlow(ReadOnlySpan<byte> b) => b.Length >= 0x48 && b[..8].SequenceEqual("BFEVFL\0\0"u8);

    /// Reads a decompressed file. Anything it cannot make sense of — a damaged or cut-off file, a layout it does
    /// not know — is an <see cref="InvalidDataException"/>; it never reads outside the file or works without end.
    public static EventFlowFile Parse(byte[] data)
    {
        try { return new Reader(data).File(); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException or FormatException or InvalidCastException)
        {
            throw new InvalidDataException("Event flow: the file is damaged (" + e.Message + ")", e);
        }
    }

    static readonly System.Text.RegularExpressions.Regex RefPattern = new("[A-Za-z]+Msg/[A-Za-z0-9_]+:[A-Za-z0-9_]+", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    static readonly System.Text.RegularExpressions.Regex RefWhole = new("^[A-Za-z]+Msg/[A-Za-z0-9_]+:[A-Za-z0-9_]+$", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// The message references in a file's bytes, in file order (what <see cref="References"/> must agree with).
    public static List<string> ScanBytes(ReadOnlySpan<byte> plainFlow)
    {
        var res = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (System.Text.RegularExpressions.Match m in RefPattern.Matches(Encoding.Latin1.GetString(plainFlow)))
            if (seen.Add(m.Value)) res.Add(m.Value);
        return res;
    }

    static void Collect(object? value, List<string> into, HashSet<string> seen)
    {
        switch (value)
        {
            case string s when RefWhole.IsMatch(s): if (seen.Add(s)) into.Add(s); break;
            case string[] list: foreach (var s in list) Collect(s, into, seen); break;
            case IReadOnlyDictionary<string, object?> map: foreach (var v in map.Values) Collect(v, into, seen); break;
        }
    }

    sealed class Reader(byte[] d)
    {
        int _depth;
        int _work;                      // containers read so far: a file whose pointers loop must not keep the reader busy

        const int MaxWork = 2_000_000;

        Exception Bad(string what) => new InvalidDataException("Event flow: " + what);

        void Need(long o, int n) { if (o < 0 || o + n > d.Length) throw Bad($"0x{o:X} is outside the file"); }
        byte U8(long o) { Need(o, 1); return d[o]; }
        ushort U16(long o) { Need(o, 2); return BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan((int)o)); }
        uint U32(long o) { Need(o, 4); return BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan((int)o)); }
        long Ptr(long o) { Need(o, 8); ulong v = BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan((int)o)); if (v > (ulong)d.Length) throw Bad($"pointer 0x{v:X} at 0x{o:X} is outside the file"); return (long)v; }

        string Str(long o)
        {
            if (o == 0) return "";
            int n = U16(o);
            Need(o + 2, n);
            return Encoding.UTF8.GetString(d, (int)o + 2, n);
        }

        string StrAt(long pointerAt) => Str(Ptr(pointerAt));

        int Index(long o) { int v = U16(o); return v == 0xFFFF ? -1 : v; }

        List<string> Dic(long o)
        {
            if (o == 0) return [];
            Need(o, 24);
            if (!d.AsSpan((int)o, 4).SequenceEqual("DIC "u8)) throw Bad($"no dictionary at 0x{o:X}");
            int n = (int)U32(o + 4);
            if (n < 0 || n > 0xFFFF) throw Bad("dictionary size");
            var res = new List<string>(n);
            for (int i = 0; i < n; i++) res.Add(StrAt(o + 24 + 16L * i + 8));
            return res;
        }

        object? Container(long o)
        {
            if (o == 0) return null;
            if (++_depth > 16) throw Bad("parameters nested too deep");
            if (++_work > MaxWork) throw Bad("its parameters never end");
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
                    case 3: return U32(at) != 0;
                    case 4: return BitConverter.UInt32BitsToSingle(U32(at));
                    case 5: return StrAt(at);
                    case 7: { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = (int)U32(at + 4L * i); return a; }
                    case 8: { var a = new bool[n]; for (int i = 0; i < n; i++) a[i] = U32(at + 4L * i) != 0; return a; }
                    case 9: { var a = new float[n]; for (int i = 0; i < n; i++) a[i] = BitConverter.UInt32BitsToSingle(U32(at + 4L * i)); return a; }
                    case 10: { var a = new string[n]; for (int i = 0; i < n; i++) a[i] = StrAt(at + 8L * i); return a; }
                    case 12: return new FlowActorRef(StrAt(at), StrAt(at + 8));
                    default: throw Bad($"parameter type {type} at 0x{o:X}");
                }
            }
            finally { _depth--; }
        }

        IReadOnlyDictionary<string, object?> Params(long pointerAt) =>
            Container(Ptr(pointerAt)) as Dictionary<string, object?> ?? new Dictionary<string, object?>();

        List<(uint, int)> Cases(long at, int n)
        {
            var res = new List<(uint, int)>(n);
            for (int i = 0; i < n; i++) res.Add((U32(at + 8L * i), Index(at + 8L * i + 4)));
            return res;
        }

        public EventFlowFile File()
        {
            if (!IsFlow(d)) throw Bad("not a BFEVFL file");
            uint nameAt = U32(0x10);                       // points at the characters, past the length
            string fileName = nameAt >= 2 ? Str(nameAt - 2) : "";
            int flowcharts = U16(0x20), timelines = U16(0x22);
            if (flowcharts == 0)
            {
                var only = ScanBytes(d);
                return new EventFlowFile { Name = fileName, Events = [], EntryPoints = [], Actors = [], Timelines = timelines, References = only, TimelineReferences = only.Count };
            }
            if (flowcharts != 1) throw Bad($"{flowcharts} flowcharts in one file");
            long f = Ptr(Ptr(0x28));
            Need(f, 0x48);
            if (!d.AsSpan((int)f, 4).SequenceEqual("EVFL"u8)) throw Bad("no EVFL block");
            int nActors = U16(f + 0x10), nEvents = U16(f + 0x16), nEntries = U16(f + 0x18);
            string name = StrAt(f + 0x20);
            long actorsAt = Ptr(f + 0x28), eventsAt = Ptr(f + 0x30), entriesAt = Ptr(f + 0x40);

            var actors = new List<(string Name, List<string> Actions, List<string> Queries)>(nActors);
            for (int i = 0; i < nActors; i++)
            {
                long a = actorsAt + 0x38L * i;
                long actionsAt = Ptr(a + 0x18), queriesAt = Ptr(a + 0x20);
                int na = U16(a + 0x30), nq = U16(a + 0x32);
                var acts = new List<string>(na); for (int j = 0; j < na; j++) acts.Add(StrAt(actionsAt + 8L * j));
                var qs = new List<string>(nq); for (int j = 0; j < nq; j++) qs.Add(StrAt(queriesAt + 8L * j));
                actors.Add((StrAt(a), acts, qs));
            }

            var events = new List<FlowEvent>(nEvents);
            for (int i = 0; i < nEvents; i++)
            {
                long e = eventsAt + 0x30L * i;
                string evName = StrAt(e);
                int kind = U8(e + 8);
                switch (kind)
                {
                    case 0:
                    case 1:
                    {
                        int actor = U16(e + 0xC), verb = U16(e + 0xE);
                        if (actor >= actors.Count) throw Bad($"event {i}: actor {actor} of {actors.Count}");
                        var names = kind == 0 ? actors[actor].Actions : actors[actor].Queries;
                        if (verb >= names.Count) throw Bad($"event {i}: {(kind == 0 ? "action" : "query")} {verb} of {names.Count}");
                        events.Add(kind == 0
                            ? new FlowEvent { Name = evName, Kind = FlowEventKind.Action, Next = Index(e + 0xA), Actor = actors[actor].Name, Verb = names[verb], Params = Params(e + 0x10) }
                            : new FlowEvent { Name = evName, Kind = FlowEventKind.Switch, Actor = actors[actor].Name, Verb = names[verb], Params = Params(e + 0x10), Cases = Cases(Ptr(e + 0x18), U16(e + 0xA)) });
                        break;
                    }
                    case 2:
                    {
                        int n = U16(e + 0xA);
                        long at = Ptr(e + 0x10);
                        var forks = new int[n];
                        for (int j = 0; j < n; j++) forks[j] = Index(at + 2L * j);
                        events.Add(new FlowEvent { Name = evName, Kind = FlowEventKind.Fork, Forks = forks, Join = Index(e + 0xC) });
                        break;
                    }
                    case 3: events.Add(new FlowEvent { Name = evName, Kind = FlowEventKind.Join, Next = Index(e + 0xA) }); break;
                    case 4:
                        events.Add(new FlowEvent { Name = evName, Kind = FlowEventKind.Subflow, Next = Index(e + 0xA), Params = Params(e + 0x10), Flow = StrAt(e + 0x18), Entry = StrAt(e + 0x20) });
                        break;
                    case 5:
                        events.Add(new FlowEvent { Name = evName, Kind = FlowEventKind.SubflowSwitch, Params = Params(e + 0x10), Cases = Cases(Ptr(e + 0x18), U16(e + 0xA)), Flow = StrAt(e + 0x20), Entry = StrAt(e + 0x28) });
                        break;
                    case 6: events.Add(new FlowEvent { Name = evName, Kind = FlowEventKind.Return, ReturnValue = U32(e + 0xC) }); break;
                    default: throw Bad($"event {i} has unknown kind {kind}");
                }
            }
            // every link must stay inside the event table
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                void Check(int target) { if (target >= events.Count) throw Bad($"event {i} links to event {target} of {events.Count}"); }
                Check(ev.Next); Check(ev.Join);
                foreach (var c in ev.Cases) Check(c.Event);
                foreach (var b in ev.Forks) Check(b);
            }

            var entryNames = Dic(Ptr(f + 0x38));
            if (entryNames.Count != nEntries) throw Bad($"{nEntries} entry points, {entryNames.Count} names");
            var entries = new List<FlowEntryPoint>(nEntries);
            for (int i = 0; i < nEntries; i++)
            {
                long x = entriesAt + 0x20L * i;
                int n = U16(x + 0x18), main = Index(x + 0x1C);
                if (main >= events.Count) throw Bad($"entry point {entryNames[i]} starts at event {main} of {events.Count}");
                long at = Ptr(x);
                var subs = new int[n];
                for (int j = 0; j < n; j++) subs[j] = Index(at + 2L * j);
                entries.Add(new FlowEntryPoint(entryNames[i], main, subs));
            }
            var refs = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ev in events) Collect(ev.Params, refs, seen);
            int inEvents = refs.Count;
            foreach (var r in ScanBytes(d)) if (seen.Add(r)) refs.Add(r);
            return new EventFlowFile
            {
                Name = name, Events = events, EntryPoints = entries, Actors = actors.Select(a => a.Name).ToList(), Timelines = timelines,
                References = refs, TimelineReferences = refs.Count - inEvents,
            };
        }
    }
}
