using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Import.Materials;
using OotModStudio.Import.Physics;
using OotModStudio.Import.Write;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// The weapon (or anything else) a character's own model holds: a Moblin's spear, a Stalfos's sword and shield, an Iron
/// Knuckle's axe. Such a weapon belongs to the character's job, not to the body:
///  * the body taking another character's place leaves its weapon behind (a Moblin played as Link had the spear fixed to
///    his arm, beside Link's own sword): <see cref="SwapLeaveOut"/> lists it as one part, <see cref="Part"/>, left out
///    unless it is ticked;
///  * whoever takes the place of a character with a weapon gets that weapon, on the same bone, so the attacks still show
///    it: <see cref="Give"/> for a swap, <see cref="Onto"/> for an import.
/// What is held is found by the skinning: the separate pieces of a mesh (not joined to the rest of it) that follow a
/// grip bone (Weapon_L/R, Item_L/R, Item) or a bone under one. So a Lizalfos's sword, in one mesh with its armour, is
/// found too, and a glove a little of which follows the grip is not taken for a weapon.
public static class HeldWeapon
{
    /// The name the Parts list shows for it.
    public const string Part = "Held weapon";

    static readonly Regex Grip = new(@"^(Weapon|Item)(_[LR])?$", RegexOptions.CultureInvariant);
    const int K = MeshData.MaxInfluences;

    /// A mesh, or the part of it, that is held: in the model's rest pose, its bones the model's own.
    public sealed record Piece(string Shape, string Material, LodMesh Mesh, LodMesh? Rest);

    /// True for each bone that is a grip bone or hangs under one.
    public static bool[] Bones(IReadOnlyList<string> names, Func<int, int> parent)
    {
        var held = new bool[names.Count];
        for (int b = 0; b < held.Length; b++) { int p = parent(b); held[b] = Grip.IsMatch(names[b]) || (p >= 0 && p < b && held[p]); }
        return held;
    }

    /// What the model holds; empty when it holds nothing (most characters).
    public static List<Piece> In(byte[] plainModel)
    {
        var res = new List<Piece>();
        var bones = PlayerModel.Bones(plainModel);
        var held = Bones(bones.Select(b => b.Name).ToList(), b => bones[b].Parent);
        if (!held.Any(h => h)) return res;
        foreach (var s in BfresBuilder.ReadShapes(plainModel))
        {
            if (s.Mesh.Lods.Count == 0 || s.Mesh.Mesh.VertexCount <= 9) continue;
            var m = s.Mesh.Mesh;
            if (!Enumerable.Range(0, m.BoneIndices.Length).Any(i => m.Weights[i] > 0 && held[m.BoneIndices[i]])) continue;
            var on = OnGrip(m, s.Mesh.Lods, held);
            var mine = s.Mesh.Lods.Select(l => Faces(l, v => on[v])).ToList();
            if (!Drawn(m, mine[0])) continue;
            var rest = s.Mesh.Lods.Select(l => Faces(l, v => !on[v])).ToList();
            res.Add(new Piece(s.Name, s.Material, Cut(m, mine), rest[0].Count == 0 ? null : Cut(m, rest)));
        }
        return res;
    }

    /// Per vertex: it is in a separate piece that follows a grip bone (nine tenths of the piece's weight).
    static bool[] OnGrip(MeshData m, IReadOnlyList<uint[]> lods, bool[] held)
    {
        int n = m.VertexCount;
        var root = Enumerable.Range(0, n).ToArray();
        int Find(int a) { while (root[a] != a) a = root[a] = root[root[a]]; return a; }
        var at = new Dictionary<Vector3, int>();   // a seam's twin vertices are one point
        for (int v = 0; v < n; v++) if (at.TryGetValue(m.Positions[v], out int t)) root[Find(v)] = Find(t); else at[m.Positions[v]] = v;
        foreach (var l in lods)
            for (int t = 0; t + 2 < l.Length; t += 3) { root[Find((int)l[t + 1])] = Find((int)l[t]); root[Find((int)l[t + 2])] = Find((int)l[t]); }
        var all = new float[n]; var grip = new float[n];
        for (int v = 0; v < n; v++)
            for (int k = 0; k < K; k++)
            {
                float w = m.Weights[v * K + k]; if (w <= 0) continue;
                int r = Find(v); all[r] += w; if (held[m.BoneIndices[v * K + k]]) grip[r] += w;
            }
        return Enumerable.Range(0, n).Select(v => { int r = Find(v); return all[r] > 0 && grip[r] >= 0.9f * all[r]; }).ToArray();
    }

