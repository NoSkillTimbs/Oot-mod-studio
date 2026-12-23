using System.Numerics;

namespace OotModStudio.Import.Anim.Hkx;

/// A skeleton from an hkaAnimationContainer (Havok's own space: Z up, game units).
public sealed class HkxSkeleton
{
    public required string Name { get; init; }
    public required string[] Bones { get; init; }
    public required int[] Parents { get; init; }
    public required QsTransform[] ReferencePose { get; init; }
    public int Index(string bone) => Array.IndexOf(Bones, bone);

    /// Model-space rest transforms (row-vector matrices).
    public Matrix4x4[] RestWorld()
    {
        var w = new Matrix4x4[Bones.Length];
        for (int i = 0; i < w.Length; i++) { int p = Parents[i]; w[i] = p >= 0 && p < i ? ReferencePose[i].Matrix * w[p] : ReferencePose[i].Matrix; }
        return w;
    }
}

public sealed record HkxAnnotation(float Time, string Text, string Track);

/// One animation: decoded (when its compression is supported) and sampled per frame.
public sealed class HkxAnimation
{
    public required string Class { get; init; }
    public required float Duration { get; init; }
    public required int Tracks { get; init; }
    public int FloatTracks { get; init; }
    /// Sampled frames including the last (a 1 s clip at 30 fps has 31).
    public int Frames { get; init; }
    public float FrameDuration { get; init; } = 1f / 30;
    public float Fps => FrameDuration > 0 ? 1f / FrameDuration : 30;
    public List<HkxAnnotation> Annotations { get; } = [];
    /// Bone name per transform track, when the file names its tracks (annotation track names), else null.
    public string[]? TrackNames { get; init; }
    /// Root motion (hkaDefaultAnimatedReferenceFrame): samples of translation (xyz) and rotation about Up (w, radians).
    public Vector4[] MotionSamples { get; init; } = [];
    public Vector4 MotionUp { get; init; } = Vector4.UnitZ;
    public float MotionDuration { get; init; }
    /// Why it can't be sampled (unsupported compression, bad data), or null.
    public string? Error { get; init; }
    public string Detail { get; init; } = "";
    public List<string> Warnings { get; } = [];
    internal HkSpline? Spline { get; init; }
    internal QsTransform[]? Interleaved { get; init; }
    internal string Id { get; init; } = "";
    public bool CanSample => Error == null && (Spline != null || Interleaved != null);

    /// Track transforms at a frame (fractional frames interpolate).
    public QsTransform[] Sample(float frame)
    {
        var r = new QsTransform[Tracks];
        if (Spline != null) { Spline.Sample(frame, r); return r; }
        if (Interleaved != null)
        {
            frame = Math.Clamp(frame, 0, Math.Max(0, Frames - 1));
            int f0 = (int)frame, f1 = Math.Min(f0 + 1, Frames - 1);
            float u = frame - f0;
            for (int t = 0; t < Tracks; t++)
            {
                var a = Interleaved[f0 * Tracks + t];
                if (u <= 0 || f1 == f0) { r[t] = a; continue; }
                var b = Interleaved[f1 * Tracks + t];
                r[t] = new QsTransform(Vector3.Lerp(a.T, b.T, u), Quaternion.Normalize(Quaternion.Slerp(a.R, b.R, u)), Vector3.Lerp(a.S, b.S, u));
            }
            return r;
        }
        throw new InvalidOperationException(Error ?? "animation can't be sampled");
    }

    /// The root motion at a frame as a transform (identity when the clip has none).
    public QsTransform Motion(float frame)
    {
        if (MotionSamples.Length == 0) return QsTransform.Identity;
        float time = frame * FrameDuration;
        float x = MotionSamples.Length == 1 || MotionDuration <= 0 ? 0 : Math.Clamp(time / MotionDuration, 0, 1) * (MotionSamples.Length - 1);
        int i0 = (int)x, i1 = Math.Min(i0 + 1, MotionSamples.Length - 1);
        var s = Vector4.Lerp(MotionSamples[i0], MotionSamples[i1], x - i0);
        var up = new Vector3(MotionUp.X, MotionUp.Y, MotionUp.Z);
        if (up.LengthSquared() < 1e-6f) up = Vector3.UnitZ;
        return new QsTransform(new Vector3(s.X, s.Y, s.Z), Quaternion.CreateFromAxisAngle(Vector3.Normalize(up), s.W), Vector3.One);
    }
}

