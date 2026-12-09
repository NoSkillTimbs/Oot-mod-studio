using System.Buffers.Binary;
using System.Numerics;
using OotModStudio.Import.Physics;
using OotModStudio.Import.Write;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// Bone axes for the game's retargeting (GLOSSARY: swap). The engine puts a retargeted clip's LOCAL rotation on the
/// model's bone of the same name as it is (Saria's Hair_Root, resting 180° from Link's, stood her hair upside down). So a
/// bone ends up turned as Link's is in the world, and its mesh turns by the difference between his frame and the bone's
/// own rest frame. Two things in that go wrong, and the new model is given frames that put them right; each joint stays
/// where it is, every vertex stays where it is (the inverse bind follows the new frame), and only the frames turn:
///  * a bone whose axes are laid out differently (young Malon's Waist rests 120° from Link's: hers is unturned, his is
///    turned 90°/−90°, her thigh makes up the difference). Link's Waist rotation turned her pelvis, dress and hips 120°
///    (dress thrown out behind her, hips out of place), and her skirt helper bones, measuring her thigh against her own
///    rest, read a 120° kick and held the dress tented out. Such a bone takes the skeleton's frame swung onto its own
///    direction (<c>S · W_skeleton</c>, S the shortest turn from the skeleton's bone direction to the model's), so a
///    pose difference stays a pose difference (T-pose arms take Link's A-pose arms, as the reference mods rely on) and
///    only the axis layout changes. The Playable Malon Tunic mod made this change by hand.
///  * legs bound in another stance: adult Link's thighs rest splayed 5° and every adult character's hang straight, the
///    women's feet rest pitched 17–24° in their heeled shoes. The game put Link's stance on them (knees a third wider
///    apart than their own legs give, heels flattened into the floor). Leg bones (thighs, shins, ankles, toes) whose
///    direction is within <see cref="Swung"/> of Link's take the skeleton's own frame (<c>W_skeleton</c>), so they keep
///    their own stance and add Link's motion to it: knees bend in place, the hips keep their own spread, feet stay
///    planted at their own angle. A leg bound in a different pose (one Hylia man is bound sitting) is left to the game,
///    which stands it up in Link's pose.
/// Everything the model's own data says in a turned bone's frame follows: its helper bone settings (<see cref="Helper"/>)
/// and its cloth file (<see cref="Cloth"/>).
public static class SwapAxes
{
    /// Beyond this (degrees) a body or arm bone's axes are laid out differently from the skeleton's. Measured over every
    /// game character against young and adult Link: young Malon's Waist 120° (an axis layout); the Gorons' wrists
    /// 17–22° (their own fists, which play fine) stay as they are. Legs go by <see cref="LegLimit"/>.
    public const float Limit = 45;

    /// Beyond this (degrees) the model's bone points elsewhere than the skeleton's: a pose difference (one Hylia man is
    /// bound sitting, thighs out sideways), left to the game. T-pose against A-pose arms is 45°, but arms never differ
    /// in their axes; young Malon's Waist points the same way as Link's (0°). The one rule for "pose, not axes": the
    /// cutscene retarget (<see cref="CutsceneRetarget"/>) swings a limb by the same limit (<see cref="Swings(Vector3, Vector3)"/>).
    public const float Swung = 30;

    /// The swing between two bones (<see cref="Swing"/>, the shortest turn from one's direction to the other's) is a
    /// pose difference, not an axis layout: further than <see cref="Swung"/>.
    internal static bool Swings(Quaternion swing) => Angle(swing, Quaternion.Identity) > Swung;

    /// Two unit bone directions point further apart than <see cref="Swung"/>: a different rest pose (A-pose arms).
    internal static bool Swings(Vector3 from, Vector3 to) => MathF.Acos(Math.Clamp(Vector3.Dot(from, to), -1f, 1f)) > Swung * MathF.PI / 180;

    /// Beyond this (degrees) a leg bone's rest differs from the skeleton's by more than rounding (young characters'
    /// shins and feet differ by 0.5–1.5°): it keeps its own stance.
    public const float LegLimit = 3;

    static bool IsLeg(string bone) => bone.StartsWith("Leg_", StringComparison.Ordinal) || bone.StartsWith("Ankle", StringComparison.Ordinal) || bone.StartsWith("Toe", StringComparison.Ordinal);

    /// One bone given new axes: its new model-space rest rotation and how far it turned.
    public sealed record Turn(string Bone, Quaternion World, float Degrees);

