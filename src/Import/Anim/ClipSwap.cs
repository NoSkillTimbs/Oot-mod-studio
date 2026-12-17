using System.Security.Cryptography;
using System.Text.Json;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Anim;

/// "Swap animation…" (Characters › Base animations): one of a character's animations replaced by another, in the
/// working mod's copy of the set. The clip keeps its name and its place in the set (the game plays clips by name),
/// so only the motion changes. The windowless rules are here: which animations the chooser offers and in what
/// order, the import request a choice becomes (<see cref="AnimImporter"/> does the retarget and the write), when
/// the swap is refused, which clips of a mod's set are replaced, and putting one clip back to the game's.
public static class ClipSwap
{
    public enum SourceKind { Game, Imported }

    /// One animation the chooser offers.
    /// <param name="Archive">the set it is in (romfs path)</param>
    /// <param name="Model">the model it was made for (romfs path); null: the character's own skeleton</param>
    /// <param name="Owner">whose it is, as the lists name characters ("This character" rows carry the character's name)</param>
    /// <param name="Own">one of the character's own sets (listed first)</param>
    /// <param name="File">an imported clip: the mod's copy of the set it is in</param>
    /// <param name="Mod">an imported clip: the mod that has it</param>
    public sealed record Choice(SourceKind Kind, string Archive, string Clip, int Frames, bool Loop, string? Model, string Owner, string OwnerId, bool Own, string? File = null, string? Mod = null)
    {
        public string SetName => Path.GetFileName(Archive).Split('.')[0];
        /// The "Character" column: whose animation it is.
        public string Whose => Kind == SourceKind.Imported ? $"Imported · {Mod}" : Own ? "This character" : Owner;
        /// Whose animation it is and the set (what the search box reads).
        public string From => Whose + " · " + ShortSet(SetName);
        /// The game's names, for the tooltip.
        public string Tip => $"{Archive} · {Clip}" + (Own ? "" : $"\nmade for {OwnerId}") + (File != null ? $"\nin {File}" : "");
        /// What a replaced clip is said to play now: "Run" (the character's own), "Run (Malon)" (another's), "Run (imported)".
        public string Plays => Kind == SourceKind.Imported ? $"{Clip} (imported)" : Own ? Clip : $"{Clip} ({Owner})";
    }

    static string ShortSet(string name) => name.Replace("_Animation", "").Replace("Player_Adult_", "Adult ").Replace("Player_Child_", "Child ");

