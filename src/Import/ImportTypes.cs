using System.Numerics;

namespace OotModStudio.Import;

// Shared contracts for the model import pipeline (milestone 4):
//   SourceModel  (FBX/glTF/OBJ/DAE as read)            — ModelImporter      (src/Import/Source)
//   → RigMapping (source bones → game skeleton)        — BoneMapper         (src/Import/Rig)
//   → FittedModel (meshes skinned to the game skeleton) — RigFitter          (src/Import/Rig)
//   → reduce / LODs / budget                           — MeshReducer, Budget (src/Import/Mesh)
//   → BFRES + BNTX bytes                               — BfresBuilder, BntxBuilder (src/Import/Write)
// Coordinates: metres, Y up, right-handed, like the game and the preview (System.Numerics row vectors,
// world = local * parentWorld). Importers convert into this space.

/// One bone of the source file's armature, in its rest (bind) pose.
public sealed class SourceBone
{
    public required string Name { get; set; }
    public int Parent { get; set; } = -1;
    /// Rest pose, model space.
    public Matrix4x4 BindWorld { get; set; }
}

public sealed class SourceMaterial
{
    public required string Name { get; set; }
    /// Absolute paths of image files (diffuse/albedo, normal, ...) when found on disk; null when missing.
    public string? AlbedoFile { get; set; }
    public string? NormalFile { get; set; }
    /// A picture of its own that holds the transparency of the colours (<see cref="Materials.OpacityPictures"/>).
    public string? OpacityFile { get; set; }
    /// "Body" names the clothes: the file has a skin of its own beside it.
    public bool Clothes { get; set; }
    /// Raw RGBA8 of an embedded image (FBX/GLB can embed), with its size; used when there's no file.
    public (int W, int H, byte[] Rgba)? EmbeddedAlbedo { get; set; }
    /// An embedded normal map; used when there's no file.
    public (int W, int H, byte[] Rgba)? EmbeddedNormal { get; set; }
    /// When the source is a game model: its base colour texture (romfs Tex/&lt;name&gt;), which is the file's own image.
    public string? GameTexture { get; set; }
    /// The file's material colour (linear; Blender's Base Color, glTF baseColorFactor, FBX diffuse).
    public Vector4 BaseColor { get; set; } = Vector4.One;
    /// The file's own transparency setting: glTF alphaMode, FBX opacity, or a game source's render state.
    /// Null = the file doesn't say (the material resolver then follows the made-from material, else guesses).
    public Preview.Transparency? FileTransparency { get; set; }
    /// A glTF that names no alphaMode: the format's own rule is opaque, so transparent texels in the picture are data (how
    /// Ruto's skin shines), not holes. Kept apart from <see cref="FileTransparency"/>: an edit of a game character still
    /// follows that character's own material.
    public bool SilentlyOpaque { get; set; }
    /// The file's cut-out threshold (glTF alphaCutoff, a game material's alpha test value), when it sets one.
    public float? FileCutoff { get; set; }
    /// The file says "cut out" and not where: <see cref="FileCutoff"/> is only the format's usual value.
    public bool CutoffLeftOpen { get; set; }
    /// The file's glow (emissive) colour, linear, when it isn't black (glTF emissiveFactor, FBX emissive colour).
    public Vector3? EmissiveColor { get; set; }
    /// The file's glow (emissive) image: a file found on disk, or an embedded one.
    public string? EmissiveFile { get; set; }
    public (int W, int H, byte[] Rgba)? EmbeddedEmissive { get; set; }
    /// A layer of marks (dirt, scars) whose own texture isn't in the download: not shown (<see cref="Source.MarkLayers"/>).
    public bool NoSheet { get; set; }
    /// True when the file says this material glows (an emissive colour or image).
    public bool Glows => EmissiveColor != null || EmissiveFile != null || EmbeddedEmissive != null;
}

