using System.Buffers.Binary;
using System.Numerics;

namespace OotModStudio.Import.Physics;

/// Capsule collidables added to a game cloth file's simulation meshes, the way the game's own files carry them
/// (Link's Player_Adult cloth: Collidable_Shield_Hylian, _Sheath_Master, _Sword_Master on Pod_A for his hood):
///  * one hclCollidable + hclCapsuleShape per name in the container's collidables (made from one of the file's own
///    capsule collidables, so every flag and field the game reads is one it already has);
///  * per simulation mesh that uses it: appended to its perInstanceCollidables, bound to a cloth-skeleton bone in its
///    collidableTransformMap (transform index + offset: collidable space -> bone space), with the per-collidable
///    arrays the sim keeps beside it (setupCollidableSidedness, collidablePinchingDatas) grown with the template's
///    entry, and the bit of its index set in the staticCollisionMasks of the particles that collide with it.
/// The bone a collidable is bound to must be in the mesh's cloth skeleton (<see cref="AddBone"/> appends one, as
/// Link's hood skeleton ends with Pod_A); the simulate operator and the cloth states that run it are marked as reading
/// it, as Link's are. A name already there is updated in place (shape, offset, masks): writing the same capsules
/// again gives the same bytes.
/// Refused (<see cref="InvalidDataException"/>): a mesh whose simulate operator lists the collidables it uses (not
/// "use all"), a mesh with no capsule collidable to copy, or more than 31 collidables on one mesh (the masks are 32 bits;
/// bit 31 is the game's own).
public static class ClothCollidables
{
    /// A capsule in the collidable's own space (see <see cref="Use.Offset"/>).
    public sealed record Capsule(string Name, Vector3 Start, Vector3 End, float Radius);

    /// What one simulation mesh collides with: <paramref name="Capsules"/> bound to its cloth-skeleton bone
    /// <paramref name="Bone"/> by <paramref name="Offset"/> (row vectors: capsule point * Offset = bone-space point),
    /// <paramref name="RestWorld"/> the capsules' frame at the model's bind (the collidable's own initial transform),
    /// colliding with the particles in <paramref name="Particles"/>.
    public sealed record Use(string Mesh, string Bone, Matrix4x4 Offset, Matrix4x4 RestWorld, IReadOnlyList<Capsule> Capsules, IReadOnlySet<int> Particles);

    /// The highest mask bit a collidable may take (bit 31 is set on the game's own particles for something else).
    public const int MaxIndex = 30;

