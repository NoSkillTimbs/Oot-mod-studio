using System.Text.RegularExpressions;

namespace OotModStudio.Dialogue;

/// One placement's own lines in a place-lines flow: the scene instance name that identifies the placement and the
/// lines it says there (message ids "EventFlowMsg/&lt;file&gt;:&lt;label&gt;", one text box each).
public sealed record PlaceLinesCase(string InstanceName, IReadOnlyList<string> MessageIds);

/// One entry point of a place-lines flow: its name, and the talk it falls back to when the character talked to is
/// none of the placements (null flow: nothing, the talk just ends).
public sealed record PlaceLinesEntry(string Name, string? FallbackFlow, string? FallbackEntry);

public static partial class EventFlowWriter
{
    /// The query that tells one placed instance from the others. The game uses it the same way: Ruto's escort asks
    /// "is Npc_Zora_Ruto_Child_001 named Step1 near …" (Gimmick_InsideJabujabu_GetoutRuto), the castle guards ask
    /// "is Npc_EventStarter near …" (HyruleCastle_FoundBySecurity, which also shows case 1 is "yes").
    public const string DistanceQuery = "EventQueryIsDistanceBetweenActorsClose";
    public const string GameSystemActor = "GameSystemActor";
    /// How close the actor talked to must be to the named instance for it to count as that instance: the same actor
    /// is at distance 0; a copy placed alongside stands a metre away.
    public const float SameActorDistance = 0.5f;

    /// A place-lines flow: for each entry point, the actor talked to (Npc_EventStarter) is checked against each
    /// placement's instance in turn; the first that it is says that placement's lines (InitTalk, then one EventTalk
    /// per line, as <see cref="Talk"/>); when it is none of them, the entry's fallback talk is played as a subflow
    /// (the character's own talk, unchanged). Returns the flow and, per entry point, the flows it calls (for
    /// RSDB/GameAnalyzedEventInfo; the fallback flow's own subflows are the caller's to add).
    public static (byte[] Plain, IReadOnlyDictionary<string, IReadOnlyList<string>> SubFlows) PlaceLines(string flowName, string actor, IReadOnlyList<PlaceLinesEntry> entries, IReadOnlyList<PlaceLinesCase> cases)
    {
        if (string.IsNullOrEmpty(flowName) || !NamePattern.IsMatch(flowName)) throw new ArgumentException("Event flow: the flow name must be letters, digits and '_'", nameof(flowName));
        if (string.IsNullOrEmpty(actor) || !NamePattern.IsMatch(actor)) throw new ArgumentException("Event flow: the actor name must be letters, digits and '_'", nameof(actor));
        if (entries.Count == 0) throw new ArgumentException("Event flow: no entry point", nameof(entries));
        if (cases.Count == 0) throw new ArgumentException("Event flow: no placement has lines", nameof(cases));
        foreach (var c in cases)
        {
            if (string.IsNullOrEmpty(c.InstanceName)) throw new ArgumentException("Event flow: a placement without an instance name", nameof(cases));
            if (c.MessageIds.Count == 0) throw new ArgumentException($"Event flow: no lines for {c.InstanceName}", nameof(cases));
            foreach (var m in c.MessageIds)
                if (m == null || !MessageIdPattern.IsMatch(m)) throw new ArgumentException($"Event flow: '{m}' is not a message id (\"EventFlowMsg/File:Label\")", nameof(cases));
        }
        if (entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() != entries.Count) throw new ArgumentException("Event flow: two entry points share a name", nameof(entries));

        var chart = new FlowChartData { Name = flowName };
        chart.Actors.Add(new FlowActorData { Name = EventStarter, Actions = ["EventTalk"], Params = StarterParams() });
        chart.Actors.Add(new FlowActorData { Name = GameSystemActor, Queries = [DistanceQuery], Params = NpcParams() });
        var subs = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        ushort Add(FlowEventData e) { e.Name = "Event" + chart.Events.Count; chart.Events.Add(e); return (ushort)(chart.Events.Count - 1); }

        foreach (var entry in entries)
        {
            var subflowEvents = new List<ushort>();
            // the fallback first (so the last check can point at it), then the checks from the last placement back
            ushort next = FlowEventData.None;
            if (entry.FallbackFlow != null)
            {
                next = Add(new FlowEventData { Kind = 4, Flow = entry.FallbackFlow, Entry = entry.FallbackEntry ?? "", Params = null });
                subflowEvents.Add(next);
            }
            for (int i = cases.Count - 1; i >= 0; i--)
            {
                // the lines: InitTalk, then each line
                ushort first = (ushort)chart.Events.Count;
                ushort init = Add(new FlowEventData
                {
                    Kind = 4, Flow = "InitTalk", Entry = "InitTalk", Next = (ushort)(first + 1),
                    Params = new Dictionary<string, object?>(StringComparer.Ordinal) { ["Arg_Greeting"] = 4, ["Arg_Turn"] = 4 },
                });
                subflowEvents.Add(init);
                var ids = cases[i].MessageIds;
                for (int k = 0; k < ids.Count; k++)
                    Add(new FlowEventData { Kind = 0, Actor = 0, Verb = 0, Next = k + 1 < ids.Count ? (ushort)(chart.Events.Count + 1) : FlowEventData.None, Params = TalkParams(ids[k]) });
                var check = new FlowEventData { Kind = 1, Actor = 1, Verb = 0, Params = DistanceParams(actor, cases[i].InstanceName) };
                check.Cases.Add((1, init));
                if (next != FlowEventData.None) check.Cases.Add((0, next));
                next = Add(check);
            }
            subflowEvents.Sort();
            chart.EntryPoints.Add(new FlowEntryData { Name = entry.Name, Main = next, SubflowEvents = subflowEvents });
            var list = new SortedSet<string>(InitTalkSubFlows, StringComparer.Ordinal);
            if (entry.FallbackFlow != null && entry.FallbackFlow != flowName) list.Add(entry.FallbackFlow);
            subs[entry.Name] = [.. list];
        }
        return (Write(new FlowDocument { Name = flowName, Flowchart = chart }), subs);
    }

