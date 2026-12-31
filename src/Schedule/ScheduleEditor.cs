namespace OotModStudio.Schedule;

/// Something that waits on a character being in a step: another character's OnActorGathering event
/// (TargetActor = this character, TargetAction = the step's ActionN).
public sealed record Dependency(string Waiter, string WaiterTable, string Target, uint Action, string? Event)
{
    public string ActionName => ScheduleHashes.Name(Action);
    public override string ToString() => $"{Waiter} ({WaiterTable}) gathers with {Target} while it is in {ActionName}" + (Event != null ? $" [{EventHook.ShortEvent(Event)}]" : "");
}

public sealed class DependencyIndex
{
    readonly Dictionary<(string Target, uint Action), List<Dependency>> _by = [];

    public static DependencyIndex Build(IEnumerable<CharacterSchedule> all)
    {
        var ix = new DependencyIndex();
        foreach (var s in all)
            foreach (var t in s.Tables)
                foreach (var ev in t.Events.Where(e => e.IsGathering))
                    for (int i = 0; i < ev.TargetActors.Count; i++)
                    {
                        uint act = i < ev.TargetActions.Count ? ev.TargetActions[i] : 0;
                        var d = new Dependency(s.Character, t.Label, ev.TargetActors[i], act, ev.TalkEvent ?? ev.NearEvent ?? ev.EventName);
                        var k = (d.Target, act);
                        if (!ix._by.TryGetValue(k, out var l)) ix._by[k] = l = [];
                        l.Add(d);
                    }
        return ix;
    }

    public IReadOnlyList<Dependency> On(string character, uint action) => _by.TryGetValue((character, action), out var l) ? l : [];
    public IEnumerable<Dependency> All => _by.Values.SelectMany(x => x);
}

/// What an edit did, and what it might break.
public sealed class EditResult
{
    public bool Ok => Errors.Count == 0;
    public List<string> Errors { get; } = [];
    public List<string> Warnings { get; } = [];
    /// Facts worth knowing that don't break anything.
    public List<string> Notes { get; } = [];
    public List<string> Done { get; } = [];
}

/// Edits on a character's schedule that keep its rhythm: the day stays 24 hours, the new animation takes part (or all)
/// of an existing step, and no existing step boundary moves (other characters and events time themselves on them).
///   Insert: the animation plays from a time for a length inside one step; that step is split around it and resumes
///           afterwards. The inserted piece keeps the step's action, so the character stays at the same place.
///   Replace: a whole step plays another animation (same place, same times).
/// Warnings: a clip longer than the time it gets, a step another character gathers on, a wander/home/sleep step
/// (they have no fixed spot), steps whose table has talk events.
public static partial class ScheduleEditor
{
    /// Real seconds per game minute. The engine this remake runs on keeps 1 in-game minute = 1 real second
    /// (a 24-minute day); used only for the "clip longer than the segment" warning.
    public const double SecondsPerGameMinute = 1.0;

    public static ScheduleTable Table(CharacterSchedule s, string key) =>
        s.Tables.FirstOrDefault(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase) || t.Label.Equals(key, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"{s.Name} has no table '{key}' (it has: {string.Join(", ", s.Tables.Select(t => t.Key))})");

