using System.Buffers.Binary;
using System.Numerics;

namespace OotModStudio.Import.Physics;

/// Turns the made-from character's cloth file into the target's: the file goes to the target's cloth path
/// (<see cref="RomfsPath"/>; the game finds cloth by path, nothing inside names the model) and its bone references are
/// brought in line with the merged skeleton (<see cref="SkeletonMerge"/>):
///  * bone names: made-from physics bones renamed in the merged skeleton (name clash with the target) are renamed in
///    every cloth skeleton (new string items; the old ones stay unused);
///  * bind frames: every cloth bone whose merged bind transform differs from the made-from bind (the target's body
///    bones keep the target's rotations - e.g. A-pose arms against her T-pose arms - and joint overrides move joints)
///    gets its bone-relative data re-expressed with C = oldBind * inverse(newBind), so the simulation mesh, the
///    collidables and the driven bones stay exactly where they were in model space at bind pose:
///    hclObjectSpaceSkin*Operator.boneFromSkinMeshTransforms (x C), hclBoneSpaceSkin*Operator local positions/normals
///    (x C), hclSimClothData.collidableTransformMap.offsets (x C), hkSkeleton.referencePose (locals of the new binds).
/// The driven Ph_ bones keep her model-space binds in the merged skeleton, so the triangle-to-bone transforms of
/// hclSimpleMeshBoneDeformOperator need no change. Physics parameters are kept (the ±10% size filter makes scaling unnecessary).
public static class ClothTransplant
{
    public const string ClothSuffix = ".Nin_Ounce_NVN2.bphcl";

    /// "Model/Player_Child.Player_Child.bfres.zs" (or "Player_Child") -> "Phive/Cloth/Player_Child.Nin_Ounce_NVN2.bphcl".
    public static string RomfsPath(string modelRomfsPathOrName) => $"Phive/Cloth/{ModelName(modelRomfsPathOrName)}{ClothSuffix}";

    /// "Model/Player_Child.Player_Child.bfres.zs" -> "Player_Child".
    public static string ModelName(string modelRomfsPathOrName) => Path.GetFileName(modelRomfsPathOrName).Split('.')[0];

    public sealed class Result
    {
        public required byte[] Bphcl { get; init; }
        public List<string> Renamed { get; } = [];
        /// Cloth bones whose bind frame changed: name, rotation change (degrees), translation change (model units).
        public List<(string Bone, float Degrees, float Distance)> Reframed { get; } = [];
        public int MatricesPatched { get; set; }
        public int PositionsPatched { get; set; }
        public int PosesPatched { get; set; }
        public List<string> Warnings { get; } = [];
        public override string ToString() =>
            $"{Renamed.Count} bone names changed, {Reframed.Count} bones re-framed ({MatricesPatched} skin/collidable matrices, {PositionsPatched} bone-space positions, {PosesPatched} reference-pose entries)";
    }

