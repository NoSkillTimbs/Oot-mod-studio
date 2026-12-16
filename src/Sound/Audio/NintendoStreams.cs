using System.Buffers.Binary;

namespace OotModStudio.Sound.Audio;

/// The Nintendo streams game music is passed around in: .brstm (Wii, "RSTM"), .bcstm (3DS, "CSTM") and .bfstm (Wii U and
/// Switch, "FSTM"), DSP-ADPCM or PCM, in either byte order, with the file's own loop start. The channels' blocks
/// alternate: block 0 of every channel, then block 1, the last block shorter and padded.
static class NintendoStreams
{
    public static bool Is(ReadOnlySpan<byte> b) => b.Length >= 4 && (b[..4].SequenceEqual("RSTM"u8) || b[..4].SequenceEqual("CSTM"u8) || b[..4].SequenceEqual("FSTM"u8));

    public static AudioImport.Pcm Read(byte[] b)
    {
        try { return Parse(b); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) { throw new InvalidDataException("The Nintendo stream is cut short or damaged.", e); }
    }

    static AudioImport.Pcm Parse(byte[] b)
    {
        bool big = b[4] == 0xFE, wii = b[0] == 'R';
        int U16(int p) => big ? BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p)) : BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(p));
        short S16(int p) => (short)U16(p);
        int I32(int p) => big ? BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(p)) : BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(p));

        int root, info, data, rate, loopStart, samples, blocks, blockSize, perBlock, lastSize, lastPadded;
        Func<int, int> coefs;   // where a channel's 16 coefficients are
        if (wii)
        {
            root = I32(0x10) + 8;                                   // HEAD; its three parts: the stream, the tracks, the channels
            info = root + I32(root + 4);
            int chans = root + I32(root + 20);
            rate = U16(info + 4);
            loopStart = I32(info + 8); samples = I32(info + 12); data = I32(info + 16);
            (blocks, blockSize, perBlock, lastSize, lastPadded) = (I32(info + 20), I32(info + 24), I32(info + 28), I32(info + 32), I32(info + 40));
            coefs = c => root + I32(root + I32(chans + 8 + 8 * c) + 4);
        }
        else
        {
            int infoAt = -1, dataAt = -1;
            for (int i = 0, n = U16(0x10); i < n; i++)
                switch (U16(0x14 + 12 * i)) { case 0x4000: infoAt = I32(0x18 + 12 * i); break; case 0x4002: dataAt = I32(0x18 + 12 * i); break; }
            if (infoAt < 0 || dataAt < 0) throw new InvalidDataException("The Nintendo stream has no INFO or DATA part.");
            root = infoAt + 8;
            info = root + I32(root + 4);
            int chans = root + I32(root + 20);
            rate = I32(info + 4);
            loopStart = I32(info + 8); samples = I32(info + 12);
            (blocks, blockSize, perBlock, lastSize, lastPadded) = (I32(info + 16), I32(info + 20), I32(info + 24), I32(info + 28), I32(info + 36));
            data = dataAt + 8 + I32(info + 52);
            coefs = c => { int ch = chans + I32(chans + 8 + 8 * c); return ch + I32(ch + 4); };
        }
        int codec = b[info], channels = b[info + 2];
        bool loops = b[info + 1] != 0;
        if (codec > 2) throw new NotSupportedException("This Nintendo stream is IMA-ADPCM; only DSP-ADPCM and PCM ones can be read.");
        if (channels == 0 || rate <= 0 || samples <= 0 || blocks <= 0 || blockSize <= 0 || perBlock <= 0 || lastSize < 0 || lastPadded < lastSize)
            throw new InvalidDataException("The Nintendo stream's header doesn't make sense.");
        long size = (blocks - 1L) * blockSize + lastSize;
        if (data < 0 || data + (blocks - 1L) * blockSize * channels + (channels - 1L) * lastPadded + lastSize > b.Length
            || size < codec switch { 0 => samples, 1 => samples * 2L, _ => (samples + 13L) / 14 * 8 - 7 })
            throw new InvalidDataException("The Nintendo stream is cut short.");

        var pcm = new short[checked(samples * channels)];
        Parallel.For(0, channels, Workspace.Throttle.CpuOptions(), c =>
        {
            var one = new byte[size + 8];                           // + a frame: the last one may be stored only as far as its samples go
            for (int k = 0; k < blocks; k++)
            {
                bool last = k == blocks - 1;
                Array.Copy(b, data + (long)k * blockSize * channels + (long)c * (last ? lastPadded : blockSize), one, (long)k * blockSize, last ? lastSize : blockSize);
            }
            short[] dec;
            if (codec == 2)
            {
                var co = new short[16];
                for (int i = 0, at = coefs(c); i < 16; i++) co[i] = S16(at + 2 * i);
                dec = DspAdpcmEncoder.DecodeChannel(co, one, samples);
            }
            else
            {
                dec = new short[samples];
                for (int i = 0; i < samples; i++)
                    dec[i] = codec == 0 ? (short)((sbyte)one[i] << 8) : big ? BinaryPrimitives.ReadInt16BigEndian(one.AsSpan(2 * i)) : BinaryPrimitives.ReadInt16LittleEndian(one.AsSpan(2 * i));
            }
            for (int i = 0; i < samples; i++) pcm[i * channels + c] = dec[i];
        });
        return new AudioImport.Pcm(pcm, channels, rate, loops && loopStart >= 0 && loopStart < samples ? loopStart : null);
    }
}
