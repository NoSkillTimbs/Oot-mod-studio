using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OotModStudio.Dialogue;

public enum ConversationRowKind
{
    /// A line somebody speaks (or a balloon): <see cref="ConversationRow.Reference"/>.
    Line,
    /// One of the answers the player can pick after the line above it: <see cref="ConversationRow.Reference"/> is the
    /// answer's own text line (null when the flow gives the answer no label; then <see cref="ConversationRow.Text"/>
    /// says which answer). What the answer leads to follows, one level deeper.
    Answer,
    /// <see cref="ConversationRow.Text"/>: a condition the rows one level deeper depend on ("when X is set", "at
    /// random, 1 of 3"), or — with <see cref="ConversationRow.Jump"/> — "goes on as listed above, from Talk_09".
    Note,
}

/// One row of a conversation as a list shows it. Depth: how far the row is nested under answers and conditions.
/// Repeat: this line was already listed earlier in the same conversation (it is said again here).
/// Jump: this is listed further up, and what it leads to (its answers, the lines after it) is not listed again
/// here (a menu coming round again, two branches meeting, a shared piece of talk used a second time). A jump line
/// is that line itself; a jump note names the line to look for. Rows after a jump at the same depth are what
/// comes after that piece.
/// Detail: the exact conditions behind the row in the files' own terms (query names, flag names, event ids) —
/// for a tooltip; the list itself only shows conditions there are plain words for.
public sealed record ConversationRow(ConversationRowKind Kind, int Depth, string? Reference, string? Text, bool Repeat = false, bool Jump = false, string? Detail = null);

/// What starts a conversation: an event hook of a schedule table. Table: -1 = the default schedule, else the
/// index of the conditional schedule, whose flag is Condition. Hook: "Talk", "Near", "EachFrame", ….
public sealed record ConversationTrigger(string Event, string Schedule, string Character, int Table, string? Condition, string Hook);

/// The lines a player can see from one entry point of an event flow, in the order they come, with the answers
/// under the line that asks and conditions as notes. See <see cref="FlowConversations"/> for the rules.
public sealed class Conversation
{
    public required string Flow { get; init; }
    public required string EntryPoint { get; init; }
    public required IReadOnlyList<ConversationRow> Rows { get; init; }
    public IReadOnlyList<ConversationTrigger> Triggers { get; init; } = [];
    /// The walk hit its size limit: the rows are a beginning, not everything.
    public bool Truncated { get; init; }
    /// A few words after its name: "shared with Market" when a location slot shows a conversation another slot shows too.
    public string? Note { get; init; }

    public string Id => Flow + ":" + EntryPoint;

    /// A short name in plain words: what starts it — "Talk (default)", "Near (default)", "Talk — after Goto
    /// Hyrule Castle, step 3" (the schedule's condition flag in words), "Talk — Get Epona After Won Gamble Race"
    /// (another schedule of the character) — else the entry point in words, or the flow when the entry point has
    /// no name of its own ("EntryPoint0").
    public string Name => _name ??= MakeName() + (Note != null ? "  ·  " + Note : "");
    /// Where exactly it lives, for a tooltip: flow · entry point, and the events, schedules and flags that start it.
    public string Hint => _hint ??= MakeHint();

    string? _name, _hint;
    int _lines = -1;

    /// Different lines in it (answers included).
    public int LineCount
    {
        get
        {
            if (_lines < 0) _lines = Rows.Where(r => r.Reference != null).Select(r => r.Reference!).Distinct(StringComparer.Ordinal).Count();
            return _lines;
        }
    }

    static string HookWords(string hook) => hook switch
    {
        "Talk" or "Near" => hook,
        "EachFrame" => "All the time",
        _ when hook.StartsWith("Talk, ", StringComparison.Ordinal) => "Talk in a group",
        _ when hook.StartsWith("Near, ", StringComparison.Ordinal) => "Near in a group",
        _ => DialogueWords.Words(hook),
    };

    string MakeName()
    {
        if (Triggers.Count == 0)
            return System.Text.RegularExpressions.Regex.IsMatch(EntryPoint, "^(EntryPoint|Event)?\\d*$") ? DialogueWords.Heading(Flow) : DialogueWords.Heading(EntryPoint);
        var t = Triggers[0];
        string hook = HookWords(t.Hook);
        string when = t.Table < 0 ? "" : string.IsNullOrEmpty(t.Condition) ? $"condition {t.Table + 1}" : DialogueWords.Flag(t.Condition);
        if (when.StartsWith("After ", StringComparison.Ordinal) || when.StartsWith("Before ", StringComparison.Ordinal)) when = char.ToLowerInvariant(when[0]) + when[1..];
        if (string.Equals(t.Schedule, t.Character, StringComparison.Ordinal)) return t.Table < 0 ? hook + " (default)" : hook + " — " + when;
        // "Get_Epona_AfterWonGambleRace_Npc_Hylia_Malon_Adult" is the schedule of that character for that quest step
        int who = t.Schedule.IndexOf("_Npc_", StringComparison.Ordinal);
        string schedule = who > 0 ? t.Schedule[..who] : t.Schedule.EndsWith("_" + t.Character, StringComparison.Ordinal) ? t.Schedule[..^(t.Character.Length + 1)] : t.Schedule;
        return hook + " — " + DialogueWords.Words(schedule) + (when.Length > 0 ? ", " + when : "");
    }

