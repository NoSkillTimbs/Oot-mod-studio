using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Import.Write;

/// Deep-copies a template material (FMAT v10) so a new shape can use it with its own textures.
/// The material's own data blocks (texture name/view arrays, sampler runtime storage, render-info and shader-param
/// tables, shader info, slot arrays...) are found by following the relocation table's pointers from the FMAT struct;
/// a block runs from one pointer target to the next. Blocks also reachable from another material (shared
/// dictionaries) or from the model's shader-assign table, and strings, stay shared, as the game's toolchain does.
/// A material lent by another model's file brings all its blocks and strings along; only the shader-assign table is the
/// target's (every character file of the game has exactly one), so what the material sets is numbered as it is there.
internal sealed class MaterialCopier
{
    readonly BfresImage _img;
    readonly int _fmdl;
    readonly int[] _targets;           // sorted distinct pointer targets in the CPU region
    readonly HashSet<int> _shared = [];
    readonly int _strStart, _cpuEnd;
    readonly HashSet<int> _table;      // the blocks of the model's shader-assign table
    readonly BfresBuilder.Template _from, _to;

    public MaterialCopier(BfresBuilder.Template from, BfresBuilder.Template to)
    {
        var (img, fmdl) = (from.Img, from.Fmdl);
        (_from, _to) = (from, to);
        _img = img; _fmdl = fmdl;
        _cpuEnd = img.CpuEnd;
        _strStart = img.FirstBlock;
        _targets = img.Pointers.Where(p => p.Value == 0).Select(p => img.Ptr(p.Key)).Where(x => x > 0 && x < _cpuEnd).Distinct().OrderBy(x => x).ToArray();
        // blocks reachable from the model-level shader assign table or from more than one material are shared
        var count = new Dictionary<int, int>();
        int mats = img.Ptr(fmdl + 56), n = img.U16(fmdl + 108);
        var sa = _table = Reach(img.Ptr(fmdl + 72), 0, null);
        if (from != to) return;
        for (int m = 0; m < n; m++) foreach (var b in Reach(mats + m * 176, 176, sa)) count[b] = count.GetValueOrDefault(b) + 1;
        foreach (var b in sa) _shared.Add(b);
        foreach (var kv in count) if (kv.Value > 1) _shared.Add(kv.Key);
    }

    int BlockEnd(int start)
    {
        int i = Array.BinarySearch(_targets, start);
        if (i < 0) i = ~i; else i++;
        return i < _targets.Length ? Math.Min(_targets[i], _strStart) : _strStart;
    }

    int BlockOf(int target)
    {
        int i = Array.BinarySearch(_targets, target);
        return i >= 0 ? _targets[i] : (~i > 0 ? _targets[~i - 1] : target);
    }

    IEnumerable<KeyValuePair<int, int>> SlotsIn(int s, int e) => _img.Pointers.Where(p => p.Key >= s && p.Key < e);

    /// Blocks reachable from [root, root+size) (size 0 = the block starting at root).
    HashSet<int> Reach(int root, int size, HashSet<int>? stop)
    {
        var seen = new HashSet<int>();
        var queue = new Queue<(int Start, int End)>();
        if (root <= 0) return seen;
        if (size == 0) { int b = BlockOf(root); seen.Add(b); queue.Enqueue((b, BlockEnd(b))); }
        else queue.Enqueue((root, root + size));
        while (queue.Count > 0)
        {
            var (s, e) = queue.Dequeue();
            foreach (var kv in SlotsIn(s, e))
            {
                if (kv.Value != 0) continue;
                int t = _img.Ptr(kv.Key);
                if (t <= 0 || t >= _strStart) continue;          // strings and anything past the CPU structures
                int b = BlockOf(t);
                if (stop != null && stop.Contains(b)) continue;
                if (seen.Add(b)) queue.Enqueue((b, BlockEnd(b)));
            }
        }
        return seen;
    }

