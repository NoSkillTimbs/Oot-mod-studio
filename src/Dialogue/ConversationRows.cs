using System.Text.RegularExpressions;
using OotModStudio.Dialogue.TextBox;

namespace OotModStudio.Dialogue;

/// How a line row is marked: an answer the player picks, said again, back to a line listed further up, or a kept
/// edit that no longer matches its line.
public enum RowMark : byte { None, Answer, Repeat, Jump, Stale }

/// One row of the Dialogue page's list: a header (Header, Count; Key names its group, Folded: its rows are hidden;
/// Section: a situation heading; Tail: the rest of a header too long for one row), a line (Line; in a conversation
/// with Depth and Sign), or a note (Note: a condition, or with Leaf a remark that stands for rows not listed; not
/// selectable). Members: the lines a header stands for. Tip: the exact names behind the row.
/// The Lines page's rows (<see cref="LinesLayout"/>) also carry: When (a line's condition in short words, its full
/// words in WhenTip), After (a small note after the line: "then as above, from Talk_03"), Role (a quest step's row,
/// its "Show its day ›" link, the masks' shared ending), Meta (a header's words on the right: "4 lines · 2 changed")
/// and Dim (a section with no lines: "none").
public readonly record struct ListRow(string? Header, DialogueLine? Line, int Count, string? Note = null,
    int Depth = 0, RowMark Sign = RowMark.None, string? Key = null, bool Folded = false, IReadOnlyCollection<DialogueLine>? Members = null,
    string? Tip = null, bool Leaf = false, bool Tail = false, bool Section = false, bool Highlight = false,
    string? When = null, string? WhenTip = null, string? After = null, LinesRole Role = LinesRole.None, string? Meta = null, bool Dim = false);

/// What a Lines-page row is beyond a line or a header: a quest step (a header that opens to the lines that differ),
/// its "Show its day ›" link, or the note under Masks naming the ending every mask shares.
public enum LinesRole : byte { None, Step, StepLink, SharedNote }

/// A place a character was moved to, as the schedule session has it: its key, its title ("At Kokiri Forest (adult)"),
/// the character's message file, and the lines said there (labels "Talk_77"…, their text). Unsaved: not written yet.
public sealed record PlaceText(string Key, string Title, string File, IReadOnlyList<string> Labels, IReadOnlyList<string> Texts, bool Unsaved, string Tip, string? Detail = null);

/// A place a character was moved to, for the Dialogue list: its own section at the end of the list, with the lines
/// said there as ordinary line rows (the Dialogue page makes them from <see cref="PlaceText"/>; edits go back to the
/// schedule session).
public sealed record PlaceGroup(string Key, string Title, IReadOnlyList<DialogueLine> Lines, string Tip, string? Detail = null);

/// The rows listed, how many different lines they list, and how many conversations.
public sealed record RowListing(List<ListRow> Rows, int Shown, int Groups);

/// What the Dialogue page lists, worked out without any control: which lines are in view (a character's own, or all),
/// and the rows — by file and label, or by conversation (see <see cref="FlowConversations"/>): sections by situation,
/// a header per conversation, its lines in spoken order with the player's answers and conditions, then the lines no
/// conversation reaches under "Not spoken". Kept edits that no longer match their line come first.
public static class ConversationRows
{
    public const string RestKey = "~rest", StaleKey = "~stale", PlacesKey = "§At new places";

    // the situations, word for word as the user chose them
    public const string TalkSection = "When you talk to them", NearSection = "When you're nearby", GroupSection = "Group conversations",
                        MaskSection = "While wearing a mask", QuestSection = "After a quest step", NotSpoken = "Not spoken";
    public static readonly string[] Sections = [TalkSection, NearSection, GroupSection, MaskSection, QuestSection];

    /// A line heard through the Mask of Truth: written in the game's "inner voice" style (see <see cref="TextBoxApprox.IsTruthText"/>).
    public static bool IsTruthLine(DialogueLine l) => TextBoxApprox.IsTruthText(l.Markup);

