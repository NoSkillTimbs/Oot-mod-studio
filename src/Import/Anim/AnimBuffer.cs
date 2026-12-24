using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Import.Anim;

/// Growable little-endian buffer with absolute positions. Records every relocated pointer slot (for the _RLT table)
/// and string references whose targets are only known once the string pool is laid out.
public sealed class AnimBuffer
{
    byte[] _b;
    int _len;
    public int Base { get; }
    /// Absolute positions of relocated pointer slots written so far.
    public readonly HashSet<int> Pointers = [];
    readonly List<(int Slot, string Text)> _strings = [];

    public AnimBuffer(int baseOffset, int capacity = 4096) { Base = baseOffset; _b = new byte[Math.Max(64, capacity)]; }

    public int Position => Base + _len;
    public int Length => _len;

    void Need(int extra)
    {
        if (_len + extra <= _b.Length) return;
        Array.Resize(ref _b, Math.Max(_b.Length * 2, _len + extra));
    }

    public void Align(int a) { int pad = (a - Position % a) % a; Zero(pad); }
    public void Zero(int n) { Need(n); _len += n; }
    public int Reserve(int n) { int at = Position; Zero(n); return at; }
    public void Bytes(ReadOnlySpan<byte> s) { Need(s.Length); s.CopyTo(_b.AsSpan(_len)); _len += s.Length; }
    public void U8(int v) { Need(1); _b[_len++] = (byte)v; }
    public void U16(int v) { Need(2); BinaryPrimitives.WriteUInt16LittleEndian(_b.AsSpan(_len), (ushort)v); _len += 2; }
    public void U32(uint v) { Need(4); BinaryPrimitives.WriteUInt32LittleEndian(_b.AsSpan(_len), v); _len += 4; }
    public void I32(int v) => U32((uint)v);
    public void F32(float v) => U32(BitConverter.SingleToUInt32Bits(v));

    Span<byte> At(int abs, int n)
    {
        int o = abs - Base;
        if (o < 0 || o + n > _len) throw new ArgumentOutOfRangeException(nameof(abs), $"{abs:X} is outside the written range");
        return _b.AsSpan(o, n);
    }

    public void BytesAt(int abs, ReadOnlySpan<byte> s) => s.CopyTo(At(abs, s.Length));
    public void U8At(int abs, byte v) => At(abs, 1)[0] = v;
    public void U16At(int abs, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(At(abs, 2), v);
    public void U32At(int abs, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(At(abs, 4), v);
    public void F32At(int abs, float v) => U32At(abs, BitConverter.SingleToUInt32Bits(v));
    public void U64At(int abs, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(At(abs, 8), v);

    /// A relocated pointer to an absolute target (0 = null, not relocated).
    /// A relocated pointer to an absolute target. A null target is still listed in the relocation table when
    /// <paramref name="slotWhenNull"/> is set: the game's toolchain lists some offset fields (user data, the header's
    /// empty arrays) whether or not they are used, others (a bone's curve array) only when they are.
    public void PtrAt(int abs, int target, bool slotWhenNull = false)
    {
        U64At(abs, (ulong)target);
        if (target != 0 || slotWhenNull) Pointers.Add(abs); else Pointers.Remove(abs);
    }

    /// A pointer to a string's [u16 length] prefix, resolved by <see cref="ResolveStrings"/> (or now, when the resolver
    /// returns a known position).
    public void StringAt(int abs, string text, Func<string, int> resolve)
    {
        resolve(text);
        _strings.Add((abs, text));
        Pointers.Add(abs);
    }

    /// Fills every string slot with the string's final position.
    public void ResolveStrings(Func<string, int> position)
    {
        foreach (var (slot, text) in _strings) U64At(slot, (ulong)position(text));
        _strings.Clear();
    }

    public IEnumerable<string> ReferencedStrings => _strings.Select(s => s.Text);

    public ReadOnlySpan<byte> Written => _b.AsSpan(0, _len);

    public byte[] ToArray() => _b.AsSpan(0, _len).ToArray();

    /// Writes [u16 length][utf8][0] padded to 2, as BFRES string pools do. Returns the prefix position.
    public int PoolString(string s)
    {
        int at = Position;
        var b = Encoding.UTF8.GetBytes(s);
        U16(b.Length); Bytes(b); U8(0); Align(2);
        return at;
    }
}
