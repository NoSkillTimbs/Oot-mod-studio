using System.Buffers.Binary;
using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Swap;

/// A helper bone given the parent it has on the animations' skeleton.
/// <param name="From">the main-body bone it followed on the source</param>
/// <param name="To">the main-body bone it follows on the skeleton, and now on the new model</param>
public sealed record ReparentedBone(string Bone, string From, string To);

/// Helper bones that follow another part of the body on the source than on the animations' skeleton
/// (<see cref="SwapTracks.Reparented(PreviewModel, PreviewModel)"/>; <see cref="FitPolicy.FollowParents"/>, off by
/// default). Dampé's sleeve bones hang from his collarbone and his own clips turn them after the arm; Link's hang from
/// the upper arm and his clips hold them still there, so on Dampé the sleeve stays behind when the arm moves.
/// Three things go together, or the sleeve would turn twice:
///  * the bone hangs from the skeleton's ancestor in the new model, its bind pose unchanged (<see cref="Apply"/>);
///  * the source's helper settings that turned it (and what hangs from it) after that same joint stay at rest
///    (<see cref="HoldHelpers"/>);
///  * the target's tracks for these bones are left out: they are made for other rest turns (<see cref="Tracks"/>).
/// The cloth file stays as it is: it finds its bones by name, in model space, and every bind pose is the same.
public static class SwapParents
{
    const int BoneSize = 0x58;