    /// The lines of the scope, sorted by file (the character's own file first) and label: all of them, or the
    /// character's own (its message file, and what its own flows name themselves; what shared flows say for every
    /// character is not its), with lines added since to the files in view. truthOnly: the Mask of Truth lines only.
    public static List<DialogueLine> InScope(DialogueStore? store, DialogueIndex? index, string? character, bool all, bool truthOnly)
    {
        var lines = new List<DialogueLine>();
        string? own = character != null ? DialogueStore.CharacterFile(character) : null;
        if (store != null)
        {
            if (all) lines.AddRange(store.AllLines());
            else if (character != null)
            {
                if (index != null) lines.AddRange(index.LinesFor(character, store));
                else lines.AddRange(store.Lines(own!));
                var files = new HashSet<string>(lines.Select(l => l.File), StringComparer.Ordinal) { own! };
                var have = new HashSet<DialogueLine>(lines);
                foreach (var l in store.Edited) if (l.Added && files.Contains(l.File) && have.Add(l)) lines.Add(l);
            }
        }
        if (truthOnly) lines.RemoveAll(l => !IsTruthLine(l));
        lines.Sort((a, b) =>
        {
            if (!ReferenceEquals(a.File, b.File) && a.File != b.File)
            {
                if (!all && own != null) { if (a.File == own) return -1; if (b.File == own) return 1; }
                return string.CompareOrdinal(a.File, b.File);
            }
            int c = NaturalCompare(a.Label, b.Label);
            return c != 0 ? c : a.Order.CompareTo(b.Order);
        });
        return lines;
    }

    /// "Talk_9" before "Talk_10": digit runs compare as numbers.
    public static int NaturalCompare(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var na = a.AsSpan(si, i - si).TrimStart('0'); var nb = b.AsSpan(sj, j - sj).TrimStart('0');
                int c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : na.SequenceCompareTo(nb);
                if (c != 0) return c;
                continue;
            }
            if (a[i] != b[j]) return a[i].CompareTo(b[j]);
            i++; j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    /// The rows for the lines in scope. stale: kept edits that were not applied, by their line (their markup is the
    /// row's tip). conversations: the character's, grouped when non-empty (null or empty: by file and label).
    public static RowListing Build(IReadOnlyList<DialogueLine> scope, string[] words, IReadOnlyDictionary<DialogueLine, string> stale,
        IReadOnlySet<string> folded, DialogueStore? store, IReadOnlyList<Conversation>? conversations, string? character, bool truthOnly,
        IReadOnlyList<PlaceGroup>? places = null)
    {
        var rows = new List<ListRow>(scope.Count + 64);
        // the lines said at new places get their own sections at the end; they are not listed again above (a written
        // one is also a line of the message file: left out by its file and label)
        var placeLabels = new HashSet<(string, string)>((places ?? []).SelectMany(p => p.Lines).Select(l => (l.File, l.Label)));
        if (placeLabels.Count > 0) scope = scope.Where(l => !placeLabels.Contains((l.File, l.Label))).ToList();
        // edits kept from before whose line reads differently now: first, whatever else is listed
        var staleLines = stale.Keys.Where(l => words.Length == 0 || DialogueStore.Matches(l, words)).OrderBy(l => l.File, StringComparer.Ordinal).ThenBy(l => l.Order).ToList();
        if (staleLines.Count > 0)
        {
            rows.Add(new ListRow("Unsaved edits that no longer match", null, staleLines.Count, Key: StaleKey, Folded: folded.Contains(StaleKey),
                Tip: "Edits kept from before, made on text that has since changed. They were not applied. Select one to use it or discard it."));
            if (!folded.Contains(StaleKey)) foreach (var l in staleLines) rows.Add(new ListRow(null, l, 0, Key: StaleKey, Sign: RowMark.Stale, Tip: "Your kept edit: " + stale[l]));
        }
        if (store != null && conversations is { Count: > 0 })
        {
            var (shown, groups) = Grouped(rows, scope, words, folded, store, conversations, character, truthOnly);
            return new RowListing(rows, shown + Places(rows, places, words, folded, truthOnly), groups);
        }
        int n = 0, headerAt = -1, inFile = 0;
        string? file = null;
        List<DialogueLine> members = [];
        foreach (var l in scope)
        {
            if (words.Length > 0 && !DialogueStore.Matches(l, words)) continue;
            if (l.File != file)
            {
                if (headerAt >= 0) rows[headerAt] = rows[headerAt] with { Count = inFile };
                file = l.File; headerAt = rows.Count; inFile = 0;
                rows.Add(new ListRow(l.File.EndsWith(".msbt", StringComparison.Ordinal) ? l.File[..^5] : l.File, null, 0, Members: members = []));
            }
            rows.Add(new ListRow(null, l, 0));
            members.Add(l);
            n++; inFile++;
        }
        if (headerAt >= 0) rows[headerAt] = rows[headerAt] with { Count = inFile };
        return new RowListing(rows, n + Places(rows, places, words, folded, truthOnly), 0);
    }

