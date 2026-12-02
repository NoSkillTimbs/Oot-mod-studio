using System.Buffers.Binary;
using System.Text;
using OotModStudio.Import.Write;

namespace OotModStudio.Dialogue;

/// Writes event flow files (BFEVFL, this game's version) from a <see cref="FlowDocument"/>, laid out the way the
/// game's own files are: <c>Write(FlowDocumentReader.Read(file))</c> gives the file back unchanged.
public static partial class EventFlowWriter
{
    public static byte[] Write(FlowDocument doc) => new W(doc).Run();

    sealed class Slot { public int Pos = -1; }

    sealed class W(FlowDocument doc)
    {
        byte[] _b = new byte[4096];
        int _len;
        readonly List<(int At, Slot Target)> _fix = [];
        readonly List<(int At, string Text)> _strFix = [];
        readonly HashSet<int> _reloc = [];
        readonly List<string> _used = [];
        readonly HashSet<string> _usedSet = new(StringComparer.Ordinal);

        void Grow(int n) { if (_len + n > _b.Length) Array.Resize(ref _b, Math.Max(_b.Length * 2, _len + n + 1024)); }
        int Reserve(int n) { Grow(n); int at = _len; _len += n; return at; }
        void Align(int a) { int pad = (a - _len % a) % a; Reserve(pad); }
        int Block(int n) { Align(8); return Reserve(n); }

