using System.Globalization;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Anim;

/// CLI: <c>anim info|archives|import|replaced|restore|roundtrip|rawdump</c>. Dispatch from Cli.cs: <c>case "anim": return AnimCli.Run(studio, args.ToArray());</c>
public static partial class AnimCli
{
    public const string Usage = """
          anim info <fbx|glb|dae|blend|hkx> [--skeleton <skeleton.hkx>]
                                                           joints and animations of a source file
          anim archives <romfs model>                      animation archives that character plays (and their clips)
          anim import <source> <target romfs model> <target romfs archive> [--clip name|index]
                 [--source-model <romfs model>] [--replace <clip> | --name <new clip>] [--no-loop] [--in-place] [--match-rest]
                 [--height-ratio x] [--map src=GameBone,...] [--skeleton <skeleton.hkx>] [--mod <mod folder>] [--out <file.anim.bfres[.zs]>]
                 [--render <png prefix>] [--frames 0,15,30]
                                                           retarget a clip onto a game character and write it into
                                                           (a copy of) the character's archive; the source may be a
                                                           game archive (Model/X.anim.bfres.zs) with --source-model;
                                                           for Skyrim .hkx the race's skeleton.hkx is found by walking
                                                           up from the file, or give it with --skeleton
                                                           "Swap animation" from the command line: replace clip X
                                                           of a character with the game's clip Z of another:
                                                             anim import Model/<Z's set>.anim.bfres.zs <character's
                                                             model> <X's set> --clip Z --source-model <Z's
                                                             character's model> --replace X --mod <mod folder>
          anim replaced <romfs archive> --mod <mod folder>  the game clips that mod's copy of the set replaces
          anim restore <romfs archive> <clip> --mod <mod folder>
                                                           put one replaced clip back to the game's (the mod's other
                                                           clips stay; its copy of the set is removed when nothing
                                                           else differs from the game's); the old copy is backed up
          anim roundtrip [all|name filter] [--no-samples] [--limit N]
                                                           write vanilla archives back through the FSKA writer

        """ + OotModStudio.Export.Anim.AnimExportCli.Usage;

    public static int Run(Studio studio, string[] args)
    {
        var a = args.ToList();
        string sub = a.Count > 0 ? a[0] : "help";
        if (a.Count > 0) a.RemoveAt(0);
        switch (sub)
        {
            case "info": return Info(a);
            case "archives": return Archives(studio, a);
            case "import": return Import(studio, a);
            case "export": return OotModStudio.Export.Anim.AnimExportCli.Run(studio, a);
            case "replaced":
            {
                string mod = Opt(a, "--mod") ?? throw new ArgumentException("anim replaced <romfs archive> --mod <mod folder>");
                if (a.Count < 1) throw new ArgumentException("anim replaced <romfs archive> --mod <mod folder>");
                if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed.");
                var replaced = ClipSwap.Replaced(studio, mod, a[0]);
                Console.WriteLine(replaced.Count == 0 ? $"{a[0]}: no replaced clips in {mod}" : $"{a[0]}: {replaced.Count} replaced clip(s) in {mod}");
                foreach (var (clip, plays) in replaced.OrderBy(kv => kv.Key, StringComparer.Ordinal)) Console.WriteLine($"  {clip}{(plays != null ? $": now plays {plays}" : "")}");
                return 0;
            }
            case "restore":
            {
                string mod = Opt(a, "--mod") ?? throw new ArgumentException("anim restore <romfs archive> <clip> --mod <mod folder>");
                if (a.Count < 2) throw new ArgumentException("anim restore <romfs archive> <clip> --mod <mod folder>");
                var target = Mods.ModWrites.For(studio, mod);
                ClipSwap.Restored res;
                using (var writing = Mods.ModWrites.Open(studio, target, $"restoring the game's {a[1]}"))
                {
                    res = ClipSwap.Restore(studio, target, a[0], a[1]);
                    writing.Commit();
                }
                Console.WriteLine(res.RemovedSet ? $"{a[1]} is the game's again; nothing else differed, so {target.Name}'s copy of {a[0]} was removed (backup: {res.Backup})"
                                                 : $"{a[1]} is the game's again in {res.File} (previous copy backed up to {res.Backup})");
                return 0;
            }
            case "screenshot":
            {
#if OOT_CROSS_PLATFORM
                throw new PlatformNotSupportedException("Offscreen WinForms 'anim screenshot' is Windows-only.");
#else
                // screenshot <source> <target model> <archive> <out.png> [--clip c] [--name n] [--frame f]: the Import animation window
                string? c = Opt(a, "--clip"), n = Opt(a, "--name"), fr = Opt(a, "--frame"), sks = Opt(a, "--skeleton");
                var q = new AnimImportRequest { Source = a[0], TargetModel = a[1], TargetArchive = a[2], SourceClip = c, Name = n ?? "Imported", Loop = true, HkxSkeleton = sks };
                Gui.Schedule.AnimImportForm.SaveScreenshot(studio, q, a[3], fr != null ? float.Parse(fr, CultureInfo.InvariantCulture) : 20);
                Console.WriteLine("Saved " + Path.GetFullPath(a[3]));
                return 0;
#endif
            }
            case "rawdump": return RawDump(File.ReadAllBytes(a[0]), a.Count > 1 ? int.Parse(a[1]) : 3);
            case "roundtrip": return RoundTrip(studio, a);
            default: Console.WriteLine(Usage); return sub is "help" or "-h" or "--help" ? 0 : 1;
        }
    }

