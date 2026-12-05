#if !OOT_CROSS_PLATFORM
using System.Drawing;
#endif
using System.Numerics;
using OotModStudio.Import.Check;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Face;

/// The <c>expressions</c> CLI command: the face check of a swap, before and after the proposed fix, plus posed
/// close-up renders of her face playing the target's face clips (target reference, as built, fixed, eyes frozen).
public static class FaceCli
{
    public static readonly string[] DefaultClips = ["Ocarina_Child_Face_CloseEye", "Player_Child_FacialCheck"];

    /// expressions &lt;made-from model&gt; &lt;target model&gt; &lt;out folder&gt; [--clips A,B] [--no-render]
    public static int Expressions(Studio studio, List<string> a)
    {
        bool noRender = a.Remove("--no-render");
        string[] clipNames = DefaultClips;
        int ci = a.IndexOf("--clips");
        if (ci >= 0 && ci + 1 < a.Count) { clipNames = a[ci + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); a.RemoveRange(ci, 2); }
        if (a.Count < 3) throw new ArgumentException("expressions <made-from model, e.g. Model/Npc_Zora_ZU_Ruto_Child.Npc_Zora_ZU_Ruto_Child.bfres.zs> <target model> <out folder>");
        string madeFrom = a[0], targetPath = a[1], outDir = a[2];
        Directory.CreateDirectory(outDir);
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed for OoT names.");

        var src = Source.GameModelSource.Load(studio, madeFrom);
        var plan = ImportPipeline.Prepare(studio, src, madeFrom, targetPath, null, madeFrom);
        var clips = FindClips(studio, plan.TargetName, clipNames, out var missing);
        foreach (var m in missing) Console.WriteLine($"clip {m}: not found in {plan.TargetName}'s animation archives");
        if (clips.Count == 0) throw new InvalidOperationException("None of the clips were found.");

        var asBuilt = SwapCheck.BuildJoints(plan);
        var fix = FaceFix.TargetLayoutJoints(plan.Target, asBuilt);
        var fixedJoints = new Dictionary<string, Vector3>(asBuilt, StringComparer.Ordinal);
        foreach (var (k, v) in fix) fixedJoints[k] = v;

        string her = Path.GetFileName(madeFrom).Split('.')[0];
        Console.WriteLine($"{her} as {plan.TargetName}");
        Console.WriteLine("== as built (her face joints)");
        var before = FaceCheck.Run(plan.Source, plan.Mapping, plan.Target, asBuilt, clips);
        foreach (var l in before.Lines()) Console.WriteLine(l);
        Console.WriteLine("== fixed (target's face layout under her head, FaceFix.TargetLayoutJoints)");
        var after = FaceCheck.Run(plan.Source, plan.Mapping, plan.Target, fixedJoints, clips);
        foreach (var l in after.Lines()) Console.WriteLine(l);

        var advice = FaceFix.Advise(after);
        Console.WriteLine($"advice: use the target's face layout = {advice.UseTargetLayout}, freeze = {advice.Freeze}: {advice.Why}");

        if (noRender) return 0;
        var gameTex = Source.GameModelSource.GameTextures(studio);
        var tex = new ImportTextures(plan.Materials, gameTex);
        var built = FittedPreview.Build(plan.Fitted, plan.Target, plan.TargetName, 0, plan.Materials);
        var vBefore = SwapCheck.WithJoints(built, asBuilt);
        var vAfter = SwapCheck.WithJoints(built, fixedJoints);
        var frozenFit = CloneWeights(plan.Fitted);
        int nFrozen = FaceFreeze.Apply(frozenFit, plan.Target, FreezeParts.Eyes);
        var vFrozen = SwapCheck.WithJoints(FittedPreview.Build(frozenFit, plan.Target, plan.TargetName, 0, plan.Materials), fixedJoints);
        Console.WriteLine($"eyes frozen: {nFrozen:N0} vertices re-weighted to Face_Root");

        var cells = new List<(string Png, string Label)>();
        foreach (var clip in clips)
            foreach (float f in KeyFrames(clip, plan.Target))
            {
                string tag = $"{clip.Name}_f{f:000}";
                void Shot(PreviewModel m, ITextureSource t, string kind)
                {
                    string png = Path.Combine(outDir, $"{her}_{tag}_{kind}.png");
                    FaceRender.Shot(m, t, clip, f, png);
                    cells.Add((png, $"{kind} {clip.Name} f{f:0}"));
                }
                Shot(plan.Target, gameTex, "target");
                Shot(vBefore, tex, "before");
                Shot(vAfter, tex, "after");
                Shot(vFrozen, tex, "frozen");
            }
        {
            string rest = Path.Combine(outDir, $"{her}_rest_after.png");
            FaceRender.Shot(vAfter, tex, null, 0, rest);
        }
        string sheet = Path.Combine(outDir, $"{her}_sheet.png");
        FaceRender.Sheet(cells, 4, sheet);
        Console.WriteLine($"renders: {cells.Count} in {outDir}; contact sheet {sheet} (columns: target, before, after, frozen)");
        return 0;
    }

