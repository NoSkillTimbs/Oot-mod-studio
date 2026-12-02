using System.Diagnostics;
using System.Globalization;

namespace OotModStudio.Import.Anim.Hkx;

/// CLI: <c>hkx info|convert|survey</c>. Dispatch from Cli.cs: <c>case "hkx": return Import.Anim.Hkx.HkxCli.Run(studio, args.ToArray());</c>
public static class HkxCli
{
    public const string Usage = """
          hkx info <file.hkx> [--skeleton <skeleton.hkx>] [--bones]
                                                           what's in a Havok file: classes, skeletons (bones), animations
                                                           (duration, frames, tracks, compression), bindings, annotations
          hkx convert <file.hkx> <out.glb|.fbx|.blend> [--skeleton <skeleton.hkx>] [--anim N] [--no-root-motion]
                                                           Skyrim (hk_2010) animation -> glTF binary (Y up, metres); .fbx
                                                           and .blend go through headless Blender. The skeleton is found
                                                           by walking up to ...\character assets\skeleton.hkx
          hkx survey <folder> [--limit N] [--csv <file>]   read every .hkx under a folder and count what decodes
        """;

    public static int Run(Studio? studio, string[] args)
    {
        var a = args.ToList();
        string sub = a.Count > 0 ? a[0] : "help";
        if (a.Count > 0) a.RemoveAt(0);
        switch (sub)
        {
            case "info": return Info(a);
            case "convert": return Convert(a);
            case "survey": return Survey(a);
            default: Console.WriteLine(Usage); return sub is "help" or "-h" or "--help" ? 0 : 1;
        }
    }

