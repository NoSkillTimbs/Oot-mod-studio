using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Anim.Hkx;

/// Turns a Havok animation (plus its skeleton) into the studio's source skeleton, a .glb, or (through headless
/// Blender) an .fbx / .blend.
///
/// Space: Havok is Z up, character facing +Y, in game units (1 unit = 1/70 m ≈ 1.43 cm). glTF (and the studio's
/// own export) is Y up, metres, facing +Z. The axis change (x, y, z) → (−x, z, y) is a proper rotation, so it is
/// applied to every local transform: translations rotated and scaled, rotation axes rotated.
public static class HkxConvert
{
    public const float GameUnit = 1f / 70f;

    public sealed class Options
    {
        public string? Skeleton { get; init; }
        public int? Animation { get; init; }
        public bool RootMotion { get; init; } = true;
        /// Metres per Havok unit (usually 1/70).
        public float Unit { get; init; } = GameUnit;
    }

    /// A Havok animation bound to its skeleton.
    public sealed class Scene
    {
        public required HkxFile File { get; init; }
        public required HkxSkeleton Skeleton { get; init; }
        public required string SkeletonFrom { get; init; }
        public required int AnimIndex { get; init; }
        public HkxAnimation Anim => File.Animations[AnimIndex];
        public required int[] TrackToBone { get; init; }
        public bool Additive { get; init; }
        public bool RootMotion { get; init; }
        public float Unit { get; init; } = GameUnit;
        public string Name { get; init; } = "";
        public List<string> Notes { get; } = [];

        /// Local transforms of every skeleton bone at an animation frame (Havok space).
        public QsTransform[] Pose(float frame)
        {
            var pose = (QsTransform[])Skeleton.ReferencePose.Clone();
            var tr = Anim.Sample(frame);
            for (int t = 0; t < tr.Length && t < TrackToBone.Length; t++)
            {
                int b = TrackToBone[t];
                if (b < 0 || b >= pose.Length || !Finite(tr[t])) continue;
                if (Additive)
                {
                    var r = pose[b];
                    pose[b] = new QsTransform(r.T + tr[t].T, Quaternion.Normalize(r.R * tr[t].R), r.S * tr[t].S);
                }
                else pose[b] = KeepScale ? tr[t] : tr[t] with { S = Uniform(tr[t].S) ? tr[t].S : pose[b].S };
            }
            if (RootMotion && Anim.MotionSamples.Length > 0)
            {
                var m = Anim.Motion(frame).Matrix;
                for (int b = 0; b < pose.Length; b++)
                    if (Skeleton.Parents[b] < 0) pose[b] = FromMatrix(pose[b].Matrix * m);
            }
            return pose;
        }

        /// Use animated scale as stored even when it isn't uniform and positive (some mod exports carry a stray
        /// single-axis "scale" curve, e.g. x going from −2.8 to 4.9 while y and z stay 1, which would turn limbs
        /// inside out); by default such scale keys are replaced by the reference pose's scale.
        public bool KeepScale { get; init; }
        static bool Finite(QsTransform x) => float.IsFinite(x.T.X + x.T.Y + x.T.Z + x.R.X + x.R.Y + x.R.Z + x.R.W) && x.T.LengthSquared() < 1e12f;
        static bool Uniform(Vector3 s) => s.X > 1e-4f && MathF.Abs(s.X - s.Y) < 1e-3f * s.X + 1e-4f && MathF.Abs(s.X - s.Z) < 1e-3f * s.X + 1e-4f;

        /// Tracks whose scale is non-uniform or not positive somewhere (sampled every few frames).
        public (int OddScale, int Broken) OddTracks()
        {
            var odd = new HashSet<int>(); var broken = new HashSet<int>();
            for (int f = 0; f < Anim.Frames; f += Math.Max(1, Anim.Frames / 12))
            {
                var tr = Anim.Sample(f);
                for (int t = 0; t < tr.Length; t++)
                {
                    if (!Finite(tr[t])) broken.Add(t);
                    else if (!Uniform(tr[t].S)) odd.Add(t);
                }
            }
            return (odd.Count, broken.Count);
        }