    /// Plays <paramref name="animation"/> (an AS name) from <paramref name="start"/> for <paramref name="minutes"/>.
    public static EditResult Insert(CharacterSchedule s, ScheduleTable t, int start, int minutes, string animation, DependencyIndex? deps = null, double? clipSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(animation)) { var bad = new EditResult(); bad.Errors.Add("Name the animation sequence (AS) to play."); return bad; }
        return InsertPiece(s, t, start, minutes, animation, e => SetAnimation(e, animation), deps, clipSeconds);
    }

    /// From <paramref name="start"/> to the end of the step running then, the character is at another place:
    /// <paramref name="action"/> (ActionN), doing what that step does. The step before it and the ones after stay.
    public static EditResult AddStop(CharacterSchedule s, ScheduleTable t, int start, string action, DependencyIndex? deps = null)
    {
        if (Timeline.At(t, start) is not { } seg) { var bad = new EditResult(); bad.Errors.Add($"{t.Label} has no steps to put it in."); return bad; }
        int left = seg.End - (start >= seg.Start ? start : start + Timeline.Day);
        var r = InsertPiece(s, t, start, left, seg.Entry.Animation, e => { e["ActionType"] = ScheduleHashes.Murmur3(action); e.Remove("AnchorInstanceName"); }, deps, null);
        if (r.Ok) { r.Done.Clear(); r.Done.Add($"{t.Label}: from {ScheduleEntry.Clock(start)} to {ScheduleEntry.Clock(seg.End)} it stands at the new stop"); }
        return r;
    }

    /// Takes out the steps of a stop that was added (<see cref="AddStop"/>): the step before each runs on.
    public static EditResult RemoveStop(CharacterSchedule s, ScheduleTable t, uint actionHash)
    {
        var r = new EditResult();
        var steps = (List<object?>)t.Raw["ActionSchedule"]!;
        var gone = t.Entries.Where(e => e.ActionHash == actionHash).ToList();
        if (gone.Count == 0) { r.Errors.Add("That stop is no longer on the timeline."); return r; }
        if (gone.Count == t.Entries.Count) { r.Errors.Add("This is the only stop of the day; a day needs at least one."); return r; }
        foreach (var e in gone) steps.Remove(e.Raw);
        Reload(s);
        r.Done.Add($"{t.Label}: the stop at {string.Join(", ", gone.Select(e => ScheduleEntry.Clock(e.StartMinute)))} is gone; the step before it runs on");
        return r;
    }

    /// Splits the step running at <paramref name="start"/> around a piece of <paramref name="minutes"/> and lets
    /// <paramref name="apply"/> change what the piece plays. The piece keeps the step's action (its place).
    static EditResult InsertPiece(CharacterSchedule s, ScheduleTable t, int start, int minutes, string animation, Action<Dictionary<string, object?>> apply, DependencyIndex? deps, double? clipSeconds)
    {
        var r = new EditResult();
        start = ((start % Timeline.Day) + Timeline.Day) % Timeline.Day;
        if (minutes < 1) { r.Errors.Add("The animation needs at least one minute of the day."); return r; }
        var segs = Timeline.Segments(t);
        if (segs.Count == 0) { r.Errors.Add($"{t.Label} has no steps to put it in."); return r; }
        var seg = segs.First(x => x.Contains(start));
        int s0 = start >= seg.Start ? start : start + Timeline.Day;   // unwrapped into the segment
        int end = s0 + minutes;
        if (end > seg.End)
        {
            r.Errors.Add($"{ScheduleEntry.Clock(start)} + {minutes} min runs past {ScheduleEntry.Clock(seg.End)}, where {Next(segs, seg)} starts. " +
                         $"The new animation has to fit inside one step ({seg}); step times don't move.");
            return r;
        }
        Check(s, t, seg, animation, minutes, deps, clipSeconds, r);
        var steps = (List<object?>)t.Raw["ActionSchedule"]!;
        var orig = seg.Entry.Raw;
        string resumes = seg.Entry.Animation;
        int at = steps.IndexOf(orig);
        if (s0 == seg.Start)
        {
            // the step starts with the new animation; the rest of it resumes the old one
            var resumed = Copy(orig);
            apply(orig);
            if (end < seg.End) { SetStart(resumed, end % Timeline.Day); steps.Insert(at + 1, resumed); r.Done.Add($"{ScheduleEntry.Clock(end)} {resumes} resumes"); }
        }
        else
        {
            var piece = Copy(orig);
            SetStart(piece, s0 % Timeline.Day);
            apply(piece);
            int insertAt = at + 1;
            steps.Insert(insertAt, piece);
            if (end < seg.End)
            {
                var resumed = Copy(orig);
                SetStart(resumed, end % Timeline.Day);
                steps.Insert(insertAt + 1, resumed);
                r.Done.Add($"{ScheduleEntry.Clock(end)} {resumes} resumes");
            }
        }
        Sort(steps);
        ByTheClock(steps);
        Reload(s);
        r.Done.Insert(0, $"{t.Label}: {ScheduleEntry.Clock(start)}-{ScheduleEntry.Clock(end)} plays {animation} at {seg.Entry.Action} (inside {ScheduleEntry.Clock(seg.Start)}-{ScheduleEntry.Clock(seg.End)} {resumes})");
        return r;
    }

    /// A day cut into more steps runs by the clock: the game's own days say Always for one step, Noon and Night for one
    /// pair, and Free for every step of all others, so a piece that kept one of the first three would not get its time.
    static void ByTheClock(List<object?> steps)
    {
        foreach (var e in steps.OfType<Dictionary<string, object?>>()) e["ActionTimeDivision"] = ScheduleHashes.Free;
    }

    /// The whole step plays another animation.
    public static EditResult Replace(CharacterSchedule s, ScheduleTable t, int entryIndex, string animation, DependencyIndex? deps = null, double? clipSeconds = null)
    {
        var r = new EditResult();
        var e = t.Entries.FirstOrDefault(x => x.Index == entryIndex);
        if (e == null) { r.Errors.Add($"{t.Label} has no step {entryIndex}."); return r; }
        var seg = Timeline.Segments(t).First(x => x.Entry == e);
        Check(s, t, seg, animation, seg.Minutes, deps, clipSeconds, r);
        SetAnimation(e.Raw, animation);
        Reload(s);
        r.Done.Add($"{t.Label}: {seg} now plays {animation}");
        return r;
    }

    static void Check(CharacterSchedule s, ScheduleTable t, Segment seg, string animation, int minutes, DependencyIndex? deps, double? clipSeconds, EditResult r)
    {
        double available = minutes * SecondsPerGameMinute;
        if (clipSeconds is { } cs && cs > available)
            r.Warnings.Add($"The clip is {cs:0.#} s but gets {minutes} game minute(s) ({available:0.#} s): it will be cut off when {seg.Entry.Animation} resumes.");
        if (deps != null)
            foreach (var d in deps.On(s.Character, seg.Entry.ActionHash).DistinctBy(d => (d.Waiter, d.Event)))
                r.Warnings.Add($"{d.Waiter} waits on this step ({d.ActionName}) for a gathering event{(d.Event != null ? $" ({EventHook.ShortEvent(d.Event)})" : "")}. The place stays the same, so they still meet, but {s.Character} will be doing {animation} there.");
        foreach (var ev in t.Events.Where(e => e.IsGathering))
            r.Notes.Add($"{s.Character}'s own gathering event in this table waits for {string.Join(", ", ev.TargetActors)}; their timing is unchanged.");
        if (seg.Entry.Action.StartsWith("Wander", StringComparison.Ordinal) || seg.Entry.Action == "GoBackHome")
            r.Warnings.Add($"This step is {seg.Entry.Action}: the character is walking, so an arrival animation may play only when it stops.");
        if (seg.Entry.Action.StartsWith("Sleep", StringComparison.Ordinal))
            r.Warnings.Add("This step is a sleep step: the character may be in bed (IsSleepInBed) when the animation plays.");
        if (seg.Entry.Division is "Noon" or "Night")
            r.Notes.Add("This day was split into day and night only; all its steps go by the clock now, as in the game's days with more steps.");
        if (t.Index >= 0 && t.Condition != null)
            r.Notes.Add($"Only while {(t.Reverse ? "not " : "")}{t.Condition}.");
    }

    static string Next(List<Segment> segs, Segment seg) { int i = segs.IndexOf(seg); var n = segs[(i + 1) % segs.Count]; return $"{n.Entry.Action} {n.Entry.Animation}"; }

    static void SetAnimation(Dictionary<string, object?> e, string animation)
    {
        if (e.GetValueOrDefault("Setting") is not Dictionary<string, object?> st) e["Setting"] = st = new Dictionary<string, object?>(StringComparer.Ordinal);
        st["ArrivalAS"] = animation;
        if (st.ContainsKey("WaitArrivalAS")) st["WaitArrivalAS"] = animation;
        st["EventContinueArrivalAS"] = st.GetValueOrDefault("EventContinueArrivalAS") is bool b ? b : true;
    }

    /// Writes a step's start. The number keeps the type the step already stores it as; a step that stores none
    /// gets the game's type (every StartTime and StartTime_Minutes of the game's files is an unsigned int).
    internal static void SetStart(Dictionary<string, object?> e, int minute)
    {
        object? like = e.GetValueOrDefault("StartTime") ?? e.GetValueOrDefault("StartTime_Minutes");
        e["StartTime"] = Number(minute / 60, like);
        if (minute % 60 != 0 || e.ContainsKey("StartTime_Minutes")) e["StartTime_Minutes"] = Number(minute % 60, e.GetValueOrDefault("StartTime_Minutes") ?? like);
    }

    static object Number(int v, object? like) => like switch { int => (object)v, long => (object)(long)v, ulong => (object)(ulong)v, float => (object)(float)v, double => (object)(double)v, _ => (object)(uint)v };

    /// Steps in start order, read the way <see cref="ScheduleEntry.StartMinute"/> reads them.
    static void Sort(List<object?> steps)
    {
        var sorted = steps.OfType<Dictionary<string, object?>>()
            .Select((e, i) => (e, i, m: ScheduleEntry.MinuteOf(e)))
            .OrderBy(x => x.m).ThenBy(x => x.i).Select(x => (object?)x.e).ToList();
        if (sorted.Count != steps.Count) return;
        steps.Clear(); steps.AddRange(sorted);
    }

    /// A deep copy of a BYML value.
    public static Dictionary<string, object?> Copy(Dictionary<string, object?> d) => (Dictionary<string, object?>)DeepCopy(d)!;

    public static object? DeepCopy(object? o) => o switch
    {
        Dictionary<string, object?> d => d.ToDictionary(kv => kv.Key, kv => DeepCopy(kv.Value), StringComparer.Ordinal),
        List<object?> l => l.Select(DeepCopy).ToList(),
        byte[] b => b.ToArray(),
        BymlHashDict h => Clone(h),
        _ => o,
    };

    static BymlHashDict Clone(BymlHashDict h)
    {
        var c = new BymlHashDict { Wide = h.Wide };
        foreach (var kv in h.Items) c.Items.Add(new(kv.Key, DeepCopy(kv.Value)));
        return c;
    }

    static void Reload(CharacterSchedule s) => ScheduleReader.Fill(s);

    /// The rules after any edit: each table still covers the day, every original step time (a start where the
    /// place changes) is still there, and the character is at the same place (<see cref="ScheduleEntry.SamePlace"/>) at every minute.
    public static List<string> Validate(CharacterSchedule before, CharacterSchedule after)
    {
        var problems = new List<string>();
        foreach (var tb in before.Tables)
        {
            var ta = after.Tables.FirstOrDefault(x => x.Index == tb.Index);
            if (ta == null) { problems.Add($"{tb.Label} is gone"); continue; }
            problems.AddRange(ValidateTable(tb, ta));
        }
        return problems;
    }

    /// The same rules for one table against the table whose rhythm it should keep (its own earlier state, or the
    /// table it took its steps from in a trade).
    public static List<string> ValidateTable(ScheduleTable tb, ScheduleTable ta)
    {
        var problems = new List<string>();
        var sb = Timeline.Segments(tb); var sa = Timeline.Segments(ta);
        if (sa.Sum(x => x.Minutes) != (sa.Count == 0 ? 0 : Timeline.Day)) problems.Add($"{ta.Label} no longer covers 24 h");
        for (int i = 0; i < sb.Count; i++)
        {
            var seg = sb[i];
            // a step time is where the place changes; the start of a piece inside a step may move or go
            bool stepTime = sb.Count < 2 || !ScheduleEntry.SamePlace(sb[(i - 1 + sb.Count) % sb.Count].Entry, seg.Entry);
            var now = sa.FirstOrDefault(x => x.Start % Timeline.Day == seg.Start % Timeline.Day);
            if (now == null) { if (stepTime) problems.Add($"{ta.Label}: the step time {ScheduleEntry.Clock(seg.Start)} moved"); }
            else if (!ScheduleEntry.SamePlace(now.Entry, seg.Entry)) problems.Add($"{ta.Label}: the step at {ScheduleEntry.Clock(seg.Start)} changed place ({seg.Entry.Action} -> {now.Entry.Action})");
            // every minute keeps its place (the pieces put inside a step stand where the step stood)
            for (int m = seg.Start; m < seg.End; m += 5)
                if (Timeline.At(ta, m % Timeline.Day) is { } x && !ScheduleEntry.SamePlace(x.Entry, seg.Entry))
                { problems.Add($"{ta.Label}: at {ScheduleEntry.Clock(m)} the character is somewhere else now"); break; }
        }
        return problems;
    }
}
