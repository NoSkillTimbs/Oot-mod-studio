namespace OotModStudio.Schedule;

public static partial class ScheduleEditor
{
    /// Makes one table of a schedule apply whatever the flags: its steps and event hooks become the DefaultSchedule
    /// and the conditional tables go (an empty list when the file inherits a parent, so the parent's don't come back).
    ///
    /// Why this edit: the game takes the last conditional table whose condition holds, else Default (see
    /// <see cref="Scene.NpcPlaces"/>). No flag is known to be always set, so pointing the table at such a flag is not
    /// an option; with no conditional tables left, Default is always the one in force. What it costs: whatever the
    /// other tables did is gone for this character (their places, their talk events, a quest scene that expects the
    /// character elsewhere), and a quest-step variant in the pack still takes over while its quest step runs.
    public static EditResult ForceTable(CharacterSchedule s, int index, DependencyIndex? deps = null)
    {
        var r = new EditResult();
        var t = s.Tables.FirstOrDefault(x => x.Index == index);
        if (t == null) { r.Errors.Add($"{s.Name} has no table {(index < 0 ? "Default" : "#" + index)}."); return r; }
        var others = s.Tables.Where(x => x.Index >= 0 && x.Index != index).ToList();
        if (index < 0 && others.Count == 0) { r.Errors.Add($"{s.Name} has only its Default table: it already always applies."); return r; }
        var table = Copy(t.Raw);
        foreach (var k in new[] { "ConditionFlag", "IsReverseCondition", "IsResetRecentTalkFlagOnChange" }) table.Remove(k);
        var oldDefault = s.Tables.FirstOrDefault(x => x.Index < 0);
        s.Merged["DefaultSchedule"] = table;
        if (s.Parent != null) s.Merged["ConditionalSchedule"] = new List<object?>();
        else s.Merged.Remove("ConditionalSchedule");
        ScheduleReader.Fill(s);
        r.Done.Add($"{s.Name} always does what {(index < 0 ? "its Default table" : $"table #{index} ({t.FriendlyLabel})")} says now, whatever the flags [{t.Label} became the Default; the conditional tables were removed].");
        var gone = (index >= 0 && oldDefault != null ? new[] { oldDefault } : []).Concat(others).ToList();
        foreach (var g in gone)
        {
            var events = g.Events.SelectMany(e => new[] { e.TalkEvent, e.EventName, e.NearEvent }).OfType<string>().Select(EventHook.ShortEvent).Distinct().ToList();
            r.Warnings.Add($"Gone: [{g.Label}] {g.FriendlyLabel}" + (g.Entries.Count == 0 ? " (it had no steps)" : $" ({string.Join(", ", g.Entries.Select(e => e.Action).Distinct())})") +
                           (events.Count > 0 ? $"; its events {string.Join(", ", events)} won't start any more" : "") + ".");
        }
        if (deps != null)
            foreach (var d in t.Entries.Select(e => e.ActionHash).Distinct().SelectMany(a => deps.On(s.Character, a)).DistinctBy(d => (d.Waiter, d.Event)))
                r.Notes.Add($"{d.Waiter} gathers with {s.Character} at {d.ActionName}; that still works where {d.ActionName} is.");
        if (index >= 0 && t.Entries.Count == 0) r.Warnings.Add($"Table #{index} has no steps: the character has nowhere to go and only stands where it is placed.");
        return r;
    }
}
