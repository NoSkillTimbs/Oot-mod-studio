using System.Buffers.Binary;
using System.Numerics;
using OotModStudio.Import.Physics;
using OotModStudio.Import.Write;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// The model half of "Wear the cap" off (<see cref="LinkCap"/>): Link's cap taken off a model, and the hair of the
/// opening's Link put on its head. Nothing but the cap's triangles and the one hair part changes.
///
/// THE CAP isn't a part of its own: it is built into the clothing parts by material, and no hide group covers it. Its
/// triangles are whole pieces that only follow the head and cap bones (<see cref="CapBone"/>), so they are told apart
/// from the clothes without a single mixed triangle; they are collapsed in every detail level's index list, and the
/// vertices and the part stay as they are (the game shows and hides parts by name and must find them all).
///
/// THE HAIR is one part (material Mt_Hairs) with bones of its own under Hair_Root. The opening's replaces Link's whole
/// part, under Link's own part name and material: the two share one strand texture layout, so the colour is the
/// wearer's, and the second UV set that masks cut the fringe with is laid out again by the wearer's own rule.
internal static class LinkCapModel
{
    public const string HairMaterial = "Mt_Hairs";
    public const string HairRoot = "Hair_Root";

    /// How the opening's head maps onto a wearer's: a uniform scale about Hair_Root (so no strand is stretched) and an
    /// offset from the wearer's own Hair_Root, both measured from the two skulls; and the suffix for the hair bones,
    /// for a wearer whose own bones of those names stand elsewhere.
    public sealed record Head(float Scale, Vector3 Offset, string BoneSuffix)
    {
        /// Young Link's head is the opening Link's.
        public static readonly Head Child = new(1, Vector3.Zero, "");
        public static readonly Head Adult = new(1.07f, new Vector3(0, -0.016f, -0.004f), "_Op");

        /// Opening model space to the wearer's model space.
        public Matrix4x4 Map(PreviewModel opening, PreviewModel wearer)
        {
            var from = opening.Bones[opening.Bone(HairRoot)].BindWorld.Translation;
            var to = wearer.Bones[wearer.Bone(HairRoot)].BindWorld.Translation;
            return Scale == 1 && Offset == Vector3.Zero && Vector3.Distance(from, to) < 1e-4f ? Matrix4x4.Identity
                 : Matrix4x4.CreateTranslation(-from) * Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateTranslation(to + Offset);
        }

        /// A bone of the opening's hair, as the wearer's model names it.
        public string Name(string openingBone) => openingBone.StartsWith("Ph_", StringComparison.Ordinal) ? openingBone + BoneSuffix : openingBone;
    }

    /// The bones only the cap (and what hangs on it) and the head itself follow.
    public static bool CapBone(string n) => n is "Head" or "Head_2" || n.StartsWith("Ph_Cap_", StringComparison.Ordinal)
        || n.StartsWith("Ph_HatFringe_", StringComparison.Ordinal) || n.StartsWith("Ph_HatString_", StringComparison.Ordinal) || n.StartsWith("Ph_Feather_", StringComparison.Ordinal);

    /// The materials of the head itself, which are never looked at for cap pieces.
    static bool HeadMaterial(string m) => m == HairMaterial || m.StartsWith("Mt_Face", StringComparison.Ordinal) || m.StartsWith("Mt_Eye", StringComparison.Ordinal)
        || m.StartsWith("Mt_Skin", StringComparison.Ordinal) || m.StartsWith("Mt_Teeth", StringComparison.Ordinal);

    /// Collapses the cap's triangles in every detail level. <paramref name="triangles"/> is how many there were nearest.
    public static byte[] TakeCapOff(byte[] plainBfres, out int triangles)
    {
        var res = (byte[])plainBfres.Clone();
        var tpl = new BfresBuilder.Template(plainBfres);
        var img = tpl.Img;
        triangles = 0;
        foreach (var s in tpl.Shapes)
        {
            if (HeadMaterial(tpl.MaterialNames[s.MaterialIndex])) continue;
            var m = tpl.ReadMesh(s);
            var cap = CapVertices(m.Mesh, b => tpl.BoneNames[b]);
            if (!cap.Contains(true)) continue;
            int me = img.Ptr(s.Fshp + 24);
            for (int k = 0; k < m.Lods.Count; k++)
            {
                int fme = me + k * 56, at = img.GpuBase + (int)img.U32(fme + 32);
                int size = img.U32(fme + 40) switch { 1 => 2, 2 => 4, _ => 1 };
                var idx = m.Lods[k];
                for (int t = 0; t + 2 < idx.Length; t += 3)
                {
                    if (!(cap[idx[t]] && cap[idx[t + 1]] && cap[idx[t + 2]])) continue;
                    if (idx[t] == idx[t + 1] && idx[t] == idx[t + 2]) continue;   // off already
                    // all three corners on the first: nothing is drawn
                    for (int c = 1; c < 3; c++) res.AsSpan(at + t * size, size).CopyTo(res.AsSpan(at + (t + c) * size));
                    if (k == 0) triangles++;
                }
            }
        }
        return res;
    }