    /// Applies <paramref name="uses"/> to the file in place; the lines say what was added or updated.
    public static List<string> Apply(ClothFile cf, IReadOnlyList<Use> uses)
    {
        var t = cf.Tag;
        var said = new List<string>();
        var co = cf.ItemObj(cf.Container);
        foreach (var use in uses)
        {
            var mesh = cf.Meshes.FirstOrDefault(m => m.Name == use.Mesh) ?? throw new InvalidDataException($"no simulation mesh {use.Mesh}");
            if (mesh.SimCloths.Count == 0 || mesh.Skeleton == null) throw new InvalidDataException($"{use.Mesh} has no simulation data");
            int bone = mesh.Skeleton.Index(use.Bone);
            if (bone < 0) throw new InvalidDataException($"{use.Mesh}: no {use.Bone} in its cloth skeleton");
            foreach (var (oi, cls) in mesh.Operators.Where(o => o.Class == "hclSimulateOperator"))
                if (!UsesAll(cf, oi)) throw new InvalidDataException($"{use.Mesh}: its simulate operator lists its collidables");
            int sc = mesh.SimCloths[0];
            var so = cf.ItemObj(sc);
            var map = cf.Sub(so, "collidableTransformMap");
            if (!Used(cf, map).Contains(bone)) MarkRead(cf, mesh, bone);
            foreach (var cap in use.Capsules)
            {
                int ci = Find(cf, co, cap.Name);
                if (ci <= 0) { ci = Make(cf, co, so, cap.Name); said.Add($"{cap.Name} added"); }
                WriteShape(cf, ci, cap);
                WriteTransform(cf, ci, use.RestWorld);
                // this mesh's own list
                var (pic, npic, _) = cf.Arr(so, "perInstanceCollidables");
                int k = -1;
                for (int i = 0; i < npic; i++) if (t.SlotItem(cf.Elem(pic, i).Offset) == ci) { k = i; break; }
                if (k < 0)
                {
                    k = npic;
                    if (k > MaxIndex) throw new InvalidDataException($"{use.Mesh}: no free collision mask bit for {cap.Name}");
                    int template = Template(cf, so);
                    AppendPointer(t, pic, ci);
                    var (ti, _, _) = cf.Arr(map, "transformIndices");
                    AppendElement(t, ti, BitConverter.GetBytes((uint)bone));
                    var (of, _, _) = cf.Arr(map, "offsets");
                    AppendElement(t, of, new byte[64]);
                    foreach (var arr in new[] { "setupCollidableSidedness", "collidablePinchingDatas" })
                    {
                        if (!cf.Has(so, arr)) continue;
                        var (ai, n, _) = cf.Arr(so, arr);
                        if (ai <= 0 || n != npic) continue;   // not one entry per collidable: left alone
                        int es = t.SizeOf(t.Items[ai].Type);
                        AppendElement(t, ai, t.Data.AsSpan(t.Items[ai].Offset + template * es, es).ToArray());
                    }
                    said.Add($"{use.Mesh} collides with {cap.Name} (on {use.Bone})");
                }
                // bound to the bone, placed by the offset
                {
                    var (ti, _, _) = cf.Arr(map, "transformIndices");
                    BinaryPrimitives.WriteUInt32LittleEndian(t.Data.AsSpan(cf.Elem(ti, k).Offset), (uint)bone);
                    var (of, _, _) = cf.Arr(map, "offsets");
                    cf.SetMatrix(cf.Elem(of, k).Offset, use.Offset);
                }
                // the particles that collide with it
                var (ms, nms, _) = cf.Arr(so, "staticCollisionMasks");
                for (int i = 0; i < nms; i++)
                {
                    int o = cf.Elem(ms, i).Offset;
                    uint m = BinaryPrimitives.ReadUInt32LittleEndian(t.Data.AsSpan(o));
                    uint want = use.Particles.Contains(i) ? m | (1u << k) : m & ~(1u << k);
                    if (want != m) BinaryPrimitives.WriteUInt32LittleEndian(t.Data.AsSpan(o), want);
                }
            }
        }
        return said;
    }

    // ------------------------------------------------------------------ the cloth skeleton

