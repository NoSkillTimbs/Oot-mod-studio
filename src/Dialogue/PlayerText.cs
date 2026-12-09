using System.Text;
using System.Text.RegularExpressions;

namespace OotModStudio.Dialogue;

/// The pronouns a character takes in the text.
public enum Pronouns { He, She, They }

/// Which Link a line is about: the young one, the adult one, or either (the quest log, the credits, lines whose
/// flows don't say).
public enum PlayerEra { Any, Child, Adult }

/// One word of a line that refers to Link: the <see cref="Occurrence"/>-th (from 0) whole word <see cref="Word"/> in
/// the line's text (tags never count), and what it becomes for a girl: <see cref="Female"/> ("she", "gal", "ma'am"),
/// or the player's name where it holds '@' ("@" for "Link", "@'s" for "Link's").
public readonly record struct PlayerWord(string Word, int Occurrence, string Female)
{
    public bool IsName => Female.Contains('@');
}

/// A line of the game's text with words about Link: its message file member ("EventFlowMsg/X.msbt"), label, the
/// hash of the game's own text it was learned from (<see cref="PlayerText.Hash"/>: a line the game words differently
/// is left alone), the era it is spoken in, and the words.
public sealed record PlayerLine(string File, string Label, uint Hash, PlayerEra Era, IReadOnlyList<PlayerWord> Words)
{
    public string Reference => DialogueStore.Reference(File, Label);
}

/// The text pass of a player swap: the game's lines about Link, re-worded for the character the player now is.
///
/// Which words refer to Link is not guessed. It is the map in <see cref="PlayerTextMap"/>, learned from the
/// a hand-made mod (a hand-made edit of the game's English text for playing as Malon; see DIALOGUE-SWAP-NOTES.md
/// and <see cref="Learn"/>): every word it changed from Link's form to Malon's is a word about Link, by its place in
/// the line (the n-th "he" of that line); every word it left alone is not. So an NPC talking about someone else
/// keeps "he", and a word the map doesn't hold is never changed. Each line also carries the hash of the game text it
/// was learned from, so a line the game (or a game update) words differently is not touched.
///
/// For a character the change is: "Link" (and "Link's") becomes their name when they have one
/// (<see cref="PlayerPerson.Name"/>), and the gendered words take the female form when they are "she"
/// (<see cref="Pronouns.She"/>). "He" changes nothing gendered, and so does "they": the map holds no verb forms
/// ("he is" would need "they are"), so a they-character keeps the game's words rather than read wrongly.
public static partial class PlayerText
{
    /// The languages the pass rewrites: the map was learned from English text, and English needs no agreement past
    /// the word itself. Others (French, German, Spanish… gender adjectives and articles too) are left as they are.
    public static readonly IReadOnlyList<string> Languages = ["USen", "EUen"];

    /// A word of English text: letters, with apostrophe parts ("he's", "ma'am").
    static readonly Regex WordPattern = new(@"[A-Za-z]+(?:['’][A-Za-z]+)*", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// Link's gendered words and their female forms (lower case), as the reference changed them. Learning accepts a
    /// change only when it is one of these (or Link's name); the rest of what the reference changed is reported, not
    /// learned (<see cref="Learn"/>).
    public static readonly IReadOnlyDictionary<string, string[]> Gendered = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["he"] = ["she"], ["him"] = ["her"], ["his"] = ["her", "hers"], ["himself"] = ["herself"],
        ["he's"] = ["she's"], ["he'd"] = ["she'd"], ["he'll"] = ["she'll"],
        ["boy"] = ["girl"], ["boys"] = ["girls"], ["boy's"] = ["girl's"],
        ["son"] = ["daughter"], ["sonny"] = ["missy"],
        ["man"] = ["woman"], ["man's"] = ["woman's"],
        ["guy"] = ["gal", "girl"], ["guys"] = ["gals", "girls"], ["guy's"] = ["gal's", "girl's"],
        ["fella"] = ["gal", "lady"], ["fellow"] = ["gal", "lady"],
        ["mr"] = ["ms"], ["mister"] = ["miss"], ["sir"] = ["ma'am"],
        ["lad"] = ["lass"], ["laddie"] = ["lassie"],
        ["brother"] = ["sister"], ["brothers"] = ["sisters"], ["brotherhood"] = ["sisterhood"], ["bro"] = ["sis"],
        ["prince"] = ["princess"], ["husband"] = ["wife"],
    };