    /// The re-parented bones and everything under them (names).
    static HashSet<string> Under(IReadOnlyList<(string Name, int Parent)> bones, IEnumerable<ReparentedBone> moved)
    {
        var tops = moved.Select(m => m.Bone).ToHashSet(StringComparer.Ordinal);
        var res = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < bones.Count; i++)
            for (int a = i, n = 0; a >= 0 && n < 512; a = bones[a].Parent, n++)
                if (tops.Contains(bones[a].Name)) { res.Add(bones[i].Name); break; }
        return res;
    }

    /// The target's tracks to leave out: the re-parented bones and those under them.
    internal static List<string> Tracks(List<RawBone> bones, IReadOnlyCollection<ReparentedBone> moved) =>
        Under(bones.Select(b => (b.Name, b.Parent)).ToList(), moved).Order(StringComparer.Ordinal).ToList();

    /// The model with each bone under its new parent: the parent index and the local rest are written again so its
    /// bind pose in the model stays; every other byte stays (matrices, inverse binds, vertices, the other bones).
    public static byte[] Apply(byte[] plainBfres, IReadOnlyCollection<ReparentedBone> moved)
    {
        if (moved.Count == 0) return plainBfres;
        var model = PreviewModelLoader.Load(plainBfres);
        var res = plainBfres.ToArray();
        var img = new BfresImage(res);
        int sk = img.Ptr(img.Ptr(0x28) + 24), arr = img.Ptr(sk + 0x10);
        bool euler = ((img.U32(sk + 4) >> 12) & 7) == 1;
        foreach (var m in moved)
        {
            int b = model.Bone(m.Bone), p = model.Bone(m.To);
            if (b < 0 || p < 0 || p >= b) throw new InvalidOperationException($"{m.Bone} can't hang from {m.To} in this model");
            if (!Matrix4x4.Invert(model.Bones[p].BindWorld, out var inv) || !Matrix4x4.Decompose(model.Bones[b].BindWorld * inv, out _, out var q, out var t))
                throw new InvalidOperationException($"{m.Bone}: its place under {m.To} can't be worked out");
            q = Quaternion.Normalize(q);
            int o = arr + b * BoneSize;
            BinaryPrimitives.WriteInt16LittleEndian(res.AsSpan(o + 0x22), (short)p);
            void F(int at, float v) => BinaryPrimitives.WriteSingleLittleEndian(res.AsSpan(o + at), v);
            var r = euler ? new Vector4(SkeletonWriter.EulerXYZ(q), 1) : new Vector4(q.X, q.Y, q.Z, q.W);
            for (int k = 0; k < 4; k++) F(0x3C + k * 4, r[k]);
            for (int k = 0; k < 3; k++) F(0x4C + k * 4, t[k]);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(res.AsSpan(o + 0x2C)) & ~(PlayerModel.RotateZero | PlayerModel.TranslateZero);
            if (MathF.Abs(MathF.Abs(q.W) - 1) < 1e-7f) flags |= PlayerModel.RotateZero;
            if (t == Vector3.Zero) flags |= PlayerModel.TranslateZero;
            BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(o + 0x2C), flags);
        }
        return res;
    }

    /// The source's helper bone settings (<paramref name="cs"/>: its ControllerSet, <paramref name="files"/>: its pack's
    /// members) with the re-parented bones, and those under them, at rest wherever a joint they now hang from turned
    /// them. A changed document is a member of its own under <paramref name="fmdb"/>'s name; the source's stays.
    /// Returns how many settings were changed.
    internal static int HoldHelpers(Dictionary<string, object?> cs, Dictionary<string, byte[]> files, List<RawBone> bones, IReadOnlyCollection<ReparentedBone> moved, string fmdb)
    {
        int changed = 0;
        var raw = bones.Select(b => (b.Name, b.Parent)).ToList();
        var under = moved.ToDictionary(m => m, m => Under(raw, [m]));
        HashSet<string> Chain(string bone)
        {
            var res = new HashSet<string>(StringComparer.Ordinal);
            for (int i = bones.FindIndex(b => b.Name == bone); i >= 0; i = bones[i].Parent) res.Add(bones[i].Name);
            return res;
        }
        var between = moved.ToDictionary(m => m, m => Chain(m.To).Except(Chain(m.From)).ToHashSet(StringComparer.Ordinal));
        int k = 0;
        foreach (var entry in (cs.GetValueOrDefault("HelperBoneList") as List<object?> ?? []).OfType<Dictionary<string, object?>>())
        {
            if (entry.GetValueOrDefault("FilePath") is not string { Length: > 0 } fp || ActorPacks.Merged(files, ResourcePaths.Member(fp)) is not { } read) continue;
            var doc = ActorPacks.Clone(read);
            if (doc.GetValueOrDefault("BoneNames") is not List<object?> names) continue;
            string Name(Dictionary<string, object?> e) => Number(e.GetValueOrDefault("BoneNameId")) is var i and >= 0 && i < names.Count ? names[i] as string ?? "" : "";
            var drivers = (doc.GetValueOrDefault("DriverParams") as List<object?> ?? []).Select(d => d is Dictionary<string, object?> e ? Name(e) : "").ToList();
            int n = 0;
            foreach (var e in (doc.GetValueOrDefault("DrivenParams") as List<object?> ?? []).OfType<Dictionary<string, object?>>())
            {
                var joints = moved.Where(m => under[m].Contains(Name(e))).SelectMany(m => between[m]).ToHashSet(StringComparer.Ordinal);
                if (joints.Count == 0) continue;
                foreach (var channel in e.Keys.ToList())
                {
                    if (e[channel] is not Dictionary<string, object?> c || c.GetValueOrDefault("InConnections") is not List<object?> ins) continue;
                    if (!ins.OfType<Dictionary<string, object?>>().Any(i => Number(i.GetValueOrDefault("DriverParamId")) is var d and >= 0 && d < drivers.Count && joints.Contains(drivers[d]))) continue;
                    e[channel] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["StaticValue"] = channel.StartsWith("Scale", StringComparison.Ordinal) ? 1f : 0f };
                    n++;
                }
            }
            if (n == 0) continue;
            changed += n;
            doc.Remove("$parent");
            string member = $"Phive/HelperBoneParam/{fmdb}_Parents{(k == 0 ? "" : $"_{k}")}.phive__HelperBoneParam.bgyml";
            k++;
            ActorPacks.Put(files, member, doc, files);
            entry["FilePath"] = ResourcePaths.WorkRef(member);
        }
        return changed;
    }

    static int Number(object? o) => o switch { int i => i, uint u => (int)u, long l => (int)l, ulong ul => (int)ul, short s => s, ushort us => us, _ => -1 };
}
