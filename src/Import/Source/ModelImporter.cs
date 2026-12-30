using System.Numerics;
using A = Assimp;
using OotModStudio.Import.Materials;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Source;

/// Reads FBX / glTF / GLB / OBJ / DAE (anything Assimp opens) into a <see cref="SourceModel"/>:
/// triangulated meshes baked into model space, metres, Y up, right-handed; skin weights (top 8 per vertex, normalised);
/// the rest-pose armature (bones with no weights between weighted ones included); materials with their texture files.
public static class ModelImporter
{
    /// The model files this reads (<see cref="FileIdentification.ModelExtensions"/>; .blend backups by <see cref="BlendConverter.IsBlend"/>).
    public static readonly string[] Extensions = FileIdentification.ModelExtensions;

    static readonly string[] ImageExt = FileIdentification.ImageExtensions;

    /// <param name="playAsColours">an N64 play-as model: its tunic parts in the mod's own colours (<see cref="N64.PlayAsMod.OptionWords"/>)</param>
    public static SourceModel Load(string file, IProgress<(double frac, string step)>? progress = null, bool playAsColours = false)
    {
        NeighbourPictures.Begin();
        try
        {
            var read = Read(file, progress, playAsColours);
            using (ImportTimer.Time("read/pieces")) ModelPieces.Join(read, file, f => Read(f, null, playAsColours));
            using (ImportTimer.Time("read/hands")) MissingHands.Fix(read, file, ShapeOf);
            return read;
        }
        catch (InvalidDataException e) when (CopyOf(file) is { } copy)
        {
            SourceModel m;
            try { m = Read(copy, progress, playAsColours); } catch (InvalidDataException) { throw e; }
            MissingHands.Fix(m, copy, ShapeOf);
            m.Warnings.Insert(0, $"{Path.GetFileName(file)} can't be read ({(e.Message.Contains("old format", StringComparison.Ordinal) ? "a format from before 2011" : "damaged or an unknown version")}); {Path.GetFileName(copy)} beside it, {(copy == SameOutfit(file) ? "the same outfit" : "the same model")}, is used instead");
            return m;
        }
    }

    /// Reading another download for its shape: no picture is looked for beside it.
    [ThreadStatic] static bool _shapeAlone;
    static SourceModel ShapeOf(string file) { _shapeAlone = true; try { return Read(file, null, false); } finally { _shapeAlone = false; } }

    /// The names of the colours and the normal map a material's own file beside the model gives.
    internal static (string? Colours, string? Normal) WornBy(string model, string material) => new TextureFinder(model, []).Worn(material);