    /// <param name="madeFromBphcl">the made-from character's Phive/Cloth file (plain)</param>
    /// <param name="merge">the merged skeleton the swap writes</param>
    /// <param name="madeFrom">the made-from character's game model (her bind pose, which her cloth file was made against)</param>
    /// <param name="tolerance">frame changes smaller than this (matrix elements) are left alone</param>
    /// <param name="meshes">which simulation meshes (and their cloth skeletons) to re-frame; null for all. Bone names are
    /// changed in every skeleton either way.</param>
    public static Result Rewrite(byte[] madeFromBphcl, SkeletonMerge merge, Preview.PreviewModel madeFrom, float tolerance = 1e-5f, Func<string, bool>? meshes = null)
    {
        var cloth = new ClothFile(madeFromBphcl);
        var t = cloth.Tag;
        var renamed = new List<string>();
        var warnings = new List<string>();
        var newItem = new Dictionary<string, int>(StringComparer.Ordinal);

        // ---- per cloth-skeleton bone: merged name, old and new bind
        var change = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);   // made-from name -> C (only when not identity)
        var newBind = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        var reframed = new List<(string, float, float)>();
        foreach (var name in cloth.BoneNames)
        {
            int mi = madeFrom.Bone(name);
            if (!merge.FromMadeFrom.TryGetValue(name, out int gi)) { warnings.Add($"cloth bone {name} has no bone in the merged skeleton; the game won't find it"); continue; }
            if (mi < 0) { warnings.Add($"cloth bone {name} isn't in {madeFrom.Name}'s model; its bind data is kept as is"); continue; }
            var oldW = madeFrom.Bones[mi].BindWorld; var nw = merge.Bones[gi].BindWorld;
            newBind[name] = nw;
            if (!Matrix4x4.Invert(nw, out var inw)) continue;
            var c = oldW * inw;
            if (!Near(c, Matrix4x4.Identity, tolerance))
            {
                change[name] = c;
                Matrix4x4.Decompose(oldW, out _, out var q1, out var t1); Matrix4x4.Decompose(nw, out _, out var q2, out var t2);
                reframed.Add((name, 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(q1, q2)), 0, 1)) * 180 / MathF.PI, Vector3.Distance(t1, t2)));
            }
        }

        int mats = 0, pos = 0, poses = 0;
        foreach (var s in cloth.Skeletons)
        {
            // ---- names
            foreach (var b in s.Bones)
            {
                string? nn = merge.ClothName(b.Name);
                if (nn == null || nn == b.Name) continue;
                if (!newItem.TryGetValue(nn, out int item)) newItem[nn] = item = t.AddString(nn, t.SlotItem(b.Record));
                t.SetSlotItem(b.Record, item);
                renamed.Add($"{s.Name}: {b.Name} → {nn}");
            }
            // ---- reference pose (locals of the merged binds), only where a bone or its parent changed
            if (s.Bones.All(b => !change.ContainsKey(b.Name))) continue;
            if (meshes != null && s.Name.StartsWith("cloth_skeleton_", StringComparison.Ordinal) && !meshes(s.Name["cloth_skeleton_".Length..])) continue;
            var oldWorld = cloth.PoseWorld(s);
            var w = new Matrix4x4[s.Bones.Count];
            for (int i = 0; i < w.Length; i++) w[i] = newBind.TryGetValue(s.Bones[i].Name, out var nb) ? nb : oldWorld[i];
            for (int i = 0; i < w.Length; i++)
            {
                var b = s.Bones[i];
                int p = b.Parent;
                if (!change.ContainsKey(b.Name) && !(p >= 0 && change.ContainsKey(s.Bones[p].Name))) continue;
                var local = p >= 0 && Matrix4x4.Invert(w[p], out var ip) ? w[i] * ip : w[i];
                SkeletonMerge.Decompose(local, out var sc, out var r, out var tr);
                float tw = cloth.F32(b.Pose + 12), sw = cloth.F32(b.Pose + 44);
                cloth.SetV4(b.Pose, new Vector4(tr, tw));
                cloth.SetV4(b.Pose + 16, new Vector4(r.X, r.Y, r.Z, r.W));
                cloth.SetV4(b.Pose + 32, new Vector4(sc, sw));
                poses++;
            }
        }

        // ---- bone-relative operator and collidable data
        foreach (var m in cloth.Meshes)
        {
            if (meshes != null && !meshes(m.Name)) continue;
            var sk = m.Skeleton;
            if (sk == null) { warnings.Add($"{m.Name} has no cloth skeleton; left as is"); continue; }
            Matrix4x4? C(int transform) => transform >= 0 && transform < sk.Bones.Count && change.TryGetValue(sk.Bones[transform].Name, out var c) ? c : null;
            foreach (var (oi, cls) in m.Operators)
            {
                var op = cloth.ItemObj(oi);
                if (cloth.Has(op, "boneFromSkinMeshTransforms") && cloth.Has(op, "transformSubset"))
                {
                    var (bf, nbf, _) = cloth.Arr(op, "boneFromSkinMeshTransforms");
                    var (sub, _, _) = cloth.Arr(op, "transformSubset");
                    for (int k = 0; k < nbf; k++)
                        if (C(U16(t, cloth.Elem(sub, k).Offset)) is { } c)
                        {
                            int at = cloth.Elem(bf, k).Offset;
                            cloth.SetMatrix(at, cloth.Matrix(at) * c); mats++;
                        }
                }
                if (cloth.Has(op, "boneSpaceDeformer"))
                    pos += BoneSpace(cloth, op, C, warnings, $"{m.Name}/{cls}");
                if (cls == "hclSimpleMeshBoneDeformOperator")
                {
                    var (pairs, npairs, ptype) = cloth.Arr(op, "triangleBonePairs");
                    var bfield = t.Field(ptype, "boneOffset")!.Value;
                    for (int p = 0; p < npairs; p++)
                        if (C(U16(t, cloth.Elem(pairs, p).Offset + bfield.Offset) / 64) != null)
                            warnings.Add($"{m.Name}: driven bone {sk.Bones[U16(t, cloth.Elem(pairs, p).Offset + bfield.Offset) / 64].Name} moved in the merged skeleton; it will sit where the cloth puts it");
                }
            }
            foreach (int sc in m.SimCloths)
            {
                var so = cloth.ItemObj(sc);
                if (!cloth.Has(so, "collidableTransformMap")) continue;
                var map = cloth.Sub(so, "collidableTransformMap");
                var (ti, nti, _) = cloth.Arr(map, "transformIndices");
                var (of, _, _) = cloth.Arr(map, "offsets");
                for (int k = 0; k < nti; k++)
                    if (C((int)BinaryPrimitives.ReadUInt32LittleEndian(t.Data.AsSpan(cloth.Elem(ti, k).Offset))) is { } c)
                    {
                        int at = cloth.Elem(of, k).Offset;
                        cloth.SetMatrix(at, cloth.Matrix(at) * c); mats++;
                    }
            }
        }

        var res = new Result { Bphcl = cloth.Write(), MatricesPatched = mats, PositionsPatched = pos, PosesPatched = poses };
        res.Renamed.AddRange(renamed);
        res.Reframed.AddRange(reframed);
        res.Warnings.AddRange(warnings.Distinct());
        return res;
    }

    /// Re-expresses hclBoneSpaceDeformer local positions (and normals/tangents, rotation only) of re-framed bones.
    /// Layout (checked on the vanilla files): entry blocks in the order four-, three-, two-, one-blend; an N-blend block
    /// lists 16/N vertices and 16 bone indices (into transformSubset) and owns one local block of 16 vectors, paired
    /// with the bone indices by position.
    static int BoneSpace(ClothFile cloth, ClothFile.Obj op, Func<int, Matrix4x4?> C, List<string> warnings, string where)
    {
        var t = cloth.Tag;
        var def = cloth.Sub(op, "boneSpaceDeformer");
        var (sub, nsub, _) = cloth.Arr(op, "transformSubset");
        var subset = Enumerable.Range(0, nsub).Select(k => (int)U16(t, cloth.Elem(sub, k).Offset)).ToArray();
        var lists = new[] { "localPs", "localPNs", "localPNTs", "localPNTBs" }.Where(n => cloth.Has(op, n)).Select(n => cloth.Arr(op, n)).Where(a => a.Count > 0).ToList();
        // entry blocks in processing order; each covers 16/N vertices with 16 bone indices and owns one local block of 16 vectors
        var blocks = new List<int>();   // DATA offset of each entry block's boneIndices
        foreach (var field in new[] { "fourBlendEntries", "threeBlendEntries", "twoBlendEntries", "oneBlendEntries" })
        {
            if (!cloth.Has(def, field)) continue;
            var (arr, n, et) = cloth.Arr(def, field);
            var bi = t.Field(et, "boneIndices");
            if (bi == null) continue;
            if ((t.Format(bi.Value.Type) >> 8) != 16) { warnings.Add($"{where}: {field} has {t.Format(bi.Value.Type) >> 8} bone indices per block (16 expected); its bind data is kept as is"); return 0; }
            for (int k = 0; k < n; k++) blocks.Add(cloth.Elem(arr, k).Offset + bi.Value.Offset);
        }
        if (blocks.Count == 0) return 0;
        if (lists.Count != 1 || lists[0].Count != blocks.Count)
        {
            warnings.Add($"{where}: bone-space layout not as expected ({blocks.Count} entry blocks, {string.Join("/", lists.Select(l => l.Count))} local blocks); its bind data is kept as is");
            return 0;
        }
        var (lp, _, lt) = lists[0];
        var vecFields = t.Types[lt]!.Members.Select(mb => (mb.Name, mb.Offset)).ToList();
        int patched = 0;
        for (int k = 0; k < blocks.Count; k++)
        {
            var blk = cloth.Elem(lp, k);
            for (int f = 0; f < 16; f++)
            {
                int bone = U16(t, blocks[k] + f * 2);
                if (bone >= subset.Length || C(subset[bone]) is not { } c) continue;
                foreach (var (name, off) in vecFields)
                {
                    int at = blk.Offset + off + f * 16;
                    var v = cloth.V4(at);
                    bool point = name.Contains("Position", StringComparison.OrdinalIgnoreCase);
                    var r = Vector4.Transform(new Vector4(v.X, v.Y, v.Z, point ? 1 : 0), c);
                    cloth.SetV4(at, new Vector4(r.X, r.Y, r.Z, v.W));
                }
                patched++;
            }
        }
        return patched;
    }

    static ushort U16(HavokTagFile t, int o) => BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(o));

    static bool Near(Matrix4x4 a, Matrix4x4 b, float tol)
    {
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) if (MathF.Abs(a[r, c] - b[r, c]) > tol) return false;
        return true;
    }
}
