using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OotModStudio.Import.Physics;

namespace OotModStudio.Import.Write;

/// Writes a merged skeleton (<see cref="SkeletonMerge"/>) into a vanilla-layout BFRES and returns a new vanilla-layout
/// BFRES, meant as the <see cref="BuildRequest.TemplateBfres"/> handed to <see cref="BfresBuilder"/>: everything the
/// builder reads from the template (bind pose, smooth/rigid matrix tables, inverse binds, shapes) is then the merged
/// skeleton's, so new meshes can be weighted to the added bones with no change to the builder.
///
/// What changes (BFRES 10, FSKL 0x40 bytes: +08 bone dict, +10 bone array, +18 matrix-to-bone u16[], +20 inverse model
/// matrices (3x4 floats, rows = columns of the row-vector inverse bind), +38 u16 bones, +3A u16 smooth, +3C u16 rigid;
/// bone 0x58 bytes: +00 name, +08/+10 user data, +20 u16 index, s16 parent, s16 smooth, s16 rigid, s16 billboard,
/// u16 user data count, +2C u32 flags, +30 scale, +3C rotation (Euler XYZ + 1.0), +4C translation):
///  * a new bone array (the target's bones, local translations at the merged joints, rigid indices shifted; then the
///    added bones), dictionary, matrix-to-bone list (target smooth, added smooth, target rigid) and inverse matrices
///    (recomputed for every smooth matrix from the merged bind pose) are appended to the CPU data; the FSKL is patched
///    to point at them; the old arrays stay as unused bytes;
///  * skin-count-1 shapes (rigid matrix indices in _i0, e.g. Link's eyes) get those indices shifted by the number of
///    added smooth matrices;
///  * the GPU region, memory pool and relocation table move up by the CPU growth (rounded to 4096).
public static class SkeletonWriter
{
    const int BoneSize = 0x58;

    public sealed class Report
    {
        public int Bones, Added, Smooth, AddedSmooth, Rigid, JointsMoved, RigidVerticesShifted;
        /// Rigid-skinned shapes (FSHP indices) left as they were because their 8-bit rigid matrix indices can't take
        /// the shift: the caller drops them or writes them again with wider indices.
        public List<int> RigidOverflow { get; } = [];
        public override string ToString() => $"{Bones} bones ({Added} added), {Smooth} smooth matrices ({AddedSmooth} added), {Rigid} rigid, {JointsMoved} joints moved, {RigidVerticesShifted} rigid-skinned vertices re-indexed";
    }

    public static byte[] Apply(byte[] plainBfres, SkeletonMerge merge, out Report report)
    {
        var img = new BfresImage(plainBfres);
        var d = img.Data;
        int fmdl = img.Ptr(40), sk = img.Ptr(fmdl + 24);
        if (Encoding.ASCII.GetString(d, sk, 4) != "FSKL") throw new InvalidDataException("FSKL not found");
        int n = img.U16(sk + 0x38), ns = img.U16(sk + 0x3A), nr = img.U16(sk + 0x3C);
        int oldArr = img.Ptr(sk + 0x10), oldM2b = img.Ptr(sk + 0x18);
        bool euler = ((img.U32(sk + 4) >> 12) & 7) == 1;
        if (merge.TargetBoneCount != n) throw new ArgumentException($"The merge was planned for {merge.TargetBoneCount} target bones; this file has {n}");
        for (int i = 0; i < n; i++)
            if (img.InlineString(img.U64(oldArr + i * BoneSize)) is { } nm && nm != merge.Bones[i].Name)
                throw new ArgumentException($"Bone {i} is {nm} in the file but {merge.Bones[i].Name} in the merge");
        var oldM2bList = Enumerable.Range(0, ns + nr).Select(i => img.U16(oldM2b + i * 2)).ToArray();

        var added = merge.Bones.Skip(n).ToList();
        var addedSmooth = new List<int>();
        // target bones asked to get a smooth matrix they don't have yet, then the added bones that need one
        for (int i = 0; i < n; i++)
            if (merge.ExtraSmooth.Contains(merge.Bones[i].Name) && BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(oldArr + i * BoneSize + 0x24)) < 0) addedSmooth.Add(i);
        for (int i = 0; i < added.Count; i++) if (added[i].Smooth) addedSmooth.Add(n + i);
        int N = merge.Bones.Count, NS = ns + addedSmooth.Count, shift = addedSmooth.Count;
        var m2b = oldM2bList.Take(ns).Select(x => (int)x).Concat(addedSmooth).Concat(oldM2bList.Skip(ns).Select(x => (int)x)).ToArray();

