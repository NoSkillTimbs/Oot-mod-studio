using System.Numerics;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Face;

/// The <c>face-transplant</c> CLI command (test version): a normal import of a file onto a game character,
/// with the import's own face replaced by a game face fitted to it (<see cref="FaceTransplant"/>), then close-up
/// renders of the face at rest, in a blink and with the mouth open, before and after.
///
///   face-transplant &lt;import file&gt; &lt;target romfs model&gt; &lt;out mod folder&gt; [--donor &lt;actor or romfs model&gt;]
///       [--before &lt;mod folder&gt;] [--renders &lt;folder&gt;] [--tris N] [--no-build]
///   face-transplant probe &lt;romfs model&gt;     (a game face's parts, materials, face bones and face clips)
public static class FaceTransplantCli
{
    public static int Run(Studio studio, List<string> a)
    {
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed for OoT names.");
        if (a.Count > 0 && a[0] == "probe") return Probe(studio, a[1]);
        if (a.Count > 0 && a[0] == "render") return RenderOnly(studio, a.Skip(1).ToList());
        string? donor = Take(a, "--donor"), before = Take(a, "--before"), renders = Take(a, "--renders"), tris = Take(a, "--tris");
        bool noBuild = a.Remove("--no-build"), noCheck = a.Remove("--no-check");
        if (a.Count < 3) throw new ArgumentException("face-transplant <import file> <target romfs model> <out mod folder> [--donor <actor>] [--before <mod folder>] [--renders <folder>]");
        string file = a[0], rp = a[1], mod = a[2];
        void Bar((double f, string step) x) { }

        // 1) the normal import, exactly as the import command prepares it (defaults: own shape for a player target)
        var plan = ImportPipeline.Prepare(studio, null, file, rp, new SyncProgress<(double, string)>(Bar));
        Console.WriteLine($"import: {plan.Source.Meshes.Count} meshes, {plan.Source.TriangleCount:N0} triangles, {plan.Source.Bones.Count} bones onto {plan.TargetName}");

        // 2) the face transplant on the fitted model (before the build reduces and writes it)
        var result = FaceTransplant.Apply(studio, plan, donor);
        foreach (var l in result.Lines()) Console.WriteLine(l);
        if (!result.Done) return 1;
        if (noBuild) return 0;

        // 3) the build, as the import command does it
        int n = tris != null ? int.Parse(tris) : plan.Tiers.FirstOrDefault(t => string.Equals(t.Name, "Game-like", StringComparison.OrdinalIgnoreCase)).Triangles;
        if (n <= 0) n = plan.Budget.RecommendedTriangles;
        var outp = ImportPipeline.Build(studio, plan, n, Path.Combine(mod, "romfs"), false, new SyncProgress<(double, string)>(Bar));
        Console.WriteLine($"wrote {outp.ModelFile}  ({outp.Triangles:N0} triangles LOD0, {outp.Lods} LODs)");
        foreach (var w in outp.Warnings.Distinct().Take(12)) Console.WriteLine($"  warning: {w}");
        File.WriteAllLines(Path.Combine(mod, "face-transplant.txt"), result.Lines());
        File.WriteAllLines(Path.Combine(mod, "face-transplant-bones.txt"), result.Placed.Select(kv => FormattableString.Invariant($"{kv.Key} {kv.Value.X} {kv.Value.Y} {kv.Value.Z}")));

        if (renders != null)
        {
            if (before != null) Render(studio, before, rp, renders, "before");
            Render(studio, mod, rp, renders, "after");
        }
        return 0;
    }

    static string? Take(List<string> a, string name)
    {
        int i = a.IndexOf(name);
        if (i < 0 || i + 1 >= a.Count) return null;
        var v = a[i + 1]; a.RemoveRange(i, 2); return v;
    }

    /// face-transplant render &lt;mod folder&gt; &lt;target romfs model&gt; &lt;renders folder&gt; &lt;tag&gt;
    static int RenderOnly(Studio studio, List<string> a)
    {
        Render(studio, a[0], a[1], a[2], a[3]);
        return 0;
    }

