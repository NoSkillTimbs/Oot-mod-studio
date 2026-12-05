using System.Globalization;
using OotModStudio.Export.N64;
using OotModStudio.Export.Otr;
using OotModStudio.Games.Ctr;
using OotModStudio.Import;
using OotModStudio.Import.Materials;
using OotModStudio.Import.Source;
using OotModStudio.Workspace;

namespace OotModStudio.Games;

/// Command line for the game modes (wired from Cli's main switch).
public static class ModesCli
{
    public const string Usage = """
          modes [list | features <mode> | diff | targets <mode>]
                                                           game modes (switch-oot, n64-oot, n64-mm, 3ds-oot, 3ds-mm), what each supports
          export-zobj <model> <out.zobj> ...               (turned off until further notice)
          export-o2r | export-otr <model> <out.o2r|.otr> [same options] [--alt] [--model-hands] [--no-skeleton] [--render out.png]
                                                           Ship of Harkinian (OoT) / 2 Ship 2 Harkinian (MM) resource pack
          check-zobj <file.zobj> ...                       (turned off until further notice)
          check-otr <pack>                                 read a pack back
          ctr ls <zar|gar|cmb|ctxb>                        3DS files: archive contents, CMB/CTXB textures
          ctr extract <archive> <dir>  |  ctr pack <dir> <out> [--gar] [--lz11]
          ctr textures <file> <out dir>                    decode every texture to PNG
          ctr replace-texture <file> <texture name> <png> <out> [--inner name.cmb]
          ctr model <file> [--inner name.cmb] [--render out.png]   read a CMB as a model
          mode-mods <mode> list | add <name> <file>... | install <target folder> | targets
        """;

    static string? Opt(List<string> a, string name) { int i = a.IndexOf(name); return i >= 0 && i + 1 < a.Count ? a[i + 1] : null; }
    static bool Flag(List<string> a, string name) => a.Contains(name);
    static string Need(List<string> a, int i, string what)
    {
        var pos = Positional(a);
        return i < pos.Count ? pos[i] : throw new ArgumentException($"missing {what}\n{Usage}");
    }
    static readonly HashSet<string> ValueOpts = ["--character", "--tris", "--tex", "--max-tex", "--name", "--author", "--render", "--inner", "--kind"];
    static List<string> Positional(List<string> a)
    {
        var r = new List<string>();
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].StartsWith("--")) { if (ValueOpts.Contains(a[i])) i++; continue; }
            r.Add(a[i]);
        }
        return r;
    }

    public static int Run(string cmd, Studio studio, List<string> args)
    {
        switch (cmd)
        {
            case "modes": return Modes(args);
            case "export-zobj":
            case "check-zobj":
                Console.Error.WriteLine(N64Export.PlayAsTurnedOff);
                return 1;
            case "export-o2r":
            case "export-otr": return Export(studio, args, otr: cmd == "export-otr");
            case "check-otr":
            {
                var file = Need(args, 0, "pack");
                var m = Import.Source.Otr.OtrReader.Load(file);
                Console.WriteLine(ModelImporter.Describe(m));
                return 0;
            }
            case "ctr": return CtrCmd(args);
            case "mode-mods": return ModeMods(args);
        }
        Console.Error.WriteLine(Usage);
        return 1;
    }


    // ---------------------------------------------------------------------- modes

    static int Modes(List<string> args)
    {
        string sub = args.Count > 0 ? args[0] : "list";
        switch (sub)
        {
            case "list":
                foreach (var m in GameModes.All)
                {
                    Console.WriteLine($"{m.Id,-11} {m.Title}");
                    Console.WriteLine($"            {m.Description}");
                    Console.WriteLine($"            formats: {string.Join(", ", m.Formats.Select(f => f.Extension))}");
                    Console.WriteLine($"            characters: {string.Join(", ", m.Characters.Select(c => c.Name))}");
                }
                return 0;
            case "features":
            {
                var m = GameModes.Get(Need(args, 1, "mode")) ?? throw new ArgumentException("unknown mode");
                Console.WriteLine(m.Title);
                foreach (var f in m.Features) Console.WriteLine($"  {f.Feature,-16} {f.Support,-8} {f.How}");
                return 0;
            }
            case "diff":
                foreach (var g in GameModes.Differences().GroupBy(d => d.Mode))
                {
                    Console.WriteLine(g.Key.Title);
                    foreach (var d in g) Console.WriteLine($"  {d.Feature,-16} Switch: {d.Switch.Support,-8} here: {d.Here.Support,-8} {d.Here.How}");
                }
                return 0;
            case "screenshot":
            {
#if OOT_CROSS_PLATFORM
                throw new PlatformNotSupportedException("Offscreen WinForms 'modes screenshot' is Windows-only.");
#else
                // modes screenshot <out.png> [mode]: the Other games tab drawn offscreen (UI check; the 3D view stays empty)
                string png = Need(args, 1, "png");
                var cfg = ModesConfig.Load(Path.Combine(Path.GetTempPath(), AppPaths.Profile + "_modes_screenshot.json"));
                if (Positional(args).ElementAtOrDefault(2) is { } mid && GameModes.Get(mid) is { } gm) { cfg.CurrentMode = gm.Id; cfg.Save(); }
                using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Size = new Size(1500, 860) };
                var panel = new Gui.Modes.ModesPanel(null!, cfg) { Dock = DockStyle.Fill };
                form.Controls.Add(panel);
                form.Show();
                Application.DoEvents();
                using var bmp = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                panel.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.ClientSize));
                bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                form.Close();
                Console.WriteLine("saved " + png);
                return 0;
