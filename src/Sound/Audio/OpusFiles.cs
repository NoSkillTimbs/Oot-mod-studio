using System.Buffers.Binary;

namespace OotModStudio.Sound.Audio;

/// Opus sound files: .opus/.ogg (Ogg Opus, RFC 7845, mono or stereo) and the Switch's own (.lopus/.opus: chunk
/// 0x80000001, then the packets; see <see cref="OpusBwav"/> for the layout), decoded with Concentus to 48 kHz.
static class OpusFiles
{
    public static bool IsSwitch(ReadOnlySpan<byte> b) => b.Length >= 0x28 && BinaryPrimitives.ReadUInt32LittleEndian(b) == 0x80000001;

    /// An Ogg file whose first packet is Opus's header (the other Ogg sound is Vorbis).
    public static bool IsOgg(ReadOnlySpan<byte> b) =>
        b.Length >= 28 && b[..4].SequenceEqual("OggS"u8) && b[(27 + b[26])..].StartsWith("OpusHead"u8);

    public static AudioImport.Pcm ReadSwitch(byte[] b)
    {
        if (OpusBwav.Channel(b, 0) is not { } ch) throw new InvalidDataException("The Switch Opus file has no sound data.");
        int channels = b[9];
        var packets = new List<ReadOnlyMemory<byte>>();
        for (int q = ch.Packets, end = ch.Packets + ch.Bytes; q + 8 <= end;)
        {
            int size = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(q));
            q += 8;
            if (size <= 0 || size > end - q) break;
            packets.Add(b.AsMemory(q, size));
            q += size;
        }
        return Decode(packets, channels, ch.Skip, null, 1);
    }

    public static AudioImport.Pcm ReadOgg(byte[] b)
    {
        var packets = new List<ReadOnlyMemory<byte>>();
        var part = new MemoryStream();
        long end = -1;
        uint? serial = null;
        for (int p = 0; p + 27 <= b.Length && b.AsSpan(p, 4).SequenceEqual("OggS"u8);)
        {
            int segs = b[p + 26], at = p + 27 + segs;
            if (at > b.Length) break;
            uint s = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(p + 14));
            bool mine = (serial ??= s) == s;
            long granule = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(p + 6));
            if (mine && granule >= 0) end = granule;
            for (int i = 0; i < segs; i++)
            {
                int len = b[p + 27 + i], have = Math.Min(len, b.Length - at);
                if (mine)
                {
                    part.Write(b, at, have);
                    if (len < 255) { packets.Add(part.ToArray()); part.SetLength(0); }
                }
                at += have;
            }
            p = at;
        }
        if (packets.Count < 3 || packets[0].Length < 19) throw new InvalidDataException("The Opus file has no sound data.");
        var head = packets[0].Span;
        if (head[18] != 0) throw new NotSupportedException("Opus files with more than two channels can't be read. Convert it to .wav or .flac.");
        int skip = BinaryPrimitives.ReadUInt16LittleEndian(head[10..]);
        double gain = Math.Pow(10, BinaryPrimitives.ReadInt16LittleEndian(head[16..]) / 256.0 / 20);
        return Decode(packets[2..], head[9], skip, end >= 0 ? end - skip : null, gain);
    }

    /// <paramref name="frames"/>: where the file says its sound ends; null: at the last packet.
    static AudioImport.Pcm Decode(List<ReadOnlyMemory<byte>> packets, int channels, int skip, long? frames, double gain)
    {
        if (channels is not (1 or 2)) throw new NotSupportedException($"An Opus file with {channels} channels can't be read (mono or stereo only).");
#pragma warning disable CS0618   // the managed decoder itself (OpusCodecFactory may pick a native libopus)
        var dec = new Concentus.Structs.OpusDecoder(48000, channels);
#pragma warning restore CS0618
        var buf = new short[5760 * channels];   // 120 ms at 48 kHz: the longest Opus packet
        var res = new List<short>();
        foreach (var packet in packets)
        {
            if (packet.Length == 0) continue;
            try { res.AddRange(buf.AsSpan(0, dec.Decode(packet.Span, buf, 5760, false) * channels)); }
            catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or InvalidOperationException or Concentus.OpusException) { throw new InvalidDataException($"Bad Opus packet: {e.Message}", e); }
        }
        int from = (int)Math.Min(Math.Max(0, skip) * (long)channels, res.Count), count = res.Count - from;
        if (frames is { } f) count = (int)Math.Clamp(f * channels, 0, count);
        if (count == 0) throw new InvalidDataException("The Opus file has no sound in it.");
        var pcm = new short[count];
        res.CopyTo(from, pcm, 0, count);
        if (gain != 1) for (int i = 0; i < count; i++) pcm[i] = (short)Math.Clamp(Math.Round(pcm[i] * gain), short.MinValue, short.MaxValue);
        return new AudioImport.Pcm(pcm, channels, 48000);
    }
}
