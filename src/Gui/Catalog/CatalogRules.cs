using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

/// The Characters and Items lists' rules, apart from any window: how characters are grouped and labelled, what the
/// search box and the group filter keep, which Link's equipment numbers a character borrows, which bone stands in
/// for a missing attachment bone, and which rows a clip list shows.
public static class CatalogRules
{
    /// Characters are grouped Humanoids → Creatures → Enemies (and listed in that order).
    public static (int Rank, string Group) CharacterGroup(CatalogEntry e) => e.Category switch
    {
        "Player" => (0, "Humanoid"),
        var c when c.StartsWith("Npc", StringComparison.Ordinal) => (1, "Humanoid"),
        "Animal" or "Horse" or "Horse tack" => (2, "Creature"),   // tack fell to "Other", so the Creatures filter hid it
        "Enemy" => (3, "Enemy"),
        "MiniBoss" => (4, "Enemy"),
        "Boss" => (5, "Enemy"),
        _ => (6, "Other"),
    };

    /// A horse's tack: the mane, reins and saddle models of the Horse_* archives (category "Horse tack"). The game
    /// names Epona's "Horse_Link_Mane", "Horse_Link_Saddle_06"…, so they read "Link Mane", "Link Saddle 6", but they
    /// are the horse's parts, never Link's.
    public static bool IsHorseTack(CatalogEntry e) =>
        e.Category == "Horse tack" || LinkModels.IsHorseTack(e.Archive);

    /// An entry listed under "Link": his own models (Player_*, a model named Link), or one whose name says Link.
    /// A horse and its tack are not, whatever they are called ("Link Mane", "Link Reins", "Link Saddle"
    /// sat in the Link section, because only the category "Horse" was exempt and theirs is "Horse tack").
    public static bool IsLinkEntry(CatalogEntry e) =>
        e.Category == "Player" || LinkModels.IsLinkFile($"{e.Archive}.{e.ModelName}.bfres")
        || (e.Category != "Horse" && !IsHorseTack(e) && LinkModels.IsLinkDisplay(e.DisplayName));

    /// The horse a piece of tack belongs to, so the lists show it with that horse: the horse named in the tack's
    /// archive (Horse_Ganondorf_… -> Animal_Horse_Ganondorf; Horse_Link_… is Epona's, Link's horse), the adult before
    /// the young one; else the first horse. Null when the catalog has no horse.
    public static CatalogEntry? HorseOf(IEnumerable<CatalogEntry>? entries, CatalogEntry tack)
    {
        if (entries == null) return null;
        var horses = entries.Where(h => h.Category == "Horse").OrderBy(h => h.Archive, StringComparer.Ordinal).ToList();
        var t = tack.Archive.Split('_');
        string owner = t.Length > 1 ? t[1] : "";
        if (owner == "Link") owner = "Epona";
        return horses.FirstOrDefault(h => owner.Length > 0 && h.Archive.Contains("_" + owner, StringComparison.Ordinal)) ?? horses.FirstOrDefault();
    }

    /// The Type column of the Characters list: "Humanoid · Link", "Humanoid · Hylian", "Enemy · Boss".
    public static string TypeLabel(CatalogEntry e)
    {
        var (_, g) = CharacterGroup(e);
        string sub = e.Category switch
        {
            "Player" => "Link", "Npc" => "", "MiniBoss" => "Mini-boss", "Boss" => "Boss", "Enemy" => "", "Animal" => "Animal", "Horse" => "Horse",
            var c when c.StartsWith("Npc ", StringComparison.Ordinal) => c[4..] switch { "Hylia" => "Hylian", var r => r },
            var c => c,
        };
        return sub.Length > 0 ? $"{g} · {sub}" : g;
    }

    public const string AllGroups = "All";

    /// The group an entry is filtered under: Humanoids / Creatures / Enemies for characters; for the Items list,
    /// the kind with its category ("Weapon · Sword") when the list mixes kinds, else the category alone.
    public static string GroupOf(CatalogEntry e, bool characters, bool mixedKinds = true) =>
        characters ? CharacterGroup(e).Group switch { "Enemy" => "Enemies", var g => g + "s" }   // "Enemys" never matched the filter's "Enemies"
        : !mixedKinds ? e.Category
        : e.Kind.ToString() + (e.Category.Length > 0 && e.Category != e.Kind.ToString() ? " · " + e.Category : "");

    /// The groups the filter offers, "All" first.
    public static List<string> Groups(IEnumerable<CatalogEntry> entries, CatalogKind[] kinds, bool characters)
    {
        var res = new List<string> { AllGroups };
        if (characters) res.AddRange(["Humanoids", "Creatures", "Enemies"]);
        else res.AddRange(entries.Where(e => kinds.Contains(e.Kind)).Select(e => GroupOf(e, false, kinds.Length > 1)).Distinct().Order());
        return res;
    }

    /// The rows of a catalog list: entries of the list's kinds that have a model, in the chosen group, sorted the
    /// way the list shows them (characters: humanoids with Link first, then creatures, then enemies; items: by kind).
    /// <paramref name="found"/> is the whole catalog or what the search box found.
    public static List<CatalogEntry> Filter(IEnumerable<CatalogEntry> found, CatalogKind[] kinds, string group, bool characters)
    {
        var q = found.Where(e => kinds.Contains(e.Kind) && e.Error == null && e.ModelPaths.Count > 0)
                     .Where(e => group == AllGroups || GroupOf(e, characters) == group || (!characters && GroupOf(e, false, false) == group));
        return (characters ? q.OrderBy(e => CharacterGroup(e).Rank) : q.OrderBy(e => e.Kind)).ThenBy(e => LinkModels.IsDarkLink(e.DisplayName)).ThenBy(e => e.DisplayName).ToList();
    }

