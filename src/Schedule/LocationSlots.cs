using OotModStudio.Scene;

namespace OotModStudio.Schedule;

/// One location slot of a character (owner's request, 2026-12-01): "Young Malon — Hyrule Castle". The character's
/// day, lines and interactions at that location only. <see cref="Tables"/>: the schedule tables (by index, -1 =
/// Default) that run there; <see cref="Placements"/>: where it is placed there; <see cref="Everywhere"/>: the slot of
/// what no location can claim (tables no placement's flag gates, conversations no table starts).
public sealed record LocationSlot(string Actor, string Location, IReadOnlyList<int> Tables, IReadOnlyList<NpcPlaces.Placed> Placements, bool Everywhere)
{
    /// The row's name in the Characters list: "Young Malon — Hyrule Castle".
    public string Title => PeopleNames.Name(Actor) + " — " + Location;
    /// Its key: the actor and the location ("Npc_Hylia_Malon_Child@Hyrule Castle").
    public string Key => Actor + "@" + Location;
    public override string ToString() => Title;
}

/// Where a line or a conversation goes among a character's slots: the slots it is shown in (several when it is
/// really shared), and why.
public sealed record SlotShare(IReadOnlyList<LocationSlot> Slots, string Why)
{
    /// "shared with Market" for the slot <paramref name="shownIn"/>; null when it is in that slot alone.
    public string? SharedNote(LocationSlot shownIn)
    {
        var others = Slots.Where(s => s.Key != shownIn.Key).Select(s => s.Location).ToList();
        return others.Count == 0 ? null : "shared with " + string.Join(" and ", others);
    }
}

/// The rule that splits a character into one slot per location it appears at (a pure function: schedule and
/// placements in, slots out; tested on the game's own data).
///
/// How the game ties a person to a location (read from the files, see <see cref="NpcPlaces"/>): a character is placed
/// in a scene once per place it can be, each placement gated by a flag (its Presence); its schedule's conditional
/// tables carry the same flags, so the table whose condition is a placement's gate is what it does THERE, and the talk
/// and near events of that table are what it says and does there. So:
/// <list type="number">
/// <item>Locations are the regions of its placements (the Characters list's region words, "Hyrule Castle"). One region
/// (or none): one slot, the character as before (no split).</item>
/// <item>A placement goes with the tables whose condition is its gate; a placement no table's flag gates goes with the
/// Default table (that is what runs when it stands there).</item>
/// <item>A region's slot holds the tables of its placements. A table that goes with placements in two regions is in
/// both (really shared).</item>
/// <item>Tables no placement goes with (often Default, when every placement is gated) are in the "Everywhere" slot:
/// the data can't tell where they run. It is made only when it has such tables or the character has lines no table
/// starts.</item>
/// </list>
/// A conversation belongs to the slots whose tables start it (its triggers' schedule and table); one started by tables
/// of two slots is shown in both, marked "shared with …"; one no table of this schedule starts goes to Everywhere.
public static class LocationSlots
{
    public const string EverywhereWords = "Everywhere";

    /// The slots of a character; empty when it is at one location (or none): then it is listed as one row as before.
    public static IReadOnlyList<LocationSlot> Of(CharacterSchedule s, IReadOnlyList<NpcPlaces.Placed> placements)
    {
        if (s.InPack) return [];   // a quest step's own day is a slot of its own already (the "Quest-step variants" switch)
        var regions = placements.Select(p => PeopleNames.Region(p.Scene)).Distinct(StringComparer.Ordinal).ToList();
        if (regions.Count < 2) return [];
        var byRegion = new Dictionary<string, (SortedSet<int> Tables, List<NpcPlaces.Placed> Placed)>(StringComparer.Ordinal);
        var used = new HashSet<int>();
        foreach (var p in placements)
        {
            string r = PeopleNames.Region(p.Scene);
            if (!byRegion.TryGetValue(r, out var slot)) byRegion[r] = slot = (new SortedSet<int>(), []);
            slot.Placed.Add(p);
            var gated = p.Gate == null ? [] : s.Tables.Where(t => t.Index >= 0 && p.Gate.Matches(t)).Select(t => t.Index).ToList();
            if (gated.Count == 0 && s.Tables.Any(t => t.Index < 0)) gated.Add(-1);
            foreach (var t in gated) { slot.Tables.Add(t); used.Add(t); }
        }
        // in the order the Characters list ranks regions: most schedule spots first, then by name
        var res = byRegion.OrderByDescending(kv => kv.Value.Placed.Sum(p => Math.Max(1, p.Anchors.Count()))).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new LocationSlot(s.Character, kv.Key, kv.Value.Tables.ToList(), kv.Value.Placed, false)).ToList();
        var rest = s.Tables.Select(t => t.Index).Where(i => !used.Contains(i)).ToList();
        res.Add(new LocationSlot(s.Character, EverywhereWords, rest, [], true));
        return res;
    }

    /// The slots a conversation started by these triggers is shown in. A trigger names a schedule and a table; the
    /// slots holding that table of <paramref name="schedule"/> get it. None of this schedule's tables start it: the
    /// Everywhere slot (the data can't tell where it is said).
    public static SlotShare Share(IReadOnlyList<LocationSlot> slots, string schedule, IEnumerable<(string Schedule, int Table)> triggers)
    {
        var mine = triggers.Where(t => t.Schedule == schedule).Select(t => t.Table).ToHashSet();
        var at = slots.Where(sl => !sl.Everywhere && sl.Tables.Any(mine.Contains)).ToList();
        if (at.Count > 0) return new SlotShare(at, "started by a table of " + string.Join(" and ", at.Select(a => a.Location)));
        var everywhere = slots.Where(sl => sl.Everywhere).ToList();
        string why = mine.Count == 0 ? "no table of this schedule starts it, so the data can't tell where it is said" : "started by a table no placement's flag gates";
        return new SlotShare(everywhere, why);
    }
}
