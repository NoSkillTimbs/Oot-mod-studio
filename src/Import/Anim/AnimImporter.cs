using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Anim;

public sealed record AnimImportRequest
{
    /// An FBX/GLB/DAE/.blend/.hkx file, or a game archive ("Model/X.anim.bfres.zs") with <see cref="SourceModel"/> set.
    /// A file on disk named *.anim.bfres.zs is a mod's copy of a game archive (an imported clip as the source).
    public required string Source { get; init; }
    /// The clip in the source (name or index); null = the first.
    public string? SourceClip { get; init; }
    /// For a game clip source: the model it was made for (romfs path).
    public string? SourceModel { get; init; }
    /// For an .hkx source: the skeleton.hkx it plays on (null = found next to the animation, see Hkx.HkxSkeletonFinder).
    public string? HkxSkeleton { get; init; }
    /// The character the clip is for (romfs model path, e.g. Model/Npc_Hylia_MF_001.Npc_Hylia_MF_001.bfres.zs).
    public required string TargetModel { get; init; }
    /// The character's animation archive the clip goes into (romfs path).
    public required string TargetArchive { get; init; }
    /// Replace this clip (the game plays clips by name, so the new motion plays wherever it did), or null to add.
    public string? Replace { get; init; }
    /// The new clip's name when adding (default: the source clip's name).
    public string? Name { get; init; }
    /// Whether the clip loops; on by default (as the animation menus show it).
    public bool Loop { get; init; } = true;
    public bool InPlace { get; init; }
    /// Point limbs where the source's point (for sources whose rest pose differs from the character's).
    public bool MatchRestPose { get; init; }
    public float? HeightRatio { get; init; }
    /// For one of two characters animated together (<see cref="DuoImport"/>): the space they share, which of the file's
    /// figures this one is, and the length both clips get.
    public DuoSpace? Duo { get; init; }
    public int Figure { get; init; }
    public int? Frames { get; init; }
    public Dictionary<string, string> BoneOverrides { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class AnimImportResult
{
    public required FskaClip Clip { get; init; }
    public required byte[] ArchivePlain { get; set; }
    /// The set as it was when the clip was put in (unpacked).
    public required byte[] BuiltFrom { get; set; }
    public required RetargetResult Retarget { get; init; }
    public required PreviewModel Target { get; init; }
    /// The written clip, loaded back through the preview's loader (what the Characters tab plays).
    public required SkeletalClip Loaded { get; init; }
    public required AnimationArchive Archive { get; set; }
    /// Worst bone stretch while playing (ClipHealth.Distortion), 0 = none.
    public float Stretch { get; init; }
    /// How closely the game bones follow the source limbs (file sources only).
    public AnimFidelity.Report? Fidelity { get; init; }
    public List<string> Notes { get; } = [];
    public string? WrittenTo { get; set; }
    public string? BackedUp { get; set; }
    /// The mod whose copy of the set the clip was added to (its other imports are kept), or null when it was built
    /// on the game's own set. <see cref="AnimImporter.Write"/> refuses another mod: writing this set there would
    /// replace that mod's set and drop the imports it has.
    public string? BuiltOnMod { get; init; }
    /// The set the clip is in (romfs path).
    public string? Set { get; init; }
    /// The set the request named, when the character plays another one in the mod (<see cref="ShownModel.SetOf"/>).
    public string? AskedSet { get; init; }
    /// Where a write to <paramref name="romfsPath"/> goes: the played set for the one that was asked for.
    public string GoesInto(string romfsPath) => Set != null && romfsPath == AskedSet ? Set : romfsPath;
    /// The game clip this result replaces (the request's Replace); null when the clip was added under a new name.
    public string? Replaced { get; init; }
    /// For a replaced clip: what it plays now, in words (the mod's record of it, <see cref="ClipSwap.Record"/>).
    public string? Plays { get; set; }
    /// After <see cref="AnimImporter.Write"/> of a replaced clip: why the mod's record of it wasn't written (the clip
    /// is written either way, but gets no ⇄ mark); null when it was.
    public string? RecordProblem { get; set; }
}

/// Animation import: read a clip from another source, retarget it onto a game character, encode it as an FSKA and
/// add it to (or replace a clip in) a copy of the character's animation archive.
public static class AnimImporter
{
    /// <param name="cancel">checked between the steps: a build nobody waits for stops (the clip-swap chooser's previews)</param>
    public static AnimImportResult Build(Studio studio, AnimImportRequest q, string? modRoot = null, IProgress<(double, string)>? progress = null, CancellationToken cancel = default)
    {
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        var van = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed.");
        // the model the mod shows: its own import has other bone lengths than the game's character
        string set = ShownModel.SetOf(studio, q.TargetModel, q.TargetArchive, modRoot), shown = ShownModel.FittedTo(studio, q.TargetModel, set, modRoot);
        var target = LoadModel(studio, shown);
        cancel.ThrowIfCancellationRequested();
        progress?.Report((0.15, $"target {target.Name}: {target.Bones.Count} bones"));

        // the archive: the mod's copy when it already has one (imports add up), else the game's
        string? modFile = modRoot != null ? Path.Combine(modRoot, "romfs", set.Replace('/', Path.DirectorySeparatorChar)) : null;
        bool fromMod = modFile != null && File.Exists(modFile);
        var archiveRaw = fromMod ? File.ReadAllBytes(modFile!) : van.Read(set) ?? throw new FileNotFoundException($"{set} isn't in the game files.");
        var plain = Restbl.GameData.IsZstd(archiveRaw) ? studio.Game.Decompress(archiveRaw, set) : archiveRaw;
        var img = new Write.BfresImage(plain);
        var existing = Fska.ReadAll(img);
        cancel.ThrowIfCancellationRequested();

        RetargetResult rt;
        AnimFidelity.Report? fidelity = null;
        string plays;
        if (q.Source.EndsWith(".anim.bfres.zs", StringComparison.OrdinalIgnoreCase))
        {
            // a game archive, or (a file on disk) a mod's copy of one: an imported clip as the source
            var src = q.SourceModel != null && q.SourceModel != shown ? LoadModel(studio, q.SourceModel) : shown != q.TargetModel && !File.Exists(q.Source) ? LoadModel(studio, q.TargetModel) : target;
            var raw = File.Exists(q.Source) ? File.ReadAllBytes(q.Source) : van.Read(q.Source) ?? throw new FileNotFoundException(q.Source);
            var arc = AnimationArchive.Load(studio.Game.Decompress(raw, q.Source));
            var gc = (q.SourceClip != null ? arc.FindSkeletal(q.SourceClip) ?? (int.TryParse(q.SourceClip, out int gi) && gi < arc.Skeletal.Count ? arc.Skeletal[gi] : null) : arc.Skeletal.FirstOrDefault())
                     ?? throw new ArgumentException($"{q.Source} has no clip {q.SourceClip}; it has {string.Join(", ", arc.Skeletal.Take(10).Select(c => c.Name))}…");
            if (q.Duo != null || q.MatchRestPose && src != target)
            {
                // one of two animated together goes to its place beside the other, a game clip as a file's
                var gsk = SourceSkeleton.FromGame(src, gc);
                var gsc = gsk.Clips[0];
                if (q.Duo != null) (gsk, gsc) = DuoImport.Side(gsk, gsc, 0, q.Frames, target);
                rt = AnimRetarget.Retarget(gsk, gsc, target, new RetargetOptions { Duo = q.Duo, InPlace = q.InPlace, HeightRatio = q.HeightRatio, MatchRestPose = q.MatchRestPose });
                var fid = AnimFidelity.Measure(gsk, gsc, rt, absolute: q.MatchRestPose);
                fidelity = fid;
                rt.Notes.Add($"follows the source: {fid.Segments} limb segments, mean {fid.MeanDegrees:0.#}° off, worst {fid.MaxDegrees:0.#}° ({fid.Worst})");
            }
            else rt = AnimRetarget.FromGameClip(gc, src, target);
            plays = $"{gc.Name} ({Path.GetFileName(q.Source).Split('.')[0]})";
        }
        else
        {
            var sk = SourceAnimationReader.Load(q.Source, progress, q.HkxSkeleton);
            if (sk.Clips.Count == 0) throw new InvalidDataException($"{Path.GetFileName(q.Source)} has no animations.");
            var sc = q.SourceClip == null ? sk.Clips[0]
                   : sk.Clips.FirstOrDefault(c => c.Name.Equals(q.SourceClip, StringComparison.OrdinalIgnoreCase))
                     ?? (int.TryParse(q.SourceClip, out int si) && si < sk.Clips.Count ? sk.Clips[si] : null)
                     ?? throw new ArgumentException($"No animation '{q.SourceClip}'; the file has: {string.Join(", ", sk.Clips.Select(c => c.Name))}");
            if (q.Duo != null) (sk, sc) = DuoImport.Side(sk, sc, q.Figure, q.Frames, target);
            var opt = new RetargetOptions { Duo = q.Duo, InPlace = q.InPlace, HeightRatio = q.HeightRatio, MatchRestPose = q.MatchRestPose };
            foreach (var kv in q.BoneOverrides) opt.Overrides[kv.Key] = kv.Value;
            rt = AnimRetarget.Retarget(sk, sc, target, opt);
            var fid = AnimFidelity.Measure(sk, sc, rt, absolute: q.MatchRestPose);
            fidelity = fid;
            rt.Notes.Add($"follows the source: {fid.Segments} limb segments, mean {fid.MeanDegrees:0.#}° off, worst {fid.MaxDegrees:0.#}° ({fid.Worst})");
            foreach (var w in sk.Warnings) rt.Notes.Add(w);
            rt.Notes.Insert(0, $"source: {Path.GetFileName(q.Source)} '{sc.Name}', {sc.FrameCount} frames ({sc.Seconds:0.##} s), {sk.Joints.Count} joints, {sk.Space}");
            plays = $"{sc.Name} ({Path.GetFileName(q.Source)})";
            if (!q.MatchRestPose && q.Source.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase))
                rt.Notes.Add("tip: an .hkx file's rest pose and bone axes differ from the game's; Match rest pose (--match-rest) follows the source's limbs much more closely");
        }
        cancel.ThrowIfCancellationRequested();
        progress?.Report((0.6, "encoding"));

        string name = q.Replace ?? q.Name ?? Sanitize(rt.SourceClip);
        var template = (q.Replace != null ? existing.FirstOrDefault(c => c.Name == q.Replace) : null)
                       ?? existing.FirstOrDefault(c => c.Name == "Wait") ?? existing.OrderByDescending(c => c.Bones.Count).FirstOrDefault();
        if (q.Replace != null && !existing.Any(c => c.Name == q.Replace)) throw new ArgumentException($"{q.TargetArchive} has no clip '{q.Replace}'.");
        var clip = FskaEncoder.Encode(rt, name, template, new FskaEncoder.Options { Loop = q.Loop });
        // a swap's copy of the set leaves some tracks unbound (bones the new model rests turned): the new clip too
        int leftOut = PlayedSets.LeaveOut(clip, PlayedSets.Unbound(existing));
        var edit = new AnimArchiveWriter.Edit(q.Replace, clip);
        var outPlain = AnimArchiveWriter.Patch(plain, [edit]);

        // load it back the way the preview does and measure stretch
        var loaded = AnimationArchive.Load(outPlain, Path.GetFileName(set));
        var sk2 = loaded.FindSkeletal(name) ?? throw new InvalidOperationException("internal: the written clip didn't load back");
        float stretch = ClipHealth.Distortion(sk2, ClipBinding.Same(sk2, target), target);
        var res = new AnimImportResult { Fidelity = fidelity, Clip = clip, ArchivePlain = outPlain, Retarget = rt, Target = target, Loaded = sk2, Archive = loaded, Stretch = stretch,
                                         BuiltFrom = plain, BuiltOnMod = fromMod ? Path.GetFullPath(modRoot!) : null, Set = set, AskedSet = q.TargetArchive, Replaced = q.Replace, Plays = q.Replace != null ? plays : null };
        res.Notes.AddRange(rt.Notes);
        res.Notes.Add($"clip '{name}': {clip.FrameCount} frames, {clip.Bones.Count} bones, {clip.CurveCount} curves, {clip.Bones.Sum(b => b.Curves.Sum(c => c.Count))} keys; {(q.Replace != null ? "replaces the game's clip of that name" : "added as a new clip")}{(fromMod ? " (in the mod's copy of the archive)" : "")}");
        if (set != q.TargetArchive) res.Notes.Add($"the mod's character plays its own copy, {Path.GetFileName(set).Split('.')[0]}: the clip goes in there");
        if (stretch > ClipHealth.Threshold) res.Notes.Add($"warning: bones stretch by up to {stretch:P0} while it plays");
        if (leftOut > 0) res.Notes.Add($"{leftOut} track(s) left unbound, as the swap's copy of the set leaves them ({string.Join(", ", PlayedSets.Unbound(existing).Order(StringComparer.Ordinal).Take(6))})");
        if (q.Replace == null) res.Notes.Add(NewNameNote);
        return res;
    }

