using System.Buffers.Binary;
using System.Numerics;
using OotModStudio.Import.Physics;
using OotModStudio.Import.Write;

namespace OotModStudio.Import.Swap;

/// One bone of a game model as stored (FSKL bone, 0x58 bytes).
public sealed record RawBone(int Index, string Name, int Parent, int Smooth, int Rigid, Vector3 Translation, Vector4 Rotation, Vector3 Scale)
{
    public bool Skinned => Smooth >= 0 || Rigid >= 0;
}

/// The character's game model made into a player model: the same file with Link's bones that the player's code and
/// equipment look up appended (no skinning matrices, so every mesh, material, matrix and vertex stays as it was), a
/// few unskinned attach bones given Link's placement, and renamed to its new fmdb.
public static class PlayerModel
{
    const int BoneSize = 0x58;

    public static List<RawBone> Bones(byte[] plainBfres)
    {
        var img = new BfresImage(plainBfres);
        int fmdl = img.Ptr(0x28), sk = img.Ptr(fmdl + 24);
        int n = img.U16(sk + 0x38), arr = img.Ptr(sk + 0x10);
        var res = new List<RawBone>(n);
        for (int i = 0; i < n; i++)
        {
            int o = arr + i * BoneSize;
            float F(int at) => BinaryPrimitives.ReadSingleLittleEndian(img.Data.AsSpan(o + at));
            short S(int at) => BinaryPrimitives.ReadInt16LittleEndian(img.Data.AsSpan(o + at));
            res.Add(new RawBone(i, img.InlineString(img.U64(o)) ?? $"#{i}", S(0x22), S(0x24), S(0x26),
                new Vector3(F(0x4C), F(0x50), F(0x54)), new Vector4(F(0x3C), F(0x40), F(0x44), F(0x48)), new Vector3(F(0x30), F(0x34), F(0x38))));
        }
        return res;
    }

    public sealed class Report
    {
        public int BonesBefore, BonesAfter, Smooth, Rigid;
        public List<string> Added { get; } = [];
        public List<string> Placed { get; } = [];
        /// Bones moved by an attach offset (<see cref="MoveBones"/>), and the offsets left out with why.
        public List<string> Moved { get; } = [];
        public List<string> NotMoved { get; } = [];
    }

    /// <param name="character">the character's plain model</param>
    /// <param name="link">Link's plain model (same age)</param>
    /// <param name="add">Link bones to append, parents first (each parent is a character bone or earlier in the list)</param>
    /// <param name="place">character bones that take Link's local placement (unskinned attach bones)</param>
    /// <param name="materialRenames">character materials to rename (old -> new), see <see cref="SwapMaterials"/></param>
    /// <param name="moves">unskinned bones to move (equipment attach points), see <see cref="MoveBones"/></param>
    /// <param name="turns">unskinned bones to turn (degrees, see <see cref="MoveBones"/>)</param>
    public static byte[] Build(byte[] character, byte[] link, IReadOnlyList<string> add, IReadOnlyCollection<string> place, string modelProject, string fmdb, out Report report,
                               IReadOnlyDictionary<string, string>? materialRenames = null, IReadOnlyDictionary<string, Vector3>? moves = null, IReadOnlyDictionary<string, Vector3>? turns = null)
    {
        var cb = Bones(character); var lb = Bones(link);
        var lbByName = lb.ToDictionary(b => b.Name, StringComparer.Ordinal);
        var img = new BfresImage(character);
        int fmdl = img.Ptr(0x28), sk = img.Ptr(fmdl + 24);
        int ns = img.U16(sk + 0x3A), nr = img.U16(sk + 0x3C), oldInv = img.Ptr(sk + 0x20);

        // ---- the merge SkeletonWriter writes: the character's bones exactly as stored, then Link's (no matrices)
        var bones = new List<SkeletonMerge.Bone>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var b in cb)
        {
            bones.Add(new SkeletonMerge.Bone { Name = b.Name, Parent = b.Parent, Scale = b.Scale, Rotation = Quaternion.Identity, Translation = b.Translation, BindWorld = Matrix4x4.Identity });
            index.TryAdd(b.Name, b.Index);
        }
        foreach (var name in add)
        {
            if (index.ContainsKey(name)) throw new ArgumentException($"{name} is already one of the character's bones");
            if (!lbByName.TryGetValue(name, out var l)) throw new ArgumentException($"{name} isn't one of Link's bones");
            string parentName = l.Parent >= 0 ? lb[l.Parent].Name : "";
            if (!index.TryGetValue(parentName, out int parent)) throw new ArgumentException($"{name}: its parent {parentName} is neither the character's nor added before it");
            index[name] = bones.Count;
            bones.Add(new SkeletonMerge.Bone { Name = name, Parent = parent, Scale = l.Scale, Rotation = Quaternion.Identity, Translation = l.Translation, BindWorld = Matrix4x4.Identity, Added = true, Smooth = false });
        }
        var merge = new SkeletonMerge
        {
            Bones = bones, TargetBoneCount = cb.Count,
            FromMadeFrom = new Dictionary<string, int>(), Renamed = new Dictionary<string, string>(),
        };
        var merged = SkeletonWriter.Apply(character, merge, out var rep);
        if (rep.AddedSmooth != 0 || rep.JointsMoved != 0) throw new InvalidOperationException($"The skeleton writer changed more than asked ({rep})");

