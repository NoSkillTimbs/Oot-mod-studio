using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Sound.Audio;

/// The one reader of the game's sound banks (BARS v1.2, AMTA v5 + BWAV: Sound/Resource/*.bars.zs), used by the audio
/// editor, the voice swap, the voice editor and the players (<see cref="BarsFile"/> is a thin wrapper over it for the
/// CLI). Layout: header, CRC32-of-name table, (AMTA, BWAV) offset table, the loop-hash section (kept verbatim), the
/// AMTAs back to back, then the BWAVs 0x40-aligned, identical ones stored once. Each BWAV runs to the next one (or to
/// the end), as measured: worked out from the DSP sample count instead, a header-only BWAV (every streamed BGM_Static
/// track) runs past the end of the file and a PCM one is cut short (112 of the 1,153 banks didn't read that way).
/// An unmodified bank rebuilds byte for byte (AudioCoreTests and SoundBankTests check every bank of the dump).
/// A BWAV measured this way can end in up to 63 bytes of alignment zeros: compare audio with <see cref="SameAudio"/>.
public sealed class AudioBars
{
    public byte[] Header { get; private init; } = [];
    public byte[] LoopSection { get; private init; } = [];
    /// Bytes past the size the header gives (one bank has a stray byte there); written back as they were.
    public byte[] Tail { get; private init; } = [];
    public List<BarsEntry> Entries { get; } = [];

    public BarsEntry? Find(string name) => Entries.FirstOrDefault(e => e.Name == name);

    /// A bank with entries of its own over the same bytes: its entries can be given other audio (<see cref="BarsEntry.Amta"/>,
    /// <see cref="BarsEntry.Bwav"/> are replaced, never written into) without touching this one, and it writes the
    /// same file. What a rebuild starts from, so the bank parsed once can be shared (it used to be parsed again).
    public AudioBars Copy()
    {
        var c = new AudioBars { Header = Header, LoopSection = LoopSection, Tail = Tail };
        foreach (var e in Entries) c.Entries.Add(new BarsEntry { Name = e.Name, Crc = e.Crc, Amta = e.Amta, Bwav = e.Bwav });
        return c;
    }

    /// The same audio: the same bytes, or one is the other with alignment zeros after it (a BWAV measured to the next
    /// one in its bank keeps the padding before that one; moved to another place in a bank, it may gain or lose it).
    public static bool SameAudio(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (a.Length > b.Length) { var t = a; a = b; b = t; }
        if (b.Length - a.Length >= 0x40 || !b[..a.Length].SequenceEqual(a)) return false;
        return !b[a.Length..].ContainsAnyExcept((byte)0);
    }

    public static bool IsBars(ReadOnlySpan<byte> b) => b.Length >= 0x10 && b[..4].SequenceEqual("BARS"u8);

    public static AudioBars Parse(byte[] b)
    {
        var s = b.AsSpan();
        if (!IsBars(s)) throw new InvalidDataException("Not a BARS file");
        int n = (int)U32(s, 0x0C);
        int tbl = 0x10 + 4 * n, loopOff = 0x10 + 12 * n;
        int lc = (int)U32(s, loopOff);
        int end = (int)Math.Min(U32(s, 4), (uint)b.Length);
        var bars = new AudioBars { Header = b[..0x10], LoopSection = b[loopOff..(loopOff + 4 + 4 * lc)], Tail = b[end..] };
        // every BWAV start, so one never runs into the next
        var starts = new SortedSet<int>();
        for (int i = 0; i < n; i++) { uint wo = U32(s, tbl + 8 * i + 4); if (wo != 0xFFFFFFFF) starts.Add((int)wo); }
        for (int i = 0; i < n; i++)
        {
            uint hash = U32(s, 0x10 + 4 * i);
            int ao = (int)U32(s, tbl + 8 * i);
            uint wo = U32(s, tbl + 8 * i + 4);
            if (!s.Slice(ao, 4).SequenceEqual("AMTA"u8)) throw new InvalidDataException($"Entry {i}: no AMTA at 0x{ao:X}");
            int size = (int)U32(s, ao + 8);
            int nameAt = ao + 0x24 + (int)U32(s, ao + 0x24);
            int z = s[nameAt..].IndexOf((byte)0);
            string name = Encoding.UTF8.GetString(s.Slice(nameAt, z));
            byte[]? bwav = null;
            if (wo != 0xFFFFFFFF) bwav = b[(int)wo..((int)wo + BwavSize(s, (int)wo, starts, end))];
            bars.Entries.Add(new BarsEntry { Name = name, Crc = hash, Amta = b[ao..(ao + size)], Bwav = bwav });
        }
        return bars;
    }

    /// A BWAV's length in the bank: up to the next BWAV, or to the end the header gives for the last one. Measured,
    /// not worked out from the samples: the game pads some (6-channel PCM cutscene tracks keep alignment gaps
    /// between channels) and some are a header only.
    internal static int BwavSize(ReadOnlySpan<byte> s, int at, SortedSet<int> starts, int end)
    {
        if (s.Length < at + 0x10 || !s.Slice(at, 4).SequenceEqual("BWAV"u8)) throw new InvalidDataException($"No BWAV at 0x{at:X}");
        int limit = Math.Min(end, s.Length) - at;
        var after = starts.GetViewBetween(at + 1, int.MaxValue);
        if (after.Count > 0) limit = Math.Min(limit, after.Min - at);
        return limit;
    }

    public byte[] Write()
    {
        int n = Entries.Count;
        int off = 0x10 + 12 * n + LoopSection.Length;
        var ao = new int[n];
        for (int i = 0; i < n; i++) { ao[i] = off; off += Entries[i].Amta.Length; }
        off = Align(off);
        var wo = new long[n];
        var seen = new Dictionary<byte[], int>(ByteContent.Instance);
        var unique = new List<(int At, byte[] Data)>();
        int end = off;
        for (int i = 0; i < n; i++)
        {
            var w = Entries[i].Bwav;
            if (w == null) { wo[i] = 0xFFFFFFFF; continue; }
            if (seen.TryGetValue(w, out var at)) { wo[i] = at; continue; }
            seen[w] = off; wo[i] = off; unique.Add((off, w));
            end = off + w.Length; off = Align(end);
        }
        var o = new byte[end + Tail.Length];
        var span = o.AsSpan();
        Tail.CopyTo(span[end..]);
        Header.CopyTo(span);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)end);
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x0C..], (uint)n);
        for (int i = 0; i < n; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[(0x10 + 4 * i)..], Entries[i].Crc);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(0x10 + 4 * n + 8 * i)..], (uint)ao[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(0x10 + 4 * n + 8 * i + 4)..], (uint)wo[i]);
        }
        LoopSection.CopyTo(span[(0x10 + 12 * n)..]);
        for (int i = 0; i < n; i++) Entries[i].Amta.CopyTo(span[ao[i]..]);
        foreach (var (at, data) in unique) data.CopyTo(span[at..]);
        return o;
    }

    static int Align(int v) => (v + 0x3F) & ~0x3F;
    static uint U32(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b[o..]);

    sealed class ByteContent : IEqualityComparer<byte[]>
    {
        public static readonly ByteContent Instance = new();
        public bool Equals(byte[]? a, byte[]? b) => ReferenceEquals(a, b) || (a != null && b != null && a.AsSpan().SequenceEqual(b));
        public int GetHashCode(byte[] a) => (int)System.IO.Hashing.XxHash32.HashToUInt32(a);
    }
}