/// A triangle mesh with per-vertex skinning against <see cref="SourceModel.Bones"/> (or the fitted target skeleton).
public sealed class MeshData
{
    public required string Name { get; set; }
    public int Material { get; set; }
    public Vector3[] Positions { get; set; } = [];
    public Vector3[] Normals { get; set; } = [];
    public Vector4[]? Tangents { get; set; }
    public Vector2[] Uv0 { get; set; } = [];
    public Vector2[]? Uv1 { get; set; }
    public Vector4[]? Colors { get; set; }
    public uint[] Indices { get; set; } = [];
    /// Up to <see cref="MaxInfluences"/> influences per vertex: BoneIndices[v*MaxInfluences + k], Weights likewise (sum 1, unused = 0).
    public const int MaxInfluences = 8;
    public int[] BoneIndices { get; set; } = [];
    public float[] Weights { get; set; } = [];
    /// Per-vertex data of game attributes that have no field above (e.g. _c1, _u2, bake data), by attribute name.
    /// Travels with the mesh through every step (fit, reduce, split, LODs) like the fields above.
    public Dictionary<string, Vector4[]> Extra { get; set; } = new(StringComparer.Ordinal);
    /// Where each optional attribute came from ("_u1", "_c0", or an <see cref="Extra"/> name). Missing = not present.
    public Dictionary<string, AttributeOrigin> Origins { get; set; } = new(StringComparer.Ordinal);
    public int VertexCount => Positions.Length;
    public int TriangleCount => Indices.Length / 3;
    internal MeshData Shallow() => (MeshData)MemberwiseClone();

    /// Copies the optional attributes (second UVs, colours, extras, origins) of <paramref name="src"/> for the given
    /// source vertices (null = all, same order). Positions, normals, UV0, tangents and skinning are the caller's.
    public void CopyOptionalFrom(MeshData src, int[]? verts = null)
    {
        int n = verts?.Length ?? src.VertexCount, sv = src.VertexCount;
        T[] Pick<T>(T[] a) { if (verts == null) return (T[])a.Clone(); var o = new T[n]; for (int i = 0; i < n; i++) o[i] = a[verts[i]]; return o; }
        if (src.Uv1?.Length == sv) Uv1 = Pick(src.Uv1);
        if (src.Colors?.Length == sv) Colors = Pick(src.Colors);
        Extra = new(StringComparer.Ordinal);
        foreach (var (k, v) in src.Extra) if (v.Length == sv) Extra[k] = Pick(v);
        Origins = new(src.Origins, StringComparer.Ordinal);
    }
}

/// Where a mesh's optional attribute came from: the imported file, a game model (the source character's own or the
/// target's, nearest vertex), or a neutral default because nothing better existed.
public enum AttributeOrigin { Source, Game, Default }

