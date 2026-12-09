using OotModStudio.Mods;

namespace OotModStudio.Schedule;

/// What an edit made through the session did.
public sealed record EditOutcome(string Label, EditResult Result)
{
    public bool Ok => Result.Ok;
    public static EditOutcome Refused(string label, string why)
    {
        var r = new EditResult();
        r.Errors.Add(why);
        return new EditOutcome(label, r);
    }
}

/// What a change of the session touched.
[Flags]
public enum SessionParts
{
    None = 0,
    /// Schedule tables (a step, a table, a whole day) or which schedules there are.
    Schedules = 1,
    /// Staged scene files: where characters are placed.
    Scenes = 2,
    /// The mod the schedules and scenes are read through.
    Mod = 4,
    /// Staged place talk (event rows, flow, lines; ScheduleSession.PlaceTalk.cs).
    Talks = 8,
    /// The tab's list of pending changes outside the session's own history (an imported animation's spare-sequence
    /// binding waiting for Save; <see cref="PendingChanges"/>).
    Pending = 16,
}

/// Why the session changed.
public enum ChangeReason
{
    /// The schedules were read (or taken from elsewhere).
    Load,
    Edit,
    Undo,
    Redo,
    /// Edits were written into a mod: what was written is that mod's copy now, and saved.
    Write,
    /// The mod chosen for edits changed: the schedules were read again through it, and staged scenes it has
    /// another copy of were dropped.
    ModChange,
}

/// One change of the session, as <see cref="ScheduleSession.Changed"/> announces it: why, what kind of state, and
/// which schedules and scene files (by scene, "Market/Market_Child_Static"). <paramref name="Label"/>: the edit's
/// label for an edit, an undo or a redo.
public sealed record SessionChange(ChangeReason Why, SessionParts What, string? Label, IReadOnlyList<CharacterSchedule> Schedules, IReadOnlyList<string> Scenes)
{
    public bool Touches(SessionParts parts) => (What & parts) != 0;
    /// One more keystroke of a typing run (a place line typed into the Talk list): the step it amends was announced
    /// already, so a view that showed it needs no rebuild (the character list, the place sections).
    public bool Typing { get; init; }
}

/// One file of a write: its romfs path, the schedules in it, where it went (and the backup of what it replaced),
/// or why it wasn't written.
public sealed record WrittenFile(string RomfsPath, IReadOnlyList<string> Schedules, ModWrite? Write, string? Error)
{
    public bool Ok => Write != null;
}

/// The result of writing the unsaved schedules into a mod, file by file. <paramref name="Refused"/>: schedules
/// left out before anything was written, with the reason (see <see cref="ScheduleSession.Write"/>).
public sealed record WriteReport(ModTarget Mod, IReadOnlyList<WrittenFile> Files, IReadOnlyList<(string Schedule, string Why)> Refused)
{
    public IEnumerable<string> Written => Files.Where(f => f.Ok).SelectMany(f => f.Schedules);
    public IEnumerable<ModWrite> Writes => Files.Where(f => f.Ok).Select(f => f.Write!);
    public bool AllWritten => Refused.Count == 0 && Files.All(f => f.Ok);
    public bool Nothing => Files.Count == 0 && Refused.Count == 0;

    /// One line per file and per refused schedule.
    public List<string> Lines()
    {
        var lines = new List<string>();
        foreach (var f in Files)
            lines.Add(f.Ok ? $"Wrote {f.Write!.File} ({string.Join(", ", f.Schedules)})" + (f.Write.Backup != null ? $"; the copy it replaced is backed up to {f.Write.Backup}" : "")
                           : $"{f.RomfsPath} was not written ({string.Join(", ", f.Schedules)}): {f.Error}");
        foreach (var (s, why) in Refused) lines.Add($"{s} was not written: {why}");
        return lines;
    }
}

/// The Schedules tab's state and flow, without any window: the schedules (read once), edits with undo and redo,
/// which schedules are unsaved, the warnings of each, which mod each was read from, and writing them all.
/// Not thread-safe: use it from one thread (the UI's); only <see cref="Load"/> and <see cref="FollowMod"/> read in
/// the background, and they finish on the thread that awaits them.
public sealed partial class ScheduleSession
{
    readonly Studio _studio;
    readonly Func<ModTarget?> _mod;
    readonly ScheduleHistory _history = new();
    readonly Dictionary<CharacterSchedule, Tables> _baseline = [];
    List<CharacterSchedule> _all = [];
    Dictionary<string, CharacterSchedule> _byName = new(StringComparer.Ordinal);
    Task? _load;
    string _readRoot = "";

