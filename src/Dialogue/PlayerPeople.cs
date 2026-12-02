namespace OotModStudio.Dialogue;

/// Who the player is, for the text: the name that takes Link's place (null: the text keeps "Link") and pronouns.
public sealed record PlayerPerson(string? Name, Pronouns Pronouns)
{
    /// Link himself: the game's text as it is.
    public static readonly PlayerPerson Link = new("Link", Pronouns.He);

    /// "she", "he", "they".
    public string Subject => Pronouns switch { Pronouns.She => "she", Pronouns.He => "he", _ => "they" };
    /// "her", "his", "their".
    public string Possessive => Pronouns switch { Pronouns.She => "her", Pronouns.He => "his", _ => "their" };
    public bool IsLink => Name == "Link" && Pronouns == Pronouns.He;
}

/// Each character's pronouns and the name the text calls them, for the player text pass (<see cref="PlayerText"/>).
///
/// The name: a character in <see cref="Named"/> is called by the game's own name plate for it (ActorMsg/Npc
/// "&lt;actor&gt;_Name", "Malon"), else by the table's name; a character not in the table has no name of their own
/// for this (the shopkeepers, "Cucco Lady", villagers): the text keeps "Link". The pronouns: the table's, else the
/// model's class code (the game's model names say W/M: Npc_Hylia_WC_Malon_Child is a girl, …_MU_… a man), else
/// they/them, which changes nothing gendered (<see cref="PlayerText"/>). Better to change nothing than to change
/// wrongly.
public static class PlayerPeople
{
    /// The named characters (by their base name, see <see cref="BaseName"/>) and their pronouns. Kept small: only
    /// characters with a name of their own, the way the game's text uses it.
    public static readonly IReadOnlyDictionary<string, Pronouns> Named = new Dictionary<string, Pronouns>(StringComparer.OrdinalIgnoreCase)
    {
        ["Link"] = Pronouns.He,
        // she
        ["Malon"] = Pronouns.She, ["Saria"] = Pronouns.She, ["Zelda"] = Pronouns.She, ["Ruto"] = Pronouns.She,
        ["Impa"] = Pronouns.She, ["Nabooru"] = Pronouns.She, ["Fado"] = Pronouns.She, ["Anju"] = Pronouns.She,
        ["Koume"] = Pronouns.She, ["Kotake"] = Pronouns.She, ["Twinrova"] = Pronouns.She,
        // he
        ["Mido"] = Pronouns.He, ["Darunia"] = Pronouns.He, ["Talon"] = Pronouns.He, ["Ingo"] = Pronouns.He,
        ["Rauru"] = Pronouns.He, ["Ganondorf"] = Pronouns.He, ["Dampe"] = Pronouns.He, ["Dampé"] = Pronouns.He,
        ["Biggoron"] = Pronouns.He, ["Medigoron"] = Pronouns.He, ["King Zora"] = Pronouns.He, ["Kaepora Gaebora"] = Pronouns.He,
        ["Pierre"] = Pronouns.He, ["Bonooru"] = Pronouns.He, ["Sheik"] = Pronouns.He, ["Skull Kid"] = Pronouns.He,
        ["Ichiro"] = Pronouns.He, ["Jiro"] = Pronouns.He, ["Saburo"] = Pronouns.He, ["Shiro"] = Pronouns.He,
    };

    /// Words of an actor id that are not the character's name.
    static readonly HashSet<string> NotName = new(StringComparer.OrdinalIgnoreCase)
    {
        "Npc", "Dm", "Hylia", "Kokiri", "Goron", "Zora", "Gerudo", "Sheikah", "Child", "Adult", "Young", "Scalable", "Shop", "Demo", "Op",
        "Player", "Enemy", "DungeonBoss", "MiddleBoss",
    };

    /// The character's name from an actor id: "Npc_Hylia_Malon_Child" -> "Malon", "Npc_Zora_Ruto_Child_001" -> "Ruto",
    /// "Npc_Zora_KingZora_child" -> "King Zora", "Npc_Hylia_020_Shop_Child" -> "" (no name). Model class codes
    /// (WC, MU, GEU…) and numbers are left out.
    public static string BaseName(string actor)
    {
        var parts = actor.Split('_', StringSplitOptions.RemoveEmptyEntries)
                         .Where(p => !NotName.Contains(p) && !p.All(char.IsDigit) && !(p.Length <= 3 && p.All(char.IsUpper))).ToList();
        return string.Join(" ", parts.Select(p => Text.CamelCase.Spaced(p, Text.CamelBreaks.Acronyms)));
    }

    /// The model class code in an actor or model id ("WC", "MU", "GEU"), or null.
    static string? ClassCode(string id) =>
        id.Split('_').FirstOrDefault(p => p.Length is >= 1 and <= 3 && p.All(char.IsUpper) && p[0] is 'W' or 'M');

    /// The character an actor (or its model) is, for the text. <paramref name="namePlate"/>: the game's name plate
    /// for the actor in the language being written (null: none). <paramref name="model"/>: the actor's model path,
    /// read for its class code when the table doesn't know the character.
    public static PlayerPerson For(string actor, string? namePlate = null, string? model = null)
    {
        if (actor is "Player_Child" or "Player_Adult" || actor.StartsWith("Player_", StringComparison.Ordinal)) return PlayerPerson.Link;
        string name = BaseName(actor);
        if (Named.TryGetValue(name, out var pronouns))
        {
            // the game's own spelling when its name plate is the same name ("Dampé"), else the table's
            string shown = namePlate is { Length: > 0 } plate && Named.ContainsKey(plate) ? plate : name;
            return new PlayerPerson(shown, pronouns);
        }
        string? code = ClassCode(actor) ?? (model == null ? null : ClassCode(Path.GetFileName(model.Replace('\\', '/')).Split('.')[0]));
        return new PlayerPerson(null, code?[0] switch { 'W' => Pronouns.She, 'M' => Pronouns.He, _ => Pronouns.They });
    }

    /// Every person the table knows (for telling a line an earlier pass wrote from one the user edited).
    public static IEnumerable<PlayerPerson> Known =>
        Named.Select(kv => new PlayerPerson(kv.Key, kv.Value)).Append(new PlayerPerson(null, Pronouns.She));
}