public sealed class SourceModel
{
    public required string File { get; init; }
    public List<SourceBone> Bones { get; } = [];
    public List<MeshData> Meshes { get; } = [];
    public List<SourceMaterial> Materials { get; } = [];
    public List<string> Warnings { get; } = [];
    /// What the file was checked for when it was read (<see cref="Check.ImportCheck.Source"/>).
    public List<Check.ImportCheck.Item> Checks { get; } = [];
    public int TriangleCount => Meshes.Sum(m => m.TriangleCount);
    /// Triangles the file holds that the reader chose not to make meshes of (an N64 file's zero-area, invisible or
    /// parked stand-in triangles; the game draws them, unseen). A pack's self-check counts them as present.
    public int TrianglesLeftOut { get; set; }
    /// Read from N64 data (a .zobj, a ModLoader64 .pak, a Ship of Harkinian pack): already an N64 model, in N64 units.
    public bool FromN64 { get; set; }
    /// Its height is a real one: the file states its unit and nothing was rescaled, or it came out as a skeletoned
    /// figure of 0.5 to 2.6 m (a unit guessed by a power of ten keeps the height's digits).
    public bool UnitsKnown { get; set; }
    /// The file had no skeleton: its bones and weights are <see cref="Rig.AutoRig"/>'s.
    public bool AutoRigged { get; set; }
    /// The file's object each mesh came from (mesh name → object name): a Blender object with two materials becomes
    /// two meshes. Missing = the mesh is its own object.
    public Dictionary<string, string> PartObject { get; } = new(StringComparer.Ordinal);
    /// Bones the user picked for a body part: game bone → this file's bone (Rig.BoneMapper.Map takes them first).
    public IReadOnlyDictionary<string, string> BoneChoice { get; set; } = new Dictionary<string, string>();
    /// Objects hidden in the file (Blender's eye icon, render switch or a hidden collection): left out unless ticked.
    public HashSet<string> HiddenInFile { get; } = new(StringComparer.Ordinal);
    /// Parts that aren't the body's (a prop parked at its feet, a thing in its hand), with the reason in plain words: left
    /// out unless ticked (<see cref="Rig.PropParts"/>).
    public Dictionary<string, string> LooseParts { get; } = new(StringComparer.Ordinal);
    /// Why a part starts left out; null = it doesn't.
    public string? WhyLeftOut(string part) => HiddenInFile.Contains(part) ? "hidden in Blender" : LooseParts.GetValueOrDefault(part);
    public string ObjectOf(string meshName) => PartObject.GetValueOrDefault(meshName, meshName);

    /// This model with bones and meshes of its own to pose: what isn't posed (weights, pictures, lists) is shared.
    internal SourceModel WithOwnPose()
    {
        var c = new SourceModel { File = File, TrianglesLeftOut = TrianglesLeftOut, FromN64 = FromN64, UnitsKnown = UnitsKnown, AutoRigged = AutoRigged, BoneChoice = BoneChoice };
        c.Bones.AddRange(Bones.Select(b => new SourceBone { Name = b.Name, Parent = b.Parent, BindWorld = b.BindWorld }));
        c.Meshes.AddRange(Meshes.Select(m => m.Shallow())); c.Materials.AddRange(Materials); c.Warnings.AddRange(Warnings); c.Checks.AddRange(Checks);
        foreach (var (k, v) in PartObject) c.PartObject[k] = v;
        c.HiddenInFile.UnionWith(HiddenInFile); foreach (var (k, v) in LooseParts) c.LooseParts[k] = v;
        return c;
    }
}

/// How a source bone maps onto the game skeleton.
public sealed record BoneMatch(int SourceBone, string SourceName, int TargetBone, string? TargetName, float Confidence, string Reason);

public sealed class RigMapping
{
    /// Per source bone: the target bone index (or -1: weights move to the nearest mapped ancestor).
    public required int[] SourceToTarget { get; init; }
    public List<BoneMatch> Matches { get; } = [];
    /// Game bones that nothing maps to (e.g. the source has no fingers).
    public List<string> UnmappedTarget { get; } = [];
    /// Overall 0..1: how much of the main body (hips, spine, neck, head, arms, legs) is mapped.
    public float BodyCoverage { get; set; }
    public List<string> Warnings { get; } = [];
}

/// Meshes skinned to the game skeleton (bone indices are target-skeleton indices), aligned and scaled to it.
public sealed class FittedModel
{
    public required string TargetModel { get; init; }          // e.g. "Player_Adult"
    public List<MeshData> Meshes { get; } = [];
    public List<SourceMaterial> Materials { get; } = [];
    public float Scale { get; set; } = 1;                       // applied source → game
    /// Every corner on one bone: the fit carries the model as it is.
    public bool Whole => Meshes.Count > 0 && Meshes.SelectMany(x => x.BoneIndices.Where((_, i) => i < x.Weights.Length && x.Weights[i] > 0)).Distinct().Take(2).Count() == 1;
    public List<string> Warnings { get; } = [];
    /// What the fitter did (scale basis, turn, limbs re-posed / stretched, influences used): informational, not problems.
    public List<string> Notes { get; } = [];
    /// The model's own joints after the fit (model space, by game bone name) when it keeps its proportions
    /// (<see cref="Rig.RigFitter.Options.KeepProportions"/>): the build moves the game skeleton's joints there, so the
    /// game's animations turn the model about its own knees, hips, shoulders and neck. Empty = the game's joints.
    public Dictionary<string, Vector3> Joints { get; } = new(StringComparer.Ordinal);
}