    static string? Opt(List<string> a, string name)
    {
        int i = a.FindIndex(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return null;
        if (i + 1 >= a.Count) throw new ArgumentException(name + " needs a value");
        var v = a[i + 1];
        a.RemoveRange(i, 2);
        return v;
    }

    static int Info(List<string> a)
    {
        string? skel = Opt(a, "--skeleton");
        bool bones = a.Remove("--bones");
        if (a.Count < 1) throw new ArgumentException("hkx info <file.hkx>");
        var f = HkxFile.Load(a[0]);
        Console.WriteLine($"{Path.GetFileName(a[0])}: {f.Doc.Format}, {f.Doc.Version}");
        Console.WriteLine("  classes: " + string.Join(", ", f.ClassCounts().Select(c => c.Count > 1 ? $"{c.Class} x{c.Count}" : c.Class)));
        foreach (var s in f.Skeletons)
        {
            Console.WriteLine($"  skeleton '{s.Name}': {s.Bones.Length} bones");
            if (bones)
                for (int i = 0; i < s.Bones.Length; i++)
                {
                    var t = s.ReferencePose[i].T;
                    Console.WriteLine($"    [{i}] {s.Bones[i]} <- {(s.Parents[i] >= 0 ? s.Bones[s.Parents[i]] : "-")}  ({t.X:0.###}, {t.Y:0.###}, {t.Z:0.###})");
                }
        }
        for (int i = 0; i < f.Animations.Count; i++)
        {
            var an = f.Animations[i];
            Console.WriteLine($"  animation [{i}] {an.Class}: {an.Duration:0.###} s, {an.Frames} frames at {an.Fps:0.##} fps, {an.Tracks} transform tracks, {an.FloatTracks} float tracks" +
                              (an.MotionSamples.Length > 0 ? $", root motion ({an.MotionSamples.Length} samples)" : ""));
            if (an.Detail.Length > 0) Console.WriteLine("    " + an.Detail);
            if (an.Error != null) Console.WriteLine("    not decoded: " + an.Error);
            foreach (var w in an.Warnings.Take(5)) Console.WriteLine("    warning: " + w);
            if (an.Annotations.Count > 0)
                Console.WriteLine($"    annotations ({an.Annotations.Count}): " + string.Join(", ", an.Annotations.Take(12).Select(x => $"{x.Time:0.##}s {x.Text}")) + (an.Annotations.Count > 12 ? ", …" : ""));
        }
        foreach (var b in f.Bindings)
            Console.WriteLine($"  binding: animation [{b.Animation}], original skeleton '{b.OriginalSkeletonName}', {(b.TrackToBone.Length > 0 ? $"{b.TrackToBone.Length} track->bone indices" : "tracks map to bones 1:1")}, blend {(b.BlendHint == 0 ? "normal" : "additive")}");
        if (f.Animations.Count > 0 && f.Skeletons.Count == 0)
        {
            try
            {
                var (sk, how) = HkxSkeletonFinder.Resolve(f, a[0], skel);
                Console.WriteLine($"  skeleton for the animation: {how}: '{sk.Name}', {sk.Bones.Length} bones");
            }
            catch (Exception e) { Console.WriteLine("  skeleton for the animation: " + e.Message); }
        }
        return 0;
    }

    static int Convert(List<string> a)
    {
        string? skel = Opt(a, "--skeleton"), anim = Opt(a, "--anim");
        bool noMotion = a.Remove("--no-root-motion");
        if (a.Count < 2) throw new ArgumentException("hkx convert <file.hkx> <out.glb|.fbx|.blend> [--skeleton <skeleton.hkx>] [--anim N]");
        var sw = Stopwatch.StartNew();
        var res = HkxConvert.Convert(a[0], a[1], new HkxConvert.Options
        {
            Skeleton = skel, Animation = anim != null ? int.Parse(anim, CultureInfo.InvariantCulture) : null, RootMotion = !noMotion,
        }, new ConsoleProgress());
        foreach (var n in res.Notes) Console.WriteLine(n);
        Console.WriteLine($"Wrote {res.Output} in {sw.ElapsedMilliseconds} ms");
        return 0;
    }

    static int Survey(List<string> a)
    {
        string? lim = Opt(a, "--limit"), csv = Opt(a, "--csv");
        int limit = lim != null ? int.Parse(lim, CultureInfo.InvariantCulture) : int.MaxValue;
        var files = Directory.EnumerateFiles(a[0], "*.hkx", SearchOption.AllDirectories).Take(limit).ToList();
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var examples = new Dictionary<string, string>();
        void Count(string k, string file) { counts[k] = counts.GetValueOrDefault(k) + 1; examples.TryAdd(k, file); }
        using var w = csv != null ? new StreamWriter(csv) : null;
        w?.WriteLine("file,format,result,detail");
        var sw = Stopwatch.StartNew();
        var skCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        int done = 0;
        foreach (var file in files)
        {
            string fmt = "?", result, detail = "";
            try
            {
                var f = HkxFile.Load(file);
                fmt = f.Doc.Format + " " + f.Doc.Version;
                Count("parsed: " + fmt, file);
                if (f.Animations.Count == 0)
                {
                    result = f.Skeletons.Count > 0 ? "skeleton only" : "no animation (" + string.Join("/", f.ClassCounts().Take(2).Select(c => c.Class)) + ")";
                    Count(f.Skeletons.Count > 0 ? "content: skeleton only" : "content: no animation container", file);
                }
                else
                {
                    var an = f.Animations[0];
                    Count("anim class: " + an.Class, file);
                    if (!an.CanSample) { result = "not decoded"; detail = an.Error ?? ""; Count("anim not decoded: " + Kind(detail), file); }
                    else
                    {
                        // sample every frame and check the values are finite and the quaternions unit length
                        bool bad = false;
                        for (int fr = 0; fr < an.Frames && !bad; fr++)
                            foreach (var t in an.Sample(fr))
                                if (!float.IsFinite(t.T.X + t.T.Y + t.T.Z + t.S.X) || MathF.Abs(t.R.Length() - 1) > 1e-3f || t.T.Length() > 1e5f) { bad = true; break; }
                        if (an.Warnings.Count > 0) { result = "decoded with warnings"; detail = an.Warnings[0]; Count("anim decoded, layout warnings", file); }
                        else if (bad) { result = "decoded, bad values"; Count("anim decoded, non-finite/huge values", file); }
                        else { result = "decoded"; Count("anim decoded OK", file); }
                        foreach (var k in an.Spline?.RotationKinds ?? []) Count("rotation quantization: " + k, file);
                        // skeleton resolution (cached per folder and track count)
                        string dir = Path.GetDirectoryName(file)! + "|" + HkxSkeletonFinder.BonesNeeded(f);
                        if (f.Skeletons.Count == 0)
                        {
                            if (!skCache.TryGetValue(dir, out var how))
                            {
                                try { how = HkxSkeletonFinder.Resolve(f, file, null).How; } catch { how = null; }
                                skCache[dir] = how;
                            }
                            Count(how == null ? "skeleton: not found" : how.Contains("left out") ? "skeleton: found, but smaller than the animation (extra tracks dropped)" : "skeleton: found", file);
                        }
                        else Count("skeleton: in the file", file);
                    }
                }
            }
            catch (Exception e)
            {
                result = "failed"; detail = e.Message;
                Count("failed: " + Kind(e.GetType().Name + ": " + e.Message), file);
            }
            w?.WriteLine($"\"{file}\",\"{fmt}\",{result},\"{detail.Replace('"', '\'')}\"");
            if (++done % 2000 == 0) Console.WriteLine($"  {done}/{files.Count} ({sw.Elapsed.TotalSeconds:0} s)");
        }
        Console.WriteLine($"{files.Count} files in {sw.Elapsed.TotalSeconds:0.#} s");
        foreach (var kv in counts) Console.WriteLine($"  {kv.Value,6}  {kv.Key}    e.g. {examples[kv.Key]}");
        return 0;
    }

    sealed class ConsoleProgress : IProgress<(double, string)>
    {
        public void Report((double, string) p) => Console.WriteLine("  " + p.Item2);
    }

    static string Kind(string msg)
    {
        // group messages that differ only by numbers
        var s = System.Text.RegularExpressions.Regex.Replace(msg, @"\d+", "N");
        return s.Length > 120 ? s[..120] : s;
    }
}
