using System.Diagnostics;
using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Mesh;

/// CLI commands for the reducer and the budget (kept here so Cli.cs only needs two case lines).
public static class MeshCli
{
    /// reduce-test &lt;model file | romfs model path&gt; &lt;triangles&gt; [--lods N] [--render out-prefix] [--mode balanced|proportional|error] [--borders auto|lock|simplify]
    /// Vanilla .bfres/.bfres.zs (or a romfs path read from the game dump) or any file ModelImporter reads (FBX/glTF/OBJ/DAE).
    public static int ReduceTest(Studio studio, List<string> a)
    {
        int lods = Opt(a, "--lods") is { } l ? int.Parse(l) : 0;
        string? render = Opt(a, "--render");
        var o = new ReduceOptions();
        if (Opt(a, "--mode") is { } mode) o.Distribution = mode.ToLowerInvariant() switch { "proportional" => Distribution.Proportional, "error" or "errordriven" => Distribution.ErrorDriven, _ => Distribution.Balanced };
        if (Opt(a, "--borders") is { } bm) o.Borders = Enum.Parse<BorderMode>(bm, ignoreCase: true);
        string file = Arg(a, 0, "model file"), tris = Arg(a, 1, "triangle target");
        int target = int.Parse(tris.Replace(",", "").Replace("_", ""), System.Globalization.CultureInfo.InvariantCulture);

        var sw = Stopwatch.StartNew();
        List<MeshData> meshes;
        PreviewModel? vanilla = null;
        ModelStats? stats = null;
        bool isBfres = file.Contains(".bfres", StringComparison.OrdinalIgnoreCase) || (!File.Exists(file) && file.StartsWith("Model/", StringComparison.Ordinal));
        if (isBfres)
        {
            if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed for OoT names.");
            string rp = File.Exists(file) ? "Model/" + Path.GetFileName(file) : file;
            var plain = File.Exists(file) ? studio.ReadPlain(file, rp) : studio.Game.Decompress(studio.Vanilla?.Read(file) ?? throw new FileNotFoundException(file), file);
            var res = ResLoader.Load(plain);
            stats = VanillaScan.Scan(res, Path.GetFileName(file), countBones: false);
            vanilla = PreviewModelLoader.FromRes(res, Path.GetFileName(file));
            meshes = vanilla.Meshes.Select(MeshConvert.FromPreview).ToList();
        }
        else
        {
            var src = Source.ModelImporter.Load(file);
            meshes = src.Meshes;
            foreach (var w in src.Warnings) Console.WriteLine("  import: " + w);
        }
        int before = meshes.Sum(m => m.TriangleCount);
        Console.WriteLine($"loaded {meshes.Count} meshes, {before:N0} triangles, {meshes.Sum(m => m.VertexCount):N0} vertices in {sw.ElapsedMilliseconds} ms");

        sw.Restart();
        long lastTick = 0;
        var progress = new SyncProgress<double>(x => { if (sw.ElapsedMilliseconds - lastTick > 500 || x >= 1) { lastTick = sw.ElapsedMilliseconds; Console.Error.Write($"\r  {x:P0}   "); } });
        var reduced = MeshReducer.ReduceModel(meshes, target, o, progress, out var st);
        Console.Error.WriteLine();
        Console.WriteLine($"reduced in {sw.ElapsedMilliseconds} ms: {st}");
        for (int i = 0; i < meshes.Count; i++)
            Console.WriteLine($"  {meshes[i].Name,-48} {meshes[i].TriangleCount,9:N0} -> {reduced[i].TriangleCount,8:N0}");

        List<LodMesh>? chains = null;
        if (lods > 1)
        {
            sw.Restart();
            var ratios = stats != null && stats.MaxLodCount == lods ? Budget.LodRatios(stats) : VanillaLimits.LodCurve.Take(lods).ToArray();
            chains = MeshReducer.BuildModelLods(meshes, target, ratios, o);
            Console.WriteLine($"{lods} LODs in {sw.ElapsedMilliseconds} ms: " + string.Join(" / ", Enumerable.Range(0, lods).Select(k => chains.Sum(c => c.Lods[Math.Min(k, c.Lods.Count - 1)].Length / 3).ToString("N0"))));
        }
        if (stats != null)
        {
            var b = Budget.For(stats);
            foreach (var issue in chains != null ? Budget.Check(b, chains, stats) : Budget.Check(b, reduced, stats)) Console.WriteLine("  " + issue);
        }

        if (render != null)
        {
#if OOT_CROSS_PLATFORM
            throw new PlatformNotSupportedException("Offscreen OpenGL '--render' is Windows-only.");
#else
            var baseModel = vanilla ?? Unskinned(meshes);
            var tex = vanilla == null ? null : new Preview.Textures.TextureLibrary(rel => studio.Vanilla?.Read(rel), (d, p) => studio.Game.Decompress(d, p));
            tex?.PrefetchAsync(baseModel.Materials.Select(m => m.Albedo).OfType<string>()).Wait();
            PreviewModel Model(IEnumerable<MeshData> ms) => MeshConvert.WithMeshes(baseModel, ms.Select((m, i) =>
            {
                var pmsh = MeshConvert.ToPreview(m, rigid: vanilla == null);
                if (vanilla != null) pmsh.Visible = vanilla.Meshes[i].Visible;
                return pmsh;
            }));
            foreach (var (m, tag) in new[] { (Model(meshes), "before"), (Model(reduced), "after") })
            {
                Gui.RenderShot.Save(m, $"{render}_{tag}.png", textures: tex);
                Gui.RenderShot.Save(m, $"{render}_{tag}_wire.png", textures: null, setup: vp => vp.Wireframe = true);
                Console.WriteLine($"  rendered {render}_{tag}.png, {render}_{tag}_wire.png");
            }
#endif
        }
        return 0;
    }

