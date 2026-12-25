using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace OotModStudio.Gui;

// Buttons read short (one word where one will do) and say what they do on hover. The code keeps the full English text,
// which Loc.En gives back; only what the button shows changes, in every language. The words are in LocData.Buttons.cs.
public static partial class Loc
{
    static readonly Lazy<(Regex Rx, string Full)[]> ButtonPatterns = new(() => LocData.Buttons.Keys.Where(k => k.Contains('{'))
        .Select(k => (new Regex("^" + string.Join("(.*?)", Regex.Split(k, @"\{\d+\}").Select(Regex.Escape)) + "$"), k)).ToArray());

    /// The short label (in the current language) and the English description of the button with this full text.
    internal static (string Label, string Help)? ButtonFor(string english)
    {
        string[] holes = [];
        if (!LocData.Buttons.TryGetValue(english, out var b))
        {
            foreach (var (rx, full) in ButtonPatterns.Value)
                if (rx.Match(english) is { Success: true } m) { b = LocData.Buttons[full]; holes = [.. m.Groups.Cast<Group>().Skip(1).Select(g => g.Value)]; break; }
            if (b.Short == null) return null;
        }
        string label = Current == "en" ? b.Short : LocData.ButtonWords.TryGetValue(b.Short, out var row) && row[Column].Length > 0 ? row[Column] : T(b.Short);
        for (int i = 0; i < holes.Length; i++) label = label.Replace("{" + i + "}", T(holes[i]));
        return (label, b.Help);
    }

    /// A shortened button gives the room back, without going under the usual button size.
    static void Shrinks(Button b)
    {
        if (!b.AutoSize || b.AutoSizeMode != AutoSizeMode.GrowOnly) return;
        b.MinimumSize = new Size(Math.Max(b.MinimumSize.Width, Math.Min(b.Width, 75)), Math.Max(b.MinimumSize.Height, b.Height));
        b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
    }

    // ---- hover descriptions ----
    static readonly ConditionalWeakTable<Control, string> _helped = new();

    /// Gives a button its description, unless the window gave it a hover text of its own.
    static void Help(Control c)
    {
        var tips = Ui.Tips;
        string mine = _helped.TryGetValue(c, out var had) ? had : "";
        string now = tips.GetToolTip(c) ?? "";
        bool ours = now.Length == 0 || now == T(mine) || now == mine;
        if (!ours || OwnedToolTip.AnotherHas(c, tips)) { if (ours && now.Length > 0) tips.SetToolTip(c, null); return; }
        if (ButtonFor(En(c)) is not { } b) return;
        _helped.AddOrUpdate(c, b.Help);
        if (now != T(b.Help)) tips.SetToolTip(c, b.Help);
    }

    [GeneratedRegex("[“\"]([^“”\"]{2,60})[”\"]")] private static partial Regex Quoted();
    [GeneratedRegex("[“\"„「『«]([^“”\"„「」『』«»]{2,60})[”\"“」』»]")] private static partial Regex QuotedAny();

    /// A text that names a button in quotes says the word the button shows.
    /// <param name="shown">the text in the current language: its quotes stand in the same order as the English ones</param>
    static string QuotedButtons(string english, string shown)
    {
        if (english.AsSpan().IndexOfAny('"', '“') < 0) return shown;
        var labels = Quoted().Matches(english).Select(m => LocData.Buttons.ContainsKey(m.Groups[1].Value) ? ButtonFor(m.Groups[1].Value)?.Label : null).ToList();
        if (labels.All(l => l == null) || QuotedAny().Count(shown) != labels.Count) return shown;
        int at = 0;
        return QuotedAny().Replace(shown, m => labels[at++] is { } label ? m.Value[..1] + label + m.Value[^1..] : m.Value);
    }

    /// The guide names buttons in bold: it uses the words they show.
    internal static string ButtonNames(string text) => Regex.Replace(text, @"\*\*(.+?)\*\*", m =>
    {
        string name = m.Groups[1].Value;
        foreach (var full in LocData.Buttons.Keys)
            if (!full.Contains('{') && (full == name || T(full) == name)) return "**" + ButtonFor(full)!.Value.Label + "**";
        return m.Value;
    });
}
