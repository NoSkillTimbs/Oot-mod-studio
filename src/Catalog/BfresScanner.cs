using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Catalog;

/// Names stored in Shader/ExternalBinaryString.bfres.zs. OoT model/animation files keep string "pointers" that are
/// ids into this table instead of offsets into the file itself.
public sealed class ExternalStringTable
{
    readonly Dictionary<ulong, string> _map;
    public int Count => _map.Count;

    ExternalStringTable(Dictionary<ulong, string> map) => _map = map;

    public static ExternalStringTable Empty { get; } = new([]);

    /// <param name="plain">Decompressed ExternalBinaryString.bfres (FRES with the HoldsExternalStrings flag).</param>
    public static ExternalStringTable Parse(byte[] plain)
    {
        var d = plain.AsSpan();
        long idArray = (long)BinaryPrimitives.ReadUInt64LittleEndian(d[184..]);
        long dict = (long)BinaryPrimitives.ReadUInt64LittleEndian(d[192..]);
        int count = BinaryPrimitives.ReadInt32LittleEndian(d[((int)dict + 4)..]);
        var map = new Dictionary<ulong, string>(count);
        // Dictionary nodes: [0] is the root (empty key); entries 1..count line up with the id array.
        for (int i = 1; i <= count; i++)
        {
            long keyPtr = (long)BinaryPrimitives.ReadUInt64LittleEndian(d[(int)(dict + 8 + i * 16 + 8)..]);
            ulong id = BinaryPrimitives.ReadUInt64LittleEndian(d[(int)(idArray + (i - 1) * 8)..]);
            map[id] = BfresScanner.InlineString(d, keyPtr) ?? "";
        }
        return new ExternalStringTable(map);
    }

    public bool TryGet(ulong id, out string s) => _map.TryGetValue(id, out s!);
}

public sealed class ScannedModel
{
    public string? Name;
    public int Shapes, Materials, VertexBuffers;
    public List<string> Bones = [];
    public List<short> Parents = [];
    /// Bind-pose local transform per bone: scale xyz, rotation xyzw (Euler radians in xyz when <see cref="EulerRotation"/>), translation xyz.
    public List<float[]> Local = [];
    public bool EulerRotation;

    /// Bind-pose world matrix of a bone (row vectors: local = S * R * T, world = local * parentWorld).
    public System.Numerics.Matrix4x4 World(int bone)
    {
        var m = System.Numerics.Matrix4x4.Identity;
        for (int b = bone, guard = 0; b >= 0 && b < Local.Count && guard < 512; b = Parents[b], guard++)
        {
            var l = Local[b];
            var r = EulerRotation
                ? System.Numerics.Matrix4x4.CreateRotationX(l[3]) * System.Numerics.Matrix4x4.CreateRotationY(l[4]) * System.Numerics.Matrix4x4.CreateRotationZ(l[5])
                : System.Numerics.Matrix4x4.CreateFromQuaternion(new System.Numerics.Quaternion(l[3], l[4], l[5], l[6]));
            m = m * (System.Numerics.Matrix4x4.CreateScale(l[0], l[1], l[2]) * r * System.Numerics.Matrix4x4.CreateTranslation(l[7], l[8], l[9]));
        }
        return m;
    }
    public List<string> MaterialNames = [];
    public List<string> ShapeNames = [];
}

public sealed class ScannedClip
{
    public string Name = "";
    public int Frames;
    public uint Flags;
    public List<string> Bones = [];
    public bool Loop => (Flags & 4) != 0;
    public bool Baked => (Flags & 1) != 0;
}

public sealed class ScannedBfres
{
    public string? Name;
    public byte ExternalFlags;
    public List<ScannedModel> Models = [];
    public List<ScannedClip> Clips = [];
    public List<string> MaterialAnims = [], VisibilityAnims = [], ShapeAnims = [], SceneAnims = [];
    public int UnresolvedStrings;
}