    /// The tables of a schedule as they were last read or written (deep copies).
    sealed record Tables(object? Default, object? Conditional)
    {
        public static Tables Of(CharacterSchedule s) => new(ScheduleEditor.DeepCopy(s.Merged.GetValueOrDefault("DefaultSchedule")), ScheduleEditor.DeepCopy(s.Merged.GetValueOrDefault("ConditionalSchedule")));
        public List<object?> Conditions => Conditional as List<object?> ?? [];
    }

    /// <paramref name="mod"/>: the mod chosen for edits (<see cref="ModWrites.Current"/> in the app); the schedules
    /// are read through it. <paramref name="animations"/>: what the characters can play, for the warnings.
    /// <paramref name="places"/>: where the scene files on disk place characters (the scene files themselves when
    /// null; tests give placements made in memory).
    public ScheduleSession(Studio studio, Func<ModTarget?> mod, CharacterAnimations? animations = null, Scene.IPlacementSource? places = null)
    {
        _studio = studio; _mod = mod; Animations = animations;
        Places = new Scene.PlacementIndex(places ?? new Scene.NpcPlacesSource(studio), () => ModRoot, () => StagedScenes);
    }

    /// Where everyone is placed, as this session has the scenes (D2): the one answer every view and every placement
    /// edit reads. Kept up to date by the session's own changes (<see cref="Announce(SessionChange)"/>).
    public Scene.PlacementIndex Places { get; }

    public CharacterAnimations? Animations { get; }
    public IReadOnlyList<CharacterSchedule> All => _all;
    public DependencyIndex? Dependencies { get; private set; }
    public bool Loaded => _all.Count > 0;

    /// Something the session holds changed: an edit was made, undone or redone, edits were written, the
    /// schedules were read, or the mod chosen for edits changed (see <see cref="SessionChange"/>). Raised on the
    /// session's thread after the change is complete; a refused edit changed nothing and raises nothing. Views
    /// listen to this instead of being told to refresh by whoever made the change.
    public event Action<SessionChange>? Changed;

    void Announce(SessionChange c)
    {
        _dirtyScenes = null;
        // the staged scene documents may differ now: the placement index puts them on top again (no scan)
        Places.StagedChanged();
        Changed?.Invoke(c);
    }

    /// Announces what a recorded history step (an edit, undo or redo) changed; null when nothing was recorded. The
    /// tab's list of pending changes hears it first (<see cref="PendingChanges"/>: an edit is an entry, an undo or redo
    /// moves it), so every listener reads that list as it is after the change.
    SessionChange? Announce(ChangeReason why, HistoryChange? h, bool typing = false)
    {
        if (h == null) return null;
        var scenes = h.Documents.OfType<StagedScene>().Select(d => d.Name).ToList();
        var what = (h.Schedules.Count > 0 ? SessionParts.Schedules : 0) | (scenes.Count > 0 ? SessionParts.Scenes : 0) | (h.Documents.Any(d => d is StagedTalks) ? SessionParts.Talks : 0);
        var c = new SessionChange(why, what, h.Label, h.Schedules, scenes) { Typing = typing };
        Pending.SessionStep(why, h, KindOf(h), scenes);
        Announce(c);
        return c;
    }

    static PendingKind KindOf(HistoryChange h) =>
        h.Documents.Any(d => d is StagedTalks) ? PendingKind.PlaceLines : h.Documents.Any(d => d is StagedScene) ? PendingKind.Places : PendingKind.Schedule;

    /// Asked once per <see cref="Write"/>, before anything is written, when the target mod's copy of tables edited
    /// here is not the copy the edits were made on: the question names the mod, the schedules and the tables. True:
    /// the edited tables replace the target's (its file is backed up first, as every write is); false, or no one to
    /// ask (null): those schedules are refused and stay unsaved, and the refusal names the mod to write them into.
    /// Without it the only way out was to make every edit again on the other mod's copy.
    public Func<string, bool>? ReplaceDiffering { get; set; }

    public CharacterSchedule? Find(string name) => _byName.GetValueOrDefault(name);
    /// The live step a key names; null when it is gone.
    public Segment? Step(StepKey key) => key.In(Find(key.Schedule));

    static string Norm(string? root) => string.IsNullOrWhiteSpace(root) ? "" : Path.GetFullPath(root);
    /// The folder of the mod chosen for edits; null when none is.
    public string? ModRoot => _mod()?.Root;

    // ------------------------------------------------------------------ loading

    /// Reads the schedules, once: every caller joins the same read (two reads would leave two sets of copies). A
    /// read that failed can be asked for again.
    public Task Load() => _load is { IsCompleted: false } or { IsCompletedSuccessfully: true } ? _load : _load = LoadOnce();

