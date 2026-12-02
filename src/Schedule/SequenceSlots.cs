using System.Text.Json;
using OotModStudio.Catalog;
using OotModStudio.Import.Anim;
using OotModStudio.Import.Write;
using OotModStudio.Mods;

namespace OotModStudio.Schedule;

/// A sequence of the character's sequence file that plays nothing today, because the character has none of the
/// clips it names: giving it a clip under <see cref="Clip"/> makes the sequence play that clip, and changes nothing
/// the character already does.
public sealed record SpareSlot(string Sequence, string Clip, int Score, string Why);

/// An imported clip made playable from a schedule: a copy of it under <see cref="SlotClip"/> in the mod's copy of
/// the animation set <see cref="Archive"/>, which the spare sequence <see cref="Sequence"/> names.
public sealed record SlotBinding(string Character, string Clip, string Sequence, string SlotClip, string Archive);

/// Spare sequence slots: how an imported clip is played from a schedule without replacing anything.
///
/// A step names a sequence and a sequence plays the clips its file names, so a clip imported under a new name is
/// out of reach. But sequence files are shared between characters and name many clips a given character doesn't
/// have; such a sequence plays nothing for it. Copying the imported clip into the character's animation set under
/// the clip name such a sequence asks for gives the clip a sequence a step can name.
///
/// NOT TESTED IN THE GAME: that the game plays a mod-supplied clip for a sequence a schedule asks for. See the
/// report in the task notes for what could go wrong (conditions inside the sequence, partial-body sequences, the
/// clip's loop flag, a clip the game finds somewhere the app doesn't read).
public static class SequenceSlots
{
    public const string FileName = ".sequence_slots.json";

    /// The spare slots of a character, best first.
    ///   <paramref name="hasClip"/>: the character has a clip by that name (in any of its animation sets).
    ///   <paramref name="usedBySchedules"/>: sequence names its schedules use (and those of characters sharing its
    ///   animation set): never offered.
    ///   <paramref name="usedElsewhere"/>: sequence names any schedule of the game uses: a sign the sequence is the
    ///   kind a schedule asks for, so such slots rank first.
    /// A slot must: not be used by the schedules; have exactly one clip on its own path, named in the file; have none
    /// of its clips (own path, ways in, behind next links) in the character's sets; not be face-only (Face_…).
    /// Ranking (higher first): named Act_… +4 (the acts are asked for by name from schedules and events; plain
    /// names such as Sleep or SitGetUp are also ones the character's own AI may ask for, where a clip appearing
    /// could show up unasked - an assumption from the names, not something the files state); asked for by another
    /// character's schedule +2; its clip is named by no
    /// other sequence +3 (claiming it can't change another sequence); no clips besides the one +2; the clip is
    /// reached without a condition +1; a blend or partial-body node on the way -5. Ties: by name.
    public static List<SpareSlot> Spare(AsbFile asb, Func<string, bool> hasClip, IReadOnlySet<string> usedBySchedules, IReadOnlySet<string>? usedElsewhere = null)
    {
        var res = new List<SpareSlot>();
        foreach (var name in asb.SequenceNames.Distinct(StringComparer.Ordinal))
        {
            if (usedBySchedules.Contains(name) || name.StartsWith("Face_", StringComparison.Ordinal)) continue;
            var clips = asb.ClipsOf(name);
            var main = clips.Where(c => c.Role == AsbClipRole.Main).ToList();
            if (main.Count != 1 || main[0].FromParameter) continue;
            if (clips.Any(c => !c.FromParameter && hasClip(c.Clip))) continue;
            string clip = main[0].Clip;
            int score = 0;
            var why = new List<string>();
            if (usedElsewhere?.Contains(name) == true) { score += 2; why.Add("other characters' schedules ask for it"); }
            if (name.StartsWith("Act_", StringComparison.Ordinal)) { score += 4; why.Add("an Act_ sequence"); }
            int others = asb.PlayersOf(clip).Count(p => p.Sequence != name);
            if (others == 0) { score += 3; why.Add("no other sequence names its clip"); } else why.Add($"{others} other sequence{(others == 1 ? "" : "s")} also name{(others == 1 ? "s" : "")} its clip");
            if (clips.Count == 1) { score += 2; why.Add("one clip only"); } else why.Add($"{clips.Count - 1} more clip{(clips.Count == 2 ? "" : "s")} the character lacks on the way in or after");
            if (main[0].When == null) { score += 1; why.Add("no condition"); } else why.Add($"under a condition ({main[0].When})");
            if (asb.OwnPath(name).Any(n => n.Type is AsbNodeType.BoneBlender or AsbNodeType.Type27 or AsbNodeType.Blender1D or AsbNodeType.Type26 or AsbNodeType.SubtractAnimation or AsbNodeType.Simultaneous))
            { score -= 5; why.Add("blended or partial-body"); }
            res.Add(new SpareSlot(name, clip, score, string.Join("; ", why)));
        }
        return res.OrderByDescending(s => s.Score).ThenBy(s => s.Sequence, StringComparer.Ordinal).ToList();
    }

