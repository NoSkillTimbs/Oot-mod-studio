namespace OotModStudio.Schedule;

public enum PlaceMode
{
    /// Plays from the drop time for the node's length, inside the step there (the step resumes afterwards).
    Insert,
    /// The whole step under the drop time plays the node.
    Fill,
}

/// What a drop does: put the node inside the step, give the whole step to it, or trade two steps.
public enum DropMode { Insert, Fill, Swap }

/// The keys held during a drop.
[Flags]
public enum DropKeys
{
    None = 0,
    /// Ctrl: the whole step plays the node.
    Fill = 1,
    /// Shift: no snapping to five minutes or to the step's start.
    ToTheMinute = 2,
    /// Alt: the dragged step and the one under it trade what they play.
    Trade = 4,
}

/// Where a node lands and what that does, decided once: the timeline draws it, the hint says it and the edit does
/// exactly it. <paramref name="Start"/> is a minute of the day; the node runs <paramref name="Minutes"/> from there
/// (past midnight when the step does). For Fill and Swap these are the step's own start and length.
/// <paramref name="StepStart"/>, <paramref name="StepEnd"/>: the step that receives it, on its unwrapped line
/// (the end may pass 24:00). <paramref name="Nothing"/>: the drop would do nothing (back on the step it came
/// from); the hint says so.
public sealed record DropPlan(string Schedule, int Table, DropMode Mode, int Start, int Minutes, int StepStart, int StepEnd, string Hint, bool Nothing = false)
{
    public int End => Start + Minutes;
    /// The step that receives the node.
    public StepKey Step => new(Schedule, Table, StepStart % Timeline.Day);
    /// The stretch to light up once it is done.
    public (int Start, int End) Lands => Mode == DropMode.Insert ? (Start, End) : (StepStart, StepEnd);
}
