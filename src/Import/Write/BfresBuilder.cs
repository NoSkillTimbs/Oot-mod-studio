using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Import.Write;

/// Writes a game-loadable OoT model: the vanilla template BFRES with some shapes replaced by new ones.
///
/// It does not re-serialise the file (Switch Toolbox's Syroot save changes the relocation sections, string storage,
/// vertex layout and shape flags, which is what broke the Malon mod). Instead it keeps every byte of the template's
/// CPU data (skeleton, materials, shader assigns, strings) and appends new structures after it:
///   FVTX/FSHP arrays, dictionaries, meshes, bounding data, attribute tables, copied materials, new strings.
/// The GPU region is rebuilt in the vanilla layout: one interleaved vertex buffer per shape with the template's
/// attribute formats, 256-byte aligned index and vertex buffers, per-LOD vertex ranges with 16-bit indices,
/// bone indices into the skeleton's smooth matrix table (_i1/_w1 when more than four influences), shape flag
/// "owns vertex buffer", bounding boxes/spheres computed the way the game's toolchain does, and a 6-section
/// relocation table. Requires the external string table to be installed (Studio.EnsureExternalStrings) because
/// names are resolved through Syroot.
public sealed class BfresBuilder
{
    // ------------------------------------------------------------------ public API

    public BuildResult Build(BuildRequest req)
    {
        var warnings = new List<string>();
        var texNotes = new List<string>();
        var tpl = new Template(req.TemplateBfres);
        var w = new Writer(tpl, warnings);

        // kept template shapes first (original order), then the new ones
        foreach (var s in tpl.Shapes)
            if (!req.DropTemplateShapes.Contains(s.Name)) w.Keep(s);

        var textures = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var usedNames = new HashSet<string>(w.ShapeNames, StringComparer.Ordinal);

        // Every dropped game part keeps its name as an empty placeholder: the game shows/hides parts by name (Link's
        // hat, hair and tunic pieces for masks and armour), and a missing name stops it from loading the character.
        // A new mesh that already carries the game part's name takes its place instead.
        var newNames = new HashSet<string>(req.Meshes.Select(m => m.Mesh.Name), StringComparer.Ordinal);

        // ---- materials and textures: exactly what the material resolver decided (src/Import/Materials)
        var plan = req.Materials;
        var resolvedMat = plan != null ? Enumerable.Repeat(-1, plan.Materials.Count).ToArray() : [];
        using (Import.ImportTimer.Time("build/bfres: textures"))
            foreach (var (name, data) in MakeTextures(req.TextureWrites, req.ReadGameTexture, warnings, texNotes)) textures["Tex/" + name + ".bntx.zs"] = data;
        var lenders = new Dictionary<byte[], Template>();
        int MaterialFor(int resolved, Template tpl, int tplMat, string tplName)
        {
            if (resolvedMat[resolved] >= 0) return resolvedMat[resolved];
            var r = plan!.Materials[resolved];
            if (r.UseGameMaterial) return resolvedMat[resolved] = tplMat;
            var slots = new Dictionary<int, string>();
            var samplers = tpl.SamplerKeys(tplMat);
            var refs = tpl.Res.Models[0].Materials[tplMat].TextureRefs ?? [];
            foreach (var s in r.Slots)
            {
                int k = samplers.IndexOf(s.Sampler);
                if (k < 0 || k >= refs.Count || s.TextureName == null) continue;
                if (s.TextureName != refs[k]) slots[k] = s.TextureName;
            }
            string newMatName = Unique($"{tplName}_Imp{w.NewMaterialNames.Count()}", w.TemplateMaterialNames.Concat(w.NewMaterialNames));
            return resolvedMat[resolved] = w.CopyMaterial(tpl, tplMat, newMatName, slots, r.Params);
        }
        if (req.KeepPartNames)
            foreach (var s in tpl.Shapes)
            {
                if (!req.DropTemplateShapes.Contains(s.Name) || newNames.Contains(s.Name)) continue;
                var orig = tpl.ReadMesh(s);
                w.AddShape(Placeholder(orig, Math.Max(1, s.LodCount)), s.Name, s.MaterialIndex, s);
                usedNames.Add(s.Name);
            }
        for (int i = 0; i < req.Meshes.Count; i++)
        {
            var lm = req.Meshes[i];
            if (plan != null && plan.Materials.Count == 0) throw new ArgumentException("The material plan is empty: the source has no materials to build with.");
            int resolved = plan != null ? Math.Clamp(lm.Mesh.Material, 0, plan.Materials.Count - 1) : -1;
            string? matName = plan != null ? plan.Materials[resolved].Borrowed : i < req.MaterialTemplate.Count ? req.MaterialTemplate[i] : null;
            // the character's own file, or the one a lent material is in
            var own = tpl; if (matName != null && req.Lent.TryGetValue(matName, out var lent) && !lenders.TryGetValue(lent.Model, out own!)) lenders[lent.Model] = own = new Template(lent.Model);
            bool isLent = !ReferenceEquals(own, tpl);
            int tplMat = matName != null ? own.MaterialIndex(isLent ? req.Lent[matName].Name : matName) : -1;
            if (matName != null && tplMat < 0) throw new ArgumentException($"Template has no material '{matName}' (it has: {string.Join(", ", tpl.MaterialNames)})");
            var layoutSrc = (isLent ? null : tpl.Shapes.FirstOrDefault(s => s.Name == lm.Mesh.Name))
                         ?? (tplMat >= 0 ? own.Shapes.FirstOrDefault(s => s.MaterialIndex == tplMat) : null)
                         ?? tpl.Shapes.Where(s => s.Skin >= 2).OrderByDescending(s => s.VertexCount).FirstOrDefault()
                         ?? tpl.Shapes[0];
            if (tplMat < 0) tplMat = layoutSrc.MaterialIndex;
            string tplName = matName ?? tpl.MaterialNames[tplMat];

            // material: the borrowed game material as it is, or its copy with the resolved textures and parameters
            int mat = plan != null ? MaterialFor(resolved, own, tplMat, tplName) : tplMat;
            // the file's own vertex colours (kept by the import's switch): say when they can't show (COL-N64SHADE)
            if (lm.Mesh.Origins.TryGetValue("_c0", out var co) && co == AttributeOrigin.Source && VertexColourCheck.NotWhite(lm.Mesh.Colors)
                && VertexColourCheck.ForPart(lm.Mesh.Name, tplName, ReadsVertexColour(own.Res.Models[0].Materials[tplMat]), layoutSrc.Attrs.Any(a => a.Name == "_c0")) is { } vc)
                warnings.Add(vc);

            string name = lm.Mesh.Name;
            if (!name.Contains("__")) name = $"{name}__{tplName}";
            name = Unique(name, usedNames);
            usedNames.Add(name);
            w.AddShape(lm, name, mat, layoutSrc, own.SkinCounts(tplMat));
        }

        byte[] bytes;
        using (Import.ImportTimer.Time("build/bfres: finish")) bytes = w.Finish();
        var result = new BuildResult { Bfres = bytes };
        foreach (var kv in textures) result.Textures[kv.Key] = kv.Value;
        result.Warnings.AddRange(warnings);
        result.Notes.AddRange(texNotes);
        return result;
    }

    /// Whether a model's file can hold another model's material (<see cref="BuildRequest.Lent"/>).
    public static bool Takes(byte[] plainBfres, byte[] lender, string material)
    {
        var (to, from) = (new Template(plainBfres), new Template(lender));
        return from.MaterialIndex(material) is >= 0 and var m && MaterialCopier.Renumber(from, m, to) != null;
    }

    /// Every texture of a build, in order. Copies and flat maps are made one after the other (copies read the game
    /// dump); the BC7 images, about 85% of an import's time, are encoded together on <see cref="EncodeThreads.Budget"/>
    /// threads shared between them (several at once, each image's blocks split over its share) and through
    /// <see cref="EncodedTextureCache"/>. The bytes are the same as one after the other.
    internal static List<(string Name, byte[] Data)> MakeTextures(IReadOnlyList<Materials.TextureWrite> writes, Func<string, byte[]?>? readGame, List<string> warnings, List<string>? notes = null)
    {
        var data = new byte[writes.Count][];
        var said = new PreparedTexture?[writes.Count];
        var encode = new List<int>();
        for (int i = 0; i < writes.Count; i++)
        {
            if (TryCopy(writes[i], readGame, warnings) is { } copied) data[i] = copied;
            else if (writes[i].Image != null) encode.Add(i);
            else data[i] = MakeTexture(writes[i], null, warnings);
        }
        if (encode.Count > 0)
        {
            int budget = EncodeThreads.Budget;
            // biggest first, so a large image doesn't start last; each encode gets an even share of the budget
            var order = encode.OrderByDescending(i => (long)writes[i].Image!.W * writes[i].Image!.H).ToList();
            int outer = Math.Clamp(Math.Min(order.Count, budget / TexturesAtOnceDivisor), 1, budget);
            int inner = Math.Max(1, budget / outer);
            Parallel.ForEach(order, new ParallelOptions { MaxDegreeOfParallelism = outer }, i => { said[i] = Encode(writes[i], inner); data[i] = said[i]!.Bntx; });
        }
        var r = new List<(string, byte[])>(writes.Count);
        for (int i = 0; i < writes.Count; i++)
        {
            r.Add((writes[i].Name, data[i]));
            if (said[i] is not { } p) continue;
            notes?.Add("texture " + p.Note);
            // what was lossy (BC7 moving colours, a cut-out's coverage at a tiny size): information beside the texture's
            // note, not a build problem
            foreach (var l in p.Lossy) notes?.Add("texture " + (l.StartsWith(writes[i].Name, StringComparison.Ordinal) ? l : $"{writes[i].Name}: {l}"));
        }
        return r;
    }

