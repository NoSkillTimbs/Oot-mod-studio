namespace OotModStudio.Schedule;

public static partial class ScheduleEditor
{
    /// Whether a character has an animation sequence (by name); null when unknown.
    public delegate bool KnowsAnimation(string character, string animation);

    /// Plans a drop of a node on a table at a minute of the day. Null when the table has no steps.
    ///   The node starts where it is dropped, snapped to a five-minute mark of the clock and, within
    ///   <paramref name="snapToStart"/> minutes of it, to the step's start (<see cref="DropKeys.ToTheMinute"/>: no
    ///   snapping). It never leaves the step: its start stays inside, and its length is cut where the step ends.
    ///   A node that starts with the step and covers it fills the step; so does <see cref="DropKeys.Fill"/>.
    ///   <see cref="DropKeys.Trade"/> with a node dragged from a step (<paramref name="from"/>) trades the two.
    /// <paramref name="fromCharacter"/>: whose step is dragged (for the hint).
    public static DropPlan? PlanDrop(CharacterSchedule s, ScheduleTable t, int minute, StoredNode node, DropKeys keys = DropKeys.ToTheMinute, double snapToStart = 0, StepKey? from = null, string? fromCharacter = null)
    {
        minute = ((minute % Timeline.Day) + Timeline.Day) % Timeline.Day;
        var target = Timeline.At(t, minute);
        if (target == null) return null;
        var step = StepKey.Of(s, target);
        string name = node.Label ?? node.Animation, who = s.Character;
        string span = $"{ScheduleEntry.Clock(target.Start)}–{ScheduleEntry.Clock(target.End)}";
        if (from == step)
            return new DropPlan(s.Name, t.Index, DropMode.Insert, step.Start, target.Minutes, target.Start, target.End, "Drop it on another step, another layer or character, or the storage box.", Nothing: true);
        string trade = from != null ? "   Alt: trade the two steps" : "";
        if ((keys & DropKeys.Trade) != 0 && from != null)
            return new DropPlan(s.Name, t.Index, DropMode.Swap, step.Start, target.Minutes, target.Start, target.End,
                $"Release to trade: {who} plays {name} {span}, and {fromCharacter ?? "the other"} plays {target.Entry.Animation} instead.");
        string fill = $"Release: {who} plays {name} for the whole step, {span} at {target.Entry.Action}." + trade;
        if ((keys & DropKeys.Fill) != 0)
            return new DropPlan(s.Name, t.Index, DropMode.Fill, step.Start, target.Minutes, target.Start, target.End, fill);

        int rel = ((minute - step.Start) % Timeline.Day + Timeline.Day) % Timeline.Day;      // minutes into the step
        if ((keys & DropKeys.ToTheMinute) == 0)
        {
            rel += (int)Math.Round(minute / 5.0) * 5 - minute;                               // to a five-minute mark of the clock
            if (rel < snapToStart) rel = 0;
        }
        rel = Math.Clamp(rel, 0, target.Minutes - 1);
        int minutes = Math.Clamp(node.Minutes, 1, target.Minutes - rel);
        if (rel == 0 && minutes >= target.Minutes)
            return new DropPlan(s.Name, t.Index, DropMode.Fill, step.Start, target.Minutes, target.Start, target.End, fill);
        int start = (step.Start + rel) % Timeline.Day;
        return new DropPlan(s.Name, t.Index, DropMode.Insert, start, minutes, target.Start, target.End,
            $"Release: {who} plays {name} {ScheduleEntry.Clock(start)}–{ScheduleEntry.Clock(start + minutes)} at {target.Entry.Action}, then {target.Entry.Animation} resumes.   Ctrl: fill the whole step{trade}   Shift: to the minute");
    }

    /// Puts a stored node on a timeline at a minute, to the minute (no snapping): see <see cref="PlanDrop"/>.
    public static EditResult Place(CharacterSchedule s, ScheduleTable t, int start, StoredNode node, PlaceMode mode, DependencyIndex? deps = null, KnowsAnimation? knows = null, double? clipSeconds = null)
    {
        var plan = PlanDrop(s, t, start, node, DropKeys.ToTheMinute | (mode == PlaceMode.Fill ? DropKeys.Fill : DropKeys.None));
        if (plan == null) { var r0 = new EditResult(); r0.Errors.Add($"{t.Label} has no steps to put it in."); return r0; }
        return Place(s, plan, node, deps, knows, clipSeconds);
    }