    string MakeHint()
    {
        var sb = new StringBuilder(Flow).Append(" · ").Append(EntryPoint);
        foreach (var t in Triggers.Take(6))
            sb.Append('\n').Append("started by ").Append(t.Event).Append(": ").Append(t.Hook).Append(", schedule ").Append(t.Schedule)
              .Append(t.Table < 0 ? ", default table" : $", table {t.Table} while {t.Condition}");
        if (Triggers.Count > 6) sb.Append('\n').Append($"and {Triggers.Count - 6} more");
        return sb.ToString();
    }
}

/// Where a line sits: row <see cref="Row"/> of <see cref="Conversation"/>.
public readonly record struct ConversationPlace(Conversation Conversation, int Row);

/// Turns event flows into conversations. Pure: works on parsed <see cref="EventFlowFile"/>s.
///
/// The rule. A conversation is everything one entry point can say, walked from its first event:
/// <list type="bullet">
/// <item>lines come in the order the flow reaches them;</item>
/// <item>a line with answers is followed by its answers, one level deeper, and under each answer (another level
/// deeper) what that answer leads to;</item>
/// <item>a branch on anything else (a flag, a mask, the time, chance) is a note row per way it can go, with that
/// way's lines one level deeper. Ways that say nothing are left out; a condition that only leads to more
/// conditions is written on one row with them ("the first time, wearing no mask"); a question already answered
/// further up the same path (which mask is worn, whether a flag is set — a flag the path itself sets counts as
/// set) is not asked again, so ways that cannot happen are not listed;</item>
/// <item>a call into another entry point (in this or another flow) is followed: its lines are listed in place,
/// with the caller's message arguments filled in, and the caller goes on after it. When the caller branches on what
/// the callee returned, that branch is listed where the callee returns;</item>
/// <item>everything is listed in full once. A line the talk comes back to (a menu coming round, two ways meeting,
/// a called piece used a second time) is listed again as a jump — what it leads to is at its first place — and a
/// branch or call reached again becomes a jump note naming the line to look for ("goes on as listed above, from
/// Talk_09"). A way that says nothing new shrinks to one note ("…: as listed above (Talk_09)"), ways of one
/// branch that say the same become one, and the same line said by another event is marked as a repeat.</item>
/// </list>
/// So a line is listed wherever the talk reaches it, and its first listing is the full one.
///
/// Not known from the files, so assumed: a yes/no query answers 0 for yes; a switch or returned value with no
/// matching case ends that entry point (the caller goes on); the caller of a plain call always goes on after it.
public static class FlowConversations
{
    static readonly Regex RefFull = new("^[A-Za-z]+Msg/[A-Za-z0-9_]+:[A-Za-z0-9_]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// Rows a conversation may have before the walk gives up (<see cref="Conversation.Truncated"/>).
    public const int MaxRows = 1500;
    const int MaxNodes = 40000, MaxSteps = 400000, MaxNesting = 400, MaxCalls = 24;

    sealed class Frame
    {
        public required EventFlowFile Flow;
        public required string Entry;
        public required IReadOnlyDictionary<string, object?> Args;
        public Frame? Caller;                                        // the frame the call event is in
        public IReadOnlyList<(uint Value, int Event)>? ReturnCases;  // a SubflowSwitch called it
        public string Id = "";
        public string What = "";                                     // "Flow:Entry(telling arguments)" of a called frame
        public int Calls;
        public int StopAt = -1;                                      // a fork branch ends at its join
        public Frame? ForkOf;                                        // the frame the fork is in
        public Frame Call => ForkOf?.Call ?? this;
    }

    sealed class Node
    {
        public ConversationRowKind Kind;
        public string? Reference, Text;
        public string? Plain;                // of a condition: the same in plain words; null: there are none (it is not shown)
        public string? Tail;                 // of a jump note: "goes on as listed above, from X"
        public string? Target;               // of a jump note: the line it names
        public bool Repeat, Jump, Droppable;
        public int Switch, Groups;           // a condition: which branch it is a way of, and how many ways that has
        public List<Node> Children = [];
    }

    sealed record Choice(string File, int[] Labels)
    {
        public string Signature => File + ":" + string.Join(",", Labels);
    }

    /// What the path so far has settled: about the player (which mask, child or adult), the time of day, and
    /// the game's flags it asked about or set.
    sealed class Facts
    {
        public static readonly Facts None = new(new Dictionary<string, uint>(), "");
        readonly Dictionary<string, uint> _map;
        public string Signature { get; }
        Facts(Dictionary<string, uint> map, string signature) { _map = map; Signature = signature; }
        public bool TryGet(string key, out uint value) => _map.TryGetValue(key, out value);
        public Facts With(string key, uint value)
        {
            var map = new Dictionary<string, uint>(_map) { [key] = value };
            return new Facts(map, string.Join(";", map.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value)));
        }
    }

    readonly record struct Outcome(Choice? Pending, bool Spoke);

    /// Questions about the player whose answer cannot change while the talk runs.
    static readonly HashSet<string> Settled = new(StringComparer.Ordinal)
    {
        "EventQueryPlayerIsEquipArmor", "EventQueryPlayerIsEquipMask", "EventQueryPlayerIsChild", "EventQueryIsDreamWorld",
        "EventQueryTimeDivision", "EventQueryGreetingTimeDivision",
    };

