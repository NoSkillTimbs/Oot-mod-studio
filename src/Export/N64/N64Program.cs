using System.Numerics;
using OotModStudio.Import;
using OotModStudio.Import.Materials;
using OotModStudio.Import.Source.N64;
using OotModStudio.Preview;

namespace OotModStudio.Export.N64;

public enum N64Skinning
{
    /// Each vertex follows its own limb (loaded under that limb's segment 0x0D matrix), so joints bend like Link's:
    /// the N64 form of skinning (one bone per vertex; triangles between limbs stretch).
    Skinned,
    /// Every triangle follows one limb (no 0x0D matrices): simplest, but joints open gaps when they bend.
    Rigid,
}

public enum HeldItemHands
{
    /// SoH/2Ship: hands holding an item keep the vanilla list (Link's hand with the item), so items stay visible.
    KeepVanilla,
    /// Replace them with the model's hand: the hand matches, but the held item disappears.
    ModelHands,
}

public sealed class N64ExportOptions
{
    public N64Character Character { get; set; } = N64Character.OotAdult;
    /// 0 = the character's recommended count, negative = keep every triangle.
    public int TargetTriangles { get; set; }
    public N64Skinning Skinning { get; set; } = N64Skinning.Skinned;
    /// Use the file's vertex colours as shade (unlit) instead of normals (lit). Only meshes that have colours.
    public bool UseVertexColours { get; set; }
    public N64TexFormat TextureFormat { get; set; } = N64TexFormat.Auto;
    public int MaxTextureSide { get; set; } = 64;
    public HeldItemHands HeldItemHands { get; set; } = HeldItemHands.KeepVanilla;
    /// Model name / author for the PlayerModelManager header and the mod folder.
    public string Name { get; set; } = "Custom model";
    public string Author { get; set; } = "";
    /// SoH: put resources under alt/ (switchable with the game's alternate-assets toggle) instead of replacing outright.
    public bool AltAssets { get; set; }
    /// Images for materials whose texture isn't embedded or on disk (game textures); null = only embedded and files.
    public Func<SourceMaterial, RgbaImage?>? ImageResolver { get; set; }
}

/// What a display-list command refers to; resolved to an address by the writer (segment 06 in a .zobj, a resource
/// path hash in an .otr/.o2r).
public enum RefKind { None, Texture, Palette, Vertex, Material, Empty }

public readonly record struct Op(uint W0, uint W1, RefKind Ref = RefKind.None, int Id = 0, int Offset = 0)
{
    public static implicit operator Op(Gbi.Cmd c) => new(c.W0, c.W1);
}

public sealed class DlProgram
{
    public required string Name { get; init; }
    public List<Op> Ops { get; } = [];
    public int Triangles { get; set; }
    public int Vertices { get; set; }
    public int Batches { get; set; }
}

public sealed class N64Material
{
    public required string Name { get; init; }
    public int Texture { get; init; } = -1;
    public required DlProgram Setup { get; init; }
    public Transparency Transparency { get; init; }
    public bool VertexColour { get; init; }
}

/// The model as N64 data, before addresses are assigned: textures, one vertex buffer per program, material setup lists
/// and one display list per limb. The .zobj and SoH writers lay it out.
public sealed class N64Program
{
    public required N64Character Character { get; init; }
    public List<EncodedTexture> Textures { get; } = [];
    public List<N64Material> Materials { get; } = [];
    /// Vertex buffers (16-byte N64 Vtx, big-endian), referenced by Op.Id.
    public List<byte[]> VertexBuffers { get; } = [];
    /// Per limb (21): its display list, or null for limbs without one.
    public DlProgram?[] Limbs { get; } = new DlProgram?[N64Character.LimbCount];
    public List<string> Warnings { get; } = [];
    public List<string> Notes { get; } = [];
    public int Triangles => Limbs.Sum(l => l?.Triangles ?? 0);
    public int Vertices => Limbs.Sum(l => l?.Vertices ?? 0);
}

public static class N64ProgramBuilder
{
    const int VertexCache = 32;   // F3DEX2's vertex buffer

    sealed record VKey(int Mesh, int Vertex, int Bone);

