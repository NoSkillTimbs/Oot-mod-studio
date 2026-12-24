using System.Buffers.Binary;
using OotModStudio.Import.Write;

namespace OotModStudio.Import.Anim;

/// One animation curve exactly as the file stores it (header fields plus the raw frame and key bytes).
///
/// OoT 1.1.1 stores every skeletal curve "value keyed" (flag 0x4000), mostly Hermite (curve type bits 0x70 = 0):
///   frames: frame type (flags &amp; 3) 0 = f32, 1 = s16 / 32 (u16 * Scale with flag 0x400), 2 = u8 (u8 * Scale with 0x400)
///   keys:   key type ((flags &gt;&gt; 2) &amp; 3) 0 = f32, 1 = u16, 2 = u8. Quantized keys start with [slopeScale f32][slopeOffset f32],
///           then per key [value q][slope q]: value = q * Offset + Delta, slope = q * slopeScale + slopeOffset (per frame).
/// Vanilla flags seen: 0x480A (u8 frames, u8 keys), 0x4805 (s16 frames, u16 keys), 0x4809 (s16 frames, u8 keys),
/// 0x4081 (s16 frames, f32 xyzw quaternion keys, 16 bytes per key; Syroot reads only half of these).
public sealed class FskaCurve
{
    public ushort Flags;
    public uint Target;           // AnimDataOffset: 4/8/12 scale, 16/20/24 translate, 32/36/40/44 rotate
    public float Start, End, Scale, Offset, Delta;
    public uint Pad;
    public int Count;
    public byte[] FrameData = [];
    public byte[] KeyData = [];

    public int KeyType => (Flags >> 2) & 3;
    public int CurveType => Flags & 0x70;
    public bool IsBool => CurveType is 0x60 or 0x70;

    public static int FrameBytes(ushort flags, int count) => count * ((flags & 3) switch { 0 => 4, 1 => 2, _ => 1 });

    public static int KeyBytes(ushort flags, int count)
    {
        int type = flags & 0x70, kt = (flags >> 2) & 3;
        int ks = kt switch { 0 => 4, 1 => 2, _ => 1 };
        if (type is 0x60 or 0x70) return ((count >> 5) + 1) * 4;
        if ((flags & 0x4000) != 0)
        {
            // 0x80: a quaternion curve (one xyzw key per frame key; Player cutscene clavicles with rotation mode 0x2000)
            if ((flags & 0x80) != 0) return count * 4 * ks;
            if (type == 0) return (kt != 0 ? 8 : 0) + count * 2 * ks;
            if (type == 0x20) return count * 2 * ks;
            return count * ks;
        }
        int per = type switch { 0 => 4, 0x10 or 0x20 => 2, _ => 1 };
        return count * per * ks;
    }

    /// Bytes the game reserves to bake this curve (FSKA BakedSize is the sum over all curves).
    public uint BakeSize()
    {
        int first = (int)MathF.Floor(Start);
        if (CurveType < 0x40)
        {
            int n = (int)(MathF.Floor(End) + 1) - first + 1;
            return n > 2 ? (uint)(Align8(4 * n) + 24) : 0;
        }
        int m = (int)MathF.Floor(End) - first + 1;
        if (m <= 2) return 0;
        int size = IsBool ? ((m + 31) & -32) / 8 : KeyType == 2 ? m : KeyType == 1 ? m * 2 : m * 4;
        return (uint)(Align8(size) + 16);
    }

    static int Align8(int v) => (v + 7) & ~7;
}

/// One bone's track in an FSKA as stored.
public sealed class FskaBone
{
    public string Name = "";
    public uint Flags;                 // base 0x38 (S R T), curve bits 0x40..0x8000, transform bits (SSC, ScaleOne, RotateZero, TranslateZero)
    public byte BeginRotate = 3, BeginTranslate = 6, BeginBaseTranslate = 7;
    public int BeginCurve;
    public float[] Base = [];          // scale xyz (if 0x8), rotate xyzw (if 0x10), translate xyz (if 0x20)
    public readonly List<FskaCurve> Curves = [];

    public const uint BaseScale = 0x8, BaseRotate = 0x10, BaseTranslate = 0x20;
    public const uint SegmentScaleCompensate = 0x800000, ScaleOne = 0x3000000, RotateZero = 0x4000000, TranslateZero = 0x8000000;

