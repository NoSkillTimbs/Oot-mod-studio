using System.Collections.Concurrent;
using Syroot.NintenTools.NSW.Bfres;
using Syroot.NintenTools.NSW.Bntx;

namespace OotModStudio.Preview.Textures;

/// Texture source backed by romfs Tex/&lt;name&gt;.bntx.zs files plus textures embedded in loaded BFRES files.
/// Decodes on demand, de-duplicates concurrent requests for the same name, and keeps decoded textures in an LRU cache
/// bounded by bytes: one budget shared with every other library (<see cref="TextureBudget.Shared"/>), and optionally a
/// cap of its own within it. Decoded textures are also kept on disk between sessions when the app turned that on
/// (<see cref="TextureDiskCache"/>). Embedded textures take priority over romfs ones. All members are thread-safe.
public sealed class TextureLibrary : ITextureSource
{
    /// No cap of the library's own: only the shared budget bounds it.
    public const long DefaultMemoryCap = long.MaxValue;

    readonly Func<string, byte[]?> _readRomfsFile;
    readonly Func<byte[], string, byte[]>? _decompress;
    readonly TextureBudget _budget;
    readonly Dictionary<string, LinkedListNode<TextureBudget.Entry>> _cache = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, Lazy<DecodedTexture?>> _inflight = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, string> _errors = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, Texture> _embedded = new(StringComparer.Ordinal);
    long _bytes;
    long _cap;
    int _maxSize;

    /// <param name="readRomfsFile">Returns the raw bytes of a romfs-relative path (e.g. "Tex/X.bntx.zs"), or null if missing.</param>
    /// <param name="decompress">Optional decompressor for zstd frames that need a dictionary: (compressed, romfsPath) -> plain.</param>
    /// <param name="memoryCapBytes">Upper bound for this library's decoded RGBA, within the shared budget.</param>
    /// <param name="budget">The budget it shares (default <see cref="TextureBudget.Shared"/>).</param>
    public TextureLibrary(Func<string, byte[]?> readRomfsFile, Func<byte[], string, byte[]>? decompress = null, long memoryCapBytes = DefaultMemoryCap, TextureBudget? budget = null)
    {
        _readRomfsFile = readRomfsFile ?? throw new ArgumentNullException(nameof(readRomfsFile));
        _decompress = decompress;
        _cap = Math.Max(0, memoryCapBytes);
        _budget = budget ?? TextureBudget.Shared;
    }

    /// Raised (on the decoding thread) when a texture fails to load: (name, reason).
    public event Action<string, string>? TextureFailed;

    /// This library's own cap (within the shared budget).
    public long MemoryCapBytes
    {
        get { lock (_budget.Lock) return _cap; }
        set { lock (_budget.Lock) { _cap = Math.Max(0, value); TrimOwnLocked(null); } }
    }

    /// The budget this library shares with the others.
    public TextureBudget Budget => _budget;

    /// Decoded RGBA bytes this library holds.
    public long DecodedBytes { get { lock (_budget.Lock) return _bytes; } }

    public int CachedCount { get { lock (_budget.Lock) return _cache.Count; } }

    /// The longest side a texture keeps (0 = as stored): the light 3D mode halves bigger ones until they fit.
    /// Changing it drops what is cached. Only for previews: exports read their own libraries at full size.
    public int MaxSize
    {
        get => _maxSize;
        set { if (_maxSize == value) return; _maxSize = Math.Max(0, value); Clear(); }
    }

    /// Tests: makes the texture for a name instead of reading and decoding a file.
    internal Func<string, DecodedTexture?>? DecodeForTests { get; init; }

    /// Whether decoded textures are read from and written to <see cref="TextureDiskCache"/> (when it is on).
    public bool UseDiskCache { get; set; } = true;

    /// Why the last attempt to load this texture failed, or null.
    public string? GetError(string textureName) => _errors.TryGetValue(textureName, out var e) ? e : null;

    /// Says what a romfs path's file is now, without reading it (its place, time and size; "" when only the game has it).
    /// Set for places that can change while the app runs (a mod, the load order): <see cref="Freshen"/> needs it.
    public Func<string, string>? StampOf { get; init; }

    readonly ConcurrentDictionary<string, string> _stamps = new(StringComparer.Ordinal);   // as each texture's file was when it was read

    string Stamp(string name) => StampOf!("Tex/" + name + ".bntx.zs") + "|" + StampOf("Tex/" + name + ".bntx");

