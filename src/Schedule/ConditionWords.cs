using System.Text;
using System.Text.RegularExpressions;

namespace OotModStudio.Schedule;

/// A condition flag of the game ("Goto_HyruleCastle_IsAfter_Step03_02_Exp") as a short plain phrase
/// ("After Goto Hyrule Castle, step 3.2"). The phrase is built from the flag's name by rule, never from a list of
/// known flags, so a flag a mod adds reads the same way. The exact name stays the truth: show it beside the phrase
/// (a tooltip, the text view).
///
/// Rules, in order (a name is first cut at "_AND_" and each part phrased on its own, joined by "and"):
///   a trailing _Exp / _BoolExp marks a computed flag and is dropped;
///   X_IsAfter_StepNN[_MM]   -> "After X, step N[.M]"        reversed: "Before X, step N[.M]"
///   X_IsAfter_Y, X_IsAfterY -> "X: after Y"                 reversed: "X: before Y"   (no X: "After Y")
///   X_IsCompleted           -> "X completed"                reversed: "Before X is completed"
///   HavePlayedEvent.E       -> "After the event E"          reversed: "Before the event E"
///   HaveTalked_Special.T    -> "After talking: T"           reversed: "Before talking: T"
///   IsGet.I / IsGet_I       -> "Has I"                      reversed: "Without I"
///   IsXAppear_Y             -> "X appears: Y"               reversed: "Unless X appears: Y"
///   anything with an Is… word -> the words                  reversed: "Unless …"
///   anything else           -> the words                    reversed: "Not: …"
/// Words: underscores, dots and CamelCase become spaces; a leading "Is" is dropped; of/the/in/at/to/and/for are
/// lower-cased inside a phrase.
public static partial class ConditionWords
{
    /// <paramref name="Pattern"/>: which rule made the text (after-step, after, completed, event, talked, has,
    /// appears, state, words; "raw" when the name could not be read at all). <paramref name="Computed"/>: the flag
    /// had the _Exp suffix.
    public sealed record Words(string Text, string Pattern, bool Computed);

    [GeneratedRegex(@"_(?:Bool)?Exp$")] private static partial Regex ExpSuffix();
    [GeneratedRegex(@"_AND_", RegexOptions.IgnoreCase)] private static partial Regex And();
    [GeneratedRegex(@"^Is(Just)?After(.*)$")] private static partial Regex IsAfter();
    [GeneratedRegex(@"^Step(\d+)$")] private static partial Regex Step();
    [GeneratedRegex(@"^Is(.+)Appear$")] private static partial Regex Appear();

    static readonly HashSet<string> Small = new(StringComparer.OrdinalIgnoreCase) { "of", "the", "in", "at", "to", "and", "for", "on", "a" };

    public static Words Phrase(string? flag, bool reverse)
    {
        if (string.IsNullOrWhiteSpace(flag)) return new(reverse ? "Not: (no condition)" : "(no condition)", "raw", false);
        string name = flag;
        bool computed = ExpSuffix().IsMatch(name);
        if (computed) name = ExpSuffix().Replace(name, "");
        var parts = And().Split(name).Where(p => p.Length > 0).ToList();
        if (parts.Count == 0) return new(flag, "raw", computed);
        if (parts.Count == 1)
        {
            var (text, pattern) = Part(parts[0], reverse);
            return new(text, pattern, computed);
        }
        // several conditions at once: each said plainly; a reversed whole can only be "not all of them"
        var said = parts.Select(p => Part(p, false)).ToList();
        string joined = said[0].Text + string.Concat(said.Skip(1).Select(s => " and " + LowerFirst(s.Text)));
        return new(reverse ? "Not: " + joined : joined, said[0].Pattern, computed);
    }

