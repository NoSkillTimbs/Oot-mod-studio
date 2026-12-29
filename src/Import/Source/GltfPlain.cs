using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace OotModStudio.Import.Source;

/// A .glb, .gltf or .vrm written the plain way the reader understands: a cached .glb copy when the file uses something the
/// reader gets wrong, else the file itself (which is never changed). What is written out plainly:
///  - a skin without its bones' rest places (the reader crashes the app on it): taken from the bones as they stand;
///  - bones' rest places that are off by a rounding error in the row that is always 0, 0, 0, 1 (refused): made exact;
///  - two bones of one name in one skin (the file was refused): the later one gets a number;
///  - positions, normals and texture places packed into whole numbers (refused, or read as nothing): plain numbers;
///  - a colour texture that is moved, scaled or turned, or uses a second texture layout (ignored): done to the layout;
///  - data in other files or with %20 in their names (not found): taken in.
/// Compressed meshes can't be read here and are said so (the reader showed them as rubbish or not at all).
public static class GltfPlain
{
    const uint Magic = 0x46546C67, ChunkJson = 0x4E4F534A, ChunkBin = 0x004E4942;

    /// How the note starts when the plain copy couldn't be made (the file is then read as it is).
    public const string Failed = "a plain copy of the file couldn't be made, so it was read as it is";

    public static bool IsGltf(string file) => Path.GetExtension(file).ToLowerInvariant() is ".glb" or ".gltf" or ".vrm";