    static IEnumerable<string> Used(IEnumerable<CharacterSchedule> schedules) => schedules.SelectMany(s => s.Tables).SelectMany(t => t.Entries)
        .SelectMany(e => new[] { e.ArrivalAS, e.WaitArrivalAS, e.MovingAS }).OfType<string>().Where(n => n.Length > 0);

    /// The spare slots of a character against the game's schedules: sequences used by its own schedules, and by
    /// the schedules of every character that shares <paramref name="archive"/> (the set the copy goes into), are
    /// left out.
    public static List<SpareSlot> SpareFor(Studio studio, ScheduleAnimations anims, string character, IReadOnlyList<CharacterSchedule> all, string? archive = null)
    {
        if (anims.Sequences is not { } asb) return [];
        var used = new HashSet<string>(Used(all.Where(s => s.Character == character)), StringComparer.Ordinal);
        if (archive != null)
            foreach (var g in all.GroupBy(s => s.Character))
                if (g.Key != character && CharacterAnimations.SetsOf(studio, g.Key).Contains(archive)) used.UnionWith(Used(g));
        var elsewhere = new HashSet<string>(Used(all), StringComparer.Ordinal);
        return Spare(asb, c => anims.Clip(c) != null, used, elsewhere);
    }

    // ------------------------------------------------------------------ bindings

    static string FileOf(string modRoot) => Path.Combine(modRoot, FileName);

    /// The bindings kept with a mod (beside its romfs, so they are never installed). Empty when there are none.
    public static List<SlotBinding> Load(string modRoot)
    {
        try
        {
            string f = FileOf(modRoot);
            return File.Exists(f) ? JsonSerializer.Deserialize<List<SlotBinding>>(File.ReadAllText(f)) ?? [] : [];
        }
        catch { return []; }
    }

    public static void Save(string modRoot, List<SlotBinding> bindings)
    {
        string f = FileOf(modRoot);
        if (bindings.Count == 0) { if (File.Exists(f)) File.Delete(f); return; }
        File.WriteAllText(f, JsonSerializer.Serialize(bindings, new JsonSerializerOptions { WriteIndented = true }));
    }

    public sealed record BindResult(SlotBinding Binding, bool Reused, SpareSlot? Slot, string? Backup);

    /// Makes an imported clip playable from a schedule: finds (or reuses) a spare slot for it and writes a copy of
    /// the clip under the slot's clip name into the mod's copy of the set (backed up first). The clip itself and
    /// every other clip stay as they are. Throws when the character has no spare slot.
    /// <paramref name="taken"/>: slot sequences already bound for this character in other mods.
    public static BindResult Bind(Studio studio, string character, string clip, string modRoot, string archive, IReadOnlyList<CharacterSchedule> all, IReadOnlySet<string>? taken = null) =>
        Apply(studio, Plan(studio, character, clip, modRoot, archive, all, taken));

    /// Which spare slot a binding takes, read only (nothing is written): <see cref="BindPlan.Existing"/> when the clip is
    /// bound already and its copy is still there (nothing to write then), else the slot chosen. The Schedules tab keeps
    /// a plan as a pending change and writes it on Save (<see cref="Apply"/>). Throws as <see cref="Bind"/> does.
    public static BindPlan Plan(Studio studio, string character, string clip, string modRoot, string archive, IReadOnlyList<CharacterSchedule> all, IReadOnlySet<string>? taken = null)
    {
        var (bindings, names, _) = ReadSet(studio, clip, modRoot, archive);
        // one slot per imported clip per character, reused while its copy is still there
        if (bindings.FirstOrDefault(b => b.Character == character && b.Clip == clip && b.Archive == archive) is { } have && names.Contains(have.SlotClip))
            return new BindPlan(character, clip, modRoot, archive, null, have);
        var anims = ScheduleAnimations.For(studio, character, modRoot);
        if (!anims.HasSequences) throw new InvalidOperationException($"{character}'s sequences aren't known ({anims.Source}), so no spare sequence can be chosen.");
        var bound = bindings.Where(b => b.Character == character && !(b.Clip == clip && b.Archive == archive)).Select(b => b.Sequence).Concat(taken ?? (IEnumerable<string>)[]).ToHashSet(StringComparer.Ordinal);
        var slot = SpareFor(studio, anims, character, all, archive).FirstOrDefault(s => !bound.Contains(s.Sequence) && !names.Contains(s.Clip))
                   ?? throw new InvalidOperationException($"{character} has no spare sequence left: every sequence of {anims.SequenceFile} either plays clips it has, is used by a schedule, or is already taken by another imported clip.");
        return new BindPlan(character, clip, modRoot, archive, slot, null);
    }

