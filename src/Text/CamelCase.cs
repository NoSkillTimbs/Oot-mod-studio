using System.Text;

namespace OotModStudio.Text;

/// Where else, besides lower-to-upper ("lonLon" -> "lon Lon"), a CamelCase name breaks into words.
[Flags]
public enum CamelBreaks
{
    /// Only between a lower-case letter and a capital: "LonLonRanch" -> "Lon Lon Ranch", "NPCName" stays.
    LowerUpper = 0,
    /// Also before the last capital of a run followed by a lower-case letter: "NPCName" -> "NPC Name".
    Acronyms = 1,
    /// Also between a letter and a digit: "Step2" -> "Step 2".
    LetterDigit = 2,
    /// Also between a digit and a letter: "2ndFloor" -> "2 nd Floor".
    DigitLetter = 4,
    /// Also between a digit and a capital (a narrower <see cref="DigitLetter"/>): "Area3Room" -> "Area3 Room".
    DigitUpper = 8,
}

/// Splits CamelCase names into words, the one implementation every label uses. Letters and digits are ASCII
/// (the game's names are). The callers' rules, as they have always been:
/// character/scene names <see cref="CamelBreaks.Acronyms"/>; condition flags Acronyms|LetterDigit|DigitLetter;
/// dialogue file names Acronyms|DigitUpper; catalog words Acronyms|LetterDigit (names under 3 letters kept);
/// animal kinds <see cref="CamelBreaks.LowerUpper"/>.
public static class CamelCase
{
    static bool Lower(char c) => c is >= 'a' and <= 'z';
    static bool Upper(char c) => c is >= 'A' and <= 'Z';
    static bool Digit(char c) => c is >= '0' and <= '9';
    static bool Letter(char c) => Lower(c) || Upper(c);

    /// True when a word starts at <paramref name="i"/> (0 &lt; i &lt; s.Length).
    public static bool BreaksAt(string s, int i, CamelBreaks rule)
    {
        char a = s[i - 1], b = s[i];
        if (Lower(a) && Upper(b)) return true;
        if ((rule & CamelBreaks.Acronyms) != 0 && Upper(a) && Upper(b) && i + 1 < s.Length && Lower(s[i + 1])) return true;
        if ((rule & CamelBreaks.LetterDigit) != 0 && Letter(a) && Digit(b)) return true;
        if ((rule & CamelBreaks.DigitLetter) != 0 && Digit(a) && Letter(b)) return true;
        if ((rule & CamelBreaks.DigitUpper) != 0 && Digit(a) && Upper(b)) return true;
        return false;
    }

    /// The name with a space where each word starts: "LonLonRanch" -> "Lon Lon Ranch".
    public static string Spaced(string s, CamelBreaks rule = CamelBreaks.Acronyms)
    {
        var sb = new StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && BreaksAt(s, i, rule)) sb.Append(' ');
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    /// The words of a name: "IsAfterStep2" -> "Is", "After", "Step", "2" (with LetterDigit).
    public static List<string> Words(string s, CamelBreaks rule = CamelBreaks.Acronyms)
    {
        var res = new List<string>();
        int start = 0;
        for (int i = 1; i < s.Length; i++)
            if (BreaksAt(s, i, rule)) { res.Add(s[start..i]); start = i; }
        if (s.Length > 0) res.Add(s[start..]);
        return res;
    }
}
