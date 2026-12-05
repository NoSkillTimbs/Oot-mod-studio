using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using OotModStudio.Gui;
using OotModStudio.Preview;
using OotModStudio.Preview.Textures;

namespace OotModStudio.Platform;

public sealed record PreviewMaterialMeta(
    string Name,
    string? Albedo,
    string EyeLayer,
    string? MaskTexture,
    bool MaskSrgb,
    bool MaskIsRed,
    bool AlphaTest,
    float AlphaRef,
    bool Translucent,
    bool VertexColours,
    float[]? ConstantColor,
    IReadOnlyDictionary<string, string> Textures);

public sealed record PreviewPartGroupMeta(string Part, IReadOnlyList<string> Meshes);

public sealed record PreviewBoundsMeta(float[] Min, float[] Max);

public sealed record PreviewStatsMeta(int Meshes, int Triangles, int Vertices, int Bones, int Materials, int Textures);

public sealed record PreviewModelMeta(
    string Name,
    PreviewBoundsMeta Bounds,
    IReadOnlyList<string> DefaultHiddenBones,
    bool HasAlternateForm,
    int LodCount,
    PreviewStatsMeta Stats,
    IReadOnlyList<PreviewPartGroupMeta> PartGroups,
    IReadOnlyList<PreviewMaterialMeta> Materials,
    IReadOnlyList<string> Warnings);

public sealed record GltfPreviewResult(byte[] GlbBytes, PreviewModelMeta Meta);

/// In-memory glTF 2.0 (.glb) and metadata builder for the cross-platform Three.js WebGL2 preview.
/// Preserves vertex colors (COLOR_0), LOD selection, Light 3D texture downscaling, and OoT shader metadata
/// (eyeLayer, maskTexture, alphaTest/Ref, vertexColours, translucent, defaultHiddenBones, partGroups).
public static class GltfPreviewBuilder
{
    const int Float = 5126, UShort = 5123, UInt = 5125, ArrayBuffer = 34962, ElementArrayBuffer = 34963;

    public static Import.Mesh.ModelStats ScanModelStats(byte[] plainBfres, string fileName) =>
        Import.Mesh.VanillaScan.Scan(ResLoader.Load(plainBfres), fileName);

    public static PreviewModelMeta BuildMeta(
        PreviewModel model,
        ITextureSource? textures,
        int detail = 0,
        IReadOnlySet<string>? hiddenMaterials = null)
    {
        var (mats, warnings) = InspectMaterials(model, textures);
        var (min, max) = model.Bounds();
        int totalTris = 0, totalVerts = 0, maxLods = 1;
        foreach (var m in model.Meshes)
        {
            var idx = m.IndicesAt(detail);
            totalTris += idx.Length / 3;
            totalVerts += m.Positions.Length;
            if (m.LodCount > maxLods) maxLods = m.LodCount;
        }
        var partGroups = PartGroups.Fold(model.Meshes.Select(m => m.Name))
            .Select(g => new PreviewPartGroupMeta(g.Part, g.Meshes))
            .ToList();

        return new PreviewModelMeta(
            Name: model.Name,
            Bounds: new PreviewBoundsMeta([min.X, min.Y, min.Z], [max.X, max.Y, max.Z]),
            DefaultHiddenBones: model.DefaultHidden.ToList(),
            HasAlternateForm: model.HasAlternateForm,
            LodCount: maxLods,
            Stats: new PreviewStatsMeta(model.Meshes.Count, totalTris, totalVerts, model.Bones.Count, model.Materials.Count, mats.Count(x => x.Albedo != null)),
            PartGroups: partGroups,
            Materials: mats,
            Warnings: warnings);
    }

