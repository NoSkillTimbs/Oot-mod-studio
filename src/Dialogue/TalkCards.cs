using System.Text.RegularExpressions;

namespace OotModStudio.Dialogue;

/// One conversation of a character's day as a card: everything that follows from talking to them (or coming near) is in
/// it, in parts by when it is said ("The first time", "Later visits", "Wearing a mask"). Lines: how many different lines
/// it has, the player's answers included.
public sealed record TalkCard(string Key, string Title, Conversation Talk, IReadOnlyList<TalkPart> Parts, int Lines);

/// A part of a card. Title "": the card has no conditions, its lines follow the card's own title. Detail: the rest of the
/// condition, shown dimmer. Roots: the rows of the conversation it starts at.
public sealed record TalkPart(string Key, string Title, string Detail, IReadOnlyList<int> Roots, int Lines);

public enum TalkStepKind
{
    /// Somebody speaks: <see cref="TalkStep.Reference"/>.
    Line,
    /// The answers the player can pick: <see cref="TalkStep.Answers"/>; <see cref="TalkStep.Picked"/> is the one followed.
    Answers,
    /// A condition the steps one level deeper depend on.
    Note,
    /// The talk goes on from a line shown above, or in another part of the card: <see cref="TalkStep.Reference"/>.
    Back,
}

/// An answer: its row, its text line (null: the flow gives it none, then Text says which one it is).
public sealed record TalkAnswer(int Row, string? Reference, string? Text);

/// One step of a part as it is followed. Row: the conversation's row it comes from.
public sealed record TalkStep(TalkStepKind Kind, int Row, int Depth, string? Reference = null, string? Text = null, IReadOnlyList<TalkAnswer>? Answers = null, int Picked = -1);

/// Turns the conversations of a schedule row into cards, and follows a part of one the way a player would: a line, the
/// answers under it, then what the picked answer leads to. Where the listing says "goes on as listed above", the talk goes
/// on here from that line, so nothing has to be looked up. No window: tests drive it directly.
public static class TalkCards
{
    public const string FirstTime = "The first time", Later = "Later visits", Masks = "Wearing a mask", EveryTime = "Every time";