    /// Named skeletal clips from the target's own animation archives (Model/&lt;Target&gt;*.anim.bfres.zs).
    public static List<SkeletalClip> FindClips(Studio studio, string targetName, IEnumerable<string> names, out List<string> missing)
    {
        var want = names.ToList();
        var found = new Dictionary<string, SkeletalClip>(StringComparer.Ordinal);
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump first.");
        foreach (var p in van.Paths.Where(p => p.StartsWith("Model/" + targetName, StringComparison.Ordinal) && p.EndsWith(".anim.bfres.zs", StringComparison.Ordinal)).OrderBy(p => p, StringComparer.Ordinal))
        {
            if (want.All(found.ContainsKey)) break;
            var arc = AnimationArchive.Load(studio.Game.Decompress(van.Read(p)!, p));
            foreach (var n in want) if (!found.ContainsKey(n) && arc.FindSkeletal(n) is { } c) found[n] = c;
        }
        missing = want.Where(n => !found.ContainsKey(n)).ToList();
        return want.Where(found.ContainsKey).Select(n => found[n]).ToList();
    }

    /// Frames worth looking at: where the target's upper eyelids are most closed, the most open-mouthed frame, and
    /// the first frame.
    public static List<float> KeyFrames(SkeletalClip clip, PreviewModel target)
    {
        var b = ClipBinding.Same(clip, target);
        int lid = target.Bone("Eyelid_Up_L"), jaw = target.Bone("Teeth_Down");
        float bestLid = -1, bestJaw = -1, fLid = 0, fJaw = 0;
        for (int f = 0; f <= clip.FrameCount; f++)
        {
            var p = clip.SamplePose(f, b);
            if (lid >= 0) { float d = Angle(p.Rotation[lid], target.Bones[lid].Rotation); if (d > bestLid) { bestLid = d; fLid = f; } }
            if (jaw >= 0) { float d = Angle(p.Rotation[jaw], target.Bones[jaw].Rotation) + Vector3.Distance(p.Translation[jaw], target.Bones[jaw].Translation) * 20; if (d > bestJaw) { bestJaw = d; fJaw = f; } }
        }
        var list = new List<float> { 0, fLid };
        if (Math.Abs(fJaw - fLid) > 2 && bestJaw > 0.05f) list.Add(fJaw);
        return list.Distinct().ToList();
    }

    static float Angle(Quaternion a, Quaternion b) => 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0, 1));

    /// A copy of a fitted model whose meshes share everything but their skinning arrays (so freezing doesn't touch the plan).
    static FittedModel CloneWeights(FittedModel fit)
    {
        var c = new FittedModel { TargetModel = fit.TargetModel, Scale = fit.Scale };
        c.Materials.AddRange(fit.Materials);
        foreach (var m in fit.Meshes)
        {
            var copy = new MeshData
            {
                Name = m.Name, Material = m.Material, Positions = m.Positions, Normals = m.Normals, Tangents = m.Tangents, Uv0 = m.Uv0, Uv1 = m.Uv1,
                Colors = m.Colors, Indices = m.Indices, BoneIndices = (int[])m.BoneIndices.Clone(), Weights = (float[])m.Weights.Clone(), Extra = m.Extra, Origins = m.Origins,
            };
            c.Meshes.Add(copy);
        }
        return c;
    }
}

/// Close-up face renders (offscreen, same viewport as the GUI) and a labelled contact sheet.
public static class FaceRender
{
    /// Renders the face of <paramref name="model"/> posed with <paramref name="clip"/> at <paramref name="frame"/> (exact
    /// names, as the game binds the target's clips), seen from the front.
    public static void Shot(PreviewModel model, ITextureSource? textures, SkeletalClip? clip, float frame, string png, int size = 520)
    {
#if OOT_CROSS_PLATFORM
        throw new PlatformNotSupportedException("Offscreen OpenGL 'FaceRender.Shot' is Windows-only.");
#else
        Gui.RenderShot.Save(model, png, size, size, vignette: false, textures: textures, setup: vp =>
        {
            var pose = Pose.Bind(model);
            if (clip != null) clip.Sample(frame, pose, ClipBinding.Same(clip, model));
            vp.SetPose(pose);
            var w = model.World(pose);
            int fr = model.Bone("Face_Root");
            var c = fr >= 0 ? w[fr].Translation : new Vector3(0, 1, 0);
            vp.Camera.Target = c + new Vector3(0, 0.01f, 0);
            vp.Camera.Yaw = 0; vp.Camera.Pitch = 0.05f; vp.Camera.Distance = 0.30f;
            vp.GroundShadow = false;
        });
#endif
    }

    /// Lays the PNGs out in a grid with their labels.
    public static void Sheet(IReadOnlyList<(string Png, string Label)> cells, int columns, string outPng, int cell = 300)
    {
#if OOT_CROSS_PLATFORM
        throw new PlatformNotSupportedException("Offscreen GDI 'FaceRender.Sheet' is Windows-only.");
#else
        if (cells.Count == 0) return;
        int rows = (cells.Count + columns - 1) / columns, label = 18;
        using var bmp = new Bitmap(columns * cell, rows * (cell + label));
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(30, 30, 34));
        using var font = new Font("Segoe UI", 9);
        for (int i = 0; i < cells.Count; i++)
        {
            int x = i % columns * cell, y = i / columns * (cell + label);
            using (var img = Image.FromFile(cells[i].Png)) g.DrawImage(img, x, y + label, cell, cell);
            g.DrawString(cells[i].Label, font, Brushes.White, x + 4, y + 2);
        }
        bmp.Save(outPng, System.Drawing.Imaging.ImageFormat.Png);
#endif
    }
}