    /// The main-body bones of <paramref name="model"/> whose axes are laid out differently from
    /// <paramref name="skeleton"/>'s (the skeleton its animations are retargeted from), with their new frames.
    public static List<Turn> Plan(PreviewModel skeleton, PreviewModel model)
    {
        var res = new List<Turn>();
        for (int i = 0; i < model.Bones.Count; i++)
        {
            var b = model.Bones[i];
            if (!Preview.Animation.ClipBinding.IsMainBody(b.Name) || b.Name is "Root" or "Skl_Root" || b.Name.Contains("Finger", StringComparison.Ordinal)) continue;
            int k = skeleton.Bone(b.Name);
            if (k < 0) continue;
            var wm = Rot(b.BindWorld); var ws = Rot(skeleton.Bones[k].BindWorld);
            if (IsLeg(b.Name))
            {
                // her own stance: the skeleton's frame as it is, unless the leg is bound in another pose (the toe, with no
                // joint below it, goes by its ankle)
                var ls = Swing(skeleton, k, model, i) ?? (b.Parent >= 0 && skeleton.Bone(model.Bones[b.Parent].Name) is var lp and >= 0 ? Swing(skeleton, lp, model, b.Parent) : null);
                if (ls is { } lsv && Swings(lsv)) continue;
                float ld = Angle(ws, wm);
                if (ld > LegLimit) res.Add(new Turn(b.Name, ws, ld));
                continue;
            }
            // a bone with no joint below it (Toe, Head) has no direction of its own: it is only looked at when its
            // parent's axes turned (the same layout difference running down the chain) and takes the parent's pose
            // difference; on its own a difference there is a pose (Dampé's bowed head), which the game carries over
            var s = Swing(skeleton, k, model, i);
            if (s == null)
            {
                if (b.Parent < 0 || !res.Any(t => t.Bone == model.Bones[b.Parent].Name) || skeleton.Bone(model.Bones[b.Parent].Name) is not (var pk and >= 0)) continue;
                s = Swing(skeleton, pk, model, b.Parent) ?? Quaternion.Identity;
            }
            // a bone pointing elsewhere (a model bound sitting, its thighs out to the sides) differs by its pose, not its
            // axes: the game turns it into Link's pose as it should, and its roll can't be told apart from the pose
            if (Swings(s.Value)) continue;
            var wn = Quaternion.Normalize(s.Value * ws);
            float deg = Angle(wn, wm);
            if (deg > Limit) res.Add(new Turn(b.Name, wn, deg));
        }
        return res;
    }

    /// The shortest turn from the skeleton bone's direction to the model bone's (the mean direction to the children
    /// both have, ignoring joints closer than 1 mm); none when the bone has no such children.
    static Quaternion? Swing(PreviewModel skeleton, int k, PreviewModel model, int i)
    {
        Vector3 dm = default, ds = default;
        var pm = model.Bones[i].BindWorld.Translation; var ps = skeleton.Bones[k].BindWorld.Translation;
        for (int c = 0; c < model.Bones.Count; c++)
        {
            if (model.Bones[c].Parent != i) continue;
            int sc = skeleton.Bone(model.Bones[c].Name);
            if (sc < 0 || skeleton.Bones[sc].Parent != k || !Preview.Animation.ClipBinding.IsMainBody(model.Bones[c].Name)) continue;
            var a = model.Bones[c].BindWorld.Translation - pm; var bb = skeleton.Bones[sc].BindWorld.Translation - ps;
            if (a.Length() < 1e-3f || bb.Length() < 1e-3f) continue;
            dm += Vector3.Normalize(a); ds += Vector3.Normalize(bb);
        }
        if (dm.Length() < 1e-4f || ds.Length() < 1e-4f) return null;
        return Arc(Vector3.Normalize(ds), Vector3.Normalize(dm));
    }

