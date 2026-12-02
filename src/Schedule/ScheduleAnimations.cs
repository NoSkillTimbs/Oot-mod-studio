using OotModStudio.Catalog;
using OotModStudio.Import.Anim;
using OotModStudio.Import.Write;
using OotModStudio.Mods;

namespace OotModStudio.Schedule;

/// The sequence and clip tables of one character as one mod has them: the lower layer of
/// <see cref="CharacterAnimations"/>, which is what the app asks.
/// The sequences come from the character's sequence file: its actor pack's ASRef (own or inherited through
/// $parent) names AS/&lt;name&gt;.root.asb, read by <see cref="AsbFile"/>. The clips come from the animation sets its
/// AnimationRef lists. Every file is read through <see cref="ModdedRomfs"/> (the mod's copy in preference to the
/// game's) and kept by its stamp, so asking again reads nothing until a file changes.
/// Only when a character has no readable sequence file are the clips of a name guessed from the clip names
/// ("Act_Find_D" -> Act_Find_St_D, Act_Find_Wait_D, Act_Find_Ed_D); <see cref="HasSequences"/> is false then.
public sealed class ScheduleAnimations
{
    /// The character's animation sets (romfs paths).
    public IReadOnlyList<string> Archives { get; }
    readonly Dictionary<string, (string Archive, int Frames, bool Loop)> _clips = new(StringComparer.Ordinal);

    /// The character's sequence file, when it has one that could be read.
    public AsbFile? Sequences { get; private set; }
    /// Its romfs path (AS/….root.asb.zs); set even when the file couldn't be read.
    public string? SequenceFile { get; private set; }
    /// True when the sequence file read is the mod's copy.
    public bool SequenceFileFromMod { get; private set; }
    /// Why the sequence file wasn't read, when it wasn't.
    public string? SequenceProblem { get; private set; }
    /// The character's model (from its actor pack), null when it can't be told.
    public string? ModelPath { get; private set; }
    /// The stamp of every file this was read from, in reading order: equal stamps mean the same answers.
    public IReadOnlyList<string> Stamps { get; private set; } = [];

    ScheduleAnimations(IReadOnlyList<string> archives) => Archives = archives;

    public IEnumerable<string> ClipNames => _clips.Keys;
    public (string Archive, int Frames, bool Loop)? Clip(string name) => _clips.TryGetValue(name, out var c) ? c : null;

    /// True when the sequences are known from the character's sequence file; false = names are matched to clips by
    /// guessing.
    public bool HasSequences => Sequences != null;
    /// Where the sequence-to-clip answers come from: the sequence file, or "guessed from clip names".
    public string Source => Sequences != null ? SequenceFile + (SequenceFileFromMod ? " (the mod's copy)" : "") : "guessed from clip names" + (SequenceProblem != null ? $" ({SequenceProblem})" : "");

    /// The character's sequence names, sorted; empty when they aren't known.
    public IReadOnlyList<string> SequenceNames => _sequenceNames ??= Sequences?.SequenceNames.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList() ?? [];
    List<string>? _sequenceNames;

    /// Whether the name is one of the character's sequences (false when they aren't known).
    public bool IsSequence(string name) => Sequences?.Command(name) != null;

    /// The clips of a sequence with their roles; empty when the sequences aren't known or it isn't one.
    public IReadOnlyList<AsbSequenceClip> SequenceClips(string sequence) => Sequences?.ClipsOf(sequence) ?? [];

    /// The sequences that play a clip (own path first). Empty when none does, or when the sequences aren't known:
    /// check <see cref="HasSequences"/> before reading "none" as "a schedule can't reach it".
    public IReadOnlyList<string> SequencesPlaying(string clip) => Sequences?.SequencesPlaying(clip) ?? [];

    /// The romfs path of a character's sequence file, from an actor pack's ASRef ("AS/X.root.asb" -> "AS/X.root.asb.zs").
    public static string? SequenceFileOf(ActorInfo? info) =>
        info != null && info.Components.TryGetValue("ASRef", out var r) && r.EndsWith(".asb", StringComparison.Ordinal) ? r + ".zs" : null;

