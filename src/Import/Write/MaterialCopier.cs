namespace OotModStudio.Import.Write;

/// Deep-copies a template material (FMAT v10) so a new shape can use it with its own textures.
/// The material's own data blocks (texture name/view arrays, sampler runtime storage, render-info and shader-param
/// tables, shader info, slot arrays...) are found by following the relocation table's pointers from the FMAT struct;
/// a block runs from one pointer target to the next. Blocks also reachable from another material (shared
/// dictionaries) or from the model's shader-assign table, and strings, stay shared, as the game's toolchain does.
internal sealed class MaterialCopier
{
    readonly BfresImage _img;
    readonly int _fmdl;
    readonly int[] _targets;           // sorted distinct pointer targets in the CPU region
    readonly HashSet<int> _shared = [];
    readonly int _strStart, _cpuEnd;

    public MaterialCopier(BfresImage img, int fmdl, Func<int, int> albedoSlot)
    {
        _img = img; _fmdl = fmdl;
        _cpuEnd = img.CpuEnd;
        _strStart = img.FirstBlock;
        _targets = img.Pointers.Where(p => p.Value == 0).Select(p => img.Ptr(p.Key)).Where(x => x > 0 && x < _cpuEnd).Distinct().OrderBy(x => x).ToArray();
        // blocks reachable from the model-level shader assign table or from more than one material are shared
        var count = new Dictionary<int, int>();
        int mats = img.Ptr(fmdl + 56), n = img.U16(fmdl + 108);
        var sa = Reach(img.Ptr(fmdl + 72), 0, null);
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

    /// Writes the material's own blocks into the chunk and returns the FMAT struct (176 bytes) with its pointer slots.
    /// <paramref name="textures"/>: texture slot index → new texture name (every slot not listed keeps its texture).
    /// <paramref name="paramValues"/>: shader parameter name → raw value, written into the copy's parameter data
    /// (<paramref name="paramLayout"/> gives the template material's parameter data and each parameter's offset in it).
    /// <paramref name="sidesSlot"/>: the word among its render settings that says which sides are drawn; the copy says both.
    /// The setting is the graphics state's, not the shader's: the game has materials with one shader and the same options
    /// where one draws the front and the other both sides (the glass of two Poes).
    public (byte[] Fmat, List<(int Off, Func<int> Target, int Sec)> Ptrs) Copy(ChunkWriter w, int material, string name, IReadOnlyDictionary<int, string> textures,
        IReadOnlyDictionary<string, byte[]> paramValues, (byte[] Data, Dictionary<string, int> Offsets)? paramLayout, Func<string, Func<int>> str, List<string> warnings, int sidesSlot = -1)
    {
        int fa = _img.Ptr(_fmdl + 56) + material * 176;
        var owned = Reach(fa, 176, _shared);
        // the texture-name array and the runtime arrays are always private to the copy
        foreach (int off in new[] { 24, 32, 40, 128, 144, 152 })
        {
            int t = _img.Ptr(fa + off);
            if (t > 0 && t < _strStart) owned.Add(BlockOf(t));
        }
        int words = sidesSlot >= 0 ? _img.Ptr(fa + 64) : 0;
        if (words > 0 && words < _strStart && words + sidesSlot * 8 < BlockEnd(BlockOf(words))) owned.Add(BlockOf(words)); else words = 0;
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
            return map.TryGetValue(b, out var nb) && t < BlockEnd(b) ? nb + (t - b) : t;
        }
        foreach (var b in map.Keys)
        {
            int e = BlockEnd(b);
            foreach (var kv in SlotsIn(b, e))
            {
                int slot = map[b] + (kv.Key - b);
                int t = kv.Value == 0 ? Remap(_img.Ptr(kv.Key)) : _img.Ptr(kv.Key);
                w.PatchU64(slot, (ulong)t);
                w.Pointers.Add((slot, kv.Value));
            }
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
        if (words > 0)
        {
            int slot = Remap(words) + sidesSlot * 8;
            w.Pointers.RemoveAll(p => p.Pos == slot);
            w.DeferAt(slot, str("both"));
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