    public static GltfPreviewResult BuildGlb(
        PreviewModel model,
        ITextureSource? textures,
        int detail = 0,
        int maxTexSize = 0,
        IReadOnlySet<string>? hiddenMaterials = null)
    {
        var warnings = new List<string>();
        var bin = new MemoryStream();
        var bufferViews = new JsonArray();
        var accessors = new JsonArray();

        int View(ReadOnlySpan<byte> data, int? target = null)
        {
            Pad(bin, 0);
            var v = new JsonObject { ["buffer"] = 0, ["byteOffset"] = bin.Position, ["byteLength"] = data.Length };
            if (target != null) v["target"] = target;
            bin.Write(data);
            bufferViews.Add(v);
            return bufferViews.Count - 1;
        }

        int Accessor(int view, int componentType, int count, string type, JsonArray? min = null, JsonArray? max = null)
        {
            var a = new JsonObject { ["bufferView"] = view, ["componentType"] = componentType, ["count"] = count, ["type"] = type };
            if (min != null) a["min"] = min;
            if (max != null) a["max"] = max;
            accessors.Add(a);
            return accessors.Count - 1;
        }

        // Prefetch albedo + eye-shadow mask textures in parallel
        if (textures is TextureLibrary lib)
        {
            var want = model.Materials
                .SelectMany(m => new[] { m.Albedo, EyeLayers.MaskTexture(m) })
                .OfType<string>()
                .Distinct(StringComparer.Ordinal);
            lib.PrefetchAsync(want).GetAwaiter().GetResult();
        }

        // ---------------------------------------------------------------- skeleton
        int nb = model.Bones.Count;
        var nodes = new JsonArray();
        var sceneRoots = new JsonArray();
        var children = new List<int>[nb];
        for (int i = 0; i < nb; i++) children[i] = [];
        for (int i = 0; i < nb; i++)
        {
            int p = model.Bones[i].Parent;
            if (p >= 0 && p < nb && p != i) children[p].Add(i);
            else sceneRoots.Add(i);
        }
        for (int i = 0; i < nb; i++)
        {
            var b = model.Bones[i];
            var q = Quaternion.Normalize(b.Rotation);
            if (!Finite(q.X) || !Finite(q.Y) || !Finite(q.Z) || !Finite(q.W)) q = Quaternion.Identity;
            var n = new JsonObject
            {
                ["name"] = b.Name,
                ["translation"] = Arr(b.Translation.X, b.Translation.Y, b.Translation.Z),
                ["rotation"] = Arr(q.X, q.Y, q.Z, q.W),
                ["scale"] = Arr(b.Scale.X, b.Scale.Y, b.Scale.Z),
            };
            if (children[i].Count > 0) n["children"] = new JsonArray([.. children[i].Select(c => (JsonNode)c)]);
            nodes.Add(n);
        }
        int skin = -1;
        JsonArray? skins = null;
        if (nb > 0)
        {
            var ibm = new float[nb * 16];
            for (int i = 0; i < nb; i++)
            {
                var m = model.Bones[i].InverseBind;
                float[] e = [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
                for (int k = 0; k < 16; k++) ibm[i * 16 + k] = Finite(e[k]) ? e[k] : (k % 5 == 0 ? 1 : 0);
                ibm[i * 16 + 3] = 0; ibm[i * 16 + 7] = 0; ibm[i * 16 + 11] = 0; ibm[i * 16 + 15] = 1;
            }
            int ibmAcc = Accessor(View(Bytes(ibm)), Float, nb, "MAT4");
            var skinObj = new JsonObject
            {
                ["name"] = model.Name,
                ["inverseBindMatrices"] = ibmAcc,
                ["joints"] = new JsonArray([.. Enumerable.Range(0, nb).Select(i => (JsonNode)i)]),
            };
            if (sceneRoots.Count == 1) skinObj["skeleton"] = sceneRoots[0]!.GetValue<int>();
            skin = 0;
            skins = new JsonArray(skinObj);
        }

        // ---------------------------------------------------------------- textures & materials
        var images = new JsonArray();
        var gltfTextures = new JsonArray();
        var materials = new JsonArray();
        var materialMetas = new List<PreviewMaterialMeta>();
        var textureIndex = new Dictionary<string, (int Tex, bool Alpha, bool Srgb, bool IsRed)>(StringComparer.Ordinal);
        var failed = new HashSet<string>(StringComparer.Ordinal);

        (int Tex, bool Alpha, bool Srgb, bool IsRed)? EmbedTexture(string texName)
        {
            if (failed.Contains(texName)) return null;
            if (textureIndex.TryGetValue(texName, out var known)) return known;
            var d = textures?.Get(texName);
            if (d == null)
            {
                failed.Add(texName);
                return null;
            }
            var (w, h, rgba) = ImageCodec.DownscaleIfNeeded(d.Width, d.Height, d.Rgba, maxTexSize);
            byte[] png = ImageCodec.EncodePng(w, h, rgba);
            images.Add(new JsonObject { ["name"] = texName, ["mimeType"] = "image/png", ["bufferView"] = View(png) });
            gltfTextures.Add(new JsonObject { ["sampler"] = 0, ["source"] = images.Count - 1, ["name"] = texName });
            bool alpha = false;
            for (int i = 3; i < rgba.Length; i += 4)
                if (rgba[i] < 255) { alpha = true; break; }
            bool isRed = EyeLayers.IsRedMask(d);
            var entry = (gltfTextures.Count - 1, alpha, d.Srgb, isRed);
            textureIndex[texName] = entry;
            return entry;
        }

        foreach (var mat in model.Materials)
        {
            var pbr = new JsonObject { ["metallicFactor"] = 0.0, ["roughnessFactor"] = 1.0 };
            var mo = new JsonObject { ["name"] = mat.Name, ["pbrMetallicRoughness"] = pbr, ["doubleSided"] = true };

            string? albedoName = mat.Albedo;
            string? maskName = EyeLayers.MaskTexture(mat);
            var albedoTex = albedoName != null ? EmbedTexture(albedoName) : null;
            var maskTex = maskName != null ? EmbedTexture(maskName) : null;

            var eyeLayer = EyeLayers.Of(mat, maskTex != null, maskTex?.IsRed == true);
            string eyeLayerStr = eyeLayer switch
            {
                EyeLayer.Shadow => "shadow",
                EyeLayer.Cornea => "cornea",
                _ => "none",
            };

            var constant = MaterialLook.ConstantColour(mat, albedoTex != null);
            if (albedoTex is { } t && constant == null)
            {
                pbr["baseColorTexture"] = new JsonObject { ["index"] = t.Tex, ["texCoord"] = 0 };
                var (mode, cutoff) = MaterialLook.Gltf(mat, t.Alpha);
                if (mode != "OPAQUE") mo["alphaMode"] = mode;
                if (cutoff is { } co) mo["alphaCutoff"] = co;
            }
            else if (constant is { } ca)
            {
                pbr["baseColorFactor"] = Arr(ca.X, ca.Y, ca.Z, 1f);
            }
            else
            {
                pbr["baseColorFactor"] = Arr(0.5f, 0.5f, 0.5f, 1f);
            }

            if (eyeLayer == EyeLayer.Shadow || eyeLayer == EyeLayer.Cornea)
                mo["alphaMode"] = "BLEND";

            var extras = new JsonObject
            {
                ["eyeLayer"] = eyeLayerStr,
                ["maskTexture"] = maskName,
                ["maskTextureIndex"] = maskTex?.Tex,
                ["maskSrgb"] = maskTex?.Srgb ?? false,
                ["maskIsRed"] = maskTex?.IsRed ?? false,
                ["alphaTest"] = mat.AlphaTest,
                ["alphaRef"] = mat.AlphaRef,
                ["translucent"] = mat.Translucent,
                ["vertexColours"] = mat.VertexColours,
                ["textures"] = new JsonObject([.. mat.Textures.Select(kv => new KeyValuePair<string, JsonNode?>(kv.Key, kv.Value))]),
            };
            if (hiddenMaterials != null && hiddenMaterials.Contains(mat.Name))
                extras["hiddenByGameDraw"] = true;
            mo["extras"] = extras;
            materials.Add(mo);

            materialMetas.Add(new PreviewMaterialMeta(
                Name: mat.Name,
                Albedo: albedoName,
                EyeLayer: eyeLayerStr,
                MaskTexture: maskName,
                MaskSrgb: maskTex?.Srgb ?? false,
                MaskIsRed: maskTex?.IsRed ?? false,
                AlphaTest: mat.AlphaTest,
                AlphaRef: mat.AlphaRef,
                Translucent: mat.Translucent,
                VertexColours: mat.VertexColours,
                ConstantColor: constant is { } cc ? [cc.X, cc.Y, cc.Z] : null,
                Textures: new Dictionary<string, string>(mat.Textures, StringComparer.Ordinal)));
        }

        // ---------------------------------------------------------------- meshes
        var hiddenNames = new HashSet<string>(model.DefaultHidden, StringComparer.Ordinal);
        var boneHidden = new bool[nb];
        for (int i = 0; i < nb; i++)
        {
            int p = model.Bones[i].Parent;
            boneHidden[i] = hiddenNames.Contains(model.Bones[i].Name) || (p >= 0 && p < i && boneHidden[p]);
        }

        var meshes = new JsonArray();
        int totalTris = 0, totalVerts = 0, maxLods = 1;
        foreach (var m in model.Meshes)
        {
            if (m.LodCount > maxLods) maxLods = m.LodCount;
            int n = m.Positions.Length;
            var rawIndices = m.IndicesAt(detail);
            var idx = new List<uint>(rawIndices.Length);
            for (int i = 0; i + 2 < rawIndices.Length; i += 3)
                if (rawIndices[i] < n && rawIndices[i + 1] < n && rawIndices[i + 2] < n)
                {
                    idx.Add(rawIndices[i]); idx.Add(rawIndices[i + 1]); idx.Add(rawIndices[i + 2]);
                }
            if (n == 0 || idx.Count == 0) continue;
            totalTris += idx.Count / 3;
            totalVerts += n;

            var pos = new float[n * 3];
            var nrm = new float[n * 3];
            var uv = new float[n * 2];
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);

            for (int v = 0; v < n; v++)
            {
                var p = m.Positions[v];
                if (!Finite(p.X) || !Finite(p.Y) || !Finite(p.Z)) p = Vector3.Zero;
                pos[v * 3] = p.X; pos[v * 3 + 1] = p.Y; pos[v * 3 + 2] = p.Z;
                min = Vector3.Min(min, p); max = Vector3.Max(max, p);

                var nv = v < m.Normals.Length ? m.Normals[v] : Vector3.UnitY;
                float len = nv.Length();
                nv = Finite(len) && len > 1e-6f ? nv / len : Vector3.UnitY;
                nrm[v * 3] = nv.X; nrm[v * 3 + 1] = nv.Y; nrm[v * 3 + 2] = nv.Z;

                var t = v < m.Uv0.Length ? m.Uv0[v] : Vector2.Zero;
                uv[v * 2] = Finite(t.X) ? t.X : 0; uv[v * 2 + 1] = Finite(t.Y) ? t.Y : 0;
            }

            var attrs = new JsonObject
            {
                ["POSITION"] = Accessor(View(Bytes(pos), ArrayBuffer), Float, n, "VEC3", Arr(min.X, min.Y, min.Z), Arr(max.X, max.Y, max.Z)),
                ["NORMAL"] = Accessor(View(Bytes(nrm), ArrayBuffer), Float, n, "VEC3"),
                ["TEXCOORD_0"] = Accessor(View(Bytes(uv), ArrayBuffer), Float, n, "VEC2"),
            };

            if (m.Colours is { Length: > 0 } cols)
            {
                var col = new float[n * 4];
                for (int v = 0; v < n; v++)
                {
                    var c = v < cols.Length ? cols[v] : Vector4.One;
                    col[v * 4] = Finite(c.X) ? Math.Clamp(c.X, 0f, 1f) : 1f;
                    col[v * 4 + 1] = Finite(c.Y) ? Math.Clamp(c.Y, 0f, 1f) : 1f;
                    col[v * 4 + 2] = Finite(c.Z) ? Math.Clamp(c.Z, 0f, 1f) : 1f;
                    col[v * 4 + 3] = Finite(c.W) ? Math.Clamp(c.W, 0f, 1f) : 1f;
                }
                attrs["COLOR_0"] = Accessor(View(Bytes(col), ArrayBuffer), Float, n, "VEC4");
            }

            var top = new HashSet<int>();
            if (nb > 0)
            {
                bool hasSecondSet = m.Influences > 4;
                var joints0 = new ushort[n * 4];
                var weights0 = new float[n * 4];
                ushort[]? joints1 = hasSecondSet ? new ushort[n * 4] : null;
                float[]? weights1 = hasSecondSet ? new float[n * 4] : null;
                bool anySecond = false;
                var acc = new Dictionary<int, float>();
                for (int v = 0; v < n; v++)
                {
                    acc.Clear();
                    for (int k = 0; k < m.Influences; k++)
                    {
                        int bi = v * m.Influences + k;
                        if (bi >= m.Bones.Length || bi >= m.Weights.Length) break;
                        int bone = m.Bones[bi]; float w = m.Weights[bi];
                        if (bone < 0 || bone >= nb || !Finite(w) || w <= 0) continue;
                        acc[bone] = acc.GetValueOrDefault(bone) + w;
                    }
                    int take = hasSecondSet ? 8 : 4;
                    var best = acc.OrderByDescending(kv => kv.Value).Take(take).ToArray();
                    if (best.Length == 0)
                    {
                        int fb = m.Bones.Length > v * m.Influences ? m.Bones[v * m.Influences] : 0;
                        best = [new(fb >= 0 && fb < nb ? fb : 0, 1f)];
                    }
                    float sum = best.Sum(kv => kv.Value);
                    float wSum = 0f;
                    for (int k = 0; k < 4; k++)
                    {
                        joints0[v * 4 + k] = k < best.Length ? (ushort)best[k].Key : (ushort)0;
                        float wk = k < best.Length ? best[k].Value / sum : 0f;
                        weights0[v * 4 + k] = wk;
                        wSum += wk;
                    }
                    if (hasSecondSet && joints1 != null && weights1 != null)
                    {
                        for (int k = 0; k < 4; k++)
                        {
                            int idx8 = 4 + k;
                            if (idx8 < best.Length)
                            {
                                joints1[v * 4 + k] = (ushort)best[idx8].Key;
                                float wk = best[idx8].Value / sum;
                                weights1[v * 4 + k] = wk;
                                wSum += wk;
                                if (wk > 0f) anySecond = true;
                            }
                        }
                    }
                    weights0[v * 4] += 1f - wSum;
                    top.Add(best[0].Key);
                }
                attrs["JOINTS_0"] = Accessor(View(Bytes(joints0), ArrayBuffer), UShort, n, "VEC4");
                attrs["WEIGHTS_0"] = Accessor(View(Bytes(weights0), ArrayBuffer), Float, n, "VEC4");
                if (anySecond && joints1 != null && weights1 != null)
                {
                    attrs["JOINTS_1"] = Accessor(View(Bytes(joints1), ArrayBuffer), UShort, n, "VEC4");
                    attrs["WEIGHTS_1"] = Accessor(View(Bytes(weights1), ArrayBuffer), Float, n, "VEC4");
                }
            }

            var prim = new JsonObject
            {
                ["attributes"] = attrs,
                ["indices"] = Accessor(View(Bytes(idx.ToArray()), ElementArrayBuffer), UInt, idx.Count, "SCALAR"),
                ["mode"] = 4,
            };
            if (m.Material >= 0 && m.Material < materials.Count) prim["material"] = m.Material;

            bool hidden = (top.Count > 0 && top.All(b => boneHidden[b])) || hiddenNames.Any(h => m.Name.StartsWith(h + "_", StringComparison.Ordinal));
            if (hiddenMaterials != null && m.Material >= 0 && m.Material < model.Materials.Count && hiddenMaterials.Contains(model.Materials[m.Material].Name))
                hidden = true;

            meshes.Add(new JsonObject { ["name"] = m.Name, ["primitives"] = new JsonArray(prim) });
            var node = new JsonObject { ["name"] = m.Name, ["mesh"] = meshes.Count - 1 };
            if (skin >= 0) node["skin"] = skin;
            node["extras"] = new JsonObject { ["hiddenByDefault"] = hidden, ["meshName"] = m.Name };
            nodes.Add(node);
            sceneRoots.Add(nodes.Count - 1);
        }

        // ---------------------------------------------------------------- assemble
        var (bMin, bMax) = model.Bounds();
        var partGroups = PartGroups.Fold(model.Meshes.Select(m => m.Name))
            .Select(g => new PreviewPartGroupMeta(g.Part, g.Meshes))
            .ToList();

        Pad(bin, 0);
        var root = new JsonObject
        {
            ["asset"] = new JsonObject
            {
                ["version"] = "2.0",
                ["generator"] = "OoT Mod Studio",
                ["extras"] = new JsonObject
                {
                    ["bounds"] = new JsonObject { ["min"] = Arr(bMin.X, bMin.Y, bMin.Z), ["max"] = Arr(bMax.X, bMax.Y, bMax.Z) },
                    ["defaultHiddenBones"] = new JsonArray([.. model.DefaultHidden.Select(s => (JsonNode)s)]),
                    ["hasAlternateForm"] = model.HasAlternateForm,
                    ["lodCount"] = maxLods,
                    ["partGroups"] = new JsonArray([.. partGroups.Select(g => (JsonNode)new JsonObject
                    {
                        ["part"] = g.Part,
                        ["meshes"] = new JsonArray([.. g.Meshes.Select(mn => (JsonNode)mn)]),
                    })]),
                },
            },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["name"] = model.Name, ["nodes"] = sceneRoots }),
            ["nodes"] = nodes,
            ["meshes"] = meshes,
            ["materials"] = materials,
            ["accessors"] = accessors,
            ["bufferViews"] = bufferViews,
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = bin.Length }),
        };
        if (skins != null) root["skins"] = skins;
        if (images.Count > 0)
        {
            root["images"] = images;
            root["textures"] = gltfTextures;
            root["samplers"] = new JsonArray(new JsonObject { ["magFilter"] = 9729, ["minFilter"] = 9987, ["wrapS"] = 10497, ["wrapT"] = 10497 });
        }

        var json = new MemoryStream();
        json.Write(Encoding.UTF8.GetBytes(root.ToJsonString()));
        Pad(json, (byte)' ');

        using var outMs = new MemoryStream((int)(12 + 8 + json.Length + 8 + bin.Length));
        using (var w = new BinaryWriter(outMs, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(12 + 8 + json.Length + 8 + bin.Length));
            w.Write((uint)json.Length); w.Write(0x4E4F534Au); json.Position = 0; json.CopyTo(outMs);
            w.Write((uint)bin.Length); w.Write(0x004E4942u); bin.Position = 0; bin.CopyTo(outMs);
        }

        var meta = new PreviewModelMeta(
            Name: model.Name,
            Bounds: new PreviewBoundsMeta([bMin.X, bMin.Y, bMin.Z], [bMax.X, bMax.Y, bMax.Z]),
            DefaultHiddenBones: model.DefaultHidden.ToList(),
            HasAlternateForm: model.HasAlternateForm,
            LodCount: maxLods,
            Stats: new PreviewStatsMeta(model.Meshes.Count, totalTris, totalVerts, nb, model.Materials.Count, images.Count),
            PartGroups: partGroups,
            Materials: materialMetas,
            Warnings: warnings);

        return new GltfPreviewResult(outMs.ToArray(), meta);
    }

    static (List<PreviewMaterialMeta> Materials, List<string> Warnings) InspectMaterials(PreviewModel model, ITextureSource? textures)
    {
        var mats = new List<PreviewMaterialMeta>(model.Materials.Count);
        var warnings = new List<string>();
        foreach (var mat in model.Materials)
        {
            string? maskName = EyeLayers.MaskTexture(mat);
            var mask = maskName != null ? textures?.Get(maskName) : null;
            var eyeLayer = EyeLayers.Of(mat, mask);
            var constant = MaterialLook.ConstantColour(mat, mat.Albedo != null && textures?.Get(mat.Albedo) != null);
            mats.Add(new PreviewMaterialMeta(
                Name: mat.Name,
                Albedo: mat.Albedo,
                EyeLayer: eyeLayer switch { EyeLayer.Shadow => "shadow", EyeLayer.Cornea => "cornea", _ => "none" },
                MaskTexture: maskName,
                MaskSrgb: mask?.Srgb ?? false,
                MaskIsRed: EyeLayers.IsRedMask(mask),
                AlphaTest: mat.AlphaTest,
                AlphaRef: mat.AlphaRef,
                Translucent: mat.Translucent,
                VertexColours: mat.VertexColours,
                ConstantColor: constant is { } cc ? [cc.X, cc.Y, cc.Z] : null,
                Textures: new Dictionary<string, string>(mat.Textures, StringComparer.Ordinal)));
        }
        return (mats, warnings);
    }

    static bool Finite(float f) => float.IsFinite(f);
    static JsonArray Arr(params float[] v) => new([.. v.Select(x => (JsonNode)x)]);
    static byte[] Bytes<T>(T[] data) where T : unmanaged => MemoryMarshal.AsBytes(data.AsSpan()).ToArray();
    static void Pad(Stream s, byte with) { while (s.Length % 4 != 0) s.WriteByte(with); s.Position = s.Length; }
}
