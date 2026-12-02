using System.Text.RegularExpressions;

namespace OotModStudio.Gui;

/// Parts of a model as the Parts lists show them: one mesh name with its material splits folded in. The game (and
/// the importer) splits an object with several materials into "Body", "Body_1", "Body_2"…; those are one part.
public static partial class PartGroups
{
    [GeneratedRegex(@"_\d+$")] private static partial Regex Split();

    /// The part a mesh belongs to: its name without a trailing "_&lt;number&gt;" when a mesh of that shorter name exists
    /// among <paramref name="all"/>, else its own name ("Sword_2" stays a part when there is no "Sword").
    public static string PartOf(string mesh, ISet<string> all)
    {
        string b = Split().Replace(mesh, "");
        return b != mesh && all.Contains(b) ? b : mesh;
    }

    /// Folds mesh names into parts, in order of first appearance; each part lists its meshes once.
    public static List<(string Part, List<string> Meshes)> Fold(IEnumerable<string> names)
    {
        var list = names as IReadOnlyList<string> ?? names.ToList();
        var all = new HashSet<string>(list, StringComparer.Ordinal);
        var groups = new List<(string Part, List<string> Meshes)>();
        var at = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var n in list)
        {
            string part = PartOf(n, all);
            if (!at.TryGetValue(part, out int gi)) { at[part] = groups.Count; groups.Add((part, [n])); }
            else if (!groups[gi].Meshes.Contains(n)) groups[gi].Meshes.Add(n);
        }
        return groups;
    }

    /// The part names only (for lists that tick whole parts).
    public static List<string> Parts(IEnumerable<string> names) => Fold(names).Select(g => g.Part).ToList();
}
