using OotModStudio.Dialogue;
using OotModStudio.Dialogue.TextBox;

namespace OotModStudio.Schedule;

/// When a line is said, as the Talk list's sections name it.
public enum LineSituation
{
    /// When you talk to them (the default and the tables a condition switches to).
    Everyday,
    /// When you're nearby (speech balloons).
    Nearby,
    /// In a gathering with other characters.
    Group,
    /// While wearing a mask.
    Mask,
    /// After a quest step (a quest-step variant's schedule).
    QuestStep,
    /// Said at a place the character was moved to (a place line).
    PlaceLine,
    /// No conversation of the character says it.
    NotSpoken,
    /// Read without the conversations (no character, or the event flows aren't read).
    Other,
}

/// Which text of each line a search reads. The Talk page's "Text from: … ▾" chooses whose text it shows and edits:
/// "in the game" (the mods that are on, merged line by line in load order as the next install does, with the text
/// layer on top), the game's own text, or one mod's copy; the unsaved edits are on it. That is <see cref="Shown"/>.
/// <see cref="Game"/> reads each line's text in the game dump instead, whatever "Text from" shows.
public enum SearchText
{
    Shown,
    Game,
}

/// <paramref name="MatchCase"/>: off by default. <paramref name="WholeWord"/>: a match is not part of a longer word.
public sealed record SearchOptions(bool MatchCase = false, bool WholeWord = false, SearchText Text = SearchText.Shown);

/// One line a search reads: whose it is, when it is said, its message file and label, its markup as shown (with the
/// edits) and as the game has it (null: the game has no such line). A place line also names its place and its place
/// among the place's lines.
/// <paramref name="Detail"/>: the situation in the Lines page's words ("Everyday", "Keaton Mask", "Quest step: Door of
/// Time, step 1", "Not spoken"); <paramref name="FromMod"/>: the mod the line's text comes from (null: the game's, or
/// your text layer's); <paramref name="BySwap"/>: the player swap wrote it (not edited since).
public sealed record SearchLine(string Character, LineSituation Situation, string File, string Label, string Markup, string? GameMarkup, string? PlaceKey = null, int PlaceIndex = -1,
    string? Detail = null, string? FromMod = null, bool BySwap = false)
{
    /// "EventFlowMsg/Npc_X.msbt:Talk_02".
    public string Id => File + ":" + Label;
}

/// The port to the lines a search reads (the tab's line sources; fakes in tests). <see cref="Language"/> and
/// <see cref="Source"/> are the text they are of (see <see cref="ITextLines"/>).
public interface ISearchLines
{
    string Language { get; }
    string? Source { get; }
    IEnumerable<SearchLine> Lines();
}

/// Where a match is, in the markup searched (raw positions: tags count).
public readonly record struct MatchRange(int Start, int Length);

/// A line with the term in it: the text searched (shown or the game's) and every match.
public sealed record SearchHit(SearchLine Line, string Text, IReadOnlyList<MatchRange> Ranges);

/// What a replace would make of a hit. <paramref name="After"/> null with <paramref name="Skipped"/> when it can't be
/// replaced (why). <paramref name="Overflows"/>: the new text runs off the game's text box (<paramref name="FitProblems"/>
/// says how, in the words of the "Fit to box" tool's measure).
public sealed record ReplacePreview(SearchHit Hit, string Before, string? After, bool Overflows, IReadOnlyList<string> FitProblems, string? Skipped)
{
    public SearchLine Line => Hit.Line;
}

/// Search and replace over the Schedules tab's dialogue (the module behind the screen the owner will approve; no
/// window here): every appearance of a term in the lines of the tab's line sources, ordinary dialogue and place
/// lines alike; a preview of a replacement that flags the lines that would run off the text box (the measure of
/// "Fit to box", <see cref="TextFit"/>); and the replace itself as ONE pending change (one undo step, nothing written
/// until Save). Control codes are safe: a match never spans or touches a tag ({color:1}, {pause}, a name
/// placeholder), since only the text between tags is searched, and braces in the replacement are written as text.
public sealed class DialogueSearch(ISearchLines lines, TextFit? fit = null)
{
    /// The term as typed: a phrase in quotes ("fairy boy") is that phrase exactly, quotes taken off.
    public static string Term(string typed)
    {
        string t = typed.Trim();
        if (t.Length >= 2 && (t[0] == '"' && t[^1] == '"' || t[0] == '“' && t[^1] == '”')) t = t[1..^1];
        return t;
    }

