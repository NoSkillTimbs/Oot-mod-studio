namespace OotModStudio.Gui.Guide;

/// The guide's text: words with **bold** runs and "• " lines, broken to a width and drawn.
public sealed class GuideText
{
    readonly record struct Word(string Text, bool Bold, Point At);
    readonly List<Word> _words = [];
    readonly Font _font, _bold;
    public int Height { get; }

    /// Breaks <paramref name="text"/> to <paramref name="width"/> (fonts in pixels). Bold stays with the punctuation after it.
    public GuideText(string text, Font font, Font bold, int width)
    {
        (_font, _bold) = (font, bold);
        int line = (int)Math.Round(font.Size * 1.4), space = Measure("a b", font) - Measure("ab", font), y = 0;
        foreach (var para in text.Split('\n'))
        {
            bool bullet = para.StartsWith("• ", StringComparison.Ordinal);
            int left = 0;
            if (bullet)
            {
                if (y > 0) y += line / 8;
                left = Measure("• ", font) + space;
                _words.Add(new("•", false, new Point(0, y)));
            }
            int x = left;
            bool on = false;
            foreach (var (word, gap) in Words(bullet ? para[2..] : para))
            {
                // a word is one or more parts, bold and not, kept together
                var parts = new List<(string Text, bool Bold, int Width)>();
                string[] split = word.Split("**");
                for (int i = 0; i < split.Length; i++)
                {
                    if (i > 0) on = !on;
                    if (split[i].Length > 0) parts.Add((split[i], on, Measure(split[i], on ? bold : font)));
                }
                int w = parts.Sum(p => p.Width);
                if (x > left && x + w > width) { x = left; y += line; }
                foreach (var p in parts) { _words.Add(new(p.Text, p.Bold, new Point(x, y))); x += p.Width; }
                if (gap) x += space;
            }
            y += line;
        }
        Height = y;
    }

    /// The pieces a line may break between, and whether a space follows. Chinese and Japanese are written without
    /// spaces, so there a line may break before any character except a closing mark.
    static IEnumerable<(string Word, bool Gap)> Words(string para)
    {
        static bool Wide(char c) => c is >= '\u2E80' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFF60';
        const string closing = "、。，．：；！？）」』】》〉’”…*", opening = "（「『【《〈“";
        foreach (var word in para.Split(' '))
        {
            int start = 0;
            for (int i = 1; i < word.Length; i++)
                if ((Wide(word[i]) || Wide(word[i - 1])) && closing.IndexOf(word[i]) < 0 && opening.IndexOf(word[i - 1]) < 0)
                {
                    yield return (word[start..i], false);
                    start = i;
                }
            yield return (word[start..], true);
        }
    }

    // the whole text is translated before it gets here: single words must not be translated again
    static readonly TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
    static int Measure(string s, Font f) => System.Windows.Forms.TextRenderer.MeasureText(s, f, Size.Empty, Flags).Width;

    public void Draw(Graphics g, Point at, Color ink)
    {
        foreach (var w in _words) System.Windows.Forms.TextRenderer.DrawText(g, w.Text, w.Bold ? _bold : _font, new Point(at.X + w.At.X, at.Y + w.At.Y), ink, Flags);
    }

    /// The text without its marks (screen readers).
    public static string Plain(string text) => text.Replace("**", "").Replace("• ", "");
}
