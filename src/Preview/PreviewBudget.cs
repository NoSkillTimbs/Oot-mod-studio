namespace OotModStudio.Preview;

/// How much the 3D previews may keep, by the machine's memory: one budget for every decoded texture library
/// (<see cref="Textures.TextureBudget"/>), one for the loaded models (<see cref="PreviewModelCache"/>), and whether the
/// light 3D mode (no MSAA, textures at most 1024 px, 30 fps) suits the machine on its own.
public static class PreviewBudget
{
    const long MB = 1024L * 1024;

    /// Physical memory the runtime can use (bytes); 8 GB when it can't be read.
    public static long Ram
    {
        get
        {
            long r = 0;
            try { r = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes; } catch (Exception) { }
            return r > 0 ? r : 8L * 1024 * MB;
        }
    }

    /// Decoded preview textures, all libraries together: RAM/16, at least 128 MB, at most 512 MB.
    public static long TextureBytesFor(long ram) => Math.Clamp(ram / 16, 128 * MB, 512 * MB);

    /// Loaded preview models: RAM/32, at least 64 MB, at most 256 MB.
    public static long ModelBytesFor(long ram) => Math.Clamp(ram / 32, 64 * MB, 256 * MB);

    public static long TextureBytes => TextureBytesFor(Ram);
    public static long ModelBytes => ModelBytesFor(Ram);

    /// Below this much memory the light 3D mode is on unless the setting says otherwise.
    public const long LightBelowRam = 8L * 1024 * MB - 512 * MB;   // "8 GB" machines report a little under 8 GB

    /// The longest side a texture keeps in light 3D mode.
    public const int LightMaxTextureSize = 1024;

    /// Light 3D on its own: little memory, or a GPU that counts as weak (see <see cref="WeakGpu"/>).
    public static bool LightByDefault(long ram, string? glRenderer) => ram < LightBelowRam || WeakGpu(glRenderer);

    /// Integrated or software GPUs: Intel HD/UHD/Iris (not Arc), APU integrated graphics (the Vega iGPUs and the driver's generic "Graphics" names), Mesa's
    /// llvmpipe/softpipe, Microsoft's Basic Render Driver and remote/virtual adapters.
    public static bool WeakGpu(string? renderer)
    {
        if (string.IsNullOrWhiteSpace(renderer)) return false;
        string r = renderer.ToLowerInvariant();
        if (r.Contains("llvmpipe") || r.Contains("softpipe") || r.Contains("swiftshader") || r.Contains("basic render") || r.Contains("gdi generic") || r.Contains("virtualbox") || r.Contains("vmware") || r.Contains("parallels") || r.Contains("remote")) return true;
        if (r.Contains("intel") && !r.Contains("arc")) return true;
        if (r.Contains("radeon(tm) graphics") || r.Contains("radeon graphics") || r.Contains("vega 3") || r.Contains("vega 6") || r.Contains("vega 8") || r.Contains("vega 10") || r.Contains("vega 11")) return true;
        return false;
    }
}

/// Loaded preview models kept for reuse, least recently shown dropped first, bounded by their size in bytes (the
/// arrays they hold) rather than by count: a Link model is 40+ MB, a butterfly a few hundred KB. The newest entry
/// is never dropped, even when it alone is over the budget. UI thread only.
public sealed class PreviewModelCache
{
    readonly Dictionary<string, LinkedListNode<(string Key, PreviewModel Model, long Bytes)>> _map = new(StringComparer.Ordinal);
    readonly LinkedList<(string Key, PreviewModel Model, long Bytes)> _lru = new();   // most recent first

    public PreviewModelCache(long capacityBytes) { Capacity = capacityBytes; }

    public long Capacity { get; set; }
    public long Bytes { get; private set; }
    public int Count => _map.Count;

    public bool TryGet(string key, out PreviewModel model)
    {
        if (_map.TryGetValue(key, out var node))
        {
            _lru.Remove(node); _lru.AddFirst(node);
            model = node.Value.Model;
            return true;
        }
        model = null!;
        return false;
    }

    public void Add(string key, PreviewModel model)
    {
        Remove(key);
        long bytes = SizeOf(model);
        _map[key] = _lru.AddFirst((key, model, bytes));
        Bytes += bytes;
        while (Bytes > Capacity && _lru.Last is { } last && last != _lru.First) Remove(last.Value.Key);
    }

    public void Remove(string key)
    {
        if (!_map.Remove(key, out var node)) return;
        _lru.Remove(node);
        Bytes -= node.Value.Bytes;
    }

    public void Clear() { _map.Clear(); _lru.Clear(); Bytes = 0; }

    /// The bytes a model's arrays take (vertices, indices, skinning), plus a little per bone and material.
    public static long SizeOf(PreviewModel m)
    {
        long b = 0;
        foreach (var x in m.Meshes)
        {
            b += x.Positions.LongLength * 12 + x.Normals.LongLength * 12 + x.Uv0.LongLength * 8 + x.Indices.LongLength * 4 + x.Bones.LongLength * 4 + x.Weights.LongLength * 4 + 256;
            for (int l = 1; l < x.Lods.Length; l++) b += x.Lods[l].LongLength * 4;   // [0] is Indices
            if (x.Colours != null) b += x.Colours.LongLength * 16;
        }
        return b + m.Bones.Count * 256L + m.Materials.Count * 512L;
    }
}