    static string? Opt(List<string> a, string name)
    {
        int i = a.IndexOf(name);
        if (i < 0) return null;
        if (i + 1 >= a.Count) throw new ArgumentException(name + " needs a value");
        var v = a[i + 1];
        a.RemoveRange(i, 2);
        return v;
    }

    static int Info(List<string> a)
    {
        string? skel = Opt(a, "--skeleton");
        var sk = SourceAnimationReader.Load(a[0], null, skel);
        Console.WriteLine($"{Path.GetFileName(sk.File)}: {sk.Joints.Count} joints ({sk.Space}), {sk.Clips.Count} animation(s)");
        foreach (var c in sk.Clips) Console.WriteLine($"  [{sk.Clips.IndexOf(c)}] {c.Name}: {c.FrameCount} frames at {c.Fps} fps ({c.Seconds:0.##} s), {c.Animated.Count} joints animated");
        foreach (var j in sk.Joints)
        {
            var t = j.RestWorld.Translation;
            Console.WriteLine($"    {j.Name} <- {(j.Parent >= 0 ? sk.Joints[j.Parent].Name : "-")}  rest {t.X:0.###}, {t.Y:0.###}, {t.Z:0.###}");
        }
        foreach (var w in sk.Warnings) Console.WriteLine("  warning: " + w);
        return 0;
    }

    static int Archives(Studio studio, List<string> a)
    {
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed.");
        foreach (var p in AnimImporter.ArchivesFor(studio, a[0]))
        {
            var arc = AnimationArchive.Load(studio.Game.Decompress(studio.Vanilla!.Read(p)!, p));
            Console.WriteLine($"{p}: {arc.Skeletal.Count} skeletal clips");
            Console.WriteLine("  " + string.Join(", ", arc.Skeletal.Select(c => $"{c.Name} ({c.FrameCount})")));
        }
        return 0;
    }

