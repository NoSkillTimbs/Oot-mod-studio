using System.Globalization;
using System.Text;

namespace OotModStudio.Text;

/// The house rules every list name follows, in every tab (Characters, Files, Voices, Audio). The four name tables
/// (Catalog/FriendlyNames, Gui/GameFileNames, Sound/VoiceNames, Sound/Audio/AudioCatalog) keep only their own words
/// (what "Hrl" or "WC" or "SwordAttack_S" means); how a name is cased, aged, sized and numbered is decided here, so
/// the same game id reads the same wherever it shows.
///
/// - Casing: a name is in Title Case ("Beard Man", "Weapon Swing", "Lens of Truth", "Kotake: Damage"): every word
///   starts with a capital except the small joining words inside it (a, an, and, of, the, to…); acronyms stay
///   ("NPC"); a hyphen starts a word ("Two-Handed"). Words in brackets are a qualifier, not part of the name, and
///   stay lower case ("(big)", "(child)", "(cutscene)") unless they are a name themselves ("(Dark Link)"). List
///   headings and kinds of file ("Sound effects", "Actor packs", "– model") are not names: they keep the app's
///   sentence case.
/// - Age: a character with a child-era and an adult-era model is "Young X" / "Adult X" (the Characters tab's form,
///   now everywhere: Files, Voices and Audio said "X (child)"). A place or a thing of an era takes it as a
///   qualifier: "Market (child)", "Kokiri Tunic (adult)".
/// - Sizes: in words, as a qualifier: the game's S / M / L / LL are "(small)", "(medium)", "(big)", "(very big)".
/// - Numbers: without leading zeros ("0070" -> "70"). A clip or take is "#n", its place from 1 in name order among
///   the clips of the same name in its bank (Voices) or group (Audio), so the two tabs agree and no two clips in a
///   group read the same (<see cref="Takes"/>).
public static class NameRules
{
    // ------------------------------------------------------------------ casing

