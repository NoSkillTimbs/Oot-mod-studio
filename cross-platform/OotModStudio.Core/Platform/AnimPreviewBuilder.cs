using System.Text;
using System.Text.Json.Nodes;
using OotModStudio.Export.Anim;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Platform;

/// Builds a lightweight glTF 2.0 animation .glb via AnimGlb and enriches animations[0].extras with
/// MaterialClip texture-pattern keyframes and VisibilityClip bone-visibility keyframes for Three.js playback.
public static class AnimPreviewBuilder
{
    public static byte[] BuildAnimationGlb(
        PreviewModel model,
        ITextureSource? textures,
        AnimationArchive archive,
        SkeletalClip clip,
        ClipBinding binding,
        string setName,
        bool withModel = false,
        CancellationToken ct = default)
    {
        var glb = new AnimGlb(model, textures, withModel);
        byte[] raw = glb.With(clip, binding, setName, ct);

        var matClip = archive.Material.FirstOrDefault(m => m.Name.Equals(clip.Name, StringComparison.OrdinalIgnoreCase));
        var visClip = archive.Visibility.FirstOrDefault(v => v.Name.Equals(clip.Name, StringComparison.OrdinalIgnoreCase));
        if (matClip == null && visClip == null) return raw;

        int jsonLen = (int)BitConverter.ToUInt32(raw, 12);
        var root = JsonNode.Parse(Encoding.UTF8.GetString(raw, 20, jsonLen))!.AsObject();
        byte[] binChunk = raw[(20 + jsonLen + 8)..];

        var animExtras = root["animations"]?[0]?["extras"] as JsonObject ?? new JsonObject();
        if (matClip != null && matClip.HasTexturePatterns)
        {
            var matArr = new JsonArray();
            int frames = Math.Max(0, matClip.FrameCount);
            foreach (var ch in matClip.TexturePatterns)
            {
                var kfs = new JsonArray();
                string? prev = null;
                for (int f = 0; f <= frames; f++)
                {
                    string? tex = ch.TextureAt(f);
                    if (tex != null && !string.Equals(tex, prev, StringComparison.Ordinal))
                    {
                        kfs.Add(new JsonObject { ["frame"] = f, ["texture"] = tex });
                        prev = tex;
                    }
                }
                if (kfs.Count > 0)
                {
                    matArr.Add(new JsonObject
                    {
                        ["material"] = ch.Material,
                        ["sampler"] = ch.Sampler,
                        ["keyframes"] = kfs,
                    });
                }
            }
            if (matArr.Count > 0) animExtras["materialAnims"] = matArr;
        }

        if (visClip != null && !visClip.IsMaterialVisibility && visClip.BoneNames.Count > 0)
        {
            var visArr = new JsonArray();
            int frames = Math.Max(0, visClip.FrameCount);
            var perBone = new Dictionary<string, List<(int Frame, bool Visible)>>(StringComparer.Ordinal);
            foreach (var bn in visClip.BoneNames) perBone[bn] = [];
            for (int f = 0; f <= frames; f++)
            {
                var hidden = visClip.Sample(f);
                foreach (var bn in visClip.BoneNames)
                {
                    bool vis = !hidden.Contains(bn);
                    var list = perBone[bn];
                    if (list.Count == 0 || list[^1].Visible != vis) list.Add((f, vis));
                }
            }
            foreach (var (bn, list) in perBone)
            {
                if (list.Count == 1 && list[0].Visible) continue;
                var kfs = new JsonArray();
                foreach (var (frame, visible) in list)
                    kfs.Add(new JsonObject { ["frame"] = frame, ["visible"] = visible });
                visArr.Add(new JsonObject { ["bone"] = bn, ["keyframes"] = kfs });
            }
            if (visArr.Count > 0) animExtras["visibilityAnims"] = visArr;
        }

        if (root["animations"]?[0] is JsonObject a0) a0["extras"] = animExtras;

        byte[] newJson = Encoding.UTF8.GetBytes(root.ToJsonString());
        int pad = (4 - newJson.Length % 4) % 4;
        using var ms = new MemoryStream(12 + 8 + newJson.Length + pad + 8 + binChunk.Length);
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(0x46546C67u);
            w.Write(2u);
            w.Write((uint)(12 + 8 + newJson.Length + pad + 8 + binChunk.Length));
            w.Write((uint)(newJson.Length + pad));
            w.Write(0x4E4F534Au);
            w.Write(newJson);
            for (int i = 0; i < pad; i++) w.Write((byte)' ');
            w.Write((uint)binChunk.Length);
            w.Write(0x004E4942u);
            w.Write(binChunk);
        }
        return ms.ToArray();
    }
}
