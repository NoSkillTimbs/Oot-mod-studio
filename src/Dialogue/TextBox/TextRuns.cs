using System.Text;

namespace OotModStudio.Dialogue.TextBox;

/// A stretch of text in one colour and size, or a pause (empty text, <see cref="Pause"/> ≥ 0).
/// Color: the {color:N} number, -1 = the box's own colour. Size: percent. Pause: -1 none, 0 short, 1 medium, 2 long.
public readonly record struct TextRun(string Text, int Color = -1, int Size = 100, int Pause = -1)
{
    public bool IsPause => Pause >= 0;
}

/// One page of a message: what the box shows until the player presses a button.
public sealed class TextPage
{
    public IReadOnlyList<TextRun> Runs { get; }
    /// Characters that are typed out (line breaks count: the game types them too, instantly here).
    public int Length { get; }
    public string PlainText { get; }
    /// True when part of the page is written in the Mask of Truth voice ({color:1}).
    public bool TruthVoice { get; }

    public TextPage(IReadOnlyList<TextRun> runs)
    {
        Runs = runs;
        var sb = new StringBuilder();
        foreach (var r in runs) { sb.Append(r.Text); if (r.Color == 1 && r.Text.Length > 0) TruthVoice = true; }
        PlainText = sb.ToString();
        Length = PlainText.Length;
    }

    /// Seconds the whole page takes to type out.
    public float Duration(float lettersPerSecond)
    {
        float t = 0;
        foreach (var r in Runs) t += r.IsPause ? TextBoxApprox.PauseSeconds(r.Pause) : Visible(r.Text, r.Text.Length) / lettersPerSecond;
        return t;
    }

    /// How many characters are out after <paramref name="seconds"/>.
    public int RevealedAt(float seconds, float lettersPerSecond)
    {
        float t = 0; int n = 0;
        foreach (var r in Runs)
        {
            if (r.IsPause)
            {
                t += TextBoxApprox.PauseSeconds(r.Pause);
                if (t > seconds) return n;
                continue;
            }
            foreach (char c in r.Text)
            {
                if (!char.IsWhiteSpace(c)) { t += 1f / lettersPerSecond; if (t > seconds) return n; }
                n++;
            }
        }
        return n;
    }

    static int Visible(string s, int take)
    {
        int v = 0;
        for (int i = 0; i < take; i++) if (!char.IsWhiteSpace(s[i])) v++;
        return v;
    }
}

/// Reads the dialogue editor's markup (see <see cref="MsbtMarkup"/>) into pages of runs. It never throws: this
/// runs on every keystroke, so a half-typed tag is shown as the text it is.
public static class TextRuns
{
    public static List<TextPage> Parse(string? markup)
    {
        var pages = new List<TextPage>();
        var runs = new List<TextRun>();
        var text = new StringBuilder();
        int color = -1, size = 100;
        void Flush() { if (text.Length > 0) { runs.Add(new TextRun(text.ToString(), color, size)); text.Clear(); } }
        void EndPage() { Flush(); pages.Add(new TextPage(runs.ToArray())); runs.Clear(); color = -1; size = 100; }

        foreach (var t in MarkupTokens.Read(markup))
        {
            if (t.IsPage) { EndPage(); continue; }
            if (t.Kind != MarkupPiece.Tag) { text.Append(t.Text); continue; }      // text, a doubled brace, or a brace no tag closes (yet)
            switch (t.Head)
            {
                case "/color" when t.Arg.Length == 0: Flush(); color = -1; break;
                case "pause" when t.Arg.Length == 0: Flush(); runs.Add(new TextRun("", color, size, 0)); break;
                case "pause" when t.TryNumber(out int p): Flush(); runs.Add(new TextRun("", color, size, Math.Clamp(p, 0, 2))); break;
                case "color" when t.TryNumber(out int col): Flush(); color = col == 0xFFFF ? -1 : col; break;
                case "size" when t.TryNumber(out int sz): Flush(); size = Math.Clamp(sz, 10, 400); break;
                // {anim:…}, {tag …}, {/tag …}, {bytes …}, and what the writer refuses: not drawn
            }
        }
        EndPage();
        return pages;
    }
}
