using System.Text.RegularExpressions;

namespace OotModStudio.Dialogue;

/// A flow made by <see cref="EventFlowWriter.Talk"/>: its name, the plain (uncompressed) BFEVFL bytes, and the
/// flows it calls as subflows — what its row of RSDB/GameAnalyzedEventInfo lists as "SubFlowList".
public sealed record GeneratedFlow(string Name, byte[] Plain, IReadOnlyList<string> SubFlowList);

public static partial class EventFlowWriter
{
    /// The entry point <see cref="Talk"/> makes.
    public const string TalkEntry = "Talk";

    /// The actor that stands for whoever started the event (the NPC the player talked to).
    public const string EventStarter = "Npc_EventStarter";

    /// The SubFlowList of a flow whose talk starts with InitTalk:InitTalk and calls nothing else: InitTalk itself and
    /// what it calls in turn. The game's rows for such talks (Npc_Hylia_Talon_Child_SecondTime_D_T, Npc_Talk_Base,
    /// OnPlayerTalkBase, Npc_Zora_Ruto_Child_001_DC0_TT) list exactly this.
    public static readonly IReadOnlyList<string> InitTalkSubFlows = ["Common_Camera_Pln", "InitTalk", "NaviEventCommon"];

    static readonly Regex MessageIdPattern = new("^[A-Za-z]+Msg/[A-Za-z0-9_]+:[A-Za-z0-9_]+$", RegexOptions.CultureInvariant);
    static readonly Regex NamePattern = new("^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant);

    /// A minimal NPC talk: entry point "Talk" starts the talk the way the game's NPCs do (subflow
    /// InitTalk:InitTalk with Arg_Greeting 4, Arg_Turn 4), then <paramref name="actor"/> says each of
    /// <paramref name="messageIds"/> in order with EventTalk — one text box each, the NPC shown as the speaker —
    /// and the event ends.
    ///
    /// <paramref name="actor"/>: the actor that speaks — the NPC's own actor name ("Npc_Zora_Ruto_Child_001", as
    /// the NPC's own flows do: Npc_Hylia_Talon_Child_SecondTime), or <see cref="EventStarter"/> (whoever was
    /// talked to; as Npc_Dummy and most of the game's NPC talks do). <paramref name="messageIds"/>:
    /// "EventFlowMsg/&lt;file&gt;:&lt;label&gt;", any message file.
    ///
    /// Modelled on the game's own flows: the opening and its arguments are the most common InitTalk call
    /// (178 of the NPC flows' calls), the EventTalk parameters the most common set (4,394 of 6,482 talk actions,
    /// in the most common key order), the actor parameters the most common ones for that kind of actor
    /// (Npc_Bonooru's Npc_EventStarter; Npc_Hylia_Talon_Child_SecondTime's own actor).
    public static GeneratedFlow Talk(string flowName, string actor, IReadOnlyList<string> messageIds)
    {
        if (string.IsNullOrEmpty(flowName) || !NamePattern.IsMatch(flowName)) throw new ArgumentException("Event flow: the flow name must be letters, digits and '_'", nameof(flowName));
        if (string.IsNullOrEmpty(actor) || !NamePattern.IsMatch(actor)) throw new ArgumentException("Event flow: the actor name must be letters, digits and '_'", nameof(actor));
        if (messageIds.Count == 0) throw new ArgumentException("Event flow: a talk needs at least one message", nameof(messageIds));
        if (messageIds.Count > 1000) throw new ArgumentException("Event flow: too many messages for one talk", nameof(messageIds));
        foreach (var m in messageIds)
            if (m == null || !MessageIdPattern.IsMatch(m)) throw new ArgumentException($"Event flow: '{m}' is not a message id (\"EventFlowMsg/File:Label\")", nameof(messageIds));

        var chart = new FlowChartData { Name = flowName };
        chart.Actors.Add(new FlowActorData
        {
            Name = actor, Actions = ["EventTalk"],
            Params = actor == EventStarter ? StarterParams() : NpcParams(),
        });
        chart.Events.Add(new FlowEventData
        {
            Name = "Event0", Kind = 4, Next = 1, Flow = "InitTalk", Entry = "InitTalk",
            Params = new Dictionary<string, object?>(StringComparer.Ordinal) { ["Arg_Greeting"] = 4, ["Arg_Turn"] = 4 },
        });
        for (int i = 0; i < messageIds.Count; i++)
            chart.Events.Add(new FlowEventData
            {
                Name = "Event" + (i + 1), Kind = 0, Actor = 0, Verb = 0,
                Next = i + 1 < messageIds.Count ? (ushort)(i + 2) : FlowEventData.None,
                Params = TalkParams(messageIds[i]),
            });
        chart.EntryPoints.Add(new FlowEntryData { Name = TalkEntry, Main = 0, SubflowEvents = [0] });
        var bytes = Write(new FlowDocument { Name = flowName, Flowchart = chart });
        return new GeneratedFlow(flowName, bytes, InitTalkSubFlows);
    }

    /// The EventTalk parameters the game uses most, in its most common order, saying <paramref name="messageId"/>.
    static Dictionary<string, object?> TalkParams(string messageId) => new(StringComparer.Ordinal)
    {
        ["IsWaitEnd"] = true, ["IsCloseDialog"] = true, ["EndDialogOption"] = 0, ["ASName"] = "", ["IsAnimeDriven"] = false,
        ["IsPlayASAllSlot"] = false, ["ChoiceNumber"] = 0, ["ChoiceLabel1"] = 0, ["ChoiceLabel2"] = 0, ["ChoiceLabel3"] = 0,
        ["ChoiceLabel4"] = 0, ["ChoiceDefaultNo"] = 0, ["ChoiceCancelNo"] = 0, ["IsNotBecomeSpeaker"] = false,
        ["ChangeMstxtForActor"] = false, ["IsAnonymous"] = false, ["NotPlayLipSyncAnim"] = false, ["IsOverrideStyle"] = false,
        ["OverrideStyle"] = 0, ["IsNotOpenIfSkipedMostRecent"] = false, ["MessageId"] = messageId, ["MaintainPerformanceState"] = 0,
    };

    const string NotUsed = "使用しない";       // "not used": the game's value for the event model / AS settings

    static Dictionary<string, object?> NpcParams() => new(StringComparer.Ordinal)
    {
        ["EventMemberCreateMethod"] = 0, ["IsBindNearestActor"] = false, ["IsGrounding"] = false, ["IsWorld"] = false,
        ["UseEventModelAnime"] = NotUsed, ["UseEventAS"] = NotUsed,
    };

    static Dictionary<string, object?> StarterParams()
    {
        var p = NpcParams();
        p["ExceptionalBindType"] = 1;
        return p;
    }

    /// The SubFlowList of an entry point, as RSDB/GameAnalyzedEventInfo has it: every other flow the entry point
    /// calls, directly or through the flows it calls (sorted). <paramref name="flows"/> finds a flow by name; a flow
    /// it cannot find is listed but not followed.
    public static List<string> SubFlowList(EventFlowFile flow, string entry, Func<string, EventFlowFile?> flows)
    {
        var res = new SortedSet<string>(StringComparer.Ordinal);
        var done = new HashSet<(string, string)>();
        var todo = new Stack<(EventFlowFile File, string Entry)>();
        todo.Push((flow, entry));
        while (todo.Count > 0)
        {
            var (f, e) = todo.Pop();
            if (!done.Add((f.Name, e)) || f.EntryPoint(e) is not { } ep) continue;
            var seen = new HashSet<int>();
            var events = new Stack<int>();
            events.Push(ep.Main);
            while (events.Count > 0)
            {
                int i = events.Pop();
                if (i < 0 || i >= f.Events.Count || !seen.Add(i)) continue;
                var ev = f.Events[i];
                if (ev.Kind is FlowEventKind.Subflow or FlowEventKind.SubflowSwitch)
                {
                    bool here = string.IsNullOrEmpty(ev.Flow) || ev.Flow == f.Name;
                    if (!here) res.Add(ev.Flow!);
                    var target = here ? f : flows(ev.Flow!);
                    if (target != null) todo.Push((target, ev.Entry ?? ""));
                }
                events.Push(ev.Next);
                if (ev.Join >= 0) events.Push(ev.Join);
                foreach (var c in ev.Cases) events.Push(c.Event);
                foreach (var b in ev.Forks) events.Push(b);
            }
        }
        res.Remove(flow.Name);
        return [.. res];
    }
}
