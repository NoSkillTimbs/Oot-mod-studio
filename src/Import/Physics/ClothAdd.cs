using System.Buffers.Binary;
using System.Numerics;
using OotModStudio.Import.Swap;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Physics;

/// Puts simulation meshes of another character's cloth file into the player's, beside his own.
///
/// WHY. A character has ONE cloth file, and the player's holds only what Link wears: a second garment (a skirt beside a
/// tail) has no mesh of his to go on. Havok files refer to objects by number, so a mesh is copied with everything it
/// reaches, its types matched by name; nothing the file had is changed. The game finds bones by name and runs only the
/// meshes the actor's pack lists (<see cref="ClothPack.Rows"/>), so a mesh put in needs both as well.
///
/// <see cref="Put"/> is the plain copy ("Wear the cap" uses it, <see cref="LinkCapCloth"/>); <see cref="Wear"/> first
/// fits the mesh to a garment on the wearer: rest places, lengths, skin, collision shapes, bones, and the player's limits.
internal static class ClothAdd
{
    /// <param name="Collidables">the collision shapes that came along: their name in the donor's file, and here</param>
    public sealed record Merged(byte[] Bphcl, IReadOnlyList<string> Added, IReadOnlyList<string> Replaced, IReadOnlyList<(string From, string Name)> Collidables);

    // ------------------------------------------------------------------ the copy

    /// <param name="file">the wearer's cloth file</param>
    /// <param name="donor">the cloth file the meshes come from</param>
    /// <param name="meshes">which, and the name each gets here</param>
    /// <param name="shapeSuffix">goes after the names of the collision shapes: the wearer has some of those names</param>
    /// <param name="replace">one of his by the same name gives way (else that is refused)</param>
    public static Merged Put(byte[] file, ClothFile donor, IReadOnlyList<(string Mesh, string As)> meshes, string shapeSuffix, bool replace = false)
    {
        var dst = new ClothFile(file);
        var copy = new Copier(donor.Tag, dst.Tag);
        var added = new List<(string From, string As)>(); var replaced = new List<string>();
        var newData = new List<int>(); var newSkeletons = new List<int>();
        var container = dst.ItemObj(dst.Container);
        foreach (var (mesh, name) in meshes)
        {
            var m = donor.Meshes.FirstOrDefault(x => x.Name == mesh) ?? throw new InvalidDataException($"The cloth file it comes from has no {mesh}.");
            if (m.Skeleton == null) throw new InvalidDataException($"{mesh} has no bones.");
            int data = copy.Item(m.Item), skeleton = copy.Item(m.Skeleton.Item);
            copy.Check(mesh);
            if (name != mesh) Rename(dst, data, skeleton, mesh, name);
            if (dst.Meshes.FindIndex(x => x.Name == name) is int at and >= 0 && dst.Meshes[at].Skeleton is { } old)
            {
                if (!replace) throw new InvalidDataException($"The cloth file has a {name} already.");
                SetElement(dst, container, "clothDatas", dst.Meshes[at].Item, data);
                SetElement(dst, Animations(dst), "skeletons", old.Item, skeleton);
                replaced.Add(name);
            }
            else { newData.Add(data); newSkeletons.Add(skeleton); added.Add((mesh, name)); }
        }
        var shapes = NameShapes(dst, donor, copy, shapeSuffix);
        Append(dst, container, "clothDatas", newData);
        Append(dst, container, "collidables", shapes.Select(c => c.Item).ToList());
        Append(dst, Animations(dst), "skeletons", newSkeletons);

        var tail = new LinkCapTail(dst.Phive.Tail);
        var srcTail = new LinkCapTail(donor.Phive.Tail);
        foreach (var (from, name) in added) tail.Add(true, srcTail.Meshes.Objects.First(o => LinkCapTail.Name(o) == from), name);
        foreach (var c in shapes) tail.Add(false, srcTail.Collidables.Objects.First(o => LinkCapTail.Name(o) == c.From), c.Name);
        return new Merged(WithTail(dst.Write(), tail.Write()), added.Select(a => a.As).ToList(), replaced, shapes.Select(c => (c.From, c.Name)).ToList());
    }