    sealed class Walker(Func<string, EventFlowFile?> flows)
    {
        public readonly List<Node> Roots = [];
        public bool Truncated;
        public readonly HashSet<string> Unresolved = new(StringComparer.Ordinal);
        readonly HashSet<string> _refs = new(StringComparer.Ordinal);
        readonly Dictionary<(string Frame, int Event, string Pending), List<Visit>> _visits = [];
        readonly Stack<HashSet<string>> _used = new();          // per Walk in progress: the settled facts it relied on
        int _steps, _nesting, _nodes, _switches;

        static object? Resolve(Frame f, object? v) => v is FlowArgument a ? f.Args.GetValueOrDefault(a.Name) : v;

        static int Int(Frame f, FlowEvent e, string key) => Resolve(f, e.Params.GetValueOrDefault(key)) is int i ? i : 0;

        bool Full()
        {
            if (_nodes < MaxNodes && _steps < MaxSteps) return false;
            Truncated = true;
            return true;
        }

        Node Add(List<Node> into, Node n) { into.Add(n); _nodes++; return n; }

        /// The line that stands for what was listed from <paramref name="start"/> on: the first one said whatever
        /// the conditions, else the first one at all.
        static string? FirstLine(List<Node> nodes, int start)
        {
            for (int i = start; i < nodes.Count; i++)
                if (nodes[i].Kind == ConversationRowKind.Line && nodes[i].Reference != null) return nodes[i].Reference;
            for (int i = start; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n.Kind == ConversationRowKind.Note && n.Target != null) return n.Target;
                if (FirstLine(n.Children, 0) is { } r) return r;
            }
            return null;
        }

        /// One walk from an event on. Relied: what it relied on of the things settled before it (null while it is
        /// still being walked). First: the first line it lists ("": it says nothing).
        sealed class Visit
        {
            public Facts At = FlowConversations.Facts.None;
            public Dictionary<string, uint>? Relied;
            public string First = "";
            public int Start;
            public List<Node> Into = [];
        }

        /// An earlier walk from this event that this one would only repeat: it relied on nothing that is settled
        /// differently now.
        Visit? Earlier(Frame f, int ev, string pending, Facts facts)
        {
            if (!_visits.TryGetValue((f.Id, ev, pending), out var list)) return null;
            foreach (var v in list)
            {
                if (v.Relied == null) return v;
                bool same = true;
                foreach (var (k, value) in v.Relied)
                    if (!facts.TryGet(k, out uint now) || now != value) { same = false; break; }
                if (same) return v;
            }
            return null;
        }

        void Open(Frame f, int ev, string pending, Facts facts, List<Node> into, ref List<Visit>? opened)
        {
            var key = (f.Id, ev, pending);
            if (!_visits.TryGetValue(key, out var list)) _visits[key] = list = [];
            var v = new Visit { At = facts, Start = into.Count, Into = into };
            list.Add(v);
            (opened ??= []).Add(v);
        }

        /// A branch or call walked before with the same things settled: nothing new can come of it. True: stop
        /// here (a jump note was added when it leads to lines).
        bool Seen(Frame f, int ev, Facts facts, Choice? pending, List<Node> into, ref List<Visit>? opened, ref bool spoke)
        {
            string p = pending?.Signature ?? "";
            if (Earlier(f, ev, p, facts) is { } earlier)
            {
                // still being walked: the talk has come round to it (a menu); what it listed so far names it
                string first = earlier.Relied != null ? earlier.First : FirstLine(earlier.Into, earlier.Start) ?? "";
                if (first.Length > 0)
                {
                    // in a called piece the caller goes on after it; anywhere else this is where the talk goes
                    string label = first[(first.IndexOf(':') + 1)..];
                    bool piece = f.Call.Caller != null && f.Call.ReturnCases == null;
                    Add(into, new Node { Kind = ConversationRowKind.Note, Jump = true, Target = first, Tail = piece ? label + " and what follows it, as listed above" : "goes on as listed above, from " + label });
                    spoke = true;
                }
                return true;
            }
            Open(f, ev, p, facts, into, ref opened);
            return false;
        }

