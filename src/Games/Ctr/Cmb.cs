using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OotModStudio.Import;
using OotModStudio.Import.Materials;

namespace OotModStudio.Games.Ctr;

/// A texture slot of a CMB or CTXB: where its levels live in the file and how they're encoded.
public sealed record CtrTextureSlot(string Name, int Width, int Height, PicaFormat Format, int Levels, int DataOffset, int Size);

/// Grezzo's CMB model (OoT3D v6, MM3D v10), read the way noclip.website's OcarinaOfTime3D/cmb.ts documents it:
/// skeleton (skl), materials (mats, first texture binding), textures (tex + texture data), meshes (sklm: mshs/shp/sepd/
/// prms/prm), vertex attribute streams (vatr) and the index buffer. Writes: texture replacement in place.
public sealed class CmbFile
{
    public enum CmbVersion { Ocarina, Majora }

    public sealed record Bone(int Id, int Parent, Vector3 Scale, Vector3 Rotation, Vector3 Translation);
    public sealed record Material(int Texture);
    public sealed record Attrib(uint Start, float Scale, ushort DataType, ushort Mode, Vector4 Constant);
    public sealed record Prms(int SkinningMode, ushort[] BoneTable, ushort IndexType, int Count, int Offset);
    public sealed class Sepd
    {
        public Attrib Position = null!, Normal = null!, Color = null!, Uv0 = null!, BoneIndices = null!, BoneWeights = null!;
        public int BoneDimension;
        public bool HasColors;
        public List<Prms> Prims { get; } = [];
    }

    public required byte[] Data { get; init; }
    public CmbVersion Version { get; private set; }
    public string Name { get; private set; } = "";
    public List<Bone> Bones { get; } = [];
    public List<Material> Materials { get; } = [];
    public List<CtrTextureSlot> Textures { get; } = [];
    public List<(int Sepd, int Material)> Meshes { get; } = [];
    public List<Sepd> Shapes { get; } = [];
    int _texData, _idxData, _vatr;
    (int Off, int Size)[] _slices = [];   // position, normal, [tangent], color, uv0, uv1, uv2, bone idx, bone weights

    public static bool IsCmb(byte[] d) => d.Length > 0x40 && d[0] == 'c' && d[1] == 'm' && d[2] == 'b' && d[3] == ' ';

