using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace OotModStudio.Import.Anim.Hkx;

/// A Havok binary packfile (Skyrim LE/SE: hk_2010.2.0-r1, 32- or 64-bit pointers, little-endian).
///
/// Layout: a 0x40-byte header (magic 57E0E057 10C0C010, file version, layout rules {pointer size, little endian,
/// reuse padding, empty base class}, section count, contents section/offset, contents class name section/offset,
/// version string), then one header per section (19-char tag, absolute data start, then the local fixup, global
/// fixup, virtual fixup, exports, imports and end offsets relative to that start; 0x30 bytes, 0x40 from file
/// version 11). Sections: __classnames__ (u32 signature, 0x09, name\0 …), __types__ (usually empty), __data__.
/// Pointers in the data are zero on disk; the fixup tables say where they point: local (src, dst) within the
/// section, global (src, section, dst), virtual (object offset, class name section, class name offset) gives each
/// object's class. Lists end at -1.
///
/// The packfile carries no member layout for its classes, so the members this reader understands are listed in
/// <see cref="Layouts"/> (offsets for 32- and 64-bit pointers, checked against the fixups of real files).
public sealed class HkPackfile : IHkDocument
{
    readonly byte[] _d;
    public int PointerSize { get; }
    public int FileVersion { get; }
    public string Version { get; }
    public string Format => $"binary packfile, {PointerSize * 8}-bit pointers";
    readonly List<Section> _sections = [];
    readonly Dictionary<long, long> _ptr = [];          // (section<<32 | src) -> (section<<32 | dst)
    readonly Dictionary<long, string> _classAt = [];    // (section<<32 | offset) -> class name
    readonly List<HkNode> _objects = [];
    public HkNode? Root { get; }
    public IReadOnlyList<HkNode> Objects => _objects;

    sealed record Section(string Tag, int Start, int Local, int Global, int Virtual, int Exports, int Imports, int End);

    public static bool IsPackfile(ReadOnlySpan<byte> d) =>
        d.Length >= 0x40 && BinaryPrimitives.ReadUInt32LittleEndian(d) == 0x57E0E057 && BinaryPrimitives.ReadUInt32LittleEndian(d[4..]) == 0x10C0C010;

