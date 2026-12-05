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

        // Prefetch albedo + eye-shadow mask + Tier 1 PBR maps in parallel
        var matPbrSlots = model.Materials.Select(ResolvePbrSlots).ToArray();
        if (textures is TextureLibrary lib)
        {
            var want = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < model.Materials.Count; i++)
            {
                var m = model.Materials[i];
                var s = matPbrSlots[i];
                if (m.Albedo != null) want.Add(m.Albedo);
                if (EyeLayers.MaskTexture(m) is { } mk) want.Add(mk);
                if (s.Normal != null) want.Add(s.Normal);
                if (s.Roughness != null) want.Add(s.Roughness);
                if (s.Metallic != null) want.Add(s.Metallic);
                if (s.Spm != null) want.Add(s.Spm);
                if (s.Occlusion != null) want.Add(s.Occlusion);
                if (s.EmissiveColor != null) want.Add(s.EmissiveColor);
                if (s.EmissiveMask != null) want.Add(s.EmissiveMask);
            }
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
        var normalTexIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var ormTexIndex = new Dictionary<string, (int Tex, bool HasAo, bool HasRgh, bool HasMtl)>(StringComparer.Ordinal);
        var emissiveTexIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var failed = new HashSet<string>(StringComparer.Ordinal);
        int pbrMaxSize = maxTexSize > 0 ? Math.Min(maxTexSize, 1024) : 1024;

        int AddPngTexture(string name, int w, int h, byte[] rgba)
        {
            byte[] png = ImageCodec.EncodePng(w, h, rgba);
            images.Add(new JsonObject { ["name"] = name, ["mimeType"] = "image/png", ["bufferView"] = View(png) });
            gltfTextures.Add(new JsonObject { ["sampler"] = 0, ["source"] = images.Count - 1, ["name"] = name });
            return gltfTextures.Count - 1;
        }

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
            int idx = AddPngTexture(texName, w, h, rgba);
            bool alpha = false;
            for (int i = 3; i < rgba.Length; i += 4)
                if (rgba[i] < 255) { alpha = true; break; }
            bool isRed = EyeLayers.IsRedMask(d);
            var entry = (idx, alpha, d.Srgb, isRed);
            textureIndex[texName] = entry;
            return entry;
        }

        int? EmbedNormalTexture(string texName)
        {
            if (failed.Contains(texName)) return null;
            if (normalTexIndex.TryGetValue(texName, out var known)) return known;
            var d = textures?.Get(texName);
            if (d == null)
            {
                failed.Add(texName);
                return null;
            }
            var (w, h, src) = ImageCodec.DownscaleIfNeeded(d.Width, d.Height, d.Rgba, pbrMaxSize);
            var rgba = EnsureUnitNormalZ(src);
            int idx = AddPngTexture(texName, w, h, rgba);
            normalTexIndex[texName] = idx;
            return idx;
        }

        (int Tex, bool HasAo, bool HasRgh, bool HasMtl)? EmbedOrmTexture(PbrSlots slots)
        {
            if (slots.Occlusion == null && slots.Roughness == null && slots.Metallic == null && slots.Spm == null)
                return null;
            string key = $"orm|{slots.Occlusion}|{slots.Roughness}|{slots.Metallic}|{slots.Spm}";
            if (ormTexIndex.TryGetValue(key, out var known)) return known;

            DecodedTexture? ao = slots.Occlusion != null && !failed.Contains(slots.Occlusion) ? textures?.Get(slots.Occlusion) : null;
            if (slots.Occlusion != null && ao == null) failed.Add(slots.Occlusion);

            DecodedTexture? rgh = slots.Roughness != null && !failed.Contains(slots.Roughness) ? textures?.Get(slots.Roughness) : null;
            if (slots.Roughness != null && rgh == null) failed.Add(slots.Roughness);

            DecodedTexture? mtl = slots.Metallic != null && !failed.Contains(slots.Metallic) ? textures?.Get(slots.Metallic) : null;
            if (slots.Metallic != null && mtl == null) failed.Add(slots.Metallic);

            DecodedTexture? spm = (rgh == null && mtl == null && slots.Spm != null && !failed.Contains(slots.Spm)) ? textures?.Get(slots.Spm) : null;
            if (slots.Spm != null && rgh == null && mtl == null && spm == null) failed.Add(slots.Spm);

            if (ao == null && rgh == null && mtl == null && spm == null) return null;

            int rawW = 1, rawH = 1;
            foreach (var d in new[] { ao, rgh, mtl, spm })
            {
                if (d == null) continue;
                if (d.Width > rawW) rawW = d.Width;
                if (d.Height > rawH) rawH = d.Height;
            }
            int tw = rawW, th = rawH;
            if (pbrMaxSize > 0 && (tw > pbrMaxSize || th > pbrMaxSize))
            {
                float scale = (float)pbrMaxSize / Math.Max(tw, th);
                tw = Math.Max(1, (int)MathF.Round(tw * scale));
                th = Math.Max(1, (int)MathF.Round(th * scale));
            }

            bool hasAo = ao != null;
            bool hasRgh = rgh != null || spm != null;
            bool hasMtl = mtl != null || spm != null;
            byte defaultRgh = hasMtl ? (byte)140 : (byte)217;

            var packed = new byte[tw * th * 4];
            for (int y = 0; y < th; y++)
            {
                float v = th > 1 ? (y + 0.5f) / th : 0.5f;
                for (int x = 0; x < tw; x++)
                {
                    float u = tw > 1 ? (x + 0.5f) / tw : 0.5f;
                    int o = (y * tw + x) * 4;
                    packed[o + 0] = ao != null ? SampleChannel(ao, u, v, 0) : (byte)255;
                    if (spm != null)
                    {
                        // TotK-style _Spm: R = smoothness (1 - roughness), G = metallic
                        packed[o + 1] = (byte)(255 - SampleChannel(spm, u, v, 0));
                        packed[o + 2] = SampleChannel(spm, u, v, 1);
                    }
                    else
                    {
                        packed[o + 1] = rgh != null ? SampleChannel(rgh, u, v, 0) : defaultRgh;
                        packed[o + 2] = mtl != null ? SampleChannel(mtl, u, v, 0) : (byte)0;
                    }
                    packed[o + 3] = 255;
                }
            }

            string ormName = (slots.Roughness ?? slots.Metallic ?? slots.Occlusion ?? slots.Spm ?? "pbr") + "_ORM";
            int idx = AddPngTexture(ormName, tw, th, packed);
            var res = (idx, hasAo, hasRgh, hasMtl);
            ormTexIndex[key] = res;
            return res;
        }

        int? EmbedEmissiveTexture(string emcName, string? emmName)
        {
            string key = $"emc|{emcName}|{emmName}";
            if (emissiveTexIndex.TryGetValue(key, out var known)) return known;
            if (failed.Contains(emcName)) return null;
            var emc = textures?.Get(emcName);
            if (emc == null)
            {
                failed.Add(emcName);
                return null;
            }
            var (w, h, rgbaSrc) = ImageCodec.DownscaleIfNeeded(emc.Width, emc.Height, emc.Rgba, pbrMaxSize);
            byte[] rgba = (byte[])rgbaSrc.Clone();

            DecodedTexture? emm = emmName != null && !failed.Contains(emmName) ? textures?.Get(emmName) : null;
            if (emm != null)
            {
                for (int y = 0; y < h; y++)
                {
                    float v = h > 1 ? (y + 0.5f) / h : 0.5f;
                    for (int x = 0; x < w; x++)
                    {
                        float u = w > 1 ? (x + 0.5f) / w : 0.5f;
                        int m = SampleChannel(emm, u, v, 0);
                        int o = (y * w + x) * 4;
                        rgba[o + 0] = (byte)((rgba[o + 0] * m + 127) / 255);
                        rgba[o + 1] = (byte)((rgba[o + 1] * m + 127) / 255);
                        rgba[o + 2] = (byte)((rgba[o + 2] * m + 127) / 255);
                        rgba[o + 3] = 255;
                    }
                }
            }
            else
            {
                for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
            }

            int idx = AddPngTexture(emcName, w, h, rgba);
            emissiveTexIndex[key] = idx;
            return idx;
        }

        for (int mi = 0; mi < model.Materials.Count; mi++)
        {
            var mat = model.Materials[mi];
            var pbrSlots = matPbrSlots[mi];
            var pbr = new JsonObject { ["metallicFactor"] = 0.0, ["roughnessFactor"] = 0.85 };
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

            bool hasPbrMaps = false;
            if (eyeLayer == EyeLayer.Shadow || eyeLayer == EyeLayer.Cornea)
            {
                mo["alphaMode"] = "BLEND";
            }
            else
            {
                // Tier 1 PBR maps for all regular meshes (keep EyeLayer overlays untouched)
                if (pbrSlots.Normal != null && EmbedNormalTexture(pbrSlots.Normal) is { } nrmIdx)
                {
                    mo["normalTexture"] = new JsonObject { ["index"] = nrmIdx, ["texCoord"] = 0, ["scale"] = 1.0 };
                    hasPbrMaps = true;
                }

                if (EmbedOrmTexture(pbrSlots) is { } orm)
                {
                    if (orm.HasRgh || orm.HasMtl)
                    {
                        pbr["metallicRoughnessTexture"] = new JsonObject { ["index"] = orm.Tex, ["texCoord"] = 0 };
                        pbr["roughnessFactor"] = 1.0;
                        pbr["metallicFactor"] = orm.HasMtl ? 1.0 : 0.0;
                        hasPbrMaps = true;
                    }
                    else if (mat.Name.Contains("Eye_Inner", StringComparison.OrdinalIgnoreCase))
                    {
                        pbr["roughnessFactor"] = 0.35;
                    }
                    if (orm.HasAo)
                    {
                        mo["occlusionTexture"] = new JsonObject { ["index"] = orm.Tex, ["texCoord"] = 0, ["strength"] = 0.72 };
                        hasPbrMaps = true;
                    }
                }
                else if (mat.Name.Contains("Eye_Inner", StringComparison.OrdinalIgnoreCase))
                {
                    pbr["roughnessFactor"] = 0.35;
                }

                if (pbrSlots.EmissiveColor != null && EmbedEmissiveTexture(pbrSlots.EmissiveColor, pbrSlots.EmissiveMask) is { } emIdx)
                {
                    mo["emissiveTexture"] = new JsonObject { ["index"] = emIdx, ["texCoord"] = 0 };
                    mo["emissiveFactor"] = Arr(1f, 1f, 1f);
                    hasPbrMaps = true;
                }
            }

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
                ["hasPbrMaps"] = hasPbrMaps,
                ["normalTexture"] = pbrSlots.Normal,
                ["roughnessTexture"] = pbrSlots.Roughness,
                ["metallicTexture"] = pbrSlots.Metallic,
                ["occlusionTexture"] = pbrSlots.Occlusion,
                ["emissiveTexture"] = eyeLayer == EyeLayer.None ? pbrSlots.EmissiveColor : null,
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

    sealed record PbrSlots(
        string? Normal,
        string? Roughness,
        string? Metallic,
        string? Spm,
        string? Occlusion,
        string? EmissiveColor,
        string? EmissiveMask);

    static PbrSlots ResolvePbrSlots(PreviewMaterial mat)
    {
        string? FindSampler(params string[] names)
        {
            foreach (var n in names)
                if (mat.Textures.TryGetValue(n, out var v) && !string.IsNullOrWhiteSpace(v))
                    return v;
            return null;
        }
        string? FindSuffix(params string[] suffixes)
        {
            foreach (var v in mat.Textures.Values)
                foreach (var s in suffixes)
                    if (v.EndsWith(s, StringComparison.OrdinalIgnoreCase))
                        return v;
            return null;
        }

        string? nrm = FindSampler("_n0") ?? FindSuffix("_Nrm");
        string? rgh = FindSampler("_rgh0", "_r0") ?? FindSuffix("_Rgh");
        // Switch 2 OoT skin shaders (Mt_Face, Mt_Hand) pack skin roughness in the R channel of _gn0 (*_Gn2).
        if (rgh == null && mat.Textures.TryGetValue("_gn0", out var gn0) && gn0.EndsWith("_Gn2", StringComparison.OrdinalIgnoreCase))
            rgh = gn0;
        string? mtl = FindSampler("_mt0", "_mtl0", "_m0") ?? FindSuffix("_Mtl");
        string? spm = (rgh == null && mtl == null) ? FindSuffix("_Spm") : null;
        string? ao = FindSampler("_ao0") ?? FindSuffix("_AO");
        string? emc = FindSampler("_ec0", "_e0") ?? FindSuffix("_Emc");
        string? emm = FindSampler("_emm0", "_em0") ?? FindSuffix("_Emm");

        return new PbrSlots(nrm, rgh, mtl, spm, ao, emc, emm);
    }

    /// Reconstructs unit tangent-space Z for two-channel normal maps whose B channel was left at 1.0 (e.g. BC5 [R,G,1,1]).
    static byte[] EnsureUnitNormalZ(byte[] srcRgba)
    {
        int pixels = srcRgba.Length / 4;
        if (pixels == 0) return srcRgba;
        int flatB = 0;
        for (int i = 2; i < srcRgba.Length; i += 4)
            if (srcRgba[i] >= 254) flatB++;
        bool needsZ = flatB > (pixels * 95) / 100;

        var dst = (byte[])srcRgba.Clone();
        if (needsZ)
        {
            for (int i = 0; i + 3 < dst.Length; i += 4)
            {
                float nx = dst[i] / 127.5f - 1f;
                float ny = dst[i + 1] / 127.5f - 1f;
                float nz = MathF.Sqrt(MathF.Max(0f, 1f - nx * nx - ny * ny));
                dst[i + 2] = (byte)Math.Clamp((int)MathF.Round((nz + 1f) * 127.5f), 128, 255);
                dst[i + 3] = 255;
            }
        }
        else
        {
            for (int i = 3; i < dst.Length; i += 4) dst[i] = 255;
        }
        return dst;
    }

    static byte SampleChannel(DecodedTexture tex, float u, float v, int channel)
    {
        int w = tex.Width, h = tex.Height;
        if (w <= 0 || h <= 0) return 0;
        if (w == 1 && h == 1) return tex.Rgba[channel];

        float fx = u * w - 0.5f;
        float fy = v * h - 0.5f;
        int x0 = Math.Clamp((int)MathF.Floor(fx), 0, w - 1);
        int y0 = Math.Clamp((int)MathF.Floor(fy), 0, h - 1);
        int x1 = Math.Min(w - 1, x0 + 1);
        int y1 = Math.Min(h - 1, y0 + 1);
        float tx = Math.Clamp(fx - x0, 0f, 1f);
        float ty = Math.Clamp(fy - y0, 0f, 1f);

        byte c00 = tex.Rgba[(y0 * w + x0) * 4 + channel];
        byte c10 = tex.Rgba[(y0 * w + x1) * 4 + channel];
        byte c01 = tex.Rgba[(y1 * w + x0) * 4 + channel];
        byte c11 = tex.Rgba[(y1 * w + x1) * 4 + channel];

        float top = c00 + (c10 - c00) * tx;
        float bot = c01 + (c11 - c01) * tx;
        return (byte)Math.Clamp((int)MathF.Round(top + (bot - top) * ty), 0, 255);
    }

    static bool Finite(float f) => float.IsFinite(f);
    static JsonArray Arr(params float[] v) => new([.. v.Select(x => (JsonNode)x)]);
    static byte[] Bytes<T>(T[] data) where T : unmanaged => MemoryMarshal.AsBytes(data.AsSpan()).ToArray();
    static void Pad(Stream s, byte with) { while (s.Length % 4 != 0) s.WriteByte(with); s.Position = s.Length; }
}
