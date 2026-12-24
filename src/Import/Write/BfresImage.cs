using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Import.Write;

/// Raw view of a decompressed BFRES 10.x (as Ocarina of Time ships it) plus its relocation table.
/// The writer works on these bytes directly instead of re-serialising through Syroot, so everything it doesn't
/// touch stays exactly as the game's toolchain wrote it.
///
/// Vanilla OoT layout (checked across all 6,461 model files of 1.1.1):
///   [header + CPU structures + _STR string pool]  (relocation section 0)
///   [GPU: index buffers]   section 1, starts 4096-aligned, every mesh's indices 256-aligned
///   [GPU: vertex buffers]  section 2, one interleaved buffer per FVTX, 256-aligned, padded to 4096
///   [memory pool, 288 bytes]  sections 3 (size 0) and 4
///   [_RLT relocation table]   section 5 (size 0) starts here
public sealed class BfresImage
{
    public byte[] Data { get; }
    public readonly List<RltSection> Sections = [];
    /// Every relocated pointer slot: file position -> relocation section index of its target.
    /// Read when first asked for: a file only read, not written, never needs the million of them an animation set has.
    public SortedList<int, int> Pointers => _pointers ??= ReadPointers();
    SortedList<int, int>? _pointers;

    public sealed record RltSection(ulong Ptr, uint Position, uint Size, int FirstEntry, int EntryCount);

    public BfresImage(byte[] data)
    {
        Data = data;
        if (data.Length < 0x100 || Encoding.ASCII.GetString(data, 0, 4) != "FRES") throw new InvalidDataException("Not a BFRES (FRES magic missing)");
        if ((U32(8) >> 16 & 0xFF) < 10) throw new InvalidDataException($"BFRES version {U32(8):X8} is not 10.x (Ocarina of Time / TotK format)");
        int rlt = (int)U32(24);
        if (Encoding.ASCII.GetString(data, rlt, 4) != "_RLT") throw new InvalidDataException("Relocation table not found");
        int ns = (int)U32(rlt + 8);
        for (int i = 0; i < ns; i++)
        {
            int s = rlt + 16 + i * 24;
            Sections.Add(new RltSection(U64(s), U32(s + 8), U32(s + 12), (int)U32(s + 16), (int)U32(s + 20)));
        }
    }

    SortedList<int, int> ReadPointers()
    {
        var found = new List<(int Pos, int Section)>();
        int ns = Sections.Count, ent = RelocationOffset + 16 + ns * 24;
        for (int si = 0; si < ns; si++)
        {
            var sec = Sections[si];
            for (int e = sec.FirstEntry; e < sec.FirstEntry + sec.EntryCount; e++)
            {
                int p = ent + e * 8;
                int pos = (int)U32(p); int sc = U16(p + 4); int oc = Data[p + 6]; int pc = Data[p + 7];
                for (int a = 0; a < sc; a++)
                    for (int b = 0; b < oc; b++) found.Add((pos + (a * (oc + pc) + b) * 8, si));
            }
        }
        // put in order first, each then goes at the end of the list (a slot named twice: the later section's)
        found.Sort();
        var Pointers = new SortedList<int, int>(found.Count);
        foreach (var (pos, section) in found) Pointers[pos] = section;
        return Pointers;
    }