        // ---- exact bytes: Link's stored transform and flags for the added and placed bones, the character's inverse binds
        var mi = new BfresImage(merged);
        int mfmdl = mi.Ptr(0x28), msk = mi.Ptr(mfmdl + 24), marr = mi.Ptr(msk + 0x10), minv = mi.Ptr(msk + 0x20);
        int larr; { var li = new BfresImage(link); int lf = li.Ptr(0x28), ls = li.Ptr(lf + 24); larr = li.Ptr(ls + 0x10); }
        void CopyTransform(int to, RawBone from) => link.AsSpan(larr + from.Index * BoneSize + 0x2C, BoneSize - 0x2C).CopyTo(merged.AsSpan(marr + to * BoneSize + 0x2C));
        foreach (var name in add) CopyTransform(index[name], lbByName[name]);
        report = new Report { BonesBefore = cb.Count, BonesAfter = bones.Count, Smooth = ns, Rigid = nr };
        report.Added.AddRange(add);
        HashSet<int>? drawn = null;
        foreach (var name in place)
        {
            var c = cb.First(b => b.Name == name);
            if (c.Skinned && (drawn ??= DrawnBones(Preview.PreviewModelLoader.Load(character))).Contains(c.Index)) throw new ArgumentException($"{name} has skinned vertices; moving it would move the mesh");
            CopyTransform(c.Index, lbByName[name]);
            report.Placed.Add(name);
        }
        character.AsSpan(oldInv, ns * 48).CopyTo(merged.AsSpan(minv));