    /// The model file of an entry the game loads packed (.bfres.zs), else its first file.
    public static string? ModelPath(CatalogEntry e) =>
        e.ModelPaths.FirstOrDefault(p => p.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase) && !p.Contains(".anim.", StringComparison.OrdinalIgnoreCase))
        ?? e.ModelPaths.FirstOrDefault(p => !p.Contains(".anim.", StringComparison.OrdinalIgnoreCase));

    /// The game animations offered in place of <paramref name="replaced"/>: the character's own sets first (the
    /// replaced clip's set before the others, cutscene sets last, as the clip list orders them), then every other
    /// character's, by character name. The replaced clip itself isn't offered. A set several characters share is
    /// listed once, under the first of them.
    public static List<Choice> GameChoices(GameCatalog catalog, CatalogEntry who, ClipRef replaced)
    {
        var res = new List<Choice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var own = catalog.ArchivesFor(who).Where(a => a.Error == null && seen.Add(a.Path)).ToList();
        foreach (var a in own.OrderBy(a => a.Path != replaced.Archive.Path).ThenBy(a => a.Cutscene != null).ThenBy(a => a.Name, StringComparer.Ordinal))
            foreach (var c in a.Clips.OrderBy(c => c.Name, StringComparer.Ordinal))
            {
                if (a.Path == replaced.Archive.Path && c.Name == replaced.Clip.Name) continue;
                res.Add(new Choice(SourceKind.Game, a.Path, c.Name, c.Frames, c.Loop, null, who.DisplayName, who.Id, true));
            }
        foreach (var e in catalog.Entries.Where(e => e.Kind == CatalogKind.Character && e.Error == null && !ReferenceEquals(e, who))
                                         .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Id, StringComparer.Ordinal))
        {
            if (ModelPath(e) is not { } model) continue;
            foreach (var a in catalog.ArchivesFor(e, includeCompatible: false).Where(a => a.Error == null).OrderBy(a => a.Cutscene != null).ThenBy(a => a.Name, StringComparer.Ordinal))
            {
                if (!seen.Add(a.Path)) continue;
                foreach (var c in a.Clips.OrderBy(c => c.Name, StringComparer.Ordinal))
                    res.Add(new Choice(SourceKind.Game, a.Path, c.Name, c.Frames, c.Loop, model, e.DisplayName, e.Id, false));
            }
        }
        return res;
    }

    /// The imported animations offered: the clips mods added to the character's sets (the "Imported animations"
    /// list), by set and name. <paramref name="imported"/>: each with the mod's file it is in and that mod's name.
    public static List<Choice> ImportedChoices(CatalogEntry who, IEnumerable<(ClipRef Clip, string File, string Mod)> imported) =>
        imported.OrderBy(i => i.Clip.Archive.Name, StringComparer.Ordinal).ThenBy(i => i.Clip.Clip.Name, StringComparer.Ordinal)
                .Select(i => new Choice(SourceKind.Imported, i.Clip.Archive.Path, i.Clip.Clip.Name, i.Clip.Clip.Frames, i.Clip.Clip.Loop, null, who.DisplayName, who.Id, true, i.File, i.Mod)).ToList();

    /// What the chooser's search box keeps: every word must be in the animation's name, its character's or its set's.
    public static List<Choice> Filter(IReadOnlyList<Choice> choices, string search)
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return [.. choices];
        return choices.Where(c => words.All(w => c.Clip.Contains(w, StringComparison.OrdinalIgnoreCase) || c.From.Contains(w, StringComparison.OrdinalIgnoreCase)
                                                 || c.OwnerId.Contains(w, StringComparison.OrdinalIgnoreCase) || c.SetName.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// The import a choice becomes: the chosen clip retargeted onto the character and written over
    /// <paramref name="replaced"/> in its set, under the same name. The replaced clip's loop setting is kept (the
    /// game expects that clip to loop or not, whatever now moves in it).
    /// <paramref name="writeTo"/>: the set the character plays, when a swap's copy is played in place of the replaced
    /// clip's game set (<see cref="PlayedSets"/>); null: the game set itself.
    public static AnimImportRequest Request(string targetModel, ClipRef replaced, Choice c, string? writeTo = null) => new()
    {
        Source = c.File ?? c.Archive, SourceClip = c.Clip, SourceModel = c.Model,
        TargetModel = targetModel, TargetArchive = writeTo ?? replaced.Archive.Path, Replace = replaced.Clip.Name, Loop = replaced.Clip.Loop,
    };

    /// Where the swap of a clip of <paramref name="gameSet"/> is written in the working mod: the set the character
    /// (<paramref name="actors"/>: its actors) plays there. A mod that holds a swap of the character plays the swap's
    /// renamed copy, not the game's set at the game's path (B2).
    public static PlayedSets.Played WhereToWrite(Studio studio, ModTarget working, string gameSet, IEnumerable<string>? actors) =>
        PlayedSets.For(studio, working.Root).Where(gameSet, actors);

    /// Builds the swap of <paramref name="replaced"/> with <paramref name="c"/> for the working mod, on the set the
    /// character plays there (<see cref="WhereToWrite"/>); nothing is written. <paramref name="cancel"/> stops a build
    /// nobody waits for any more (another animation was highlighted).
    public static AnimImportResult Build(Studio studio, string targetModel, ClipRef replaced, Choice c, ModTarget working, IEnumerable<string>? actors = null, CancellationToken cancel = default)
    {
        var played = WhereToWrite(studio, working, replaced.Archive.Path, actors);
        cancel.ThrowIfCancellationRequested();
        if (played.Redirected && !File.Exists(working.FileFor(played.Path)))
            throw new FileNotFoundException($"“{working.Name}” makes this character play {Path.GetFileName(played.Path).Split('.')[0]} in place of {Path.GetFileName(played.GameSet).Split('.')[0]}, but has no copy of it: swap the character again first. Nothing was changed.");
        var r = AnimImporter.Build(studio, Request(targetModel, replaced, c, played.Path), working.Root, cancel: cancel);
        r.Plays = c.Plays;
        return r;
    }

    /// Writes a built swap into the working mod, into the set it was built on (<see cref="AnimImportResult.Set"/>:
    /// the set the character plays), and records it there. Inside a write session. Returns null when the record was
    /// written too, else why not (the swap itself is written either way).
    public static string? Write(Studio studio, AnimImportResult r, ModTarget working)
    {
        AnimImporter.Write(studio, r, r.Set ?? throw new ArgumentException("The result names no set."), working);
        return r.RecordProblem;
    }

    /// The other characters that play this set, so a swap in it changes their animation too: the entries the set
    /// is linked to by name (and the ones the catalog lists as its owners), by name, without <paramref name="who"/>.
    public static List<string> AlsoPlaysFor(GameCatalog catalog, AnimArchive set, CatalogEntry who)
    {
        var owners = new HashSet<string>(set.Owners, StringComparer.OrdinalIgnoreCase);
        return catalog.Entries.Where(e => e.Kind == CatalogKind.Character && !ReferenceEquals(e, who) && e.Id != who.Id
                                          && (owners.Contains(e.Id) || e.LinkedArchives.Contains(set.Name, StringComparer.OrdinalIgnoreCase)))
                              .Select(e => e.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// "also plays for: A, B, C and 4 more" (empty when no one else plays the set).
    public static string AlsoPlaysText(string clip, IReadOnlyList<string> others) =>
        others.Count == 0 ? "" : $"This set is shared: {clip} also plays for: {string.Join(", ", others.Take(6))}{(others.Count > 6 ? $" and {others.Count - 6} more" : "")}. The swap changes it for them too.";

    // ------------------------------------------------------------------ refusals

    /// Bone coverage under which a clip doesn't bind to a skeleton (the clip lists' own limit).
    public const double MinCoverage = 0.3;

    public const string NoClipText = "Highlight an animation in Base animations first: Swap animation… replaces that one.";
    public const string NoWorkingModText = "Pick a working mod first: the swapped animation is written into it. Nothing was changed.";
    public const string NoDumpText = "Set your game dump first: animations are read from it. Nothing was changed.";

    /// Why the swap (or the restore) can't be made, in plain words; null when it can. Nothing is written either way.
    /// <paramref name="holder"/>: the mod whose copy of the set the game loads, when one has it.
    public static string? WhyNot(bool hasDump, ModTarget? working, ModTarget? holder, string who, string setName)
    {
        if (!hasDump) return NoDumpText;
        if (working == null) return NoWorkingModText;
        if (holder != null && !Workspace.PathsEqual.Same(holder.Root, working.Root))
            return $"{who}'s {ShortSet(setName)} set is in “{holder.Name}”, and the game uses that copy; a copy in “{working.Name}” would hide its animations or be hidden by them. " +
                   $"Choose “{holder.Name}” under Into: at the top to swap this animation there. Nothing was changed.";
        return null;
    }

    static string SetName(string path) => ShortSet(Path.GetFileName(path).Split('.')[0]);

    /// A swap in the load order makes the character play a copy of the set that no mod has.
    public static string NoPlayedCopyText(string who, PlayedSets.Played p) =>
        $"A swap makes {who} play {SetName(p.Path)} in place of {SetName(p.GameSet)}, but no mod has that copy, so a swap written into the game's set wouldn't play. " +
        "Swap the character again (it makes the copy), then swap this animation. Nothing was changed.";

    /// After a swap written into a swap's copy of the set: where it went, and what loses it. A re-swap of the
    /// character, or a Position-panel save that re-copies the swap's sets (ModelSwap.WriteAnimSets), makes the copy
    /// again from the game's set; until the swap carries the recorded clips over (PlayedSets.CarryOver), that
    /// drops this one, so the user is told.
    public static string WrittenToCopyText(string who, PlayedSets.Played p) =>
        $"It went into {SetName(p.Path)}, the copy of {SetName(p.GameSet)} {who}'s swap plays. A re-swap of {who} (or a Position-panel save that re-copies the swap's animations) makes that copy again and loses this animation: swap it again afterwards.";

    /// Why a built result can't be used: the source shares too few bones with the character. Null when it can.
    public static string? WhyNotRetargeted(AnimImportResult r, string clip, string who) => WhyNotRetargeted(r.Retarget.Coverage, clip, who);

    /// <param name="coverage">the share of the body bones the importer matched (its RetargetResult.Coverage)</param>
    public static string? WhyNotRetargeted(double coverage, string clip, string who) =>
        coverage < MinCoverage
            ? $"{clip} can't be put on {who}: only {coverage:P0} of the body bones match (its skeleton is too different). Nothing was changed."
            : null;

    /// The importer's notes worth reading before the write: how well it fits, and its warnings.
    public static string NotesText(AnimImportResult r)
    {
        var lines = r.Retarget.Notes.Where(n => !n.StartsWith("source:", StringComparison.Ordinal)).ToList();
        lines.AddRange(r.Notes.Where(n => n.StartsWith("warning:", StringComparison.Ordinal) && !lines.Contains(n)));
        if (r.Stretch <= Preview.Animation.ClipHealth.Threshold) lines.Add("no bone stretch");
        // the importer matches bones by name, so a very different body (a cat's clip on a person) still "matches":
        // its own height ratio says when the source body is far from this one's size
        if (r.Retarget.HeightRatio is > 2f or (> 0f and < 0.5f))
            lines.Add($"caution: it was made for a body {(r.Retarget.HeightRatio > 1 ? $"{r.Retarget.HeightRatio:0.#} times smaller" : $"{1 / r.Retarget.HeightRatio:0.#} times bigger")} than this one, so it may look wrong: watch the preview");
        return string.Join("; ", lines);
    }

    // ------------------------------------------------------------------ what a mod's set replaces

    /// A fingerprint of a clip's motion (its flags, frames, bones, base values and curves): equal for the game's clip
    /// and a copy of it written back through the FSKA writer.
    public static string Fingerprint(FskaClip c)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(c.Name); w.Write(c.Flags); w.Write(c.FrameCount);
            foreach (var i in c.BindIndices) w.Write(i);
            foreach (var b in c.Bones)
            {
                w.Write(b.Name); w.Write(b.Flags);
                foreach (var f in b.Base) w.Write(f);
                foreach (var k in b.Curves)
                {
                    w.Write(k.Flags); w.Write(k.Target); w.Write(k.Start); w.Write(k.End); w.Write(k.Scale); w.Write(k.Offset); w.Write(k.Delta); w.Write(k.Count);
                    w.Write(k.FrameData); w.Write(k.KeyData);
                }
            }
        }
        return Convert.ToHexString(SHA256.HashData(ms.ToArray()));
    }

    static List<FskaClip> Clips(byte[] plain) => Fska.ReadAll(new Write.BfresImage(plain));

    static byte[] Plain(Studio studio, byte[] raw, string romfs) => Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, romfs) : raw;

    static byte[] GamePlain(Studio studio, string set)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed to tell replaced animations from the game's.");
        return Plain(studio, van.Read(set) ?? throw new FileNotFoundException($"{set} isn't in the game files."), set);
    }

    /// The game's clips of a set as fingerprints by name; null when there is nothing to compare with (no dump, or a
    /// set the game doesn't have: a renamed copy a swap made).
    static Dictionary<string, string>? GamePrints(Studio studio, string set) =>
        studio.Vanilla?.Read(set) is { } raw ? Clips(Plain(studio, raw, set)).ToDictionary(c => c.Name, Fingerprint, StringComparer.Ordinal) : null;

    /// The clips a mod's copy of a set replaces, each with what the mod's record says it plays now. Only clips a swap
    /// recorded (<see cref="RecordName"/>) count (B8): a set a player swap bakes at the game's path
    /// (its cutscene sets) or a mod author's own set differs from the game's in every clip without any of them being
    /// a swap. A recorded clip that is the game's again (put back another way) isn't one either. Empty when the mod has
    /// no copy of the set or nothing is recorded for it; then neither the set nor the game's is read. Throws
    /// IOException (a sentence for the user) when the record is there but couldn't be read: which clips are swaps
    /// isn't known.
    /// <paramref name="set"/> may be the game set's path (as the lists name it) or a swap's copy: the clips are read
    /// from the set the mod plays in its place (<see cref="PlayedSets"/>; a mod without actor packs reads none), and
    /// a copy's clips are compared with its game set's.
    public static Dictionary<string, string?> Replaced(Studio studio, string modRoot, string set)
    {
        if (!File.Exists(Path.Combine(modRoot, "romfs", set.Replace('/', Path.DirectorySeparatorChar))) && PlayedSets.PackActors(modRoot).Count == 0)
            return new(StringComparer.Ordinal);
        var record = ReadRecord(modRoot);
        if (record.Unreadable) throw new IOException(record.Problem);
        var all = record.ValueOr([]);
        if (all.Count == 0) return new(StringComparer.Ordinal);
        var played = PlayedSets.For(studio, modRoot).Resolve(set);
        string file = Path.Combine(modRoot, "romfs", played.Path.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(file) || all.GetValueOrDefault(played.Path) is not { Count: > 0 } said) return new(StringComparer.Ordinal);
        var mine = Clips(Plain(studio, File.ReadAllBytes(file), played.Path)).Select(c => (c.Name, PlayedSets.Print(c)));
        return Marks(mine, GamePrints(studio, played.GameSet), said);
    }

    /// <see cref="Replaced"/>'s rule on fingerprints: the clips of <paramref name="mine"/> named in
    /// <paramref name="said"/> (the record for this set), less those whose motion is the game's
    /// (<paramref name="game"/>; null: nothing to compare with, the record alone says): the
    /// <see cref="PlayedSets.ClipKind.Swapped"/> ones of <see cref="PlayedSets.Kinds"/>.
    internal static Dictionary<string, string?> Marks(IEnumerable<(string Name, string Print)> mine, IReadOnlyDictionary<string, string>? game, IReadOnlyDictionary<string, string>? said)
    {
        var res = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (said == null || said.Count == 0) return res;
        foreach (var (name, kind) in PlayedSets.Kinds(mine, game, said))
            if (kind == PlayedSets.ClipKind.Swapped) res[name] = said[name];
        return res;
    }

    public sealed record Restored(bool RemovedSet, string? File, string? Backup);

    /// Puts one clip of the mod's copy of a set back to the game's: the set is written again with the game's clip
    /// in that slot, the mod's other clips (imported and replaced ones) as they are. When nothing differs from the
    /// game's set afterwards, the mod's copy is removed instead (as clearing imports does), so the game's is used.
    /// Either way the mod's previous copy is backed up first. Inside a write session.
    /// <paramref name="set"/>: the game set (or a swap's copy); in a mod whose swap plays a copy in its place, the copy
    /// is the one restored (<see cref="PlayedSets"/>; <paramref name="actors"/>: the character's actors), with the
    /// game's clip given the copy's unbound tracks, and the copy is never removed (the swap plays it).
    public static Restored Restore(Studio studio, ModTarget mod, string set, string clip, IEnumerable<string>? actors = null) =>
        SetChanges.Alone(mod, () => RestoreIn(studio, mod, set, clip, actors));

    static Restored RestoreIn(Studio studio, ModTarget mod, string set, string clip, IEnumerable<string>? actors)
    {
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        var played = PlayedSets.For(studio, mod.Root).Resolve(set, actors);
        string path = played.Path, file = mod.FileFor(path);
        if (!File.Exists(file)) throw new FileNotFoundException($"“{mod.Name}” has no copy of {Path.GetFileName(path).Split('.')[0]}, so {clip} is the game's already.");
        var gameClips = Clips(GamePlain(studio, played.GameSet));
        var theirs = gameClips.FirstOrDefault(c => c.Name == clip) ?? throw new ArgumentException($"The game's {Path.GetFileName(played.GameSet).Split('.')[0]} has no clip '{clip}' (an imported animation is cleared, not restored).");
        var minePlain = Plain(studio, File.ReadAllBytes(file), path);
        if (played.Redirected) PlayedSets.LeaveOut(theirs, PlayedSets.Unbound(Clips(minePlain)));
        var outPlain = AnimArchiveWriter.Patch(minePlain, [new AnimArchiveWriter.Edit(clip, theirs)]);
        // nothing else differs: the same clips, each the game's (a swap's copy stays whatever it holds)
        var after = Clips(outPlain);
        var game = gameClips.ToDictionary(c => c.Name, Fingerprint, StringComparer.Ordinal);
        bool same = !played.Redirected && after.Count == gameClips.Count && after.All(c => game.TryGetValue(c.Name, out var g) && g == Fingerprint(c));
        if (same)
        {
            var removed = ModWrites.Remove(mod, path);
            Forget(mod.Root, path, clip);
            return new Restored(true, null, removed?.Backup);
        }
        var w = ModWrites.Write(studio, mod, path, outPlain);
        Forget(mod.Root, path, clip);   // once the set is written: a write that fails keeps the record
        return new Restored(false, w.File, w.Backup);
    }

    // ------------------------------------------------------------------ the mod's record of what replaced what

    /// &lt;mod&gt;/.animation-swaps.json (beside .imports.json and .equipment-offsets.json; outside romfs, so it is never
    /// installed): set (romfs path) -> clip -> what it plays now, in words. Which clips of a mod's set are swaps is
    /// read from it (<see cref="Replaced"/>). Read and written through <see cref="LibraryFile"/> (
    /// D1 / B9): atomically, and never over a file that couldn't be read (a set-aside copy is kept beside it).
    public const string RecordName = ".animation-swaps.json";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    static string RecordPath(string modRoot) => Path.Combine(modRoot, RecordName);

    /// The record as <see cref="LibraryFile"/> read it: Missing, Found or Unreadable (with its Problem).
    public static LibraryRead<Dictionary<string, Dictionary<string, string>>> ReadRecord(string modRoot) =>
        LibraryFile.Read(string.IsNullOrWhiteSpace(modRoot) ? null : RecordPath(modRoot),
                         text => JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(text) ?? throw new InvalidDataException("the record holds no sets"),
                         d => d.Count == 0);

    /// What the record says, for showing (tooltips): empty when there is none or it couldn't be read
    /// (<see cref="ReadRecord"/> tells those apart).
    public static Dictionary<string, Dictionary<string, string>> Recorded(string modRoot) => ReadRecord(modRoot).ValueOr([]);

    /// Notes what a replaced clip plays now. Returns null when it was written; else why not, in a sentence (the
    /// record couldn't be read, so it wasn't written over; or it couldn't be written). The swap itself is done
    /// either way: the set is already written.
    public static string? Record(string modRoot, string set, string clip, string plays) => Record(modRoot, set, [clip], plays);

    /// The same for several clips of a set, in one write.
    public static string? Record(string modRoot, string set, IEnumerable<string> names, string plays)
    {
        var read = ReadRecord(modRoot);
        if (read.Unreadable) return Unwritten(read);
        var d = read.ValueOr([]);
        if (!d.TryGetValue(set, out var clips)) d[set] = clips = [];
        foreach (var n in names) clips[n] = plays;
        return Save(read, d);
    }

    /// Takes a clip out of the record (it was put back to the game's). Returns null when done (or nothing to do);
    /// else why not, as <see cref="Record"/>.
    public static string? Forget(string modRoot, string set, string clip)
    {
        var read = ReadRecord(modRoot);
        if (read.Unreadable) return Unwritten(read);
        if (!read.Found) return null;
        var d = read.Value!;
        if (!d.TryGetValue(set, out var clips) || !clips.Remove(clip)) return null;
        if (clips.Count == 0) d.Remove(set);
        return Save(read, d);
    }

    static string Unwritten(LibraryRead read) =>
        $"Couldn't read {RecordName} ({read.Reason}), so the record of swapped animations wasn't written over"
        + (read.SetAsideCopy != null ? $"; a copy was kept as {Path.GetFileName(read.SetAsideCopy)}." : "; try again.");

    static string? Save(LibraryRead read, Dictionary<string, Dictionary<string, string>> d)
    {
        string? problem;
        bool ok = d.Count == 0 ? LibraryFile.TryDelete(read, out problem) : LibraryFile.TrySave(read, JsonSerializer.Serialize(d, Json), out problem);
        return ok ? null : problem;
    }
}
