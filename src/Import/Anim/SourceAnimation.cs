using System.Numerics;
using A = Assimp;

namespace OotModStudio.Import.Anim;

/// A skeleton from another game or tool (FBX / GLB / glTF / DAE / .blend) with its rest pose and animations,
/// converted to metres and Y up the same way <see cref="Source.ModelImporter"/> converts models.
public sealed class SourceSkeleton
{
    public sealed record Joint(string Name, int Parent, Matrix4x4 RestLocal, Matrix4x4 RestWorld);

    public string File { get; init; } = "";
    public List<Joint> Joints { get; } = [];
    public List<SourceClip> Clips { get; } = [];
    public List<string> Warnings { get; } = [];
    public string Space { get; set; } = "";
    public int Index(string name) => Joints.FindIndex(j => j.Name == name);

    /// A game skeleton and one of its clips as a source (for converting a game clip with <see cref="AnimRetarget"/>):
    /// joints are the model's bones at bind, frames are the clip sampled the way the Characters tab plays it.
    public static SourceSkeleton FromGame(Preview.PreviewModel model, Preview.Animation.SkeletalClip clip)
    {
        var sk = new SourceSkeleton { File = model.Name, Space = "game skeleton" };
        foreach (var b in model.Bones)
            sk.Joints.Add(new Joint(b.Name, b.Parent, Preview.PreviewModel.Local(b.Scale, b.Rotation, b.Translation), b.BindWorld));
        var binding = Preview.Animation.ClipBinding.Same(clip, model);
        int n = clip.FrameCount;
        var local = new Matrix4x4[n + 1][];
        for (int f = 0; f <= n; f++)
        {
            var p = Preview.Pose.Bind(model);
            clip.Sample(f, p, binding);
            var row = new Matrix4x4[model.Bones.Count];
            for (int i = 0; i < row.Length; i++) row[i] = Preview.PreviewModel.Local(p.Scale[i], p.Rotation[i], p.Translation[i]);
            local[f] = row;
        }
        var sc = new SourceClip { Name = clip.Name, FrameCount = n, Fps = 30, Local = local };
        foreach (var e in binding.Bones) if (e.TargetBone >= 0) sc.Animated.Add(e.TargetBone);
        sk.Clips.Add(sc);
        return sk;
    }

    /// A <see cref="SourceModel"/> view (bones only) for <see cref="Rig.BoneMapper"/>.
    public SourceModel AsSourceModel()
    {
        var m = new SourceModel { File = File };
        foreach (var j in Joints) m.Bones.Add(new SourceBone { Name = j.Name, Parent = j.Parent, BindWorld = Source.ModelImporter.Rigid(j.RestWorld) });
        return m;
    }
}

/// One animation of a <see cref="SourceSkeleton"/>, sampled at 30 frames per second: each joint's local transform
/// per frame (joints the clip doesn't animate hold their rest transform).
public sealed class SourceClip
{
    public required string Name { get; init; }
    public required int FrameCount { get; init; }     // frames after the first (a 1 s clip at 30 fps has 30)
    public required float Fps { get; init; }
    public required Matrix4x4[][] Local { get; init; } // [frame][joint]
    public HashSet<int> Animated { get; } = [];
    public float Seconds => FrameCount / Fps;

    public Matrix4x4[] World(SourceSkeleton sk, int frame)
    {
        var l = Local[Math.Clamp(frame, 0, FrameCount)];
        var w = new Matrix4x4[l.Length];
        for (int i = 0; i < l.Length; i++) { int p = sk.Joints[i].Parent; w[i] = p >= 0 ? l[i] * w[p] : l[i]; }
        return w;
    }
}

/// Reads animations with AssimpNet (and Blender for .blend); HKX (Havok packfiles and XML) with
/// <see cref="Hkx.HkxConvert"/>, finding the race's skeleton.hkx next to the animation's folders unless one is given.
public static class SourceAnimationReader
{
    public const float Fps = 30;
    public static readonly string[] Extensions = FileIdentification.AnimationExtensions;

    public static SourceSkeleton Load(string file, IProgress<(double, string)>? progress = null) => Load(file, progress, null);

