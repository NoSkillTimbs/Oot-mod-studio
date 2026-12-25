using System.Text.RegularExpressions;
using OotModStudio.Schedule;

namespace OotModStudio.Dialogue;

/// The filter chips above the Lines list.
public enum LinesChip { All, Everyday, Masks, QuestSteps, Changed }

/// A quest step of a character, for the Lines page: its key (the schedule's name, or "&lt;character&gt;#&lt;table&gt;" for
/// a table of its own schedule a quest step switches on), its name in words, the schedule "Show its day ›" opens (null:
/// none), how many steps that schedule has, and what sorts it (story order, <see cref="QuestNames.SortKey"/>).
public sealed record QuestStepInfo(string Key, string Name, string? Schedule, int ScheduleSteps, string SortKey, string Tip = "");

/// A quest step's lines: every line its conversations say (the character's own), those that differ from the base
/// (<see cref="LinesLayout"/>), and how many base lines it does not say.
public sealed record StepLines(QuestStepInfo Step, IReadOnlyList<DialogueLine> Lines, IReadOnlyList<DialogueLine> Differ, int NotSaid);

/// The Lines page's rows, the different lines they list, the conversations shown, each chip's count (Everyday and
/// Masks: lines; Quest steps: steps; Changed: changed lines) and the quest steps with their lines.
public sealed record LinesListing(List<ListRow> Rows, int Shown, int Conversations, IReadOnlyDictionary<LinesChip, int> Chips, IReadOnlyList<StepLines> Steps);

/// The Lines page (Schedules › Lines): a character's lines in five sections, always in this order — Everyday, Nearby,
/// Quest steps, Masks, Other — one row per line (When | Line | ID), worked out without any control from the
/// conversation rows of <see cref="ConversationRows.Build"/>:
///   the condition notes above a line become its When, in short words (<see cref="WhenWords"/>; the full words are its
///   tooltip), and the "goes on as listed above" notes a small note after the line;
///   a conversation gets a sub-header only when its section holds two or more;
///   Masks: one row per mask; a line every mask's reaction ends with is said once, under the section header;
///   Quest steps: one row per step (its schedule, or a table of the character's own schedule a quest step switches
///   on), named by <see cref="QuestNames"/> and in story order, saying how many of its lines differ from the base,
///   opening to those lines and "Show its day ›";
///   Other: group conversations, the places it was moved to, and what nothing says ("Not spoken"), each under a
///   sub-header;
///   an empty section is listed dim with "none", so the order never changes; one count format: "4 lines · 2 changed".
///
/// "Differs" (a quest step's count): the base is every line the character's own schedule says (its Everyday and
/// Nearby conversations). A step's line differs when the base does not say it and no base line reads the same (an
/// added or reworded line); base lines the step does not say (removed) are not counted, they are named in the step's
/// tooltip ("does not say N of the base lines").
public static class LinesLayout
{
    public const string Everyday = "Everyday", Nearby = "Nearby", Masks = "Masks", QuestSteps = "Quest steps", Other = "Other";
    public static readonly string[] Sections = [Everyday, Nearby, QuestSteps, Masks, Other];
    /// A section's key ("§Everyday"); a step's is <see cref="StepPrefix"/> + its key.
    public static string KeyOf(string section) => "§" + section;
    public const string StepPrefix = "~step:";
    public const string ShowDay = "Show its day ›";

    sealed class Item
    {
        public required string Old;
        public string? ConvKey, ConvName, ConvTip;
        public bool Highlight;
        public ListRow Row;
    }

    /// Where an old section's conversations go.
    static string SectionOf(string oldKey) => oldKey switch
    {
        "§" + ConversationRows.TalkSection => Everyday,
        "§" + ConversationRows.NearSection => Nearby,
        "§" + ConversationRows.MaskSection => Masks,
        "§" + ConversationRows.QuestSection => QuestSteps,
        _ => Other,
    };