    /// One section per place the character was moved to, at the end of the list ("At Kokiri Forest (adult)"), filled
    /// in yellow: its lines as line rows (selectable and editable like any other), or a note when it has none yet.
    /// Returns the number of lines listed.
    static int Places(List<ListRow> rows, IReadOnlyList<PlaceGroup>? places, string[] words, IReadOnlySet<string> folded, bool truthOnly)
    {
        int n = 0;
        foreach (var g in places ?? [])
        {
            bool fold = folded.Contains(g.Key);
            rows.Add(new ListRow(g.Title, null, g.Lines.Count, Key: g.Key, Folded: fold, Members: g.Lines, Section: true, Highlight: true, Tip: g.Tip));
            if (fold) continue;
            // the detail on its own row under the place's name, dimmer (day sheet change 2)
            if (g.Detail is { Length: > 0 } detail) rows.Add(new ListRow(null, null, 0, Note: detail, Depth: 1, Key: g.Key, Leaf: true));
            if (g.Lines.Count == 0)
            {
                rows.Add(new ListRow(null, null, 0, Note: "No lines here yet: New line… adds one.", Depth: 1, Key: g.Key, Leaf: true));
                continue;
            }
            foreach (var l in g.Lines)
                if ((words.Length == 0 || DialogueStore.Matches(l, words)) && (!truthOnly || IsTruthLine(l))) { rows.Add(new ListRow(null, l, 0, Key: g.Key)); n++; }
        }
        return n;
    }

