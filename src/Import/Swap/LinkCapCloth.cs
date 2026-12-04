using System.Buffers.Binary;
using System.Numerics;
using OotModStudio.Import.Physics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// The physics half of "Wear the cap" off (<see cref="LinkCap"/>): the hair of the opening's Link keeps the simulation
/// it has there. A character has ONE cloth file, so the opening's hair simulations are put into a copy of the wearer's
/// own: those he has by name take the place of his, the rest are added. Everything else in his file stays as it is.
///
/// A copy is fitted to the wearer's head first: the bones by name, and every length (rest positions, links, ranges,
/// radii, collision shapes, bone offsets) by the one scale the hair itself is put on with, so each strand is the same
/// strand at his size and moves the same way. Havok files refer to objects by number, so a simulation is copied with
/// everything it reaches, its types matched by name.
internal static class LinkCapCloth
{
    /// A collidable copied from the opening keeps its name with this after it: the wearer has some of those names.
    const string CollidableSuffix = "_Op";

    public sealed record Merged(byte[] Bphcl, IReadOnlyList<string> Added, IReadOnlyList<string> Replaced, IReadOnlyList<string> Collidables);

    public static bool IsHair(string mesh) => mesh.Contains("Hair", StringComparison.Ordinal);

    /// The wearer's cloth file with the opening's hair simulations.
    /// <param name="merge">the wearer's skeleton with the hair bones (<see cref="LinkCapModel.HairBones"/>)</param>
    public static Merged PutHairIn(byte[] wearerBphcl, byte[] openingBphcl, PreviewModel wearer, PreviewModel opening, SkeletonMerge merge, LinkCapModel.Head head)
    {
        var src = new ClothFile(Fit(openingBphcl, wearer, opening, merge, head));
        var dst = new ClothFile(wearerBphcl);
        var copy = new Copier(src.Tag, dst.Tag);
        var added = new List<string>(); var replaced = new List<string>();
        var newData = new List<int>(); var newSkeletons = new List<int>();
        var container = dst.ItemObj(dst.Container);
        foreach (var m in src.Meshes.Where(m => IsHair(m.Name)))
        {
            if (m.Skeleton == null) throw new InvalidDataException($"{m.Name} has no bones.");
            int data = copy.Item(m.Item), skeleton = copy.Item(m.Skeleton.Item);
            if (dst.Meshes.FindIndex(x => x.Name == m.Name) is int at and >= 0 && dst.Meshes[at].Skeleton is { } old)
            {
                SetElement(dst, container, "clothDatas", dst.Meshes[at].Item, data);
                SetElement(dst, Animations(dst), "skeletons", old.Item, skeleton);
                replaced.Add(m.Name);
            }
            else { newData.Add(data); newSkeletons.Add(skeleton); added.Add(m.Name); }
        }
        // the collidables the copies reach, listed in the container like the wearer's own
        var cols = new List<(string From, string Name, int Item)>();
        foreach (var c in src.Collidables)
            if (copy.Done.TryGetValue(c.Item, out int item))
            {
                string name = c.Name + CollidableSuffix;
                int slot = dst.Tag.Items[item].Offset + dst.Fld(dst.ItemObj(item), "name").Offset;
                dst.Tag.SetSlotItem(slot, dst.Tag.AddString(name, dst.Tag.SlotItem(slot)));
                cols.Add((c.Name, name, item));
            }
        Append(dst, container, "clothDatas", newData);
        Append(dst, container, "collidables", cols.Select(c => c.Item).ToList());
        Append(dst, Animations(dst), "skeletons", newSkeletons);

        var tail = new LinkCapTail(dst.Phive.Tail);
        var srcTail = new LinkCapTail(src.Phive.Tail);
        foreach (var n in added) tail.Add(true, srcTail.Meshes.Objects.First(o => LinkCapTail.Name(o) == n), n);
        foreach (var c in cols) tail.Add(false, srcTail.Collidables.Objects.First(o => LinkCapTail.Name(o) == c.From), c.Name);
        return new Merged(WithTail(dst.Write(), tail.Write()), added, replaced, cols.Select(c => c.Name).ToList());
    }

    // ------------------------------------------------------------------ fitting

