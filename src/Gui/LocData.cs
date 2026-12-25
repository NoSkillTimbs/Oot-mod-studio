namespace OotModStudio.Gui;

/// The translations (Loc.cs): the English text, then its translation in each language after English, in the order of
/// Loc.Languages: ja, fr, de, es, it, ko, zh-Hans, zh-Hant. An empty entry stays English.
static partial class LocData
{
    internal static readonly Dictionary<string, string[]> Table = Build();
    static Dictionary<string, string[]> Build()
    {
        var t = new Dictionary<string, string[]>(StringComparer.Ordinal);
        Add(t);
        AddGuide(t);
        AddMore(t);
        AddButtons(t);
        return t;
    }
    static partial void Add(Dictionary<string, string[]> t);
    static partial void AddGuide(Dictionary<string, string[]> t);
    static partial void AddMore(Dictionary<string, string[]> t);
    static partial void AddButtons(Dictionary<string, string[]> t);
}
