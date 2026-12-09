using System.Text;
using System.Text.RegularExpressions;

namespace OotModStudio.Schedule;

/// The name of a quest-step schedule in plain words, read from its file name by rule (like <see cref="ConditionWords"/>),
/// and the order of the game's quests in the story.
///
/// A quest-step schedule (Pack/AIScheduleParam.pack.zs) is named "&lt;quest&gt;_&lt;step&gt;_&lt;actor&gt;": the quest part
/// comes BEFORE the actor ("DoorOfTime_Step01_Npc_Hylia_Impa_Child", "Get_StoneOfWater_Step09_Npc_Zora_Ruto_Child_001_Step1",
/// "Get_Epona_AfterWonGambleRace_Npc_Hylia_Malon_Adult"). The rule:
///   the actor starts at the first "Npc" or "Animal" part after the first part; what is before it is the quest part;
///   the quest is its first part, or its first two when the first is Get, Goto, SubEvent, MiniGame or Minigame;
///   the rest is the step: "StepNN[_MM]" → "step N[.M]" (anything after it in brackets), else the words of the rest
///   ("After Won Gamble Race", "Ready");
///   words: underscores and CamelCase become spaces, of/the/from/a/to are lower-cased inside a phrase; a side quest ("SubEvent_*") or minigame ("MiniGame_*" / "Minigame_*") is named without that prefix ("Find Richard", "Fishing"): <see cref="Category"/> groups them.
/// A name that is a character's own name ("Npc_Goron_005_Child": the character's own schedule, kept in the pack) is
/// <see cref="OwnSchedule"/>. Any other name without a quest part (no "Npc"/"Animal" after the first part, or nothing
/// before it) can't be read: its file name is shown as it is — never just "quest step".
public static partial class QuestNames
{
    /// <paramref name="Quest"/>: the quest's key ("Get_StoneOfWater"; null when the name couldn't be read);
    /// <paramref name="Step"/>: the step number (0 when the name has none); <paramref name="Sub"/>: the number after it
    /// ("Step05_01": 1); <paramref name="Words"/>: the whole name in words ("Get Stone of Water, step 9").
    public sealed record Name(string? Quest, string QuestWords, int Step, int Sub, string Stage, string Words)
    {
        public bool Read => Quest != null;
    }

    /// OoT's quests in story order, by the quest part of the schedule files' names. Only quests whose place in the
    /// story is certain; the rest sort after these, A–Z (see the Lines tab report for the ones left to place).
    public static readonly IReadOnlyList<string> StoryOrder =
    [
        "Goto_HyruleCastle",                   // child: to the castle, Zelda's letter
        "Get_StoneOfFire",                     // child: Goron's Ruby (Dodongo's Cavern)
        "Get_StoneOfWater",                    // child: Zora's Sapphire (Jabu-Jabu)
        "DoorOfTime",                          // the Door of Time, the Master Sword
        "Get_Epona",                           // adult: Epona from Lon Lon Ranch (owner, 2026-12-01: after the Door of Time)
        "SageOfFire",                          // adult: Fire Temple, Darunia
        "SageOfWater",                         // adult: Water Temple, Ruto
        "SageOfSpirit",                        // adult: Gerudo Fortress, Spirit Temple, Nabooru
        "EscapeFromCrumblingGanonCastle",      // the end: out of Ganon's castle
    ];

    /// The groups quest steps are listed in (owner, 2026-12-01): the story quests in story order, then the side quests
    /// ("SubEvent_*") A–Z, then the minigames ("MiniGame_*" / "Minigame_*") A–Z, then anything not recognised.
    public enum Category { Story, SideQuest, Minigame, Other }

    /// The group of a quest (the quest part of a name, <see cref="Name.Quest"/>).
    public static Category CategoryOf(string? quest) =>
        quest == null ? Category.Other
        : StoryOrder.Contains(quest, StringComparer.OrdinalIgnoreCase) ? Category.Story
        : quest.StartsWith("SubEvent_", StringComparison.OrdinalIgnoreCase) ? Category.SideQuest
        : quest.StartsWith("MiniGame_", StringComparison.OrdinalIgnoreCase) ? Category.Minigame
        : Category.Other;

    /// A group's header in plain words ("Story", "Side quests", "Minigames", "Other").
    public static string CategoryWords(Category c) => c switch
    {
        Category.Story => "Story", Category.SideQuest => "Side quests", Category.Minigame => "Minigames", _ => "Other",
    };

    /// The words for a character's own schedule kept in the quest-step pack (Npc_Goron_005_Child, Npc_Goron_007_Child,
    /// Npc_Hylia_Soldier_003 in the game): not a quest step, so not named as one.
    public const string OwnSchedule = "Its own schedule";

    static readonly HashSet<string> TwoPartQuests = new(StringComparer.Ordinal) { "Get", "Goto", "SubEvent", "MiniGame", "Minigame" };
    static readonly HashSet<string> Small = new(StringComparer.OrdinalIgnoreCase) { "of", "the", "from", "a", "to", "in", "at", "and", "for", "on" };

    [GeneratedRegex(@"^Step(\d+)$")] private static partial Regex StepPart();