    /// Appends a bone to a mesh's cloth skeleton (parentIndices, bones, referencePose: <paramref name="local"/> is its
    /// rest in its parent's frame) and grows the mesh's transform set and every transform usage record with it, as
    /// Link's hood skeleton ends with Pod_A. Returns its index. Refused when the skeleton has it already.
    public static int AddBone(ClothFile cf, string meshName, string bone, string parent, Matrix4x4 local)
    {
        var t = cf.Tag;
        var mesh = cf.Meshes.FirstOrDefault(m => m.Name == meshName) ?? throw new InvalidDataException($"no simulation mesh {meshName}");
        var sk = mesh.Skeleton ?? throw new InvalidDataException($"{meshName} has no cloth skeleton");
        if (sk.Index(bone) >= 0) throw new InvalidDataException($"{meshName} already has {bone}");
        int p = sk.Index(parent);
        if (p < 0) throw new InvalidDataException($"{meshName}: no {parent} in its cloth skeleton");
        int n = sk.Bones.Count;
        var so = cf.ItemObj(sk.Item);
        // the transform set it is (the cloth data's set named after the skeleton)
        var md = cf.ItemObj(mesh.Item);
        var (tsd, ntsd, _) = cf.Arr(md, "transformSetDefinitions");
        int set = -1;
        for (int i = 0; i < ntsd; i++)
        {
            var d = cf.ItemObj(t.SlotItem(cf.Elem(tsd, i).Offset));
            if (cf.Str(d, "name") == sk.Name) { set = i; break; }
        }
        if (set < 0) throw new InvalidDataException($"{meshName}: no transform set for {sk.Name}");
        var def = cf.ItemObj(t.SlotItem(cf.Elem(tsd, set).Offset));
        int nt = cf.Fld(def, "numTransforms").Offset;
        if (BinaryPrimitives.ReadUInt32LittleEndian(t.Data.AsSpan(def.Offset + nt)) != n) throw new InvalidDataException($"{meshName}: its transform set doesn't match its skeleton");
        var (pi, npi, _) = cf.Arr(so, "parentIndices");
        var (bi, nbi, _) = cf.Arr(so, "bones");
        var (rp, nrp, _) = cf.Arr(so, "referencePose");
        if (npi != n || nbi != n || nrp != n) throw new InvalidDataException($"{meshName}: its cloth skeleton's arrays differ in length");
        AppendElement(t, pi, BitConverter.GetBytes((short)p));
        AppendCopy(t, bi, p);
        var nb = cf.Elem(bi, n);
        int nameSlot = t.Field(t.Items[bi].Type, "name")!.Value.Offset;
        int like = t.SlotItem(cf.Elem(bi, p).Offset + nameSlot);
        t.SetSlotItem(nb.Offset + nameSlot, t.AddString(bone, like));
        AppendCopy(t, rp, p);
        SkeletonMerge.Decompose(local, out var sc, out var r, out var tr);
        int pose = cf.Elem(rp, n).Offset;
        var oldT = cf.V4(pose);
        cf.SetV4(pose, new Vector4(tr, oldT.W));
        cf.SetV4(pose + 16, new Vector4(r.X, r.Y, r.Z, r.W));
        cf.SetV4(pose + 32, new Vector4(sc, 1));
        BinaryPrimitives.WriteUInt32LittleEndian(t.Data.AsSpan(def.Offset + nt), (uint)(n + 1));
        // every usage record of this set takes the new transform (not read, not written)
        foreach (var bf in Bitfields(cf, mesh, set)) Grow(cf, bf, n + 1);
        sk.Bones.Add(new ClothFile.Bone { Name = bone, Parent = p, Record = nb.Offset, Pose = pose });
        return n;
    }

    /// A cloth-skeleton bone's rest in its parent's frame written again (the model moved the bone since it was
    /// added: an equipment attach bone), the way <see cref="AddBone"/> writes it.
    public static void SetBonePose(ClothFile cf, ClothFile.Bone bone, Matrix4x4 local)
    {
        SkeletonMerge.Decompose(local, out var sc, out var r, out var tr);
        var oldT = cf.V4(bone.Pose);
        cf.SetV4(bone.Pose, new Vector4(tr, oldT.W));
        cf.SetV4(bone.Pose + 16, new Vector4(r.X, r.Y, r.Z, r.W));
        cf.SetV4(bone.Pose + 32, new Vector4(sc, 1));
    }

    /// Marks a cloth-skeleton transform as read by the mesh's simulate operator and by every cloth state that runs it
    /// (read and readBeforeWrite), as the game's files mark the bones their collidables sit on.
    static void MarkRead(ClothFile cf, ClothFile.Mesh mesh, int bone) => MarkRead(cf, mesh, bone, "hclSimulateOperator");

