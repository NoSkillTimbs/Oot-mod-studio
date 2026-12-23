using System.Text.RegularExpressions;

namespace OotModStudio.Catalog;

/// Which models are Link's, so the Characters and Models lists can keep them together above everything else.
/// Link's game models live in the Player_* projects (Player_Child, Player_Child_Op, Player_Adult, Player_Adult_Dark,
/// the Player_*_Demo_Animation skeletons); a mod can add Link under another project (Player_Child.Npc_Link_Child from
/// a swap). By rule from the names, not a list, so a model a mod adds is found the same way. Horse_Link_* (Epona's
/// tack) and Land_* rooms named after Dark Link are not Link.
public static class LinkModels
{
    static readonly Regex LinkWord = new(@"(^|_)(Npc_)?Link(_|$)", RegexOptions.CultureInvariant);

    /// A horse's tack (the mane, reins and saddle archives): Horse_* ("Horse_Link_Mane" is Epona's, never Link's). The
    /// one place this rule is written (the catalog lists' CatalogRules.IsHorseTack asks it too).
    public static bool IsHorseTack(string archive) => archive.StartsWith("Horse_", StringComparison.Ordinal);

    /// One model name part ("Player_Child", "Npc_Link_Child", "Horse_Link_Mane").
    public static bool IsLinkName(string part) =>
        part.StartsWith("Player_", StringComparison.Ordinal) || part == "Player" || IsLinkWord(part);

    /// The word Link in a name part that isn't a horse's tack or a room named after Dark Link (Land_*).
    static bool IsLinkWord(string part) => LinkWord.IsMatch(part) && !IsHorseTack(part) && !part.StartsWith("Land_", StringComparison.Ordinal);

    /// A model file or romfs path ("Model/Player_Child.Player_Child.bfres.zs"): its project or its model is Link's.
    public static bool IsLinkFile(string pathOrName)
    {
        string name = Path.GetFileName(pathOrName.Replace('\\', '/'));
        var parts = name.Split('.');
        // the project decides (Player_*); a model inside another project counts only when it is named Link itself, so a
        // a playable-character mod's Npc_Hylia_WC_Malon_Child.Player_Malon_Child is Malon, not Link
        return parts.Length > 0 && (IsLinkName(parts[0]) || (parts.Length > 2 && IsLinkWord(parts[1])));
    }

    /// Dark Link: the lists show him under Link, not before him by the alphabet.
    public static bool IsDarkLink(string display) => display.StartsWith("Dark Link", StringComparison.Ordinal);

    /// A display name that is Link ("Link", "Young Link", "Dark Link", "Link (cutscene)").
    public static bool IsLinkDisplay(string display) => Regex.IsMatch(display, @"(^|\s)Link(?![a-z])");
}