/// Game limits learned from the vanilla files (see Budget).
public sealed record ModelBudget(
    string TargetModel,
    int VanillaTriangles,          // the character being replaced, LOD0
    int RecommendedTriangles,      // safe target for the game (≈ vanilla, rounded)
    int HardMaxTriangles,          // above this: warn strongly (memory / RESTBL / performance)
    int MaxVerticesPerShape,       // index-format limit for one shape
    int MaxInfluences,             // skin weights per vertex the game's shaders accept
    int MaxBonesPerShape,          // skinning palette limit per shape (0 = none found)
    int VanillaLodCount);

/// A mesh with its LOD chain (LOD0 first).
public sealed class LodMesh
{
    public required MeshData Mesh { get; init; }               // vertices shared by all LODs
    public List<uint[]> Lods { get; } = [];                     // index buffers, LOD0 = full detail
    /// Per LOD: the sub-range of Mesh's vertices it uses (vanilla layout: each LOD has its own consecutive range in one
    /// vertex buffer; write FirstVertex = First and indices minus First). One entry covering everything = LODs share vertices.
    /// Empty = unknown (treat as one shared range). Filled by MeshReducer.BuildLods.
    public List<(int First, int Count)> Ranges { get; } = [];
}

/// What the writer needs to produce the game file.
public sealed class BuildRequest
{
    /// The vanilla BFRES being replaced (decompressed); its skeleton, model name and settings are kept.
    public required byte[] TemplateBfres { get; init; }
    public required string RomfsPath { get; init; }             // "Model/Player_Adult.Player_Adult.bfres.zs"
    public List<LodMesh> Meshes { get; } = [];
    /// Without <see cref="Materials"/>: per mesh, the name of a template material used as it is (re-layout of a file
    /// another tool saved). With it, ignored.
    public List<string> MaterialTemplate { get; } = [];
    /// The material resolver's decisions; each mesh's <see cref="MeshData.Material"/> indexes
    /// <see cref="Materials.MaterialPlan.Materials"/>. The builder only writes what it says.
    public Materials.MaterialPlan? Materials { get; set; }
    /// Materials the template hasn't: the name the plan has for each, the model it is in and its name there
    /// (<see cref="Materials.GameMaterial.Lent"/>).
    public Dictionary<string, (byte[] Model, string Name)> Lent { get; } = new(StringComparer.Ordinal);
    /// Where each new texture goes and what it holds (from <see cref="Materials.TextureNaming"/>).
    public List<Materials.TextureWrite> TextureWrites { get; } = [];
    /// Plain .bntx bytes of a game texture by name (for detail maps and base colours copied as they are).
    public Func<string, byte[]?>? ReadGameTexture { get; set; }
    /// Template shapes to drop (the body being replaced) — the rest (e.g. face, eyes) can be kept if wanted.
    public HashSet<string> DropTemplateShapes { get; } = new(StringComparer.Ordinal);
    /// Keep the names of dropped parts as empty placeholders (the game looks parts up by name). Default on.
    public bool KeepPartNames { get; set; } = true;
}

public sealed class BuildResult
{
    public required byte[] Bfres { get; init; }                 // plain (decompressed) .bfres
    /// New textures, romfs path → plain .bntx bytes (e.g. "Tex/Player_Adult_Custom_Body_Alb.bntx.zs").
    public Dictionary<string, byte[]> Textures { get; } = new(StringComparer.Ordinal);
    public List<string> Warnings { get; } = [];
    /// Information, not problems: per new texture, the use (colour space) it was written as and how its mips were made.
    public List<string> Notes { get; } = [];
}