    /// Marks a cloth-skeleton transform as read by the mesh's operators of class <paramref name="opClass"/> and by every
    /// cloth state that runs one (the skin operator after <see cref="ClothSkin.SubsetOf"/> added a bone to it).
    public static void MarkRead(ClothFile cf, ClothFile.Mesh mesh, int bone, string opClass)
    {
        var t = cf.Tag;
        var md = cf.ItemObj(mesh.Item);
        var (ops, nops, _) = cf.Arr(md, "operators");
        var sim = new HashSet<int>();
        for (int i = 0; i < nops; i++)
        {
            int oi = t.SlotItem(cf.Elem(ops, i).Offset);
            if (oi > 0 && t.TypeName(t.Items[oi].Type) == opClass) { sim.Add(i); Mark(cf, cf.ItemObj(oi), bone); }
        }
        var (cst, ncst, _) = cf.Arr(md, "clothStateDatas");
        for (int k = 0; k < ncst; k++)
        {
            var co = cf.ItemObj(t.SlotItem(cf.Elem(cst, k).Offset));
            var (so, nso, _) = cf.Arr(co, "operators");
            bool runs = false;
            for (int i = 0; i < nso; i++) if (sim.Contains((int)BinaryPrimitives.ReadUInt32LittleEndian(t.Data.AsSpan(cf.Elem(so, i).Offset)))) runs = true;
            if (runs) Mark(cf, co, bone);
        }
    }

    /// Sets the bone's read and readBeforeWrite bits in an operator's or a cloth state's usage records.
    static void Mark(ClothFile cf, ClothFile.Obj owner, int bone)
    {
        foreach (var tracker in Trackers(cf, owner, null).ToList())
            foreach (var field in new[] { "read", "readBeforeWrite" })
            {
                var bf = Bitfield(cf, tracker, field);
                var (w, nw, _) = cf.Arr(bf.Storage, "words");
                if (bone / 32 >= nw) throw Layout("a transform usage record is shorter than the skeleton");
                int o = cf.Elem(w, bone / 32).Offset;
                BinaryPrimitives.WriteUInt32LittleEndian(cf.Tag.Data.AsSpan(o), BinaryPrimitives.ReadUInt32LittleEndian(cf.Tag.Data.AsSpan(o)) | (1u << (bone % 32)));
            }
    }

    sealed record Bits(ClothFile.Obj Storage, int NumBits);

    static Bits Bitfield(ClothFile cf, ClothFile.Obj tracker, string field)
    {
        var bf = cf.Sub(tracker, field);
        var storage = cf.Sub(bf, "storage");
        return new Bits(storage, storage.Offset + cf.Fld(storage, "numBits").Offset);
    }

    /// The transform trackers of an operator's or a cloth state's usedTransformSets (of one set, or all).
    static IEnumerable<ClothFile.Obj> Trackers(ClothFile cf, ClothFile.Obj owner, int? set)
    {
        if (!cf.Has(owner, "usedTransformSets")) yield break;
        var (us, nus, _) = cf.Arr(owner, "usedTransformSets");
        for (int i = 0; i < nus; i++)
        {
            var a = cf.Elem(us, i);
            if (set != null && BinaryPrimitives.ReadUInt32LittleEndian(cf.Tag.Data.AsSpan(a.Offset + cf.Fld(a, "transformSetIndex").Offset)) != set) continue;
            var usage = cf.Sub(a, "transformSetUsage");
            var (tr, ntr, _) = cf.Arr(usage, "perComponentTransformTrackers");
            for (int k = 0; k < ntr; k++) yield return cf.Elem(tr, k);
        }
    }

    /// Every bitfield (read, readBeforeWrite, written) of every usage of transform set <paramref name="set"/> in the
    /// mesh's operators and cloth states.
    static List<Bits> Bitfields(ClothFile cf, ClothFile.Mesh mesh, int set)
    {
        var t = cf.Tag;
        var md = cf.ItemObj(mesh.Item);
        var owners = new List<ClothFile.Obj>();
        foreach (var arr in new[] { "operators", "clothStateDatas" })
        {
            var (a, n, _) = cf.Arr(md, arr);
            for (int i = 0; i < n; i++) if (t.SlotItem(cf.Elem(a, i).Offset) is int oi and > 0) owners.Add(cf.ItemObj(oi));
        }
        var res = new List<Bits>();
        var seen = new HashSet<int>();
        foreach (var o in owners)
            foreach (var tracker in Trackers(cf, o, set).ToList())
                foreach (var f in new[] { "read", "readBeforeWrite", "written" })
                    if (seen.Add(Bitfield(cf, tracker, f).NumBits)) res.Add(Bitfield(cf, tracker, f));
        return res;
    }

