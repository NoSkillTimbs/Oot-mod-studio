using OotModStudio.Import.Write;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Anim;

/// Writer checks on vanilla archives.
public static class AnimRoundTrip
{
    public sealed record Result(string Name, int Clips, bool SkeletalOnly, bool? BytesEqual, string? FirstDifference, bool RelocSlotsEqual, int Mismatched, string? Error)
    {
        public override string ToString() =>
            Error != null ? $"{Name}: ERROR {Error}" :
            $"{Name}: {Clips} clips, " + (SkeletalOnly ? BytesEqual == true ? "rebuild byte-identical" : $"rebuild differs at {FirstDifference}" + (RelocSlotsEqual ? " (relocation slots equal)" : "") : "has other sections (patch only)") +
            $", patch-replace-all {(Mismatched == 0 ? "samples identical" : $"{Mismatched} sample mismatches")}";
    }

    public static bool IsSkeletalOnly(BfresImage img)
    {
        for (int o = 0x68; o < 0xA8; o += 8) if (img.U64(o) != 0) return false;   // material, visibility, shape, scene anims
        return img.U64(0x28) == 0 && img.U64(0xB8) == 0 && img.U16(0xEC) == 0;
    }

    /// (1) skeletal-only archives: <see cref="AnimArchiveWriter.Rebuild"/> from the parsed clips, compared byte for byte;
    /// (2) every archive: <see cref="AnimArchiveWriter.Patch"/> replacing every clip by its parsed self, then every
    /// curve of every clip sampled through the preview's loader at each key and midpoint, compared with the original.
    public static Result Check(string name, byte[] plain, bool samples = true)
    {
        try
        {
            var img = new BfresImage(plain);
            var clips = Fska.ReadAll(img);
            bool skelOnly = IsSkeletalOnly(img);
            bool? equal = null; string? diff = null; bool relocEqual = false;
            if (skelOnly)
            {
                string file = img.InlineString(img.U64(0x20)) ?? name;
                var again = AnimArchiveWriter.Rebuild(plain, file, Fska.ReadAll(img), AnimArchiveWriter.PoolOrder(img));
                equal = again.AsSpan().SequenceEqual(plain);
                if (equal == false)
                {
                    int i = 0x20;   // past the size / name fields
                    while (i < Math.Min(again.Length, plain.Length) && again[i] == plain[i]) i++;
                    diff = $"0x{i:X} (sizes {again.Length:X}/{plain.Length:X})";
                    try
                    {
                        var a = new BfresImage(again);
                        relocEqual = a.Pointers.Keys.SequenceEqual(img.Pointers.Keys.Where(k => img.U64(k) != 0));
                    }
                    catch { }
                }
            }
            int mism = 0;
            if (samples)
            {
                var patched = AnimArchiveWriter.Patch(plain, clips.Select(c => new AnimArchiveWriter.Edit(c.Name, c)).ToList());
                mism = CompareSamples(plain, patched);
                // the patched file must parse to the same clips
                var back = Fska.ReadAll(new BfresImage(patched));
                for (int i = 0; i < clips.Count; i++) if (!Same(clips[i], back[i])) mism++;
            }
            return new Result(name, clips.Count, skelOnly, equal, diff, relocEqual, mism, null);
        }
        catch (Exception e) { return new Result(name, 0, false, null, null, false, 0, e.GetType().Name + ": " + e.Message); }
    }

    public static bool Same(FskaClip a, FskaClip b)
    {
        if (a.Name != b.Name || a.Flags != b.Flags || a.FrameCount != b.FrameCount || a.BakedSize != b.BakedSize || a.Bones.Count != b.Bones.Count) return false;
        if (!a.BindIndices.SequenceEqual(b.BindIndices)) return false;
        for (int i = 0; i < a.Bones.Count; i++)
        {
            var x = a.Bones[i]; var y = b.Bones[i];
            if (x.Name != y.Name || x.Flags != y.Flags || x.BeginCurve != y.BeginCurve || !x.Base.SequenceEqual(y.Base) || x.Curves.Count != y.Curves.Count) return false;
            for (int k = 0; k < x.Curves.Count; k++)
            {
                var p = x.Curves[k]; var q = y.Curves[k];
                if (p.Flags != q.Flags || p.Target != q.Target || p.Count != q.Count || p.Start != q.Start || p.End != q.End || p.Offset != q.Offset || p.Delta != q.Delta || p.Scale != q.Scale) return false;
                if (!p.FrameData.AsSpan().SequenceEqual(q.FrameData) || !p.KeyData.AsSpan().SequenceEqual(q.KeyData)) return false;
            }
        }
        return true;
    }

    /// Number of (clip, bone, channel, frame) samples that differ between two archives loaded through the preview.
    public static int CompareSamples(byte[] plainA, byte[] plainB)
    {
        var a = AnimationArchive.Load(plainA);
        var b = AnimationArchive.Load(plainB);
        int bad = 0;
        if (a.Skeletal.Count != b.Skeletal.Count) return int.MaxValue;
        for (int c = 0; c < a.Skeletal.Count; c++)
        {
            var ca = a.Skeletal[c]; var cb = b.Skeletal[c];
            if (ca.Name != cb.Name || ca.FrameCount != cb.FrameCount || ca.Loop != cb.Loop) { bad++; continue; }
            for (int t = 0; t < ca.Tracks.Count; t++)
            {
                var ta = ca.Tracks[t]; var tb = cb.Tracks[t];
                for (float f = 0; f <= ca.FrameCount; f += 0.5f)
                    for (int ch = 0; ch < 10; ch++)
                    {
                        float va = ta.Value(ch, f, 0), vb = tb.Value(ch, f, 0);
                        if (BitConverter.SingleToInt32Bits(va) != BitConverter.SingleToInt32Bits(vb)) bad++;
                    }
            }
        }
        return bad;
    }
}
