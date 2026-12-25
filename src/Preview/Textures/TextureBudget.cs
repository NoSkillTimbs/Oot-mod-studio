namespace OotModStudio.Preview.Textures;

/// One memory budget for decoded textures shared by every <see cref="TextureLibrary"/> in the process (the window's
/// libraries per scope, the import's game textures, the animation import window, portraits): the least recently used
/// texture of any library goes first once their RGBA together passes <see cref="Capacity"/>. It replaces separate caps
/// that added up to gigabytes (512 MB × 4 scopes, 1.5 GB per library by default, 384 MB for imports).
/// <see cref="Shared"/> is sized by the machine's memory: clamp(RAM/16, 128 MB, 512 MB) (<see cref="PreviewBudget"/>).
public sealed class TextureBudget
{
    public static TextureBudget Shared { get; } = new(Workspace.MemoryPlan.Here.PreviewTextures);

    internal sealed class Entry(TextureLibrary owner, DecodedTexture texture)
    {
        public TextureLibrary Owner { get; } = owner;
        public DecodedTexture Texture { get; } = texture;
    }

    /// Guards the budget and the caches of every library that uses it (cache operations only; decoding runs outside).
    internal readonly object Lock = new();
    /// Every cached texture of every library, most recently used first.
    internal readonly LinkedList<Entry> Lru = new();
    internal long UsedBytes;
    long _cap;

    public TextureBudget(long capacityBytes) { _cap = Math.Max(0, capacityBytes); }

    public long Capacity
    {
        get { lock (Lock) return _cap; }
        set { lock (Lock) { _cap = Math.Max(0, value); TrimLocked(null); } }
    }

    /// Decoded RGBA bytes held by all libraries together.
    public long Bytes { get { lock (Lock) return UsedBytes; } }
    public int Count { get { lock (Lock) return Lru.Count; } }

    /// Drops least recently used textures (any library's) until the total fits; <paramref name="keep"/> (the texture
    /// just added) is never dropped, even when it alone is over the budget. Caller holds <see cref="Lock"/>.
    internal void TrimLocked(LinkedListNode<Entry>? keep)
    {
        while (UsedBytes > _cap && Lru.Last is { } last && last != keep) last.Value.Owner.EvictLocked(last);
    }
}