    /// The rows of the grouped view: per conversation a header, the character's own lines in spoken order (answers
    /// and conditions indented), then the lines no conversation reaches. Lines that are not the character's (what
    /// shared flows say for everyone) are left out — one muted row per conversation says so where the first of
    /// them would be — and so are references the message files have no line for; a conversation without a line of
    /// the character is not listed. While searching, or with the Mask of Truth switch on, only the lines that pass
    /// are listed under their conversation, without the conditions. Returns the number of different lines listed
    /// and of conversations shown.
    static (int Shown, int Groups) Grouped(List<ListRow> rows, IReadOnlyList<DialogueLine> scope, string[] words, IReadOnlySet<string> folded,
        DialogueStore store, IReadOnlyList<Conversation> conversations, string? character, bool truthOnly)
    {
        int shownGroups = 0;
        bool narrowed = words.Length > 0 || truthOnly;
        var inBase = new HashSet<DialogueLine>(scope);
        var listed = new HashSet<DialogueLine>();
        var placed = new HashSet<DialogueLine>();
        var groups = new List<(string Section, string Name, string Key, List<ListRow> Part, HashSet<DialogueLine> Lines, string Tip)>();
        foreach (var c in conversations)
        {
            // the conversation's own rows, and those it says only while a mask is worn (they go to their own section)
            var part = new List<ListRow>(c.Rows.Count);
            var maskPart = new List<ListRow>();
            var lines = new HashSet<DialogueLine>();
            var maskLines = new HashSet<DialogueLine>();
            var under = new List<(int Depth, bool Mask)>();          // the conditions the current row is listed under
            bool sharedNoted = false;
            string maskKey = c.Id + "#mask";
            foreach (var r in c.Rows)
            {
                while (under.Count > 0 && under[^1].Depth >= r.Depth) under.RemoveAt(under.Count - 1);
                bool mask = under.Count > 0 && under[^1].Mask;
                var into = mask ? maskPart : part;
                var intoLines = mask ? maskLines : lines;
                string key = mask ? maskKey : c.Id;
                if (r.Reference is { } reference)
                {
                    int colon = reference.IndexOf(':');
                    var line = store.Find(reference[..colon], reference[(colon + 1)..]);
                    if (line == null) continue;                              // the flow names a line the message files do not have
                    if (!inBase.Contains(line))
                    {
                        // somebody else's, or everybody's
                        if (!narrowed && !sharedNoted && !(truthOnly && !IsTruthLine(line)) && intoLines.Count > 0)
                        {
                            into.Add(new ListRow(null, null, 0, Note: "Then messages every character shares (not listed here)", Depth: r.Depth, Key: key, Leaf: true));
                            sharedNoted = true;
                        }
                        continue;
                    }
                    placed.Add(line);
                    if (r.Kind == ConversationRowKind.Answer || r.Kind == ConversationRowKind.Line) under.Add((r.Depth, mask));
                    if (words.Length > 0 && !DialogueStore.Matches(line, words)) continue;
                    if (narrowed && !intoLines.Add(line)) continue;      // once per conversation is enough when only the matches are listed
                    intoLines.Add(line);
                    var sign = r.Kind == ConversationRowKind.Answer ? RowMark.Answer : r.Jump ? RowMark.Jump : r.Repeat ? RowMark.Repeat : RowMark.None;
                    into.Add(new ListRow(null, line, 0, Depth: narrowed ? 0 : r.Depth, Sign: sign, Key: key, Tip: r.Detail));
                }
                else if (!string.IsNullOrEmpty(r.Text))
                {
                    bool wearing = mask || (r.Kind == ConversationRowKind.Note && !r.Jump && WearingMask.IsMatch(r.Text));
                    under.Add((r.Depth, wearing));
                    if (narrowed) continue;
                    var to = wearing ? maskPart : part;
                    to.Add(new ListRow(null, null, 0, Note: (r.Jump ? "↩ " : r.Kind == ConversationRowKind.Answer ? "▸ " : "") + Capital(r.Text), Depth: r.Depth, Key: wearing ? maskKey : c.Id, Tip: r.Detail, Leaf: r.Jump));
                }
            }
            if (lines.Count > 0) { Prune(part); groups.Add((SectionOf(c, character), c.Name, c.Id, part, lines, c.Hint)); }
            if (maskLines.Count > 0) { Prune(maskPart); groups.Add((MaskSection, c.Name, maskKey, maskPart, maskLines, c.Hint + "\nThe lines said while a mask is worn.")); }
        }
        // by situation, in the order a player meets them; within one, in the order the schedule starts them
        foreach (var section in Sections)
        {
            var mine = groups.Where(g => g.Section == section).ToList();
            if (mine.Count == 0) continue;
            var members = mine.SelectMany(g => g.Lines).ToHashSet();
            string skey = "§" + section;
            bool sfold = folded.Contains(skey);
            rows.Add(new ListRow(section, null, members.Count, Key: skey, Folded: sfold, Members: members, Section: true, Tip: SectionTip(section)));
            if (sfold) { listed.UnionWith(members); continue; }
            foreach (var g in mine)
            {
                shownGroups++;
                bool isFolded = folded.Contains(g.Key);
                rows.Add(new ListRow(g.Name, null, g.Lines.Count, Key: g.Key, Folded: isFolded, Members: g.Lines, Tip: g.Tip));
                if (!isFolded) rows.AddRange(g.Part);
                listed.UnionWith(g.Lines);
            }
        }
        // what no conversation reaches, by file and label as before
        var rest = new List<ListRow>();
        foreach (var l in scope)
            if (!placed.Contains(l) && (words.Length == 0 || DialogueStore.Matches(l, words)))
            {
                rest.Add(new ListRow(null, l, 0, Key: RestKey));
                listed.Add(l);
            }
        if (rest.Count > 0)
        {
            bool restFolded = folded.Contains(RestKey);
            rows.Add(new ListRow(NotSpoken, null, rest.Count, Key: RestKey, Folded: restFolded, Members: rest.Select(r => r.Line!).ToList(), Section: true,
                Tip: "Lines no conversation of this character says: the game finds some of them by their label (reactions to a song, shop lines); the others nothing speaks."));
            if (!restFolded) rows.AddRange(rest);
        }
        return (listed.Count, shownGroups);
    }