    /// Forgets the textures (and remembered failures) whose file is not the one they were read from, so the next
    /// <see cref="Get"/> reads it. Returns what each name's file is now. Reads no texture; any thread.
    public Dictionary<string, string> Freshen(IEnumerable<string> names)
    {
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        if (StampOf == null) return res;
        foreach (var n in names)
        {
            if (string.IsNullOrEmpty(n) || res.ContainsKey(n)) continue;
            string now = Stamp(n);
            res[n] = now;
            // (a texture still being read while its file changes is kept without a stamp of its own: forgotten here next time)
            if (_stamps.TryGetValue(n, out var was) && was == now) continue;
            _stamps.TryRemove(n, out _);
            _errors.TryRemove(n, out _);
            lock (_budget.Lock) if (_cache.TryGetValue(n, out var node)) EvictLocked(node);
        }
        return res;
    }

    /// Returns the decoded texture, or null if it is missing or cannot be decoded (see <see cref="GetError"/>). Never throws.
    public DecodedTexture? Get(string textureName)
    {
        if (string.IsNullOrEmpty(textureName)) return null;
        if (TryCached(textureName, out var hit)) return hit;
        if (_errors.ContainsKey(textureName)) return null;
        var lazy = _inflight.GetOrAdd(textureName, n => new Lazy<DecodedTexture?>(() => LoadAndCache(n), LazyThreadSafetyMode.ExecutionAndPublication));
        try { return lazy.Value; }
        finally { _inflight.TryRemove(new KeyValuePair<string, Lazy<DecodedTexture?>>(textureName, lazy)); }
    }