    static readonly Regex Mask = new(@"(^|, )wearing (a mask|the [^,]*\bmask\b|glass truth)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex JumpLabel = new(@"\bfrom (?<at>\w+)$|^(?<at>\w+) and what follows it|: as listed above \((?<at>\w+)\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    /// Steps one part may show before it stops (a talk whose menus lead into each other).
    const int MaxSteps = 1000;

    /// The rows directly under a row (-1: the top ones).
    static List<int> Children(IReadOnlyList<ConversationRow> rows, int parent)
    {
        var res = new List<int>();
        int depth = parent < 0 ? int.MinValue : rows[parent].Depth, level = int.MaxValue;
        for (int i = parent + 1; i < rows.Count && rows[i].Depth > depth; i++)
            if (rows[i].Depth <= level) { level = rows[i].Depth; res.Add(i); }
        return res;
    }

    static int Parent(IReadOnlyList<ConversationRow> rows, int row)
    {
        for (int i = row - 1; i >= 0; i--) if (rows[i].Depth < rows[row].Depth) return i;
        return -1;
    }

    static int End(IReadOnlyList<ConversationRow> rows, int row)
    {
        int i = row + 1;
        while (i < rows.Count && rows[i].Depth > rows[row].Depth) i++;
        return i;
    }

    static bool IsCondition(ConversationRow r) => r.Kind == ConversationRowKind.Note && !r.Jump;

    /// Only the talk's mask reactions are under it.
    static bool MasksOnly(IReadOnlyList<ConversationRow> rows, int row)
    {
        if (!IsCondition(rows[row])) return false;
        if (Mask.IsMatch(rows[row].Text ?? "")) return true;
        var under = Children(rows, row);
        return under.Count > 0 && under.All(c => MasksOnly(rows, c));
    }

    static string Capital(string s) => s.Length > 0 && char.IsLower(s[0]) ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    static (string Title, string Detail) Heading(IReadOnlyList<ConversationRow> rows, int row)
    {
        var r = rows[row];
        if (!IsCondition(r)) return (r.Jump && Mask.IsMatch(r.Text ?? "") ? Masks : EveryTime, "");
        if (MasksOnly(rows, row)) return (Masks, "");
        string text = r.Text ?? "";
        foreach (var (starts, title) in new[] { ("the first time", FirstTime), ("after the first time", Later) })
            if (text.StartsWith(starts, StringComparison.OrdinalIgnoreCase))
                return (title, title == FirstTime ? "" : text[starts.Length..].TrimStart(',', ' '));
        return (Capital(text), "");
    }

    /// The cards of these conversations, in their order. <paramref name="has"/>: whether a line exists (what the message
    /// files do not have is not counted); <paramref name="titleOf"/>: what starts the conversation, in words.
    public static IReadOnlyList<TalkCard> Of(IEnumerable<Conversation> conversations, Func<string, bool> has, Func<Conversation, string> titleOf)
    {
        var cards = new List<TalkCard>();
        foreach (var c in conversations)
        {
            var rows = c.Rows;
            int Count(IEnumerable<int> listed) => listed.Select(i => rows[i].Reference).OfType<string>().Where(has).Distinct(StringComparer.Ordinal).Count();
            var top = Children(rows, -1);
            int lines = Count(Enumerable.Range(0, rows.Count));
            if (lines == 0) continue;
            var parts = new List<(string Title, string Detail, List<int> Roots)>();
            foreach (int i in top)
            {
                var (title, detail) = Heading(rows, i);
                var into = parts.Find(p => p.Title == title && p.Detail == detail);
                if (into.Roots == null) parts.Add((title, detail, [i])); else into.Roots.Add(i);
            }
            // the greeting without a mask is the usual one: it leads the first visit
            foreach (var p in parts)
                if (p.Title == FirstTime) { var by = p.Roots.OrderByDescending(r => rows[r].Text?.Contains("wearing no mask", StringComparison.OrdinalIgnoreCase) == true).ToList(); p.Roots.Clear(); p.Roots.AddRange(by); }
            // the first visit leads; the masks' reactions are one part, under the regular and the story talk
            parts = [.. parts.OrderBy(p => p.Title switch { FirstTime => 0, Masks => 2, _ => 1 })];
            bool plain = parts.Count == 1 && parts[0].Title == EveryTime;
            cards.Add(new TalkCard(c.Id, titleOf(c), c, parts.Select((p, n) => new TalkPart(c.Id + "/" + n, plain ? "" : p.Title, p.Detail, p.Roots, Count(Reached(rows, p.Roots, p.Title == Masks)))).Where(p => p.Lines > 0 || p.Roots.Any(r => rows[r].Jump || End(rows, r) > r + 1)).ToList(), lines));
        }
        // two cards that start the same way say which is which
        foreach (var g in cards.GroupBy(c => c.Title).Where(g => g.Count() > 1).ToList())
            foreach (var c in g) cards[cards.IndexOf(c)] = c with { Title = c.Title + " · " + c.Talk.Name };
        return cards;
    }

    /// The rows a part leads to, whichever answers are picked. A mask's reaction ends where the usual talk begins.
    static HashSet<int> Reached(IReadOnlyList<ConversationRow> rows, IReadOnlyList<int> roots, bool masks)
    {
        var usual = masks ? Usual(rows) : [];
        var seen = new HashSet<int>();
        Go(roots);
        return seen;

        void Go(IReadOnlyList<int> siblings)
        {
            foreach (int i in siblings)
            {
                var r = rows[i];
                int to = !r.Jump ? -1 : r.Reference != null ? FirstListing(rows, r.Reference) : FirstOf(rows, JumpTarget(r));
                if (usual.Contains(i)) return;
                if (!seen.Add(i)) continue;
                if (to >= 0 && !masks) { var mine = Children(rows, Parent(rows, to)); Go(mine.GetRange(mine.IndexOf(to), mine.Count - mine.IndexOf(to))); }
                Go(Children(rows, i));
            }
        }
    }

    /// The lines the talk without a mask goes on from, listed under a mask only because the game's flow lists it first.
    static HashSet<int> Usual(IReadOnlyList<ConversationRow> rows)
    {
        var top = Children(rows, -1);
        var res = new HashSet<int>();
        foreach (int i in Reached(rows, top.Where(t => Heading(rows, t).Title != Masks).ToList(), masks: false))
            if (rows[i] is { Jump: true } r && (r.Reference != null ? FirstListing(rows, r.Reference) : FirstOf(rows, JumpTarget(r))) is int at and >= 0) res.Add(at);
        return res;
    }

    /// Follows a part. <paramref name="picks"/>: the answer picked in a menu (the row of the menu's first answer → the picked one's). The
    /// first menu of the part follows its first answer until another is picked; the menus after it wait for a pick.
    public static IReadOnlyList<TalkStep> Follow(TalkCard card, TalkPart part, IReadOnlyDictionary<int, int> picks)
    {
        var rows = card.Talk.Rows;
        var steps = new List<TalkStep>();
        var shown = new HashSet<int>();
        bool menu = false;
        var usualTalk = part.Title == Masks ? Usual(rows) : [];
        Run(part.Roots, 0);
        return steps;

        void Run(IReadOnlyList<int> siblings, int depth)
        {
            for (int k = 0; k < siblings.Count && steps.Count < MaxSteps; k++)
            {
                int i = siblings[k];
                var r = rows[i];
                if (r.Kind == ConversationRowKind.Answer)
                {
                    // the answers in a row are one menu, named by the first of them
                    var answers = siblings.Skip(k).TakeWhile(c => rows[c].Kind == ConversationRowKind.Answer).ToList();
                    k += answers.Count - 1;
                    if (!shown.Add(i)) continue;
                    int picked = picks.TryGetValue(i, out int p) ? answers.IndexOf(p) : menu ? -1 : 0;
                    menu = true;
                    steps.Add(new TalkStep(TalkStepKind.Answers, i, depth, Answers: answers.Select(a => new TalkAnswer(a, rows[a].Reference, rows[a].Text)).ToList(), Picked: picked));
                    if (picked >= 0) Run(Children(rows, answers[picked]), depth);
                    continue;
                }
                if (r.Kind == ConversationRowKind.Line && r.Reference != null)
                {
                    int at = r.Jump && FirstListing(rows, r.Reference) is int f and >= 0 ? f : i;
                    // the talk goes on from that line: it and all that follows it there
                    if (at != i) { From(at, depth); continue; }
                    if (usualTalk.Contains(at)) { steps.Add(new TalkStep(TalkStepKind.Back, at, depth, r.Reference)); return; }
                    if (!shown.Add(at))
                    {
                        // shown above already (a jump came past it): said once, however many of its lines follow
                        if (steps.Count == 0 || steps[^1].Kind != TalkStepKind.Back) steps.Add(new TalkStep(TalkStepKind.Back, at, depth, r.Reference));
                        continue;
                    }
                    steps.Add(new TalkStep(TalkStepKind.Line, at, depth, r.Reference));
                    Run(Children(rows, at), depth + 1);        // its answers
                    continue;
                }
                if (r.Jump) { GoOn(r, i, depth); Run(Children(rows, i), depth + 1); continue; }
                if (r.Text == null) continue;
                bool usual = r.Text.Contains("wearing no mask", StringComparison.OrdinalIgnoreCase);
                bool heading = depth == 0 && part.Roots.Count == 1 && part.Roots[0] == i && part.Title != Masks;    // the part's own title says it
                if (!usual && !heading) steps.Add(new TalkStep(TalkStepKind.Note, i, depth, Text: Capital(r.Text)));
                Run(Children(rows, i), usual || heading ? depth : depth + 1);
            }
        }

        // "goes on as listed above, from X" (to the end of that talk), "X and what follows it" (that piece alone)
        void GoOn(ConversationRow note, int row, int depth)
        {
            int at = FirstOf(rows, JumpTarget(note));
            if (at < 0) { steps.Add(new TalkStep(TalkStepKind.Note, row, depth, Text: Capital(note.Text ?? ""))); return; }
            From(at, depth);
        }

        void From(int at, int depth)
        {
            // a mask's reaction leads into the usual talk: named, not told again under every mask
            if (shown.Contains(at) || part.Title == Masks) { steps.Add(new TalkStep(TalkStepKind.Back, at, depth, rows[at].Reference)); return; }
            int parent = Parent(rows, at);
            var mine = Children(rows, parent);
            // the line opens one way of several (by day, at night; one of two at random): all of them
            if (parent >= 0 && IsCondition(rows[parent]) && mine[0] == at)
            {
                var beside = Children(rows, Parent(rows, parent));
                int from = beside.IndexOf(parent), to = from;
                while (to < beside.Count && IsCondition(rows[beside[to]])) to++;
                if (to - from is > 1 and <= 4 && !beside.Skip(from).Take(to - from).Any(b => MasksOnly(rows, b))) { Run(beside.GetRange(from, to - from), depth); return; }
            }
            Run(mine.GetRange(mine.IndexOf(at), mine.Count - mine.IndexOf(at)), depth);
        }
    }

    /// What the "1" flag beside a line says.
    public const string OnceTip = "Plays only one time in the whole game: once it was said, the game remembers it and never says it again.";

    /// The lines that play only once: every way to them, in every conversation of the game, goes through a condition the
    /// game meets once ("the first time", a saved flag set when it was said). A line that is also said some other way,
    /// or that is in a conversation too long to be read to its end, is not one.
    public static IReadOnlySet<string> OnlyOnce(IEnumerable<Conversation> all)
    {
        HashSet<string> once = new(StringComparer.Ordinal), other = new(StringComparer.Ordinal);
        foreach (var c in all)
        {
            var rows = c.Rows;
            var seen = new HashSet<int>();
            // what is reached without a first time on the way
            void Free(IReadOnlyList<int> siblings)
            {
                foreach (int i in siblings)
                {
                    var r = rows[i];
                    if (r.Kind == ConversationRowKind.Note && (r.Text ?? "").StartsWith("the first time", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!seen.Add(i)) continue;
                    if (r.Reference != null) { other.Add(r.Reference); if (r.Jump) From(FirstListing(rows, r.Reference)); }
                    else if (r.Jump) From(FirstOf(rows, JumpTarget(r)));
                    Free(Children(rows, i));
                }
            }
            void From(int at)
            {
                if (at < 0) return;
                int parent = Parent(rows, at);
                var mine = Children(rows, parent);
                // the first line of one way of several: the game asks again which way it is ("the first time" or after it)
                if (parent >= 0 && IsCondition(rows[parent]) && mine[0] == at)
                {
                    var beside = Children(rows, Parent(rows, parent));
                    int first = beside.IndexOf(parent);
                    if (first + 1 < beside.Count && IsCondition(rows[beside[first + 1]])) { Free(beside.GetRange(first, beside.Count - first)); return; }
                }
                Free(mine.GetRange(mine.IndexOf(at), mine.Count - mine.IndexOf(at)));
            }
            Free(Children(rows, -1));
            foreach (var r in rows) if (r.Reference != null) (c.Truncated ? other : once).Add(r.Reference);
        }
        once.ExceptWith(other);
        return once;
    }

    static string JumpTarget(ConversationRow note) => JumpLabel.Match(note.Text ?? "").Groups["at"].Value;

    static int FirstOf(IReadOnlyList<ConversationRow> rows, string label)
    {
        if (label.Length == 0) return -1;
        for (int i = 0; i < rows.Count; i++) if (rows[i] is { Kind: ConversationRowKind.Line, Jump: false, Reference: { } r } && r.EndsWith(":" + label, StringComparison.Ordinal)) return i;
        return -1;
    }

    static int FirstListing(IReadOnlyList<ConversationRow> rows, string reference)
    {
        for (int i = 0; i < rows.Count; i++) if (rows[i].Kind == ConversationRowKind.Line && !rows[i].Jump && rows[i].Reference == reference) return i;
        return -1;
    }

    /// Where a line is listed in full: the part, and the answers to pick on the way to it. Null: not in this card.
    public static (TalkPart Part, IReadOnlyDictionary<int, int> Picks)? PathTo(TalkCard card, string reference)
    {
        var rows = card.Talk.Rows;
        int at = Enumerable.Range(0, rows.Count).FirstOrDefault(i => !rows[i].Jump && rows[i].Reference == reference, -1);
        if (at < 0) return null;
        var picks = new Dictionary<int, int>();
        for (int i = at; i >= 0; i = Parent(rows, i))
        {
            if (rows[i].Kind == ConversationRowKind.Answer)
            {
                var beside = Children(rows, Parent(rows, i));
                int k = beside.IndexOf(i);
                while (k > 0 && rows[beside[k - 1]].Kind == ConversationRowKind.Answer) k--;
                picks[beside[k]] = i;
            }
        }
        // the part that shows it: its own, or another that comes past it
        foreach (var part in card.Parts)
            if (Follow(card, part, picks).Any(s => s.Kind == TalkStepKind.Line && s.Reference == reference || s.Answers?.Any(a => a.Reference == reference) == true)) return (part, picks);
        return null;
    }
}