    public static N64Program Build(FittedModel fit, N64ExportOptions opt)
    {
        var ch = opt.Character;
        var prog = new N64Program { Character = ch };
        var rest = ch.RestWorld();
        var inv = rest.Select(m => Matrix4x4.Invert(m, out var i) ? i : Matrix4x4.Identity).ToArray();
        const int K = MeshData.MaxInfluences;

        // ------------------------------------------------------------------ materials (one per source material and shading)
        var matKey = new Dictionary<(int Mat, bool Colour), int>();
        int MaterialFor(int mi, bool colour)
        {
            if (matKey.TryGetValue((mi, colour), out int id)) return id;
            var sm = mi >= 0 && mi < fit.Materials.Count ? fit.Materials[mi] : new SourceMaterial { Name = "default" };
            id = prog.Materials.Count;
            prog.Materials.Add(MakeMaterial(prog, sm, colour, opt, id));
            matKey[(mi, colour)] = id;
            return id;
        }

        // ------------------------------------------------------------------ triangles -> limbs
        var groups = new Dictionary<(int Limb, int Mat), List<VKey[]>>();
        int clamped = 0, degenerate = 0;
        for (int mi = 0; mi < fit.Meshes.Count; mi++)
        {
            var m = fit.Meshes[mi];
            bool colour = opt.UseVertexColours && m.Colors?.Length == m.VertexCount;
            int mat = MaterialFor(m.Material, colour);
            var dom = new int[m.VertexCount];
            for (int v = 0; v < m.VertexCount; v++)
            {
                int best = 0; float bw = -1;
                for (int k = 0; k < K && v * K + k < m.Weights.Length; k++)
                    if (m.Weights[v * K + k] > bw) { bw = m.Weights[v * K + k]; best = m.BoneIndices[v * K + k]; }
                dom[v] = N64Character.DlLimb(Math.Clamp(best, 0, N64Character.LimbCount - 1));
            }
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                int a = (int)m.Indices[t], b = (int)m.Indices[t + 1], c = (int)m.Indices[t + 2];
                if (a == b || b == c || a == c) continue;
                // zero-area triangles (welded or collapsed by the reduction) draw nothing
                if (Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]).LengthSquared() < 1e-14f) { degenerate++; continue; }
                int owner = Owner(m, dom, a, b, c);
                bool rigid = opt.Skinning == N64Skinning.Rigid;
                var tri = new[] { new VKey(mi, a, rigid ? owner : dom[a]), new VKey(mi, b, rigid ? owner : dom[b]), new VKey(mi, c, rigid ? owner : dom[c]) };
                if (!groups.TryGetValue((owner, mat), out var l)) groups[(owner, mat)] = l = [];
                l.Add(tri);
            }
        }

        // ------------------------------------------------------------------ limb display lists
        for (int limb = 0; limb < N64Character.LimbCount; limb++)
        {
            if (!N64Character.HasDl(limb)) continue;
            var mine = groups.Where(g => g.Key.Limb == limb).OrderBy(g => (int)prog.Materials[g.Key.Mat].Transparency).ThenBy(g => g.Key.Mat).ToList();
            prog.Limbs[limb] = EmitLimb(prog, fit, inv, limb, mine.Select(g => (g.Key.Mat, g.Value)).ToList(), rigid: false, ref clamped);
        }
        if (degenerate > 0) prog.Notes.Add($"{degenerate} zero-area triangle(s) left out");
        if (clamped > 0) prog.Warnings.Add($"{clamped} vertex position(s) or texture coordinate(s) were outside the N64's 16-bit range and were clamped");
        int cross = groups.Values.Sum(l => l.Count(t => t[0].Bone != t[1].Bone || t[1].Bone != t[2].Bone));
        prog.Notes.Add("per limb: " + string.Join(", ", Enumerable.Range(0, N64Character.LimbCount).Where(i => prog.Limbs[i] is { Triangles: > 0 })
                                                    .Select(i => $"{ch.LimbName(i)} {prog.Limbs[i]!.Triangles}")));
        prog.Notes.Add($"{prog.Triangles:N0} triangles, {prog.Vertices:N0} vertices in {prog.Limbs.Sum(l => l?.Batches ?? 0)} vertex loads of up to {VertexCache}; " +
                       (opt.Skinning == N64Skinning.Skinned ? $"{cross:N0} triangles span two limbs (skinned joints, segment 0x0D matrices)" : "rigid limbs"));
        return prog;
    }

    /// The limb a triangle is drawn with: the one most of its vertices follow, else the one with the most weight.
    static int Owner(MeshData m, int[] dom, int a, int b, int c)
    {
        if (dom[a] == dom[b] || dom[a] == dom[c]) return dom[a];
        if (dom[b] == dom[c]) return dom[b];
        const int K = MeshData.MaxInfluences;
        float Sum(int bone)
        {
            float s = 0;
            foreach (int v in new[] { a, b, c })
                for (int k = 0; k < K && v * K + k < m.Weights.Length; k++)
                    if (N64Character.DlLimb(Math.Max(0, m.BoneIndices[v * K + k])) == bone) s += m.Weights[v * K + k];
            return s;
        }
        return new[] { dom[a], dom[b], dom[c] }.OrderByDescending(Sum).First();
    }

    static DlProgram EmitLimb(N64Program prog, FittedModel fit, Matrix4x4[] inv, int limb, List<(int Mat, List<VKey[]> Tris)> groups, bool rigid, ref int clamped)
    {
        var ch = prog.Character;
        var dl = new DlProgram { Name = (rigid ? "Fps" : "") + ch.LimbName(limb) };
        var vb = new List<byte>();
        int buffer = prog.VertexBuffers.Count;
        prog.VertexBuffers.Add([]);
        int cur = limb;
        foreach (var (mat, tris) in groups)
        {
            if (tris.Count == 0) continue;
            dl.Ops.Add(new Op(0xDE000000, 0, RefKind.Material, mat));
            var material = prog.Materials[mat];
            var tex = material.Texture >= 0 ? prog.Textures[material.Texture] : null;
            foreach (var batch in Batches(tris))
            {
                // the batch's vertices, own limb first, then each other limb (one matrix load + one G_VTX each)
                var verts = batch.SelectMany(t => t).Distinct().OrderBy(k => k.Bone == limb ? -1 : k.Bone).ThenBy(k => k.Mesh).ThenBy(k => k.Vertex).ToList();
                var slot = new Dictionary<VKey, int>();
                for (int i = 0; i < verts.Count; i++) slot[verts[i]] = i;
                // keep texture coordinates in range: shift the batch by whole repeats
                var uvShift = Vector2.Zero;
                if (tex != null)
                {
                    float minU = verts.Min(k => fit.Meshes[k.Mesh].Uv0.ElementAtOrDefault(k.Vertex).X), minV = verts.Min(k => fit.Meshes[k.Mesh].Uv0.ElementAtOrDefault(k.Vertex).Y);
                    uvShift = new Vector2(MathF.Floor(minU), MathF.Floor(minV));
                }
                int start = 0;
                while (start < verts.Count)
                {
                    int bone = verts[start].Bone, end = start;
                    while (end < verts.Count && verts[end].Bone == bone) end++;
                    if (!rigid && bone != cur)
                    {
                        dl.Ops.Add(Gbi.MtxLoad(0x0D000000u + (uint)N64Character.MatrixSlot[bone] * 0x40));
                        cur = bone;
                    }
                    dl.Ops.Add(new Op(Gbi.Vtx(end - start, start, 0).W0, 0, RefKind.Vertex, buffer, vb.Count));
                    for (int i = start; i < end; i++) WriteVertex(vb, fit, verts[i], inv, tex, uvShift, material, ref clamped);
                    start = end;
                }
                for (int i = 0; i < batch.Count; i += 2)
                {
                    var t0 = batch[i];
                    if (i + 1 < batch.Count)
                    {
                        var t1 = batch[i + 1];
                        dl.Ops.Add(Gbi.Tri2(slot[t0[0]], slot[t0[1]], slot[t0[2]], slot[t1[0]], slot[t1[1]], slot[t1[2]]));
                    }
                    else dl.Ops.Add(Gbi.Tri1(slot[t0[0]], slot[t0[1]], slot[t0[2]]));
                }
                dl.Triangles += batch.Count;
                dl.Vertices += verts.Count;
                dl.Batches++;
            }
        }
        // leave the limb's own matrix current: hand lists are followed by held items drawn with it
        if (!rigid && cur != limb) dl.Ops.Add(Gbi.MtxLoad(0x0D000000u + (uint)N64Character.MatrixSlot[limb] * 0x40));
        dl.Ops.Add(Gbi.EndDl());
        prog.VertexBuffers[buffer] = vb.ToArray();
        return dl;
    }

    /// Greedy batches of up to 32 distinct vertices, growing each batch through triangles that share its vertices.
    static List<List<VKey[]>> Batches(List<VKey[]> tris)
    {
        var result = new List<List<VKey[]>>();
        var byVertex = new Dictionary<VKey, List<int>>();
        for (int i = 0; i < tris.Count; i++) foreach (var k in tris[i]) { if (!byVertex.TryGetValue(k, out var l)) byVertex[k] = l = []; l.Add(i); }
        var used = new bool[tris.Count];
        int next = 0;
        while (true)
        {
            while (next < tris.Count && used[next]) next++;
            if (next >= tris.Count) break;
            var batch = new List<VKey[]>();
            var set = new HashSet<VKey>();
            var frontier = new Queue<int>();
            frontier.Enqueue(next);
            while (true)
            {
                int ti = -1;
                while (frontier.Count > 0) { int c = frontier.Dequeue(); if (!used[c]) { ti = c; break; } }
                if (ti < 0)
                {
                    // nothing adjacent left: continue with the next unused triangle in order if it still fits
                    int j = next; while (j < tris.Count && used[j]) j++;
                    if (j >= tris.Count) break;
                    ti = j;
                }
                int add = tris[ti].Count(k => !set.Contains(k));
                if (set.Count + add > VertexCache) break;
                used[ti] = true;
                batch.Add(tris[ti]);
                foreach (var k in tris[ti]) if (set.Add(k)) foreach (int n in byVertex[k]) if (!used[n]) frontier.Enqueue(n);
            }
            if (batch.Count == 0) { used[next] = true; continue; }   // (can't happen: a triangle has 3 <= 32 vertices)
            result.Add(batch);
        }
        return result;
    }

    static void WriteVertex(List<byte> vb, FittedModel fit, VKey k, Matrix4x4[] inv, EncodedTexture? tex, Vector2 uvShift, N64Material mat, ref int clamped)
    {
        var m = fit.Meshes[k.Mesh];
        var p = Vector3.Transform(m.Positions[k.Vertex] / N64ModelBuilder.UnitScale, inv[k.Bone]);
        short S(float f, ref int c) { if (f is > short.MaxValue or < short.MinValue) c++; return (short)Math.Clamp(MathF.Round(f), short.MinValue, short.MaxValue); }
        short x = S(p.X, ref clamped), y = S(p.Y, ref clamped), z = S(p.Z, ref clamped);
        short s = 0, t = 0;
        if (tex != null && k.Vertex < m.Uv0.Length)
        {
            var uv = m.Uv0[k.Vertex] - uvShift;
            s = S(uv.X * tex.W * 32, ref clamped); t = S(uv.Y * tex.H * 32, ref clamped);
        }
        byte r, g, b, a = 255;
        bool colour = mat.VertexColour && m.Colors?.Length == m.VertexCount;
        if (colour)
        {
            var c = m.Colors![k.Vertex];
            r = (byte)Math.Clamp(c.X * 255 + 0.5f, 0, 255); g = (byte)Math.Clamp(c.Y * 255 + 0.5f, 0, 255);
            b = (byte)Math.Clamp(c.Z * 255 + 0.5f, 0, 255); a = (byte)Math.Clamp(c.W * 255 + 0.5f, 0, 255);
        }
        else
        {
            var n = k.Vertex < m.Normals.Length ? Vector3.TransformNormal(m.Normals[k.Vertex], inv[k.Bone]) : Vector3.UnitY;
            n = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
            r = (byte)(sbyte)Math.Clamp(MathF.Round(n.X * 127), -127, 127);
            g = (byte)(sbyte)Math.Clamp(MathF.Round(n.Y * 127), -127, 127);
            b = (byte)(sbyte)Math.Clamp(MathF.Round(n.Z * 127), -127, 127);
        }
        void W16(short v) { vb.Add((byte)(v >> 8)); vb.Add((byte)v); }
        W16(x); W16(y); W16(z); W16(0); W16(s); W16(t);
        vb.Add(r); vb.Add(g); vb.Add(b); vb.Add(a);
    }

    // ---------------------------------------------------------------------- materials

    static N64Material MakeMaterial(N64Program prog, SourceMaterial sm, bool vertexColour, N64ExportOptions opt, int id)
    {
        var img = LoadImage(sm, opt, prog.Warnings);
        var transparency = sm.FileTransparency ?? (img == null ? Transparency.Solid : img.HasTransparency() ? (Soft(img) ? Transparency.SeeThrough : Transparency.CutOut) : Transparency.Solid);
        int texIndex = -1;
        EncodedTexture? tex = null;
        if (img != null)
        {
            tex = N64TextureEncoder.Encode($"tex{id:00}_" + Safe(sm.Name), img, opt.TextureFormat, opt.MaxTextureSide, transparency == Transparency.SeeThrough);
            texIndex = prog.Textures.Count;
            prog.Textures.Add(tex);
            prog.Notes.Add($"texture {sm.Name}: {tex.Format} {tex.W}x{tex.H}" + (tex.Note != null ? $" ({tex.Note})" : "") + $", {tex.TmemBytes} of 4096 TMEM bytes");
        }
        var dl = new DlProgram { Name = $"mat{id:00}_" + Safe(sm.Name) + (vertexColour ? "_vc" : "") };
        var o = dl.Ops;
        o.Add(Gbi.PipeSync());
        o.Add(Gbi.CycleType(Gbi.CYC_2CYCLE));
        o.Add(Gbi.TextureLut(tex?.Fmt == Gbi.FmtCi ? Gbi.TT_RGBA16 : Gbi.TT_NONE));
        o.Add(Gbi.Texture(0xFFFF, 0xFFFF, 0, Gbi.G_TX_RENDERTILE, tex != null));
        if (tex != null)
        {
            int ms = Gbi.Log2(tex.W), mt = Gbi.Log2(tex.H), lsiz = Gbi.LoadBlockSiz(tex.Siz);
            o.Add(new Op(Gbi.SetTImg(tex.Fmt, lsiz, 1, 0).W0, 0, RefKind.Texture, texIndex));
            o.Add(Gbi.SetTile(tex.Fmt, lsiz, 0, 0, Gbi.G_TX_LOADTILE, 0, Gbi.G_TX_WRAP, mt, 0, Gbi.G_TX_WRAP, ms, 0));
            o.Add(Gbi.LoadSync());
            o.Add(Gbi.LoadBlock(Gbi.G_TX_LOADTILE, 0, 0, Gbi.LoadBlockLrs(tex.W, tex.H, tex.Siz), Gbi.Dxt(tex.W, tex.Siz)));
            o.Add(Gbi.PipeSync());
            o.Add(Gbi.SetTile(tex.Fmt, tex.Siz, Gbi.Line(tex.W, tex.Siz), 0, Gbi.G_TX_RENDERTILE, 0, Gbi.G_TX_WRAP, mt, 0, Gbi.G_TX_WRAP, ms, 0));
            o.Add(Gbi.SetTileSize(Gbi.G_TX_RENDERTILE, 0, 0, (tex.W - 1) << 2, (tex.H - 1) << 2));
            if (tex.Palette != null)
            {
                o.Add(new Op(Gbi.SetTImg(Gbi.FmtRgba, Gbi.Siz16, 1, 0).W0, 0, RefKind.Palette, texIndex));
                o.Add(Gbi.TileSync());
                o.Add(Gbi.SetTile(0, 0, 0, 256, Gbi.G_TX_LOADTILE, 0, 0, 0, 0, 0, 0, 0));
                o.Add(Gbi.LoadSync());
                o.Add(Gbi.LoadTlutCmd(Gbi.G_TX_LOADTILE, tex.Palette.Length / 2));
                o.Add(Gbi.PipeSync());
            }
            // colour: texture x shade, then x primitive (the material's base colour); alpha: texture x primitive
            o.Add(Gbi.Combine(Gbi.CC_TEXEL0, Gbi.CC_0, Gbi.CC_SHADE, Gbi.CC_0, Gbi.AC_TEXEL0, Gbi.AC_0, Gbi.AC_PRIMITIVE, Gbi.AC_0,
                              Gbi.CC_COMBINED, Gbi.CC_0, Gbi.CC_PRIMITIVE, Gbi.CC_0, Gbi.AC_0, Gbi.AC_0, Gbi.AC_0, Gbi.AC_COMBINED));
        }
        else
            o.Add(Gbi.Combine(Gbi.CC_PRIMITIVE, Gbi.CC_0, Gbi.CC_SHADE, Gbi.CC_0, Gbi.AC_0, Gbi.AC_0, Gbi.AC_0, Gbi.AC_PRIMITIVE,
                              Gbi.CC_0, Gbi.CC_0, Gbi.CC_0, Gbi.CC_COMBINED, Gbi.AC_0, Gbi.AC_0, Gbi.AC_0, Gbi.AC_COMBINED));
        o.Add(Gbi.RenderMode(Gbi.RM_FOG_SHADE_A | transparency switch
        {
            Transparency.CutOut => Gbi.RM_AA_ZB_TEX_EDGE2, Transparency.SeeThrough => Gbi.RM_AA_ZB_XLU_SURF2, _ => Gbi.RM_AA_ZB_OPA_SURF2,
        }));
        uint all = Gbi.G_CULL_FRONT | Gbi.G_CULL_BACK | Gbi.G_TEXTURE_GEN | Gbi.G_TEXTURE_GEN_LINEAR | Gbi.G_LIGHTING | Gbi.G_SHADING_SMOOTH | Gbi.G_FOG | Gbi.G_SHADE | Gbi.G_ZBUFFER;
        uint set = Gbi.G_ZBUFFER | Gbi.G_SHADE | Gbi.G_FOG | Gbi.G_SHADING_SMOOTH | (vertexColour ? 0 : Gbi.G_LIGHTING)
                   | (transparency == Transparency.Solid ? Gbi.G_CULL_BACK : 0);   // cut-outs (hair cards) are double-sided
        o.Add(Gbi.GeometryMode(all, set));
        var bc = sm.BaseColor;
        byte C(float lin) => (byte)Math.Clamp(MathF.Round(MathF.Pow(Math.Clamp(lin, 0, 1), 1 / 2.2f) * 255), 0, 255);
        o.Add(Gbi.PrimColor(0, 0xFF, C(bc.X), C(bc.Y), C(bc.Z), (byte)Math.Clamp(MathF.Round(bc.W * 255), 0, 255)));
        o.Add(Gbi.EndDl());
        return new N64Material { Name = dl.Name, Texture = texIndex, Setup = dl, Transparency = transparency, VertexColour = vertexColour };
    }

    static bool Soft(RgbaImage img)
    {
        int soft = 0, n = img.Rgba.Length / 4;
        for (int i = 3; i < img.Rgba.Length; i += 4) if (img.Rgba[i] is > 16 and < 240) soft++;
        return soft > n / 50;
    }

    static RgbaImage? LoadImage(SourceMaterial sm, N64ExportOptions opt, List<string> warnings)
    {
        if (sm.EmbeddedAlbedo is { } e) return new RgbaImage(e.W, e.H, e.Rgba);
        if (sm.AlbedoFile != null)
        {
            var img = ImageFiles.Load(sm.AlbedoFile, out var err);
            if (img != null) return img;
            warnings.Add($"material {sm.Name}: couldn't read {Path.GetFileName(sm.AlbedoFile)} ({err}); untextured");
        }
        if (opt.ImageResolver?.Invoke(sm) is { } r) return r;
        if (sm.GameTexture != null) warnings.Add($"material {sm.Name}: game texture {sm.GameTexture} not available here; untextured");
        return null;
    }

    public static string Safe(string s)
    {
        var c = s.Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '_').ToArray();
        var r = new string(c).Trim('_');
        return r.Length == 0 ? "m" : r.Length > 40 ? r[..40] : r;
    }
}
