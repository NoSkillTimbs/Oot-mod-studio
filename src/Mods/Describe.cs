namespace OotModStudio.Mods;

/// Plain-language names for romfs paths, used in clash warnings.
public static class Describe
{
    static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
        ["Player_Adult"] = "Adult Link", ["Player_Child"] = "Young Link", ["Player_Adult_Dark"] = "Dark Link",
        ["Player_Child_Op"] = "Young Link (opening)", ["Npc_Hylia_WC_Malon_Child"] = "Young Malon",
        ["Npc_Hylia_WU_Zelda_Adult"] = "Adult Zelda", ["Npc_Hylia_WU_Impa"] = "Impa", ["Npc_Navi"] = "Navi",
        ["Animal_Horse_Epona_Adult"] = "Epona (adult)", ["Animal_Horse_Epona_Child"] = "Young Epona",
        ["Armor_Adult_Normal"] = "Adult Link's Kokiri tunic", ["Armor_Adult_Zora"] = "Zora Tunic", ["Armor_Adult_Goron"] = "Goron Tunic",
        ["Armor_Adult_HeavyBoot"] = "Iron Boots", ["Armor_Adult_HoverBoot"] = "Hover Boots",
    };

    public static string Actor(string actor)
    {
        if (Known.TryGetValue(actor, out var k)) return k;
        // Npc_Hylia_WU_Zelda_Adult -> "Zelda Adult (Npc)": drop race/role code segments.
        var parts = actor.Split('_');
        var keep = parts.Skip(1).Where(p => !(p.Length <= 3 && p.All(char.IsUpper)) && p != "Hylia").ToList();
        return keep.Count == 0 ? actor : $"{string.Join(' ', keep)} ({parts[0]})";
    }

    /// How a kind of game resource is decided between mods, in words (the install plan's decisions).
    public static string Kind(DecisionKind kind) => kind switch
    {
        DecisionKind.WholeFile => "whole file",
        DecisionKind.Archive => "pack, per file inside",
        DecisionKind.TextPerLine => "game text, per line",
        DecisionKind.RsdbPerRow => "game table, per row",
        DecisionKind.SoundBankPerCue => "sound bank, per sound",
        DecisionKind.PlayerBody => "player body, per age",
        DecisionKind.VersionFamily => "versions of one mod",
        DecisionKind.SizeTable => "size table",
        DecisionKind.CodePatch => "code patches",
        DecisionKind.EmptyMod => "empty mod",
        DecisionKind.ClipSwapNotPlayed => "clip swaps not played",
        _ => kind.ToString(),
    };

    /// The part of a merged file that is decided on its own, in words: "row" of a game table, "sound" of a bank,
    /// "line" of the game text, "file" inside a pack.
    public static string Part(string romfsPath, int count = 1)
    {
        string one = RsdbMerge.IsTable(romfsPath) ? "row" : romfsPath.EndsWith(".bars.zs", StringComparison.OrdinalIgnoreCase) ? "sound"
            : Dialogue.DialogueStore.ArchiveLanguage(romfsPath) != null ? "line" : "file";
        return count == 1 ? one : one + "s";
    }

    public static string Path(string romfsPath)
    {
        string file = System.IO.Path.GetFileName(romfsPath);
        string top = romfsPath.Split('/')[0];
        string stem = file.Split('.')[0];
        string[] seg = file.Split('.');
        return top switch
        {
            "Model" when file.Contains(".anim.") => $"{Actor(stem.Replace("_Animation", ""))}'s animations",
            "Model" when seg.Length > 2 && seg[1] == "Skeleton" => $"{Actor(stem.Replace("_Animation", ""))}'s skeleton",
            "Model" when seg.Length > 2 => seg[0] == seg[1] ? $"{Actor(seg[0])}'s body model" : $"{Actor(seg[0])} model part \"{seg[1]}\"",
            "Tex" => $"texture {stem}",
            "Pack" when romfsPath.StartsWith("Pack/Actor/", StringComparison.Ordinal) => $"{Actor(stem)}'s actor pack (parameters, physics, components)",
            "Pack" => $"pack {stem}",
            "Phive" when romfsPath.Contains("/Cloth/") => $"{Actor(stem)}'s cloth/hair physics",
            "Sound" or "Voice" => $"audio {stem}",
            "Event" => $"cutscene/event {stem}",
            "UI" => $"UI {stem}",
            "RSDB" => $"the game table {stem}",
            _ => romfsPath,
        };
    }
}