    /// Images encoded at once = budget / this (each gets budget / that many threads). The encoder already splits one
    /// image's blocks well (1024² BC7: 10 s on 16 threads, 100 s on one), so a few at once only fills the gaps of the
    /// small images and mip tails.
    internal static int TexturesAtOnceDivisor = 4;

    /// A new image through the colour pipeline: a base colour (sRGB) or data (linear), with its material's alpha rule.
    /// A picture bigger than the game's characters have is shrunk to their biggest (<see cref="ColourPipeline.FitGame"/>).
    static PreparedTexture Encode(Materials.TextureWrite tw, int threads)
    {
        bool normal = !tw.Srgb && tw.Name.EndsWith("_Nrm", StringComparison.Ordinal);
        var use = tw.Srgb ? TextureUse.Colour : normal ? TextureUse.Normal : TextureUse.Data; var alpha = AlphaFor(tw); var img = ColourPipeline.FitGame(tw.Image!, use, alpha);
        var p = ColourPipeline.Prepare(new TextureRequest(tw.Name, img, use, alpha, tw.Cutoff) { Threads = threads, Cache = true, AlphaKnown = tw.Alpha != null, Format = normal ? BntxBuilder.Format.Bc5Unorm : null });
        return ReferenceEquals(img, tw.Image) ? p : p with { Note = $"{p.Note}; made {img.W}x{img.H} from {tw.Image!.W}x{tw.Image.H}, the biggest the game draws on a character" };
    }

    /// The pipeline's alpha rule for a write, from its material's render state: cut-out, see-through, or (opaque, or
    /// not known) data - an opaque material's alpha holds other data, and an unknown one never changes the colour.
    internal static AlphaUse AlphaFor(Materials.TextureWrite tw) => tw.Alpha switch
    {
        Preview.Transparency.CutOut => AlphaUse.CutOut,
        Preview.Transparency.SeeThrough => AlphaUse.Blend,
        _ => AlphaUse.Data,
    };

    /// A game texture copied as is under the write's name; null when there is none or it can't be read (said in a warning).
    static byte[]? TryCopy(Materials.TextureWrite tw, Func<string, byte[]?>? readGame, List<string> warnings)
    {
        if (tw.CopyOf == null) return null;
        try
        {
            if (readGame?.Invoke(tw.CopyOf) is { } plain) return BntxBuilder.Rename(plain, tw.Name);
            warnings.Add($"Texture {tw.CopyOf} couldn't be read from the game; {tw.Name} {(tw.Image != null ? "is re-encoded from its decoded image" : "is flat")}.");
        }
        catch (Exception e) { warnings.Add($"Texture {tw.CopyOf} couldn't be copied ({e.Message}); {tw.Name} {(tw.Image != null ? "is re-encoded from its decoded image" : "is flat")}."); }
        return null;
    }

    /// The .bntx bytes of one resolved texture: a game texture copied as is under its new name, else the image
    /// (BC7, sRGB for base colours), else a flat neutral map (ASTC 5x5 constant).
    internal static byte[] MakeTexture(Materials.TextureWrite tw, Func<string, byte[]?>? readGame, List<string> warnings)
    {
        if (TryCopy(tw, readGame, warnings) is { } copied) return copied;
        if (tw.Ramp != null) return tw.Ramp.Bntx(tw.Name);
        if (tw.Image != null) return Encode(tw, 0).Bntx;
        // an averaged map (Materials.NeutralMap.Average) carries its own value
        var (r, g, b, a) = tw.Flat ?? Materials.MaterialResolver.NeutralPixel(tw.Neutral ?? Materials.NeutralMap.Grey);
        return BntxBuilder.BuildConstantAstc5x5(tw.Name, 32, 32, r, g, b, a, [BntxBuilder.R, BntxBuilder.G, BntxBuilder.B, BntxBuilder.A]);
    }

    /// Whether a game material's shader reads the vertex colour attribute _c0: its shader assign maps _c0 to a buffer
    /// attribute (the same rule as <see cref="Preview.PreviewMaterial.VertexColours"/>; no shader assign counts as reading).
    internal static bool ReadsVertexColour(Material m)
    {
        if (m.ShaderAssign is not { } sa) return true;
        for (int q = 0; q < sa.AttribAssigns.Count; q++)
            if (sa.AttribAssignDict.GetKey(q) == "_c0" && sa.AttribAssigns[q] is { Length: > 0 } v && !v.StartsWith('<')) return true;
        return false;
    }

    /// A one-triangle, zero-area mesh at the first vertex of <paramref name="orig"/>, with its skinning, repeated for every LOD.
    static LodMesh Placeholder(LodMesh orig, int lods)
    {
        var o = orig.Mesh; const int K = MeshData.MaxInfluences;
        var m = new MeshData
        {
            Name = o.Name, Material = o.Material,
            Positions = [o.Positions[0], o.Positions[0], o.Positions[0]],
            Normals = Enumerable.Repeat(o.Normals.Length > 0 ? o.Normals[0] : Vector3.UnitY, 3).ToArray(),
            Uv0 = new Vector2[3], Uv1 = o.Uv1 != null ? new Vector2[3] : null,
            Colors = o.Colors != null ? Enumerable.Repeat(o.Colors[0], 3).ToArray() : null,
            Tangents = o.Tangents != null ? Enumerable.Repeat(o.Tangents[0], 3).ToArray() : null,
            Indices = [0, 1, 2],
            BoneIndices = new int[3 * K], Weights = new float[3 * K],
        };
        for (int v = 0; v < 3; v++) { Array.Copy(o.BoneIndices, 0, m.BoneIndices, v * K, K); Array.Copy(o.Weights, 0, m.Weights, v * K, K); }
        var lm = new LodMesh { Mesh = m };
        for (int i = 0; i < lods; i++) lm.Lods.Add([0, 1, 2]);
        return lm;
    }

    /// One shape of a BFRES read back as a mesh with all its LODs (vertex positions in model space, bone indices
    /// into the skeleton). Used for round trips and for re-laying-out files saved by other tools.
    public sealed record ShapeMesh(string Name, string Material, LodMesh Mesh, int Skin, int ShapeIndex);

    /// Per-vertex data of attributes <see cref="MeshData"/> has no field for (e.g. _c1, _u2, bake): the mesh's own
    /// <see cref="MeshData.Extra"/>. Filled by <see cref="ReadShapes"/> so a rebuilt shape keeps them.
    public static Dictionary<string, Vector4[]> ExtraAttributes(MeshData mesh) => mesh.Extra;

    /// The weight count a smooth-skinned shape using <paramref name="skin"/> weights is written with, for a material
    /// the game draws with <paramref name="skinCounts"/> (<see cref="Template.SkinCounts"/>): the same count when the
    /// game uses it, else the next one up, else the largest (each vertex then keeps its strongest weights). The
    /// built model (<see cref="Build.BuiltModel"/>) applies the same rule, so the preview is what is written.
    public static int SkinCountFor(IReadOnlyList<int>? skinCounts, int skin) =>
        skinCounts is { Count: > 0 } && !skinCounts.Contains(skin) ? skinCounts.FirstOrDefault(c => c >= skin, skinCounts[^1]) : skin;

