using System.Text.RegularExpressions;
using OotModStudio.Text;

namespace OotModStudio.Catalog;

/// One model a mod changes or adds, as the Mods tab's preview picker offers it.
/// <param name="RomfsPath">the model file (Model/&lt;project&gt;.&lt;fmdb&gt;.bfres.zs)</param>
/// <param name="Name">in words: "Young Link's body (Dampe)", "Dampé's Shovel as Master Sword", "Iron Boots"</param>
/// <param name="Age">the player's body of an age ("Child" / "Adult"), null for anything else</param>
public sealed record ModModelChoice(string RomfsPath, string Name, ModModelKind Kind, string? Age = null)
{
    public override string ToString() => Name;   // what the picker's dropdown shows
}

/// What a model of a mod is, in the order the picker lists them.
public enum ModModelKind { PlayerBody, Swap, Model }

/// Every model a mod changes or adds (the Mods tab's preview picker): the player's body first (child, then adult; a
/// swap's tunic variants after its plain body), then the swaps ("Dampé's Shovel as Master Sword"), then the rest, each
/// group by name. Read from the file names alone: listing a mod never opens a model.
public static partial class ModModelChoices
{
    /// The player swap's body: Model/&lt;project&gt;.Player_&lt;Name&gt;_&lt;Age&gt;[_Goron|_Zora].bfres.zs (Deployer's rule).
    [GeneratedRegex(@"^Model/(?<project>[^/.]+)\.Player_(?<name>[^./]+)_(?<age>Child|Adult)(?<tunic>_Goron|_Zora)?\.bfres\.zs$", RegexOptions.CultureInvariant)]
    private static partial Regex PlayerSwapModel();

    [GeneratedRegex(@"^Model/(?<project>[^/.]+)\.(?<fmdb>[^/.]+)\.bfres\.zs$", RegexOptions.CultureInvariant)]
    private static partial Regex ModelFile();

    /// The models among a mod's romfs files (mesh models only: no animation sets, skeletons or model lists).
    public static List<ModModelChoice> For(IEnumerable<string> romfsFiles)
    {
        var list = romfsFiles.Where(ModModels.IsMeshModel).Distinct(StringComparer.OrdinalIgnoreCase).Select(Of).ToList();
        // two models with one name (the same thing in two model projects): the file's own model name tells them apart
        foreach (var same in list.GroupBy(c => c.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).ToList())
            foreach (var c in same.ToList())
                list[list.IndexOf(c)] = c with { Name = NameRules.Qualified(c.Name, FmdbOf(c.RomfsPath)) };
        return [.. list.OrderBy(c => c.Kind)
                       .ThenBy(c => c.Kind == ModModelKind.PlayerBody ? (c.Age == "Child" ? 0 : 1) : 0)
                       .ThenBy(c => c.Kind == ModModelKind.PlayerBody && TunicOf(c.RomfsPath) != null ? 1 : 0)
                       .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                       .ThenBy(c => c.RomfsPath, StringComparer.Ordinal)];
    }

    /// The model a mod's preview starts on: the one picked for it before (this session), else the player's body (the
    /// age the mod was made for first, else the child's), else the model its actor pack points at
    /// (<paramref name="packModel"/>, <see cref="ModModels.MainModel"/>), else the first. -1 when there is none.
    public static int DefaultIndex(IReadOnlyList<ModModelChoice> choices, string? remembered = null, string? packModel = null, string? targetCharacter = null)
    {
        if (choices.Count == 0) return -1;
        int Find(string? path) => path == null ? -1 : choices.ToList().FindIndex(c => string.Equals(c.RomfsPath, path, StringComparison.OrdinalIgnoreCase));
        if (Find(remembered) is >= 0 and var r) return r;
        string? age = targetCharacter switch { "Player_Adult" => "Adult", "Player_Child" => "Child", _ => null };
        if (age != null && choices.ToList().FindIndex(c => c.Kind == ModModelKind.PlayerBody && c.Age == age) is >= 0 and var a) return a;
        if (choices[0].Kind == ModModelKind.PlayerBody) return 0;
        if (Find(packModel) is >= 0 and var p) return p;
        return 0;
    }