        void U8(int at, byte v) => _b[at] = v;
        void U16(int at, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(_b.AsSpan(at), v);
        void U32(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(_b.AsSpan(at), v);
        void F32(int at, float v) => U32(at, BitConverter.SingleToUInt32Bits(v));
        void Bytes(int at, ReadOnlySpan<byte> v) => v.CopyTo(_b.AsSpan(at));

        void Use(string s) { if (s.Length > 0 && _usedSet.Add(s)) _used.Add(s); }
        /// A pointer field to a string of the pool.
        void Str(int at, string s) { Use(s); _strFix.Add((at, s)); _reloc.Add(at); }
        void Ptr(int at, Slot s) { _fix.Add((at, s)); _reloc.Add(at); }
        /// A pointer field to an array that is empty: zero, but still listed for relocation.
        void Null(int at) => _reloc.Add(at);
        void PtrTo(int at, int target) { BinaryPrimitives.WriteUInt64LittleEndian(_b.AsSpan(at), (ulong)target); _reloc.Add(at); }

        /// An inline string (u16 length, bytes, NUL), as parameter values have.
        int Inline(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            int at = Reserve(2 + bytes.Length + 1);
            U16(at, (ushort)bytes.Length);
            Bytes(at + 2, bytes);
            return at;
        }

        void Dic(int at, IReadOnlyList<string> keys)
        {
            Bytes(at, "DIC "u8);
            U32(at + 4, (uint)keys.Count);
            var nodes = ResDictBuilder.Build(keys);
            for (int i = 0; i < nodes.Count; i++)
            {
                int n = at + 8 + 16 * i;
                U32(n, (uint)nodes[i].Reference);
                U16(n + 4, nodes[i].Left);
                U16(n + 6, nodes[i].Right);
                Str(n + 8, nodes[i].Key);
            }
        }

        int WriteDic(IReadOnlyList<string> keys) { int at = Block(24 + 16 * keys.Count); Dic(at, keys); return at; }

        // ---- parameter containers

        static byte TypeOf(object v) => v switch
        {
            FlowArgument => 0, IReadOnlyDictionary<string, object?> => 1, int => 2, bool or FlowBoolBits => 3, float => 4, string => 5,
            int[] => 7, bool[] or FlowBoolBits[] => 8, float[] => 9, string[] => 10, FlowActorRef => 12,
            _ => throw new ArgumentException("Event flow: a parameter of type " + v.GetType().Name + " cannot be written"),
        };

        int Container(object v)
        {
            byte type = TypeOf(v);
            switch (v)
            {
                case IReadOnlyDictionary<string, object?> map:
                {
                    int at = Block(16 + 8 * map.Count);
                    U8(at, 1); U16(at + 2, (ushort)map.Count);
                    var keys = map.Keys.ToList();
                    if (keys.Count > 0) PtrTo(at + 8, WriteDic(keys));
                    int i = 0;
                    foreach (var child in map.Values)
                    {
                        if (child is null) throw new ArgumentException("Event flow: a parameter without a value cannot be written");
                        PtrTo(at + 16 + 8 * i++, Container(child));
                    }
                    return at;
                }
                case int[] a: { int at = Head(type, a.Length, 4 * a.Length); for (int i = 0; i < a.Length; i++) U32(at + 16 + 4 * i, (uint)a[i]); return at; }
                case bool[] a: { int at = Head(type, a.Length, 4 * a.Length); for (int i = 0; i < a.Length; i++) U32(at + 16 + 4 * i, a[i] ? FlowBoolBits.True : 0); return at; }
                case FlowBoolBits[] a: { int at = Head(type, a.Length, 4 * a.Length); for (int i = 0; i < a.Length; i++) U32(at + 16 + 4 * i, a[i].Bits); return at; }
                case FlowBoolBits x: { int at = Head(type, 1, 4); U32(at + 16, x.Bits); return at; }
                case float[] a: { int at = Head(type, a.Length, 4 * a.Length); for (int i = 0; i < a.Length; i++) F32(at + 16 + 4 * i, a[i]); return at; }
                case string[] a:
                {
                    int at = Head(type, a.Length, 8 * a.Length);
                    for (int i = 0; i < a.Length; i++) { Align(2); PtrTo(at + 16 + 8 * i, Inline(a[i])); }
                    return at;
                }
                case int x: { int at = Head(type, 1, 4); U32(at + 16, (uint)x); return at; }
                case bool x: { int at = Head(type, 1, 4); U32(at + 16, x ? FlowBoolBits.True : 0); return at; }
                case float x: { int at = Head(type, 1, 4); F32(at + 16, x); return at; }
                case string s: { int at = Head(type, 1, 8); PtrTo(at + 16, Inline(s)); return at; }
                case FlowArgument a: { int at = Head(type, 1, 8); PtrTo(at + 16, Inline(a.Name)); return at; }
                case FlowActorRef r: { int at = Head(type, 2, 16); PtrTo(at + 16, Inline(r.Name)); Align(2); PtrTo(at + 24, Inline(r.SubName)); return at; }
            }
            throw new InvalidOperationException();
        }

        int Head(byte type, int count, int payload)
        {
            int at = Block(16 + payload);
            U8(at, type); U16(at + 2, (ushort)count);
            return at;
        }

        void Params(int at, object? v) { if (v != null) PtrTo(at, Container(v)); }

        // ---- actors

        void ActorFields(int a, FlowActorData x, Slot acts, Slot qs)
        {
            Str(a, x.Name); Str(a + 8, x.SubName); Str(a + 0x10, x.ArgumentName);
            if (x.Actions.Count > 0) Ptr(a + 0x18, acts); else Null(a + 0x18);
            if (x.Queries.Count > 0) Ptr(a + 0x20, qs); else Null(a + 0x20);
            U16(a + 0x30, (ushort)x.Actions.Count); U16(a + 0x32, (ushort)x.Queries.Count);
            U16(a + 0x34, x.EntryPoint); U8(a + 0x36, x.Cut);
        }

        /// The data an actor points at: its parameters, then its action and query names.
        void ActorData(int a, FlowActorData x, Slot acts, Slot qs)
        {
            Params(a + 0x28, x.Params);
            if (x.Actions.Count > 0) { int at = Block(8 * x.Actions.Count); acts.Pos = at; for (int i = 0; i < x.Actions.Count; i++) Str(at + 8 * i, x.Actions[i]); }
            if (x.Queries.Count > 0) { int at = Block(8 * x.Queries.Count); qs.Pos = at; for (int i = 0; i < x.Queries.Count; i++) Str(at + 8 * i, x.Queries[i]); }
        }

        // ---- the file

        public byte[] Run()
        {
            var fc = doc.Flowchart;
            var tls = doc.Timelines;
            int h = Reserve(0x48);
            Bytes(h, "BFEVFL\0\0"u8);
            U16(h + 8, 0x0400); U16(h + 0xC, 0xFEFF); U8(h + 0xE, 3);
            U16(h + 0x20, (ushort)(fc == null ? 0 : 1)); U16(h + 0x22, (ushort)tls.Count);
            Use(doc.Name);

            int fcArr = 0;
            if (fc != null) { fcArr = Block(8); PtrTo(h + 0x28, fcArr); } else Null(h + 0x28);
            PtrTo(h + 0x30, WriteDic(fc == null ? [] : [fc.Name]));
            int tlArr = 0;
            if (tls.Count > 0) { tlArr = Block(8 * tls.Count); PtrTo(h + 0x38, tlArr); } else Null(h + 0x38);
            PtrTo(h + 0x40, WriteDic(tls.Select(t => t.Name).ToList()));

            var blocks = new List<int>();
            if (fc != null) { int f = Chart(fc); PtrTo(fcArr, f); blocks.Add(f); }
            for (int i = 0; i < tls.Count; i++) { int t = Timeline(tls[i]); PtrTo(tlArr + 8 * i, t); blocks.Add(t); }
            U16(h + 0x16, (ushort)blocks[0]);

            // the string pool
            int pool = Block(0x14);
            Bytes(pool, "STR "u8);
            foreach (var blk in blocks) U32(blk + 4, (uint)(pool - blk));
            Reserve(4);                                                  // the empty string (u16 0, NUL, pad)
            int empty = pool + 0x14;
            var order = new List<string>();
            if (doc.StringOrder != null) foreach (var s in doc.StringOrder) if (_usedSet.Contains(s) && !order.Contains(s)) order.Add(s);
            var inOrder = new HashSet<string>(order, StringComparer.Ordinal);
            foreach (var s in _used) if (inOrder.Add(s)) order.Add(s);
            U32(pool + 0x10, (uint)order.Count);
            var where = new Dictionary<string, int>(StringComparer.Ordinal) { [""] = empty };
            foreach (var s in order) { where[s] = Inline(s); Align(2); }
            int poolEnd = _len;

            foreach (var (at, s) in _strFix) BinaryPrimitives.WriteUInt64LittleEndian(_b.AsSpan(at), (ulong)where[s]);
            foreach (var (at, slot) in _fix)
            {
                if (slot.Pos < 0) throw new InvalidOperationException("Event flow writer: a pointer was never placed");
                BinaryPrimitives.WriteUInt64LittleEndian(_b.AsSpan(at), (ulong)slot.Pos);
            }
            U32(h + 0x10, (uint)(where[doc.Name] + 2));

            // relocation table: entries of (offset, mask of the 32 pointer slots that follow)
            var rel = _reloc.OrderBy(x => x).ToList();
            var entries = new List<(int At, uint Mask)>();
            for (int i = 0; i < rel.Count;)
            {
                int start = rel[i]; uint mask = 0;
                while (i < rel.Count && rel[i] < start + 32 * 8) { mask |= 1u << ((rel[i] - start) / 8); i++; }
                entries.Add((start, mask));
            }
            int rt = Block(0x28 + 8 * entries.Count);
            Bytes(rt, "RELT"u8);
            U32(rt + 4, (uint)rt); U32(rt + 8, 1);
            U32(rt + 0x1C, (uint)poolEnd); U32(rt + 0x24, (uint)entries.Count);
            for (int i = 0; i < entries.Count; i++) { U32(rt + 0x28 + 8 * i, (uint)entries[i].At); U32(rt + 0x2C + 8 * i, entries[i].Mask); }
            U32(h + 0x18, (uint)rt);
            U32(h + 0x1C, (uint)_len);
            return _b.AsSpan(0, _len).ToArray();
        }

        int Chart(FlowChartData c)
        {
            int f = Block(0x48);
            Bytes(f, "EVFL"u8);
            U16(f + 0x10, (ushort)c.Actors.Count);
            U16(f + 0x12, (ushort)c.Actors.Sum(a => a.Actions.Count));
            U16(f + 0x14, (ushort)c.Actors.Sum(a => a.Queries.Count));
            U16(f + 0x16, (ushort)c.Events.Count);
            U16(f + 0x18, (ushort)c.EntryPoints.Count);
            Str(f + 0x20, c.Name);

            int actors = 0;
            var acts = c.Actors.Select(_ => new Slot()).ToList();
            var qs = c.Actors.Select(_ => new Slot()).ToList();
            if (c.Actors.Count > 0) { actors = Block(0x38 * c.Actors.Count); PtrTo(f + 0x28, actors); } else Null(f + 0x28);
            for (int i = 0; i < c.Actors.Count; i++) ActorFields(actors + 0x38 * i, c.Actors[i], acts[i], qs[i]);

            int events = 0;
            if (c.Events.Count > 0) { events = Block(0x30 * c.Events.Count); PtrTo(f + 0x30, events); } else Null(f + 0x30);
            for (int i = 0; i < c.Events.Count; i++) EventFields(events + 0x30 * i, c.Events[i]);

            PtrTo(f + 0x38, WriteDic(c.EntryPoints.Select(e => e.Name).ToList()));
            int entries = 0;
            if (c.EntryPoints.Count > 0) { entries = Block(0x20 * c.EntryPoints.Count); PtrTo(f + 0x40, entries); } else Null(f + 0x40);
            for (int i = 0; i < c.EntryPoints.Count; i++)
            {
                var ep = c.EntryPoints[i];
                int x = entries + 0x20 * i;
                U16(x + 0x18, (ushort)ep.SubflowEvents.Count); U16(x + 0x1A, (ushort)ep.Variables.Count); U16(x + 0x1C, ep.Main);
            }

            for (int i = 0; i < c.Events.Count; i++) EventData(events + 0x30 * i, c.Events[i]);
            for (int i = 0; i < c.Actors.Count; i++) ActorData(actors + 0x38 * i, c.Actors[i], acts[i], qs[i]);
            for (int i = 0; i < c.EntryPoints.Count; i++)
            {
                var ep = c.EntryPoints[i];
                int x = entries + 0x20 * i;
                if (ep.SubflowEvents.Count > 0)
                {
                    int at = Block(2 * ep.SubflowEvents.Count);
                    PtrTo(x, at);
                    for (int j = 0; j < ep.SubflowEvents.Count; j++) U16(at + 2 * j, ep.SubflowEvents[j]);
                }
                else Null(x);
                if (ep.Variables.Count > 0)
                {
                    PtrTo(x + 8, WriteDic(ep.Variables.Select(v => v.Name).ToList()));
                    int va = Block(0x10 * ep.Variables.Count);
                    PtrTo(x + 0x10, va);
                    for (int j = 0; j < ep.Variables.Count; j++)
                    {
                        var v = ep.Variables[j];
                        int at = va + 0x10 * j;
                        U16(at + 8, v.Count); U8(at + 0xA, v.Type);
                        if (v.Array != null) { int arr = Block(v.Array.Length); Bytes(arr, v.Array); PtrTo(at, arr); }
                        else Bytes(at, v.Value);
                    }
                }
                else { Null(x + 0x10); Align(8); Reserve(0x18); }      // room the size of an empty dictionary
            }
            return f;
        }

        void EventFields(int e, FlowEventData ev)
        {
            Str(e, ev.Name);
            U8(e + 8, ev.Kind);
            switch (ev.Kind)
            {
                case 0: U16(e + 0xA, ev.Next); U16(e + 0xC, ev.Actor); U16(e + 0xE, ev.Verb); break;
                case 1: U16(e + 0xA, (ushort)ev.Cases.Count); U16(e + 0xC, ev.Actor); U16(e + 0xE, ev.Verb); break;
                case 2: U16(e + 0xA, (ushort)ev.Forks.Count); U16(e + 0xC, ev.Join); break;
                case 3: U16(e + 0xA, ev.Next); break;
                case 4: U16(e + 0xA, ev.Next); Str(e + 0x18, ev.Flow); Str(e + 0x20, ev.Entry); break;
                case 5: U16(e + 0xA, (ushort)ev.Cases.Count); Str(e + 0x20, ev.Flow); Str(e + 0x28, ev.Entry); break;
                case 6: U16(e + 0xA, ev.Next); U32(e + 0xC, ev.ReturnValue); break;
                default: throw new ArgumentException($"Event flow: event kind {ev.Kind} cannot be written");
            }
        }

        /// What an event points at: its cases or branches, then its parameters.
        void EventData(int e, FlowEventData ev)
        {
            if (ev.Kind is 1 or 5)
            {
                if (ev.Cases.Count > 0)
                {
                    int at = Block(8 * ev.Cases.Count);
                    PtrTo(e + 0x18, at);
                    for (int i = 0; i < ev.Cases.Count; i++) { U32(at + 8 * i, ev.Cases[i].Value); U16(at + 8 * i + 4, ev.Cases[i].Event); }
                }
                else Null(e + 0x18);
            }
            if (ev.Kind == 2)
            {
                int at = Block(2 * ev.Forks.Count);
                PtrTo(e + 0x10, at);
                for (int i = 0; i < ev.Forks.Count; i++) U16(at + 2 * i, ev.Forks[i]);
            }
            if (ev.Kind is 0 or 1 or 4 or 5) Params(e + 0x10, ev.Params);
        }

        int Timeline(FlowTimelineData tl)
        {
            var acts = tl.Actors.Select(_ => new Slot()).ToList();
            var qs = tl.Actors.Select(_ => new Slot()).ToList();
            // the actors' data comes first, before the block
            var actorSlots = new List<Slot>();
            for (int i = 0; i < tl.Actors.Count; i++)
            {
                var x = tl.Actors[i];
                var ps = new Slot();
                if (x.Params != null) ps.Pos = Container(x.Params);
                actorSlots.Add(ps);
                if (x.Actions.Count > 0) { int at = Block(8 * x.Actions.Count); acts[i].Pos = at; for (int j = 0; j < x.Actions.Count; j++) Str(at + 8 * j, x.Actions[j]); }
                if (x.Queries.Count > 0) { int at = Block(8 * x.Queries.Count); qs[i].Pos = at; for (int j = 0; j < x.Queries.Count; j++) Str(at + 8 * j, x.Queries[j]); }
            }

            int t = Block(0x60);
            Bytes(t, "TLIN"u8);
            F32(t + 0x10, tl.Duration);
            U16(t + 0x14, (ushort)tl.Actors.Count);
            U16(t + 0x16, (ushort)tl.Actors.Sum(a => a.Actions.Count));
            U16(t + 0x18, (ushort)tl.Clips.Count);
            U16(t + 0x1A, (ushort)tl.Oneshots.Count);
            U16(t + 0x1C, (ushort)tl.Subtimelines.Count);
            U16(t + 0x1E, (ushort)tl.Cuts.Count);
            Str(t + 0x20, tl.Name);

            if (tl.Actors.Count > 0)
            {
                int a = Block(0x38 * tl.Actors.Count); PtrTo(t + 0x28, a);
                for (int i = 0; i < tl.Actors.Count; i++)
                {
                    ActorFields(a + 0x38 * i, tl.Actors[i], acts[i], qs[i]);
                    if (actorSlots[i].Pos >= 0) Ptr(a + 0x38 * i + 0x28, actorSlots[i]);
                }
            }
            else Null(t + 0x28);
            int clips = 0;
            if (tl.Clips.Count > 0)
            {
                clips = Block(0x18 * tl.Clips.Count); PtrTo(t + 0x30, clips);
                for (int i = 0; i < tl.Clips.Count; i++)
                {
                    var c = tl.Clips[i]; int at = clips + 0x18 * i;
                    F32(at, c.Start); F32(at + 4, c.Duration); U16(at + 8, c.Actor); U16(at + 0xA, c.Action); U8(at + 0xC, c.Unknown);
                }
            }
            else Null(t + 0x30);
            int os = 0;
            if (tl.Oneshots.Count > 0)
            {
                os = Block(0x18 * tl.Oneshots.Count); PtrTo(t + 0x38, os);
                for (int i = 0; i < tl.Oneshots.Count; i++)
                {
                    var o = tl.Oneshots[i]; int at = os + 0x18 * i;
                    F32(at, o.Time); U16(at + 4, o.Actor); U16(at + 6, o.Action); U32(at + 8, o.Unknown);
                }
            }
            else Null(t + 0x38);
            if (tl.Subtimelines.Count > 0)
            {
                int at = Block(8 * tl.Subtimelines.Count); PtrTo(t + 0x48, at);
                for (int i = 0; i < tl.Subtimelines.Count; i++) Str(at + 8 * i, tl.Subtimelines[i]);
            }
            else Null(t + 0x48);
            if (tl.Triggers.Count > 0)
            {
                int at = Block(4 * tl.Triggers.Count); PtrTo(t + 0x40, at);
                for (int i = 0; i < tl.Triggers.Count; i++) { U16(at + 4 * i, tl.Triggers[i].Clip); U8(at + 4 * i + 2, tl.Triggers[i].Type); }
            }
            else Null(t + 0x40);
            int cuts = 0;
            if (tl.Cuts.Count > 0)
            {
                cuts = Block(0x18 * tl.Cuts.Count); PtrTo(t + 0x50, cuts);
                for (int i = 0; i < tl.Cuts.Count; i++)
                {
                    var c = tl.Cuts[i]; int at = cuts + 0x18 * i;
                    F32(at, c.Start); U32(at + 4, c.Unknown); Str(at + 8, c.Name);
                }
            }
            else Null(t + 0x50);
            for (int i = 0; i < tl.Clips.Count; i++) Params(clips + 0x18 * i + 0x10, tl.Clips[i].Params);
            for (int i = 0; i < tl.Oneshots.Count; i++) Params(os + 0x18 * i + 0x10, tl.Oneshots[i].Params);
            for (int i = 0; i < tl.Cuts.Count; i++) Params(cuts + 0x18 * i + 0x10, tl.Cuts[i].Params);
            Params(t + 0x58, tl.Params);
            return t;
        }
    }
}
