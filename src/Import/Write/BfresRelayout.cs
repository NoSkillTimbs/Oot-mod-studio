using System.Numerics;
using Syroot.NintenTools.NSW.Bfres;
using Syroot.NintenTools.NSW.Bfres.Helpers;

namespace OotModStudio.Import.Write;

/// Re-lays out a model saved by another tool (e.g. Switch Toolbox's import, which writes one vertex buffer per
/// attribute, 8-byte alignment, no "owns vertex buffer" shape flag, missing _i1/_w1 for >4 influences and a
/// 5-section relocation table) into the vanilla OoT layout, on top of the vanilla file as template.
public static class BfresRelayout
{
    /// Builds a request that replaces every template shape with the foreign file's shapes. Bones are matched by name,
    /// materials by name (unknown materials fall back to the template shape of the same name, else the first material).
    public static BuildRequest Request(byte[] vanillaTemplate, byte[] foreignBfres, string romfsPath, List<string> warnings)
    {
        var tplRes = Preview.ResLoader.Load(vanillaTemplate);
        var res = Preview.ResLoader.Load(foreignBfres);
        var tm = tplRes.Models[0]; var fm = res.Models[0];
        var tplBones = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < tm.Skeleton.Bones.Count; i++) tplBones.TryAdd(tm.Skeleton.Bones[i].Name, i);
        var pm = Preview.PreviewModelLoader.FromRes(res);   // foreign bind pose
        var m2b = fm.Skeleton.MatrixToBoneList.ToArray();
        var tplMats = tm.Materials.Select(m => m.Name).ToList();
        var req = new BuildRequest { TemplateBfres = vanillaTemplate, RomfsPath = romfsPath };
        foreach (var s in tm.Shapes) req.DropTemplateShapes.Add(s.Name);
        foreach (var sh in fm.Shapes)
        {
            var vb = fm.VertexBuffers[sh.VertexBufferIndex];
            var h = new VertexBufferHelper(vb, Syroot.BinaryData.ByteOrder.LittleEndian);
            Vector4[] A(string n) => h.Attributes.FirstOrDefault(a => a.Name == n) is { } a ? a.Data.Select(v => new Vector4(v.X, v.Y, v.Z, v.W)).ToArray() : [];
            var p = A("_p0"); var nr = A("_n0"); var t = A("_t0"); var u0 = A("_u0"); var u1 = A("_u1"); var c0 = A("_c0");
            var i0 = A("_i0"); var i1 = A("_i1"); var w0 = A("_w0"); var w1 = A("_w1");
            int n = p.Length, skin = sh.VertexSkinCount;
            var md = new MeshData
            {
                Name = sh.Name, Material = -1, Positions = new Vector3[n], Normals = new Vector3[n], Uv0 = new Vector2[n],
                Tangents = t.Length == n ? new Vector4[n] : null, Uv1 = u1.Length == n ? new Vector2[n] : null, Colors = c0.Length == n ? new Vector4[n] : null,
                BoneIndices = new int[n * 8], Weights = new float[n * 8],
            };
            var missing = new HashSet<string>();
            int Bone(int foreignBone)
            {
                string name = foreignBone >= 0 && foreignBone < fm.Skeleton.Bones.Count ? fm.Skeleton.Bones[foreignBone].Name : "";
                if (tplBones.TryGetValue(name, out int b)) return b;
                missing.Add(name); return 0;
            }
            for (int v = 0; v < n; v++)
            {
                var pos = new Vector3(p[v].X, p[v].Y, p[v].Z);
                var nrm = nr.Length == n ? new Vector3(nr[v].X, nr[v].Y, nr[v].Z) : Vector3.UnitY;
                var tan = t.Length == n ? t[v] : Vector4.Zero;
                if (skin <= 1)
                {
                    int fb = skin == 1 && i0.Length == n ? Map((int)i0[v].X) : sh.BoneIndex;
                    var bw = fb >= 0 && fb < pm.Bones.Count ? pm.Bones[fb].BindWorld : Matrix4x4.Identity;
                    pos = Vector3.Transform(pos, bw); nrm = Vector3.TransformNormal(nrm, bw);
                    tan = new Vector4(Vector3.TransformNormal(new Vector3(tan.X, tan.Y, tan.Z), bw), tan.W);
                    md.BoneIndices[v * 8] = Bone(fb); md.Weights[v * 8] = 1;
                }
                else
                {
                    // only the influences actually stored (Toolbox may claim more than it writes)
                    int stored = Math.Min(skin, (i0.Length == n ? 4 : 0) + (i1.Length == n ? 4 : 0));
                    for (int k = 0; k < stored; k++)
                    {
                        var iv = k < 4 ? i0 : i1; var wv = k < 4 ? w0 : w1;
                        md.BoneIndices[v * 8 + k] = Bone(Map((int)C(iv[v], k & 3)));
                        md.Weights[v * 8 + k] = wv.Length == n ? C(wv[v], k & 3) : (k == 0 ? 1 : 0);
                    }
                }
                md.Positions[v] = pos; md.Normals[v] = nrm.LengthSquared() > 0 ? Vector3.Normalize(nrm) : Vector3.UnitY;
                md.Uv0[v] = u0.Length == n ? new Vector2(u0[v].X, u0[v].Y) : Vector2.Zero;
                if (md.Tangents != null) md.Tangents[v] = tan;
                if (md.Uv1 != null) md.Uv1[v] = new Vector2(u1[v].X, u1[v].Y);
                if (md.Colors != null) md.Colors[v] = c0[v];
            }
            if (missing.Count > 0) warnings.Add($"{sh.Name}: bones not in the vanilla skeleton, weights moved to the root: {string.Join(", ", missing)}");
            var lm = new LodMesh { Mesh = md };
            foreach (var mesh in sh.Meshes) lm.Lods.Add(mesh.GetIndices().Select(x => x + mesh.FirstVertex).ToArray());
            md.Indices = lm.Lods[0];
            req.Meshes.Add(lm);
            string matName = fm.Materials[sh.MaterialIndex].Name;
            if (!tplMats.Contains(matName))
            {
                // a copy the importer made of a game material ("Mt_Skin_Imp0" from Mt_Skin) goes back to its game material
                string? fallback = System.Text.RegularExpressions.Regex.Match(matName, @"^(.+)_Imp\d+$") is { Success: true } imp && tplMats.Contains(imp.Groups[1].Value) ? imp.Groups[1].Value
                                 : tm.Shapes.FirstOrDefault(x => x.Name == sh.Name) is { } ts ? tm.Materials[ts.MaterialIndex].Name : null;
                warnings.Add($"{sh.Name}: material {matName} is not in the vanilla model; using {fallback ?? tplMats[0]}");
                matName = fallback ?? tplMats[0];
            }
            req.MaterialTemplate.Add(matName);
        }
        return req;

        int Map(int matrix) => matrix >= 0 && matrix < m2b.Length ? m2b[matrix] : 0;
        static float C(Vector4 v, int c) => c switch { 0 => v.X, 1 => v.Y, 2 => v.Z, _ => v.W };
    }
}