    /// Every line with the term, in the sources' order, with each match.
    public IReadOnlyList<SearchHit> Find(string term, SearchOptions? options = null)
    {
        var o = options ?? new SearchOptions();
        term = Term(term);
        var res = new List<SearchHit>();
        if (term.Length == 0) return res;
        foreach (var l in lines.Lines())
        {
            string? text = o.Text == SearchText.Game ? l.GameMarkup : l.Markup;
            if (text == null) continue;
            var ranges = Matches(text, term, o);
            if (ranges.Count > 0) res.Add(new SearchHit(l, text, ranges));
        }
        return res;
    }

    /// The matches of a term in markup: only in the text between tags, never across or inside one.
    public static IReadOnlyList<MatchRange> Matches(string markup, string term, SearchOptions? options = null)
    {
        var o = options ?? new SearchOptions();
        var res = new List<MatchRange>();
        if (term.Length == 0) return res;
        var cmp = o.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (var t in MarkupTokens.Read(markup))
        {
            if (t.Kind != MarkupPiece.Text) continue;
            string raw = markup.Substring(t.Start, t.Length);
            for (int at = raw.IndexOf(term, cmp); at >= 0; at = raw.IndexOf(term, at + term.Length, cmp))
            {
                if (o.WholeWord && (at > 0 && IsWord(raw[at - 1]) || at + term.Length < raw.Length && IsWord(raw[at + term.Length]))) continue;
                res.Add(new MatchRange(t.Start + at, term.Length));
            }
        }
        return res;
    }

    static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '\'';

    /// The markup with the ranges replaced (right to left). Braces in the replacement are text, not tags.
    public static string Replace(string markup, IReadOnlyList<MatchRange> ranges, string replacement)
    {
        string safe = replacement.Replace("{", "{{").Replace("}", "}}");
        var sb = new System.Text.StringBuilder(markup);
        foreach (var r in ranges.OrderByDescending(r => r.Start)) sb.Remove(r.Start, r.Length).Insert(r.Start, safe);
        return sb.ToString();
    }

    /// What replacing every match of these hits would make of each line, and which would run off the text box.
    public IReadOnlyList<ReplacePreview> Preview(IEnumerable<SearchHit> hits, string replacement)
    {
        var res = new List<ReplacePreview>();
        foreach (var h in hits)
        {
            var l = h.Line;
            if (!ReferenceEquals(h.Text, l.Markup) && h.Text != l.Markup)
            {
                // found in the game's text: replaced only where the line reads as the game's (else a mod's text, or an
                // edit, would be lost under it)
                res.Add(new ReplacePreview(h, l.Markup, null, false, [], "This line reads differently from the game's text in the text shown (a mod or an edit changed it): search the text shown to replace it."));
                continue;
            }
            string after = Replace(l.Markup, h.Ranges, replacement);
            try { MsbtMarkup.FromMarkup(after); }
            catch (FormatException e) { res.Add(new ReplacePreview(h, l.Markup, null, false, [], "The new text is not valid: " + e.Message)); continue; }
            IReadOnlyList<string> problems = fit != null && DialogueSession.ElsewhereNote(l.File, l.Label) == null && fit.CanMeasure(after) ? fit.Problems(after) : [];
            res.Add(new ReplacePreview(h, l.Markup, after, problems.Count > 0, problems, null));
        }
        return res;
    }