    /// What a clip under a new name needs before a schedule can play it.
    public const string NewNameNote = "note: the game starts clips from its sequences (AS/….root.asb) by name, so a clip under a new name plays only once a sequence names it. " +
        "To use it in a schedule: Schedules tab, pick the character, open Imported in Storage and use New node, which binds it to a spare sequence. Replace a clip instead to change what the character does wherever that clip plays.";

    /// True when the result may be written into <paramref name="modRoot"/>: it was built on the game's set and that mod
    /// has no copy of the set yet, or it was built on that mod's own copy. False means the write would replace a set
    /// holding imports the result doesn't have.
    public static bool CanWriteTo(AnimImportResult r, string romfsPath, string modRoot, out string why)
    {
        string root = Path.GetFullPath(modRoot); romfsPath = r.GoesInto(romfsPath);
        bool modHasSet = File.Exists(Path.Combine(root, "romfs", romfsPath.Replace('/', Path.DirectorySeparatorChar)));
        if (r.BuiltOnMod is { } from && !from.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            why = $"This animation was added to the copy of {Path.GetFileName(romfsPath).Split('.')[0]} in {Path.GetFileName(from.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}; " +
                  $"writing it into {Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))} would replace that mod's set{(modHasSet ? " and drop the animations imported into it" : "")}. Build again with that mod chosen.";
            return false;
        }
        if (r.BuiltOnMod == null && modHasSet)
        {
            why = $"{Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))} already has its own copy of {Path.GetFileName(romfsPath).Split('.')[0]} (with its own imports); this animation was added to the game's set, " +
                  "so writing it would drop them. Build again with that mod chosen, so the animation is added to its copy.";
            return false;
        }
        why = "";
        return true;
    }

