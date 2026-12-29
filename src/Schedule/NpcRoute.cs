using OotModStudio.Scene;

namespace OotModStudio.Schedule;

/// One stop of a character's day: the step, and where it stands then. <paramref name="Wander"/>: how far it walks
/// about there, in metres (0: it stays).
public sealed record RouteStop(Segment Step, float X, float Y, float Z, float RotY, float Wander);

/// The way a character takes through one scene over a day: its steps in time order, each at the spot linked to that
/// step's action (<see cref="Placement.AnchorFor"/>), or where the character was placed when the step names none.
/// The game's files hold only the stops; the way between two of them is found while the game runs.
public sealed record NpcRoute(ScheduleTable Table, NpcPlaces.Placed Place, IReadOnlyList<RouteStop> Stops)
{
    public static NpcRoute Of(ScheduleTable table, NpcPlaces.Placed place)
    {
        var at = place.AsSchedulePlace();
        return new(table, place, [.. Timeline.Segments(table).Select(s => at.AnchorFor(s.Entry) is { } a
            ? new RouteStop(s, a.X, a.Y, a.Z, a.RotY, 0)
            : new RouteStop(s, place.X, place.Y, place.Z, place.RotY, s.Entry.Action.StartsWith("Wander", StringComparison.Ordinal) ? place.MoveRadius : 0))]);
    }

    /// The stop it is at at a minute of the day.
    public RouteStop? At(int minute) => Stops.FirstOrDefault(s => s.Step.Contains(minute));

    /// The stops gathered by spot, in the order the day first reaches them: steps at the same spot are one mark.
    public IReadOnlyList<IReadOnlyList<RouteStop>> Spots()
    {
        var res = new List<List<RouteStop>>();
        foreach (var s in Stops)
            if (res.FirstOrDefault(g => MathF.Abs(g[0].X - s.X) < .3f && MathF.Abs(g[0].Z - s.Z) < .3f) is { } same) same.Add(s);
            else res.Add([s]);
        return res;
    }
}