    public static int BaseFloats(uint flags) => ((flags & BaseScale) != 0 ? 3 : 0) + ((flags & BaseRotate) != 0 ? 4 : 0) + ((flags & BaseTranslate) != 0 ? 3 : 0);

    /// The curve flag bit for an AnimDataOffset (4 → ScaleX 0x40 … 44 → RotateW 0x1000, 16 → TranslateX 0x2000 …).
    public static uint CurveBit(uint target) => target switch
    {
        4 => 0x40, 8 => 0x80, 12 => 0x100, 32 => 0x200, 36 => 0x400, 40 => 0x800, 44 => 0x1000, 16 => 0x2000, 20 => 0x4000, 24 => 0x8000, _ => 0,
    };
}

/// A skeletal animation (FSKA) as stored: enough to write it back byte for byte.
public sealed class FskaClip
{
    public string Name = "";
    public string Path = "";
    public uint Flags = 0x1204;        // vanilla: Euler XYZ (0x1000), Maya scale (0x200), loop (0x4)
    public int FrameCount;
    public uint BakedSize;
    public ushort[] BindIndices = [];
    public readonly List<FskaBone> Bones = [];

    public bool Loop { get => (Flags & 4) != 0; set => Flags = value ? Flags | 4 : Flags & ~4u; }
    public int CurveCount => Bones.Sum(b => b.Curves.Count);

    /// Recomputes BakedSize and every bone's BeginCurve (call after editing curves).
    public void Finish()
    {
        int c = 0;
        foreach (var b in Bones) { b.BeginCurve = c; c += b.Curves.Count; }
        BakedSize = (uint)Bones.Sum(b => b.Curves.Sum(x => (long)x.BakeSize()));
        if (BindIndices.Length != Bones.Count) BindIndices = Enumerable.Repeat((ushort)0xFFFF, Bones.Count).ToArray();
    }
}

/// Reads FSKAs out of a decompressed .anim.bfres and serialises them in the game's layout.
public static class Fska
{
    public const int ClipSize = 0x50, BoneSize = 0x38, CurveSize = 0x30;

