using System.Globalization;

namespace OotModStudio.Dialogue;

/// What a piece of dialogue markup is.
public enum MarkupPiece : byte
{
    /// Plain text (line breaks as '\n'; "\r\n" and a lone '\r' read as '\n').
    Text,
    /// "{{" or "}}": one literal brace.
    Brace,
    /// A tag: "{…}" with a closing brace and no other '{' before it.
    Tag,
    /// A '{' that no tag closes (none after it, or another '{' comes first). Shown as the brace it is; not written.
    Unclosed,
    /// A single '}' with no '{' before it. Shown as the brace it is; not written.
    StrayClose,
    /// The page-break character (<see cref="MsbtMarkup.PageBreak"/>) in the text.
    PageChar,
}

/// One piece of dialogue markup. <see cref="Start"/> and <see cref="Length"/> are where it is in the markup (its raw
/// form, braces included); <see cref="Text"/> is the literal text of a Text/Brace/Unclosed/StrayClose piece, or the
/// inside of a tag's braces, trimmed.
public readonly record struct MarkupToken(MarkupPiece Kind, int Start, int Length, string Text)
{
    /// A tag's name, lower case, before the first ':' or ' ' ("pause", "color", "/color", "tag", "page"); "colour"
    /// reads as "color". Empty for anything that is not a tag.
    public string Head => Kind == MarkupPiece.Tag ? MarkupTokens.Split(Text).Head : "";

    /// What follows a tag's name, trimmed ("1" of {pause:1}, "3.0 0F01" of {tag 3.0 0F01}).
    public string Arg => Kind == MarkupPiece.Tag ? MarkupTokens.Split(Text).Arg : "";

    /// A page break: {page} (with nothing after the name), or the page-break character.
    public bool IsPage => Kind == MarkupPiece.PageChar || (Kind == MarkupPiece.Tag && Head == "page" && Arg.Length == 0);

    /// The tag's argument as the writer reads a number: decimal, or hex after "0x", from 0 to 65535.
    public bool TryNumber(out int value) => MarkupTokens.TryNumber(Arg, out value);

    /// The piece as written in the markup.
    public string Raw(string markup) => markup.Substring(Start, Length);
}

/// The one reader of dialogue markup's braces and pages (see <see cref="MsbtMarkup"/> for the grammar). It is
/// lenient and never throws: the preview (<see cref="TextBox.TextRuns"/>), the "runs off the box" check and fitting
/// (<see cref="TextBox.TextFit"/>), the writer (<see cref="MsbtMarkup.FromMarkup"/>) and the Tags page all read
/// markup through it, so what is shown, what is measured and what is written agree on where every tag and page is.
/// The writer refuses the pieces the preview shows as plain braces (<see cref="MarkupPiece.Unclosed"/>,
/// <see cref="MarkupPiece.StrayClose"/>).
public static class MarkupTokens
{
    public static List<MarkupToken> Read(string? markup)
    {
        var res = new List<MarkupToken>();
        string s = markup ?? "";
        var text = new System.Text.StringBuilder();
        int textStart = 0;
        void Flush(int at)
        {
            if (text.Length > 0) res.Add(new MarkupToken(MarkupPiece.Text, textStart, at - textStart, text.ToString()));
            text.Clear();
        }
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '{' || c == '}' || c == MsbtMarkup.PageBreak)
            {
                Flush(i);
                if (c == MsbtMarkup.PageBreak) res.Add(new MarkupToken(MarkupPiece.PageChar, i, 1, ""));
                else if (i + 1 < s.Length && s[i + 1] == c) { res.Add(new MarkupToken(MarkupPiece.Brace, i, 2, c.ToString())); i++; }
                else if (c == '}') res.Add(new MarkupToken(MarkupPiece.StrayClose, i, 1, "}"));
                else
                {
                    int end = s.IndexOf('}', i + 1), open = s.IndexOf('{', i + 1);
                    if (end < 0 || (open >= 0 && open < end)) res.Add(new MarkupToken(MarkupPiece.Unclosed, i, 1, "{"));
                    else { res.Add(new MarkupToken(MarkupPiece.Tag, i, end + 1 - i, s[(i + 1)..end].Trim())); i = end; }
                }
                textStart = i + 1;
                continue;
            }
            if (text.Length == 0) textStart = i;
            if (c == '\r') { text.Append('\n'); if (i + 1 < s.Length && s[i + 1] == '\n') i++; continue; }
            text.Append(c);
        }
        Flush(s.Length);
        return res;
    }

    /// A tag's inside split into its name (lower case; "colour" read as "color") and what follows the first ':' or ' '.
    public static (string Head, string Arg) Split(string body)
    {
        string t = body.Trim();
        string head = t, arg = "";
        int sp = t.IndexOfAny([' ', ':']);
        if (sp >= 0) { head = t[..sp]; arg = t[(sp + 1)..].Trim(); }
        head = head.ToLowerInvariant();
        return (head switch { "colour" => "color", "/colour" => "/color", _ => head }, arg);
    }

    /// A number as tags write it: decimal, or hex after "0x", from 0 to 65535.
    public static bool TryNumber(string s, out int value)
    {
        value = 0;
        if (ushort.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var v)) { value = v; return true; }
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && ushort.TryParse(s.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out v)) { value = v; return true; }
        return false;
    }

    /// The markup cut at its page breaks: each page's markup, and the break that ends it as written ("" after the last).
    public static List<(string Page, string Break)> Pages(string markup)
    {
        var parts = new List<(string, string)>();
        int start = 0;
        foreach (var t in Read(markup))
        {
            if (!t.IsPage) continue;
            parts.Add((markup[start..t.Start], t.Raw(markup)));
            start = t.Start + t.Length;
        }
        parts.Add((markup[start..], ""));
        return parts;
    }
}
