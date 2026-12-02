using System.Text.RegularExpressions;

namespace OotModStudio.Dialogue;

/// The reaction a line is said with: the <c>{anim:Name}</c> tag (MSBT group 4 type 0) the game puts near the start of
/// a line, before its text. About a third of the game's lines have one (6,792 of 21,138 in USen); 505 names are used,
/// most often SurpriseM, LaughS, QuestionNormal, Think, Greeting, Sad, Happy. Malon's "A visitor? How unexpected!" is
/// said with TalkPositive_00. What a name plays for a character is decided by the game, not by the line; the names are
/// not the character's sequence names (TalkPositive_00 is none of Malon's), so the table that maps them is not known.
public static partial class Reactions
{
    [GeneratedRegex(@"(?<!\{)\{anim:([^}]*)\}")] private static partial Regex Anim();
    [GeneratedRegex(@"^(\{tag [^}]*\})*")] private static partial Regex LeadingTags();

    /// The line's reaction (its first {anim:…}); null when it has none.
    public static string? Of(string markup) => Anim().Match(markup) is { Success: true } m ? m.Groups[1].Value : null;

    /// The line with its first reaction changed to <paramref name="name"/>, or removed (null). A line without one gets
    /// it after the tags it starts with, before its text, where the game puts it.
    public static string Set(string markup, string? name)
    {
        var m = Anim().Match(markup);
        if (m.Success) return name == null ? markup.Remove(m.Index, m.Length) : markup[..m.Index] + Token(name) + markup[(m.Index + m.Length)..];
        if (name == null) return markup;
        int at = LeadingTags().Match(markup).Length;
        return markup[..at] + Token(name) + markup[at..];
    }

    static string Token(string name) => "{anim:" + name + "}";

    /// A reaction the game uses: how many of the character's lines (<see cref="Here"/>) and of all lines use it.
    public sealed record Choice(string Name, int Here, int All);

    /// Every reaction used in <paramref name="all"/>, those in <paramref name="mine"/> first (most used first), then the
    /// others (most used first).
    public static List<Choice> Ranked(IEnumerable<DialogueLine> all, IEnumerable<DialogueLine> mine)
    {
        static Dictionary<string, int> Count(IEnumerable<DialogueLine> lines)
        {
            var d = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var l in lines)
                foreach (Match m in Anim().Matches(l.Markup)) d[m.Groups[1].Value] = d.GetValueOrDefault(m.Groups[1].Value) + 1;
            return d;
        }
        var every = Count(all);
        var here = Count(mine);
        foreach (var (k, v) in here) every[k] = Math.Max(every.GetValueOrDefault(k), v);
        return every.Select(kv => new Choice(kv.Key, here.GetValueOrDefault(kv.Key), kv.Value))
            .OrderByDescending(c => c.Here > 0).ThenByDescending(c => c.Here).ThenByDescending(c => c.All).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
    }
}