        // ---- new CPU chunk after the template's CPU data
        int cpuEnd = img.CpuEnd;
        var w = new ChunkWriter((cpuEnd + 7) & ~7);
        var pool = img.StringPool();
        var newStrings = new List<(string S, int Slot)>();
        void Name(string s) { if (pool.TryGetValue(s, out int at)) w.Ptr(at); else { newStrings.Add((s, w.Position)); w.U64(0); } }

        w.Align(8);
        int arr = w.Position;
        int moved = 0;
        for (int i = 0; i < N; i++)
        {
            var b = merge.Bones[i];
            if (i < n)
            {
                int src = oldArr + i * BoneSize;
                int at = w.Position;
                w.Bytes(d.AsSpan(src, BoneSize));
                foreach (var kv in img.Pointers.Where(p => p.Key >= src && p.Key < src + BoneSize)) w.Pointers.Add((at + kv.Key - src, kv.Value));
                var oldT = new Vector3(F(d, src + 0x4C), F(d, src + 0x50), F(d, src + 0x54));
                if (Vector3.DistanceSquared(oldT, b.Translation) > 1e-14f)
                {
                    moved++;
                    w.Write(at + 0x4C, Floats(b.Translation.X, b.Translation.Y, b.Translation.Z));
                    uint fl = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(src + 0x2C));
                    fl = b.Translation == Vector3.Zero ? fl | 0x08000000u : fl & ~0x08000000u;
                    w.Write(at + 0x2C, U32(fl));
                }
                // a bone laid along something else (a strand of hair): its turn too
                var was = euler ? Preview.BfresMath.FromEulerXYZ(F(d, src + 0x3C), F(d, src + 0x40), F(d, src + 0x44)) : new Quaternion(F(d, src + 0x3C), F(d, src + 0x40), F(d, src + 0x44), F(d, src + 0x48));
                if (b.Turned && MathF.Abs(Quaternion.Dot(Quaternion.Normalize(was), b.Rotation)) < 1 - 1e-6f)
                {
                    if (euler) { var e = EulerXYZ(b.Rotation); w.Write(at + 0x3C, Floats(e.X, e.Y, e.Z)); }
                    else { w.Write(at + 0x3C, Floats(b.Rotation.X, b.Rotation.Y, b.Rotation.Z)); w.Write(at + 0x48, BitConverter.GetBytes(b.Rotation.W)); }
                    uint fl = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(src + 0x2C)) & ~0x0C000000u;
                    w.Write(at + 0x2C, U32(b.Translation == Vector3.Zero ? fl | 0x08000000u : fl));
                }
                short rigid = BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(src + 0x26));
                if (rigid >= 0 && shift > 0) w.Write(at + 0x26, I16((short)(rigid + shift)));
                int newSmooth = addedSmooth.IndexOf(i);
                if (newSmooth >= 0) w.Write(at + 0x24, I16((short)(ns + newSmooth)));
                continue;
            }
            Name(b.Name);
            w.Ptr(0); w.Ptr(0);            // user data, user data dict (null)
            w.Zero(8);
            int smooth = addedSmooth.IndexOf(i);
            w.U16(i); w.U16(b.Parent); w.U16(smooth >= 0 ? ns + smooth : -1); w.U16(-1); w.U16(-1); w.U16(0);
            w.U32(Flags(b, euler));
            w.F32(b.Scale.X); w.F32(b.Scale.Y); w.F32(b.Scale.Z);
            if (euler) { var e = EulerXYZ(b.Rotation); w.F32(e.X); w.F32(e.Y); w.F32(e.Z); w.F32(1); }
            else { w.F32(b.Rotation.X); w.F32(b.Rotation.Y); w.F32(b.Rotation.Z); w.F32(b.Rotation.W); }
            w.F32(b.Translation.X); w.F32(b.Translation.Y); w.F32(b.Translation.Z);
        }
        // null user-data slots are relocated in vanilla files too; mark them for the new bones
        for (int i = n; i < N; i++) { int at = arr + i * BoneSize; w.Pointers.Add((at + 8, 0)); w.Pointers.Add((at + 16, 0)); }

        w.Align(8);
        int m2bAt = w.Position;
        foreach (var x in m2b) w.U16(x);
        w.Align(8);
        int invAt = w.Position;
        for (int i = 0; i < NS; i++)
        {
            var bw = merge.Bones[m2b[i]].BindWorld;
            var inv = Matrix4x4.Invert(bw, out var iv) ? iv : Matrix4x4.Identity;
            w.F32(inv.M11); w.F32(inv.M21); w.F32(inv.M31); w.F32(inv.M41);
            w.F32(inv.M12); w.F32(inv.M22); w.F32(inv.M32); w.F32(inv.M42);
            w.F32(inv.M13); w.F32(inv.M23); w.F32(inv.M33); w.F32(inv.M43);
        }
        w.Align(8);
        int dict = w.Position;
        var nodes = ResDictBuilder.Build(merge.Bones.Select(b => b.Name).ToList());
        w.U32(0); w.I32(N);
        foreach (var node in nodes) { w.I32(node.Reference); w.U16(node.Left); w.U16(node.Right); Name(node.Key); }
        w.Align(8);
        // strings not in the template's pool ([u16 length][bytes][NUL], 2-aligned like the _STR block)
        var strAt = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (s, _) in newStrings)
        {
            if (strAt.ContainsKey(s)) continue;
            w.Align(2);
            strAt[s] = w.Position;
            var bytes = Encoding.UTF8.GetBytes(s);
            w.U16(bytes.Length); w.Bytes(bytes); w.U8(0);
        }
        foreach (var (s, slot) in newStrings) { w.PatchU64(slot, (ulong)strAt[s]); w.Pointers.Add((slot, 0)); }
        w.Align(8);
        int cpuEndNew = w.Position;

        // ---- relayout: template CPU + chunk, GPU region moved by delta
        int oldGpu = img.GpuBase;
        int gpuBase = (cpuEndNew + 4095) & ~4095;
        int delta = gpuBase - oldGpu;
        int oldRlt = img.RelocationOffset;
        var outFile = new byte[oldRlt + delta];
        d.AsSpan(0, cpuEnd).CopyTo(outFile);
        w.ToArray().CopyTo(outFile, w.Base);
        d.AsSpan(oldGpu, oldRlt - oldGpu).CopyTo(outFile.AsSpan(gpuBase));

        // FSKL
        PutU64(outFile, sk + 0x08, (ulong)dict); PutU64(outFile, sk + 0x10, (ulong)arr);
        PutU64(outFile, sk + 0x18, (ulong)m2bAt); PutU64(outFile, sk + 0x20, (ulong)invAt);
        PutU16(outFile, sk + 0x38, N); PutU16(outFile, sk + 0x3A, NS); PutU16(outFile, sk + 0x3C, nr);
        // pointer slots into the GPU sections / memory pool move with them
        var slots = new SortedDictionary<int, int>();
        foreach (var kv in img.Pointers) if (kv.Key < cpuEnd) slots[kv.Key] = kv.Value;
        foreach (var kv in img.Pointers)
            if (kv.Key < cpuEnd && kv.Value >= 1)
                PutU64(outFile, kv.Key, BinaryPrimitives.ReadUInt64LittleEndian(outFile.AsSpan(kv.Key)) + (ulong)delta);
        foreach (var (pos, sec) in w.Pointers) slots[pos] = sec;
        int blk = img.FirstBlock;
        PutU32(outFile, blk + 8, (uint)(oldRlt + delta - blk));

        // rigid-skinned vertices: rigid matrix indices follow the smooth ones
        var overflow = new List<int>();
        int shiftedVerts = shift > 0 ? ShiftRigid(img, outFile, fmdl, gpuBase, ns, shift, overflow) : 0;

        // ---- relocation table (same sections, positions moved)
        var secPtrs = Enumerable.Range(0, img.Sections.Count).Select(_ => new List<int>()).ToArray();
        foreach (var (pos, sec) in slots) secPtrs[Math.Clamp(sec, 0, secPtrs.Length - 1)].Add(pos);
        var rlt = new MemoryStream();
        var entries = new List<(uint, ushort, byte, byte)>();
        var info = new List<(int First, int Count)>();
        foreach (var list in secPtrs)
        {
            var e = BfresImage.EncodeEntries(list.OrderBy(x => x).ToList());
            info.Add((entries.Count, e.Count)); entries.AddRange(e);
        }
        int rltPos = oldRlt + delta;
        void R32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); rlt.Write(b); }
        rlt.Write("_RLT"u8); R32((uint)rltPos); R32((uint)img.Sections.Count); R32(0);
        for (int s = 0; s < img.Sections.Count; s++)
        {
            var sec = img.Sections[s];
            uint p = s == 0 ? 0 : sec.Position + (uint)delta;
            uint size = s == 0 ? (uint)cpuEndNew : sec.Size;
            R32(0); R32(0); R32(p); R32(size); R32((uint)info[s].First); R32((uint)info[s].Count);
        }
        foreach (var (pos, sc, oc, pc) in entries) { R32(pos); rlt.WriteByte((byte)sc); rlt.WriteByte((byte)(sc >> 8)); rlt.WriteByte(oc); rlt.WriteByte(pc); }
        var final = new byte[rltPos + rlt.Length];
        outFile.AsSpan(0, rltPos).CopyTo(final);
        rlt.ToArray().CopyTo(final, rltPos);
        PutU32(final, 24, (uint)rltPos);
        PutU32(final, 28, (uint)final.Length);

        report = new Report { Bones = N, Added = added.Count, Smooth = NS, AddedSmooth = shift, Rigid = nr, JointsMoved = moved, RigidVerticesShifted = shiftedVerts };
        report.RigidOverflow.AddRange(overflow);
        return final;
    }

    /// Adds <paramref name="shift"/> to every rigid matrix index (>= <paramref name="smooth"/>) in the _i0 attribute
    /// of skin-count-1 shapes (unsigned 8/16-bit formats, first component). A vertex buffer whose 8-bit indices would
    /// pass 255 is left alone and every shape using it goes into <paramref name="overflow"/> (Young Link with a cloth
    /// transplant has ~377 smooth matrices: no rigid index fits 8 bits any more).
    static int ShiftRigid(BfresImage img, byte[] outFile, int fmdl, int gpuBase, int smooth, int shift, List<int> overflow)
    {
        int count = 0;
        int nsh = img.U16(fmdl + 106), shs = img.Ptr(fmdl + 40), vbs = img.Ptr(fmdl + 32);
        var done = new HashSet<int>();
        var tooSmall = new HashSet<int>();   // vertex buffers left alone
        for (int s = 0; s < nsh; s++)
        {
            int fs = shs + s * 96;
            if (img.Data[fs + 90] != 1) continue;
            int fv = vbs + img.U16(fs + 86) * 88;
            if (!done.Add(fv)) continue;
            if (Overflows(fv)) { tooSmall.Add(fv); continue; }
            int at = img.Ptr(fv + 8), nattr = img.Data[fv + 76], nv = (int)img.U32(fv + 80);
            int stride = (int)img.U32(img.Ptr(fv + 56));
            int buf = gpuBase + (int)img.U32(fv + 72);
            for (int a = 0; a < nattr; a++)
            {
                int fa = at + a * 16;
                if (img.InlineString(img.U64(fa)) != "_i0") continue;
                ushort fmt = BinaryPrimitives.ReadUInt16BigEndian(img.Data.AsSpan(fa + 8));
                int off = img.U16(fa + 12);
                int bits = (fmt >> 8) != 3 ? 0 : (fmt & 0xFF) switch { 0x02 or 0x09 or 0x0B => 8, 0x0A or 0x12 or 0x15 => 16, _ => 0 };
                if (bits == 0) throw new NotSupportedException($"Rigid-skinned shape {s}: _i0 format {fmt:X4} isn't an unsigned 8/16-bit index");
                for (int v = 0; v < nv; v++)
                {
                    int p = buf + v * stride + off;
                    int idx = bits == 8 ? outFile[p] : BinaryPrimitives.ReadUInt16LittleEndian(outFile.AsSpan(p));
                    if (idx < smooth) continue;
                    idx += shift;
                    if (bits == 8) outFile[p] = (byte)idx;
                    else BinaryPrimitives.WriteUInt16LittleEndian(outFile.AsSpan(p), (ushort)idx);
                    count++;
                }
            }
        }
        for (int s = 0; s < nsh; s++)
            if (img.Data[shs + s * 96 + 90] == 1 && tooSmall.Contains(vbs + img.U16(shs + s * 96 + 86) * 88)) overflow.Add(s);
        return count;

        // whether shifting this buffer's 8-bit rigid indices would pass 255
        bool Overflows(int fv)
        {
            int at = img.Ptr(fv + 8), nattr = img.Data[fv + 76], nv = (int)img.U32(fv + 80);
            int stride = (int)img.U32(img.Ptr(fv + 56));
            int buf = gpuBase + (int)img.U32(fv + 72);
            for (int a = 0; a < nattr; a++)
            {
                int fa = at + a * 16;
                if (img.InlineString(img.U64(fa)) != "_i0") continue;
                ushort fmt = BinaryPrimitives.ReadUInt16BigEndian(img.Data.AsSpan(fa + 8));
                if ((fmt >> 8) != 3 || (fmt & 0xFF) is not (0x02 or 0x09 or 0x0B)) return false;
                int off = img.U16(fa + 12);
                for (int v = 0; v < nv; v++)
                {
                    int idx = outFile[buf + v * stride + off];
                    if (idx >= smooth && idx + shift > 255) return true;
                }
            }
            return false;
        }
    }

    /// Bone flags: visible, rotation mode, the 0x00800000 bit every vanilla bone below the root carries, and the
    /// transform bits (24: uniform scale, 25: scale volume one, 26: rotation zero, 27: translation zero).
    static uint Flags(SkeletonMerge.Bone b, bool euler)
    {
        uint f = (b.Visible ? 1u : 0) | (euler ? 0x1000u : 0) | 0x00800000u;
        var s = b.Scale;
        if (s.X == s.Y && s.Y == s.Z) f |= 1u << 24;
        if (MathF.Abs(s.X * s.Y * s.Z - 1) < 1e-6f) f |= 2u << 24;
        if (MathF.Abs(MathF.Abs(b.Rotation.W) - 1) < 1e-7f) f |= 4u << 24;
        if (b.Translation == Vector3.Zero) f |= 8u << 24;
        return f;
    }

    /// Euler XYZ angles (radians) of a rotation, matching BfresMath.FromEulerXYZ (q = qz * qy * qx).
    public static Vector3 EulerXYZ(Quaternion q)
    {
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q));
        // row-vector m = Rx * Ry * Rz: m13 = -sin(y)
        float cy = MathF.Sqrt(m.M23 * m.M23 + m.M33 * m.M33);
        float y = MathF.Atan2(-m.M13, cy);   // atan2 keeps precision near ±90° where asin doesn't
        float x, z;
        if (cy > 1e-6f) { x = MathF.Atan2(m.M23, m.M33); z = MathF.Atan2(m.M12, m.M11); }
        else { x = MathF.Atan2(-m.M32, m.M22); z = 0; }
        return new Vector3(x, y, z);
    }

    static float F(byte[] d, int o) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(o));
    static byte[] Floats(params float[] v) { var b = new byte[v.Length * 4]; for (int i = 0; i < v.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(i * 4), v[i]); return b; }
    static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); return b; }
    static byte[] I16(short v) { var b = new byte[2]; BinaryPrimitives.WriteInt16LittleEndian(b, v); return b; }
    static void PutU16(byte[] a, int o, int v) => BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(o), (ushort)v);
    static void PutU32(byte[] a, int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(o), v);
    static void PutU64(byte[] a, int o, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(a.AsSpan(o), v);
}
