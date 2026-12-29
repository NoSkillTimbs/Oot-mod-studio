using OotModStudio.Scene;

namespace OotModStudio.Schedule;

/// A character's route: moving, turning, adding and removing the spots its steps send it to. A spot is an anchor in the
/// scene, linked to the character's placement and named after the step's action (<see cref="Placement.AnchorName"/>), so
/// a route edit changes the scene, and a stop added or removed the schedule with it, as one undo step.
public sealed partial class ScheduleSession
{
    /// The highest ActionN the game's own schedules use: a new stop takes a free one up to it.
    public const int LastAction = 10;

    /// Puts a step's spot somewhere else, and turns the character there when <paramref name="turn"/> is given. Every
    /// step of the same action stands there, so they all move.
    public EditOutcome MoveStop(CharacterSchedule s, PlacementKey place, ScheduleEntry step, float x, float y, float z, float? turn = null)
    {
        string label = turn == null ? "Move a stop" : "Turn at a stop";
        if (RoutePlace(label, s, place, out var p) is { } refused) return refused;
        return EditPlaces(label, [], [p!.Scene], () =>
        {
            var r = new EditResult();
            var doc = SceneDoc(p.Scene);
            ulong spot = p.Hash;
            if (Placement.AnchorName(step) is { } name)
            {
                spot = AnchorOf(p, name) ?? 0;
                if (spot == 0)
                {
                    SceneEdits.EnsureAnchors(doc, Banc.Actor(doc, p.Hash)!, [name], p.Where, r);
                    spot = AnchorOf(Now(p), name) ?? throw new InvalidOperationException($"No {name} could be added at {p.Where}.");
                    r.Done.Clear();
                }
                int others = Banc.Actors(doc).Count(a => Banc.HashOf(a) != p.Hash && NpcPlaces.IsListed(Banc.NameOf(a)) && Banc.LinkTargets(a).Contains(spot));
                if (others > 0) r.Notes.Add($"{others} other character{(others == 1 ? " stands" : "s stand")} at this spot too and move{(others == 1 ? "s" : "")} with it.");
            }
            SceneEdits.PutAt(doc, spot, x, y, z, turn);
            r.Done.Add(turn == null ? $"{Character(s.Character)}'s stop at {p.Where} moved" : $"{Character(s.Character)} faces another way at {p.Where}");
            return r;
        });
    }

    /// Adds a stop: from <paramref name="minute"/> to the end of the step running then, the character stands at the
    /// point given, doing what that step does.
    public EditOutcome AddStop(CharacterSchedule s, int table, PlacementKey place, int minute, float x, float y, float z)
    {
        const string label = "Add a stop";
        if (s.Tables.FirstOrDefault(t => t.Index == table) is not { } t) return EditOutcome.Refused(label, Gone);
        if (RoutePlace(label, s, place, out var p) is { } refused) return refused;
        // a name no schedule of the character sends it to and no anchor here has: steps elsewhere keep their place
        var homes = PlacementsOf(s.Character);
        var taken = _all.Where(v => v.Character == s.Character).SelectMany(NpcPlaces.AnchorsUsed).Concat(homes.SelectMany(h => h.Anchors.Select(a => a.Actor))).ToHashSet(StringComparer.Ordinal);
        string? action = Enumerable.Range(2, LastAction - 1).Select(n => "Action" + n).FirstOrDefault(a => !taken.Contains("Anchor" + a));
        if (action == null) return EditOutcome.Refused(label, $"{Character(s.Character)} has {LastAction} stops already, the most the game uses. Move one of them instead.");
        // the row's other placements need the spot as well: there it is where they stand at first
        var also = HomeOf(t, homes).Where(h => h.Key != p!.Key && h.Anchors.Any()).ToList();
        return EditPlaces(label, [s], also.Select(h => h.Scene).Prepend(p!.Scene), () =>
        {
            var r = ScheduleEditor.AddStop(s, t, minute, action, Dependencies);
            if (!r.Ok) return r;
            var more = new EditResult();
            foreach (var h in also.Prepend(p)) SceneEdits.EnsureAnchors(SceneDoc(h.Scene), Banc.Actor(SceneDoc(h.Scene), h.Hash)!, ["Anchor" + action], h.Where, more);
            r.Errors.AddRange(more.Errors); r.Warnings.AddRange(more.Warnings);
            SceneEdits.PutAt(SceneDoc(p.Scene), AnchorOf(Now(p), "Anchor" + action) ?? throw new InvalidOperationException("The new stop has no spot in the scene."), x, y, z);
            return r;
        });
    }

