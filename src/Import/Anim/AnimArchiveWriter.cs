using System.Buffers.Binary;
using System.Text;
using OotModStudio.Import.Write;

namespace OotModStudio.Import.Anim;

/// Writes .anim.bfres archives (decompressed BFRES 10, as OoT 1.1.1 ships them).
///
/// <see cref="Patch"/> is what mods use: it keeps every byte of the vanilla archive (all clips, material and
/// visibility animations, external files, strings) and lays it out as the game's toolchain does, with the string
/// block last: the data before the _STR block stays where it is, the new FSKA array, its dictionary and the bodies of
/// added/replaced clips follow it, then the _STR block (the old strings, then any new ones) with its count, its size
/// and the header's pool pointer, pool size and first-block offset all brought up to date, then the relocation table.
/// (An earlier version left the _STR block in place and stretched its size over the new data, so its count and the
/// header's pool size no longer matched it: the game loaded such an archive but every character then drew wrong.)
/// Replaced clips keep their name and slot index, so the game, which plays clips by name, plays the new one.
///
/// <see cref="Rebuild"/> lays a skeletal-only archive out from scratch the way the game's toolchain does
/// (header, FSKA array, dictionary, clip bodies, _STR pool, _RLT); writing a vanilla archive back through it gives
/// the same bytes, which is how the FSKA writer is tested.
public static class AnimArchiveWriter
{
    const int HeaderSize = 0xF0;

    public sealed record Edit(string? Replace, FskaClip Clip);

    /// The archive with clips replaced (by name, keeping their slot) and/or added at the end.
    public static byte[] Patch(byte[] plain, IReadOnlyList<Edit> edits)
    {
        var img = new BfresImage(plain);
        CheckLayout(img);
        int arr = img.Ptr(0x58), n = img.U16(0xE2);
        var names = new List<string>(n);
        for (int i = 0; i < n; i++) names.Add(img.InlineString(img.U64(arr + i * Fska.ClipSize + 8)) ?? "");
        var slots = new List<(int OldIndex, FskaClip? New)>();
        for (int i = 0; i < n; i++) slots.Add((i, null));
        foreach (var e in edits)
        {
            if (e.Replace != null)
            {
                int k = names.IndexOf(e.Replace);
                if (k < 0) throw new ArgumentException($"The archive has no skeletal clip '{e.Replace}'.");
                if (e.Clip.Name != e.Replace) throw new ArgumentException("A replacing clip must keep the name it replaces (the game plays clips by name).");
                slots[k] = (k, e.Clip);
            }
            else
            {
                if (names.Contains(e.Clip.Name) || slots.Any(s => s.New?.Name == e.Clip.Name)) throw new ArgumentException($"The archive already has a clip named '{e.Clip.Name}'; replace it or choose another name.");
                slots.Add((-1, e.Clip));
            }
        }
        foreach (var s in slots) s.New?.Finish();

        int cpuEnd = (int)img.Sections[0].Size;
        int blk = img.FirstBlock;                                   // the _STR block: everything after it is strings
        if (img.Pointers.Keys.Any(p => p >= blk && p < cpuEnd)) throw new NotSupportedException("The string block holds relocated pointers; this layout isn't handled.");
        var w = new AnimBuffer(blk, 1 << 16);
        var copied = new List<int>();   // pointer slots copied from old clip headers: may point into the string block
        var pool = img.StringPool();
        var added = new List<string>();
        int Str(string s) { if (!pool.ContainsKey(s) && !added.Contains(s)) added.Add(s); return 0; }

        int newArr = w.Reserve(slots.Count * Fska.ClipSize);
        var keys = slots.Select(s => s.New?.Name ?? names[s.OldIndex]).ToList();
        int dict = WriteDict(w, keys, Str);
        for (int i = 0; i < slots.Count; i++)
        {
            int at = newArr + i * Fska.ClipSize;
            if (slots[i].New is { } c) Fska.WriteBody(w, c, at, Str);
            else
            {
                int src = arr + slots[i].OldIndex * Fska.ClipSize;
                w.BytesAt(at, plain.AsSpan(src, Fska.ClipSize));
                foreach (var p in img.Pointers.Keys.Where(p => p >= src && p < src + Fska.ClipSize)) { w.Pointers.Add(at + p - src); copied.Add(at + p - src); }
            }
        }
        // the _STR block, moved after the new structures: the old block as it was (its strings keep their order), then
        // the new strings, with the block's string count updated
        w.Align(8);
        int newBlk = w.Position, delta = newBlk - blk;
        w.Bytes(plain.AsSpan(blk, cpuEnd - blk));
        w.Align(2);
        var placed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in added) placed[s] = w.PoolString(s);
        w.U32At(newBlk + 0x10, img.U32(blk + 0x10) + (uint)added.Count);
        // copied clip headers name their strings at the old block's place: they follow it too
        var chunk = w.ToArray();
        foreach (var slot in copied)
        {
            ulong v = BinaryPrimitives.ReadUInt64LittleEndian(chunk.AsSpan(slot - blk));
            if (v >= (ulong)blk && v < (ulong)cpuEnd) w.U64At(slot, v + (ulong)delta);
        }
        w.ResolveStrings(s => pool.TryGetValue(s, out int p) ? p + delta : placed[s]);
        int newCpuEnd = w.Position;