    /// The rows. <paramref name="folded"/>: the sections and conversations folded, and the steps OPENED (a step starts
    /// folded). <paramref name="steps"/>: the character's quest steps as the schedules know them (with how many steps
    /// each has); the steps its conversations name are added. <paramref name="chip"/>: which lines are listed.
    public static LinesListing Build(IReadOnlyList<DialogueLine> scope, string[] words, IReadOnlyDictionary<DialogueLine, string> stale,
        IReadOnlySet<string> folded, DialogueStore store, IReadOnlyList<Conversation> conversations, string character, bool truthOnly,
        IReadOnlyList<PlaceGroup>? places, IReadOnlyList<QuestStepInfo>? steps, LinesChip chip = LinesChip.All)
    {
        var raw = ConversationRows.Build(scope, words, stale, new HashSet<string>(), store, conversations, character, truthOnly, places);
        var staleRows = new List<ListRow>();
        var items = new List<Item>();
        string old = "";
        string? convKey = null, convName = null, convTip = null;
        bool highlight = false;
        var under = new List<(int Depth, string Text, string? Tip)>();
        foreach (var r in raw.Rows)
        {
            if (r.Key == ConversationRows.StaleKey) { staleRows.Add(r.Header != null ? r with { Folded = folded.Contains(ConversationRows.StaleKey) } : r); continue; }
            if (r.Header != null && r.Section)
            {
                old = r.Key ?? r.Header;
                highlight = r.Highlight;
                under.Clear();
                // a place, and what nothing says: a sub-header of their own under Other
                bool own = SectionOf(old) == Other && !old.StartsWith('§');
                convKey = own ? r.Key : null; convName = own ? r.Header : null; convTip = own ? r.Tip : null;
                continue;
            }
            if (r.Header != null)
            {
                convKey = r.Key; convName = r.Header; convTip = r.Tip;
                under.Clear();
                continue;
            }
            if (r.Line == null)
            {
                if (r.Leaf)
                {
                    // a remark standing for rows not listed: a small note after the line it follows
                    var last = items.Count > 0 ? items[^1] : null;
                    if (last != null && last.ConvKey == convKey && last.Row.Line != null && last.Row.After == null) last.Row = last.Row with { After = AfterWords(r.Note) };
                    else items.Add(new Item { Old = old, ConvKey = convKey, ConvName = convName, ConvTip = convTip, Highlight = highlight, Row = r with { Depth = 0 } });
                    continue;
                }
                while (under.Count > 0 && under[^1].Depth >= r.Depth) under.RemoveAt(under.Count - 1);
                under.Add((r.Depth, r.Note ?? "", r.Tip));
                continue;
            }
            while (under.Count > 0 && under[^1].Depth >= r.Depth) under.RemoveAt(under.Count - 1);
            var conditions = under.Select(u => u.Text).ToList();
            bool mask = SectionOf(old) == Masks;
            string when = mask ? WhenWords.Mask(conditions) : WhenWords.Short(conditions);
            string tip = WhenWords.Full(conditions);
            items.Add(new Item { Old = old, ConvKey = convKey, ConvName = convName, ConvTip = convTip, Highlight = highlight, Row = r with { When = when, WhenTip = tip.Length > 0 ? tip : null } });
        }

        // ---- the quest steps and the base they are compared with
        var inScope = new HashSet<DialogueLine>(scope, ReferenceEqualityComparer.Instance);
        List<DialogueLine> ConvLines(Conversation c)
        {
            var res = new List<DialogueLine>();
            foreach (var row in c.Rows)
                if (row.Reference is { } reference)
                {
                    int colon = reference.IndexOf(':');
                    if (colon > 0 && store.Find(reference[..colon], reference[(colon + 1)..]) is { } l && inScope.Contains(l) && !res.Contains(l)) res.Add(l);
                }
            return res;
        }
        var baseLines = new HashSet<DialogueLine>(ReferenceEqualityComparer.Instance);
        foreach (var c in conversations)
            if (ConversationRows.SectionOf(c, character) is ConversationRows.TalkSection or ConversationRows.NearSection)
                baseLines.UnionWith(ConvLines(c));
        var baseTexts = new HashSet<string>(baseLines.Select(l => l.PlainText), StringComparer.Ordinal);
        var stepConvs = new Dictionary<string, (QuestStepInfo Info, List<Conversation> Convs)>(StringComparer.Ordinal);
        foreach (var s in steps ?? []) stepConvs[s.Key] = (s, []);
        foreach (var c in conversations)
        {
            bool any = false;
            foreach (var t in c.Triggers)
            {
                if (!IsOf(t, character)) continue;
                // a table of its own schedule: one step per condition (two tables on the same flag are one step)
                string? key = t.Schedule != character ? t.Schedule : t.Table >= 0 && DialogueWords.IsQuestStep(t.Condition) ? character + "#" + t.Condition : null;
                if (key == null) continue;
                any = true;
                if (!stepConvs.TryGetValue(key, out var at))
                    stepConvs[key] = at = (t.Schedule != character
                        ? new QuestStepInfo(key, QuestNames.Of(t.Schedule).Words, t.Schedule, 0, QuestNames.SortKey(t.Schedule), t.Schedule)
                        : new QuestStepInfo(key, DialogueWords.Flag(t.Condition!), character, 0, "50000|" + DialogueWords.Flag(t.Condition!), t.Condition!), []);
                if (!at.Convs.Contains(c)) at.Convs.Add(c);
            }
            // a quest-step conversation no step of this character names (another character's schedule starts it)
            if (!any && ConversationRows.SectionOf(c, character) == ConversationRows.QuestSection)
                stepConvs[c.Id] = (new QuestStepInfo(c.Id, c.Name, null, 0, "60000|" + c.Name, c.Hint), [c]);
        }
        var stepLines = new List<StepLines>();
        foreach (var (info, convs) in stepConvs.Values.OrderBy(v => v.Info.SortKey, StringComparer.Ordinal).ThenBy(v => v.Info.Name, StringComparer.Ordinal))
        {
            var lines = convs.SelectMany(ConvLines).Distinct().ToList();
            var differ = lines.Where(l => !baseLines.Contains(l) && !baseTexts.Contains(l.PlainText)).ToList();
            int notSaid = lines.Count == 0 ? 0 : baseLines.Count(l => !lines.Contains(l));
            stepLines.Add(new StepLines(info, lines, differ, notSaid));
        }

        // ---- the sections
        var bySection = Sections.ToDictionary(s => s, _ => new List<Item>());
        foreach (var it in items) bySection[SectionOf(it.Old)].Add(it);
        var whenOf = new Dictionary<DialogueLine, string?>(ReferenceEqualityComparer.Instance);
        foreach (var it in bySection[QuestSteps]) if (it.Row.Line is { } l && !whenOf.ContainsKey(l)) whenOf[l] = it.Row.When;

        bool Changed(DialogueLine l) => l.Altered || l.Edited;
        bool Passes(DialogueLine l) => (words.Length == 0 || DialogueStore.Matches(l, words)) && (!truthOnly || ConversationRows.IsTruthLine(l));
        var chips = new Dictionary<LinesChip, int>
        {
            [LinesChip.Everyday] = bySection[Everyday].Where(i => i.Row.Line != null).Select(i => i.Row.Line!).Distinct().Count(),
            [LinesChip.Masks] = bySection[Masks].Where(i => i.Row.Line != null).Select(i => i.Row.Line!).Distinct().Count(),
            [LinesChip.QuestSteps] = stepLines.Count,
            [LinesChip.Changed] = items.Where(i => i.Row.Line != null && SectionOf(i.Old) != QuestSteps).Select(i => i.Row.Line!)
                .Concat(stepLines.SelectMany(s => s.Differ).Where(Passes)).Where(Changed).Distinct().Count(),
        };
        chips[LinesChip.All] = items.Where(i => i.Row.Line != null && SectionOf(i.Old) != QuestSteps).Select(i => i.Row.Line!)
            .Concat(stepLines.SelectMany(s => s.Differ).Where(Passes)).Distinct().Count();

        var rows = new List<ListRow>(items.Count + 32);
        rows.AddRange(staleRows.Where(r => r.Header != null || !folded.Contains(ConversationRows.StaleKey)));
        var listed = new HashSet<DialogueLine>(ReferenceEqualityComparer.Instance);
        var convsShown = new HashSet<string>(StringComparer.Ordinal);
        bool only = chip == LinesChip.Changed;
        foreach (var section in Sections)
        {
            if (chip == LinesChip.Everyday && section != Everyday || chip == LinesChip.Masks && section != Masks || chip == LinesChip.QuestSteps && section != QuestSteps) continue;
            string skey = KeyOf(section);
            bool sfold = folded.Contains(skey);
            if (section == QuestSteps) { QuestRows(); continue; }
            var mine = bySection[section].Where(i => !only || i.Row.Line is { } l && Changed(l)).ToList();
            var members = mine.Where(i => i.Row.Line != null).Select(i => i.Row.Line!).Distinct().ToList();
            if (only && members.Count == 0) continue;
            int changedN = members.Count(Changed);
            rows.Add(new ListRow(section, null, members.Count, Key: skey, Folded: sfold && members.Count > 0, Members: members, Section: true,
                Meta: Count(members.Count, changedN), Dim: members.Count == 0 && mine.Count == 0, Tip: SectionTip(section)));
            if (sfold || mine.Count == 0) { listed.UnionWith(members); continue; }
            var shared = section == Masks ? SharedEnding(mine) : [];
            foreach (var (l, n, of) in shared)
                rows.Add(new ListRow(null, l, 0, Key: skey, When: n == of ? "Every mask ends with" : $"{n} of {of} masks end with",
                    WhenTip: (n == of ? "Every mask's reaction" : $"{n} of the {of} masks' reactions") + " end with this line: it is listed once, here, not under each mask.", Role: LinesRole.SharedNote));
            var sharedLines = shared.Select(s => s.Line).ToHashSet(ReferenceEqualityComparer.Instance);
            var groups = mine.Where(i => !(i.Row.Line is { } l && sharedLines.Contains(l))).GroupBy(i => i.ConvKey ?? "").ToList();
            bool sub = section == Other || groups.Count >= 2;
            foreach (var g in groups)
            {
                var first = g.First();
                var gl = g.Where(i => i.Row.Line != null).Select(i => i.Row.Line!).Distinct().ToList();
                if (first.ConvKey != null) convsShown.Add(first.ConvKey);
                bool gfold = false;
                if (sub && first.ConvName != null)
                {
                    gfold = first.ConvKey != null && folded.Contains(first.ConvKey);
                    rows.Add(new ListRow(first.ConvName, null, gl.Count, Key: first.ConvKey, Folded: gfold, Members: gl, Tip: first.ConvTip, Highlight: first.Highlight,
                        Meta: gl.Count == 0 ? "no lines yet" : Count(gl.Count, gl.Count(Changed))));
                }
                listed.UnionWith(gl);
                if (gfold) continue;
                // without a sub-header, the conversation's exact names are each line's tooltip
                string? exact = !sub || first.ConvName == null ? first.ConvTip : null;
                // what is said the first time stands first, the rest in the order it is said
                // (with a mask on: after the plain greeting)
                static int Rank(Item i) => i.Row.WhenTip is not { } when || !when.StartsWith("The first time", StringComparison.Ordinal) ? 2 : when.StartsWith("The first time, wearing", StringComparison.Ordinal) && !when.StartsWith("The first time, wearing no mask", StringComparison.Ordinal) ? 1 : 0;
                foreach (var it in g.OrderBy(Rank))
                    rows.Add(it.Row with { Key = sub && first.ConvKey != null ? first.ConvKey : skey, Tip = exact == null ? it.Row.Tip : it.Row.Tip == null ? exact : it.Row.Tip + "\n" + exact });
            }
        }
        return new LinesListing(rows, listed.Count, convsShown.Count, chips, stepLines);

        void QuestRows()
        {
            string skey = KeyOf(QuestSteps);
            var shown = stepLines.Select(s => (S: s, Differ: s.Differ.Where(l => Passes(l) && (!only || Changed(l))).ToList()))
                .Where(x => !only && words.Length == 0 && !truthOnly || x.Differ.Count > 0).ToList();
            if (only && shown.Count == 0) return;
            var members = shown.SelectMany(x => x.Differ).Distinct().ToList();
            bool sfold = folded.Contains(skey);
            rows.Add(new ListRow(QuestSteps, null, members.Count, Key: skey, Folded: sfold && shown.Count > 0, Members: members, Section: true,
                Meta: shown.Count == 0 ? "none" : $"{shown.Count} step{(shown.Count == 1 ? "" : "s")} · {Differ(members.Count)}", Dim: shown.Count == 0, Tip: SectionTip(QuestSteps)));
            listed.UnionWith(members);
            if (sfold) return;
            bool narrowed = words.Length > 0 || truthOnly || only;
            // the steps in their groups: Story, Side quests, Minigames, each a sub-header in the
            // conversations' header style when the character has steps in it; steps no group knows (a table of its own
            // schedule, a conversation another character starts) come last, under "Other quest steps" when any group
            // header was shown. The steps are already in this order (QuestNames.SortKey ranks the groups).
            var grouped = shown.GroupBy(x => StepCategory(x.S.Step, character)).ToList();
            bool headers = grouped.Any(g => g.Key != QuestNames.Category.Other);
            foreach (var g in grouped)
            {
                string gkey = skey + "/" + g.Key;
                bool gfold = false;
                if (headers)
                {
                    var gm = g.SelectMany(x => x.Differ).Distinct().ToList();
                    gfold = folded.Contains(gkey);
                    rows.Add(new ListRow(g.Key == QuestNames.Category.Other ? "Other quest steps" : QuestNames.CategoryWords(g.Key), null, gm.Count, Key: gkey, Folded: gfold, Members: gm,
                        Meta: $"{g.Count()} step{(g.Count() == 1 ? "" : "s")} · {Differ(gm.Count)}"));
                }
                if (gfold) continue;
                foreach (var (s, differ) in g)
                {
                    string key = StepPrefix + s.Step.Key;
                    bool open = narrowed || folded.Contains(key);
                    string meta = (s.Differ.Count > 0 ? Differ(s.Differ.Count) : s.Lines.Count == 0 ? "no lines of its own" : "no lines differ")
                                  + (s.Step.ScheduleSteps > 0 ? $" · {s.Step.ScheduleSteps} step{(s.Step.ScheduleSteps == 1 ? "" : "s")}" : "");
                    string tip = s.Step.Tip + (s.Lines.Count > 0 ? $"\nSays {s.Lines.Count} line{(s.Lines.Count == 1 ? "" : "s")}: {s.Differ.Count} the base doesn't say" + (s.NotSaid > 0 ? $", and it does not say {s.NotSaid} of the base lines." : ".") : "\nIts schedule starts no conversation of its own: the character says its usual lines.");
                    rows.Add(new ListRow(s.Step.Name, null, differ.Count, Key: key, Folded: !open, Members: differ, Role: LinesRole.Step, Meta: meta, Tip: tip.Trim()));
                    if (!open) continue;
                    foreach (var l in differ) rows.Add(new ListRow(null, l, 0, Key: key, When: whenOf.GetValueOrDefault(l) ?? "", WhenTip: s.Step.Name));
                    if (differ.Count == 0) rows.Add(new ListRow(null, null, 0, Note: s.Lines.Count == 0 ? "No lines of its own: it says the usual ones." : "Says the same lines as Everyday.", Key: key, Leaf: true));
                    if (s.Step.Schedule != null) rows.Add(new ListRow(null, null, 0, Note: ShowDay, Key: key, Role: LinesRole.StepLink, Leaf: true, Tip: "Opens this step's own day (its schedule) on the Day tab"));
                }
            }
        }
    }