    public HkPackfile(byte[] data)
    {
        _d = data;
        if (!IsPackfile(data)) throw new InvalidDataException("Not a Havok binary packfile (bad magic).");
        FileVersion = I32(0x0C);
        PointerSize = data[0x10];
        if (PointerSize is not (4 or 8)) throw new InvalidDataException($"Unsupported pointer size {PointerSize}.");
        if (data[0x11] != 1) throw new NotSupportedException("Big-endian Havok packfiles (console builds) aren't supported.");
        int nsec = I32(0x14);
        int contentsSec = I32(0x18), contentsOff = I32(0x1C);
        Version = CStr(0x28, 16);
        int off = 0x40;
        if (FileVersion >= 11) off += Math.Max(0, (int)BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(0x3E)));
        int secSize = FileVersion >= 11 ? 0x40 : 0x30;
        if (nsec is < 1 or > 64) throw new InvalidDataException($"Bad section count {nsec}.");
        for (int i = 0; i < nsec; i++, off += secSize)
        {
            if (off + 0x30 > data.Length) throw new InvalidDataException("Truncated section headers.");
            var s = new Section(CStr(off, 19), I32(off + 20), I32(off + 24), I32(off + 28), I32(off + 32), I32(off + 36), I32(off + 40), I32(off + 44));
            if (s.Start < 0 || s.Start + s.End > data.Length) throw new InvalidDataException($"Section {s.Tag} runs past the end of the file.");
            _sections.Add(s);
        }
        for (int si = 0; si < _sections.Count; si++)
        {
            var s = _sections[si];
            if (s.Local >= s.Global) continue;
            for (int o = s.Start + s.Local; o + 8 <= s.Start + s.Global; o += 8)
            {
                int src = I32(o), dst = I32(o + 4);
                if (src != -1) _ptr[Key(si, src)] = Key(si, dst);
            }
            for (int o = s.Start + s.Global; o + 12 <= s.Start + s.Virtual; o += 12)
            {
                int src = I32(o), dsec = I32(o + 4), dst = I32(o + 8);
                if (src != -1) _ptr[Key(si, src)] = Key(dsec, dst);
            }
            for (int o = s.Start + s.Virtual; o + 12 <= s.Start + s.Exports; o += 12)
            {
                int src = I32(o), csec = I32(o + 4), coff = I32(o + 8);
                if (src == -1 || csec < 0 || csec >= _sections.Count) continue;
                string cls = CStr(_sections[csec].Start + coff, 256);
                _classAt[Key(si, src)] = cls;
                _objects.Add(new Node(this, si, src, cls));
            }
        }
        if (contentsSec >= 0 && contentsSec < _sections.Count)
        {
            string cls = _classAt.TryGetValue(Key(contentsSec, contentsOff), out var c) ? c : "hkRootLevelContainer";
            Root = new Node(this, contentsSec, contentsOff, cls);
        }
    }

    static long Key(int sec, int off) => ((long)sec << 32) | (uint)off;
    int I32(int o) => BinaryPrimitives.ReadInt32LittleEndian(_d.AsSpan(o));
    string CStr(int o, int max)
    {
        int e = o;
        while (e < _d.Length && e < o + max && _d[e] != 0) e++;
        return Encoding.ASCII.GetString(_d, o, e - o);
    }

    int Abs(int sec, int off) => _sections[sec].Start + off;
    (int Sec, int Off)? Target(int sec, int off) => _ptr.TryGetValue(Key(sec, off), out long k) ? ((int)(k >> 32), (int)(uint)k) : null;

    // ------------------------------------------------------------------ member layouts

    public readonly record struct Member(int Off32, int Off64, int Size = 4);

    /// Members this reader knows, for hk_2010 (Skyrim). Offsets with 32-bit / 64-bit pointers.
    public static readonly Dictionary<string, Dictionary<string, Member>> Layouts = new()
    {
        ["hkRootLevelContainer"] = new() { ["namedVariants"] = new(0, 0) },
        ["hkRootLevelContainer::NamedVariant"] = new() { ["name"] = new(0, 0), ["className"] = new(4, 8), ["variant"] = new(8, 16) },
        ["hkaAnimationContainer"] = new()
        {
            ["skeletons"] = new(8, 16), ["animations"] = new(20, 32), ["bindings"] = new(32, 48), ["attachments"] = new(44, 64), ["skins"] = new(56, 80),
        },
        ["hkaSkeleton"] = new()
        {
            ["name"] = new(8, 16), ["parentIndices"] = new(12, 24), ["bones"] = new(24, 40), ["referencePose"] = new(36, 56),
            ["referenceFloats"] = new(48, 72), ["floatSlots"] = new(60, 88), ["localFrames"] = new(72, 104),
        },
        ["hkaBone"] = new() { ["name"] = new(0, 0), ["lockTranslation"] = new(4, 8, 1) },
        ["hkaAnimation"] = new()
        {
            ["type"] = new(8, 16), ["duration"] = new(12, 20), ["numberOfTransformTracks"] = new(16, 24), ["numberOfFloatTracks"] = new(20, 28),
            ["extractedMotion"] = new(24, 32), ["annotationTracks"] = new(28, 40),
        },
        ["hkaAnnotationTrack"] = new() { ["trackName"] = new(0, 0), ["annotations"] = new(4, 8) },
        ["hkaAnnotationTrack::Annotation"] = new() { ["time"] = new(0, 0), ["text"] = new(4, 8) },
        ["hkaInterleavedUncompressedAnimation"] = new() { ["transforms"] = new(40, 56), ["floats"] = new(52, 72) },
        ["hkaSplineCompressedAnimation"] = new()
        {
            ["numFrames"] = new(40, 56), ["numBlocks"] = new(44, 60), ["maxFramesPerBlock"] = new(48, 64), ["maskAndQuantizationSize"] = new(52, 68),
            ["blockDuration"] = new(56, 72), ["blockInverseDuration"] = new(60, 76), ["frameDuration"] = new(64, 80),
            ["blockOffsets"] = new(68, 88), ["floatBlockOffsets"] = new(80, 104), ["transformOffsets"] = new(92, 120), ["floatOffsets"] = new(104, 136),
            ["data"] = new(116, 152), ["endian"] = new(128, 168),
        },
        ["hkaAnimationBinding"] = new()
        {
            ["originalSkeletonName"] = new(8, 16), ["animation"] = new(12, 24), ["transformTrackToBoneIndices"] = new(16, 32),
            ["floatTrackToFloatSlotIndices"] = new(28, 48), ["blendHint"] = new(40, 64, 1),
        },
        ["hkaDefaultAnimatedReferenceFrame"] = new()
        {
            ["up"] = new(16, 16, 16), ["forward"] = new(32, 32, 16), ["duration"] = new(48, 48), ["referenceFrameSamples"] = new(52, 56),
        },
    };

    /// Struct sizes for arrays of embedded structs.
    static readonly Dictionary<string, (int S32, int S64)> StructSizes = new()
    {
        ["hkRootLevelContainer::NamedVariant"] = (12, 24),
        ["hkaBone"] = (8, 16),
        ["hkaAnnotationTrack"] = (16, 24),
        ["hkaAnnotationTrack::Annotation"] = (8, 16),
    };

    /// Base classes, so members of hkaAnimation are found from its subclasses.
    static readonly Dictionary<string, string> Bases = new()
    {
        ["hkaInterleavedUncompressedAnimation"] = "hkaAnimation",
        ["hkaSplineCompressedAnimation"] = "hkaAnimation",
        ["hkaDeltaCompressedAnimation"] = "hkaAnimation",
        ["hkaWaveletCompressedAnimation"] = "hkaAnimation",
        ["hkaQuantizedAnimation"] = "hkaAnimation",
        ["hkaMirroredAnimation"] = "hkaAnimation",
    };

    Member? Find(string cls, string member)
    {
        for (string? c = cls; c != null; c = Bases.TryGetValue(c, out var b) ? b : null)
            if (Layouts.TryGetValue(c, out var l) && l.TryGetValue(member, out var m)) return m;
        return null;
    }

    sealed class Node(HkPackfile pf, int sec, int off, string cls) : HkNode
    {
        public override string Class => cls;
        public override string Id => $"{sec}:{off}";

        int At(string member)
        {
            var m = pf.Find(cls, member) ?? throw new NotSupportedException($"{cls}.{member} isn't a member this reader knows.");
            return off + (pf.PointerSize == 8 ? m.Off64 : m.Off32);
        }
        int Size(string member) => pf.Find(cls, member)?.Size ?? 4;

        public override int Int(string member)
        {
            int a = pf.Abs(sec, At(member));
            return Size(member) == 1 ? (sbyte)pf._d[a] : pf.I32(a);
        }
        public override float Real(string member) => BitConverter.Int32BitsToSingle(pf.I32(pf.Abs(sec, At(member))));
        public override Vector4 Vec4(string member) => pf.V4(pf.Abs(sec, At(member)));

        public override string? Str(string member) => pf.Target(sec, At(member)) is { } t ? pf.CStr(pf.Abs(t.Sec, t.Off), 4096) : null;

        public override HkNode? Ref(string member) => pf.ObjectAt(pf.Target(sec, At(member)));

        (int Sec, int Abs, int Count) Arr(string member)
        {
            int slot = At(member);
            int count = pf.I32(pf.Abs(sec, slot + pf.PointerSize));
            if (count <= 0) return (sec, 0, 0);
            var t = pf.Target(sec, slot) ?? throw new InvalidDataException($"{cls}.{member}: {count} elements but no data pointer.");
            int abs = pf.Abs(t.Sec, t.Off);
            return (t.Sec, abs, count);
        }

        T[] Read<T>(string member, int stride, Func<int, T> read)
        {
            var (_, abs, n) = Arr(member);
            if (n == 0) return [];
            if ((long)abs + (long)n * stride > pf._d.Length) throw new InvalidDataException($"{cls}.{member} runs past the end of the file.");
            var r = new T[n];
            for (int i = 0; i < n; i++) r[i] = read(abs + i * stride);
            return r;
        }

        public override short[] I16Array(string member) => Read(member, 2, a => BinaryPrimitives.ReadInt16LittleEndian(pf._d.AsSpan(a)));
        public override uint[] U32Array(string member) => Read(member, 4, a => BinaryPrimitives.ReadUInt32LittleEndian(pf._d.AsSpan(a)));
        public override byte[] U8Array(string member)
        {
            var (_, abs, n) = Arr(member);
            if (n == 0) return [];
            if ((long)abs + n > pf._d.Length) throw new InvalidDataException($"{cls}.{member} runs past the end of the file.");
            return pf._d.AsSpan(abs, n).ToArray();
        }
        public override Vector4[] Vec4Array(string member) => Read(member, 16, pf.V4);
        public override QsTransform[] QsArray(string member) => Read(member, 48, a =>
        {
            var t = pf.V4(a); var r = pf.V4(a + 16); var s = pf.V4(a + 32);
            return new QsTransform(new Vector3(t.X, t.Y, t.Z), new Quaternion(r.X, r.Y, r.Z, r.W), new Vector3(s.X, s.Y, s.Z));
        });

        public override List<HkNode?> RefArray(string member)
        {
            var (s, abs, n) = Arr(member);
            var r = new List<HkNode?>(n);
            int rel = abs - pf._sections[s].Start;
            for (int i = 0; i < n; i++) r.Add(pf.ObjectAt(pf.Target(s, rel + i * pf.PointerSize)));
            return r;
        }

        public override List<HkNode> StructArray(string member, string structClass)
        {
            var (s, abs, n) = Arr(member);
            var sz = StructSizes.TryGetValue(structClass, out var z) ? (pf.PointerSize == 8 ? z.S64 : z.S32) : throw new NotSupportedException("Unknown struct " + structClass);
            int rel = abs - pf._sections[s].Start;
            var r = new List<HkNode>(n);
            for (int i = 0; i < n; i++) r.Add(new Node(pf, s, rel + i * sz, structClass));
            return r;
        }
    }

    Vector4 V4(int a) => new(BitConverter.Int32BitsToSingle(I32(a)), BitConverter.Int32BitsToSingle(I32(a + 4)), BitConverter.Int32BitsToSingle(I32(a + 8)), BitConverter.Int32BitsToSingle(I32(a + 12)));

    HkNode? ObjectAt((int Sec, int Off)? t)
    {
        if (t is not { } p) return null;
        string cls = _classAt.TryGetValue(Key(p.Sec, p.Off), out var c) ? c : "?";
        return new Node(this, p.Sec, p.Off, cls);
    }
}
