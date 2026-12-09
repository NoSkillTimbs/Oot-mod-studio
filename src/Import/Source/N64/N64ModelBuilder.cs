using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Source.N64;

/// Turns an N64 skeleton and the triangles its display lists drew into a <see cref="SourceModel"/>: bones in the rest
/// pose, one mesh per limb and material, each vertex weighted 1.0 to the limb whose matrix it was loaded with,
/// materials baked from the combiner (texture x primitive/environment colours).
public static class N64ModelBuilder
{
    /// N64 model units to metres. OoT draws skeletons at actor scale 0.01 and Link's model is ~5,500 units (child
    /// ~4,000) tall: 1/4000 makes adult Link about 1.4 m and child Link about 1.0 m. The import fits to the target anyway.
    public const float UnitScale = 1f / 4000f;

    /// Metres from every joint beyond which a vertex is a parked stand-in, not part of the body.
    public const float ParkedDistance = 3f;

    public static void Build(SourceModel model, N64Skeleton skel, List<DrawTriangle> tris, IReadOnlyList<string>? limbLabels = null)
    {
        var world = skel.RestWorld();
        var parents = skel.Parents();
        var scaled = new Matrix4x4[world.Length];
        for (int i = 0; i < skel.Limbs.Count; i++)
        {
            var w = world[i];
            w.Translation *= UnitScale;
            scaled[i] = w;
            model.Bones.Add(new SourceBone { Name = UniqueName(model, skel.Limbs[i].Name), Parent = parents[i], BindWorld = ModelImporter.Rigid(w) });
        }

        // ------------------------------------------------------------------ materials
        var matIndex = new Dictionary<MaterialState, int>(ReferenceEqualityComparer.Instance);
        var byContent = new Dictionary<string, int>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int missingTex = 0;
        foreach (var m in tris.Select(t => t.Material).Distinct(ReferenceEqualityComparer.Instance).Cast<MaterialState>())
        {
            var (w, h, rgba) = N64Combiner.Bake(m);
            var (mode, cutoff) = Transparency(m, rgba);
            if (mode == Preview.Transparency.Solid) for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
            string content = $"{w}x{h}:{mode}:{Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(rgba))}";
            if (!byContent.TryGetValue(content, out int mi))
            {
                string baseName = MaterialName(m, rgba);
                string name = baseName;
                for (int k = 2; !names.Add(name); k++) name = $"{baseName}_{k}";
                mi = model.Materials.Count;
                model.Materials.Add(new SourceMaterial { Name = name, EmbeddedAlbedo = (w, h, rgba), FileTransparency = mode, FileCutoff = cutoff });
                byContent[content] = mi;
                if (m.Tex0?.Missing == true) missingTex++;
            }
            matIndex[m] = mi;
        }
        if (model.Materials.Count == 0) model.Materials.Add(new SourceMaterial { Name = "default" });

        // ------------------------------------------------------------------ meshes: per limb and material
        const int K = MeshData.MaxInfluences;
        int degenerate = 0, invisible = 0, parked = 0;
        // stand-in parts parked out of sight: a vertex at the coordinate limit (+-32768 in the limb's space), or more
        // than 3 m from every joint (ModLoader64 never shows them; drawn, they stretch the bounds)
        var joints = scaled.Select(m => m.Translation).ToArray();
        // (Link's skeleton only: other objects, a boss or a room, can be large)
        bool Parked(DrawVertex v, Vector3 at) => skel.Link != null && (
            MathF.Max(MathF.Abs(v.Position.X), MathF.Max(MathF.Abs(v.Position.Y), MathF.Abs(v.Position.Z))) >= 32767
            || joints.Length > 0 && joints.All(j => Vector3.DistanceSquared(j, at) > ParkedDistance * ParkedDistance));
        foreach (var group in tris.GroupBy(t => (t.Limb, Mat: matIndex[t.Material])).OrderBy(g => g.Key.Limb).ThenBy(g => g.Key.Mat))
        {
            var pos = new List<Vector3>(); var nrm = new List<Vector3>(); var uv = new List<Vector2>(); var col = new List<Vector4>();
            var bones = new List<int>(); var lit = new List<bool>();
            var idx = new List<uint>();
            var vmap = new Dictionary<(DrawVertex, MaterialState), uint>();
            bool anyColour = false;
            foreach (var t in group)
            {
                // zero-area triangles (placeholder quads collapsed to a point) would leave empty parts after reduction
                Vector3 W(DrawVertex v) => Vector3.Transform(v.Position * UnitScale, scaled[(uint)v.Bone < (uint)scaled.Length ? v.Bone : 0]);
                if (Vector3.Cross(W(t.B) - W(t.A), W(t.C) - W(t.A)).LengthSquared() < 1e-18f) { degenerate++; continue; }
                if (Invisible(model.Materials[group.Key.Mat], t.Material, t)) { invisible++; continue; }
                if (Parked(t.A, W(t.A)) || Parked(t.B, W(t.B)) || Parked(t.C, W(t.C))) { parked++; continue; }
                var uses = N64Combiner.Uses(t.Material);
                foreach (var v in new[] { t.A, t.B, t.C })
                {
                    if (!vmap.TryGetValue((v, t.Material), out uint vi))
                    {
                        vi = (uint)pos.Count;
                        int b = (uint)v.Bone < (uint)scaled.Length ? v.Bone : 0;
                        pos.Add(Vector3.Transform(v.Position * UnitScale, scaled[b]) );
                        var n = v.Lit ? Vector3.TransformNormal(v.Normal, scaled[b]) : Vector3.Zero;
                        nrm.Add(n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.Zero);
                        uv.Add(Uv(v, t.Material, nrm[^1]));
                        bool colour = !v.Lit && uses.Shade;
                        anyColour |= colour;
                        col.Add(colour ? new Vector4(v.R, v.G, v.B, v.A) / 255f : Vector4.One);
                        bones.Add(b); lit.Add(v.Lit);
                        vmap[(v, t.Material)] = vi;
                    }
                    idx.Add(vi);
                }
            }
            if (idx.Count == 0) continue;
            FillNormals(pos, nrm, lit, idx);
            int limb = group.Key.Limb;
            string limbName = limb >= 0 && limb < model.Bones.Count ? model.Bones[limb].Name : limbLabels != null && limb >= 0 && limb < limbLabels.Count ? limbLabels[limb] : "Mesh";
            string meshName = limbName;
            for (int k = 1; model.Meshes.Any(x => x.Name == meshName); k++) meshName = $"{limbName}_{k}";
            int nv = pos.Count;
            var bi = new int[nv * K]; var bw = new float[nv * K];
            for (int i = 0; i < nv; i++) { bi[i * K] = bones[i]; bw[i * K] = 1; }
            var md = new MeshData
            {
                Name = meshName, Material = group.Key.Mat, Positions = pos.ToArray(), Normals = nrm.ToArray(), Uv0 = uv.ToArray(),
                Indices = idx.ToArray(), BoneIndices = bi, Weights = bw,
            };
            if (anyColour) { md.Colors = col.ToArray(); md.Origins["_c0"] = AttributeOrigin.Source; }
            model.Meshes.Add(md);
            model.PartObject[meshName] = limbName;
        }
        // N64 shade colours (unlit vertex colour, the combiner's SHADE input) that aren't white: said once, so a lost
        // colour is never silent (COL-N64SHADE). They travel on the mesh as _c0; the import's vertex-colour switch decides.
        var shaded = model.Meshes.Where(x => x.Origins.TryGetValue("_c0", out var o) && o == AttributeOrigin.Source && Write.VertexColourCheck.NotWhite(x.Colors)).Select(x => x.Name).ToList();
        if (shaded.Count > 0)
            model.Warnings.Add($"{shaded.Count} part(s) are coloured by N64 vertex (shade) colours ({string.Join(", ", shaded.Take(4))}{(shaded.Count > 4 ? "…" : "")}): " +
                               "they are kept only with \"Keep the file's vertex colours\" on, and show only on game materials that read vertex colours (Link's face, hair, brows, lashes, teeth; not his clothes or skin).");
        model.TrianglesLeftOut += degenerate + invisible + parked;
        model.FromN64 = true;
        if (degenerate > 0) model.Warnings.Add($"{degenerate} zero-area triangle(s) left out");
        if (parked > 0) model.Warnings.Add($"{parked} triangle(s) parked out of sight left out (at the coordinate limit or over {ParkedDistance:0} m from every joint; play-as stand-in parts)");
        if (invisible > 0) model.Warnings.Add($"{invisible} invisible triangle(s) left out: their texture is clear wherever their UVs reach, so the game never shows them (play-as stand-in parts)");
        if (missingTex > 0) model.Warnings.Add($"{missingTex} material(s) use textures that aren't in the file (game segments); they're grey");
    }