    /// The group of a quest step: by its own quest-step schedule's name; a table of the character's own schedule or a
    /// conversation with no schedule of its own is in no group (Other).
    public static QuestNames.Category StepCategory(QuestStepInfo s, string character) =>
        s.Schedule != null && s.Schedule != character ? QuestNames.CategoryOf(QuestNames.Of(s.Schedule).Quest) : QuestNames.Category.Other;

    /// A trigger of this character's: its schedule is the character's, or a quest-step schedule named after it
    /// ("Get_StoneOfWater_Step09_Npc_Zora_Ruto_Child_001_Step1" is Npc_Zora_Ruto_Child_001's, although the schedule
    /// reader takes "…_Step1" as part of the actor).
    public static bool IsOf(ConversationTrigger t, string character) => t.Character == character || NamesActor(t.Schedule, character);

    /// The schedule's name holds the actor as a whole part ("…_Npc_Zora_Ruto_Child_001" or "…_Npc_Zora_Ruto_Child_001_Step1").
    public static bool NamesActor(string schedule, string actor)
    {
        if (schedule == actor) return true;
        int at = schedule.IndexOf("_" + actor, StringComparison.Ordinal);
        while (at >= 0)
        {
            int end = at + 1 + actor.Length;
            if (end == schedule.Length || schedule[end] == '_') return true;
            at = schedule.IndexOf("_" + actor, at + 1, StringComparison.Ordinal);
        }
        return false;
    }

