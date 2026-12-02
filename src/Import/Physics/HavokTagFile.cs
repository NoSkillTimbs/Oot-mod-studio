using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Import.Physics;

/// A Havok 2025 binary tagfile ("TAG0", as wrapped by the game's Phive .bphcl/.bphsh files), read and written without
/// re-serialising the objects.
///
/// Layout (section headers are big-endian u32 "flags&lt;&lt;30 | size incl. header" + 4-char tag; flags 0 = has children):
///   TAG0 { SDKV "20250200", DATA (all objects, little-endian), TYPE { TPTR, TST1, TNA1, FST1, TBDY, THSH, TPAD },
///          INDX { ITEM (u32 type|flags&lt;&lt;24, u32 data offset, u32 count) x n, PTCH (u32 type, u32 n, u32 offsets[n]) x m } }
/// Every pointer, string pointer and array pointer in DATA holds an ITEM index (u64), never an address; PTCH lists the
/// DATA offsets of those slots per pointer type. So an item can be moved anywhere in DATA by changing only its ITEM
/// offset and the PTCH offsets of slots inside it, and new items can be appended without touching the old ones.
///
/// <see cref="Write"/> keeps the original DATA bytes and item offsets; items that had to grow are relocated to the end
/// of DATA, new items are appended there. An unchanged file writes back byte for byte.
public sealed class HavokTagFile
{
    public sealed class HkType
    {
        public string Name = "";
        public List<(string Name, int Value)> Templates = [];
        public int Parent, Flags, Format, Pointer, Version, Size, Align, AbstractValue, Attribute;
        public List<HkMember> Members = [];
        public List<(int Type, int Value)> Interfaces = [];
    }

    public sealed record HkMember(string Name, int Flags, int Offset, int Type);

    /// One ITEM entry: Type (index into <see cref="Types"/>), Flags (0x10 object, 0x20 array), Offset into DATA, Count.
    public sealed class Item
    {
        public int Type, Flags, Offset, Count;
        public override string ToString() => $"type {Type} flags {Flags:X} @{Offset:X} x{Count}";
    }

    sealed record Section(string Tag, int Flags, byte[]? Raw, List<Section>? Children);

    readonly List<Section> _root = [];
    readonly int _rootFlags;
    byte[] _data;
    int _origDataLength;

    public List<HkType?> Types { get; } = [];
    public List<Item> Items { get; } = [];
    /// PTCH groups in file order: pointer type index and the DATA offsets of its slots.
    public List<(int Type, List<int> Offsets)> Patches { get; } = [];
    public byte[] Data => _data;

    public HavokTagFile(ReadOnlySpan<byte> tag)
    {
        var (flags, size, name) = Header(tag, 0);
        if (name != "TAG0") throw new InvalidDataException($"Not a Havok tagfile (found '{name}')");
        _rootFlags = flags;
        ReadChildren(tag.Slice(8, size - 8), _root);
        var data = Find("DATA") ?? throw new InvalidDataException("Tagfile has no DATA section");
        _data = data.Raw!;
        _origDataLength = _data.Length;
        ReadTypes();
        ReadIndex();
    }

    // ------------------------------------------------------------------ sections

    static (int Flags, int Size, string Tag) Header(ReadOnlySpan<byte> b, int o)
    {
        uint h = BinaryPrimitives.ReadUInt32BigEndian(b[o..]);
        return ((int)(h >> 30), (int)(h & 0x3FFFFFFF), Encoding.ASCII.GetString(b.Slice(o + 4, 4)));
    }

    static readonly HashSet<string> Containers = ["TAG0", "TYPE", "INDX", "TCRF", "TCID"];

    static void ReadChildren(ReadOnlySpan<byte> b, List<Section> into)
    {
        int o = 0;
        while (o + 8 <= b.Length)
        {
            var (flags, size, tag) = Header(b, o);
            if (size < 8 || o + size > b.Length) throw new InvalidDataException($"Bad tagfile section '{tag}' at {o:X}");
            if (flags == 0 && Containers.Contains(tag))
            {
                var kids = new List<Section>();
                ReadChildren(b.Slice(o + 8, size - 8), kids);
                into.Add(new Section(tag, flags, null, kids));
            }
            else into.Add(new Section(tag, flags, b.Slice(o + 8, size - 8).ToArray(), null));
            o += size;
        }
    }