    /// A triangle the game never shows: a cut-out or see-through material whose baked texture is clear (below the
    /// cut-off) on every texel its UVs cover. Play-as files keep stand-in parts like this (zzconvert's placeholders on
    /// the hat, collar and sheath limbs), sometimes far from the body (Pepsiman's collar 8 m below the feet, Ganon's
    /// floating cubes); drawn, they stretch the model's bounds and it comes in tiny.
    static bool Invisible(SourceMaterial mat, MaterialState state, DrawTriangle t)
    {
        if (mat.FileTransparency is not (Preview.Transparency.CutOut or Preview.Transparency.SeeThrough)) return false;
        if (mat.EmbeddedAlbedo is not { } img || img.W <= 0 || img.H <= 0 || state.TexGen) return false;
        var tile = state.Tex0 ?? state.Tex1;
        // the file sets its own cut-out / blend render mode (without one the game's opaque setup draws it)
        if (tile == null || tile.Missing || state.OtherL == 0) return false;
        // only the file's own images say so: the game swaps segments 08 / 09 per frame (eyes, mouth; some mods put a
        // whole box on them), so what the reader shows there isn't what the game draws
        if (tile.Name.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && !tile.Name.StartsWith("0x06", StringComparison.OrdinalIgnoreCase)) return false;
        int limit = mat.FileTransparency == Preview.Transparency.CutOut ? (int)MathF.Ceiling((mat.FileCutoff ?? 0.5f) * 255) : 8;
        Vector2 a = Uv(t.A, state, Vector3.Zero), b = Uv(t.B, state, Vector3.Zero), c = Uv(t.C, state, Vector3.Zero);
        var lo = Vector2.Min(a, Vector2.Min(b, c));
        var hi = Vector2.Max(a, Vector2.Max(b, c));
        if (!float.IsFinite(lo.X) || !float.IsFinite(lo.Y) || !float.IsFinite(hi.X) || !float.IsFinite(hi.Y)) return false;
        // the texels the UV box covers: a clamped tile holds its edge texel past 1, others repeat
        (long, long) Span(float l, float h, int n)
        {
            long i0 = (long)MathF.Floor(l * n), i1 = Math.Max(i0, (long)MathF.Ceiling(h * n) - 1);
            return i1 - i0 >= n ? (0, n - 1) : (i0, i1);
        }
        static int At(long i, int n, bool clamp) => clamp ? (int)Math.Clamp(i, 0, n - 1) : (int)((i % n + n) % n);
        var (x0, x1) = Span(lo.X, hi.X, img.W);
        var (y0, y1) = Span(lo.Y, hi.Y, img.H);
        for (long y = y0; y <= y1; y++)
            for (long x = x0; x <= x1; x++)
                if (img.Rgba[(At(y, img.H, tile.ClampT) * img.W + At(x, img.W, tile.ClampS)) * 4 + 3] >= limit) return false;
        return true;
    }

