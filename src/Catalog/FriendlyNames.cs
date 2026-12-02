using System.Text;
using System.Text.RegularExpressions;
using OotModStudio.Text;

namespace OotModStudio.Catalog;

/// Readable names for model ids ("Npc_Hylia_WU_Zelda_Adult" -> "Adult Zelda").
public static partial class FriendlyNames
{
    static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
        ["Player_Adult"] = "Adult Link",
        ["Player_Child"] = "Young Link",
        ["Player_Adult_Dark"] = "Dark Link",
        ["Player_Child_Op"] = "Young Link (opening)",
        ["Npc_Hylia_WU_Zelda_Adult"] = "Adult Zelda",
        ["Npc_Hylia_WC_Malon_Child"] = "Young Malon",
        ["Npc_Navi"] = "Navi",
        ["Weapon_Sword_Giant"] = "Giant's Knife",
        ["Weapon_Sword_BrokenGiant"] = "Broken Giant's Knife",
        ["Weapon_Sword_BrokenBiggoron"] = "Broken Biggoron's Sword",
        ["Weapon_Sword_Biggoron"] = "Biggoron's Sword",
        ["Weapon_Sword_Master_Dark"] = "Master Sword (Dark Link)",
        ["Weapon_Shield_Hylian_Dark"] = "Hylian Shield (Dark Link)",
        ["Weapon_Sheath_Master_Dark"] = "Master Sword Sheath (Dark Link)",
        ["Weapon_Range_Bow"] = "Fairy Bow",
        ["Weapon_Range_SlingShot"] = "Fairy Slingshot",
        ["Weapon_Quiver_001"] = "Quiver",
        ["Land_HrlCity_MasterSword"] = "Master Sword (pedestal)",
        ["Armor_Adult_Normal"] = "Kokiri Tunic (adult)",
        ["Armor_Adult_Goron"] = "Goron Tunic",
        ["Armor_Adult_Zora"] = "Zora Tunic",
        ["Armor_Adult_HeavyBoot"] = "Iron Boots",
        ["Armor_Adult_HoverBoot"] = "Hover Boots",
        ["Armor_Adult_Gauntlet_Silver"] = "Silver Gauntlets",
        ["Armor_Adult_Gauntlet_Gold"] = "Golden Gauntlets",
        ["Armor_Child_Gauntlet_Goron"] = "Goron's Bracelet",
        ["Item_Gauntlet_Goron"] = "Goron's Bracelet",
        ["Armor_Adult_Default_Head"] = "Default Head (adult)",
        ["Armor_Child_Default_Head"] = "Default Head (child)",
        ["Armor_Adult_GlassTruth"] = "Lens of Truth (adult, worn)",
        ["Armor_Child_GlassTruth"] = "Lens of Truth (child, worn)",
        ["Item_GlassTruth"] = "Lens of Truth",
        ["Item_AgonyStone"] = "Stone of Agony",
        ["Item_DinFire"] = "Din's Fire",
        ["Item_FaroreWind"] = "Farore's Wind",
        ["Item_NayruLove"] = "Nayru's Love",
        ["Item_Hammer"] = "Megaton Hammer",
        ["Item_HeavyBoot"] = "Iron Boots",
        ["Item_Range_SlingShot"] = "Fairy Slingshot",
        ["Item_Range_Bow"] = "Fairy Bow",
        ["Item_Ocarina_Fairy"] = "Fairy Ocarina",
        ["Item_Ocarina_Time"] = "Ocarina of Time",
        ["Item_Ocarina_Fairy_Saria"] = "Fairy Ocarina (Saria)",
        ["Item_OcarinaHolder_Fairy"] = "Fairy Ocarina Holder",
        ["Item_OcarinaHolder_Time"] = "Ocarina of Time Holder",
        ["Item_Scale_Silver"] = "Silver Scale",
        ["Item_Scale_Gold"] = "Golden Scale",
        ["Item_BulletBag_Small"] = "Bullet Bag (small)",
        ["Item_Token_Gerudo"] = "Gerudo Membership Card",
        ["Item_Dungeon_BossKey"] = "Boss Key",
        ["Item_Dungeon_SmallKey"] = "Small Key",
        ["Item_Dungeon_Compass"] = "Compass",
        ["Item_Dungeon_Map"] = "Dungeon Map",
        ["Item_Stone_Forest"] = "Kokiri's Emerald",
        ["Item_Stone_Fire"] = "Goron's Ruby",
        ["Item_Stone_Water"] = "Zora's Sapphire",
        ["Item_ZeldaLetter"] = "Zelda's Letter",
        ["Item_RutoLetter"] = "Ruto's Letter",
        ["Item_Harp_Sheik"] = "Sheik's Harp",
        // what NPCs hold or wear (GameCatalog.NpcGearCategory): named from the NPC actors' equipment tables
        // (Blackboard "Npc_Hylia_Shovel" -> Npc_Equipment_011 …) and the models' materials
        ["Npc_Equipment_002"] = "Wooden Stick (Graveyard Kid)",
        ["Npc_Equipment_003"] = "Hyrule Soldier's Spear",
        ["Npc_Equipment_005"] = "Gerudo Guard's Spear",
        ["Npc_Equipment_006"] = "Pitchfork (Talon, Ingo)",
        ["Npc_Equipment_007"] = "Feed Bucket (Ingo, Malon)",
        ["Npc_Equipment_008"] = "Sitting Crate",
        ["Npc_Equipment_009"] = "Fairy Ocarina (Saria's)",
        ["Npc_Equipment_011"] = "Dampé's Shovel",
        ["Npc_Equipment_014"] = "Ladle",
        ["Npc_Equipment_015"] = "Fishing Pond Owner's Hat",
        ["Npc_Equipment_016"] = "Liquor Bottle",
        ["Npc_Equipment_022"] = "Biggoron's Hammer",
        ["Npc_Equipment_023_Notebook"] = "Notebook",
        ["Npc_Equipment_023_Pencil"] = "Pencil",
        ["Npc_Equipment_025"] = "Kokiri Clay Tablet",
        ["Npc_Equipment_026"] = "Gerudo Guard's Dagger",
        ["Npc_Equipment_027"] = "Gerudo Guard's Torch",
        ["Dm_Item_Sheik_knife"] = "Sheik's Kunai",
        ["Enemy_PoeCantera"] = "Poe Lantern",
        ["Animal_Horse_Epona_Adult"] = "Adult Epona",
        ["Animal_Horse_Epona_Child"] = "Young Epona",
        ["Animal_Horse_Ganondorf"] = "Ganondorf's Horse",
        ["Animal_Horse_Zelda"] = "Zelda's Horse",
    };

    /// This table's own words (the shared ones, "Hrl" -> "Hyrule", "Hylia" -> "Hylian", are <see cref="NameRules"/>').
    static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
    {
        ["SlingShot"] = "Slingshot", ["Dekubaba"] = "Deku Baba",
        ["GlassTruth"] = "Lens of Truth", ["HeavyBoot"] = "Iron Boots", ["HoverBoot"] = "Hover Boots",
        ["Mask_Bunny"] = "Bunny Hood", ["Mask_Truth"] = "Mask of Truth", ["Amiibo0"] = "amiibo 1", ["Amiibo1"] = "amiibo 2",
        ["fracture"] = "Broken",
    };

    // NPC class codes: <sex/race><role>: M/W man/woman, GO Goron, GE Gerudo, Z Zora, K/ Kokiri; U unique, N normal, C child...
    static readonly Dictionary<string, string> NpcCodes = new(StringComparer.Ordinal)
    {
        ["MU"] = "Man", ["WU"] = "Woman", ["MN"] = "Man", ["WN"] = "Woman", ["MC"] = "Boy", ["WC"] = "Girl",
        ["MF"] = "Man", ["WF"] = "Woman", ["MM"] = "Man", ["WM"] = "Woman", ["MO"] = "Old Man", ["WO"] = "Old Woman",
        ["GOU"] = "Goron", ["GON"] = "Goron", ["GOC"] = "Goron Child", ["GEU"] = "Gerudo", ["GEN"] = "Gerudo",
        ["ZU"] = "Zora", ["ZN"] = "Zora", ["ZM"] = "Zora", ["ZW"] = "Zora", ["U"] = "", ["MH"] = "Man", ["WH"] = "Woman",
    };

    static readonly HashSet<string> Races = new(StringComparer.Ordinal) { "Hylia", "Kokiri", "Goron", "Zora", "Gerudo", "Sheikah", "Deku", "Fairy" };

    public static bool IsKnown(string id) => Known.ContainsKey(id);

    /// An id's name by the house rules (<see cref="NameRules"/>): Title Case, a character's era as "Young X" /
    /// "Adult X", a thing's as "(child)" / "(adult)", sizes and other qualifiers in lower-case words ("(small)",
    /// "(boss)", "(cutscene)"), numbers without leading zeros.
    public static string For(string id)
    {
        if (Known.TryGetValue(id, out var k)) return k;
        int u = id.IndexOf('_');
        string cat = u > 0 ? id[..u] : id;
        string rest = u > 0 ? id[(u + 1)..] : id;
        string? variant = null;
        foreach (var (suffix, label) in new[] { ("_Shop", "shop"), ("_NPC", "NPC"), ("_Pouch", "pouch"), ("_fracture", "broken"), ("_Demo", "cutscene"), ("_Op", "opening") })
            if (rest.EndsWith(suffix, StringComparison.Ordinal) && rest.Length > suffix.Length)
            {
                variant = label;
                string baseId = id[..^suffix.Length];
                if (Known.TryGetValue(baseId, out var kb)) return NameRules.Qualified(kb, variant);
                rest = rest[..^suffix.Length];
                break;
            }

        string name = cat switch
        {
            "Npc" => NpcName(rest),
            "Enemy" => EnemyName(rest),
            "Weapon" => WeaponName(rest),
            "Armor" => ArmorName(rest),
            "Item" => ItemName(rest),
            "Animal" => Words2(rest.Replace("Environment_", "")),
            _ => Words2(rest),
        };
        return NameRules.Qualified(name, variant);
    }

    static string NpcName(string rest)
    {
        var t = rest.Split('_').ToList();
        string? age = null;
        if (t.Count > 1 && t[^1] is "Adult" or "Child") { age = t[^1]; t.RemoveAt(t.Count - 1); }
        string? race = t.Count > 0 && Races.Contains(t[0]) ? t[0] : null;
        if (race != null) t.RemoveAt(0);
        string? code = t.Count > 0 && NpcCodes.ContainsKey(t[0]) ? t[0] : null;
        if (code != null) t.RemoveAt(0);
        bool numbered = t.Count > 0 && t.All(x => x.All(char.IsDigit));
        string body;
        if (t.Count == 0 || numbered)
        {
            string who = code != null ? NpcCodes[code] : "";
            string r = race == null ? "" : NameRules.CommonWord(race) ?? race;
            if (who.StartsWith(r, StringComparison.Ordinal)) r = "";
            body = $"{r} {who} {string.Join(" ", t.Select(NameRules.Number))}".Trim();
            if (body.Length == 0) body = "NPC";
            body = Regex.Replace(body, @"\s+", " ");
        }
        else body = Words2(string.Join("_", t));
        // Characters with separate child-era and adult-era models: "Young X" / "Adult X".
        return NameRules.Character(NameRules.Title(body), age);
    }

    static string EnemyName(string rest)
    {
        if (rest.StartsWith("DungeonBoss_", StringComparison.Ordinal)) return NameRules.Qualified(Words2(rest["DungeonBoss_".Length..]), "boss");
        if (rest.StartsWith("MiddleBoss_", StringComparison.Ordinal)) return NameRules.Qualified(Words2(rest["MiddleBoss_".Length..]), "mini-boss");
        return Words2(rest);
    }

    static string WeaponName(string rest)
    {
        var t = rest.Split('_');
        if (t.Length >= 2 && t[0] is "Sword" or "Shield")
            return $"{Words2(string.Join("_", t.Skip(1)))} {t[0]}";
        if (t.Length >= 2 && t[0] == "Sheath") return $"{Words2(string.Join("_", t.Skip(1)))} Sword Sheath";
        if (t.Length >= 2 && t[0] == "Range") return Words2(string.Join("_", t.Skip(1)));
        return Words2(rest);
    }

    static string ArmorName(string rest)
    {
        var t = rest.Split('_').ToList();
        string? age = t.Count > 1 && t[0] is "Adult" or "Child" ? t[0] : null;
        if (age != null) t.RemoveAt(0);
        string r = string.Join("_", t);
        if (r.StartsWith("Mask_", StringComparison.Ordinal))
        {
            string m = r["Mask_".Length..];
            return m switch { "Bunny" => "Bunny Hood", "Truth" => "Mask of Truth", "Amiibo0" => "amiibo Mask 1", "Amiibo1" => "amiibo Mask 2", _ => Words2(m) + " Mask" };
        }
        // gear of an era: "Kokiri Tunic (adult)", the era a qualifier (a thing, not a character)
        return NameRules.Era(Words2(r), age);
    }

    static string ItemName(string rest)
    {
        var t = rest.Split('_').ToList();
        if (t.Count >= 2 && t[0] is "Bottle") return t.Count == 1 ? "Bottle" : $"Bottle ({Words2(string.Join("_", t.Skip(1)))})";
        if (t.Count >= 2 && t[0] is "Medal") return $"{Words2(t[1])} Medallion";
        if (t.Count >= 2 && t[0] is "Mask") return ArmorName(rest);
        if (t.Count >= 2 && NameRules.Size(t[^1]) is { } size && t[^1].Length > 2) return NameRules.Qualified(Words2(string.Join("_", t.Take(t.Count - 1))), size);
        // Item_Hookshot_Body -> "Hookshot (body)" when the archive part is a known item.
        if (t.Count >= 2 && t[^1] is "Body" or "Chain" or "Rope" or "Holder") return NameRules.Qualified(Words2(string.Join("_", t.Take(t.Count - 1))), t[^1].ToLowerInvariant());
        return Words2(rest);
    }

    /// The id's words the house way, with this table's words (<see cref="NameRules.Words"/>).
    static string Words2(string s) => Words.TryGetValue(s, out var whole) ? whole : NameRules.Words(s, Words);

    /// "WeaponSwing2" -> "Weapon Swing 2" (names under 3 letters as they are): the CamelCase split alone, no casing.
    public static string SplitCamel(string w) => w.Length < 3 ? w : CamelCase.Spaced(w, CamelBreaks.Acronyms | CamelBreaks.LetterDigit);
}