    /// Replaces the chosen lines as ONE pending change (one undo step; nothing is written until Save): text lines
    /// through <paramref name="pending"/>'s text port, place lines through the session (written into the mod with the
    /// schedules). Skipped previews are left out. Null with <paramref name="refused"/> when nothing was changed.
    public PendingEntry? Apply(IEnumerable<ReplacePreview> selection, string term, string replacement, PendingChanges pending, ScheduleSession? session, out string? refused)
    {
        refused = null;
        var chosen = selection.Where(p => p.After != null && p.Skipped == null).ToList();
        if (chosen.Count == 0) { refused = "Nothing to replace."; return null; }
        var texts = new List<TextChange>();
        foreach (var p in chosen.Where(p => p.Line.PlaceKey == null))
        {
            var before = pending.Text?.Bytes(p.Line.File, p.Line.Label) ?? MsbtMarkup.FromMarkup(p.Before);
            texts.Add(new TextChange(lines.Language, lines.Source, p.Line.File, p.Line.Label, before, MsbtMarkup.FromMarkup(p.After!)));
        }
        var edits = new List<Func<string?>>();
        foreach (var g in chosen.Where(p => p.Line.PlaceKey != null).GroupBy(p => p.Line.PlaceKey!))
        {
            if (session == null) { refused = "Place lines can be replaced only in the Schedules tab."; return null; }
            string key = g.Key;
            var byIndex = g.ToDictionary(p => p.Line.PlaceIndex, p => p.After!);
            edits.Add(() =>
            {
                var now = session.PlaceLinesAtKey(key).ToList();
                foreach (var (i, text) in byIndex) if (i >= 0 && i < now.Count) now[i] = text;
                var o = session.SetPlaceLinesAtKey(key, now);
                return o is { Ok: false } ? o.Result.Errors.FirstOrDefault() ?? o.Label : null;
            });
        }
        int n = chosen.Count;
        return pending.ApplySeveral($"Replace \"{Term(term)}\" with \"{replacement}\" in {n} line{(n == 1 ? "" : "s")}", texts, edits, out refused);
    }
}

/// The lines of the Talk list as a search reads them, from the loaded text and the event flows (the dump-backed
/// <see cref="ISearchLines"/>): per character its lines in the list's sections (the situation), then the lines it
/// says at places; without characters, every line of the text with no situation.
public sealed class TalkListLines(DialogueStore store, DialogueIndex? index, IReadOnlyList<string> characters, string? source, PlaceLineSource? places = null) : ISearchLines
{
    public string Language => store.Language;
    public string? Source => source;

    public IEnumerable<SearchLine> Lines()
    {
        if (characters.Count == 0)
        {
            foreach (var l in store.AllLines())
                yield return new SearchLine(PendingChanges.CharacterOfFile(l.File) ?? "", LineSituation.Other, l.File, l.Label, l.Markup, l.GameMarkup);
            yield break;
        }
        foreach (var who in characters)
        {
            var scope = ConversationRows.InScope(store, index, who, all: false, truthOnly: false);
            var groups = places?.Groups(who) ?? [];
            var listing = ConversationRows.Build(scope, [], new Dictionary<DialogueLine, string>(), new HashSet<string>(), store, index?.ConversationsFor(who), who, false, groups);
            var seen = new HashSet<DialogueLine>(ReferenceEqualityComparer.Instance);
            var situation = index == null ? LineSituation.Other : LineSituation.Everyday;
            foreach (var r in listing.Rows)
            {
                if (r.Section && r.Header != null)
                {
                    situation = r.Key != null && r.Key.StartsWith("~place:", StringComparison.Ordinal) ? LineSituation.PlaceLine : r.Header switch
                    {
                        ConversationRows.TalkSection => LineSituation.Everyday,
                        ConversationRows.NearSection => LineSituation.Nearby,
                        ConversationRows.GroupSection => LineSituation.Group,
                        ConversationRows.MaskSection => LineSituation.Mask,
                        ConversationRows.QuestSection => LineSituation.QuestStep,
                        ConversationRows.NotSpoken => LineSituation.NotSpoken,
                        _ => LineSituation.Other,
                    };
                    continue;
                }
                if (r.Line is not { } l || !seen.Add(l)) continue;
                if (places?.Where(l) is { } at) yield return new SearchLine(who, LineSituation.PlaceLine, l.File, l.Label, l.Markup, null, at.Key, at.Index);
                else yield return new SearchLine(who, situation, l.File, l.Label, l.Markup, l.GameMarkup);
            }
        }
    }
}