    /// A face with an area: the empty stand-in of a part left out has none.
    static bool Drawn(MeshData m, List<uint> faces)
    {
        for (int t = 0; t + 2 < faces.Count; t += 3)
        {
            var a = m.Positions[faces[t]];
            if (Vector3.Cross(m.Positions[faces[t + 1]] - a, m.Positions[faces[t + 2]] - a).LengthSquared() > 1e-16f) return true;
        }
        return false;
    }

    static List<uint> Faces(uint[] lod, Func<int, bool> take)
    {
        var res = new List<uint>();
        for (int t = 0; t + 2 < lod.Length; t += 3)
            if (take((int)lod[t])) { res.Add(lod[t]); res.Add(lod[t + 1]); res.Add(lod[t + 2]); }
        return res;
    }

    /// The faces of a mesh as a mesh of their own, with only the vertices they use.
    static LodMesh Cut(MeshData src, List<List<uint>> lods)
    {
        var verts = lods.SelectMany(l => l).Distinct().Select(v => (int)v).Order().ToArray();
        var at = new Dictionary<uint, uint>();
        for (int i = 0; i < verts.Length; i++) at[(uint)verts[i]] = (uint)i;
        var m = new MeshData
        {
            Name = src.Name, Material = src.Material, Positions = verts.Select(v => src.Positions[v]).ToArray(), Normals = verts.Select(v => src.Normals[v]).ToArray(),
            Tangents = src.Tangents is { } t ? verts.Select(v => t[v]).ToArray() : null, Uv0 = verts.Select(v => src.Uv0[v]).ToArray(),
            BoneIndices = verts.SelectMany(v => src.BoneIndices.Skip(v * K).Take(K)).ToArray(), Weights = verts.SelectMany(v => src.Weights.Skip(v * K).Take(K)).ToArray(),
        };
        m.CopyOptionalFrom(src, verts);
        var res = new LodMesh { Mesh = m };
        var lod0 = lods[0].Select(i => at[i]).ToArray();
        foreach (var l in lods) res.Lods.Add(l.Count > 0 ? l.Select(i => at[i]).ToArray() : [lod0[0], lod0[0], lod0[0]]);
        m.Indices = lod0;
        return res;
    }

    // ------------------------------------------------------------------ onto another body

    /// Moves a held piece onto another skeleton: every vertex stays where it is on its bone, found by name there (else
    /// the nearest bone above it that is there). False when the skeleton has none of them.
    static bool Seat(MeshData m, IReadOnlyList<RawBone> from, Func<int, Matrix4x4> inverseBind, IReadOnlyDictionary<string, int> to, Func<int, Matrix4x4> bind)
    {
        var map = new Dictionary<int, (int Bone, Matrix4x4 Move)>();
        int first = -1;
        foreach (int b in m.BoneIndices.Where((_, i) => m.Weights[i] > 0).Distinct())
        {
            int p = b, t = -1;
            while (p >= 0 && !to.TryGetValue(from[p].Name, out t)) { p = from[p].Parent; t = -1; }
            if (p < 0 || t < 0) return false;
            map[b] = (t, inverseBind(p) * bind(t));
            if (first < 0) first = t;
        }
        for (int v = 0; v < m.VertexCount; v++)
        {
            Matrix4x4 move = default; float ws = 0;
            for (int k = 0; k < K; k++)
            {
                int i = v * K + k; float w = m.Weights[i];
                if (w <= 0) { m.BoneIndices[i] = first; continue; }
                var (t, mv) = map[m.BoneIndices[i]];
                move += mv * w; ws += w; m.BoneIndices[i] = t;
            }
            if (ws <= 0) continue;
            move *= 1 / ws;
            m.Positions[v] = Vector3.Transform(m.Positions[v], move);
            m.Normals[v] = Unit(Vector3.TransformNormal(m.Normals[v], move));
            if (m.Tangents is { } tg) { var d = Unit(Vector3.TransformNormal(new(tg[v].X, tg[v].Y, tg[v].Z), move)); tg[v] = new Vector4(d, tg[v].W); }
        }
        return true;
        static Vector3 Unit(Vector3 x) => x.LengthSquared() > 1e-20f ? Vector3.Normalize(x) : x;
    }

