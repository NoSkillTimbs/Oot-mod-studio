using System.Buffers.Binary;

namespace OotModStudio.Sound;

/// DSP-ADPCM decoding of a BWAV (VOICE-EDITOR-RESEARCH.md section 4): 8-byte frames of 14 samples, a header byte
/// (high nibble = coefficient pair, low nibble = scale exponent) then 14 signed nibbles, high nibble first. Each
/// channel has its own coefficients (channel info +0x10) and its own data block (+0x34); they are not interleaved.
public static class DspAdpcm
{
    /// A BWAV's samples, interleaved 16-bit PCM (codec 1, DSP-ADPCM, here; codec 2, Opus, by <see cref="Audio.OpusBwav"/>). A prefetch BWAV gives the samples it holds (channel info +0x0C),
    /// a full one all of them (+0x08). Voices don't loop, so decoding starts from zero history.
    public static (short[] Pcm, int Channels, int Rate) Decode(byte[] bwav)
    {
        var b = bwav.AsSpan();
        if (b.Length < 0x10 || !b[..4].SequenceEqual("BWAV"u8)) throw new InvalidDataException("Not a BWAV file");
        bool prefetch = BinaryPrimitives.ReadUInt16LittleEndian(b[0x0C..]) != 0;
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(b[0x0E..]);
        if (channels == 0 || b.Length < 0x10 + 0x4C * channels) throw new InvalidDataException("BWAV channel table is cut short");
        // codec 2: Nintendo Switch Opus (the 6-channel cutscene mixes), decoded by Audio.OpusBwav
        if (BinaryPrimitives.ReadUInt16LittleEndian(b[0x10..]) == Audio.OpusBwav.Codec) return Audio.OpusBwav.Decode(bwav);

        int rate = 0, n = int.MaxValue;
        var offs = new int[channels];
        for (int c = 0; c < channels; c++)
        {
            int p = 0x10 + 0x4C * c;
            int codec = BinaryPrimitives.ReadUInt16LittleEndian(b[p..]);
            if (codec != 1) throw new NotSupportedException($"BWAV codec {codec} (only DSP-ADPCM, 1, is decoded)");
            if (c == 0) rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(p + 4)..]);
            int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(p + (prefetch ? 0x0C : 0x08))..]);
            offs[c] = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(p + 0x34)..]);
            // never read past the file: only whole frames that are there
            long room = offs[c] >= b.Length ? 0 : (b.Length - (long)offs[c]) / 8 * 14;
            n = (int)Math.Min(n, Math.Min(count, room));
        }
        if (n == int.MaxValue || n < 0) n = 0;

        var pcm = new short[(long)n * channels];
        var coef = new short[16];
        for (int c = 0; c < channels; c++)
        {
            int p = 0x10 + 0x4C * c;
            for (int i = 0; i < 16; i++) coef[i] = BinaryPrimitives.ReadInt16LittleEndian(b[(p + 0x10 + 2 * i)..]);
            int off = offs[c], h1 = 0, h2 = 0;
            for (int s = 0; s < n; s++)
            {
                int fo = off + s / 14 * 8, k = s % 14;
                int ps = b[fo], scale = 1 << (ps & 0xF), ci = (ps >> 4) & 7;
                int by = b[fo + 1 + k / 2];
                int nib = (k & 1) == 0 ? by >> 4 : by & 0xF;
                if (nib >= 8) nib -= 16;
                int v = (((nib * scale) << 11) + 1024 + coef[2 * ci] * h1 + coef[2 * ci + 1] * h2) >> 11;
                v = Math.Clamp(v, short.MinValue, short.MaxValue);
                h2 = h1; h1 = v;
                pcm[s * channels + c] = (short)v;
            }
        }
        return (pcm, channels, rate);
    }

    /// A 44-byte RIFF header plus the samples.
    public static byte[] ToWav(short[] pcm, int channels, int rate)
    {
        int data = pcm.Length * 2;
        var o = new byte[44 + data];
        var s = o.AsSpan();
        "RIFF"u8.CopyTo(s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], 36 + data);
        "WAVE"u8.CopyTo(s[8..]);
        "fmt "u8.CopyTo(s[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1);                         // PCM
        BinaryPrimitives.WriteInt16LittleEndian(s[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], rate * channels * 2);       // byte rate
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], (short)(channels * 2));     // block align
        BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);                        // bits per sample
        "data"u8.CopyTo(s[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], data);
        for (int i = 0; i < pcm.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(s[(44 + 2 * i)..], pcm[i]);
        return o;
    }
}
