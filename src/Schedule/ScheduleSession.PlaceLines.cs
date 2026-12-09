using OotModStudio.Mods;
using OotModStudio.Scene;

namespace OotModStudio.Schedule;

/// Place lines in the session (<see cref="PlaceLines"/>): the schedule hooks and the placement's instance name go
/// through the normal edit, undo and write; the lines themselves are staged as one document of the undo history
/// (<see cref="StagedTalks"/>: per character, its placements with lines) and made and written on <see cref="Write"/>,
/// next to the schedules and scenes.
public sealed partial class ScheduleSession
{
    /// The place lines touched in this session, by character: what the mod had when first touched (<see cref="Base"/>)
    /// and what they are now (<see cref="Doc"/>; a character not in it is as in Base). A value is a list of spots:
    /// Instance, N, Lines (markup), Scene, Hash. Undo and redo swap <see cref="Doc"/>.
    sealed class StagedTalks : IHistoryDocument
    {
        public string Name => "place lines";
        public Dictionary<string, object?> Doc { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, object?> Base { get; } = new(StringComparer.Ordinal);
        public List<PlaceLinesSpot> Now(string actor) => FromDoc(Doc.GetValueOrDefault(actor) ?? Base.GetValueOrDefault(actor));
        public List<PlaceLinesSpot> Was(string actor) => FromDoc(Base.GetValueOrDefault(actor));
        public IEnumerable<string> Dirty => Doc.Keys.Where(k => !BymlDoc.DeepEqual(Doc[k], Base.GetValueOrDefault(k)));
    }

    StagedTalks _talks = new();

    static List<object?> ToDoc(IEnumerable<PlaceLinesSpot> spots) => spots.Select(s => (object?)new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["Instance"] = s.Instance, ["N"] = s.N, ["Lines"] = s.Lines.Select(l => (object?)l).ToList(), ["Scene"] = s.Scene, ["Hash"] = s.Hash,
        ["Labels"] = s.LabelList.Select(l => (object?)l).ToList(), ["Usual"] = s.Usual,
    }).ToList();

    static List<PlaceLinesSpot> FromDoc(object? o) => (o as List<object?> ?? []).OfType<Dictionary<string, object?>>()
        .Select(d => new PlaceLinesSpot((string)d["Instance"]!, (int)d["N"]!, (d["Lines"] as List<object?> ?? []).OfType<string>().ToList(), d["Scene"] as string ?? "", d["Hash"] is ulong h ? h : 0,
            (d.GetValueOrDefault("Labels") as List<object?> ?? []).OfType<string>().ToList(), d.GetValueOrDefault("Usual") is true)).ToList();

    /// Characters whose place lines have unsaved changes.
    public IReadOnlyList<string> DirtyTalks => _talks.Dirty.OrderBy(k => k, StringComparer.Ordinal).ToList();

    /// Reads a character's place lines from the mod chosen for edits into the staged base, the first time; each
    /// spot's placement is found by its instance name in the scenes as this session has them.
    void StageLines(string actor)
    {
        if (_talks.Base.ContainsKey(actor)) return;
        var spots = PlaceLines.ReadState(_studio, ModRoot, actor);
        if (spots.Count > 0)
        {
            var placements = PlacementsOf(actor);
            spots = spots.Select(sp => placements.FirstOrDefault(p => p.InstanceName == sp.Instance) is { } p ? sp with { Scene = p.Scene, Hash = p.Hash } : sp).ToList();
        }
        _talks.Base[actor] = ToDoc(spots);
    }

    static PlaceLinesSpot? SpotFor(IEnumerable<PlaceLinesSpot> spots, NpcPlaces.Placed p) =>
        spots.FirstOrDefault(s => s.Scene == p.Scene && s.Hash == p.Hash) ?? (p.InstanceName != null ? spots.FirstOrDefault(s => s.Instance == p.InstanceName) : null);

    /// The placement a place-lines edit is for, or why there is none.
    NpcPlaces.Placed? LinesPlace(CharacterSchedule s, PlacementKey placement, out string why)
    {
        why = "";
        if (s.InPack) { why = $"{s.Name} is a quest-step schedule; place lines go on {s.Character}'s own schedule."; return null; }
        if (placement.Actor != s.Character) { why = $"That placement is {Character(placement.Actor)}'s, not {Character(s.Character)}'s."; return null; }
        return Resolve(placement, out why);
    }