    /// Does exactly what a plan says (Insert or Fill; a trade is <see cref="SwapSegments"/>). The step keeps its
    /// action (its place) and its times; what it plays (animations, emotion and the other settings) comes from
    /// the node.
    public static EditResult Place(CharacterSchedule s, DropPlan plan, StoredNode node, DependencyIndex? deps = null, KnowsAnimation? knows = null, double? clipSeconds = null)
    {
        var r = new EditResult();
        if (plan.Nothing) { r.Errors.Add("That is the step it came from."); return r; }
        if (plan.Mode == DropMode.Swap) { r.Errors.Add("A trade needs the step that was dragged."); return r; }
        if (plan.Step.TableIn(s) is not { } t || plan.Step.In(s) is not { } seg) { r.Errors.Add("That step is no longer on the timeline."); return r; }
        var from = node.StepDoc();
        if (plan.Mode == DropMode.Fill)
        {
            Check(s, t, seg, node.Animation, seg.Minutes, deps, clipSeconds, r);
            string was = seg.Entry.Animation;
            ApplyPerformance(seg.Entry.Raw, from);
            Reload(s);
            r.Done.Add($"{t.Label}: {ScheduleEntry.Clock(seg.Start)}-{ScheduleEntry.Clock(seg.End)} now plays {node.Animation} (was {was}) at {seg.Entry.Action}");
        }
        else
        {
            r = InsertPiece(s, t, plan.Start, plan.Minutes, node.Animation, e => ApplyPerformance(e, from), deps, clipSeconds);
            if (r.Ok && plan.Minutes < node.Minutes) r.Notes.Add($"Shortened from {node.Minutes} to {plan.Minutes} min to end where the next step starts; step times don't move.");
        }
        if (r.Ok) CheckAnimations(s, [node.Animation, .. Animations(from)], knows, r);
        return r;
    }

    /// Two steps trade what they play (same or different characters); each keeps its place and its times.
    public static EditResult SwapSegments(CharacterSchedule a, Segment sa, CharacterSchedule b, Segment sb, DependencyIndex? deps = null, KnowsAnimation? knows = null)
    {
        var r = new EditResult();
        if (sa.Entry.Raw == sb.Entry.Raw) { r.Errors.Add("That is the same step."); return r; }
        Check(a, sa.Table, sa, sb.Entry.Animation, sa.Minutes, deps, null, r);
        Check(b, sb.Table, sb, sa.Entry.Animation, sb.Minutes, deps, null, r);
        string animA = sa.Entry.Animation, animB = sb.Entry.Animation;
        var rawA = Copy(sa.Entry.Raw); var rawB = Copy(sb.Entry.Raw);
        ApplyPerformance(sa.Entry.Raw, rawB);
        ApplyPerformance(sb.Entry.Raw, rawA);
        Reload(a);
        if (b != a) Reload(b);
        r.Done.Add($"{a.Character} {ScheduleEntry.Clock(sa.Start)}-{ScheduleEntry.Clock(sa.End)} now plays {animB}");
        r.Done.Add($"{b.Character} {ScheduleEntry.Clock(sb.Start)}-{ScheduleEntry.Clock(sb.End)} now plays {animA}");
        if (a.Character != b.Character)
        {
            CheckAnimations(a, [animB, .. Animations(rawB)], knows, r);
            CheckAnimations(b, [animA, .. Animations(rawA)], knows, r);
        }
        var notes = r.Notes.Distinct().ToList(); r.Notes.Clear(); r.Notes.AddRange(notes);
        return r;
    }

    /// Two tables trade their steps (the same character's, or two characters'). Conditions and talk events stay.
    public static EditResult SwapTables(CharacterSchedule a, ScheduleTable ta, CharacterSchedule b, ScheduleTable tb, DependencyIndex? deps = null, KnowsAnimation? knows = null)
    {
        var r = new EditResult();
        if (ta.Raw == tb.Raw) { r.Errors.Add("That is the same table."); return r; }
        var stepsA = DeepCopy(ta.Raw.GetValueOrDefault("ActionSchedule")) ?? new List<object?>();
        var stepsB = DeepCopy(tb.Raw.GetValueOrDefault("ActionSchedule")) ?? new List<object?>();
        var actionsA = Actions(a); var actionsB = Actions(b);
        ta.Raw["ActionSchedule"] = stepsB;
        tb.Raw["ActionSchedule"] = stepsA;
        Reload(a);
        if (b != a) Reload(b);
        r.Done.Add($"{a.Character} [{ta.Label}] and {b.Character} [{tb.Label}] traded their steps.");
        CheckFit(a, actionsA, deps, knows, r);
        if (b != a) CheckFit(b, actionsB, deps, knows, r);
        return r;
    }

