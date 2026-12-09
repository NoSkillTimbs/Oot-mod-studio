using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace OotModStudio.Mods;

/// The plan's decisions that are not about one file two mods ship: which files belong to the player's body of an
/// age, versions of one mod on together, code patches that write the same bytes, mods with nothing to install, and
/// the size table.
public static class InstallPlanChecks
{
    // ------------------------------------------------------------------ the kind of a file

    /// How a file is decided when more than one mod ships it (by its path alone).
    public static DecisionKind KindOf(string romfsPath) =>
        Dialogue.DialogueStore.ArchiveLanguage(romfsPath) != null ? DecisionKind.TextPerLine
        : RsdbMerge.IsTable(romfsPath) ? DecisionKind.RsdbPerRow
        : romfsPath.EndsWith(".bars.zs", StringComparison.OrdinalIgnoreCase) ? DecisionKind.SoundBankPerCue
        : romfsPath.EndsWith(".pack.zs", StringComparison.OrdinalIgnoreCase) || romfsPath.EndsWith(".sarc.zs", StringComparison.OrdinalIgnoreCase)
          || romfsPath.EndsWith(".pack", StringComparison.OrdinalIgnoreCase) || romfsPath.EndsWith(".sarc", StringComparison.OrdinalIgnoreCase) ? DecisionKind.Archive
        : DecisionKind.WholeFile;

    /// Whether the install merges two mods' copies of this file (with the game's own) instead of installing one whole.
    public static bool IsMerged(string romfsPath) => KindOf(romfsPath) != DecisionKind.WholeFile;

    // ------------------------------------------------------------------ the player's body: its own files

    /// Whether a file is one of the player's own files of that age (<paramref name="actor"/>: Player_Child or
    /// Player_Adult): the files a body mod ships for its body, which make no sense on another mod's body.
    ///   Model/Player_Child.*            the body model, its face clips (Player_Child.anim), its skeleton
    ///   Model/*_Player_Child.*          the cutscene archives retargeted to the body (Dm_*_Player_Child.anim)
    ///   Tex/Player_Child_*, Tex/*_Player_Child_*   its textures (not Player_Child_Op's, the opening's own actor)
    ///   Phive/**/Player_Child.*         its cloth and hair physics
    ///   Pack/Actor/Player_Child.pack.zs, Pack/Actor/PouchPlayer_Child.pack.zs   its actor packs (scale, cloth, model redirect)
    ///   AS/Player_Child.*               its animation set
    ///   Sound/Resource/Player_Child.bars.zs, Sound/Resource/Stream/Vo_PlChild_*   its voice bank and voice streams
    public static bool IsBodyFile(string romfsPath, string actor)
    {
        string file = Path.GetFileName(romfsPath);
        int slash = romfsPath.IndexOf('/');
        string top = slash < 0 ? "" : romfsPath[..slash];
        string age = actor["Player_".Length..];
        switch (top)
        {
            case "Model":
                return file.StartsWith(actor + ".", StringComparison.Ordinal) || file.Contains("_" + actor + ".", StringComparison.Ordinal);
            case "Tex":
                return (file.StartsWith(actor + "_", StringComparison.Ordinal) || file.Contains("_" + actor + "_", StringComparison.Ordinal))
                       && !file.Contains(actor + "_Op", StringComparison.Ordinal);
            case "Phive":
            case "AS":
                return file.StartsWith(actor + ".", StringComparison.Ordinal);
            case "Pack":
                return romfsPath.StartsWith("Pack/Actor/", StringComparison.Ordinal) && (file.StartsWith(actor + ".pack", StringComparison.Ordinal) || file.StartsWith("Pouch" + actor + ".pack", StringComparison.Ordinal));
            case "Sound":
                return romfsPath == $"Sound/Resource/{actor}.bars.zs" || romfsPath.StartsWith($"Sound/Resource/Stream/Vo_Pl{age}_", StringComparison.Ordinal);
            default:
                return false;
        }
    }

    // ------------------------------------------------------------------ versions of one mod

