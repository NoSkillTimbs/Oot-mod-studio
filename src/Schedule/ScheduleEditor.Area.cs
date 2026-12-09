using OotModStudio.Scene;

namespace OotModStudio.Schedule;

public static partial class ScheduleEditor
{
    /// Gives a character placed in a new area a row of its timeline for that area, so nodes can be added to it.
    ///
    /// The game picks a character's table by flags only: the last conditional table whose flag holds, else Default
    /// (see <see cref="NpcPlaces"/>). It ties a place to a table by giving both the same flag (Malon's Market
    /// placement and her Market table both use IsMalonAppear_Market). So:
    /// <list type="bullet">
    /// <item>a place shown under a flag (<paramref name="gate"/>) uses the table with that flag; when it has none, one is
    /// added last (it wins while the flag holds), starting as a copy of the Default table, events included, so the
    /// character keeps its usual day and talk there until it is changed;</item>
    /// <item>an "always there" place that is the character's only place (<paramref name="onlyPlace"/>) runs its day all
    /// day: the Default table, with the story tables switched off (<see cref="ForceTable"/>, the user's choice;
    /// no flag means "at this place");</item>
    /// <item>an "always there" place beside other places gets no row: every table runs there, as at the others.</item>
    /// </list>
    public static EditResult AreaTable(CharacterSchedule s, PresenceGate? gate, bool onlyPlace, string where, DependencyIndex? deps = null)
    {
        var r = new EditResult();
        string who = OotModStudio.Schedule.PeopleNames.Name(s.Character);
        if (gate != null)
        {
            if (s.Tables.LastOrDefault(gate.Matches) is { } have)
            {
                r.Notes.Add($"Its timeline row for {where} is \"{have.FriendlyLabel}\": that table already goes with {gate.Words} [{gate.Exact}].");
                return r;
            }
            var def = s.Tables.FirstOrDefault(t => t.Index < 0);
            var table = def != null ? Copy(def.Raw) : new Dictionary<string, object?>(StringComparer.Ordinal);
            table["ConditionFlag"] = gate.Flag;
            table["IsReverseCondition"] = gate.Negated;
            var list = DeepCopy(s.Merged.GetValueOrDefault("ConditionalSchedule")) as List<object?> ?? [];
            list.Add(table);
            s.Merged["ConditionalSchedule"] = list;
            Reload(s);
            r.Done.Add($"{who}'s timeline has a row for {where} now [table #{list.Count - 1}, {gate.Exact}, the flag the place shows under]. It starts as {who}'s Default day; drop nodes on it to change what {who} does there.");
            if (s.Tables.Any(t => t.Index >= 0 && t.Index < list.Count - 1 && t.Condition == gate.Flag))
                r.Notes.Add($"Another of its tables uses {gate.Flag} too; the new row is last, so it wins while the flag holds.");
            return r;
        }
        if (!onlyPlace)
        {
            r.Notes.Add($"{where} has no row of its own: it is \"always there\" beside {who}'s other places, so every row runs there as at the others. Give the place a story condition (untick \"Always there\") for a row of its own.");
            return r;
        }
        if (s.Tables.All(t => t.Index < 0))
        {
            r.Notes.Add($"{who}'s timeline row for {where} is its Default row: it runs all day there.");
            return r;
        }
        var f = ForceTable(s, -1, deps);
        if (!f.Ok) return f;
        r.Done.Add($"{who}'s Default row is its row for {where} now and runs all day there; its story rows were switched off (Undo brings them back).");
        r.Warnings.AddRange(f.Warnings);
        r.Notes.AddRange(f.Notes);
        return r;
    }
}

/// Which rows of a character's timeline belong to a new area (for the row labels): the table with the flag a new
/// place shows under, and the Default table when the character is only at "always there" new places and has no
/// other table. <paramref name="game"/>: the keys of the character's placements in the game's own files.
public static class AreaRows
{
    public static Dictionary<int, string> Of(CharacterSchedule s, IReadOnlyList<NpcPlaces.Placed> now, IReadOnlySet<string> game)
    {
        var res = new Dictionary<int, string>();
        var fresh = now.Where(p => !game.Contains(p.Key)).ToList();
        if (fresh.Count == 0) return res;
        foreach (var g in fresh.Where(p => p.Gate != null).GroupBy(p => s.Tables.LastOrDefault(p.Gate!.Matches)))
            if (g.Key is { } t) res[t.Index] = "At " + string.Join(" and ", g.Select(p => p.Where).Distinct());
        var always = fresh.Where(p => p.Gate == null).ToList();
        if (always.Count > 0 && always.Count == now.Count && s.Tables.All(t => t.Index < 0))
            res[-1] = "At " + string.Join(" and ", always.Select(p => p.Where).Distinct());
        return res;
    }
}