public sealed class HkxBinding
{
    public string? OriginalSkeletonName { get; init; }
    /// Index into <see cref="HkxFile.Animations"/>, or -1.
    public int Animation { get; init; } = -1;
    public short[] TrackToBone { get; init; } = [];
    public short[] FloatTrackToSlot { get; init; } = [];
    /// 0 normal, 1 additive (deprecated), 2 additive.
    public int BlendHint { get; init; }
}

/// Everything animation-related in a Havok file (binary packfile or XML), read with <see cref="HkPackfile"/> /
/// <see cref="HkXml"/>.
public sealed class HkxFile
{
    public string File { get; init; } = "";
    public required IHkDocument Doc { get; init; }
    public List<HkxSkeleton> Skeletons { get; } = [];
    public List<HkxAnimation> Animations { get; } = [];
    public List<HkxBinding> Bindings { get; } = [];
    public List<string> Warnings { get; } = [];

    public static HkxFile Load(string file) => Load(System.IO.File.ReadAllBytes(file), file);

    public static IHkDocument Open(byte[] data)
    {
        if (HkPackfile.IsPackfile(data)) return new HkPackfile(data);
        if (HkXml.IsXml(data)) return new HkXml(data);
        if (data.Length >= 8 && (data.AsSpan(4, 4).SequenceEqual("TAG0"u8) || data.AsSpan(4, 4).SequenceEqual("TAG "u8)))
            throw new NotSupportedException("This animation comes from a newer version of Havok (a tagfile, 2012 or later), which can't be read here yet. Convert it to .fbx or .glb with a tool made for its game and import that.");
        throw new InvalidDataException("Not a Havok file (no packfile magic, XML or tagfile header).");
    }

    public static HkxFile Load(byte[] data, string name = "")
    {
        var doc = Open(data);
        var f = new HkxFile { File = name, Doc = doc };
        // containers: from the root's named variants, else any hkaAnimationContainer in the file
        var containers = new List<HkNode>();
        if (doc.Root is { Class: "hkRootLevelContainer" } root)
            foreach (var v in root.StructArray("namedVariants", "hkRootLevelContainer::NamedVariant"))
                if (v.Ref("variant") is { Class: "hkaAnimationContainer" } c) containers.Add(c);
        if (containers.Count == 0) containers.AddRange(doc.Objects.Where(o => o.Class == "hkaAnimationContainer"));
        var seenAnim = new Dictionary<string, int>();
        foreach (var c in containers)
        {
            foreach (var s in c.RefArray("skeletons")) if (s != null) f.Skeletons.Add(ReadSkeleton(s));
            foreach (var a in c.RefArray("animations"))
            {
                if (a == null || seenAnim.ContainsKey(a.Id)) continue;
                seenAnim[a.Id] = f.Animations.Count;
                f.Animations.Add(ReadAnimation(a));
            }
            foreach (var b in c.RefArray("bindings"))
            {
                if (b == null) continue;
                var an = b.Ref("animation");
                int ai = -1;
                if (an != null && !seenAnim.TryGetValue(an.Id, out ai)) { ai = f.Animations.Count; seenAnim[an.Id] = ai; f.Animations.Add(ReadAnimation(an)); }
                f.Bindings.Add(new HkxBinding
                {
                    OriginalSkeletonName = b.Str("originalSkeletonName"), Animation = ai,
                    TrackToBone = b.I16Array("transformTrackToBoneIndices"), FloatTrackToSlot = b.I16Array("floatTrackToFloatSlotIndices"),
                    BlendHint = b.Int("blendHint"),
                });
            }
        }
        return f;
    }