    /// The collision shapes the copies reach, under names nothing in the file has yet.
    static List<(string From, string Name, int Item)> NameShapes(ClothFile dst, ClothFile donor, Copier copy, string suffix)
    {
        var taken = dst.Collidables.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var res = new List<(string, string, int)>();
        foreach (var c in donor.Collidables)
        {
            if (!copy.Done.TryGetValue(c.Item, out int item)) continue;
            string name = c.Name + suffix;
            for (int n = 2; !taken.Add(name); n++) name = $"{c.Name}{suffix}_{n}";
            SetName(dst, dst.ItemObj(item), name);
            res.Add((c.Name, name, item));
        }
        return res;
    }

    /// A mesh is found by its name in three places: itself, its skeleton, and its list of transforms.
    static void Rename(ClothFile c, int data, int skeleton, string from, string to)
    {
        SetName(c, c.ItemObj(data), to);
        SetName(c, c.ItemObj(skeleton), "cloth_skeleton_" + to);
        var (sets, n, _) = c.Arr(c.ItemObj(data), "transformSetDefinitions");
        for (int i = 0; i < n; i++)
        {
            var d = c.ItemObj(c.Tag.SlotItem(c.Elem(sets, i).Offset));
            if (c.Str(d, "name") == "cloth_skeleton_" + from) SetName(c, d, "cloth_skeleton_" + to);
        }
    }

    static void SetName(ClothFile c, ClothFile.Obj o, string name)
    {
        int slot = o.Offset + c.Fld(o, "name").Offset;
        c.Tag.SetSlotItem(slot, c.Tag.AddString(name, c.Tag.SlotItem(slot)));
    }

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
        readonly SortedSet<string> _missing = new(StringComparer.Ordinal);
        public readonly Dictionary<int, int> Done = [];

        int Type(int type)
        {
            if (_types.TryGetValue(from.TypeName(type), out int t) && to.SizeOf(t) == from.SizeOf(type)) return t;
            _missing.Add(from.TypeName(type));
            return 1;
        }