    /// An import taking the character's place: what the game's model holds, seated on the import's own skeleton (the
    /// template about to be written) and added to the build with its game material as it is. Nothing when the import
    /// holds something itself (an edited copy of the character).
    public static void Onto(BuildRequest req, byte[] gameModel, ICollection<string> notes)
    {
        var mine = req.Meshes.ToList();
        if (In(gameModel) is not { Count: > 0 } pieces || req.Materials == null) return;
        var tpl = new BfresBuilder.Template(req.TemplateBfres);
        var grip = Bones(tpl.BoneNames, b => tpl.Parent[b]);
        foreach (var l in mine)
            if (OnGrip(l.Mesh, l.Lods, grip).Any(x => x)) { notes.Add($"weapon: the model brings its own ({l.Mesh.Name}), so the game's isn't added"); return; }
        Add(req, tpl, gameModel, pieces, material => AsInGame(req.Materials, material), notes);
    }

    /// The plan's entry for a game material used as it is.
    internal static int AsInGame(MaterialPlan plan, string material)
    {
        int i = plan.Materials.FindIndex(r => r.UseGameMaterial && r.Borrowed == material);
        if (i >= 0) return i;
        plan.Materials.Add(new ResolvedMaterial { Name = material, Borrowed = material, BaseColour = RgbaImage.Solid(128, 128, 128), UseGameMaterial = true, BaseFrom = BaseColourSource.Game });
        return plan.Materials.Count - 1;
    }