    /// Writes the archive into the mod through <see cref="ModWrites"/> (the mod's previous copy is backed up first)
    /// and returns the file. Throws <see cref="InvalidOperationException"/> when the result was built on another
    /// mod's set, or on the game's while this mod has its own (see <see cref="CanWriteTo"/>).
    /// The clip goes into the mod's set as it is now: what was saved into it since the build stays.
    public static string Write(Studio studio, AnimImportResult r, string romfsPath, ModTarget mod) => SetChanges.Alone(mod, () => WriteIn(studio, r, romfsPath, mod));

    static string WriteIn(Studio studio, AnimImportResult r, string romfsPath, ModTarget mod)
    {
        romfsPath = r.GoesInto(romfsPath);
        if (!CanWriteTo(r, romfsPath, mod.Root, out var why)) throw new InvalidOperationException(why);
        if (File.Exists(mod.FileFor(romfsPath)) && SetChanges.Plain(studio, mod, romfsPath) is { } now && !now.AsSpan().SequenceEqual(r.BuiltFrom) && !now.AsSpan().SequenceEqual(r.ArchivePlain))
        {
            r.ArchivePlain = AnimArchiveWriter.Patch(now, [new AnimArchiveWriter.Edit(r.Replaced, r.Clip)]);
            r.Archive = AnimationArchive.Load(r.ArchivePlain, Path.GetFileName(romfsPath));
            r.BuiltFrom = now;
        }
        var w = ModWrites.Write(studio, mod, romfsPath, r.ArchivePlain);
        r.BackedUp = w.Backup;
        r.WrittenTo = w.File;
        // a replaced clip: the mod notes what it plays now (the Characters tab's mark says it). Only recorded clips are
        // marks (B8), so every replace is recorded: Swap animation…, the import window's "Replace the clip", --replace
        r.RecordProblem = RecordReplaced(mod.Root, romfsPath, r.Replaced, r.Plays, r.Clip.Name);
        if (r.RecordProblem != null) r.Notes.Add("warning: " + r.RecordProblem);
        return w.File;
    }

