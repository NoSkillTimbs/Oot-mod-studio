using System.Buffers.Binary;
using System.Numerics;

namespace OotModStudio.Import.Physics;

/// How a cloth file skins a simulation mesh: its hclObjectSpaceSkinPOperator (the operator that places every particle's
/// reference position, the one its fixed particles sit at and its local range constraints pull it back to), read per
/// vertex and written back with new weights.
///
/// Layout (checked on the vanilla files, Havok 2024 tagfiles): the operator's transformSubset lists the cloth-skeleton
/// bones it uses and boneFromSkinMeshTransforms holds one matrix per subset entry; its objectSpaceDeformer holds entry
/// blocks of 16 vertices each (four-blend: 16 vertex indices, 4 subset indices per vertex, 4 byte weights per vertex
/// summing to 255; three-, two-blend alike; one-blend: no weights), in the processing order its controlBytes give
/// (0 four-, 1 three-, 2 two-, 3 one-blend); localPs holds one block of 16 packed positions (skin-mesh space) per entry
/// block, in that same order. A last block repeats its last vertex to fill 16.
public sealed class ClothSkin
{
    public sealed class Vertex
    {
        public required int Index { get; init; }
        /// The packed skin-mesh position (hkPackedVector3, 8 bytes), kept as it was.
        public required byte[] Packed { get; init; }
        /// (subset index, weight 0-255).
        public List<(int Sub, int W)> Influences { get; set; } = [];
    }

    public required int Operator { get; init; }
    /// Cloth-skeleton bone index of each subset entry.
    public required List<int> Subset { get; init; }
    public required Dictionary<int, Vertex> Vertices { get; init; }
    public required ClothFile.Skeleton Skeleton { get; init; }

    static readonly string[] Kinds = ["fourBlendEntries", "threeBlendEntries", "twoBlendEntries", "oneBlendEntries"];
    static readonly int[] KindInfluences = [4, 3, 2, 1];