    static int Import(Studio studio, List<string> a)
    {
        string? clip = Opt(a, "--clip"), srcModel = Opt(a, "--source-model"), replace = Opt(a, "--replace"), name = Opt(a, "--name");
        string? mod = Opt(a, "--mod"), outFile = Opt(a, "--out"), render = Opt(a, "--render"), frames = Opt(a, "--frames"), map = Opt(a, "--map");
        string? hr = Opt(a, "--height-ratio"), skeleton = Opt(a, "--skeleton");
        a.Remove("--loop");   // looping is the default; --no-loop turns it off
        bool loop = !a.Remove("--no-loop"), inPlace = a.Remove("--in-place"), matchRest = a.Remove("--match-rest");
        if (a.Count < 3) throw new ArgumentException("anim import <source> <target romfs model> <target romfs archive> ...");
        var q = new AnimImportRequest
        {
            Source = a[0], TargetModel = a[1], TargetArchive = a[2], SourceClip = clip, SourceModel = srcModel, Replace = replace, Name = name, HkxSkeleton = skeleton,
            Loop = loop, InPlace = inPlace, MatchRestPose = matchRest, HeightRatio = hr != null ? float.Parse(hr, CultureInfo.InvariantCulture) : null,
        };
        if (map != null)
            foreach (var pair in map.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (pair.Split('=') is [var s, var d]) q.BoneOverrides[s.Trim()] = d.Trim();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = AnimImporter.Build(studio, q, mod);
        foreach (var n in r.Notes) Console.WriteLine(n);
        Console.WriteLine($"stretch while playing: {r.Stretch:P1}; archive {r.ArchivePlain.Length:N0} bytes; built in {sw.ElapsedMilliseconds} ms");
        if (outFile != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
            File.WriteAllBytes(outFile, outFile.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) ? studio.Game.Compress(r.ArchivePlain, q.TargetArchive) : r.ArchivePlain);
            Console.WriteLine("Wrote " + Path.GetFullPath(outFile));
        }
        if (mod != null)
        {
            string f;
            using (var writing = Mods.ModWrites.Open(studio, Mods.ModWrites.For(studio, mod), "the animation import"))
            {
                f = AnimImporter.Write(studio, r, q.TargetArchive, mod);
                writing.Commit();
            }
            Console.WriteLine($"Wrote {f}" + (r.BackedUp != null ? $" (previous copy backed up to {r.BackedUp})" : ""));
            if (r.RecordProblem != null) Console.WriteLine($"warning: the replace is written but not recorded, so it gets no ⇄ mark: {r.RecordProblem}");
            // a swap in the mod plays a copy of this set: the clip written here doesn't play for the swapped character
            if (PlayedSets.For(studio, mod).Where(q.TargetArchive) is { Redirected: true } played)
                Console.WriteLine($"warning: {played.Actor} plays {played.Path} in place of {q.TargetArchive} in this mod (a swap's copy); give that set to change what it plays");
        }
        if (render != null)
        {
            int fc = r.Loaded.FrameCount;
            var fr = (frames ?? $"0,{fc / 4},{fc / 2},{3 * fc / 4}").Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToList();
            foreach (var png in RenderFrames(studio, r.Target, r.Loaded, fr, render)) Console.WriteLine("Rendered " + png);
        }
        return 0;
    }

    /// Posed renders of a clip on a model, sampled the way the Characters tab samples (ClipBinding.Same).
    public static List<string> RenderFrames(Studio studio, PreviewModel model, SkeletalClip clip, IEnumerable<float> frames, string prefix)
    {
#if OOT_CROSS_PLATFORM
        throw new PlatformNotSupportedException("Offscreen OpenGL 'RenderFrames' is Windows-only.");
#else
        var tex = new Preview.Textures.TextureLibrary(rel => studio.Vanilla?.Read(rel), (d, p) => studio.Game.Decompress(d, p));
        tex.PrefetchAsync(model.Materials.Select(m => m.Albedo).OfType<string>()).Wait();
        var binding = ClipBinding.Same(clip, model);
        var res = new List<string>();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(prefix + "x"))!);
        foreach (var f in frames)
        {
            var p = Pose.Bind(model);
            clip.Sample(f, p, binding);
            string png = $"{prefix}_{clip.Name}_f{f:000}.png";
            Gui.RenderShot.Save(model, png, textures: tex, setup: vp => new Gui.ModelViewportHost(vp).SetPose(p));
            res.Add(png);
        }
        return res;
#endif
    }
}
