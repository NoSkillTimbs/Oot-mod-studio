namespace OotModStudio.Import.Swap;

public static partial class ModelColours
{
    /// Plain names for the outfit parts whose material name says nothing to a user, by character (the game model's
    /// name starts so) and part. Only the words shown: a saved choice is kept under the part's own name.
    static readonly (string Character, string Part, string Words)[] PartNames =
    [
        ("Player_Adult", "Angin", "Tunic and cap"), ("Player_Adult", "Vest", "Vest and cap band"), ("Player_Adult", "Angin Acs", "Tunic trim"), ("Player_Adult", "Inner", "Shirt and tights"), ("Player_Adult", "Leater Upper", "Straps and belt"), ("Player_Adult", "Leather Upper Metal", "Buckles"), ("Player_Adult", "Glove", "Gloves"), ("Player_Adult", "Glove Metal", "Glove studs"), ("Player_Adult", "Boots Metal", "Boot buckles"),
        ("Player_Child", "Band", "Cap band"), ("Player_Child", "Cloth", "Tunic and cap"), ("Player_Child", "Cloth Parts", "Tunic trim"), ("Player_Child", "Cloth Pants", "Shorts"), ("Player_Child", "PantsParts", "Shorts trim"), ("Player_Child", "ShoulderBelt", "Shoulder belt"), ("Player_Child", "Fur Boots", "Boot cuffs"), ("Player_Child", "Leather", "Boots and belt"), ("Player_Child", "Metal", "Buckle"),
        ("Npc_Hylia_WU_Zelda_Adult", "Cloth", "Tabard, shoulders and shoes"), ("Npc_Hylia_WU_Zelda_Adult", "Cloth Velvet", "Bodice"), ("Npc_Hylia_WU_Zelda_Adult", "Metal", "Gold jewellery"), ("Npc_Hylia_WU_Zelda_Adult", "Metal Alpha", "Gold hem trim"), ("Npc_Hylia_WU_Zelda_Adult", "Satin", "Dress and sleeves"),
        ("Npc_Hylia_WU_Zelda_Child", "Cloth", "Shoulders and shoes"), ("Npc_Hylia_WU_Zelda_Child", "Cloth Satin", "Veil and sleeves"), ("Npc_Hylia_WU_Zelda_Child", "Cloth Velvet", "Headdress, top and tabard"), ("Npc_Hylia_WU_Zelda_Child", "Metal", "Gold jewellery"), ("Npc_Hylia_WU_Zelda_Child", "Panie", "Petticoat"),
        ("Npc_Hylia_WN_Malon", "Cloth", "Dress"), ("Npc_Hylia_WN_Malon", "Leather", "Apron and boots"), ("Npc_Hylia_WN_Malon", "Metal", "Brooch and buckle"), ("Npc_Hylia_WN_Malon", "Satin", "Neckerchief"),
        ("Npc_Hylia_WC_Malon", "Cloth", "Dress"), ("Npc_Hylia_WC_Malon", "Leather", "Boots"), ("Npc_Hylia_WC_Malon", "Metal", "Brooch"), ("Npc_Hylia_WC_Malon", "Satin", "Neckerchief"),
        ("Npc_Zora_ZU_Ruto", "Metal", "Jewellery"), ("Npc_Zora_ZU_Ruto", "Stone In", "Gems"),
        ("Npc_Goron_GOU_Darunia", "Parts", "Bands and belt"), ("Npc_Goron_GOU_Darunia", "Rock", "Rocks on the back"),
        ("Npc_Kokiri_WC_Saria", "AnginParts", "Tunic trim"), ("Npc_Kokiri_WC_Saria", "Body Angin", "Sleeves"), ("Npc_Kokiri_WC_Saria", "Body Angin Light", "Shorts"), ("Npc_Kokiri_WC_Saria", "ClothParts", "Boots, belt and cuffs"), ("Npc_Kokiri_WC_Saria", "Vest", "Vest and headband"),
        ("Npc_Hylia_WU_Impa", "Metal", "Armour"),
        ("Npc_Hylia_WU_Sheik", "Body", "Bodysuit"), ("Npc_Hylia_WU_Sheik", "Fabric", "Scarf and wraps"),
        ("Npc_Gerudo_GEU_Ganondorf_Adult", "Arm", "Shoulder and arm armour"), ("Npc_Gerudo_GEU_Ganondorf_Adult", "Arm Cloth", "Wrist wraps"), ("Npc_Gerudo_GEU_Ganondorf_Adult", "Cape Tassel", "Cape trim"), ("Npc_Gerudo_GEU_Ganondorf_Adult", "HeadAC Adult", "Forehead jewel"), ("Npc_Gerudo_GEU_Ganondorf_Adult", "Parts", "Gold ornaments"), ("Npc_Gerudo_GEU_Ganondorf_Adult", "Parts finger", "Rings"), ("Npc_Gerudo_GEU_Ganondorf_Adult", "Stone In Adult", "Gems"), ("Npc_Gerudo_GEU_Ganondorf_Adult", "Under", "Waist guard and boots"), ("Npc_Gerudo_GEU_Ganondorf_Adult", "Under Cloth", "Leg wraps"), ("Npc_Gerudo_GEU_Ganondorf_Adult", "Upper", "Chest armour"),
    ];

    /// A part's words in the list.
    public static string PartWords(string character, string part) =>
        PartNames.FirstOrDefault(n => n.Part == part && (character == n.Character || character.StartsWith(n.Character + "_", StringComparison.Ordinal))).Words ?? part;
}
