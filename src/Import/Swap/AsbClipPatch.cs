using System.Buffers.Binary;
using System.Text;
using OotModStudio.Schedule;

namespace OotModStudio.Import.Swap;

/// The smallest edit of a sequence file (AS/….root.asb) a swap needs: skeletal-animation nodes that name one clip
/// are pointed at another clip name, and the file can get a new name. The new names are appended to the string pool,
/// which the game's files keep at the very end (header 0x3C offset, 0x60 size); only the header and the nodes' clip
/// parameter (the value word of parameter 0, at the node body + 4) change. Everything else stays byte for byte.
public static class AsbClipPatch
{
    public sealed record Result(byte[] Data, int NodesChanged, IReadOnlyDictionary<string, int> ByClip);

    public static Result Apply(byte[] asb, IReadOnlyDictionary<string, string> clipMap, string? newName = null)
    {
        var f = AsbFile.Parse(asb);
        uint pool = U32(asb, 0x3C), size = U32(asb, 0x60);
        if (pool + size != asb.Length) throw new NotSupportedException($"The string pool isn't at the end of the file (0x{pool:X} + 0x{size:X} of 0x{asb.Length:X}); this file can't be patched in place.");

        var tail = new MemoryStream();
        var offsets = new Dictionary<string, uint>(StringComparer.Ordinal);
        uint Offset(string s)
        {
            if (offsets.TryGetValue(s, out var o)) return o;
            int existing = Find(asb, (int)pool, (int)size, s);
            o = existing >= 0 ? (uint)existing : size + (uint)tail.Length;
            if (existing < 0) { tail.Write(Encoding.UTF8.GetBytes(s)); tail.WriteByte(0); }
            return offsets[s] = o;
        }

        var outData = new byte[asb.Length];
        asb.CopyTo(outData, 0);
        var byClip = new Dictionary<string, int>(StringComparer.Ordinal);
        int changed = 0;
        foreach (var n in f.Nodes)
        {
            if (n.Type != AsbNodeType.SkeletalAnimation || n.Animation is not { } clip || !clipMap.TryGetValue(clip, out var to) || to == clip) continue;
            int at = (int)n.BodyOffset + 4;
            if (n.Params.Length < 2 || U32(asb, at) != n.Params[1]) throw new InvalidDataException($"Node {n.Index}: its clip name isn't where it was expected");
            BinaryPrimitives.WriteUInt32LittleEndian(outData.AsSpan(at), Offset(to));
            byClip[clip] = byClip.GetValueOrDefault(clip) + 1;
            changed++;
        }
        if (newName != null) BinaryPrimitives.WriteUInt32LittleEndian(outData.AsSpan(8), Offset(newName));
        BinaryPrimitives.WriteUInt32LittleEndian(outData.AsSpan(0x60), size + (uint)tail.Length);
        var res = new byte[outData.Length + tail.Length];
        outData.CopyTo(res, 0);
        tail.ToArray().CopyTo(res, outData.Length);
        return new Result(res, changed, byClip);
    }

    /// Offset within the pool of a whole string equal to <paramref name="s"/>, or -1.
    static int Find(byte[] d, int pool, int size, string s)
    {
        var pat = Encoding.UTF8.GetBytes(s);
        var span = d.AsSpan(pool, size);
        int from = 0;
        while (from < span.Length)
        {
            int k = span[from..].IndexOf(pat);
            if (k < 0) return -1;
            int at = from + k;
            if ((at == 0 || span[at - 1] == 0) && at + pat.Length < span.Length && span[at + pat.Length] == 0) return at;
            from = at + 1;
        }
        return -1;
    }

    static uint U32(byte[] d, int o) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o));
}
