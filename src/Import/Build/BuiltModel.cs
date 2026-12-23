using System.Collections.Concurrent;
using OotModStudio.Import.Check;
using OotModStudio.Import.Mesh;
using OotModStudio.Import.Physics;
using OotModStudio.Import.Write;
using OotModStudio.Preview;

namespace OotModStudio.Import.Build;

/// The built model (GLOSSARY): the skeleton and skin weights the game file gets for an import or swap. The import
/// screen's preview, the checks, the writer, the Mods-tab Rebuild and the CLI all read this one result, so what looks
/// right in the app is what the game loads.
///
/// Skeleton: the target's bones at the built joints (SwapCheck.BuildJoints: a swap's proportions, the user's stretch
/// corrections, the face layout), the made-from character's cloth bones when her physics comes along, and a skinning
/// matrix for every bone a vertex uses.
///
/// Weights, in this order (steps 1-3 happen in ImportPipeline.Prepare, before this):
///  1. the fit re-poses onto the target's skeleton;  2. stray weights are repaired;  3. the face freeze;
///  4. here: cloth vertices onto her cloth bones (or, with no cloth, the game's own weights when asked);
///  5. here: skinning matrices for every bone still without one. Nothing after this changes a weight.
public sealed class BuiltModel
{
    public required ImportPlan Plan { get; init; }
    /// The written skeleton: target bones (same order) plus her added cloth bones.
    public required SkeletonMerge Merge { get; init; }
    /// <see cref="Merge"/> as a preview skeleton (no meshes): the bones the preview and the checks animate.
    public required PreviewModel Skeleton { get; init; }
    /// The parts with their final weights (indices into <see cref="Skeleton"/>), in the fitted parts' order.
    public required IReadOnlyList<MeshData> Parts { get; init; }
    /// Her cloth physics comes along (her cloth file is written at Build).
    public bool HasCloth => _clothBytes != null;
    /// The game's own skin weights were copied onto the parts ("Use the game's skin weights").
    public bool GameWeights { get; init; }
    public List<string> Notes { get; } = [];
    public List<string> Warnings { get; } = [];

    byte[]? _clothBytes;
    PreviewModel? _madeFrom;

    /// The model's own hair on the player's simulated strands; null when it has none (or a made-from character's cloth comes).
    public Physics.HairStrands? Hair { get; private init; }

    /// The built model for a prepared plan. Cheap enough to redo on every change in the import screen (about a second).
    /// <param name="physics">bring the made-from character's cloth physics when she has a cloth file</param>
    /// <param name="gameWeights">copy the target's own skin weights (only without cloth physics: they have none of her
    /// cloth bones, so they would stop her dress moving)</param>
    /// "Use the game's skin weights" can apply to this source: not to a model read from N64 display lists (a .zobj,
    /// a play-as pak, a Ship of Harkinian pack), whose limbs are rigid by design.
    public static bool GameWeightsUsable(ImportPlan plan) => !plan.Source.FromN64;

    public const string N64GameWeightsNote = "\"Use the game's skin weights\" isn't used with an N64 model: its limbs keep their shape and bend only across their joints, its trunk follows the game's trunk bones, and its head and hands stay rigid so the face and fists keep their shape.";

