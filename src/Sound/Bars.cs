using System.Buffers.Binary;

namespace OotModStudio.Sound;

/// What a BWAV header says (mono/stereo DSP, 48 kHz in OoT). A prefetch BWAV holds only the first samples; the rest
/// streams from Sound/Resource/Stream/&lt;cue&gt;.bwav, whose header CRC (0x08) must match.
/// <see cref="Size"/> is worked out from the DSP sample count (codec 1), or from the Opus chunks' sizes (codec 2, the
/// cutscene mixes; <see cref="Audio.OpusBwav"/>): it is what the samples need, not how long the BWAV is in its bank (<see cref="Audio.AudioBars"/> measures that).
public sealed record BwavInfo(int Channels, bool Prefetch, uint Crc, int Codec, int SampleRate, int Samples, int PrefetchSamples, int Size)
{
    public double Seconds => SampleRate > 0 ? Samples / (double)SampleRate : 0;

    public static BwavInfo? Read(ReadOnlySpan<byte> b, int o = 0)
    {
        if (b.Length < o + 0x10 || !b.Slice(o, 4).SequenceEqual("BWAV"u8)) return null;
        uint crc = U32(b, o + 0x08);
        bool pre = U16(b, o + 0x0C) != 0;
        int ch = U16(b, o + 0x0E);
        if (b.Length < o + 0x10 + ch * 0x4C) return null;
        int codec = 0, rate = 0, ns = 0, nsp = 0, size = 0x10 + ch * 0x4C;
        for (int c = 0; c < ch; c++)
        {
            int p = o + 0x10 + c * 0x4C;
            if (c == 0) { codec = U16(b, p); rate = (int)U32(b, p + 4); ns = (int)U32(b, p + 8); nsp = (int)U32(b, p + 12); }
            int chNsp = (int)U32(b, p + 12);
            int offp = (int)U32(b, p + 0x34);
            // Opus (codec 2): the channel's chunks, as far as they are in this span; DSP-ADPCM: 8-byte frames of 14 samples
            if (U16(b, p) == Audio.OpusBwav.Codec)
                size = Math.Max(size, chNsp > 0 && Audio.OpusBwav.End(b[o..], offp) is { } end ? end : offp);
            else size = Math.Max(size, offp + (chNsp + 13) / 14 * 8);
        }
        return new BwavInfo(ch, pre, crc, codec, rate, ns, nsp, size);
    }

    static ushort U16(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b[o..]);
    static uint U32(ReadOnlySpan<byte> b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b[o..]);
}

/// One cue of a BARS bank: its AMTA (metadata: name, CRC, type, channel layout, loudness) and its BWAV (audio).
public sealed class BarsEntry
{
    public required string Name { get; init; }
    public uint Crc { get; set; }
    public required byte[] Amta { get; set; }
    /// Null when the entry has no audio (offset 0xFFFFFFFF).
    public byte[]? Bwav { get; set; }

    BwavInfo? _info; byte[]? _infoFor;
    public BwavInfo? Info { get { if (!ReferenceEquals(_infoFor, Bwav)) { _info = Bwav == null ? null : BwavInfo.Read(Bwav); _infoFor = Bwav; } return _info; } }

    /// AMTA 0x2C: 2 = audio embedded in the bars, 3 = prefetch BWAV in the bars + the full clip in Stream/ (low byte; high bits are flags).
    public uint TypeField => BinaryPrimitives.ReadUInt32LittleEndian(Amta.AsSpan(0x2C));
    public int Type => (int)(TypeField & 0xFF);
    /// AMTA 0x31: channel count of the AMTA layout (1 = mono layout, data block at 0x34; 2 = stereo, data at 0x38).
    public int AmtaChannels => Amta[0x31];
    public int DataOffset => (int)BinaryPrimitives.ReadUInt32LittleEndian(Amta.AsSpan(0x10));
    /// Peak, RMS and two loudness values (dB) at data + 4.
    public float Peak => Float(0); public float Rms => Float(1); public float Loudness => Float(2); public float Loudness2 => Float(3);
    float Float(int i) => BinaryPrimitives.ReadSingleLittleEndian(Amta.AsSpan(DataOffset + 4 + 4 * i));
    public double Seconds => Info?.Seconds ?? 0;

    public override string ToString() => $"{Name} type {Type} {Seconds:F2}s";
}

/// A BARS bank (OoT Switch 2: Sound/Resource/*.bars.zs), for callers outside the sound code (the CLI's
/// "voice-swap --roundtrip"). A thin wrapper over <see cref="Audio.AudioBars"/>, the one bank reader: it used to be a
/// second reader that sized each BWAV from its DSP sample count, which ran past the end of a header-only BWAV and cut
/// PCM ones short (112 of the game's 1,153 banks didn't read, 115 didn't rebuild the same). Now every bank reads and
/// rebuilds byte for byte, as AudioBars does.
public sealed class BarsFile
{
    readonly Audio.AudioBars _bars;
    BarsFile(Audio.AudioBars bars) => _bars = bars;

    public List<BarsEntry> Entries => _bars.Entries;
    public BarsEntry? Find(string name) => _bars.Find(name);
    /// The bank underneath.
    public Audio.AudioBars Bars => _bars;

    public static BarsFile Parse(byte[] b) => new(Audio.AudioBars.Parse(b));
    public byte[] Write() => _bars.Write();
}