    /// Two characters trade their whole schedules: every table's steps and the conditions of the conditional
    /// tables. Talk and near events stay with their character (they start that character's conversations).
    public static EditResult SwapSchedules(CharacterSchedule a, CharacterSchedule b, DependencyIndex? deps = null, KnowsAnimation? knows = null)
    {
        var r = new EditResult();
        if (a == b) { r.Errors.Add("Choose another character to trade schedules with."); return r; }
        var da = Docs(a); var db = Docs(b);
        var actionsA = Actions(a); var actionsB = Actions(b);
        Assign(a, db, da);
        Assign(b, da, db);
        r.Done.Add($"{a.Character} now lives {b.Character}'s day and {b.Character} lives {a.Character}'s.");
        r.Notes.Add("Talk and near events stayed with their character, so each still has its own conversations.");
        CheckFit(a, actionsA, deps, knows, r);
        CheckFit(b, actionsB, deps, knows, r);
        return r;
    }

    /// One character takes a copy of another's whole schedule (the other is unchanged).
    public static EditResult CopySchedule(CharacterSchedule from, CharacterSchedule to, DependencyIndex? deps = null, KnowsAnimation? knows = null)
    {
        var r = new EditResult();
        if (from == to) { r.Errors.Add("Choose another character to copy from."); return r; }
        var actions = Actions(to);
        Assign(to, Docs(from), Docs(to));
        r.Done.Add($"{to.Character} now lives a copy of {from.Character}'s day.");
        r.Notes.Add("Talk and near events stayed, so it still has its own conversations.");
        CheckFit(to, actions, deps, knows, r);
        return r;
    }

    /// Removes a piece that was put inside a step: the step before it runs on through it. Only a piece standing at
    /// the same place as the step before it can go; otherwise a step time would move.
    public static EditResult Remove(CharacterSchedule s, ScheduleTable t, ScheduleEntry e)
    {
        var r = new EditResult();
        var segs = Timeline.Segments(t);
        int i = segs.FindIndex(x => x.Entry.Raw == e.Raw);
        if (i < 0) { r.Errors.Add("That step is no longer on the timeline."); return r; }
        if (segs.Count < 2) { r.Errors.Add("This is the only step of the day; a day needs at least one. Change what it plays instead."); return r; }
        var prev = segs[(i - 1 + segs.Count) % segs.Count];
        if (!ScheduleEntry.SamePlace(prev.Entry, e))
        {
            r.Errors.Add($"{ScheduleEntry.Clock(segs[i].Start)} is when {s.Character} goes to {e.Action}. Removing it would move a step time, and others may time themselves on it. Only pieces put inside a step can be removed.");
            return r;
        }
        ((List<object?>)t.Raw["ActionSchedule"]!).Remove(e.Raw);
        Reload(s);
        r.Done.Add($"{t.Label}: removed {segs[i]}; {prev.Entry.Animation} runs on until {ScheduleEntry.Clock(segs[i].End)}.");
        return r;
    }

    /// Whether the start of a step can be dragged: only when it stands at the same place as the step before it.
    public static bool CanMoveStart(ScheduleTable t, ScheduleEntry e)
    {
        var segs = Timeline.Segments(t);
        int i = segs.FindIndex(x => x.Entry.Raw == e.Raw);
        return i >= 0 && segs.Count > 1 && ScheduleEntry.SamePlace(segs[(i - 1 + segs.Count) % segs.Count].Entry, e);
    }