    // ------------------------------------------------------------------ files, kept by stamp

    /// Raised with the romfs path each time a file is really read and unpacked (not when it comes from the cache),
    /// on the thread that reads it. Tests use it to see that nothing is read on the UI thread.
    internal static event Action<string>? FileRead;

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Stamp, object? Value)> Files = new(StringComparer.OrdinalIgnoreCase);

    /// What a file means (<paramref name="parse"/> of its unpacked bytes, null bytes when neither the mod nor the
    /// game has it), read once per stamp. <paramref name="stamp"/> is the stamp taken BEFORE reading, so a file
    /// replaced during the read is read again next time.
    static T Kept<T>(Studio studio, string romfsPath, string? modRoot, string kind, Func<GameFile?, T> parse, out string stamp)
    {
        stamp = ModdedRomfs.Stamp(studio, romfsPath, modRoot);
        // the game's own copy is the same whatever the mod, so every mod without the file shares one entry
        string key = kind + "|" + romfsPath + "|" + (ModdedRomfs.Override(modRoot, romfsPath) != null ? Path.GetFullPath(modRoot!) : "");
        if (Files.TryGetValue(key, out var have) && have.Stamp == stamp) return (T)have.Value!;
        FileRead?.Invoke(romfsPath);
        T value = parse(ModdedRomfs.Read(studio, romfsPath, modRoot));
        Files[key] = (stamp, value);
        return value;
    }

    sealed record ActorFacts(IReadOnlyList<string> Sets, string? SequenceFile, string? ModelPath);
    sealed record ClipRow(string Name, int Frames, bool Loop);
    sealed record SequenceRead(AsbFile? File, string? Problem);

    static ActorFacts Actor(Studio studio, string character, out string stamp)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed.");
        string pack = ActorIndex.PackPath(character);
        // the game's pack, whatever the mod: which sets and sequence file a character uses is the game's to say.
        // The game's actor index answers when it is built (the same reading of the same pack); else the pack read here.
        return Kept(studio, pack, null, "actor", f =>
        {
            var sets = new List<string>();
            if (f == null) return new ActorFacts(sets, null, null);
            try
            {
                var info = ActorIndex.Ready(studio)?.Actor(character) ?? ActorPacks.Read(character, pack, f.Plain, van.Exists);
                foreach (var mp in info?.AnimationResources ?? [])
                    if ($"Model/{mp}.anim.bfres.zs" is var p && van.Exists(p) && !sets.Contains(p)) sets.Add(p);
                return new ActorFacts(sets, SequenceFileOf(info), info?.ModelPath);
            }
            catch { return new ActorFacts(sets, null, null); }
        }, out stamp);
    }

    /// The animation sets a character's actor pack lists (romfs paths), without opening them.
    public static IReadOnlyList<string> SetsOf(Studio studio, string character) => Actor(studio, character, out _).Sets;

    /// The stamps <see cref="For"/> would carry now, without reading any animation set or sequence file (the
    /// actor pack is read the first time): compare with <see cref="Stamps"/> to see whether anything changed.
    public static List<string> StampsFor(Studio studio, string character, string? modRoot)
    {
        var actor = Actor(studio, character, out string packStamp);
        var res = new List<string> { packStamp };
        foreach (var a in actor.Sets) res.Add(ModdedRomfs.Stamp(studio, a, modRoot));
        if (actor.SequenceFile != null) res.Add(ModdedRomfs.Stamp(studio, actor.SequenceFile, modRoot));
        return res;
    }

    public static ScheduleAnimations For(Studio studio, string character, string? modRoot = null)
    {
        if (string.IsNullOrWhiteSpace(modRoot)) modRoot = null;
        var actor = Actor(studio, character, out string packStamp);
        var stamps = new List<string> { packStamp };
        var sa = new ScheduleAnimations(actor.Sets) { ModelPath = actor.ModelPath };
        foreach (var a in actor.Sets)
        {
            var rows = Kept(studio, a, modRoot, "clips", f =>
            {
                try { return f == null ? [] : Fska.ReadAll(new BfresImage(f.Plain)).Select(c => new ClipRow(c.Name, c.FrameCount, c.Loop)).ToList(); }
                catch { return new List<ClipRow>(); }
            }, out string stamp);
            stamps.Add(stamp);
            foreach (var c in rows) sa._clips.TryAdd(c.Name, (a, c.Frames, c.Loop));
        }
        if (actor.SequenceFile is { } asb)
        {
            sa.SequenceFile = asb;
            var read = Kept(studio, asb, modRoot, "sequences", f =>
            {
                if (f == null) return new SequenceRead(null, $"{asb} is not in the game");
                try { return new SequenceRead(AsbFile.Parse(f.Plain), null); }
                catch (Exception e) { return new SequenceRead(null, $"{asb} couldn't be read: {e.Message}"); }
            }, out string stamp);
            stamps.Add(stamp);
            sa.Sequences = read.File;
            sa.SequenceProblem = read.Problem;
            sa.SequenceFileFromMod = ModdedRomfs.Override(modRoot, asb) != null;
        }
        else sa.SequenceProblem = "the character names no sequence file";
        sa.Stamps = stamps;
        return sa;
    }

    /// The clips a sequence plays on its own path, in play order (from the sequence file). Without a sequence file:
    /// a guess by name, see <see cref="GuessClipsFor"/>.
    public List<string> ClipsFor(string animation)
    {
        if (Sequences != null)
            return Sequences.ClipsOf(animation).Where(c => c.Role == AsbClipRole.Main && !c.FromParameter).Select(c => c.Clip).ToList();
        return GuessClipsFor(animation);
    }

    /// A GUESS, used only when the character has no sequence file: the clips whose name is the AS name itself, or
    /// the AS name with one more word in it (St / Wait / Ed / Loop / Talk …).
    public List<string> GuessClipsFor(string animation)
    {
        if (_clips.ContainsKey(animation)) return [animation];
        var t = animation.Split('_');
        var res = new List<string>();
        foreach (var name in _clips.Keys)
        {
            var c = name.Split('_');
            if (c.Length != t.Length + 1) continue;
            for (int skip = 0; skip < c.Length; skip++)
            {
                bool ok = true;
                for (int i = 0, j = 0; i < c.Length && ok; i++) { if (i == skip) continue; ok = c[i] == t[j++]; }
                if (ok) { res.Add(name); break; }
            }
        }
        return res.OrderBy(Rank).ThenBy(x => x, StringComparer.Ordinal).ToList();
        static int Rank(string n) => n.Contains("_St") ? 0 : n.Contains("_Wait") || n.Contains("_Loop") ? 1 : n.Contains("_Ed") ? 2 : 3;
    }

    /// Seconds the animation sequence needs to be seen once, at 30 fps. From the sequence file: the one-shot clips
    /// of its own path (sequential ones added up, the longest of each choice) plus one pass of its longest looping
    /// clip. Guessed: the start clip plus one pass of the loop clip.
    public double? Seconds(string animation)
    {
        if (Sequences != null)
        {
            if (!IsSequence(animation)) return null;
            int once = Sequences.PassFrames(animation, c => _clips.TryGetValue(c, out var k) && !k.Loop ? k.Frames : null) ?? 0;
            int loop = Sequences.ClipsOf(animation).Where(c => c.Role == AsbClipRole.Main && !c.FromParameter)
                .Select(c => _clips.TryGetValue(c.Clip, out var k) && k.Loop ? k.Frames : 0).DefaultIfEmpty(0).Max();
            return once + loop > 0 ? (once + loop) / 30.0 : null;
        }
        var clips = GuessClipsFor(animation);
        if (clips.Count == 0) return null;
        return clips.Where(c => !c.Contains("_Ed")).Sum(c => _clips[c].Frames) / 30.0;
    }
}
