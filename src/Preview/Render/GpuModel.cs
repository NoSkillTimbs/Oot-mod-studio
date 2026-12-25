using System.Numerics;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;

namespace OotModStudio.Preview.Render;

/// GL resources for one PreviewModel: one static VAO/VBO/IBO per mesh plus an RGBA32F bone-matrix texture.
/// Skinning happens in the vertex shader, so a pose change only uploads boneCount*64 bytes.
internal sealed class GpuModel : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Vtx
    {
        public Vector3 P, N; public Vector2 Uv;
        public ushort B0, B1, B2, B3, B4, B5, B6, B7;
        public Vector4 W0, W1;
        public uint C;   // vertex colour _c0, RGBA8 (white when the file has none)
    }

    public sealed class Mesh
    {
        public int Vao, Vbo, Ibo, IndexCount;   // IndexCount: LOD0's
        /// Every detail level's first index (in the shared index buffer) and count, nearest first.
        public int[] LodFirst = [0], LodCount = [0];
        /// The file has vertex colours for this mesh (_c0).
        public bool HasColours;
        /// Index count and byte offset of detail level <paramref name="level"/> (past the last: the last).
        public (int Count, int ByteOffset) Lod(int level) { int l = Math.Clamp(level, 0, LodCount.Length - 1); return (LodCount[l], LodFirst[l] * 4); }
        public int HighlightVbo;      // per-vertex tint amount (attribute 7), 0 = none made yet
        public int[] TopBones = [];   // distinct dominant bones of the vertices this mesh actually indexes
    }

    public PreviewModel Model { get; }
    /// The bones its own file hides (worn gear and attachments; the character's are the viewport's).
    public HashSet<string> DefaultHidden { get; }
    public Mesh[] Meshes { get; }
    public int BoneTexture { get; }
    public int BoneCount { get; private set; }
    float[] _bonePixels = [];

    public GpuModel(PreviewModel model)
    {
        Model = model;
        DefaultHidden = model.PreviewHidden().ToHashSet(StringComparer.Ordinal);
        Meshes = new Mesh[model.Meshes.Count];
        for (int i = 0; i < Meshes.Length; i++) Meshes[i] = Build(model.Meshes[i], model.Bones.Count, model.Materials.ElementAtOrDefault(model.Meshes[i].Material));
        BoneTexture = GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, BoneTexture);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMaxLevel, 0);
        UploadBones(model.Bones.Count > 0 ? model.Skin(Pose.Bind(model)) : []);
    }

    static Mesh Build(PreviewMesh m, int boneCount, PreviewMaterial? material)
    {
        var uv = m.PictureUv ?? m.Uv0;
        var move = MaterialMaps.PictureMove(material, m.PictureUv != null);   // the material's own tiling
        int n = m.Positions.Length, infl = Math.Max(1, m.Influences);
        var v = new Vtx[n];
        Span<ushort> b = stackalloc ushort[8];
        Span<float> w = stackalloc float[8];
        for (int i = 0; i < n; i++)
        {
            b.Clear(); w.Clear();
            for (int k = 0; k < Math.Min(infl, 8); k++)
            {
                int bi = i * infl + k;
                int bone = bi < m.Bones.Length ? m.Bones[bi] : 0;
                b[k] = (ushort)Math.Clamp(bone, 0, Math.Max(boneCount - 1, 0));
                w[k] = bi < m.Weights.Length ? m.Weights[bi] : (k == 0 ? 1 : 0);
            }
            if (boneCount == 0) { w.Clear(); }   // no skeleton: shader falls back to the bind position
            uint col = 0xFFFFFFFFu;
            if (m.Colours is { } cs && i < cs.Length)
            {
                var c = Vector4.Clamp(cs[i], Vector4.Zero, Vector4.One);
                col = (uint)MathF.Round(c.X * 255) | (uint)MathF.Round(c.Y * 255) << 8 | (uint)MathF.Round(c.Z * 255) << 16 | (uint)MathF.Round(c.W * 255) << 24;
            }
            v[i] = new Vtx
            {
                P = m.Positions[i], N = i < m.Normals.Length ? m.Normals[i] : Vector3.UnitY, Uv = i < uv.Length ? Vector2.Transform(uv[i], move) : default,
                B0 = b[0], B1 = b[1], B2 = b[2], B3 = b[3], B4 = b[4], B5 = b[5], B6 = b[6], B7 = b[7],
                W0 = new Vector4(w[0], w[1], w[2], w[3]), W1 = new Vector4(w[4], w[5], w[6], w[7]),
                C = col,
            };
        }

        // Dominant bone per referenced vertex, for HiddenBones.
        var top = new HashSet<int>();
        var seen = new bool[n];
        foreach (var idx in m.Indices)
        {
            if (idx >= n || seen[idx]) continue;
            seen[idx] = true;
            int best = -1; float bw = -1;
            for (int k = 0; k < infl; k++)
            {
                int bi = (int)idx * infl + k;
                if (bi >= m.Weights.Length || bi >= m.Bones.Length) break;
                if (m.Weights[bi] > bw) { bw = m.Weights[bi]; best = m.Bones[bi]; }
            }
            if (best >= 0) top.Add(best);
        }

        var mesh = new Mesh { IndexCount = m.Indices.Length, TopBones = [.. top], HasColours = m.Colours != null };
        mesh.Vao = GL.GenVertexArray();
        GL.BindVertexArray(mesh.Vao);
        mesh.Vbo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ArrayBuffer, mesh.Vbo);
        int stride = Marshal.SizeOf<Vtx>();
        GL.BufferData(BufferTarget.ArrayBuffer, n * stride, v, BufferUsageHint.StaticDraw);
        GL.EnableVertexAttribArray(0); GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, 0);
        GL.EnableVertexAttribArray(1); GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, 12);
        GL.EnableVertexAttribArray(2); GL.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, 24);
        GL.EnableVertexAttribArray(3); GL.VertexAttribIPointer(3, 4, VertexAttribIntegerType.UnsignedShort, stride, 32);
        GL.EnableVertexAttribArray(4); GL.VertexAttribIPointer(4, 4, VertexAttribIntegerType.UnsignedShort, stride, 40);
        GL.EnableVertexAttribArray(5); GL.VertexAttribPointer(5, 4, VertexAttribPointerType.Float, false, stride, 48);
        GL.EnableVertexAttribArray(6); GL.VertexAttribPointer(6, 4, VertexAttribPointerType.Float, false, stride, 64);
        GL.EnableVertexAttribArray(8); GL.VertexAttribPointer(8, 4, VertexAttribPointerType.UnsignedByte, true, stride, 80);
        mesh.Ibo = GL.GenBuffer();
        GL.BindBuffer(BufferTarget.ElementArrayBuffer, mesh.Ibo);
        // every detail level in one buffer, nearest first
        int levels = m.LodCount;
        mesh.LodFirst = new int[levels]; mesh.LodCount = new int[levels];
        int total = 0;
        for (int l = 0; l < levels; l++) { var li = m.IndicesAt(l); mesh.LodFirst[l] = total; mesh.LodCount[l] = li.Length; total += li.Length; }
        uint[] ind;
        if (levels == 1) ind = m.Indices.Length > 0 ? m.Indices : [0u];
        else
        {
            ind = new uint[Math.Max(1, total)];
            for (int l = 0; l < levels; l++) m.IndicesAt(l).CopyTo(ind, mesh.LodFirst[l]);
        }
        GL.BufferData(BufferTarget.ElementArrayBuffer, ind.Length * 4, ind, BufferUsageHint.StaticDraw);
        GL.BindVertexArray(0);
        return mesh;
    }

    /// Uploads skinning matrices (row-vector, InverseBind * World). Empty -> one identity bone.
    public void UploadBones(Matrix4x4[] skin)
    {
        int count = Math.Max(skin.Length, 1);
        if (_bonePixels.Length != count * 16) _bonePixels = new float[count * 16];
        if (skin.Length == 0) Write(Matrix4x4.Identity, 0);
        else for (int i = 0; i < skin.Length; i++) Write(skin[i], i);
        GL.BindTexture(TextureTarget.Texture2D, BoneTexture);
        if (count != BoneCount)
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, count * 4, 1, 0, PixelFormat.Rgba, PixelType.Float, _bonePixels);
        else
            GL.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, count * 4, 1, PixelFormat.Rgba, PixelType.Float, _bonePixels);
        BoneCount = count;

        void Write(in Matrix4x4 m, int i) => MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(in m, 1)).CopyTo(_bonePixels.AsSpan(i * 16, 16));
    }

    /// Per-vertex highlight (0..1, tinted red by the shader) for one mesh; null removes it. Needs the GL context current.
    public void SetHighlight(int mesh, float[]? amount)
    {
        if (mesh < 0 || mesh >= Meshes.Length) return;
        var m = Meshes[mesh];
        GL.BindVertexArray(m.Vao);
        if (amount == null)
        {
            GL.DisableVertexAttribArray(7);
            if (m.HighlightVbo != 0) { GL.DeleteBuffer(m.HighlightVbo); m.HighlightVbo = 0; }
        }
        else
        {
            if (m.HighlightVbo == 0) m.HighlightVbo = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ArrayBuffer, m.HighlightVbo);
            var data = amount.Length == Model.Meshes[mesh].Positions.Length ? amount : new float[Model.Meshes[mesh].Positions.Length];
            if (!ReferenceEquals(data, amount)) Array.Copy(amount, data, Math.Min(amount.Length, data.Length));
            GL.BufferData(BufferTarget.ArrayBuffer, Math.Max(1, data.Length) * 4, data.Length > 0 ? data : [0f], BufferUsageHint.StaticDraw);
            GL.EnableVertexAttribArray(7); GL.VertexAttribPointer(7, 1, VertexAttribPointerType.Float, false, 4, 0);
        }
        GL.BindVertexArray(0);
    }

    public void Dispose()
    {
        foreach (var m in Meshes) { GL.DeleteBuffer(m.Vbo); GL.DeleteBuffer(m.Ibo); GL.DeleteVertexArray(m.Vao); if (m.HighlightVbo != 0) GL.DeleteBuffer(m.HighlightVbo); }
        GL.DeleteTexture(BoneTexture);
    }
}
