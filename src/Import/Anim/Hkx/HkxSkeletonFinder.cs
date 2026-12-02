using System.Collections.Concurrent;

namespace OotModStudio.Import.Anim.Hkx;

/// Finds the skeleton for a Skyrim animation. Animations carry only tracks; the skeleton lives in
/// meshes\actors\&lt;race&gt;\character assets\skeleton.hkx. Looks, in order: an explicit file; skeletons inside the
/// animation file; skeleton*.hkx in the animation's folder and each folder above it (and their "character assets"
/// subfolders); then, for a mod manager's mods folder, the same meshes\actors\&lt;race&gt; path in the other mods
/// (an animation pack rarely ships the skeleton, a skeleton mod such as XP32 does).
public static class HkxSkeletonFinder
{
    static readonly string[] AssetFolders = ["character assets", "characterassets", "character assets female", "character assets dog", "character assets wolf"];
    static readonly ConcurrentDictionary<string, (DateTime, List<HkxSkeleton>)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// Bones the animation needs (highest bone a track drives + 1).
    public static int BonesNeeded(HkxFile f, int anim = 0)
    {
        if (anim < 0 || anim >= f.Animations.Count) return 0;
        var b = f.BindingFor(anim);
        if (b != null && b.TrackToBone.Length > 0) return b.TrackToBone.Max() + 1;
        return f.Animations[anim].Tracks;
    }

    public static (HkxSkeleton Skeleton, string How) Resolve(HkxFile f, string animFile, string? explicitSkeleton, int anim = 0)
    {
        int need = BonesNeeded(f, anim);
        string? wantName = f.BindingFor(anim)?.OriginalSkeletonName;
        string[]? names = anim < f.Animations.Count ? f.Animations[anim].TrackNames : null;
        if (explicitSkeleton != null)
        {
            var sks = Skeletons(explicitSkeleton);
            if (sks.Count == 0) throw new InvalidDataException($"{Path.GetFileName(explicitSkeleton)} has no skeleton.");
            var (best, full) = Pick(sks, need, wantName, names);
            return (best!, "from " + explicitSkeleton + (full ? "" : Short(best!, need)));
        }
        if (f.Skeletons.Count > 0 && Pick(f.Skeletons, need, wantName, names) is ({ } own, true)) return (own, "in the file");
        var tried = new List<string>();
        (HkxSkeleton Sk, string File, float Score)? partial = null;
        foreach (var cand in Candidates(Path.GetFullPath(animFile)))
        {
            List<HkxSkeleton> sks;
            try { sks = Skeletons(cand); } catch { continue; }
            if (sks.Count == 0) continue;
            tried.Add(cand);
            var (s, full) = Pick(sks, need, wantName, names);
            if (s == null) continue;
            if (full) return (s, "found " + cand);
            float score = Score(s, need, wantName, names);
            if (partial == null || score > partial.Value.Score) partial = (s, cand, score);
            if (tried.Count >= 40) break;
        }
        if (partial is { } p && p.Score > 0) return (p.Sk, "found " + p.File + Short(p.Sk, need));
        throw new FileNotFoundException(
            $"No skeleton found for {Path.GetFileName(animFile)} (it drives {need} bones{(wantName != null ? $", made for '{wantName}'" : "")}). " +
            (tried.Count > 0 ? $"Tried {tried.Count} skeleton file(s) that didn't fit. " : "") +
            @"Give the race's skeleton.hkx (meshes\actors\<race>\character assets\skeleton.hkx) with --skeleton.");
    }

    static string Short(HkxSkeleton s, int need) => s.Bones.Length < need ? $" (it has {s.Bones.Length} bones; the animation's tracks beyond that are left out)" : "";