    Section? Find(string tag, List<Section>? list = null)
    {
        foreach (var s in list ?? _root)
        {
            if (s.Tag == tag) return s;
            if (s.Children != null && Find(tag, s.Children) is { } f) return f;
        }
        return null;
    }

    byte[] Raw(params string[] tags)
    {
        foreach (var t in tags) if (Find(t) is { Raw: { } r }) return r;
        throw new InvalidDataException($"Tagfile has no {string.Join("/", tags)} section");
    }

    // ------------------------------------------------------------------ types

    static int Packed(byte[] b, ref int o)
    {
        int x = b[o];
        if ((x & 0x80) == 0) { o += 1; return x; }
        if ((x & 0xC0) == 0x80) { int v = ((x & 0x3F) << 8) | b[o + 1]; o += 2; return v; }
        if ((x & 0xE0) == 0xC0) { int v = ((x & 0x1F) << 16) | (b[o + 1] << 8) | b[o + 2]; o += 3; return v; }
        if ((x & 0xF8) == 0xE0) { int v = ((x & 7) << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]; o += 4; return v; }
        // 5/6/9-byte forms (only seen in values the writer never interprets, e.g. attribute hashes): keep the low bits
        int extra = (x & 0xF8) switch { 0xE8 => 4, 0xF0 => 5, 0xF8 => 8, _ => throw new InvalidDataException($"Bad packed integer at {o:X}") };
        long lv = 0;
        for (int i = 1; i <= extra; i++) lv = lv << 8 | b[o + i];
        o += 1 + extra;
        return (int)lv;
    }

    static List<string> Strings(byte[] b)
    {
        var res = new List<string>();
        int s = 0;
        for (int i = 0; i < b.Length; i++) if (b[i] == 0) { res.Add(Encoding.ASCII.GetString(b, s, i - s)); s = i + 1; }
        return res;
    }

    void ReadTypes()
    {
        var tstr = Strings(Raw("TST1", "TSTR"));
        var fstr = Strings(Raw("FST1", "FSTR"));
        var tnam = Raw("TNA1", "TNAM");
        int o = 0;
        int n = Packed(tnam, ref o);
        Types.Add(null);
        for (int i = 1; i < n; i++)
        {
            var t = new HkType { Name = tstr[Packed(tnam, ref o)] };
            int nt = Packed(tnam, ref o);
            for (int k = 0; k < nt; k++) { string tn = tstr[Packed(tnam, ref o)]; t.Templates.Add((tn, Packed(tnam, ref o))); }
            Types.Add(t);
        }
        var body = Raw("TBDY", "TBOD");
        o = 0;
        while (o < body.Length)
        {
            int ti = Packed(body, ref o);
            if (ti == 0) continue;
            var t = Types[ti]!;
            t.Parent = Packed(body, ref o);
            int f = t.Flags = Packed(body, ref o);
            if ((f & 1) != 0) t.Format = Packed(body, ref o);
            if ((f & 2) != 0) t.Pointer = Packed(body, ref o);
            if ((f & 4) != 0) t.Version = Packed(body, ref o);
            if ((f & 8) != 0) { t.Size = Packed(body, ref o); t.Align = Packed(body, ref o); }
            if ((f & 16) != 0) t.AbstractValue = Packed(body, ref o);
            if ((f & 32) != 0)
            {
                int mc = Packed(body, ref o);
                for (int k = 0; k < mc; k++)
                {
                    int mn = Packed(body, ref o), mf = Packed(body, ref o);
                    if ((mf & 0x80) != 0) Packed(body, ref o);   // member attribute
                    int mo = Packed(body, ref o), mt = Packed(body, ref o);
                    t.Members.Add(new HkMember(fstr[mn], mf, mo, mt));
                }
            }
            if ((f & 64) != 0)
            {
                int ic = Packed(body, ref o);
                for (int k = 0; k < ic; k++) { int a = Packed(body, ref o); t.Interfaces.Add((a, Packed(body, ref o))); }
            }
            if ((f & 128) != 0) t.Attribute = Packed(body, ref o);
        }
    }

    public string TypeName(int ti)
    {
        if (ti <= 0 || ti >= Types.Count || Types[ti] == null) return "void";
        var t = Types[ti]!;
        return t.Templates.Count == 0 ? t.Name : $"{t.Name}<{string.Join(",", t.Templates.Select(p => p.Name.StartsWith('t') ? TypeName(p.Value) : p.Value.ToString()))}>";
    }