    public static BuiltModel Make(Studio studio, ImportPlan plan, bool physics = true, bool gameWeights = false)
    {
        var joints = SwapCheck.BuildJoints(plan);
        var notes = new List<string>(); var warnings = new List<string>();
        // an own-shape import onto the player: head gear hangs on its own crown (Head_2 moved; the head never reshaped)
        if (plan.OwnShape && Swap.ModelSwap.IsPlayer(plan.TargetName) && SeatHeadGear(studio, plan, joints) is { } seated) notes.Add(seated);
        // an own-shape import: the knee and hip volume helpers go with the joints they serve (JointHelperSeat)
        if (plan.OwnShape && JointHelperSeat.Seat(plan.Target, joints, Placed(plan)) is { Count: > 0 } helpers)
            notes.Add($"joint helpers: {string.Join(", ", helpers)} keep their rest offset from the model's own joints they serve (the knee, hip and finger helpers that hang from the bone above them)");
        SkeletonMerge? merge = null;
        IReadOnlyList<MeshData> parts = plan.Fitted.Meshes;
        byte[]? cloth = null; PreviewModel? her = null;

        // 4a. her cloth bones
        if (physics && plan.MadeFrom != null && !string.Equals(plan.MadeFrom, plan.RomfsPath, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (MadeFromCloth(studio, plan.MadeFrom) is { } mc)
                {
                    (cloth, her) = (mc.Bytes, mc.Model);
                    merge = SkeletonMerge.Plan(plan.Target, her, joints, useMadeFromJoints: false, clothBones: mc.File.BoneNames);
                    parts = Reweight(plan.Fitted.Meshes, plan.Source, merge, out int moved);
                    notes.Add($"physics: {merge.AddedBones.Count()} of {Name(plan.MadeFrom)}'s cloth bones added to {plan.TargetName}'s skeleton; {moved:N0} vertices follow them");
                    notes.AddRange(merge.Notes.Select(n => "physics: " + n));
                    if (gameWeights) warnings.Add("\"Use the game's skin weights\" isn't used with the made-from character's cloth physics: those weights have none of her cloth bones, so her dress wouldn't move.");
                    gameWeights = false;
                }
            }
            catch (Exception e)
            {
                warnings.Add($"The made-from character's cloth physics couldn't be brought over ({e.Message}); the model is built without it.");
                merge = null; parts = plan.Fitted.Meshes; cloth = null; her = null;
            }
        }
        // no cloth: the target's skeleton at the built joints
        merge ??= SkeletonMerge.Plan(plan.Target, plan.Target, joints, useMadeFromJoints: false, clothBones: []);

        // an N64 model is rigid limb by limb: every vertex belongs to one limb's matrix. Kept rigid in this game, its limbs
        // open at every joint the game's skeleton bends where the N64 one has no joint (an N64 torso is one limb over
        // Spine_1, Spine_2 and both clavicles: 4-5 cm at the shoulders in the menu pose, 8 cm at the knees walking).
        // Copying the game's weights to the limbs (an earlier version) let an N64 thigh take Link's tunic-skirt weights, folded
        // onto Waist, on half its vertices: walking, the thigh flattened. So the limbs stay rigid and blend only across
        // their joints, the trunk follows the game's trunk bones, and the head and hands stay rigid
        // (N64JointWeights). The switch is not needed.
        bool n64Body = !GameWeightsUsable(plan) && cloth == null;
        if (gameWeights && !GameWeightsUsable(plan))
        {
            warnings.Add(N64GameWeightsNote);
            gameWeights = false;
        }
        if (n64Body)
        {
            var tpl = BfresBuilder.ReadShapes(plan.TemplatePlain);
            var skel = merge.ToPreview(plan.TargetName);
            var r = N64JointWeights.Weigh(parts, plan, skel, tpl, RigidN64Bones(skel));
            parts = r.Parts;
            notes.Add($"weights: an N64 model's limbs stay rigid and bend only across their joints ({r.Joints} joints, {r.Banded:N0} vertices in a band around the seam as wide as the limb's radius, between the two sides of the joint), so they keep their volume and the joints don't open; the trunk follows the game's trunk bones ({r.Trunk:N0} vertices); the head and hands stay rigid ({r.Rigid:N0} vertices) so the face and fists keep their shape");
        }

        // 4b. the game's own weights, when asked and there is no cloth
        if (gameWeights)
        {
            var tpl = BfresBuilder.ReadShapes(plan.TemplatePlain);
            var skel = merge.ToPreview(plan.TargetName);
            var stats = (Copied: 0, Kept: 0, Folded: 0, Donor: 0);
            var donor = BodyDonor.For(studio, skel, plan.TargetName);
            string? Borrowed(int i) => i < plan.Materials.PartMaterial.Length && plan.Materials.PartMaterial[i] >= 0 && plan.Materials.PartMaterial[i] < plan.Materials.Materials.Count ? plan.Materials.For(i).Borrowed : null;
            parts = parts.Select((m, i) => GameWeightsFor(m, tpl, skel, Borrowed(i), donor, ref stats)).ToList();
            notes.Add($"weights: copied from the game's own model (nearest vertex on the same body part) for {stats.Copied:N0} vertices; {stats.Kept:N0} with no such vertex within 6 cm keep the fitted weights; {stats.Folded:N0} weights on other parts' physics bones (bandana, necklace, skirt) moved to the body bone they hang from");
            if (donor != null) notes.Add($"weights: {stats.Donor:N0} body-skin vertices where the game model has no skin (under clothes) took {donor.Name}'s body weights");
        }

        // 4b2. joints dragged by hand in the import preview: the weights at each are shared again about its new place
        if (plan.HandJoints.Count > 0)
        {
            var list = parts.ToList();
            int moved = JointReweight.Apply(list, merge.ToPreview(plan.TargetName), plan.HandJoints.Keys);
            parts = list;
            notes.Add($"weights: {moved:N0} vertices re-weighted at the {plan.HandJoints.Count} joint(s) moved by hand ({string.Join(", ", plan.HandJoints.Keys)})");
        }

        // 4b3. hair of its own: on the strands the player's cloth file simulates
        Physics.HairStrands? hair = null;
        if (physics && cloth == null && Physics.HairStrands.On && plan.WritesAsSwap && Physics.HairStrands.Plan(studio, plan, merge) is { } found)
        {
            hair = found; merge = merge.Placed(hair.Binds);
            parts = hair.Weigh(parts, plan.Source, merge, out int swinging);
            notes.Add($"physics: {hair.Strands.Count(s => !s.Tail)} strand(s) of hair{(hair.Strands.Any(s => s.Tail) ? " and the tail" : "")} move ({string.Join(", ", hair.Strands.Select(s => s.Name))}; {swinging:N0} vertices)" + (hair.Stiff.Count > 0 ? $"; {hair.Stiff.Count} more stay stiff" : ""));
        }

        // 4c. each part's weight count as it will be written: the game draws a material only with the weight counts its
        // own models use (BfresBuilder.SkinCountFor), so a vertex with more keeps its strongest ones, here as in the file
        {
            var counts = BfresBuilder.SkinCountsByMaterial(plan.TemplatePlain);
            string? Mat(int i) => i < plan.Materials.PartMaterial.Length && plan.Materials.PartMaterial[i] >= 0 && plan.Materials.PartMaterial[i] < plan.Materials.Materials.Count ? plan.Materials.For(i).Borrowed : null;
            parts = parts.Select((m, i) => Mat(i) is { } mat && counts.TryGetValue(mat, out var c) ? LimitInfluences(m, c) : m).ToList();
        }

        // 5. a skinning matrix for every bone a kept part uses
        foreach (var (m, i) in parts.Select((m, i) => (m, i)))
        {
            if (!plan.Included(plan.Fitted.Meshes[i])) continue;
            for (int k = 0; k < m.BoneIndices.Length && k < m.Weights.Length; k++)
                if (m.Weights[k] > 0 && m.BoneIndices[k] >= 0 && m.BoneIndices[k] < merge.Bones.Count && m.BoneIndices[k] < merge.TargetBoneCount)
                    merge.ExtraSmooth.Add(merge.Bones[m.BoneIndices[k]].Name);
        }

        var built = new BuiltModel
        {
            Plan = plan, Merge = merge, Skeleton = merge.ToPreview(plan.TargetName), Parts = parts, GameWeights = gameWeights,
            _clothBytes = cloth, _madeFrom = her, Hair = hair,
        };
        built.Notes.AddRange(notes); built.Warnings.AddRange(warnings);
        return built;
    }