    /// The lines a character says at one of its placements (as staged, else as the mod chosen for edits has them);
    /// null when it has none there.
    public PlaceLinesInfo? PlaceLinesAt(CharacterSchedule s, PlacementKey placement)
    {
        NpcPlaces.Placed? p;
        try
        {
            p = LinesPlace(s, placement, out _);
            if (p == null) return null;
            StageLines(s.Character);
        }
        catch { return null; }
        var spot = SpotFor(_talks.Now(s.Character), p);
        if (spot == null) return null;
        bool unsaved = _talks.Dirty.Contains(s.Character) && !FromDoc(_talks.Base.GetValueOrDefault(s.Character)).Contains(spot, SpotComparer.Instance);
        return new PlaceLinesInfo(spot.Instance, spot.Lines, unsaved, p.InstanceName == null);
    }

    /// Every placement of the character with lines of its own (as staged, else as the mod has them).
    public IReadOnlyList<PlaceLinesSpot> PlaceLinesOf(string actor)
    {
        try { StageLines(actor); } catch { return []; }
        return _talks.Now(actor);
    }

    /// Runs an edit of a schedule, a scene and the staged place lines as one undo step.
    EditOutcome EditLines(string label, CharacterSchedule s, string? scene, Func<EditResult> edit)
    {
        List<IHistoryDocument> docs;
        try { docs = scene != null ? [Stage(scene), _talks] : [_talks]; }
        catch (Exception e) { return EditOutcome.Refused(label, e.Message); }
        (EditOutcome Outcome, HistoryChange? Done) run;
        try { run = Run(label, [s], docs, edit, _ => []); }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or FormatException) { return EditOutcome.Refused(label, e.Message); }
        finally { _dirtyScenes = null; }
        Announce(ChangeReason.Edit, run.Done);
        return run.Outcome;
    }

    /// The character says these lines (markup, one per text box) when talked to at this placement, and its own talk
    /// everywhere else; replaces the lines it had there. Works for any placement of the character, whatever its
    /// flag (or none). Refused for a quest-step schedule, a character without its own message file, and no lines.
    public EditOutcome SetPlaceLines(CharacterSchedule s, PlacementKey placement, IReadOnlyList<string> lines)
    {
        string label = $"{Character(s.Character)} talks at {Banc.Plain(placement.Scene)}";
        var norm = PlaceLines.Normalize(lines, out string? bad);
        if (bad != null) return EditOutcome.Refused(label, bad);
        NpcPlaces.Placed? p;
        string why;
        List<PlaceLinesSpot> spots;
        IReadOnlyList<NpcPlaces.Placed> placements;
        try
        {
            p = LinesPlace(s, placement, out why);
            if (p == null) return EditOutcome.Refused(label, why);
            if (!PlaceLines.HasMessageFile(_studio, ModRoot, s.Character))
                return EditOutcome.Refused(label, $"{s.Character} has no message file of its own ({PlaceLines.MessageFile(s.Character)}), so there is nowhere to put its lines.");
            StageLines(s.Character);
            spots = _talks.Now(s.Character);
            placements = PlacementsOf(s.Character);
        }
        catch (Exception e) { return EditOutcome.Refused(label, e.Message); }

        var existing = SpotFor(spots, p);
        int n = existing?.N ?? PlaceLines.NextNumber(_studio, ModRoot, s.Character,
            spots.Select(x => x.N).Concat(_talks.Was(s.Character).Select(x => x.N)), placements.Select(x => x.InstanceName).OfType<string>());
        bool newName = existing == null && p.InstanceName == null;
        string instance = existing?.Instance ?? p.InstanceName ?? PlaceLines.InstanceName(n);
        // the lines keep their labels; more lines take the character's next free Talk_nn
        var labels = (existing?.LabelList ?? []).Take(norm.Count).ToList();
        if (labels.Count < norm.Count)
        {
            var taken = spots.Concat(_talks.Was(s.Character)).SelectMany(x => x.LabelList);
            try { labels.AddRange(PlaceLines.NextTalkLabels(_studio, ModRoot, s.Character, norm.Count - labels.Count, taken.Concat(labels))); }
            catch (Exception e) { return EditOutcome.Refused(label, e.Message); }
        }
        var warnings = new List<string>();
        var same = placements.Where(x => x.Key != p.Key && x.InstanceName == instance).ToList();
        if (same.Count > 0)
            warnings.Add($"The placement is named \"{instance}\", and so {(same.Count == 1 ? "is" : "are")} {string.Join(", ", same.Select(x => x.Where))}: the lines play there too " +
                         "(the game tells placements apart by that name; it was kept, quest steps or AI logic may use it).");
        var steps = _all.Where(v => v.InPack && v.Character == s.Character).Select(v => v.Name).ToList();
        if (steps.Count > 0)
            warnings.Add($"Quest-step schedules of {s.Character} ({string.Join(", ", steps)}) take over while their step runs; they keep the usual talk then.");

        return EditLines(label, s, newName ? p.Scene : null, () =>
        {
            var r = new EditResult();
            if (newName)
            {
                var a = Banc.Actor(SceneDoc(p.Scene), p.Hash) ?? throw new InvalidOperationException($"{p.Where} no longer has that placement.");
                a["Name"] = instance;
                r.Done.Add($"The placement at {p.Where} is named \"{instance}\" (the name the talk looks for).");
            }
            PlaceLines.WrapHooks(s, r);
            var now = spots.Where(x => !ReferenceEquals(x, existing)).ToList();
            now.Add(new PlaceLinesSpot(instance, n, norm, p.Scene, p.Hash, labels));
            _talks.Doc[s.Character] = ToDoc(now.OrderBy(x => x.N));
            r.Done.Add($"{norm.Count} line{(norm.Count == 1 ? "" : "s")} {labels[0]}{(norm.Count > 1 ? "…" + labels[^1] : "")} in {PlaceLines.MessageFile(s.Character)} (every language): " +
                       $"{Character(s.Character)} says them when talked to at {p.Where}, and its usual talk everywhere else.");
            r.Warnings.AddRange(warnings);
            r.Notes.Add("Not checked in the game yet: the talk tells this placement from the others by its instance name.");
            return r;
        });
    }

    /// The place wrap a move gives the character's new placement, worked out before the edit (it reads files):
    /// its usual lines (<see cref="PlaceLines.UsualLines"/>), their new labels and the place number.
    sealed record UsualWrap(int N, List<string> Lines, List<string> Labels);

    /// The usual-lines wrap for a move of <paramref name="who"/>, or null (with the reason in <paramref name="why"/>)
    /// when it can't have one: a quest-step schedule, no message file of its own, no usual talk to read.
    UsualWrap? PrepareUsualWrap(CharacterSchedule who, out string why)
    {
        why = "";
        try
        {
            if (who.InPack) { why = "it is a quest-step schedule"; return null; }
            if (!PlaceLines.HasMessageFile(_studio, ModRoot, who.Character)) { why = $"it has no message file of its own ({PlaceLines.MessageFile(who.Character)})"; return null; }
            var lines = PlaceLines.Normalize(PlaceLines.UsualLines(_studio, ModRoot, who), out _);
            if (lines.Count == 0) { why = "its usual talk has no lines to carry"; return null; }
            StageLines(who.Character);
            var spots = _talks.Now(who.Character);
            var was = _talks.Was(who.Character);
            int n = PlaceLines.NextNumber(_studio, ModRoot, who.Character, spots.Select(x => x.N).Concat(was.Select(x => x.N)),
                                          PlacementsOf(who.Character).Select(x => x.InstanceName).OfType<string>());
            var labels = PlaceLines.NextTalkLabels(_studio, ModRoot, who.Character, lines.Count, spots.Concat(was).SelectMany(x => x.LabelList));
            return new UsualWrap(n, lines, labels);
        }
        catch (Exception e) { why = e.Message; return null; }
    }

    /// Inside a move's edit: the new placement (<paramref name="scene"/>, <paramref name="hash"/>) says the usual lines
    /// through the place wrap (named <c>OmsPlace&lt;N&gt;</c> if it has no name; the talk hooks wrapped), unless it has
    /// lines already. <paramref name="gone"/>: placements the move took out; their lines go with them.
    void ApplyUsualWrap(CharacterSchedule who, string scene, ulong hash, UsualWrap? w, string why, IEnumerable<NpcPlaces.Placed> gone, EditResult r)
    {
        var goneKeys = gone.Select(p => (p.Scene, p.Hash)).ToHashSet();
        var goneNames = gone.Select(p => p.InstanceName).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var spots = _talks.Now(who.Character).Where(x => !goneKeys.Contains((x.Scene, x.Hash)) && !(x.Scene.Length == 0 && goneNames.Contains(x.Instance))).ToList();
        if (spots.Any(x => x.Scene == scene && x.Hash == hash)) return;
        string where = Banc.Plain(scene);
        if (w == null)
        {
            if (spots.Count != _talks.Now(who.Character).Count) _talks.Doc[who.Character] = ToDoc(spots);
            r.Warnings.Add($"{Character(who.Character)} keeps the usual talk at {where} ({why}): talking to it there runs its home talk, which in the game brought a copy of the character and its partners in. Give it lines at the place to avoid that.");
            return;
        }
        var a = Banc.Actor(SceneDoc(scene), hash) ?? throw new InvalidOperationException($"{where} has no placement {hash:X} after the move.");
        string instance = a.GetValueOrDefault("Name") as string is { Length: > 0 } name ? name : PlaceLines.InstanceName(w.N);
        if (!a.ContainsKey("Name") || a["Name"] is not string { Length: > 0 }) a["Name"] = instance;
        PlaceLines.WrapHooks(who, r);
        spots.Add(new PlaceLinesSpot(instance, w.N, w.Lines, scene, hash, w.Labels, Usual: true));
        _talks.Doc[who.Character] = ToDoc(spots.OrderBy(x => x.N));
        r.Done.Add($"At {where} {Character(who.Character)} says its usual opening lines ({w.Labels[0]}{(w.Labels.Count > 1 ? "…" + w.Labels[^1] : "")}, copied) through its place lines, " +
                   "so the talk there doesn't run its home talk (in the game that brought a copy of the character and its partners in). Lines of its own at the place replace them.");
    }

    /// Takes a placement's lines away; the character's usual talk plays there again. The last one put the
    /// schedule's talk hooks back and, on <see cref="Write"/>, takes the flow, rows and lines out of the mod.
    public EditOutcome RemovePlaceLines(CharacterSchedule s, PlacementKey placement)
    {
        string label = $"{Character(s.Character)} no longer has lines at {Banc.Plain(placement.Scene)}";
        NpcPlaces.Placed? p;
        string why;
        List<PlaceLinesSpot> spots;
        try
        {
            p = LinesPlace(s, placement, out why);
            if (p == null) return EditOutcome.Refused(label, why);
            StageLines(s.Character);
            spots = _talks.Now(s.Character);
        }
        catch (Exception e) { return EditOutcome.Refused(label, e.Message); }
        if (SpotFor(spots, p) is not { } spot) return EditOutcome.Refused(label, $"{Character(s.Character)} has no lines of its own at {p.Where}.");
        bool ourName = p.InstanceName == spot.Instance && spot.Instance == PlaceLines.InstanceName(spot.N);
        return EditLines(label, s, ourName ? p.Scene : null, () =>
        {
            var r = new EditResult();
            var now = spots.Where(x => !ReferenceEquals(x, spot)).ToList();
            _talks.Doc[s.Character] = ToDoc(now);
            r.Done.Add($"{Character(s.Character)} says its usual talk at {p.Where} again; lines {string.Join(", ", spot.LabelList)} go from the mod when written.");
            if (ourName && Banc.Actor(SceneDoc(p.Scene), p.Hash) is { } a) a.Remove("Name");
            if (now.Count == 0) PlaceLines.UnwrapHooks(s, r);
            return r;
        });
    }

    sealed class SpotComparer : IEqualityComparer<PlaceLinesSpot>
    {
        public static readonly SpotComparer Instance = new();
        public bool Equals(PlaceLinesSpot? a, PlaceLinesSpot? b) => a != null && b != null && a.Instance == b.Instance && a.N == b.N && a.Lines.SequenceEqual(b.Lines, StringComparer.Ordinal);
        public int GetHashCode(PlaceLinesSpot s) => HashCode.Combine(s.Instance, s.N);
    }

    static bool SameLines(IReadOnlyList<PlaceLinesSpot> a, IReadOnlyList<PlaceLinesSpot> b) =>
        a.Count == b.Count && a.OrderBy(x => x.Instance, StringComparer.Ordinal).SequenceEqual(b.OrderBy(x => x.Instance, StringComparer.Ordinal), SpotComparer.Instance);

    // ------------------------------------------------------------------ mod change and writing

    /// After the mod chosen for edits changed: staged place lines without unsaved changes stay when the new mod has
    /// them the same; otherwise they are forgotten with their undo steps (as scenes are).
    void DropCleanTalks()
    {
        if (_talks.Dirty.Any() || _talks.Base.Count == 0) return;
        bool same;
        try { same = _talks.Base.Keys.All(actor => SameLines(_talks.Was(actor), PlaceLines.ReadState(_studio, ModRoot, actor))); }
        catch { same = false; }
        if (same) return;
        _history.Forget(_talks);
        _talks = new StagedTalks();
    }

    /// A character's place lines to write: what they are now, and its schedule's name.
    sealed record TalkPlan(string Actor, List<PlaceLinesSpot> Now, string Schedule, IReadOnlyList<PlaceLinesSpot>? Previous = null);

    /// The characters whose place lines in the target mod are not the ones the edits were made on.
    List<string> DifferingTalks(ModTarget mod)
    {
        var res = new List<string>();
        foreach (var actor in DirtyTalks)
        {
            try { if (!SameLines(_talks.Was(actor), PlaceLines.ReadState(_studio, mod.Root, actor))) res.Add(Character(actor)); }
            catch { }   // the write reports it
        }
        return res;
    }

    /// Before the schedules: characters that have place lines now get their flow, rows and lines written, so a
    /// schedule is never written naming an event the mod lacks. One whose copy in the target mod is not the one it
    /// was made on, or that can't be made, is refused and its schedule held back (<paramref name="hold"/>).
    /// Returns the characters whose place lines all went, written after the schedules.
    /// <paramref name="replace"/>: a target whose place lines differ from the ones the edits were made on gets these
    /// instead (its own lines and rows go; files backed up first) rather than refused; the user said so.
    List<TalkPlan> WriteTalkPuts(ModTarget mod, List<WrittenFile> files, List<(string, string)> refused, HashSet<string> hold, bool replace = false)
    {
        var removes = new List<TalkPlan>();
        foreach (var actor in DirtyTalks)
        {
            var now = _talks.Now(actor);
            var s = Find(actor) is { InPack: false } own ? own : _all.FirstOrDefault(x => !x.InPack && x.Character == actor);
            string schedule = s?.Name ?? actor;
            string what = $"place lines of {Character(actor)}";
            IReadOnlyList<PlaceLinesSpot> previous = _talks.Was(actor);
            try
            {
                var theirs = PlaceLines.ReadState(_studio, mod.Root, actor);
                if (!SameLines(_talks.Was(actor), theirs))
                {
                    if (!replace)
                    {
                        refused.Add((what, $"\"{mod.Name}\" has other place lines for {actor} than the ones these were made on (read from {(ModRoot != null ? "the mod chosen for edits" : "the game")}). " +
                                     (ReplaceDiffering != null ? $"Save again and choose to replace \"{mod.Name}\"'s lines." : $"Choose \"{mod.Name}\" in Workshop and make them again there.")));
                        if (now.Count > 0) hold.Add(schedule);
                        continue;
                    }
                    // replacing: the target's own lines are the ones that go
                    previous = theirs.Concat(previous).ToList();
                }
            }
            catch (Exception e) { refused.Add((what, e.Message)); if (now.Count > 0) hold.Add(schedule); continue; }
            if (now.Count == 0) { removes.Add(new TalkPlan(actor, now, schedule, previous)); continue; }
            List<(string RomfsPath, byte[]? Plain)> built;
            try { built = PlaceLines.Build(_studio, mod, actor, now, s, previous); }
            catch (Exception e) { refused.Add((what, e.Message)); hold.Add(schedule); continue; }
            if (CommitTalkFiles(mod, built, what, files)) _talks.Base[actor] = ScheduleEditor.DeepCopy(_talks.Doc[actor]);
            else hold.Add(schedule);
        }
        return removes;
    }

    /// After the schedules: the place lines that all went take their files out of the mod, once the schedule that
    /// named them was written (or had nothing to write).
    void WriteTalkRemovals(ModTarget mod, List<TalkPlan> removes, List<WrittenFile> files, List<(string, string)> refused)
    {
        foreach (var r in removes)
        {
            string what = $"place lines of {Character(r.Actor)} (removed)";
            if (Find(r.Schedule) is { } s && IsDirty(s)) { refused.Add((what, $"their files stay in the mod until {s.Name} is written (it still names them).")); continue; }
            List<(string RomfsPath, byte[]? Plain)> built;
            try { built = PlaceLines.Build(_studio, mod, r.Actor, [], null, r.Previous ?? _talks.Was(r.Actor)); }
            catch (Exception e) { refused.Add((what, e.Message)); continue; }
            if (CommitTalkFiles(mod, built, what, files)) _talks.Base[r.Actor] = ScheduleEditor.DeepCopy(_talks.Doc[r.Actor]);
        }
    }

    bool CommitTalkFiles(ModTarget mod, List<(string RomfsPath, byte[]? Plain)> built, string what, List<WrittenFile> files)
    {
        foreach (var (path, plain) in built.OrderBy(f => f.RomfsPath.StartsWith(RsdbTable.Folder, StringComparison.Ordinal) ? 1 : 0))
        {
            try
            {
                var w = plain == null ? ModWrites.Remove(mod, path) : ModWrites.Write(_studio, mod, path, plain);
                if (w != null) files.Add(new WrittenFile(path, [what], w, null));
            }
            catch (Exception e)
            {
                files.Add(new WrittenFile(path, [what], null, e.Message));
                return false;
            }
        }
        return true;
    }
}