    static (string Text, string Pattern) Part(string part, bool reverse)
    {
        var t = part.Split(['_', '.'], StringSplitOptions.RemoveEmptyEntries).ToList();
        if (t.Count == 0) return (part, "raw");

        if (t[0] == "HavePlayedEvent" && t.Count > 1) return ((reverse ? "Before the event " : "After the event ") + Say(t.Skip(1)), "event");
        if (t[0] == "HaveTalked" && t.Count > 1)
        {
            var rest = t.Skip(1).SkipWhile(x => x == "Special").ToList();
            if (rest.Count > 0) return ((reverse ? "Before talking: " : "After talking: ") + Say(rest), "talked");
        }
        if (t[0] == "IsGet" && t.Count > 1)
        {
            var rest = t.Skip(1).SkipWhile(x => x == "Item").ToList();
            if (rest.Count > 0) return ((reverse ? "Without " : "Has ") + Say(rest), "has");
        }

        int after = t.FindIndex(x => IsAfter().IsMatch(x));
        if (after >= 0)
        {
            var m = IsAfter().Match(t[after]);
            var subject = t.Take(after).ToList();
            var rest = t.Skip(after + 1).ToList();
            if (m.Groups[2].Length > 0) rest.Insert(0, m.Groups[2].Value);
            string word = (m.Groups[1].Success ? "just " : "") + (reverse ? "before" : "after");
            if (rest.Count > 0 && Step().Match(rest[0]) is { Success: true } sm)
            {
                string step = int.Parse(sm.Groups[1].Value).ToString();
                int used = 1;
                if (rest.Count > 1 && rest[1].All(char.IsDigit)) { step += "." + int.Parse(rest[1]); used = 2; }
                string tail = rest.Count > used ? ", " + LowerFirst(Say(rest.Skip(used))) : "";
                return (subject.Count > 0 ? $"{Upper(word)} {Say(subject)}, step {step}{tail}" : $"{Upper(word)} step {step}{tail}", "after-step");
            }
            if (rest.Count > 0)
                return (subject.Count > 0 ? $"{Say(subject)}: {word} {Say(rest)}" : $"{Upper(word)} {Say(rest)}", "after");
            if (subject.Count > 0) return ($"{Upper(word)} {Say(subject)}", "after");
        }

        int done = t.IndexOf("IsCompleted");
        if (done > 0)
        {
            string tail = done + 1 < t.Count ? ", " + LowerFirst(Say(t.Skip(done + 1))) : "";
            string subject = Say(t.Take(done));
            return (reverse ? $"Before {subject} is completed{tail}" : $"{subject} completed{tail}", "completed");
        }

        int appear = t.FindIndex(x => Appear().IsMatch(x));
        if (appear >= 0)
        {
            string who = Say([Appear().Match(t[appear]).Groups[1].Value]);
            var around = t.Take(appear).Concat(t.Skip(appear + 1)).ToList();
            string text = who + " appears" + (around.Count > 0 ? ": " + Say(around) : "");
            return (reverse ? "Unless " + text : text, "appears");
        }

        string words = Say(t);
        bool state = t.Any(x => x.Length > 2 && x.StartsWith("Is", StringComparison.Ordinal) && char.IsUpper(x[2]) || x.StartsWith("Have", StringComparison.Ordinal) || x.StartsWith("Has", StringComparison.Ordinal));
        return (reverse ? (state ? "Unless " : "Not: ") + words : words, state ? "state" : "words");
    }

    /// Name tokens as words: CamelCase split, a leading "Is" dropped, small words lower-cased after the first.
    static string Say(IEnumerable<string> tokens)
    {
        var words = new List<string>();
        foreach (var token in tokens)
        {
            string tk = token.Length > 2 && token.StartsWith("Is", StringComparison.Ordinal) && char.IsUpper(token[2]) ? token[2..] : token;
            words.AddRange(Text.CamelCase.Words(tk, Text.CamelBreaks.Acronyms | Text.CamelBreaks.LetterDigit | Text.CamelBreaks.DigitLetter));
        }
        var sb = new StringBuilder();
        for (int i = 0; i < words.Count; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(i > 0 && Small.Contains(words[i]) ? words[i].ToLowerInvariant() : words[i]);
        }
        return sb.ToString();
    }

    static string Upper(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    /// Lower-cases a leading connective only ("After …" joined after "and"); names keep their capitals.
    static string LowerFirst(string s)
    {
        foreach (var w in new[] { "After ", "Before ", "Just ", "Has ", "Without ", "Unless ", "Not: ", "Not " })
            if (s.StartsWith(w, StringComparison.Ordinal)) return char.ToLowerInvariant(s[0]) + s[1..];
        return s;
    }
}