    /// The pronouns among <see cref="Gendered"/> (the rest are nouns and titles).
    public static readonly IReadOnlySet<string> PronounWords = new HashSet<string>(StringComparer.Ordinal) { "he", "him", "his", "himself", "he's", "he'd", "he'll" };

    // ------------------------------------------------------------------ words

    /// A piece of a line's markup as the pass reads it: a word of text, or anything else (spaces and punctuation, a
    /// tag, a page break), with where it is in the markup.
    public readonly record struct Piece(string Text, int Start, bool IsWord);

    /// The line's markup in pieces: words of its text, the text between them, and each tag whole (tags are never
    /// words, so "{anim:TalkPositive_00}" is one piece). Joined, the pieces are the markup.
    public static List<Piece> Pieces(string markup)
    {
        var res = new List<Piece>();
        foreach (var t in MarkupTokens.Read(markup))
        {
            string raw = t.Raw(markup);
            if (t.Kind != MarkupPiece.Text) { res.Add(new Piece(raw, t.Start, false)); continue; }
            int at = 0;
            foreach (Match m in WordPattern.Matches(raw))
            {
                if (m.Index > at) res.Add(new Piece(raw[at..m.Index], t.Start + at, false));
                res.Add(new Piece(m.Value, t.Start + m.Index, true));
                at = m.Index + m.Length;
            }
            if (at < raw.Length) res.Add(new Piece(raw[at..], t.Start + at, false));
        }
        return res;
    }

    /// FNV-1a over the line's bytes: which game text a map line was learned from.
    public static uint Hash(ReadOnlySpan<byte> bytes)
    {
        uint h = 2166136261;
        foreach (byte b in bytes) h = unchecked((h ^ b) * 16777619);
        return h;
    }

    // ------------------------------------------------------------------ rewriting

    /// The line's game markup re-worded for <paramref name="who"/>: each of the line's words about Link that changes
    /// for them. The same markup when nothing changes for them; null when a word of the map isn't in the markup
    /// (the text isn't the one the map was learned from: leave it alone).
    public static string? Rewrite(string gameMarkup, PlayerLine line, PlayerPerson who) => Rewrite(gameMarkup, Pieces(gameMarkup), line, who);

    /// <see cref="Rewrite(string, PlayerLine, PlayerPerson)"/> with the markup's pieces already read (the pass asks
    /// for several people's wording of one line: the pieces are read once, DLG-P2).
    public static string? Rewrite(string gameMarkup, List<Piece> pieces, PlayerLine line, PlayerPerson who)
    {
        var swaps = new List<(int Start, int Length, string Text)>();
        foreach (var w in line.Words)
        {
            int seen = -1;
            Piece? at = null;
            foreach (var p in pieces)
                if (p.IsWord && p.Text == w.Word && ++seen == w.Occurrence) { at = p; break; }
            if (at is not { } piece) return null;
            if (Replacement(w, who) is { } text && text != w.Word) swaps.Add((piece.Start, piece.Text.Length, text));
        }
        if (swaps.Count == 0) return gameMarkup;
        var sb = new StringBuilder(gameMarkup);
        foreach (var s in swaps.OrderByDescending(s => s.Start)) sb.Remove(s.Start, s.Length).Insert(s.Start, s.Text);
        return sb.ToString();
    }