    /// The preview model: the parts on the built skeleton, with the resolved materials (and left-out parts empty).
    public PreviewModel Preview(int generation = 0) =>
        FittedPreview.Build(Plan.Fitted, Skeleton, Plan.TargetName, generation, Plan.Materials, Plan.Included, Parts);

    /// The target's file with the built skeleton written into it: the template the writer builds on.
    public byte[] WriteTemplate(out SkeletonWriter.Report report) => SkeletonWriter.Apply(Plan.TemplatePlain, Merge, out report);

    /// Her cloth file rewritten for the built skeleton and its place in the mod; null without cloth physics.
    public (byte[] Bphcl, string RomfsPath, List<string> Warnings, int Renamed)? WriteCloth()
    {
        if (Hair != null) return (Hair.Write(Merge), Hair.RomfsPath, [], 0);
        if (_clothBytes == null || _madeFrom == null) return null;
        var r = ClothTransplant.Rewrite(_clothBytes, Merge, _madeFrom);
        return (r.Bphcl, ClothTransplant.RomfsPath(Plan.RomfsPath), r.Warnings, r.Renamed.Count);
    }

    /// The target's actor pack with her cloth settings (which meshes simulate, how), so the game runs her cloth file;
    /// null without cloth physics or when a pack can't be found (<paramref name="why"/> says which).
    public ClothPack.Result? WriteClothPack(Studio studio, out string? why)
    {
        why = null;
        if (_clothBytes == null || Plan.MadeFrom == null) return null;
        var meshes = new ClothFile(_clothBytes).Meshes.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        return ClothPack.Rewrite(studio, Plan.RomfsPath, Plan.MadeFrom, Merge, meshes, out why);
    }