        public HashSet<int> AnimatedBones() => TrackToBone.Where(b => b >= 0 && b < Skeleton.Bones.Length).Select(b => (int)b).ToHashSet();
    }

    /// A Havok file that was read fine and holds something other than movement.
    public sealed class NotAnAnimation(string message) : NotSupportedException(message);

    static string? WhatItIs(HkxFile f)
    {
        if (f.Skeletons.Count > 0) return $"is a skeleton ({f.Skeletons[0].Bones.Length} bones), not an animation. Pick one of the animations made for it; the skeleton is found by itself when it sits beside them.";
        var has = f.ClassCounts().Select(c => c.Class).ToHashSet();
        if (has.Contains("hkbBehaviorGraph")) return "holds the rules for when animations play, not an animation. Pick a file from the animations folder instead.";
        if (has.Contains("hkbCharacterData") || has.Contains("hkbProjectData")) return "lists a character's files, not an animation. Pick a file from the animations folder instead.";
        return null;
    }

    public static Scene Load(string hkx, Options? o = null)
    {
        o ??= new Options();
        var f = HkxFile.Load(hkx);
        if (f.Animations.Count == 0 && WhatItIs(f) is { } other) throw new NotAnAnimation($"{Path.GetFileName(hkx)} {other}");
        if (f.Animations.Count == 0)
            throw new InvalidDataException($"{Path.GetFileName(hkx)} has no animation ({(f.Skeletons.Count > 0 ? $"it's a skeleton: {f.Skeletons[0].Bones.Length} bones" : "classes: " + string.Join(", ", f.ClassCounts().Select(c => c.Class).Take(6)))}).");
        int ai = o.Animation ?? 0;
        if (ai < 0 || ai >= f.Animations.Count) throw new ArgumentException($"{Path.GetFileName(hkx)} has {f.Animations.Count} animation(s); --anim {ai} is out of range.");
        var an = f.Animations[ai];
        if (!an.CanSample) throw new NotSupportedException($"{Path.GetFileName(hkx)}: {an.Class} — {an.Error}");
        var (sk, how) = HkxSkeletonFinder.Resolve(f, hkx, o.Skeleton, ai);
        var bind = f.BindingFor(ai);
        int[] map;
        string mapping;
        if (bind != null && bind.TrackToBone.Length > 0) { map = bind.TrackToBone.Select(x => (int)x).ToArray(); mapping = "tracks mapped to bones by the binding"; }
        else if (an.TrackNames != null && an.TrackNames.Count(n => sk.Index(n) >= 0) >= an.Tracks * 0.5f)
        {
            map = an.TrackNames.Select(sk.Index).ToArray();
            mapping = "tracks mapped to bones by their names";
        }
        else { map = Enumerable.Range(0, an.Tracks).ToArray(); mapping = "tracks map to bones in order"; }
        int dropped = map.Count(b => b < 0 || b >= sk.Bones.Length);
        var sc = new Scene
        {
            File = f, Skeleton = sk, SkeletonFrom = how, AnimIndex = ai, TrackToBone = map, Additive = bind?.BlendHint is 1 or 2,
            RootMotion = o.RootMotion, Unit = o.Unit, Name = Path.GetFileNameWithoutExtension(hkx) + (f.Animations.Count > 1 ? $"_{ai}" : ""),
        };
        sc.Notes.Add($"{Path.GetFileName(hkx)}: {f.Doc.Format} {f.Doc.Version}; {an.Class}, {an.Duration:0.###} s, {an.Frames} frames at {an.Fps:0.##} fps, {an.Tracks} tracks");
        sc.Notes.Add($"skeleton '{sk.Name}' ({sk.Bones.Length} bones), {how}; {mapping}" + (dropped > 0 ? $"; {dropped} track(s) have no bone in this skeleton and are left out" : ""));
        var (odd, broken) = sc.OddTracks();
        if (odd > 0) sc.Notes.Add($"{odd} track(s) have non-uniform or negative animated scale; their scale keys are ignored (rest scale kept)");
        if (broken > 0) sc.Notes.Add($"warning: {broken} track(s) decode to non-finite or huge values on some frames; those frames keep the bone's rest pose");
        if (sc.Additive) sc.Notes.Add("warning: additive animation (blend hint " + bind!.BlendHint + "): applied on top of the reference pose");
        if (an.MotionSamples.Length > 0) sc.Notes.Add(o.RootMotion ? $"root motion applied ({an.MotionSamples.Length} samples)" : "root motion left out");
        foreach (var w in an.Warnings.Take(3)) sc.Notes.Add("warning: " + w);
        return sc;
    }

    // ------------------------------------------------------------------ space

    /// Havok (Z up, +Y forward, game units) → glTF (Y up, +Z forward, metres).
    public static Vector3 Axes(Vector3 v) => new(-v.X, v.Z, v.Y);
    public static QsTransform ToGltf(QsTransform t, float unit) =>
        new(Axes(t.T) * unit, Quaternion.Normalize(new Quaternion(Axes(new Vector3(t.R.X, t.R.Y, t.R.Z)), t.R.W)), new Vector3(t.S.X, t.S.Z, t.S.Y));

    public static QsTransform FromMatrix(Matrix4x4 m)
    {
        if (!Matrix4x4.Decompose(m, out var s, out var r, out var t)) { s = Vector3.One; r = Quaternion.Identity; t = m.Translation; }
        return new QsTransform(t, Quaternion.Normalize(r), s);
    }

    // ------------------------------------------------------------------ the studio's source skeleton (for anim import)

    public static SourceSkeleton ToSource(Scene sc, string file)
    {
        var sk = new SourceSkeleton { File = file, Space = $"Havok {sc.File.Doc.Version} (Z up, 1/70 m units) converted to Y up, metres" };
        var hs = sc.Skeleton;
        for (int i = 0; i < hs.Bones.Length; i++)
        {
            var local = ToGltf(hs.ReferencePose[i], sc.Unit).Matrix;
            int p = hs.Parents[i];
            sk.Joints.Add(new SourceSkeleton.Joint(hs.Bones[i], p, local, p >= 0 ? local * sk.Joints[p].RestWorld : local));
        }
        var an = sc.Anim;
        const float fps = SourceAnimationReader.Fps;
        int frames = Math.Max(1, (int)MathF.Round(an.Duration * fps));
        var rows = new Matrix4x4[frames + 1][];
        for (int f = 0; f <= frames; f++)
        {
            float hkFrame = an.FrameDuration > 0 ? f / fps / an.FrameDuration : f;
            var pose = sc.Pose(hkFrame);
            var row = new Matrix4x4[pose.Length];
            for (int j = 0; j < pose.Length; j++) row[j] = ToGltf(pose[j], sc.Unit).Matrix;
            rows[f] = row;
        }
        var clip = new SourceClip { Name = sc.Name, FrameCount = frames, Fps = fps, Local = rows };
        foreach (var b in sc.AnimatedBones()) clip.Animated.Add(b);
        if (sc.RootMotion && an.MotionSamples.Length > 0)
            for (int b = 0; b < hs.Bones.Length; b++) if (hs.Parents[b] < 0) clip.Animated.Add(b);
        sk.Clips.Add(clip);
        foreach (var n in sc.Notes.Where(n => n.StartsWith("warning"))) sk.Warnings.Add(n);
        sk.Warnings.Add($"skeleton '{hs.Name}' ({hs.Bones.Length} bones), {sc.SkeletonFrom}");
        return sk;
    }

    // ------------------------------------------------------------------ glTF binary

    /// Writes the skeleton (as a skin with a small bone-stick mesh, so viewers and Blender show it as an armature)
    /// and the animation sampled at its own frame rate.
    public static void WriteGlb(Scene sc, string path)
    {
        var hs = sc.Skeleton;
        int nb = hs.Bones.Length;
        var bin = new MemoryStream();
        var views = new JsonArray(); var accessors = new JsonArray();
        int View(byte[] bytes, int? target = null)
        {
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            var v = new JsonObject { ["buffer"] = 0, ["byteOffset"] = bin.Length, ["byteLength"] = bytes.Length };
            if (target != null) v["target"] = target;
            bin.Write(bytes);
            views.Add(v);
            return views.Count - 1;
        }
        int Acc(float[] data, string type, int count, bool minmax = false, int? target = null)
        {
            var bytes = new byte[data.Length * 4];
            Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
            var a = new JsonObject { ["bufferView"] = View(bytes, target), ["componentType"] = 5126, ["count"] = count, ["type"] = type };
            if (minmax)
            {
                int k = data.Length / count;
                var mn = new JsonArray(); var mx = new JsonArray();
                for (int c = 0; c < k; c++)
                {
                    float lo = float.MaxValue, hi = float.MinValue;
                    for (int i = 0; i < count; i++) { lo = Math.Min(lo, data[i * k + c]); hi = Math.Max(hi, data[i * k + c]); }
                    mn.Add(lo); mx.Add(hi);
                }
                a["min"] = mn; a["max"] = mx;
            }
            accessors.Add(a);
            return accessors.Count - 1;
        }

        // rest pose
        var restLocal = new QsTransform[nb];
        var restWorld = new Matrix4x4[nb];
        for (int i = 0; i < nb; i++)
        {
            restLocal[i] = ToGltf(hs.ReferencePose[i], sc.Unit);
            int p = hs.Parents[i];
            restWorld[i] = p >= 0 ? restLocal[i].Matrix * restWorld[p] : restLocal[i].Matrix;
        }
        var nodes = new JsonArray();
        for (int i = 0; i < nb; i++)
        {
            var t = restLocal[i];
            var n = new JsonObject
            {
                ["name"] = hs.Bones[i],
                ["translation"] = new JsonArray(t.T.X, t.T.Y, t.T.Z),
                ["rotation"] = new JsonArray(t.R.X, t.R.Y, t.R.Z, t.R.W),
            };
            if (Vector3.DistanceSquared(t.S, Vector3.One) > 1e-10f) n["scale"] = new JsonArray(t.S.X, t.S.Y, t.S.Z);
            var kids = Enumerable.Range(0, nb).Where(c => hs.Parents[c] == i).ToList();
            if (kids.Count > 0) n["children"] = new JsonArray(kids.Select(k => (JsonNode)k).ToArray());
            nodes.Add(n);
        }

        // bone sticks: a thin four-sided pyramid from each parent to its child, weighted to the parent
        var pos = new List<float>(); var joints = new List<ushort>(); var weights = new List<float>(); var idx = new List<uint>();
        float height = 0;
        for (int i = 0; i < nb; i++) height = Math.Max(height, restWorld[i].Translation.Y);
        for (int c = 0; c < nb; c++)
        {
            int p = hs.Parents[c];
            if (p < 0) continue;
            Vector3 a = restWorld[p].Translation, b = restWorld[c].Translation;
            var d = b - a; float len = d.Length();
            if (len < 1e-5f) continue;
            var dir = d / len;
            var side = Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            side = Vector3.Normalize(side);
            var side2 = Vector3.Cross(dir, side);
            float wid = Math.Clamp(len * 0.12f, 0.002f, 0.03f);
            var basePt = a + d * 0.15f;
            uint start = (uint)(pos.Count / 3);
            Vector3[] v = [a, basePt + side * wid, basePt + side2 * wid, basePt - side * wid, basePt - side2 * wid, b];
            foreach (var x in v) { pos.Add(x.X); pos.Add(x.Y); pos.Add(x.Z); joints.AddRange([(ushort)p, 0, 0, 0]); weights.AddRange([1f, 0, 0, 0]); }
            int[] tri = [0, 1, 2, 0, 2, 3, 0, 3, 4, 0, 4, 1, 5, 2, 1, 5, 3, 2, 5, 4, 3, 5, 1, 4];
            foreach (var k in tri) idx.Add(start + (uint)k);
        }
        var root = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "OoT Mod Studio HKX converter" },
            ["scene"] = 0,
        };
        var sceneRoots = Enumerable.Range(0, nb).Where(i => hs.Parents[i] < 0).Select(i => (JsonNode)i).ToList();
        var ibm = new float[nb * 16];
        for (int i = 0; i < nb; i++)
        {
            Matrix4x4.Invert(restWorld[i], out var inv);
            // the last column exactly (0, 0, 0, 1): readers refuse a file with rounding noise there
            float[] m = [inv.M11, inv.M12, inv.M13, 0, inv.M21, inv.M22, inv.M23, 0, inv.M31, inv.M32, inv.M33, 0, inv.M41, inv.M42, inv.M43, 1];
            Array.Copy(m, 0, ibm, i * 16, 16);
        }
        var skin = new JsonObject { ["name"] = string.IsNullOrEmpty(hs.Name) ? "skeleton" : hs.Name, ["joints"] = new JsonArray(Enumerable.Range(0, nb).Select(i => (JsonNode)i).ToArray()), ["inverseBindMatrices"] = Acc(ibm, "MAT4", nb) };
        if (sceneRoots.Count == 1) skin["skeleton"] = sceneRoots[0]!.GetValue<int>();
        if (idx.Count > 0)
        {
            int pa = Acc(pos.ToArray(), "VEC3", pos.Count / 3, minmax: true, target: 34962);
            var jb = new byte[joints.Count * 2]; Buffer.BlockCopy(joints.ToArray(), 0, jb, 0, jb.Length);
            accessors.Add(new JsonObject { ["bufferView"] = View(jb, 34962), ["componentType"] = 5123, ["count"] = joints.Count / 4, ["type"] = "VEC4" });
            int ja = accessors.Count - 1;
            int wa = Acc(weights.ToArray(), "VEC4", weights.Count / 4, target: 34962);
            var ib = new byte[idx.Count * 4]; Buffer.BlockCopy(idx.ToArray(), 0, ib, 0, ib.Length);
            accessors.Add(new JsonObject { ["bufferView"] = View(ib, 34963), ["componentType"] = 5125, ["count"] = idx.Count, ["type"] = "SCALAR" });
            int ia = accessors.Count - 1;
            root["meshes"] = new JsonArray(new JsonObject
            {
                ["name"] = "bones",
                ["primitives"] = new JsonArray(new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = pa, ["JOINTS_0"] = ja, ["WEIGHTS_0"] = wa }, ["indices"] = ia }),
            });
            nodes.Add(new JsonObject { ["name"] = "bones", ["mesh"] = 0, ["skin"] = 0 });
            sceneRoots.Add(nodes.Count - 1);
        }
        root["skins"] = new JsonArray(skin);

        // animation, sampled at every frame of the source
        var an = sc.Anim;
        int frames = Math.Max(1, an.Frames);
        var times = new float[frames];
        var tr = new Vector3[frames][]; var rot = new Quaternion[frames][]; var scl = new Vector3[frames][];
        for (int f = 0; f < frames; f++)
        {
            times[f] = f * an.FrameDuration;
            var pose = sc.Pose(f);
            tr[f] = new Vector3[nb]; rot[f] = new Quaternion[nb]; scl[f] = new Vector3[nb];
            for (int b = 0; b < nb; b++)
            {
                var g = ToGltf(pose[b], sc.Unit);
                // keep consecutive rotations in the same hemisphere (linear interpolation between keys)
                if (f > 0 && Quaternion.Dot(g.R, rot[f - 1][b]) < 0) g = g with { R = Quaternion.Negate(g.R) };
                tr[f][b] = g.T; rot[f][b] = g.R; scl[f][b] = g.S;
            }
        }
        var animated = sc.AnimatedBones();
        if (sc.RootMotion && an.MotionSamples.Length > 0) for (int b = 0; b < nb; b++) if (hs.Parents[b] < 0) animated.Add(b);
        int timeAcc = Acc(times, "SCALAR", frames, minmax: true);
        var samplers = new JsonArray(); var channels = new JsonArray();
        foreach (int b in animated.OrderBy(x => x))
        {
            void Channel(string pathName, float[] data, string type)
            {
                samplers.Add(new JsonObject { ["input"] = timeAcc, ["output"] = Acc(data, type, frames), ["interpolation"] = "LINEAR" });
                channels.Add(new JsonObject { ["sampler"] = samplers.Count - 1, ["target"] = new JsonObject { ["node"] = b, ["path"] = pathName } });
            }
            Channel("translation", Enumerable.Range(0, frames).SelectMany(f => new[] { tr[f][b].X, tr[f][b].Y, tr[f][b].Z }).ToArray(), "VEC3");
            Channel("rotation", Enumerable.Range(0, frames).SelectMany(f => new[] { rot[f][b].X, rot[f][b].Y, rot[f][b].Z, rot[f][b].W }).ToArray(), "VEC4");
            if (Enumerable.Range(0, frames).Any(f => Vector3.DistanceSquared(scl[f][b], Vector3.One) > 1e-8f))
                Channel("scale", Enumerable.Range(0, frames).SelectMany(f => new[] { scl[f][b].X, scl[f][b].Y, scl[f][b].Z }).ToArray(), "VEC3");
        }
        var animObj = new JsonObject { ["name"] = sc.Name, ["samplers"] = samplers, ["channels"] = channels };
        if (an.Annotations.Count > 0)
            animObj["extras"] = new JsonObject { ["annotations"] = new JsonArray(an.Annotations.Select(x => (JsonNode)new JsonObject { ["time"] = x.Time, ["text"] = x.Text }).ToArray()) };
        if (channels.Count > 0) root["animations"] = new JsonArray(animObj);
        root["nodes"] = nodes;
        root["scenes"] = new JsonArray(new JsonObject { ["name"] = sc.Name, ["nodes"] = new JsonArray(sceneRoots.ToArray()) });
        root["accessors"] = accessors;
        root["bufferViews"] = views;
        while (bin.Length % 4 != 0) bin.WriteByte(0);
        root["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = bin.Length });

        var json = Encoding.UTF8.GetBytes(root.ToJsonString());
        int jsonLen = (json.Length + 3) & ~3;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(12 + 8 + jsonLen + 8 + bin.Length));
        w.Write((uint)jsonLen); w.Write(0x4E4F534Au); w.Write(json); for (int i = json.Length; i < jsonLen; i++) w.Write((byte)' ');
        w.Write((uint)bin.Length); w.Write(0x004E4942u); w.Write(bin.ToArray());
    }

    // ------------------------------------------------------------------ FBX / .blend through Blender

    const string BlenderScript = """
        import bpy, sys
        argv = sys.argv[sys.argv.index('--') + 1:]
        src, out, fps = argv[0], argv[1], float(argv[2])
        bpy.ops.wm.read_factory_settings(use_empty=True)
        sc = bpy.context.scene
        sc.render.fps = max(1, int(round(fps)))
        sc.render.fps_base = sc.render.fps / fps
        bpy.ops.import_scene.gltf(filepath=src)
        arms = [o for o in bpy.data.objects if o.type == 'ARMATURE']
        start, end = 0, 0
        for a in bpy.data.actions:
            s, e = a.frame_range
            start, end = min(start, int(s)), max(end, int(round(e)))
        sc.frame_start, sc.frame_end = start, end
        for o in arms:
            if o.animation_data is None and bpy.data.actions: o.animation_data_create(); o.animation_data.action = bpy.data.actions[0]
        if out.lower().endswith('.fbx'):
            bpy.ops.export_scene.fbx(filepath=out, use_selection=False, add_leaf_bones=False, bake_anim=True,
                                     bake_anim_use_all_actions=False, bake_anim_use_nla_strips=False, bake_anim_force_startend_keying=True,
                                     bake_anim_simplify_factor=0.0, apply_scale_options='FBX_SCALE_ALL')
        else:
            bpy.ops.wm.save_as_mainfile(filepath=out)
        print('OOT_HKX_BONES', sum(len(o.data.bones) for o in arms), 'FRAMES', sc.frame_start, sc.frame_end, 'ACTIONS', len(bpy.data.actions))
        print('OOT_HKX_OK')
        """;

    /// Runs Blender headless on a .glb to write an .fbx or .blend. Returns Blender's summary line.
    public static string ViaBlender(string glb, string output, float fps, IProgress<(double, string)>? progress = null)
    {
        if (Source.BlendConverter.FindBlender() == null) throw new FileNotFoundException(
            "Blender wasn't found (looked in Program Files\\Blender Foundation and Steam), so .fbx/.blend can't be written. Install Blender, or choose blender.exe in Settings › Updates and repairs; .glb output works without it.");
        string dir = Path.Combine(Path.GetTempPath(), AppPaths.Profile + "_hkx");
        Directory.CreateDirectory(dir);
        string script = Path.Combine(dir, "hkx_glb_to.py");
        File.WriteAllText(script, BlenderScript.Replace("\r\n", "\n"));
        progress?.Report((0.6, $"Blender is writing {Path.GetFileName(output)}"));
        if (File.Exists(output)) File.Delete(output);
        string log = Repair.BlenderRuns.Run(["-b", "--factory-startup", "--python", script, "--", Path.GetFullPath(glb), Path.GetFullPath(output), fps.ToString(System.Globalization.CultureInfo.InvariantCulture)],
            "OOT_HKX_OK", output, $"Blender couldn't write {Path.GetFileName(output)}", TimeSpan.FromMinutes(5));
        return log.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("OOT_HKX_BONES")) ?? "";
    }

    public sealed class Result
    {
        public required string Output { get; init; }
        public string? Glb { get; init; }
        public List<string> Notes { get; } = [];
    }

    /// hkx → .glb / .fbx / .blend.
    public static Result Convert(string hkx, string output, Options? o = null, IProgress<(double, string)>? progress = null)
    {
        string ext = Path.GetExtension(output).ToLowerInvariant();
        if (ext is not (".glb" or ".fbx" or ".blend")) throw new ArgumentException("Output must be .glb, .fbx or .blend.");
        progress?.Report((0.05, "reading " + Path.GetFileName(hkx)));
        var sc = Load(hkx, o);
        string glb = ext == ".glb" ? output : Path.Combine(Path.GetTempPath(), AppPaths.Profile + "_hkx", Path.GetFileNameWithoutExtension(output) + "_" + Guid.NewGuid().ToString("N")[..8] + ".glb");
        progress?.Report((0.3, "writing glTF"));
        WriteGlb(sc, glb);
        var res = new Result { Output = Path.GetFullPath(output), Glb = ext == ".glb" ? Path.GetFullPath(glb) : null };
        res.Notes.AddRange(sc.Notes);
        if (ext != ".glb")
        {
            try { res.Notes.Add("Blender: " + ViaBlender(glb, output, sc.Anim.Fps, progress).Replace("OOT_HKX_", "")); }
            finally { try { File.Delete(glb); } catch { } }
        }
        return res;
    }
}