        // the data before the old block stays; whatever pointed into the string block follows it
        var head = plain.AsSpan(0, blk).ToArray();
        foreach (var slot in img.Pointers.Keys.Where(p => p < blk))
        {
            ulong v = BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(slot));
            if (v >= (ulong)blk && v < (ulong)cpuEnd) PutU64(head, slot, v + (ulong)delta);
        }
        uint fileName = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(0x10));   // an offset, not a relocated pointer
        if (fileName >= blk && fileName < cpuEnd) PutU32(head, 0x10, fileName + (uint)delta);
        PutU64(head, 0x58, (ulong)newArr);
        PutU64(head, 0x60, (ulong)dict);
        PutU64(head, 0xD8, (ulong)(newCpuEnd - newBlk));                               // the pool's size
        PutU16(head, 0x16, (ushort)(newBlk & 0xFFFF));                                  // the first block (low 16 bits)
        PutU16(head, 0xE2, (ushort)slots.Count);
        var ptrs = img.Pointers.Keys.Where(p => p < blk).Concat(w.Pointers).ToList();
        return Assemble(head, blk, w, newCpuEnd, ptrs, newBlk);
    }

    /// True when an archive's _STR block doesn't close its data the way the game's archives do: its size or the
    /// header's pool size don't match (what an older <see cref="Patch"/> wrote; such archives make every character in
    /// game draw wrong).
    public static bool NeedsRelayout(byte[] plain)
    {
        var img = new BfresImage(plain);
        int blk = img.FirstBlock;
        return img.U64(0xD8) != (ulong)(img.CpuEnd - blk) || img.U32(blk + 8) != (uint)(img.RelocationOffset - blk);
    }

    /// An archive patched the old way, rebuilt on the game's own: every clip the game's archive lacks is added, and
    /// every clip whose body differs from the game's replaces it in its slot.
    public static byte[] Relayout(byte[] patched, byte[] vanilla)
    {
        var mine = Fska.ReadAll(new BfresImage(patched));
        var gameImg = new BfresImage(vanilla);
        var game = Fska.ReadAll(gameImg).ToDictionary(c => c.Name, StringComparer.Ordinal);
        var edits = new List<Edit>();
        foreach (var c in mine)
        {
            if (!game.TryGetValue(c.Name, out var g)) edits.Add(new Edit(null, c));
            else if (c.FrameCount != g.FrameCount || c.CurveCount != g.CurveCount || c.BakedSize != g.BakedSize || c.Bones.Count != g.Bones.Count) edits.Add(new Edit(c.Name, c));
        }
        return Patch(vanilla, edits);
    }

    /// A skeletal-only archive written from scratch. <paramref name="stringOrder"/> fixes the order of the _STR pool
    /// (the vanilla pool order for round trips); strings it doesn't list follow in first-use order.
    public static byte[] Rebuild(byte[] templateHeader, string fileName, IReadOnlyList<FskaClip> clips, IReadOnlyList<string>? stringOrder = null)
    {
        foreach (var c in clips) if (c.BakedSize == 0 && c.CurveCount > 0) c.Finish();
        var w = new AnimBuffer(0, 1 << 16);
        w.Zero(HeaderSize);
        w.BytesAt(0, templateHeader.AsSpan(0, HeaderSize));
        for (int o = 0x20; o < 0xE0; o += 8) w.U64At(o, 0);
        for (int o = 0xE0; o < HeaderSize; o += 2) w.U16At(o, 0);
        var used = new List<string>();
        int Str(string s) { if (!used.Contains(s)) used.Add(s); return 0; }
        Str(fileName);
        int arr = w.Reserve(clips.Count * Fska.ClipSize);
        int dict = WriteDict(w, clips.Select(c => c.Name).ToList(), Str);
        for (int i = 0; i < clips.Count; i++) Fska.WriteBody(w, clips[i], arr + i * Fska.ClipSize, Str);

        // _STR block: header, count (without the leading empty string), "" then the strings
        w.Align(8);
        int blk = w.Position;
        w.Bytes("_STR"u8); w.U32(0); w.U32(0); w.U32(0);
        var order = new List<string>();
        if (stringOrder != null) foreach (var s in stringOrder) if (s.Length > 0 && used.Contains(s) && !order.Contains(s)) order.Add(s);
        foreach (var s in used) if (s.Length > 0 && !order.Contains(s)) order.Add(s);
        w.U32((uint)order.Count);
        var at = new Dictionary<string, int>(StringComparer.Ordinal) { [""] = w.PoolString("") };
        foreach (var s in order) at[s] = w.PoolString(s);
        w.ResolveStrings(s => at[s]);
        int cpuEnd = w.Position;

        w.PtrAt(0x20, at[fileName]);
        w.U32At(0x10, (uint)(at[fileName] + 2));
        // the header's offset fields the toolchain always relocates (model, animation and external-file arrays and dictionaries)
        w.PtrAt(0x28, 0, true); w.PtrAt(0x30, 0, true);
        for (int o = 0x58; o <= 0xA0; o += 8) w.PtrAt(o, 0, true);
        w.PtrAt(0xB8, 0, true); w.PtrAt(0xC0, 0, true);
        w.PtrAt(0x58, clips.Count > 0 ? arr : 0, true);
        w.PtrAt(0x60, clips.Count > 0 ? dict : 0, true);
        w.PtrAt(0xD0, at[""]);
        w.U64At(0xD8, (ulong)(cpuEnd - blk));
        w.U16At(0xE2, (ushort)clips.Count);
        w.U16At(0x16, (ushort)(blk & 0xFFFF));
        var head = w.ToArray();
        var empty = new AnimBuffer(cpuEnd, 16);
        return Assemble(head[..cpuEnd], cpuEnd, empty, cpuEnd, w.Pointers.ToList(), blk);
    }

    /// Header + appended chunk + _RLT (six sections: all CPU data in section 0, the GPU/memory-pool sections empty).
    static byte[] Assemble(byte[] head, int oldCpuEnd, AnimBuffer chunk, int newCpuEnd, List<int> pointers, int strBlock)
    {
        int rltPos = (newCpuEnd + 7) & ~7;
        var outFile = new byte[rltPos];
        head.AsSpan(0, Math.Min(head.Length, oldCpuEnd)).CopyTo(outFile);
        if (chunk.Length > 0) chunk.ToArray().CopyTo(outFile, chunk.Base);
        PutU32(outFile, strBlock + 8, (uint)(rltPos - strBlock));
        var sorted = pointers.Distinct().OrderBy(x => x).ToList();
        var entries = RelocationEncoder.Encode(sorted);
        var rlt = new MemoryStream();
        void RU32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); rlt.Write(b); }
        rlt.Write("_RLT"u8); RU32((uint)rltPos); RU32(6); RU32(0);
        for (int s = 0; s < 6; s++)
        {
            RU32(0); RU32(0);
            RU32(s == 0 ? 0 : (uint)newCpuEnd); RU32(s == 0 ? (uint)newCpuEnd : 0);
            RU32(s == 0 ? 0 : (uint)entries.Count); RU32(s == 0 ? (uint)entries.Count : 0);
        }
        foreach (var (pos, sc, oc, pc) in entries) { RU32(pos); rlt.WriteByte((byte)sc); rlt.WriteByte((byte)(sc >> 8)); rlt.WriteByte(oc); rlt.WriteByte(pc); }
        var res = new byte[rltPos + rlt.Length];
        outFile.CopyTo(res, 0);
        rlt.ToArray().CopyTo(res, rltPos);
        PutU32(res, 24, (uint)rltPos);
        PutU32(res, 28, (uint)res.Length);
        return res;
    }

    /// Only CPU data: every relocation section after the first is empty (true for all OoT animation archives).
    static void CheckLayout(BfresImage img)
    {
        for (int i = 1; i < img.Sections.Count; i++)
            if (img.Sections[i].Size != 0) throw new NotSupportedException($"Relocation section {i} holds data ({img.Sections[i].Size} bytes); not an animation-only archive.");
        if (img.Ptr(0x28) != 0) throw new NotSupportedException("The archive holds a model; only animation archives can be written.");
    }

    static int WriteDict(AnimBuffer w, List<string> keys, Func<string, int> str)
    {
        w.Align(8);
        int at = w.Position;
        var nodes = ResDictBuilder.Build(keys);
        w.U32(0); w.I32(keys.Count);
        foreach (var n in nodes) { w.I32(n.Reference); w.U16(n.Left); w.U16(n.Right); int slot = w.Reserve(8); w.StringAt(slot, n.Key, str); str(n.Key); }
        return at;
    }

    static void PutU16(byte[] d, int o, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(o), v);
    static void PutU32(byte[] d, int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(o), v);
    static void PutU64(byte[] d, int o, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(d.AsSpan(o), v);

    /// Strings of the archive's _STR pool in file order (for <see cref="Rebuild"/> round trips).
    public static List<string> PoolOrder(BfresImage img) => img.StringPool().OrderBy(kv => kv.Value).Select(kv => kv.Key).ToList();
}
