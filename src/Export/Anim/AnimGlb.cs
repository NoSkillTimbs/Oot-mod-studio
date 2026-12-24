using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Export;
using OotModStudio.Workspace;

namespace OotModStudio.Export.Anim;

/// GLBs of a model's clips: the model as <see cref="GltfExporter"/> writes it (or its skeleton alone), with one clip
/// added, sampled on every frame the way the preview plays it. Metres, Y up, the game's bone names.
public sealed class AnimGlb
{
    /// The game's animations run at 30 frames a second (the files hold no rate of their own).
    public const int Fps = 30;

    readonly PreviewModel _model;
    readonly string _json;
    readonly byte[] _bin;

    public IReadOnlyList<string> Warnings { get; }

    public AnimGlb(PreviewModel model, ITextureSource? textures, bool withModel)
    {
        if (model.Bones.Count == 0) throw new InvalidDataException($"{model.Name} has no skeleton to animate.");
        _model = model;
        var body = model;
        if (!withModel)
        {
            body = new PreviewModel { Name = model.Name };
            body.Bones.AddRange(model.Bones);
        }
        // the exporter writes a file (and its pictures beside it): made in the temp folder, read back, removed
        string temp = Path.Combine(AppPaths.Temp, "anim-export", Guid.NewGuid().ToString("N")[..10]);
        UnpackedCopies.App.Use(temp);
        try
        {
            string file = Path.Combine(temp, "model.glb");
            Warnings = GltfExporter.Export(body, textures, file, maps: false).Warnings;
            var b = File.ReadAllBytes(file);
            int json = (int)BitConverter.ToUInt32(b, 12);
            _json = Encoding.UTF8.GetString(b, 20, json);
            _bin = b[(20 + json + 8)..];
        }
        finally { try { Directory.Delete(temp, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// The GLB with <paramref name="clip"/> on the model. Throws <see cref="InvalidDataException"/> when the clip moves
    /// none of its bones.
    public byte[] With(SkeletalClip clip, ClipBinding binding, string set, CancellationToken cancel)
    {
        int frames = Math.Max(0, clip.FrameCount), n = frames + 1, nb = _model.Bones.Count;
        var bound = new bool[nb];
        foreach (var e in binding.Bones) if (e.TargetBone >= 0) bound[e.TargetBone] = true;
        if (!bound.Contains(true)) throw new InvalidDataException("it moves none of this model's bones");

        var t = new Vector3[nb][]; var r = new Quaternion[nb][]; var s = new Vector3[nb][];
        for (int i = 0; i < nb; i++) { t[i] = new Vector3[n]; r[i] = new Quaternion[n]; s[i] = new Vector3[n]; }
        var pose = Pose.Bind(_model);
        for (int f = 0; f < n; f++)
        {
            cancel.ThrowIfCancellationRequested();
            binding.ResetUnbound(pose);
            // a looping clip's last frame is where it arrives before it starts again, not the first frame once more
            clip.Sample(clip.Loop && f == frames && f > 0 ? MathF.BitDecrement(f) : f, pose, binding);
            for (int i = 0; i < nb; i++)
            {
                t[i][f] = pose.Translation[i];
                s[i][f] = pose.Scale[i];
                var q = Quaternion.Normalize(pose.Rotation[i]);
                if (!float.IsFinite(q.LengthSquared())) q = Quaternion.Identity;
                // the same turn as q or -q: the one next to the last frame's, so programs turn the short way between them
                r[i][f] = f > 0 && Quaternion.Dot(q, r[i][f - 1]) < 0 ? -q : q;
            }
        }

        var root = JsonNode.Parse(_json)!.AsObject();
        var bin = new MemoryStream();
        bin.Write(_bin);
        var views = root["bufferViews"]!.AsArray();
        var accessors = root["accessors"]!.AsArray();
        int Accessor<T>(T[] data, string type, float[]? range = null) where T : unmanaged
        {
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            var bytes = MemoryMarshal.AsBytes(data.AsSpan());
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = bin.Position, ["byteLength"] = bytes.Length });
            bin.Write(bytes);
            var a = new JsonObject { ["bufferView"] = views.Count - 1, ["componentType"] = 5126, ["count"] = data.Length, ["type"] = type };
            if (range != null) { a["min"] = new JsonArray(range[0]); a["max"] = new JsonArray(range[1]); }
            accessors.Add(a);
            return accessors.Count - 1;
        }

        var times = Enumerable.Range(0, n).Select(f => f / (float)Fps).ToArray();
        int every = Accessor(times, "SCALAR", [0, times[^1]]);
        int ends = n > 2 ? Accessor(new[] { 0f, times[^1] }, "SCALAR", [0, times[^1]]) : every;   // for what holds still
        var samplers = new JsonArray();
        var channels = new JsonArray();
        void Channel<T>(int bone, string path, T[] v, string type, T rest, bool always) where T : unmanaged, IEquatable<T>
        {
            bool still = Array.TrueForAll(v, x => x.Equals(v[0]));
            if (still && !always && v[0].Equals(rest)) return;
            samplers.Add(new JsonObject { ["input"] = still ? ends : every, ["output"] = Accessor(still && n > 2 ? [v[0], v[0]] : v, type), ["interpolation"] = "LINEAR" });
            channels.Add(new JsonObject { ["sampler"] = samplers.Count - 1, ["target"] = new JsonObject { ["node"] = bone, ["path"] = path } });
        }
        for (int i = 0; i < nb; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (!bound[i]) continue;
            var b = _model.Bones[i];   // the exporter's nodes 0… are the bones
            Channel(i, "translation", t[i], "VEC3", b.Translation, false);
            Channel(i, "rotation", r[i], "VEC4", b.Rotation, true);
            Channel(i, "scale", s[i], "VEC3", b.Scale, false);
        }
        var facts = new JsonObject { ["clip"] = clip.Name, ["set"] = set, ["loop"] = clip.Loop, ["fps"] = Fps, ["frames"] = clip.FrameCount };
        root["animations"] = new JsonArray(new JsonObject { ["name"] = clip.Name, ["samplers"] = samplers, ["channels"] = channels, ["extras"] = facts });
        root["scenes"]![0]!["extras"] = facts.DeepClone();   // Blender shows the scene's as custom properties

        // glTF has no empty lists (a skeleton alone has no meshes or materials)
        foreach (var k in root.Where(kv => kv.Value is JsonArray { Count: 0 }).Select(kv => kv.Key).ToList()) root.Remove(k);
        while (bin.Length % 4 != 0) bin.WriteByte(0);
        root["buffers"]![0]!["byteLength"] = bin.Length;

        var json = Encoding.UTF8.GetBytes(root.ToJsonString());
        int pad = (4 - json.Length % 4) % 4;
        var file = new MemoryStream();
        using var w = new BinaryWriter(file);
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(12 + 8 + json.Length + pad + 8 + bin.Length));
        w.Write((uint)(json.Length + pad)); w.Write(0x4E4F534Au); w.Write(json);
        for (int i = 0; i < pad; i++) w.Write((byte)' ');
        w.Write((uint)bin.Length); w.Write(0x004E4942u); w.Write(bin.GetBuffer(), 0, (int)bin.Length);
        w.Flush();
        return file.ToArray();
    }
}