    public ushort U16(int o) => BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(o));
    public uint U32(int o) => BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(o));
    public ulong U64(int o) => BinaryPrimitives.ReadUInt64LittleEndian(Data.AsSpan(o));
    public int Ptr(int o) => (int)U64(o);

    public int RelocationOffset => (int)U32(24);
    public int MemoryPool => Ptr(168);
    public int BufferInfo => Ptr(176);
    public int GpuBase => BufferInfo != 0 ? Ptr(BufferInfo + 8) : 0;
    public int CpuEnd => (int)Sections[0].Size;
    public int FirstBlock
    {
        get
        {
            // The header keeps only the low 16 bits of the first block's offset; the _STR block sits right before the pool pointer.
            int strPool = Ptr(208);
            int cand = strPool - 0x14;
            if (cand > 0 && Encoding.ASCII.GetString(Data, cand, 4) == "_STR") return cand;
            for (int o = (U16(22)); o < Data.Length; o += 0x10000) if (Encoding.ASCII.GetString(Data, o, 4) == "_STR") return o;
            throw new InvalidDataException("_STR block not found");
        }
    }

    /// Reads an inline BFRES string ([u16 length][bytes][\0]); null for external string ids.
    public string? InlineString(ulong p)
    {
        if (p == 0 || p >= (ulong)Data.Length - 2) return null;
        int len = U16((int)p);
        if ((int)p + 2 + len > Data.Length) return null;
        return Encoding.UTF8.GetString(Data, (int)p + 2, len);
    }

    /// All strings in the _STR pool: text -> position of its [u16 length] prefix.
    public Dictionary<string, int> StringPool()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        int blk = FirstBlock;
        int count = (int)U32(blk + 0x10);
        int p = blk + 0x14;
        for (int i = 0; i <= count && p + 2 <= CpuEnd; i++)
        {
            int len = U16(p);
            if (p + 2 + len >= Data.Length) break;
            string s = Encoding.UTF8.GetString(Data, p + 2, len);
            map.TryAdd(s, p);
            p += 2 + len + 1;
            if ((p & 1) != 0) p++;
        }
        return map;
    }

    /// Encodes pointer slots as nn::util relocation entries (position, structCount, offsetCount, paddingCount),
    /// grouping runs the way the game's toolchain does (e.g. one entry for the mempool pointer of every mesh of a shape).
    public static List<(uint Pos, ushort Structs, byte Offsets, byte Padding)> EncodeEntries(IReadOnlyList<int> sortedPositions)
    {
        var res = new List<(uint, ushort, byte, byte)>();
        var set = new HashSet<int>(sortedPositions);
        var done = new HashSet<int>();
        int i = 0;
        while (i < sortedPositions.Count)
        {
            int start = sortedPositions[i];
            if (done.Contains(start)) { i++; continue; }
            // run of consecutive pointers
            int run = 1;
            while (run < 255 && set.Contains(start + run * 8) && !done.Contains(start + run * 8)) run++;
            // try to repeat that run at a fixed stride
            int bestStructs = 1, bestPad = 0;
            int tried = 0;
            for (int k = i + 1; k < sortedPositions.Count && tried < 24; k++)
            {
                int next = sortedPositions[k];
                if (next < start + run * 8 || done.Contains(next)) continue;
                tried++;
                int gap = (next - (start + run * 8)) / 8;
                if ((next - start) % 8 == 0 && gap >= 0 && gap <= 255)
                {
                    int structs = 1;
                    while (structs < 65535)
                    {
                        int s0 = start + structs * (run + gap) * 8;
                        bool ok = true;
                        for (int b = 0; b < run && ok; b++) ok = set.Contains(s0 + b * 8) && !done.Contains(s0 + b * 8);
                        // the run must end there (a longer run at s0 would be split oddly)
                        if (ok && set.Contains(s0 + run * 8) && gap == 0) ok = false;
                        if (!ok) break;
                        structs++;
                    }
                    if (structs > bestStructs) { bestStructs = structs; bestPad = gap; }
                }
            }
            for (int a = 0; a < bestStructs; a++)
                for (int b = 0; b < run; b++) done.Add(start + (a * (run + bestPad) + b) * 8);
            res.Add(((uint)start, (ushort)bestStructs, (byte)run, (byte)(bestStructs > 1 ? bestPad : 0)));
            i++;
        }
        res.Sort((x, y) => x.Item1.CompareTo(y.Item1));
        return res;
    }
}

/// Growable little-endian buffer that records pointer slots for the relocation table.
public sealed class ChunkWriter
{
    readonly MemoryStream _ms = new();
    public int Base { get; }
    /// (absolute slot position, relocation section)
    public readonly List<(int Pos, int Section)> Pointers = [];
    readonly List<(int Pos, Func<int> Target, int Section)> _deferred = [];

    public ChunkWriter(int baseOffset) => Base = baseOffset;
    public int Position => Base + (int)_ms.Length;
    public int Length => (int)_ms.Length;

    public void Align(int a) { while ((Position % a) != 0) _ms.WriteByte(0); }
    public void Bytes(ReadOnlySpan<byte> b) => _ms.Write(b);
    public void Zero(int n) { for (int i = 0; i < n; i++) _ms.WriteByte(0); }
    public void U8(int v) => _ms.WriteByte((byte)v);
    public void U16(int v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)v); _ms.Write(b); }
    public void U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); _ms.Write(b); }
    public void I32(int v) => U32((uint)v);
    public void U64(ulong v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, v); _ms.Write(b); }
    public void F32(float v) => U32(BitConverter.SingleToUInt32Bits(v));

    /// Writes a relocated pointer to an absolute file offset (0 = null, not relocated).
    public void Ptr(int target, int section = 0)
    {
        if (target != 0) Pointers.Add((Position, section));
        U64((ulong)target);
    }

    /// Writes a pointer whose target is only known later (resolved by <see cref="Resolve"/>).
    public void PtrLater(Func<int> target, int section = 0)
    {
        _deferred.Add((Position, target, section));
        U64(0);
    }

    public void Resolve()
    {
        foreach (var (pos, target, section) in _deferred)
        {
            int t = target();
            PatchU64(pos, (ulong)t);
            if (t != 0) Pointers.Add((pos, section));
        }
        _deferred.Clear();
    }

    public void PatchU64(int absPos, ulong v)
    {
        long keep = _ms.Position;
        _ms.Position = absPos - Base;
        Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, v); _ms.Write(b);
        _ms.Position = keep;
    }

    /// Overwrites already-written bytes at an absolute position.
    public void Write(int absPos, ReadOnlySpan<byte> bytes)
    {
        long keep = _ms.Position;
        _ms.Position = absPos - Base;
        _ms.Write(bytes);
        _ms.Position = keep;
    }

    /// Registers a pointer at an already-written absolute position whose target is resolved later.
    public void DeferAt(int absPos, Func<int> target, int section = 0) => _deferred.Add((absPos, target, section));

    public byte[] ToArray() => _ms.ToArray();
}