    /// <param name="hkxSkeleton">For .hkx animations: the skeleton.hkx to use (null = find it).</param>
    public static SourceSkeleton Load(string file, IProgress<(double, string)>? progress, string? hkxSkeleton)
    {
        file = Path.GetFullPath(file);
        if (!File.Exists(file)) throw new FileNotFoundException("Animation file not found", file);
        if (Path.GetExtension(file).Equals(".hkx", StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report((0.1, "Reading " + Path.GetFileName(file)));
            Hkx.HkxConvert.Scene sc;
            try { sc = Hkx.HkxConvert.Load(file, new Hkx.HkxConvert.Options { Skeleton = string.IsNullOrWhiteSpace(hkxSkeleton) ? null : hkxSkeleton }); }
            catch (InvalidDataException e)
            {
                throw new NotSupportedException($"{Path.GetFileName(file)} couldn't be read as a Havok animation: {e.Message} " +
                                                "If it comes from another Havok version, convert it to FBX or glTF with another tool and import that.", e);
            }
            var hk = Hkx.HkxConvert.ToSource(sc, file);
            progress?.Report((0.4, $"{hk.Joints.Count} joints, {hk.Clips.Count} animation(s)"));
            return hk;
        }
        if (Path.GetExtension(file).Equals(".psa", StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report((0.1, "Reading " + Path.GetFileName(file)));
            var ps = PsaReader.Load(file); progress?.Report((0.4, $"{ps.Joints.Count} joints, {ps.Clips.Count} animation(s)"));
            return ps;
        }
        string read = file;
        if (Source.BlendConverter.IsBlend(file)) read = BlendAnimExport.ToGlb(file, progress);
        if (Source.GltfPlain.IsGltf(read)) read = Source.GltfPlain.Prepared(read, OotModStudio.Workspace.ImportCopies.Converted, out _, moves: true);
        string ext = Path.GetExtension(read).ToLowerInvariant(); if (ext == ".vrm") ext = ".glb";
        progress?.Report((0.1, "Reading " + Path.GetFileName(file)));
        A.Scene scene;
        using (var ctx = new A.AssimpContext())
        {
            ctx.SetConfig(new A.Configs.FBXPreservePivotsConfig(false));
            ctx.SetConfig(new A.Configs.RemoveEmptyBonesConfig(false));
            try { scene = ctx.ImportFile(read, A.PostProcessSteps.ValidateDataStructure); }
            catch (A.AssimpException e) { throw new InvalidDataException($"Couldn't read {Path.GetFileName(file)}: {e.Message}", e); }
        }
        if (scene?.RootNode == null) throw new InvalidDataException($"Couldn't read {Path.GetFileName(file)} (no scene).");
        var sk = new SourceSkeleton { File = file };
        var (axes, unit, how) = Space(scene, ext);
        sk.Space = how;

        // joints: animated nodes, skin joints, everything between them and their common ancestor, and their descendants
        var all = new List<A.Node>();
        void Walk(A.Node n) { all.Add(n); foreach (var c in n.Children) Walk(c); }
        Walk(scene.RootNode);
        var byName = new Dictionary<string, A.Node>(StringComparer.Ordinal);
        foreach (var n in all) byName.TryAdd(n.Name ?? "", n);
        var wanted = new HashSet<A.Node>();
        foreach (var an in scene.Animations) foreach (var ch in an.NodeAnimationChannels) if (byName.TryGetValue(ch.NodeName ?? "", out var nd)) wanted.Add(nd);
        foreach (var mesh in scene.Meshes) foreach (var b in mesh.Bones) if (byName.TryGetValue(b.Name ?? "", out var nd)) wanted.Add(nd);
        if (wanted.Count == 0) throw new InvalidDataException($"{Path.GetFileName(file)} has no armature or animated nodes.");
        A.Node? lca = null;
        foreach (var j in wanted) lca = lca == null ? j : Common(lca, j);
        var set = new HashSet<A.Node>();
        foreach (var j in wanted) for (var p = j; p != null; p = p.Parent) { set.Add(p); if (p == lca) break; }
        if (lca == scene.RootNode && !wanted.Contains(lca)) set.Remove(lca);
        foreach (var j in set.ToList()) Desc(j);
        void Desc(A.Node n) { foreach (var c in n.Children) if (c.MeshCount == 0 && set.Add(c)) Desc(c); }
        var nodes = all.Where(set.Contains).ToList();

        // world above the skeleton (armature object transform), so the rest pose is in scene space
        var index = new Dictionary<A.Node, int>();
        var conv = axes * Matrix4x4.CreateScale(unit);
        Matrix4x4.Invert(conv, out var convInv);
        Matrix4x4 Above(A.Node n) { var m = Matrix4x4.Identity; for (var p = n.Parent; p != null; p = p.Parent) m *= ToNum(p.Transform); return m; }
        var rawRestLocal = new Matrix4x4[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            int parent = n.Parent != null && index.TryGetValue(n.Parent, out var pi) ? pi : -1;
            index[n] = i;
            rawRestLocal[i] = parent >= 0 ? ToNum(n.Transform) : ToNum(n.Transform) * Above(n);
            var local = Convert(rawRestLocal[i], parent < 0, conv, convInv);
            var world = parent >= 0 ? local * sk.Joints[parent].RestWorld : local;
            sk.Joints.Add(new SourceSkeleton.Joint(n.Name is { } named ? Source.GltfPlain.Unmarked(named) : $"joint{i}", parent, local, world));
        }
        progress?.Report((0.4, $"{sk.Joints.Count} joints, {scene.AnimationCount} animation(s)"));

        foreach (var an in scene.Animations)
        {
            double tps = an.TicksPerSecond > 0 ? an.TicksPerSecond : 25;
            // Assimp's glTF 2 reader keys in milliseconds whatever TicksPerSecond says (AssimpNet 5.0 beta reports odd rates)
            if (ext is ".glb" or ".gltf") tps = 1000;
            // the last key, not DurationInTicks (some exporters pad the duration or leave it at the scene length)
            double lastKey = 0, firstKey = double.MaxValue;
            foreach (var c in an.NodeAnimationChannels)
            {
                foreach (var k in c.PositionKeys) { lastKey = Math.Max(lastKey, k.Time); firstKey = Math.Min(firstKey, k.Time); }
                foreach (var k in c.RotationKeys) { lastKey = Math.Max(lastKey, k.Time); firstKey = Math.Min(firstKey, k.Time); }
                foreach (var k in c.ScalingKeys) { lastKey = Math.Max(lastKey, k.Time); firstKey = Math.Min(firstKey, k.Time); }
            }
            if (firstKey == double.MaxValue) firstKey = 0;
            double seconds = (lastKey > 0 ? lastKey - firstKey : an.DurationInTicks) / tps;
            int frames = Math.Max(1, (int)Math.Round(seconds * Fps));
            var local = new Matrix4x4[frames + 1][];
            var ch = new Dictionary<int, A.NodeAnimationChannel>();
            foreach (var c in an.NodeAnimationChannels)
                if (byName.TryGetValue(c.NodeName ?? "", out var nd) && index.TryGetValue(nd, out int ji)) ch[ji] = c;
            var clip = new SourceClip { Name = string.IsNullOrEmpty(an.Name) ? $"Animation{sk.Clips.Count}" : CleanName(an.Name), FrameCount = frames, Fps = Fps, Local = local };
            foreach (var k in ch.Keys) clip.Animated.Add(k);
            for (int f = 0; f <= frames; f++)
            {
                double tick = firstKey + f / (double)Fps * tps;
                var row = new Matrix4x4[nodes.Count];
                for (int j = 0; j < nodes.Count; j++)
                {
                    Matrix4x4 raw;
                    if (ch.TryGetValue(j, out var c))
                    {
                        Matrix4x4.Decompose(ToNum(nodes[j].Transform), out var rs, out var rr, out var rt);
                        var s = c.HasScalingKeys ? Lerp3(c.ScalingKeys, tick, rs) : rs;
                        var r = c.HasRotationKeys ? Slerp(c.RotationKeys, tick, rr) : rr;
                        var t = c.HasPositionKeys ? Lerp3(c.PositionKeys, tick, rt) : rt;
                        raw = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
                        if (sk.Joints[j].Parent < 0) raw *= Above(nodes[j]);
                    }
                    else raw = rawRestLocal[j];
                    row[j] = Convert(raw, sk.Joints[j].Parent < 0, conv, convInv);
                }
                local[f] = row;
            }
            sk.Clips.Add(clip);
        }
        if (sk.Clips.Count == 0) sk.Warnings.Add($"{Path.GetFileName(file)} has a skeleton but no animations.");
        return sk;
    }

    static string CleanName(string n)
    {
        int bar = n.LastIndexOf('|');   // FBX "Armature|Action"
        return bar >= 0 && bar + 1 < n.Length ? n[(bar + 1)..] : n;
    }

    /// Local matrices in the converted space: a root's matrix is a world matrix (C⁻¹ M C); a child's local
    /// conjugates the same way, since C⁻¹ (L P) C = (C⁻¹ L C)(C⁻¹ P C).
    static Matrix4x4 Convert(Matrix4x4 m, bool root, Matrix4x4 conv, Matrix4x4 convInv) => convInv * m * conv;

    static (Matrix4x4 Axes, float Unit, string How) Space(A.Scene scene, string ext)
    {
        var axes = Matrix4x4.Identity; float unit = 1; var how = new List<string>();
        var md = scene.Metadata;
        int I(string k, int d) => md != null && md.TryGetValue(k, out var e) && e.Data is { } o ? System.Convert.ToInt32(o) : d;
        double D(string k, double d) => md != null && md.TryGetValue(k, out var e) && e.Data is { } o ? System.Convert.ToDouble(o) : d;
        if (ext == ".fbx")
        {
            int up = I("UpAxis", 1), upS = I("UpAxisSign", 1), front = I("FrontAxis", 2), frontS = I("FrontAxisSign", 1), coord = I("CoordAxis", 0), coordS = I("CoordAxisSign", 1);
            if (up is >= 0 and <= 2 && front is >= 0 and <= 2 && coord is >= 0 and <= 2 && up != front && up != coord && front != coord)
            {
                var m = new Matrix4x4();
                m[coord, 0] = coordS >= 0 ? 1 : -1; m[up, 1] = upS >= 0 ? 1 : -1; m[front, 2] = frontS >= 0 ? 1 : -1; m.M44 = 1;
                axes = m;
                if (!(up == 1 && upS > 0 && front == 2 && coord == 0)) how.Add($"FBX axes up={"XYZ"[up]} converted to Y up");
            }
            double usf = D("UnitScaleFactor", double.NaN);
            if (!double.IsNaN(usf) && usf > 0) { unit = (float)(usf / 100.0); how.Add($"FBX unit {usf:0.###} cm"); }
        }
        else if (ext is ".gltf" or ".glb") how.Add("glTF (metres, Y up)");
        else how.Add($"{ext.TrimStart('.').ToUpperInvariant()} (unit as stored)");
        return (axes, unit, string.Join(", ", how));
    }

    static Matrix4x4 ToNum(Matrix4x4 m) => Matrix4x4.Transpose(m);

    static Vector3 Lerp3(List<A.VectorKey> keys, double t, Vector3 fallback)
    {
        if (keys.Count == 0) return fallback;
        if (t <= keys[0].Time) return V(keys[0].Value);
        for (int i = 0; i + 1 < keys.Count; i++)
            if (t < keys[i + 1].Time)
            {
                double span = keys[i + 1].Time - keys[i].Time;
                float u = span > 0 ? (float)((t - keys[i].Time) / span) : 0;
                return Vector3.Lerp(V(keys[i].Value), V(keys[i + 1].Value), u);
            }
        return V(keys[^1].Value);
        static Vector3 V(Vector3 v) => new(v.X, v.Y, v.Z);
    }

    static Quaternion Slerp(List<A.QuaternionKey> keys, double t, Quaternion fallback)
    {
        if (keys.Count == 0) return fallback;
        if (t <= keys[0].Time) return Q(keys[0].Value);
        for (int i = 0; i + 1 < keys.Count; i++)
            if (t < keys[i + 1].Time)
            {
                double span = keys[i + 1].Time - keys[i].Time;
                float u = span > 0 ? (float)((t - keys[i].Time) / span) : 0;
                return Quaternion.Normalize(Quaternion.Slerp(Q(keys[i].Value), Q(keys[i + 1].Value), u));
            }
        return Q(keys[^1].Value);
        static Quaternion Q(Quaternion q) => Quaternion.Normalize(new Quaternion(q.X, q.Y, q.Z, q.W));
    }

    static A.Node Common(A.Node a, A.Node b)
    {
        var up = new HashSet<A.Node>();
        for (var p = a; p != null; p = p.Parent) up.Add(p);
        for (var p = b; p != null; p = p.Parent) if (up.Contains(p)) return p;
        return a;
    }
}