    /// A bitfield made <paramref name="bits"/> long (a word added when it needs one; the new bits clear).
    static void Grow(ClothFile cf, Bits b, int bits)
    {
        var t = cf.Tag;
        var (w, nw, _) = cf.Arr(b.Storage, "words");
        if ((bits + 31) / 32 > nw)
        {
            if (w <= 0) throw Layout("an empty transform usage record can't be grown");
            AppendElement(t, w, new byte[4]);
        }
        BinaryPrimitives.WriteInt32LittleEndian(t.Data.AsSpan(b.NumBits), bits);
    }

    /// Appends a copy of element <paramref name="from"/> of an array item, its pointer slots copied with it.
    static void AppendCopy(HavokTagFile t, int arr, int from)
    {
        var it = t.Items[arr];
        int es = t.SizeOf(it.Type), size = t.ItemSize(arr), n = it.Count;
        var patches = t.PatchesIn(it.Offset + from * es, es);
        var bytes = new byte[size + es];
        t.Data.AsSpan(it.Offset, size).CopyTo(bytes);
        t.Data.AsSpan(it.Offset + from * es, es).CopyTo(bytes.AsSpan(size));
        t.ReplaceItem(arr, bytes, n + 1);
        foreach (var (pt, rel) in patches) t.AddPatch(pt, t.Items[arr].Offset + size + rel);
    }

    /// The names of the collidables a simulation mesh uses, in index order (its mask bits).
    public static List<string> Names(ClothFile cf, string mesh)
    {
        var m = cf.Meshes.FirstOrDefault(x => x.Name == mesh);
        if (m == null || m.SimCloths.Count == 0) return [];
        var (pic, n, _) = cf.Arr(cf.ItemObj(m.SimCloths[0]), "perInstanceCollidables");
        var res = new List<string>();
        for (int i = 0; i < n; i++) res.Add(cf.Str(cf.ItemObj(cf.Tag.SlotItem(cf.Elem(pic, i).Offset)), "name"));
        return res;
    }

    /// One entry of a simulation mesh's own collidable list: its place there (its mask bit), its name, the
    /// cloth-skeleton bone it is bound to, and whether the file's shared list (the container's, which
    /// <see cref="ClothFile.Collidables"/>, GameCloth and <see cref="Apply"/> go by) holds it too. A mod author's
    /// tool can leave a collidable in a mesh's own list only (a reference mod's equipment shapes on Spine_2).
    public sealed record MeshUse(int Index, string Name, string Bone, bool Listed);

    /// A simulation mesh's own collidable list, in index order, read from the mesh itself.
    public static List<MeshUse> Uses(ClothFile cf, string mesh)
    {
        var res = new List<MeshUse>();
        var m = cf.Meshes.FirstOrDefault(x => x.Name == mesh);
        if (m == null || m.SimCloths.Count == 0) return res;
        var t = cf.Tag;
        var so = cf.ItemObj(m.SimCloths[0]);
        var (pic, n, _) = cf.Arr(so, "perInstanceCollidables");
        var (ti, nti, _) = cf.Arr(cf.Sub(so, "collidableTransformMap"), "transformIndices");
        var (cl, ncl, _) = cf.Arr(cf.ItemObj(cf.Container), "collidables");
        var listed = new HashSet<int>();
        for (int i = 0; i < ncl; i++) listed.Add(t.SlotItem(cf.Elem(cl, i).Offset));
        for (int k = 0; k < n; k++)
        {
            int ci = t.SlotItem(cf.Elem(pic, k).Offset);
            if (ci <= 0) continue;
            int bi = k < nti ? (int)BinaryPrimitives.ReadUInt32LittleEndian(t.Data.AsSpan(cf.Elem(ti, k).Offset)) : -1;
            string bone = m.Skeleton != null && bi >= 0 && bi < m.Skeleton.Bones.Count ? m.Skeleton.Bones[bi].Name : "";
            res.Add(new MeshUse(k, cf.Str(cf.ItemObj(ci), "name"), bone, listed.Contains(ci)));
        }
        return res;
    }

