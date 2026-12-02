namespace OotModStudio.Schedule;

/// A character's day as the session has it now (<see cref="NpcDay"/>): the one read model the Schedules tab's views ask.
public sealed partial class ScheduleSession
{
    /// The day of a schedule: its layers, its places from the placement index (only when the index was read: this
    /// never waits for a scan; <see cref="NpcDay.PlacesKnown"/> is false until then), its place lines and what is
    /// unsaved. <paramref name="textLayerLines"/>: lines of its message file in the text layer (the Talk side knows).
    public NpcDay DayOf(CharacterSchedule s, int textLayerLines = 0)
    {
        var places = Places.Peek();
        IReadOnlyList<PlaceLinesSpot> lines = places == null || s.InPack ? [] : PlaceLinesOf(s.Character);
        return NpcDay.Of(s, places, lines, DirtyScenes.ToHashSet(StringComparer.Ordinal), DirtyTalks.Contains(s.Character), IsDirty(s), textLayerLines);
    }
}