    /// The opening's cloth file with its hair simulations on the wearer's head and bones.
    static byte[] Fit(byte[] openingBphcl, PreviewModel wearer, PreviewModel opening, SkeletonMerge merge, LinkCapModel.Head head)
    {
        var map = head.Map(opening, wearer);
        // the opening's skeleton where the hair now expects it, so its skin lands on the mapped hair whatever bone it
        // follows; the body's collision shapes stay on the wearer's own bones instead
        var at = new PreviewModel { Name = opening.Name };
        var own = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        foreach (var b in opening.Bones)
        {
            var w = b.BindWorld;
            w.Translation = Vector3.Transform(w.Translation, map);
            if (wearer.Bone(b.Name) is int i and >= 0 && !OfHead(opening, b.Name) && Matrix4x4.Invert(w, out var iw)) own[b.Name] = wearer.Bones[i].BindWorld * iw;
            at.Bones.Add(new PreviewBone { Name = b.Name, Parent = b.Parent, Scale = b.Scale, Rotation = b.Rotation, Translation = b.Translation, Visible = b.Visible, BindWorld = w,
                                           InverseBind = Matrix4x4.Invert(w, out var inv) ? inv : Matrix4x4.Identity });
            at.BoneIndex.TryAdd(b.Name, at.Bones.Count - 1);
        }
        if (!map.IsIdentity)
        {
            var c = new ClothFile(openingBphcl);
            foreach (var m in c.Meshes.Where(m => IsHair(m.Name))) Scale(c, m, map, head.Scale, own);
            Shapes(c, head.Scale);
            openingBphcl = c.Write();
        }
        var fitted = new ClothFile(ClothTransplant.Rewrite(openingBphcl, merge, at, meshes: IsHair).Bphcl);
        // every bone's rest is the wearer's, moved or not
        var rest = merge.Bones.GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First().BindWorld, StringComparer.Ordinal);
        foreach (var s in fitted.Meshes.Where(m => IsHair(m.Name) && m.Skeleton != null).Select(m => m.Skeleton!))
        {
            var world = fitted.PoseWorld(s);
            for (int i = 0; i < world.Length; i++) if (rest.TryGetValue(s.Bones[i].Name, out var r0)) world[i] = r0;
            for (int i = 0; i < world.Length; i++)
            {
                var b = s.Bones[i];
                var local = b.Parent >= 0 && Matrix4x4.Invert(world[b.Parent], out var ip) ? world[i] * ip : world[i];
                SkeletonMerge.Decompose(local, out var sc, out var r, out var tr);
                fitted.SetV4(b.Pose, new Vector4(tr, fitted.F32(b.Pose + 12)));
                fitted.SetV4(b.Pose + 16, new Vector4(r.X, r.Y, r.Z, r.W));
                fitted.SetV4(b.Pose + 32, new Vector4(sc, fitted.F32(b.Pose + 44)));
            }
        }
        return fitted.Write();
    }

    static bool OfHead(PreviewModel m, string bone)
    {
        for (int b = m.Bone(bone); b >= 0; b = m.Bones[b].Parent) if (m.Bones[b].Name == "Head") return true;
        return false;
    }

    /// Every length of one simulation, by the scale; its rest positions onto the wearer's head.
    static void Scale(ClothFile c, ClothFile.Mesh m, Matrix4x4 map, float s, IReadOnlyDictionary<string, Matrix4x4> own)
    {
        var t = c.Tag;
        void F(int at) => c.SetF32(at, c.F32(at) * s);
        void Field(ClothFile.Obj o, string name) { if (c.Has(o, name)) F(o.Offset + c.Fld(o, name).Offset); }
        void Each(ClothFile.Obj o, string array, params string[] fields)
        {
            if (!c.Has(o, array)) return;
            var (item, n, _) = c.Arr(o, array);
            for (int i = 0; i < n; i++) foreach (var f in fields) Field(c.Elem(item, i), f);
        }
        // a transform's offset from its bone or triangle
        void Offsets(ClothFile.Obj o, string array)
        {
            var (item, n, _) = c.Arr(o, array);
            for (int i = 0; i < n; i++) for (int k = 0; k < 3; k++) F(c.Elem(item, i).Offset + 48 + k * 4);
        }
        foreach (var (oi, cls) in m.Operators)
        {
            var op = c.ItemObj(oi);
            if (c.Has(op, "boneFromSkinMeshTransforms"))
            {
                // skin positions stay as they are stored: the bone's place of each is scaled instead
                var (item, n, _) = c.Arr(op, "boneFromSkinMeshTransforms");
                for (int i = 0; i < n; i++) { int at = c.Elem(item, i).Offset; c.SetMatrix(at, c.Matrix(at) * Matrix4x4.CreateScale(s)); }
            }
            else if (cls.StartsWith("hclBoneSpaceSkin", StringComparison.Ordinal)) throw new InvalidDataException($"{m.Name} is skinned in a way this can't scale.");
            if (cls == "hclSimpleMeshBoneDeformOperator") Offsets(op, "localBoneTransforms");
        }
        foreach (int sc in m.SimCloths)
        {
            var so = c.ItemObj(sc);
            Each(so, "particleDatas", "radius");
            Field(so, "maxParticleRadius");
            Each(so, "collidablePinchingDatas", "pinchDetectionRadius");
            if (c.Has(so, "landscapeCollisionData")) Field(c.Sub(so, "landscapeCollisionData"), "landscapeRadius");
            var cols = c.Sub(so, "collidableTransformMap");
            Offsets(cols, "offsets");
            var (bone, nb, _) = c.Arr(cols, "transformIndices");
            for (int i = 0; i < nb; i++)
                if (own.TryGetValue(m.Skeleton!.Bones[(int)BinaryPrimitives.ReadUInt32LittleEndian(t.Data.AsSpan(c.Elem(bone, i).Offset))].Name, out var place))
                { int at = c.Elem(c.Arr(cols, "offsets").Item, i).Offset; c.SetMatrix(at, c.Matrix(at) * place); }
            var (poses, np, _) = c.Arr(so, "simClothPoses");
            for (int i = 0; i < np; i++)
            {
                var (pos, n, _) = c.Arr(c.ItemObj(t.SlotItem(c.Elem(poses, i).Offset)), "positions");
                for (int k = 0; k < n; k++) { int at = c.Elem(pos, k).Offset; var v = c.V4(at); c.SetV4(at, new Vector4(Vector3.Transform(new Vector3(v.X, v.Y, v.Z), map), v.W)); }
            }
            foreach (var list in new[] { "staticConstraintSets", "antiPinchConstraintSets" })
            {
                var (sets, ns, _) = c.Arr(so, list);
                for (int i = 0; i < ns; i++)
                {
                    var set = c.ItemObj(t.SlotItem(c.Elem(sets, i).Offset));
                    Each(set, "links", "restLength", "bendMinLength", "stretchMaxLength");
                    // a curvature is one over a length
                    if (c.Has(set, "links") && c.Arr(set, "links") is var (bend, nb2, _))
                        for (int k = 0; k < nb2; k++)
                            if (c.Has(c.Elem(bend, k), "restCurvature")) { int at = c.Elem(bend, k).Offset + c.Fld(c.Elem(bend, k), "restCurvature").Offset; c.SetF32(at, c.F32(at) / s); }
                    if (c.Has(set, "maxRestPoseHeightSq")) { int at = set.Offset + c.Fld(set, "maxRestPoseHeightSq").Offset; c.SetF32(at, c.F32(at) * s * s); }
                    foreach (var l in new[] { "localConstraints", "localStiffnessConstraints" })
                    {
                        Each(set, l, "shapeRadius");
                        // "no limit" is stored as the largest number: it stays that
                        var (item, n, _) = c.Has(set, l) ? c.Arr(set, l) : default;
                        for (int k = 0; k < n; k++)
                            foreach (var f in new[] { "maxNormalDistance", "minNormalDistance" })
                                if (c.Has(c.Elem(item, k), f) && MathF.Abs(c.F32(c.Elem(item, k).Offset + c.Fld(c.Elem(item, k), f).Offset)) < 1e6f) Field(c.Elem(item, k), f);
                    }
                    if (c.Has(set, "perParticleData"))
                    {
                        var (item, n, _) = c.Arr(set, "perParticleData");
                        for (int k = 0; k < n; k++)
                            if (c.Has(c.Elem(item, k), "toSimMaxDistance") && MathF.Abs(c.F32(c.Elem(item, k).Offset + c.Fld(c.Elem(item, k), "toSimMaxDistance").Offset)) < 1e6f) Field(c.Elem(item, k), "toSimMaxDistance");
                    }
                }
            }
        }
    }

    /// The collision shapes the hair uses, by the scale.
    static void Shapes(ClothFile c, float s)
    {
        var t = c.Tag;
        var used = new HashSet<int>();
        foreach (var m in c.Meshes.Where(m => IsHair(m.Name)))
            foreach (int sc in m.SimCloths)
            {
                var (item, n, _) = c.Arr(c.ItemObj(sc), "perInstanceCollidables");
                for (int i = 0; i < n; i++) used.Add(t.SlotItem(c.Elem(item, i).Offset));
            }
        var done = new HashSet<int>();
        foreach (int ci in used)
        {
            var co = c.ItemObj(ci);
            int at = co.Offset + c.Fld(co, "pinchDetectionRadius").Offset;
            c.SetF32(at, c.F32(at) * s);
            int shape = t.SlotItem(co.Offset + c.Fld(co, "shape").Offset);
            if (shape <= 0 || !done.Add(shape)) continue;
            var so = c.ItemObj(shape);
            void V(string f, int count) { int o = so.Offset + c.Fld(so, f).Offset; for (int k = 0; k < count; k++) c.SetF32(o + k * 4, c.F32(o + k * 4) * s); }
            switch (t.TypeName(so.Type))
            {
                case "hclCapsuleShape":
                    V("start", 3); V("end", 3); V("radius", 1);
                    int inv = so.Offset + c.Fld(so, "capLenSqrdInv").Offset;
                    c.SetF32(inv, c.F32(inv) / (s * s));
                    break;
                case "hclSphereShape": V("sphere", 4); break;
                default: throw new InvalidDataException($"A {t.TypeName(so.Type)} can't be scaled.");
            }
        }
    }

    // ------------------------------------------------------------------ putting it in

    static ClothFile.Obj Animations(ClothFile c)
    {
        var (nv, n, _) = c.Arr(c.ItemObj(1), "namedVariants");
        for (int i = 0; i < n; i++)
        {
            var e = c.Elem(nv, i);
            if (c.Str(e, "className") == "hkaAnimationContainer") return c.ItemObj(c.Tag.SlotItem(e.Offset + c.Fld(e, "variant").Offset));
        }
        throw new InvalidDataException("The cloth file has no skeletons.");
    }

    static void SetElement(ClothFile c, ClothFile.Obj owner, string array, int from, int to)
    {
        var (item, n, _) = c.Arr(owner, array);
        for (int i = 0; i < n; i++)
            if (c.Tag.SlotItem(c.Elem(item, i).Offset) == from) { c.Tag.SetSlotItem(c.Elem(item, i).Offset, to); return; }
        throw new InvalidDataException($"The cloth file's {array} don't list one of its own simulations.");
    }

    static void Append(ClothFile c, ClothFile.Obj owner, string array, IReadOnlyList<int> items)
    {
        if (items.Count == 0) return;
        var t = c.Tag;
        var (item, n, _) = c.Arr(owner, array);
        int old = n * 8;
        int pointer = t.PatchesIn(t.Items[item].Offset, 8).Single().Type;
        var bytes = new byte[old + items.Count * 8];
        t.Data.AsSpan(t.Items[item].Offset, old).CopyTo(bytes);
        for (int i = 0; i < items.Count; i++) BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(old + i * 8), (ulong)items[i]);
        t.ReplaceItem(item, bytes, n + items.Count);
        for (int i = 0; i < items.Count; i++) t.AddPatch(pointer, t.Items[item].Offset + old + i * 8);
        // the array's own length, where the file stores one
        var f = c.Fld(owner, array);
        int size = owner.Offset + f.Offset + 8;
        if (BinaryPrimitives.ReadInt32LittleEndian(t.Data.AsSpan(size)) == n && n > 0) BinaryPrimitives.WriteInt32LittleEndian(t.Data.AsSpan(size), n + items.Count);
    }

    static byte[] WithTail(byte[] phive, byte[] tail)
    {
        int at = BinaryPrimitives.ReadInt32LittleEndian(phive.AsSpan(0x10));
        var res = new byte[at + tail.Length];
        phive.AsSpan(0, at).CopyTo(res);
        tail.CopyTo(res, at);
        BinaryPrimitives.WriteInt32LittleEndian(res.AsSpan(0x14), res.Length);
        BinaryPrimitives.WriteInt32LittleEndian(res.AsSpan(0x1C), tail.Length);
        return res;
    }

    /// Copies objects from one Havok file to another, with everything they point at; each once.
    sealed class Copier(HavokTagFile from, HavokTagFile to)
    {
        readonly Dictionary<string, int> _types = Enumerable.Range(1, to.Types.Count - 1).Where(i => to.Types[i] != null).GroupBy(to.TypeName).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        public readonly Dictionary<int, int> Done = [];

        int Type(int type)
        {
            if (!_types.TryGetValue(from.TypeName(type), out int t) || to.SizeOf(t) != from.SizeOf(type)) throw new InvalidDataException($"Link's cloth file has no {from.TypeName(type)} like the opening's.");
            return t;
        }

        public int Item(int item)
        {
            if (item <= 0) return 0;
            if (Done.TryGetValue(item, out int had)) return had;
            var it = from.Items[item];
            int size = from.ItemSize(item);
            int n = Done[item] = to.AddItem(Type(it.Type), it.Flags, from.Data.AsSpan(it.Offset, size), it.Count);
            int at = to.Items[n].Offset;
            foreach (var (type, rel) in from.PatchesIn(it.Offset, size))
            {
                to.SetSlotItem(at + rel, Item(from.SlotItem(it.Offset + rel)));
                to.AddPatch(Type(type), at + rel);
            }
            return n;
        }
    }
}