    int Resolve(int ti, Func<HkType, bool> has)
    {
        while (ti > 0 && Types[ti] is { } t) { if (has(t)) return ti; ti = t.Parent; }
        return 0;
    }

    /// The type's format word (kind in the low 5 bits: 3 string, 4 int, 5 float, 6 pointer, 7 record, 8 array; tuple length above bit 8).
    public int Format(int ti) => Resolve(ti, t => (t.Flags & 1) != 0) is int r and > 0 ? Types[r]!.Format : 0;
    public int Kind(int ti) => Format(ti) & 0x1F;
    public int SizeOf(int ti) => Resolve(ti, t => (t.Flags & 8) != 0) is int r and > 0 ? Types[r]!.Size : 0;

    /// A field of a record type, searching its parents too: (offset, field type), or null.
    public (int Offset, int Type)? Field(int ti, string name)
    {
        for (int c = ti; c > 0 && Types[c] is { } t; c = t.Parent)
            foreach (var m in t.Members) if (m.Name == name) return (m.Offset, m.Type);
        return null;
    }

    // ------------------------------------------------------------------ items and patches

    void ReadIndex()
    {
        var item = Raw("ITEM");
        for (int o = 0; o + 12 <= item.Length; o += 12)
        {
            uint f = BinaryPrimitives.ReadUInt32LittleEndian(item.AsSpan(o));
            Items.Add(new Item { Type = (int)(f & 0xFFFFFF), Flags = (int)(f >> 24), Offset = BinaryPrimitives.ReadInt32LittleEndian(item.AsSpan(o + 4)), Count = BinaryPrimitives.ReadInt32LittleEndian(item.AsSpan(o + 8)) });
        }
        var ptch = Raw("PTCH");
        for (int o = 0; o + 8 <= ptch.Length;)
        {
            int ti = BinaryPrimitives.ReadInt32LittleEndian(ptch.AsSpan(o)), n = BinaryPrimitives.ReadInt32LittleEndian(ptch.AsSpan(o + 4));
            o += 8;
            var list = new List<int>(n);
            for (int k = 0; k < n; k++, o += 4) list.Add(BinaryPrimitives.ReadInt32LittleEndian(ptch.AsSpan(o)));
            Patches.Add((ti, list));
        }
    }

    public int ItemSize(int index) => Items[index].Count * SizeOf(Items[index].Type);

    /// The item index stored in a pointer / string / array slot at a DATA offset.
    public int SlotItem(int dataOffset) => (int)BinaryPrimitives.ReadUInt64LittleEndian(_data.AsSpan(dataOffset));
    public void SetSlotItem(int dataOffset, int item) => BinaryPrimitives.WriteUInt64LittleEndian(_data.AsSpan(dataOffset), (ulong)item);

    /// The text of a char-array item (up to its first NUL).
    public string ItemString(int index)
    {
        if (index <= 0 || index >= Items.Count) return "";
        var it = Items[index];
        var span = _data.AsSpan(it.Offset, it.Count);
        int z = span.IndexOf((byte)0);
        return Encoding.UTF8.GetString(z >= 0 ? span[..z] : span);
    }

    /// Appends a new item holding <paramref name="bytes"/> (16-byte aligned) and returns its index.
    public int AddItem(int type, int flags, ReadOnlySpan<byte> bytes, int count)
    {
        int at = Append(bytes);
        Items.Add(new Item { Type = type, Flags = flags, Offset = at, Count = count });
        return Items.Count - 1;
    }

    /// A new char-array item with the text and its NUL, typed and flagged like <paramref name="like"/> (an existing string item).
    public int AddString(string text, int like)
    {
        var b = Encoding.UTF8.GetBytes(text + "\0");
        return AddItem(Items[like].Type, Items[like].Flags, b, b.Length);
    }

    /// Replaces an item's contents. Fits in place when not larger, else moves to the end of DATA (patches inside it
    /// move with it; its old bytes stay as unused space).
    public void ReplaceItem(int index, ReadOnlySpan<byte> bytes, int count)
    {
        var it = Items[index];
        int old = ItemSize(index);
        if (bytes.Length <= old)
        {
            bytes.CopyTo(_data.AsSpan(it.Offset));
            _data.AsSpan(it.Offset + bytes.Length, old - bytes.Length).Clear();
        }
        else
        {
            int at = Append(bytes);
            MovePatches(it.Offset, old, at);
            it.Offset = at;
        }
        it.Count = count;
    }

