using System.Buffers.Binary;

namespace OotModStudio.Sound.Audio;

/// Sound files the user brings: .wav (PCM 8/16/24/32-bit or float), .ogg (Vorbis, via NVorbis, MIT) and .bwav (the
/// game's own DSP-ADPCM format, from another mod), read to 16-bit PCM and made into the game's format for a slot:
/// 48 kHz, the slot's channel count, looping from the start when the slot loops, DSP-ADPCM (<see cref="DspAdpcmEncoder"/>).
public static class AudioImport
{
    public static readonly string[] Extensions = [".wav", ".ogg", ".bwav"];

    /// The file dialog's filter for <see cref="Extensions"/>: "Sound files (*.wav;*.ogg;*.bwav)|…|All files|*.*".
    public static string DialogFilter
    {
        get
        {
            string list = string.Join(";", Extensions.Select(e => "*" + e));
            return $"Sound files ({list})|{list}|All files|*.*";
        }
    }
    public const int Rate = 48000;

    public sealed record Pcm(short[] Samples, int Channels, int Rate)
    {
        public int Frames => Channels == 0 ? 0 : Samples.Length / Channels;
        public double Seconds => Rate == 0 ? 0 : Frames / (double)Rate;
    }

    /// The file's samples (interleaved 16-bit).
    public static Pcm Read(string file)
    {
        string ext = Path.GetExtension(file).ToLowerInvariant();
        return ext switch
        {
            ".wav" => ReadWav(File.ReadAllBytes(file)),
            ".ogg" => ReadOgg(file),
            ".bwav" => ReadBwav(File.ReadAllBytes(file)),
            _ => throw new NotSupportedException($"{Path.GetFileName(file)}: only .wav, .ogg and .bwav files can be imported."),
        };
    }

    public static Pcm ReadBwav(byte[] bwav)
    {
        if (BwavBuilder.Codec(bwav) is not (1 or OpusBwav.Codec)) throw new NotSupportedException("Only DSP-ADPCM and Opus .bwav files can be imported.");
        var (pcm, ch, rate) = DspAdpcm.Decode(bwav);
        return new Pcm(pcm, ch, rate);
    }

    public static Pcm ReadOgg(string file)
    {
        using var r = new NVorbis.VorbisReader(file);
        int ch = r.Channels;
        var all = new List<short>((int)Math.Min(int.MaxValue / 2, Math.Max(0, r.TotalSamples) * ch));
        var buf = new float[4096 * ch];
        int n;
        while ((n = r.ReadSamples(buf, 0, buf.Length)) > 0)
            for (int i = 0; i < n; i++) all.Add(ToShort(buf[i]));
        return new Pcm([.. all], ch, r.SampleRate);
    }