        public Outcome Walk(Frame f, int ev, List<Node> into, HashSet<(string, int)> active, Choice? pending, Facts facts)
        {
            bool spoke = false;
            List<Visit>? opened = null;
            if (++_nesting > MaxNesting) { Truncated = true; _nesting--; return new(pending, false); }
            var used = new HashSet<string>(StringComparer.Ordinal);
            _used.Push(used);
            try
            {
                while (ev >= 0 && ev != f.StopAt)
                {
                    if (Full()) break;
                    _steps++;
                    var e = f.Flow.Events[ev];
                    var key = (f.Id, ev);
                    switch (e.Kind)
                    {
                        case FlowEventKind.Action:
                        {
                            var refs = MessagesOf(f, e);
                            if (refs.Count == 0)
                            {
                                if (!active.Add(key)) return new(pending, spoke);
                                // a flag set here is settled from here on
                                if (e.Verb == "EventTriggerSetGameDataBool" && Resolve(f, e.Params.GetValueOrDefault("GameDataName")) is string set && set.Length > 0)
                                    facts = facts.With("Flag|" + set, Resolve(f, e.Params.GetValueOrDefault("Value")) is true ? 0u : 1u);
                                ev = e.Next;
                                break;
                            }
                            if (Earlier(f, ev, "", facts) != null)
                            {
                                foreach (var r in refs) Add(into, new Node { Kind = ConversationRowKind.Line, Reference = r, Repeat = true, Jump = true });
                                return new(null, true);
                            }
                            Open(f, ev, "", facts, into, ref opened);
                            foreach (var r in refs) Add(into, new Node { Kind = ConversationRowKind.Line, Reference = r, Repeat = !_refs.Add(r) });
                            spoke = true;
                            active = [];
                            int n = Int(f, e, "ChoiceNumber");
                            if (n is > 0 and <= 16)
                            {
                                var labels = new int[n];
                                for (int i = 0; i < n; i++) labels[i] = Int(f, e, "ChoiceLabel" + (i + 1).ToString(CultureInfo.InvariantCulture));
                                pending = new Choice(refs[0][..refs[0].IndexOf(':')], labels);
                            }
                            else pending = null;
                            ev = e.Next;
                            break;
                        }
                        case FlowEventKind.Switch:
                        {
                            if (!active.Add(key)) return new(pending, spoke);
                            Choice? after = null;
                            if (pending != null && e.Verb != null && e.Verb.StartsWith("EventQueryTalkChoice", StringComparison.Ordinal))
                            {
                                foreach (var (value, target) in e.Cases)
                                {
                                    if (Full()) break;
                                    var answer = value < (uint)pending.Labels.Length
                                        ? new Node { Kind = ConversationRowKind.Answer, Reference = pending.File + ":" + pending.Labels[value].ToString("0000", CultureInfo.InvariantCulture) }
                                        : new Node { Kind = ConversationRowKind.Answer, Text = $"answer {value + 1}" };
                                    Add(into, answer);
                                    after ??= Walk(f, target, answer.Children, [], null, facts).Pending;
                                }
                                return new(after, true);
                            }
                            string? fact = FactKey(f, e);
                            if (fact != null && facts.TryGet(fact, out uint known))
                            {
                                used.Add(fact);
                                int to = -1;
                                foreach (var (value, target) in e.Cases) if (value == known) { to = target; break; }
                                ev = to;
                                break;
                            }
                            if (Seen(f, ev, facts, pending, into, ref opened, ref spoke)) return new(spoke ? null : pending, spoke);
                            var groups = Group(e.Cases);
                            if (FirstTimeFirst(f, e)) groups.Reverse();
                            int id = ++_switches;
                            foreach (var (values, target, other) in groups)
                            {
                                if (Full()) break;
                                string text = Describe(f, e, values, other, out bool droppable, out string? plain);
                                var note = Add(into, new Node { Kind = ConversationRowKind.Note, Text = text, Plain = plain, Droppable = droppable, Switch = id, Groups = groups.Count });
                                var o = Walk(f, target, note.Children, [.. active], pending, fact != null && values.Count == 1 ? facts.With(fact, values[0]) : facts);
                                spoke |= o.Spoke;
                                after ??= o.Pending;
                            }
                            return new(after ?? (spoke ? null : pending), spoke);
                        }
                        case FlowEventKind.Fork:
                        {
                            if (!active.Add(key)) return new(pending, spoke);
                            if (Seen(f, ev, facts, pending, into, ref opened, ref spoke)) return new(spoke ? null : pending, spoke);
                            foreach (int branch in e.Forks)
                            {
                                var bf = new Frame { Flow = f.Flow, Entry = f.Entry, Args = f.Args, Caller = f.Caller, Id = f.Id, What = f.What, Calls = f.Calls, StopAt = e.Join, ForkOf = f };
                                var o = Walk(bf, branch, into, [.. active], pending, facts);
                                if (o.Spoke) { spoke = true; active = []; pending = o.Pending; }
                            }
                            ev = e.Join;
                            break;
                        }
                        case FlowEventKind.Join:
                            if (!active.Add(key)) return new(pending, spoke);
                            ev = e.Next;
                            break;
                        case FlowEventKind.Subflow:
                        case FlowEventKind.SubflowSwitch:
                        {
                            if (!active.Add(key)) return new(pending, spoke);
                            if (Seen(f, ev, facts, pending, into, ref opened, ref spoke)) return new(spoke ? null : pending, spoke);
                            var o = Call(f, e, ev, into, active, pending, facts);
                            if (o.Spoke) { spoke = true; active = []; }
                            pending = o.Pending;
                            if (e.Kind == FlowEventKind.SubflowSwitch) return new(pending, spoke);
                            ev = e.Next;
                            break;
                        }
                        case FlowEventKind.Return:
                        {
                            var call = f.Call;
                            if (call.ReturnCases is { } cases && call.Caller is { } caller)
                                foreach (var (value, target) in cases)
                                    if (value == e.ReturnValue)
                                    {
                                        var o = Walk(caller, target, into, [.. active], pending, facts);
                                        return new(o.Pending, spoke | o.Spoke);
                                    }
                            return new(pending, spoke);
                        }
                    }
                }
                return new(pending, spoke);
            }
            finally
            {
                _nesting--;
                _used.Pop();
                if (_used.Count > 0) _used.Peek().UnionWith(used);
                if (opened != null)
                    foreach (var v in opened)
                    {
                        var relied = new Dictionary<string, uint>(StringComparer.Ordinal);
                        foreach (var k in used) if (v.At.TryGet(k, out uint value)) relied[k] = value;
                        v.Relied = relied;
                        v.First = FirstLine(v.Into, v.Start) ?? "";
                    }
            }
        }