    /// The record of a written clip (<see cref="ClipSwap.Record"/>), a replaced one or one added under its own name: what
    /// it plays, said by <paramref name="plays"/> or else by its name. Null when recorded, else why it wasn't.
    internal static string? RecordReplaced(string modRoot, string romfsPath, string? replaced, string? plays, string clipName) =>
        ClipSwap.Record(modRoot, romfsPath, replaced ?? clipName, plays ?? clipName);

    /// <see cref="Build"/> for a clip going into <paramref name="mod"/>: on the set the character (<paramref name="actors"/>)
    /// plays there. A swap's or import's renamed copy is played in place of the game's set, where the clip would never play.
    public static AnimImportResult BuildInto(Studio studio, AnimImportRequest q, ModTarget mod, IEnumerable<string>? actors, IProgress<(double, string)>? progress = null, CancellationToken cancel = default)
    {
        var played = PlayedSets.For(studio, mod.Root).Where(q.TargetArchive, actors);
        cancel.ThrowIfCancellationRequested();
        if (played.Redirected && !File.Exists(mod.FileFor(played.Path)))
            throw new FileNotFoundException($"“{mod.Name}” makes this character play {Path.GetFileName(played.Path).Split('.')[0]} in place of {Path.GetFileName(played.GameSet).Split('.')[0]}, but has no copy of it: swap the character again first. Nothing was changed.");
        return Build(studio, q with { TargetArchive = played.Path }, mod.Root, progress, cancel);
    }