    public static Pcm ReadWav(byte[] b)
    {
        var s = b.AsSpan();
        if (b.Length < 12 || !s[..4].SequenceEqual("RIFF"u8) || !s.Slice(8, 4).SequenceEqual("WAVE"u8)) throw new InvalidDataException("Not a WAV file");
        int fmt = 0, ch = 0, rate = 0, bits = 0, dataAt = -1, dataLen = 0;
        for (int p = 12; p + 8 <= b.Length;)
        {
            var id = s.Slice(p, 4);
            int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(s[(p + 4)..]);
            if (id.SequenceEqual("fmt "u8))
            {
                fmt = BinaryPrimitives.ReadUInt16LittleEndian(s[(p + 8)..]);
                ch = BinaryPrimitives.ReadUInt16LittleEndian(s[(p + 10)..]);
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(s[(p + 12)..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(s[(p + 22)..]);
                if (fmt == 0xFFFE && len >= 26) fmt = BinaryPrimitives.ReadUInt16LittleEndian(s[(p + 32)..]);   // extensible: the sub-format
            }
            else if (id.SequenceEqual("data"u8)) { dataAt = p + 8; dataLen = Math.Min(len, b.Length - dataAt); break; }
            p += 8 + len + (len & 1);
        }
        if (dataAt < 0 || ch <= 0) throw new InvalidDataException("The WAV file has no sound data.");
        int bytes = bits / 8;
        if (!(fmt == 1 && bytes is 1 or 2 or 3 or 4) && !(fmt == 3 && bytes is 4 or 8))
            throw new NotSupportedException($"WAV format {fmt} with {bits}-bit samples isn't supported (PCM or float only).");
        int count = dataLen / bytes;
        var o = new short[count - count % ch];
        for (int i = 0; i < o.Length; i++)
        {
            int at = dataAt + i * bytes;
            o[i] = (fmt, bytes) switch
            {
                (1, 1) => (short)((b[at] - 128) << 8),
                (1, 2) => BinaryPrimitives.ReadInt16LittleEndian(s[at..]),
                (1, 3) => (short)((b[at + 1]) | (b[at + 2] << 8)),
                (1, 4) => (short)(BinaryPrimitives.ReadInt32LittleEndian(s[at..]) >> 16),
                (3, 4) => ToShort(BinaryPrimitives.ReadSingleLittleEndian(s[at..])),
                _ => ToShort((float)BinaryPrimitives.ReadDoubleLittleEndian(s[at..])),
            };
        }
        return new Pcm(o, ch, rate);
    }

    static short ToShort(float f) => (short)Math.Clamp((int)Math.Round(f * 32767f), short.MinValue, short.MaxValue);

    /// The sound with <paramref name="channels"/> channels (mixed down, or the mono copied to each) at
    /// <paramref name="rate"/> (linear interpolation).
    public static Pcm Convert(Pcm src, int channels, int rate = Rate)
    {
        int frames = src.Frames;
        // channels first, at the source rate
        var mixed = new short[frames * channels];
        for (int f = 0; f < frames; f++)
        {
            if (src.Channels == channels) { Array.Copy(src.Samples, f * channels, mixed, f * channels, channels); continue; }
            if (channels == 1)
            {
                int sum = 0;
                for (int c = 0; c < src.Channels; c++) sum += src.Samples[f * src.Channels + c];
                mixed[f] = (short)(sum / src.Channels);
            }
            else
                for (int c = 0; c < channels; c++)
                    mixed[f * channels + c] = src.Samples[f * src.Channels + (src.Channels == 1 ? 0 : Math.Min(c, src.Channels - 1))];
        }
        if (src.Rate == rate || src.Rate <= 0) return new Pcm(mixed, channels, src.Rate <= 0 ? rate : rate);
        long outFrames = (long)Math.Round(frames * (double)rate / src.Rate);
        var o = new short[outFrames * channels];
        double step = src.Rate / (double)rate;
        for (long i = 0; i < outFrames; i++)
        {
            double pos = i * step;
            int a = (int)pos; double t = pos - a;
            int bIdx = Math.Min(a + 1, frames - 1);
            a = Math.Min(a, frames - 1);
            for (int c = 0; c < channels; c++)
                o[i * channels + c] = (short)Math.Round(mixed[a * channels + c] * (1 - t) + mixed[bIdx * channels + c] * t);
        }
        return new Pcm(o, channels, rate);
    }

    /// The sound in the game's format for a slot with <paramref name="channels"/> channels: a full BWAV (the stream
    /// file's, or the embedded clip), looping from the start when <paramref name="loops"/>.
    public static byte[] ToBwav(Pcm src, int channels, bool loops)
    {
        var pcm = Convert(src, channels);
        int frames = pcm.Frames;
        if (frames == 0) throw new InvalidDataException("The sound is empty.");
        var chans = new DspAdpcmEncoder.Channel[channels];
        Parallel.For(0, channels, Workspace.Throttle.CpuOptions(), c =>
        {
            var one = new short[frames];
            for (int f = 0; f < frames; f++) one[f] = pcm.Samples[f * channels + c];
            chans[c] = DspAdpcmEncoder.Encode(one);
        });
        return BwavBuilder.Build(chans, pcm.Rate, loops ? 0 : null);
    }

    /// The form an imported sound takes in a slot: a streamed slot stays streamed in its own way (prefetch or header
    /// only); an embedded one is embedded when short (under 10 s), else it is streamed with a prefetch, as the game
    /// streams its own longer clips.
    public static BankForm FormFor(AudioEntry slot, double seconds) =>
        slot.Streamed ? slot.Form : seconds < 10 ? BankForm.Embedded : BankForm.Prefetch;

    /// Peak level 0..1, as the AMTA keeps it.
    public static float Peak(byte[] fullBwav)
    {
        var (pcm, _, _) = DspAdpcm.Decode(fullBwav);
        int max = 0;
        foreach (var v in pcm) max = Math.Max(max, Math.Abs((int)v));
        return max / 32768f;
    }
}