    static string Count(int lines, int changed) =>
        lines == 0 ? "none" : $"{lines} line{(lines == 1 ? "" : "s")}" + (changed > 0 ? $" · {changed} changed" : "");

    static string Differ(int n) => n == 0 ? "no lines differ" : $"{n} line{(n == 1 ? "" : "s")} differ{(n == 1 ? "s" : "")}";

    /// The ending the masks' reactions share: a line said under most masks (three masks or more, and all but at most a
    /// quarter of them; with two masks, both), said once under the section header with how many masks end with it.
    /// Returns each such line, how many masks say it, and how many masks there are.
    static List<(DialogueLine Line, int Masks, int Of)> SharedEnding(List<Item> mine)
    {
        var byMask = mine.Where(i => i.Row.Line != null && !string.IsNullOrEmpty(i.Row.When)).GroupBy(i => i.Row.When!).ToList();
        if (byMask.Count < 2) return [];
        var sets = byMask.Select(g => g.Select(i => i.Row.Line!).ToHashSet(ReferenceEqualityComparer.Instance)).ToList();
        int need = byMask.Count == 2 ? 2 : Math.Max(2, (int)Math.Ceiling(byMask.Count * 0.75));
        return mine.Where(i => i.Row.Line != null).Select(i => i.Row.Line!).Distinct()
            .Select(l => (Line: l, Masks: sets.Count(s => s.Contains(l)), Of: byMask.Count))
            // a mask's own reaction (said under one mask) is never the shared ending
            .Where(x => x.Masks >= need).ToList();
    }