    /// The minutes a piece's start can be moved to: after the start of the step before it, before its own end.
    /// On the same unwrapped line as its segment (Lo can be negative, Hi past 24:00). Null when it can't move.
    public static (int Lo, int Hi)? StartRange(ScheduleTable t, ScheduleEntry e)
    {
        var segs = Timeline.Segments(t);
        int i = segs.FindIndex(x => x.Entry.Raw == e.Raw);
        if (i < 0 || segs.Count < 2) return null;
        var prev = segs[(i - 1 + segs.Count) % segs.Count];
        if (!ScheduleEntry.SamePlace(prev.Entry, e)) return null;
        return (segs[i].Start - prev.Minutes + 1, segs[i].End - 1);
    }

    /// A minute of the day (or one already unwrapped) as the nearest minute of [lo, hi] on the unwrapped line.
    public static int IntoRange(int minute, int lo, int hi)
    {
        int m = ((minute % Timeline.Day) + Timeline.Day) % Timeline.Day;
        int[] same = [m - Timeline.Day, m, m + Timeline.Day];
        foreach (int x in same) if (x >= lo && x <= hi) return x;
        return same.Select(x => Math.Clamp(x, lo, hi)).MinBy(c => same.Min(x => Math.Abs(x - c)));
    }

    /// Moves the start of a piece (the edge between it and the step before it) to another minute, between the
    /// start of the step before and its own end.
    public static EditResult MoveStart(CharacterSchedule s, ScheduleTable t, ScheduleEntry e, int minute)
    {
        var r = new EditResult();
        var segs = Timeline.Segments(t);
        int i = segs.FindIndex(x => x.Entry.Raw == e.Raw);
        if (i < 0) { r.Errors.Add("That step is no longer on the timeline."); return r; }
        if (!CanMoveStart(t, e)) { r.Errors.Add($"{ScheduleEntry.Clock(segs[i].Start)} is a step time ({s.Character} changes place there); step times don't move."); return r; }
        var seg = segs[i];
        var (lo, hi) = StartRange(t, e)!.Value;
        int m = IntoRange(minute, lo, hi);
        if (m == seg.Start) return r;
        SetStart(e.Raw, ((m % Timeline.Day) + Timeline.Day) % Timeline.Day);
        Sort((List<object?>)t.Raw["ActionSchedule"]!);
        Reload(s);
        r.Done.Add($"{t.Label}: {e.Animation} now starts at {ScheduleEntry.Clock(m)}.");
        return r;
    }

    // ------------------------------------------------------------------ helpers

    /// What a step plays: its Setting. The action, anchor, warp flag and times stay with the receiving step.
    static void ApplyPerformance(Dictionary<string, object?> step, Dictionary<string, object?> from)
    {
        if (from.GetValueOrDefault("Setting") is Dictionary<string, object?> st) step["Setting"] = Copy(st);
        else step.Remove("Setting");
    }

    /// The sequence names a step element asks for.
    public static IEnumerable<string> Animations(Dictionary<string, object?> step)
    {
        if (step.GetValueOrDefault("Setting") is not Dictionary<string, object?> st) yield break;
        foreach (var k in new[] { "ArrivalAS", "WaitArrivalAS", "MovingAS" })
            if (st.GetValueOrDefault(k) is string { Length: > 0 } a) yield return a;
    }

    static void CheckAnimations(CharacterSchedule s, IEnumerable<string> names, KnowsAnimation? knows, EditResult r)
    {
        if (knows == null) return;
        var missing = names.Where(n => n.Length > 0 && n != "(default)").Distinct().Where(n => !knows(s.Character, n)).ToList();
        if (missing.Count > 0) r.Warnings.Add(MissingAnimations(s.Character, missing));
    }

    public const string NoAnimationNamed = "has no animation named";
    const string PickOwn = "Pick one of its own animations for those steps.";

    /// The warning for names the character doesn't have.
    public static string MissingAnimations(string character, IReadOnlyList<string> missing) =>
        $"{character} {NoAnimationNamed} {string.Join(", ", missing.Take(6))}{(missing.Count > 6 ? $" (+{missing.Count - 6} more)" : "")}: it will stand in its default pose there. {PickOwn}";

    /// The same warning for a character whose sequences are known (from its sequence file): a step names an
    /// animation sequence, and the name isn't one of them.
    public static string InSequenceTerms(string warning) => warning
        .Replace(NoAnimationNamed, "has no animation sequence named")
        .Replace(PickOwn, "A step names a sequence, not a clip: pick one of its sequences (the Plays list). An imported clip plays only when a sequence names it, so import it as a replacement for a clip a sequence already plays.");