        /// A file describes only the kinds of object it holds: one it doesn't know can't be put in.
        public void Check(string mesh)
        {
            if (_missing.Count > 0) throw new InvalidDataException($"{mesh} is made in a way the wearer's cloth file doesn't know ({string.Join(", ", _missing.Take(3))}{(_missing.Count > 3 ? ", ..." : "")}).");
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

    // ------------------------------------------------------------------ a garment on an added mesh

    /// <param name="Donor">the cloth file of the character whose grid is used</param>
    /// <param name="Mesh">its simulation mesh</param>
    /// <param name="As">the name it gets in the wearer's file</param>
    /// <param name="Rest">where each of its particles rests on the wearer (<see cref="GridOf"/> says which particle is where)</param>
    /// <param name="BoneSuffix">goes after the names of the bones it moves, so they are the garment's own</param>
    public sealed record Garment(byte[] Donor, string Mesh, string As, Vector3[] Rest, string BoneSuffix = "_Imp")
    {
        /// The limits for the player (an NPC's numbers fail at his speeds, <see cref="PlayerDress"/>). Null: the grown-up's or
        /// the child's, by the wearer. On adult Link the child's let a raised thigh through the front (up to 35 % of the leg
        /// seen running, against 9 % with the grown-up's).
        public PlayerDress.Settings? Numbers { get; init; }
    }

    /// <param name="Skeleton">the wearer's skeleton with the garment's bones: what the model needs</param>
    /// <param name="Bones">the bones the cloth moves, by their names there: what the drawn garment is weighted to</param>
    public sealed record Worn(byte[] Bphcl, SkeletonMerge Skeleton, IReadOnlyList<string> Bones, IReadOnlyList<(string From, string Name)> Collidables);

    /// A particle of a donor's grid: its direction round the body (0 in front, left positive), its share of the way down, and whether it is fixed.
    public readonly record struct Spot(float Angle, float Down, bool Fixed);

    /// Where each particle of a donor's skirt sits in its grid, so a caller can lay it on a surface of its own.
    public static Spot[] GridOf(byte[] donor, string mesh)
    {
        var m = new GameCloth(donor).Meshes.First(x => x.Name == mesh);
        var ring = m.Rest.Where((_, i) => m.Fixed[i]).ToList();
        var mid = ring.Aggregate(Vector3.Add) / ring.Count;
        float hi = ring.Average(p => p.Y), lo = m.Rest.Min(p => p.Y);
        // the waist is a small ring off the middle of the hem's: each row has a middle of its own
        var hem = m.Rest.Where(p => p.Y < lo + 0.15f * (hi - lo)).ToList(); var foot = hem.Aggregate(Vector3.Add) / hem.Count;
        return m.Rest.Select((p, i) =>
        {
            float down = m.Fixed[i] ? 0 : Math.Clamp((hi - p.Y) / (hi - lo), 0, 1); var c = Vector3.Lerp(mid, foot, down);
            return new Spot(MathF.Atan2(p.X - c.X, p.Z - c.Z), down, m.Fixed[i]);
        }).ToArray();
    }

    /// The wearer's cloth file with the garment on an added mesh.
    public static Worn Wear(byte[] file, PreviewModel wearer, Garment g)
    {
        var fit = new Fitting(g, wearer, new GameCloth(file));
        var put = Put(file, fit.Run(), [(g.Mesh, g.As)], g.BoneSuffix);
        return new Worn(put.Bphcl, fit.Skeleton, fit.Driven, put.Collidables);
    }

    /// Fits one mesh of a donor's cloth file to a garment, in that file; the copy comes after.
    sealed class Fitting
    {
        readonly Garment _g; readonly PreviewModel _wearer; readonly GameCloth _file;
        readonly ClothFile _c; readonly ClothFile.Mesh _mesh; readonly ClothFile.Skeleton _sk; readonly GameCloth.Mesh _old;
        readonly PlayerDress.Settings _set; readonly Matrix4x4[] _was, _now; readonly Vector3[] _rest; readonly int[] _depth;
        public SkeletonMerge Skeleton { get; private set; } = null!;
        public List<string> Driven { get; } = [];

        public Fitting(Garment g, PreviewModel wearer, GameCloth file)
        {
            (_g, _wearer, _file, _rest) = (g, wearer, file, g.Rest);
            _set = g.Numbers ?? (Check.DressCheck.IsAdult(wearer) ? PlayerDress.Adult : PlayerDress.Default);
            _c = new ClothFile(g.Donor);
            _mesh = _c.Meshes.FirstOrDefault(m => m.Name == g.Mesh) ?? throw new InvalidDataException($"The cloth file it comes from has no {g.Mesh}.");
            _sk = _mesh.Skeleton ?? throw new InvalidDataException($"{g.Mesh} has no bones.");
            _old = new GameCloth(_c).Meshes.First(m => m.Name == g.Mesh);
            if (_old.Rest.Length != _rest.Length) throw new ArgumentException($"{g.Mesh} has {_old.Rest.Length} particles, not {_rest.Length}.");
            if (_old.BoneTriangles.Count == 0) throw new InvalidDataException($"{g.Mesh} moves no bones.");
            _was = _c.PoseWorld(_sk); _now = new Matrix4x4[_was.Length]; _depth = Depth();
        }

        public ClothFile Run()
        {
            Bones(); Skin(); Seat(); Places(); Shapes(); Limits(); Poses(); Names();
            return _c;
        }

        int At(ClothFile.Obj o, string f) => o.Offset + _c.Fld(o, f).Offset;
        ClothFile.Obj Sim => _c.ItemObj(_mesh.SimCloths[0]);
        int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(_c.Tag.Data.AsSpan(at));

        /// How many links each particle is from a fixed one.
        int[] Depth()
        {
            var near = _old.Rest.Select(_ => new HashSet<int>()).ToArray();
            for (int t = 0; t < _old.Triangles.Length; t++) { int a = _old.Triangles[t], b = _old.Triangles[t % 3 == 2 ? t - 2 : t + 1]; near[a].Add(b); near[b].Add(a); }
            var d = _old.Fixed.Select(f => f ? 0 : -1).ToArray(); var next = new Queue<int>(Enumerable.Range(0, d.Length).Where(i => d[i] == 0));
            while (next.TryDequeue(out int p)) foreach (int n in near[p]) if (d[n] < 0) { d[n] = d[p] + 1; next.Enqueue(n); }
            return d;
        }

        // ---------------------------------------------------------------- bones

        /// The body's bones are the wearer's; the garment's own come along, each where its piece of the fabric is now.
        void Bones()
        {
            var bones = _wearer.Bones.Select(b => new SkeletonMerge.Bone { Name = b.Name, Parent = b.Parent, Scale = b.Scale, Rotation = b.Rotation, Translation = b.Translation, BindWorld = b.BindWorld, Visible = b.Visible }).ToList();
            var from = new Dictionary<string, int>(StringComparer.Ordinal); var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
            var own = _sk.Bones.Select(b => b.Driven || SkeletonMerge.IsPhysics(b.Name) || _wearer.Bone(b.Name) < 0).ToArray();
            for (int i = 0; i < own.Length; i++) _now[i] = own[i] ? OnFabric(i) : _wearer.Bones[_wearer.Bone(_sk.Bones[i].Name)].BindWorld;
            Aim(own);
            for (int i = 0; i < own.Length; i++)
            {
                var b = _sk.Bones[i];
                if (!own[i]) { from[b.Name] = _wearer.Bone(b.Name); continue; }
                string name = b.Name + _g.BoneSuffix;
                if (bones.Any(x => x.Name == name)) throw new InvalidDataException($"The wearer has a bone {name} already.");
                int parent = b.Parent >= 0 ? from[_sk.Bones[b.Parent].Name] : 0;
                SkeletonMerge.Decompose(_now[i] * Inverse(bones[parent].BindWorld), out var s, out var r, out var t);
                from[b.Name] = bones.Count; renamed[b.Name] = name;
                if (b.Driven) Driven.Add(name);
                bones.Add(new SkeletonMerge.Bone { Name = name, Parent = parent, Scale = s, Rotation = r, Translation = t, BindWorld = _now[i], Added = true, MadeFromName = b.Name, Smooth = true });
            }
            Skeleton = new SkeletonMerge { Bones = bones, TargetBoneCount = _wearer.Bones.Count, FromMadeFrom = from, Renamed = renamed };
        }

        static Matrix4x4 Inverse(Matrix4x4 m) => Matrix4x4.Invert(m, out var i) ? i : Matrix4x4.Identity;

        /// A bone goes with the triangle that moves it (one that nothing moves, with the nearest).
        Matrix4x4 OnFabric(int bone)
        {
            var at = _was[bone].Translation; var tie = _old.BoneTriangles.FirstOrDefault(x => x.Bone == _sk.Bones[bone].Name);
            if (tie.Bone == null) tie = _old.BoneTriangles.MinBy(x => Vector3.DistanceSquared(at, (_old.Rest[x.A] + _old.Rest[x.B] + _old.Rest[x.C]) / 3));
            // it turns with the triangle and keeps its place on it, however much bigger or smaller that got
            Matrix4x4 Place(Vector3[] r) => HairStrands.Triangle(r[tie.A], r[tie.B], r[tie.C]); Matrix4x4 Turn(Vector3[] r) => GameCloth.Frame(r[tie.A], r[tie.B], r[tie.C]);
            var res = _was[bone] * Inverse(Turn(_old.Rest)) * Turn(_rest);
            res.Translation = Vector3.Transform(at, Inverse(Place(_old.Rest)) * Place(_rest));
            return res;
        }

        /// The game turns a bone to look at the next one of its row, as it did at rest: each keeps the axis that did.
        void Aim(bool[] own)
        {
            for (int i = 0; i < own.Length; i++)
            {
                if (!own[i] || !_sk.Bones[i].Driven) continue;
                int kid = _sk.Bones.FindIndex(b => b.Parent == i && b.Driven), p = _sk.Bones[i].Parent;
                var (a, b, by) = kid >= 0 ? (i, kid, i) : p >= 0 && _sk.Bones[p].Driven ? (p, i, i) : (-1, -1, -1);
                if (a < 0) continue;
                var axis = Vector3.TransformNormal(_was[b].Translation - _was[a].Translation, Inverse(_was[by]));
                var looks = Vector3.Normalize(Vector3.TransformNormal(axis, _now[by])); var to = Vector3.Normalize(_now[b].Translation - _now[a].Translation);
                var turn = Vector3.Cross(looks, to); float cos = Math.Clamp(Vector3.Dot(looks, to), -1, 1);
                if (turn.Length() < 1e-5f) continue;
                var at = _now[i].Translation; var m = _now[i]; m.Translation = Vector3.Zero;
                m *= Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(turn), MathF.Acos(cos)); m.Translation = at; _now[i] = m;
            }
        }

        /// The bones on their triangles.
        void Seat()
        {
            var op = _c.ItemObj(_mesh.Operators.First(o => o.Class == "hclSimpleMeshBoneDeformOperator").Item); var (item, n, _) = _c.Arr(op, "localBoneTransforms");
            for (int i = 0; i < n && i < _old.BoneTriangles.Count; i++)
            {
                var (bone, a, b, c) = _old.BoneTriangles[i];
                if (Matrix4x4.Invert(HairStrands.Triangle(_rest[a], _rest[b], _rest[c]), out var inv)) _c.SetMatrix(_c.Elem(item, i).Offset, _now[_sk.Index(bone)] * inv);
            }
        }

        void Poses()
        {
            for (int i = 0; i < _now.Length; i++)
            {
                var b = _sk.Bones[i];
                SkeletonMerge.Decompose(b.Parent >= 0 ? _now[i] * Inverse(_now[b.Parent]) : _now[i], out var s, out var r, out var t);
                _c.SetV4(b.Pose, new Vector4(t, _c.F32(b.Pose + 12))); _c.SetV4(b.Pose + 16, new Vector4(r.X, r.Y, r.Z, r.W)); _c.SetV4(b.Pose + 32, new Vector4(s, _c.F32(b.Pose + 44)));
            }
        }

        void Names()
        {
            foreach (var b in _sk.Bones)
                if (Skeleton.ClothName(b.Name) is { } name && name != b.Name) _c.Tag.SetSlotItem(b.Record, _c.Tag.AddString(name, _c.Tag.SlotItem(b.Record)));
        }

        // ---------------------------------------------------------------- the fabric

        /// The skin that says where each particle belongs: the waist at the top, the thighs further down
        /// (<see cref="PlayerDress.Settings.ThighShare"/>), so a knee that swings forward takes the fabric along.
        void Skin()
        {
            var skin = ClothSkin.Read(_c, _mesh) ?? throw new InvalidDataException($"{_g.Mesh} is skinned in a way the app can't fit.");
            var particle = skin.Particles(_c, _old.Rest); var toModel = skin.SkinToModel(_c);
            var top = skin.Vertices.Where(v => particle.TryGetValue(v.Key, out int p) && _old.Fixed[p]).SelectMany(v => v.Value.Influences).GroupBy(x => x.Sub).MaxBy(x => x.Sum(y => y.W))!.Key;
            string[] legs = ["Leg_1_L", "Leg_1_R", "Leg_2_L", "Leg_2_R"];
            int[]? subs = legs.All(b => _sk.Index(b) >= 0 && _wearer.Bone(b) >= 0) ? legs.Select(b => skin.SubsetOf(_c, b)).ToArray() : null;
            // a skirt hangs on the hips: the spine turns against them at every step
            if (subs != null && _sk.Index("Waist") >= 0) top = skin.SubsetOf(_c, "Waist");
            foreach (var (i, v) in skin.Vertices)
            {
                var x = Vector3.Transform(ClothSkin.Unpack(v.Packed), toModel);
                int p = particle.TryGetValue(i, out int q) ? q : Enumerable.Range(0, _rest.Length).MinBy(k => Vector3.DistanceSquared(_old.Rest[k], x));
                ClothSkin.Pack(_rest[p]).CopyTo(v.Packed, 0);
                v.Influences = _old.Fixed[p] || subs == null ? [(top, 255)] : Legs(_rest[p], top, subs);
            }
            bool four = _c.Arr(_c.Sub(_c.ItemObj(skin.Operator), "objectSpaceDeformer"), "fourBlendEntries").Count > 0;
            if (four) skin.Write(_c); else skin.WriteInPlace(_c);
            // skin space is model space from here on
            var (matrices, _, _) = _c.Arr(_c.ItemObj(skin.Operator), "boneFromSkinMeshTransforms");
            for (int k = 0; k < skin.Subset.Count; k++) _c.SetMatrix(_c.Elem(matrices, k).Offset, Inverse(_now[skin.Subset[k]]));
            if (subs != null) foreach (var b in legs.Append("Waist").Where(b => _sk.Index(b) >= 0)) ClothCollidables.MarkRead(_c, _mesh, _sk.Index(b), "hclObjectSpaceSkinPOperator");
        }

        List<(int, int)> Legs(Vector3 p, int top, int[] subs)
        {
            var set = _set; Vector3 J(string b) => _wearer.Bones[_wearer.Bone(b)].BindWorld.Translation;
            float hip = J("Leg_1_L").Y, knee = J("Leg_2_L").Y, ankle = _wearer.Bone("Ankle_L") >= 0 ? J("Ankle_L").Y : 2 * knee - hip;
            float down = MathF.Min(1, Math.Clamp((hip - p.Y) / (hip - knee), 0, 1) / set.FullBy), below = Math.Clamp((knee - p.Y) / (knee - ankle), 0, 1);
            float share = set.ThighShare * down * (1 - (1 - set.ThighHem) * below), shin = set.ShinShare * below;
            // behind the legs the fabric goes with a shin that kicks up
            if (set.ShinBack > 0) shin = (set.ShinShare + (set.ShinBack - set.ShinShare) * Math.Clamp(0.5f - (p.Z - J("Leg_1_L").Z) / 0.12f, 0, 1)) * MathF.Min(1, 2.5f * below);
            shin *= share;
            float dl = MathF.Abs(p.X - J("Leg_2_L").X), dr = MathF.Abs(p.X - J("Leg_2_R").X), left = Math.Clamp(0.5f + (dr - dl) / MathF.Max(1e-4f, dr + dl) / set.Middle, 0, 1);
            var res = new List<(int, int)> { (top, (int)MathF.Round(255 * (1 - share))) };
            void Add(int k, float w) { if (w > 0.004f) res.Add((subs[k], (int)MathF.Round(255 * w))); }
            // four bones at most: the shin of the nearer leg only
            Add(0, (share - shin) * left); Add(1, (share - shin) * (1 - left)); Add(left >= 0.5f ? 2 : 3, shin);
            return res;
        }

        /// The rest places, and every length that follows from them.
        void Places()
        {
            var (poses, np, _) = _c.Arr(Sim, "simClothPoses");
            for (int i = 0; i < np; i++)
            {
                var (pos, n, _) = _c.Arr(_c.ItemObj(_c.Tag.SlotItem(_c.Elem(poses, i).Offset)), "positions");
                for (int k = 0; k < n && k < _rest.Length; k++) { int at = _c.Elem(pos, k).Offset; _c.SetV4(at, new Vector4(_rest[k], _c.F32(at + 12))); }
            }
            foreach (var list in new[] { "staticConstraintSets", "antiPinchConstraintSets" })
            {
                var (sets, n, _) = _c.Arr(Sim, list);
                for (int i = 0; i < n; i++) if (_c.ItemObj(_c.Tag.SlotItem(_c.Elem(sets, i).Offset)) is var set && _c.Has(set, "links")) Links(set);
            }
        }

        void Links(ClothFile.Obj set)
        {
            var (links, n, _) = _c.Arr(set, "links");
            void Times(ClothFile.Obj e, string f, float k) { if (_c.Has(e, f) && _c.F32(At(e, f)) is var v && MathF.Abs(v) < 1e6f) _c.SetF32(At(e, f), v * k); }
            for (int i = 0; i < n; i++)
            {
                var e = _c.Elem(links, i); int a = U16(At(e, "particleA")), b = U16(At(e, "particleB"));
                float was = Vector3.Distance(_old.Rest[a], _old.Rest[b]), k = was > 1e-6f ? Vector3.Distance(_rest[a], _rest[b]) / was : 1;
                foreach (var f in new[] { "restLength", "bendMinLength", "stretchMaxLength" }) Times(e, f, k);
                if (_c.Has(e, "weightD")) Fold(e, a, b, U16(At(e, "particleC")), U16(At(e, "particleD")));
                // a curvature is one over a length
                Times(e, "restCurvature", 1 / Math.Clamp(k, 0.2f, 5));
            }
        }

        /// The fold over an edge a-b: how much each of its four corners counts comes from where the two others stand to it.
        void Fold(ClothFile.Obj e, int a, int b, int p, int q)
        {
            var ab = _rest[b] - _rest[a]; float l = ab.LengthSquared(); if (l < 1e-10f) return;
            float Foot(int x) => Vector3.Dot(_rest[x] - _rest[a], ab) / l;
            float hp = Vector3.Distance(_rest[p], _rest[a] + ab * Foot(p)), hq = Vector3.Distance(_rest[q], _rest[a] + ab * Foot(q)); if (hp + hq < 1e-6f) return;
            float wp = hq / (hp + hq), wq = 1 - wp, s = wp * Foot(p) + wq * Foot(q);
            foreach (var (f, w) in new[] { ("weightA", 1 - s), ("weightB", s), ("weightC", -wp), ("weightD", -wq) }) _c.SetF32(At(e, f), w);
        }

        // ---------------------------------------------------------------- the body it hangs on

        /// The wearer's own leg shapes take the place of the donor's; her others go with their joints.
        void Shapes()
        {
            var map = _c.Sub(Sim, "collidableTransformMap"); var (bones, _, _) = _c.Arr(map, "transformIndices"); var (offsets, _, _) = _c.Arr(map, "offsets"); var (items, _, _) = _c.Arr(Sim, "perInstanceCollidables");
            var kinds = _c.Collidables.ToDictionary(c => c.Item, c => c.Shape); int Item(int k) => _c.Tag.SlotItem(_c.Elem(items, k).Offset);
            foreach (var (bone, index, offset) in _old.Colliders.Select(c => (c.Bone, c.Index, c.Offset)).Concat(_old.Planes.Select(c => (c.Bone, c.Index, c.Offset))))
            {
                int b = _sk.Index(bone); if (b < 0) continue;
                var world = offset * _was[b]; world.Translation += _now[b].Translation - _was[b].Translation;
                _c.SetMatrix(_c.Elem(offsets, index).Offset, world * Inverse(_now[b]));
            }
            static bool Leg(string b) => b.StartsWith("Leg_", StringComparison.Ordinal);
            var his = _file.Meshes.Select(m => m.Colliders.Where(c => Leg(c.Bone) && _sk.Index(c.Bone) >= 0).ToList()).MaxBy(l => l.Count) ?? [];
            // a place for each of his, on the same bone where she has one
            var free = _old.Colliders.Where(c => (Leg(c.Bone) || c.Bone.StartsWith("Ankle_", StringComparison.Ordinal)) && kinds[Item(c.Index)] == "hclCapsuleShape").ToList();
            var late = new List<GameCloth.Collider>();
            // the drawn fabric sags between its particles, so the garment's own copies stand off the legs a little
            float margin = _set.LegMargin + _set.MarginSpacing * Gap();
            void Take(GameCloth.Collider at, GameCloth.Collider c)
            {
                free.Remove(at); int b = _sk.Index(c.Bone);
                ClothCollidables.WriteShape(_c, Item(at.Index), new(at.Name, c.Start, c.End, c.Radius + margin));
                _c.SetMatrix(_c.Elem(offsets, at.Index).Offset, c.Offset);
                BinaryPrimitives.WriteUInt32LittleEndian(_c.Tag.Data.AsSpan(_c.Elem(bones, at.Index).Offset), (uint)b);
                ClothCollidables.MarkRead(_c, _mesh, b, "hclSimulateOperator");
            }
            foreach (var c in his.OrderByDescending(c => c.Radius)) if (free.FirstOrDefault(f => f.Bone == c.Bone) is { } at) Take(at, c); else late.Add(c);
            foreach (var c in late) if (free.Count > 0) Take(free[0], c);
        }

        /// The player's limits, and no particle pushed at rest: the garment rests as it was drawn.
        void Limits()
        {
            var set = _set; float length = _rest.Max(p => p.Y) - _rest.Min(p => p.Y), room = MathF.Min(set.Range, MathF.Max(0.02f, set.RangeShare * length)); int deep = Math.Max(1, _depth.Max());
            foreach (var l in _old.Locals)
            {
                if (l.MaxDistance > 0) _c.SetF32(l.MaxOffset, room * MathF.Min(1, 2f * _depth[l.Particle] / deep));
                if (l.StiffnessOffset >= 0) _c.SetF32(l.StiffnessOffset, set.RangeStiffness);
            }
            foreach (int at in _old.SetStiffnessOffsets) _c.SetF32(at, set.RangeStiffness);
            float Free(int p) => _old.Fixed[p] ? 0 : _old.InvMass[p];
            for (int k = 0; k < _old.Links.Count; k++)
                if (Free(_old.Links[k].A) + Free(_old.Links[k].B) is > 0 and var w && _old.Links[k].Stiffness * w < set.LinkStiffness) _c.SetF32(_old.LinkStiffnessOffsets[k], set.LinkStiffness / w);
            _c.SetF32(_old.DampingOffset, MathF.Max(_old.Damping, set.Damping));
            if (_old.SurfaceDensityOffset >= 0) _c.SetF32(_old.SurfaceDensityOffset, MathF.Max(_old.SurfaceDensity, set.Density));
            Balls();
        }

        /// How far apart the particles are.
        float Gap() => _old.Links.Where(l => !(_old.Fixed[l.A] && _old.Fixed[l.B])).Select(l => Vector3.Distance(_rest[l.A], _rest[l.B])).DefaultIfEmpty(0.05f).Average();

        /// As wide as the fabric is apart, so a knee doesn't pass between two; smaller, or blind to a shape, where it rests against one.
        void Balls()
        {
            float gap = Gap(), ball = _set.BallSpacing > 0 ? _set.BallSpacing * gap : MathF.Min(0.6f * gap, 0.035f), most = 0;
            var shapes = new GameCloth(_c).Meshes.First(m => m.Name == _g.Mesh).Colliders; var (masks, nm, _) = _c.Arr(Sim, "staticCollisionMasks");
            for (int p = 0; p < _rest.Length; p++)
            {
                float r = _old.Radius[p] > 0 ? ball : 0; uint mask = _old.Masks[p];
                foreach (var s in shapes)
                {
                    if (s.Index > 31 || (mask >> s.Index & 1) == 0) continue;
                    var w = s.Offset * _now[_sk.Index(s.Bone)]; float space = ToSegment(_rest[p], Vector3.Transform(s.Start, w), Vector3.Transform(s.End, w)) - s.Radius;
                    if (space >= r) continue;
                    if (space > 0.004f) r = space; else mask &= ~(1u << s.Index);
                }
                _c.SetF32(_old.RadiusOffsets[p], r); most = MathF.Max(most, r);
                if (p < nm) BinaryPrimitives.WriteUInt32LittleEndian(_c.Tag.Data.AsSpan(_c.Elem(masks, p).Offset), mask);
            }
            if (_c.Has(Sim, "maxParticleRadius")) _c.SetF32(At(Sim, "maxParticleRadius"), most);
        }

        static float ToSegment(Vector3 p, Vector3 a, Vector3 b)
        {
            var d = b - a; float l = d.LengthSquared();
            return Vector3.Distance(p, l > 1e-12f ? a + d * Math.Clamp(Vector3.Dot(p - a, d) / l, 0, 1) : a);
        }
    }
}
