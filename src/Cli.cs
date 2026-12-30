using System.Text;
using OotModStudio.Models;
using OotModStudio.Mods;
using OotModStudio.Nup;
using OotModStudio.Restbl;
using OotModStudio.Workspace;
using RestblCalculator.Core;

namespace OotModStudio;

public static class Cli
{
    const string Usage = """
        OoT Mod Studio — NUP Extractor + Switch Toolbox + RESTBL Calculator in one program.
        Run with no arguments for the GUI.

          nup info <dump.nup>                              title, packages, sizes
          nup ls <dump.nup> [package] [dir/path]           list a directory (default: package 0 root)
          nup search <dump.nup> <text>                     find files by name
          nup extract <dump.nup> <dest> [--package N] [--subtree romfs/Model]
          nup verify <dump.nup> [--deep]                   TOC check, plus per-file SHA-256 with --deep

          models <folder|dump.nup> [--filter text] [--check] [--csv out.csv] [--version 1.1.1]
                                                           list models; --check decompresses each one and reports
                                                           BFRES contents, vanilla/modified state and RESTBL sizes
          model <file>                                     details for one .bfres/.bfres.zs/.bfres.mc

          mod add <mod> <folder|dump.nup> <name filter>... copy vanilla models into <mod>/romfs/Model
          mod install <mod> <file>                         put an edited file into <mod>/romfs/Model
          mod recompress <mod>                             re-apply the game's zstd dictionary to the mod's .zs files
          mod status <mod> [--version 1.1.1]               what the mod changes and what its RESTBL needs

          restbl <mod or folder of mods> [--game oot] [--version 1.1.1] [--dry-run]

          tools install                                    download the two required tools (Switch Toolbox and the RESTBL
                                                           Calculator) from their GitHub releases, when missing
          tools scan                                       compare Switch Toolbox and the RESTBL Calculator (program and
                                                           data) with their GitHub sources
          tools update toolbox|restbl|restbl-data|all      update from GitHub (old copies kept beside each folder)

          export-playable <mod | actor> <out folder|.zip> [--layout eden|ryujinx|zip] [--name "Playable Example"] [--version 111]
                                                           one player swap as a standalone mod with its own RESTBL

          mods list                                        library, load order (1 = wins clashes), on/off
          mods inspect <folder|zip|7z|rar>                 check a mod package against the game and the library
          mods import <folder|zip|7z|rar> [--name N] [--option X] [--no-fix]
                                                           import it, applying the fixes the inspection found
          mods new <name>                                  empty mod (<library>/<name>/romfs)
          mods on|off <name>...                            toggle, then install into every target
          mods order <name> <position>                     move in the load order
          mods clashes                                     what clashes and how it was solved
          mods deploy                                      install enabled mods + merged RESTBL now
          mods export <name> <file.zip>                    shareable zip
          mods remove <name>... [--no-install]             moved to "Old mods and tests" (beside the library, or in its "Older versions"; never deleted) and out of the library; a mod that was
                                                           on is taken out of the emulators by an install (an open
                                                           window may stay open, unless the mod is its working mod)
          targets list | add <name> <emulator user folder|game mod folder> [--layout eden|ryujinx|custom] | remove <name> | on|off <name>

          export <model file> <out.glb> [--romfs-path Model/x.bfres.zs] [--mod-romfs folder]
                                                           glTF 2.0 binary for Blender (skeleton, skin, UVs, textures);
                                                           textures come from the mod's romfs (found from the file's
                                                           path, or --mod-romfs) first, then the game
          reduce-test <model file|romfs path> <triangles> [--lods N] [--render prefix]
                                                           polygon reduction test (timing, per-mesh counts, budget check)
          budget <romfs model path> [--source-tris N]      game limits for replacing a model, and the reduction tiers
          voice-swap <character id> <Player_Child|Player_Adult> <mod> [--lang USen] [--plan] [--remove]
                                                           Link's voice cues <- the closest clips of that character's
                                                           voice bank; --plan prints the mapping without writing
          import <fbx|glb|obj|dae|blend|zobj|pak|o2r|zip|game model> <target romfs model> <mod folder> [--tris N | --tier Game-like|High|Ultra|Original]
                 [--made-from <romfs model> | --nothing] [--keep-head] [--game-weights] [--keep-colors] [--play-as-colours] [--size exact|hip|height|game|oot|real] [--hang down|file] [--no-file-shading] [--hard-shadows on|off] [--keep-proportions] [--no-cutscenes]
                 [--reshape | --n64-proportions 0..1] [--n64-face-stretch F] [--n64-big-head] [--no-physics]
                 [--goron-tunic <model>] [--zora-tunic <model>]   another outfit of the character for that tunic (Adult Link)
                 [--leave-out A,B] [--include C] [--no-check | --check-only] [--catalog-cache] [--entry <model in a .pak>]
                                                           build a model into a mod (a game model path swaps that character in;
                                                           a ModLoader64 .pak: its model, or --entry names one of several)
          rebuild-mod <mod folder> [romfs model path] [--keep-head]
                                                           make a mod's model build(s) again from the saved build records
          item-import <file> <item model or item name> <mod folder> [--scale s] [--rotate twist,tipUpDown,tipLeftRight]
                 [--move along,across,up] [--flip] [--no-auto-place] [--not-worn] [--keep-colours] [--nearest-bones]
                                                           a 3D file made into an item's model (exit 2: the check found problems)
          player-swap <character actor> child|adult <mod folder> [--plan] [--no-cutscenes] [--no-size] [--keep-axes] [--npc-dress] [--no-dialogue] [--no-equip-fit] [--no-hair-over-equip]
                                                           put a game character onto the player the retargeting way (her own
                                                           model + Link's bones, Link's animations retargeted); --plan only prints
          swap <target actor> <source actor> <mod folder> [--plan] [--no-cutscenes] [--no-size] [--keep-axes] [--npc-dress] [--no-dialogue] [--no-equip-fit] [--no-hair-over-equip]   (any character shows another's own model)
                                                           (--no-dialogue: a player swap leaves the mod's text as it is; by default
                                                           the English lines about Link take the character's name and pronouns)
                                                           (--no-equip-fit: the equipment keeps Link's placement; by default a
                                                           player swap fits the sword, shield and sheath to the new body)
          link-cap off|on adult|child|dark <mod folder>     takes Link's cap off (his own hair from the opening, with its physics) or puts it back on
          equip-fit <mod folder> child|adult [--plan]       fit the equipment of the mod's player swap again (replaces the
                                                           positions it keeps, hand-set ones too); writes only its model
          gear-size <mod folder> adult [--size <actor>=<percent> ...] [--fit] [--plan] [--gear-size-mode repoint|replace] [--pictures <folder>]
                                                           sizes of the equipment of the mod's player swap (--fit: the smallest
                                                           size with nothing through; --plan writes nothing)
          face-ghost-fix <mod folder> [--parts scatter,hint,eyes,softedge] [--child] [--undo]
                                                           best guess for the DLSS blur trail around Link's face: his head
                                                           set up like a swapped character's (default scatter,hint,eyes),
                                                           from the game dump, in place; --undo puts the mod back as it was
          hair-fit <mod folder> [--plan]                    lay the long hair of the mod's playable characters over the stowed
                                                           shield, sheath and sword (a mod the app didn't make as a swap, or
                                                           after its equipment was moved); writes only the player's cloth
                                                           (--no-hair-over-equip: a swap leaves the hair as the character's own)
          import-test <model file> <target romfs model> [--all] [--entry E]   read a file and show how its rig maps onto the target
          pak list <file.pak>                               the files in a ModLoader64 .pak and the models it holds
          pak extract <file.pak> <out folder> [entry]       unpack a pak (every file, or one entry)
          texture <dds|png|tga...> <mod folder> [--name N] [--plan]
                                                           make an image the game texture Tex/<name>.bntx.zs in a mod (laid
                                                           out like the game's texture of that name; --plan writes nothing)
          rebuild <romfs model path> <out.bfres.zs>        rewrite a game model through the app's writer (writer test)
          render <model file> <out.png> [--romfs-path ...] [--mod-romfs folder] [--anim archive --clip name --frame N] [--cloth] [--horse auto|adult|child|none]
                                                           textures and animations come from the mod's romfs (found from the
                                                           file's path, or --mod-romfs) first, then the game, as for export
          items swap ...                                   replace an item or weapon model (see `items` for options)
          item-swap <target item> <source item> <mod folder> [--plan] [--no-cutscenes]
                                                           an item given another item's model
          face-transplant <import file> <target romfs model> <out mod folder> [--donor <actor>] [--before <mod folder>] [--renders <folder>]
                                                           a game face fitted onto the import (test)
          expressions <made-from model> <target model> <out folder> [--clips A,B] [--no-render]
                                                           face check and blink/mouth renders for a swap
          bntx-test <png> <out.bntx.zs>                    encode a texture the way the game stores it
          voice-swap ... [--roundtrip]                     (--roundtrip: rewrite the bank unchanged, a writer test)
          toolbox <file> [--romfs path]                  open a file in Switch Toolbox (sets the romfs it uses)
          live-pose --out file.json [--seconds 20] [--model file.bfres.zs] [--inspect]
                    [--no-pictures | --pictures-only]
                                                           try pictures of the running game, then record how the installed model's joints
                                                           move (reads only; inspection mode must be on, or --inspect for this run)
          config [key value]                               show or set DataRoot, ToolboxExe, RestblTool, GameNup, GameRomfs, ModRoot, Version
                                                           (game dump: GameRomfs an extracted romfs folder; GameNup a .nup, optional)
        """;