    /// Stands Link's model on the ground: the lowest point of the feet (else of the legs, else of the model) at height
    /// 0. In the game the animation places the root, so the file's own root offset (often 0, or a body raise for
    /// longer legs) says nothing about where the feet are.
    public static void StandOnGround(SourceModel model)
    {
        int Bone(string name) => model.Bones.FindIndex(b => b.Name == name);
        float Lowest(IEnumerable<int> bones)
        {
            var set = bones.Where(i => i >= 0).ToHashSet();
            float low = float.MaxValue;
            foreach (var m in model.Meshes)
                for (int v = 0; v < m.VertexCount; v++)
                    if (set.Count == 0 || set.Contains(m.BoneIndices[v * MeshData.MaxInfluences])) low = MathF.Min(low, m.Positions[v].Y);
            return low;
        }
        float ground = Lowest([Bone("Foot_L"), Bone("Foot_R")]);
        if (ground == float.MaxValue) ground = Lowest(new[] { "Thigh_L", "Shin_L", "Thigh_R", "Shin_R" }.Select(Bone));
        if (ground == float.MaxValue) ground = Lowest([]);
        if (ground == float.MaxValue || MathF.Abs(ground) < 1e-6f) return;
        var up = new Vector3(0, -ground, 0);
        foreach (var m in model.Meshes) for (int v = 0; v < m.VertexCount; v++) m.Positions[v] += up;
        foreach (var b in model.Bones) { var w = b.BindWorld; w.Translation += up; b.BindWorld = w; }
    }

    static string UniqueName(SourceModel m, string name)
    {
        string n = name;
        for (int k = 2; m.Bones.Any(b => b.Name == n); k++) n = $"{name}_{k}";
        return n;
    }