    /// The query's parameters in the game's order (HyruleCastle_FoundBySecurity).
    static Dictionary<string, object?> DistanceParams(string actor, string instance) => new(StringComparer.Ordinal)
    {
        ["ActorNameA"] = EventStarter, ["ActorNameB"] = actor, ["InstanceNameA"] = "", ["IsAnchorActorA"] = false,
        ["InstanceNameB"] = instance, ["IsAnchorActorB"] = false, ["IsTargetPlayingAllEvent"] = false, ["CheckDistance"] = SameActorDistance,
    };

    /// Reads a place-lines flow back: per placement instance, its message ids in order (the first entry point's
    /// checks; every entry point has the same ones), and every entry point with its fallback. Null when the flow is
    /// not one (no distance checks).
    public static (List<PlaceLinesCase> Cases, List<PlaceLinesEntry> Entries)? ReadPlaceLines(byte[] plain)
    {
        var doc = FlowDocumentReader.Read(plain);
        if (doc.Flowchart is not { } c || c.EntryPoints.Count == 0) return null;
        int game = c.Actors.FindIndex(a => a.Name == GameSystemActor);
        var entries = new List<PlaceLinesEntry>();
        List<PlaceLinesCase>? cases = null;
        foreach (var ep in c.EntryPoints)
        {
            var mine = new List<PlaceLinesCase>();
            string? fbFlow = null, fbEntry = null;
            int at = ep.Main;
            var seen = new HashSet<int>();
            while (at >= 0 && at < c.Events.Count && seen.Add(at))
            {
                var e = c.Events[at];
                if (e.Kind == 4) { fbFlow = e.Flow; fbEntry = e.Entry; break; }
                if (e.Kind != 1 || e.Actor != game || e.Params is not IReadOnlyDictionary<string, object?> p || p.GetValueOrDefault("InstanceNameB") is not string inst) break;
                var ids = new List<string>();
                int yes = e.Cases.FirstOrDefault(x => x.Value == 1).Event;
                if (e.Cases.Any(x => x.Value == 1) && yes < c.Events.Count)
                    for (int t = c.Events[yes].Next, guard = 0; t >= 0 && t < c.Events.Count && t != FlowEventData.None && guard < 2000; t = c.Events[t].Next, guard++)
                        if (c.Events[t].Params is IReadOnlyDictionary<string, object?> tp && tp.GetValueOrDefault("MessageId") is string m) ids.Add(m);
                mine.Add(new PlaceLinesCase(inst, ids));
                var no = e.Cases.FirstOrDefault(x => x.Value == 0);
                at = e.Cases.Any(x => x.Value == 0) ? no.Event : -1;
            }
            cases ??= mine;
            entries.Add(new PlaceLinesEntry(ep.Name, fbFlow, fbEntry));
        }
        return cases is { Count: > 0 } ? (cases, entries) : null;
    }

    /// The label part of a message id ("EventFlowMsg/X:Label" -> "Label").
    public static string LabelOf(string messageId) => Regex.Match(messageId, ":([^:]+)$").Groups[1].Value;
}