    /// Whether a step's stop was added by a mod: the game's own scene has no such spot for the placement. The game's own
    /// step times stay, since other characters may time themselves on them.
    public bool IsAddedStop(PlacementKey place, ScheduleEntry step)
    {
        if (Placement.AnchorName(step) is not { } name) return false;
        if (!_ownSpots.TryGetValue(place, out var own))
        {
            try
            {
                var doc = Banc.Read(_studio, place.Scene, null).Doc;
                own = Banc.Actor(doc, place.Hash) is { } a ? Banc.LinkTargets(a).Select(h => Banc.Actor(doc, h)).OfType<Dictionary<string, object?>>().Select(Banc.NameOf).ToHashSet(StringComparer.Ordinal) : null;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException) { own = null; }
            _ownSpots[place] = own;
        }
        return own != null && !own.Contains(name);
    }
    readonly Dictionary<PlacementKey, HashSet<string>?> _ownSpots = [];

    /// Takes an added stop out again (<see cref="IsAddedStop"/>), with its spot in the scene when no other row uses it.
    public EditOutcome RemoveStop(CharacterSchedule s, int table, PlacementKey place, ScheduleEntry step)
    {
        const string label = "Remove a stop";
        if (s.Tables.FirstOrDefault(t => t.Index == table) is not { } t) return EditOutcome.Refused(label, Gone);
        if (RoutePlace(label, s, place, out var p) is { } refused) return refused;
        if (!IsAddedStop(place, step)) return EditOutcome.Refused(label, $"{ScheduleEntry.Clock(step.StartMinute)} is a step time of the game itself, and other characters may time themselves on it. Move the stop instead.");
        string name = Placement.AnchorName(step)!;
        uint action = step.ActionHash;
        var homes = HomeOf(t, PlacementsOf(s.Character)).Append(p!).DistinctBy(h => h.Key).ToList();
        return EditPlaces(label, [s], homes.Select(h => h.Scene), () =>
        {
            var r = ScheduleEditor.RemoveStop(s, t, action);
            if (!r.Ok || _all.Where(v => v.Character == s.Character).Any(v => NpcPlaces.AnchorsUsed(v).Contains(name))) return r;
            var quiet = new EditResult();
            foreach (var h in homes)
                if (AnchorOf(Now(h), name) is { } spot) SceneEdits.Remove(SceneDoc(h.Scene), spot, h.Where, quiet);
            r.Errors.AddRange(quiet.Errors);
            return r;
        });
    }

    /// The placement of a route edit as the session has it now; a refusal when it can't be edited.
    EditOutcome? RoutePlace(string label, CharacterSchedule s, PlacementKey place, out NpcPlaces.Placed? p)
    {
        p = null;
        if (place.Actor != s.Character) return EditOutcome.Refused(label, $"That placement is {Character(place.Actor)}'s, not {Character(s.Character)}'s.");
        try { p = Resolve(place, out string why); return p == null ? EditOutcome.Refused(label, why) : null; }
        catch (Exception e) { return EditOutcome.Refused(label, e.Message); }
    }

    NpcPlaces.Placed Now(NpcPlaces.Placed p) => NpcPlaces.FromDoc(p.Scene, SceneDoc(p.Scene), n => n == p.Actor).First(x => x.Hash == p.Hash);

    /// The instance a step's anchor name means at a placement (the exact name first, as the game's files are read).
    static ulong? AnchorOf(NpcPlaces.Placed p, string name) =>
        (p.Anchors.FirstOrDefault(a => a.Actor == name) ?? p.Anchors.FirstOrDefault(a => a.Actor.StartsWith(name, StringComparison.Ordinal)))?.Hash;
}