    /// Adds a pointer slot (at a DATA offset) to the PTCH group of <paramref name="pointerType"/>.
    public void AddPatch(int pointerType, int dataOffset)
    {
        int g = Patches.FindIndex(p => p.Type == pointerType);
        if (g < 0) { Patches.Add((pointerType, [dataOffset])); return; }
        var list = Patches[g].Offsets;
        int i = list.BinarySearch(dataOffset);
        if (i < 0) list.Insert(~i, dataOffset);
    }

    /// The PTCH entries (pointer type, offset inside) of the slots within [offset, offset+size).
    public List<(int Type, int Rel)> PatchesIn(int offset, int size)
    {
        var res = new List<(int, int)>();
        foreach (var (t, offs) in Patches)
            foreach (var o in offs) if (o >= offset && o < offset + size) res.Add((t, o - offset));
        return res;
    }

    /// Copies an item (bytes and the pointer slots inside it) to a new item; the copy's slots point at the same items.
    public int CloneItem(int index)
    {
        var it = Items[index];
        int size = ItemSize(index);
        int n = AddItem(it.Type, it.Flags, _data.AsSpan(it.Offset, size), it.Count);
        foreach (var (t, rel) in PatchesIn(it.Offset, size)) AddPatch(t, Items[n].Offset + rel);
        return n;
    }

    void MovePatches(int from, int size, int to)
    {
        foreach (var (_, offs) in Patches)
        {
            bool changed = false;
            for (int i = 0; i < offs.Count; i++)
                if (offs[i] >= from && offs[i] < from + size) { offs[i] += to - from; changed = true; }
            if (changed) offs.Sort();
        }
    }

    int Append(ReadOnlySpan<byte> bytes)
    {
        int at = (_data.Length + 15) & ~15;
        var nd = new byte[at + bytes.Length];
        _data.CopyTo(nd, 0);
        bytes.CopyTo(nd.AsSpan(at));
        _data = nd;
        return at;
    }

    // ------------------------------------------------------------------ write

    /// The tagfile bytes (TAG0 section). Unchanged sections are written as they were read.
    public byte[] Write()
    {
        var data = _data;
        if (data.Length != _origDataLength) { int pad = (data.Length + 15) & ~15; if (pad != data.Length) { var d2 = new byte[pad]; data.CopyTo(d2, 0); data = d2; } }
        var item = new byte[Items.Count * 12];
        for (int i = 0; i < Items.Count; i++)
        {
            var it = Items[i];
            BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(i * 12), (uint)(it.Type & 0xFFFFFF) | (uint)it.Flags << 24);
            BinaryPrimitives.WriteInt32LittleEndian(item.AsSpan(i * 12 + 4), it.Offset);
            BinaryPrimitives.WriteInt32LittleEndian(item.AsSpan(i * 12 + 8), it.Count);
        }
        var ptch = new MemoryStream();
        Span<byte> w = stackalloc byte[4];
        foreach (var (t, offs) in Patches)
        {
            BinaryPrimitives.WriteInt32LittleEndian(w, t); ptch.Write(w);
            BinaryPrimitives.WriteInt32LittleEndian(w, offs.Count); ptch.Write(w);
            foreach (var o in offs) { BinaryPrimitives.WriteInt32LittleEndian(w, o); ptch.Write(w); }
        }
        var replace = new Dictionary<string, byte[]> { ["DATA"] = data, ["ITEM"] = item, ["PTCH"] = ptch.ToArray() };
        var ms = new MemoryStream();
        WriteSection(ms, new Section("TAG0", _rootFlags, null, _root), replace);
        return ms.ToArray();
    }

    static void WriteSection(MemoryStream ms, Section s, Dictionary<string, byte[]> replace)
    {
        long start = ms.Position;
        ms.Write(new byte[4]);
        ms.Write(Encoding.ASCII.GetBytes(s.Tag));
        if (s.Children != null) foreach (var c in s.Children) WriteSection(ms, c, replace);
        else ms.Write(replace.TryGetValue(s.Tag, out var r) ? r : s.Raw!);
        long end = ms.Position;
        var hdr = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(hdr, (uint)s.Flags << 30 | (uint)(end - start));
        ms.Position = start; ms.Write(hdr); ms.Position = end;
    }
}