    static string MaterialName(MaterialState m, byte[] rgba)
    {
        if (m.Tex0 is { } t)
        {
            // "0x06001234" / "missing_0x04001A40" / "objects/x/gFooTex" (+ "_pal..." for the palette) -> tex_06001234, tex_gFooTex
            string raw = t.Name.StartsWith("missing_", StringComparison.Ordinal) ? t.Name[8..] : t.Name;
            raw = raw[(raw.LastIndexOf('/') + 1)..].Replace("0x", "", StringComparison.OrdinalIgnoreCase);
            string s = new string(raw.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
            return (t.Missing ? "missing_" : "tex_") + (s.Length > 40 ? s[^40..] : s);
        }
        return $"colour_{rgba[0]:X2}{rgba[1]:X2}{rgba[2]:X2}";
    }

    /// Transparency from the render mode (other mode L) and the baked alpha.
    static (Preview.Transparency Mode, float? Cutoff) Transparency(MaterialState m, byte[] rgba)
    {
        bool hasAlpha = false, partial = false;
        for (int i = 3; i < rgba.Length; i += 4)
        {
            if (rgba[i] < 250) hasAlpha = true;
            if (rgba[i] is > 8 and < 247) partial = true;
        }
        if (!hasAlpha) return (Preview.Transparency.Solid, null);
        uint l = m.OtherL;
        if (l == 0)
        {
            // render mode not set by the file (the game's opaque setup applies): only clear cut-outs count
            int clear = 0, n = rgba.Length / 4;
            for (int i = 3; i < rgba.Length; i += 4) if (rgba[i] < 8) clear++;
            return !partial && clear > n / 20 ? (Preview.Transparency.CutOut, 0.5f) : (Preview.Transparency.Solid, null);
        }
        bool zUpd = (l & 0x20) != 0, forceBl = (l & 0x4000) != 0, xluZ = (l >> 10 & 3) == 2;
        bool cvgXAlpha = (l & 0x1000) != 0, alphaCompare = (l & 3) == 1;
        if (forceBl && (!zUpd || xluZ)) return (Preview.Transparency.SeeThrough, null);
        if (cvgXAlpha || alphaCompare) return (Preview.Transparency.CutOut, 0.5f);   // TEX_EDGE / alpha compare
        if (forceBl && partial) return (Preview.Transparency.SeeThrough, null);
        return (Preview.Transparency.Solid, null);
    }

    /// The vertex's UV on the material's (mirrored) image: S10.5 * G_TEXTURE scale, tile shift, minus the tile origin,
    /// over the tile size; texture-generated (environment-mapped) materials use the normal.
    static Vector2 Uv(DrawVertex v, MaterialState m, Vector3 normal)
    {
        var t = m.Tex0 ?? m.Tex1;
        if (t == null) return Vector2.Zero;
        if (m.TexGen) return new Vector2(0.5f + normal.X * 0.5f, 0.5f - normal.Y * 0.5f);
        float s = v.S / 32f * m.ScaleS, tt = v.T / 32f * m.ScaleT;
        s = Shift(s, t.ShiftS) - t.Uls / 4f;
        tt = Shift(tt, t.ShiftT) - t.Ult / 4f;
        float u = s / Math.Max(1, t.TileW), w = tt / Math.Max(1, t.TileH);
        if (t.ClampS) u = Math.Clamp(u, 0, 1);
        if (t.ClampT) w = Math.Clamp(w, 0, 1);
        if (t.MirrorS) u *= 0.5f;
        if (t.MirrorT) w *= 0.5f;
        return new Vector2(u, w);
    }

    static float Shift(float c, int shift) => shift == 0 ? c : shift <= 10 ? c / (1 << shift) : c * (1 << (16 - shift));

    /// Smooth normals for unlit (vertex-coloured) vertices: averaged face normals of vertices at the same place.
    static void FillNormals(List<Vector3> pos, List<Vector3> nrm, List<bool> lit, List<uint> idx)
    {
        if (lit.All(x => x)) return;
        var acc = new Dictionary<(int, int, int), Vector3>();
        (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X * 20000), (int)MathF.Round(p.Y * 20000), (int)MathF.Round(p.Z * 20000));
        for (int i = 0; i + 2 < idx.Count; i += 3)
        {
            var a = pos[(int)idx[i]]; var b = pos[(int)idx[i + 1]]; var c = pos[(int)idx[i + 2]];
            var fn = Vector3.Cross(b - a, c - a);
            foreach (var k in new[] { idx[i], idx[i + 1], idx[i + 2] })
            {
                var key = Key(pos[(int)k]);
                acc[key] = acc.GetValueOrDefault(key) + fn;
            }
        }
        for (int i = 0; i < pos.Count; i++)
        {
            if (lit[i] && nrm[i] != Vector3.Zero) continue;
            var n = acc.GetValueOrDefault(Key(pos[i]));
            nrm[i] = n.LengthSquared() > 1e-20f ? Vector3.Normalize(n) : Vector3.UnitY;
        }
    }
}