/// Reads just the structure the catalog needs straight from a decompressed BFRES v10 (no Syroot, no global locks):
/// model/skeleton/material names and counts, skeletal clips with their animated bones, other animation names.
/// Offsets follow Syroot.NintenTools.NSW.Bfres (ResFile/Model/Skeleton/Bone/SkeletalAnim/BoneAnim loaders).
public static class BfresScanner
{
    public static ScannedBfres Scan(byte[] data, ExternalStringTable ext)
    {
        if (data.Length < 240 || !data.AsSpan(0, 4).SequenceEqual("FRES"u8)) throw new InvalidDataException("Not a BFRES");
        var r = new R(data, ext);
        var res = new ScannedBfres { ExternalFlags = data[238] };
        res.Name = r.Str(32);

        int nModels = r.U16(220);
        long models = r.Ptr(40);
        for (int i = 0; i < nModels && models > 0; i++)
        {
            int m = (int)(models + i * 120L);
            if (m + 120 > data.Length) break;
            var sm = new ScannedModel
            {
                Name = r.Str(m + 8),
                VertexBuffers = r.U16(m + 104),
                Shapes = r.U16(m + 106),
                Materials = r.U16(m + 108),
            };
            long skel = r.Ptr(m + 24);
            if (skel > 0 && skel + 64 <= data.Length)
            {
                int nb = r.U16((int)skel + 56);
                sm.EulerRotation = (r.U32((int)skel + 4) & 0x3000) == 0x1000;
                long bones = r.Ptr((int)skel + 16);
                for (int b = 0; b < nb && bones > 0; b++)
                {
                    int bo = (int)(bones + b * 88L);
                    if (bo + 88 > data.Length) break;
                    sm.Bones.Add(r.Str(bo) ?? $"Bone{b}");
                    sm.Parents.Add(r.I16(bo + 34));
                    var l = new float[10];
                    for (int k = 0; k < 10; k++) l[k] = BitConverter.Int32BitsToSingle(r.I32(bo + 48 + k * 4));
                    sm.Local.Add(l);
                }
            }
            long mats = r.Ptr(m + 56);
            for (int k = 0; k < sm.Materials && mats > 0; k++)
            {
                int mo = (int)(mats + k * 176L);
                if (mo + 176 > data.Length || !data.AsSpan(mo, 4).SequenceEqual("FMAT"u8)) break;
                sm.MaterialNames.Add(r.Str(mo + 8) ?? $"Mat{k}");
            }
            long shapes = r.Ptr(m + 40);
            for (int k = 0; k < sm.Shapes && shapes > 0; k++)
            {
                int so = (int)(shapes + k * 96L);
                if (so + 96 > data.Length || !data.AsSpan(so, 4).SequenceEqual("FSHP"u8)) break;
                sm.ShapeNames.Add(r.Str(so + 8) ?? $"Shape{k}");
            }
            res.Models.Add(sm);
        }

        int nSka = r.U16(226);
        long skas = r.Ptr(88);
        for (int i = 0; i < nSka && skas > 0; i++)
        {
            int s = (int)(skas + i * 80L);
            if (s + 80 > data.Length || !data.AsSpan(s, 4).SequenceEqual("FSKA"u8)) break;
            var c = new ScannedClip
            {
                Flags = r.U32(s + 4),
                Name = r.Str(s + 8) ?? $"Clip{i}",
                Frames = r.I32(s + 64),
            };
            int nba = r.U16(s + 76);
            long ba = r.Ptr(s + 40);
            for (int j = 0; j < nba && ba > 0; j++)
            {
                int bo = (int)(ba + j * 56L);
                if (bo + 56 > data.Length) break;
                c.Bones.Add(r.Str(bo) ?? $"Bone{j}");
            }
            res.Clips.Add(c);
        }
        res.MaterialAnims = r.DictKeys(r.Ptr(112), r.U16(228));
        res.VisibilityAnims = r.DictKeys(r.Ptr(128), r.U16(230));
        res.ShapeAnims = r.DictKeys(r.Ptr(144), r.U16(232));
        res.SceneAnims = r.DictKeys(r.Ptr(160), r.U16(234));
        res.UnresolvedStrings = r.Unresolved;
        return res;
    }

    internal static string? InlineString(ReadOnlySpan<byte> d, long p)
    {
        if (p <= 0 || p + 2 > d.Length) return null;
        int len = BinaryPrimitives.ReadUInt16LittleEndian(d[(int)p..]);
        if (p + 2 + len > d.Length || len > 1024) return null;
        return Encoding.UTF8.GetString(d.Slice((int)p + 2, len));
    }

    sealed class R(byte[] d, ExternalStringTable ext)
    {
        public int Unresolved;
        public int U16(int o) => o + 2 <= d.Length ? BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o)) : 0;
        public short I16(int o) => o + 2 <= d.Length ? BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(o)) : (short)-1;
        public uint U32(int o) => o + 4 <= d.Length ? BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o)) : 0;
        public int I32(int o) => o + 4 <= d.Length ? BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o)) : 0;
        public long Ptr(int o) => o + 8 <= d.Length ? (long)BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(o)) : 0;

        /// A string slot: an external-table id, or an offset to an inline (u16 length + UTF-8) string.
        public string? Str(int o)
        {
            if (o + 8 > d.Length) return null;
            ulong v = BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(o));
            if (v == 0) return null;
            if (ext.TryGet(v, out var s)) return s;
            if (v < (ulong)d.Length) { var i = InlineString(d, (long)v); if (i != null) return i; }
            Unresolved++;
            return null;
        }

        public List<string> DictKeys(long dict, int expected)
        {
            var res = new List<string>();
            if (dict <= 0 || dict + 8 > d.Length || expected == 0) return res;
            int n = I32((int)dict + 4);
            for (int i = 1; i <= n && i <= 4096; i++)
            {
                int node = (int)(dict + 8 + i * 16L);
                if (node + 16 > d.Length) break;
                res.Add(Str(node + 8) ?? $"#{i}");
            }
            return res;
        }
    }
}
