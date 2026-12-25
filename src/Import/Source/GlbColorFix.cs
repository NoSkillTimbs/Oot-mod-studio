using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

namespace OotModStudio.Import.Source;

/// Rewrites a GLB so AssimpNet 5.0 reads it as written (a cached copy; the file itself is never changed):
///  - colours: integer COLOR_n layers (what Blender writes) decode as NaN in AssimpNet, so they become 32-bit floats;
///  - skin weights: a vertex with more than 4 bone influences is stored in two sets (JOINTS_0/WEIGHTS_0 and
///    JOINTS_1/WEIGHTS_1; Blender writes up to 8). AssimpNet keeps only the last set, so every vertex with 4 or fewer
///    influences lost all its weights (Malon_Child.glb: 2,394 of Eyelid_Up's 2,415 vertices, half the long hair) and the
///    rest kept only their smallest ones; the fit then guessed far bones ("Loose part: ... skinned to the neck").
///    Every set is folded into one: each vertex's 4 largest influences, renormalised.
///  - shape keys: Blender writes a shape key that moves few vertices as a sparse accessor with no buffer view, and
///    AssimpNet crashes the whole app reading it (Player_Malon_Child3.glb's "BWrap", an access violation in
///    ImportFile). The importer never used shape keys, so each one is applied at the file's own value (what Blender
///    shows) and removed.
/// Everything else in the file is untouched.
public static class GlbColorFix
{
    const uint Magic = 0x46546C67, ChunkJson = 0x4E4F534A, ChunkBin = 0x004E4942;