    /// The mesh's object-space skin, or null when it has none this reader knows (bone-space skin, five- to eight-blend
    /// blocks, sequential or dual-quaternion deformers).
    public static ClothSkin? Read(ClothFile cf, ClothFile.Mesh mesh)
    {
        if (mesh.Skeleton == null) return null;
        var t = cf.Tag;
        var ops = mesh.Operators.Where(o => o.Class == "hclObjectSpaceSkinPOperator").ToList();
        if (ops.Count != 1) return null;
        var op = cf.ItemObj(ops[0].Item);
        if (t.Data[op.Offset + cf.Fld(op, "useSequentialDeformer").Offset] != 0 || t.Data[op.Offset + cf.Fld(op, "useDualQuaternion").Offset] != 0) return null;
        var def = cf.Sub(op, "objectSpaceDeformer");
        foreach (var k in new[] { "eightBlendEntries", "sevenBlendEntries", "sixBlendEntries", "fiveBlendEntries" })
            if (cf.Arr(def, k).Count > 0) return null;
        var (sub, nsub, _) = cf.Arr(op, "transformSubset");
        var subset = Enumerable.Range(0, nsub).Select(k => (int)BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(cf.Elem(sub, k).Offset))).ToList();
        var (cb, ncb, _) = cf.Arr(def, "controlBytes");
        var (lp, nlp, lpt) = cf.Arr(op, "localPs");
        if (ncb == 0 || nlp != ncb || t.SizeOf(lpt) != 128) return null;
        var cursor = new int[4];
        var verts = new Dictionary<int, Vertex>();
        for (int b = 0; b < ncb; b++)
        {
            int kind = t.Data[cf.Elem(cb, b).Offset];
            if (kind is < 0 or > 3) return null;
            var (arr, n, et) = cf.Arr(def, Kinds[kind]);
            if (cursor[kind] >= n) return null;
            int at = cf.Elem(arr, cursor[kind]++).Offset, ni = KindInfluences[kind];
            if (t.SizeOf(et) != 32 + 16 * ni * 2 + (ni > 1 ? 16 * ni : 0)) return null;
            int lpAt = cf.Elem(lp, b).Offset;
            for (int v = 0; v < 16; v++)
            {
                int vi = BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(at + v * 2));
                if (verts.ContainsKey(vi)) continue;   // a filler repeat
                var inf = new List<(int, int)>();
                for (int i = 0; i < ni; i++)
                {
                    int bone = BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(at + 32 + (v * ni + i) * 2));
                    int w = ni > 1 ? t.Data[at + 32 + 32 * ni + v * ni + i] : 255;
                    if (bone >= subset.Count) return null;
                    inf.Add((bone, w));
                }
                verts[vi] = new Vertex { Index = vi, Packed = t.Data.AsSpan(lpAt + v * 8, 8).ToArray(), Influences = inf };
            }
        }
        return new ClothSkin { Operator = ops[0].Item, Subset = subset, Vertices = verts, Skeleton = mesh.Skeleton };
    }

    /// Per vertex: (cloth-skeleton bone name, weight 0-1), the influences of weight 0 left out.
    public Dictionary<int, List<(string Bone, float W)>> Weights() =>
        Vertices.ToDictionary(kv => kv.Key, kv => kv.Value.Influences.Where(x => x.W > 0).GroupBy(x => x.Sub)
            .Select(g => (Skeleton.Bones[Subset[g.Key]].Name, g.Sum(x => x.W) / 255f)).ToList());

    /// Skin-mesh space to model space (the bind pose), from the first subset entry: boneFromSkinMesh[0] x bind[0].
    public Matrix4x4 SkinToModel(ClothFile cf)
    {
        var (bf, _, _) = cf.Arr(cf.ItemObj(Operator), "boneFromSkinMeshTransforms");
        return cf.Matrix(cf.Elem(bf, 0).Offset) * cf.PoseWorld(Skeleton)[Subset[0]];
    }

    /// The particle each vertex is (the simulation mesh has more vertices than particles where its UV seams split one:
    /// those vertices sit exactly on their particle): vertex -> particle, by rest position (within 2 mm).
    public Dictionary<int, int> Particles(ClothFile cf, Vector3[] rest)
    {
        var m = SkinToModel(cf);
        var res = new Dictionary<int, int>();
        foreach (var (i, v) in Vertices)
        {
            var p = Vector3.Transform(Unpack(v.Packed), m);
            int best = -1; float bd = 0.002f;
            for (int k = 0; k < rest.Length; k++) { float d = Vector3.Distance(p, rest[k]); if (d < bd) { bd = d; best = k; } }
            if (best >= 0) res[i] = best;
        }
        return res;
    }

    /// The subset index of a cloth-skeleton bone, added (with its bone-from-skin-mesh matrix) when the subset lacks it.
    public int SubsetOf(ClothFile cf, string bone)
    {
        int bi = Skeleton.Index(bone);
        if (bi < 0) throw new InvalidOperationException($"{bone} isn't in the cloth skeleton");
        int k = Subset.IndexOf(bi);
        if (k >= 0) return k;
        var t = cf.Tag;
        var op = cf.ItemObj(Operator);
        // skin-mesh space to model space, from the first subset entry: M = boneFromSkinMesh[0] x bind[0]
        var world = cf.PoseWorld(Skeleton);
        var (bf, nbf, _) = cf.Arr(op, "boneFromSkinMeshTransforms");
        var skinToModel = cf.Matrix(cf.Elem(bf, 0).Offset) * world[Subset[0]];
        Matrix4x4.Invert(world[bi], out var inv);
        var m = skinToModel * inv;
        var bytes = new byte[(nbf + 1) * 64];
        t.Data.AsSpan(t.Items[bf].Offset, nbf * 64).CopyTo(bytes);
        float[] v = [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
        for (int i = 0; i < 16; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(nbf * 64 + i * 4), v[i]);
        t.ReplaceItem(bf, bytes, nbf + 1);
        var (sub, nsub, _) = cf.Arr(op, "transformSubset");
        var sb = new byte[(nsub + 1) * 2];
        t.Data.AsSpan(t.Items[sub].Offset, nsub * 2).CopyTo(sb);
        BinaryPrimitives.WriteUInt16LittleEndian(sb.AsSpan(nsub * 2), (ushort)bi);
        t.ReplaceItem(sub, sb, nsub + 1);
        Subset.Add(bi);
        return Subset.Count - 1;
    }

    /// Writes the vertices back: every vertex in four-blend blocks (fewer influences padded with weight 0 on the first
    /// bone; more than four: the strongest four), the other blend arrays emptied, controlBytes and localPs to match.
    public void Write(ClothFile cf)
    {
        var t = cf.Tag;
        var op = cf.ItemObj(Operator);
        var def = cf.Sub(op, "objectSpaceDeformer");
        var (four, _, fourType) = cf.Arr(def, "fourBlendEntries");
        if (four == 0) throw new InvalidOperationException("the skin has no four-blend blocks to write into");
        var order = Vertices.Keys.OrderBy(k => k).ToList();
        int blocks = (order.Count + 15) / 16;
        var eb = new byte[blocks * 224];
        var lb = new byte[blocks * 128];
        for (int b = 0; b < blocks; b++)
            for (int v = 0; v < 16; v++)
            {
                var vx = Vertices[order[Math.Min(b * 16 + v, order.Count - 1)]];
                var inf = vx.Influences.Where(x => x.W > 0).OrderByDescending(x => x.W).Take(4).ToList();
                if (inf.Count == 0) inf.Add((vx.Influences.Count > 0 ? vx.Influences[0].Sub : 0, 255));
                // weights summing to exactly 255
                int sum = inf.Sum(x => x.W);
                var ws = inf.Select(x => (int)MathF.Round(x.W * 255f / sum)).ToArray();
                ws[0] += 255 - ws.Sum();
                int o = b * 224;
                BinaryPrimitives.WriteUInt16LittleEndian(eb.AsSpan(o + v * 2), (ushort)vx.Index);
                for (int i = 0; i < 4; i++)
                {
                    int bone = i < inf.Count ? inf[i].Sub : inf[0].Sub;
                    BinaryPrimitives.WriteUInt16LittleEndian(eb.AsSpan(o + 32 + (v * 4 + i) * 2), (ushort)bone);
                    eb[o + 160 + v * 4 + i] = (byte)(i < inf.Count ? ws[i] : 0);
                }
                vx.Packed.CopyTo(lb.AsSpan(b * 128 + v * 8));
            }
        t.ReplaceItem(four, eb, blocks);
        foreach (var k in Kinds.Skip(1))
            if (cf.Arr(def, k).Count > 0) t.SetSlotItem(def.Offset + cf.Fld(def, k).Offset, 0);
        var (cb, _, _) = cf.Arr(def, "controlBytes");
        t.ReplaceItem(cb, new byte[blocks], blocks);
        var (lp, _, _) = cf.Arr(op, "localPs");
        t.ReplaceItem(lp, lb, blocks);
        _ = fourType;
    }

    /// Writes the vertices' influences back into the blocks they are in (each block keeps its blend count: a vertex's
    /// strongest influences up to it, padded with weight 0 on its first bone, weights summing to 255; a one-blend
    /// vertex takes its strongest bone), and their packed positions. The layout and the vertex order stay as they are.
    public void WriteInPlace(ClothFile cf)
    {
        var t = cf.Tag;
        var op = cf.ItemObj(Operator);
        var def = cf.Sub(op, "objectSpaceDeformer");
        var (cb, ncb, _) = cf.Arr(def, "controlBytes");
        var (lp, _, _) = cf.Arr(op, "localPs");
        var cursor = new int[4];
        for (int b = 0; b < ncb; b++)
        {
            int kind = t.Data[cf.Elem(cb, b).Offset];
            var (arr, _, _) = cf.Arr(def, Kinds[kind]);
            int at = cf.Elem(arr, cursor[kind]++).Offset, ni = KindInfluences[kind];
            for (int v = 0; v < 16; v++)
            {
                int vi = BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(at + v * 2));
                if (!Vertices.TryGetValue(vi, out var vx)) continue;
                var inf = vx.Influences.Where(x => x.W > 0).OrderByDescending(x => x.W).Take(ni).ToList();
                if (inf.Count == 0) inf.Add((vx.Influences.Count > 0 ? vx.Influences[0].Sub : 0, 255));
                int sum = inf.Sum(x => x.W);
                var ws = inf.Select(x => (int)MathF.Round(x.W * 255f / sum)).ToArray();
                ws[0] += 255 - ws.Sum();
                for (int i = 0; i < ni; i++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(t.Data.AsSpan(at + 32 + (v * ni + i) * 2), (ushort)(i < inf.Count ? inf[i].Sub : inf[0].Sub));
                    if (ni > 1) t.Data[at + 32 + 32 * ni + v * ni + i] = (byte)(i < inf.Count ? ws[i] : 0);
                }
                vx.Packed.CopyTo(t.Data.AsSpan(cf.Elem(lp, b).Offset + v * 8));
            }
        }
    }

    /// Packs a position as <see cref="Unpack"/> reads it (the shared exponent rounded up, so every part fits).
    public static byte[] Pack(Vector3 v)
    {
        float m = MathF.Max(MathF.Abs(v.X), MathF.Max(MathF.Abs(v.Y), MathF.Abs(v.Z)));
        var res = new byte[8];
        if (m < 1e-30f) return res;
        int bits = BitConverter.SingleToInt32Bits(m / (32767f * 65536f));
        int hi = (bits >> 16) + ((bits & 0xFFFF) != 0 ? 1 : 0);
        float scale = BitConverter.Int32BitsToSingle(hi << 16) * 65536f;
        short P(float x) => (short)Math.Clamp((int)MathF.Round(x / scale), short.MinValue, short.MaxValue);
        BinaryPrimitives.WriteInt16LittleEndian(res, P(v.X));
        BinaryPrimitives.WriteInt16LittleEndian(res.AsSpan(2), P(v.Y));
        BinaryPrimitives.WriteInt16LittleEndian(res.AsSpan(4), P(v.Z));
        BinaryPrimitives.WriteInt16LittleEndian(res.AsSpan(6), (short)hi);
        return res;
    }

    /// An hkPackedVector3: three int16 (the top halves of float bit patterns scaled) and a shared exponent word.
    public static Vector3 Unpack(ReadOnlySpan<byte> p)
    {
        float scale = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt16LittleEndian(p[6..]) << 16);
        return new Vector3(BinaryPrimitives.ReadInt16LittleEndian(p) << 16, BinaryPrimitives.ReadInt16LittleEndian(p[2..]) << 16, BinaryPrimitives.ReadInt16LittleEndian(p[4..]) << 16) * scale;
    }
}