    /// Face close-ups of the built model in <paramref name="mod"/>: at rest, at the most closed-lid frame and the
    /// widest-jaw frame of the face clips. The clips are the target's own when it has face clips (else adult Link's,
    /// the player's). Played as the game plays them: from the mod's own animation archive when it ships that clip
    /// (baked onto the model's skeleton), else the game's clip by bone name ("game"), or, for a character with no face
    /// clips, Link's face motion carried over as each face bone's turn and move from its own rest ("carried").
    public static void Render(Studio studio, string mod, string rp, string outDir, string tag)
    {
        Directory.CreateDirectory(outDir);
        string romfs = Path.Combine(mod, "romfs");
        byte[]? Read(string rel)
        {
            var p = Path.Combine(romfs, rel.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(p) ? File.ReadAllBytes(p) : studio.Vanilla?.Read(rel);
        }
        string target = Path.GetFileName(rp).Split('.')[0];
        // the mod's own model file (a player import writes Player_Adult.Player_Import_Adult.bfres.zs), else the target's
        var modModelDir = Path.Combine(romfs, "Model");
        var own = Directory.Exists(modModelDir) ? Directory.GetFiles(modModelDir, "*.bfres.zs").Where(f => !f.EndsWith(".anim.bfres.zs", StringComparison.Ordinal) && Path.GetFileName(f).StartsWith(target + ".", StringComparison.Ordinal)).OrderBy(f => f.Length).FirstOrDefault() : null;
        string modelRel = own != null ? "Model/" + Path.GetFileName(own) : rp;
        var raw = Read(modelRel) ?? throw new FileNotFoundException(modelRel);
        var model = PreviewModelLoader.Load(studio.Game.Decompress(raw, modelRel), target);
        // every face bone the transplant placed must be in the written skeleton, where it was placed
        var placedFile = Path.Combine(mod, "face-transplant-bones.txt");
        if (File.Exists(placedFile))
        {
            int missing = 0; float worst = 0; string worstName = ""; var miss = new List<string>(); var offs = new List<(string N, float D)>();
            foreach (var line in File.ReadAllLines(placedFile))
            {
                var f = line.Split(' ');
                var want = new Vector3(float.Parse(f[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(f[2], System.Globalization.CultureInfo.InvariantCulture), float.Parse(f[3], System.Globalization.CultureInfo.InvariantCulture));
                int b = model.Bone(f[0]);
                if (b < 0) { missing++; miss.Add(f[0]); continue; }
                float d = Vector3.Distance(model.Bones[b].BindWorld.Translation, want);
                if (d > worst) { worst = d; worstName = f[0]; }
                offs.Add((f[0], d));
                if (f[0] is "Eyelid_Down_Mid_L" or "Chin_Point" or "Mouth_Root" or "Face_Root") { var dv = model.Bones[b].BindWorld.Translation - want; Console.WriteLine(FormattableString.Invariant($"    {f[0]}: placed ({want.X:F3}, {want.Y:F3}, {want.Z:F3}), written off by ({dv.X * 1000:F0}, {dv.Y * 1000:F0}, {dv.Z * 1000:F0}) mm")); }
            }
            Console.WriteLine($"  bone check: {missing} placed face bone(s) missing from the written skeleton{(miss.Count > 0 ? " (" + string.Join(", ", miss.Take(8)) + ")" : "")}; worst offset {worst * 1000:F1} mm ({worstName})");
            Console.WriteLine($"    off by more than 1 mm: {offs.Count(o => o.D > 0.001f)} of {offs.Count}; {string.Join(", ", offs.OrderByDescending(o => o.D).Take(8).Select(o => $"{o.N} {o.D * 1000:F0}"))}");
        }
        Console.WriteLine($"  model {modelRel}; " + string.Join(", ", new[] { "Head", "Face_Root", "Eyeball_L", "Chin_Point", "Chin" }.Where(n => model.Bone(n) >= 0).Select(n => { var t = model.Bones[model.Bone(n)].BindWorld.Translation; return $"{n} ({t.X:F3}, {t.Y:F3}, {t.Z:F3})"; })));
        var tex = new Preview.Textures.TextureLibrary(Read, (d, p) => studio.Game.Decompress(d, p));
        tex.PrefetchAsync(model.Materials.Select(m => m.Albedo).OfType<string>()).Wait();
        string name = new DirectoryInfo(mod).Name;
        Shot(model, tex, Pose.Bind(model), Path.Combine(outDir, $"{name}_{tag}_rest.png"));
        var van = studio.Vanilla!;
        string clipOwner = FaceArchives(van.Paths, target).Any() && FaceClips(studio, target, van.Paths) is { Blink: not null } ? target : "Player_Adult";
        var (blink, talk) = FaceClips(studio, clipOwner, van.Paths);
        var owner = PreviewModelLoader.Load(studio.Game.Decompress(van.Read($"Model/{clipOwner}.{clipOwner}.bfres.zs")!, clipOwner), clipOwner);
        // the mod's own archives (a player import ships them baked, under its own names)
        var modClips = new Dictionary<string, SkeletalClip>(StringComparer.Ordinal);
        var modModel = Path.Combine(romfs, "Model");
        if (Directory.Exists(modModel))
            foreach (var f in Directory.GetFiles(modModel, "*.anim.bfres.zs"))
            {
                try
                {
                    var arc = AnimationArchive.Load(studio.Game.Decompress(File.ReadAllBytes(f), "Model/" + Path.GetFileName(f)));
                    foreach (var c in arc.Skeletal) modClips.TryAdd(c.Name, c);
                }
                catch { }
            }
        foreach (var (kind, pick) in new[] { ("blink", blink), ("talk", talk) })
        {
            if (pick is not { } pk) continue;
            Pose pose; string how;
            if (modClips.TryGetValue(pk.Clip.Name, out var baked)) { pose = baked.SamplePose(pk.Frame, ClipBinding.Same(baked, model)); how = "the mod's baked clip"; }
            else if (clipOwner == target) { pose = pk.Clip.SamplePose(pk.Frame, ClipBinding.Same(pk.Clip, model)); how = "the game's clip"; }
            else { pose = Carried(model, owner, pk.Clip, pk.Frame); how = $"{clipOwner}'s face motion carried over"; }
            // only the face moves in the close-up: the body and head stay at rest, so the shots line up
            int fr = model.Bone("Face_Root");
            var rest = Pose.Bind(model);
            for (int b = 0; b < model.Bones.Count; b++)
            {
                bool face = false;
                for (int x = model.Bones[b].Parent; x >= 0; x = model.Bones[x].Parent) if (x == fr) { face = true; break; }
                if (!face) { pose.Rotation[b] = rest.Rotation[b]; pose.Translation[b] = rest.Translation[b]; pose.Scale[b] = rest.Scale[b]; }
            }
            Shot(model, tex, pose, Path.Combine(outDir, $"{name}_{tag}_{kind}.png"));
            Console.WriteLine($"  {kind}: {pk.Clip.Name} f{pk.Frame} ({how})");
        }
        Console.WriteLine($"renders ({tag}) in {outDir}");
    }

    /// Only the face moves: each face bone (under Face_Root) turns as the clip turns it from the clip owner's rest, and
    /// moves by the clip's move scaled by the eye gaps; every other bone stays at rest.
    static Pose Carried(PreviewModel model, PreviewModel owner, SkeletalClip clip, float frame)
    {
        var src = clip.SamplePose(frame, ClipBinding.Same(clip, owner));
        var pose = Pose.Bind(model);
        int root = model.Bone("Face_Root");
        float Gap(PreviewModel m) => m.Bone("Eyeball_L") is var l and >= 0 && m.Bone("Eyeball_R") is var r and >= 0 ? Vector3.Distance(m.Bones[l].BindWorld.Translation, m.Bones[r].BindWorld.Translation) : 1;
        float scale = Gap(model) / Math.Max(1e-5f, Gap(owner));
        for (int b = 0; b < model.Bones.Count; b++)
        {
            bool face = false;
            for (int x = model.Bones[b].Parent; x >= 0; x = model.Bones[x].Parent) if (x == root) { face = true; break; }
            if (!face || owner.Bone(model.Bones[b].Name) is not (var o and >= 0)) continue;
            var turn = src.Rotation[o] * Quaternion.Inverse(owner.Bones[o].Rotation);
            pose.Rotation[b] = Quaternion.Normalize(turn * model.Bones[b].Rotation);
            pose.Translation[b] = model.Bones[b].Translation + (src.Translation[o] - owner.Bones[o].Translation) * scale;
        }
        return pose;
    }

    static void Shot(PreviewModel model, ITextureSource? textures, Pose pose, string png, int size = 520)
    {
        Gui.RenderShot.Save(model, png, size, size, vignette: false, textures: textures, setup: vp =>
        {
            vp.SetPose(pose);
            var w = model.World(pose);
            int fr = model.Bone("Face_Root");
            var c = fr >= 0 ? w[fr].Translation : new Vector3(0, 1, 0);
            // framed on the eyes and mouth when the rig has them (the face, not the head's pivot)
            // (a written player swap has no Eyeball_L/R: then a little above the head joint, where Link's eyes sit)
            // (a written skeleton may lack Eyeball_L/R: then the eye roots, else a little above the head joint)
            float gap = 0.08f; bool eyes = false;
            foreach (var (nl, nr) in new[] { ("Eyeball_L", "Eyeball_R"), ("Eyeball_Root_L", "Eyeball_Root_R") })
                if (!eyes && model.Bone(nl) is var l and >= 0 && model.Bone(nr) is var r and >= 0)
                { c = (w[l].Translation + w[r].Translation) / 2; gap = Vector3.Distance(model.Bones[l].BindWorld.Translation, model.Bones[r].BindWorld.Translation); eyes = true; }
            if (!eyes && model.Bone("Head") is var h and >= 0) c = w[h].Translation + new Vector3(0, 0.02f, 0);
            gap = Math.Clamp(gap, 0.04f, 0.2f);
            vp.Camera.Target = c;
            vp.Camera.Yaw = 0; vp.Camera.Pitch = 0.05f; vp.Camera.Distance = 0.30f * gap / 0.083f;
            vp.GroundShadow = false;
        });
    }

    static IEnumerable<string> FaceArchives(IEnumerable<string> paths, string target) =>
        paths.Where(p => p.StartsWith("Model/" + target, StringComparison.Ordinal) && p.EndsWith(".anim.bfres.zs", StringComparison.Ordinal)).OrderBy(p => p, StringComparer.Ordinal).Take(12);

    /// The clip owner's clip with the most closed upper lids and the one with the widest-open jaw (Chin / Teeth_Down
    /// turned furthest), searched over its face-named clips (Face, Talk, Blink, Eye, Mouth) in its own archives.
    static ((SkeletalClip Clip, float Frame)? Blink, (SkeletalClip Clip, float Frame)? Talk) FaceClips(Studio studio, string target, IEnumerable<string> paths)
    {
        var van = studio.Vanilla!;
        var t = PreviewModelLoader.Load(studio.Game.Decompress(van.Read($"Model/{target}.{target}.bfres.zs")!, target), target);
        int lid = t.Bone("Eyelid_Up_Mid_L") is var l and >= 0 ? l : t.Bone("Eyelid_Up_L"), jaw = t.Bone("Chin") is var c and >= 0 ? c : t.Bone("Teeth_Down");
        (SkeletalClip, float)? blink = null, talk = null; float bl = 0.15f, bj = 0.12f;
        foreach (var p in FaceArchives(paths, target))
        {
            AnimationArchive arc;
            try { arc = AnimationArchive.Load(studio.Game.Decompress(van.Read(p)!, p)); } catch { continue; }
            foreach (var clip in arc.Skeletal.Where(k => System.Text.RegularExpressions.Regex.IsMatch(k.Name, "Face|Talk|Blink|Eye|Mouth|Facial", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).Take(40))
            {
                var bind = ClipBinding.Same(clip, t);
                for (int f = 0; f <= clip.FrameCount; f += 2)
                {
                    var pose = clip.SamplePose(f, bind);
                    if (lid >= 0) { float d = Angle(pose.Rotation[lid], t.Bones[lid].Rotation) + Vector3.Distance(pose.Translation[lid], t.Bones[lid].Translation) * 30; if (d > bl) { bl = d; blink = (clip, f); } }
                    if (jaw >= 0) { float d = Angle(pose.Rotation[jaw], t.Bones[jaw].Rotation); if (d > bj) { bj = d; talk = (clip, f); } }
                }
            }
        }
        return (blink, talk);
    }

    static float Angle(Quaternion a, Quaternion b) => 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0, 1));

    /// A game face's parts (with the bones that carry them), materials, face bones and face clips.
    static int Probe(Studio studio, string rp)
    {
        var src = Source.GameModelSource.Load(studio, rp);
        Console.WriteLine($"{rp}: {src.Meshes.Count} parts, {src.Bones.Count} bones");
        for (int i = 0; i < src.Materials.Count; i++) { var m = src.Materials[i]; Console.WriteLine($"  mat {i} {m.Name} tex={m.GameTexture} tr={m.FileTransparency}"); }
        foreach (var m in src.Meshes)
        {
            var sum = new Dictionary<int, float>();
            for (int v = 0; v < m.VertexCount; v++) for (int k = 0; k < MeshData.MaxInfluences; k++) { float w = m.Weights[v * 8 + k]; if (w > 0) sum[m.BoneIndices[v * 8 + k]] = sum.GetValueOrDefault(m.BoneIndices[v * 8 + k]) + w; }
            var lo = m.Positions.Aggregate(new Vector3(1e9f), Vector3.Min); var hi = m.Positions.Aggregate(new Vector3(-1e9f), Vector3.Max);
            Console.WriteLine($"  part {m.Name} mat={m.Material} v={m.VertexCount} t={m.TriangleCount} c0={(m.Colors != null)} uv1={(m.Uv1 != null)} box=({lo.X:F3},{lo.Y:F3},{lo.Z:F3})-({hi.X:F3},{hi.Y:F3},{hi.Z:F3}) bones: {string.Join(", ", sum.OrderByDescending(x => x.Value).Take(5).Select(x => $"{src.Bones[x.Key].Name}:{x.Value:F0}"))}");
        }
        int root = src.Bones.FindIndex(b => b.Name == "Face_Root");
        foreach (var (b, i) in src.Bones.Select((b, i) => (b, i)))
        {
            bool face = false;
            for (int p = i; p >= 0; p = src.Bones[p].Parent) if (p == root) face = true;
            if (face || b.Name is "Head" or "Head_2" or "Neck") Console.WriteLine($"  bone {b.Name} <- {(b.Parent >= 0 ? src.Bones[b.Parent].Name : "-")} at {b.BindWorld.Translation.X:F4} {b.BindWorld.Translation.Y:F4} {b.BindWorld.Translation.Z:F4}");
        }
        string target = Path.GetFileName(rp).Split('.')[0];
        foreach (var p in studio.Vanilla!.Paths.Where(p => p.StartsWith("Model/" + target, StringComparison.Ordinal) && p.EndsWith(".anim.bfres.zs", StringComparison.Ordinal)).OrderBy(p => p).Take(12))
        {
            var arc = AnimationArchive.Load(studio.Game.Decompress(studio.Vanilla.Read(p)!, p));
            var face = arc.Skeletal.Where(k => System.Text.RegularExpressions.Regex.IsMatch(k.Name, "Face|Talk|Blink|Eye|Mouth|Facial", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).Select(k => k.Name).ToList();
            Console.WriteLine($"  anim {p}: {arc.Skeletal.Count} clips, face-named {face.Count}: {string.Join(", ", face.Take(15))}");
        }
        return 0;
    }
}
