using System.Buffers.Binary;
using System.Numerics;

namespace OotModStudio.Import.Physics;

/// What a game cloth file (.bphcl: <see cref="PhiveFile"/> around a Havok hclClothContainer + hkaAnimationContainer)
/// holds, as far as a model swap cares.
///
/// Findings (vanilla 1.1.1, all 171 Phive/Cloth files):
///  * Every simulation mesh (hclClothData "SimulationMesh_Skirt", ...) has its own transform set; its transforms are
///    the bones of the hkSkeleton "cloth_skeleton_&lt;mesh name&gt;" in the animation container: a SUBSET of the model's
///    skeleton (Root, Skl_Root, Spine_1, ..., the Ph_* bones), with its own parent indices and a reference pose equal to
///    the model's bind pose. Operators address bones only by index into that cloth skeleton; nothing in the file indexes
///    the BFRES skeleton, so the game must bind cloth-skeleton bones to model bones BY NAME.
///  * Bones are read (body bones and the fixed root of each chain feed the skinning of the simulation mesh) or written
///    (hclSimpleMeshBoneDeformOperator.triangleBonePairs: boneOffset = cloth-skeleton bone index * 64, the bone's
///    transform taken from a simulated triangle) - the Ph_* bones the cloth drives.
///  * Bone-relative data that assumes the model's bind pose: hclObjectSpaceSkin*Operator.boneFromSkinMeshTransforms
///    (= inverse bind world of each transformSubset bone), hclBoneSpaceSkin*Operator local positions (bone space),
///    hclSimClothData.collidableTransformMap.offsets (collidable relative to a bone), hkSkeleton.referencePose (locals).
///  * Collidables (hclCollidable "Collidable_&lt;Bone&gt;[_n]": capsules/spheres/...) live in the container; each sim mesh
///    lists the ones it uses (perInstanceCollidables) and attaches each to a cloth-skeleton bone with an offset
///    (collidableTransformMap). Particles collide with collidable i when bit i of their staticCollisionMasks entry is set.
///  * The file never names its model: the game picks it by path (actor pack ControllerSetParam ClothList
///    "Work/Phive/Cloth/&lt;Model&gt;.phcl" = romfs Phive/Cloth/&lt;Model&gt;.Nin_Ounce_NVN2.bphcl).
public sealed class ClothFile
{
    public PhiveFile Phive { get; }
    public HavokTagFile Tag => Phive.Tag;

    public readonly record struct Obj(int Offset, int Type);

    public sealed class Bone
    {
        public required string Name { get; set; }
        public required int Parent { get; init; }
        /// DATA offset of the hkBone record (its name slot is at +0).
        public required int Record { get; init; }
        /// DATA offset of the hkQsTransform reference pose (translation, rotation xyzw, scale; 16 bytes each).
        public required int Pose { get; init; }
        public bool Driven { get; set; }
    }

    public sealed class Skeleton
    {
        public required string Name { get; init; }
        public required int Item { get; init; }
        public List<Bone> Bones { get; } = [];
        public int Index(string bone) => Bones.FindIndex(b => b.Name == bone);
    }

    public sealed class Mesh
    {
        public required string Name { get; init; }
        public required int Item { get; init; }
        public Skeleton? Skeleton { get; set; }
        /// Operator objects (item index, class name).
        public List<(int Item, string Class)> Operators { get; } = [];
        /// hclSimClothData items.
        public List<int> SimCloths { get; } = [];
    }

    public sealed record Collidable(string Name, int Item, string Shape);

    public List<Skeleton> Skeletons { get; } = [];
    public List<Mesh> Meshes { get; } = [];
    public List<Collidable> Collidables { get; } = [];
    /// The hclClothContainer item.
    public int Container { get; }

    public ClothFile(byte[] bphcl) : this(new PhiveFile(bphcl)) { }