    static readonly Regex VersionToken = new(@"(?<![A-Za-z0-9])(v\d+(\.\d+)*|test\s?\d+|ver(sion)?\s?\d+(\.\d+)*)(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// A mod name without its version: the text before the first version word ("v11", "test7", "version 2"), with the
    /// punctuation before it dropped. "Some Model (HD) v11 - face edit" -> "Some Model (HD)"; "Some Mod (test7
    /// child v8)" -> "Some Mod". <paramref name="versioned"/>: a version word was found.
    public static string NameStem(string name, out bool versioned)
    {
        var m = VersionToken.Match(name);
        versioned = m.Success;
        string stem = m.Success ? name[..m.Index] : name;
        return stem.TrimEnd(' ', '(', '[', '-', '_', ',', '.').Trim();
    }

    /// The share of the smaller mod's files (by romfs path) that the other mod also ships: 1 when the smaller is a
    /// subset of the other, 0 when they share nothing (or the smaller has no file).
    public static double Overlap(IReadOnlyCollection<string> a, IReadOnlyCollection<string> b, out int shared)
    {
        var (small, big) = a.Count <= b.Count ? (a, b) : (b, a);
        var set = big as HashSet<string> ?? new HashSet<string>(big, StringComparer.OrdinalIgnoreCase);
        shared = small.Count(set.Contains);
        return small.Count == 0 ? 0 : shared / (double)small.Count;
    }

    /// How much of the smaller mod's files two versions of one mod must share to be called so.
    public const double FamilyOverlap = 0.5;

    /// Why two mods are versions of one mod, or null when they aren't. The rule: they have the same ImportedFrom in
    /// their mod.json, or the same name without its version word and at least one of them has a version word; and in
    /// both cases at least half of the smaller mod's files are files of the other too (so two different mods imported
    /// from one package, or two mods that only share a name, are not a family).
    public static string? SameFamily(LibraryMod a, IReadOnlyCollection<string> aFiles, LibraryMod b, IReadOnlyCollection<string> bFiles, out string family, out int shared)
    {
        family = ""; shared = 0;
        string? why = null;
        if (!string.IsNullOrWhiteSpace(a.Info.ImportedFrom) && string.Equals(a.Info.ImportedFrom, b.Info.ImportedFrom, StringComparison.OrdinalIgnoreCase))
        {
            family = a.Info.ImportedFrom!;
            why = $"both were imported from {a.Info.ImportedFrom}";
        }
        else
        {
            string sa = NameStem(a.Name, out bool va), sb = NameStem(b.Name, out bool vb);
            if ((va || vb) && sa.Length >= 3 && sa.Equals(sb, StringComparison.OrdinalIgnoreCase))
            {
                family = sa;
                why = $"both are named {sa}, with a different version";
            }
        }
        if (why == null) return null;
        return Overlap(aFiles, bFiles, out shared) >= FamilyOverlap ? why : null;
    }

    /// The version families among the mods that are on (load order, the highest first): one decision each.
    public static List<PlanDecision> Families(IReadOnlyList<LibraryMod> enabled, Func<LibraryMod, IReadOnlyCollection<string>> filesOf)
    {
        var res = new List<PlanDecision>();
        int n = enabled.Count;
        var group = Enumerable.Range(0, n).ToArray();
        int Find(int i) { while (group[i] != i) i = group[i] = group[group[i]]; return i; }
        var why = new Dictionary<int, (string Family, string Why, int Shared)>();
        var files = enabled.Select(m => (IReadOnlyCollection<string>)new HashSet<string>(filesOf(m), StringComparer.OrdinalIgnoreCase)).ToList();
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
            {
                if (SameFamily(enabled[i], files[i], enabled[j], files[j], out string family, out int shared) is not { } w) continue;
                int a = Find(i), b = Find(j);
                int root = Math.Min(a, b);
                group[a] = root; group[b] = root;
                var had = why.TryGetValue(a, out var x) ? x : why.TryGetValue(b, out var y) ? y : (family, w, 0);
                why.Remove(a); why.Remove(b);
                why[root] = (had.Item1, had.Item2, Math.Max(had.Item3, shared));
            }
        foreach (var g in Enumerable.Range(0, n).GroupBy(Find).Where(g => g.Count() > 1))
        {
            var mods = g.Select(i => enabled[i]).ToList();
            var (family, reason, shared) = why[g.Key];
            var top = mods[0];
            var others = mods.Skip(1).Select(m => m.Name).ToList();
            string names = mods.Count == 2 ? $"{mods[0].Name} and {mods[1].Name}" : string.Join(", ", mods.Take(mods.Count - 1).Select(m => m.Name)) + " and " + mods[^1].Name;
            res.Add(new PlanDecision
            {
                Resource = family, Kind = DecisionKind.VersionFamily, Mods = mods, Outcome = DecisionOutcome.Flagged, Winner = top,
                Losses = others.Select(o => new PlanLoss(o, "the files it shares with " + top.Name, top.Name)).ToList(),
                Reason = $"{names} look like versions of one mod: {reason}, and they share {shared} file(s) (at least half of the smaller one's). " +
                         $"The install treats them as separate mods: {top.Name} is highest in the load order, so its copy of every shared file is used, and the others' files that {top.Name} doesn't ship are installed next to them.",
                Warning = $"{names} look like versions of one mod ({reason}; {shared} shared file(s)) and are {(mods.Count == 2 ? "both" : "all")} on. " +
                          $"In game you get {top.Name}'s copy of the files they share, mixed with the files only the other{(others.Count == 1 ? "" : "s")} ship{(others.Count == 1 ? "s" : "")} " +
                          $"(a body from one version with the face clips, cloth or cutscenes of another). Keep one version on: turn off {string.Join(", ", others)}.",
            });
        }
        return res;
    }

    // ------------------------------------------------------------------ code patches (IPS)

    /// The byte ranges an IPS patch writes ("IPS32": 4-byte offsets, ends "EEOF"; "PATCH": 3-byte offsets, ends
    /// "EOF"), each with its bytes. Null when the file isn't an IPS patch or is cut short.
    public static List<(long Offset, byte[] Data)>? IpsRanges(byte[] b)
    {
        bool wide = b.AsSpan().StartsWith("IPS32"u8);
        if (!wide && !b.AsSpan().StartsWith("PATCH"u8)) return null;
        int ow = wide ? 4 : 3, p = 5;
        var end = wide ? "EEOF"u8 : "EOF"u8;
        var res = new List<(long, byte[])>();
        while (true)
        {
            if (p + ow > b.Length) return null;
            if (b.AsSpan(p, ow).SequenceEqual(end)) return res;
            long off = wide ? BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p)) : (b[p] << 16) | (b[p + 1] << 8) | b[p + 2];
            p += ow;
            if (p + 2 > b.Length) return null;
            int size = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p)); p += 2;
            if (size == 0)
            {
                if (p + 3 > b.Length) return null;
                int count = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p));
                var run = new byte[count];
                Array.Fill(run, b[p + 2]);
                res.Add((off, run)); p += 3;
            }
            else
            {
                if (p + size > b.Length) return null;
                res.Add((off, b[p..(p + size)])); p += size;
            }
        }
    }

    /// The first place two patches write different bytes to; null when they never do (apart, or the same bytes).
    public static long? FirstConflict(List<(long Offset, byte[] Data)> a, List<(long Offset, byte[] Data)> b)
    {
        long? first = null;
        foreach (var (ao, ad) in a)
            foreach (var (bo, bd) in b)
            {
                long from = Math.Max(ao, bo), to = Math.Min(ao + ad.Length, bo + bd.Length);
                for (long x = from; x < to; x++)
                    if (ad[x - ao] != bd[x - bo]) { if (first == null || x < first) first = x; break; }
            }
        return first;
    }

    /// Code patches of two mods that are on, for the same build of the game (the same .ips file name), that write
    /// different bytes to the same place: one decision per pair.
    public static List<PlanDecision> CodePatches(IReadOnlyList<LibraryMod> enabled)
    {
        var res = new List<PlanDecision>();
        var patches = new List<(LibraryMod Mod, string Build, List<(long, byte[])> Ranges)>();
        foreach (var m in enabled)
        {
            string exefs = Path.Combine(m.Folder, "exefs");
            if (!Directory.Exists(exefs)) continue;
            foreach (var f in Directory.EnumerateFiles(exefs, "*.ips", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
                try
                {
                    var fi = new FileInfo(f);
                    if (fi.Length > 16 << 20) continue;
                    if (IpsRanges(File.ReadAllBytes(f)) is { } r) patches.Add((m, Path.GetFileNameWithoutExtension(f), r));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        for (int i = 0; i < patches.Count; i++)
            for (int j = i + 1; j < patches.Count; j++)
            {
                var (a, b) = (patches[i], patches[j]);
                if (a.Mod == b.Mod || !a.Build.Equals(b.Build, StringComparison.OrdinalIgnoreCase)) continue;
                if (FirstConflict(a.Ranges, b.Ranges) is not { } at) continue;
                string build = a.Build.Length > 8 ? a.Build[..8] : a.Build;
                res.Add(new PlanDecision
                {
                    Resource = a.Build, Kind = DecisionKind.CodePatch, Mods = [a.Mod, b.Mod], Outcome = DecisionOutcome.Flagged,
                    Reason = $"{a.Mod.Name} and {b.Mod.Name} each have a code patch for the game build {build}…, and both write the program at 0x{at:X} with different bytes. " +
                             "Each mod's patch is installed in its own folder as it is; code patches are not merged, and the load order doesn't decide which is applied last.",
                    Warning = $"{a.Mod.Name} and {b.Mod.Name} both patch the game's program at 0x{at:X} (build {build}…) with different bytes. Only one of the two changes can be in effect there, " +
                              $"and the emulator decides which, not the load order: one of the mods' code will not work, or the game may crash. Keep one of them on: turn off {b.Mod.Name}.",
                });
            }
        return res;
    }

    // ------------------------------------------------------------------ clip swaps the character doesn't play

    /// Clip swaps ("Swap animation…") a mod that is on recorded (.animation-swaps.json) in a game set its character
    /// doesn't play in this load order: a swap (the mod's own, or one above it) plays a renamed copy of the set in
    /// its place (Import.Anim.PlayedSets), so the recorded animations don't change anything in game. Before 1.5.4's
    /// review the clip swap wrote the game's set even in a mod holding a swap (B2); such mods are flagged here. One
    /// decision per mod and set.
    /// <param name="recordOf">a mod's record: set (romfs path) -> clip -> what it plays now</param>
    /// <param name="playedInstead">the load order's redirects (PlayedSets.InLoadOrder): game set -> the copy played</param>
    public static List<PlanDecision> ClipSwapsNotPlayed(IReadOnlyList<LibraryMod> enabled, Func<LibraryMod, IReadOnlyDictionary<string, Dictionary<string, string>>> recordOf,
                                                        IReadOnlyDictionary<string, Import.Anim.PlayedSets.Played> playedInstead)
    {
        var res = new List<PlanDecision>();
        foreach (var m in enabled)
            foreach (var (set, clips) in recordOf(m).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (clips.Count == 0 || !playedInstead.TryGetValue(set, out var p) || !p.Redirected) continue;
                string name = Path.GetFileName(set).Split('.')[0], copy = Path.GetFileName(p.Path).Split('.')[0];
                string by = enabled.FirstOrDefault(x => p.ModRoot != null && Workspace.PathsEqual.Same(x.Folder, p.ModRoot))?.Name ?? "a swap";
                string list = string.Join(", ", clips.Keys.Order(StringComparer.Ordinal).Take(6)) + (clips.Count > 6 ? $" and {clips.Count - 6} more" : "");
                res.Add(new PlanDecision
                {
                    Resource = set, Kind = DecisionKind.ClipSwapNotPlayed, Mods = [m], Outcome = DecisionOutcome.Flagged,
                    Reason = $"{m.Name} has swapped animations ({list}) in {name}, but {by} makes {p.Actor} play {copy} in its place, so those animations don't play. The file is installed as it is.",
                    Warning = $"{m.Name}'s swapped animations in {name} ({list}) don't play: {by} swaps {p.Actor}, who plays {copy} instead. " +
                              $"Choose {by} under Into: at the top and use Swap animation… there again (it now writes into {copy}).",
                });
            }
        return res;
    }

    // ------------------------------------------------------------------ the size table

    /// The mods that ship a size table of their own (romfs/System/Resource/ResourceSizeTable.*): it is never installed.
    public static List<LibraryMod> OwnSizeTables(IReadOnlyList<LibraryMod> enabled)
    {
        var res = new List<LibraryMod>();
        foreach (var m in enabled)
        {
            string dir = Path.Combine(m.Romfs, "System", "Resource");
            try { if (Directory.Exists(dir) && Directory.EnumerateFiles(dir, "ResourceSizeTable.*").Any()) res.Add(m); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return res;
    }

    /// The decision on the size table: always the studio's own, rebuilt from the files as installed.
    public static PlanDecision SizeTable(IReadOnlyList<LibraryMod> enabled, bool haveData, int mergedFiles)
    {
        var own = OwnSizeTables(enabled);
        return new PlanDecision
        {
            Resource = "System/Resource/ResourceSizeTable", Kind = DecisionKind.SizeTable, Mods = own, Outcome = DecisionOutcome.Rebuilt,
            Reason = (haveData
                         ? "The studio builds one size table (RESTBL) at install, from every file as it is installed"
                         : "The size table (RESTBL) can't be built: neither your game dump nor the RESTBL Calculator's data is set in Settings, so the one already installed is left as it is and files that grew may not load") +
                     (mergedFiles > 0 ? $"; the {mergedFiles} file(s) the plan merged are sized as merged, from the studio's own folder ({Deployer.MergedFolder})" : "") + "." +
                     (own.Count > 0 ? $" {string.Join(", ", own.Select(m => m.Name))} ship{(own.Count == 1 ? "s" : "")} a size table of {(own.Count == 1 ? "its" : "their")} own, which is left out: it would replace the merged one." : ""),
        };
    }
}