    /// How well a skeleton suits the animation: the share of named tracks it has, else 1 when it has enough bones,
    /// else the share of tracks it covers; the original skeleton's root name counts a little.
    static float Score(HkxSkeleton s, int need, string? name, string[]? trackNames)
    {
        float sc;
        if (trackNames != null && trackNames.Length > 0)
        {
            var set = new HashSet<string>(s.Bones, StringComparer.OrdinalIgnoreCase);
            sc = trackNames.Count(set.Contains) / (float)trackNames.Length;
        }
        else sc = need <= 0 ? 1 : Math.Min(1f, s.Bones.Length / (float)need);
        if (name != null && (s.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || s.Bones.Length > 0 && s.Bones[0].Equals(name, StringComparison.OrdinalIgnoreCase))) sc += 0.01f;
        else if (name != null && sc > 0) sc -= 0.2f;   // made for a different skeleton
        return sc;
    }

    /// The best skeleton of a file, and whether it fully fits (all tracks land on bones / named tracks found).
    static (HkxSkeleton? Skeleton, bool Full) Pick(List<HkxSkeleton> sks, int need, string? name, string[]? trackNames)
    {
        if (sks.Count == 0) return (null, false);
        var best = sks.OrderByDescending(s => Score(s, need, name, trackNames)).ThenBy(s => Math.Abs(s.Bones.Length - need)).First();
        float sc = Score(best, need, name, trackNames);
        bool full = trackNames != null && trackNames.Length > 0 ? sc >= 0.95f : best.Bones.Length >= need && sc >= 0.99f;
        return (best, full);
    }

    public static List<HkxSkeleton> Skeletons(string file)
    {
        var full = Path.GetFullPath(file);
        var t = File.GetLastWriteTimeUtc(full);
        if (Cache.TryGetValue(full, out var c) && c.Item1 == t) return c.Item2;
        var sks = HkxFile.Load(full).Skeletons;
        Cache[full] = (t, sks);
        return sks;
    }

    /// Skeleton files to try, nearest first.
    public static IEnumerable<string> Candidates(string animFile)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dir = new DirectoryInfo(Path.GetDirectoryName(animFile)!);
        DirectoryInfo? meshes = null;
        for (var d = dir; d != null; d = d.Parent)
        {
            foreach (var f in InFolder(d.FullName)) if (seen.Add(f)) yield return f;
            if (meshes == null && d.Name.Equals("meshes", StringComparison.OrdinalIgnoreCase)) meshes = d;
        }
        if (meshes == null) yield break;
        var rel = new List<string>();   // folders below meshes, outermost first
        for (var d = dir; d != null && !d.FullName.Equals(meshes.FullName, StringComparison.OrdinalIgnoreCase); d = d.Parent) rel.Insert(0, d.Name);
        // the other mods next to this one (MO2 / Vortex staging folders): mods\<mod>\meshes\<same path>
        var modDir = meshes.Parent;
        var modsRoot = modDir?.Parent;
        if (modsRoot == null) yield break;
        string[] mods;
        try { mods = Directory.GetDirectories(modsRoot.FullName); } catch { yield break; }
        for (int depth = rel.Count; depth >= 1; depth--)
        {
            string sub = Path.Combine(rel.Take(depth).ToArray());
            var found = new List<string>();
            foreach (var m in mods)
            {
                if (m.Equals(modDir!.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                string meshDir = Path.Combine(m, "meshes", sub);
                if (!Directory.Exists(meshDir)) continue;
                found.AddRange(InFolder(meshDir));
            }
            // the plain skeleton.hkx (male / generic) before skeleton_female.hkx and other variants
            foreach (var f in found.OrderBy(f => Path.GetFileName(f).Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
                if (seen.Add(f)) yield return f;
        }
    }

    static IEnumerable<string> InFolder(string dir)
    {
        var res = new List<string>();
        try
        {
            foreach (var sub in AssetFolders.Prepend(""))
            {
                string d = sub.Length == 0 ? dir : Path.Combine(dir, sub);
                if (!Directory.Exists(d)) continue;
                var files = Directory.GetFiles(d, "skeleton*.hkx");
                // skeleton.hkx before skeleton_female.hkx / skeletons.hkx
                res.AddRange(files.OrderBy(f => Path.GetFileName(f).Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(f => f, StringComparer.OrdinalIgnoreCase));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return res;
    }
}