    public static FskaClip Read(BfresImage img, int at)
    {
        var d = img.Data;
        if (BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at)) != 0x414B5346) throw new InvalidDataException($"No FSKA at {at:X}");
        if (img.Ptr(at + 24) != 0 || img.Ptr(at + 48) != 0 || img.U16(at + 78) != 0) throw new NotSupportedException("FSKA with a bind skeleton or user data");
        var c = new FskaClip
        {
            Flags = img.U32(at + 4),
            Name = img.InlineString(img.U64(at + 8)) ?? "",
            Path = img.InlineString(img.U64(at + 16)) ?? "",
            FrameCount = (int)img.U32(at + 64),
            BakedSize = img.U32(at + 72),
        };
        int nb = img.U16(at + 76);
        int bind = img.Ptr(at + 32), arr = img.Ptr(at + 40);
        c.BindIndices = new ushort[nb];
        for (int i = 0; i < nb; i++) c.BindIndices[i] = img.U16(bind + i * 2);
        for (int i = 0; i < nb; i++)
        {
            int o = arr + i * BoneSize;
            if (img.U64(o + 24) != 0 || img.U64(o + 32) != 0 || img.U16(o + 52) != 0) throw new NotSupportedException("Bone animation with user data");
            var b = new FskaBone
            {
                Name = img.InlineString(img.U64(o)) ?? "",
                Flags = img.U32(o + 40),
                BeginRotate = d[o + 44], BeginTranslate = d[o + 45], BeginBaseTranslate = d[o + 47],
                BeginCurve = (int)img.U32(o + 48),
            };
            int bd = img.Ptr(o + 16);
            int nf = FskaBone.BaseFloats(b.Flags);
            b.Base = new float[bd != 0 ? nf : 0];
            for (int k = 0; k < b.Base.Length; k++) b.Base[k] = BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(bd + k * 4));
            int ca = img.Ptr(o + 8), nc = d[o + 46];
            for (int k = 0; k < nc; k++)
            {
                int cv = ca + k * CurveSize;
                var cu = new FskaCurve
                {
                    Flags = img.U16(cv + 16), Count = img.U16(cv + 18), Target = img.U32(cv + 20),
                    Start = F(cv + 24), End = F(cv + 28), Scale = F(cv + 32), Offset = F(cv + 36), Delta = F(cv + 40), Pad = img.U32(cv + 44),
                };
                int fo = img.Ptr(cv), ko = img.Ptr(cv + 8);
                cu.FrameData = d.AsSpan(fo, FskaCurve.FrameBytes(cu.Flags, cu.Count)).ToArray();
                cu.KeyData = d.AsSpan(ko, FskaCurve.KeyBytes(cu.Flags, cu.Count)).ToArray();
                b.Curves.Add(cu);
            }
            c.Bones.Add(b);
        }
        return c;
        float F(int o) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(o));
    }

    /// How many clips the file has.
    public static int Count(BfresImage img) => img.U16(0xE2);

    /// The clips' names alone (reading the clips of Link's sets took 15 seconds).
    public static List<string> Names(BfresImage img)
    {
        int arr = img.Ptr(0x58), n = img.U16(0xE2);
        return Enumerable.Range(0, n).Select(i => img.InlineString(img.U64(arr + i * ClipSize + 8)) ?? "").ToList();
    }

    /// All FSKAs of the file, in order.
    public static List<FskaClip> ReadAll(BfresImage img)
    {
        int arr = img.Ptr(0x58), n = img.U16(0xE2);
        var res = new List<FskaClip>(n);
        for (int i = 0; i < n; i++) res.Add(Read(img, arr + i * ClipSize));
        return res;
    }

    /// Writes the clip's body (bind indices, bone array, base data, curves, frame and key data) at the writer's
    /// position in the vanilla order, and fills the 0x50-byte FSKA struct at <paramref name="structAt"/> (already reserved).
    /// Returns the start of the body.
    public static int WriteBody(AnimBuffer w, FskaClip c, int structAt, Func<string, int> str)
    {
        w.Align(8);
        int body = w.Position;
        int bind = w.Position;
        foreach (var v in c.BindIndices) w.U16(v);
        w.Align(8);
        int bones = w.Reserve(c.Bones.Count * BoneSize);
        for (int i = 0; i < c.Bones.Count; i++)
        {
            var b = c.Bones[i];
            w.Align(8);
            int baseAt = 0;
            if (b.Base.Length > 0) { baseAt = w.Position; foreach (var f in b.Base) w.F32(f); }
            w.Align(8);
            int curves = b.Curves.Count > 0 ? w.Reserve(b.Curves.Count * CurveSize) : 0;
            for (int k = 0; k < b.Curves.Count; k++)
            {
                var cu = b.Curves[k];
                w.Align(8); int fr = w.Position; w.Bytes(cu.FrameData);
                w.Align(8); int ky = w.Position; w.Bytes(cu.KeyData);
                int cv = curves + k * CurveSize;
                w.PtrAt(cv, fr); w.PtrAt(cv + 8, ky);
                w.U16At(cv + 16, cu.Flags); w.U16At(cv + 18, (ushort)cu.Count); w.U32At(cv + 20, cu.Target);
                w.F32At(cv + 24, cu.Start); w.F32At(cv + 28, cu.End); w.F32At(cv + 32, cu.Scale); w.F32At(cv + 36, cu.Offset); w.F32At(cv + 40, cu.Delta); w.U32At(cv + 44, cu.Pad);
            }
            int o = bones + i * BoneSize;
            w.StringAt(o, b.Name, str); w.PtrAt(o + 8, curves); w.PtrAt(o + 16, baseAt); w.PtrAt(o + 24, 0, true); w.PtrAt(o + 32, 0, true);
            w.U32At(o + 40, b.Flags); w.U8At(o + 44, b.BeginRotate); w.U8At(o + 45, b.BeginTranslate); w.U8At(o + 46, (byte)b.Curves.Count); w.U8At(o + 47, b.BeginBaseTranslate);
            w.U32At(o + 48, (uint)b.BeginCurve);
        }
        w.Align(8);
        w.BytesAt(structAt, "FSKA"u8); w.U32At(structAt + 4, c.Flags);
        w.StringAt(structAt + 8, c.Name, str); w.StringAt(structAt + 16, c.Path, str);
        w.PtrAt(structAt + 32, c.Bones.Count > 0 ? bind : 0, true); w.PtrAt(structAt + 40, c.Bones.Count > 0 ? bones : 0, true);
        w.PtrAt(structAt + 48, 0, true); w.PtrAt(structAt + 56, 0, true);
        w.U32At(structAt + 64, (uint)c.FrameCount); w.U32At(structAt + 68, (uint)c.CurveCount); w.U32At(structAt + 72, c.BakedSize);
        w.U16At(structAt + 76, (ushort)c.Bones.Count);
        return body;
    }
}