    /// True when the preview needs the actor packs read to choose its first model (no player body among them).
    public static bool NeedsPackModel(IReadOnlyList<ModModelChoice> choices) => choices.Count > 1 && choices[0].Kind != ModModelKind.PlayerBody;

    /// One model file in words.
    public static ModModelChoice Of(string romfsPath)
    {
        if (PlayerSwapModel().Match(romfsPath) is { Success: true } s)
        {
            string age = s.Groups["age"].Value;
            string source = s.Groups["project"].Value;
            string who = source.StartsWith("Player_", StringComparison.Ordinal) ? Player(source["Player_".Length..]) : WithoutEra(FriendlyNames.For(source));
            string? tunic = s.Groups["tunic"].Value switch { "_Goron" => "Goron Tunic", "_Zora" => "Zora Tunic", _ => null };
            return new(romfsPath, $"{Player(age)}'s body ({who}{(tunic != null ? ", " + tunic : "")})", ModModelKind.PlayerBody, age);
        }
        if (ModelFile().Match(romfsPath) is not { Success: true } m) return new(romfsPath, Path.GetFileName(romfsPath), ModModelKind.Model);
        string project = m.Groups["project"].Value, fmdb = m.Groups["fmdb"].Value;
        // Link's own body, replaced
        if (project == fmdb && project is "Player_Child" or "Player_Adult")
            return new(romfsPath, $"{Player(project["Player_".Length..])}'s body", ModModelKind.PlayerBody, project["Player_".Length..]);
        // a character or item swap: the target's pack shows Swap_<target> in the source's model project
        if (fmdb.StartsWith("Swap_", StringComparison.Ordinal) && fmdb.Length > "Swap_".Length)
            return new(romfsPath, $"{FriendlyNames.For(project)} as {Target(fmdb["Swap_".Length..])}", ModModelKind.Swap);
        if (project == fmdb) return new(romfsPath, FriendlyNames.For(project), ModModelKind.Model);
        // another model kept in a project ("Young Link" in Player_Child): named by itself, its project when that says more
        string own = FriendlyNames.For(fmdb), of = FriendlyNames.For(project);
        return new(romfsPath, own == of ? NameRules.Qualified(own, fmdb) : $"{of}: {own}", ModModelKind.Model);
    }

    static string Player(string age) => age == "Adult" ? "Adult Link" : "Young Link";

    /// "Young Malon" -> "Malon": the body's age is said already.
    static string WithoutEra(string name) =>
        name.StartsWith("Young ", StringComparison.Ordinal) ? name["Young ".Length..] : name.StartsWith("Adult ", StringComparison.Ordinal) ? name["Adult ".Length..] : name;

    /// What a swap shows its model as. A cutscene's or a pickup's copy of a weapon (Dm_Sword_Master, Item_Sword_Kokiri)
    /// is named as the weapon, with "(cutscene)" / "(item)".
    static string Target(string actor)
    {
        if (FriendlyNames.IsKnown(actor)) return FriendlyNames.For(actor);
        foreach (var (prefix, what) in new[] { ("Dm_", "cutscene"), ("Item_", "item") })
            if (actor.StartsWith(prefix, StringComparison.Ordinal) && actor[prefix.Length..] is var rest
                && (rest.StartsWith("Sword_", StringComparison.Ordinal) || rest.StartsWith("Shield_", StringComparison.Ordinal) || rest.StartsWith("Sheath_", StringComparison.Ordinal)))
                return NameRules.Qualified(FriendlyNames.For("Weapon_" + rest), what);
        return FriendlyNames.For(actor);
    }

    static string? TunicOf(string romfsPath) => PlayerSwapModel().Match(romfsPath) is { Success: true } s && s.Groups["tunic"].Success && s.Groups["tunic"].Length > 0 ? s.Groups["tunic"].Value : null;

    static string FmdbOf(string romfsPath) => ModelFile().Match(romfsPath) is { Success: true } m ? m.Groups["fmdb"].Value : Path.GetFileName(romfsPath);
}
