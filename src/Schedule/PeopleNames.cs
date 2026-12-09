namespace OotModStudio.Schedule;

/// The names the Schedules tab shows for characters (owner's change 4 of the day sheet, 2026-12-01): a character's
/// plain name ("Adult Malon", the app's friendly name, <see cref="Catalog.FriendlyNames"/>) wherever a name is shown
/// as text; the game's file name ("Npc_Hylia_Malon_Adult") only in a tooltip's second line and in "Copy game name".
public static class PeopleNames
{
    /// "Npc_Hylia_Malon_Adult" → "Adult Malon"; an animal by its kind ("Cow (Link House)"); an unknown name as it is.
    public static string Name(string actor)
    {
        if (string.IsNullOrEmpty(actor)) return actor;
        if (actor.StartsWith("Npc_", StringComparison.Ordinal) || Catalog.FriendlyNames.IsKnown(actor))
        {
            // a second model of the same person ("Npc_Zora_Ruto_Child_001" / "_002") is the same person: "Young Ruto"
            string id = System.Text.RegularExpressions.Regex.Replace(actor, @"_(Child|Adult)_\d+$", "_$1");
            try { return Catalog.FriendlyNames.For(id); } catch (Exception) { }
        }
        return Scene.NpcPlaces.Character.Short(actor);
    }

    /// A schedule's name in words: the character's plain name, and a quest step's own day by its quest
    /// ("Adult Malon · Get Epona, After Won Gamble Race").
    public static string Of(CharacterSchedule s) => Name(s.Character) + (s.InPack ? "  ·  " + QuestNames.Of(s.Name).Words : "");

    /// A tooltip's first lines: the plain name, then the game's name for it.
    public static string Tip(string actor) => Name(actor) + "\nGame name: " + actor;

    /// The region a scene is in, as the character list words it: "KakarikoVillage/KakarikoVillage_Child" →
    /// "Kakariko Village" (the same rule as Gui.CharacterNames.Region).
    public static string Region(string scene) => Text.CamelCase.Spaced(scene.Split('/', '\\')[0].Split('_')[0], Text.CamelBreaks.Acronyms);
}