    /// The joining words that stay lower case inside a name ("Lens of Truth", "Throwing a Deku Nut").
    static readonly HashSet<string> Small = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "as", "at", "but", "by", "for", "from", "in", "into", "nor", "of", "on", "onto", "or", "the", "to", "vs", "with",
    };

    /// Words written their own way, whatever their place ("amiibo").
    static readonly Dictionary<string, string> AsWritten = new(StringComparer.OrdinalIgnoreCase) { ["amiibo"] = "amiibo" };

    /// <paramref name="name"/> in Title Case: "beard man cough" -> "Beard Man Cough", "Lens Of Truth" -> "Lens of
    /// Truth", "Kotake: damage" -> "Kotake: Damage", "Sword slash (small)" -> "Sword Slash (small)". Brackets are
    /// left as they are (a qualifier); a word with a capital after its first letter ("NPC", "McX") is left as it is.
    public static string Title(string name)
    {
        if (name.Length == 0) return name;
        var sb = new StringBuilder(name.Length);
        int depth = 0;
        bool first = true;       // the first word of the name, or of a part after ": "
        int i = 0;
        while (i < name.Length)
        {
            char c = name[i];
            if (c == '(') { depth++; sb.Append(c); i++; continue; }
            if (c == ')') { depth = Math.Max(0, depth - 1); sb.Append(c); i++; continue; }
            if (c == ':') { first = true; sb.Append(c); i++; continue; }
            if (!char.IsLetter(c)) { sb.Append(c); i++; continue; }
            int end = i;
            while (end < name.Length && (char.IsLetterOrDigit(name[end]) || name[end] is '\'' or '’')) end++;
            string w = name[i..end];
            bool lead = first || (i > 0 && name[i - 1] == '-');
            sb.Append(depth > 0 ? w : Word(w, lead));
            first = false;
            i = end;
        }
        return sb.ToString();
    }

    /// One word of a name. <paramref name="lead"/>: it starts the name, a part after ": ", or follows a hyphen.
    static string Word(string w, bool lead)
    {
        if (AsWritten.TryGetValue(w, out var own)) return own;
        // a capital after the first letter: an acronym or a name written its own way ("NPC", "DLC", "McX")
        for (int k = 1; k < w.Length; k++) if (char.IsUpper(w[k])) return w;
        // a joining word inside the name; a lone "A" stays a capital ("Treasure Box A" is a letter, not "a")
        if (!lead && Small.Contains(w) && !(w == "A")) return w.ToLowerInvariant();
        return char.IsLower(w[0]) ? char.ToUpperInvariant(w[0]) + w[1..] : w;
    }

    // ------------------------------------------------------------------ age

    /// A character's name with its era, the Characters tab's form: "Young Malon", "Adult Zelda". <paramref name="age"/>
    /// is the game's word ("Child", "Adult", also "Young" and "Old"); null or "" gives the name alone. A name that
    /// already says its age is left as it is.
    public static string Character(string name, string? age)
    {
        string? word = AgeWord(age);
        if (word == null) return name;
        if (name.StartsWith(word + " ", StringComparison.OrdinalIgnoreCase) || name.Contains($"({word.ToLowerInvariant()})", StringComparison.Ordinal)) return name;
        return $"{word} {name}";
    }

    /// "Child" -> "Young", "Adult" -> "Adult", "Young" -> "Young", "Old" -> "Old"; anything else null.
    public static string? AgeWord(string? age) => age?.ToLowerInvariant() switch
    {
        "child" or "young" => "Young",
        "adult" => "Adult",
        "old" => "Old",
        _ => null,
    };

    /// A place or thing of an era, the era as a qualifier: "Market (child)", "Kokiri Tunic (adult)".
    public static string Era(string name, string? age)
    {
        string? word = age?.ToLowerInvariant() switch { "child" or "young" => "child", "adult" => "adult", _ => null };
        return word == null ? name : Qualified(name, word);
    }

    // ------------------------------------------------------------------ qualifiers and sizes

    /// "Surprise" + "big" -> "Surprise (big)"; a name that already ends in a qualifier gets this one inside it:
    /// "Talk (happy)" + "small" -> "Talk (happy, small)".
    public static string Qualified(string name, string? qualifier)
    {
        if (string.IsNullOrEmpty(qualifier)) return name;
        return name.EndsWith(')') && name.Contains(" (", StringComparison.Ordinal) ? $"{name[..^1]}, {qualifier})" : $"{name} ({qualifier})";
    }

    /// The game's size letters in words: "S" -> "small", "M" -> "medium", "L" -> "big", "LL" -> "very big"; the
    /// words themselves ("Small", "Large") lower case. Null for anything else.
    public static string? Size(string letters) => letters switch
    {
        "S" => "small", "M" => "medium", "L" => "big", "LL" => "very big",
        "Small" or "small" => "small", "Medium" or "medium" => "medium", "Large" or "large" => "large", "Big" or "big" => "big",
        _ => null,
    };

    // ------------------------------------------------------------------ numbers

    /// Digits without their leading zeros: "0070" -> "70", "000" -> "0". Anything else as it is.
    public static string Number(string digits)
    {
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit)) return digits;
        string n = digits.TrimStart('0');
        return n.Length > 0 ? n : "0";
    }

    /// A take: "Angry" + 2 -> "Angry #2"; 0 or less gives the name alone.
    public static string Take(string name, int number) => number > 0 ? $"{name} #{number.ToString(CultureInfo.InvariantCulture)}" : name;

    /// The take numbers of a list of clips: each clip's place, from 1, in ordinal name order among the clips of the
    /// same <paramref name="kind"/> (the name they show). The Voices list and the Audio list both number this way, so
    /// a clip has the same number in both and no two clips of a kind share one.
    public static Dictionary<string, int> Takes<T>(IEnumerable<T> clips, Func<T, string> cue, Func<T, string> kind)
    {
        var res = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var g in clips.GroupBy(kind, StringComparer.Ordinal))
        {
            int n = 0;
            foreach (var c in g.Select(cue).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) res[c] = ++n;
        }
        return res;
    }

    // ------------------------------------------------------------------ words

    /// The short forms the game writes everywhere, said in full (each table adds its own on top).
    static readonly Dictionary<string, string> Common = new(StringComparer.Ordinal)
    {
        ["Hrl"] = "Hyrule", ["Hylia"] = "Hylian", ["Npc"] = "NPC", ["NPC"] = "NPC", ["Dampe"] = "Dampé",
    };

    /// A word in the shared vocabulary ("Hrl" -> "Hyrule"), or null.
    public static string? CommonWord(string word) => Common.TryGetValue(word, out var w) ? w : null;

    /// The game's name split into words, the house way: underscores and CamelCase break words (a part under three
    /// letters, or three capitals, stays whole: "NPC", "WU"), <paramref name="vocabulary"/> and then the shared
    /// words say short forms in full (a whole part first, then each word), digits lose their leading zeros, and the
    /// result is in Title Case: "BeardMan_Cough" -> "Beard Man Cough", "HrlField_0070" -> "Hyrule Field 70".
    public static string Words(string name, IReadOnlyDictionary<string, string>? vocabulary = null, char[]? separators = null)
    {
        var words = new List<string>();
        foreach (var part in name.Split(separators ?? ['_'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (Lookup(part, vocabulary) is { } whole) { words.Add(whole); continue; }
            if (part.All(char.IsAsciiDigit)) { words.Add(Number(part)); continue; }
            if (part.Length < 3 || (part.Length <= 3 && part.All(char.IsAsciiLetterUpper))) { words.Add(part); continue; }
            foreach (var w in CamelCase.Words(part, CamelBreaks.Acronyms | CamelBreaks.LetterDigit))
                words.Add(Lookup(w, vocabulary) ?? (w.All(char.IsAsciiDigit) ? Number(w) : w));
        }
        return Title(string.Join(" ", words));
    }

    static string? Lookup(string w, IReadOnlyDictionary<string, string>? vocabulary) =>
        vocabulary != null && vocabulary.TryGetValue(w, out var v) ? v : CommonWord(w);
}