    static HashSet<uint> Actions(CharacterSchedule s) => s.Tables.SelectMany(t => t.Entries).Select(e => e.ActionHash).ToHashSet();

    /// The "Action…" steps that no place of the character has an anchor for.
    internal static List<string> UnanchoredActions(IEnumerable<ScheduleEntry> entries, IReadOnlyList<Placement> placements) =>
        entries.Where(e => e.Action.StartsWith("Action", StringComparison.Ordinal) && placements.All(p => p.AnchorFor(e) == null)).Select(e => e.Action).Distinct().OrderBy(x => x).ToList();

    /// After a schedule got steps from elsewhere: places it has no anchor for, gatherings it no longer attends,
    /// animations it doesn't have.
    static void CheckFit(CharacterSchedule s, HashSet<uint> actionsBefore, DependencyIndex? deps, KnowsAnimation? knows, EditResult r)
    {
        var entries = s.Tables.SelectMany(t => t.Entries).ToList();
        if (s.Placements.Count > 0)
        {
            // every place the character has counts: only its first was asked, so a step anchored at its second place
            // (another scene) was said to have none
            var lost = UnanchoredActions(entries, s.Placements);
            if (lost.Count > 0) r.Warnings.Add($"{s.Character} has no place for {string.Join(", ", lost)} in {string.Join(" or ", s.Placements.Select(x => x.Scene).Distinct())} (no anchor placed for it): it will stay where it is during those steps.");
        }
        else if (entries.Any(e => !actionsBefore.Contains(e.ActionHash)))
            r.Warnings.Add($"{s.Character} now has steps at places it didn't use before ({string.Join(", ", entries.Where(e => !actionsBefore.Contains(e.ActionHash)).Select(e => e.Action).Distinct().Take(6))}). Use \"Show places\" to check it has an anchor for each.");
        if (deps != null)
        {
            var now = entries.Select(e => e.ActionHash).ToHashSet();
            foreach (uint gone in actionsBefore.Where(a => !now.Contains(a)))
                foreach (var d in deps.On(s.Character, gone).DistinctBy(d => (d.Waiter, d.Event)))
                    r.Warnings.Add($"{d.Waiter} gathers with {s.Character} at {d.ActionName}, which its new day never visits{(d.Event != null ? $" ({EventHook.ShortEvent(d.Event)} won't start)" : "")}.");
        }
        CheckAnimations(s, entries.SelectMany(e => Animations(e.Raw)), knows, r);
    }

    sealed record TableDocs(Dictionary<string, object?>? Default, List<object?> Conditional);

    static TableDocs Docs(CharacterSchedule s) => new(
        DeepCopy(s.Merged.GetValueOrDefault("DefaultSchedule")) as Dictionary<string, object?>,
        DeepCopy(s.Merged.GetValueOrDefault("ConditionalSchedule")) as List<object?> ?? []);

    /// Gives a schedule the incoming tables, keeping its own events: the default table keeps its events; a
    /// conditional table keeps the events of the receiver's table at the same position, else the default's.
    static void Assign(CharacterSchedule s, TableDocs incoming, TableDocs own)
    {
        object? defaultEvents = own.Default?.GetValueOrDefault("EventEntry");
        if (incoming.Default != null)
        {
            var d = Copy(incoming.Default);
            SetEvents(d, defaultEvents);
            s.Merged["DefaultSchedule"] = d;
        }
        var list = new List<object?>();
        for (int i = 0; i < incoming.Conditional.Count; i++)
        {
            if (incoming.Conditional[i] is not Dictionary<string, object?> c) { list.Add(DeepCopy(incoming.Conditional[i])); continue; }
            var copy = Copy(c);
            object? ev = i < own.Conditional.Count && own.Conditional[i] is Dictionary<string, object?> oc ? oc.GetValueOrDefault("EventEntry") : defaultEvents;
            SetEvents(copy, ev);
            list.Add(copy);
        }
        if (list.Count > 0 || s.Merged.ContainsKey("ConditionalSchedule")) s.Merged["ConditionalSchedule"] = list;
        Reload(s);
    }

    static void SetEvents(Dictionary<string, object?> table, object? events)
    {
        if (events == null) table.Remove("EventEntry"); else table["EventEntry"] = DeepCopy(events);
    }
}