    /// Writes the fixed copy of an already parsed GLB to <paramref name="output"/>. Returns false (and writes nothing)
    /// when there is nothing to convert. <paramref name="note"/> says what the skin fold and shape-key bake changed.
    static bool Convert(Glb g, string output, out string? note)
    {
        note = null;
        var json = g.Json;
        var todo = IntegerColorAccessors(json);
        var skins = SplitSkinPrimitives(json);
        var morphs = MorphMeshes(json);
        if (todo.Count == 0 && skins.Count == 0 && morphs.Count == 0) return false;
        var views = json["bufferViews"]!.AsArray();
        var bin = new MemoryStream();
        bin.Write(g.Bin);
        Span<byte> f = stackalloc byte[4];   // (outside the loop: CA2014)
        foreach (int ai in todo)
        {
            var acc = json["accessors"]![ai]!.AsObject();
            int count = (int)acc["count"]!;
            int comps = (string)acc["type"]! == "VEC3" ? 3 : 4;
            int ct = (int)acc["componentType"]!;
            int size = ct == 5121 ? 1 : 2;
            var view = views[(int)acc["bufferView"]!]!.AsObject();
            if ((int?)view["buffer"] is int b && b != 0) continue;             // only the GLB's own binary chunk
            int start = ((int?)view["byteOffset"] ?? 0) + ((int?)acc["byteOffset"] ?? 0);
            int stride = (int?)view["byteStride"] ?? comps * size;
            float max = ct == 5121 ? 255f : 65535f;
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            long newOffset = bin.Length;
            for (int i = 0; i < count; i++)
                for (int c = 0; c < comps; c++)
                {
                    int at = start + i * stride + c * size;
                    float v = (size == 1 ? g.Bin[at] : BinaryPrimitives.ReadUInt16LittleEndian(g.Bin.AsSpan(at))) / max;
                    BinaryPrimitives.WriteSingleLittleEndian(f, v);
                    bin.Write(f);
                }
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = newOffset, ["byteLength"] = bin.Length - newOffset });
            acc["bufferView"] = views.Count - 1;
            acc["byteOffset"] = 0;
            acc["componentType"] = 5126;
            acc.Remove("normalized");
            acc.Remove("min"); acc.Remove("max");
        }
        if (skins.Count > 0)
        {
            int sets = skins.Max(a => SkinSets(a).Count);
            int over = FoldSkinSets(json, g.Bin, bin, skins, out int vertices);
            note = $"skin weights: the file stores up to {sets * 4} bone influences per vertex in {sets} sets; all were read"
                   + (over > 0 ? $", and the 4 largest kept for the {over:N0} of {vertices:N0} vertices with more (the reader takes 4 per vertex)" : "");
        }
        if (morphs.Count > 0)
        {
            var baked = BakeMorphTargets(json, g.Bin, bin, morphs);
            string keys = string.Join(", ", baked.Where(b => b.Weight != 0).Select(b => $"{b.Name} {b.Weight:0.##%} on {b.Mesh}").Distinct());
            string shape = $"shape keys: {baked.Count} on {morphs.Count} mesh(es) applied at the file's own values and removed (the importer doesn't use shape keys)"
                           + (keys.Length > 0 ? $"; set in the file: {keys}" : "; all at 0, so the shape is the basis");
            note = note == null ? shape : note + "\n" + shape;
        }
        while (bin.Length % 4 != 0) bin.WriteByte(0);
        json["buffers"]![0]!["byteLength"] = bin.Length;
        Write(output, json, bin.ToArray());
        return true;
    }

    // ------------------------------------------------------------------ shape keys

    /// Meshes with morph targets (shape keys) on any primitive.
    static List<JsonObject> MorphMeshes(JsonObject json)
    {
        var found = new List<JsonObject>();
        if (json["meshes"] is not JsonArray meshes) return found;
        foreach (var m in meshes)
            if (m is JsonObject mo && mo["primitives"] is JsonArray prims && prims.Any(p => p?["targets"] is JsonArray t && t.Count > 0)) found.Add(mo);
        return found;
    }

    /// Applies every mesh's morph targets at its default weights (the mesh's "weights", 0 when absent) to POSITION and
    /// NORMAL, writes those as new float accessors, and removes the targets. Returns each target: mesh, name, weight.
    static List<(string Mesh, string Name, float Weight)> BakeMorphTargets(JsonObject json, byte[] src, MemoryStream bin, List<JsonObject> meshes)
    {
        var accs = json["accessors"]!.AsArray(); var views = json["bufferViews"]!.AsArray();
        var done = new List<(string, string, float)>();
        foreach (var mesh in meshes)
        {
            string meshName = (string?)mesh["name"] ?? "mesh";
            var names = mesh["extras"]?["targetNames"] as JsonArray;
            var defaults = mesh["weights"] as JsonArray;
            foreach (var pn in mesh["primitives"]!.AsArray())
            {
                if (pn is not JsonObject prim || prim["targets"] is not JsonArray targets || targets.Count == 0) continue;
                var attrs = prim["attributes"]!.AsObject();
                for (int t = 0; t < targets.Count; t++)
                {
                    float w = defaults != null && t < defaults.Count ? (float)(double)defaults[t]! : 0f;
                    done.Add((meshName, names != null && t < names.Count ? (string?)names[t] ?? $"key {t}" : $"key {t}", w));
                }
                foreach (string attr in new[] { "POSITION", "NORMAL" })
                {
                    if (attrs[attr] is not JsonNode baseNode) continue;
                    int baseAcc = (int)baseNode;
                    bool any = false;
                    for (int t = 0; t < targets.Count; t++)
                        if (defaults != null && t < defaults.Count && (double)defaults[t]! != 0 && targets[t]?[attr] != null) any = true;
                    if (!any && Dense(accs, baseAcc)) continue;   // nothing moves it and it reads as is
                    var v = ReadVec3(accs, views, src, baseAcc);
                    if (v == null) continue;
                    for (int t = 0; t < targets.Count; t++)
                    {
                        float w = defaults != null && t < defaults.Count ? (float)(double)defaults[t]! : 0f;
                        if (w == 0 || targets[t]?[attr] is not JsonNode tn) continue;
                        var d = ReadVec3(accs, views, src, (int)tn);
                        if (d == null || d.Length != v.Length) continue;
                        for (int i = 0; i < v.Length; i++) v[i] += w * d[i];
                    }
                    if (attr == "NORMAL")
                        for (int i = 0; i + 2 < v.Length; i += 3)
                        {
                            float l = MathF.Sqrt(v[i] * v[i] + v[i + 1] * v[i + 1] + v[i + 2] * v[i + 2]);
                            if (l > 1e-12f) { v[i] /= l; v[i + 1] /= l; v[i + 2] /= l; }
                        }
                    var data = new byte[v.Length * 4];
                    for (int i = 0; i < v.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), v[i]);
                    int na = AddAccessor(json, bin, 5126, v.Length / 3, data, "VEC3");
                    if (attr == "POSITION")
                    {
                        // POSITION needs its bounds in glTF
                        var mn = new float[] { float.MaxValue, float.MaxValue, float.MaxValue }; var mx = new float[] { float.MinValue, float.MinValue, float.MinValue };
                        for (int i = 0; i + 2 < v.Length; i += 3) for (int c = 0; c < 3; c++) { mn[c] = Math.Min(mn[c], v[i + c]); mx[c] = Math.Max(mx[c], v[i + c]); }
                        accs[na]!["min"] = new JsonArray(mn[0], mn[1], mn[2]); accs[na]!["max"] = new JsonArray(mx[0], mx[1], mx[2]);
                    }
                    attrs[attr] = na;
                }
                prim.Remove("targets");
            }
            mesh.Remove("weights");
            if (mesh["extras"] is JsonObject ex) ex.Remove("targetNames");
        }
        DropMorphWeights(json, meshes);
        return done;
    }

    /// What still points at the removed morph targets (IMP-B4): the "weights" of nodes using those meshes, and the
    /// animation channels driving them (Blender writes one for an animated shape key). Those channels go, their
    /// samplers when nothing else uses them (the others renumbered), and an animation left with no channel.
    static void DropMorphWeights(JsonObject json, List<JsonObject> meshes)
    {
        var meshIndex = new HashSet<int>();
        if (json["meshes"] is JsonArray all)
            for (int i = 0; i < all.Count; i++) if (all[i] is JsonObject m && meshes.Contains(m)) meshIndex.Add(i);
        var nodesHit = new HashSet<int>();
        if (json["nodes"] is JsonArray nodes)
            for (int i = 0; i < nodes.Count; i++)
                if (nodes[i] is JsonObject n && (int?)n["mesh"] is int mi && meshIndex.Contains(mi)) { n.Remove("weights"); nodesHit.Add(i); }
        if (json["animations"] is not JsonArray anims) return;
        for (int a = anims.Count - 1; a >= 0; a--)
        {
            if (anims[a] is not JsonObject anim || anim["channels"] is not JsonArray channels || anim["samplers"] is not JsonArray samplers) continue;
            int before = channels.Count;
            for (int c = channels.Count - 1; c >= 0; c--)
                if (channels[c]?["target"] is JsonObject t && (string?)t["path"] == "weights" && (int?)t["node"] is int ni && nodesHit.Contains(ni)) channels.RemoveAt(c);
            if (channels.Count == before) continue;
            if (channels.Count == 0) { anims.RemoveAt(a); continue; }
            var used = channels.Select(c => (int?)c?["sampler"] ?? -1).Where(i => i >= 0).ToHashSet();
            var map = new Dictionary<int, int>();
            var kept = new JsonArray();
            for (int s = 0; s < samplers.Count; s++)
                if (used.Contains(s)) { map[s] = kept.Count; kept.Add(samplers[s]!.DeepClone()); }
            anim["samplers"] = kept;
            foreach (var c in channels) if (c is JsonObject co && (int?)co["sampler"] is int si && map.TryGetValue(si, out int to)) co["sampler"] = to;
        }
        if (anims.Count == 0) json.Remove("animations");
    }

    static bool Dense(JsonArray accs, int ai) => ai >= 0 && ai < accs.Count && accs[ai] is JsonObject a && a["sparse"] == null && a["bufferView"] != null;

    /// A float VEC3 accessor read in full: its buffer view (zeros when it has none, as glTF says) with its sparse
    /// values applied. Null when it isn't a float VEC3 in the GLB's own buffer.
    static float[]? ReadVec3(JsonArray accs, JsonArray views, byte[] bin, int ai)
    {
        if (ai < 0 || ai >= accs.Count || accs[ai] is not JsonObject a || (string?)a["type"] != "VEC3" || (int?)a["componentType"] != 5126) return null;
        int count = (int)a["count"]!;
        var v = new float[count * 3];
        if (a["bufferView"] is JsonNode bvn)
        {
            if (views[(int)bvn] is not JsonObject view || ((int?)view["buffer"] ?? 0) != 0) return null;
            int start = ((int?)view["byteOffset"] ?? 0) + ((int?)a["byteOffset"] ?? 0);
            int stride = (int?)view["byteStride"] ?? 12;
            if (start < 0 || start + (long)(count - 1) * stride + 12 > bin.Length) return null;
            for (int i = 0; i < count; i++)
                for (int c = 0; c < 3; c++) v[i * 3 + c] = BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(start + i * stride + c * 4));
        }
        if (a["sparse"] is JsonObject sp)
        {
            int n = (int)sp["count"]!;
            var ix = sp["indices"]!.AsObject(); var vals = sp["values"]!.AsObject();
            if (views[(int)ix["bufferView"]!] is not JsonObject iv || views[(int)vals["bufferView"]!] is not JsonObject vv) return null;
            if (((int?)iv["buffer"] ?? 0) != 0 || ((int?)vv["buffer"] ?? 0) != 0) return null;
            int ict = (int)ix["componentType"]!;
            int isz = ict == 5121 ? 1 : ict == 5123 ? 2 : 4;
            int ia = ((int?)iv["byteOffset"] ?? 0) + ((int?)ix["byteOffset"] ?? 0);
            int va = ((int?)vv["byteOffset"] ?? 0) + ((int?)vals["byteOffset"] ?? 0);
            if (ia + (long)n * isz > bin.Length || va + (long)n * 12 > bin.Length) return null;
            for (int k = 0; k < n; k++)
            {
                long idx = isz == 1 ? bin[ia + k] : isz == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(ia + k * 2)) : BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(ia + k * 4));
                if (idx < 0 || idx >= count) continue;
                for (int c = 0; c < 3; c++) v[idx * 3 + c] = BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(va + k * 12 + c * 4));
            }
        }
        return v;
    }

    /// A path AssimpNet can read as written: the file itself, or a fixed copy in <paramref name="cacheDir"/>.
    /// <paramref name="note"/>: what the skin fold and shape-key bake changed, for the import's notes.
    /// A cached copy is reused only when it is whole (its GLB header gives the file's own length), so a copy cut short
    /// by a crash is made again; a copy is written to a temporary file and moved into place, its note first (IMP-B3).
    /// A cache hit is answered before the source is read at all (IMP-L1).
    public static string Prepared(string glb, string cacheDir, out string? note)
    {
        note = null;
        try
        {
            var fi = new FileInfo(glb);
            // "v3": copies made before the skin fold (v1) or the shape-key bake (v2) are not reused
            string key = System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"v3|{fi.FullName.ToLowerInvariant()}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}")))[..16];
            string outp = Path.Combine(cacheDir, $"{Path.GetFileNameWithoutExtension(glb)}_{key}_fc.glb");
            if (Whole(outp))
            {
                Workspace.ImportCopies.Used(outp);
                try { note = File.Exists(outp + ".note") ? File.ReadAllText(outp + ".note") : null; } catch { }
                return outp;
            }
            var g = Read(File.ReadAllBytes(glb));
            if (g == null || IntegerColorAccessors(g.Json).Count == 0 && SplitSkinPrimitives(g.Json).Count == 0 && MorphMeshes(g.Json).Count == 0) return glb;
            Directory.CreateDirectory(cacheDir);
            string tmp = outp + $".{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                if (!Convert(g, tmp, out note)) return glb;
                // the note first: a reader that finds the copy finds its note
                try { if (note != null) File.WriteAllText(outp + ".note", note); else File.Delete(outp + ".note"); } catch { }
                File.Move(tmp, outp, overwrite: true);
            }
            finally { try { File.Delete(tmp); } catch { } }
            return outp;
        }
        catch { return glb; }   // unreadable as GLB: let the importer report it as usual
    }

    /// A cached copy that is all there: a GLB whose header gives the file's own length.
    static bool Whole(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> h = stackalloc byte[12];
            return fs.Length >= 12 && fs.ReadAtLeast(h, 12, throwOnEndOfStream: false) == 12
                   && BinaryPrimitives.ReadUInt32LittleEndian(h) == Magic && BinaryPrimitives.ReadUInt32LittleEndian(h[8..]) == fs.Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // ------------------------------------------------------------------ skin sets

    /// Primitives whose skin is split over more than one JOINTS_n/WEIGHTS_n set (all in the GLB's own buffer).
    static List<JsonObject> SplitSkinPrimitives(JsonObject json)
    {
        var found = new List<JsonObject>();
        if (json["meshes"] is not JsonArray meshes || json["accessors"] is not JsonArray accs || json["bufferViews"] is not JsonArray views) return found;
        foreach (var m in meshes)
            if (m?["primitives"] is JsonArray prims)
                foreach (var p in prims)
                    if (p?["attributes"] is JsonObject attrs && attrs.ContainsKey("JOINTS_1") && attrs.ContainsKey("WEIGHTS_1"))
                    {
                        var sets = SkinSets(attrs);
                        int count = sets.Count > 0 && Plain(accs, views, sets[0].Weights) ? (int)accs[sets[0].Weights]!["count"]! : -1;
                        if (sets.Count >= 2 && sets.All(s => Plain(accs, views, s.Joints) && Plain(accs, views, s.Weights)
                                                             && (int)accs[s.Joints]!["count"]! == count && (int)accs[s.Weights]!["count"]! == count))
                            found.Add(attrs);
                    }
        return found;

        static bool Plain(JsonArray accs, JsonArray views, int ai) =>
            ai >= 0 && ai < accs.Count && accs[ai] is JsonObject a && a["bufferView"] != null && a["sparse"] == null && (string?)a["type"] == "VEC4"
            && (int)a["bufferView"]! < views.Count && views[(int)a["bufferView"]!] is JsonObject v && ((int?)v["buffer"] ?? 0) == 0;
    }

    /// The JOINTS_n/WEIGHTS_n accessor pairs of a primitive's attributes, n = 0, 1, ... while both are present.
    static List<(int Joints, int Weights)> SkinSets(JsonObject attrs)
    {
        var sets = new List<(int, int)>();
        for (int n = 0; attrs[$"JOINTS_{n}"] is JsonNode j && attrs[$"WEIGHTS_{n}"] is JsonNode w; n++) sets.Add(((int)j, (int)w));
        return sets;
    }

    /// Folds each primitive's skin sets into one JOINTS_0 (unsigned short) / WEIGHTS_0 (float) pair holding every
    /// vertex's 4 largest influences, renormalised; the other sets are removed. Returns how many vertices had more than 4.
    static int FoldSkinSets(JsonObject json, byte[] src, MemoryStream bin, List<JsonObject> prims, out int vertices)
    {
        var accs = json["accessors"]!.AsArray(); var views = json["bufferViews"]!.AsArray();
        int over = 0; vertices = 0;
        foreach (var attrs in prims)
        {
            var sets = SkinSets(attrs);
            int count = (int)accs[sets[0].Weights]!["count"]!;
            vertices += count;
            var joints = new byte[count * 4 * 2]; var weights = new byte[count * 4 * 4];
            // each accessor's layout read once, not per vertex and component (IMP-L2)
            var layout = sets.Select(x => (J: Layout(accs, views, x.Joints), W: Layout(accs, views, x.Weights))).ToArray();
            int max = sets.Count * 4;
            var mj = new int[max]; var mw = new float[max];
            for (int v = 0; v < count; v++)
            {
                // the same joint twice counts once, its weights added (in the order met), then largest first (stable)
                int m = 0;
                foreach (var (ja, wa) in layout)
                    for (int c = 0; c < 4; c++)
                    {
                        float w = wa.Read(src, v, c, weight: true);
                        if (!(w > 0 && float.IsFinite(w))) continue;
                        int j = (int)ja.Read(src, v, c, weight: false), at = Array.IndexOf(mj, j, 0, m);
                        if (at >= 0) mw[at] += w; else { mj[m] = j; mw[m] = w; m++; }
                    }
                for (int i = 1; i < m; i++)
                {
                    int jj = mj[i]; float ww = mw[i]; int k = i - 1;
                    while (k >= 0 && mw[k] < ww) { mj[k + 1] = mj[k]; mw[k + 1] = mw[k]; k--; }
                    mj[k + 1] = jj; mw[k + 1] = ww;
                }
                if (m > 4) over++;
                float sum = 0;
                for (int k = 0; k < 4 && k < m; k++) sum += mw[k];
                for (int k = 0; k < 4 && k < m; k++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(joints.AsSpan((v * 4 + k) * 2), (ushort)mj[k]);
                    BinaryPrimitives.WriteSingleLittleEndian(weights.AsSpan((v * 4 + k) * 4), sum > 0 ? mw[k] / sum : 0);
                }
            }
            attrs["JOINTS_0"] = AddAccessor(json, bin, 5123, count, joints);
            attrs["WEIGHTS_0"] = AddAccessor(json, bin, 5126, count, weights);
            for (int n = 1; n < sets.Count; n++) { attrs.Remove($"JOINTS_{n}"); attrs.Remove($"WEIGHTS_{n}"); }
        }
        return over;
    }

    static int AddAccessor(JsonObject json, MemoryStream bin, int componentType, int count, byte[] data, string type = "VEC4")
    {
        var accs = json["accessors"]!.AsArray(); var views = json["bufferViews"]!.AsArray();
        while (bin.Length % 4 != 0) bin.WriteByte(0);
        long start = bin.Length;
        bin.Write(data);
        views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = start, ["byteLength"] = data.Length });
        accs.Add(new JsonObject { ["bufferView"] = views.Count - 1, ["componentType"] = componentType, ["count"] = count, ["type"] = type });
        return accs.Count - 1;
    }

    /// Where a VEC4 accessor's elements are in the binary chunk.
    readonly record struct VecLayout(int Start, int Stride, int Ct, int Size)
    {
        /// Component <paramref name="c"/> of element <paramref name="i"/>: a weight as 0..1 (integer weights are always
        /// normalised in glTF), a joint as its integer value.
        public float Read(byte[] bin, int i, int c, bool weight)
        {
            int at = Start + i * Stride + c * Size;
            if (at < 0 || at + Size > bin.Length) return 0;
            float raw = Ct switch
            {
                5121 => bin[at],
                5123 => BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(at)),
                5125 => BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(at)),
                _ => BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(at)),
            };
            if (weight && Ct == 5121) return raw / 255f;
            if (weight && Ct == 5123) return raw / 65535f;
            return raw;
        }
    }

    static VecLayout Layout(JsonArray accs, JsonArray views, int ai)
    {
        var a = accs[ai]!.AsObject(); var view = views[(int)a["bufferView"]!]!.AsObject();
        int ct = (int)a["componentType"]!;
        int size = ct switch { 5121 or 5120 => 1, 5123 or 5122 => 2, _ => 4 };
        return new VecLayout(((int?)view["byteOffset"] ?? 0) + ((int?)a["byteOffset"] ?? 0), (int?)view["byteStride"] ?? size * 4, ct, size);
    }

    sealed record Glb(JsonObject Json, byte[] Bin);

    static Glb? Read(byte[] b)
    {
        if (b.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(b) != Magic) return null;
        int at = 12;
        JsonObject? json = null; byte[] bin = [];
        while (at + 8 <= b.Length)
        {
            int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at + 4));
            if (at + 8 + len > b.Length) return null;
            if (type == ChunkJson) json = JsonNode.Parse(Encoding.UTF8.GetString(b, at + 8, len).TrimEnd('\0', ' '))?.AsObject();
            else if (type == ChunkBin) bin = b.AsSpan(at + 8, len).ToArray();
            at += 8 + len;
        }
        return json == null ? null : new Glb(json, bin);
    }

    static List<int> IntegerColorAccessors(JsonObject json)
    {
        var found = new SortedSet<int>();
        if (json["meshes"] is not JsonArray meshes || json["accessors"] is not JsonArray accs) return [];
        foreach (var m in meshes)
            if (m?["primitives"] is JsonArray prims)
                foreach (var p in prims)
                    if (p?["attributes"] is JsonObject attrs)
                        foreach (var (k, v) in attrs)
                            if (k.StartsWith("COLOR_", StringComparison.Ordinal) && v != null && (int)v is int ai && ai >= 0 && ai < accs.Count
                                && accs[ai] is JsonObject a && (int?)a["componentType"] is 5121 or 5123 && a["bufferView"] != null && a["sparse"] == null)
                                found.Add(ai);
        return found.ToList();
    }

    static void Write(string path, JsonObject json, byte[] bin)
    {
        var j = Encoding.UTF8.GetBytes(json.ToJsonString());
        int jPad = (4 - j.Length % 4) % 4;
        using var fs = File.Create(path);
        Span<byte> h = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(h, Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(h[4..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(h[8..], (uint)(12 + 8 + j.Length + jPad + 8 + bin.Length));
        fs.Write(h);
        Chunk(fs, ChunkJson, j, jPad, (byte)' ');
        Chunk(fs, ChunkBin, bin, 0, 0);
        static void Chunk(Stream s, uint type, byte[] data, int pad, byte padByte)
        {
            Span<byte> ch = stackalloc byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(ch, (uint)(data.Length + pad));
            BinaryPrimitives.WriteUInt32LittleEndian(ch[4..], type);
            s.Write(ch); s.Write(data);
            for (int i = 0; i < pad; i++) s.WriteByte(padByte);
        }
    }
}