    static string SectionTip(string section) => section switch
    {
        Everyday => "What the character says when you talk to them, by schedule: the default, and the tables the game switches to while a condition holds.",
        Nearby => "Speech balloons the character says when you come near, without talking.",
        Masks => "The reactions to the masks Link can wear (the Mask of Truth among them), one row per mask.",
        QuestSteps => "The schedules the game uses while a step of a quest runs: one row per step, in story order, with how many of its lines differ from the character's usual ones.",
        _ => "Group conversations, the places the character was moved to, and the lines no conversation says.",
    };

    /// "↩ Goes on as listed above, from Talk_03" → "then as above, from Talk_03".
    static string? AfterWords(string? note)
    {
        if (string.IsNullOrEmpty(note)) return null;
        string s = note.TrimStart('↩', ' ');
        s = Regex.Replace(s, @"^Goes on as listed above", "then as above", RegexOptions.IgnoreCase);
        return s.Length > 0 && char.IsUpper(s[0]) && !(s.Length > 1 && char.IsUpper(s[1])) ? char.ToLowerInvariant(s[0]) + s[1..] : s;
    }
}

/// A line's conditions in the short words of the Lines page's When column ("After the first time, talked to a moment
/// ago, at random (1 of 2)" → "Just talked · random 1 of 2"); the full words stay in its tooltip and the editor's title.
/// Rules, on each part of the conditions (they are joined by ", "):
///   "after the first time" goes when more follows (alone it is "Later"); "talked to a moment ago" → "just talked";
///   "at random (1 of 2)" → "random 1 of 2"; "wearing the Keaton Mask" → "Keaton Mask"; "mask not remarked on yet"
///   goes when more follows; "[tags]" and the "▸ " of an answer go; the parts are joined by " · ".
public static class WhenWords
{
    static IEnumerable<string> Parts(IEnumerable<string> conditions) =>
        conditions.SelectMany(c => c.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                  .Select(p => Regex.Replace(p.TrimStart('▸', '↩', ' '), @"\s*\[[^\]]*\]", "").Trim()).Where(p => p.Length > 0);

    public static string Short(IEnumerable<string> conditions)
    {
        var parts = Parts(conditions).ToList();
        var res = new List<string>();
        for (int i = 0; i < parts.Count; i++)
        {
            string p = parts[i], low = p.ToLowerInvariant();
            bool more = parts.Count > 1;
            if (low == "after the first time") { if (!more) res.Add("Later"); continue; }
            if (low == "mask not remarked on yet" && more) continue;
            if (low == "talked to a moment ago") { res.Add("just talked"); continue; }
            if (Regex.Match(p, @"^at random \((.+) of (\d+)\)$", RegexOptions.IgnoreCase) is { Success: true } m) { res.Add($"random {m.Groups[1].Value} of {m.Groups[2].Value}"); continue; }
            if (Regex.Match(p, @"^wearing the (.+ Mask)$", RegexOptions.IgnoreCase) is { Success: true } w) { res.Add(w.Groups[1].Value); continue; }
            res.Add(p);
        }
        return Capital(string.Join(" · ", res));
    }

    /// A mask reaction's When: the mask's name ("Keaton Mask"), else the short words.
    public static string Mask(IEnumerable<string> conditions)
    {
        var list = conditions.ToList();
        foreach (var p in Parts(list))
            if (Regex.Match(p, @"^wearing the (.+ Mask)$", RegexOptions.IgnoreCase) is { Success: true } w) return Capital(w.Groups[1].Value);
        return Short(list);
    }

    /// The conditions in full, as the conversation lists them.
    public static string Full(IEnumerable<string> conditions) => Capital(string.Join(", ", Parts(conditions)));

    static string Capital(string s) => s.Length > 0 && char.IsLower(s[0]) ? char.ToUpperInvariant(s[0]) + s[1..] : s;
}
