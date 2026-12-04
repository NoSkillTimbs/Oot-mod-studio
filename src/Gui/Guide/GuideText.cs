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
            foreach (var word in (bullet ? para[2..] : para).Split(' '))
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
                x += space;
            }
            y += line;
        }
        Height = y;
    }

    static readonly TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
    static int Measure(string s, Font f) => TextRenderer.MeasureText(s, f, Size.Empty, Flags).Width;

    public void Draw(Graphics g, Point at, Color ink)
    {
        foreach (var w in _words) TextRenderer.DrawText(g, w.Text, w.Bold ? _bold : _font, new Point(at.X + w.At.X, at.Y + w.At.Y), ink, Flags);
    }

    /// The text without its marks (screen readers).
    public static string Plain(string text) => text.Replace("**", "").Replace("• ", "");
}