    static int Add(BuildRequest req, BfresBuilder.Template tpl, byte[] gameModel, List<Piece> pieces, Func<string, int> material, ICollection<string> notes)
    {
        var from = PlayerModel.Bones(gameModel);
        var old = new BfresBuilder.Template(gameModel);
        var to = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < tpl.BoneNames.Length; i++) to.TryAdd(tpl.BoneNames[i], i);
        var taken = tpl.Shapes.Select(s => s.Name).Except(req.DropTemplateShapes).Concat(req.Meshes.Select(m => m.Mesh.Name)).ToHashSet(StringComparer.Ordinal);
        int added = 0;
        foreach (var p in pieces)
        {
            if (!Seat(p.Mesh.Mesh, from, b => old.InvBind[b], to, b => tpl.BindWorld[b])) { notes.Add($"weapon: {p.Shape} has no hand to go to on the new model; left out"); continue; }
            string name = p.Shape;
            for (int k = 2; taken.Contains(name); k++) name = $"{p.Shape}_{k}";
            taken.Add(name);
            p.Mesh.Mesh.Name = name; p.Mesh.Mesh.Material = material(p.Material);
            req.Meshes.Add(p.Mesh);
            added++;
        }
        if (added > 0) notes.Add($"weapon: the character's own ({string.Join(", ", pieces.Select(p => p.Shape))}) stays in the new model's hand");
        return added;
    }

    /// A swap onto a character that holds something: the model with it, on the bones the swap added for it
    /// (<see cref="BonesOf"/>). The weapon draws with a copy of the model's closest material reading the weapon's own
    /// textures. The bytes as they are when the character holds nothing.
    public static byte[] Give(byte[] newModel, byte[] gameModel, string romfsPath, ICollection<string> notes)
    {
        var pieces = In(gameModel);
        if (pieces.Count == 0) return newModel;
        var model = WithMatrices(newModel, BonesOf(gameModel, pieces), out var overflow);
        var tpl = new BfresBuilder.Template(model);
        var old = new BfresBuilder.Template(gameModel);
        var mats = new MaterialPlan();
        var req = new BuildRequest { TemplateBfres = model, RomfsPath = romfsPath, KeepPartNames = true, Materials = mats };
        // shapes whose 8-bit bone indices can't take the longer list are written again with wide ones (as an import's kept parts)
        foreach (var s in BfresBuilder.ReadShapes(newModel).Where(s => overflow.Contains(s.ShapeIndex) && s.Mesh.Lods.Count > 0))
        {
            req.DropTemplateShapes.Add(s.Name);
            s.Mesh.Mesh.Name = s.Name; s.Mesh.Mesh.Material = AsInGame(mats, s.Material);
            req.Meshes.Add(s.Mesh);
        }
        var made = new Dictionary<string, int>(StringComparer.Ordinal);
        if (Add(req, tpl, gameModel, pieces, Like, notes) == 0) return newModel;
        var built = new BfresBuilder().Build(req);
        foreach (var w in built.Warnings) notes.Add("weapon: " + w);
        return built.Bfres;

        int Like(string weapon)
        {
            if (made.TryGetValue(weapon, out int e)) return e;
            int wm = old.MaterialIndex(weapon);
            var tex = Textures(old, wm);
            int best = -1, score = int.MinValue;
            for (int m = 0; m < tpl.MaterialNames.Count; m++)
            {
                if (!tpl.Shapes.Any(s => s.MaterialIndex == m && s.Skin >= 2)) continue;
                var keys = tpl.SamplerKeys(m); string n = tpl.MaterialNames[m];
                int sc = keys.Count(tex.ContainsKey) * 2 - keys.Count(k => !tex.ContainsKey(k))
                       - (Regex.IsMatch(n, "Alpha|Transp|Hair|Skin|Face|Eye|Brow|Mouth|Head|Cornea|Teeth", RegexOptions.IgnoreCase) ? 10 : 0)
                       + (Regex.IsMatch(n, "Metal|Armor|Leather|Belt|Boots|Shoes", RegexOptions.IgnoreCase) ? 1 : 0);
                if (sc > score) { score = sc; best = m; }
            }
            if (best < 0) best = tpl.Shapes.OrderByDescending(s => s.VertexCount).First().MaterialIndex;
            var r = new ResolvedMaterial { Name = weapon, Borrowed = tpl.MaterialNames[best], BaseColour = RgbaImage.Solid(128, 128, 128), BaseFrom = BaseColourSource.Game };
            foreach (var key in tpl.SamplerKeys(best)) r.Slots.Add(new SlotPlan { Sampler = key, Source = SlotSource.Keep, TextureName = tex.GetValueOrDefault(key) });
            notes.Add($"weapon: {weapon} draws with a copy of {tpl.MaterialNames[best]} and its own textures");
            mats.Materials.Add(r);
            return made[weapon] = mats.Materials.Count - 1;
        }
    }

    static Dictionary<string, string> Textures(BfresBuilder.Template t, int material)
    {
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        if (material < 0) return res;
        var keys = t.SamplerKeys(material); var refs = t.Res.Models[0].Materials[material].TextureRefs ?? [];
        for (int i = 0; i < keys.Count && i < refs.Count; i++) res[keys[i]] = refs[i];
        return res;
    }

    /// The bones what the character holds is skinned to: a body taking its place needs them.
    public static HashSet<string> BonesOf(byte[] gameModel) => BonesOf(gameModel, In(gameModel));

    static HashSet<string> BonesOf(byte[] gameModel, List<Piece> pieces)
    {
        var bones = PlayerModel.Bones(gameModel);
        return pieces.SelectMany(p => p.Mesh.Mesh.BoneIndices.Where((_, i) => p.Mesh.Mesh.Weights[i] > 0)).Distinct().Select(b => bones[b].Name).ToHashSet(StringComparer.Ordinal);
    }

    /// The model with a smooth skinning matrix for each of <paramref name="names"/> it has without one; every other
    /// matrix keeps its stored bytes.
    static byte[] WithMatrices(byte[] plain, HashSet<string> names, out List<int> overflow)
    {
        overflow = [];
        var raw = PlayerModel.Bones(plain);
        var need = raw.Where(b => names.Contains(b.Name) && b.Smooth < 0).Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        if (need.Count == 0) return plain;
        var model = PreviewModelLoader.Load(plain);
        var merge = new SkeletonMerge
        {
            Bones = model.Bones.Select((b, i) => new SkeletonMerge.Bone { Name = b.Name, Parent = b.Parent, Scale = b.Scale, Rotation = b.Rotation, Translation = raw[i].Translation, BindWorld = b.BindWorld, Visible = b.Visible }).ToList(),
            TargetBoneCount = model.Bones.Count, FromMadeFrom = new Dictionary<string, int>(), Renamed = new Dictionary<string, string>(),
        };
        merge.ExtraSmooth.UnionWith(need);
        var res = SkeletonWriter.Apply(plain, merge, out var report);
        overflow = report.RigidOverflow;
        var (was, smooth) = Inverse(plain); var (now, _) = Inverse(res);
        plain.AsSpan(was, smooth * 48).CopyTo(res.AsSpan(now));
        return res;

        static (int At, int Smooth) Inverse(byte[] d)
        {
            var img = new BfresImage(d);
            int sk = img.Ptr(img.Ptr(0x28) + 24);
            return (img.Ptr(sk + 0x20), img.U16(sk + 0x3A));
        }
    }
}