    /// A picture by its name from the downloads beside the model's (kept with it, like those its materials name); null when it is nowhere.
    internal static string? PictureBeside(string model, string name, string? own)
    {
        if (NeighbourPictures.KeptFiles(model, "*").Find(f => FileIdentification.IsImageFile(f) && Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase)) is { } kept) return kept;
        return NeighbourPictures.Find(model, [new(name, [name])], out _).TryGetValue(name, out var got) ? NeighbourPictures.Keep(model, got.File, got.Of, own) : null;
    }

    /// The same model in another format beside the file ("May.FBX" and "May_ColladaMax.DAE"); those with a skeleton first.
    internal static string? CopyOf(string file)
    {
        string stem = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file); string[] order = [".glb", ".gltf", ".dae", ".fbx", ".pmx", ".smd", ".obj"];
        try
        {
            return Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(file))!)
                .Where(f => order.Contains(Path.GetExtension(f).ToLowerInvariant()) && !f.Equals(Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase)
                            && Path.GetFileNameWithoutExtension(f) is var s && (s.StartsWith(stem, StringComparison.OrdinalIgnoreCase) || stem.StartsWith(s, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(f => Array.IndexOf(order, Path.GetExtension(f).ToLowerInvariant())).FirstOrDefault() ?? SameOutfit(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// The outfit in other colours, beside a file of it that is damaged ("cos00_01" for "cos00_00").
    static string? SameOutfit(string file) => FileIdentification.Outfit(file) is not { } o ? null
        : Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(file))!, "*" + Path.GetExtension(file)).Where(f => !f.Equals(Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase)
            && FileIdentification.Outfit(f) is { } x && x.Number == o.Number && x.Who.Equals(o.Who, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();

    static SourceModel Read(string file, IProgress<(double frac, string step)>? progress, bool playAsColours)
    {
        file = Path.GetFullPath(file);
        if (!File.Exists(file)) throw new FileNotFoundException("Model file not found", file);
        // N64 object files (ModLoader64 playas .zobj) and Ship of Harkinian packs (.o2r / .otr): their own readers
        if (N64.ZobjReader.IsZobj(file)) return N64.ZobjReader.Load(file, progress, playAsColours);
        // a ModLoader64 mod archive (.pak): its play-as .zobj, unpacked (the only one, else the first, with a note;
        // the app and the CLI's --entry pick one first)
        if (N64.Ml64Pak.IsPak(file))
        {
            var zobj = N64.Ml64Pak.ExtractModel(file, null, out var note);
            var fromPak = N64.ZobjReader.Load(zobj, progress, playAsColours);
            if (note != null) fromPak.Warnings.Add(note);
            return fromPak;
        }
        if (Path.GetExtension(file).Equals(".pak", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{Path.GetFileName(file)} isn't a ModLoader64 pak. Only ModLoader64 .pak files can be imported (Unreal Engine and Quake paks are other formats).");
        if (Otr.OtrReader.IsArchive(file)) return Otr.OtrReader.Load(file, progress);
        var model = new SourceModel { File = file };
        // .blend: Blender exports it to GLB first (cached until the .blend changes)
        if (BlendConverter.IsBlend(file))
        {
            file = BlendConverter.ToGlb(file, progress);
            foreach (var h in BlendConverter.HiddenObjects(file)) model.HiddenInFile.Add(h);
        }
        // what the reader gets wrong in a glTF file is written plainly first (a cached copy)
        bool gltf = GltfPlain.IsGltf(file);
        if (gltf)
        {
            List<string> plain;
            using (ImportTimer.Time("read/plain gltf")) file = GltfPlain.Prepared(file, Workspace.ImportCopies.Converted, out plain);
            model.Warnings.AddRange(plain.Where(x => x.Contains("where its bones rest", StringComparison.Ordinal) || x.StartsWith(GltfPlain.Failed, StringComparison.Ordinal)));
        }
        // GLB colour layers stored as normalized integers (Blender's) read as NaN in AssimpNet, and of skin weights split
        // over two sets (more than 4 per vertex) it keeps only the last: use a copy with float colours and one skin set
        if (Path.GetExtension(file).ToLowerInvariant() is ".glb" or ".vrm")
            using (ImportTimer.Time("read/glb colour fix"))
            {
                file = GlbColorFix.Prepared(file, Workspace.ImportCopies.Converted, out var skinNote);
                foreach (var line in (skinNote ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    if (line.Contains("largest", StringComparison.Ordinal) || line.StartsWith("shape keys", StringComparison.Ordinal)) model.Warnings.Add(line);
            }
        string ext = Path.GetExtension(file).ToLowerInvariant(); if (ext == ".vrm") ext = ".glb";
        progress?.Report((0.02, "Reading " + Path.GetFileName(file)));

        A.Scene scene;
        using (var ctx = new A.AssimpContext())
        {
            ctx.SetConfig(new A.Configs.FBXPreservePivotsConfig(false));      // no $AssimpFbx$ helper nodes
            ctx.SetConfig(new A.Configs.RemoveEmptyBonesConfig(false));       // keep zero-weight joints: their inverse bind is the rest pose
            ctx.SetConfig(new A.Configs.FBXImportEmbeddedTexturesConfig(true));
            ctx.SetConfig(new A.Configs.NormalSmoothingAngleConfig(75));      // a file without normals: round over gentle bends only (a low-poly cheek smoothed over its edge went grey)
            ctx.SetConfig(new A.Configs.SortByPrimitiveTypeConfig(A.PrimitiveType.Point | A.PrimitiveType.Line));
            ctx.SetConfig(new A.Configs.BooleanPropertyConfig("PP_FID_IGNORE_TEXTURECOORDS", true));   // a part whose every corner takes one spot of a palette image: else its layout was thrown away
            var steps = A.PostProcessSteps.Triangulate | A.PostProcessSteps.JoinIdenticalVertices | A.PostProcessSteps.SortByPrimitiveType
                      | A.PostProcessSteps.GenerateSmoothNormals | A.PostProcessSteps.CalculateTangentSpace | A.PostProcessSteps.FlipUVs
                      | A.PostProcessSteps.FindInvalidData | A.PostProcessSteps.ValidateDataStructure;
            // joining looks at place, direction and layout only: the pages of a closed book took each other's bones. A glTF file
            // lists its vertices joined already (one that doesn't is still joined)
            if (gltf && GltfPlain.Indexed(file)) steps &= ~A.PostProcessSteps.JoinIdenticalVertices;
            try { using (ImportTimer.Time("read/assimp")) scene = ctx.ImportFile(AsciiReadable(ext == ".dae" ? ColladaReadable(file) : file), steps); }
            catch (A.AssimpException e) { throw new InvalidDataException($"Couldn't read {Path.GetFileName(file)}: {e.Message}", e); }
        }
        if (scene == null || scene.RootNode == null) throw new InvalidDataException($"Couldn't read {Path.GetFileName(file)} (no scene).");
        progress?.Report((0.45, "Converting"));

        // ------------------------------------------------------------------ space conversion (into metres, Y up)
        var (axes, unit, unitKnown, how) = SceneSpace(scene, ext);

        // ------------------------------------------------------------------ node globals
        var global = new Dictionary<A.Node, Matrix4x4>();
        var allNodes = new List<A.Node>();
        void Walk(A.Node n, Matrix4x4 parent)
        {
            var g = ToNum(n.Transform) * parent;
            global[n] = g;
            allNodes.Add(n);
            foreach (var c in n.Children) Walk(c, g);
        }
        Walk(scene.RootNode, Matrix4x4.Identity);
        var nodeByName = new Dictionary<string, A.Node>(StringComparer.Ordinal);
        foreach (var n in allNodes) nodeByName.TryAdd(n.Name ?? "", n);

        // ------------------------------------------------------------------ bones
        // Inverse bind matrices (Assimp's offset) give the true rest pose; they're the same for every mesh using a joint.
        var bindFromOffset = new Dictionary<A.Node, Matrix4x4>();
        var bindOwner = new Dictionary<A.Node, int>();   // the mesh whose skin gave each joint its bind
        var weighted = new HashSet<A.Node>();
        var meshNodes = new List<(A.Node Node, int Mesh)>();
        foreach (var n in allNodes) foreach (int mi in n.MeshIndices) meshNodes.Add((n, mi));
        foreach (var (n, mi) in meshNodes)
        {
            var mesh = scene.Meshes[mi];
            foreach (var b in mesh.Bones)
            {
                if (!nodeByName.TryGetValue(b.Name ?? "", out var bn)) { model.Warnings.Add($"mesh {mesh.Name}: skin joint '{b.Name}' has no node; ignored"); continue; }
                if (b.VertexWeightCount > 0 && b.VertexWeights.Any(w => w.Weight > 0)) weighted.Add(bn);
                if (!bindFromOffset.ContainsKey(bn) && Matrix4x4.Invert(ToNum(b.OffsetMatrix), out var invOff))
                { bindFromOffset[bn] = invOff * global[n]; bindOwner[bn] = mi; }
            }
        }
        // A skin that binds joints already bound by another mesh at another rest place (three.js exports: the head meshes
        // bound to a copy of the skeleton near the origin, the tail with Hip at the origin) is moved as a whole onto
        // the kept binds: one correction per mesh, from the first such joint, also given to the joints only it binds
        // (her face bones), so they sit on the kept head (ImportBindSpaceTests). A mesh weighted to no joint another mesh
        // binds (eyebrows, on brow joints alone) goes by a shared joint its skin only lists: listed first, it would own
        // the most joints and be taken for the kept space itself
        var meshShift = new Dictionary<int, Matrix4x4>();
        bool Weighted(A.Bone b) => b.VertexWeights.Any(w => w.Weight > 0);
        bool Shared(A.Bone b, int mi) => nodeByName.TryGetValue(b.Name ?? "", out var bn) && bindOwner.GetValueOrDefault(bn, mi) != mi;
        foreach (var (n, mi) in meshNodes)
        {
            bool listed = !scene.Meshes[mi].Bones.Any(b => Shared(b, mi) && Weighted(b));
            foreach (var b in scene.Meshes[mi].Bones)
            {
                if (meshShift.ContainsKey(mi)) break;
                if (!Shared(b, mi) || !listed && !Weighted(b) || !Matrix4x4.Invert(ToNum(b.OffsetMatrix), out var invOff)) continue;
                var bn = nodeByName[b.Name ?? ""];
                var here = invOff * global[n];
                if (Near(here, bindFromOffset[bn]) || !Matrix4x4.Invert(here, out var invHere)) continue;
                meshShift[mi] = invHere * bindFromOffset[bn];
            }
        }
        // a mesh bound only to joints such a mesh also binds, at the same rest place (her eyebrows on the face bones of
        // the copy), moves with it; meshes already in the kept space (the body, the most joints) never do
        var binds = new Dictionary<int, Dictionary<A.Node, Matrix4x4>>();
        foreach (var (n, mi) in meshNodes)
        {
            var d = binds.TryGetValue(mi, out var e) ? e : binds[mi] = [];
            foreach (var b in scene.Meshes[mi].Bones)
                if (nodeByName.TryGetValue(b.Name ?? "", out var bn) && Matrix4x4.Invert(ToNum(b.OffsetMatrix), out var io)) d.TryAdd(bn, io * global[n]);
        }
        int reference = bindOwner.Count == 0 ? -1 : bindOwner.GroupBy(x => x.Value).OrderByDescending(g => g.Count()).First().Key;
        // only a joint that carries some of the mesh's skin holds it in place; without one, most of the joints it lists do.
        // (AssimpNetter also lists joints a mesh doesn't use: a root at the origin of both skeletons left her eyebrows on the floor)
        bool Anchored(int mi)
        {
            var shared = binds[mi].Where(j => bindOwner[j.Key] != mi).ToList(); if (shared.Count == 0) return false;
            var used = scene.Meshes[mi].Bones.Where(b => b.VertexWeights.Any(w => w.Weight > 0)).Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
            if (shared.Any(j => used.Contains(j.Key.Name))) return shared.Any(j => used.Contains(j.Key.Name) && Near(j.Value, bindFromOffset[j.Key]));
            return shared.Count(j => Near(j.Value, bindFromOffset[j.Key])) * 2 > shared.Count;
        }
        // two meshes are in one space when they agree on every joint both list, not on some: the body and the hair can both
        // list a root at the origin and still have the neck in different places
        bool Together(int mi, int other)
        {
            var both = binds[mi].Where(j => binds[other].ContainsKey(j.Key)).ToList();
            return both.Count > 0 && both.All(j => Near(j.Value, binds[other][j.Key]));
        }
        var anchored = new HashSet<int>(binds.Keys.Where(mi => mi == reference || !meshShift.ContainsKey(mi) && Anchored(mi)));
        for (bool grew = meshShift.Count > 0; grew;)
        {
            grew = false;
            foreach (var mi in binds.Keys.Where(m => !meshShift.ContainsKey(m) && !anchored.Contains(m)).ToList())
                foreach (var (other, sh) in meshShift.ToList())
                    if (Together(mi, other)) { meshShift[mi] = sh; grew = true; break; }
        }
        foreach (var (bn, owner) in bindOwner)
            if (meshShift.TryGetValue(owner, out var shift)) bindFromOffset[bn] *= shift;
        var joints = new HashSet<A.Node>(bindFromOffset.Keys);
        // nodes of such a skeleton copy, named like a joint of the kept one: folded onto it (not bones of their own)
        var alias = new Dictionary<A.Node, A.Node>();
        foreach (var n in allNodes)
            if (nodeByName.TryGetValue(n.Name ?? "", out var keptNode) && keptNode != n && joints.Contains(keptNode)) alias[n] = keptNode;
        A.Node? ParentOf(A.Node n) { var p = n.Parent; while (p != null && alias.TryGetValue(p, out var k)) p = k; return p; }
        var boneNodes = new List<A.Node>();
        if (joints.Count > 0)
        {
            // every joint, the nodes between joints and their common ancestor, and the joints' (mesh-less) descendants
            var lca = joints.Aggregate((A.Node?)null, (acc, j) => acc == null ? j : CommonAncestor(acc, j))!;
            var set = new HashSet<A.Node>();
            foreach (var j in joints) for (var p = j; p != null; p = p.Parent) { set.Add(p); if (p == lca) break; }
            if (lca == scene.RootNode && !joints.Contains(lca)) set.Remove(lca);
            foreach (var j in set.ToList()) AddDescendants(j, set);
            void AddDescendants(A.Node n, HashSet<A.Node> s) { foreach (var c in n.Children) if (c.MeshCount == 0 && s.Add(c)) AddDescendants(c, s); }
            foreach (var a in alias.Keys) set.Remove(a);
            // order: parents first (document order of the walk; a joint under a folded copy after the kept parent)
            var placed = new HashSet<A.Node>();
            var pending = allNodes.Where(set.Contains).ToList();
            while (pending.Count > 0)
            {
                var next = pending.Where(n => ParentOf(n) is not { } p || !set.Contains(p) || placed.Contains(p)).ToList();
                if (next.Count == 0) next = pending;   // a loop can't happen in a tree; never stall
                foreach (var n in next) { boneNodes.Add(n); placed.Add(n); }
                pending.RemoveAll(placed.Contains);
            }
        }
        var boneIndex = new Dictionary<A.Node, int>();
        var bindWorld = new Matrix4x4[boneNodes.Count];
        for (int i = 0; i < boneNodes.Count; i++)
        {
            var n = boneNodes[i];
            int parent = ParentOf(n) is { } pn && boneIndex.TryGetValue(pn, out var pi) ? pi : -1;
            var bw = bindFromOffset.TryGetValue(n, out var fromOff) ? fromOff
                   : parent >= 0 ? ToNum(n.Transform) * bindWorld[parent] : global[n];
            bindWorld[i] = bw;
            boneIndex[n] = i;
            model.Bones.Add(new SourceBone { Name = n.Name ?? $"bone{i}", Parent = parent, BindWorld = Rigid(ConvertMatrix(bw, axes, unit)) });
        }
        progress?.Report((0.5, $"{model.Bones.Count} bones"));
        // every part's own bone lengths beside the kept ones
        var torn = new List<string>();
        if (boneIndex.Count > 1)
        {
            var at = bindWorld.Select(m => m.Translation).ToList();
            float size = Vector3.Distance(at.Aggregate(Vector3.Min), at.Aggregate(Vector3.Max));
            foreach (var (n, mi) in meshNodes)
            {
                var own = binds[mi].Where(j => boneIndex.ContainsKey(j.Key)).ToList();
                var index = own.Select((j, i) => (j.Key, i)).ToDictionary(x => x.Key, x => x.i);
                var held = scene.Meshes[mi].Bones.GroupBy(b => b.Name ?? "", StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(b => b.VertexWeights.Sum(w => w.Weight)), StringComparer.Ordinal);
                int Up(A.Node j) { for (var p = ParentOf(j); p != null; p = ParentOf(p)) if (index.TryGetValue(p, out int i)) return i; return -1; }
                float share = BindAgreement.Torn([.. own.Select(j => new BindAgreement.Joint(j.Value.Translation, at[boneIndex[j.Key]], Up(j.Key), held.GetValueOrDefault(j.Key.Name ?? "")))], size);
                if (share > 0.02f) torn.Add($"{n.Name} ({share:P0})");
            }
        }

        // ------------------------------------------------------------------ materials
        var tMats = ImportTimer.Time("read/materials + texture files");
        var texIndex = new TextureFinder(gltf && !BlendConverter.IsBlend(model.File) ? model.File : file, model.Warnings); var stoodIn = new HashSet<int>(); var eyes = new Dictionary<int, EyeWhites.Pair>(); var mirrored = new Dictionary<int, (bool U, bool V)>(); var daeMirrors = ext == ".dae" ? DaeMirrors(file) : [];
        var gltfAlpha = ext is ".glb" or ".gltf" ? GltfAlphaModes(file) : [];
        // an embedded image is decoded once, however many materials use it (the normal map check decoded it too)
        var embedded = new Dictionary<string, (int W, int H, byte[] Rgba)?>(StringComparer.Ordinal);
        (int W, int H, byte[] Rgba)? Emb(string path) => embedded.TryGetValue(path, out var e) ? e : embedded[path] = Embedded(scene, path);
        bool madeUpTints = ext == ".gltf" && UmodelTints(file); var opaque = madeUpTints ? [] : gltfAlpha.Where(x => x.Value.Mode == null).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        // a picture a material's own file names that isn't in this download may be in another beside it
        void Next(IEnumerable<string> names) { if (!_shapeAlone) texIndex.FromBeside(names, model.File); }
        Next(scene.Materials.Where(m => m.Name is { Length: > 0 } && ((TexPath(m, A.TextureType.BaseColor) ?? TexPath(m, A.TextureType.Diffuse)) is not { } link || Emb(link) == null && !texIndex.Exists(link))).Select(m => m.Name));
        // materials with files of their own say their pictures: no one sheet stands in for a link that leads nowhere
        bool ownFiles = scene.Materials.Any(m => m.Name is { Length: > 0 } && texIndex.MaterialFile(m.Name) != null);
        // the converter left the links out: the files beside the model may still have them (MaterialLinks)
        var tiles = new List<MaterialLinks.Tile>();
        // (names the file does give are checked as well, but for materials that have a picture of their own)
        bool Links(A.Material m) => (TexPath(m, A.TextureType.BaseColor) ?? TexPath(m, A.TextureType.Diffuse)) is { } link && (Emb(link) != null || texIndex.Exists(link));
        var realNames = MaterialLinks.PieceNames(model.File, scene.Meshes.Where(x => x.HasTextureCoords(0) && !(ownFiles && Links(scene.Materials[x.MaterialIndex]))).GroupBy(x => x.MaterialIndex)
            .ToDictionary(g => g.Key, g => g.SelectMany(x => x.TextureCoordinateChannels[0]).Select(t => new Vector2(t.X, t.Y)).ToList()), texIndex.MaterialFile, tiles, scene.MaterialCount,
            // ("0002 Face": the number tells apart what the file calls alike)
            ownFiles ? scene.Materials.Select((m, i) => (Name: System.Text.RegularExpressions.Regex.Replace(m.Name ?? "", @"^\d{4} (?=\D)", ""), i)).ToDictionary(x => x.i, x => x.Name) : null);
        if (realNames.Count > 0) Next(realNames.Values);
        ownFiles |= realNames.Values.Any(n => texIndex.MaterialFile(n) != null);
        var numbered = ownFiles ? null : texIndex.Numbered();
        foreach (var (m, at) in scene.Materials.Select((m, i) => (m, i)).Concat(tiles.Where(t => t.K > 0).Select(t => (m: scene.Materials[t.Material], i: t.Named))))
        {
            string name = m.Name is null or "" or "DefaultMaterial" ? $"material{model.Materials.Count}" : m.Name, own = realNames.GetValueOrDefault(at, name);
            if (own != name) name = model.Materials.Count(x => x.Name == own || x.Name.StartsWith(own + " (", StringComparison.Ordinal)) is > 0 and var same ? $"{own} ({same + 1})" : own;
            var sm = new SourceMaterial { Name = name };
            var linked = numbered != null && System.Text.RegularExpressions.Regex.Match(sm.Name, @"_(\d+)$") is { Success: true } no && int.TryParse(no.Groups[1].Value, out int row) && row < numbered.Count ? numbered[row] : default;
            if (m.HasColorDiffuse && !madeUpTints) sm.BaseColor = new Vector4(m.ColorDiffuse.X, m.ColorDiffuse.Y, m.ColorDiffuse.Z, m.ColorDiffuse.W);
            // the file's own transparency: glTF alphaMode / alphaCutoff (only when the file writes it), FBX opacity
            if (gltfAlpha.TryGetValue(m.Name ?? sm.Name, out var ga)) { sm.FileTransparency = ga.Mode; sm.FileCutoff = ga.Cutoff; sm.CutoffLeftOpen = ga.Open; sm.SilentlyOpaque = opaque.Contains(m.Name ?? sm.Name); }
            else if (ext == ".fbx" && m.HasOpacity && m.Opacity < 0.999f) sm.FileTransparency = Preview.Transparency.SeeThrough;
            string? alb = TexPath(m, A.TextureType.BaseColor) ?? TexPath(m, A.TextureType.Diffuse);
            // a converter links every material to one sample picture that was never there: read as a material that links none
            bool nowhere = (ownFiles || linked.Colour != null) && alb != null && Emb(alb) == null && !texIndex.Exists(alb);
            if (nowhere) { alb = null; sm.BaseColor = Vector4.One; }
            string? nrm = TexPath(m, A.TextureType.Normals) ?? TexPath(m, A.TextureType.NormalCamera) ?? TexPath(m, A.TextureType.Height);
            if (alb != null)
            {
                if (Emb(alb) is { } emb) sm.EmbeddedAlbedo = emb;
                else sm.AlbedoFile = texIndex.Find(alb, sm.Name, "albedo");
                // found beside a model whose converter wrote a stand-in material: its tint and transparency are made up too
                if (sm.AlbedoFile != null && texIndex.StoodIn(alb)) { stoodIn.Add(model.Materials.Count); sm.BaseColor = Vector4.One; sm.FileTransparency = Preview.Transparency.Solid; sm.FileCutoff = null; }
            }
            // an .obj's colour doesn't tint its texture (Blender and the rippers' own viewers don't): some carry random ones
            if (ext == ".obj" && alb != null && (sm.AlbedoFile != null || sm.EmbeddedAlbedo != null)) sm.BaseColor = Vector4.One;
            if (nowhere && nrm != null && Emb(nrm) == null && !texIndex.Exists(nrm)) nrm = null;
            if (nrm != null && Emb(nrm) is { } slopes) sm.EmbeddedNormal = slopes;
            else if (nrm != null) sm.NormalFile = texIndex.Find(nrm, sm.Name, "normal map");
            if (alb == null && linked.Colour != null) { sm.AlbedoFile = linked.Colour; if (nrm == null) sm.NormalFile = linked.Normal; }
            // a converter's placeholder ("dummy_material_0") that names no texture at all (umodel's .gltf; its .fbx names one that
            // never existed): the colour sheet beside the model, as for the .fbx
            if (alb == null && sm.AlbedoFile == null && TextureFinder.Placeholder(sm.Name) && texIndex.StandIn(sm.Name) is { } sheet)
            {
                sm.AlbedoFile = sheet; stoodIn.Add(model.Materials.Count); sm.BaseColor = Vector4.One; sm.FileTransparency = Preview.Transparency.Solid; sm.FileCutoff = null;
            }
            // hair its game paints in colours of its own, over a picture of one dark colour (MaterialLinks.HairColours)
            if (linked.Hair is { } hair && sm.EmbeddedAlbedo == null && (sm.AlbedoFile == null || OneColour(sm.AlbedoFile)))
            {
                static float Linear(float v) => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
                sm.AlbedoFile = null; sm.BaseColor = new Vector4(Linear(hair.X), Linear(hair.Y), Linear(hair.Z), 1); sm.FileTransparency = Preview.Transparency.Solid; model.Materials.Add(sm); continue;
            }
            // no colour texture linked (an FBX whose texture isn't wired to the material's colour, or an export without
            // one): an image the file names, else one named like the material or the model, else the folder's only image
            if (alb == null && sm.EmbeddedAlbedo == null && sm.AlbedoFile == null && texIndex.Guess(own, sm.BaseColor.W < 0.25f) is { } guess)
            {
                sm.AlbedoFile = guess.Path;
                model.Warnings.Add((NeighbourPictures.From(guess.Path) ?? texIndex.Neighbour(guess.Path)) is { } neighbour
                    ? $"{sm.Name}: its picture {Path.GetFileNameWithoutExtension(guess.Path)} comes from {neighbour}"
                    : $"{sm.Name}: the file links no colour texture; using {Path.GetFileName(guess.Path)} ({guess.Why})");
                if (nrm == null) sm.NormalFile ??= texIndex.MaterialNormal(own) ?? texIndex.GuessNormal(own);
            }
            // a mask or a roughness taken for the colours, with the colours of the same name beside it
            if (sm.AlbedoFile != null && texIndex.ColoursFor(sm.AlbedoFile) is { } colours) { model.Warnings.Add($"{sm.Name}: {Path.GetFileName(sm.AlbedoFile)} holds no colours; using {Path.GetFileName(colours)}"); sm.AlbedoFile = colours; }
            // its normal map, where the file links none: named in the material's own file, or like its colours
            if (nrm == null && sm.NormalFile == null && sm.EmbeddedNormal == null && sm.AlbedoFile != null) sm.NormalFile = texIndex.MaterialNormal(own) ?? TextureFinder.NormalBeside(sm.AlbedoFile);
            // the holes of its colours in a picture of their own
            if (sm.AlbedoFile is { } painted && sm.EmbeddedAlbedo == null) { sm.OpacityFile = texIndex.Opacity(own, painted, out bool said); if (said && sm.OpacityFile == null && OpacityPictures.PackedSolid(painted)) sm.FileTransparency = Preview.Transparency.Solid; }
            sm.Clothes = sm.FileTransparency == Preview.Transparency.Solid && sm.AlbedoFile != null && OpacityPictures.PackedSolid(sm.AlbedoFile) && own.Contains("_Body", StringComparison.OrdinalIgnoreCase)
                && (ownFiles ? scene.Materials.Select(x => x.Name ?? "").Concat(realNames.Values) : []).Any(n => n.Contains("_Skin", StringComparison.OrdinalIgnoreCase));
            if (texIndex.NoOpacity(own) is { } holes) model.Warnings.Add($"{sm.Name}: its picture {holes.Name} " + (holes.Late ? LostLate : LostHere));
            // glow (IMP-EMISSIVE): read so the material resolver can carry it or say it can't; black is no glow
            if (m.HasColorEmissive && (m.ColorEmissive.X > 0.004f || m.ColorEmissive.Y > 0.004f || m.ColorEmissive.Z > 0.004f))
                sm.EmissiveColor = new Vector3(m.ColorEmissive.X, m.ColorEmissive.Y, m.ColorEmissive.Z);
            if (TexPath(m, A.TextureType.Emissive) is { } emi)
            {
                if (Emb(emi) is { } ee) sm.EmbeddedEmissive = ee;
                else sm.EmissiveFile = texIndex.Find(emi, sm.Name, "glow (emissive) map");
                // a glow image with a black factor is no glow (glTF multiplies them); Assimp reports glTF's default (1,1,1)
                // or leaves it out, so only an explicit black factor turns the image off
                if (m.HasColorEmissive && sm.EmissiveColor == null) { sm.EmbeddedEmissive = null; sm.EmissiveFile = null; }
            }
            if (alb != null)
            {
                var (mu, mv) = Mirrors(m); if (daeMirrors.TryGetValue(sm.Name, out var dm)) (mu, mv) = dm;
                if (mu || mv) mirrored[model.Materials.Count] = (mu, mv);
            }
            bool bare = sm.AlbedoFile == null && sm.EmbeddedAlbedo == null;
            if (ownFiles && bare) SharedFace.Fill(sm, own);
            if (bare && !sm.NoSheet && texIndex.NotBeside(own) is { } lost)
                model.Warnings.Add($"{sm.Name}: its picture {lost.Name} " + (lost.Late ? LostLate : LostHere));
            if (texIndex.EyeOf(own, sm.AlbedoFile) is { } eye) eyes[model.Materials.Count] = eye;
            model.Materials.Add(sm);
        }
        if (model.Materials.Count == 0) model.Materials.Add(new SourceMaterial { Name = "default" });
        texIndex.Report();
        if (model.Materials.Select(x => x.AlbedoFile).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Where(texIndex.PaintedByItsGame).Select(f => Path.GetFileNameWithoutExtension(f)).ToList() is { Count: > 0 } grey)
            model.Warnings.Add($"grey pictures: {string.Join(", ", grey.Take(3))}{(grey.Count > 3 ? $" +{grey.Count - 3}" : "")}. Their game paints them in colours that aren't in this download. For colour, paint the pictures in an image program and pick them in the Materials list.");
        tMats.Dispose();
        var tMeshes = ImportTimer.Time("read/meshes");

        // ------------------------------------------------------------------ meshes
        bool anySkin = meshNodes.Any(x => scene.Meshes[x.Mesh].HasBones);
        var nameUse = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int k = 0; k < meshNodes.Count; k++)
        {
            var (node, mi) = meshNodes[k];
            var mesh = scene.Meshes[mi];
            progress?.Report((0.5 + 0.45 * k / Math.Max(1, meshNodes.Count), "Mesh " + (mesh.Name ?? node.Name)));
            if (!mesh.HasVertices || mesh.FaceCount == 0 || !mesh.PrimitiveType.HasFlag(A.PrimitiveType.Triangle)) continue;
            // the bone a rigid (unskinned) mesh hangs from, if any
            int rigidBone = -1;
            for (var p = node; p != null && rigidBone < 0; p = p.Parent) if (boneIndex.TryGetValue(p, out var bi)) rigidBone = bi;
            if (!mesh.HasBones && anySkin && rigidBone < 0)
            {
                model.Warnings.Add($"dropped '{node.Name}': it has no skin weights and isn't attached to a bone (helper or bone-shape object?)");
                continue;
            }
            // a mesh whose skin binds a joint at another rest place than the one kept for it (three.js exports bind the
            // head meshes and tail near the origin): placed where its own skin puts it at rest (ImportBindSpaceTests)
            var rest = RestPlacement(mesh, global[node], nodeByName, boneIndex, bindWorld);
            if (rest != null) model.Warnings.Add($"{node.Name}: its skin binds it at another rest place than the other parts; placed where its skin puts it");
            var md = ConvertMesh(mesh, node, global[node], axes, unit, boneIndex, nodeByName, rigidBone, model.Warnings, rest);
            string baseName = string.IsNullOrEmpty(node.Name) ? mesh.Name ?? "mesh" : node.Name;
            int used = nameUse.GetValueOrDefault(baseName);
            nameUse[baseName] = used + 1;
            md.Name = used == 0 ? baseName : $"{baseName}_{used}";
            model.PartObject[md.Name] = baseName;
            md.Material = mesh.MaterialIndex >= 0 && mesh.MaterialIndex < model.Materials.Count ? mesh.MaterialIndex : 0;
            model.Meshes.Add(md);
        }
        tMeshes.Dispose();
        if (ownFiles) SharedFace.DrawLashes(model.Materials, model.Meshes);
        Unfold(model, mirrored);
        OneIris(model);
        // parts the source game keeps invisible ("…_Alpha0" pieces, e.g. a flat helper plane on the floor):
        // hidden, so left out unless ticked on the import screen
        foreach (var obj in model.Meshes.Select(x => model.ObjectOf(x.Name)).Distinct().Where(IsInvisibleInSource).ToList())
        {
            model.HiddenInFile.Add(obj);
            model.Warnings.Add($"{obj}: named as a part its game keeps invisible (Alpha0); left out unless you tick it");
        }
        if (model.Meshes.Count == 0)
        {
            if (scene.AnimationCount > 0) throw AnimationOnly(model.File);
            throw new InvalidDataException($"{Path.GetFileName(file)} has no triangle meshes.");
        }

        // ------------------------------------------------------------------ what exporters get wrong about a skeleton
        var nodePose = new Matrix4x4?[model.Bones.Count];
        foreach (var (node, i) in boneIndex) if (joints.Contains(node) && meshShift.Count == 0) nodePose[i] = Rigid(ConvertMatrix(global[node], axes, unit));
        SourceRepair.Run(model, nodePose);
        ShadowPatches.Flatten(model);

        // ------------------------------------------------------------------ unit sanity (files without reliable units)
        var (min, max) = Bounds(model);
        float height = max.Y - min.Y;
        float fix = 1;
        // a humanoid 3 m or taller in the units its file states whose numbers are a human's height in centimetres
        // (e.g. a file that says inches over 197 units reads 5 m tall and the fit shrinks it ×0.31): read as centimetres
        float stated = StatedUnit(file, ext, unit);
        if (unitKnown && height is >= 3 and <= 25 && model.Bones.Count >= 15 && stated > 0 && MathF.Abs(stated - 0.01f) > 1e-4f
            && height / stated * 0.01f is >= 0.5f and <= 2.6f and var asCm)
        {
            model.Warnings.Add($"model is {height:0.##} m tall in the file's stated unit ({stated:0.####} m); its numbers are a {asCm:0.00} m figure in centimetres, so it was read as centimetres");
            Rescale(model, 0.01f / stated);
            height = asCm;
        }
        else if (!unitKnown && height > 30) fix = height > 300 ? 0.001f : 0.01f;
        else if (height > 25) fix = 0.01f;
        else if (height > 0 && height < (model.Bones.Count >= 15 ? 0.1f : 0.02f)) fix = 100;   // nobody with a skeleton is under 10 cm tall
        if (fix != 1)
        {
            model.Warnings.Add($"model is {height:0.###} units tall after {how}; assumed {(fix < 1 ? fix == 0.01f ? "centimetres" : "millimetres" : "a 1/100 scale")} and rescaled by {fix}");
            Rescale(model, fix);
            height *= fix;
        }
        // a power of ten leaves a height's digits (a child's 126 cm read as 1.26 m): rescaled by one, or with no unit
        // stated, a skeletoned figure of a person's height still has its own, so the window can ask about it. Not one of
        // exactly 1 or 2 m, made to fit a box (SizeFit looks again, but at the re-posed mesh, a few mm off)
        model.UnitsKnown = unitKnown && fix == 1 || model.Bones.Count >= 15 && height is >= 0.5f and <= 2.6f && MathF.Abs(height - MathF.Round(height)) >= 0.002f;
        if (model.Bones.Count == 0) model.Warnings.Add("no armature: the model has no bones or skin weights");
        else AddUnweightedWarnings(model);
        if (File.Exists(Path.ChangeExtension(file, ".tmd2")) && JointLists.Read(Path.ChangeExtension(file, ".tmd2"), model.Bones.Select(b => b.Name)) is { } lists && JointLists.Apply(model, lists) is > 0 and var strayed)
            model.Warnings.Add($"{strayed} part(s) were bound to the wrong joints in the file; put right with the game's own joint lists beside it");
        progress?.Report((1, "Done"));
        // (material colours, tints and transparency are decided by the material resolver: src/Import/Materials)
        MaterialLinks.Untile(model, tiles);
        EyeWhites.Apply(model, eyes);
        if (texIndex.AnyStoodIn) MarkLayers.Apply(model, texIndex.MarkSheet(), stoodIn);
        model.Checks.AddRange(Check.ImportCheck.Source(model));
        model.Checks.Add(Check.ImportCheck.Placed(torn));
        model.Warnings.AddRange(model.Checks.Where(c => c.Text != null).Select(c => c.Text!));
        if (!model.FromN64) ShadeNormals.Apply(model);
        return model;
    }

    /// alphaMode / alphaCutoff of each glTF material, by name; no mode where the file writes none.
    static Dictionary<string, (Preview.Transparency? Mode, float? Cutoff, bool Open)> GltfAlphaModes(string file)
    {
        var r = new Dictionary<string, (Preview.Transparency?, float?, bool)>(StringComparer.Ordinal);
        try
        {
            // a .glb: only its JSON chunk is read (the binary chunk can be hundreds of MB)
            string json;
            using (var fs = File.OpenRead(file))
            {
                var head = new byte[20];
                if (fs.ReadAtLeast(head, 20, throwOnEndOfStream: false) == 20 && head[0] == 'g' && head[1] == 'l' && head[2] == 'T' && head[3] == 'F')
                {
                    int len = BitConverter.ToInt32(head, 12);
                    if (len < 0 || len > fs.Length - 20) return r;
                    var j = new byte[len];
                    fs.ReadExactly(j);
                    json = System.Text.Encoding.UTF8.GetString(j);
                }
                else { fs.Position = 0; using var sr = new StreamReader(fs); json = sr.ReadToEnd(); }
            }
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("materials", out var mats)) return r;
            int i = 0;
            foreach (var m in mats.EnumerateArray())
            {
                string name = m.TryGetProperty("name", out var n) ? n.GetString() ?? $"material{i}" : $"material{i}";
                i++;
                if (!m.TryGetProperty("alphaMode", out var am)) { r.TryAdd(name, (null, null, false)); continue; }
                var mode = am.GetString() switch { "MASK" => Preview.Transparency.CutOut, "BLEND" => Preview.Transparency.SeeThrough, _ => Preview.Transparency.Solid };
                float? cut = m.TryGetProperty("alphaCutoff", out var ac) ? ac.GetSingle() : mode == Preview.Transparency.CutOut ? 0.5f : null;
                r[name] = (mode, cut, mode == Preview.Transparency.CutOut && !m.TryGetProperty("alphaCutoff", out _));
            }
        }
        catch { }
        return r;
    }

    /// True when every component is a finite number in 0..1 (the range vertex colours are stored in).
    public static bool ValidColors(IReadOnlyList<Vector4> c)
    {
        foreach (var v in c)
            if (!(float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W)) ||
                v.X < -0.001f || v.Y < -0.001f || v.Z < -0.001f || v.W < -0.001f || v.X > 1.001f || v.Y > 1.001f || v.Z > 1.001f || v.W > 1.001f)
                return false;
        return true;
    }

    public static string Describe(SourceModel m)
    {
        var (min, max) = Bounds(m);
        int weightedBones = m.Meshes.SelectMany(x => x.BoneIndices.Where((b, i) => x.Weights[i] > 0)).Distinct().Count();
        int maxInf = m.Meshes.Count == 0 ? 0 : m.Meshes.Max(x => Enumerable.Range(0, x.VertexCount).Select(v => Enumerable.Range(0, MeshData.MaxInfluences).Count(k => x.Weights[v * MeshData.MaxInfluences + k] > 0)).DefaultIfEmpty(0).Max());
        return $"{Path.GetFileName(m.File)}: {m.Meshes.Count} meshes, {m.Meshes.Sum(x => x.VertexCount):N0} vertices, {m.TriangleCount:N0} triangles, " +
               $"{m.Bones.Count} bones ({weightedBones} weighted, up to {maxInf} per vertex), {m.Materials.Count} materials; " +
               $"bounds ({min.X:0.00}, {min.Y:0.00}, {min.Z:0.00})..({max.X:0.00}, {max.Y:0.00}, {max.Z:0.00}) m";
    }

    // ====================================================================== helpers

    /// The bone Blender's glTF exporter adds for vertices that are in no vertex group.
    public const string NeutralBone = "neutral_bone";

    /// The import screen's line for a part with unweighted vertices; starts "No skin weights:".
    public static string UnweightedPartWarning(string part, int unweighted, int vertices, bool neutralBone) =>
        $"No skin weights: {part} has {unweighted:N0} of {vertices:N0} vertices ({(double)unweighted / Math.Max(1, vertices):0%}) in no vertex group"
        + (neutralBone ? " (Blender exported them on neutral_bone)" : "")
        + ", so they won't follow the bones when the model moves (a leg stays behind while its boot walks). In Blender, give them weights: "
        + "Weight Paint → Weights → Transfer Weights from a weighted copy of the part, or paint them.";

    /// Parts whose vertices follow no bone: no weights at all, or only Blender's neutral_bone (its glTF exporter adds
    /// that bone for vertices in no vertex group). They don't move with the body, and the fit guesses a bone for them
    /// (a whole body left unweighted leaves the legs behind while the boots walk). One line per part of the
    /// file: a part split by material comes in as several meshes (Body, Body_1, …) of one object (IMP-B1).
    internal static void AddUnweightedWarnings(SourceModel model)
    {
        int neutral = model.Bones.FindIndex(b => b.Name == NeutralBone);
        int quiet = 0;
        foreach (var g in model.Meshes.GroupBy(m => model.ObjectOf(m.Name)))
        {
            int n = g.Sum(m => CountUnbound(m, neutral)), total = g.Sum(m => m.VertexCount);
            if (n == 0) continue;
            if (n < 50 && n * 20 < total) { quiet += n; continue; }   // a few stray vertices: the fit repairs those
            model.Warnings.Add(UnweightedPartWarning(g.Key, n, total, neutral >= 0));
        }
        if (quiet > 0) model.Warnings.Add($"{quiet:N0} vertices in other parts have no skin weights in the file (a few per part)");
    }

    /// Vertices that follow no real bone: weights summing to less than half once Blender's neutral_bone is left out.
    static int CountUnbound(MeshData m, int neutralBone)
    {
        int n = 0;
        for (int v = 0; v < m.VertexCount; v++)
        {
            float s = 0;
            for (int k = 0; k < MeshData.MaxInfluences; k++)
            {
                int i = v * MeshData.MaxInfluences + k;
                if (i < m.Weights.Length && m.BoneIndices[i] != neutralBone) s += m.Weights[i];
            }
            if (s < 0.5f) n++;
        }
        return n;
    }

    /// Metres per unit the file states: FBX's unit (already in <paramref name="fbxUnit"/>), Collada's &lt;unit meter&gt;
    /// (the reader applies it), glTF's metre; 0 when the file states none.
    static float StatedUnit(string file, string ext, float fbxUnit)
    {
        if (ext == ".fbx") return fbxUnit;
        if (ext is ".gltf" or ".glb") return 1;
        if (ext != ".dae") return 0;
        try
        {
            using var r = new StreamReader(file);
            var head = new char[8192];
            int n = r.ReadBlock(head, 0, head.Length);
            var m = System.Text.RegularExpressions.Regex.Match(new string(head, 0, n), "<unit[^>]*meter=\"([0-9.eE+-]+)\"");
            return m.Success && float.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 1;
        }
        catch { return 0; }
    }

    /// Axis conversion (3x3, row vectors) and unit factor to metres for the scene, with a description.
    /// The path the model reader is handed. Its native library gets the path in the ANSI code page, where a name
    /// outside it ("刻晴/刻晴.pmx", an MMD download) becomes "??" and can't be opened. Such a file is read from a copy
    /// under an ASCII path, with the files it opens itself beside it (an OBJ's .mtl, a glTF's .bin, by their own names);
    /// textures are still found from the original folder (<see cref="TextureFinder"/> is given the real path).
    /// A .dae with slips some exporters make, put right in a copy: an accessor that names its array without the "#", and
    /// an image path in a &lt;ref&gt; of its own (Collada 1.5 in a 1.4 file), picture layouts numbered from 1 (ColladaMax).
    internal static string ColladaReadable(string file)
    {
        var text = File.ReadAllText(file);
        var s = System.Text.RegularExpressions.Regex.Replace(text, "(<accessor\\b[^>]*\\bsource=\")(?=[^\"#:/]+\")", "$1#");
        // a 1.5 file (BrawlCrate) that says it all the 1.4 way as well: read as 1.4
        if (System.Text.RegularExpressions.Regex.IsMatch(s, @"<source>[^<]*</source>\s*<instance_image\b"))
            s = System.Text.RegularExpressions.Regex.Replace(s, @"<instance_image\b[^>]*/>", "").Replace("COLLADA version=\"1.5.0\"", "COLLADA version=\"1.4.1\"").Replace("http://www.collada.org/2008/03/COLLADASchema", "http://www.collada.org/2005/11/COLLADASchema");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<init_from>\s*<ref>([^<]*)</ref>\s*</init_from>", "<init_from>$1</init_from>");
        // layouts numbered from 1: with none at 0 Assimp joins the seams' corners, leaves the picture upside down and colours by its corner
        const string Layout = "<input\\b(?=[^>]*\\bsemantic=\"TEXCOORD\")[^>]*>", Set = "(?<=\\bset=\")\\d+(?=\")";
        var first = System.Text.RegularExpressions.Regex.Matches(s, Layout).Select(x => System.Text.RegularExpressions.Regex.Match(x.Value, Set) is { Success: true } n && int.TryParse(n.Value, out int k) ? k : 0).DefaultIfEmpty(0).Min();
        if (first > 0)
        {
            string Down(System.Text.RegularExpressions.Match n) => int.TryParse(n.Value, out int k) && k >= first ? (k - first).ToString() : n.Value;
            s = System.Text.RegularExpressions.Regex.Replace(s, Layout, x => System.Text.RegularExpressions.Regex.Replace(x.Value, Set, Down));
            s = System.Text.RegularExpressions.Regex.Replace(s, "(?<=<bind_vertex_input\\b(?=[^>]*\\binput_semantic=\"TEXCOORD\")[^>]*\\binput_set=\")\\d+(?=\")", Down);
        }
        if (s == text) return file;
        string dir = Path.Combine(Workspace.ImportCopies.PlainPath, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(file)))[..16]);
        Directory.CreateDirectory(dir);
        string copy = Path.Combine(dir, "fixed.dae"); File.WriteAllText(copy, s);
        return copy;
    }

    internal static string AsciiReadable(string file)
    {
        static bool Ascii(string s) => s.All(c => c < 128);
        if (Ascii(file)) return file;
        string root = Workspace.ImportCopies.PlainPath;
        if (!Ascii(root)) root = Path.Combine(Path.GetTempPath(), "OotModStudio_unicode_read");
        if (!Ascii(root)) return file;   // nowhere ASCII to copy to: the reader says it can't open it
        string key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(file)))[..16];
        string dir = Path.Combine(root, key);
        Directory.CreateDirectory(dir);
        string ext = Path.GetExtension(file);
        string copy = Path.Combine(dir, "model" + (Ascii(ext) ? ext : ""));
        File.Copy(file, copy, overwrite: true);
        foreach (var side in Directory.EnumerateFiles(Path.GetDirectoryName(file)!))
            if (Path.GetExtension(side).ToLowerInvariant() is ".mtl" or ".bin" && !side.Equals(file, StringComparison.OrdinalIgnoreCase))
                File.Copy(side, Path.Combine(dir, Path.GetFileName(side)), overwrite: true);
        return copy;
    }

    static (Matrix4x4 Axes, float Unit, bool UnitKnown, string How) SceneSpace(A.Scene scene, string ext)
    {
        var axes = Matrix4x4.Identity;
        float unit = 1; bool known = false;
        var how = new List<string>();
        var md = scene.Metadata;
        int I(string k, int d) => md != null && md.TryGetValue(k, out var e) && e.Data is { } o ? Convert.ToInt32(o) : d;
        double D(string k, double d) => md != null && md.TryGetValue(k, out var e) && e.Data is { } o ? Convert.ToDouble(o) : d;
        if (ext == ".fbx")
        {
            int up = I("UpAxis", 1), upS = I("UpAxisSign", 1), front = I("FrontAxis", 2), frontS = I("FrontAxisSign", 1), coord = I("CoordAxis", 0), coordS = I("CoordAxisSign", 1);
            if (up is >= 0 and <= 2 && front is >= 0 and <= 2 && coord is >= 0 and <= 2 && up != front && up != coord && front != coord)
            {
                // new X = coord axis, new Y = up axis, new Z = front axis (FBX's own definition of its axis system)
                var m = new Matrix4x4();
                m[coord, 0] = coordS >= 0 ? 1 : -1;
                m[up, 1] = upS >= 0 ? 1 : -1;
                m[front, 2] = frontS >= 0 ? 1 : -1;
                m.M44 = 1;
                axes = m;
                if (!(up == 1 && upS > 0 && front == 2 && coord == 0)) how.Add($"FBX axes up={"XYZ"[up]}{(upS < 0 ? "-" : "+")} front={"XYZ"[front]}{(frontS < 0 ? "-" : "+")} converted to Y up");
            }
            double usf = D("UnitScaleFactor", double.NaN);
            if (!double.IsNaN(usf) && usf > 0) { unit = (float)(usf / 100.0); known = true; how.Add($"FBX unit {usf:0.###} cm"); }
        }
        else if (ext is ".gltf" or ".glb") { known = true; how.Add("glTF (metres, Y up)"); }
        else if (ext == ".dae") { known = true; how.Add("Collada (unit and up axis applied by the reader)"); }
        // MikuMikuDance: 1 unit is 8 cm by its own convention (a 20-unit character is 1.6 m), Y up
        else if (ext == ".pmx") { unit = 0.08f; known = true; how.Add("MMD .pmx (1 unit = 8 cm, Y up)"); }
        else how.Add($"{ext.TrimStart('.').ToUpperInvariant()} (no unit information)");
        return (axes, unit, known, string.Join(", ", how));
    }

    static Matrix4x4 ToNum(Matrix4x4 m) => Matrix4x4.Transpose(m);

    /// A model-space bone matrix brought into the converted space: C^-1 * M * C with C = axes * unit.
    static Matrix4x4 ConvertMatrix(Matrix4x4 m, Matrix4x4 axes, float unit)
    {
        var c = axes * Matrix4x4.CreateScale(unit);
        Matrix4x4.Invert(c, out var ci);
        return ci * m * c;
    }

    /// Removes scale/shear from a bone frame (keeps its position and orientation).
    public static Matrix4x4 Rigid(Matrix4x4 m)
    {
        var x = new Vector3(m.M11, m.M12, m.M13); var y = new Vector3(m.M21, m.M22, m.M23);
        if (x.LengthSquared() < 1e-20f || y.LengthSquared() < 1e-20f) return Matrix4x4.CreateTranslation(m.Translation);
        x = Vector3.Normalize(x);
        var z = Vector3.Cross(x, y);
        if (z.LengthSquared() < 1e-20f) return Matrix4x4.CreateTranslation(m.Translation);
        z = Vector3.Normalize(z);
        y = Vector3.Cross(z, x);
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, m.M41, m.M42, m.M43, 1);
    }

    static A.Node CommonAncestor(A.Node a, A.Node b)
    {
        var up = new HashSet<A.Node>();
        for (var p = a; p != null; p = p.Parent) up.Add(p);
        for (var p = b; p != null; p = p.Parent) if (up.Contains(p)) return p;
        return a;
    }

    /// Per vertex, the file-space matrix that puts a skinned mesh's vertex where its own skin puts it at rest
    /// (Σ weight · offset · the joint's kept bind), or null when every joint's offset agrees with the bind kept for it
    /// (then the mesh's node transform places it, as before). Unweighted vertices keep the node transform.
    static Matrix4x4[]? RestPlacement(A.Mesh mesh, Matrix4x4 nodeGlobal, Dictionary<string, A.Node> nodeByName, Dictionary<A.Node, int> boneIndex, Matrix4x4[] bindWorld)
    {
        if (!mesh.HasBones) return null;
        var perJoint = new List<(A.Bone Bone, Matrix4x4 M)>();
        bool differs = false;
        foreach (var b in mesh.Bones)
        {
            if (!nodeByName.TryGetValue(b.Name ?? "", out var bn) || !boneIndex.TryGetValue(bn, out int bi)) continue;
            var m = ToNum(b.OffsetMatrix) * bindWorld[bi];
            perJoint.Add((b, m));
            if (!differs && b.VertexWeights.Any(w => w.Weight > 0) && !Near(m, nodeGlobal)) differs = true;
        }
        if (!differs) return BoneLocal(mesh, perJoint, bindWorld, nodeByName, boneIndex);
        int n = mesh.VertexCount;
        var acc = new Matrix4x4[n]; var sum = new float[n];
        foreach (var (b, m) in perJoint)
            foreach (var w in b.VertexWeights)
            {
                if (w.VertexID < 0 || w.VertexID >= n || !(w.Weight > 0) || !float.IsFinite(w.Weight)) continue;
                acc[w.VertexID] += m * w.Weight; sum[w.VertexID] += w.Weight;
            }
        for (int v = 0; v < n; v++) acc[v] = sum[v] > 1e-6f ? acc[v] * (1 / sum[v]) : nodeGlobal;
        return acc;
    }

    /// A part stored in its one bone's own space (teeth, a tongue: vertices around the origin, the whole part weighted to
    /// one bone that sits far from them): the source game draws it where that bone is, so it is placed at the bone's rest
    /// (vertex · the bone's bind). Read through the offset it stays at the origin (at the model's feet). Null otherwise.
    static Matrix4x4[]? BoneLocal(A.Mesh mesh, List<(A.Bone Bone, Matrix4x4 M)> perJoint, Matrix4x4[] bindWorld, Dictionary<string, A.Node> nodeByName, Dictionary<A.Node, int> boneIndex)
    {
        var weighted = perJoint.Where(j => j.Bone.VertexWeights.Any(w => w.Weight > 0)).ToList();
        if (weighted.Count != 1 || mesh.VertexCount == 0) return null;
        var bone = weighted[0].Bone;
        if (bone.VertexWeights.Count(w => w.Weight > 0.99f) < mesh.VertexCount * 0.95) return null;
        var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
        foreach (var v in mesh.Vertices) { var p = new Vector3(v.X, v.Y, v.Z); lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        var c = (lo + hi) / 2; float r = Math.Max(1e-4f, (hi - lo).Length() / 2);
        Matrix4x4.Invert(ToNum(bone.OffsetMatrix), out var bindInMesh);   // the bone's rest in the mesh's own space
        var t = bindInMesh.Translation;
        if (c.Length() > 2 * r || t.Length() < 5 * r || (c - t).Length() < 5 * r) return null;
        var at = bindWorld[boneIndex[nodeByName[bone.Name]]];
        var acc = new Matrix4x4[mesh.VertexCount];
        Array.Fill(acc, at);
        return acc;
    }

    /// A part its source game draws invisible: some exporters name those "…_Alpha0" (the material's alpha is 0).
    public static bool IsInvisibleInSource(string part) =>
        System.Text.RegularExpressions.Regex.IsMatch(part, @"(^|_)Alpha0(_|$)");

    /// Two file-space matrices equal to a thousandth of their size.
    static bool Near(Matrix4x4 a, Matrix4x4 b)
    {
        float scale = Math.Max(1e-3f, Math.Max(b.Translation.Length(), new Vector3(b.M11, b.M12, b.M13).Length()));
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) if (MathF.Abs(a[r, c] - b[r, c]) > 1e-3f * scale) return false;
        return true;
    }

    static MeshData ConvertMesh(A.Mesh mesh, A.Node node, Matrix4x4 nodeGlobal, Matrix4x4 axes, float unit,
                                Dictionary<A.Node, int> boneIndex, Dictionary<string, A.Node> nodeByName, int rigidBone, List<string> warnings,
                                Matrix4x4[]? rest = null)
    {
        var xf = nodeGlobal * axes * Matrix4x4.CreateScale(unit);
        Matrix4x4.Invert(xf, out var inv);
        var nxf = Matrix4x4.Transpose(inv);   // normals: inverse transpose
        bool mirrored = xf.GetDeterminant() < 0;
        var space = axes * Matrix4x4.CreateScale(unit);
        // per vertex (a mesh placed by its own skin): its rest matrix into the converted space, and the normals' one
        Matrix4x4 Xf(int v) => rest == null ? xf : rest[v] * space;
        Matrix4x4 Nxf(int v)
        {
            if (rest == null) return nxf;
            Matrix4x4.Invert(Xf(v), out var i);
            return Matrix4x4.Transpose(i);
        }
        int n = mesh.VertexCount;
        var md = new MeshData { Name = mesh.Name ?? "mesh" };
        var pos = new Vector3[n]; var nrm = new Vector3[n];
        for (int v = 0; v < n; v++)
        {
            var p = mesh.Vertices[v];
            pos[v] = Vector3.Transform(new Vector3(p.X, p.Y, p.Z), Xf(v));
            var q = mesh.HasNormals ? mesh.Normals[v] : new Vector3(0, 1, 0);
            var nn = Vector3.TransformNormal(new Vector3(q.X, q.Y, q.Z), Nxf(v));
            nrm[v] = nn.LengthSquared() > 1e-20f && float.IsFinite(nn.X) ? Vector3.Normalize(nn) : Vector3.UnitY;
        }
        md.Positions = pos; md.Normals = nrm;
        if (mesh.HasTangentBasis && mesh.Tangents.Count == n && mesh.BiTangents.Count == n)
        {
            var tan = new Vector4[n];
            for (int v = 0; v < n; v++)
            {
                var t = mesh.Tangents[v]; var b = mesh.BiTangents[v];
                var tt = Vector3.TransformNormal(new Vector3(t.X, t.Y, t.Z), Xf(v));
                var bb = Vector3.TransformNormal(new Vector3(b.X, b.Y, b.Z), Xf(v));
                tt = tt.LengthSquared() > 1e-20f && float.IsFinite(tt.X) ? Vector3.Normalize(tt) : Vector3.UnitX;
                float w = Vector3.Dot(Vector3.Cross(nrm[v], tt), bb) < 0 ? -1 : 1;
                tan[v] = new Vector4(tt, w);
            }
            md.Tangents = tan;
        }
        Vector2[] Uv(int ch)
        {
            var src = mesh.TextureCoordinateChannels[ch];
            var r = new Vector2[n];
            for (int v = 0; v < n && v < src.Count; v++) if (float.IsFinite(src[v].X + src[v].Y)) r[v] = new Vector2(src[v].X, src[v].Y);
            return r;
        }
        md.Uv0 = mesh.HasTextureCoords(0) ? Uv(0) : new Vector2[n];
        if (mesh.HasTextureCoords(1)) { md.Uv1 = Uv(1); md.Origins["_u1"] = AttributeOrigin.Source; }
        if (mesh.HasVertexColors(0))
        {
            var c = mesh.VertexColorChannels[0];
            var cols = Enumerable.Range(0, n).Select(v => v < c.Count ? new Vector4(c[v].X, c[v].Y, c[v].Z, c[v].W) : Vector4.One).ToArray();
            // AssimpNet decodes some normalized-byte colour layers (Blender GLB) as NaN: invalid colours are rejected
            if (ValidColors(cols)) { md.Colors = cols; md.Origins["_c0"] = AttributeOrigin.Source; }
            else warnings.Add($"{md.Name}: the file's vertex colours couldn't be read (invalid values); the game's are used.");
        }
        var idx = new List<uint>(mesh.FaceCount * 3);
        foreach (var f in mesh.Faces)
        {
            if (f.IndexCount != 3) continue;
            if (mirrored) { idx.Add((uint)f.Indices[0]); idx.Add((uint)f.Indices[2]); idx.Add((uint)f.Indices[1]); }
            else { idx.Add((uint)f.Indices[0]); idx.Add((uint)f.Indices[1]); idx.Add((uint)f.Indices[2]); }
        }
        md.Indices = idx.ToArray();

        // skin: gather, keep the 8 largest, normalise
        const int K = MeshData.MaxInfluences;
        var bones = new int[n * K]; var weights = new float[n * K];
        var lists = new List<(int Bone, float W)>?[n];
        foreach (var b in mesh.Bones)
        {
            if (!nodeByName.TryGetValue(b.Name ?? "", out var bn) || !boneIndex.TryGetValue(bn, out int bi)) continue;
            foreach (var w in b.VertexWeights)
            {
                if (w.VertexID < 0 || w.VertexID >= n || !(w.Weight > 0) || !float.IsFinite(w.Weight)) continue;
                (lists[w.VertexID] ??= []).Add((bi, w.Weight));
            }
        }
        int dropped = 0;
        for (int v = 0; v < n; v++)
        {
            var l = lists[v];
            if (l == null || l.Count == 0)
            {
                if (rigidBone >= 0) { bones[v * K] = rigidBone; weights[v * K] = 1; }
                continue;
            }
            var merged = l.GroupBy(x => x.Bone).Select(g => (Bone: g.Key, W: g.Sum(x => x.W))).OrderByDescending(x => x.W).ToList();
            if (merged.Count > K) dropped++;
            float sum = 0;
            for (int k = 0; k < K && k < merged.Count; k++) sum += merged[k].W;
            for (int k = 0; k < K && k < merged.Count; k++) { bones[v * K + k] = merged[k].Bone; weights[v * K + k] = merged[k].W / sum; }
        }
        if (dropped > 0) warnings.Add($"mesh {node.Name}: {dropped:N0} vertices had more than {K} influences; kept the {K} largest");
        md.BoneIndices = bones; md.Weights = weights;
        return md;
    }

    static string? TexPath(A.Material m, A.TextureType t)
    {
        try { return m.GetMaterialTextureCount(t) > 0 && m.GetMaterialTexture(t, 0, out var slot) && !string.IsNullOrWhiteSpace(slot.FilePath) ? slot.FilePath : null; }
        catch { return null; }
    }

    /// The file says its colour texture turns back at its edges (a face drawn once for both halves).
    static (bool U, bool V) Mirrors(A.Material m)
    {
        foreach (var t in new[] { A.TextureType.BaseColor, A.TextureType.Diffuse })
            try { if (m.GetMaterialTextureCount(t) > 0 && m.GetMaterialTexture(t, 0, out var s)) return (s.WrapModeU == A.TextureWrapMode.Mirror, s.WrapModeV == A.TextureWrapMode.Mirror); } catch { }
        return default;
    }

    /// The same, read from a Collada file itself (Assimp leaves its samplers' wrap modes out): by material name and id.
    static Dictionary<string, (bool U, bool V)> DaeMirrors(string file)
    {
        var res = new Dictionary<string, (bool, bool)>(StringComparer.Ordinal);
        try
        {
            var d = System.Xml.Linq.XDocument.Load(file); var effects = new Dictionary<string, (bool, bool)>(StringComparer.Ordinal);
            foreach (var e in d.Descendants().Where(x => x.Name.LocalName == "effect"))
            {
                bool On(string wrap) => e.Descendants().Any(x => x.Name.LocalName == wrap && x.Value.Trim() == "MIRROR");
                if (e.Attribute("id")?.Value is { } id && (On("wrap_s"), On("wrap_t")) is var w && (w.Item1 || w.Item2)) effects[id] = w;
            }
            if (effects.Count == 0) return res;
            foreach (var m in d.Descendants().Where(x => x.Name.LocalName == "material"))
                if (m.Elements().FirstOrDefault(x => x.Name.LocalName == "instance_effect")?.Attribute("url")?.Value.TrimStart('#') is { } url && effects.TryGetValue(url, out var w))
                    foreach (var n in new[] { m.Attribute("name")?.Value, m.Attribute("id")?.Value }) if (!string.IsNullOrEmpty(n)) res[n] = w;
        }
        catch (Exception e) when (e is System.Xml.XmlException or IOException or UnauthorizedAccessException) { }
        return res;
    }

    /// The game's textures only repeat: one that turns back at its edges, on parts that reach past them, is written out with
    /// its mirror image beside it, and the parts' UVs shrink to match.
    internal static void Unfold(SourceModel model, Dictionary<int, (bool U, bool V)> mirrored)
    {
        foreach (var (i, (mu, mv)) in mirrored)
        {
            var on = model.Meshes.Where(m => m.Material == i && m.Uv0.Length > 0).ToList(); var sm = model.Materials[i]; if (on.Count == 0) continue;
            bool u = mu && on.Any(m => m.Uv0.Any(p => p.X is < -0.01f or > 1.01f)), v = mv && on.Any(m => m.Uv0.Any(p => p.Y is < -0.01f or > 1.01f)); if (!u && !v) continue;
            var img = sm.EmbeddedAlbedo ?? (sm.AlbedoFile != null && Materials.ImageFiles.Load(sm.AlbedoFile, out _) is { } f ? (f.W, f.H, f.Rgba) : ((int W, int H, byte[] Rgba)?)null);
            if (img is not { } a || a.W * (u ? 2 : 1) > 8192 || a.H * (v ? 2 : 1) > 8192) continue;
            sm.EmbeddedAlbedo = N64.N64Texture.Mirror(a, u, v); sm.NormalFile = null; sm.EmbeddedNormal = null;
            foreach (var m in on) for (int k = 0; k < m.Uv0.Length; k++) m.Uv0[k] = new(u ? m.Uv0[k].X / 2 : m.Uv0[k].X, v ? m.Uv0[k].Y / 2 : m.Uv0[k].Y);
        }
    }

    /// A picture that is one plain colour all over.
    static bool OneColour(string file)
    {
        if (Materials.ImageFiles.Load(file, out _) is not { } a) return false;
        for (int p = 4; p < a.Rgba.Length; p++) if (Math.Abs(a.Rgba[p] - a.Rgba[p % 4]) > 6) return false;
        return true;
    }

    /// The picture of an eye, an iris on one plain colour, on an eyeball that reaches past its edges: there the plain colour
    /// goes on, where the game's own way (again from the start) shows a second and a third iris. Written out as large as
    /// the eyeball needs. A see-through pupil in it is no hole: it is dark.
    internal static void OneIris(SourceModel model)
    {
        for (int i = 0; i < model.Materials.Count; i++)
        {
            var sm = model.Materials[i]; if (!System.Text.RegularExpressions.Regex.IsMatch(sm.Name, "(?<![a-z])(iris|eyes?|eyeball)(_?[lr])?(?!_?(lash|lid|brow|shadow|line))([^a-z]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
            var on = model.Meshes.Where(m => m.Material == i && m.Uv0.Length > 0).ToList(); if (on.Count == 0) continue;
            var lo = on.SelectMany(m => m.Uv0).Aggregate(Vector2.Min); var hi = on.SelectMany(m => m.Uv0).Aggregate(Vector2.Max);
            bool past = lo.X < -0.02f || lo.Y < -0.02f || hi.X > 1.02f || hi.Y > 1.02f;
            if (sm.EmbeddedAlbedo is null && sm.AlbedoFile is null) continue;
            if ((sm.EmbeddedAlbedo ?? (Materials.ImageFiles.Load(sm.AlbedoFile!, out _) is { } f ? (f.W, f.H, f.Rgba) : ((int W, int H, byte[] Rgba)?)null)) is not { } a || a.W < 8 || a.H < 8) continue;
            // the edge: one colour all round, nothing see-through
            int P(int x, int y) => (y * a.W + x) * 4; var edge = Enumerable.Range(0, a.W).SelectMany(x => new[] { P(x, 0), P(x, a.H - 1) }).Concat(Enumerable.Range(0, a.H).SelectMany(y => new[] { P(0, y), P(a.W - 1, y) })).ToList();
            if (edge.Any(p => a.Rgba[p + 3] < 250 || Enumerable.Range(0, 3).Any(c => Math.Abs(a.Rgba[p + c] - a.Rgba[edge[0] + c]) > 24))) continue;
            bool hole = false; for (int p = 3; p < a.Rgba.Length && !hole; p += 4) hole = a.Rgba[p] < 250;
            if (!past && !hole) continue;
            var from = past ? Vector2.Min(lo, Vector2.Zero) : Vector2.Zero; var size = (past ? Vector2.Max(hi, Vector2.One) : Vector2.One) - from; if (size.X > 8 || size.Y > 8) continue;
            int Side(float n) { int s = 8; while (s < n && s < 2048) s *= 2; return s; }
            int w = past ? Side(a.W * size.X) : a.W, h = past ? Side(a.H * size.Y) : a.H; var o = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int q = P(Math.Clamp((int)MathF.Floor((from.X + (x + .5f) / w * size.X) * a.W), 0, a.W - 1), Math.Clamp((int)MathF.Floor((from.Y + (y + .5f) / h * size.Y) * a.H), 0, a.H - 1)), t = (y * w + x) * 4;
                    int seen = a.Rgba[q + 3]; for (int c = 0; c < 3; c++) o[t + c] = (byte)(a.Rgba[q + c] * seen / 255); o[t + 3] = 255;
                }
            sm.EmbeddedAlbedo = (w, h, o); sm.FileTransparency = Preview.Transparency.Solid; sm.FileCutoff = null; if (!past) continue;
            sm.NormalFile = null; sm.EmbeddedNormal = null; foreach (var m in on) for (int k = 0; k < m.Uv0.Length; k++) m.Uv0[k] = (m.Uv0[k] - from) / size;
        }
    }

    static (int W, int H, byte[] Rgba)? Embedded(A.Scene scene, string path)
    {
        A.EmbeddedTexture? t = null;
        if (path.StartsWith('*') && int.TryParse(path.AsSpan(1), out int i) && i >= 0 && i < scene.TextureCount) t = scene.Textures[i];
        else
        {
            try { t = scene.GetEmbeddedTexture(path); } catch { }
            t ??= scene.Textures.FirstOrDefault(x => !string.IsNullOrEmpty(x.Filename) && Path.GetFileName(x.Filename).Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
        }
        if (t == null) return null;
        try
        {
            if (t.HasCompressedData)
                return Materials.ImageFiles.Decode(t.CompressedData, out _, "." + (t.CompressedFormatHint ?? "").ToLowerInvariant()) is { } img ? (img.W, img.H, img.Rgba) : null;
            if (t.HasNonCompressedData)
            {
                var px = t.NonCompressedData;
                var rgba = new byte[t.Width * t.Height * 4];
                for (int p = 0; p < px.Length && p * 4 + 3 < rgba.Length; p++) { rgba[p * 4] = px[p].R; rgba[p * 4 + 1] = px[p].G; rgba[p * 4 + 2] = px[p].B; rgba[p * 4 + 3] = px[p].A; }
                return (t.Width, t.Height, rgba);
            }
        }
        catch { }
        return null;
    }

    /// umodel gives a .gltf's materials the colours of a fixed row (grey, red, green, blue...) to tell them apart: a
    /// face came out green, the skin purple.
    static bool UmodelTints(string file)
    {
        try { using var f = new StreamReader(file); var head = new char[4096]; return new string(head, 0, f.ReadBlock(head)).Contains("UE Viewer (umodel)", StringComparison.Ordinal); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// A folder a rip keeps its pictures in, by its name.
    internal static bool PictureFolder(string name) => ImageFolder.IsMatch(name);
    static readonly System.Text.RegularExpressions.Regex ImageFolder = new("^(materials?|textures?|tex|images?|maps)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// An FBX from before 2011: the reader has never read those.
    internal static bool TooOld(string file)
    {
        if (!Path.GetExtension(file).Equals(".fbx", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var f = File.OpenRead(file); var h = new byte[27];
            return f.ReadAtLeast(h, 27, false) == 27 && System.Text.Encoding.ASCII.GetString(h, 0, 18) == "Kaydara FBX Binary" && BitConverter.ToInt32(h, 23) < 7100;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// A binary FBX whose parts don't fit into each other (a stretch of it lost in a download): it can't be read. Only the parts'
    /// heads are looked at.
    internal static bool Damaged(string file)
    {
        if (!Path.GetExtension(file).Equals(".fbx", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var r = new BinaryReader(File.OpenRead(file)); long all = r.BaseStream.Length; int seen = 0;
            if (all < 27 || System.Text.Encoding.ASCII.GetString(r.ReadBytes(18)) != "Kaydara FBX Binary") return false;
            r.BaseStream.Position = 23; bool wide = r.ReadInt32() >= 7500; int head = wide ? 25 : 13;
            long Number() => wide ? r.ReadInt64() : r.ReadUInt32();
            bool Bad(long at, long end, int depth)
            {
                while (at < end)
                {
                    if (at + head > end || depth > 64) return true;
                    if (++seen > 200_000) return false;
                    r.BaseStream.Position = at; long next = Number(); Number(); long values = Number(); int name = r.ReadByte();
                    // an empty head ends a list; at the top, the file's own end follows it
                    if (next == 0) return depth > 0 && at + head != end;
                    long inside = at + head + name + values; if (next > end || next <= at || values < 0 || inside > next) return true;
                    if (inside < next && Bad(inside, next, depth + 1)) return true;
                    at = next;
                }
                return false;
            }
            return Bad(27, all, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// The files outside its own folder that a model with pictures of its own may still be read with: the material files in
    /// the folders beside it, and the sheets that stand in for a link that leads nowhere.
    internal static IEnumerable<string> TakenFromBeside(string model) => new TextureFinder(model, []).Beside();

    const string LostLate = "wasn't found beside this download in the time given. Put it in the model's folder, or pick a picture in the Materials list.",
                 LostHere = "isn't in this download or beside it. Put the download that has it in the same folder, or pick a picture in the Materials list.";

    /// Resolves texture references that often point at paths that no longer exist (absolute paths from another PC,
    /// &lt;name&gt;.fbm/ folders, missing extensions) by looking next to the model file.
    sealed class TextureFinder(string modelFile, List<string> warnings)
    {
        readonly string _dir = Path.GetDirectoryName(modelFile)!;
        Dictionary<string, List<string>>? _byName;   // file name without extension (lower) -> paths
        readonly Dictionary<string, string?> _cache = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, List<string>> _missing = new(StringComparer.OrdinalIgnoreCase);

        /// A colour texture for a material the file links none to: an image the file itself names (FBX, DAE and OBJ/MTL
        /// keep the names as text), one named like the material or the model, or the only image next to the model.
        /// <param name="clear">the file says it is nearly unseen (the cornea over an eye): the iris isn't its picture</param>
        public (string Path, string Why)? Guess(string material, bool clear = false)
        {
            var idx = Index();
            if (MaterialFile(material) is { } written) return (written, "named in the material's own file");
            if (Sheet(material, ColourWords) is { } sheet) return (sheet, "named like the material");
            if (!clear && EyePicture(material) is { } iris) return (iris, "the only picture of an eye");
            string? One(string stem) => idx.TryGetValue(stem.ToLowerInvariant(), out var l) && l.Count > 0 ? l.OrderBy(x => x.Length).First() : null;
            foreach (var named in NamedInFile())
                if (One(Path.GetFileNameWithoutExtension(named)) is { } f) return (f, "named in the file");
            if (One(material) is { } m) return (m, "named like the material");
            if (One(Path.GetFileNameWithoutExtension(modelFile)) is { } mf) return (mf, "named like the model");
            var near = Directory.Exists(_dir) ? Directory.EnumerateFiles(_dir).Where(f => ImageExt.Contains(Path.GetExtension(f).ToLowerInvariant())).Take(2).ToList() : [];
            return near.Count == 1 ? (near[0], "the only image next to the model") : null;
        }

        /// <see cref="TakenFromBeside"/>.
        public IEnumerable<string> Beside()
        {
            var up = new DirectoryInfo(_dir).Parent; var found = new List<string?> { Beside(ColourWords), Beside(["decal", "decals"]), Listed() };
            if (up is { Parent: not null }) foreach (var d in up.EnumerateDirectories().Where(d => PictureFolder(d.Name))) found.AddRange(d.EnumerateFiles("*.mat").Select(f => f.FullName));
            string own = _dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return found.OfType<string>().Where(f => !f.StartsWith(own, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// umodel writes each material beside the model ("Material\X.mat": "Diffuse=X_Head_C"): an eyelash or an
        /// eye takes another material's picture. A layer blended in ("_Br", "_Bb") stands for the colours of the same name.
        public string? MaterialFile(string material) => Said(material, "Diffuse=");

        /// Looks in the downloads beside the model's own (<see cref="NeighbourPictures"/>) for the pictures these materials' files
        /// name and this download lacks; the model is then read as if they had been in it.
        public void FromBeside(IEnumerable<string> materials, string model)
        {
            var all = materials.Distinct(StringComparer.Ordinal).ToList();
            var wants = all.Where(m => !_lost.ContainsKey(m) && !SharedFace.LeftOut(m) && MaterialFile(m) == null).Select(m => (Is: m, Names: Wanted(m))).Where(x => x.Names.Length > 0)
                .Select(x => new NeighbourPictures.Want(x.Is, x.Names)).ToList();
            // and the transparency that goes with the colours
            wants.AddRange(all.Where(m => !_lostHoles.ContainsKey(m) && !SharedFace.LeftOut(m)).Select(m => (Is: m, Name: WantedOpacity(m))).Where(x => x.Name != null && !Index().ContainsKey(x.Name.ToLowerInvariant())).Select(x => new NeighbourPictures.Want(x.Is + Holes, [x.Name!])));
            if (wants.Count == 0) return;
            var got = NeighbourPictures.Find(model, wants, out bool late); string? own = Index().Values.SelectMany(l => l).FirstOrDefault(f => NeighbourPictures.From(f) == null);
            foreach (var w in wants)
                if (got.TryGetValue(w.Material, out var g)) { string kept = NeighbourPictures.Keep(modelFile, g.File, g.Of, own); _loose[Path.GetFullPath(kept)] = g.Of; }
                else if (w.Material.EndsWith(Holes, StringComparison.Ordinal)) _lostHoles[w.Material[..^Holes.Length]] = (w.Names[^1], late);
                else _lost[w.Material] = (w.Names[^1], late);
            _byName = null;   // the new ones are looked up like the others
        }
        const string Holes = "\0holes";
        readonly Dictionary<string, (string Name, bool Late)> _lostHoles = new(StringComparer.Ordinal);
        /// The transparency picture a material's file names that wasn't found anywhere.
        public (string Name, bool Late)? NoOpacity(string material) => _lostHoles.TryGetValue(material, out var l) ? l : null;
        /// The transparency picture a material's file names beside its colours.
        string? WantedOpacity(string material)
        {
            try { return Written(material) is { } lines && Colours(material, lines) is [var colours, ..] ? OpacityLine(lines, colours) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }
        static string? OpacityLine(string[] lines, string colours) => lines.Select(l => l[(l.IndexOf('=') + 1)..].Trim()).FirstOrDefault(n => OpacityPictures.Belongs(colours, n));

        /// The picture with the transparency of these colours. A material with a file of its own has one only when that names it: two
        /// materials share their colours, and only one of them has the holes. Else the one that lies beside the colours.
        /// <param name="said">the material's own file says which pictures it wears</param>
        public string? Opacity(string material, string colours, out bool said)
        {
            said = false; string stem = Path.GetFileNameWithoutExtension(colours);
            try
            {
                foreach (var n in Called(material))
                    if (Path.Combine(_dir, n + ".material") is var own && File.Exists(own) && MaterialLinks.Colour(own, Index().Keys) != null)
                        return MaterialLinks.Named(own, Index().Keys.Where(k => OpacityPictures.Belongs(stem, k)), "transparency") is { } holes ? Index()[holes].OrderBy(x => x.Length).First() : null;
                if (Written(material) is { } lines)
                {
                    said = true;
                    return OpacityLine(lines, stem) is { } name && Index().TryGetValue(name.ToLowerInvariant(), out var l) && l.Count > 0 ? l.OrderBy(x => x.Length).First() : null;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
            return OpacityPictures.Beside(colours);
        }

        readonly Dictionary<string, (string Name, bool Late)> _lost = new(StringComparer.Ordinal);
        readonly Dictionary<string, string> _loose = new(StringComparer.OrdinalIgnoreCase);
        /// The picture a material's file names that wasn't found anywhere.
        public (string Name, bool Late)? NotBeside(string material) => _lost.TryGetValue(material, out var l) ? l : null;
        /// The download beside this one a picture came from.
        public string? Neighbour(string picture) => _loose.GetValueOrDefault(Path.GetFullPath(picture));

        /// The colours a material's file names, the best first.
        string[] Wanted(string material)
        {
            try { return Written(material) is { } lines ? Colours(material, lines) : []; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
        }

        /// <see cref="WornBy"/>.
        public (string? Colours, string? Normal) Worn(string material)
        {
            try { return Written(material) is { } lines ? (Colours(material, lines).FirstOrDefault(), Line(lines, "Normal=")) : default; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return default; }
        }

        static string? Line(string[] lines, string kind) => lines.FirstOrDefault(l => l.StartsWith(kind, StringComparison.Ordinal))?[kind.Length..].Trim() is { Length: > 0 } name ? name : null;

        /// An eye drawn by a shader names a grey eye all characters share ("Common_Eye"); its own iris is among the other pictures.
        static string[] Colours(string material, string[] lines)
        {
            // (the engine's own plain colours, "808080FF_sRGB", are in no download)
            if (Line(lines, "Diffuse=") is not { } name || System.Text.RegularExpressions.Regex.IsMatch(name, "^[0-9A-FX]{8}(_|$)")) return [];
            if (name.StartsWith("common_", StringComparison.OrdinalIgnoreCase) && System.Text.RegularExpressions.Regex.IsMatch(material, @"(^|_)eyes?(_|\d|\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return [.. lines.Where(l => l.StartsWith("Other[", StringComparison.Ordinal) && l.IndexOf('=') > 0).Select(l => l[(l.IndexOf('=') + 1)..].Trim()).Where(n => n.EndsWith("_Eye_C", StringComparison.OrdinalIgnoreCase)).Take(1)];
            var blend = System.Text.RegularExpressions.Regex.Replace(name, "_b[rb]$", "_C", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return blend == name ? [name] : [blend, name];
        }

        /// An eye whose file names one picture under another: the white its game's characters share, and its own iris.
        public EyeWhites.Pair? EyeOf(string material, string? colours)
        {
            if (colours == null || !EyeWhites.IsEye(material)) return null;
            try
            {
                if (Written(material) is not { } lines || Line(lines, "Diffuse=") is not { } white || !EyeWhites.IsEye(white)) return null;
                string? File(string n) => Index().TryGetValue(n.ToLowerInvariant(), out var l) && l.Count > 0 ? l.OrderBy(x => x.Length).First() : null;
                static bool Is(string file, string n) => Path.GetFileNameWithoutExtension(file).Equals(n, StringComparison.OrdinalIgnoreCase);
                var own = lines.Where(l => l.StartsWith("Other[", StringComparison.Ordinal) && l.IndexOf('=') > 0).Select(l => l[(l.IndexOf('=') + 1)..].Trim()).Where(n => n != white && EyeWhites.IsEye(n) && ColourWords.Contains(n[(n.LastIndexOf('_') + 1)..].ToLowerInvariant())).ToList();
                var iris = own.Any(n => Is(colours, n)) ? colours : Is(colours, white) ? own.Select(File).FirstOrDefault(f => f != null) : null;
                return iris == null ? null : new(white, File(white), iris);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }

        /// The lines of the file that says what a material wears; null when there is none.
        string[]? Written(string material)
        {
            var dir = new DirectoryInfo(_dir);
            foreach (var d in new[] { dir }.Concat(dir.EnumerateDirectories()).Concat(dir.Parent is { Parent: not null } up ? up.EnumerateDirectories() : []).Where(d => d == dir || PictureFolder(d.Name)))
                if (Called(material).Select(n => Path.Combine(d.FullName, n + ".mat")).FirstOrDefault(File.Exists) is { } f)
                    return new FileInfo(f).Length > 1 << 20 ? null : [.. File.ReadLines(f).Take(40)];
            return null;
        }

        /// "body.001" is the same material as "body", copied by the program that wrote the model; "0005 body" is "body" with
        /// the number a converter put before it.
        static List<string> Called(string material) => [.. new[] { material, System.Text.RegularExpressions.Regex.Replace(material, @"\.\d{3}$", ""), System.Text.RegularExpressions.Regex.Replace(material, @"^\d{4}[ _]", "") }.Distinct()];

        /// The normal map that material file names.
        public string? MaterialNormal(string material) => Said(material, "Normal=");

        string? Said(string material, string kind)
        {
            bool colours = kind == "Diffuse=";
            try
            {
                if (colours) foreach (var n in Called(material))
                    if (Path.Combine(_dir, n + ".material") is var said && File.Exists(said) && MaterialLinks.Colour(said, Index().Keys) is { } worn)
                        return Index()[worn].OrderBy(x => x.Length).First();
                if (Written(material) is not { } lines || Line(lines, kind) is not { } name) return null;
                foreach (var n in colours ? [System.Text.RegularExpressions.Regex.Replace(name.ToLowerInvariant(), "_b[rb]$", "_c"), name, .. Colours(material, lines)] : new[] { name })
                    if (Index().TryGetValue(n.ToLowerInvariant(), out var l) && l.Count > 0) return l.OrderBy(x => x.Length).First();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            return null;
        }

        /// The colour and normal picture of each numbered material, from the model's own table (<see cref="MaterialLinks.Tmd2"/>):
        /// the pictures are numbered too ("name 5.dds").
        public List<(string? Colour, string? Normal, Vector3? Hair)>? Numbered()
        {
            var table = Path.ChangeExtension(modelFile, ".tmd2");
            if (!File.Exists(table) || MaterialLinks.Tmd2(table) is not { } rows) return null;
            string stem = Path.GetFileNameWithoutExtension(modelFile).ToLowerInvariant();
            string? Picture(int n) => n >= 0 && Index().TryGetValue($"{stem} {n}", out var l) && l.Count > 0 ? l.OrderBy(x => x.Length).First() : null;
            return rows.Select(r => (Picture(r.Colour), Picture(r.Normal) is { } n && new FileInfo(n).Length > 4096 ? n : null, r.Hair)).ToList();   // (a few plain pixels stand for "none")
        }

        /// "4jtr01t0 eye_l" beside "t_4jtr01_iris": an eye takes the one picture of an iris there is, else the one of an eye.
        string? EyePicture(string material)
        {
            static string[] Words(string s) => System.Text.RegularExpressions.Regex.Replace(s, "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant().Split(['_', '-', ' ', '.', '#'], StringSplitOptions.RemoveEmptyEntries);
            static bool Not(string[] w) => w.Any(x => x.Contains("lash") || x.Contains("brow") || x.Contains("lid") || x.Contains("shadow") || x.Contains("line") || x.Contains("highlight") || NormalWords.Contains(x) || x is "spc" or "spec" or "mask" or "emi" or "ctrl");
            var m = Words(material); if (Not(m) || !m.Any(x => x is "eye" or "eyes" or "eyeball" or "iris" or "pupil")) return null;
            var all = Index().Select(e => (Words: Words(e.Key), File: e.Value.OrderBy(f => f.Length).First())).Where(e => !Not(e.Words)).ToList();
            foreach (var kind in new string[][] { ["iris"], ["eye", "eyes", "eyeball"] })
            {
                // of several, the one that says it holds the colours (beside its shine and its shade)
                var of = all.Where(e => e.Words.Any(kind.Contains)).ToList(); if (of.Count > 1) of = [.. of.Where(e => ColourWords.Contains(e.Words[^1]))];
                if (of is [var one]) return one.File;
            }
            return null;
        }

        static readonly string[] ColourWords = ["abd", "co", "col", "color", "colour", "alb", "albedo", "diff", "diffuse", "dif", "base", "basecolor", "bc", "d", "c"];
        /// Maps that say how a surface shines, scatters or is tinted, by the last word of their name.
        static readonly string[] MapWords = ["mask", "msk", "sss", "subsurface", "scatter", "rough", "roughness", "rgh", "metallic", "metalness", "srma", "srha", "orm", "ao", "occlusion"];

        /// The picture beside such a map that has its name and holds the colours; null when it is no such map or stands alone.
        public string? ColoursFor(string picture)
        {
            string stem = Path.GetFileNameWithoutExtension(picture).ToLowerInvariant(); int cut = stem.LastIndexOf('_'); if (cut < 1 || !MapWords.Contains(stem[(cut + 1)..])) return null;
            // (a mask can also be what the figure wears before its face, with a picture of its own)
            if (stem[(cut + 1)..] is "mask" or "msk" && !Areas(picture)) return null;
            string? dir = Path.GetDirectoryName(picture);
            foreach (var w in ColourWords) if (Index().TryGetValue(stem[..(cut + 1)] + w, out var l) && l.Count > 0) return l.OrderByDescending(x => string.Equals(Path.GetDirectoryName(x), dir, StringComparison.OrdinalIgnoreCase)).ThenBy(x => x.Length).First();
            return null;
        }

        /// Whether a picture is nothing but plain red, green, blue and black areas.
        static bool Areas(string picture)
        {
            if (Materials.ImageFiles.Load(picture, out _) is not { } p) return false; const int N = 64; int plain = 0, tinted = 0;
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    int i = ((2 * y + 1) * p.H / (2 * N) * p.W + (2 * x + 1) * p.W / (2 * N)) * 4; int[] rgb = [p.Rgba[i], p.Rgba[i + 1], p.Rgba[i + 2]];
                    if (rgb.All(v => v is < 40 or > 215)) { plain++; if (rgb.Max() - rgb.Min() > 175) tinted++; }
                }
            return plain > N * N * 8 / 10 && tinted > N * N / 20;
        }

        /// A picture without colour whose mask beside it (plain red, green and blue areas) says which of its places the game tints:
        /// clothes a player can dye. The colours are the game's, not the rip's.
        public bool PaintedByItsGame(string picture)
        {
            string stem = Path.GetFileNameWithoutExtension(picture).ToLowerInvariant(); int cut = stem.LastIndexOf('_'); if (cut < 1 || !ColourWords.Contains(stem[(cut + 1)..])) return false;
            if (!Index().TryGetValue(stem[..(cut + 1)] + "mask", out var l) || l.Count == 0 || Materials.ImageFiles.Load(l[0], out _) is not { } mask || Materials.ImageFiles.Load(picture, out _) is not { } own) return false;
            const int N = 64; int all = 0, plain = 0; long off = 0;
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    int m = ((2 * y + 1) * mask.H / (2 * N) * mask.W + (2 * x + 1) * mask.W / (2 * N)) * 4, c = ((2 * y + 1) * own.H / (2 * N) * own.W + (2 * x + 1) * own.W / (2 * N)) * 4;
                    int[] rgb = [mask.Rgba[m], mask.Rgba[m + 1], mask.Rgba[m + 2]]; if (rgb.Max() < 40) { plain++; continue; }
                    if (rgb.Count(v => v > 215) != 1 || rgb.Count(v => v < 40) != 2) continue;
                    plain++; all++; off += Math.Max(own.Rgba[c], Math.Max(own.Rgba[c + 1], own.Rgba[c + 2])) - Math.Min(own.Rgba[c], Math.Min(own.Rgba[c + 1], own.Rgba[c + 2]));
                }
            return all > N * N / 10 && plain > N * N * 8 / 10 && off < 12L * all;
        }

        static readonly string[] NormalWords = ["nrm", "nor", "norm", "normal", "nml", "n"];

        /// A normal map named like the material, as <see cref="Guess"/> finds its colours.
        public string? GuessNormal(string material) => Sheet(material, NormalWords);

        /// "chr_fur_nrm" beside the colours "chr_fur_abd".
        public static string? NormalBeside(string colours)
        {
            string dir = Path.GetDirectoryName(colours)!, stem = Path.GetFileNameWithoutExtension(colours);
            foreach (int cut in new[] { stem.LastIndexOf('_'), stem.TrimEnd("0123456789_".ToCharArray()).LastIndexOf('_') }.Distinct())
            {
                if (cut < 1) continue;
                string word = stem[(cut + 1)..], number = word[word.TrimEnd("0123456789_".ToCharArray()).Length..]; if (!ColourWords.Contains(word[..^number.Length].ToLowerInvariant())) continue;
                foreach (var n in NormalWords) if (Path.Combine(dir, stem[..(cut + 1)] + n + number + Path.GetExtension(colours)) is var f && File.Exists(f)) return f;
            }
            return null;
        }

        /// The image whose name is all words of the material's plus what kind of map it is, with the most words in common:
        /// "ch0000_00_red_face_co" for "M_ch0000_00_red_face", "ch0000_00_red_co" for its hair.
        string? Sheet(string material, string[] kind)
        {
            var images = Index().Select(e => (e.Key, e.Value.OrderBy(f => f.Length).First())).ToList();
            // a second costume's materials keep the first one's names ("M_ch0004_00_toko_body" in ch0004_00_toko_01.fbx, whose
            // sheet is ch0004_00_toko_01_co): the file's own name completes them
            // (from a folder beside the model's, what is named like the model alone is no material's: a belt would take the body's sheet)
            string own = _dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, full = material + "_" + Path.GetFileNameWithoutExtension(modelFile);
            return Best(images, material, kind) ?? Best(images.Where(i => i.Item2.StartsWith(own, StringComparison.OrdinalIgnoreCase)), full, kind) ?? Best(images, full, kind, material);
        }

        /// <param name="like">at least one of the image's words must be one of this name's, too</param>
        static string? Best(IEnumerable<(string Name, string File)> images, string material, string[] kind, string? like = null)
        {
            static List<string> Words(string s) => s.ToLowerInvariant().Split(['_', '-', ' ', '.'], StringSplitOptions.RemoveEmptyEntries).ToList();
            var want = Words(material); var own = like == null ? null : Words(like);
            return images.Select(e => (Words: Words(e.Name), e.File))
                .Where(e => e.Words.Count > 1 && kind.Contains(e.Words[^1]) && e.Words.SkipLast(1).All(want.Contains) && e.Words.SkipLast(1).Any(w => w.Any(char.IsLetter) && w.Length > 2)
                    && (own == null || e.Words.SkipLast(1).Any(own.Contains)))
                .OrderByDescending(e => e.Words.Count).Select(e => e.File).FirstOrDefault();
        }

        List<string>? _named;
        /// Image file names written in the model file (any text or binary run ending in an image extension).
        List<string> NamedInFile()
        {
            if (_named != null) return _named;
            _named = [];
            try
            {
                var fi = new FileInfo(modelFile);
                if (fi.Length > 256L << 20) return _named;
                string text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(modelFile));
                foreach (System.Text.RegularExpressions.Match mt in System.Text.RegularExpressions.Regex.Matches(text, @"[\w .\-]{1,120}\.(png|jpe?g|tga|bmp|dds|tif|tiff|webp)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    string n = mt.Value.Trim();
                    if (!_named.Contains(n, StringComparer.OrdinalIgnoreCase)) _named.Add(n);
                }
                var mtl = Path.ChangeExtension(modelFile, ".mtl");
                if (File.Exists(mtl)) foreach (var line in File.ReadLines(mtl)) if (line.TrimStart().StartsWith("map_Kd", StringComparison.OrdinalIgnoreCase)) _named.Add(line.Trim()[6..].Trim());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return _named;
        }

        /// The picture by exactly the name the file states, somewhere else in the download.
        string? Elsewhere(string reference, string material)
        {
            string name = Path.GetFileNameWithoutExtension(reference.Replace('\\', '/').Split('/')[^1]); if (name.Length == 0 || NeighbourPictures.InDownload(modelFile, name) is not { } got) return null;
            warnings.Add($"{material}: its picture {name} comes from {got.Of}");
            return NeighbourPictures.Keep(modelFile, got.File, got.Of, Index().Values.SelectMany(l => l).FirstOrDefault(f => NeighbourPictures.From(f) == null));
        }

        public string? Find(string reference, string material, string what)
        {
            if (!_cache.TryGetValue(reference, out var hit)) _cache[reference] = hit = Resolve(reference) ?? (what == "albedo" ? StandIn(reference) : null) ?? Elsewhere(reference, material);
            if (hit == null)
            {
                if (!_missing.TryGetValue(reference, out var users)) _missing[reference] = users = [];
                users.Add($"{material} {what}");
            }
            return hit;
        }

        /// The picture a link names is there (nothing is said when it isn't).
        public bool Exists(string reference)
        {
            int said = warnings.Count;
            bool there = _cache.TryGetValue(reference, out var hit) ? hit != null && !StoodIn(reference) : Resolve(reference) != null;
            warnings.RemoveRange(said, warnings.Count - said);
            return there;
        }

        readonly HashSet<string> _stoodIn = new(StringComparer.OrdinalIgnoreCase);
        /// The sheet of marks drawn over the skin ("KRN_decal"), where the colours were found (<see cref="MarkLayers"/>).
        public string? MarkSheet() => _stoodIn.Count == 0 ? null : Beside(["decal", "decals"]);
        public bool AnyStoodIn => _stoodIn.Count > 0;
        public bool StoodIn(string reference) => _stoodIn.Contains(reference);
        /// A material name a converter makes up when it has none.
        public static bool Placeholder(string material) => System.Text.RegularExpressions.Regex.IsMatch(material, @"^dummy_?mat(erial)?[_ .]?\d*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        public string? StandIn(string reference) { var f = Beside(ColourWords) ?? Listed(); if (f != null) _stoodIn.Add(reference); return f; }

        /// The colour sheet most of the material files beside the model name ("Other[0]=A_base" beside B_body.gltf): a
        /// form that wears another one's colours.
        string? Listed()
        {
            try
            {
                if (new DirectoryInfo(_dir).Parent is not { Parent: not null } up) return null;
                var files = up.EnumerateDirectories().Where(d => PictureFolder(d.Name)).SelectMany(d => d.EnumerateFiles("*", SearchOption.AllDirectories)).OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).ToList();
                var sheets = files.Where(f => ImageExt.Contains(f.Extension.ToLowerInvariant()) && Path.GetFileNameWithoutExtension(f.Name).Split('_') is { Length: > 1 } w && ColourWords.Contains(w[^1].ToLowerInvariant())).GroupBy(f => Path.GetFileNameWithoutExtension(f.Name), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().FullName, StringComparer.OrdinalIgnoreCase);
                if (sheets.Count == 0) return null;
                return files.Where(f => f.Extension.Equals(".mat", StringComparison.OrdinalIgnoreCase)).Take(200).SelectMany(f => File.ReadLines(f.FullName).Take(40)).Select(l => l[(l.IndexOf('=') + 1)..].Trim()).Where(sheets.ContainsKey)
                    .GroupBy(n => n, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => sheets[g.Key]).FirstOrDefault();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        /// The colour sheet in a Material or Texture folder beside the model's own folder, named like the model ("BLN_base"
        /// for Mesh\BLN_body.fbx): rips whose converter wrote placeholder names into the model. The first colour set.
        string? Beside(string[] kind)
        {
            try
            {
                var up = new DirectoryInfo(_dir);   // in the model's own folder too: a mod's copy keeps it there
                for (int n = 0; n < 3 && up?.Parent != null; n++, up = up.Parent)
                {
                    var folders = up.EnumerateDirectories().Where(d => PictureFolder(d.Name)).ToList();
                    if (folders.Count == 0) continue;
                    var images = folders.SelectMany(d => d.EnumerateFiles("*", SearchOption.AllDirectories)).Where(f => ImageExt.Contains(f.Extension.ToLowerInvariant())).OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase);
                    return Best(images.Select(f => (Path.GetFileNameWithoutExtension(f.Name), f.FullName)), Path.GetFileNameWithoutExtension(modelFile), kind);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return null;
        }

        /// One warning per missing file, naming the materials that use it.
        public void Report()
        {
            foreach (var (r, users) in _missing)
                warnings.Add($"texture '{r}' not found, also not next to the model ({string.Join(", ", users.Take(6))}{(users.Count > 6 ? $" +{users.Count - 6} more" : "")})");
        }

        string? Resolve(string reference)
        {
            string r = reference.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).Trim();
            if (r.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) r = Uri.TryCreate(reference, UriKind.Absolute, out var u) ? u.LocalPath : r[5..];
            r = Uri.UnescapeDataString(r);
            foreach (var cand in Candidates(r))
                if (File.Exists(cand)) return Path.GetFullPath(cand);
            string stem = Path.GetFileNameWithoutExtension(r).ToLowerInvariant();
            string ext = Path.GetExtension(r).ToLowerInvariant();
            if (Index().TryGetValue(stem, out var hits))
            {
                var best = hits.OrderBy(h => Path.GetExtension(h).Equals(ext, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(h => h.Length).First();
                return best;
            }
            // "face.png" when the folder only holds "face1.png": the one image named the same but for its number
            static string Plain(string s) => s.TrimEnd("0123456789_- ".ToCharArray());
            var near = Index().Where(e => Plain(stem).Length > 0 && Plain(e.Key) == Plain(stem)).ToList();
            if (near is not [var (_, files)]) return null;
            string used = files.OrderBy(f => f.Length).First();
            warnings.Add($"texture '{reference}' not found; {Path.GetFileName(used)} is used for it");
            return used;
        }

        IEnumerable<string> Candidates(string r)
        {
            bool rooted = Path.IsPathRooted(r);
            var names = new List<string> { r };
            if (!ImageExt.Contains(Path.GetExtension(r).ToLowerInvariant())) names.AddRange(ImageExt.Select(e => r + e));
            foreach (var p in names)
            {
                if (rooted) yield return p;
                else { yield return Path.Combine(_dir, p); }
                string fn = Path.GetFileName(p);
                yield return Path.Combine(_dir, fn);
                yield return Path.Combine(_dir, Path.GetFileNameWithoutExtension(modelFile) + ".fbm", fn);
                yield return Path.Combine(_dir, "textures", fn);
                yield return Path.Combine(_dir, "Textures", fn);
            }
        }

        Dictionary<string, List<string>> Index()
        {
            if (_byName != null) return _byName;
            _byName = new(StringComparer.Ordinal);
            void Scan(string d, int depth)
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(d))
                        if (ImageExt.Contains(Path.GetExtension(f).ToLowerInvariant()))
                        {
                            var k = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                            if (!_byName.TryGetValue(k, out var l)) _byName[k] = l = [];
                            l.Add(f);
                        }
                    if (depth > 0) foreach (var s in Directory.EnumerateDirectories(d)) Scan(s, depth - 1);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            Scan(_dir, 2);
            // none there: in the picture folder beside the model's own ("Model\X.gltf" and "Texture\X_C.dds")
            try { if (_byName.Count == 0 && new DirectoryInfo(_dir).Parent is { Parent: not null } up) foreach (var d in up.EnumerateDirectories().Where(d => PictureFolder(d.Name))) Scan(d.FullName, 1); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            // those of a neighbour that stay where they were unpacked
            foreach (var f in _loose.Keys)
                if (Path.GetFileNameWithoutExtension(f).ToLowerInvariant() is var k && (_byName.TryGetValue(k, out var l) ? l : _byName[k] = []) is var at && !at.Contains(f, StringComparer.OrdinalIgnoreCase)) at.Add(f);
            return _byName;
        }
    }

    /// A model file that holds animations and no meshes (an animation-only FBX / glTF / DAE / .blend): it belongs in
    /// the animation import. An <see cref="InvalidDataException"/> as before, marked so a caller can send the file there
    /// (<see cref="IsAnimationOnly"/>).
    static InvalidDataException AnimationOnly(string file)
    {
        var e = new InvalidDataException($"{Path.GetFileName(file)} has no triangle meshes: it holds only animations. Import it as an animation (drop it on the Models tab with a character picked, or use Import animation).");
        e.Data[AnimationOnlyKey] = file;
        return e;
    }

    const string AnimationOnlyKey = "ModelImporter.AnimationOnly";

    /// The file, when <paramref name="e"/> is the "only animations" failure of <see cref="Load"/>; else null.
    public static string? IsAnimationOnly(Exception e) => (e as InvalidDataException ?? e.InnerException as InvalidDataException)?.Data[AnimationOnlyKey] as string;

    public static (Vector3 Min, Vector3 Max) Bounds(SourceModel m)
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var x in m.Meshes) foreach (var p in x.Positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        return m.Meshes.Count == 0 || min.X > max.X ? (Vector3.Zero, Vector3.Zero) : (min, max);
    }

    static void Rescale(SourceModel m, float f)
    {
        foreach (var x in m.Meshes) for (int i = 0; i < x.Positions.Length; i++) x.Positions[i] *= f;
        foreach (var b in m.Bones) { var w = b.BindWorld; w.Translation *= f; b.BindWorld = w; }
    }
}