    /// How a material's vertex attributes, samplers and shader options are numbered in another file's shader-assign table: first
    /// each one it sets, in its own order, by its place in the table, then for each place in the table which of them it is
    /// (none: the shader's default). Null when that table lacks one of them, or lists other render settings or parameters.
    public static (byte[] Attribs, byte[] Samplers, byte[] Options)? Renumber(BfresBuilder.Template from, int material, BfresBuilder.Template to)
    {
        var (a, b) = (from.Res.Models[0].Materials[material].ShaderAssign, to.Res.Models[0].Materials[0].ShaderAssign);
        if (a == null || b == null || a.ShaderArchiveName != b.ShaderArchiveName || a.ShadingModelName != b.ShadingModelName) return null;
        if (from.ParamLayout(material) is not { } pa || to.ParamLayout(0) is not { } pb || pa.Data.Length != pb.Data.Length || !pa.Offsets.SequenceEqual(pb.Offsets)) return null;
        if (!from.Res.Models[0].Materials[material].RenderInfos.Select(r => r.Name).SequenceEqual(to.Res.Models[0].Materials[0].RenderInfos.Select(r => r.Name))) return null;
        var img = from.Img; int info = img.Ptr(img.Ptr(from.Fmdl + 56) + material * 176 + 16);
        byte[]? Of(int slot, int set, ResDict mine, ResDict theirs, int width)
        {
            int table = img.Ptr(info + slot);   // none: numbered as in its own table
            var places = Enumerable.Range(0, theirs.Count).ToDictionary(theirs.GetKey, i => i);
            var r = new byte[(set + theirs.Count) * width]; Array.Fill(r, (byte)0xFF);
            void Put(int at, int v) { r[at * width] = (byte)v; if (width == 2) r[at * width + 1] = (byte)(v >> 8); }
            for (int i = 0; i < set; i++)
            {
                if (!places.TryGetValue(mine.GetKey(table == 0 ? i : width == 1 ? img.Data[table + i] : img.U16(table + i * 2)), out int place)) return null;
                Put(i, place); Put(set + place, i);
            }
            return r;
        }
        return Of(16, img.Data[info + 68], a.AttribAssignDict, b.AttribAssignDict, 1) is { } at && Of(32, img.Data[info + 69], a.SamplerAssignDict, b.SamplerAssignDict, 1) is { } sm
            && Of(56, img.U16(info + 72), a.ShaderOptionDict, b.ShaderOptionDict, 2) is { } op ? (at, sm, op) : null;
    }