    /// The cloth-skeleton bones a sim binds its collidables to.
    static HashSet<int> Used(ClothFile cf, ClothFile.Obj map)
    {
        var (ti, n, _) = cf.Arr(map, "transformIndices");
        var res = new HashSet<int>();
        for (int i = 0; i < n; i++) res.Add((int)BinaryPrimitives.ReadUInt32LittleEndian(cf.Tag.Data.AsSpan(cf.Elem(ti, i).Offset)));
        return res;
    }

    /// Whether every config of a simulate operator uses all the sim's collidables.
    static bool UsesAll(ClothFile cf, int op)
    {
        var o = cf.ItemObj(op);
        if (!cf.Has(o, "simulateOpConfigs")) return true;
        var (ci, n, ct) = cf.Arr(o, "simulateOpConfigs");
        var f = cf.Tag.Field(ct, "useAllInstanceCollidables");
        if (f == null) return false;
        for (int i = 0; i < n; i++) if (cf.Tag.Data[cf.Elem(ci, i).Offset + f.Value.Offset] == 0) return false;
        return true;
    }

    /// The container's collidable with this name (item), or 0.
    static int Find(ClothFile cf, ClothFile.Obj co, string name)
    {
        var (cl, n, _) = cf.Arr(co, "collidables");
        for (int i = 0; i < n; i++)
        {
            int ci = cf.Tag.SlotItem(cf.Elem(cl, i).Offset);
            if (ci > 0 && cf.Str(cf.ItemObj(ci), "name") == name) return ci;
        }
        return 0;
    }

    /// The index (in the sim's own list) of the capsule collidable new ones copy: the sim's first capsule.
    static int Template(ClothFile cf, ClothFile.Obj so)
    {
        var (pic, n, _) = cf.Arr(so, "perInstanceCollidables");
        for (int i = 0; i < n; i++) if (IsCapsule(cf, cf.Tag.SlotItem(cf.Elem(pic, i).Offset))) return i;
        throw Layout("the mesh has no capsule collidable to copy");
    }

    static bool IsCapsule(ClothFile cf, int ci)
    {
        if (ci <= 0) return false;
        int sh = cf.Tag.SlotItem(cf.ItemObj(ci).Offset + cf.Fld(cf.ItemObj(ci), "shape").Offset);
        return sh > 0 && cf.Tag.TypeName(cf.Tag.Items[sh].Type) == "hclCapsuleShape";
    }

    /// A new collidable (and its capsule shape and name) copied from the sim's first capsule, added to the container.
    static int Make(ClothFile cf, ClothFile.Obj co, ClothFile.Obj so, string name)
    {
        var t = cf.Tag;
        var (pic, _, _) = cf.Arr(so, "perInstanceCollidables");
        int src = t.SlotItem(cf.Elem(pic, Template(cf, so)).Offset);
        var srcObj = cf.ItemObj(src);
        int shapeSlot = cf.Fld(srcObj, "shape").Offset, nameSlot = cf.Fld(srcObj, "name").Offset;
        int srcShape = t.SlotItem(srcObj.Offset + shapeSlot), srcName = t.SlotItem(srcObj.Offset + nameSlot);
        int ci = t.CloneItem(src);
        int sh = t.CloneItem(srcShape);
        int nm = t.AddString(name, srcName);
        t.SetSlotItem(t.Items[ci].Offset + shapeSlot, sh);
        t.SetSlotItem(t.Items[ci].Offset + nameSlot, nm);
        var c = cf.ItemObj(ci);
        if (cf.Has(c, "enabled")) t.Data[c.Offset + cf.Fld(c, "enabled").Offset] = 1;
        var (cl, _, _) = cf.Arr(co, "collidables");
        if (cl <= 0) throw Layout("the cloth container lists no collidables");
        AppendPointer(t, cl, ci);
        return ci;
    }