    static HkxSkeleton ReadSkeleton(HkNode s)
    {
        var bones = s.StructArray("bones", "hkaBone").Select((b, i) => b.Str("name") ?? $"bone{i}").ToArray();
        var parents = s.I16Array("parentIndices").Select(p => (int)p).ToArray();
        var pose = s.QsArray("referencePose");
        if (parents.Length != bones.Length) Array.Resize(ref parents, bones.Length);
        if (pose.Length != bones.Length)
        {
            int old = pose.Length;
            Array.Resize(ref pose, bones.Length);
            for (int i = old; i < pose.Length; i++) pose[i] = QsTransform.Identity;
        }
        for (int i = 0; i < parents.Length; i++) if (parents[i] >= i) parents[i] = -1;   // parents come first in Havok skeletons
        return new HkxSkeleton { Name = s.Str("name") ?? "", Bones = bones, Parents = parents, ReferencePose = pose };
    }

    static HkxAnimation ReadAnimation(HkNode a)
    {
        string cls = a.Class;
        float dur = a.Real("duration");
        int tracks = a.Int("numberOfTransformTracks"), ftracks = a.Int("numberOfFloatTracks");
        var ann = new List<HkxAnnotation>();
        var trackNames = new List<string>();
        try
        {
            foreach (var t in a.StructArray("annotationTracks", "hkaAnnotationTrack"))
            {
                string track = t.Str("trackName") ?? "";
                trackNames.Add(track);
                foreach (var x in t.StructArray("annotations", "hkaAnnotationTrack::Annotation")) ann.Add(new HkxAnnotation(x.Real("time"), x.Str("text") ?? "", track));
            }
        }
        catch (Exception) { }
        Vector4[] motion = []; Vector4 up = Vector4.UnitZ; float mdur = 0;
        if (a.Ref("extractedMotion") is { Class: "hkaDefaultAnimatedReferenceFrame" } m)
        {
            try { motion = m.Vec4Array("referenceFrameSamples"); up = m.Vec4("up"); mdur = m.Real("duration"); } catch (Exception) { }
        }
        HkSpline? spline = null; QsTransform[]? inter = null; string? err = null; int frames = 0; float fd = 1f / 30; string detail = "";
        var warn = new List<string>();
        try
        {
            switch (cls)
            {
                case "hkaSplineCompressedAnimation":
                    spline = new HkSpline(a);
                    frames = spline.Frames; fd = spline.FrameDuration > 0 ? spline.FrameDuration : (frames > 1 ? dur / (frames - 1) : fd);
                    detail = $"{spline.Blocks} block(s) of up to {spline.MaxFramesPerBlock} frames; rotations {string.Join("/", spline.RotationKinds)}; splines: {spline.PositionSplines} position, {spline.RotationSplines} rotation, {spline.ScaleSplines} scale";
                    warn.AddRange(spline.Warnings);
                    break;
                case "hkaInterleavedUncompressedAnimation":
                    inter = a.QsArray("transforms");
                    frames = tracks > 0 ? inter.Length / tracks : 0;
                    if (frames == 0) err = "no frames";
                    fd = frames > 1 ? dur / (frames - 1) : fd;
                    detail = "uncompressed";
                    break;
                default:
                    err = $"{cls} isn't decoded (only spline-compressed and interleaved uncompressed animations are)";
                    break;
            }
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException)
        {
            err = e.Message; spline = null; inter = null;
        }
        if (frames <= 0 && err == null) frames = Math.Max(1, (int)MathF.Round(dur * 30) + 1);
        var r = new HkxAnimation
        {
            Class = cls, Duration = dur, Tracks = tracks, FloatTracks = ftracks, Frames = frames, FrameDuration = fd, Error = err, Detail = detail,
            Spline = spline, Interleaved = inter, Id = a.Id,
            TrackNames = trackNames.Count == tracks && tracks > 0 && trackNames.All(n => n.Length > 0) ? trackNames.ToArray() : null, MotionSamples = motion, MotionUp = up, MotionDuration = mdur,
        };
        r.Annotations.AddRange(ann.OrderBy(x => x.Time));
        r.Warnings.AddRange(warn);
        return r;
    }

    /// The binding for an animation (null when none).
    public HkxBinding? BindingFor(int anim) => Bindings.FirstOrDefault(b => b.Animation == anim);

    /// Class names and how many objects of each, in file order.
    public List<(string Class, int Count)> ClassCounts() =>
        Doc.Objects.GroupBy(o => o.Class).Select(g => (g.Key, g.Count())).ToList();
}