    public static string Write(Studio studio, AnimImportResult r, string romfsPath, string modRoot) => Write(studio, r, romfsPath, ModWrites.For(studio, modRoot));

    public static PreviewModel LoadModel(Studio studio, string romfsPath)
    {
        var raw = File.Exists(romfsPath) ? File.ReadAllBytes(romfsPath) : studio.Vanilla?.Read(romfsPath) ?? throw new FileNotFoundException(romfsPath);
        var plain = Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, romfsPath) : raw;
        return PreviewModelLoader.Load(plain, Path.GetFileName(romfsPath).Split('.')[0]);
    }

    public static string Sanitize(string s)
    {
        var chars = s.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
        var r = new string(chars).Trim('_');
        return r.Length == 0 ? "Imported" : r;
    }

    /// Animation archives a character can use: its own (Model/&lt;Name&gt;*.anim.bfres.zs) plus the ones its actor's
    /// AnimationParam lists, when the catalog knows them.
    public static List<string> ArchivesFor(Studio studio, string modelRomfsPath)
    {
        var van = studio.Vanilla;
        if (van == null) return [];
        string stem = Path.GetFileName(modelRomfsPath).Split('.')[0];
        var res = van.Paths.Where(p => p.StartsWith("Model/" + stem, StringComparison.Ordinal) && p.EndsWith(".anim.bfres.zs", StringComparison.Ordinal)).ToList();
        // shared rigs: Npc_Hylia_MF_001 also plays Npc_Hylia_MF_Animation
        var parts = stem.Split('_');
        for (int k = parts.Length - 1; k >= 2; k--)
        {
            string p = "Model/" + string.Join('_', parts.Take(k)) + "_Animation.anim.bfres.zs";
            if (van.Exists(p) && !res.Contains(p)) res.Add(p);
        }
        return res.OrderBy(p => p, StringComparer.Ordinal).ToList();
    }
}