    /// The name of a quest-step schedule file in words (see the class).
    public static Name Of(string schedule)
    {
        var parts = schedule.Split('_', StringSplitOptions.RemoveEmptyEntries);
        int actor = -1;
        for (int i = 1; i < parts.Length; i++) if (parts[i] is "Npc" or "Animal") { actor = i; break; }
        // a file named as a character itself ("Npc_Goron_005_Child"): that character's own schedule, which the game
        // keeps in the quest-step pack for a few characters (no $parent; its quest steps inherit from it)
        if (actor < 0 && parts.Length > 1 && parts[0] is "Npc" or "Animal") return new(null, OwnSchedule, 0, 0, "", OwnSchedule);
        if (actor <= 0) return new(null, schedule, 0, 0, "", schedule);
        var questParts = parts[..actor];
        int head = questParts.Length >= 2 && TwoPartQuests.Contains(questParts[0]) ? 2 : 1;
        string quest = string.Join("_", questParts[..head]);
        // a side quest or minigame is named without its prefix ("Find Richard", "Fishing"): its group header says what it is
        string questWords = head == 2 && questParts[0] is "SubEvent" or "MiniGame" or "Minigame" ? Say(questParts[1..2]) : Say(questParts[..head]);
        var rest = questParts[head..];
        if (rest.Length == 0) return new(quest, questWords, 0, 0, "", questWords);
        if (StepPart().Match(rest[0]) is { Success: true } m)
        {
            int step = int.Parse(m.Groups[1].Value);
            int sub = 0, used = 1;
            if (rest.Length > 1 && rest[1].All(char.IsAsciiDigit) && rest[1].Length > 0) { sub = int.Parse(rest[1]); used = 2; }
            string extra = rest.Length > used ? " (" + Say(rest[used..]) + ")" : "";
            string stepWords = sub > 0 ? $"step {step}.{sub}" : $"step {step}";
            return new(quest, questWords, step, sub, "", $"{questWords}, {stepWords}{extra}");
        }
        string stage = Say(rest);
        return new(quest, questWords, 0, 0, stage, $"{questWords}, {stage}");
    }

    /// Where a quest stands in the list: its place in <see cref="StoryOrder"/>; after the story, the side quests, then
    /// the minigames, then other quests (each group A–Z by its words, see <see cref="Compare"/>); unreadable names last.
    public static int StoryRank(string? quest)
    {
        if (quest == null) return int.MaxValue;
        for (int i = 0; i < StoryOrder.Count; i++) if (string.Equals(StoryOrder[i], quest, StringComparison.OrdinalIgnoreCase)) return i;
        return CategoryOf(quest) switch { Category.SideQuest => 100, Category.Minigame => 200, _ => 300 };
    }

    /// Sorts quest-step schedule names: quests in story order (unknown ones after, A–Z by their words, unreadable names
    /// last), then within a quest a "Ready"/"Reset" stage first, the numbered steps in order, then the other stages A–Z.
    public static int Compare(string a, string b)
    {
        var x = Of(a); var y = Of(b);
        int c = StoryRank(x.Quest).CompareTo(StoryRank(y.Quest));
        if (c != 0) return c;
        c = string.Compare(x.QuestWords, y.QuestWords, StringComparison.OrdinalIgnoreCase);
        if (c != 0) return c;
        c = StageRank(x).CompareTo(StageRank(y));
        if (c != 0) return c;
        c = x.Step.CompareTo(y.Step);
        if (c != 0) return c;
        c = x.Sub.CompareTo(y.Sub);
        if (c != 0) return c;
        c = string.Compare(x.Words, y.Words, StringComparison.OrdinalIgnoreCase);
        return c != 0 ? c : string.CompareOrdinal(a, b);
    }

    public static readonly IComparer<string> Order = Comparer<string>.Create(Compare);

    /// A text that sorts as <see cref="Compare"/> does (for lists that sort by text).
    public static string SortKey(string schedule)
    {
        var n = Of(schedule);
        return $"{Math.Min(StoryRank(n.Quest), 99999):D5}|{n.QuestWords.ToLowerInvariant()}|{StageRank(n)}|{n.Step:D4}|{n.Sub:D4}|{n.Words.ToLowerInvariant()}";
    }

    static int StageRank(Name n) => n.Step > 0 ? 1 : n.Stage is "Ready" or "Get Ready" or "Reset" ? 0 : n.Stage.Length == 0 ? 0 : 2;

    /// Name parts as words: CamelCase split, small words lower-cased after the first.
    static string Say(IEnumerable<string> tokens)
    {
        var words = new List<string>();
        foreach (var token in tokens)
        {
            if (token is "MiniGame" or "Minigame") { words.Add("Mini-game"); continue; }
            if (token == "SubEvent") { words.Add("Sub-event"); continue; }
            words.AddRange(Text.CamelCase.Words(token, Text.CamelBreaks.Acronyms | Text.CamelBreaks.LetterDigit | Text.CamelBreaks.DigitLetter));
        }
        var sb = new StringBuilder();
        for (int i = 0; i < words.Count; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(i > 0 && Small.Contains(words[i]) ? words[i].ToLowerInvariant() : words[i]);
        }
        return sb.ToString();
    }
}
