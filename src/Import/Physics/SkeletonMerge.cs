using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Physics;

/// The skeleton a swap writes: the target character's whole skeleton (same bones, same order, so its animations,
/// equipment attach bones and every existing bone index stay valid) at the joint positions the build uses, plus the
/// made-from character's physics bones (the Ph_* skirt/hair/ribbon chains her cloth file drives), appended after the
/// target's bones and parented to the matching target body bones.
///
/// Rules:
///  * Target bones keep their rotations and scales (the animations are authored in those frames); only their local
///    translations change, so that each joint sits at its build position (made-from joints or overrides). Bones with
///    no build position follow their parent, the same as <c>SwapCheck.BuildJoints</c>/<c>WithJoints</c>.
///  * Added bones keep the made-from character's MODEL-SPACE bind transform exactly (her cloth file's skinning data
///    and her mesh assume it); their local transform is re-expressed against the merged parent.
///  * A cloth bone is added when it is a Ph_* bone (always the made-from character's own: same-named target Ph_
///    bones belong to the target's old cloth) or when the target has no bone of that name; descendants of added
///    bones come along. Other cloth bones (Spine_1, Head, Hair_Root, ...) are the target's bones of the same name.
///  * An added bone whose name the target already uses gets a new name (<c>Name_MF</c>); <see cref="ClothName"/> gives
///    the name the rewritten cloth file must use.
public sealed class SkeletonMerge
{
    public sealed class Bone
    {
        public required string Name { get; init; }
        public required int Parent { get; init; }
        public required Vector3 Scale { get; init; }
        public required Quaternion Rotation { get; init; }
        public required Vector3 Translation { get; init; }
        public required Matrix4x4 BindWorld { get; init; }
        public bool Visible { get; init; } = true;
        /// True for bones appended after the target's skeleton.
        public bool Added { get; init; }
        /// The made-from character's bone this one was taken from (added bones), or that has the same name.
        public string? MadeFromName { get; init; }
        /// Added bones only: give the bone a smooth skinning matrix (vertices are weighted to it).
        public bool Smooth { get; init; }
        /// Laid somewhere new on purpose (<see cref="Placed"/>): the writer writes its turn too. A target bone without
        /// this keeps the file's own turn, whatever <see cref="Rotation"/> says (a swap leaves placeholders there).
        public bool Turned { get; init; }
    }

    public required IReadOnlyList<Bone> Bones { get; init; }
    public required int TargetBoneCount { get; init; }
    /// Made-from bone name -> merged bone index (every made-from bone that has a counterpart: added or same name).
    public required IReadOnlyDictionary<string, int> FromMadeFrom { get; init; }
    /// Made-from bone name -> new name, for added bones whose name the target already used.
    public required IReadOnlyDictionary<string, string> Renamed { get; init; }
    /// Made-from height / target height (mesh bounds, else head joint height).
    public float SizeRatio { get; init; } = 1;
    public List<string> Notes { get; } = [];
    /// Target bones the new meshes are weighted to that need a smooth skinning matrix of their own (Hair_Root, Head:
    /// Link's file has none for them, so their weights would otherwise move to another bone and miss its animation).
    /// The writer adds one for each that has none.
    public HashSet<string> ExtraSmooth { get; } = new(StringComparer.Ordinal);

    public IEnumerable<Bone> AddedBones => Bones.Skip(TargetBoneCount);
    public int Index(string mergedName) { for (int i = 0; i < Bones.Count; i++) if (Bones[i].Name == mergedName) return i; return -1; }