    /// Why a cloth file with no cloth in it can't be read (warnings audit 1.5.3, the deferred sites). It is shown
    /// inside the caller's own line, which names the file and what happens next ("The made-from character's cloth
    /// physics couldn't be brought over (...); the model is built without it.", "hair over the equipment: not added
    /// (...)"), so it says what is wrong in plain words first and keeps the Havok name for whoever looks further.
    /// (Was "No hclClothContainer in this file".)
    internal const string NoCloth = "the cloth file holds no cloth data: no hclClothContainer";

    public ClothFile(PhiveFile phive)
    {
        Phive = phive;
        var t = Tag;
        var root = ItemObj(1);
        var (nv, nvCount, _) = Arr(root, "namedVariants");
        int container = 0, anims = 0;
        for (int i = 0; i < nvCount; i++)
        {
            var e = Elem(nv, i);
            string cls = Str(e, "className");
            int target = t.SlotItem(e.Offset + Fld(e, "variant").Offset);
            if (cls == "hclClothContainer") container = target;
            else if (cls == "hkaAnimationContainer") anims = target;
        }
        if (container == 0) throw new InvalidDataException(NoCloth);
        Container = container;

        if (anims != 0)
        {
            var (sk, n, _) = Arr(ItemObj(anims), "skeletons");
            for (int i = 0; i < n; i++)
            {
                int si = t.SlotItem(Elem(sk, i).Offset);
                var so = ItemObj(si);
                var s = new Skeleton { Name = Str(so, "name"), Item = si };
                var (pa, np, _) = Arr(so, "parentIndices");
                var (bo, nb, _) = Arr(so, "bones");
                var (rp, _, _) = Arr(so, "referencePose");
                for (int b = 0; b < nb; b++)
                {
                    var bone = Elem(bo, b);
                    s.Bones.Add(new Bone
                    {
                        Name = Str(bone, "name"), Record = bone.Offset,
                        Parent = b < np ? BinaryPrimitives.ReadInt16LittleEndian(t.Data.AsSpan(Elem(pa, b).Offset)) : -1,
                        Pose = rp > 0 ? Elem(rp, b).Offset : 0,
                    });
                }
                Skeletons.Add(s);
            }
        }

        var co = ItemObj(container);
        var (cl, nc, _) = Arr(co, "collidables");
        for (int i = 0; i < nc; i++)
        {
            int ci = t.SlotItem(Elem(cl, i).Offset);
            var c = ItemObj(ci);
            int shape = t.SlotItem(c.Offset + Fld(c, "shape").Offset);
            Collidables.Add(new Collidable(Str(c, "name"), ci, shape > 0 ? t.TypeName(t.Items[shape].Type) : ""));
        }
        var (cd, nd, _) = Arr(co, "clothDatas");
        for (int i = 0; i < nd; i++)
        {
            int di = t.SlotItem(Elem(cd, i).Offset);
            var d = ItemObj(di);
            var m = new Mesh { Name = Str(d, "name"), Item = di };
            m.Skeleton = Skeletons.FirstOrDefault(s => s.Name == "cloth_skeleton_" + m.Name);
            var (ops, no, _) = Arr(d, "operators");
            for (int k = 0; k < no; k++)
            {
                int oi = t.SlotItem(Elem(ops, k).Offset);
                if (oi > 0) m.Operators.Add((oi, t.Types[t.Items[oi].Type]!.Name));
            }
            var (sc, ns, _) = Arr(d, "simClothDatas");
            for (int k = 0; k < ns; k++) if (t.SlotItem(Elem(sc, k).Offset) is int s and > 0) m.SimCloths.Add(s);
            Meshes.Add(m);
            if (m.Skeleton != null)
                foreach (var (oi, cls) in m.Operators.Where(o => o.Class == "hclSimpleMeshBoneDeformOperator"))
                {
                    var op = ItemObj(oi);
                    var (pairs, npairs, ptype) = Arr(op, "triangleBonePairs");
                    var bf = t.Field(ptype, "boneOffset")!.Value;
                    for (int p = 0; p < npairs; p++)
                    {
                        int bi = BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(Elem(pairs, p).Offset + bf.Offset)) / 64;
                        if (bi < m.Skeleton.Bones.Count) m.Skeleton.Bones[bi].Driven = true;
                    }
                }
        }
    }

    /// Every bone name the cloth uses (all cloth skeletons).
    public IEnumerable<string> BoneNames => Skeletons.SelectMany(s => s.Bones).Select(b => b.Name).Distinct();
    /// Bones the cloth writes (driven by simulated triangles).
    public IEnumerable<string> DrivenBones => Skeletons.SelectMany(s => s.Bones).Where(b => b.Driven).Select(b => b.Name).Distinct();

    // ------------------------------------------------------------------ navigation helpers

    public Obj ItemObj(int item) => new(Tag.Items[item].Offset, Tag.Items[item].Type);

    public (int Offset, int Type) Fld(Obj o, string name) =>
        Tag.Field(o.Type, name) ?? throw new InvalidDataException($"{Tag.TypeName(o.Type)} has no field {name}");

    public bool Has(Obj o, string name) => Tag.Field(o.Type, name) != null;

    public Obj Sub(Obj o, string name) { var f = Fld(o, name); return new(o.Offset + f.Offset, f.Type); }

    public string Str(Obj o, string name) => Tag.ItemString(Tag.SlotItem(o.Offset + Fld(o, name).Offset));

    /// An array field: (item, count, element type); item 0 when empty.
    public (int Item, int Count, int ElementType) Arr(Obj o, string name)
    {
        int item = Tag.SlotItem(o.Offset + Fld(o, name).Offset);
        if (item <= 0 || item >= Tag.Items.Count) return (0, 0, 0);
        return (item, Tag.Items[item].Count, Tag.Items[item].Type);
    }

    public Obj Elem(int arrayItem, int i)
    {
        var it = Tag.Items[arrayItem];
        return new(it.Offset + i * Tag.SizeOf(it.Type), it.Type);
    }

    public float F32(int dataOffset) => BinaryPrimitives.ReadSingleLittleEndian(Tag.Data.AsSpan(dataOffset));
    public void SetF32(int dataOffset, float v) => BinaryPrimitives.WriteSingleLittleEndian(Tag.Data.AsSpan(dataOffset), v);

    /// An hkMatrix4 (16 floats, column-major in Havok = rows of a System.Numerics row-vector matrix).
    public Matrix4x4 Matrix(int o) => new(F32(o), F32(o + 4), F32(o + 8), F32(o + 12), F32(o + 16), F32(o + 20), F32(o + 24), F32(o + 28),
                                          F32(o + 32), F32(o + 36), F32(o + 40), F32(o + 44), F32(o + 48), F32(o + 52), F32(o + 56), F32(o + 60));

    public void SetMatrix(int o, Matrix4x4 m)
    {
        float[] v = [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
        for (int i = 0; i < 16; i++) SetF32(o + i * 4, v[i]);
    }

    public Vector4 V4(int o) => new(F32(o), F32(o + 4), F32(o + 8), F32(o + 12));
    public void SetV4(int o, Vector4 v) { SetF32(o, v.X); SetF32(o + 4, v.Y); SetF32(o + 8, v.Z); SetF32(o + 12, v.W); }

    /// A reference pose entry as a local matrix (scale, rotation, translation; row vectors).
    public Matrix4x4 PoseLocal(Bone b)
    {
        var tr = V4(b.Pose); var q = V4(b.Pose + 16); var s = V4(b.Pose + 32);
        return Preview.PreviewModel.Local(new Vector3(s.X, s.Y, s.Z), Quaternion.Normalize(new Quaternion(q.X, q.Y, q.Z, q.W)), new Vector3(tr.X, tr.Y, tr.Z));
    }

    /// Model-space reference pose of every bone of a cloth skeleton.
    public Matrix4x4[] PoseWorld(Skeleton s)
    {
        var w = new Matrix4x4[s.Bones.Count];
        for (int i = 0; i < w.Length; i++) { var l = PoseLocal(s.Bones[i]); int p = s.Bones[i].Parent; w[i] = p >= 0 && p < i ? l * w[p] : l; }
        return w;
    }

    public byte[] Write() => Phive.Write();
}
