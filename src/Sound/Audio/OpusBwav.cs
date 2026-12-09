using System.Buffers.Binary;

namespace OotModStudio.Sound.Audio;

/// BWAV codec 2: Nintendo Switch Opus, the game's 6-channel cutscene mixes (the 108 Dm_* stream files). Checked on the
/// dump (Dm_TimeTemple_0050.bwav): each channel is its own mono Opus stream at the channel's data offset (info +0x34):
/// chunk 0x80000001 (LE), size 0x18: version (u8), channels (u8, 1), frame size (u16, 0), sample rate (48000), data
/// offset (0x20), two zero words, pre-skip (0x1C: 120); at the data offset chunk 0x80000004 and its size, then packets
/// [u32 BE size][u32 BE final range][packet] (vgmstream's "Nintendo OPUS" layout). The header's sample counts (+0x08,
/// +0x0C) are as for DSP; the decoded stream holds pre-skip + samples (rounded up to whole packets).
/// Decoded with Concentus (managed libopus, BSD-3-Clause).
public static class OpusBwav
{
    public const int Codec = 2;
    const uint InfoChunk = 0x80000001, DataChunk = 0x80000004;

    /// One channel's Opus data: where the packets are, how many bytes, the pre-skip and the rate. Null when the
    /// channel has no data in this file (a header-only bank copy) or it isn't laid out as above.
    public static (int Packets, int Bytes, int Skip, int Rate)? Channel(ReadOnlySpan<byte> b, int at)
    {
        if (at < 0 || at + 0x20 > b.Length || BinaryPrimitives.ReadUInt32LittleEndian(b[at..]) != InfoChunk) return null;
        int skip = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(at + 0x1C)..]);
        int rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(at + 0x0C)..]);
        long data = at + (long)BinaryPrimitives.ReadUInt32LittleEndian(b[(at + 0x10)..]);
        if (data + 8 > b.Length || BinaryPrimitives.ReadUInt32LittleEndian(b[(int)data..]) != DataChunk) return null;
        int bytes = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(b[((int)data + 4)..]), b.Length - (data + 8));
        return ((int)data + 8, bytes, skip, rate);
    }

    /// The end of one channel's Opus data (its chunks), or null when it has none here.
    public static int? End(ReadOnlySpan<byte> b, int at) =>
        Channel(b, at) is { } c ? (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(c.Packets - 4)..]) + c.Packets : null;

    /// The BWAV's samples, interleaved 16-bit PCM, as many frames as its header says (channel info +0x08, or +0x0C
    /// in a prefetch copy); a channel without data here decodes to silence. The channels decode side by side.
    public static (short[] Pcm, int Channels, int Rate) Decode(byte[] bwav)
    {
        var b = bwav.AsSpan();
        if (b.Length < 0x10 || !b[..4].SequenceEqual("BWAV"u8)) throw new InvalidDataException("Not a BWAV file");
        bool prefetch = BinaryPrimitives.ReadUInt16LittleEndian(b[0x0C..]) != 0;
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(b[0x0E..]);
        if (channels == 0 || b.Length < 0x10 + 0x4C * channels) throw new InvalidDataException("BWAV channel table is cut short");
        int p0 = 0x10;
        int rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(p0 + 4)..]);
        int n = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(p0 + (prefetch ? 0x0C : 0x08))..]);
        if (n < 0) n = 0;
        var offs = new int[channels];
        for (int c = 0; c < channels; c++)
        {
            int p = 0x10 + 0x4C * c;
            int codec = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]);
            if (codec != Codec) throw new NotSupportedException($"BWAV channel {c} is codec {codec}, the others Opus");
            offs[c] = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(p + 0x34)..]);
        }
        var pcm = new short[(long)n * channels];
        Parallel.For(0, channels, Workspace.Throttle.CpuOptions(), c =>
        {
            var one = DecodeChannel(bwav, offs[c], n, rate);
            for (int s = 0; s < one.Length; s++) pcm[(long)s * channels + c] = one[s];
        });
        return (pcm, channels, rate);
    }

    /// One channel: its packets decoded, the pre-skip dropped, <paramref name="samples"/> long (silence past the data).
    static short[] DecodeChannel(byte[] bwav, int at, int samples, int rate)
    {
        var res = new short[samples];
        if (Channel(bwav, at) is not { } ch) return res;
        int decRate = ch.Rate is 8000 or 12000 or 16000 or 24000 or 48000 ? ch.Rate : rate is 8000 or 12000 or 16000 or 24000 or 48000 ? rate : 48000;
#pragma warning disable CS0618   // the managed decoder itself (OpusCodecFactory may pick a native libopus)
        var dec = new Concentus.Structs.OpusDecoder(decRate, 1);
#pragma warning restore CS0618
        var buf = new short[5760];   // 120 ms at 48 kHz: the longest Opus packet
        int skip = Math.Max(0, ch.Skip), written = 0, q = ch.Packets, end = ch.Packets + ch.Bytes;
        while (q + 8 <= end && written < samples)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(bwav.AsSpan(q));
            q += 8;
            if (size <= 0 || q + size > end) break;
            int got;
            try { got = dec.Decode(bwav.AsSpan(q, size), buf, buf.Length, false); }
            catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidOperationException) { throw new InvalidDataException($"Bad Opus packet at 0x{q:X}: {e.Message}", e); }
            q += size;
            int from = Math.Min(skip, got);
            skip -= from;
            int take = Math.Min(got - from, samples - written);
            if (take > 0) { Array.Copy(buf, from, res, written, take); written += take; }
        }
        return res;
    }
}