    internal static void WriteShape(ClothFile cf, int ci, Capsule cap)
    {
        var t = cf.Tag;
        int sh = t.SlotItem(cf.ItemObj(ci).Offset + cf.Fld(cf.ItemObj(ci), "shape").Offset);
        var so = cf.ItemObj(sh);
        var d = cap.End - cap.Start;
        float len2 = d.LengthSquared();
        cf.SetV4(so.Offset + cf.Fld(so, "start").Offset, new Vector4(cap.Start, 0));
        cf.SetV4(so.Offset + cf.Fld(so, "end").Offset, new Vector4(cap.End, 0));
        if (cf.Has(so, "dir")) cf.SetV4(so.Offset + cf.Fld(so, "dir").Offset, new Vector4(len2 > 1e-12f ? Vector3.Normalize(d) : Vector3.UnitX, 0));
        cf.SetF32(so.Offset + cf.Fld(so, "radius").Offset, cap.Radius);
        if (cf.Has(so, "capLenSqrdInv")) cf.SetF32(so.Offset + cf.Fld(so, "capLenSqrdInv").Offset, len2 > 1e-12f ? 1 / len2 : 0);
    }

    /// The collidable's own transform (hkPreciseTransform: three rotation rows of the row-vector matrix, then the
    /// translation, as the game's files store it).
    static void WriteTransform(ClothFile cf, int ci, Matrix4x4 m)
    {
        var c = cf.ItemObj(ci);
        if (!cf.Has(c, "transform")) return;
        int o = c.Offset + cf.Fld(c, "transform").Offset;
        cf.SetV4(o, new Vector4(m.M11, m.M12, m.M13, 0));
        cf.SetV4(o + 16, new Vector4(m.M21, m.M22, m.M23, 0));
        cf.SetV4(o + 32, new Vector4(m.M31, m.M32, m.M33, 0));
        cf.SetV4(o + 48, new Vector4(m.M41, m.M42, m.M43, 1));
    }

    /// Appends a pointer slot to an array item of pointers (the item grows, moving to the end of the data when it
    /// must; the new slot gets its pointer patch).
    static void AppendPointer(HavokTagFile t, int arr, int target)
    {
        var it = t.Items[arr];
        int size = t.ItemSize(arr), n = it.Count;
        int ptype = t.PatchesIn(it.Offset, size).Select(p => p.Type).DefaultIfEmpty(0).First();
        if (ptype == 0) throw Layout("an empty pointer array can't be grown");
        var bytes = new byte[size + 8];
        t.Data.AsSpan(it.Offset, size).CopyTo(bytes);
        t.ReplaceItem(arr, bytes, n + 1);
        t.SetSlotItem(t.Items[arr].Offset + size, target);
        t.AddPatch(ptype, t.Items[arr].Offset + size);
    }

    /// A cloth file that isn't laid out the way the edit needs (warnings audit 1.5.3, the deferred sites): the
    /// message is shown inside the caller's own line ("hair over the equipment: not added (...); the hair passes
    /// through the stowed equipment as before"), so it says in plain words that it is the cloth file's layout, then
    /// the detail. (The details alone were internal: "element size mismatch", "an empty array can't be grown".)
    internal static InvalidDataException Layout(string detail) => new(LayoutWords + detail);
    internal const string LayoutWords = "the cloth file isn't laid out like the game's cloth files: ";

    /// Appends one element's bytes to an array item of plain elements.
    internal static void AppendElement(HavokTagFile t, int arr, byte[] element)
    {
        if (arr <= 0) throw Layout("an empty array can't be grown");
        var it = t.Items[arr];
        int size = t.ItemSize(arr);
        if (element.Length != t.SizeOf(it.Type)) throw Layout("a new array element isn't the size of the array's own");
        var bytes = new byte[size + element.Length];
        t.Data.AsSpan(it.Offset, size).CopyTo(bytes);
        element.CopyTo(bytes, size);
        t.ReplaceItem(arr, bytes, it.Count + 1);
    }
}