    async Task LoadOnce()
    {
        string root = Norm(ModRoot);
        var all = await Task.Run(() => ScheduleReader.ReadAll(_studio, root.Length > 0 ? root : null));
        Use(all, root);
    }

    /// Takes schedules that were read elsewhere (tests, offscreen pictures).
    public void Use(List<CharacterSchedule> all, string? readThroughMod = null)
    {
        _all = all;
        _byName = all.GroupBy(s => s.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        _readRoot = Norm(readThroughMod);
        _baseline.Clear();
        Dependencies = DependencyIndex.Build(all);
        _load ??= Task.CompletedTask;
        Announce(new SessionChange(ChangeReason.Load, SessionParts.Schedules, null, all, []));
    }

    /// True when the mod chosen for edits is no longer the one the schedules were read through.
    public bool ModChanged => Loaded && Norm(ModRoot) != _readRoot;

    /// The mod a schedule's copy was read from (its name when it is a known mod), "the game" for the game's own.
    public string ReadFrom(CharacterSchedule s) => s.ReadFromMod is { } r ? $"the mod \"{Path.GetFileName(r.TrimEnd('\\', '/'))}\"" : "the game";

    /// After the mod chosen for edits changed: the schedules are read again through the new mod. Schedules with
    /// unsaved edits are kept exactly as they are, and still know the mod their copy was read from (writing them
    /// follows <see cref="Write"/>'s rule); every other schedule becomes the new mod's copy, in place, and its undo
    /// steps go when that changed it. Returns the unsaved schedules that were kept.
    public async Task<IReadOnlyList<CharacterSchedule>> FollowMod()
    {
        if (!ModChanged) return [];
        string root = Norm(ModRoot);
        var fresh = await Task.Run(() => ScheduleReader.ReadAll(_studio, root.Length > 0 ? root : null));
        if (Norm(ModRoot) != root) return [];   // changed again meanwhile: the next call follows
        var kept = new List<CharacterSchedule>();
        var have = _all.ToDictionary(s => (s.RomfsPath, s.PackMember ?? ""));
        var next = new List<CharacterSchedule>();
        foreach (var f in fresh)
        {
            if (!have.Remove((f.RomfsPath, f.PackMember ?? ""), out var s)) { next.Add(f); continue; }
            next.Add(s);
            if (_history.IsDirty(s)) { kept.Add(s); continue; }
            Adopt(s, f);
        }
        // a schedule only the old mod had (a pack member it added): kept while it has unsaved edits
        foreach (var s in have.Values) if (_history.IsDirty(s)) { next.Add(s); kept.Add(s); } else _history.Forget(s);
        var dropped = DropCleanScenes();
        DropCleanTalks();
        _all = next;
        _byName = next.GroupBy(s => s.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        _readRoot = root;
        Dependencies = DependencyIndex.Build(next);
        Announce(new SessionChange(ChangeReason.ModChange, SessionParts.Schedules | SessionParts.Scenes | SessionParts.Mod, null, next, dropped));
        return kept;
    }

    /// Makes a schedule the copy just read (the object stays: lists, pins and keys keep pointing at it). Edits
    /// recorded on what it was before are forgotten when the tables changed.
    void Adopt(CharacterSchedule s, CharacterSchedule read)
    {
        bool same = BymlDoc.DeepEqual(s.Merged.GetValueOrDefault("DefaultSchedule"), read.Merged.GetValueOrDefault("DefaultSchedule"))
                    && BymlDoc.DeepEqual(s.Merged.GetValueOrDefault("ConditionalSchedule"), read.Merged.GetValueOrDefault("ConditionalSchedule"));
        s.Own = read.Own; s.Merged = read.Merged; s.OriginalBytes = read.OriginalBytes; s.ReadFromMod = read.ReadFromMod;
        ScheduleReader.Fill(s);
        if (!same) _history.Forget(s);
        _baseline.Remove(s);
    }

    // ------------------------------------------------------------------ what characters can play

    CharacterAnimationFacts? Facts(string character) => Animations?.Known(character, ModRoot);

    /// Whether a character has an animation by that name. While that isn't known for the files as they are now
    /// (never read, or an import just changed them) the answer is yes: no warning is given on a guess.
    public bool Knows(string character, string animation)
    {
        if (Animations == null) return true;
        var facts = Animations.Known(character, ModRoot);
        return facts == null || !Animations.Settled(character, ModRoot) || facts.Knows(animation, _all);
    }

    double? Seconds(CharacterSchedule s, string animation) => Facts(s.Character)?.Seconds(animation);

    /// The names a schedule's steps ask for that its character doesn't have, by what is known now.
    public List<string> MissingAnimations(CharacterSchedule s) =>
        s.Tables.SelectMany(t => t.Entries).SelectMany(e => ScheduleEditor.Animations(e.Raw)).Distinct(StringComparer.Ordinal).Where(n => !Knows(s.Character, n)).ToList();

    // ------------------------------------------------------------------ edits

    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;
    public string? UndoLabel => _history.UndoLabel;
    public string? RedoLabel => _history.RedoLabel;

    /// Schedules that differ from what was last read or written.
    public IReadOnlyList<CharacterSchedule> Dirty => _history.Dirty;
    public bool IsDirty(CharacterSchedule s) => _history.IsDirty(s);

    /// The warnings a schedule's unsaved edits gave (undone edits don't count), and the animations its steps name
    /// that its character doesn't have as far as is known now. Empty for a schedule without unsaved edits.
    public IReadOnlyList<string> Warnings(CharacterSchedule s)
    {
        if (!IsDirty(s)) return [];
        var res = _history.Warnings(s).ToList();
        if (MissingAnimations(s) is { Count: > 0 } missing && !res.Any(w => w.StartsWith(s.Character + " has no animation", StringComparison.Ordinal)))
            res.Add(InTerms(s.Character, ScheduleEditor.MissingAnimations(s.Character, missing)));
        return res;
    }

    string InTerms(string character, string warning) => Facts(character) is { HasSequences: true } ? ScheduleEditor.InSequenceTerms(warning) : warning;

    static CharacterSchedule Image(CharacterSchedule s)
    {
        var merged = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var key in new[] { "DefaultSchedule", "ConditionalSchedule" })
            if (s.Merged.TryGetValue(key, out var v)) merged[key] = ScheduleEditor.DeepCopy(v);
        var c = new CharacterSchedule { Name = s.Name, RomfsPath = s.RomfsPath, PackMember = s.PackMember, Own = merged, Merged = merged, Character = s.Character };
        ScheduleReader.Fill(c);
        return c;
    }

    /// Runs an edit with undo. A refused edit changes nothing. Every edit is then checked against the rhythm it
    /// has to keep (<see cref="ScheduleEditor.Validate"/>: step times and places stay): by default each schedule
    /// against itself before the edit; <paramref name="rhythm"/> names other pairs for an edit that takes its
    /// steps from elsewhere (a trade), given the schedules as they were. What the check finds is a warning.
    public EditOutcome Edit(string label, IReadOnlyList<CharacterSchedule> affected, Func<EditResult> edit,
        Func<Func<CharacterSchedule, CharacterSchedule>, IEnumerable<(ScheduleTable Before, ScheduleTable? After)>>? rhythm = null)
    {
        var (o, done) = Run(label, affected, [], edit, rhythm);
        Announce(ChangeReason.Edit, done);
        return o;
    }

    /// <see cref="Edit"/> without the announcement, for edits that also change scene files (<paramref name="documents"/>,
    /// the staged copies the edit may change). An exception from the edit is passed on after the rollback.
    (EditOutcome Outcome, HistoryChange? Done) Run(string label, IReadOnlyList<CharacterSchedule> affected, IReadOnlyList<IHistoryDocument> documents, Func<EditResult> edit,
        Func<Func<CharacterSchedule, CharacterSchedule>, IEnumerable<(ScheduleTable Before, ScheduleTable? After)>>? rhythm, string? coalesce = null)
    {
        // an edit after a typing run is a step of its own (the run ends here)
        if (coalesce == null) _history.Seal();
        var before = affected.Distinct().ToDictionary(s => s, Image);
        foreach (var s in before.Keys) _baseline.TryAdd(s, Tables.Of(s));
        var r = _history.Do(label, affected, documents, () =>
        {
            var res = edit();
            if (!res.Ok) return res;
            var pairs = rhythm != null ? rhythm(s => before[s]).ToList()
                : before.SelectMany(kv => kv.Value.Tables.Select(tb => (tb, kv.Key.Tables.FirstOrDefault(x => x.Index == tb.Index)))).ToList();
            foreach (var (tb, ta) in pairs)
                foreach (var p in ta == null ? [$"{tb.Label} is gone"] : ScheduleEditor.ValidateTable(tb, ta))
                    res.Warnings.Add("Step times never move, but: " + p + ". Other characters may time themselves on it.");
            // a missing name is said in sequence terms for a character whose sequences are known
            for (int i = 0; i < res.Warnings.Count; i++)
                if (affected.FirstOrDefault(s => res.Warnings[i].StartsWith(s.Character + " " + ScheduleEditor.NoAnimationNamed, StringComparison.Ordinal)) is { } who)
                    res.Warnings[i] = InTerms(who.Character, res.Warnings[i]);
            return res;
        }, out var done, coalesce);
        return (new EditOutcome(label, r), done);
    }

    const string Gone = "That step is no longer on the timeline.";

    /// Plans a drop on a table of a schedule: see <see cref="ScheduleEditor.PlanDrop"/>.
    public DropPlan? PlanDrop(CharacterSchedule s, int table, int minute, StoredNode node, DropKeys keys = DropKeys.ToTheMinute, double snapToStart = 0, StepKey? from = null) =>
        s.Tables.FirstOrDefault(t => t.Index == table) is { } t
            ? ScheduleEditor.PlanDrop(s, t, minute, node, keys, snapToStart, from, from is { } f ? Find(f.Schedule)?.Character : null) : null;

    /// Does what a plan says: plays the node inside the step, gives it the whole step, or (a trade) swaps the step
    /// the node was dragged from (<paramref name="from"/>) with the one under it.
    public EditOutcome Place(DropPlan plan, StoredNode node, StepKey? from = null)
    {
        string name = node.Label ?? node.Animation;
        if (Find(plan.Schedule) is not { } s) return EditOutcome.Refused($"Play {name}", Gone);
        if (plan.Mode == DropMode.Swap)
        {
            if (from is not { } f || Find(f.Schedule) is not { } source || f.In(source) is not { } a || plan.Step.In(s) is not { } b) return EditOutcome.Refused($"Trade {name}", Gone);
            return Edit($"Trade {a.Entry.Animation} and {b.Entry.Animation}", [source, s], () => ScheduleEditor.SwapSegments(source, a, s, b, Dependencies, Knows));
        }
        return Edit($"Play {name} at {ScheduleEntry.Clock(plan.Start)}", [s], () => ScheduleEditor.Place(s, plan, node, Dependencies, Knows, Seconds(s, node.Animation)));
    }

    /// Plays an animation sequence inside the step at a minute, for a length.
    public EditOutcome Insert(CharacterSchedule s, int table, int minute, int minutes, string animation)
    {
        if (s.Tables.FirstOrDefault(t => t.Index == table) is not { } t) return EditOutcome.Refused($"Play {animation}", $"{s.Name} has no such table.");
        return Edit($"Play {animation}", [s], () =>
        {
            var r = ScheduleEditor.Insert(s, t, minute, minutes, animation, Dependencies, Seconds(s, animation));
            if (r.Ok && !Knows(s.Character, animation)) r.Warnings.Add(ScheduleEditor.MissingAnimations(s.Character, [animation]));
            return r;
        });
    }

    /// The whole step plays another animation sequence.
    public EditOutcome ChangeAnimation(StepKey step, string animation)
    {
        if (Find(step.Schedule) is not { } s || step.In(s) is not { } seg) return EditOutcome.Refused($"→ {animation}", Gone);
        return Edit($"{seg.Entry.Animation} → {animation}", [s], () =>
        {
            var r = ScheduleEditor.Replace(s, seg.Table, seg.Entry.Index, animation, Dependencies, Seconds(s, animation));
            if (r.Ok && !Knows(s.Character, animation)) r.Warnings.Add(ScheduleEditor.MissingAnimations(s.Character, [animation]));
            return r;
        });
    }

    /// Removes a piece put inside a step.
    public EditOutcome Remove(StepKey step)
    {
        if (Find(step.Schedule) is not { } s || step.In(s) is not { } seg) return EditOutcome.Refused("Remove", Gone);
        return Edit($"Remove {seg.Entry.Animation}", [s], () => ScheduleEditor.Remove(s, seg.Table, seg.Entry));
    }

    /// Moves the start of a piece to another minute.
    public EditOutcome MoveStart(StepKey step, int minute)
    {
        if (Find(step.Schedule) is not { } s || step.In(s) is not { } seg) return EditOutcome.Refused("Move", Gone);
        return Edit($"Move {seg.Entry.Animation}", [s], () => ScheduleEditor.MoveStart(s, seg.Table, seg.Entry, minute));
    }

    static IEnumerable<(ScheduleTable, ScheduleTable?)> Pairs(CharacterSchedule rhythm, CharacterSchedule now) =>
        rhythm.Tables.Select(tb => (tb, now.Tables.FirstOrDefault(x => x.Index == tb.Index)));

    /// Two characters trade their whole schedules. Each day keeps its own rhythm; it moves with the day.
    public EditOutcome SwapSchedules(CharacterSchedule a, CharacterSchedule b) =>
        Edit($"Swap {PeopleNames.Of(a)} and {PeopleNames.Of(b)}", [a, b], () => ScheduleEditor.SwapSchedules(a, b, Dependencies, Knows),
            was => Pairs(was(b), a).Concat(Pairs(was(a), b)));

    /// One character takes a copy of another's whole schedule.
    public EditOutcome CopySchedule(CharacterSchedule from, CharacterSchedule to) =>
        Edit($"Copy {PeopleNames.Of(from)} onto {PeopleNames.Of(to)}", [to], () => ScheduleEditor.CopySchedule(from, to, Dependencies, Knows), _ => Pairs(Image(from), to));

    /// Two tables (by index, -1 = Default) trade their steps.
    public EditOutcome SwapTables(CharacterSchedule a, int tableA, CharacterSchedule b, int tableB)
    {
        if (a.Tables.FirstOrDefault(t => t.Index == tableA) is not { } ta || b.Tables.FirstOrDefault(t => t.Index == tableB) is not { } tb)
            return EditOutcome.Refused("Swap tables", "One of the two tables is no longer there.");
        return Edit($"Swap [{ta.Label}] and [{tb.Label}]", [a, b], () => ScheduleEditor.SwapTables(a, ta, b, tb, Dependencies, Knows), was =>
        {
            var pairs = new List<(ScheduleTable, ScheduleTable?)>();
            ScheduleTable Before(CharacterSchedule x, int index) => was(x).Tables.First(t => t.Index == index);
            foreach (var t in was(a).Tables)
            {
                var keeps = t.Index == tableA ? Before(b, tableB) : a == b && t.Index == tableB ? Before(a, tableA) : t;
                pairs.Add((keeps, a.Tables.FirstOrDefault(x => x.Index == t.Index)));
            }
            if (b != a) foreach (var t in was(b).Tables) pairs.Add((t.Index == tableB ? Before(a, tableA) : t, b.Tables.FirstOrDefault(x => x.Index == t.Index)));
            return pairs;
        });
    }

    /// Undoes the last edit (schedules and scene files together) and announces it; returns what it put back, null
    /// when there is nothing to undo. A step whose scene copy was dropped since is no longer in the list
    /// (<see cref="ScheduleHistory.Forget(IHistoryDocument)"/>), so what is undone is always really put back.
    public SessionChange? Undo() => Announce(ChangeReason.Undo, _history.Undo());
    public SessionChange? Redo() => Announce(ChangeReason.Redo, _history.Redo());
    /// Undoes one older step by its number (P20; the tab's list of changes checks first that no later step needs it).
    internal SessionChange? UndoStep(long id) => Announce(ChangeReason.Undo, _history.UndoStep(id));

    // ------------------------------------------------------------------ writing

    static string TableName(int index, IReadOnlyList<object?> conditions) =>
        index < 0 ? "[Default]" : index < conditions.Count && conditions[index] is Dictionary<string, object?> c
            ? "[" + new ScheduleTable { Raw = c, Index = index }.Label + "]" : $"[#{index}]";

    /// The document to write for an edited schedule into a mod whose own copy of the file is <paramref name="target"/>
    /// (read from that mod, or the game's when it has none): the target's copy with the tables this session
    /// changed put in. Null with <paramref name="conflict"/> set when the target's copy of a changed table is not
    /// the table the edit was made on, unless <paramref name="replace"/>: then the edited tables go in all the same
    /// (the user chose to replace the target's; <paramref name="conflict"/> still names them).
    static Dictionary<string, object?>? Merge(CharacterSchedule s, Tables was, CharacterSchedule target, out string? conflict, bool replace = false)
    {
        conflict = null;
        var now = Tables.Of(s);
        var theirs = Tables.Of(target);
        var doc = ScheduleEditor.Copy(target.Own);
        var differ = new List<string>();
        if (!BymlDoc.DeepEqual(was.Default, now.Default))
        {
            if (!BymlDoc.DeepEqual(theirs.Default, was.Default)) differ.Add("[Default]");
            if (now.Default == null) doc.Remove("DefaultSchedule"); else doc["DefaultSchedule"] = now.Default;
        }
        if (!BymlDoc.DeepEqual(was.Conditional, now.Conditional))
        {
            var a = was.Conditions; var b = now.Conditions; var t = theirs.Conditions;
            if (a.Count != b.Count || t.Count != a.Count)
            {
                // tables were added or removed (a whole day traded or copied): the list is one unit
                if (!BymlDoc.DeepEqual(theirs.Conditional, was.Conditional)) differ.Add("its conditional tables");
                if (now.Conditional == null) doc.Remove("ConditionalSchedule"); else doc["ConditionalSchedule"] = now.Conditional;
            }
            else
            {
                var list = new List<object?>(t);
                for (int i = 0; i < a.Count; i++)
                {
                    if (BymlDoc.DeepEqual(a[i], b[i])) continue;
                    if (!BymlDoc.DeepEqual(t[i], a[i])) differ.Add(TableName(i, a));
                    list[i] = b[i];
                }
                doc["ConditionalSchedule"] = list;
            }
        }
        if (differ.Count == 0) return doc;
        conflict = string.Join(", ", differ);
        return replace ? doc : null;
    }

    /// The unsaved schedules whose edited tables differ in <paramref name="mod"/>'s copy (see <see cref="Merge"/>),
    /// with those tables and whether the mod has its own copy (else it uses the game's).
    List<(CharacterSchedule Schedule, string Tables, bool TheirOwn)> Differing(ModTarget mod)
    {
        var res = new List<(CharacterSchedule, string, bool)>();
        if (_history.Dirty.Count == 0) return res;
        var target = ScheduleReader.Open(_studio, mod.Root);
        foreach (var s in _history.Dirty)
        {
            try
            {
                if (target.One(s.RomfsPath, s.PackMember) is { } theirs && Merge(s, _baseline.GetValueOrDefault(s) ?? Tables.Of(s), theirs, out var conflict) == null)
                    res.Add((s, conflict!, theirs.ReadFromMod != null));
            }
            catch { }   // the write itself reports what is wrong with that schedule
        }
        return res;
    }

    /// Asks <see cref="ReplaceDiffering"/> whether the edited tables may replace the target's differing ones.
    /// One question for everything that differs: edited tables, edited scene files (where characters are placed) and
    /// place lines; yes replaces them all, no refuses them all.
    bool AskReplace(ModTarget mod)
    {
        if (ReplaceDiffering is not { } ask) return false;
        var differing = Differing(mod);
        var scenes = DifferingScenes(mod);
        var talks = DifferingTalks(mod);
        if (differing.Count + scenes.Count + talks.Count == 0) return false;
        var lines = differing.Select(d => $"• {d.Schedule.Name}: {d.Tables} (you edited the copy from {ReadFrom(d.Schedule)}; \"{mod.Name}\" {(d.TheirOwn ? "has its own" : "uses the game's")})")
            .Concat(scenes.Select(s => $"• where characters are placed in {s}"))
            .Concat(talks.Select(t => $"• the lines {t} says at the places it was moved to"))
            .ToList();
        return ask($"Some things you edited are different in \"{mod.Name}\":\n\n{string.Join("\n", lines.Take(10))}" +
                   (lines.Count > 10 ? $"\n… and {lines.Count - 10} more" : "") +
                   $"\n\nReplace them in \"{mod.Name}\" with your edits? What \"{mod.Name}\" had there is replaced (each file is backed up first). " +
                   "No leaves these edits unsaved.");
    }

    /// Where to write a refused schedule instead: the mod its copy was read from, else the mod the schedules were
    /// read through (it uses the game's copy the edits were made on).
    string InsteadOf(CharacterSchedule s, ModTarget mod)
    {
        string again = ReplaceDiffering != null ? $", or save again and choose to replace \"{mod.Name}\"'s tables" : "";
        if (s.ReadFromMod != null) return $"Save into {ReadFrom(s)} instead{again}.";
        if (_readRoot.Length > 0 && !_readRoot.Equals(Norm(mod.Root), StringComparison.OrdinalIgnoreCase))
            return $"Save into the mod \"{Path.GetFileName(_readRoot.TrimEnd('\\', '/'))}\" instead (it uses the game's copy these edits were made on){again}.";
        return $"Save into a mod that has no copy of its own instead{again}.";
    }

    /// Writes the unsaved schedules into a mod, and the scene files edited for where characters are
    /// (ScheduleSession.Scenes.cs; a scene whose copy in the target mod is not the one the edits were made on is
    /// refused the same way).
    ///
    /// The rule for a mod other than the one a schedule was read from: only what was changed in this session goes
    /// in. Each schedule is read again from the target mod (its copy, or the game's when it has none), and the
    /// tables edited here replace the same tables of that copy; everything else of the target's file stays as the
    /// target has it. So edits a schedule already carried from the mod it was read from are never copied into
    /// another mod. When the target's copy of an edited table is not the table the edit was made on (the other
    /// mod changed it too, or the first mod's earlier edits are in it), the edit has nothing right to land on:
    /// that schedule is refused, with a message naming the table, both mods and the mod to write it into instead, and
    /// stays unsaved; or, when <see cref="ReplaceDiffering"/> says yes, the edited tables replace the target's.
    ///
    /// Loose files are written one by one, every quest-step variant in one rewrite of the pack; a file that fails
    /// doesn't stop the others. A written schedule becomes the target mod's copy (read back from it): it is saved,
    /// its warnings are settled, and its undo steps stay unless the copy it now is differs from what was shown.
    public WriteReport Write(ModTarget mod)
    {
        var dirtyScenes = DirtyScenes.ToList();
        var dirtyTalks = DirtyTalks.ToList();
        var refused = new List<(string, string)>();
        var written = new List<CharacterSchedule>();
        bool replace = AskReplace(mod);   // before anything is written
        WriteReport report;
        try
        {
            // place talk: added and changed ones before the schedules that name them, removed ones after
            var talkFiles = new List<WrittenFile>();
            var hold = new HashSet<string>(StringComparer.Ordinal);
            var removals = WriteTalkPuts(mod, talkFiles, refused, hold, replace);
            var files = WriteScenes(mod, refused, replace);
            files.AddRange(talkFiles);
            report = WriteSchedules(mod, files, refused, written, hold, replace);
            var removed = new List<WrittenFile>();
            WriteTalkRemovals(mod, removals, removed, refused);
            if (removed.Count > 0) report = report with { Files = report.Files.Concat(removed).ToList() };
        }
        finally
        {
            var savedScenes = dirtyScenes.Except(DirtyScenes).ToList();
            bool talks = dirtyTalks.Except(DirtyTalks).Any();
            // the scenes written are the mod's files now: other mods' reads of them are dropped, this one is checked again
            if (savedScenes.Count > 0) Places.FilesChanged(mod.Root);
            if (written.Count + savedScenes.Count > 0 || talks)
                Announce(new SessionChange(ChangeReason.Write, (written.Count > 0 ? SessionParts.Schedules : 0) | (savedScenes.Count > 0 ? SessionParts.Scenes : 0) | (talks ? SessionParts.Talks : 0), null, written, savedScenes));
        }
        return report;
    }

    WriteReport WriteSchedules(ModTarget mod, List<WrittenFile> scenes, List<(string, string)> refused, List<CharacterSchedule> written, ISet<string>? hold = null, bool replace = false)
    {
        var dirty = _history.Dirty;
        var documents = new List<(CharacterSchedule, byte[])>();
        if (dirty.Count == 0) return new WriteReport(mod, scenes, refused);
        var target = ScheduleReader.Open(_studio, mod.Root);
        foreach (var s in dirty)
        {
            if (hold != null && hold.Contains(s.Name))
            {
                refused.Add((s.Name, "its place talk was not written (see above), and the schedule would name an event the mod doesn't have."));
                continue;
            }
            try
            {
                var theirs = target.One(s.RomfsPath, s.PackMember);
                var was = _baseline.GetValueOrDefault(s) ?? Tables.Of(s);
                if (theirs == null) { refused.Add((s.Name, $"neither \"{mod.Name}\" nor the game has {s.PackMember ?? s.RomfsPath}.")); continue; }
                var doc = Merge(s, was, theirs, out string? conflict, replace);
                if (doc == null)
                {
                    string theirCopy = theirs.ReadFromMod != null ? $"\"{mod.Name}\" has its own" : $"\"{mod.Name}\" has none of its own, so it uses the game's";
                    refused.Add((s.Name, $"the edits to {conflict} were made on the copy read from {ReadFrom(s)}, and {theirCopy}, which is different there. " +
                        $"Writing would either lose what \"{mod.Name}\" has or carry the other copy's earlier edits into it. " + InsteadOf(s, mod)));
                    continue;
                }
                documents.Add((s, BymlDoc.Write(doc, theirs.Version)));
            }
            catch (Exception e) { refused.Add((s.Name, e.Message)); }
        }
        var results = ScheduleWriter.WriteFiles(_studio, mod, documents);
        // what was written is read back from the mod: the schedule is that copy from now on
        var after = ScheduleReader.Open(_studio, mod.Root);
        foreach (var f in results.Where(f => f.Ok))
            foreach (var s in f.Schedules)
            {
                try { if (after.One(s.RomfsPath, s.PackMember) is { } read) Adopt(s, read); } catch { }
                _history.MarkSaved(s);
                _baseline[s] = Tables.Of(s);
                written.Add(s);
            }
        return new WriteReport(mod, results.Select(f => new WrittenFile(f.RomfsPath, f.Schedules.Select(s => s.Name).ToList(), f.Write, f.Error)).Concat(scenes).ToList(), refused);
    }
}