    /// Text of the Type / Kind column, with the mark for an entry an enabled mod changes.
    public static string KindLabel(CatalogEntry e, bool characters, bool modded) => (characters ? TypeLabel(e) : e.Kind.ToString()) + (modded ? " · modded" : "");

    /// The model file of an entry the game loads packed (.bfres.zs), else its first file.
    public static string? ModelPath(CatalogEntry e) => e.ModelPaths.FirstOrDefault(p => p.EndsWith(".zs", StringComparison.Ordinal)) ?? e.ModelPaths.FirstOrDefault();

    public static string ShortArchive(string name) => name.Replace("_Animation", "").Replace("Player_Adult_", "Adult ").Replace("Player_Child_", "Child ");

    // ------------------------------------------------------------------ equipment

    /// Equipment data exists for Link only; everyone else borrows the closest Link's numbers: Young Link's below
    /// a pelvis height of 0.7 m, Adult Link's otherwise.
    /// <paramref name="playOnId"/> is the "Play on" character ("" = the selected one).
    public static string EquipUser(string playOnId, string? selectedId, float? pelvisHeight)
    {
        string id = playOnId.Length > 0 ? playOnId : selectedId ?? "";
        if (id.StartsWith("Player_Child", StringComparison.Ordinal)) return "Player_Child";
        if (id.StartsWith("Player_", StringComparison.Ordinal)) return "Player_Adult";
        return pelvisHeight is < 0.7f ? "Player_Child" : "Player_Adult";
    }

    /// Characters without Link's attachment bones get the nearest equivalent.
    static readonly Dictionary<string, string[]> BoneFallbacks = new()
    {
        ["Weapon_L"] = ["Wrist_L", "Hand_L"], ["Weapon_R"] = ["Wrist_R", "Hand_R"],
        ["Pod_A"] = ["Spine_2", "Spine_1"], ["Pod_B"] = ["Waist", "Spine_1"], ["Head"] = ["Head_2", "Neck"],
    };

    /// The bone equipment hangs on: the one asked for, else its stand-in (noted), else the one asked for (noted missing).
    public static string ResolveBone(Func<string, bool> hasBone, string bone, List<string> notes)
    {
        if (hasBone(bone)) return bone;
        foreach (var alt in BoneFallbacks.GetValueOrDefault(bone, []))
            if (hasBone(alt)) { notes.Add($"No {bone} bone here, so {alt} stands in (the import pipeline adds the real attachment bones)."); return alt; }
        notes.Add($"No {bone} bone on this model.");
        return bone;
    }

    public static string ResolveBone(PreviewModel m, string bone, List<string> notes) => ResolveBone(b => m.Bone(b) >= 0, bone, notes);

    // ------------------------------------------------------------------ clip lists

    /// The rows of a clip list: clips matching the search, without the ones that stretch the model when those are
    /// hidden (the one playing stays), imported ones first, then the character's own sets, cutscenes last.
    public static List<ClipRef> ClipRows(IEnumerable<ClipRef> clips, string search, Func<ClipRef, bool> imported, Func<ClipRef, bool>? stretches = null, ClipRef? keep = null)
    {
        string q = search.Trim();
        return clips.Where(r => q.Length == 0 || r.Clip.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .Where(r => stretches == null || r == keep || !stretches(r))
                    .OrderBy(r => !imported(r)).ThenBy(r => r.Archive.Cutscene != null).ThenBy(r => r.Archive.Name).ThenBy(r => r.Clip.Name).ToList();
    }

    /// Splits rows over the list's two tabs (0 = the game's clips, 1 = ones mods added; null = no tabs) and counts both.
    public static (List<ClipRef> Rows, int Base, int Imported) OnTab(List<ClipRef> rows, int? tab, Func<ClipRef, bool> imported)
    {
        int imp = rows.Count(imported);
        var shown = tab switch { 0 => rows.Where(r => !imported(r)).ToList(), 1 => rows.Where(imported).ToList(), _ => rows };
        return (shown, rows.Count - imp, imp);
    }

    // ------------------------------------------------------------------ the mod a character's files go into

    /// How strongly a mod looks like the one holding a character: named after it (4), a build record of its model
    /// (2), the model file itself (1).
    public static int HoldingScore(ModTarget mod, string displayName, string modelRomfs)
    {
        var words = displayName.Split(' ', '(', ')').Where(w => w.Length > 2 && w is not ("Young" or "Adult"));
        int sc = 0;
        if (words.Any(w => mod.Name.Contains(w, StringComparison.OrdinalIgnoreCase))) sc += 4;     // "Link" for Young Link
        try
        {
            string rec = Path.Combine(mod.Root, ".imports.json");
            if (File.Exists(rec) && File.ReadAllText(rec).Contains("\"" + modelRomfs + "\"")) sc += 2;
            if (File.Exists(mod.FileFor(modelRomfs))) sc += 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return sc;
    }

    /// The mod that already holds a build of this character (score 3 or more: named after it and more, or a
    /// record plus the file), best first; null when none does. Ties go to the earlier mod.
    public static ModTarget? ModHolding(IEnumerable<ModTarget> mods, string displayName, string? modelRomfs)
    {
        if (modelRomfs == null) return null;
        return mods.Select(m => (m, sc: HoldingScore(m, displayName, modelRomfs))).Where(x => x.sc >= 3)
                   .OrderByDescending(x => x.sc).Select(x => x.m).FirstOrDefault();
    }
}
