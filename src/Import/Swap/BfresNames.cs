using System.Buffers.Binary;
using System.Text;
using OotModStudio.Import.Write;

namespace OotModStudio.Import.Swap;

/// Renames a game BFRES (a model, an animation archive or a skeleton file) without touching anything else: the file
/// name in the header (+0x10 offset to the text, +0x20 pointer to the [u16 length] string) and, for a one-model
/// file, the model's name (FMDL +0x08) and its key in the model dictionary (header +0x30).
///
/// The new names go into a small chunk appended to the CPU data (the old strings stay in the pool, unused), the GPU
/// region and memory pool move up to the next 4096 boundary when there is one, and the relocation table is written
/// again with the same sections and entries at their new places: the layout <see cref="SkeletonWriter"/> uses, which
/// the game loads. Every other byte (meshes, materials, skeleton, curves) is copied unchanged.
public static class BfresNames
{
    /// <param name="strings">other names to change (old text -> new text), e.g. a material's texture names: every
    /// pointer to the old string in the pool is pointed at the new one</param>
    public static byte[] Rename(byte[] plainBfres, string fileName, string? modelName = null, IReadOnlyDictionary<string, string>? strings = null)
    {
        var img = new BfresImage(plainBfres);
        var d = img.Data;
        int cpuEnd = img.CpuEnd;
        var w = new ChunkWriter((cpuEnd + 7) & ~7);
        int Str(string s)
        {
            w.Align(2);
            int at = w.Position;
            var b = Encoding.UTF8.GetBytes(s);
            w.U16(b.Length); w.Bytes(b); w.U8(0);
            return at;
        }
        int fileAt = Str(fileName);
        int modelAt = modelName != null ? Str(modelName) : 0;
        var redirect = new Dictionary<ulong, int>();
        if (strings is { Count: > 0 })
        {
            var pool = img.StringPool();
            foreach (var (from, to) in strings)
            {
                if (!pool.TryGetValue(from, out int oldAt)) throw new ArgumentException($"\"{from}\" isn't a name in this file");
                redirect[(ulong)oldAt] = Str(to);
            }
        }
        w.Align(8);
        int cpuEndNew = w.Position;

        // ---- relayout: CPU + chunk, then whatever followed the CPU data (GPU buffers, memory pool) moved by delta
        int oldRlt = img.RelocationOffset;
        bool gpu = img.GpuBase > 0;
        int oldData = gpu ? img.GpuBase : cpuEnd;
        int newData = gpu ? (cpuEndNew + 4095) & ~4095 : cpuEndNew;
        int delta = newData - oldData;
        int rltPos = gpu ? oldRlt + delta : (cpuEndNew + 7) & ~7;
        var outFile = new byte[rltPos];
        d.AsSpan(0, cpuEnd).CopyTo(outFile);
        w.ToArray().CopyTo(outFile, w.Base);
        if (gpu) d.AsSpan(oldData, oldRlt - oldData).CopyTo(outFile.AsSpan(newData));

        // names
        PutU64(outFile, 0x20, (ulong)fileAt);
        PutU32(outFile, 0x10, (uint)(fileAt + 2));
        if (modelName != null)
        {
            int models = img.Ptr(0x28), dict = img.Ptr(0x30);
            int count = dict != 0 ? (int)img.U32(dict + 4) : 0;
            if (models == 0 || count != 1) throw new NotSupportedException($"Renaming the model needs a file with exactly one model (this one has {count}).");
            PutU64(outFile, models + 8, (ulong)modelAt);
            var nodes = ResDictBuilder.Build([modelName]);
            for (int i = 0; i < nodes.Count; i++)
            {
                int n = dict + 8 + i * 16;
                BinaryPrimitives.WriteInt32LittleEndian(outFile.AsSpan(n), nodes[i].Reference);
                BinaryPrimitives.WriteUInt16LittleEndian(outFile.AsSpan(n + 4), nodes[i].Left);
                BinaryPrimitives.WriteUInt16LittleEndian(outFile.AsSpan(n + 6), nodes[i].Right);
                if (i > 0) PutU64(outFile, n + 8, (ulong)modelAt);
            }
        }

        // pointer slots: positions in the CPU data stay; targets past the CPU data move with it
        var slots = new SortedDictionary<int, int>();
        int redirected = 0;
        foreach (var kv in img.Pointers)
        {
            if (kv.Value == 0 && redirect.TryGetValue(img.U64(kv.Key), out int to)) { PutU64(outFile, kv.Key, (ulong)to); redirected++; }
            if (kv.Key >= cpuEnd) throw new NotSupportedException($"A relocated pointer sits outside the CPU data (0x{kv.Key:X}); this layout isn't handled.");
            slots[kv.Key] = kv.Value;
            if (kv.Value >= 1 && delta != 0) PutU64(outFile, kv.Key, BinaryPrimitives.ReadUInt64LittleEndian(outFile.AsSpan(kv.Key)) + (ulong)delta);
        }
        if (redirect.Count > 0 && redirected == 0) throw new InvalidOperationException("None of the names to change is used by the file.");
        int blk = img.FirstBlock;
        PutU32(outFile, blk + 8, (uint)(rltPos - blk));

        // ---- relocation table
        var secPtrs = Enumerable.Range(0, img.Sections.Count).Select(_ => new List<int>()).ToArray();
        foreach (var (pos, sec) in slots) secPtrs[Math.Clamp(sec, 0, secPtrs.Length - 1)].Add(pos);
        var entries = new List<(uint, ushort, byte, byte)>();
        var info = new List<(int First, int Count)>();
        foreach (var list in secPtrs)
        {
            var e = BfresImage.EncodeEntries(list.OrderBy(x => x).ToList());
            info.Add((entries.Count, e.Count)); entries.AddRange(e);
        }
        var rlt = new MemoryStream();
        void R32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); rlt.Write(b); }
        rlt.Write("_RLT"u8); R32((uint)rltPos); R32((uint)img.Sections.Count); R32(0);
        for (int s = 0; s < img.Sections.Count; s++)
        {
            var sec = img.Sections[s];
            uint p = s == 0 ? 0 : gpu ? sec.Position + (uint)delta : (uint)cpuEndNew;
            uint size = s == 0 ? (uint)cpuEndNew : sec.Size;
            R32(0); R32(0); R32(p); R32(size); R32((uint)info[s].First); R32((uint)info[s].Count);
        }
        foreach (var (pos, sc, oc, pc) in entries) { R32(pos); rlt.WriteByte((byte)sc); rlt.WriteByte((byte)(sc >> 8)); rlt.WriteByte(oc); rlt.WriteByte(pc); }
        var final = new byte[rltPos + rlt.Length];
        outFile.CopyTo(final, 0);
        rlt.ToArray().CopyTo(final, rltPos);
        PutU32(final, 24, (uint)rltPos);
        PutU32(final, 28, (uint)final.Length);
        return final;
    }

    /// The file name the header gives (e.g. "Npc_Hylia_WU_Zelda_Child.Player_Zelda_Child", "Zelda__Child_01_Animation.anim").
    public static string? FileName(byte[] plainBfres)
    {
        var img = new BfresImage(plainBfres);
        return img.InlineString(img.U64(0x20));
    }

    static void PutU32(byte[] a, int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(o), v);
    static void PutU64(byte[] a, int o, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(a.AsSpan(o), v);
}