    /// budget &lt;romfs model path&gt; [--source-tris N]: the game's limits for replacing this model, and the slider tiers.
    public static int BudgetCmd(Studio studio, List<string> a)
    {
        int source = Opt(a, "--source-tris") is { } s ? int.Parse(s.Replace(",", "")) : 0;
        string rp = Arg(a, 0, "romfs model path");
        if (!rp.Contains('/')) rp = "Model/" + (rp.Contains(".bfres") ? rp : $"{rp}.{rp}.bfres.zs");
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed for OoT names.");
        var raw = studio.Vanilla?.Read(rp) ?? throw new FileNotFoundException($"{rp} is not in the game dump");
        var plain = studio.Game.Decompress(raw, rp);
        var stats = VanillaScan.Scan(ResLoader.Load(plain), Path.GetFileName(rp));
        stats.StoredSize = raw.Length; stats.PlainSize = plain.Length; stats.RequiredRestbl = studio.Game.RequiredSize(rp, plain);
        var b = Import.Mesh.Budget.For(stats);
        foreach (var line in Import.Mesh.Budget.Describe(b, stats)) Console.WriteLine(line);
        Console.WriteLine($"  RESTBL: vanilla entry {studio.Game.VanillaSize(rp, studio.Version)?.ToString("N0") ?? "none"}; a modded file needs about 1.012 x its decompressed size + 232 KB (GameData.RequiredSize gives the exact value)");
        if (source > 0)
            foreach (var t in Import.Mesh.Budget.Tiers(b, source)) Console.WriteLine($"  {t.Name,-10} {t.Triangles,9:N0}  {t.Note}");
        return 0;
    }

    static PreviewModel Unskinned(List<MeshData> meshes)
    {
        var pm = new PreviewModel { Name = "source" };
        pm.Bones.Add(new PreviewBone { Name = "root", Parent = -1, Scale = Vector3.One, Rotation = Quaternion.Identity, Translation = Vector3.Zero, BindWorld = Matrix4x4.Identity, InverseBind = Matrix4x4.Identity });
        pm.BoneIndex["root"] = 0;
        int nm = meshes.Count == 0 ? 0 : meshes.Max(m => m.Material) + 1;
        for (int i = 0; i < nm; i++) pm.Materials.Add(new PreviewMaterial { Name = $"m{i}" });
        return pm;
    }

    static string Arg(List<string> a, int i, string what) => i < a.Count ? a[i] : throw new ArgumentException("Missing " + what);

    static string? Opt(List<string> a, string name)
    {
        int i = a.IndexOf(name);
        if (i < 0) return null;
        if (i + 1 >= a.Count) throw new ArgumentException(name + " needs a value");
        var v = a[i + 1];
        a.RemoveRange(i, 2);
        return v;
    }
}
