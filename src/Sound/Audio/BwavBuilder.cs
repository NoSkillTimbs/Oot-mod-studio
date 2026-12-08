using System.Buffers.Binary;

namespace OotModStudio.Sound.Audio;

/// How a cue's audio sits in its bank (AMTA 0x2C, low 3 bits; checked on all 25,781 entries of the dump):
/// bit 0 = the clip streams from Sound/Resource/Stream/&lt;cue&gt;.bwav, bit 1 = the bank holds samples (all of them, or
/// the first 14,336 per channel as a prefetch when it also streams), bit 2 = it loops. So 2 embedded, 3 prefetch +
/// stream, 1 header-only + stream (music), 4/6/5/7 the same looping. Higher bits (0x80, 0x50) are the slot's own flags.
public enum BankForm { Embedded, Prefetch, HeaderOnly }

/// Builds BWAV files (DSP-ADPCM) and the bank copies the game keeps of streamed ones.
///
/// Layout (as the game's files have it): "BWAV", BOM FF FE, version 1, CRC32 at 0x08 (a streamed clip's bank copy and
/// stream file must carry the same one), prefetch flag at 0x0C, channel count at 0x0E; 0x4C bytes per channel (codec 1,
/// pan, rate, samples in the clip, samples in this file, 16 coefficients, data offset in the stream file, data offset
/// in this file, 1, loop end or FFFFFFFF, loop start, the loop's frame header and two history samples); then each
/// channel's frames, 0x40-aligned. A bank copy (<see cref="BankCopy"/>) is the stream file's header with this file's
/// sample count and data offsets changed: a prefetch keeps the first 14,336 samples per channel, a header-only copy
/// none (both checked byte for byte against the game's own, AudioCoreTests).
public static class BwavBuilder
{
    public const int PrefetchSamples = 14336;
    const int Info = 0x4C;

    static int HeaderSize(int channels) => Align(0x10 + Info * channels);
    static int Align(int v) => (v + 0x3F) & ~0x3F;