    /// Writes the material's own blocks into the chunk and returns the FMAT struct (176 bytes) with its pointer slots.
    /// <paramref name="textures"/>: texture slot index → new texture name (every slot not listed keeps its texture).
    /// <paramref name="paramValues"/>: shader parameter name → raw value, written into the copy's parameter data
    /// (<paramref name="paramLayout"/> gives the template material's parameter data and each parameter's offset in it).
    /// Render settings and shader options are always the source's: the game's shaders are made for the combinations it has.
    public (byte[] Fmat, List<(int Off, Func<int> Target, int Sec)> Ptrs) Copy(ChunkWriter w, int material, string name, IReadOnlyDictionary<int, string> textures,
        IReadOnlyDictionary<string, byte[]> paramValues, (byte[] Data, Dictionary<string, int> Offsets)? paramLayout, Func<string, Func<int>> str, List<string> warnings)
    {
        int fa = _img.Ptr(_fmdl + 56) + material * 176;
        bool lent = _from != _to;
        var owned = Reach(fa, 176, lent ? _table : _shared);
        // the texture-name array and the runtime arrays are always private to the copy
        foreach (int off in new[] { 24, 32, 40, 128, 144, 152 })
        {
            int t = _img.Ptr(fa + off);
            if (t > 0 && t < _strStart) owned.Add(BlockOf(t));
        }
        var map = new Dictionary<int, int>();
        foreach (var b in owned.OrderBy(x => x))
        {
            w.Align(8);
            map[b] = w.Position;
            w.Bytes(_img.Data.AsSpan(b, BlockEnd(b) - b));
        }
        int Remap(int t)
        {
            if (t <= 0) return t;
            int b = BlockOf(t);
            if (map.TryGetValue(b, out var nb) && t < BlockEnd(b)) return nb + (t - b);
            // (everything of a lent one comes along but the table, which is put right below)
            return !lent || t == _img.Ptr(_fmdl + 72) ? t : throw new InvalidOperationException($"Material {name}: a part of it stayed behind in its own file.");
        }
        foreach (var b in map.Keys)
        {
            int e = BlockEnd(b);
            foreach (var kv in SlotsIn(b, e))
            {
                int slot = map[b] + (kv.Key - b);
                if (lent && kv.Value == 0 && _img.Ptr(kv.Key) >= _strStart)
                {
                    // (a new texture's name is put in below, once: a slot listed twice would be relocated twice)
                    if (kv.Key - _img.Ptr(fa + 32) is var at && !(at >= 0 && at % 8 == 0 && textures.ContainsKey(at / 8))) w.DeferAt(slot, str(_img.InlineString(_img.U64(kv.Key))!));
                    continue;
                }
                int t = kv.Value == 0 ? Remap(_img.Ptr(kv.Key)) : _img.Ptr(kv.Key);
                w.PatchU64(slot, (ulong)t);
                w.Pointers.Add((slot, kv.Value));
            }
        }
        if (lent)
        {
            int info = Remap(_img.Ptr(fa + 16));
            var (attribs, samplers, options) = Renumber(_from, material, _to) ?? throw new InvalidOperationException($"Material {name}: the model's file can't hold it.");
            void Point(int slot, int target) { w.Pointers.RemoveAll(p => p.Pos == info + slot); w.PatchU64(info + slot, (ulong)target); w.Pointers.Add((info + slot, 0)); }
            Point(0, _to.Img.Ptr(_to.Fmdl + 72));
            foreach (var (slot, table) in new[] { (16, attribs), (32, samplers), (56, options) }) { w.Align(8); Point(slot, w.Position); w.Bytes(table); }
            w.Align(8);
        }
        if (textures.Count > 0)
        {
            int texNames = Remap(_img.Ptr(fa + 32));
            foreach (var (index, tex) in textures)
            {
                int slot = texNames + index * 8;
                w.Pointers.RemoveAll(p => p.Pos == slot);
                w.DeferAt(slot, str(tex));
            }
        }
        if (paramValues.Count > 0 && paramLayout is { } pl && pl.Data.Length >= 8)
        {
            // the parameter data block: the owned block holding the template material's parameter bytes
            int at = -1;
            foreach (var b in owned)
            {
                int e = BlockEnd(b);
                var span = _img.Data.AsSpan(b, e - b);
                int i = span.IndexOf(pl.Data);
                if (i >= 0) { at = map[b] + i; break; }
            }
            if (at < 0) warnings.Add($"Material {name}: its colour parameters couldn't be located; it keeps the borrowed material's.");
            else
                foreach (var (pn, val) in paramValues)
                    if (pl.Offsets.TryGetValue(pn, out int off) && off + val.Length <= pl.Data.Length) w.Write(at + off, val);
        }
        var fmat = _img.Data.AsSpan(fa, 176).ToArray();
        var ptrs = new List<(int, Func<int>, int)>();
        foreach (var kv in SlotsIn(fa, fa + 176))
        {
            int off = kv.Key - fa;
            if (off == 8) { ptrs.Add((off, str(name), 0)); continue; }
            int t = kv.Value == 0 ? Remap(_img.Ptr(kv.Key)) : _img.Ptr(kv.Key);
            ptrs.Add((off, () => t, kv.Value));
        }
        if (!ptrs.Any(x => x.Item1 == 8)) ptrs.Add((8, str(name), 0));   // names stored as external ids get an inline one
        return (fmat, ptrs);
    }
}