    /// A branch for the mask reactions: a mask named ("wearing the Keaton Mask"), or any mask not remarked on yet.
    /// A plain "wearing a mask" is not one: the game's talk goes on under it (the greeting after a reaction).
    static readonly Regex WearingMask = new(@"\bwearing the [^,]*\bmask\b|\bmask not remarked on yet", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static string Capital(string s) => s.Length > 0 && char.IsLower(s[0]) ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    /// Which situation a conversation is: started in a gathering with other characters; by a schedule table for a
    /// step of a quest (or another schedule of the character, which is one); else by talking or by coming near.
    /// What nothing schedules (showing an item, a cutscene) counts as talking.
    public static string SectionOf(Conversation c, string? character)
    {
        var t = c.Triggers.FirstOrDefault(x => x.Character == character && x.Schedule == character) ?? c.Triggers.FirstOrDefault(x => x.Character == character) ?? c.Triggers.FirstOrDefault();
        if (t == null)
        {
            if (c.EntryPoint.Contains("NearActors", StringComparison.Ordinal) || c.EntryPoint.Contains("Gather", StringComparison.Ordinal)) return GroupSection;
            return c.EntryPoint.EndsWith("Near", StringComparison.Ordinal) ? NearSection : TalkSection;
        }
        if (t.Hook.Contains(',') || t.Hook.Contains("Gathering", StringComparison.Ordinal) || c.EntryPoint.Contains("NearActors", StringComparison.Ordinal)) return GroupSection;
        if (!string.Equals(t.Schedule, t.Character, StringComparison.Ordinal) || (t.Table >= 0 && DialogueWords.IsQuestStep(t.Condition))) return QuestSection;
        return t.Hook.StartsWith("Near", StringComparison.Ordinal) ? NearSection : TalkSection;
    }

    static string SectionTip(string section) => section switch
    {
        TalkSection => "What the character says when you talk to them, by schedule: the default, and the tables the game switches to while a condition holds.",
        NearSection => "Speech balloons the character says when you come near, without talking.",
        GroupSection => "Lines said in a gathering, together with other characters.",
        MaskSection => "The reactions to the masks Link can wear (the Mask of Truth among them), from the character's conversations.",
        QuestSection => "Conversations of a schedule the game uses after a step of a quest.",
        _ => section,
    };

    /// Takes out the conditions nothing of the character is listed under any more, and jump notes left without a
    /// line before them.
    public static void Prune(List<ListRow> part)
    {
        var keep = new bool[part.Count];
        var open = new List<int>();
        bool any = false;
        for (int i = 0; i < part.Count; i++)
        {
            var r = part[i];
            while (open.Count > 0 && part[open[^1]].Depth >= r.Depth) open.RemoveAt(open.Count - 1);
            if (r.Line != null) { keep[i] = any = true; foreach (int n in open) keep[n] = true; continue; }
            if (r.Leaf) { keep[i] = any && (open.Count == 0 || keep[open[^1]]) && !(i > 0 && part[i - 1].Leaf && part[i - 1].Note == r.Note); continue; }
            open.Add(i);
        }
        int w = 0;
        for (int i = 0; i < part.Count; i++) if (keep[i]) part[w++] = part[i];
        part.RemoveRange(w, part.Count - w);
        // a jump note needs something it follows: one that ended up first under a condition whose lines went is dropped above;
        // one that ends up first of all goes here
        while (part.Count > 0 && part[0].Leaf) part.RemoveAt(0);
    }
}