    /// The same skeleton with the named bones at new model-space binds; the bones under them that aren't named come along.
    public SkeletonMerge Placed(IReadOnlyDictionary<string, Matrix4x4> binds)
    {
        var bones = new List<Bone>(); var changed = new HashSet<int>();
        for (int i = 0; i < Bones.Count; i++)
        {
            var b = Bones[i]; bool named = binds.TryGetValue(b.Name, out var w);
            if (!named && !changed.Contains(b.Parent)) { bones.Add(b); continue; }
            var up = b.Parent >= 0 ? bones[b.Parent].BindWorld : Matrix4x4.Identity;
            var (s, r, t) = (b.Scale, b.Rotation, b.Translation);
            if (named) Decompose(Matrix4x4.Invert(up, out var iu) ? w * iu : w, out s, out r, out t);
            else w = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t) * up;
            changed.Add(i);
            bones.Add(new() { Name = b.Name, Parent = b.Parent, Scale = s, Rotation = r, Translation = t, BindWorld = w, Visible = b.Visible, Added = b.Added, MadeFromName = b.MadeFromName, Smooth = b.Smooth, Turned = named || b.Turned });
        }
        var res = new SkeletonMerge { Bones = bones, TargetBoneCount = TargetBoneCount, FromMadeFrom = FromMadeFrom, Renamed = Renamed, SizeRatio = SizeRatio };
        res.Notes.AddRange(Notes); res.ExtraSmooth.UnionWith(ExtraSmooth);
        return res;
    }

    /// The merged name of a made-from bone (as the rewritten cloth file names it); null when it has no counterpart.
    public string? ClothName(string madeFromBone) => FromMadeFrom.TryGetValue(madeFromBone, out int i) ? Bones[i].Name : null;

    /// Merged bone index for a made-from bone index (-1 when none), for re-targeting the made-from mesh's weights.
    public int[] MadeFromToMerged(PreviewModel madeFrom) =>
        madeFrom.Bones.Select(b => FromMadeFrom.TryGetValue(b.Name, out int i) ? i : -1).ToArray();

    /// The merged skeleton as a preview model (no meshes unless given), e.g. for FittedPreview/SwapCheck.
    public PreviewModel ToPreview(string name = "merged", PreviewModel? meshesFrom = null)
    {
        var pm = new PreviewModel { Name = name };
        foreach (var b in Bones)
        {
            pm.Bones.Add(new PreviewBone
            {
                Name = b.Name, Parent = b.Parent, Scale = b.Scale, Rotation = b.Rotation, Translation = b.Translation, Visible = b.Visible,
                BindWorld = b.BindWorld, InverseBind = Matrix4x4.Invert(b.BindWorld, out var inv) ? inv : Matrix4x4.Identity,
            });
            pm.BoneIndex.TryAdd(b.Name, pm.Bones.Count - 1);
        }
        if (meshesFrom != null) { pm.Meshes.AddRange(meshesFrom.Meshes); pm.Materials.AddRange(meshesFrom.Materials); }
        return pm;
    }

    public const string RenameSuffix = "_MF";

    /// Plans the merged skeleton.
    /// <param name="target">the target character's game model (its skeleton is kept)</param>
    /// <param name="madeFrom">the made-from character's game model</param>
    /// <param name="jointOverrides">model-space joint positions by target bone name, applied on top (ImportPlan.JointOverrides);
    /// passing SwapCheck.BuildJoints(plan) here with <paramref name="useMadeFromJoints"/> false reproduces the preview's joints exactly</param>
    /// <param name="useMadeFromJoints">put every target joint that has a same-named made-from bone at her position (swaps keep her size)</param>
    /// <param name="clothBones">every bone the made-from cloth file uses (<see cref="ClothFile.BoneNames"/>); null = all her Ph_* bones</param>
    /// <param name="smoothBones">added bones that get a smooth skinning matrix; null = those her meshes are weighted to</param>
    public static SkeletonMerge Plan(PreviewModel target, PreviewModel madeFrom, IReadOnlyDictionary<string, Vector3>? jointOverrides, bool useMadeFromJoints,
                                     IEnumerable<string>? clothBones = null, ISet<string>? smoothBones = null)
    {
        int nt = target.Bones.Count;
        // ---- 1. joint positions (SwapCheck.BuildJoints semantics with name matching)
        var joints = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        if (useMadeFromJoints)
        {
            var w = new Matrix4x4[nt];
            for (int i = 0; i < nt; i++)
            {
                var b = target.Bones[i];
                int m = madeFrom.Bone(b.Name);
                var pos = m >= 0 ? madeFrom.Bones[m].BindWorld.Translation : b.Parent >= 0 ? Vector3.Transform(b.Translation, w[b.Parent]) : b.BindWorld.Translation;
                w[i] = b.BindWorld; w[i].Translation = pos;
                if (Vector3.DistanceSquared(pos, b.BindWorld.Translation) > 1e-10f) joints[b.Name] = pos;
            }
        }
        if (jointOverrides != null) foreach (var (k, v) in jointOverrides) joints[k] = v;

        var bones = new List<Bone>();
        var world = new List<Matrix4x4>();
        var fromMadeFrom = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < nt; i++)
        {
            var b = target.Bones[i];
            var pos = joints.TryGetValue(b.Name, out var j) ? j : b.BindWorld.Translation;
            var t = pos;
            if (b.Parent >= 0 && Matrix4x4.Invert(world[b.Parent], out var ip)) t = Vector3.Transform(pos, ip);
            var local = PreviewModel.Local(b.Scale, b.Rotation, t);
            var wm = b.Parent >= 0 ? local * world[b.Parent] : local;
            world.Add(wm);
            bool hasMade = madeFrom.Bone(b.Name) >= 0;
            bones.Add(new Bone { Name = b.Name, Parent = b.Parent, Scale = b.Scale, Rotation = b.Rotation, Translation = t, BindWorld = wm, Visible = b.Visible, MadeFromName = hasMade ? b.Name : null });
            if (hasMade && !IsPhysics(b.Name)) fromMadeFrom[b.Name] = i;
        }

        // ---- 2. which made-from bones are added
        var cloth = clothBones != null ? new HashSet<string>(clothBones, StringComparer.Ordinal)
                                       : new HashSet<string>(madeFrom.Bones.Where(b => IsPhysics(b.Name)).Select(b => b.Name), StringComparer.Ordinal);
        int nm = madeFrom.Bones.Count;
        var add = new bool[nm];
        for (int i = 0; i < nm; i++)
        {
            var b = madeFrom.Bones[i];
            bool parentAdded = b.Parent >= 0 && add[b.Parent];
            if (cloth.Contains(b.Name) && (IsPhysics(b.Name) || target.Bone(b.Name) < 0)) add[i] = true;
            else if (parentAdded && target.Bone(b.Name) < 0) add[i] = true;          // tips of added chains
            else if (parentAdded && IsPhysics(b.Name)) add[i] = true;
        }
        // ancestors of added bones that the target lacks (a cloth bone parented under a bone only she has)
        for (int i = nm - 1; i >= 0; i--)
            if (add[i]) for (int p = madeFrom.Bones[i].Parent; p >= 0 && !add[p] && target.Bone(madeFrom.Bones[p].Name) < 0; p = madeFrom.Bones[p].Parent) add[p] = true;

        // smooth matrices: bones her meshes are weighted to
        var weighted = smoothBones ?? MeshBones(madeFrom);

        // ---- 3. append them (her order keeps parents first)
        var taken = new HashSet<string>(target.Bones.Select(b => b.Name), StringComparer.Ordinal);
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < nm; i++)
        {
            if (!add[i]) continue;
            var mb = madeFrom.Bones[i];
            string name = mb.Name;
            if (taken.Contains(name))
            {
                name = mb.Name + RenameSuffix;
                for (int k = 2; taken.Contains(name) || madeFrom.Bone(name) >= 0; k++) name = $"{mb.Name}{RenameSuffix}{k}";
                renamed[mb.Name] = name;
            }
            taken.Add(name);
            // parent: her parent's merged bone (added, or the target's same-named bone), else the nearest ancestor that has one
            int parent = -1;
            for (int p = mb.Parent; p >= 0 && parent < 0; p = madeFrom.Bones[p].Parent)
                if (fromMadeFrom.TryGetValue(madeFrom.Bones[p].Name, out int mp)) parent = mp;
                else if (!IsPhysics(madeFrom.Bones[p].Name) && target.Bone(madeFrom.Bones[p].Name) is int tp and >= 0) parent = tp;
            if (parent < 0) parent = 0;
            var w = mb.BindWorld;
            var local = Matrix4x4.Invert(world[parent], out var ipw) ? w * ipw : w;
            Decompose(local, out var s, out var r, out var t);
            bones.Add(new Bone
            {
                Name = name, Parent = parent, Scale = s, Rotation = r, Translation = t, BindWorld = w, Visible = mb.Visible,
                Added = true, MadeFromName = mb.Name, Smooth = weighted.Contains(mb.Name),
            });
            world.Add(w);
            fromMadeFrom[mb.Name] = bones.Count - 1;
        }

        // her bones that weren't added but the target has by name (helper Ph_ bones such as Ph_Pred_Ankle_L) map to the target's
        foreach (var mb in madeFrom.Bones)
            if (!fromMadeFrom.ContainsKey(mb.Name) && target.Bone(mb.Name) is int ti and >= 0) fromMadeFrom[mb.Name] = ti;

        var merge = new SkeletonMerge { Bones = bones, TargetBoneCount = nt, FromMadeFrom = fromMadeFrom, Renamed = renamed, SizeRatio = Ratio(target, madeFrom) };
        merge.Notes.Add($"kept the target's {nt} bones; added {bones.Count - nt} physics bones from {madeFrom.Name}" + (renamed.Count > 0 ? $" ({renamed.Count} renamed because the target already uses the name: {string.Join(", ", renamed.Take(4).Select(kv => $"{kv.Key}→{kv.Value}"))}{(renamed.Count > 4 ? "…" : "")})" : ""));
        merge.Notes.Add($"size: {madeFrom.Name} is x{merge.SizeRatio:0.000} the target's height (no physics scaling)");
        if (joints.Count > 0) merge.Notes.Add($"{joints.Count} joints moved ({(useMadeFromJoints ? "made-from positions" : "given positions")}{(jointOverrides?.Count > 0 ? $", {jointOverrides.Count} overrides" : "")})");
        return merge;
    }

    public static bool IsPhysics(string bone) => bone.StartsWith("Ph_", StringComparison.Ordinal);

    static HashSet<string> MeshBones(PreviewModel m)
    {
        var res = new HashSet<string>(StringComparer.Ordinal);
        foreach (var me in m.Meshes)
            for (int k = 0; k < me.Bones.Length && k < me.Weights.Length; k++)
                if (me.Weights[k] > 0 && me.Bones[k] >= 0 && me.Bones[k] < m.Bones.Count) res.Add(m.Bones[me.Bones[k]].Name);
        return res;
    }

    static float Ratio(PreviewModel target, PreviewModel madeFrom)
    {
        if (target.Meshes.Count > 0 && madeFrom.Meshes.Count > 0)
        {
            var (a0, a1) = madeFrom.Bounds(); var (b0, b1) = target.Bounds();
            if (b1.Y - b0.Y > 1e-4f) return (a1.Y - a0.Y) / (b1.Y - b0.Y);
        }
        int h1 = madeFrom.Bone("Head"), h2 = target.Bone("Head");
        if (h1 >= 0 && h2 >= 0 && target.Bones[h2].BindWorld.Translation.Y > 1e-4f) return madeFrom.Bones[h1].BindWorld.Translation.Y / target.Bones[h2].BindWorld.Translation.Y;
        return 1;
    }

    /// Scale, rotation and translation of a row-vector local matrix (S * R * T), with a normalised rotation.
    public static void Decompose(Matrix4x4 m, out Vector3 s, out Quaternion r, out Vector3 t)
    {
        if (!Matrix4x4.Decompose(m, out s, out r, out t))
        {
            t = m.Translation;
            s = new Vector3(new Vector3(m.M11, m.M12, m.M13).Length(), new Vector3(m.M21, m.M22, m.M23).Length(), new Vector3(m.M31, m.M32, m.M33).Length());
            var rm = Matrix4x4.Identity;
            if (s.X > 0) { rm.M11 = m.M11 / s.X; rm.M12 = m.M12 / s.X; rm.M13 = m.M13 / s.X; }
            if (s.Y > 0) { rm.M21 = m.M21 / s.Y; rm.M22 = m.M22 / s.Y; rm.M23 = m.M23 / s.Y; }
            if (s.Z > 0) { rm.M31 = m.M31 / s.Z; rm.M32 = m.M32 / s.Z; rm.M33 = m.M33 / s.Z; }
            r = Quaternion.CreateFromRotationMatrix(rm);
        }
        r = Quaternion.Normalize(r);
        // snap near-unit scales (bind poses are authored with scale 1)
        if (MathF.Abs(s.X - 1) < 1e-5f && MathF.Abs(s.Y - 1) < 1e-5f && MathF.Abs(s.Z - 1) < 1e-5f) s = Vector3.One;
    }
}