    // ------------------------------------------------------------------ steps

    static readonly ConcurrentDictionary<string, PreviewModel?> HoodCache = new(StringComparer.OrdinalIgnoreCase);

    /// <see cref="HeadGearSeat"/> on the built joints: Head_2 and every bone under it moved by the seat (the vertices
    /// don't move: the import's head follows Head). Returns the note, or null when nothing was looked at.
    static string? SeatHeadGear(Studio studio, ImportPlan plan, Dictionary<string, System.Numerics.Vector3> joints)
    {
        var t = plan.Target;
        int h2 = t.Bone(HeadGearSeat.Bone), head = t.Bone("Head");
        if (!HeadGearSeat.On || h2 < 0 || head < 0) return null;
        bool Under(int b, int a) { for (int n = 0; b >= 0 && b < t.Bones.Count && n < 512; b = t.Bones[b].Parent, n++) if (b == a) return true; return false; }
        const int K = MeshData.MaxInfluences;
        var pts = new List<System.Numerics.Vector3>();
        foreach (var m in plan.Fitted.Meshes.Where(plan.Included))
            for (int v = 0; v < m.VertexCount; v++)
            {
                int best = -1; float bw = 0;
                for (int k = 0; k < K && v * K + k < m.Weights.Length; k++) if (m.Weights[v * K + k] > bw) { bw = m.Weights[v * K + k]; best = m.BoneIndices[v * K + k]; }
                if (best >= 0 && Under(best, head)) pts.Add(m.Positions[v]);
            }
        var w = t.Bones[h2].BindWorld;
        if (joints.TryGetValue(HeadGearSeat.Bone, out var at)) w.Translation = at;
        var hood = HoodCache.GetOrAdd(studio.DumpKey, _ =>
        {
            try { return studio.Vanilla?.Read(HeadGearSeat.HoodModel) is { } raw ? PreviewModelLoader.Load(studio.Game.Decompress(raw, HeadGearSeat.HoodModel), "Armor_Child_Mask_Bunny") : null; }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException) { return null; }
        });
        var seat = HeadGearSeat.For(pts, w, t, hood, out var why);
        if (seat == null) return why == null ? null : "head gear: " + why;
        // only what is worn moves: the face hangs from Head_2 too, and its lids, eyes and jaw turn about where they are on the
        // import's own face (moved along, one sat 7 cm above its eyes)
        int face = t.Bone("Face_Root");
        for (int b = 0; b < t.Bones.Count; b++)
            if (Under(b, h2) && (face < 0 || !Under(b, face))) joints[t.Bones[b].Name] = joints.GetValueOrDefault(t.Bones[b].Name, t.Bones[b].BindWorld.Translation) + seat.Move;
        return seat.Note;
    }

    sealed record MadeFromClothData(byte[] Bytes, ClothFile File, PreviewModel Model);
    static readonly ConcurrentDictionary<string, MadeFromClothData?> ClothCache = new(StringComparer.OrdinalIgnoreCase);

    static string Name(string romfs) => ClothTransplant.ModelName(romfs);

    /// The made-from character's cloth file and model (read once per character); null when she has no cloth file.
    static MadeFromClothData? MadeFromCloth(Studio studio, string madeFrom) => ClothCache.GetOrAdd(madeFrom, mf =>
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        string path = ClothTransplant.RomfsPath(mf);
        if (van.Read(path) is not { } raw) return null;
        var bytes = studio.Game.Decompress(raw, path);
        var herRaw = van.Read(mf) ?? throw new FileNotFoundException($"{mf} isn't in the game dump.");
        var model = PreviewModelLoader.Load(studio.Game.Decompress(herRaw, mf), Name(mf));
        return new MadeFromClothData(bytes, new ClothFile(bytes), model);
    });

    /// Step 4: every vertex her file weights to one of her cloth bones gets that merged bone, the rest of its weight
    /// staying on the bones the fit chose. Parts without such vertices are returned as they are.
    static List<MeshData> Reweight(IReadOnlyList<MeshData> fitted, SourceModel source, SkeletonMerge merge, out int verticesMoved)
    {
        const int K = MeshData.MaxInfluences;
        var toAdded = source.Bones.Select(b => merge.FromMadeFrom.TryGetValue(b.Name, out int i) && i >= merge.TargetBoneCount ? i : -1).ToArray();
        verticesMoved = 0;
        var result = new List<MeshData>(fitted.Count);
        foreach (var fm in fitted)
        {
            var sm = source.Meshes.FirstOrDefault(m => m.Name == fm.Name && m.VertexCount == fm.VertexCount && m.BoneIndices.Length == m.VertexCount * K);
            if (sm == null || fm.BoneIndices.Length != fm.VertexCount * K) { result.Add(fm); continue; }
            int[]? bi = null; float[]? bw = null;
            var mix = new Dictionary<int, float>();
            for (int v = 0; v < fm.VertexCount; v++)
            {
                mix.Clear();
                float added = 0;
                for (int k = 0; k < K; k++)
                {
                    float w = sm.Weights[v * K + k]; int b = sm.BoneIndices[v * K + k];
                    if (w <= 0 || b < 0 || b >= toAdded.Length || toAdded[b] < 0) continue;
                    mix[toAdded[b]] = mix.GetValueOrDefault(toAdded[b]) + w;
                    added += w;
                }
                if (added <= 0) continue;
                added = Math.Min(added, 1);
                for (int k = 0; k < K; k++)
                {
                    float w = fm.Weights[v * K + k];
                    if (w <= 0) continue;
                    int b = fm.BoneIndices[v * K + k];
                    mix[b] = mix.GetValueOrDefault(b) + w * (1 - added);
                }
                var top = mix.Where(x => x.Value > 1e-4f).OrderByDescending(x => x.Value).Take(K).ToList();
                float sum = top.Sum(x => x.Value);
                if (sum <= 0) continue;
                bi ??= (int[])fm.BoneIndices.Clone(); bw ??= (float[])fm.Weights.Clone();
                for (int k = 0; k < K; k++) { bi[v * K + k] = k < top.Count ? top[k].Key : 0; bw[v * K + k] = k < top.Count ? top[k].Value / sum : 0; }
                verticesMoved++;
            }
            result.Add(bi == null ? fm : WithWeights(fm, bi, bw!));
        }
        return result;
    }

    /// Step 4 without cloth, when asked: each vertex takes the weights of a nearby vertex of the target's game model -
    /// the nearest one (same-named game mesh first, within 6 cm) that follows the same body part as the fit put the
    /// vertex on. Physics bones count as the body bone they hang from, so hair keeps its hair bones, but an arm vertex
    /// never takes the weights of hair hanging beside the arm (Malon's high-poly arms took her side hair's Ph_ bones:
    /// in game the hair physics swung them and the arms stretched into spikes). Without such a vertex the fitted
    /// weights stay. A game vertex mostly on a cloth chain the part doesn't have (a skirt, belt, sleeve or boot flap:
    /// bones the game's cloth simulation moves) is passed over while another lies within reach: an N64 thigh in
    /// trousers took Link's tunic-skirt weights, folded onto Waist, on half its vertices and flattened walking.
    /// <paramref name="stats"/>: (copied, kept because nothing matched).
    internal static MeshData GameWeightsFor(MeshData m, List<BfresBuilder.ShapeMesh> tpl, PreviewModel skel, string? borrowed, BodyDonor? donor, ref (int Copied, int Kept, int Folded, int Donor) stats)
    {
        const int K = MeshData.MaxInfluences;
        const float Cell = 0.02f, Reach = 0.06f;
        string baseName = m.Name.Split("__")[0];
        // body skin takes weights from the game's skin only (never from the dress, bandana or necklace over it), and
        // where the game model has no skin (hidden under clothes) from the donor body
        bool skin = (borrowed ?? m.Name).Contains("Skin", StringComparison.OrdinalIgnoreCase);
        static bool SkinLike(string material) => material.Contains("Skin", StringComparison.OrdinalIgnoreCase) || material.Contains("Face", StringComparison.OrdinalIgnoreCase);
        var meshes = tpl.Where(t => t.Mesh.Lods.Count > 0 && (!skin || SkinLike(t.Material))).Select(t => t.Mesh.Mesh).ToList();
        var same = tpl.FirstOrDefault(t => t.Name == m.Name)?.Mesh.Mesh ?? tpl.FirstOrDefault(t => t.Name.Split("__")[0] == baseName)?.Mesh.Mesh;
        var bi = new int[m.VertexCount * K]; var bw = new float[m.VertexCount * K];
        bool hasFit = m.BoneIndices.Length == bi.Length;
        if (hasFit) { Array.Copy(m.BoneIndices, bi, bi.Length); Array.Copy(m.Weights, bw, bw.Length); }

        // body bone of every bone: itself, or for a physics bone the first ancestor that isn't one
        int nb = skel.Bones.Count;
        var body = new int[nb];
        for (int b = 0; b < nb; b++)
        {
            int c = b;
            while (c >= 0 && skel.Bones[c].Name.StartsWith("Ph_", StringComparison.Ordinal)) c = skel.Bones[c].Parent;
            body[b] = c < 0 ? b : c;
        }
        int Parent(int b) => b >= 0 && b < nb ? skel.Bones[b].Parent : -1;

        // the physics bones this part may follow: those its own game part(s) use - same name, same object, or the
        // game material it borrows (Malon's body skin "Eyelid_Up__Mt_Face_1" borrows Mt_Skin: Skin_Body's arm and
        // wrist helpers, not the bandana tail, necklace or skirt bones hanging over it)
        var ownPhysics = new HashSet<int>();
        foreach (var t in tpl.Where(t => t.Mesh.Lods.Count > 0 && (t.Name == m.Name || t.Name.Split("__")[0] == baseName || (borrowed != null && t.Material == borrowed))))
        {
            var om = t.Mesh.Mesh;
            for (int k = 0; k < om.BoneIndices.Length && k < om.Weights.Length; k++)
                if (om.Weights[k] > 0.05f && om.BoneIndices[k] is int b && b >= 0 && b < nb && body[b] != b) ownPhysics.Add(b);
        }
        int folded = 0;
        // cloth chains: physics bones in a chain (a skirt, belt, sleeve, boot flap: a Ph_ bone under or over another),
        // which the game's cloth simulation swings; single helpers (Ph_Knee, Ph_Wrist_Assist) follow their body bone
        var chain = new bool[nb];
        for (int b = 0; b < nb; b++)
            if (body[b] != b && (Parent(b) is int pb && pb >= 0 && body[pb] != pb)) { chain[b] = true; chain[pb] = true; }
        float ForeignCloth(int[] bones, float[] weights, int gv)
        {
            float c = 0, total = 0;
            for (int k = 0; k < K; k++)
            {
                float w = weights[gv * K + k]; int b = bones[gv * K + k];
                if (w <= 0 || b < 0 || b >= nb) continue;
                total += w;
                if (chain[b] && !ownPhysics.Contains(b)) c += w;
            }
            return total > 0 ? c / total : 0;
        }

        // grid of every game vertex
        var grid = new Dictionary<(int, int, int), List<(MeshData Mesh, int V)>>();
        (int, int, int) Key(System.Numerics.Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));
        foreach (var gm in meshes)
            for (int v = 0; v < gm.VertexCount; v++)
            {
                var k = Key(gm.Positions[v]);
                if (!grid.TryGetValue(k, out var l)) grid[k] = l = [];
                l.Add((gm, v));
            }

        var donorGrid = new Dictionary<(int, int, int), List<int>>();
        if (skin && donor != null)
            for (int dv = 0; dv < donor.Positions.Length; dv++)
            {
                var dk = Key(donor.Positions[dv]);
                if (!donorGrid.TryGetValue(dk, out var dl)) donorGrid[dk] = dl = [];
                dl.Add(dv);
            }

        var fitBody = new Dictionary<int, float>();
        var cand = new List<(float D, MeshData Mesh, int V)>();
        for (int v = 0; v < m.VertexCount; v++)
        {
            var p = m.Positions[v];
            fitBody.Clear();
            if (hasFit)
                for (int k = 0; k < K; k++)
                    if (m.Weights[v * K + k] > 0 && m.BoneIndices[v * K + k] is int b && b >= 0 && b < nb)
                        fitBody[body[b]] = fitBody.GetValueOrDefault(body[b]) + m.Weights[v * K + k];

            cand.Clear();
            var (cx, cy, cz) = Key(p);
            int r = (int)MathF.Ceiling(Reach / Cell);
            for (int x = -r; x <= r; x++) for (int y = -r; y <= r; y++) for (int z = -r; z <= r; z++)
                if (grid.TryGetValue((cx + x, cy + y, cz + z), out var l))
                    foreach (var (gm, gv) in l)
                    {
                        float d = System.Numerics.Vector3.Distance(gm.Positions[gv], p);
                        // the same-named game mesh is preferred: its vertices count as 1 cm closer
                        if (d <= Reach) cand.Add((ReferenceEquals(gm, same) ? d - 0.01f : d, gm, gv));
                    }
            cand.Sort((a, b) => a.D.CompareTo(b.D));
            bool done = false;
            // first pass: never a game vertex mostly on another part's cloth chain; second: any (as before)
            for (int pass = 0; pass < 2 && !done; pass++)
            foreach (var (_, gm, gv) in cand)
            {
                if (fitBody.Count > 0 && Agreement(gm.BoneIndices, gm.Weights, gv) < 0.5f) continue;
                if (pass == 0 && ForeignCloth(gm.BoneIndices, gm.Weights, gv) > 0.5f) continue;
                Array.Copy(gm.BoneIndices, gv * K, bi, v * K, K);
                Array.Copy(gm.Weights, gv * K, bw, v * K, K);
                // physics bones of other parts (bandana tail, necklace, skirt) go to the body bone they hang from
                for (int k = 0; k < K; k++)
                {
                    int b = bi[v * K + k];
                    if (bw[v * K + k] <= 0 || b < 0 || b >= nb || body[b] == b || ownPhysics.Contains(b)) continue;
                    int to = body[b];
                    int j = Array.IndexOf(bi, to, v * K, k);   // already listed: add the weight there
                    if (j >= 0 && bw[j] > 0) { bw[j] += bw[v * K + k]; bw[v * K + k] = 0; bi[v * K + k] = 0; folded++; }
                    else { bi[v * K + k] = to; folded++; }
                }
                done = true;
                break;
            }
            if (!done && skin && donor != null)
            {
                // the donor body: nearest donor vertex within reach on the same body part
                int best = -1; float bestD = Reach;
                for (int x = -r; x <= r; x++) for (int y = -r; y <= r; y++) for (int z = -r; z <= r; z++)
                    if (donorGrid.TryGetValue((cx + x, cy + y, cz + z), out var dl))
                        foreach (int dv in dl)
                        {
                            float d = System.Numerics.Vector3.Distance(donor.Positions[dv], p);
                            if (d >= bestD || (fitBody.Count > 0 && Agreement(donor.Bones, donor.Weights, dv) < 0.5f)) continue;
                            best = dv; bestD = d;
                        }
                if (best >= 0)
                {
                    Array.Copy(donor.Bones, best * K, bi, v * K, K);
                    Array.Copy(donor.Weights, best * K, bw, v * K, K);
                    stats.Donor++;
                    done = true;
                }
            }
            if (done) stats.Copied++; else stats.Kept++;
        }
        stats.Folded += folded;
        return WithWeights(m, bi, bw);

        // how much of the game vertex's weight is on the body bones the fit chose (a parent or child of one counts 0.7)
        float Agreement(int[] bones, float[] weights, int gv)
        {
            float a = 0, total = 0;
            for (int k = 0; k < K; k++)
            {
                float w = weights[gv * K + k]; int b = bones[gv * K + k];
                if (w <= 0 || b < 0 || b >= nb) continue;
                total += w;
                int g = body[b];
                if (fitBody.ContainsKey(g)) a += w;
                else if (fitBody.ContainsKey(Parent(g)) || fitBody.Keys.Any(f => Parent(f) == g)) a += 0.7f * w;
            }
            return total > 0 ? a / total : 0;
        }
    }

    /// A part with each vertex's weights cut to the count the game draws its material with (<see cref="BfresBuilder.SkinCountFor"/>):
    /// the strongest ones kept and renormalised, as the writer does. A part already within it is returned as it is.
    static MeshData LimitInfluences(MeshData m, IReadOnlyList<int> skinCounts)
    {
        const int K = MeshData.MaxInfluences;
        if (m.BoneIndices.Length != m.VertexCount * K || m.Weights.Length != m.VertexCount * K) return m;
        int most = 0;
        for (int v = 0; v < m.VertexCount; v++) most = Math.Max(most, Enumerable.Range(0, K).Count(k => m.Weights[v * K + k] > 0));
        if (most < 2) return m;                                   // rigid or single-bone: not smooth skinning
        int pick = BfresBuilder.SkinCountFor(skinCounts, most);
        if (pick >= most) return m;
        var bi = (int[])m.BoneIndices.Clone(); var bw = (float[])m.Weights.Clone();
        for (int v = 0; v < m.VertexCount; v++)
        {
            var used = Enumerable.Range(0, K).Where(k => bw[v * K + k] > 0).ToList();
            if (used.Count <= pick) continue;
            var keep = used.OrderByDescending(k => bw[v * K + k]).Take(pick).ToHashSet();
            float sum = keep.Sum(k => bw[v * K + k]);
            for (int k = 0; k < K; k++) bw[v * K + k] = keep.Contains(k) ? (sum > 0 ? bw[v * K + k] / sum : 1f / pick) : 0;
        }
        return WithWeights(m, bi, bw);
    }

    /// The bones an N64 model's head and hands stay rigid on: Head and both wrists, with everything under them (face rig,
    /// hair, fingers), as one piece each.
    internal static bool[] RigidN64Bones(PreviewModel skel)
    {
        var r = new bool[skel.Bones.Count];
        var roots = new[] { "Head", "Wrist_L", "Wrist_R" }.Select(skel.Bone).Where(b => b >= 0).ToHashSet();
        for (int b = 0; b < r.Length; b++)
        {
            int p = skel.Bones[b].Parent;
            r[b] = roots.Contains(b) || (p >= 0 && p < b && r[p]);
        }
        return r;
    }

    /// The joints placed by choice (corrections and hand moves): joint helpers seat around them and never move them.
    static IReadOnlyDictionary<string, System.Numerics.Vector3> Placed(ImportPlan plan)
    {
        if (plan.HandJoints.Count == 0) return plan.JointOverrides;
        var d = new Dictionary<string, System.Numerics.Vector3>(plan.JointOverrides, StringComparer.Ordinal);
        foreach (var (k, v) in plan.HandJoints) d[k] = v;
        return d;
    }

    internal static MeshData WithWeightsOf(MeshData fm, int[] bi, float[] bw) => WithWeights(fm, bi, bw);

    internal static MeshData WithWeights(MeshData fm, int[] bi, float[] bw)
    {
        var c = new MeshData
        {
            Name = fm.Name, Material = fm.Material, Positions = fm.Positions, Normals = fm.Normals, Tangents = fm.Tangents, Uv0 = fm.Uv0, Uv1 = fm.Uv1,
            Colors = fm.Colors, Indices = fm.Indices, BoneIndices = bi, Weights = bw,
        };
        foreach (var (k, v) in fm.Extra) c.Extra[k] = v;
        foreach (var (k, v) in fm.Origins) c.Origins[k] = v;
        return c;
    }
}