        var named = SwapMaterials.Rename(merged, $"{modelProject}.{fmdb}", fmdb, materialRenames ?? new Dictionary<string, string>());
        return moves is { Count: > 0 } || turns is { Count: > 0 } ? MoveBones(named, moves ?? new Dictionary<string, Vector3>(), report, turns) : named;
    }

    /// Moves bones of a model by deltas in its model space (metres): each delta is turned into the bone's parent
    /// space with the parent's bind-world transform and added to the bone's stored translation, so the bone's
    /// bind-world position moves by exactly that much; its rotation stays and the bones under it move with it.
    /// Only unskinned bones move (a skinned one would drag the mesh); a bone the model lacks, or a skinned one, is
    /// left out (<see cref="Report.NotMoved"/> says why). The deltas are worked out from the model as it was, so
    /// moving a bone and one under it adds up.
    /// A turn (<paramref name="turns"/>: degrees about the model's X, Y and Z, X first, see
    /// <see cref="EquipmentOffsets.Point.Turn"/>) turns the bone about its own place in model space before the move:
    /// its stored rotation is written again (as Euler XYZ or a quaternion, the way the skeleton keeps them) and its
    /// translation stays where the move puts it. Without a turn the stored rotation's bytes are not touched.
    /// <paramref name="had"/>: the moves and turns the model already has, taken back out first.
    /// <paramref name="holdDrawn"/>: a bone only carrying bones the mesh uses (the mask point, which the face hangs under)
    /// moves too, and those bones stay where they are.
    public static byte[] MoveBones(byte[] plainBfres, IReadOnlyDictionary<string, Vector3> moves, Report? report = null, IReadOnlyDictionary<string, Vector3>? turns = null,
                                   IReadOnlyDictionary<string, EquipmentOffsets.Point>? had = null, bool holdDrawn = false)
    {
        var bones = Bones(plainBfres);
        var model = Preview.PreviewModelLoader.Load(plainBfres);
        var res = plainBfres.ToArray();
        var img = new BfresImage(res);
        int fmdl = img.Ptr(0x28), sk = img.Ptr(fmdl + 24), arr = img.Ptr(sk + 0x10);
        turns ??= new Dictionary<string, Vector3>();
        bool? euler = null;
        HashSet<int>? drawnOn = null;
        foreach (var name in moves.Keys.Concat(turns.Keys).Concat(had?.Keys ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (name == OcarinaHold.Point) continue;   // in the clips, not the model
            var delta = moves.GetValueOrDefault(name);
            var turn = turns.GetValueOrDefault(name);
            var old = had?.GetValueOrDefault(name) ?? default;
            bool turned = !EquipmentOffsets.IsZeroTurn(turn) || !EquipmentOffsets.IsZeroTurn(old.Turn);
            if (EquipmentOffsets.IsZero(delta - old.Offset) && EquipmentOffsets.SameTurn(turn, old.Turn)) continue;
            var b = bones.FirstOrDefault(x => x.Name == name);
            if (b == null) { report?.NotMoved.Add($"{name}: the model has no bone of that name"); continue; }
            // a bone with a skinning matrix moves the vertices on it; one whose only vertices (here and under it) are
            // the writer's empty placeholders (BfresBuilder: a zero-area triangle at a game part's first vertex, with
            // that part's skinning, so a kept part name still resolves) moves nothing that is drawn
            if (holdDrawn ? Drawn().Contains(b.Index) : b.Skinned && (Drawn().Contains(b.Index) || DrawnUnder(b.Index)))
            { report?.NotMoved.Add($"{name}: it has skinned vertices, so moving it would move the mesh"); continue; }
            var parent = b.Parent >= 0 ? model.Bones[b.Parent].BindWorld : Matrix4x4.Identity;
            if (!Matrix4x4.Invert(parent, out var inv)) { report?.NotMoved.Add($"{name}: its parent's transform can't be inverted"); continue; }
            int o = arr + b.Index * BoneSize + 0x4C;
            if (!turned)
            {
                // a move only: exactly as before (the stored translation plus the delta in the parent's frame)
                var local = Vector3.TransformNormal(delta - old.Offset, inv);
                for (int k = 0; k < 3; k++)
                {
                    var span = res.AsSpan(o + k * 4, 4);
                    BinaryPrimitives.WriteSingleLittleEndian(span, BinaryPrimitives.ReadSingleLittleEndian(span) + local[k]);
                }
                ClearZeroFlags(res, arr + b.Index * BoneSize, rotation: false);
                report?.Moved.Add(name);
                if (holdDrawn) Hold(b.Index, model.Bones[b.Index].BindWorld * Matrix4x4.CreateTranslation(delta - old.Offset));
                continue;
            }
            // turned: the bone's new rest world, back into its parent's frame; its scale stays as stored
            var world = EquipmentOffsets.Placed(EquipmentOffsets.Unplaced(model.Bones[b.Index].BindWorld, old.Offset, old.Turn), delta, turn);
            var localM = world * inv;
            if (!Place(b.Index, localM)) { report?.NotMoved.Add($"{name}: its turned transform can't be taken apart"); continue; }
            report?.Moved.Add(name);
            if (holdDrawn) Hold(b.Index, world);
        }
        return res;

        // the drawn bones right under a moved one keep their place in the model
        void Hold(int parent, Matrix4x4 parentWorld)
        {
            if (!Matrix4x4.Invert(parentWorld, out var back)) return;
            for (int c = 0; c < model.Bones.Count; c++)
                if (model.Bones[c].Parent == parent && (Drawn().Contains(c) || DrawnUnder(c))) Place(c, model.Bones[c].BindWorld * back);
        }

        bool Place(int bone, Matrix4x4 localM)
        {
            int o = arr + bone * BoneSize + 0x4C;
            if (!Matrix4x4.Decompose(localM, out _, out var q, out var t)) return false;
            euler ??= Preview.ResLoader.Load(plainBfres).Models[0].Skeleton.FlagsRotation == Syroot.NintenTools.NSW.Bfres.SkeletonFlagsRotation.EulerXYZ;
            q = Quaternion.Normalize(q);
            Vector4 rot = euler.Value ? new Vector4(ToEulerXYZ(q), BinaryPrimitives.ReadSingleLittleEndian(res.AsSpan(arr + bone * BoneSize + 0x48))) : new Vector4(q.X, q.Y, q.Z, q.W);
            for (int k = 0; k < 4; k++) BinaryPrimitives.WriteSingleLittleEndian(res.AsSpan(arr + bone * BoneSize + 0x3C + k * 4), rot[k]);
            for (int k = 0; k < 3; k++) BinaryPrimitives.WriteSingleLittleEndian(res.AsSpan(o + k * 4), t[k]);
            ClearZeroFlags(res, arr + bone * BoneSize, rotation: true);
            return true;
        }

        // the bones drawn vertices are weighted to (or rigidly bound to): a vertex of a triangle with an area in LOD0
        HashSet<int> Drawn() => drawnOn ??= DrawnBones(model);
        bool DrawnUnder(int bone)
        {
            var d = Drawn();
            for (int c = 0; c < model.Bones.Count; c++)
                if (d.Contains(c)) for (int a = model.Bones[c].Parent, n = 0; a >= 0 && n < 512; a = model.Bones[a].Parent, n++) if (a == bone) return true;
            return false;
        }
    }

    /// The bones a model's drawn vertices use: of every mesh, the corners of LOD0 triangles with an area, their bones
    /// with a weight. The writer's placeholders (one zero-area triangle each) use none.
    internal static HashSet<int> DrawnBones(Preview.PreviewModel model)
    {
        var res = new HashSet<int>();
        foreach (var me in model.Meshes)
        {
            var idx = me.IndicesAt(0);
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                var a = me.Positions[idx[t]]; var b = me.Positions[idx[t + 1]]; var c = me.Positions[idx[t + 2]];
                if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-14f) continue;
                foreach (uint v in new[] { idx[t], idx[t + 1], idx[t + 2] })
                    for (int k = 0; k < me.Influences; k++)
                        if (me.Weights[(int)v * me.Influences + k] > 0) res.Add(me.Bones[(int)v * me.Influences + k]);
            }
        }
        return res;
    }

    /// The bone's transform flags (u32 at 0x2C) say "rotation is zero" (bit 26) and "translation is zero" (bit 27)
    /// for a bone at its parent's place and turn (Head_2 on Link). A moved bone is no longer at it, so the flag that
    /// would let the game skip the move is cleared: the translation one always (a move), the rotation one when turned.
    /// A bone the flags don't claim zero for keeps its bytes.
    internal const uint RotateZero = 1u << 26, TranslateZero = 1u << 27;

    static void ClearZeroFlags(byte[] res, int bone, bool rotation)
    {
        var span = res.AsSpan(bone + 0x2C, 4);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(span);
        uint next = flags & ~TranslateZero & (rotation ? ~RotateZero : ~0u);
        if (next != flags) BinaryPrimitives.WriteUInt32LittleEndian(span, next);
    }

    /// A bone's transform flags (tests).
    internal static uint Flags(byte[] plainBfres, string bone)
    {
        var img = new BfresImage(plainBfres);
        int fmdl = img.Ptr(0x28), sk = img.Ptr(fmdl + 24), arr = img.Ptr(sk + 0x10);
        var b = Bones(plainBfres).First(x => x.Name == bone);
        return BinaryPrimitives.ReadUInt32LittleEndian(plainBfres.AsSpan(arr + b.Index * BoneSize + 0x2C));
    }

    /// BFRES Euler XYZ angles (radians) of a rotation: the inverse of <see cref="Preview.BfresMath.FromEulerXYZ"/>
    /// (row vectors: M = Rx * Ry * Rz).
    public static Vector3 ToEulerXYZ(Quaternion q)
    {
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q));
        float sy = Math.Clamp(-m.M13, -1f, 1f);
        float y = MathF.Asin(sy);
        if (MathF.Abs(sy) < 0.99999f) return new Vector3(MathF.Atan2(m.M23, m.M33), y, MathF.Atan2(m.M12, m.M11));
        // gimbal lock: Z folded into X
        return new Vector3(MathF.Atan2(-m.M32, m.M22), y, 0);
    }
}