    /// The shortest rotation taking unit vector <paramref name="from"/> to <paramref name="to"/> (the swap's axis plan
    /// and the cutscene retarget's limb swing).
    internal static Quaternion Arc(Vector3 from, Vector3 to)
    {
        float d = Vector3.Dot(from, to);
        if (d > 0.999999f) return Quaternion.Identity;
        if (d < -0.999999f)
        {
            var axis = Vector3.Cross(Vector3.UnitX, from);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(Vector3.UnitY, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        var c = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(c, 1 + d));
    }

    internal static Quaternion Rot(Matrix4x4 m)
    {
        Matrix4x4.Decompose(m, out _, out var q, out _);
        return Quaternion.Normalize(q);
    }

    public static float Angle(Quaternion a, Quaternion b) =>
        2 * MathF.Acos(Math.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))))) * 180 / MathF.PI;

    // ------------------------------------------------------------------ the frames before and after

    /// Every bone's model-space rest (rotation, position) after the turns; bones not turned keep theirs.
    public sealed class Frames
    {
        public required Quaternion[] OldWorld { get; init; }
        public required Quaternion[] NewWorld { get; init; }
        public required Vector3[] Position { get; init; }
        public required int[] Parent { get; init; }
        public required string[] Names { get; init; }
        public required HashSet<int> Turned { get; init; }

        /// The bone-space change of bone i: NewWorld = OldWorld · Change (identity for bones not turned).
        public Quaternion Change(int i) => Quaternion.Normalize(Quaternion.Inverse(OldWorld[i]) * NewWorld[i]);
        public int Index(string name) => Array.IndexOf(Names, name);

        public Matrix4x4 NewBind(int i) => Matrix4x4.CreateFromQuaternion(NewWorld[i]) * Matrix4x4.CreateTranslation(Position[i]);

        /// New local rotation and translation of bone i (from the new frames; scale 1 as every game body bone has).
        public (Quaternion R, Vector3 T) NewLocal(int i)
        {
            int p = Parent[i];
            if (p < 0) return (NewWorld[i], Position[i]);
            var ip = Quaternion.Inverse(NewWorld[p]);
            return (Quaternion.Normalize(ip * NewWorld[i]), Vector3.Transform(Position[i] - Position[p], ip));
        }
    }

    public static Frames FramesFor(PreviewModel model, IEnumerable<Turn> turns)
    {
        int n = model.Bones.Count;
        var old = new Quaternion[n]; var pos = new Vector3[n];
        for (int i = 0; i < n; i++) { old[i] = Rot(model.Bones[i].BindWorld); pos[i] = model.Bones[i].BindWorld.Translation; }
        var nw = old.ToArray();
        var turned = new HashSet<int>();
        foreach (var t in turns) if (model.Bone(t.Bone) is var i and >= 0) { nw[i] = t.World; turned.Add(i); }
        return new Frames { OldWorld = old, NewWorld = nw, Position = pos, Parent = model.Bones.Select(b => b.Parent).ToArray(), Names = model.Bones.Select(b => b.Name).ToArray(), Turned = turned };
    }

    // ------------------------------------------------------------------ the model

    public sealed class ModelReport
    {
        public List<string> Turned { get; } = [];
        public List<string> Skipped { get; } = [];
        public int InverseBinds, Locals;
    }

    /// Bones a turn can't be given: rigidly skinned ones (their vertices are stored in the bone's own frame) and bones
    /// whose scale isn't 1 (the frame maths assumes none).
    public static List<Turn> Applicable(byte[] plainBfres, List<Turn> turns, List<string>? skipped = null)
    {
        var raw = PlayerModel.Bones(plainBfres);
        var rigidBones = RigidlyBound(plainBfres);
        var res = new List<Turn>();
        foreach (var t in turns)
        {
            var b = raw.FirstOrDefault(x => x.Name == t.Bone);
            if (b == null) continue;
            if (b.Rigid >= 0 || rigidBones.Contains(b.Index)) { skipped?.Add($"{t.Bone}: vertices are bound to it rigidly (stored in its own frame)"); continue; }
            if (MathF.Abs(b.Scale.X - 1) > 1e-4f || MathF.Abs(b.Scale.Y - 1) > 1e-4f || MathF.Abs(b.Scale.Z - 1) > 1e-4f) { skipped?.Add($"{t.Bone}: scaled bone"); continue; }
            res.Add(t);
        }
        return res;
    }

    /// Bones that unskinned shapes (skin count 0) hang from.
    static HashSet<int> RigidlyBound(byte[] plain)
    {
        var img = new BfresImage(plain);
        int fmdl = img.Ptr(0x28), nsh = img.U16(fmdl + 106), shs = img.Ptr(fmdl + 40);
        var res = new HashSet<int>();
        for (int s = 0; s < nsh; s++)
        {
            int fs = shs + s * 96;
            if (img.Data[fs + 90] == 0) res.Add(img.U16(fs + 84));   // FSHP: +84 bone index, +86 vertex buffer, +90 skin count
        }
        return res;
    }

    /// The model with the turns applied: each turned bone and each child of one gets its new local rotation and
    /// translation, each turned bone with a skinning matrix its new inverse bind, flags kept true (rotation-zero bit).
    /// Every vertex, matrix index and other byte stays.
    /// <param name="keepLocal">children that keep their stored local transform (bones the swap gave Link's own local
    /// placement: in the turned parent's new, Link-like frame that placement is right as it is)</param>
    public static byte[] Apply(byte[] plainBfres, IReadOnlyList<Turn> turns, out ModelReport report, IReadOnlyCollection<string>? keepLocal = null)
    {
        report = new ModelReport();
        var res = plainBfres.ToArray();
        if (turns.Count == 0) return res;
        var model = PreviewModelLoader.Load(plainBfres);
        var f = FramesFor(model, turns);
        var img = new BfresImage(res);
        int fmdl = img.Ptr(0x28), sk = img.Ptr(fmdl + 24), arr = img.Ptr(sk + 0x10);
        int ns = img.U16(sk + 0x3A), m2b = img.Ptr(sk + 0x18), inv = img.Ptr(sk + 0x20);
        bool euler = ((img.U32(sk + 4) >> 12) & 7) == 1;
        const int BoneSize = 0x58;
        for (int i = 0; i < f.Names.Length; i++)
        {
            bool mine = f.Turned.Contains(i), parent = f.Parent[i] >= 0 && f.Turned.Contains(f.Parent[i]);
            if (!mine && !parent) continue;
            if (!mine && keepLocal != null && keepLocal.Contains(f.Names[i])) continue;
            var (r, t) = f.NewLocal(i);
            int o = arr + i * BoneSize;
            if (euler)
            {
                var e = SkeletonWriter.EulerXYZ(r);
                Put(res, o + 0x3C, e.X); Put(res, o + 0x40, e.Y); Put(res, o + 0x44, e.Z); Put(res, o + 0x48, 1);
            }
            else { Put(res, o + 0x3C, r.X); Put(res, o + 0x40, r.Y); Put(res, o + 0x44, r.Z); Put(res, o + 0x48, r.W); }
            Put(res, o + 0x4C, t.X); Put(res, o + 0x50, t.Y); Put(res, o + 0x54, t.Z);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(res.AsSpan(o + 0x2C));
            bool zero = MathF.Abs(MathF.Abs(r.W) - 1) < 1e-7f;
            flags = zero ? flags | (4u << 24) : flags & ~(4u << 24);
            BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(o + 0x2C), flags);
            report.Locals++;
            if (mine) report.Turned.Add(f.Names[i]);
        }
        for (int k = 0; k < ns; k++)
        {
            int bone = BinaryPrimitives.ReadUInt16LittleEndian(res.AsSpan(m2b + k * 2));
            if (!f.Turned.Contains(bone)) continue;
            if (!Matrix4x4.Invert(f.NewBind(bone), out var iv)) continue;
            int at = inv + k * 48;
            float[] v = [iv.M11, iv.M21, iv.M31, iv.M41, iv.M12, iv.M22, iv.M32, iv.M42, iv.M13, iv.M23, iv.M33, iv.M43];
            for (int j = 0; j < 12; j++) Put(res, at + j * 4, v[j]);
            report.InverseBinds++;
        }
        return res;
    }

    static void Put(byte[] d, int o, float v) => BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(o), v);

    // ------------------------------------------------------------------ the model's own data in those frames

    /// A helper bone document (Phive HelperBoneParam) with its settings for the turned bones re-expressed in their
    /// new frames, so it measures and drives exactly what it did: for every driver and driven entry, BaseRotate and
    /// BaseTranslate (the bone's rest relative to its base bone) take both bones' frame changes, and a turned bone's
    /// own aim and up axes turn with it. Returns null when nothing in it refers to a turned bone.
    public static Dictionary<string, object?>? Helper(Dictionary<string, object?> doc, Frames f, out int changed)
    {
        changed = 0;
        if (doc.GetValueOrDefault("BoneNames") is not List<object?> names) return null;
        var idx = names.Select(n => n as string ?? "").ToList();
        var d = Catalog.ActorPacks.Clone(doc);
        Quaternion C(int nameId) => nameId >= 0 && nameId < idx.Count && f.Index(idx[nameId]) is var i and >= 0 && f.Turned.Contains(i) ? f.Change(i) : Quaternion.Identity;
        bool Turned(int nameId) => nameId >= 0 && nameId < idx.Count && f.Index(idx[nameId]) is var i and >= 0 && f.Turned.Contains(i);
        int n = 0;
        foreach (var key in new[] { "DriverParams", "DrivenParams" })
            foreach (var e in (d.GetValueOrDefault(key) as List<object?> ?? []).OfType<Dictionary<string, object?>>())
            {
                int bone = Int(e.GetValueOrDefault("BoneNameId")), baseBone = Int(e.GetValueOrDefault("BaseBoneNameId"));
                if (!Turned(bone) && !Turned(baseBone)) continue;
                var cb = C(baseBone); var cs = C(bone);
                var icb = Quaternion.Inverse(cb);
                if (e.GetValueOrDefault("BaseRotate") is List<object?> br && br.Count == 4)
                {
                    var q = new Quaternion(F(br[0]), F(br[1]), F(br[2]), F(br[3]));
                    var nq = Quaternion.Normalize(icb * Quaternion.Normalize(q) * cs);
                    if (Quaternion.Dot(nq, q) < 0) nq = Quaternion.Negate(nq);
                    e["BaseRotate"] = new List<object?> { Round(nq.X), Round(nq.Y), Round(nq.Z), Round(nq.W) };
                }
                if (e.GetValueOrDefault("BaseTranslate") is Dictionary<string, object?> bt)
                    SetV(bt, Vector3.Transform(V(bt), icb));
                if (Turned(bone))
                {
                    var ics = Quaternion.Inverse(cs);
                    foreach (var axis in new[] { "AimAxis", "UpAxis" })
                        if (e.GetValueOrDefault(axis) is Dictionary<string, object?> a) SetV(a, Vector3.Transform(V(a), ics));
                }
                n++;
            }
        changed = n;
        return n > 0 ? d : null;

        static int Int(object? o) => o switch { int i => i, uint u => (int)u, long l => (int)l, ulong ul => (int)ul, short s => s, ushort us => us, _ => -1 };
        static float F(object? o) => o switch { float x => x, double x => (float)x, int x => x, _ => 0 };
        static Vector3 V(Dictionary<string, object?> v) => new(F(v.GetValueOrDefault("X")), F(v.GetValueOrDefault("Y")), F(v.GetValueOrDefault("Z")));
        static void SetV(Dictionary<string, object?> v, Vector3 x) { v["X"] = Round(x.X); v["Y"] = Round(x.Y); v["Z"] = Round(x.Z); }
        static float Round(float x) => MathF.Abs(x) < 1e-6f ? 0 : MathF.Abs(x - MathF.Round(x)) < 1e-6f ? MathF.Round(x) : x;
    }

    /// The model's cloth file with every cloth bone that turned re-framed (<see cref="ClothTransplant.Rewrite"/>: the
    /// skin, bone-space and collidable data of those bones and the cloth skeletons' reference pose), so the simulation
    /// meshes stay exactly where they were. Hair simulation meshes are left byte for byte as they are: the hair plays
    /// right in game as it is (the user's ruling), and in game the turned bones' frames are the ones the game gave them
    /// before (Link's, from his clips), so the hair sees the same frames as it did. Null when no cloth bone turned.
    public static byte[]? Cloth(byte[] bphcl, PreviewModel model, Frames f, out ClothTransplant.Result? result)
    {
        result = null;
        var cloth = new ClothFile(bphcl);
        static bool NotHair(string mesh) => ModelSwap.ClothKind(mesh) != "hair";
        var names = cloth.Meshes.Where(m => NotHair(m.Name) && m.Skeleton != null).SelectMany(m => m.Skeleton!.Bones).Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        if (!f.Turned.Any(i => names.Contains(f.Names[i]))) return null;
        var bones = new List<SkeletonMerge.Bone>();
        var from = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < f.Names.Length; i++)
        {
            var (r, t) = f.NewLocal(i);
            bones.Add(new SkeletonMerge.Bone { Name = f.Names[i], Parent = f.Parent[i], Scale = Vector3.One, Rotation = r, Translation = t, BindWorld = f.Turned.Contains(i) ? f.NewBind(i) : model.Bones[i].BindWorld });
            from.TryAdd(f.Names[i], i);
        }
        var merge = new SkeletonMerge { Bones = bones, TargetBoneCount = bones.Count, FromMadeFrom = from, Renamed = new Dictionary<string, string>() };
        result = ClothTransplant.Rewrite(bphcl, merge, model, meshes: NotHair);
        return result.Bphcl;
    }
}