    /// Writes a planned binding: the copy of the clip under the slot's clip name into the mod's copy of the set
    /// (backed up first) and the binding beside the mod. Checks the plan still holds (the set still has the clip, the
    /// slot is still free); throws with the reason when not.
    public static BindResult Apply(Studio studio, BindPlan plan)
    {
        if (plan.Existing is { } kept) return new BindResult(kept, true, null, null);
        var slot = plan.Slot!;
        var (bindings, names, plain) = ReadSet(studio, plan.Clip, plan.ModRoot, plan.Archive);
        if (bindings.FirstOrDefault(b => b.Character == plan.Character && b.Clip == plan.Clip && b.Archive == plan.Archive) is { } have)
        {
            if (names.Contains(have.SlotClip)) return new BindResult(have, true, null, null);
            bindings.Remove(have);   // the set was rewritten without the copy: bind again
        }
        if (names.Contains(slot.Clip) || bindings.Any(b => b.Character == plan.Character && b.Sequence == slot.Sequence))
            throw new InvalidOperationException($"the spare sequence {slot.Sequence} was taken meanwhile: make the node again (Storage ▸ Imported ▸ New node).");
        var copy = Fska.ReadAll(new BfresImage(plain)).First(c => c.Name == plan.Clip);   // a fresh read: the copy shares nothing
        copy.Name = slot.Clip;
        var outPlain = AnimArchiveWriter.Patch(plain, [new AnimArchiveWriter.Edit(null, copy)]);
        // through ModWrites: backed up, written whole, and announced (the Mods tab shows the emulator is behind)
        string root = Path.GetFullPath(plan.ModRoot);
        var written = ModWrites.Write(studio, new ModTarget(Path.GetFileName(root.TrimEnd('\\', '/')), root), plan.Archive, outPlain);
        var binding = new SlotBinding(plan.Character, plan.Clip, slot.Sequence, slot.Clip, plan.Archive);
        bindings.Add(binding);
        Save(plan.ModRoot, bindings);
        return new BindResult(binding, false, slot, written.Backup);
    }

    static (List<SlotBinding> Bindings, HashSet<string> Names, byte[] Plain) ReadSet(Studio studio, string clip, string modRoot, string archive)
    {
        if (ModdedRomfs.Override(modRoot, archive) == null) throw new FileNotFoundException($"The mod has no copy of {archive}, so the imported clip {clip} isn't in it.");
        var bindings = Load(modRoot);
        var plain = ModdedRomfs.Read(studio, archive, modRoot)!.Plain;
        var names = Fska.ReadAll(new BfresImage(plain)).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        if (!names.Contains(clip)) throw new ArgumentException($"{Path.GetFileName(archive)} in this mod has no clip named {clip}.");
        return (bindings, names, plain);
    }

    /// A binding chosen but not written: the slot it takes, or the binding it reuses (<see cref="Existing"/>).
    public sealed record BindPlan(string Character, string Clip, string ModRoot, string Archive, SpareSlot? Slot, SlotBinding? Existing)
    {
        /// The sequence the node names.
        public string Sequence => Existing?.Sequence ?? Slot!.Sequence;
        public bool Reused => Existing != null;
    }

    /// Drops the bindings whose copy is gone (their set file was removed, or no longer has the slot's clip) and
    /// returns them.
    public static List<SlotBinding> Prune(Studio studio, string modRoot)
    {
        var bindings = Load(modRoot);
        if (bindings.Count == 0) return [];
        var gone = new List<SlotBinding>();
        foreach (var g in bindings.GroupBy(b => b.Archive).ToList())
        {
            HashSet<string>? names = null;
            try
            {
                if (ModdedRomfs.Override(modRoot, g.Key) != null) names = Fska.ReadAll(new BfresImage(ModdedRomfs.Read(studio, g.Key, modRoot)!.Plain)).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            }
            catch { continue; }   // unreadable: left alone rather than guessed at
            gone.AddRange(g.Where(b => names == null || !names.Contains(b.SlotClip) || !names.Contains(b.Clip)));
        }
        if (gone.Count > 0) Save(modRoot, bindings.Except(gone).ToList());
        return gone;
    }
}
