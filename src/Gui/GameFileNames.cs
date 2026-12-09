using OotModStudio.Catalog;
using OotModStudio.Text;

namespace OotModStudio.Gui;

// OWNER: Files tab names
/// The game's files and folders in plain words, for the Files tab (the dump browser and the Models list): what a file
/// is ("Young Malon – model", "Hyrule Field cutscene 70 – camera", "German – game text"), never its internal name;
/// that stays in the tooltip. Names come, in order, from:
/// 1. the app's own names for characters and things (<see cref="FriendlyNames"/>: "Young Malon", "Dampé's Shovel");
/// 2. the game's own name lines (ActorMsg/Enemy, Npc and PouchContent.msbt, "&lt;actor&gt;_Name": "Armos",
///    "Music Man"), when the app has read them (<see cref="FromMessages"/>);
/// 3. the name's own parts, read by rule: the category prefix said in words (Npc_, Obj_, Dm_, Land_…), the
///    CamelCase split ("HrlField" -> "Hyrule Field"), numbers without their leading zeros.
/// What kind of file it is comes from its folder and its extension. Nothing here is a guess at a single file: a name
/// the rules can't read comes out as its words.
public static class GameFileNames
{
    /// The game's name lines as actor -> name: every "&lt;actor&gt;_Name" line ("Enemy_Amos_Name" = "Armos").
    public static Dictionary<string, string> FromMessages(IEnumerable<(string Label, string Text)> lines)
    {
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (label, text) in lines)
        {
            if (!label.EndsWith("_Name", StringComparison.Ordinal) || label.Length <= 5) continue;
            string t = text.Replace('\n', ' ').Trim();
            if (t.Length > 0) res.TryAdd(label[..^5], t);
        }
        return res;
    }

    // ------------------------------------------------------------------ words

    /// The folder and file words the game's names use, in full (the words every table shares, "Hrl" -> "Hyrule",
    /// "Npc" -> "NPC", are <see cref="NameRules"/>').
    static readonly Dictionary<string, string> Short = new(StringComparer.Ordinal)
    {
        ["Dgn"] = "Dungeon", ["Cmn"] = "Common", ["Obj"] = "Object", ["Tex"] = "Texture",
        ["Dm"] = "Cutscene", ["Param"] = "Settings", ["Mgr"] = "Manager",
    };

    static readonly char[] Separators = ['_', '.', ' '];

    /// A name's words by the house rules (<see cref="NameRules.Words"/>): "HrlField_0070" -> "Hyrule Field 70";
    /// a place's era as a qualifier: "DeathMountainCrater_Adult" -> "Death Mountain Crater (adult)".
    public static string Words(string name)
    {
        var parts = name.Split(Separators, StringSplitOptions.RemoveEmptyEntries).ToList();
        string? age = parts.Count > 1 && parts[^1] is "Adult" or "Child" ? parts[^1] : null;
        if (age != null) parts.RemoveAt(parts.Count - 1);
        return NameRules.Era(NameRules.Words(string.Join("_", parts), Short), age);
    }

    static string Number(string digits) => NameRules.Number(digits);

    /// A name made of numbers and hex ("1668363661_3949112793_…_C3C4_TT"): the game's hashed names.
    static bool Hashed(string stem)
    {
        var parts = stem.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && parts.Count(p => p.Length >= 6 && p.All(char.IsAsciiDigit)) >= 2;
    }

    // ------------------------------------------------------------------ things (actors, models)

    static readonly HashSet<string> Categories = new(StringComparer.Ordinal) { "Player", "Npc", "Enemy", "Weapon", "Armor", "Item", "Animal" };

    /// A model or actor name in plain words: "Npc_Hylia_WC_Malon_Child" -> "Young Malon", "Enemy_Amos" -> "Armos"
    /// (the game's name), "Obj_TreasureBox_A" -> "Treasure Box A (object)", "Dm_HrlField_0070" -> "Hyrule Field
    /// cutscene 70".
    public static string Thing(string id, IReadOnlyDictionary<string, string>? game = null)
    {
        if (id.Length == 0) return id;
        if (FriendlyNames.IsKnown(id)) return FriendlyNames.For(id);
        if (GameName(id, game) is { } g) return g;
        if (Hashed(id)) return "Unnamed (numbered)";
        int u = id.IndexOf('_');
        string cat = u > 0 ? id[..u] : id, rest = u > 0 ? id[(u + 1)..] : "";
        if (rest.Length == 0) return Words(id);
        if (Categories.Contains(cat)) return FriendlyNames.For(id);
        return cat switch
        {
            "Dm" => Cutscene(rest, game),
            "Obj" => $"{Words(rest)} (object)",
            "DgnObj" => $"{Words(rest)} (dungeon object)",
            "Land" => $"{Words(rest)} (scenery)",
            "CmnTex" => $"{Words(rest)} (shared texture)",
            "Cubemap" => $"{Words(rest)} (reflection map)",
            "Horse" => $"{Words(rest)} (horse)",
            // a voice bank: whose voice, as the Voices and Audio tabs name it ("NV_Malon_Child" -> "Young Malon (voice)")
            "NV" => $"{Sound.VoiceNames.Voice(id)} (voice)",
            _ => Words(id),
        };
    }

    /// The game's own name for an actor: its name line, or the line of the same actor without the model's class
    /// code ("Npc_Hylia_WC_Malon_Child" is "Npc_Hylia_Malon_Child" in the messages); a character's era the
    /// Characters tab's way, before it ("Young Talon", <see cref="NameRules.Character"/>), a thing's after it.
    static string? GameName(string id, IReadOnlyDictionary<string, string>? game)
    {
        if (game == null || game.Count == 0) return null;
        string? age = id.EndsWith("_Child", StringComparison.Ordinal) ? "Child" : id.EndsWith("_Adult", StringComparison.Ordinal) ? "Adult" : null;
        bool character = id.StartsWith("Npc_", StringComparison.Ordinal) || id.StartsWith("Player_", StringComparison.Ordinal)
                         || id.StartsWith("Animal_", StringComparison.Ordinal) || id.StartsWith("Enemy_", StringComparison.Ordinal);
        string With(string n) => age == null || n.Contains(age == "Child" ? "child" : "adult", StringComparison.OrdinalIgnoreCase) ? n
                                 : character ? NameRules.Character(n, age) : NameRules.Era(n, age);
        if (game.TryGetValue(id, out var n)) return With(n);
        var parts = id.Split('_');
        var bare = string.Join("_", parts.Where((p, i) => i == 0 || !(p.Length is >= 1 and <= 3 && p.All(char.IsAsciiLetterUpper))));
        return bare != id && game.TryGetValue(bare, out var b) ? With(b) : null;
    }

    /// "HrlField_0070" -> "Hyrule Field cutscene 70"; "Awake_Fire_Npc_Goron_GOU_Darunia" -> "Awake Fire cutscene:
    /// Darunia"; "Npc_Gerudo_Ganondorf" (a cutscene's own model) -> "Ganondorf (cutscene)".
    static string Cutscene(string rest, IReadOnlyDictionary<string, string>? game)
    {
        var t = rest.Split('_', StringSplitOptions.RemoveEmptyEntries);
        int who = Array.FindIndex(t, p => Categories.Contains(p) || p is "Dm" or "Obj" or "Land");
        if (who == 0) return $"{Thing(rest, game)} (cutscene)";
        var scene = who > 0 ? t[..who] : t;
        string name = scene.Length > 1 && scene[^1].All(char.IsAsciiDigit)
            ? $"{Words(string.Join("_", scene[..^1]))} cutscene {Number(scene[^1])}"
            : $"{Words(string.Join("_", scene))} cutscene";
        if (who < 0) return name;
        string actor = string.Join("_", t[who..]);
        return $"{name}: {(actor == "Dm_Locator" ? "markers" : Thing(actor, game))}";
    }

    // ------------------------------------------------------------------ languages

    static readonly Dictionary<string, string> Languages = new(StringComparer.Ordinal)
    {
        ["USen"] = "English (US)", ["EUen"] = "English (UK)", ["USes"] = "Spanish (Latin America)", ["EUes"] = "Spanish (Spain)",
        ["USfr"] = "French (Canada)", ["EUfr"] = "French (France)", ["EUde"] = "German", ["EUit"] = "Italian", ["EUnl"] = "Dutch",
        ["EUru"] = "Russian", ["EUpl"] = "Polish", ["EUpt"] = "Portuguese (Portugal)", ["USpt"] = "Portuguese (Brazil)",
        ["JPja"] = "Japanese", ["KRko"] = "Korean", ["CNzh"] = "Chinese (Simplified)", ["TWzh"] = "Chinese (Traditional)",
    };

    /// "EUde" -> "German"; null for anything else.
    public static string? Language(string code) => Languages.TryGetValue(code, out var l) ? l : null;

    // ------------------------------------------------------------------ kinds of file

    static readonly Dictionary<string, string> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bfres"] = "model", ["anim"] = "animations", ["bntx"] = "texture", ["byml"] = "settings", ["bgyml"] = "settings",
        ["ainb"] = "AI logic", ["pack"] = "pack", ["sarc"] = "archive", ["bars"] = "sounds", ["bwav"] = "sound", ["bfwav"] = "sound",
        ["bfstm"] = "music", ["bfevfl"] = "event script", ["msbt"] = "text", ["bfsha"] = "shader", ["bphcl"] = "cloth physics",
        ["bphsh"] = "physics shape", ["bphnm"] = "navigation mesh", ["asb"] = "animation sequence", ["tscb"] = "terrain",
        ["bnvib"] = "rumble", ["bfarc"] = "font", ["txt"] = "text file", ["baev"] = "animation events", ["belnk"] = "effect links",
        ["bslnk"] = "sound links", ["rstbl"] = "resource table", ["genvb"] = "environment", ["vsetb"] = "effects", ["camera"] = "camera",
        ["Skeleton"] = "skeleton", ["bfsar"] = "sound archive", ["bnsh"] = "shader", ["bfttf"] = "font", ["bfotf"] = "font",
    };

    /// What kind of file a name is, from its extensions ("X.rstbl.byml.zs" -> "resource table"); null when unknown.
    public static string? Kind(string fileName)
    {
        var seg = fileName.Split('.');
        for (int i = 1; i < seg.Length; i++) if (Kinds.TryGetValue(seg[i], out var k)) return k;
        return null;
    }

    // ------------------------------------------------------------------ folders

    /// Top-level romfs folders (and a few below them) in plain words.
    static readonly Dictionary<string, string> Folders = new(StringComparer.Ordinal)
    {
        ["romfs"] = "Game files", ["exefs"] = "Game program",
        ["AI"] = "AI behaviours", ["AISchedule"] = "AI schedules", ["AS"] = "Animation sequences", ["ActorSystem"] = "Actor system settings",
        ["AnimationEvent"] = "Animation events", ["AoC1"] = "Add-on content", ["BSA"] = "Behaviour settings", ["Bake"] = "Baked lighting",
        ["Banc"] = "Level layouts", ["CameraAnimation"] = "Camera animations", ["Chemical"] = "Element settings", ["Component"] = "Actor components",
        ["ELink2"] = "Effect links", ["Effect"] = "Visual effects", ["Env"] = "Environment", ["Event"] = "Cutscenes and events",
        ["Foliage"] = "Plants and foliage", ["Font2"] = "Fonts", ["Game"] = "Game settings", ["GameBalance"] = "Game balance",
        ["GameData"] = "Save data flags", ["GameParameter"] = "Game parameters", ["Layout2Shader"] = "Menu shaders", ["Lib"] = "Libraries",
        ["Life"] = "Health and damage", ["Logic"] = "Level logic", ["Mals"] = "Game text (every language)", ["Model"] = "Models",
        ["Movie"] = "Videos", ["Pack"] = "Packs", ["Perception"] = "Perception settings", ["Phive"] = "Physics",
        ["PreComputedCulling"] = "Visibility data", ["RSDB"] = "Resource tables", ["Reaction"] = "Reactions", ["Rumble"] = "Controller rumble",
        ["SLink2"] = "Sound links", ["Scene"] = "Scenes", ["Sequence"] = "Game sequences", ["Shader"] = "Shaders",
        ["Sound"] = "Sound effects and music", ["System"] = "System settings", ["TerrainArc"] = "Terrain", ["Tex"] = "Textures",
        ["UI"] = "Menus and HUD", ["Voice"] = "Voices", ["VolumeStats"] = "Volume statistics", ["WorldMgr"] = "World settings",
        ["agl"] = "Graphics settings (agl)", ["gsys"] = "Graphics settings (gsys)",
        ["Pack/Actor"] = "Actor packs", ["Phive/Cloth"] = "Cloth and hair physics", ["Phive/NavMesh"] = "Navigation meshes",
        ["Phive/Ragdoll"] = "Ragdolls", ["Event/EventFlow"] = "Event scripts", ["Event/Movie"] = "Cutscene videos",
        ["Voice/Resource"] = "Voice clips", ["Sound/Bgm"] = "Music", ["Sound/Resource"] = "Sound files", ["UI/Tex"] = "Menu textures",
        ["UI/Layout2Archive"] = "Menu layouts", ["Effect/Blur"] = "Blur effects", ["Logic/FileEntry"] = "Logic file list",
        ["Logic/NodeDefinition"] = "Logic node definitions", ["AnimationEvent/Animation"] = "Per animation", ["Font2/Scalable"] = "Scalable fonts",
    };

    /// The romfs path without the package or romfs part: "base/romfs/Model/X" and "romfs/Model/X" -> "Model/X".
    public static string RomfsPath(string path)
    {
        string p = path.Replace('\\', '/').Trim('/');
        int i = p.IndexOf("/romfs/", StringComparison.Ordinal);
        if (i >= 0) return p[(i + 7)..];
        return p.StartsWith("romfs/", StringComparison.Ordinal) ? p[6..] : p;
    }

    /// A package of the dump: "Base game", "Update", "Add-on content"…
    public static string Package(string kindName) => kindName switch
    {
        "game" => "Game", "base" => "Base game", "update" => "Update", "addon" => "Add-on content", "addon_update" => "Add-on content update",
        "system" => "System data", _ => Words(kindName),
    };

    /// A folder in plain words: "romfs/Model" -> "Models", "romfs/Pack/Actor" -> "Actor packs",
    /// "romfs/PreComputedCulling/DeathMountainCrater_Adult" -> "Death Mountain Crater (adult)".
    public static string Folder(string path)
    {
        string p = path.Replace('\\', '/').Trim('/');
        if (Folders.TryGetValue(p, out var top)) return top;   // "romfs", "exefs"
        string rel = RomfsPath(p);
        if (Folders.TryGetValue(rel, out var known)) return known;
        string name = rel[(rel.LastIndexOf('/') + 1)..];
        if (Language(name) is { } lang) return lang;
        return Words(name);
    }

    /// A folder's name only when it says something its plain name doesn't (for the muted second part).
    public static bool Differs(string plain, string raw) =>
        !string.Equals(plain.Replace(" ", ""), raw.Replace("_", "").Replace(" ", ""), StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ files

    /// A file in plain words, "what – kind": "romfs/Model/Npc_Hylia_WC_Malon_Child.Npc_Hylia_WC_Malon_Child.bfres.zs"
    /// -> "Young Malon – model"; "romfs/CameraAnimation/Dm_HrlField_0070.camera.bfres.zs" -> "Hyrule Field cutscene
    /// 70 – camera"; "romfs/Mals/EUde.Product.100.sarc.zs" -> "German – game text".
    public static string File(string path, IReadOnlyDictionary<string, string>? game = null)
    {
        string rel = RomfsPath(path);
        int slash = rel.LastIndexOf('/');
        string folder = slash > 0 ? rel[..slash] : "", name = rel[(slash + 1)..];
        string top = folder.Split('/')[0];
        var seg = name.Split('.');
        string stem = seg[0];
        string? kind = Kind(name);
        string Of(string what, string? k) => k == null || what.Equals(k, StringComparison.OrdinalIgnoreCase) ? what : $"{what} – {k}";

        switch (top)
        {
            case "Model":
                if (seg.Length > 2 && seg[1] == "anim") return Of(Thing(Trim(stem, "_Animation"), game), "animations");
                if (seg.Length > 2 && seg[1] == "Skeleton") return Of(Thing(Trim(stem, "_Animation"), game), "skeleton");
                if (seg.Length > 3 && seg[0] != seg[1] && seg[2] == "bfres")
                {
                    // the part's own name without what it shares with the model's ("DgnObj_Small_Bottom_A_01" of
                    // "DgnObj_Small_BoxParts_A": "Small Bottom A 1")
                    string part = seg[1].StartsWith(seg[0] + "_", StringComparison.Ordinal) ? seg[1][(seg[0].Length + 1)..] : seg[1];
                    string cat = seg[0].Split('_')[0];
                    if (part == seg[1] && part.StartsWith(cat + "_", StringComparison.Ordinal)) part = part[(cat.Length + 1)..];
                    return Of(Thing(seg[0], game), $"model part ({Words(part)})");
                }
                return Of(Thing(stem, game), kind);
            case "CameraAnimation":
                return Of(Thing(stem.StartsWith("Camera_", StringComparison.Ordinal) ? stem[7..] : stem, game), "camera");
            case "Tex":
                return Texture(stem, game);
            case "Pack":
                return folder == "Pack/Actor" ? Of(Thing(stem, game), "actor pack") : Of(Words(stem), "pack");
            case "AS":
                return Of(Thing(stem, game), "animation sequence");
            case "Effect" when Hashed(stem):
                return Of("Unnamed effect set", kind);
            case "Effect":
                return Of(Thing(stem, game), "effects");
            case "Phive" when folder == "Phive/Cloth":
                return Of(Thing(stem, game), "cloth and hair physics");
            case "Mals" when Language(stem) is { } lang:
                return Of(lang, "game text");
            case "Font2":
                return stem.StartsWith("Font_", StringComparison.Ordinal) && Language(stem[5..]) is { } fl ? Of("Font", fl) : Of(Words(stem), kind);
            case "Voice" when folder == "Voice/Resource":
                return VoiceClips(stem, game) ?? Of(Words(stem), kind);
            case "Logic":
                return Of(Words(LogicName(stem)), "level logic");
            case "Event" when folder == "Event/EventFlow":
                return Of(Thing(stem, game), "event script");
            case "RSDB":
                return Of(Words(stem), "resource table");
            case "TerrainArc":
                return Of(Words(stem), "terrain");
        }
        if (Hashed(stem)) return Of("Unnamed (numbered)", kind);
        return Of(Thing(stem, game), kind);
    }

    static string Trim(string s, string suffix) => s.EndsWith(suffix, StringComparison.Ordinal) && s.Length > suffix.Length ? s[..^suffix.Length] : s;

    /// "AFKProtectionArea_Prefab_9e14" -> "AFKProtectionArea": the prefab marker and hex tag dropped.
    static string LogicName(string stem)
    {
        var t = stem.Split('_').ToList();
        if (t.Count > 1 && t[^1].Length == 4 && t[^1].All(char.IsAsciiHexDigit)) t.RemoveAt(t.Count - 1);
        if (t.Count > 1 && t[^1] == "Prefab") t.RemoveAt(t.Count - 1);
        return string.Join("_", t);
    }

    /// Texture map suffixes in words (the standard material-map names).
    static readonly Dictionary<string, string> Maps = new(StringComparer.Ordinal)
    {
        ["Alb"] = "colour", ["Nrm"] = "normal map", ["AO"] = "shading", ["Mtl"] = "metalness", ["Rgh"] = "roughness",
    };

    /// "Mt_Cloth_Npc_Hylia_WC_Malon_Child_Alb" -> "Young Malon – cloth texture (colour)"; others "words – texture".
    static string Texture(string stem, IReadOnlyDictionary<string, string>? game)
    {
        var t = stem.Split('_').ToList();
        string? map = t.Count > 1 && Maps.TryGetValue(t[^1], out var m) ? m : null;
        if (map != null) t.RemoveAt(t.Count - 1);
        int who = t.FindIndex(p => Categories.Contains(p));
        string kind = map != null ? $"texture ({map})" : "texture";
        if (who >= 0)
        {
            var before = t.Take(who).Where(p => p != "Mt").ToList();
            string what = before.Count > 0 ? $"{Words(string.Join("_", before)).ToLowerInvariant()} {kind}" : kind;
            return $"{Thing(string.Join("_", t.Skip(who)), game)} – {what}";
        }
        return $"{Words(string.Join("_", t))} – {kind}";
    }

    /// "EUde_EventFlowMsg-_Dm_Awake_Fire" -> "Awake Fire cutscene – voices (German)".
    static string? VoiceClips(string stem, IReadOnlyDictionary<string, string>? game)
    {
        int u = stem.IndexOf('_');
        if (u <= 0 || Language(stem[..u]) is not { } lang) return null;
        string rest = stem[(u + 1)..];
        int dash = rest.IndexOf("-_", StringComparison.Ordinal);
        string id = dash >= 0 ? rest[(dash + 2)..] : rest;
        return $"{Thing(id, game)} – voices ({lang})";
    }
}