    /// The vertices that follow the cap and head bones alone.
    static bool[] CapVertices(MeshData m, Func<int, string> bone)
    {
        const int K = MeshData.MaxInfluences;
        var r = new bool[m.VertexCount];
        for (int v = 0; v < r.Length; v++)
        {
            float w = 0;
            for (int k = 0; k < K; k++) if (m.Weights[v * K + k] > 0 && CapBone(bone(m.BoneIndices[v * K + k]))) w += m.Weights[v * K + k];
            r[v] = w > 0.5f;
        }
        return r;
    }

    /// The wearer's skeleton with the opening's hair bones: those it has (same name, same place) are its own.
    public static SkeletonMerge HairBones(PreviewModel wearer, PreviewModel opening, Head head)
    {
        var map = head.Map(opening, wearer);
        var bones = wearer.Bones.Select(b => new SkeletonMerge.Bone { Name = b.Name, Parent = b.Parent, Scale = b.Scale, Rotation = b.Rotation, Translation = b.Translation, BindWorld = b.BindWorld, Visible = b.Visible }).ToList();
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < bones.Count; i++) byName.TryAdd(bones[i].Name, i);
        var from = new Dictionary<string, int>(StringComparer.Ordinal);
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        int root = opening.Bone(HairRoot);
        for (int i = 0; i < opening.Bones.Count; i++)
        {
            var b = opening.Bones[i];
            if (!Under(opening, i, root)) { if (byName.TryGetValue(b.Name, out int same)) from[b.Name] = same; continue; }
            string name = head.Name(b.Name);
            if (byName.TryGetValue(name, out int own)) { from[b.Name] = own; continue; }
            int parent = from[opening.Bones[b.Parent].Name];
            // the bone's own axes and size, at the mapped place
            var world = b.BindWorld;
            world.Translation = Vector3.Transform(b.BindWorld.Translation, map);
            if (!Matrix4x4.Invert(bones[parent].BindWorld, out var ip)) ip = Matrix4x4.Identity;
            var local = world * ip;
            if (!Matrix4x4.Decompose(local, out _, out var q, out _)) q = b.Rotation;
            if (Quaternion.Dot(q, b.Rotation) < 0) q = -q;
            from[b.Name] = byName[name] = bones.Count;
            if (name != b.Name) renamed[b.Name] = name;
            bones.Add(new SkeletonMerge.Bone { Name = name, Parent = parent, Scale = b.Scale, Rotation = q, Translation = local.Translation, BindWorld = world, Added = true, MadeFromName = b.Name, Smooth = true });
        }
        return new SkeletonMerge { Bones = bones, TargetBoneCount = wearer.Bones.Count, FromMadeFrom = from, Renamed = renamed, SizeRatio = head.Scale };
    }

    static bool Under(PreviewModel m, int bone, int root)
    {
        for (int p = m.Bones[bone].Parent; p >= 0; p = m.Bones[p].Parent) if (p == root) return true;
        return false;
    }

    /// The model with its hair part replaced by the opening's (every detail level), on the wearer's head.
    public static byte[] PutHairOn(byte[] wearerPlain, byte[] openingPlain, Head head, out SkeletonMerge merge)
    {
        var wearer = PreviewModelLoader.Load(wearerPlain);
        var opening = PreviewModelLoader.Load(openingPlain);
        merge = HairBones(wearer, opening, head);
        var withBones = SkeletonWriter.Apply(wearerPlain, merge, out var report);
        if (report.RigidOverflow.Count > 0) throw new InvalidDataException("Link's eyes can't follow the longer list of bones.");

        var own = BfresBuilder.ReadShapes(wearerPlain).Where(s => s.Material == HairMaterial).ToList();
        var hair = BfresBuilder.ReadShapes(openingPlain).Single(s => s.Material == HairMaterial).Mesh;
        var map = head.Map(opening, wearer);
        var cut = MaskRule(own);
        var m = hair.Mesh;
        int neck = merge.FromMadeFrom["Head_2"];
        for (int v = 0; v < m.VertexCount; v++)
        {
            m.Positions[v] = Vector3.Transform(m.Positions[v], map);
            for (int k = 0; k < MeshData.MaxInfluences; k++)
            {
                int i = v * MeshData.MaxInfluences + k;
                if (m.Weights[i] <= 0) { m.BoneIndices[i] = neck; continue; }
                string bone = opening.Bones[m.BoneIndices[i]].Name;
                // Head has no skinning matrix of its own on the players; Head_2 is the same joint
                m.BoneIndices[i] = bone == "Head" ? neck : merge.FromMadeFrom[bone];
            }
        }
        m.Uv1 = m.Positions.Select(cut).ToArray();
        // the biggest of the wearer's hair parts carries the new hair; any other is emptied but stays by name
        string part = own.OrderByDescending(s => s.Mesh.Mesh.VertexCount).First().Name;
        m.Name = part; m.Material = 0;
        var req = new BuildRequest { TemplateBfres = withBones, RomfsPath = "", KeepPartNames = true };
        foreach (var s in own) req.DropTemplateShapes.Add(s.Name);
        req.Meshes.Add(hair);
        req.MaterialTemplate.Add(HairMaterial);
        return new BfresBuilder().Build(req).Bfres;
    }

    /// The cap and the hair of <paramref name="before"/> back on a bare-headed model that was edited since: the index
    /// lists of the parts that had the cap, and the hair part. Everything else stays as edited (the opening's hair
    /// bones stay too, unused).
    public static byte[] PutCapBack(byte[] nowPlain, byte[] before)
    {
        var res = (byte[])nowPlain.Clone();
        var now = new BfresBuilder.Template(nowPlain); var was = new BfresBuilder.Template(before);
        foreach (var s in was.Shapes)
        {
            if (HeadMaterial(was.MaterialNames[s.MaterialIndex])) continue;
            int at = now.Shapes.FindIndex(x => x.Name == s.Name);
            if (at < 0 || !CapVertices(was.ReadMesh(s).Mesh, b => was.BoneNames[b]).Contains(true)) continue;
            int me = was.Img.Ptr(s.Fshp + 24), mn = now.Img.Ptr(now.Shapes[at].Fshp + 24);
            int lods = was.ReadMesh(s).Lods.Count;
            if (lods != now.ReadMesh(now.Shapes[at]).Lods.Count) continue;
            for (int k = 0; k < lods; k++)
            {
                int a = me + k * 56, b = mn + k * 56;
                uint n = was.Img.U32(a + 44);
                if (n != now.Img.U32(b + 44) || was.Img.U32(a + 40) != now.Img.U32(b + 40)) continue;   // the part was replaced: not the cap's any more
                int size = was.Img.U32(a + 40) switch { 1 => 2, 2 => 4, _ => 1 };
                before.AsSpan(was.Img.GpuBase + (int)was.Img.U32(a + 32), (int)n * size).CopyTo(res.AsSpan(now.Img.GpuBase + (int)now.Img.U32(b + 32)));
            }
        }
        var hair = BfresBuilder.ReadShapes(before).Where(s => s.Material == HairMaterial).ToList();
        if (hair.Count == 0 || !now.MaterialNames.Contains(HairMaterial)) return res;
        var bones = now.BoneNames.Select((n, i) => (n, i)).GroupBy(x => x.n).ToDictionary(g => g.Key, g => g.First().i, StringComparer.Ordinal);
        var req = new BuildRequest { TemplateBfres = res, RomfsPath = "", KeepPartNames = true };
        foreach (var s in now.Shapes.Where(s => now.MaterialNames[s.MaterialIndex] == HairMaterial)) req.DropTemplateShapes.Add(s.Name);
        foreach (var h in hair)
        {
            var m = h.Mesh.Mesh;
            for (int i = 0; i < m.BoneIndices.Length; i++) m.BoneIndices[i] = m.Weights[i] > 0 ? bones[was.BoneNames[m.BoneIndices[i]]] : bones["Head_2"];
            m.Name = h.Name; m.Material = 0;
            req.Meshes.Add(h.Mesh);
        }
        req.MaterialTemplate.Add(HairMaterial);
        return new BfresBuilder().Build(req).Bfres;
    }

    /// The wearer's rule for the hair's second UV set, the side view of the head that a mask's cut-out is laid on:
    /// across from the depth, down from the height. Past the texture's edge the hair counts as its hindmost.
    static Func<Vector3, Vector2> MaskRule(List<BfresBuilder.ShapeMesh> own)
    {
        var p = own.SelectMany(s => s.Mesh.Mesh.Positions).ToArray();
        var u = own.SelectMany(s => s.Mesh.Mesh.Uv1 ?? new Vector2[s.Mesh.Mesh.VertexCount]).ToArray();
        var (a, b) = Line(p.Select(x => x.Z), u.Select(x => x.X));
        var (c, d) = Line(p.Select(x => x.Y), u.Select(x => x.Y));
        return x => new Vector2(Math.Clamp(a + b * x.Z, 0, 1), Math.Clamp(c + d * x.Y, 0, 1));

        static (float A, float B) Line(IEnumerable<float> xs, IEnumerable<float> ys)
        {
            var x = xs.ToArray(); var y = ys.ToArray();
            double mx = x.Average(), my = y.Average(), sxy = 0, sxx = 0;
            for (int i = 0; i < x.Length; i++) { sxy += (x[i] - mx) * (y[i] - my); sxx += (x[i] - mx) * (x[i] - mx); }
            double b = sxx > 0 ? sxy / sxx : 0;
            return ((float)(my - b * mx), (float)b);
        }
    }
}