    public static int Run(string[] argv)
    {
        var args = argv.ToList();
        var cfg = StudioConfig.Load();
        Protect(cfg, argv);
        Import.Source.BlendConverter.BlenderExe = cfg.BlenderExe;
        using var studio = new Studio(cfg);
        UnpackedCopies.Allow(() => cfg.ModLibrary);
        studio.Log += Console.WriteLine;
        try
        {
            if (args.Count == 0 || args[0] is "-h" or "--help" or "help") { Console.WriteLine(Usage); Console.WriteLine(Import.Anim.AnimCli.Usage); Console.WriteLine(Schedule.ScheduleCli.Usage); Console.WriteLine(Dialogue.DialogueCli.Usage); Console.WriteLine(Import.Anim.Hkx.HkxCli.Usage); Console.WriteLine(Games.ModesCli.Usage); Console.WriteLine(Mods.GameUpdateCli.Usage); return 0; }
            string cmd = args[0];
            args.RemoveAt(0);
            // the two required tools: every command but these needs them
            if (cmd is not ("config" or "tools") && Tools.RequiredTools.CommandLineProblem(cfg) is { } missing) { Console.Error.WriteLine(missing); return 3; }
            switch (cmd)
            {
                case "anim": return Import.Anim.AnimCli.Run(studio, args.ToArray());
                case "hkx": return Import.Anim.Hkx.HkxCli.Run(studio, args.ToArray());
                case "schedule": return Schedule.ScheduleCli.Run(studio, args.ToArray());
                case "dialogue": return Dialogue.DialogueCli.Run(studio, args.ToArray());
                case "nup": return NupCmd(args);
                case "live-pose": return LivePoseCmd(studio, args);
                case "models": return Models(studio, args);
                case "model": return Model(studio, args);
                case "mod": return ModCmd(studio, args);
                case "game-update": return Mods.GameUpdateCli.Run(studio, args.ToArray());
                case "restbl": return RestblCmd(studio, argv.Skip(1).ToArray());
                case "toolbox":
                {
                    var romfs = Opt(args, "--romfs");
                    if (romfs != null) { cfg.GameRomfs = romfs; cfg.Save(); }
                    studio.OpenInToolbox(Need(args, 0, "file"));
                    return 0;
                }
                case "config": return ConfigCmd(cfg, args);
                case "mods": return ModsCmd(studio, args);
                case "targets": return TargetsCmd(studio, args);
                case "items": return ItemsCmd(studio, args);
                case "item-import": return ItemImportCmd(studio, args);
                case "render":
                {
                    // render <model file> <out.png> [--romfs-path Model/x.bfres.zs] [--mod-romfs folder]: the model's files
                    // (textures, animations) come from the mod's romfs (found from the file's path, or --mod-romfs) first,
                    // then the game, as export reads them
                    var files = ModFilesFor(studio, args);
                    string file = files.File, png = Need(args, 1, "output png"), rp = files.RomfsPath;
                    if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed for OoT names.");
                    // a path that isn't on disk is a romfs path (e.g. Model/X.X.bfres.zs): the mod's copy, else the game's
                    var plainModel = File.Exists(file) ? studio.ReadPlain(file, rp)
                        : studio.Game.Decompress(files.Read(file) ?? throw new FileNotFoundException(file), file);
                    var model = Preview.PreviewModelLoader.Load(plainModel, Path.GetFileName(file));
                    var tex = files.Textures((d, p) => studio.Game.Decompress(d, p));
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    tex.PrefetchAsync(model.Materials.Select(m => m.Albedo).OfType<string>()).Wait();
                    Console.WriteLine($"textures: {tex.CachedCount} decoded in {sw.ElapsedMilliseconds} ms");
                    // Optional: pose it with an animation (render <file> <png> --anim Model/X.anim.bfres.zs --clip Wait --frame 10 [--source <model file>])
                    Action<Gui.ModelViewportHost>? pose = null; Preview.Pose? poseOf = null;
                    if (Opt(args, "--anim") is { } animPath)
                    {
                        string clipName = Opt(args, "--clip") ?? throw new ArgumentException("--clip needed");
                        float frame = float.Parse(Opt(args, "--frame") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
                        string? sourceFile = Opt(args, "--source");
                        var arc = Preview.Animation.AnimationArchive.Load(studio.Game.Decompress(files.Read(animPath) ?? throw new FileNotFoundException(animPath), animPath));
                        var clip = arc.FindSkeletal(clipName) ?? throw new ArgumentException($"No clip {clipName}; first few: {string.Join(", ", arc.Skeletal.Take(8).Select(c => c.Name))}");
                        var source = sourceFile != null ? Preview.PreviewModelLoader.Load(studio.ReadPlain(sourceFile, "Model/" + Path.GetFileName(sourceFile))) : null;
                        var binding = source == null ? Preview.Animation.ClipBinding.Same(clip, model) : Preview.Animation.ClipBinding.Retarget(clip, model, source);
                        var p = Preview.Pose.Bind(model);
                        if (Flag(args, "--cloth"))
                        {
                            // play from frame 0 at 30 fps with the preview cloth simulation running
                            var animated = new HashSet<int>();
                            for (int j = 0; j < binding.Bones.Count; j++) if (binding.Bones[j].TargetBone >= 0 && clip.Tracks[j].AnimatesRotation) animated.Add(binding.Bones[j].TargetBone);
                            var sim = new Preview.Animation.ClothSim(model, animated);
                            // --horse auto|adult|child|none: the horse body skirts drape over (auto: from the clip name)
                            string horse = Opt(args, "--horse") ?? "auto";
                            sim.Horse = horse == "auto" ? Preview.Animation.ClothSim.HorseFor(clipName, model) : Enum.Parse<Preview.Animation.HorseShape>(horse, ignoreCase: true);
                            if (Opt(args, "--cloth-params") is string cp)   // inertia,root,tip,gravity,damping (tuning)
                            {
                                var v = cp.Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                                sim.Inertia = v[0]; sim.RootStiffness = v[1]; sim.TipStiffness = v[2]; if (v.Length > 3) sim.Gravity = v[3]; if (v.Length > 4) sim.Damping = v[4];
                            }
                            for (int k = 0; k < 45; k++) { binding.ResetUnbound(p); clip.Sample(0, p, binding); sim.Step(p, 1f / 30f); }   // settle in the first pose
                            for (float f = 0; f <= frame; f += 1) { binding.ResetUnbound(p); clip.Sample(f, p, binding); sim.Step(p, 1f / 30f); }
                            Console.WriteLine($"cloth: {sim.Count} physics bones simulated" + (sim.Horse != Preview.Animation.HorseShape.None ? $", horse {sim.Horse} (weight {sim.HorseWeight:F2})" : ""));
                        }
                        else clip.Sample(frame, p, binding);
                        {
                            // cutscene clips move the character far from the origin: bring the pelvis back over the stage
                            int rb = new[] { "Skl_Root", "Waist", "Root" }.Select(model.Bone).FirstOrDefault(x => x >= 0, 0);
                            var off = model.World(p)[rb].Translation - model.Bones[rb].BindWorld.Translation;
                            // (riding clips also lower the rider from the saddle, ~1.8 m up, so the framing fits). Cutscene clips
                            // put Root on the scene's floor (Ganondorf's organ loft is 6.3 m up), which left the frame empty:
                            // Root comes down to the stage floor, the pelvis's own rise and fall above it is kept
                            int root = model.Bone("Root") is var r0 and >= 0 ? r0 : 0;
                            float floor = model.World(p)[root].Translation.Y - model.Bones[root].BindWorld.Translation.Y;
                            p.Translation[0] -= new System.Numerics.Vector3(off.X, Preview.Animation.ClothSim.IsRidingClip(clipName) ? off.Y : floor, off.Z);
                        }
                        Console.WriteLine($"posed with {clipName} frame {frame} ({clip.FrameCount} frames), {(source == null ? "same skeleton" : $"retargeted, match {binding.MatchScore:P0}, height ratio {binding.HeightRatio:F2}")}");
                        pose = h => h.SetPose(p); poseOf = p;
                    }
                    // --glass: the liquid-glass frame on a black stage (the live preview's look)
                    bool glass = Flag(args, "--glass");
                    Gui.RenderShot.Save(model, png, textures: Flag(args, "--untextured") ? null : tex, setup: pose == null && !glass ? null : vp =>
                    {
                        if (glass)
                        {
                            vp.GlassFrame = true; vp.GlassRadius = 18; vp.GlassWidth = 10;
                            vp.VignetteCenter = Color.FromArgb(28, 28, 28); vp.VignetteEdge = Color.Black;
                            vp.VignetteRim = Color.FromArgb(235, 214, 172, 86); vp.VignetteOutside = Color.FromArgb(30, 22, 16);
                        }
                        pose?.Invoke(new Gui.ModelViewportHost(vp));
                        // --face: a close-up of the face, seen from in front of the head however the clip turned it
                        if (Flag(args, "--face") && poseOf != null && model.Bone("Head") is var hb && hb >= 0)
                        {
                            var w = model.World(poseOf);
                            int fr = model.Bone("Face_Root") is var f0 and >= 0 ? f0 : hb;
                            var fwd = System.Numerics.Vector3.TransformNormal(System.Numerics.Vector3.UnitZ, System.Numerics.Matrix4x4.CreateFromQuaternion(System.Numerics.Quaternion.CreateFromRotationMatrix(w[hb]) * System.Numerics.Quaternion.Inverse(System.Numerics.Quaternion.CreateFromRotationMatrix(model.Bones[hb].BindWorld))));
                            vp.Camera.Target = w[fr].Translation;
                            vp.Camera.Yaw = MathF.Atan2(fwd.X, fwd.Z); vp.Camera.Pitch = 0.05f;
                            // a bigger model gets the camera further out: by its head height over Link's (1.6 m)
                            vp.Camera.Distance = float.TryParse(Opt(args, "--distance"), System.Globalization.CultureInfo.InvariantCulture, out var dist) ? dist : 0.30f * MathF.Max(1, model.Bones[hb].BindWorld.Translation.Y / 1.6f);
                            vp.GroundShadow = false;
                        }
                    });
                    Console.WriteLine($"Rendered {model.Name} ({model.Meshes.Sum(m => m.Indices.Length / 3):N0} tris, {model.Bones.Count} bones) to {png}");
                    return 0;
                }
                case "export": return ExportCmd(studio, args);
                // reduce-test <model file|romfs model path> <triangles> [--lods N] [--render prefix] [--mode balanced|proportional|error] [--borders auto|lock|simplify]
                case "reduce-test": return Import.Mesh.MeshCli.ReduceTest(studio, args);
                // budget <romfs model path> [--source-tris N]: game limits for replacing that model, plus the slider tiers
                case "budget": return Import.Mesh.MeshCli.BudgetCmd(studio, args);
                case "rebuild":
                {
                    // rebuild <romfs model path> <out.bfres.zs> [--from <file saved by another tool>]
                    // vanilla model -> BfresBuilder with its own meshes (or --from's meshes, re-laid out the vanilla way) -> game-dictionary zstd
                    string rp = Need(args, 0, "romfs model path"), outFile = Need(args, 1, "output .bfres.zs");
                    string? from = Opt(args, "--from");
                    if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed for OoT names.");
                    var plain = studio.Game.Decompress(studio.Vanilla?.Read(rp) ?? throw new FileNotFoundException(rp), rp);
                    var warn = new List<string>();
                    Import.BuildRequest req;
                    if (from != null) req = Import.Write.BfresRelayout.Request(plain, studio.ReadPlain(from, rp), rp, warn);
                    else
                    {
                        req = new Import.BuildRequest { TemplateBfres = plain, RomfsPath = rp };
                        foreach (var s in Import.Write.BfresBuilder.ReadShapes(plain)) { req.DropTemplateShapes.Add(s.Name); req.Meshes.Add(s.Mesh); req.MaterialTemplate.Add(s.Material); }
                    }
                    var built = new Import.Write.BfresBuilder().Build(req);
                    var packed = studio.Game.Compress(built.Bfres, rp);
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
                    File.WriteAllBytes(outFile, packed);
                    foreach (var w in warn.Concat(built.Warnings)) Console.WriteLine("  warning: " + w);
                    uint need = studio.Game.RequiredSize(rp, built.Bfres);
                    uint? have = studio.Game.VanillaSize(rp, studio.Version);
                    Console.WriteLine($"Wrote {outFile}: {req.Meshes.Count} shapes, {plain.Length:N0} -> {built.Bfres.Length:N0} bytes plain, {packed.Length:N0} compressed");
                    Console.WriteLine($"RESTBL: needs {need:N0}, vanilla entry {have?.ToString("N0") ?? "none"}{(have is { } h && need > h ? " -> bigger than the game's entry; the install grows it in the size table (nothing to do)" : " -> no RESTBL change needed")}");
                    return 0;
                }
                case "rebuild-mod": return RebuildMod(studio, args, Console.Out);
                case "bntx-test":
                {
                    // bntx-test <png> <out.bntx.zs>: encode BC7 sRGB + mips in the vanilla OoT layout, then decode it back and report the error
                    string png = Need(args, 0, "png"), outFile = Need(args, 1, "output .bntx.zs");
                    var (tw, th, rgba) = Import.Materials.ImageFiles.Load(png, out var imgErr) ?? throw new InvalidDataException($"Couldn't read {png}: {imgErr}");
                    string texName = Path.GetFileName(outFile).Replace(".zs", "").Replace(".bntx", "");
                    var bntx = Import.Write.BntxBuilder.Build(texName, tw, th, rgba);
                    var dec = Preview.Textures.TextureDecoder.DecodeBntx(bntx)[0];
                    double se = 0;
                    for (int i = 0; i < rgba.Length; i++) { int d = rgba[i] - dec.Rgba[i]; se += d * d; }
                    double mse = se / rgba.Length;
                    File.WriteAllBytes(outFile, outFile.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) ? studio.Game.Compress(bntx, "Tex/" + Path.GetFileName(outFile)) : bntx);
                    Console.WriteLine($"Wrote {outFile}: {tw}x{th} {dec.Format}, {bntx.Length:N0} bytes plain; round trip RMSE {Math.Sqrt(mse):F2}, PSNR {10 * Math.Log10(255.0 * 255 / Math.Max(mse, 1e-9)):F1} dB");
                    return 0;
                }
                case "import":
                {
                    // import <fbx/glb/obj/dae> <romfs model path> <mod folder> [--tris N | --tier Game-like|High|Ultra|Original] [--keep-head] [--keep-colors]
                    string file = Need(args, 0, "source model"), rp = Need(args, 1, "romfs model path, e.g. Model/Player_Adult.Player_Adult.bfres.zs"), mod = Need(args, 2, "mod folder");
                    string? tris = Opt(args, "--tris"), tier = Opt(args, "--tier"); bool keepHead = Flag(args, "--keep-head"), gameW = Flag(args, "--game-weights");
                    file = UnpackPak(Import.Outfits.ModelOf(file), Opt(args, "--entry"));   // an archive: the model in it
                    // --goron-tunic / --zora-tunic <file or archive>: another outfit of the character, shown in that tunic (Adult Link)
                    var tunics = Import.Outfits.Tunics.Select(t => (t, f: Opt(args, $"--{t.ToLowerInvariant()}-tunic"))).Where(x => x.f != null).ToDictionary(x => x.t, x => new Import.TunicLook(x.f!));
                    void Bar((double f, string step) x) { int w = 30, n = (int)Math.Round(Math.Clamp(x.f, 0, 1) * w); Console.Write($"\r[{new string('#', n)}{new string('-', w - n)}] {x.f,4:P0}  {x.step,-50}"); }
                    // a game model path (Model/X.X.bfres.zs) swaps that character's model in (made from that character);
                    // --made-from <romfs model path> (alias --origin) names the game character a file was made from: its
                    // textures, detail maps, colour parameters and transparency are carried over; --nothing = made from scratch
                    var loaded = !File.Exists(file) && file.StartsWith("Model/", StringComparison.Ordinal)
                        ? Import.Source.GameModelSource.Load(studio, file) : null;
                    bool nothing = Flag(args, "--nothing");
                    string? madeFrom = nothing ? null : Opt(args, "--made-from") ?? Opt(args, "--origin") ?? (loaded != null ? file : null);
                    // --keep-colors keeps the file's own vertex colours (normally dropped: in this game they are shading masks)
                    bool keepColors = Flag(args, "--keep-colors");
                    // --play-as-colours: an N64 play-as model's tunic parts in its mod's own colours (package.json), not the game's green / red / blue
                    bool playAsColours = Flag(args, "--play-as-colours");
                    // the fit (design): an N64 model onto the player keeps its own shape by default, scaled evenly to
                    // Link's hip height, any other file to exactly his height (--size height: its highest corner at his; --size oot:
                    // OoT's relative size; --size real: the file's own), and is
                    // written like a player swap (Link's animation sets retargeted onto its own joints; --no-cutscenes leaves
                    // the cutscene re-fit out, for a quick try). --keep-proportions asks for the own-shape fit for any file.
                    // The round-5 reshape is an option: --reshape (or --n64-proportions S, 0..1: how far the parts are
                    // reshaped toward the game character's, joints snapped to its, limbs stretched); --n64-face-stretch F
                    // allows the head to grow F (a fraction) taller than wide; --n64-big-head = an even head scale
                    Import.Rig.RigFitter.Options? fitOpt = null;
                    string? np = Opt(args, "--n64-proportions"), nf = Opt(args, "--n64-face-stretch"); bool bigHead = Flag(args, "--n64-big-head"), reshape = Flag(args, "--reshape");
                    string? sizeWord = Opt(args, "--size");
                    var size = sizeWord == null ? Import.Rig.ImportFit.NewImport : Import.Rig.ImportFit.Parse(sizeWord) ?? throw new ArgumentException($"--size {sizeWord}: say exact, hip, height, game, oot or real");
                    // --hang: a band or tail the file stores straight out hangs down, or stays as in the file (else: down where that is sure)
                    bool? hang = Opt(args, "--hang") switch { null => null, "down" => true, "file" => false, var h => throw new ArgumentException($"--hang {h}: say down or file") };
                    // --hard-shadows: a hard edge between light and shade, or never (else: where the file is from a cel-shaded game)
                    bool? hardShadows = Opt(args, "--hard-shadows") switch { null => null, "on" => true, "off" => false, var h => throw new ArgumentException($"--hard-shadows {h}: say on or off") };
                    bool keepProportions = Flag(args, "--keep-proportions"), noCutscenes = Flag(args, "--no-cutscenes");
                    if (np != null || nf != null || bigHead || reshape)
                        fitOpt = new Import.Rig.RigFitter.Options
                        {
                            MatchN64Proportions = np != null ? Math.Clamp(float.Parse(np, System.Globalization.CultureInfo.InvariantCulture), 0, 1) : Import.Rig.RigFitter.Options.DefaultN64Proportions,
                            N64FaceStretch = nf != null ? Math.Clamp(float.Parse(nf, System.Globalization.CultureInfo.InvariantCulture), 0, 1) : 0.20f,
                            ScaleN64Head = bigHead,
                        };
                    var plan = Import.ImportPipeline.Prepare(studio, loaded, file, rp, new SyncProgress<(double, string)>(Bar), madeFrom, keepColors, keepProportions: keepProportions, playAsColours: playAsColours, fitOptions: fitOpt, size: size, hang: hang, fileShading: !Flag(args, "--no-file-shading"), hardShadows: hardShadows);
                    if (plan.Hanging is { } hangs) Console.WriteLine($"  note: {Import.Rig.HangingParts.Text(hangs)} {(hangs.Hung ? "It got a natural pose." : "It stays as in the file.")} ({string.Join(", ", hangs.Rows.Select(r => r.Name))})");
                    if (plan.SizeReading is { } sr && (Import.Check.SizeFit.HeightDiffers(sr) || Import.Check.SizeFit.BuildTexts(sr, plan.TargetName).Count > 0))
                        Console.WriteLine("  note: " + string.Join(" ", Import.Check.SizeFit.HeightDiffers(sr) ? Import.Check.SizeFit.BuildTexts(sr, plan.TargetName).Prepend(Import.Check.SizeFit.HeightText(sr, plan.TargetName)) : Import.Check.SizeFit.BuildTexts(sr, plan.TargetName)));
                    foreach (var note in plan.Fitted.Notes.Where(x => x.StartsWith("N64 model reshaped", StringComparison.Ordinal) || x.StartsWith("head sized", StringComparison.Ordinal) || x.StartsWith("size:", StringComparison.Ordinal) || x.StartsWith("kept the model's own proportions", StringComparison.Ordinal))) Console.WriteLine("  " + note);
                    Console.WriteLine();
                    Console.WriteLine($"made from: {madeFrom ?? "nothing (made from scratch)"}; vertex colours: {(keepColors ? "the file's own" : "the game's masks")}");
                    foreach (var line in plan.Materials.Lines(plan.Fitted.Meshes)) Console.WriteLine("  material " + line);
                    Console.WriteLine($"source: {plan.Source.Meshes.Count} meshes, {plan.Source.TriangleCount:N0} triangles, {plan.Source.Bones.Count} bones");
                    foreach (var w in plan.Source.Warnings.Where(w => w.StartsWith(Import.Source.MissingHands.Mark, StringComparison.Ordinal))) Console.WriteLine("  " + w);
                    Console.WriteLine($"rig: {plan.Mapping.BodyCoverage:P0} of the body mapped onto {plan.TargetName}; {plan.Fitted.Warnings.Count} fit warning(s)");
                    foreach (var note in plan.Fitted.Notes.Where(x => x.Contains("UVs", StringComparison.Ordinal))) Console.WriteLine("  " + note);
                    if (plan.Face is { } face) foreach (var l in face.Lines()) Console.WriteLine(l);
                    // parts: --leave-out "A,B" leaves objects out; --include "C" puts back ones hidden in the file
                    foreach (var o in (Opt(args, "--leave-out") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) plan.LeftOut.Add(o);
                    foreach (var o in (Opt(args, "--include") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) plan.LeftOut.Remove(o);
                    foreach (var (obj, tri, hid) in plan.Parts) Console.WriteLine($"  part {(plan.LeftOut.Contains(obj) ? "[ ]" : "[x]")} {obj} ({tri:N0} triangles){(hid ? ", hidden in the file" : "")}");
                    foreach (var t in plan.Tiers) Console.WriteLine($"  tier {t.Name,-10} {t.Triangles,9:N0}  {t.Note}");
                    int n = tris != null ? int.Parse(tris) : plan.Tiers.FirstOrDefault(t => string.Equals(t.Name, tier ?? "Game-like", StringComparison.OrdinalIgnoreCase)).Triangles;
                    if (n <= 0) n = plan.Budget.RecommendedTriangles;
                    if (!gameW && Import.ImportPipeline.LooksLikeGameEdit(plan)) Console.WriteLine("note: this looks like an edit of the game's model; --game-weights copies the game's skin weights");
                    // stretch / clipping / loose parts under the target's own animations (--no-check skips, --check-only stops here)
                    bool checkOnly = Flag(args, "--check-only");
                    // the check reads the game catalog; a command-line run never builds or rewrites the catalog cache
                    // (%APPDATA%\OotModStudio\catalog_*.json, the window's) unless --catalog-cache asks for it
                    bool catalogCache = Flag(args, "--catalog-cache");
                    if (!Flag(args, "--no-check"))
                        try { ImportCheck(studio, plan, catalogCache, Console.Out); } catch (Exception ce) { Console.WriteLine($"checks skipped: {ce.Message}"); }
                    if (checkOnly) return 0;
                    var outp = Import.ImportPipeline.Build(studio, plan, n, Path.Combine(mod, "romfs"), keepHead, new SyncProgress<(double, string)>(Bar), gameW, physics: !Flag(args, "--no-physics"), cutscenes: !noCutscenes, tunics: tunics);
                    Console.WriteLine();
                    Console.WriteLine($"wrote {outp.ModelFile}  ({outp.Triangles:N0} triangles LOD0, {outp.Lods} LODs, RESTBL needs {outp.RequiredRestbl:N0})");
                    foreach (var t in outp.TextureFiles) Console.WriteLine($"  texture {t}");
                    if (outp.ClothFile != null) Console.WriteLine($"  cloth   {outp.ClothFile}");
                    foreach (var t in outp.TunicFiles) Console.WriteLine($"  tunic   {t}");
                    if (outp.AnimationFiles.Count > 0) Console.WriteLine($"  animation sets, retarget skeletons and cutscenes: {outp.AnimationFiles.Count} file(s)");
                    foreach (var nt in outp.Notes) Console.WriteLine($"  {nt}");
                    if (outp.Removed.Count > 0) Console.WriteLine($"  removed {outp.Removed.Count} leftover file(s) from the previous build (backed up)");
                    foreach (var i in outp.Issues) Console.WriteLine($"  {i}");
                    foreach (var w in outp.Warnings.Distinct().Take(20)) Console.WriteLine($"  warning: {w}");
                    return 0;
                }
                case "pak": return PakCmd(args);
                case "texture":
                {
                    // texture <image> <mod folder> [--name N] [--plan]: an image (DDS, PNG...) as the game texture of its name
                    string? texName = Opt(args, "--name"); bool plan = Flag(args, "--plan");
                    string img = Need(args, 0, "image file (.dds, .png, .tga...)"), modDir = Need(args, 1, "mod folder");
                    var vanilla = studio.Vanilla;
                    var built = Import.Source.TextureFileImport.Build(img, texName,
                        vanilla == null ? null : rp => vanilla.Read(rp) is { } raw ? studio.Game.Decompress(raw, rp) : null);
                    Console.WriteLine($"{built.RomfsPath}: {built.Width}x{built.Height}, BC7 {(built.Srgb ? "sRGB" : "linear")}{(built.GameFormat != null ? $" (the game's is {built.GameFormat})" : vanilla == null ? " (no game dump to compare with)" : "")}");
                    foreach (var nt in built.Notes) Console.WriteLine("  " + nt);
                    if (plan) return 0;
                    Mods.ModWrite written;
                    using (var writing = Mods.ModWrites.Open(studio, Mods.ModWrites.For(studio, modDir), "the texture"))
                    {
                        written = writing.Write(built.RomfsPath, built.Plain);
                        writing.Commit();
                    }
                    Console.WriteLine($"wrote {written.File}{(written.Backup != null ? $" (previous copy backed up to {written.Backup})" : "")}");
                    return 0;
                }
                case "import-test":
                {
                    // import-test <model file> <target romfs model path> [--all]: read an FBX/glTF/GLB/OBJ/DAE, map its armature
                    // onto the game character's skeleton and fit it; prints the importer summary, mapping table, coverage, warnings
                    string file = Need(args, 0, "model file (.fbx/.gltf/.glb/.obj/.dae)");
                    string rp = Need(args, 1, "target romfs model path, e.g. Model/Npc_Hylia_WC_Malon_Child.Npc_Hylia_WC_Malon_Child.bfres.zs");
                    bool all = Flag(args, "--all");
                    file = UnpackPak(file, Opt(args, "--entry"));
                    if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed for OoT names.");
                    var src = Import.Source.ModelImporter.Load(file, new SyncProgress<(double frac, string step)>(p => Console.Error.Write($"\r  {p.frac,4:P0} {p.step,-50}")));
                    Console.Error.WriteLine();
                    Console.WriteLine(Import.Source.ModelImporter.Describe(src));
                    foreach (var w in src.Warnings) Console.WriteLine("  warning: " + w);
                    var targetPlain = File.Exists(rp) ? studio.ReadPlain(rp, "Model/" + Path.GetFileName(rp))
                        : studio.Game.Decompress(studio.Vanilla?.Read(rp) ?? throw new FileNotFoundException(rp), rp);
                    var target = Preview.PreviewModelLoader.Load(targetPlain, Path.GetFileName(rp));
                    var map = Import.Rig.BoneMapper.Map(src, target);
                    Console.WriteLine($"\nMapping onto {target.Name} ({target.Bones.Count} bones):");
                    Console.Write(Import.Rig.BoneMapper.Describe(map, all));
                    var fit = Import.Rig.RigFitter.Fit(src, map, target, Preview.Export.GltfExporter.ModelName(rp));
                    Console.WriteLine($"\nFitted: scale {fit.Scale:0.###}, {fit.Meshes.Count} meshes, {fit.Meshes.Sum(m => m.TriangleCount):N0} triangles");
                    foreach (var n in fit.Notes) Console.WriteLine("  " + n);
                    foreach (var w in fit.Warnings) Console.WriteLine("  warning: " + w);
                    return 0;
                }
                case "player-swap": return Import.Swap.SwapCli.RunPlayer(studio, args);
                case "swap": return Import.Swap.SwapCli.Run(studio, args);
                case "equip-fit": return Import.Swap.SwapCli.RunEquipFit(studio, args);
                case "gear-size": return Import.Swap.GearSizeCli.Run(studio, args);
                case "link-cap": return Import.Swap.LinkCapCli.Run(studio, args);
                case "hair-fit": return Import.Swap.SwapCli.RunHairFit(studio, args);
                case "face-ghost-fix":
                {
                    // best guess for the DLSS blur trail around Link's face (Import/Swap/FaceGhostFix.cs), written into the
                    // mod from the game dump; --undo puts back exactly what the mod had
                    string modDir = Need(args, 0, "mod folder");
                    bool child = args.Remove("--child"), undo = args.Remove("--undo");
                    var parts = Import.Swap.FaceGhostParts.Default;
                    int pi = args.IndexOf("--parts");
                    if (pi >= 0) { parts = Import.Swap.FaceGhostFix.Parse(Need(args, pi + 1, "parts")); args.RemoveRange(pi, 2); }
                    var into = ModWrites.For(studio, modDir);
                    using var session = ModWrites.Open(studio, into, undo ? "removing the face ghosting fix" : "the face ghosting fix");
                    Import.Swap.FaceGhostResult fix;
                    try { fix = undo ? Import.Swap.FaceGhostFix.Remove(studio, session) : Import.Swap.FaceGhostFix.Apply(studio, session, child, parts); }
                    catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException) { session.Fail(); Console.Error.WriteLine(e.Message); return 1; }
                    session.Commit();
                    if (!undo) Console.WriteLine($"{Import.Swap.FaceGhostFix.Title} ({(child ? "child" : "adult")} Link): {Import.Swap.FaceGhostFix.Words(parts)}. A best guess: if it makes no difference, remove it (--undo).");
                    foreach (var c in fix.Changes) Console.WriteLine("  " + c);
                    foreach (var l in fix.Said) Console.WriteLine(l);
                    foreach (var r in fix.Refused) Console.Error.WriteLine("refused: " + r);
                    foreach (var w in fix.Written) Console.WriteLine($"  {(File.Exists(w.File) ? "wrote" : "removed")} {w.RomfsPath}{(w.Backup != null ? " (previous copy backed up)" : "")}");
                    return fix.Refused.Count > 0 && fix.Written.Count == 0 ? 1 : 0;
                }
                case "item-swap": return Import.Swap.ItemSwapCli.Run(studio, args);
                case "tools": return Tools.ToolsCli.Run(studio, args.ToArray());
                case "export-playable": return Import.Swap.StandaloneExportCli.Run(studio, args);
                case "voice-swap":
                {
                    // voice-swap <source character id> <Player_Child|Player_Adult> <mod folder> [--lang USen] [--plan] [--remove]
                    // Link's voice cues <- the closest clips from the character's NPC voice bank (written into <mod>/romfs)
                    // bars-test: voice-swap --roundtrip <romfs bars path>... rebuilds banks and compares byte for byte
                    if (Flag(args, "--roundtrip"))
                    {
                        int bad = 0;
                        foreach (var bp in args)
                        {
                            var plainBars = studio.Game.Decompress(studio.Vanilla?.Read(bp) ?? throw new FileNotFoundException(bp), bp);
                            var parsed = Sound.BarsFile.Parse(plainBars);
                            var again = parsed.Write();
                            bool same = again.AsSpan().SequenceEqual(plainBars);
                            if (!same) bad++;
                            Console.WriteLine($"{bp}: {parsed.Entries.Count} entries, {plainBars.Length:N0} bytes -> {again.Length:N0} rebuilt, {(same ? "byte-identical" : "DIFFERENT")}");
                        }
                        return bad == 0 ? 0 : 1;
                    }
                    string lang = Opt(args, "--lang") ?? Sound.VoiceSwap.DefaultLanguage;
                    bool planOnly = Flag(args, "--plan"), remove = Flag(args, "--remove");
                    string srcId = Need(args, 0, "source character id, e.g. Npc_Hylia_WC_Malon_Child"), tgt = Need(args, 1, "Player_Child or Player_Adult");
                    string modDir = Need(args, 2, "mod folder");
                    string modRomfs = Path.Combine(modDir, "romfs");
                    // the voice files are written inside a write session (review 3, card 1)
                    using var writing = Mods.ModWrites.Open(studio, Mods.ModWrites.For(studio, modDir), remove ? "the voice revert" : "the voice swap");
                    if (remove)
                    {
                        var gone = Sound.VoiceSwap.Revert(studio, modRomfs, tgt);
                        writing.Commit();
                        Console.WriteLine($"removed {gone.Count} voice file(s) (backed up): {string.Join(", ", gone)}");
                        return 0;
                    }
                    var bank = Sound.VoiceSwap.VoiceBankFor(studio, srcId, lang);
                    Console.WriteLine(bank == null ? $"no voice bank for {srcId}" : $"voice bank: {bank.BankPath} ({bank.How})");
                    var vplan = Sound.VoiceSwap.Plan(studio, srcId, tgt, lang);
                    if (planOnly) { Console.Write(vplan.Table()); Console.WriteLine(vplan.Summary()); return 0; }
                    var res = Sound.VoiceSwap.Apply(studio, vplan, modRomfs);
                    writing.Commit();
                    Console.WriteLine(vplan.Summary());
                    Console.WriteLine($"wrote {res.Written.Count} file(s) into {modRomfs} ({vplan.BarsPath} {res.BarsSize:N0} bytes plain, {res.Written.Count - 1} stream file(s))");
                    if (res.Removed.Count > 0) Console.WriteLine($"  removed {res.Removed.Count} file(s) of the previous voice swap (backed up)");
                    var problems = Sound.VoiceSwap.Check(studio, vplan, modRomfs);
                    Console.WriteLine(problems.Count == 0 ? "check: all Link cues present, replaced BWAVs equal the sources, stream CRCs match" : "check FAILED:\n  " + string.Join("\n  ", problems));
                    return problems.Count == 0 ? 0 : 1;
                }
                // expressions <made-from model> <target model> <out folder> [--clips A,B] [--no-render]: face check of a
                // swap (face bones mapped/dropped, rest offsets, how far her eyes/mouth slide under the target's face
                // clips) before and after FaceFix, plus close-up renders (target, as built, fixed, eyes frozen)
                case "expressions": return Import.Face.FaceCli.Expressions(studio, args);
                // face-transplant <import file> <target romfs model> <out mod folder> [--donor <actor>]: a game face fitted onto the import (test)
                case "face-transplant": return Import.Face.FaceTransplantCli.Run(studio, args);
                // game modes (N64 OoT/MM, 3DS OoT3D/MM3D): see Games.ModesCli for the sub-commands
                case "modes":
                case "export-zobj":
                case "export-otr":
                case "export-o2r":
                case "check-zobj":
                case "check-otr":
                case "ctr":
                case "mode-mods":
                    return Games.ModesCli.Run(cmd, studio, args);
                default: Console.Error.WriteLine("Unknown command " + cmd + "\n\n" + Usage); return 1;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return 1;
        }
    }

    /// The try-out on a real game: pictures of its window, then its movement.
    static int LivePoseCmd(Studio studio, List<string> a)
    {
        int seconds = int.TryParse(Opt(a, "--seconds"), out var given) && given > 0 ? given : 20;
        string outFile = Opt(a, "--out") ?? throw new ArgumentException("Missing --out <file.json>");
        string? model = Opt(a, "--model");
        bool inspect = a.Remove("--inspect"), noPictures = a.Remove("--no-pictures"), picturesOnly = a.Remove("--pictures-only");
        if (noPictures && picturesOnly) throw new ArgumentException("Choose --no-pictures or --pictures-only, not both.");
        // the program has no console of its own, and with its output piped none was borrowed: Ctrl+C needs one
        AttachConsole(-1);
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler halt = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += halt;
        using var capture = new Gameplay.GameWindowCapture();
        try
        {
            return Gameplay.LivePoseCommand.Run(studio.Config, new(outFile, TimeSpan.FromSeconds(seconds), model, inspect, noPictures, picturesOnly), new Gameplay.SystemGameProcesses(), capture,
                files => Gameplay.PoseSkeleton.Load(studio, files), game => Gameplay.ProcessMemory.Open(game), () => StudioConfig.Load().InspectionMode,
                Console.WriteLine, stop.Token);
        }
        finally { Console.CancelKeyPress -= halt; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    /// Settings a command must leave as they are: <c>live-pose</c> is run from a new build beside the installed app, whose
    /// file it never rewrites.
    internal static void Protect(StudioConfig cfg, string[] argv)
    {
        if (argv.Length > 0 && argv[0] == "live-pose") cfg.NoSave = true;
    }

    static string Need(List<string> a, int i, string what) => i < a.Count ? a[i] : throw new ArgumentException("Missing " + what);

    static string? Opt(List<string> a, string name)
    {
        int i = a.IndexOf(name);
        if (i < 0) return null;
        if (i + 1 >= a.Count) throw new ArgumentException(name + " needs a value");
        var v = a[i + 1];
        a.RemoveRange(i, 2);
        return v;
    }

    static bool Flag(List<string> a, string name) => a.Remove(name);

    /// A ModLoader64 .pak given as a model: the .zobj inside it (<paramref name="entry"/>, else the only or first one),
    /// unpacked; any other file as it is.
    static string UnpackPak(string file, string? entry)
    {
        if (!Import.Source.N64.Ml64Pak.IsPak(file)) return file;
        string zobj = Import.Source.N64.Ml64Pak.ExtractModel(file, entry, out var note);
        Console.WriteLine($"from {Path.GetFileName(file)}: {Path.GetFileName(zobj)}");
        if (note != null) Console.WriteLine($"note: {note} (--entry picks one)");
        return zobj;
    }

    // ---------------------------------------------------------------- ModLoader64 .pak
    static int PakCmd(List<string> a)
    {
        string sub = Need(a, 0, "list | extract"), file = Need(a, 1, ".pak file");
        var pak = Import.Source.N64.Ml64Pak.Open(file);
        switch (sub)
        {
            case "list":
                foreach (var e in pak.Entries) Console.WriteLine($"  {(e.Compressed ? "zlib" : "    ")} {e.End - e.Start,10:N0}  {e.Path}");
                Console.WriteLine($"{pak.Entries.Count} files{(pak.Duplicates > 0 ? $" ({pak.Duplicates} are earlier copies of a path packed again; ModLoader64 keeps the last)" : "")}; {pak.Models.Count} model(s):");
                foreach (var m in pak.Models) Console.WriteLine("  " + pak.Describe(m));
                return 0;
            case "extract":
            {
                string outDir = Need(a, 2, "output folder");
                string? one = a.Count > 3 ? a[3] : null;
                if (one != null)
                {
                    var e = pak.FindModel(one) ?? pak.Files.FirstOrDefault(x => x.Path.Equals(one, StringComparison.OrdinalIgnoreCase) || x.Inner.Equals(one, StringComparison.OrdinalIgnoreCase))
                        ?? throw new ArgumentException($"{Path.GetFileName(file)} has no file {one}");
                    Console.WriteLine(pak.Extract(e, outDir));
                    return 0;
                }
                foreach (var e in pak.Files)
                {
                    string dest = Path.GetFullPath(Path.Combine(outDir, e.Path.Replace('/', Path.DirectorySeparatorChar)));
                    if (!dest.StartsWith(Path.GetFullPath(outDir), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"{e.Path} points outside the output folder");
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.WriteAllBytes(dest, pak.Read(e));
                }
                Console.WriteLine($"unpacked {pak.Files.Count} files into {outDir}");
                return 0;
            }
            default: throw new ArgumentException("usage: pak list <file.pak> | pak extract <file.pak> <out folder> [entry]");
        }
    }

    static int ParseVersion(string s) => int.TryParse(s.Replace(".", ""), out var v) ? v : throw new ArgumentException("A version looks like 1.1.1 or 111");

    // ---------------------------------------------------------------- NUP
    static int NupCmd(List<string> a)
    {
        string sub = Need(a, 0, "nup subcommand");
        a.RemoveAt(0);
        int? pkg = Opt(a, "--package") is { } p ? int.Parse(p) : null;
        string? subtree = Opt(a, "--subtree");
        bool deep = Flag(a, "--deep");
        using var r = new NupReader(Need(a, 0, "NUP file"));
        switch (sub)
        {
            case "info":
                Console.WriteLine($"{r.FilePath}\n  NUP header v{r.Super.HeaderVersion}, uuid {r.Super.FormattedUuid}, {NupService.FormatBytes(r.Super.FileSize)}, " +
                                  $"{r.Dirs.Count:N0} dirs, {r.Files.Count:N0} files, TOC SHA-256 OK");
                foreach (var d in NupService.Describe(r))
                    Console.WriteLine($"  [{d.Package.Index}] {d.Package.KindName,-12} {d.Package.TitleIdHex} v{d.Package.VersionStr} ({d.DisplayVersion ?? "?"})  " +
                                      $"{d.Title ?? "?"} / {d.Publisher ?? "?"}  {d.FileCount:N0} files, {NupService.FormatBytes(d.UncompressedBytes)} " +
                                      $"({NupService.FormatBytes(d.StoredBytes)} stored)  exefs:{d.Package.HasExeFs} romfs:{d.Package.HasRomFs}" +
                                      (d.BuildId != null ? $"  build {d.BuildId}" : ""));
                return 0;
            case "ls":
            {
                var pk = r.Packages[a.Count > 1 && int.TryParse(a[1], out var pi) ? pi : 0];
                string path = a.Count > 2 ? a[2] : a.Count > 1 && !int.TryParse(a[1], out _) ? a[1] : "";
                uint dir = r.ResolveDir(pk.RootDir, path) ?? throw new DirectoryNotFoundException(path);
                foreach (var c in r.GetChildren(dir))
                    Console.WriteLine(c.IsDir ? $"  {c.Name}/  ({r.Dirs[c.Index].ChildCount} entries)"
                                              : $"  {c.Name}  {NupService.FormatBytes(r.Files[c.Index].Size)} [{r.Files[c.Index].CodecName}]");
                return 0;
            }
            case "search":
                foreach (var (i, path) in NupService.Search(r, Need(a, 1, "search text")))
                    Console.WriteLine($"  #{i} {path}  {NupService.FormatBytes(r.Files[i].Size)}");
                return 0;
            case "extract":
            {
                string dest = a.Count > 1 ? a[1] : NupService.DefaultExtractDir(r);
                string mode = subtree != null ? "subtree" : pkg != null ? "package" : "all";
                NupService.Extract(r, dest, mode, pkg ?? 0, subtree, new SyncProgress<NupProgress>(x => Console.Error.Write($"\r  {x.Done:N0}/{x.Total:N0} {NupService.FormatBytes(x.Bytes)}      ")));
                Console.Error.WriteLine();
                Console.WriteLine("Extracted to " + dest);
                return 0;
            }
            case "verify":
            {
                var problems = NupService.Verify(r, deep, new SyncProgress<NupProgress>(x => Console.Error.Write($"\r  {x.Done:N0}/{x.Total:N0}      ")));
                if (deep) Console.Error.WriteLine();
                foreach (var pr in problems) Console.WriteLine("  " + pr);
                Console.WriteLine(problems.Count == 0 ? (deep ? $"All {r.Files.Count:N0} files match their SHA-256." : "TOC is intact (use --deep to hash every file).") : $"{problems.Count} problems.");
                return problems.Count == 0 ? 0 : 2;
            }
            default: throw new ArgumentException("Unknown nup subcommand " + sub);
        }
    }

    // ---------------------------------------------------------------- Models
    public static IModelSource OpenSource(string path) =>
        File.Exists(path) && path.EndsWith(".nup", StringComparison.OrdinalIgnoreCase) ? new NupSource(path) :
        RomfsDump.At(path) != null ? new NupSource(NupReader.OfFolders([RomfsListing.Of(path)]), modelsOnly: true) :
        Directory.Exists(path) ? new FolderSource(path) : throw new FileNotFoundException("No folder or .nup at " + path);

    static int Models(Studio studio, List<string> a)
    {
        string? filter = Opt(a, "--filter");
        string? csv = Opt(a, "--csv");
        int? ver = Opt(a, "--version") is { } v ? ParseVersion(v) : null;
        bool check = Flag(a, "--check") || csv != null;
        var src = OpenSource(Need(a, 0, "folder or .nup"));
        try
        {
            if (src is FolderSource { LayoutWarning: { } w }) Console.Error.WriteLine("note: " + w);
            var entries = src.Entries.Where(e => filter == null || e.RomfsPath.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!check)
            {
                foreach (var g in entries.GroupBy(e => e.Kind)) Console.WriteLine($"{g.Key}: {g.Count():N0}");
                foreach (var g in entries.GroupBy(e => e.Category).OrderByDescending(g => g.Count())) Console.WriteLine($"  {g.Key,-14} {g.Count(),6:N0}");
                Console.WriteLine($"{entries.Count:N0} files, {NupService.FormatBytes((ulong)entries.Sum(e => e.StoredSize))} stored");
                return 0;
            }
            var game = studio.Game;
            int version = ver ?? studio.Version;
            var reports = ModelAnalyzer.AnalyzeAll(entries, game, version, new SyncProgress<(int, int)>(x => { if (x.Item1 % 100 == 0 || x.Item1 == x.Item2) Console.Error.Write($"\r  {x.Item1:N0}/{x.Item2:N0}"); }));
            Console.Error.WriteLine();
            var sb = new StringBuilder("path,kind,codec,stored,plain,dict,bfres_version,external_strings,meshcodec_resave,models,shapes,materials,bones,vertex_buffers,skeletal_anims,material_anims,bone_vis_anims,shape_anims,external_files,state,vanilla_restbl,required_restbl,needs_restbl,error\n");
            foreach (var r in reports)
            {
                var b = r.Bfres;
                sb.AppendLine(string.Join(",", Csv(r.Entry.RomfsPath), r.Entry.Kind, r.Entry.Codec, r.Entry.StoredSize, r.PlainSize, r.DictionaryId,
                    b?.Version, b?.UsesExternalStrings, b?.MeshCodecResave, b?.Models, b?.Shapes, b?.Materials, b?.Bones, b?.VertexBuffers,
                    b?.SkeletalAnims, b?.MaterialAnims, b?.BoneVisibilityAnims, b?.ShapeAnims, b?.ExternalFiles,
                    r.State, r.VanillaRestbl, r.RequiredRestbl, r.NeedsRestbl, Csv(r.Error)));
            }
            if (csv != null) { File.WriteAllText(csv, sb.ToString()); Console.WriteLine("Wrote " + csv); }
            Console.WriteLine($"{reports.Count:N0} files checked against {game.Game.Name} {GameData.VersionName(version)}");
            foreach (var g in reports.GroupBy(r => r.Error != null ? "unreadable" : r.State?.ToString() ?? "?")) Console.WriteLine($"  {g.Key,-10} {g.Count(),6:N0}");
            var bf = reports.Where(r => r.Bfres != null).Select(r => r.Bfres!).ToList();
            Console.WriteLine($"  BFRES: {bf.Count:N0} (versions {string.Join("/", bf.Select(x => x.Version).Distinct())}), {bf.Count(x => x.UsesExternalStrings):N0} use the external string table, " +
                              $"{bf.Sum(x => x.Models):N0} models, {bf.Sum(x => x.Shapes):N0} shapes, {bf.Sum(x => x.Materials):N0} materials, {bf.Sum(x => x.Bones):N0} bones, " +
                              $"{bf.Sum(x => x.SkeletalAnims):N0} skeletal / {bf.Sum(x => x.MaterialAnims):N0} material / {bf.Sum(x => x.BoneVisibilityAnims):N0} visibility anims");
            Console.WriteLine($"  Mesh-codec (.mc) files: {reports.Count(r => r.MeshCodec != null)}; Toolbox mesh-codec resaves: {bf.Count(x => x.MeshCodecResave)}");
            foreach (var r in reports.Where(r => r.State == VanillaState.Modified || r.State == VanillaState.New || r.NeedsRestbl || r.Error != null).Take(50))
                Console.WriteLine($"  {r.State,-8} {r.Entry.RomfsPath}  restbl {r.VanillaRestbl?.ToString("N0") ?? "-"} -> needs {r.RequiredRestbl?.ToString("N0") ?? "-"}{(r.NeedsRestbl ? "  (grow)" : "")}{(r.Error != null ? "  " + r.Error : "")}");
            return 0;
        }
        finally { (src as IDisposable)?.Dispose(); }
    }

    static string Csv(string? s) => s == null ? "" : s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    static int Model(Studio studio, List<string> a)
    {
        string file = Path.GetFullPath(Need(a, 0, "file"));
        var src = new FolderSource(Path.GetDirectoryName(file)!);
        var e = src.Entries.FirstOrDefault(x => x.DiskPath!.Equals(file, StringComparison.OrdinalIgnoreCase)) ?? throw new FileNotFoundException(file);
        var r = ModelAnalyzer.Analyze(e, studio.HasGame ? studio.Game : null, studio.HasGame ? studio.Version : 0);
        Console.WriteLine($"{e.RomfsPath}\n  actor {e.Actor}, part {e.Part}, kind {e.Kind}, codec {e.Codec} (dictionary id {r.DictionaryId}), {e.StoredSize:N0} -> {r.PlainSize:N0} bytes");
        if (r.Error != null) Console.WriteLine("  error: " + r.Error);
        if (r.Bfres is { } b)
        {
            Console.WriteLine($"  BFRES {b.Version}  name {b.Name ?? "(in external string table)"}  external flags [{b.External}]{(b.MeshCodecResave ? "  saved by Toolbox mesh codec" : "")}");
            Console.WriteLine($"  {b.Models} models, {b.Shapes} shapes, {b.Materials} materials, {b.Bones} bones, {b.VertexBuffers} vertex buffers");
            Console.WriteLine($"  anims: {b.SkeletalAnims} skeletal, {b.MaterialAnims} material, {b.BoneVisibilityAnims} bone visibility, {b.ShapeAnims} shape, {b.SceneAnims} scene; {b.ExternalFiles} embedded files");
            foreach (var m in b.ModelList) Console.WriteLine($"    model {m.Name ?? "?"}: {m.Shapes} shapes, {m.Materials} materials, {m.Bones} bones");
        }
        if (r.MeshCodec is { } mc)
            Console.WriteLine($"  MCPK {(mc.ToolboxVariant ? "(Switch Toolbox variant)" : $"v{mc.Version:X8}: FMSH {mc.FmshSize:N0} bytes ({mc.FmshStored:N0} stored), decoded {mc.DecodedSize:N0}, payload {mc.PayloadSize:N0}, flags 0x{mc.Flags:X}")}");
        if (r.State != null) Console.WriteLine($"  {r.State} vs {GameData.VersionName(studio.Version)}; RESTBL vanilla {r.VanillaRestbl?.ToString("N0") ?? "none"}, needs {r.RequiredRestbl?.ToString("N0") ?? "not tracked"}{(r.NeedsRestbl ? " -> table must grow" : "")}");
        return 0;
    }

    // ---------------------------------------------------------------- Mod
    static int ModCmd(Studio studio, List<string> a)
    {
        string sub = Need(a, 0, "mod subcommand");
        a.RemoveAt(0);
        int? ver = Opt(a, "--version") is { } v ? ParseVersion(v) : null;
        var mod = new ModWorkspace(Need(a, 0, "mod folder"));
        switch (sub)
        {
            case "add":
            {
                var src = OpenSource(Need(a, 1, "source"));
                try
                {
                    var filters = a.Skip(2).ToArray();
                    if (filters.Length == 0) throw new ArgumentException("Give at least one name filter, e.g. Npc_Hylia_WC_Malon_Child");
                    var pick = src.Entries.Where(e => filters.Any(f => e.FileName.Contains(f, StringComparison.OrdinalIgnoreCase))).ToList();
                    foreach (var f in mod.Add(pick)) Console.WriteLine("  + " + f);
                    Console.WriteLine($"{pick.Count} matching files (existing files in the mod were kept).");
                }
                finally { (src as IDisposable)?.Dispose(); }
                return 0;
            }
            case "install":
            {
                // a Switch Toolbox model is repaired on the way in (Mods.ToolboxRepair): its line is printed
                var said = new List<string>();
                if (studio.HasGame) studio.EnsureExternalStrings();
                Console.WriteLine("Installed " + mod.Install(Need(a, 1, "file"), studio.HasGame ? studio.Game : null, studio.Vanilla, said));
                foreach (var line in said) Console.WriteLine("  " + line);
                return 0;
            }
            case "recompress":
            {
                var res = mod.RecompressWithGameDictionary(studio.Game);
                foreach (var (f, b, af) in res) Console.WriteLine($"  {f}: {b:N0} -> {af:N0}");
                Console.WriteLine($"{res.Count} files recompressed.");
                return 0;
            }
            case "status":
            {
                var src = new FolderSource(mod.Romfs);
                var reports = ModelAnalyzer.AnalyzeAll(src.Entries, studio.Game, ver ?? studio.Version);
                foreach (var r in reports)
                    Console.WriteLine($"  {r.State?.ToString() ?? "?",-8} {r.Entry.RomfsPath}  dict {r.DictionaryId}  restbl {r.VanillaRestbl?.ToString("N0") ?? "-"} -> {r.RequiredRestbl?.ToString("N0") ?? "-"}{(r.NeedsRestbl ? " (grow)" : "")}{(r.Error != null ? "  " + r.Error : "")}");
                var preview = mod.BuildRestbl(studio.Game, ver, write: false);
                Console.WriteLine(Studio.Describe(preview));
                foreach (var w in preview.Warnings) Console.WriteLine("  warning: " + w);
                return 0;
            }
            default: throw new ArgumentException("Unknown mod subcommand " + sub);
        }
    }

    // ---------------------------------------------------------------- RESTBL (same behaviour as restbl.exe)
    static int RestblCmd(Studio studio, string[] argv)
    {
        var rest = argv.ToList();
        if (rest.Count > 0 && rest[0] == "import")
            throw new ArgumentException("restbl import isn't part of the studio: use the RESTBL Calculator's own restbl.exe. A new game version is read in with Settings > Game update.");
        bool dry = rest.Remove("--dry-run");
        string? gameId = Opt(rest, "--game");
        int? ver = Opt(rest, "--version") is { } vs ? ParseVersion(vs) : null;
        string target = Need(rest, 0, "mod or folder of mods");
        gameId ??= Game.Detect(target) ?? "oot";
        if (gameId != Oot.OotId) throw new ArgumentException($"{gameId} isn't Ocarina of Time: use the RESTBL Calculator's own restbl.exe for other games.");
        var data = studio.Game;
        var mods = data.Game.FindMods(target);
        foreach (var m in data.Generator.GenerateAll(mods, ver, !dry))
        {
            string rel = Path.GetRelativePath(target, m.Mod);
            if (m.Error != null) { Console.Error.WriteLine($"{rel}: failed: {m.Error}"); continue; }
            if (m.Skipped != null) { Console.WriteLine($"{rel}: skipped: {m.Skipped}"); continue; }
            if (mods.Count == 1)
                foreach (var e in m.Result!.Entries)
                    Console.WriteLine($"{(e.Removed ? "-" : e.Added ? "+" : e.Grown ? "^" : "=")} {e.Name}  {e.Vanilla?.ToString() ?? "-"} -> {(e.Removed ? "-" : e.Size.ToString())}");
            foreach (var w in m.Result!.Warnings) Console.Error.WriteLine($"{rel}: warning: {w}");
            Console.WriteLine($"{rel}: {Studio.Describe(m.Result)}");
        }
        return 0;
    }

    // ---------------------------------------------------------------- Mod manager
    internal static int ModsCmd(Studio studio, List<string> a)
    {
        string sub = a.Count > 0 ? a[0] : "list";
        if (a.Count > 0) a.RemoveAt(0);
        var lib = studio.Library;
        switch (sub)
        {
            case "list":
                Console.WriteLine($"Library: {lib.Root}");
                for (int i = 0; i < lib.Mods.Count; i++)
                {
                    var m = lib.Mods[i];
                    Console.WriteLine($"  {i + 1,2}. [{(m.Enabled ? "on " : "off")}] {m.Name}  ({m.Files().Count} files){(m.Info.Author != null ? " by " + m.Info.Author : "")}");
                }
                foreach (var t in studio.Config.Targets) Console.WriteLine($"  target [{(t.Enabled ? "on " : "off")}] {t}");
                return 0;
            case "inspect":
            case "import":
            {
                // mods inspect <folder|zip|7z|rar>             check a package against the game and the library
                // mods import  <...> [--name N] [--option X] [--no-fix]   import it, applying the fixes found
                string? name = Opt(a, "--name"), option = Opt(a, "--option"); bool noFix = Flag(a, "--no-fix");
                if (studio.HasGame) studio.EnsureExternalStrings();   // the clip check reads the game's models by name
                using var pkg = Mods.ModInspector.Open(Need(a, 0, "folder, .zip, .7z or .rar"));
                foreach (var f in pkg.Findings) Console.WriteLine($"[{f.LevelText}] {f.Text}");
                if (pkg.Variants.Count == 0) return 1;
                var pick = option != null ? pkg.Variants.FirstOrDefault(v => v.Name.Equals(option, StringComparison.OrdinalIgnoreCase)) : null;
                if (option != null && pick == null)
                    throw new ArgumentException($"No option named '{option}'. Options: {string.Join(", ", pkg.Variants.Select(v => v.Name))}");
                foreach (var v in pick != null ? [pick] : sub == "import" ? [pkg.Variants[0]] : pkg.Variants)
                {
                    Console.WriteLine($"\n== {v.Name}: {v.Files.Count} file(s) from {v.RomfsDir}");
                    var findings = Mods.ModInspector.Check(studio, v);
                    foreach (var f in findings) Console.WriteLine($"  [{f.LevelText}] {(f.File != null ? f.File + ": " : "")}{f.Text}{(f.Fix != null ? $"  (fix: {f.Fix})" : "")}");
                    if (sub != "import") continue;
                    var (m, notes) = Mods.ModInspector.Import(studio, pkg, v, name ?? (pkg.Variants.Count > 1 ? $"{pkg.SuggestedName} - {v.Name}" : pkg.SuggestedName), noFix ? [] : findings);
                    Console.WriteLine($"Imported '{m.Name}' into {m.Folder} (switched off)");
                    foreach (var n in notes) Console.WriteLine("  " + n);
                }
                return 0;
            }
            case "new": Console.WriteLine("Created " + lib.Create(Need(a, 0, "name")).Folder); return 0;
            case "on":
            case "off":
                // through the list's one rule (ModLibrary.Save): an open window's list is read again and kept, not written over
                lib.SetEnabled(a, sub == "on");
                return Deploy(studio);
            case "order":
                lib.Move(lib.Get(Need(a, 0, "name")), int.Parse(Need(a, 1, "position")) - 1);
                return Deploy(studio);
            case "clashes":
            {
                var plan = studio.PlanDeploy();
                PrintPlan(plan);
                return 0;
            }
            case "deploy": return Deploy(studio);
            case "export": Console.WriteLine("Wrote " + lib.Export(lib.Get(Need(a, 0, "name")), Need(a, 1, "zip path"))); return 0;
            case "remove":
            {
                bool noInstall = Flag(a, "--no-install");
                if (a.Count == 0) throw new ArgumentException("mods remove needs the name of at least one mod (mods list shows them)");
                return RemoveMods(studio, a, install: !noInstall, Console.Out);
            }
            default: throw new ArgumentException("Unknown mods subcommand " + sub);
        }
    }

    /// rebuild-mod &lt;mod folder&gt; [romfs model path] [--keep-head]: makes a mod's model build(s) again from the saved
    /// build records, exactly as the Mods tab's Rebuild does (<see cref="Import.RebuildRoute"/>): an import through the
    /// importer from the mod's source copy, a swap through the swap (a swap's record used to be handed to
    /// the importer). Each build is written inside a write session for the mod.
    internal static int RebuildMod(Studio studio, List<string> args, TextWriter said)
    {
        string mod = Path.GetFullPath(Need(args, 0, "mod folder"));
        string? only = args.Count > 1 && !args[1].StartsWith("--") ? args[1] : null;
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed for OoT names.");
        var records = Import.BuildRecords.ForMod(mod).Where(kv => kv.Key.StartsWith("Model/", StringComparison.Ordinal) && kv.Value.Build != null && (only == null || kv.Key == only)).ToList();
        if (records.Count == 0) { Console.Error.WriteLine($"No model build records in {mod}"); return 1; }
        bool keepHeadNow = args.Contains("--keep-head"); int failed = 0;
        foreach (var (target, entry) in records)
        {
            var s = entry.Build!;
            bool swap = Import.RebuildRoute.ThroughSwap(s);
            if (keepHeadNow && !swap) s.KeepHead = true;   // the game's face, eyes, brows, lashes and teeth (an import's choice)
            said.WriteLine(swap ? $"Rebuilding {target} through the swap of {s.Source}" : $"Rebuilding {target} from {s.Source}{(s.KeepHead ? " (keeping the game's head)" : "")}");
            string? copy = null;
            if (!swap && !Import.SourceFinder.FromGame(s))
            {
                var found = Import.SourceFinder.Find(mod, s, studio.Config.SourceFolders, studio.Library.Root);
                if (found.File == null) { Console.Error.WriteLine($"  {target}: its source {s.Source} wasn't found{(found.Choices.Count > 1 ? $" for certain: {string.Join(", ", found.Choices)}" : "")}"); failed++; continue; }
                s.Source = copy = Import.SourceFinder.Keep(mod, found, out var kept); if (kept != null) said.WriteLine("  " + kept);
            }
            Import.RebuildRoute.Made made;
            using (var writing = ModWrites.Open(studio, ModWrites.For(studio, mod), $"the rebuild of {target}"))
            {
                made = Import.RebuildRoute.Run(studio, mod, target, s, copy, progress: new SyncProgress<(double, string)>(p => said.Write($"\r  {p.Item1,4:P0} {p.Item2,-50}")));
                writing.Commit();
            }
            said.WriteLine("\r" + made.Said);
            foreach (var n in made.Notes) said.WriteLine("  " + n);
            foreach (var w in made.Warnings) said.WriteLine("  warning: " + w);
        }
        return failed > 0 ? 1 : 0;
    }

    /// `mods remove <name>... [--no-install]` (1.5.4): takes mods out of the library. Every name is checked first (an
    /// unknown one removes nothing); each mod's folder is MOVED, never deleted (rule: finished
    /// and old mods go to "Older versions\Old mods and tests", not the Recycle Bin), to <see cref="OldModsFolder"/>
    /// under its own name (a number added when taken: "Malon (2)"), inside a write session (an install copying it is
    /// waited for); the library list is saved and the working mod let go. When one was on, the mods are installed
    /// again so the emulators drop it (or, with --no-install, the note says how).
    /// An open window (even hidden in the tray) no longer matters for the list: every save of library.json reads it
    /// again and keeps the other writers' changes (ModLibrary.Save, review D6), so the window doesn't put a removed
    /// mod back. It is still refused while a window is open when a mod to remove is the working mod: the window keeps
    /// its own settings (config.json, written whole) and would point at the moved folder again.
    /// <paramref name="moveAway"/> and <paramref name="windowOpen"/>: tests (null: <see cref="MoveToOldMods"/>, and
    /// another OotModStudio process running). moveAway returns where the folder went.
    internal static int RemoveMods(Studio studio, List<string> names, bool install, TextWriter said, Func<string, string>? moveAway = null, Func<bool>? windowOpen = null)
    {
        var lib = studio.Library;
        var mods = names.Select(lib.Get).Distinct().ToList();   // throws on an unknown name, before anything is removed
        if (mods.FirstOrDefault(m => ModFolders.Contains(m.Folder, studio.Config.ModRoot)) is { } working && (windowOpen ?? AnotherCopyRunning)())
        {
            said.WriteLine($"“{working.Name}” is the working mod of the open OoT Mod Studio window: pick another working mod there first, or close the window (if it's in the system tray, right-click its icon › Exit). Nothing was removed.");
            return 2;
        }
        moveAway ??= folder => MoveToOldMods(folder, lib.Root);
        var wereOn = new List<string>();
        int failed = 0;
        foreach (var m in mods)
        {
            using var writing = ModWrites.Open(studio, ModWrites.For(studio, m.Folder), $"removing {m.Name}");
            string movedTo;
            try
            {
                movedTo = moveAway(m.Folder);
                writing.Commit();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or OperationCanceledException)
            {
                writing.Fail();
                failed++;
                said.WriteLine($"Couldn't remove '{m.Name}': {e.Message} Close whatever has its files open (the game, Switch Toolbox, Blender, Explorer) and try again.");
                continue;
            }
            if (m.Enabled) wereOn.Add(m.Name);
            if (ModFolders.Contains(m.Folder, studio.Config.ModRoot)) { studio.Config.ModRoot = null; studio.Config.Save(); }
            said.WriteLine($"Removed '{m.Name}' from the library (moved to {movedTo}; nothing was deleted).");
        }
        lib.Reload();
        lib.Save();
        if (wereOn.Count > 0)
        {
            if (install)
            {
                said.WriteLine($"{string.Join(", ", wereOn)} was on: installing so the emulators drop it.");
                Deploy(studio);
            }
            else said.WriteLine($"note: {string.Join(", ", wereOn)} was on, and is still in the emulators until the next install (mods deploy).");
        }
        return failed == 0 ? 0 : 1;
    }

    /// The import's check (stretch, clipping, loose parts under the target's animations) on the command line. The
    /// catalog comes from the cache the window keeps, read only (GameCatalog.TryLoad: never touched, pruned or
    /// rewritten); with no current cache the check is skipped and says how to allow it. Only with
    /// <paramref name="writeCache"/> (--catalog-cache) is the catalog loaded the window's way (built and cached when
    /// missing: Import.Check.SwapCheck.Report). Returns false when it was skipped.
    internal static bool ImportCheck(Studio studio, Import.ImportPlan plan, bool writeCache, TextWriter output, string? cacheDir = null)
    {
        if (writeCache) { Import.Check.SwapCheck.Report(studio, plan, output); return true; }
        var cfg = studio.Config;
        var dump = GameFiles.Of(cfg) ?? throw new InvalidOperationException("Set the game dump first.");
        using var src = Catalog.CatalogSource.For(dump, Containers.ZsDictionaries.DataPack(cfg.DataRoot));
        if (Catalog.GameCatalog.TryLoad(Catalog.GameCatalog.CachePath(src, cacheDir), src.CacheKey) is not { } cat)
        {
            output.WriteLine("checks skipped: the game catalog isn't cached for this dump (open the app once, or pass --catalog-cache to build it now; that writes the app's catalog cache)");
            return false;
        }
        var opt = new Import.Check.CheckOptions();
        var entry = cat.Entries.FirstOrDefault(e => e.ModelPaths.Contains(plan.RomfsPath, StringComparer.OrdinalIgnoreCase)) ?? cat.Get(plan.TargetName)
                    ?? throw new InvalidOperationException($"{plan.TargetName} isn't in the catalog.");
        var clips = Import.Check.SwapCheck.Bind(Import.Check.SwapCheck.PickClips(cat, entry, opt.MaxClips), Import.Check.SwapCheck.ArchiveLoader(studio), plan.Target, plan.ClipsBaked, a => Import.ImportSession.GameStages.SkeletonOf(studio, a.Name, plan.RomfsPath));
        var preview = Import.Build.BuiltModel.Make(studio, plan).Preview();   // exactly what the build writes
        var res = Import.Check.SwapCheck.Run(Import.Check.CheckSubject.For(plan, preview), clips, opt);
        output.WriteLine($"checks ({entry.DisplayName}'s animations, catalog read from the cache; checking {res.Elapsed.TotalSeconds:0.0} s): {res.Summary}");
        output.WriteLine($"  clips: {string.Join(", ", res.Clips)}");
        foreach (var f in res.Findings) output.WriteLine($"  {f.Text}{(f.Clip != null ? $"  [frame {f.Frame:0}]" : "")}");
        return true;
    }

    /// Where removed mods go: "Old mods and tests" in an "Older versions" folder beside the library when there is one
    /// (for example a Mods folder with an Older versions\Old mods and tests folder beside it), else
    /// "Old mods and tests" beside the library folder itself. Like the app's other folders it is found from the
    /// library's own place, never a fixed path.
    internal static string OldModsFolder(string libraryRoot)
    {
        string lib = Path.GetFullPath(libraryRoot).TrimEnd('\\', '/');
        string parent = Path.GetDirectoryName(lib) ?? lib;
        string older = Path.Combine(parent, "Older versions");
        return Directory.Exists(older) ? Path.Combine(older, "Old mods and tests") : Path.Combine(parent, "Old mods and tests");
    }

    /// Moves a mod folder into <see cref="OldModsFolder"/> under its own name, "Name (2)", "Name (3)"… when that is
    /// taken; across drives it is copied whole and then the original removed. Returns where it went.
    internal static string MoveToOldMods(string folder, string libraryRoot)
    {
        string into = OldModsFolder(libraryRoot);
        Directory.CreateDirectory(into);
        string name = Path.GetFileName(Path.GetFullPath(folder).TrimEnd('\\', '/'));
        string dest = Path.Combine(into, name);
        for (int i = 2; Directory.Exists(dest) || File.Exists(dest); i++) dest = Path.Combine(into, $"{name} ({i})");
        if (string.Equals(Path.GetPathRoot(Path.GetFullPath(folder)), Path.GetPathRoot(dest), StringComparison.OrdinalIgnoreCase))
            Directory.Move(folder, dest);
        else
        {
            CopyTree(folder, dest);
            Directory.Delete(folder, true);
        }
        return dest;

        static void CopyTree(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.EnumerateFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            foreach (var d in Directory.EnumerateDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
        }
    }

    /// Another OotModStudio process (a window, shown or in the tray; or another command line) is running.
    static bool AnotherCopyRunning()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();   // this exe's own name, whatever the copy is called
        int me = self.Id;
        return System.Diagnostics.Process.GetProcessesByName(self.ProcessName).Any(p => { using (p) return p.Id != me; });
    }

    static void PrintPlan(DeployPlan plan)
    {
        Console.WriteLine($"{plan.Enabled.Count} enabled mod(s), {plan.Files.Count} file(s) to install, {plan.Clashes.Count} clash(es).");
        foreach (var c in plan.Clashes)
        {
            Console.WriteLine($"  [{c.Kind}] {c.Explanation}");
            foreach (var s in c.Suggestions) Console.WriteLine("      - " + s);
        }
        foreach (var w in plan.Warnings) Console.WriteLine("  warning: " + w);
    }

    static int Deploy(Studio studio)
    {
        var running = Deployer.RunningEmulators(studio.Config.Targets);
        if (running.Count > 0) Console.WriteLine($"note: {string.Join(", ", running)} is running; restart the game to pick up changes.");
        var (plan, reports) = studio.DeployAll();
        PrintPlan(plan);
        foreach (var r in reports) foreach (var w in r.Warnings) Console.WriteLine($"  {r.Target.Name}: {w}");
        return 0;
    }

    static int TargetsCmd(Studio studio, List<string> a)
    {
        var cfg = studio.Config;
        string sub = a.Count > 0 ? a[0] : "list";
        if (a.Count > 0) a.RemoveAt(0);
        switch (sub)
        {
            case "list": break;
            case "add":
            {
                var layout = Enum.Parse<TargetLayout>(Opt(a, "--layout") ?? "custom", ignoreCase: true);
                string path = Need(a, 1, "path");
                // Accept either the emulator user folder (…\eden) or the game's mod folder (…\load\<titleid>).
                if (layout != TargetLayout.Custom && !Path.GetFileName(path.TrimEnd('\\', '/')).Equals(DeployTarget.TitleId, StringComparison.OrdinalIgnoreCase))
                    path = DeployTarget.GameFolderFor(layout, path);
                // through the one place targets are added (SCAN-UI3): on, the user's, off the removed list; a folder
                // that is a target already is switched on instead of being added a second time
                TargetAutoscan.AddTarget(cfg, new DeployTarget { Name = Need(a, 0, "name"), Path = path, Layout = layout }, pickedByUser: true);
                break;
            }
            case "remove": cfg.Targets.RemoveAll(t => t.Name.Equals(Need(a, 0, "name"), StringComparison.OrdinalIgnoreCase)); break;
            case "on":
            case "off":
                foreach (var t in cfg.Targets.Where(t => t.Name.Equals(Need(a, 0, "name"), StringComparison.OrdinalIgnoreCase))) t.Enabled = sub == "on";
                break;
            default: throw new ArgumentException("Unknown targets subcommand " + sub);
        }
        cfg.Save();
        foreach (var t in cfg.Targets) Console.WriteLine($"  [{(t.Enabled ? "on " : "off")}] {t}");
        return 0;
    }

    // ---------------------------------------------------------------- Blender export
    /// Where export and render read a model's files from: the mod's romfs first (--mod-romfs, else the romfs folder
    /// the model file sits in), then the game. An N64 import writes its images under the target's own texture names,
    /// so reading only the game showed the target's maps on the new parts.
    /// <param name="File">the model: a file on disk (made full), or a romfs path read through <see cref="Read"/></param>
    /// <param name="RomfsPath">the model's place in the romfs (--romfs-path, else from the mod's romfs, else Model/&lt;name&gt;)</param>
    internal sealed record ModFiles(string File, string? ModRomfs, string RomfsPath, Func<string, byte[]?> Read)
    {
        /// Takes --romfs-path and --mod-romfs off <paramref name="args"/>, then the model (<paramref name="file"/>, else
        /// the first argument left); <paramref name="game"/> reads the game's files.
        public static ModFiles FromArgs(List<string> args, string? file, Func<string, byte[]?> game)
        {
            string? rpOpt = Opt(args, "--romfs-path"), modRomfs = Opt(args, "--mod-romfs");
            file ??= Need(args, 0, "model file");
            if (modRomfs != null) modRomfs = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRomfs));
            // a path that isn't on disk is a romfs path (Model/X.X.bfres.zs): no romfs folder to find from it
            if (System.IO.File.Exists(file)) { file = Path.GetFullPath(file); modRomfs ??= RomfsFolder.Above(file); }
            string? relToRomfs = modRomfs != null && Path.IsPathRooted(file) && file.StartsWith(modRomfs + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? Path.GetRelativePath(modRomfs, file).Replace('\\', '/') : null;
            string rp = rpOpt ?? (relToRomfs != null && relToRomfs.Contains('/') ? relToRomfs : "Model/" + Path.GetFileName(file));
            return new ModFiles(file, modRomfs, rp, rel =>
            {
                if (modRomfs != null && Path.Combine(modRomfs, rel.Replace('/', Path.DirectorySeparatorChar)) is var p && System.IO.File.Exists(p)) return System.IO.File.ReadAllBytes(p);
                return game(rel);
            });
        }

        /// The model's and the game's textures (Tex/&lt;name&gt;.bntx.zs), read through <see cref="Read"/>.
        public Preview.Textures.TextureLibrary Textures(Func<byte[], string, byte[]>? decompress) => new(Read, decompress);
    }

    static ModFiles ModFilesFor(Studio studio, List<string> args) => ModFiles.FromArgs(args, null, rel => studio.Vanilla?.Read(rel));

    static int ExportCmd(Studio studio, List<string> a)
    {
        var files = ModFilesFor(studio, a);
        string file = files.File, glb = Need(a, 1, "output .glb"), rp = files.RomfsPath;
        if (!glb.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) glb += ".glb";
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed for OoT names.");
        var model = Preview.PreviewModelLoader.Load(studio.ReadPlain(file, rp), Preview.Export.GltfExporter.ModelName(rp));
        var tex = files.Textures((d, p) => studio.Game.Decompress(d, p));
        var r = Preview.Export.GltfExporter.Export(model, tex, glb);
        Console.WriteLine(Preview.Export.GltfExporter.Describe(r));
        foreach (var w in r.Warnings) Console.WriteLine("  warning: " + w);
        return 0;
    }

    /// The nearest enclosing folder named romfs (a mod's or an extracted game's), whose Tex/ is searched first.
    // ---------------------------------------------------------------- Item swaps
    static int ItemsCmd(Studio studio, List<string> a)
    {
        string sub = Need(a, 0, "items subcommand");
        a.RemoveAt(0);
        string modName = Opt(a, "--mod") ?? "Item Swaps";
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("The game dump is needed to read OoT model names.");
        var vanilla = studio.Vanilla ?? throw new InvalidOperationException("Set GameNup or GameRomfs first.");
        string file = Need(a, 0, "replacement file");
        // Which vanilla item does this replace? Same file name under Model/, unless given.
        string romfsPath = a.Count > 1 ? a[1] : "Model/" + Path.GetFileName(file);
        var van = vanilla.Read(romfsPath) ?? throw new FileNotFoundException($"{romfsPath} is not a game file; pass the vanilla romfs path as the second argument.");
        var notes = ItemSwap.Check(studio.Game.Decompress(van, romfsPath), studio.ReadPlain(file, romfsPath), vanilla.Exists);
        if (sub == "swap")
        {
            foreach (var w in ItemSwap.Apply(studio.Library, modName, romfsPath, file, studio.Game, vanilla, notes)) Console.WriteLine("  wrote " + w);
            studio.Library.Save();
        }
        Console.WriteLine($"{Path.GetFileName(file)} -> {romfsPath} ({Mods.Describe.Path(romfsPath)})");
        foreach (var n in notes) Console.WriteLine($"  [{n.Severity}] {n.Text}");
        return notes.Any(n => n.Severity == SwapSeverity.Problem) ? 2 : 0;
    }

    /// item-import &lt;file&gt; &lt;item model or item name&gt; &lt;mod folder&gt; [--scale s] [--rotate twist,tipUpDown,tipLeftRight]
    /// [--move along,across,up (metres)] [--flip] [--no-auto-place] [--not-worn] [--keep-colours] [--nearest-bones]: a 3D file made into
    /// an item's model (Import.Item.ItemImport), with its build record. Exit 2 when the check finds problems.
    static int ItemImportCmd(Studio studio, List<string> a)
    {
        var p = new Import.Item.ItemPlacement();
        if (Opt(a, "--scale") is { } sc) p.Scale = float.Parse(sc, System.Globalization.CultureInfo.InvariantCulture);
        float[] Three(string v) => v.Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).Concat([0f, 0f, 0f]).Take(3).ToArray();
        if (Opt(a, "--rotate") is { } ro) { var r = Three(ro); p.Twist = r[0]; p.TipUpDown = r[1]; p.TipLeftRight = r[2]; }
        if (Opt(a, "--move") is { } mv) { var m = Three(mv); p.Along = m[0]; p.Across = m[1]; p.Up = m[2]; }
        p.Flip = Flag(a, "--flip");
        if (Flag(a, "--no-auto-place")) p.Auto = false;
        if (Flag(a, "--nearest-bones")) p.Weights = "nearest";
        bool notWorn = Flag(a, "--not-worn"), keep = Flag(a, "--keep-colours") | Flag(a, "--keep-colors");
        string file = Path.GetFullPath(Need(a, 0, "3D file")), item = Need(a, 1, "item model or item name"), modFolder = Path.GetFullPath(Need(a, 2, "mod folder"));
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("The game dump is needed to read OoT model names.");
        var vanilla = studio.Vanilla ?? throw new InvalidOperationException("Set GameNup or GameRomfs first.");
        string rp = vanilla.Resolve(item.Contains('/') ? item : "Model/" + item) ?? vanilla.Resolve($"Model/{item}.{item}.bfres.zs")
                    ?? throw new FileNotFoundException($"{item} isn't a game model: give its romfs path (Model/X.X.bfres.zs) or its model name.");
        string romfs = Path.Combine(modFolder, "romfs");
        Directory.CreateDirectory(romfs);
        var src = Import.Item.Headwear.Suits(rp) ? Import.Source.ModelImporter.Load(file) : null;   // a hat on a mask sits on the head
        p.Worn = src != null && Import.Item.Headwear.Holds(src) && !notWorn;
        var r2 = Import.Item.ItemImport.Build(studio, src, file, rp, p, keep, romfs, new SyncProgress<(double, string)>(x => Console.Write($"\r  {x.Item1 * 100,3:F0}% {x.Item2,-60}")));
        Console.WriteLine();
        Console.WriteLine($"{Path.GetFileName(file)} -> {rp}: {r2.Output.Triangles:N0} triangles, {r2.Output.Lods} detail levels");
        Console.WriteLine("  " + r2.Placed.Rule);
        Console.WriteLine("  wrote " + r2.Output.ModelFile);
        foreach (var t in r2.Output.TextureFiles) Console.WriteLine("  wrote " + t);
        foreach (var w in r2.Output.Warnings) Console.WriteLine("  warning: " + w);
        foreach (var n in r2.Check) Console.WriteLine($"  [{n.Severity}] {n.Text}");
        return r2.Check.Any(n => n.Severity == SwapSeverity.Problem) ? 2 : 0;
    }

    static int ConfigCmd(StudioConfig cfg, List<string> a)
    {
        if (a.Count >= 2)
        {
            var prop = typeof(StudioConfig).GetProperties().FirstOrDefault(p => p.Name.Equals(a[0], StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException("Unknown setting " + a[0]);
            object? val = prop.PropertyType == typeof(int?) ? ParseVersion(a[1]) : prop.PropertyType == typeof(bool) ? bool.Parse(a[1]) : a[1];
            // the game dump: a .nup or a romfs folder, whichever of the two names it is given to
            if (prop.Name is nameof(StudioConfig.GameNup) or nameof(StudioConfig.GameRomfs) && Directory.Exists(a[1]))
            {
                if (RomfsDump.Find(a[1], out var why) is { } romfs) { prop = typeof(StudioConfig).GetProperty(nameof(StudioConfig.GameRomfs))!; val = romfs.Folder; }
                else if (prop.Name == nameof(StudioConfig.GameNup) || Toolbox.ToolboxBridge.ExternalStringTable(a[1]) == null) throw new ArgumentException(why);
            }
            prop.SetValue(cfg, val);
            cfg.Save();
        }
        foreach (var p in typeof(StudioConfig).GetProperties()) Console.WriteLine($"  {p.Name,-14} {p.GetValue(cfg)}");
        return 0;
    }
}

/// Progress that reports synchronously on the calling thread (Progress&lt;T&gt; posts to the thread pool in a console app).
public sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    readonly object _l = new();
    public void Report(T value) { lock (_l) report(value); }
}