    public static CmbFile Parse(byte[] d)
    {
        if (!IsCmb(d)) throw new InvalidDataException("not a CMB model");
        var c = new CmbFile { Data = d };
        uint ver = U32(d, 0x08);
        c.Version = ver switch { 0x06 => CmbVersion.Ocarina, 0x0A => CmbVersion.Majora, _ => throw new InvalidDataException($"CMB version {ver:X} isn't OoT3D (6) or MM3D (10)") };
        c.Name = Str(d, 0x10, 0x10);
        bool mm = c.Version == CmbVersion.Majora;
        int ci = 0x24;
        int skl = (int)U32(d, ci); ci += 4;
        if (mm) ci += 4;   // qtrs
        int mats = (int)U32(d, ci); ci += 4;
        c._texData = (int)U32(d, ci + 0x14);
        int tex = (int)U32(d, ci); ci += 4;
        int sklm = (int)U32(d, ci); ci += 4;
        ci += 4;            // luts
        c._vatr = (int)U32(d, ci); ci += 4;
        c._idxData = (int)U32(d, ci);

        // skeleton
        int nb = (int)U32(d, skl + 8);
        for (int i = 0, o = skl + 0x10; i < nb; i++, o += mm ? 0x2C : 0x28)
            c.Bones.Add(new Bone(BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(o)) & 0x0FFF, BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(o + 2)),
                                 V3(d, o + 4), V3(d, o + 0x10), V3(d, o + 0x1C)));
        // materials: the first texture binding
        int nm = (int)U32(d, mats + 8), msize = 0x15C + (mm ? 0x10 : 0);
        for (int i = 0; i < nm; i++) c.Materials.Add(new Material(BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(mats + 0x0C + i * msize + 0x10))));
        c.Textures.AddRange(ReadTexChunk(d, tex, c._texData));
        // vertex streams
        int ns = mm ? 9 : 8;
        c._slices = new (int, int)[ns];
        for (int i = 0; i < ns; i++) c._slices[i] = ((int)U32(d, c._vatr + 0x0C + i * 8 + 4), (int)U32(d, c._vatr + 0x0C + i * 8));
        // meshes and shapes
        int mshs = sklm + (int)U32(d, sklm + 8), shp = sklm + (int)U32(d, sklm + 0x0C);
        int nmesh = (int)U32(d, mshs + 8);
        for (int i = 0; i < nmesh; i++)
        {
            int o = mshs + 0x10 + i * (mm ? 0x0C : 0x04);
            c.Meshes.Add((U16(d, o), d[o + 2]));
        }
        int nshp = (int)U32(d, shp + 8);
        for (int i = 0; i < nshp; i++) c.Shapes.Add(ReadSepd(d, shp + U16(d, shp + 0x10 + i * 2), mm));
        return c;
    }

    static Sepd ReadSepd(byte[] d, int at, bool mm)
    {
        var s = new Sepd();
        int count = U16(d, at + 8), flags = U16(d, at + 0x0A);
        s.HasColors = mm ? (flags >> 3 & 1) != 0 : (flags >> 2 & 1) != 0;
        int a = at + 0x24;
        Attrib Next() { var r = new Attrib(U32(d, a), F(d, a + 4), U16(d, a + 8), U16(d, a + 0x0A), new Vector4(F(d, a + 0x0C), F(d, a + 0x10), F(d, a + 0x14), F(d, a + 0x18))); a += 0x1C; return r; }
        s.Position = Next(); s.Normal = Next();
        if (mm) Next();   // tangent
        s.Color = Next(); s.Uv0 = Next(); Next(); Next();
        s.BoneIndices = Next(); s.BoneWeights = Next();
        s.BoneDimension = U16(d, a); a += 4;
        for (int i = 0; i < count; i++)
        {
            int p = at + U16(d, a + i * 2);
            int mode = U16(d, p + 0x0C), nbt = U16(d, p + 0x0E);
            int bto = p + (int)U32(d, p + 0x10);
            var bt = new ushort[nbt];
            for (int k = 0; k < nbt; k++) bt[k] = U16(d, bto + k * 2);
            int prm = p + (int)U32(d, p + 0x14);
            s.Prims.Add(new Prms(mode, bt, U16(d, prm + 0x10), U16(d, prm + 0x14), U16(d, prm + 0x16) * 2));
        }
        return s;
    }

    public static List<CtrTextureSlot> ReadTexChunk(byte[] d, int tex, int texData)
    {
        var list = new List<CtrTextureSlot>();
        if (tex <= 0 || tex + 0x0C > d.Length) return list;
        int n = (int)U32(d, tex + 8);
        for (int i = 0, o = tex + 0x0C; i < n; i++, o += 0x24)
        {
            int size = (int)U32(d, o), levels = U16(d, o + 4), w = U16(d, o + 8), h = U16(d, o + 0x0A);
            uint gl = U32(d, o + 0x0C);
            int dataOff = (int)U32(d, o + 0x10);
            var f = CtrTexture.FromGl(gl) ?? (d[o + 6] != 0 ? PicaFormat.ETC1 : PicaFormat.RGBA8);
            list.Add(new CtrTextureSlot(Str(d, o + 0x14, 0x10), w, h, f, Math.Max(1, levels), texData + dataOff, size));
        }
        return list;
    }

    /// Level 0 of a texture slot, RGBA8 top row first.
    public static RgbaImage DecodeSlot(byte[] d, CtrTextureSlot t) =>
        new(t.Width, t.Height, CtrTexture.Decode(t.Format, t.Width, t.Height, d.AsSpan(t.DataOffset, Math.Min(t.Size, d.Length - t.DataOffset))));

    /// Re-encodes an image into a slot (resized to the slot, every mip level, in the slot's own format), in place.
    public static void ReplaceSlot(byte[] d, CtrTextureSlot t, RgbaImage img)
    {
        int at = t.DataOffset, w = t.Width, h = t.Height;
        var cur = Export.N64.N64TextureEncoder.Resize(img, w, h);
        for (int level = 0; level < t.Levels && w >= 8 && h >= 8; level++)
        {
            var enc = CtrTexture.Encode(t.Format, w, h, cur.Rgba);
            if (at + enc.Length > t.DataOffset + t.Size + 1 || at + enc.Length > d.Length) break;
            enc.CopyTo(d, at);
            at += enc.Length;
            w /= 2; h /= 2;
            cur = Export.N64.N64TextureEncoder.Resize(cur, w, h);
        }
    }

    // ---------------------------------------------------------------------- as an import source

    /// CMB units are the N64's (Grezzo kept the original scale: young Link is about 4,500 units): the N64 importer's
    /// 1/4000 to metres.
    public const float UnitScale = Import.Source.N64.N64ModelBuilder.UnitScale;

    public SourceModel ToSourceModel(string file)
    {
        var src = new SourceModel { File = file };
        var world = BoneWorld();
        for (int i = 0; i < Bones.Count; i++)
        {
            var w = world[i]; w.Translation *= UnitScale;
            src.Bones.Add(new SourceBone { Name = $"bone_{Bones[i].Id:00}", Parent = Bones[i].Parent, BindWorld = Import.Source.ModelImporter.Rigid(w) });
        }
        for (int i = 0; i < Materials.Count; i++)
        {
            var sm = new SourceMaterial { Name = $"{Name}_mat{i:00}" };
            int ti = Materials[i].Texture;
            if (ti >= 0 && ti < Textures.Count)
            {
                try
                {
                    var img = DecodeSlot(Data, Textures[ti]);
                    sm.EmbeddedAlbedo = (img.W, img.H, img.Rgba);
                    if (img.HasTransparency()) sm.FileTransparency = Preview.Transparency.CutOut;
                }
                catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException) { src.Warnings.Add($"texture {Textures[ti].Name} couldn't be decoded"); }
            }
            src.Materials.Add(sm);
        }
        if (src.Materials.Count == 0) src.Materials.Add(new SourceMaterial { Name = "default" });
        const int K = MeshData.MaxInfluences;
        for (int mi = 0; mi < Meshes.Count; mi++)
        {
            var (sepdIdx, mat) = Meshes[mi];
            if (sepdIdx >= Shapes.Count) continue;
            var s = Shapes[sepdIdx];
            var pos = new List<Vector3>(); var nrm = new List<Vector3>(); var uv = new List<Vector2>(); var col = new List<Vector4>();
            var bi = new List<int>(); var bw = new List<float>(); var idx = new List<uint>();
            foreach (var p in s.Prims)
            {
                var map = new Dictionary<int, uint>();
                for (int k = 0; k < p.Count; k++)
                {
                    int at = _idxData + p.Offset + k * (p.IndexType == 0x1401 ? 1 : 2);
                    int v = p.IndexType == 0x1401 ? Data[at] : U16(Data, at);
                    if (!map.TryGetValue(v, out uint nv))
                    {
                        nv = (uint)pos.Count; map[v] = nv;
                        var pp = Read(s.Position, 0, v, 3); var nn = Read(s.Normal, 1, v, 3);
                        var tc = Read(s.Uv0, mm ? 4 : 3, v, 2);
                        var cc = s.HasColors ? Read(s.Color, mm ? 3 : 2, v, 4) : Vector4.One;
                        int[] bones = new int[K]; float[] wts = new float[K];
                        if (p.SkinningMode == 2 && s.BoneDimension > 0)
                        {
                            var ix = Read(s.BoneIndices, mm ? 7 : 6, v, s.BoneDimension); var wx = Read(s.BoneWeights, mm ? 8 : 7, v, s.BoneDimension);
                            float sum = 0;
                            for (int j = 0; j < s.BoneDimension && j < 4; j++) { bones[j] = Table(p, (int)ix[j]); wts[j] = wx[j]; sum += wx[j]; }
                            if (sum > 0) for (int j = 0; j < K; j++) wts[j] /= sum; else { wts[0] = 1; }
                            pos.Add(new Vector3(pp.X, pp.Y, pp.Z) * UnitScale);
                            nrm.Add(Norm(new Vector3(nn.X, nn.Y, nn.Z)));
                        }
                        else
                        {
                            int b = p.SkinningMode == 1 && s.BoneDimension > 0 ? Table(p, (int)Read(s.BoneIndices, mm ? 7 : 6, v, 1).X) : Table(p, 0);
                            bones[0] = b; wts[0] = 1;
                            var wm = b >= 0 && b < world.Length ? world[b] : Matrix4x4.Identity;
                            var q = Vector3.Transform(new Vector3(pp.X, pp.Y, pp.Z), wm);
                            pos.Add(q * UnitScale);
                            nrm.Add(Norm(Vector3.TransformNormal(new Vector3(nn.X, nn.Y, nn.Z), wm)));
                        }
                        uv.Add(new Vector2(tc.X, 1 - tc.Y));
                        col.Add(cc);
                        bi.AddRange(bones.Select(x => Math.Max(0, x))); bw.AddRange(wts);
                    }
                    idx.Add(nv);
                }
            }
            if (idx.Count < 3) continue;
            var md = new MeshData
            {
                Name = $"{Name}_mesh{mi:00}", Material = Math.Clamp(mat, 0, src.Materials.Count - 1),
                Positions = pos.ToArray(), Normals = nrm.ToArray(), Uv0 = uv.ToArray(), Indices = idx.ToArray(),
                BoneIndices = bi.ToArray(), Weights = bw.ToArray(),
            };
            if (s.HasColors && ModelImporterValid(col)) { md.Colors = col.ToArray(); md.Origins["_c0"] = AttributeOrigin.Source; }
            src.Meshes.Add(md);
        }
        src.Warnings.Add($"3DS CMB {Name} ({Version}): {Bones.Count} bones, {Shapes.Count} shapes, {Textures.Count} textures; bone names aren't stored in CMB files");
        return src;
    }

    bool mm => Version == CmbVersion.Majora;
    static bool ModelImporterValid(List<Vector4> c) => Import.Source.ModelImporter.ValidColors(c);
    static Vector3 Norm(Vector3 n) => n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
    int Table(Prms p, int i) => p.BoneTable.Length == 0 ? 0 : p.BoneTable[Math.Clamp(i, 0, p.BoneTable.Length - 1)] is var b && b < Bones.Count ? b : 0;

    /// One vertex attribute (array or constant), scaled.
    Vector4 Read(Attrib a, int slice, int v, int comps)
    {
        if (a.Mode == 1) return a.Constant;
        int size = a.DataType switch { 0x1400 or 0x1401 => 1, 0x1402 or 0x1403 => 2, _ => 4 };
        int at = _vatr + _slices[slice].Off + (int)a.Start + v * size * comps;
        var r = Vector4.Zero;
        for (int k = 0; k < comps && k < 4; k++)
        {
            int o = at + k * size;
            if (o + size > Data.Length) break;
            float x = a.DataType switch
            {
                0x1400 => (sbyte)Data[o], 0x1401 => Data[o], 0x1402 => BinaryPrimitives.ReadInt16LittleEndian(Data.AsSpan(o)),
                0x1403 => U16(Data, o), 0x1404 => BinaryPrimitives.ReadInt32LittleEndian(Data.AsSpan(o)), 0x1405 => U32(Data, o), _ => F(Data, o),
            };
            r = k switch { 0 => r with { X = x * a.Scale }, 1 => r with { Y = x * a.Scale }, 2 => r with { Z = x * a.Scale }, _ => r with { W = x * a.Scale } };
        }
        return r;
    }

    /// Bind-pose world matrices: scale, rotation X then Y then Z, translation, times the parent's.
    public Matrix4x4[] BoneWorld()
    {
        var w = new Matrix4x4[Bones.Count];
        var done = new bool[Bones.Count];
        Matrix4x4 Get(int i, int depth)
        {
            if (done[i]) return w[i];
            var b = Bones[i];
            var local = Matrix4x4.CreateScale(b.Scale == Vector3.Zero ? Vector3.One : b.Scale) * Matrix4x4.CreateRotationX(b.Rotation.X) * Matrix4x4.CreateRotationY(b.Rotation.Y)
                        * Matrix4x4.CreateRotationZ(b.Rotation.Z) * Matrix4x4.CreateTranslation(b.Translation);
            w[i] = b.Parent >= 0 && b.Parent < Bones.Count && b.Parent != i && depth < 128 ? local * Get(b.Parent, depth + 1) : local;
            done[i] = true;
            return w[i];
        }
        for (int i = 0; i < Bones.Count; i++) Get(i, 0);
        return w;
    }

    static Vector3 V3(byte[] d, int at) => new(F(d, at), F(d, at + 4), F(d, at + 8));
    static float F(byte[] d, int at) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(at));
    static ushort U16(byte[] d, int at) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at));
    static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));
    static string Str(byte[] d, int at, int max)
    {
        int e = at;
        while (e < d.Length && e < at + max && d[e] != 0) e++;
        return Encoding.ASCII.GetString(d, at, e - at);
    }
}

/// CTXB texture bundle: 'ctxb', size, 1, tex chunk offset (0x10), texture data offset (0x14); same tex chunk as CMB.
public static class Ctxb
{
    public static bool IsCtxb(byte[] d) => d.Length > 0x18 && d[0] == 'c' && d[1] == 't' && d[2] == 'x' && d[3] == 'b';

    public static List<CtrTextureSlot> Slots(byte[] d)
    {
        if (!IsCtxb(d)) throw new InvalidDataException("not a CTXB");
        return CmbFile.ReadTexChunk(d, (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(0x10)), (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(0x14)));
    }
}