        Outcome Call(Frame f, FlowEvent e, int ev, List<Node> into, HashSet<(string, int)> active, Choice? pending, Facts facts)
        {
            string flowName = string.IsNullOrEmpty(e.Flow) ? f.Flow.Name : e.Flow!;
            var target = string.IsNullOrEmpty(e.Flow) ? f.Flow : flows(flowName);
            var entry = target?.EntryPoint(e.Entry ?? "");
            if (target == null || entry == null) { Unresolved.Add(flowName + ":" + e.Entry); return new(pending, false); }
            if (f.Calls >= MaxCalls) { Truncated = true; return new(pending, false); }
            var args = new Dictionary<string, object?>(e.Params.Count, StringComparer.Ordinal);
            foreach (var (k, v) in e.Params) args[k] = Resolve(f, v);
            string what = target.Name + ":" + entry.Name + "(" + Signature(target, args) + ")";
            for (Frame? x = f; x != null; x = x.Caller)
                if (x.What == what) return new(pending, false);     // calls itself with the same arguments: once is enough
            var callee = new Frame
            {
                Flow = target, Entry = entry.Name, Args = args, Caller = f, Calls = f.Calls + 1, What = what,
                ReturnCases = e.Kind == FlowEventKind.SubflowSwitch ? e.Cases : null,
            };
            // A plain call does the same wherever it is made from (the caller just goes on after it), so its lines
            // are listed in full once per set of telling arguments. A call whose result the caller branches on
            // belongs to that caller.
            callee.Id = e.Kind == FlowEventKind.SubflowSwitch ? f.Id + "/" + ev.ToString(CultureInfo.InvariantCulture) + ">" + what : what;
            return Walk(callee, entry.Main, into, [.. active], pending, facts);
        }