#endif
            }
            case "targets":
            {
                var m = GameModes.Get(Need(args, 1, "mode")) ?? throw new ArgumentException("unknown mode");
                var cfg = ModesConfig.Load();
                foreach (var t in m.DetectTargets().Concat(cfg.TargetsFor(m))) Console.WriteLine($"  {t}\n      {t.Layout}");
                if (m is CtrMode)
                    foreach (var t in m.DetectTargets().Where(t => t.Found))
                        foreach (var f in CtrMode.MisplacedFiles(t.Folder)) Console.WriteLine($"  ! {f}: outside romfs/, LayeredFS won't load it");
                return 0;
            }
        }
        throw new ArgumentException("modes list | features <mode> | diff | targets <mode>");
    }

    // ---------------------------------------------------------------------- N64 export

    public static SourceModel LoadSource(Studio studio, string path, out Func<SourceMaterial, RgbaImage?>? images)
    {
        images = null;
        if (path.StartsWith("Model/", StringComparison.Ordinal) && !File.Exists(path))
        {
            var src = GameModelSource.Load(studio, path);
            var lib = GameModelSource.GameTextures(studio);
            images = sm => sm.GameTexture is { } t && lib.Get(t) is { } d ? new RgbaImage(d.Width, d.Height, d.Rgba) : null;
            return src;
        }
        if (CtrModel.IsCtrFile(path)) return CtrModel.Load(path, null);
        return ModelImporter.Load(path);
    }

    static N64ExportOptions Options(List<string> args, SourceModel src, string outFile)
    {
        var ch = Opt(args, "--character") is { } c ? N64Character.Parse(c) ?? throw new ArgumentException("unknown character " + c + " (adult, child, mm)") : N64Character.OotAdult;
        var o = new N64ExportOptions
        {
            Character = ch,
            TargetTriangles = Flag(args, "--keep-all") ? -1 : int.Parse(Opt(args, "--tris") ?? "0", CultureInfo.InvariantCulture),
            Skinning = Flag(args, "--rigid") ? N64Skinning.Rigid : N64Skinning.Skinned,
            UseVertexColours = Flag(args, "--vertex-colours") || Flag(args, "--vertex-colors"),
            TextureFormat = Enum.Parse<N64TexFormat>(Opt(args, "--tex") ?? "auto", ignoreCase: true),
            MaxTextureSide = int.Parse(Opt(args, "--max-tex") ?? "64", CultureInfo.InvariantCulture),
            HeldItemHands = Flag(args, "--model-hands") ? HeldItemHands.ModelHands : HeldItemHands.KeepVanilla,
            AltAssets = Flag(args, "--alt"),
            Name = Opt(args, "--name") ?? Path.GetFileNameWithoutExtension(outFile),
            Author = Opt(args, "--author") ?? ModesConfig.Load().Author,
        };
        return o;
    }

    static int Export(Studio studio, List<string> args, bool otr = false)
    {
        string model = Need(args, 0, "model file"), outFile = Need(args, 1, "output file");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var src = LoadSource(studio, model, out var images);
        Console.WriteLine($"source: {Path.GetFileName(model)}: {src.Bones.Count} bones, {src.Meshes.Count} parts, {src.TriangleCount:N0} triangles, {src.Materials.Count} materials");
        var opt = Options(args, src, outFile);
        opt.ImageResolver = images;
        var prep = N64Export.Prepare(src, opt, new Progress<(double, string)>(p => { }));
        foreach (var n in prep.Notes) Console.WriteLine("  " + n);
        foreach (var w in prep.Warnings.Distinct().Take(20)) Console.WriteLine("  ! " + w);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
        SourceModel? readBack = null;
        int code = 0;
        var res = SohExport.Build(prep.Program, opt, writeSkeleton: !Flag(args, "--no-skeleton"));
        SohExport.Write(outFile, res, otr ? ShipArchive.Otr : SohExport.KindOf(outFile));
        foreach (var n in res.Notes) Console.WriteLine("  " + n);
        Console.WriteLine($"wrote {outFile}: {new FileInfo(outFile).Length:N0} bytes, {res.Resources.Count} resources ({(otr || SohExport.KindOf(outFile) == ShipArchive.Otr ? "MPQ .otr" : "ZIP .o2r")})");
        if (!Flag(args, "--no-check") && !opt.AltAssets && !Flag(args, "--no-skeleton"))
        {
            try
            {
                readBack = Import.Source.Otr.OtrReader.Load(outFile);
                Console.WriteLine($"check: read back by the SoH importer: {readBack.Bones.Count} bones, {readBack.Meshes.Count} parts, {readBack.TriangleCount:N0} triangles, " +
                                  $"{readBack.Materials.Count(m => m.EmbeddedAlbedo != null)} textured materials");
                var chk = SohExport.SelfCheck(prep.Program, res, readBack);
                foreach (var p in chk.Problems.Take(6)) Console.WriteLine("    reader: " + p);
                foreach (var n in chk.Notes.Take(6)) Console.WriteLine("    reader note: " + n);
                if (chk.Ok) Console.WriteLine("check OK: " + chk.Line);
                else { Console.WriteLine("check FAILED: " + chk.Line); code = 2; }
            }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException) { Console.WriteLine("check FAILED: " + e.Message); code = 2; }
        }
        if (Opt(args, "--render") is { } png && readBack != null)
        {
#if OOT_CROSS_PLATFORM
            throw new PlatformNotSupportedException("Offscreen OpenGL '--render' is Windows-only.");
#else
            var (pm, tex) = ModePreview.Build(readBack, Path.GetFileNameWithoutExtension(outFile));
            Gui.RenderShot.Save(pm, png, textures: tex);
            Console.WriteLine($"rendered the read-back model to {png}");
#endif
        }
        Console.WriteLine($"done in {sw.Elapsed.TotalSeconds:0.0} s");
        return code;
    }

    // ---------------------------------------------------------------------- 3DS

    static int CtrCmd(List<string> args)
    {
        string sub = args.Count > 0 ? args[0] : "";
        var rest = args.Skip(1).ToList();
        switch (sub)
        {
            case "ls":
            {
                var file = Need(rest, 0, "file");
                var d = File.ReadAllBytes(file);
                var raw = Lz11.Unpack(d, out var comp);
                if (ZarArchive.IsArchive(raw))
                {
                    var z = ZarArchive.Read(d);
                    Console.WriteLine($"{z.Version} archive \"{z.Codename}\", {z.Files.Count} files{(comp != CtrCompression.None ? $", {comp} compressed" : "")}");
                    foreach (var f in z.Files)
                    {
                        Console.WriteLine($"  {f.Name,-48} {f.Data.Length,10:N0}");
                        if (CmbFile.IsCmb(f.Data)) DescribeCmb(f.Data, "      ");
                    }
                }
                else if (CmbFile.IsCmb(raw)) DescribeCmb(raw, "  ");
                else if (Ctxb.IsCtxb(raw)) foreach (var t in Ctxb.Slots(raw)) Console.WriteLine($"  {t.Name,-20} {t.Width}x{t.Height} {t.Format} {t.Levels} level(s)");
                else throw new InvalidDataException("not a ZAR/GAR/CMB/CTXB file");
                return 0;
            }
            case "extract":
            {
                var z = ZarArchive.Load(Need(rest, 0, "archive"));
                var dir = Need(rest, 1, "folder");
                foreach (var f in z.Files)
                {
                    var p = Path.Combine(dir, f.Name.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                    File.WriteAllBytes(p, f.Data);
                }
                File.WriteAllText(Path.Combine(dir, ".zar.txt"), $"{z.Version}\n{z.Codename}\n{z.Compression}\n" + string.Join("\n", z.Files.Select(f => f.Name)));
                Console.WriteLine($"extracted {z.Files.Count} files to {dir}");
                return 0;
            }
            case "pack":
            {
                var dir = Need(rest, 0, "folder"); var outFile = Need(rest, 1, "output");
                var z = new ZarArchive { Version = Flag(rest, "--gar") ? ZarVersion.Gar2 : ZarVersion.Zar1, Compression = Flag(rest, "--lz11") ? CtrCompression.Lz11 : CtrCompression.None };
                var order = new List<string>();
                var meta = Path.Combine(dir, ".zar.txt");
                if (File.Exists(meta))
                {
                    var lines = File.ReadAllLines(meta);
                    z.Version = Enum.Parse<ZarVersion>(lines[0]); z.Codename = lines[1];
                    if (!Flag(rest, "--lz11")) z.Compression = Enum.Parse<CtrCompression>(lines[2]);
                    order.AddRange(lines.Skip(3));
                }
                var all = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).Where(f => f != ".zar.txt").ToList();
                foreach (var n in order.Where(all.Contains).Concat(all.Except(order).OrderBy(x => x, StringComparer.Ordinal)))
                    z.Files.Add(new ZarArchive.Entry { Name = n, Data = File.ReadAllBytes(Path.Combine(dir, n)) });
                File.WriteAllBytes(outFile, z.Write());
                Console.WriteLine($"packed {z.Files.Count} files into {outFile} ({z.Version}, {z.Compression})");
                return 0;
            }
            case "textures":
            {
                var file = Need(rest, 0, "file"); var dir = Need(rest, 1, "folder");
                Directory.CreateDirectory(dir);
                int n = 0;
                foreach (var (name, data) in CtrModel.InnerFiles(File.ReadAllBytes(file), Path.GetFileName(file)))
                    foreach (var t in CtrModel.Slots(data))
                    {
                        var img = CmbFile.DecodeSlot(data, t);
                        var png = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(name)}_{t.Name}.png");
                        Preview.Textures.Png.Save(new Preview.DecodedTexture(t.Name, img.W, img.H, img.Rgba, true, t.Format.ToString()), png);
                        Console.WriteLine($"  {png}  {t.Width}x{t.Height} {t.Format}");
                        n++;
                    }
                Console.WriteLine($"{n} texture(s)");
                return 0;
            }
            case "replace-texture":
            {
                var file = Need(rest, 0, "file"); var tex = Need(rest, 1, "texture name"); var png = Need(rest, 2, "png"); var outFile = Need(rest, 3, "output");
                var img = ImageFiles.Load(png, out var err) ?? throw new InvalidDataException(err);
                var bytes = CtrModel.ReplaceTexture(File.ReadAllBytes(file), Opt(rest, "--inner"), tex, img, out var what);
                File.WriteAllBytes(outFile, bytes);
                Console.WriteLine($"{what}; wrote {outFile}");
                return 0;
            }
            case "model":
            {
                var file = Need(rest, 0, "file");
                var src = CtrModel.Load(file, Opt(rest, "--inner"));
                Console.WriteLine(ModelImporter.Describe(src));
                var b = ModelImporter.Bounds(src);
                Console.WriteLine($"bounds {b.Min} .. {b.Max} (height {b.Max.Y - b.Min.Y:0.###} m)");
                if (Opt(rest, "--render") is { } png)
                {
#if OOT_CROSS_PLATFORM
                    throw new PlatformNotSupportedException("Offscreen OpenGL '--render' is Windows-only.");
#else
                    var (pm, t) = ModePreview.Build(src, Path.GetFileNameWithoutExtension(file));
                    Gui.RenderShot.Save(pm, png, textures: t);
                    Console.WriteLine($"rendered to {png}");
#endif
                }
                return 0;
            }
        }
        throw new ArgumentException("ctr ls | extract | pack | textures | replace-texture | model");
    }

    static void DescribeCmb(byte[] d, string indent)
    {
        var c = CmbFile.Parse(d);
        Console.WriteLine($"{indent}CMB {c.Name} ({c.Version}): {c.Bones.Count} bones, {c.Materials.Count} materials, {c.Shapes.Count} shapes, {c.Meshes.Count} meshes");
        foreach (var t in c.Textures) Console.WriteLine($"{indent}  texture {t.Name,-20} {t.Width}x{t.Height} {t.Format} {t.Levels} level(s)");
    }

    // ---------------------------------------------------------------------- mode libraries

    static int ModeMods(List<string> args)
    {
        var mode = GameModes.Get(Need(args, 0, "mode")) ?? throw new ArgumentException("unknown mode");
        if (mode == GameModes.SwitchOot) throw new ArgumentException("the Switch mode uses `mods ...`");
        var cfg = ModesConfig.Load();
        var lib = new ModeLibrary(mode, cfg.Library);
        string sub = Positional(args).ElementAtOrDefault(1) ?? "list";
        switch (sub)
        {
            case "list":
                Console.WriteLine($"{mode.Title} library: {lib.Root}");
                for (int i = 0; i < lib.Mods.Count; i++)
                    Console.WriteLine($"  {i + 1,2}. [{(lib.Mods[i].Enabled ? "on " : "off")}] {lib.Mods[i].Name}  ({string.Join(", ", lib.Mods[i].Files().Select(f => f.Rel))})");
                return 0;
            case "targets":
                foreach (var t in mode.DetectTargets().Concat(cfg.TargetsFor(mode))) Console.WriteLine("  " + t);
                return 0;
            case "add":
            {
                var pos = Positional(args);
                string name = pos.ElementAtOrDefault(2) ?? throw new ArgumentException("name");
                var files = pos.Skip(3).ToDictionary(f => mode is CtrMode ? "romfs/" + Path.GetFileName(f) : Path.GetFileName(f), File.ReadAllBytes);
                var m = lib.Create(name, new ModeModInfo { Author = cfg.Author }, files, replace: true);
                Console.WriteLine($"added {m.Name} to {lib.Root}");
                return 0;
            }
            case "install":
            {
                var pos = Positional(args);
                string folder = pos.ElementAtOrDefault(2) ?? throw new ArgumentException("target folder");
                var kind = Opt(args, "--kind") is { } k ? Enum.Parse<TargetKind>(k, true)
                         : mode is CtrMode ? TargetKind.CtrEmulator : mode.Id == "n64-mm" && folder.Contains("playermodelmanager", StringComparison.OrdinalIgnoreCase) ? TargetKind.RecompPlayerModels : TargetKind.ShipMods;
                var r = lib.Install(new InstallTarget("cli", kind, Path.GetFullPath(folder), Directory.Exists(folder), ""));
                Console.WriteLine($"installed into {folder}: {r.Copied} copied, {r.Unchanged} unchanged, {r.Removed} removed");
                foreach (var w in r.Warnings) Console.WriteLine("  ! " + w);
                return 0;
            }
        }
        throw new ArgumentException("mode-mods <mode> list | add <name> <file>... | install <folder> | targets");
    }
}