    /// Decodes the given textures in the background (cached ones are skipped). Two at a time: each decoder is parallel
    /// inside already and reads go through one file lock, so more threads bought nothing (1, 2, 4 and 15 measured alike)
    /// and only took the CPU from the window.
    public Task PrefetchAsync(IEnumerable<string> names, CancellationToken cancellationToken = default)
    {
        var list = names.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal).ToArray();
        return Task.Run(() => Parallel.ForEach(list,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Min(2, Environment.ProcessorCount) },
            n => Get(n)), cancellationToken);
    }

    /// Drops all decoded textures and remembered errors (embedded registrations are kept).
    public void Clear()
    {
        lock (_budget.Lock)
        {
            foreach (var node in _cache.Values) { _budget.Lru.Remove(node); _budget.UsedBytes -= node.Value.Texture.Rgba.LongLength; }
            _cache.Clear(); _bytes = 0;
        }
        _errors.Clear(); _stamps.Clear();
    }

    // ------------------------------------------------------------------

    /// Removes one of this library's textures from its cache and the budget. Caller holds the budget's lock.
    internal void EvictLocked(LinkedListNode<TextureBudget.Entry> node)
    {
        _budget.Lru.Remove(node);
        long n = node.Value.Texture.Rgba.LongLength;
        _budget.UsedBytes -= n;
        if (_cache.TryGetValue(node.Value.Texture.Name, out var mine) && mine == node) { _cache.Remove(node.Value.Texture.Name); _bytes -= n; }
    }

    // this library's own cap: its least recently used textures go first (the budget's list holds every library's)
    void TrimOwnLocked(LinkedListNode<TextureBudget.Entry>? keep)
    {
        for (var node = _budget.Lru.Last; _bytes > _cap && node != null;)
        {
            var prev = node.Previous;
            if (node != keep && ReferenceEquals(node.Value.Owner, this)) EvictLocked(node);
            node = prev;
        }
    }

    bool TryCached(string name, out DecodedTexture? tex)
    {
        tex = null;
        if (string.IsNullOrEmpty(name)) return false;
        lock (_budget.Lock)
        {
            if (_cache.TryGetValue(name, out var node))
            {
                _budget.Lru.Remove(node); _budget.Lru.AddFirst(node);
                tex = node.Value.Texture;
                return true;
            }
        }
        return false;
    }

    DecodedTexture? LoadAndCache(string name)
    {
        if (TryCached(name, out var hit)) return hit;
        string? error;
        DecodedTexture? tex;
        if (StampOf != null) _stamps[name] = Stamp(name);   // before it is read: a change meanwhile is noticed
        try { tex = Load(name, out error); }
        catch (Exception ex) { tex = null; error = $"{ex.GetType().Name}: {ex.Message}"; }
        if (tex == null)
        {
            error ??= "unknown error";
            _errors[name] = error;
            try { TextureFailed?.Invoke(name, error); } catch { /* listener errors must not break decoding */ }
            return null;
        }
        if (tex.Name != name) tex = tex with { Name = name };
        if (_maxSize > 0) tex = Fit(tex, _maxSize);
        lock (_budget.Lock)
        {
            if (_cache.TryGetValue(name, out var existing)) return existing.Value.Texture;
            var node = _budget.Lru.AddFirst(new TextureBudget.Entry(this, tex));
            _cache[name] = node;
            _bytes += tex.Rgba.LongLength;
            _budget.UsedBytes += tex.Rgba.LongLength;
            TrimOwnLocked(node);
            _budget.TrimLocked(node);
        }
        return tex;
    }

    DecodedTexture? Load(string name, out string? error)
    {
        if (DecodeForTests is { } make) { error = null; return make(name); }
        if (_embedded.TryGetValue(name, out var emb))
            return TextureDecoder.Decode(emb, out error);

        string path = "Tex/" + name + ".bntx.zs";
        byte[]? raw = _readRomfsFile(path);
        if (raw == null) { path = "Tex/" + name + ".bntx"; raw = _readRomfsFile(path); }
        if (raw == null) { error = $"not found: Tex/{name}.bntx.zs"; return null; }

        // decoded before (this session or an earlier one) from the same bytes: read back instead of decoding again
        string? key = UseDiskCache && TextureDiskCache.Folder != null ? TextureDiskCache.Key(name, raw) : null;
        if (key != null && TextureDiskCache.TryRead(key, name) is { } stored) { error = null; return stored; }

        byte[] plain;
        if (TextureDecoder.IsBntx(raw)) plain = raw;
        else if (!TryDecompress(raw, path, out plain, out error)) return null;
        if (!TextureDecoder.IsBntx(plain)) { error = $"{path} is not a BNTX file"; return null; }

        var bntx = TextureDecoder.ParseBntx(plain);
        if (bntx.Textures.Count == 0) { error = $"{path} contains no textures"; return null; }
        var tex = bntx.Textures.FirstOrDefault(t => t.Name == name) ?? bntx.Textures[0];
        var decoded = TextureDecoder.Decode(tex, out error);
        if (decoded != null && key != null) TextureDiskCache.WriteSoon(key, decoded with { Name = name });
        return decoded;
    }

    bool TryDecompress(byte[] raw, string path, out byte[] plain, out string? error)
    {
        plain = [];
        error = null;
        if (raw.Length < 6 || BitConverter.ToUInt32(raw, 0) != 0xFD2FB528) { error = $"{path} is neither zstd nor BNTX"; return false; }
        bool needsDict = (raw[4] & 3) != 0;   // frame header descriptor: Dictionary_ID_flag
        if (needsDict)
        {
            if (_decompress == null) { error = $"{path} needs a zstd dictionary and no decompressor was supplied"; return false; }
            plain = _decompress(raw, path);
            return true;
        }
        plain = Containers.GameZstd.Dictionaryless.Decompress(raw);
        return true;
    }

    /// The texture halved (2×2 box average, alpha included) until its longest side is at most <paramref name="maxSize"/>.
    public static DecodedTexture Fit(DecodedTexture t, int maxSize)
    {
        if (maxSize <= 0) return t;
        int w = t.Width, h = t.Height;
        var px = t.Rgba;
        while (Math.Max(w, h) > maxSize && w > 1 && h > 1)
        {
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var o = new byte[nw * nh * 4];
            for (int y = 0; y < nh; y++)
            {
                int y0 = Math.Min(h - 1, 2 * y), y1 = Math.Min(h - 1, 2 * y + 1);
                for (int x = 0; x < nw; x++)
                {
                    int x0 = Math.Min(w - 1, 2 * x), x1 = Math.Min(w - 1, 2 * x + 1);
                    int a = (y0 * w + x0) * 4, b = (y0 * w + x1) * 4, c = (y1 * w + x0) * 4, d = (y1 * w + x1) * 4, q = (y * nw + x) * 4;
                    for (int k = 0; k < 4; k++) o[q + k] = (byte)((px[a + k] + px[b + k] + px[c + k] + px[d + k] + 2) >> 2);
                }
            }
            px = o; w = nw; h = nh;
        }
        return ReferenceEquals(px, t.Rgba) ? t : t with { Width = w, Height = h, Rgba = px };
    }
}