    /// The path to read. Throws <see cref="InvalidDataException"/> for a compressed file, in plain words.
    /// <param name="notes">what was written differently, for the import's notes</param>
    /// <param name="moves">read for its animations: moving nodes of one name get a mark (<see cref="Unmarked"/>), as the
    /// reader gives every movement to the first of them (two characters with the same skeleton)</param>
    public static string Prepared(string file, string cacheDir, out List<string> notes, bool moves = false)
    {
        notes = [];
        JsonObject? json; byte[] bin;
        try { (json, bin) = Read(file); } catch (Exception e) when (e is not OutOfMemoryException) { return file; }   // no glTF: the reader says what is wrong
        if (json == null) return file;
        Refuse(json, file);
        try
        {
            bool marked = moves && MarkTwins(json), needed = marked || Needed(json); if (!needed && json["skins"] == null) return file;
            var all = new MemoryStream(); if (!TakeIn(json, bin, file, all)) return file;
            var g = new Work(json, all); if (!RestRows(g) && !needed) return file;
            var packed = Quantised(g, notes); SkinRest(g, notes); Unpack(g, packed); Layouts(g, notes); BoneNames(g, notes);
            var fi = new FileInfo(file); string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"p1{(marked ? "m" : "")}|{fi.FullName.ToLowerInvariant()}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}")))[..16];
            string copy = Path.Combine(cacheDir, $"{Path.GetFileNameWithoutExtension(file)}_{key}_plain.glb"), tmp = copy + $".{Guid.NewGuid():N}.tmp"; Directory.CreateDirectory(cacheDir);
            try { Write(tmp, json, all.ToArray()); File.Move(tmp, copy, overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && File.Exists(copy)) { }   // another read of the file has the same copy open
            finally { try { File.Delete(tmp); } catch (IOException) { } }
            return copy;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { notes.Clear(); notes.Add($"{Failed} ({e.Message})"); return file; }
    }

    /// Every part lists its corners by number (so no vertex is stored once per corner).
    public static bool Indexed(string file)
    {
        try { return Read(file).Item1 is { } json && Prims(json).All(p => p["indices"] != null); }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    // ------------------------------------------------------------------ what needs it

    static void Refuse(JsonObject json, string file)
    {
        string? how = null;
        foreach (var p in Prims(json)) if (p["extensions"]?["KHR_draco_mesh_compression"] != null) how = "Draco";
        foreach (var v in List(json, "bufferViews")) if (v["extensions"] is JsonObject x && (x["EXT_meshopt_compression"] ?? x["KHR_meshopt_compression"]) != null) how = "meshopt";
        if (how == null) return;
        throw new InvalidDataException($"{Path.GetFileName(file)} is compressed ({how}), which can't be read here. " +
            (how == "Draco" ? "Open it in Blender and export it again with Compression turned off, or import the .blend." : "Export it again without mesh compression, or get an uncompressed version of the model."));
    }

    static bool Needed(JsonObject json)
    {
        if (List(json, "buffers").Any(b => (string?)b["uri"] is { } u && !u.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && u.Contains('%'))) return true;
        if (List(json, "skins").Any(s => s["inverseBindMatrices"] == null)) return true;
        if (TwinBones(json).Count > 0) return true;
        var accs = List(json, "accessors").ToList();
        return Prims(json).Any(p => p["attributes"] is JsonObject a && (a.Any(x => Packs(x.Key) && Acc(accs, x.Value) is { } c && (int?)c["componentType"] != 5126) || Moved(json, p) != null));
    }

    static bool Packs(string attribute) => attribute is "POSITION" or "NORMAL" or "TANGENT" || attribute.StartsWith("TEXCOORD_", StringComparison.Ordinal);

    static JsonObject? Acc(List<JsonObject> accs, JsonNode? i) => i != null && (int)i is >= 0 and var k && k < accs.Count ? accs[k] : null;
    static IEnumerable<JsonObject> List(JsonNode json, string name) => json[name] is JsonArray a ? a.OfType<JsonObject>() : [];
    static IEnumerable<JsonObject> Prims(JsonObject json) => List(json, "meshes").SelectMany(m => List(m, "primitives"));

    /// The colour texture's reference of a part whose layout isn't simply the first one.
    static JsonObject? Moved(JsonObject json, JsonObject prim)
    {
        if ((int?)prim["material"] is not int mi || List(json, "materials").ElementAtOrDefault(mi) is not { } m) return null;
        var t = (m["pbrMetallicRoughness"]?["baseColorTexture"] ?? m["extensions"]?["KHR_materials_pbrSpecularGlossiness"]?["diffuseTexture"]) as JsonObject;
        if (t == null) return null;
        return Set(t) != 0 || t["extensions"]?["KHR_texture_transform"] is JsonObject x && Turn(x) != Matrix3x2.Identity ? t : null;
    }
    static int Set(JsonObject t) => (int?)t["extensions"]?["KHR_texture_transform"]?["texCoord"] ?? (int?)t["texCoord"] ?? 0;

    /// glTF's order: scaled, turned (counter-clockwise from the image's top left), then moved.
    static Matrix3x2 Turn(JsonObject x)
    {
        Vector2 P(string n, float d) => x[n] is JsonArray { Count: 2 } a ? new((float)(double)a[0]!, (float)(double)a[1]!) : new(d);
        Vector2 s = P("scale", 1), o = P("offset", 0); float r = (float)((double?)x["rotation"] ?? 0), c = MathF.Cos(r), n = MathF.Sin(r);
        return new Matrix3x2(s.X * c, -s.X * n, s.Y * n, s.Y * c, o.X, o.Y);
    }

    static List<(int Node, string Name)> TwinBones(JsonObject json)
    {
        var nodes = List(json, "nodes").ToList(); var twins = new List<(int, string)>();
        foreach (var s in List(json, "skins"))
        {
            // in one skin only: two parts that each bring the whole skeleton share its names, and are matched by them
            if (s["joints"] is not JsonArray joints) continue; var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (int j in joints.Select(x => (int)x!).Distinct())
                if (j >= 0 && j < nodes.Count && (string?)nodes[j]["name"] is { Length: > 0 } n && !seen.Add(n) && !twins.Any(t => t.Item1 == j)) twins.Add((j, n));
        }
        return twins;
    }

    const string Mark = "\u00a7twin";

    /// A node's own name, without the mark it was read with.
    public static string Unmarked(string name) => name.IndexOf(Mark, StringComparison.Ordinal) is > 0 and var i ? name[..i] : name;

    static bool MarkTwins(JsonObject json)
    {
        var nodes = List(json, "nodes").ToList(); var seen = new HashSet<string>(StringComparer.Ordinal); bool any = false;
        foreach (int i in List(json, "animations").SelectMany(a => List(a, "channels")).Select(c => (int?)c["target"]?["node"]).OfType<int>().Distinct().Order())
            if (i < nodes.Count && (string?)nodes[i]["name"] is { Length: > 0 } n && !seen.Add(n)) { nodes[i]["name"] = $"{n}{Mark}{i}"; any = true; }
        return any;
    }

    // ------------------------------------------------------------------ writing it plainly

    sealed class Work(JsonObject json, MemoryStream bin)
    {
        public readonly JsonObject Json = json;
        public readonly List<JsonObject> Accs = [.. List(json, "accessors")], Views = [.. List(json, "bufferViews")];

        /// An accessor's numbers, whatever way they are stored; null when its data isn't there.
        public float[]? Floats(int ai, out int wide)
        {
            var a = Accs[ai]; wide = (string)a["type"]! switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => 0 }; if (wide == 0) return null;
            int count = (int)a["count"]!, ct = (int)a["componentType"]!, size = Size(ct); bool norm = (bool?)a["normalized"] ?? false; var r = new float[count * wide]; var data = bin.GetBuffer().AsSpan(0, (int)bin.Length);
            if ((int?)a["bufferView"] is int vi)
            {
                var v = Views[vi]; int start = ((int?)v["byteOffset"] ?? 0) + ((int?)a["byteOffset"] ?? 0), stride = (int?)v["byteStride"] ?? wide * size;
                for (int i = 0; i < count; i++) for (int c = 0; c < wide; c++) r[i * wide + c] = One(data[(start + i * stride + c * size)..], ct, norm);
            }
            if (a["sparse"] is JsonObject sp)
            {
                var ix = sp["indices"]!; var vs = sp["values"]!; int ict = (int)ix["componentType"]!;
                int at = ((int?)Views[(int)ix["bufferView"]!]["byteOffset"] ?? 0) + ((int?)ix["byteOffset"] ?? 0), from = ((int?)Views[(int)vs["bufferView"]!]["byteOffset"] ?? 0) + ((int?)vs["byteOffset"] ?? 0);
                for (int k = 0; k < (int)sp["count"]!; k++) { int i = (int)One(data[(at + k * Size(ict))..], ict, false); if (i < count) for (int c = 0; c < wide; c++) r[i * wide + c] = One(data[(from + (k * wide + c) * size)..], ct, norm); }
            }
            return r;
        }
        /// Makes the last row of each matrix exact, in place; false: all were.
        public bool LastRows(int ai)
        {
            var a = Accs[ai]; if ((int?)a["bufferView"] is not int vi || (int?)a["componentType"] != 5126) return false;
            var v = Views[vi]; int start = ((int?)v["byteOffset"] ?? 0) + ((int?)a["byteOffset"] ?? 0), stride = (int?)v["byteStride"] ?? 64; var data = bin.GetBuffer().AsSpan(0, (int)bin.Length); bool any = false;
            for (int i = 0; i < (int)a["count"]!; i++)
                for (int c = 0; c < 4; c++) { var at = data.Slice(start + i * stride + c * 16 + 12, 4); float want = c == 3 ? 1 : 0; if (BinaryPrimitives.ReadSingleLittleEndian(at) != want) { BinaryPrimitives.WriteSingleLittleEndian(at, want); any = true; } }
            return any;
        }
        static int Size(int ct) => ct switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
        static float One(ReadOnlySpan<byte> b, int ct, bool norm) => ct switch
        {
            5120 => norm ? MathF.Max((sbyte)b[0] / 127f, -1) : (sbyte)b[0], 5121 => norm ? b[0] / 255f : b[0],
            5122 => BinaryPrimitives.ReadInt16LittleEndian(b) is var s && norm ? MathF.Max(s / 32767f, -1) : s, 5123 => BinaryPrimitives.ReadUInt16LittleEndian(b) is var u && norm ? u / 65535f : u,
            5125 => BinaryPrimitives.ReadUInt32LittleEndian(b), _ => BinaryPrimitives.ReadSingleLittleEndian(b),
        };

        public int Add(float[] v, string type, bool bounds = false)
        {
            int wide = type switch { "VEC2" => 2, "VEC3" => 3, "MAT4" => 16, _ => 4 }; bin.Position = bin.Length; while (bin.Length % 4 != 0) bin.WriteByte(0);
            long at = bin.Length; Span<byte> f = stackalloc byte[4]; foreach (float x in v) { BinaryPrimitives.WriteSingleLittleEndian(f, x); bin.Write(f); }
            var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = (int)at, ["byteLength"] = (int)(bin.Length - at) }; Json["bufferViews"]!.AsArray().Add(view); Views.Add(view);
            var a = new JsonObject { ["bufferView"] = Views.Count - 1, ["componentType"] = 5126, ["count"] = v.Length / wide, ["type"] = type };
            if (bounds)
            {
                float[] lo = [.. Enumerable.Range(0, wide).Select(c => Enumerable.Range(0, v.Length / wide).Min(i => v[i * wide + c]))], hi = [.. Enumerable.Range(0, wide).Select(c => Enumerable.Range(0, v.Length / wide).Max(i => v[i * wide + c]))];
                a["min"] = new JsonArray([.. lo.Select(x => (JsonNode)x)]); a["max"] = new JsonArray([.. hi.Select(x => (JsonNode)x)]);
            }
            Json["accessors"]!.AsArray().Add(a); Accs.Add(a); return Accs.Count - 1;
        }
    }

    /// Returns the parts whose positions were packed.
    static HashSet<JsonObject> Quantised(Work g, List<string> notes)
    {
        var packed = new HashSet<JsonObject>();
        var done = new Dictionary<int, int>();
        foreach (var p in Prims(g.Json))
            foreach (var attrs in new[] { p["attributes"] as JsonObject }.Concat(List(p, "targets")).OfType<JsonObject>())
                foreach (var (k, node) in attrs.ToList())
                {
                    if (!Packs(k) || Acc(g.Accs, node) is not { } a || (int?)a["componentType"] == 5126) continue;
                    int ai = (int)node!; if (!done.TryGetValue(ai, out int to)) { if (g.Floats(ai, out int wide) is not { } v) continue; done[ai] = to = g.Add(v, $"VEC{wide}", k == "POSITION"); }
                    attrs[k] = to; if (k == "POSITION" && ReferenceEquals(attrs, p["attributes"])) packed.Add(p);
                }
        if (done.Count > 0) notes.Add("the file packs its shape into small whole numbers; they were read as written");
        return packed;
    }

    /// A packed skinned shape has its true size and place in its bones' rest places, and the bones are read from those: the
    /// model would stay in packed units (a kilometre tall). Built into the shape, and taken out of the rest places.
    static void Unpack(Work g, HashSet<JsonObject> packed)
    {
        var meshes = List(g.Json, "meshes").ToList(); var nodes = List(g.Json, "nodes").ToList(); var world = Worlds(nodes); int k = 0;
        foreach (var skin in List(g.Json, "skins").ToList())
        {
            int si = k++; var used = nodes.Where(n => (int?)n["skin"] == si && (int?)n["mesh"] is >= 0 and var m && m < meshes.Count).Select(n => (int)n["mesh"]!).Distinct().ToList();
            var prims = used.SelectMany(m => List(meshes[m], "primitives")).ToList(); if (!prims.Any(packed.Contains) || skin["joints"] is not JsonArray joints || skin["inverseBindMatrices"] is not { } ib) continue;
            if (nodes.Any(n => (int?)n["mesh"] is int m && used.Contains(m) && (int?)n["skin"] != si)) continue;   // drawn another way as well
            if (g.Floats((int)ib, out _) is not { } rest || rest.Length < joints.Count * 16) continue;
            var inv = new Matrix4x4[joints.Count]; for (int j = 0; j < inv.Length; j++) inv[j] = From(rest.AsSpan(j * 16, 16));
            var to = inv.Select((m, j) => m * world[(int)joints[j]!]).ToArray(); var d = to[0];
            // the bones stand in another pose than the shape's own: only the size can be told
            if (to.Any(m => !Near(m, d))) { var s = to.Select(m => MathF.Cbrt(MathF.Abs(m.GetDeterminant()))).Order().ToArray(); d = Matrix4x4.CreateScale(s[s.Length / 2]); }
            if (Near(d, Matrix4x4.Identity) || !Matrix4x4.Invert(d, out var back)) continue;
            var turn = Matrix4x4.Transpose(back); var done = new Dictionary<(int, bool), int>();
            foreach (var p in prims)
                foreach (var a in new[] { p["attributes"] as JsonObject }.Concat(List(p, "targets")).OfType<JsonObject>())
                {
                    bool own = ReferenceEquals(a, p["attributes"]);
                    foreach (var name in new[] { "POSITION", "NORMAL" })
                    {
                        if (a[name] is not { } at || !own && name == "NORMAL") continue; int ai = (int)at;
                        if (!done.TryGetValue((ai, own), out int next))
                        {
                            if (g.Floats(ai, out int wide) is not { } v || wide != 3) continue;
                            for (int i = 0; i + 2 < v.Length; i += 3)
                            {
                                var x = new Vector3(v[i], v[i + 1], v[i + 2]); x = name == "NORMAL" ? Vector3.TransformNormal(x, turn) : own ? Vector3.Transform(x, d) : Vector3.TransformNormal(x, d);
                                if (name == "NORMAL" && x.Length() is > 1e-20f and var l) x /= l; v[i] = x.X; v[i + 1] = x.Y; v[i + 2] = x.Z;
                            }
                            done[(ai, own)] = next = g.Add(v, "VEC3", name == "POSITION");
                        }
                        a[name] = next;
                    }
                }
            skin["inverseBindMatrices"] = g.Add([.. inv.SelectMany(m => Rows(back * m))], "MAT4");
        }

        static bool Near(Matrix4x4 a, Matrix4x4 b) { float s = Math.Max(1e-9f, new Vector3(b.M11, b.M12, b.M13).Length()), t = Math.Max(1e-3f, b.Translation.Length()); for (int r = 0; r < 4; r++) for (int c = 0; c < 3; c++) if (MathF.Abs(a[r, c] - b[r, c]) > 2e-3f * (r == 3 ? t : s)) return false; return true; }
    }

    static Matrix4x4 From(ReadOnlySpan<float> m) => new(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
    static float[] Rows(Matrix4x4 m) => [m.M11, m.M12, m.M13, 0, m.M21, m.M22, m.M23, 0, m.M31, m.M32, m.M33, 0, m.M41, m.M42, m.M43, 1];

    /// Where every node stands in the file.
    static Matrix4x4[] Worlds(List<JsonObject> nodes)
    {
        var up = new int[nodes.Count]; Array.Fill(up, -1);
        for (int i = 0; i < nodes.Count; i++) if (nodes[i]["children"] is JsonArray c) foreach (var x in c) if ((int)x! is >= 0 and var k && k < up.Length) up[k] = i;
        var r = new Matrix4x4[nodes.Count];
        for (int n = 0; n < r.Length; n++) { var w = Matrix4x4.Identity; for (int i = n, steps = 0; i >= 0 && steps <= nodes.Count; i = up[i], steps++) w *= Local(nodes[i]); r[n] = w; }
        return r;
    }

    static void Layouts(Work g, List<string> notes)
    {
        var todo = Prims(g.Json).Select(p => (P: p, T: Moved(g.Json, p))).Where(x => x.T != null).ToList(); if (todo.Count == 0) return;
        foreach (var (p, t) in todo)
        {
            var attrs = p["attributes"]!.AsObject(); int set = Set(t!); if (attrs[$"TEXCOORD_{set}"] is not { } from || g.Floats((int)from, out int wide) is not { } v || wide != 2) continue;
            var m = t!["extensions"]?["KHR_texture_transform"] is JsonObject x ? Turn(x) : Matrix3x2.Identity;
            for (int i = 0; i + 1 < v.Length; i += 2) { var q = Vector2.Transform(new(v[i], v[i + 1]), m); v[i] = q.X; v[i + 1] = q.Y; }
            var first = attrs["TEXCOORD_0"]?.DeepClone(); attrs["TEXCOORD_0"] = g.Add(v, "VEC2"); if (set != 0 && first != null) attrs[$"TEXCOORD_{set}"] = first;
        }
        foreach (var t in todo.Select(x => x.T!).Distinct()) { t.Remove("texCoord"); (t["extensions"] as JsonObject)?.Remove("KHR_texture_transform"); }
        notes.Add("the file moves its colour texture or uses a second layout for it; that was built into the model");
    }

    static void SkinRest(Work g, List<string> notes)
    {
        var skins = List(g.Json, "skins").Where(s => s["inverseBindMatrices"] == null && s["joints"] is JsonArray { Count: > 0 }).ToList(); if (skins.Count == 0) return;
        var world = Worlds([.. List(g.Json, "nodes")]);
        foreach (var s in skins)
        {
            var v = new List<float>();
            foreach (var j in s["joints"]!.AsArray()) v.AddRange(Rows(Matrix4x4.Invert(world[(int)j!], out var inv) ? inv : Matrix4x4.Identity));
            s["inverseBindMatrices"] = g.Add([.. v], "MAT4");
        }
        notes.Add("the file doesn't say where its bones rest; they were taken as they stand in it");
    }

    /// A bone's rest whose last row is 0, 0, 0, 1 but for rounding: the reader refuses the whole file over it.
    static bool RestRows(Work g)
    {
        bool any = false;
        foreach (int ai in List(g.Json, "skins").Select(s => (int?)s["inverseBindMatrices"]).OfType<int>().Distinct())
            if (ai >= 0 && ai < g.Accs.Count && (string?)g.Accs[ai]["type"] == "MAT4") any |= g.LastRows(ai);
        return any;
    }

    static Matrix4x4 Local(JsonObject n)
    {
        float[]? V(string k, int c) => n[k] is JsonArray a && a.Count == c ? [.. a.Select(x => (float)(double)x!)] : null;
        if (V("matrix", 16) is { } m) return From(m);
        var r = Matrix4x4.Identity;
        if (V("scale", 3) is { } s) r *= Matrix4x4.CreateScale(s[0], s[1], s[2]);
        if (V("rotation", 4) is { } q) r *= Matrix4x4.CreateFromQuaternion(new(q[0], q[1], q[2], q[3]));
        if (V("translation", 3) is { } t) r *= Matrix4x4.CreateTranslation(t[0], t[1], t[2]);
        return r;
    }

    static void BoneNames(Work g, List<string> notes)
    {
        var twins = TwinBones(g.Json); if (twins.Count == 0) return;
        var nodes = List(g.Json, "nodes").ToList(); var used = nodes.Select(n => (string?)n["name"]).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var (node, name) in twins) { int k = 2; while (!used.Add($"{name}_{k}")) k++; nodes[node]["name"] = $"{name}_{k}"; }
        notes.Add($"{twins.Count} bone(s) share another bone's name in the file; they got a number");
    }

    // ------------------------------------------------------------------ the file

    static (JsonObject?, byte[]) Read(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); var h = new byte[12];
        if (fs.ReadAtLeast(h, 12, throwOnEndOfStream: false) < 12 || BinaryPrimitives.ReadUInt32LittleEndian(h) != Magic)
        {
            if (!Path.GetExtension(file).Equals(".gltf", StringComparison.OrdinalIgnoreCase)) return (null, []);
            fs.Position = 0; using var r = new StreamReader(fs); return (JsonNode.Parse(r.ReadToEnd()) as JsonObject, []);
        }
        JsonObject? json = null; byte[] bin = []; var c = new byte[8];
        while (fs.ReadAtLeast(c, 8, throwOnEndOfStream: false) == 8)
        {
            long len = BinaryPrimitives.ReadUInt32LittleEndian(c); if (len > fs.Length - fs.Position) return (null, []);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(c.AsSpan(4)); if (type is not (ChunkJson or ChunkBin)) { fs.Position += len; continue; }
            var d = new byte[len]; fs.ReadExactly(d); if (type == ChunkJson) json = JsonNode.Parse(Encoding.UTF8.GetString(d).TrimEnd('\0', ' ')) as JsonObject; else bin = d;
        }
        return (json, bin);
    }

    /// Every data block of the file, one after another in <paramref name="all"/>; false when one is missing.
    static bool TakeIn(JsonObject json, byte[] bin, string file, MemoryStream all)
    {
        var at = new List<long>();
        foreach (var b in List(json, "buffers"))
        {
            while (all.Length % 4 != 0) all.WriteByte(0);
            at.Add(all.Length); byte[] d = bin;
            if ((string?)b["uri"] is { } u)
            {
                if (u.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) d = Convert.FromBase64String(u[(u.IndexOf(',') + 1)..]);
                else { string dir = Path.GetDirectoryName(Path.GetFullPath(file))!, p = Path.Combine(dir, u); if (!File.Exists(p)) p = Path.Combine(dir, Uri.UnescapeDataString(u)); if (!File.Exists(p)) return false; d = File.ReadAllBytes(p); }
            }
            all.Write(d);
        }
        foreach (var v in List(json, "bufferViews")) { v["byteOffset"] = checked((int)(((long?)v["byteOffset"] ?? 0) + at[(int?)v["buffer"] ?? 0])); v["buffer"] = 0; }
        json["bufferViews"] ??= new JsonArray(); json["accessors"] ??= new JsonArray();
        return true;
    }

    static void Write(string path, JsonObject json, byte[] bin)
    {
        json["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = bin.Length });
        foreach (var k in new[] { "extensionsRequired", "extensionsUsed" }) if (json[k] is JsonArray a) { foreach (var x in a.Where(x => (string?)x is "KHR_mesh_quantization" or "KHR_texture_transform").ToList()) a.Remove(x); if (a.Count == 0) json.Remove(k); }
        var j = Encoding.UTF8.GetBytes(json.ToJsonString()); int jp = (4 - j.Length % 4) % 4, bp = (4 - bin.Length % 4) % 4;
        using var w = new BinaryWriter(File.Create(path));
        w.Write(Magic); w.Write(2u); w.Write((uint)(28 + j.Length + jp + bin.Length + bp));
        w.Write((uint)(j.Length + jp)); w.Write(ChunkJson); w.Write(j); for (int i = 0; i < jp; i++) w.Write((byte)' ');
        w.Write((uint)(bin.Length + bp)); w.Write(ChunkBin); w.Write(bin); for (int i = 0; i < bp; i++) w.Write((byte)0);
    }
}