    /// What a word about Link becomes for <paramref name="who"/>; null: it stays.
    public static string? Replacement(PlayerWord w, PlayerPerson who)
    {
        if (w.IsName)
        {
            if (who.Name is not { Length: > 0 } name) return null;
            bool shout = w.Word.Length > 1 && w.Word.All(c => !char.IsLetter(c) || char.IsUpper(c));
            return w.Female.Replace("@", shout ? name.ToUpperInvariant() : name);
        }
        return who.Pronouns == Pronouns.She ? w.Female : null;
    }

    /// The line's bytes re-worded for <paramref name="who"/> (see <see cref="Rewrite(string, PlayerLine, PlayerPerson)"/>);
    /// null when the bytes aren't the text the map line was learned from.
    public static byte[]? Rewrite(byte[] gameBytes, PlayerLine line, PlayerPerson who)
    {
        if (Hash(gameBytes) != line.Hash) return null;
        var markup = MsbtMarkup.ToMarkup(gameBytes);
        var res = Rewrite(markup, line, who);
        if (res == null) return null;
        return ReferenceEquals(res, markup) ? gameBytes : MsbtMarkup.FromMarkup(res);
    }

    // ------------------------------------------------------------------ the map

    static IReadOnlyList<PlayerLine>? _map;
    static Dictionary<string, List<PlayerLine>>? _byReference;

    /// The shipped map (<see cref="PlayerTextMap.Data"/>).
    public static IReadOnlyList<PlayerLine> Map => _map ??= Parse(PlayerTextMap.Data);

    /// The map's lines for a message file and label (one per game wording the map knows; usually one).
    public static IReadOnlyList<PlayerLine> For(string file, string label)
    {
        _byReference ??= Map.GroupBy(l => l.Reference, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        return _byReference.TryGetValue(DialogueStore.Reference(file, label), out var l) ? l : [];
    }

    /// Map text: one line per message line, "&lt;file&gt;:&lt;label&gt; &lt;hash&gt; &lt;era&gt; &lt;word&gt;#&lt;n&gt;&gt;&lt;female&gt; …"
    /// (era C, A or -; the file without ".msbt"). Lines starting with '#' are comments.
    public static List<PlayerLine> Parse(string text)
    {
        var res = new List<PlayerLine>();
        foreach (var raw in text.Split('\n'))
        {
            string l = raw.Trim();
            if (l.Length == 0 || l[0] == '#') continue;
            var f = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 4) throw new FormatException("Bad player text map line: " + l);
            int colon = f[0].LastIndexOf(':');
            var words = new List<PlayerWord>();
            for (int i = 3; i < f.Length; i++)
            {
                int hash = f[i].IndexOf('#'), arrow = f[i].IndexOf('>', hash + 1);
                if (hash <= 0 || arrow < 0) throw new FormatException("Bad player text map word: " + f[i]);
                words.Add(new PlayerWord(f[i][..hash], int.Parse(f[i][(hash + 1)..arrow], System.Globalization.CultureInfo.InvariantCulture), f[i][(arrow + 1)..]));
            }
            res.Add(new PlayerLine(DialogueStore.FileName(f[0][..colon]), f[0][(colon + 1)..], Convert.ToUInt32(f[1], 16),
                                   f[2] switch { "C" => PlayerEra.Child, "A" => PlayerEra.Adult, _ => PlayerEra.Any }, words));
        }
        return res;
    }

    public static string Format(IEnumerable<PlayerLine> lines)
    {
        var sb = new StringBuilder();
        foreach (var l in lines)
        {
            sb.Append(l.Reference).Append(' ').Append(l.Hash.ToString("X8")).Append(' ').Append(l.Era switch { PlayerEra.Child => "C", PlayerEra.Adult => "A", _ => "-" });
            foreach (var w in l.Words) sb.Append(' ').Append(w.Word).Append('#').Append(w.Occurrence).Append('>').Append(w.Female);
            sb.Append('\n');
        }
        return sb.ToString();
    }
}
