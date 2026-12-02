using System.Text;

namespace OotModStudio.Dialogue;

/// The game's own names in plain words for the Dialogue tab (was Dialogue.FriendlyNames; Catalog.FriendlyNames is the
/// different job of naming models), by rule (nothing here is looked up): "Goto_HyruleCastle_IsAfter_Step03_Exp"
/// -> "after Goto Hyrule Castle, step 3". Used for the conversation list's headers and conditions; the exact names
/// stay in tooltips.
/// Condition flags are phrased by <see cref="Schedule.ConditionWords"/> (the Schedules side's rules), so a flag
/// reads the same in both tabs.
public static class DialogueWords
{
    /// "LonLonRanch_GambleRace" -> "Lon Lon Ranch Gamble Race": underscores and CamelCase become spaces.
    public static string Words(string name)
    {
        var sb = new StringBuilder(name.Length + 8);
        foreach (var part in name.Split(['_', '.'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(Text.CamelCase.Spaced(part, Text.CamelBreaks.Acronyms | Text.CamelBreaks.DigitUpper));
        }
        return sb.ToString();
    }

    /// A condition flag as a phrase: "Goto_HyruleCastle_IsAfter_Step03_Exp" -> "After Goto Hyrule Castle, step 3".
    public static string Flag(string flag) => Schedule.ConditionWords.Phrase(flag, false).Text;

    /// What a branch on a flag means, as a phrase: set (<paramref name="set"/>) or not. Quest steps and the like
    /// read as ConditionWords says them ("After …", "Before …"); a plain state flag as "when …" / "unless …".
    public static string Condition(string flag, bool set)
    {
        var w = Schedule.ConditionWords.Phrase(flag, !set);
        if (w.Pattern is "words" or "raw") return (set ? "when " : "unless ") + Schedule.ConditionWords.Phrase(flag, false).Text;
        return w.Text;
    }

    /// True for a flag that marks progress in a quest (a step, something done, an event seen, an item had).
    public static bool IsQuestStep(string? flag) =>
        !string.IsNullOrWhiteSpace(flag) && Schedule.ConditionWords.Phrase(flag, false).Pattern is "after-step" or "after" or "completed" or "event" or "talked" or "has";

    /// Something worn: "Armor_Child_Mask_Keaton" -> "the Keaton Mask"; "Armor_Adult_GlassTruth" -> "Glass Truth".
    public static string Worn(string armor)
    {
        string a = armor.StartsWith("Armor_", StringComparison.Ordinal) ? armor[6..] : armor;
        if (a.StartsWith("Child_", StringComparison.Ordinal) || a.StartsWith("Adult_", StringComparison.Ordinal)) a = a[6..];
        return a.StartsWith("Mask_", StringComparison.Ordinal) && a.Length > 5 ? $"the {Words(a[5..])} Mask" : Words(a);
    }

    /// A flow or entry point as a heading: "ShowPocketCocco_Malon_Adult" -> "Show Pocket Cocco Malon Adult".
    public static string Heading(string name) => Words(name);
}