    /// The weight counts (2 and up) the game's model draws each of its materials with, by material name.
    public static Dictionary<string, IReadOnlyList<int>> SkinCountsByMaterial(byte[] plainBfres) =>
        ReadShapes(plainBfres).Where(s => s.Skin >= 2).GroupBy(s => s.Material, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<int>)g.Select(s => s.Skin).Distinct().OrderBy(x => x).ToList(), StringComparer.Ordinal);

    /// The materials the game draws with one bone per vertex only (a headband, an eye): it has no shader for more.
    public static HashSet<string> OneBoneMaterials(byte[] plainBfres) =>
        ReadShapes(plainBfres).GroupBy(s => s.Material, StringComparer.Ordinal).Where(g => g.All(s => s.Skin < 2)).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

    public static List<ShapeMesh> ReadShapes(byte[] plainBfres)
    {
        var tpl = new Template(plainBfres);
        var res = new List<ShapeMesh>();
        foreach (var s in tpl.Shapes) res.Add(new ShapeMesh(s.Name, tpl.MaterialNames[s.MaterialIndex], tpl.ReadMesh(s), s.Skin, s.Index));
        return res;
    }

    static string Unique(string name, IEnumerable<string> taken)
    {
        var set = taken as HashSet<string> ?? new HashSet<string>(taken, StringComparer.Ordinal);
        if (!set.Contains(name)) return name;
        for (int i = 1; ; i++) if (!set.Contains($"{name}_{i}")) return $"{name}_{i}";
    }

    // ------------------------------------------------------------------ template

    internal sealed record Attr(string Name, ushort Format, int Offset);

    internal sealed class TplShape
    {
        public int Index, Fshp, Fvtx, MaterialIndex, BoneIndex, Skin, VertexCount, Stride, LodCount;
        public uint ShapeFlags, VertexFlag;
        public string Name = "";
        public List<Attr> Attrs = [];
        public Dictionary<string, Vector4> DefaultColor = [];
    }

    internal sealed class Template
    {
        public readonly BfresImage Img;
        public readonly ResFile Res;
        public readonly int Fmdl, Skel;
        public readonly List<TplShape> Shapes = [];
        public readonly List<string> MaterialNames = [];
        public readonly ushort[] MatrixToBone;
        public readonly int SmoothCount;
        public readonly Matrix4x4[] BindWorld, InvBind;
        public readonly short[] Smooth, Rigid, Parent;
        public readonly string[] BoneNames;

        public Template(byte[] plain)
        {
            Img = new BfresImage(plain);
            Res = Preview.ResLoader.Load(plain);
            if (Res.Models.Count != 1) throw new InvalidDataException($"Expected one model in the template, found {Res.Models.Count}");
            Fmdl = Img.Ptr(40);
            Skel = Img.Ptr(Fmdl + 24);
            var mdl = Res.Models[0];
            foreach (var m in mdl.Materials) MaterialNames.Add(m.Name ?? "");
            var sk = mdl.Skeleton;
            MatrixToBone = sk.MatrixToBoneList?.ToArray() ?? [];
            SmoothCount = sk.InverseModelMatrices?.Count ?? 0;
            int nb = sk.Bones.Count;
            Smooth = new short[nb]; Rigid = new short[nb]; Parent = new short[nb]; BoneNames = new string[nb];
            for (int i = 0; i < nb; i++) { Smooth[i] = sk.Bones[i].SmoothMatrixIndex; Rigid[i] = sk.Bones[i].RigidMatrixIndex; Parent[i] = sk.Bones[i].ParentIndex; BoneNames[i] = sk.Bones[i].Name ?? $"bone{i}"; }
            // bind pose, same math as the preview (row vectors, local = S * R * T, world = local * parentWorld)
            bool euler = sk.FlagsRotation == SkeletonFlagsRotation.EulerXYZ;
            BindWorld = new Matrix4x4[nb]; InvBind = new Matrix4x4[nb];
            for (int i = 0; i < nb; i++)
            {
                var bn = sk.Bones[i]; var r = bn.Rotation;
                var q = euler ? Preview.BfresMath.FromEulerXYZ(r.X, r.Y, r.Z) : Quaternion.Normalize(new Quaternion(r.X, r.Y, r.Z, r.W));
                var l = Preview.PreviewModel.Local(new Vector3(bn.Scale.X, bn.Scale.Y, bn.Scale.Z), q, new Vector3(bn.Position.X, bn.Position.Y, bn.Position.Z));
                BindWorld[i] = bn.ParentIndex >= 0 && bn.ParentIndex < i ? l * BindWorld[bn.ParentIndex] : l;
                InvBind[i] = Matrix4x4.Invert(BindWorld[i], out var inv) ? inv : Matrix4x4.Identity;
            }

            int nsh = Img.U16(Fmdl + 106), shs = Img.Ptr(Fmdl + 40), vbs = Img.Ptr(Fmdl + 32);
            for (int s = 0; s < nsh; s++)
            {
                int fs = shs + s * 96;
                int vbi = Img.U16(fs + 86);
                int fv = vbs + vbi * 88;
                var t = new TplShape
                {
                    Index = s, Fshp = fs, Fvtx = fv, Name = mdl.Shapes[s].Name ?? $"shape{s}",
                    ShapeFlags = Img.U32(fs + 4), MaterialIndex = Img.U16(fs + 82), BoneIndex = Img.U16(fs + 84),
                    Skin = Img.Data[fs + 90], LodCount = Img.Data[fs + 91],
                    VertexFlag = Img.U32(fv + 4), VertexCount = (int)Img.U32(fv + 80),
                };
                int nbuf = Img.Data[fv + 77];
                if ((t.ShapeFlags & 0x10) != 0 || nbuf == 0)
                    throw new NotSupportedException($"Template shape {t.Name} is a meshlet shape (flag 0x{t.ShapeFlags:X}, no vertex buffer of its own); such models (level geometry) are not supported by the writer");
                if (nbuf != 1) throw new NotSupportedException($"Template shape {t.Name} has {nbuf} vertex buffers (vanilla OoT has one)");
                t.Stride = nbuf > 0 ? (int)Img.U32(Img.Ptr(fv + 56)) : 0;
                int at = Img.Ptr(fv + 8);
                for (int a = 0; a < Img.Data[fv + 76]; a++)
                {
                    int fa = at + a * 16;
                    string an = mdl.VertexBuffers[vbi].Attributes[a].Name;
                    if (Img.U16(fa + 14) != 0) throw new NotSupportedException($"Template shape {t.Name} has a multi-buffer vertex layout (not vanilla)");
                    t.Attrs.Add(new Attr(an, BinaryPrimitives.ReadUInt16BigEndian(Img.Data.AsSpan(fa + 8)), Img.U16(fa + 12)));
                }
                foreach (var c0 in t.Attrs.Where(x => x.Name.StartsWith("_c")))
                {
                    // most common colour = default for new meshes without vertex colours
                    var counts = new Dictionary<uint, int>();
                    int off = Img.GpuBase + (int)Img.U32(fv + 72);
                    for (int v = 0; v < t.VertexCount; v++) { uint key = BinaryPrimitives.ReadUInt32LittleEndian(Img.Data.AsSpan(off + v * t.Stride + c0.Offset)); counts[key] = counts.GetValueOrDefault(key) + 1; }
                    var best = counts.MaxBy(kv => kv.Value).Key;
                    var tmp = new byte[8]; BinaryPrimitives.WriteUInt32LittleEndian(tmp, best);
                    t.DefaultColor[c0.Name] = VertexCodec.Size(c0.Format) <= 4 ? VertexCodec.Decode(tmp, c0.Format) : Vector4.One;
                }
                Shapes.Add(t);
            }
        }

        public int MaterialIndex(string name) => MaterialNames.IndexOf(name);

        /// The skin influence counts (2 and up) the game's model draws this material with. A smooth-skinned shape
        /// gets one of these (see PrepareNew): the game ships shader variants only for the combinations its own
        /// models use, and an imported 4-weight body under a copy of Malon's Mt_Skin (which the game only draws with
        /// 5) glowed bright white in game. The scan of the game's character models finds no shape outside these.
        public IReadOnlyList<int> SkinCounts(int material) =>
            Shapes.Where(s => s.MaterialIndex == material && s.Skin >= 2).Select(s => s.Skin).Distinct().OrderBy(x => x).ToList();

        /// Index of the albedo in a material's texture list (sampler "_a0", else the first "*_Alb" texture, else 0).
        public int AlbedoSlot(int material)
        {
            var m = Res.Models[0].Materials[material];
            var refs = m.TextureRefs ?? [];
            if (m.SamplerDict is { } sd)
                for (int i = 0; i < sd.Count && i < refs.Count; i++) if (sd.GetKey(i) == "_a0") return i;
            for (int i = 0; i < refs.Count; i++) if (refs[i].EndsWith("_Alb", StringComparison.Ordinal)) return i;
            return 0;
        }

        /// Sampler names of a material in texture order (as the preview loader names them).
        public List<string> SamplerKeys(int material)
        {
            var m = Res.Models[0].Materials[material];
            var keys = m.SamplerDict is { } sd ? Enumerable.Range(0, sd.Count).Select(sd.GetKey).ToList() : [];
            for (int i = keys.Count; i < (m.TextureRefs?.Count ?? 0); i++) keys.Add($"t{i}");
            return keys;
        }

        /// A material's shader parameter data and each parameter's offset in it.
        public (byte[] Data, Dictionary<string, int> Offsets)? ParamLayout(int material)
        {
            var m = Res.Models[0].Materials[material];
            if (m.ShaderParamData is not { Length: > 0 } pd || m.ShaderParams == null) return null;
            var o = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var sp in m.ShaderParams) if (sp.Name != null) o[sp.Name] = sp.DataOffset;
            return (pd, o);
        }

        public LodMesh ReadMesh(TplShape s)
        {
            var d = Img.Data;
            int off = Img.GpuBase + (int)Img.U32(s.Fvtx + 72);
            int n = s.VertexCount;
            Vector4[] A(string name)
            {
                var a = s.Attrs.FirstOrDefault(x => x.Name == name);
                if (a == null) return [];
                var r = new Vector4[n];
                for (int v = 0; v < n; v++) r[v] = VertexCodec.Decode(d.AsSpan(off + v * s.Stride + a.Offset), a.Format);
                return r;
            }
            var p = A("_p0"); var nr = A("_n0"); var t = A("_t0"); var u0 = A("_u0"); var u1 = A("_u1"); var c0 = A("_c0");
            var i0 = A("_i0"); var i1 = A("_i1"); var w0 = A("_w0"); var w1 = A("_w1");
            var md = new MeshData
            {
                Name = s.Name, Material = -1,
                Positions = new Vector3[n], Normals = new Vector3[n], Uv0 = new Vector2[n],
                Tangents = t.Length > 0 ? new Vector4[n] : null, Uv1 = u1.Length > 0 ? new Vector2[n] : null, Colors = c0.Length > 0 ? new Vector4[n] : null,
                BoneIndices = new int[n * MeshData.MaxInfluences], Weights = new float[n * MeshData.MaxInfluences],
            };
            for (int v = 0; v < n; v++)
            {
                var pos = new Vector3(p[v].X, p[v].Y, p[v].Z);
                var nrm = nr.Length > 0 ? new Vector3(nr[v].X, nr[v].Y, nr[v].Z) : Vector3.UnitY;
                var tan = t.Length > 0 ? t[v] : Vector4.Zero;
                int rigidBone = -1;
                if (s.Skin == 0) rigidBone = s.BoneIndex;
                else if (s.Skin == 1) rigidBone = Map((int)i0[v].X);
                if (rigidBone >= 0)
                {
                    var m = BindWorld[rigidBone];
                    pos = Vector3.Transform(pos, m); nrm = Vector3.TransformNormal(nrm, m);
                    var t3 = Vector3.TransformNormal(new Vector3(tan.X, tan.Y, tan.Z), m); tan = new Vector4(t3, tan.W);
                    md.BoneIndices[v * 8] = rigidBone; md.Weights[v * 8] = 1;
                }
                else
                {
                    for (int k = 0; k < s.Skin && k < 8; k++)
                    {
                        var iv = k < 4 ? i0 : i1; var wv = k < 4 ? w0 : w1;
                        if (iv.Length == 0) break;
                        float wt = wv.Length > 0 ? C(wv[v], k & 3) : (k == 0 ? 1 : 0);
                        md.BoneIndices[v * 8 + k] = Map((int)C(iv[v], k & 3));
                        md.Weights[v * 8 + k] = wt;
                    }
                }
                md.Positions[v] = pos; md.Normals[v] = nrm;
                md.Uv0[v] = u0.Length > 0 ? new Vector2(u0[v].X, u0[v].Y) : Vector2.Zero;
                if (md.Tangents != null) md.Tangents[v] = tan;
                if (md.Uv1 != null) md.Uv1[v] = new Vector2(u1[v].X, u1[v].Y);
                if (md.Colors != null) md.Colors[v] = c0[v];
            }
            foreach (var a in s.Attrs)
                if (a.Name is not ("_p0" or "_n0" or "_t0" or "_u0" or "_u1" or "_c0" or "_i0" or "_i1" or "_w0" or "_w1"))
                    ExtraAttributes(md)[a.Name] = A(a.Name);
            var lm = new LodMesh { Mesh = md };
            int me = Img.Ptr(s.Fshp + 24);
            for (int k = 0; k < s.LodCount; k++)
            {
                int fme = me + k * 56;
                uint fmt = Img.U32(fme + 40), count = Img.U32(fme + 44), first = Img.U32(fme + 48);
                int fo = Img.GpuBase + (int)Img.U32(fme + 32);
                var idx = new uint[count];
                for (int i = 0; i < count; i++) idx[i] = first + (fmt == 1 ? Img.U16(fo + i * 2) : fmt == 2 ? Img.U32(fo + i * 4) : d[fo + i]);
                lm.Lods.Add(idx);
            }
            if (lm.Lods.Count > 0) md.Indices = lm.Lods[0];
            return lm;

            int Map(int matrix) => matrix >= 0 && matrix < MatrixToBone.Length ? MatrixToBone[matrix] : 0;
            static float C(Vector4 v, int c) => c switch { 0 => v.X, 1 => v.Y, 2 => v.Z, _ => v.W };
        }

        /// Matrix-palette index for skinning with this bone (its smooth matrix, or the nearest ancestor's).
        bool HasSmooth(int b) => b >= 0 && b < Smooth.Length && Smooth[b] >= 0 && Smooth[b] < MatrixToBone.Length && MatrixToBone[Smooth[b]] == b;
        int[]? _subtree;

        /// The smooth matrix for a bone. A bone without one hands its weights to its main child that has one (Head ->
        /// Head_2: a child moves with all of its parent's motion), else to the nearest ancestor that has one. Handing
        /// Head's weights to Neck left the face behind whenever the head turned.
        public int SmoothIndexFor(int bone, out int usedBone)
        {
            if (HasSmooth(bone)) { usedBone = bone; return Smooth[bone]; }
            if (bone >= 0 && bone < Parent.Length)
            {
                if (_subtree == null)
                {
                    _subtree = new int[Parent.Length];
                    for (int i = Parent.Length - 1; i >= 0; i--) { _subtree[i]++; if (Parent[i] >= 0 && Parent[i] < i) _subtree[Parent[i]] += _subtree[i]; }
                }
                // the main child chain, up to three levels down: the child carrying most of the subtree
                int c = bone;
                for (int depth = 0; depth < 3; depth++)
                {
                    int best = -1;
                    for (int i = 0; i < Parent.Length; i++)
                        if (Parent[i] == c && !BoneNames[i].StartsWith("Ph_", StringComparison.Ordinal) && (best < 0 || _subtree[i] > _subtree[best])) best = i;
                    if (best < 0 || _subtree[best] * 2 < _subtree[c] - 1) break;   // no single main child
                    if (HasSmooth(best)) { usedBone = best; return Smooth[best]; }
                    c = best;
                }
            }
            for (int b = bone; b >= 0 && b < Smooth.Length; b = Parent[b])
                if (HasSmooth(b)) { usedBone = b; return Smooth[b]; }
            usedBone = -1; return -1;
        }

        public int RigidIndexFor(int bone)
        {
            if (bone < 0 || bone >= Rigid.Length) return -1;
            for (int j = SmoothCount; j < MatrixToBone.Length; j++) if (MatrixToBone[j] == bone) return j;
            return -1;
        }
    }

    // ------------------------------------------------------------------ prepared geometry

    sealed class Prepared
    {
        public string Name = "";
        public int Material, Skin, BoneIndex;
        public uint ShapeFlags = 2, VertexFlag = 1;
        public List<Attr> Attrs = [];
        public int Stride, VertexCount;
        public byte[] Vertices = [];
        public List<(byte[] Indices, uint Format, uint Count, uint First, Vector3 Center, Vector3 Extent)> Lods = [];
        public List<int> Palette = [];
        public List<Vector4> Spheres = [];
        // kept template shape (copied as is)
        public TplShape? Kept;
    }

    static Prepared PrepareNew(Template tpl, LodMesh lm, string name, int material, TplShape layout, List<string> warnings, IReadOnlyList<int>? skinCounts = null)
    {
        var m = lm.Mesh;
        int n = m.VertexCount;
        var extra = m.Extra.Count > 0 ? m.Extra : null;
        if (n == 0) throw new ArgumentException($"Mesh {m.Name} has no vertices");
        if (m.Normals.Length != n || m.Uv0.Length != n) throw new ArgumentException($"Mesh {m.Name}: normals/UVs must have one entry per vertex");
        var lods = lm.Lods.Count > 0 ? lm.Lods : [m.Indices];
        bool sameShape = layout.Name == m.Name;

        // ---- influences -> matrix palette indices
        int maxInf = 0;
        var inf = new (int Matrix, int Bone, float W)[n][];
        var remapped = new HashSet<string>();
        bool anyWeights = m.BoneIndices.Length >= n * MeshData.MaxInfluences && m.Weights.Length >= n * MeshData.MaxInfluences;
        for (int v = 0; v < n; v++)
        {
            var list = new List<(int Matrix, int Bone, float W)>();
            if (anyWeights)
            {
                // keep slot order up to the last non-zero weight (vanilla keeps zero-weight slots in place)
                int last = -1;
                for (int k = 0; k < MeshData.MaxInfluences; k++) if (m.Weights[v * MeshData.MaxInfluences + k] > 0) last = k;
                for (int k = 0; k <= last; k++)
                {
                    float wt = Math.Max(0, m.Weights[v * MeshData.MaxInfluences + k]);
                    list.Add((-1, m.BoneIndices[v * MeshData.MaxInfluences + k], wt));
                }
            }
            if (list.Count == 0) list.Add((-1, layout.Skin == 0 ? layout.BoneIndex : RootSkinBone(tpl), 1));
            inf[v] = list.ToArray();
        }
        // rigid layouts: every vertex has a single bone
        bool single = inf.All(x => x.Length == 1);
        int mode; // 0 = bound to one bone (skin 0), 1 = rigid matrices, 2 = smooth skinning
        if (single && layout.Skin == 0 && inf.All(x => x[0].Bone == inf[0][0].Bone)) mode = 0;
        else if (single && layout.Skin == 1 && inf.All(x => tpl.RigidIndexFor(x[0].Bone) >= 0)) mode = 1;
        else mode = 2;

        for (int v = 0; v < n; v++)
        {
            var list = new List<(int Matrix, int Bone, float W)>();
            foreach (var (_, bone, wt) in inf[v])
            {
                int matrix, used;
                if (mode == 1) { matrix = tpl.RigidIndexFor(bone); used = bone; }
                else if (mode == 0) { matrix = 0; used = bone; }
                else
                {
                    matrix = tpl.SmoothIndexFor(bone, out used);
                    if (matrix < 0) throw new ArgumentException($"Mesh {m.Name}: bone {(bone >= 0 && bone < tpl.BoneNames.Length ? tpl.BoneNames[bone] : bone.ToString())} and its ancestors have no skinning matrix in the template");
                    if (used != bone) remapped.Add($"{tpl.BoneNames[bone]}→{tpl.BoneNames[used]}");
                }
                // merge duplicates created by moving weights to an ancestor
                int at = used != bone ? list.FindIndex(x => x.Matrix == matrix) : -1;
                if (at >= 0) list[at] = (matrix, used, list[at].W + wt); else list.Add((matrix, used, wt));
            }
            if (list.Count > 8) list = list.OrderByDescending(x => x.W).Take(8).ToList();
            float sum = list.Sum(x => x.W);
            inf[v] = list.Select(x => (x.Matrix, x.Bone, x.W / sum)).ToArray();
            maxInf = Math.Max(maxInf, list.Count);
        }
        if (remapped.Count > 0) warnings.Add($"Mesh {m.Name}: weights moved to the nearest bone with a skinning matrix: {string.Join(", ", remapped.Take(12))}{(remapped.Count > 12 ? "…" : "")}");

        int skin = mode == 0 ? 0 : mode == 1 ? 1 : Math.Max(2, maxInf);
        if (mode == 2 && sameShape && layout.Skin >= skin) skin = layout.Skin;   // keep the vanilla layout of the shape being rebuilt
        // a weight count the game draws this material with (see Template.SkinCounts): the next one up, else the largest,
        // keeping each vertex's strongest influences when that is fewer than it has
        if (mode == 2 && SkinCountFor(skinCounts, skin) != skin)
        {
            int pick = SkinCountFor(skinCounts, skin);
            if (pick < skin)
            {
                int cut = 0;
                for (int v = 0; v < n; v++)
                {
                    if (inf[v].Length <= pick) continue;
                    var top = inf[v].OrderByDescending(x => x.W).Take(pick).ToArray();
                    float s2 = top.Sum(x => x.W);
                    inf[v] = top.Select(x => (x.Matrix, x.Bone, s2 > 0 ? x.W / s2 : 1f / pick)).ToArray();
                    cut++;
                }
                warnings.Add($"Mesh {m.Name}: {cut:N0} vertices had more than {pick} bone weights; kept their strongest {pick} (the game draws this material with at most {pick}).");
            }
            skin = pick;
        }
        int maxMatrix = inf.Max(x => x.Max(y => y.Matrix));

        // ---- attribute layout, copied from the template shape
        var attrs = new List<Attr>();
        bool uvOutside = m.Uv0.Any(u => u.X < -1e-4f || u.Y < -1e-4f || u.X > 1.0001f || u.Y > 1.0001f) || (m.Uv1?.Any(u => u.X < -1e-4f || u.Y < -1e-4f || u.X > 1.0001f || u.Y > 1.0001f) ?? false);
        bool skinGroupDone = false;
        // the vanilla skin attributes are kept only when their index format can hold the matrix indices (a rigid eye
        // shape stores 8-bit indices; behind ~377 smooth matrices its rigid ones need 16 bits)
        bool narrowIndices = layout.Attrs.Any(a => a.Name is "_i0" or "_i1" && a.Format is VertexCodec.UInt8 or VertexCodec.UInt8x2 or VertexCodec.UInt8x4);
        bool layoutSkinMatches = sameShape && layout.Skin == skin && !(maxMatrix > 255 && narrowIndices);
        foreach (var a in layout.Attrs.OrderBy(x => x.Offset))
        {
            bool isSkin = a.Name is "_i0" or "_i1" or "_w0" or "_w1";
            if (isSkin)
            {
                if (layoutSkinMatches) { attrs.Add(a with { Offset = 0 }); continue; }
                if (!skinGroupDone) { attrs.AddRange(SkinAttrs(skin, maxMatrix)); skinGroupDone = true; }
                continue;
            }
            ushort fmt = a.Format;
            if (a.Name.StartsWith("_u") && uvOutside && VertexCodec.IsUNorm(fmt)) fmt = VertexCodec.F16x2;
            // the signed one holds -1..1: a picture repeated further than that was cut off at its edge (told by the set it is written
            // from, so that a game model whose other set goes further keeps its bytes)
            else if (fmt == VertexCodec.SNorm16x2 && a.Name.StartsWith("_u") && (a.Name == "_u0" ? m.Uv0 : m.Uv1 ?? m.Uv0).Any(u => MathF.Abs(u.X) > 1.0001f || MathF.Abs(u.Y) > 1.0001f)) fmt = VertexCodec.F16x2;
            attrs.Add(new Attr(a.Name, fmt, 0));
        }
        if (!skinGroupDone && !layoutSkinMatches) attrs.AddRange(SkinAttrs(skin, maxMatrix));
        if (!attrs.Any(a => a.Name == "_p0")) attrs.Insert(0, new Attr("_p0", VertexCodec.F32x3, 0));
        // pack in order, like vanilla (stride rounded up to 4)
        if (layoutSkinMatches && attrs.Count == layout.Attrs.Count && attrs.Select(a => a.Format).SequenceEqual(layout.Attrs.OrderBy(x => x.Offset).Select(x => x.Format)))
            attrs = layout.Attrs.ToList();   // identical formats: keep the vanilla order and offsets exactly
        else
        {
            int o = 0;
            for (int i = 0; i < attrs.Count; i++) { attrs[i] = attrs[i] with { Offset = o }; o += VertexCodec.Size(attrs[i].Format); }
        }
        int stride = attrs.Max(a => a.Offset + VertexCodec.Size(a.Format));
        stride = (stride + 3) & ~3;
        foreach (var a in attrs)
            if (a.Name is not ("_p0" or "_n0" or "_t0" or "_u0" or "_u1" or "_u2" or "_c0" or "_c1" or "_i0" or "_i1" or "_w0" or "_w1" or "_b0") && !(extra?.ContainsKey(a.Name) ?? false))
                warnings.Add($"Mesh {m.Name}: attribute {a.Name} from template shape {layout.Name} has no source data; written as zero.");

        // ---- tangents when the source has none
        var tangents = m.Tangents ?? ComputeTangents(m, lods);

        // ---- per-LOD vertex ranges (vanilla stores each LOD's vertices separately and indexes them from FirstVertex)
        var p = new Prepared { Name = name, Material = material, Skin = skin, BoneIndex = mode == 0 ? inf[0][0].Bone : 0, Attrs = attrs, Stride = stride, ShapeFlags = layout.ShapeFlags | 2, VertexFlag = 1 };
        var verts = new MemoryStream();
        var buf = new byte[stride];
        int total = 0;
        var paletteBones = new SortedSet<int>();
        foreach (var x in inf) foreach (var y in x) if (y.W > 0 && mode != 0) paletteBones.Add(y.Bone);
        var sphereSets = paletteBones.ToDictionary(b => b, _ => new List<Vector3>());
        var meshSpheres = new List<List<Vector3>>();
        foreach (var lod in lods)
        {
            if (lod.Length % 3 != 0) throw new ArgumentException($"Mesh {m.Name}: index count {lod.Length} is not a multiple of 3");
            var used = lod.Distinct().OrderBy(x => x).ToArray();
            if (used.Length > 0 && used[^1] >= n) throw new ArgumentException($"Mesh {m.Name}: index {used[^1]} out of range ({n} vertices)");
            var map = new Dictionary<uint, uint>(used.Length);
            for (int i = 0; i < used.Length; i++) map[used[i]] = (uint)i;
            var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
            var lodPts = new List<Vector3>();
            foreach (var vi in used)
            {
                int v = (int)vi;
                Array.Clear(buf);
                // local space for rigid modes
                Matrix4x4 toLocal = Matrix4x4.Identity;
                if (mode != 2) toLocal = tpl.InvBind[inf[v][0].Bone];
                var pos = Vector3.Transform(m.Positions[v], toLocal);
                var nrm = mode != 2 ? Vector3.TransformNormal(m.Normals[v], toLocal) : m.Normals[v];
                var tg = tangents[v];
                if (mode != 2) tg = new Vector4(Vector3.TransformNormal(new Vector3(tg.X, tg.Y, tg.Z), toLocal), tg.W);
                // weights quantised to 8 bits, summing to 255
                var q = QuantiseWeights(inf[v]);
                foreach (var a in attrs)
                {
                    var span = buf.AsSpan(a.Offset);
                    Vector4 val = extra != null && extra.TryGetValue(a.Name, out var ex) && ex.Length == n ? ex[v] : a.Name switch
                    {
                        "_p0" => new Vector4(pos, 1),
                        "_n0" => new Vector4(nrm, 1),
                        "_t0" => new Vector4(tg.X, tg.Y, tg.Z, tg.W < 0 ? -1 : 1),
                        "_b0" => new Vector4(Vector3.Cross(nrm, new Vector3(tg.X, tg.Y, tg.Z)) * (tg.W < 0 ? -1 : 1), 0),
                        "_u0" => new Vector4(m.Uv0[v], 0, 0),
                        "_u1" or "_u2" => new Vector4(m.Uv1 != null ? m.Uv1[v] : m.Uv0[v], 0, 0),
                        "_c0" when m.Colors != null => m.Colors[v],
                        "_c0" or "_c1" => layout.DefaultColor.GetValueOrDefault(a.Name, Vector4.One),
                        "_i0" => SlotsI(inf[v], 0, skin),
                        "_i1" => SlotsI(inf[v], 4, skin),
                        "_w0" => SlotsW(q, 0, skin),
                        "_w1" => SlotsW(q, 4, skin),
                        _ => Vector4.Zero,
                    };
                    VertexCodec.Encode(span, a.Format, val);
                }
                verts.Write(buf);
                // bounding box: position in the space of every skin slot's bone (zero-weight slots included), as vanilla
                if (mode == 2)
                {
                    for (int k = 0; k < skin; k++)
                    {
                        int bone = k < inf[v].Length ? inf[v][k].Bone : inf[v][Dominant(inf[v])].Bone;   // unused slots repeat the dominant bone
                        var l = Vector3.Transform(m.Positions[v], tpl.InvBind[bone]);
                        lo = Vector3.Min(lo, l); hi = Vector3.Max(hi, l);
                    }
                    foreach (var y in inf[v]) if (y.W > 0) sphereSets[y.Bone].Add(Vector3.Transform(m.Positions[v], tpl.InvBind[y.Bone]));
                }
                else
                {
                    lo = Vector3.Min(lo, pos); hi = Vector3.Max(hi, pos);
                    if (mode == 1) sphereSets[inf[v][0].Bone].Add(pos); else lodPts.Add(pos);
                }
            }
            meshSpheres.Add(lodPts);
            uint fmt = used.Length <= 65536 ? 1u : 2u;
            var ib = new byte[lod.Length * (fmt == 1 ? 2 : 4)];
            for (int i = 0; i < lod.Length; i++)
            {
                uint r = map[lod[i]];
                if (fmt == 1) BinaryPrimitives.WriteUInt16LittleEndian(ib.AsSpan(i * 2), (ushort)r);
                else BinaryPrimitives.WriteUInt32LittleEndian(ib.AsSpan(i * 4), r);
            }
            p.Lods.Add((ib, fmt, (uint)lod.Length, (uint)total, (lo + hi) / 2, (hi - lo) / 2));
            total += used.Length;
        }
        if (lods.Count > 255) throw new ArgumentException($"Mesh {m.Name}: too many LODs");
        p.VertexCount = total;
        p.Vertices = verts.ToArray();
        p.Palette = mode == 0 ? [] : paletteBones.ToList();
        if (mode == 0) foreach (var pts in meshSpheres) { var (c, r) = BoundingMath.MinSphere(pts); p.Spheres.Add(new Vector4(c, r)); }
        else foreach (var b in p.Palette) { var (c, r) = BoundingMath.MinSphere(sphereSets[b]); p.Spheres.Add(new Vector4(c, r)); }
        return p;
    }

    static int RootSkinBone(Template tpl) => tpl.MatrixToBone.Length > 0 ? tpl.MatrixToBone[0] : 0;

    static List<Attr> SkinAttrs(int skin, int maxMatrix)
    {
        var r = new List<Attr>();
        if (skin == 0) return r;
        bool wide = maxMatrix > 255;
        ushort IFmt(int c) => wide ? (c == 1 ? VertexCodec.UInt16 : c == 2 ? VertexCodec.UInt16x2 : VertexCodec.UInt16x4) : (c == 1 ? VertexCodec.UInt8 : c == 2 ? VertexCodec.UInt8x2 : VertexCodec.UInt8x4);
        ushort WFmt(int c) => c == 1 ? VertexCodec.UNorm8 : c == 2 ? VertexCodec.UNorm8x2 : VertexCodec.UNorm8x4;
        if (skin == 1) { r.Add(new Attr("_i0", IFmt(1), 0)); return r; }
        int c0 = Math.Min(4, skin), c1 = skin - c0;
        r.Add(new Attr("_i0", IFmt(c0), 0));
        r.Add(new Attr("_w0", WFmt(c0), 0));
        if (c1 > 0) { r.Add(new Attr("_i1", IFmt(c1), 0)); r.Add(new Attr("_w1", WFmt(c1), 0)); }
        return r;
    }

    // Vanilla convention: slots past a vertex's influences repeat its strongest matrix index with weight 0; components past
    // the shape's skin count (e.g. the 8th of skin 7) hold index 1 / weight 255. The shader never reads those.
    static Vector4 SlotsI((int Matrix, int Bone, float W)[] inf, int start, int skin)
    {
        Span<float> v = stackalloc float[4];
        int pad = Dominant(inf);
        for (int k = 0; k < 4; k++) { int s = start + k; v[k] = s >= skin ? 1 : s < inf.Length ? inf[s].Matrix : inf[pad].Matrix; }
        return new Vector4(v[0], v[1], v[2], v[3]);
    }

    static int Dominant((int Matrix, int Bone, float W)[] inf)
    {
        int best = 0;
        for (int i = 1; i < inf.Length; i++) if (inf[i].W > inf[best].W) best = i;
        return best;
    }

    static Vector4 SlotsW(int[] q, int start, int skin)
    {
        Span<float> v = stackalloc float[4];
        for (int k = 0; k < 4; k++) { int s = start + k; v[k] = s >= skin ? 1 : s < q.Length ? q[s] / 255f : 0; }
        return new Vector4(v[0], v[1], v[2], v[3]);
    }

    static int[] QuantiseWeights((int Matrix, int Bone, float W)[] inf)
    {
        var q = new int[inf.Length];
        int sum = 0;
        for (int i = 0; i < q.Length; i++) { q[i] = (int)MathF.Round(inf[i].W * 255); sum += q[i]; }
        // fix rounding so the total is exactly 255 (largest weight absorbs the difference)
        if (q.Length > 0 && sum != 255)
        {
            int big = 0; for (int i = 1; i < q.Length; i++) if (inf[i].W > inf[big].W) big = i;
            q[big] = Math.Clamp(q[big] + 255 - sum, 0, 255);
        }
        return q;
    }

    static Vector4[] ComputeTangents(MeshData m, IReadOnlyList<uint[]> lods)
    {
        int n = m.VertexCount;
        var tan = new Vector3[n]; var bit = new Vector3[n];
        var idx = lods.Count > 0 ? lods[0] : m.Indices;
        for (int i = 0; i + 2 < idx.Length; i += 3)
        {
            int a = (int)idx[i], b = (int)idx[i + 1], c = (int)idx[i + 2];
            var e1 = m.Positions[b] - m.Positions[a]; var e2 = m.Positions[c] - m.Positions[a];
            var d1 = m.Uv0[b] - m.Uv0[a]; var d2 = m.Uv0[c] - m.Uv0[a];
            float r = d1.X * d2.Y - d2.X * d1.Y;
            if (MathF.Abs(r) < 1e-12f) continue;
            r = 1 / r;
            var t = (e1 * d2.Y - e2 * d1.Y) * r; var bt = (e2 * d1.X - e1 * d2.X) * r;
            tan[a] += t; tan[b] += t; tan[c] += t; bit[a] += bt; bit[b] += bt; bit[c] += bt;
        }
        var res = new Vector4[n];
        for (int v = 0; v < n; v++)
        {
            var nn = m.Normals[v];
            var t = tan[v] - nn * Vector3.Dot(nn, tan[v]);
            if (t.LengthSquared() < 1e-12f) t = Vector3.Cross(nn, MathF.Abs(nn.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX);
            t = Vector3.Normalize(t);
            float sgn = Vector3.Dot(Vector3.Cross(nn, t), bit[v]) < 0 ? -1 : 1;
            res[v] = new Vector4(t, sgn);
        }
        return res;
    }

    // ------------------------------------------------------------------ file writer

    sealed class Writer
    {
        readonly Template _t;
        readonly List<string> _warn;
        readonly BfresImage _img;
        readonly List<Prepared> _shapes = [];
        readonly List<(string Name, Template From, int Source, IReadOnlyDictionary<int, string> Textures, IReadOnlyDictionary<string, byte[]> Params)> _newMaterials = [];
        public IEnumerable<string> ShapeNames => _shapes.Select(s => s.Name);
        public IEnumerable<string> TemplateMaterialNames => _t.MaterialNames;
        public IEnumerable<string> NewMaterialNames => _newMaterials.Select(m => m.Name);

        public Writer(Template t, List<string> warnings) { _t = t; _img = t.Img; _warn = warnings; }

        public void Keep(TplShape s) => _shapes.Add(new Prepared { Name = s.Name, Material = s.MaterialIndex, Kept = s });

        public void AddShape(LodMesh lm, string name, int material, TplShape layout, IReadOnlyList<int>? skinCounts = null) =>
            _shapes.Add(PrepareNew(_t, lm, name, material, layout, _warn, skinCounts));

        public int CopyMaterial(Template from, int source, string name, IReadOnlyDictionary<int, string> textures, IReadOnlyDictionary<string, byte[]> parameters)
        {
            _newMaterials.Add((name, from, source, textures, parameters));
            return _t.MaterialNames.Count + _newMaterials.Count - 1;
        }

        public byte[] Finish()
        {
            var d = _img.Data;
            int cpuEnd = _img.CpuEnd;
            var outCpu = d.AsSpan(0, cpuEnd).ToArray();   // template CPU data, patched below
            var w = new ChunkWriter((cpuEnd + 7) & ~7);
            var strings = new Dictionary<string, Func<int>>(StringComparer.Ordinal);
            var pool = _img.StringPool();
            var newStrings = new List<string>();
            int stringsStart = 0;
            Func<int> Str(string s)
            {
                if (pool.TryGetValue(s, out int at)) return () => at;
                if (!strings.ContainsKey(s)) { newStrings.Add(s); strings[s] = () => stringsStart + NewStringOffset(newStrings, s); }
                return strings[s];
            }

            int nShapes = _shapes.Count;
            int nMats = _t.MaterialNames.Count + _newMaterials.Count;
            // ---- arrays
            int fvtxArr = w.Position; w.Zero(nShapes * 88);
            int fshpArr = w.Position; w.Zero(nShapes * 96);
            int fmatArr = 0;
            if (_newMaterials.Count > 0) { fmatArr = w.Position; w.Zero(nMats * 176); }
            int shapeDict = WriteDict(w, _shapes.Select(s => s.Name).ToList(), Str);
            int matDict = _newMaterials.Count > 0 ? WriteDict(w, _t.MaterialNames.Concat(_newMaterials.Select(m => m.Name)).ToList(), Str) : 0;

            int memPool = 0;

            // ---- shapes' substructures
            var shapeBody = new (int Meshes, int Skin, int Bbox, int Radius)[nShapes];
            for (int si = 0; si < nShapes; si++)
            {
                var s = _shapes[si];
                if (s.Kept != null) continue;
                w.Align(8);
                int meshes = w.Position; w.Zero(s.Lods.Count * 56);
                int skin = 0;
                if (s.Palette.Count > 0) { skin = w.Position; foreach (var b in s.Palette) w.U16(b); w.Align(8); }
                int bbox = w.Position;
                foreach (var l in s.Lods) for (int k = 0; k < 2; k++) { WriteV3(w, l.Center); WriteV3(w, l.Extent); }
                int radius = w.Position;
                foreach (var sp in s.Spheres) { w.F32(sp.X); w.F32(sp.Y); w.F32(sp.Z); w.F32(sp.W * 1.0005f + 1e-5f); }
                shapeBody[si] = (meshes, skin, bbox, radius);
                for (int k = 0; k < s.Lods.Count; k++)
                {
                    int subs = w.Position; w.U32(0); w.U32(s.Lods[k].Count);
                    int gfx = w.Position; w.Zero(72);
                    int bsize = w.Position; w.U32((uint)s.Lods[k].Indices.Length); w.U32(0); w.U64(0);
                    // fill the mesh struct later (needs GPU offsets); remember sub-structure positions
                    _meshSub[(si, k)] = (subs, gfx, bsize);
                }
            }
            // ---- vertex buffers' substructures
            var vtxBody = new (int Attrs, int Unk1, int Sizes, int Strides, int Unk2, int Dict)[nShapes];
            for (int si = 0; si < nShapes; si++)
            {
                var s = _shapes[si];
                if (s.Kept != null) continue;
                w.Align(8);
                int attrs = w.Position;
                foreach (var a in s.Attrs)
                {
                    w.PtrLater(Str(a.Name));
                    w.U16(BinaryPrimitives.ReverseEndianness(a.Format)); w.U16(0); w.U16(a.Offset); w.U16(0);
                }
                int unk1 = w.Position; w.Zero(72);
                int sizes = w.Position; w.U32((uint)s.Vertices.Length); w.U32(0); w.U64(0);
                int strides = w.Position; w.U32((uint)s.Stride); w.Zero(12);
                int unk2 = w.Position; w.Zero(8);
                int dict = WriteDict(w, s.Attrs.Select(a => a.Name).ToList(), Str);
                vtxBody[si] = (attrs, unk1, sizes, strides, unk2, dict);
            }
            // ---- material copies
            var matCopies = new List<(byte[] Fmat, List<(int Off, Func<int> Target, int Sec)> Ptrs)>();
            if (_newMaterials.Count > 0)
            {
                var copiers = new Dictionary<Template, MaterialCopier>();
                foreach (var nm in _newMaterials)
                {
                    if (!copiers.TryGetValue(nm.From, out var copier)) copiers[nm.From] = copier = new MaterialCopier(nm.From, _t);
                    matCopies.Add(copier.Copy(w, nm.Source, nm.Name, nm.Textures, nm.Params, nm.From.ParamLayout(nm.Source), Str, _warn));
                }
            }

            // ---- GPU layout (vanilla: index region, then vertex region, then memory pool)
            w.Align(8);
            // strings go last in the CPU chunk
            stringsStart = w.Position;
            foreach (var s in newStrings)
            {
                var b = Encoding.UTF8.GetBytes(s);
                w.U16(b.Length); w.Bytes(b); w.U8(0); w.Align(2);
            }
            w.Align(8);
            int cpuEndNew = w.Position;
            int gpuBase = (cpuEndNew + 4095) & ~4095;
            var gpu = new MemoryStream();
            void Pad(int a) { while (gpu.Length % a != 0) gpu.WriteByte(0); }
            var faceOfs = new Dictionary<(int, int), uint>();
            var keptFaceOfs = new Dictionary<int, uint>();   // template mesh struct pos -> new offset
            for (int si = 0; si < nShapes; si++)
            {
                var s = _shapes[si];
                if (s.Kept != null)
                {
                    int me = _img.Ptr(s.Kept.Fshp + 24);
                    for (int k = 0; k < s.Kept.LodCount; k++)
                    {
                        int fme = me + k * 56;
                        Pad(256);
                        keptFaceOfs[fme] = (uint)gpu.Length;
                        int bs = _img.Ptr(fme + 24);
                        gpu.Write(d, _img.GpuBase + (int)_img.U32(fme + 32), (int)_img.U32(bs));
                    }
                }
                else
                    for (int k = 0; k < s.Lods.Count; k++) { Pad(256); faceOfs[(si, k)] = (uint)gpu.Length; gpu.Write(s.Lods[k].Indices); }
            }
            Pad(256);
            int indexSize = (int)gpu.Length;
            var bufOfs = new uint[nShapes];
            for (int si = 0; si < nShapes; si++)
            {
                var s = _shapes[si];
                Pad(256);
                bufOfs[si] = (uint)gpu.Length;
                if (s.Kept != null)
                {
                    int fv = s.Kept.Fvtx;
                    int nb = d[fv + 77];
                    if (nb > 0)
                    {
                        int size = (int)_img.U32(_img.Ptr(fv + 48));
                        gpu.Write(d, _img.GpuBase + (int)_img.U32(fv + 72), size);
                        if (nb > 1) throw new NotSupportedException("multi-buffer template vertex data");
                    }
                }
                else gpu.Write(s.Vertices);
            }
            Pad(4096);
            int vertexSize = (int)gpu.Length - indexSize;
            memPool = gpuBase + (int)gpu.Length;
            int rltPos = memPool + 288;

            // ---- fill FVTX / FSHP / mesh structs
            for (int si = 0; si < nShapes; si++)
            {
                var s = _shapes[si];
                int fv = fvtxArr + si * 88, fs = fshpArr + si * 96;
                if (s.Kept != null)
                {
                    CopyStruct(w, s.Kept.Fvtx, fv, 88, memPool);
                    PatchChunkU32(w, fv + 72, bufOfs[si]);
                    PatchChunkU16(w, fv + 78, si);
                    CopyStruct(w, s.Kept.Fshp, fs, 96, memPool);
                    w.PatchU64(fs + 16, (ulong)fv);
                    PatchChunkU16(w, fs + 80, si); PatchChunkU16(w, fs + 86, si);
                    continue;
                }
                var vb = vtxBody[si];
                var cw = new ChunkWriter(fv);
                cw.Bytes("FVTX"u8); cw.U32(s.VertexFlag);
                cw.Ptr(vb.Attrs); cw.Ptr(vb.Dict); cw.Ptr(memPool, 4); cw.Ptr(vb.Unk1); cw.Ptr(vb.Unk2); cw.Ptr(vb.Sizes); cw.Ptr(vb.Strides);
                cw.U64(0); cw.U32(bufOfs[si]); cw.U8(s.Attrs.Count); cw.U8(1); cw.U16(si); cw.U32((uint)s.VertexCount); cw.U16(s.Skin); cw.U16(256);
                Merge(w, cw);
                var sb = shapeBody[si];
                cw = new ChunkWriter(fs);
                cw.Bytes("FSHP"u8); cw.U32(s.ShapeFlags);
                cw.PtrLater(Str(s.Name)); cw.Ptr(fv); cw.Ptr(sb.Meshes); cw.Ptr(sb.Skin); cw.U64(0); cw.U64(0); cw.Ptr(sb.Bbox); cw.Ptr(sb.Radius); cw.U64(0);
                cw.U16(si); cw.U16(s.Material); cw.U16(s.BoneIndex); cw.U16(si); cw.U16(s.Palette.Count); cw.U8(s.Skin); cw.U8(s.Lods.Count); cw.U8(0); cw.U8(0); cw.U16(0);
                Merge(w, cw);
                for (int k = 0; k < s.Lods.Count; k++)
                {
                    var (subs, gfx, bsize) = _meshSub[(si, k)];
                    var l = s.Lods[k];
                    cw = new ChunkWriter(sb.Meshes + k * 56);
                    cw.Ptr(subs); cw.Ptr(memPool, 4); cw.Ptr(gfx); cw.Ptr(bsize);
                    cw.U32(faceOfs[(si, k)]); cw.U32(3); cw.U32(l.Format); cw.U32(l.Count); cw.U32(l.First); cw.U16(1); cw.U16(0);
                    Merge(w, cw);
                }
            }
            // materials array: template FMATs then copies
            if (_newMaterials.Count > 0)
            {
                int oldMats = _img.Ptr(_t.Fmdl + 56);
                for (int mi = 0; mi < _t.MaterialNames.Count; mi++) CopyStruct(w, oldMats + mi * 176, fmatArr + mi * 176, 176, memPool);
                for (int ci = 0; ci < matCopies.Count; ci++)
                {
                    int dst = fmatArr + (_t.MaterialNames.Count + ci) * 176;
                    var (bytes, ptrs) = matCopies[ci];
                    w.Write(dst, bytes);
                    foreach (var (off, target, sec) in ptrs) w.DeferAt(dst + off, target, sec);
                    PatchChunkU16(w, dst + 160, _t.MaterialNames.Count + ci);
                }
            }
            w.Resolve();
            if (w.Position != cpuEndNew) throw new InvalidOperationException("internal: chunk grew after layout");

            // ---- patch the template CPU data
            int fm = _t.Fmdl;
            PutU64(outCpu, fm + 32, (ulong)fvtxArr); PutU64(outCpu, fm + 40, (ulong)fshpArr); PutU64(outCpu, fm + 48, (ulong)shapeDict);
            PutU16(outCpu, fm + 104, nShapes); PutU16(outCpu, fm + 106, nShapes);
            if (_newMaterials.Count > 0) { PutU64(outCpu, fm + 56, (ulong)fmatArr); PutU64(outCpu, fm + 64, (ulong)matDict); PutU16(outCpu, fm + 108, nMats); }
            foreach (var (fme, ofs) in keptFaceOfs) PutU32(outCpu, fme + 32, ofs);
            int bi = _img.BufferInfo;
            PutU32(outCpu, bi + 4, (uint)(memPool - gpuBase));
            PutU64(outCpu, bi + 8, (ulong)gpuBase);
            foreach (var kv in _img.Pointers) if (kv.Value == 4) PutU64(outCpu, kv.Key, (ulong)memPool);
            int blk = _img.FirstBlock;
            PutU32(outCpu, blk + 8, (uint)(rltPos - blk));

            // ---- relocation table
            var secPtrs = Enumerable.Range(0, 6).Select(_ => new List<int>()).ToArray();
            foreach (var kv in _img.Pointers)
            {
                if (kv.Key >= cpuEnd) continue;
                int sec = kv.Value;
                if (sec is < 0 or > 5) sec = 0;
                secPtrs[sec].Add(kv.Key);
            }
            foreach (var (pos, sec) in w.Pointers) secPtrs[sec].Add(pos);
            var sections = new (uint Pos, uint Size)[]
            {
                (0, (uint)cpuEndNew), ((uint)gpuBase, (uint)indexSize), ((uint)(gpuBase + indexSize), (uint)vertexSize),
                ((uint)memPool, 0), ((uint)memPool, 288), ((uint)rltPos, 0),
            };
            var rlt = new MemoryStream();
            var entries = new List<(uint, ushort, byte, byte)>();
            var secInfo = new List<(int First, int Count)>();
            for (int s = 0; s < 6; s++)
            {
                var sorted = secPtrs[s].Distinct().OrderBy(x => x).ToList();
                var e = BfresImage.EncodeEntries(sorted);
                secInfo.Add((entries.Count, e.Count));
                entries.AddRange(e);
            }
            void RU32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); rlt.Write(b); }
            rlt.Write("_RLT"u8); RU32((uint)rltPos); RU32(6); RU32(0);
            for (int s = 0; s < 6; s++) { RU32(0); RU32(0); RU32(sections[s].Pos); RU32(sections[s].Size); RU32((uint)secInfo[s].First); RU32((uint)secInfo[s].Count); }
            foreach (var (pos, sc, oc, pc) in entries) { RU32(pos); rlt.WriteByte((byte)sc); rlt.WriteByte((byte)(sc >> 8)); rlt.WriteByte(oc); rlt.WriteByte(pc); }

            // ---- assemble
            var chunk = w.ToArray();
            var outFile = new byte[rltPos + rlt.Length];
            outCpu.CopyTo(outFile, 0);
            chunk.CopyTo(outFile, w.Base);
            gpu.ToArray().CopyTo(outFile, gpuBase);
            rlt.ToArray().CopyTo(outFile, rltPos);
            PutU32(outFile, 24, (uint)rltPos);
            PutU32(outFile, 28, (uint)outFile.Length);
            return outFile;
        }

        readonly Dictionary<(int, int), (int Subs, int Gfx, int Bsize)> _meshSub = [];

        static int NewStringOffset(List<string> list, string s)
        {
            int o = 0;
            foreach (var x in list)
            {
                if (x == s) return o;
                int len = 2 + Encoding.UTF8.GetByteCount(x) + 1;
                o += (len + 1) & ~1;
            }
            throw new InvalidOperationException();
        }

        static void WriteV3(ChunkWriter w, Vector3 v) { w.F32(v.X); w.F32(v.Y); w.F32(v.Z); }

        static int WriteDict(ChunkWriter w, List<string> keys, Func<string, Func<int>> str)
        {
            w.Align(8);
            int at = w.Position;
            var nodes = ResDictBuilder.Build(keys);
            w.U32(0); w.I32(keys.Count);
            foreach (var n in nodes) { w.I32(n.Reference); w.U16(n.Left); w.U16(n.Right); w.PtrLater(str(n.Key)); }
            return at;
        }

        /// Copies a template struct into the chunk, keeping its relocated pointer slots (mempool pointers retargeted).
        void CopyStruct(ChunkWriter w, int src, int dst, int size, int memPool)
        {
            w.Write(dst, _img.Data.AsSpan(src, size));
            foreach (var kv in _img.Pointers.Where(p => p.Key >= src && p.Key < src + size))
            {
                w.Pointers.Add((dst + kv.Key - src, kv.Value));
                if (kv.Value == 4) w.PatchU64(dst + kv.Key - src, (ulong)memPool);
            }
        }

        static void Merge(ChunkWriter w, ChunkWriter part)
        {
            part.Resolve();
            w.Write(part.Base, part.ToArray());
            w.Pointers.AddRange(part.Pointers);
        }

        static void PatchChunkU16(ChunkWriter w, int pos, int v) { var b = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)v); w.Write(pos, b); }
        static void PatchChunkU32(ChunkWriter w, int pos, uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); w.Write(pos, b); }
        static void PutU16(byte[] a, int o, int v) => BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(o), (ushort)v);
        static void PutU32(byte[] a, int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(o), v);
        static void PutU64(byte[] a, int o, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(a.AsSpan(o), v);
    }
}