    /// A full BWAV (prefetch flag 0, every sample here): the form of a stream file or of an embedded clip.
    /// <paramref name="loopStart"/> null: no loop; else the clip loops from there to its end.
    public static byte[] Build(IReadOnlyList<DspAdpcmEncoder.Channel> channels, int rate, int? loopStart = null)
    {
        int ch = channels.Count;
        if (ch == 0) throw new ArgumentException("No channels");
        int samples = channels[0].Samples;
        var offs = new int[ch];
        int at = HeaderSize(ch);
        for (int c = 0; c < ch; c++) { offs[c] = at; at += channels[c].Data.Length; if (c < ch - 1) at = Align(at); }
        var o = new byte[at];
        var s = o.AsSpan();
        "BWAV"u8.CopyTo(s);
        s[4] = 0xFF; s[5] = 0xFE;
        BinaryPrimitives.WriteUInt16LittleEndian(s[6..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(s[0x0C..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(s[0x0E..], (ushort)ch);
        var crc = new System.IO.Hashing.Crc32();
        for (int c = 0; c < ch; c++)
        {
            var d = channels[c];
            int p = 0x10 + Info * c;
            BinaryPrimitives.WriteUInt16LittleEndian(s[p..], 1);                                   // DSP-ADPCM
            // mono 2, else the channel's index: L/R, and 0..5 as every 6-channel stream of the game has it (it wrote 0,1,0,1,0,1)
            BinaryPrimitives.WriteUInt16LittleEndian(s[(p + 2)..], (ushort)(ch == 1 ? 2 : c));
            BinaryPrimitives.WriteUInt32LittleEndian(s[(p + 4)..], (uint)rate);
            BinaryPrimitives.WriteUInt32LittleEndian(s[(p + 8)..], (uint)samples);
            BinaryPrimitives.WriteUInt32LittleEndian(s[(p + 0x0C)..], (uint)samples);
            for (int i = 0; i < 16; i++) BinaryPrimitives.WriteInt16LittleEndian(s[(p + 0x10 + 2 * i)..], d.Coefs[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(s[(p + 0x30)..], (uint)offs[c]);
            BinaryPrimitives.WriteUInt32LittleEndian(s[(p + 0x34)..], (uint)offs[c]);
            BinaryPrimitives.WriteUInt32LittleEndian(s[(p + 0x38)..], 1);
            if (loopStart is { } ls)
            {
                var (hdr, h1, h2) = DspAdpcmEncoder.ContextAt(d, ls);
                BinaryPrimitives.WriteUInt32LittleEndian(s[(p + 0x3C)..], (uint)samples);
                BinaryPrimitives.WriteUInt32LittleEndian(s[(p + 0x40)..], (uint)ls);
                BinaryPrimitives.WriteUInt16LittleEndian(s[(p + 0x44)..], hdr);
                BinaryPrimitives.WriteInt16LittleEndian(s[(p + 0x46)..], h1);
                BinaryPrimitives.WriteInt16LittleEndian(s[(p + 0x48)..], h2);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(s[(p + 0x3C)..], 0xFFFFFFFF);
                BinaryPrimitives.WriteUInt16LittleEndian(s[(p + 0x44)..], d.FirstHeader);
            }
            d.Data.CopyTo(s[offs[c]..]);
            crc.Append(d.Data);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(s[8..], crc.GetCurrentHashAsUInt32());
        return o;
    }

    /// The bank's copy of a full BWAV that streams: its first 14,336 samples per channel (prefetch), or the header only.
    public static byte[] BankCopy(byte[] full, BankForm form)
    {
        if (form == BankForm.Embedded) return full;
        var b = full.AsSpan();
        int ch = BinaryPrimitives.ReadUInt16LittleEndian(b[0x0E..]);
        int head = HeaderSize(ch);
        var keep = new int[ch];
        int size = form == BankForm.HeaderOnly ? 0x10 + Info * ch : head;
        for (int c = 0; c < ch; c++)
        {
            int p = 0x10 + Info * c;
            int total = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(p + 8)..]);
            keep[c] = form == BankForm.Prefetch ? Math.Min(PrefetchSamples, total) : 0;
            if (form == BankForm.Prefetch) size += (c < ch - 1 ? Align((keep[c] + 13) / 14 * 8) : (keep[c] + 13) / 14 * 8);
        }
        var o = new byte[size];
        b[..(0x10 + Info * ch)].CopyTo(o);
        BinaryPrimitives.WriteUInt16LittleEndian(o.AsSpan(0x0C), (ushort)(form == BankForm.Prefetch ? 1 : 0));
        int at = head;
        for (int c = 0; c < ch; c++)
        {
            int p = 0x10 + Info * c;
            BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(p + 0x0C), (uint)keep[c]);
            BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(p + 0x34), (uint)(form == BankForm.Prefetch ? at : head));
            if (form == BankForm.Prefetch)
            {
                int src = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(p + 0x34)..]);
                int bytes = (keep[c] + 13) / 14 * 8;
                // the game stores a clip's last frame only as far as its samples go (a 5-sample frame is 4 bytes) in
                // the stream file, and in full (zero-filled) in the prefetch
                b.Slice(src, Math.Min(bytes, b.Length - src)).CopyTo(o.AsSpan(at));
                at += c < ch - 1 ? Align(bytes) : bytes;
            }
        }
        return o;
    }

    /// The form a bank copy is in: prefetch flag 1 = Prefetch; flag 0 with no samples here = HeaderOnly; else Embedded.
    public static BankForm FormOf(byte[] bankBwav)
    {
        var b = bankBwav.AsSpan();
        if (BinaryPrimitives.ReadUInt16LittleEndian(b[0x0C..]) != 0) return BankForm.Prefetch;
        return b.Length >= 0x10 + Info && BinaryPrimitives.ReadUInt32LittleEndian(b[(0x10 + 0x0C)..]) == 0 ? BankForm.HeaderOnly : BankForm.Embedded;
    }

    public static int Channels(byte[] bwav) => BinaryPrimitives.ReadUInt16LittleEndian(bwav.AsSpan(0x0E));
    public static int Codec(byte[] bwav) => BinaryPrimitives.ReadUInt16LittleEndian(bwav.AsSpan(0x10));
    public static bool Loops(byte[] bwav) => BinaryPrimitives.ReadUInt32LittleEndian(bwav.AsSpan(0x10 + 0x3C)) != 0xFFFFFFFF;
    public static uint Crc(byte[] bwav) => BinaryPrimitives.ReadUInt32LittleEndian(bwav.AsSpan(8));
}