        /// The arguments that can change what a callee says: message references, and those its flow uses in a
        /// branch, an answer list or a further call.
        static string Signature(EventFlowFile target, Dictionary<string, object?> args)
        {
            if (args.Count == 0) return "";
            var telling = Telling.GetValue(target, TellingArguments);
            var sb = new StringBuilder();
            foreach (var (k, v) in args.OrderBy(a => a.Key, StringComparer.Ordinal))
            {
                bool message = v is string s && RefFull.IsMatch(s);
                if (!message && !telling.Contains(k)) continue;
                sb.Append(k).Append('=');
                switch (v)
                {
                    case string str: sb.Append(str); break;
                    case FlowActorRef actor: sb.Append(actor.Name); break;
                    case System.Collections.IEnumerable list: foreach (var x in list) sb.Append(Convert.ToString(x, CultureInfo.InvariantCulture)).Append(','); break;
                    default: sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); break;
                }
                sb.Append(';');
            }
            return sb.ToString();
        }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EventFlowFile, HashSet<string>> Telling = new();

        static HashSet<string> TellingArguments(EventFlowFile flow)
        {
            var res = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in flow.Events)
                foreach (var (k, v) in e.Params)
                    if (v is FlowArgument a && (e.Kind != FlowEventKind.Action || k.StartsWith("Choice", StringComparison.Ordinal) || k.StartsWith("Message", StringComparison.Ordinal)))
                        res.Add(a.Name);
            return res;
        }

        static List<string> MessagesOf(Frame f, FlowEvent e)
        {
            var res = new List<string>(1);
            foreach (var (k, raw) in e.Params)
                if (Resolve(f, raw) is string s && s.Length > 0 && RefFull.IsMatch(s))
                {
                    if (k is "MessageId" or "MessageID") res.Insert(0, s); else res.Add(s);
                }
            return res;
        }

        static string? FactKey(Frame f, FlowEvent e)
        {
            // (not the "…Exp" flags: those are worked out from the game state and change while a talk runs, e.g. on a sale)
            if (e.Verb == "EventQueryIsGameDataBool") return Resolve(f, e.Params.GetValueOrDefault("GameDataName")) is string flag && flag.Length > 0 ? "Flag|" + flag : null;
            if (e.Verb == null || !Settled.Contains(e.Verb)) return null;
            var sb = new StringBuilder(e.Verb);
            foreach (var (k, raw) in e.Params.OrderBy(p => p.Key, StringComparer.Ordinal))
                if (Resolve(f, raw) is { } v and (string or int or bool)) sb.Append('|').Append(k).Append('=').Append(Convert.ToString(v, CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    /// The cases of a switch by where they lead, in the order of their first case. Other: the catch-all of a switch
    /// with many cases ("otherwise").
    static List<(List<uint> Values, int Target, bool Other)> Group(IReadOnlyList<(uint Value, int Event)> cases)
    {
        var res = new List<(List<uint>, int, bool)>();
        var at = new Dictionary<int, int>();
        foreach (var (v, t) in cases)
        {
            if (!at.TryGetValue(t, out int i)) { at[t] = i = res.Count; res.Add(([], t, false)); }
            res[i].Item1.Add(v);
        }
        if (res.Count > 1)
        {
            int big = 0;
            for (int i = 1; i < res.Count; i++) if (res[i].Item1.Count > res[big].Item1.Count) big = i;
            if (res[big].Item1.Count > 3) res[big] = (res[big].Item1, res[big].Item2, true);
        }
        return res;
    }

    // ------------------------------------------------------------------ conditions in words

    /// Yes/no questions: what the two answers mean. In this game's flows a yes/no query answers 0 for yes and 1
    /// for no (read from the data: the branch that goes on to set a "said once" flag is the 1 of the query on that
    /// flag, and a mask reaction is under the 0 of "is this mask worn").
    static readonly Dictionary<string, (string Yes, string No)> YesNo = new(StringComparer.Ordinal)
    {
        ["EventQueryIsOnRecentTalkFlag"] = ("talked to a moment ago", "not talked to lately"),
        ["EventQueryHaveTalked"] = ("talked to before", "never talked to before"),
        ["EventQueryPlayerIsEquipMask"] = ("wearing a mask", "wearing no mask"),
        ["EventQueryPlayerIsChild"] = ("as a child", "as an adult"),
        ["EventQueryIsDreamWorld"] = ("in the dream world", "not in the dream world"),
        ["EventQueryPlayerCheckRideHorse"] = ("on horseback", "on foot"),
        ["EventQueryIsHorseEponaNear"] = ("Epona is near", "Epona is not near"),
        ["EventQueryHasRuppe"] = ("has the rupees", "not enough rupees"),
        ["EventQueryIsOnMaskTalkFlag"] = ("mask already remarked on", "mask not remarked on yet"),
        ["EventQueryIsOnAmiiboMaskTalkFlag"] = ("mask already remarked on", "mask not remarked on yet"),
        // 0 with daytime greetings ("Isn't it a lovely day?"), 1 with night ones ("It's so late"): inferred from the texts
        ["EventQueryTimeDivision"] = ("by day", "at night"),
    };

    static readonly Regex AsksYesNo = new("^(Player|AISchedule|Camera|Pouch|Navi|NPC)?(Is|Has|Have|Can|Check)[A-Z]", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    static string? Text(Frame f, FlowEvent e, string key)
    {
        object? v = e.Params.GetValueOrDefault(key);
        if (v is FlowArgument a) v = f.Args.GetValueOrDefault(a.Name);
        return v switch { string s when s.Length > 0 => s, int i => i.ToString(CultureInfo.InvariantCulture), _ => null };
    }

    const string SaidOnce = "HaveTalked_Special.";

    static bool IsFlagQuery(FlowEvent e) => e.Verb is "EventQueryIsGameDataBool" or "EventQueryIsGameDataBoolExp" or "EventQueryIsBool";

    /// A "said once" flag reads better with its first time listed first (the flow has the later times first).
    static bool FirstTimeFirst(Frame f, FlowEvent e) =>
        IsFlagQuery(e) && Text(f, e, "GameDataName") is { } flag && flag.StartsWith(SaidOnce, StringComparison.Ordinal);

    /// Droppable: an "else" that needs no row of its own when only more conditions follow it.
    /// The exact condition (the files' own names; for tooltips and the verbose listing), and in
    /// <paramref name="plain"/> the same in plain words when there are any — null for queries there are no words
    /// for, which the list then does not show.
    static string Describe(Frame f, FlowEvent e, List<uint> values, bool other, out bool droppable, out string? plain)
    {
        droppable = other;
        plain = null;
        string verb = e.Verb ?? "";
        if (other) return plain = "otherwise";
        var m = Regex.Match(verb, "RandomChoice(\\d+)$");
        if (m.Success) return plain = $"at random ({string.Join(" or ", values.Select(v => v + 1))} of {m.Groups[1].Value})";
        bool yesNo = values.Count == 1 && values[0] <= 1;
        bool yes = yesNo && values[0] == 0;
        if (IsFlagQuery(e) && yesNo && Text(f, e, "GameDataName") is { } flag)
        {
            if (flag.StartsWith(SaidOnce, StringComparison.Ordinal))
            {
                // "HaveTalked_Special.<Flow>_<EntryPoint>_<Event>": set once that event has run
                string what = flag[SaidOnce.Length..];
                bool own = false;
                for (Frame? x = f; x != null && !own; x = x.Caller) own = what.StartsWith(x.Flow.Name + "_", StringComparison.Ordinal);
                int ev = what.LastIndexOf("_Event", StringComparison.Ordinal);
                if (!own)
                {
                    string talk = DialogueWords.Words(ev > 0 ? what[..ev] : what);
                    plain = yes ? $"after “{talk}” was said" : $"before “{talk}” was said";
                    return yes ? $"after {what} was said" : $"before {what} was said";
                }
                string tag = ev >= 0 ? what[(ev + 1)..] : what;
                plain = yes ? "after the first time" : "the first time";
                return yes ? $"after the first time [{tag}]" : $"the first time [{tag}]";
            }
            // a flag named after the character ("Npc_Hylia_Malon_Child_GlassTruth") reads without the name
            string said = flag;
            for (Frame? x = f; x != null; x = x.Caller)
                if (said.StartsWith(x.Flow.Name + "_", StringComparison.Ordinal) && said.Length > x.Flow.Name.Length + 1) { said = said[(x.Flow.Name.Length + 1)..]; break; }
            plain = DialogueWords.Condition(said, yes);
            return yes ? $"when {flag} is set" : $"when {flag} is not set";
        }
        if (verb == "EventQueryPlayerIsEquipArmor" && yesNo && Text(f, e, "ArmorName") is { } armor)
        {
            droppable = !yes;
            plain = (yes ? "wearing " : "not wearing ") + DialogueWords.Worn(armor);
            return yes ? $"wearing {armor}" : $"not wearing {armor}";
        }
        if (yesNo && YesNo.TryGetValue(verb, out var words)) return plain = yes ? words.Yes : words.No;
        if (verb.StartsWith("EventQueryTalkChoice", StringComparison.Ordinal)) return plain = "the player answers " + string.Join(" or ", values.Select(v => v + 1));
        string list = string.Join(" or ", values.Take(6)) + (values.Count > 6 ? " or …" : "");
        // which step of its schedule the character is at (the number is the step's action; inferred from the query's name)
        if (verb is "EventQueryAIScheduleCheckActorActionAll" or "EventQueryAIScheduleCheckActorAction") return "during schedule action " + list;

        // anything else: the query's own name, its telling parameters, and the answer (no plain words: not shown in the list)
        string name = verb;
        foreach (var p in new[] { "EventNPCQuery", "EventQuery", "Event" })
            if (name.StartsWith(p, StringComparison.Ordinal) && name.Length > p.Length) { name = name[p.Length..]; break; }
        var parts = new List<string>();
        foreach (var k in e.Params.Keys)
            if (k is "GameDataName" or "ArmorName" or "ActorName" or "ASName" or "ItemName" or "PouchContentName" or "MaskName" or "Value" or "CompareValue" or "Name" && Text(f, e, k) is { } s)
                parts.Add(s);
        string question = name + (parts.Count > 0 ? " " + string.Join(" ", parts) : "");
        return $"{question}: {(yesNo && AsksYesNo.IsMatch(name) ? (yes ? "yes" : "no") : list)}";
    }

    // ------------------------------------------------------------------ building

    /// The rows of one entry point. <paramref name="flows"/> finds other flows by name (null: not there).
    /// <paramref name="unresolved"/> collects calls to entry points that could not be found ("Flow:Entry").
    /// <paramref name="verbose"/>: every condition is listed in the files' own terms (query and flag names, event
    /// ids), also those there are no plain words for; otherwise such conditions are left out and their rows follow
    /// one another, each carrying the condition in <see cref="ConversationRow.Detail"/>.
    public static List<ConversationRow> Walk(Func<string, EventFlowFile?> flows, EventFlowFile flow, string entryPoint, out bool truncated, ICollection<string>? unresolved = null, bool verbose = false)
    {
        truncated = false;
        var entry = flow.EntryPoint(entryPoint);
        if (entry == null) return [];
        var w = new Walker(flows);
        w.Walk(new Frame { Flow = flow, Entry = entry.Name, Args = new Dictionary<string, object?>(), Id = flow.Name + ":" + entry.Name }, entry.Main, w.Roots, [], null, Facts.None);
        truncated = w.Truncated;
        if (unresolved != null) foreach (var u in w.Unresolved) unresolved.Add(u);
        Simplify(w.Roots);
        var rows = new List<ConversationRow>();
        Flatten(w.Roots, 0, rows, verbose, null);
        if (rows.Count > MaxRows) { rows.RemoveRange(MaxRows, rows.Count - MaxRows); truncated = true; }
        return rows;
    }

    const int MaxNoteText = 96;

    static bool Fresh(Node n)
    {
        if (n.Kind == ConversationRowKind.Line && !n.Repeat) return true;
        foreach (var c in n.Children) if (Fresh(c)) return true;
        return false;
    }

    static string? First(Node n)
    {
        foreach (var c in n.Children)
        {
            if (c.Kind == ConversationRowKind.Line && c.Reference != null) return c.Reference;
            if (First(c) is { } r) return r;
        }
        return null;
    }

    /// "A, B" + "B, C" -> "A, B, C".
    static string Join(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a)) return b ?? "";
        if (string.IsNullOrEmpty(b)) return a;
        var parts = a.Split(", ").ToList();
        foreach (var p in b.Split(", ")) if (!parts.Contains(p)) parts.Add(p);
        return string.Join(", ", parts);
    }

    /// Makes the walked tree readable:
    /// ways of one branch that say the same lines become one (and no condition at all when every way does);
    /// conditions nothing is listed under go; a way that only says lines already listed becomes one jump note
    /// ("…: as listed above"), three or more of those in a row one note; and a condition that only holds more
    /// conditions is written on one row with them.
    static void Simplify(List<Node> nodes)
    {
        foreach (var n in nodes) Simplify(n.Children);

        // ways of the same branch that lead to the same lines
        for (int i = 0; i < nodes.Count; i++)
        {
            var a = nodes[i];
            if (a.Kind != ConversationRowKind.Note || a.Jump || a.Switch == 0 || a.Children.Count == 0) continue;
            string? first = First(a);
            if (first == null) continue;
            int merged = 0;
            for (int j = i + 1; j < nodes.Count && nodes[j].Switch == a.Switch; j++)
            {
                var b = nodes[j];
                if (b.Jump || b.Children.Count == 0 || Fresh(b) || First(b) != first) continue;
                nodes.RemoveAt(j--);
                merged++;
            }
            if (merged > 0 && merged + 1 == a.Groups)
            {
                nodes.RemoveAt(i);
                nodes.InsertRange(i, a.Children);
                i += a.Children.Count - 1;
            }
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            if (n.Kind != ConversationRowKind.Note || n.Jump) continue;
            if (n.Children.Count == 0) { nodes.RemoveAt(i--); continue; }
            if (!Fresh(n))
            {
                // nothing new under it
                string? first = n.Children.FirstOrDefault(c => c.Kind == ConversationRowKind.Line)?.Reference ?? First(n);
                if (first == null) { nodes.RemoveAt(i--); continue; }
                n.Jump = true;
                n.Tail = "as listed above (" + first[(first.IndexOf(':') + 1)..] + ")";
                n.Children.Clear();
                continue;
            }
            if (!n.Children.All(c => c.Kind == ConversationRowKind.Note)) continue;
            if (!n.Droppable && n.Children.Any(c => Join(n.Text, c.Text).Length > MaxNoteText)) continue;
            foreach (var c in n.Children)
            {
                if (!n.Droppable) { c.Text = Join(n.Text, c.Text); c.Plain = Join(n.Plain, c.Plain); if (c.Plain.Length == 0) c.Plain = null; }
                c.Droppable &= n.Droppable;
                c.Switch = 0;
            }
            nodes.RemoveAt(i);
            nodes.InsertRange(i, n.Children);
            i += n.Children.Count - 1;
        }

        // runs of "…: as listed above"
        for (int i = 0; i < nodes.Count; i++)
        {
            if (!Collapsed(nodes[i])) continue;
            int end = i;
            while (end + 1 < nodes.Count && Collapsed(nodes[end + 1])) end++;
            int run = end - i + 1;
            if (run < 3) { i = end; continue; }
            nodes.RemoveRange(i, run);
            nodes.Insert(i, new Node { Kind = ConversationRowKind.Note, Jump = true, Tail = $"{run} more cases: lines as listed above" });
        }

        static bool Collapsed(Node n) => n.Kind == ConversationRowKind.Note && n.Jump && n.Tail != null && n.Tail.StartsWith("as listed above", StringComparison.Ordinal);
    }

    /// <paramref name="detail"/>: conditions without plain words that the rows inherit (they are not rows themselves).
    static void Flatten(List<Node> nodes, int depth, List<ConversationRow> rows, bool verbose, string? detail)
    {
        foreach (var n in nodes)
        {
            int d = n.Kind == ConversationRowKind.Answer ? depth + 1 : depth;
            if (n.Kind != ConversationRowKind.Note) rows.Add(new ConversationRow(n.Kind, d, n.Reference, n.Text, n.Repeat, n.Jump, detail));
            else
            {
                string? words = verbose ? n.Text : n.Plain;
                string? exact = string.IsNullOrEmpty(n.Text) ? detail : detail == null ? n.Text : detail + ", " + n.Text;
                if (n.Tail != null) rows.Add(new ConversationRow(n.Kind, d, null, string.IsNullOrEmpty(words) ? n.Tail : words + ": " + n.Tail, n.Repeat, n.Jump, verbose ? null : exact));
                else if (!string.IsNullOrEmpty(words)) rows.Add(new ConversationRow(n.Kind, d, null, words, n.Repeat, n.Jump, verbose || words == n.Text ? detail : exact));
                else
                {
                    // no plain words for it: its rows simply follow, at this depth
                    Flatten(n.Children, d, rows, verbose, exact);
                    continue;
                }
            }
            Flatten(n.Children, d + 1, rows, verbose, n.Kind == ConversationRowKind.Note ? null : detail);
        }
    }

    /// The entry points that start conversations: those the game starts by name (<paramref name="started"/>:
    /// flow, entry point) and those no flow calls. Entry points only ever called by other entry points are part of
    /// their callers' conversations.
    public static List<(string Flow, string Entry)> Roots(IReadOnlyDictionary<string, EventFlowFile> flows, IEnumerable<(string Flow, string Entry)> started)
    {
        var called = new HashSet<(string, string)>();
        foreach (var f in flows.Values)
            foreach (var e in f.Events)
                if (e.Kind is FlowEventKind.Subflow or FlowEventKind.SubflowSwitch)
                    called.Add((string.IsNullOrEmpty(e.Flow) ? f.Name : e.Flow!, e.Entry ?? ""));
        var res = new List<(string, string)>();
        var seen = new HashSet<(string, string)>();
        foreach (var s in started.OrderBy(s => s.Flow, StringComparer.Ordinal).ThenBy(s => s.Entry, StringComparer.Ordinal))
            if (flows.TryGetValue(s.Flow, out var f) && f.EntryPoint(s.Entry) != null && seen.Add(s)) res.Add(s);
        foreach (var f in flows.Values.OrderBy(f => f.Name, StringComparer.Ordinal))
            foreach (var ep in f.EntryPoints)
                if (!called.Contains((f.Name, ep.Name)) && seen.Add((f.Name, ep.Name))) res.Add((f.Name, ep.Name));
        return res;
    }

    /// Every conversation of the flows that says at least one line. <paramref name="triggers"/>: what starts an
    /// entry point, by (flow, entry point).
    public static List<Conversation> Build(IReadOnlyDictionary<string, EventFlowFile> flows, IEnumerable<(string Flow, string Entry)> started,
        ILookup<(string Flow, string Entry), ConversationTrigger>? triggers = null, ICollection<string>? unresolved = null)
    {
        var roots = Roots(flows, started);
        var res = new Conversation?[roots.Count];
        var missing = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        Parallel.For(0, roots.Count, i =>
        {
            var (flow, entry) = roots[i];
            var un = new List<string>();
            var rows = Walk(n => flows.GetValueOrDefault(n), flows[flow], entry, out bool truncated, un);
            foreach (var u in un) missing[u] = true;
            if (!rows.Any(r => r.Reference != null)) return;
            res[i] = new Conversation
            {
                Flow = flow, EntryPoint = entry, Rows = rows, Truncated = truncated,
                Triggers = triggers?[(flow, entry)].OrderBy(t => t.Schedule, StringComparer.Ordinal).ThenBy(t => t.Table).ToList() ?? [],
            };
        });
        if (unresolved != null) foreach (var u in missing.Keys.OrderBy(k => k, StringComparer.Ordinal)) unresolved.Add(u);
        return res.OfType<Conversation>().ToList();
    }
}
