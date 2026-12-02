using System.Text;
using System.Text.RegularExpressions;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Schedule;

namespace OotModStudio.Scene;

/// A placement's spawn gate: the "Presence" dictionary of a placed actor in a scene file
/// ({ FlagName, IsNegation, IsCheckLazy }). The actor is created only while the game-data flag
/// <see cref="Flag"/> is set (unset when <see cref="Negated"/>). An actor without Presence is always created.
/// Read from the data: 2,793 placed actors in the game's 159 scene files carry one, always with exactly these three keys.
public sealed record PresenceGate(string Flag, bool Negated, bool Lazy)
{
    /// The gate in plain words ("Malon appears: Market"), from <see cref="ConditionWords"/>.
    public string Words => ConditionWords.Phrase(Flag, Negated).Text;
    /// The exact gate as the file has it.
    public string Exact => (Negated ? "not " : "") + Flag;
    /// A schedule table whose condition is this gate (same flag, same negation).
    public bool Matches(ScheduleTable t) => t.Index >= 0 && t.Condition == Flag && t.Reverse == Negated;

    public static PresenceGate? Of(Dictionary<string, object?> actor) =>
        actor.GetValueOrDefault("Presence") is Dictionary<string, object?> p && p.GetValueOrDefault("FlagName") is string f && f.Length > 0
            ? new PresenceGate(f, p.GetValueOrDefault("IsNegation") is true, p.GetValueOrDefault("IsCheckLazy") is true) : null;

    public Dictionary<string, object?> ToByml() => new(StringComparer.Ordinal) { ["FlagName"] = Flag, ["IsCheckLazy"] = Lazy, ["IsNegation"] = Negated };
}

/// One scene file (Banc/&lt;Area&gt;/&lt;Scene&gt;.bcett.byml.zs, zstd BYML) and the rules for editing its actors.
///
/// What a scene file holds (read from the game's 159 files): "Actors" (every placed actor: Gyaml = the actor name,
/// Hash = its u64 instance id, Phive.Placement.ID = the same id, SRTHash, Translate/Rotate[/Scale], Links, optional
/// Name, Presence, Dynamic, MoveRadius, …), "AiGroups" (an AI logic module, Logic/&lt;…&gt;.logic.module.ainb, with
/// "References" to instances by Hash and by an instance name such as "Npc_Hylia_Malon_Child_2847"),
/// "FarDeleteGroups" and "SimultaneousGroups" (lists of instance hashes created and deleted together, sorted),
/// "Rails", "PhiveHeader", "FilePath".
/// Rules found in the data:
///   Hash is unique per file (120,598 distinct ids over 120,834 placements; the 221 repeats are between files),
///   and Phive.Placement.ID always equals Hash (0 exceptions).
///   Every Link's Dst is an actor of the same file (12,176 links, 0 elsewhere): links never cross files.
///   SRTHash follows the transform: actors sharing an SRTHash in a file have the same transform in 436 of 467
///   groups (the rest differ in the last float digits), so a copy at the same spot keeps it; the formula is not known.
/// <see cref="BymlDoc"/> writes these files back byte for byte, so an edit changes only what it changes.
public static partial class Banc
{
    public const string Prefix = "Banc/";
    public const string Suffix = ".bcett.byml.zs";

    /// "Market/Market_Child_Static" -> "Banc/Market/Market_Child_Static.bcett.byml.zs".
    public static string PathOf(string scene) => Prefix + scene + Suffix;
    public static string SceneOf(string path) => path.StartsWith(Prefix, StringComparison.Ordinal) && path.EndsWith(Suffix, StringComparison.Ordinal) ? path[Prefix.Length..^Suffix.Length] : path;

    /// The game's scene files (romfs paths), sorted.
    public static List<string> Paths(Studio studio) =>
        (studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed (Settings: game .nup or romfs)."))
            .Paths.Where(p => p.StartsWith(Prefix, StringComparison.Ordinal) && p.EndsWith(Suffix, StringComparison.Ordinal) && !p.Contains("/BancBasedResource/", StringComparison.Ordinal))
            .OrderBy(p => p, StringComparer.Ordinal).ToList();

    /// A scene in plain words: "Market/Market_Child_Static" -> "Market (child)", "HyruleCastle/HyruleCastle_Static"
    /// -> "Hyrule Castle", "ZoraDomain/ZoraDomain_Child_Static" -> "Zora Domain (child)".
    public static string Plain(string scene)
    {
        string file = scene.Split('/')[^1];
        var parts = file.Split('_').Where(p => p is not ("Static" or "Dynamic")).ToList();
        string? age = parts.Remove("Child") ? "child" : parts.Remove("Adult") ? "adult" : null;
        string words = string.Join(" ", parts.Select(p => Text.CamelCase.Spaced(p, Text.CamelBreaks.Acronyms)));
        return age != null ? $"{words} ({age})" : words;
    }

    /// The scene as a mod has it (its copy, else the game's), parsed.
    public sealed record SceneFile(string Scene, string RomfsPath, Dictionary<string, object?> Doc, ushort Version, byte[] Plain, string? ReadFromMod);

    public static SceneFile Read(Studio studio, string scene, string? modRoot)
    {
        string path = PathOf(scene);
        var f = ModdedRomfs.Read(studio, path, modRoot) ?? throw new FileNotFoundException($"Neither the mod nor the game has {path}.");
        var doc = BymlDoc.Parse(f.Plain, out var ver) as Dictionary<string, object?> ?? throw new InvalidDataException(path + " is not a scene file.");
        return new SceneFile(scene, path, doc, ver, f.Plain, f.ModRoot);
    }

    // ------------------------------------------------------------------ actors

    public static List<object?> ActorList(Dictionary<string, object?> doc) => doc.GetValueOrDefault("Actors") as List<object?> ?? throw new InvalidDataException("The scene has no Actors list.");
    public static IEnumerable<Dictionary<string, object?>> Actors(Dictionary<string, object?> doc) => (doc.GetValueOrDefault("Actors") as List<object?> ?? []).OfType<Dictionary<string, object?>>();
    public static ulong HashOf(Dictionary<string, object?> a) => a.GetValueOrDefault("Hash") is ulong h ? h : 0;
    public static string NameOf(Dictionary<string, object?> a) => a.GetValueOrDefault("Gyaml") as string ?? "";
    public static Dictionary<string, object?>? Actor(Dictionary<string, object?> doc, ulong hash) => Actors(doc).FirstOrDefault(a => HashOf(a) == hash);
    public static bool IsAnchor(string actor) => actor.StartsWith("Anchor", StringComparison.Ordinal) || actor == "DestinationAnchor";

    public static IEnumerable<Dictionary<string, object?>> Links(Dictionary<string, object?> a) => (a.GetValueOrDefault("Links") as List<object?> ?? []).OfType<Dictionary<string, object?>>();
    public static IEnumerable<ulong> LinkTargets(Dictionary<string, object?> a) => Links(a).Select(l => l.GetValueOrDefault("Dst") is ulong d ? d : 0).Where(d => d != 0);

    /// Every u64 that names an instance in the file: hashes, link ends, group members, AI references.
    static HashSet<ulong> UsedIds(Dictionary<string, object?> doc)
    {
        var used = new HashSet<ulong>();
        void Walk(object? o)
        {
            switch (o)
            {
                case Dictionary<string, object?> d: foreach (var v in d.Values) Walk(v); break;
                case List<object?> l: foreach (var v in l) Walk(v); break;
                case ulong u: used.Add(u); break;
            }
        }
        Walk(doc);
        return used;
    }

    /// A new instance id: a random u64 that no value of the file uses (so it collides with no hash, link, group or
    /// AI reference). Ids are random-looking in the game's files; the generator is not known.
    public static ulong NewHash(Dictionary<string, object?> doc, Random? random = null, ISet<ulong>? alsoAvoid = null)
    {
        var used = UsedIds(doc);
        random ??= Random.Shared;
        while (true)
        {
            ulong h = (ulong)random.NextInt64(long.MinValue, long.MaxValue);
            if (h > 0x0010_0000_0000_0000UL && !used.Contains(h) && (alsoAvoid == null || !alsoAvoid.Contains(h))) return h;
        }
    }

    /// The group lists ("FarDeleteGroups", "SimultaneousGroups") that hold a hash.
    public static IEnumerable<List<object?>> GroupsWith(Dictionary<string, object?> doc, ulong hash)
    {
        foreach (var key in new[] { "FarDeleteGroups", "SimultaneousGroups" })
            if (doc.GetValueOrDefault(key) is List<object?> groups)
                foreach (var g in groups.OfType<List<object?>>())
                    if (g.Any(x => x is ulong u && u == hash)) yield return g;
    }

    /// Adds a hash to a group list where it sorts (the game's lists are in ascending order).
    public static void AddSorted(List<object?> group, ulong hash)
    {
        if (group.Any(x => x is ulong u && u == hash)) return;
        int at = group.FindIndex(x => x is ulong u && u > hash);
        group.Insert(at < 0 ? group.Count : at, hash);
    }

    /// The AI groups that name a hash: (logic module, instance name).
    public static IEnumerable<(Dictionary<string, object?> Group, Dictionary<string, object?> Reference)> AiReferences(Dictionary<string, object?> doc, ulong hash)
    {
        if (doc.GetValueOrDefault("AiGroups") is not List<object?> groups) yield break;
        foreach (var g in groups.OfType<Dictionary<string, object?>>())
            foreach (var r in (g.GetValueOrDefault("References") as List<object?> ?? []).OfType<Dictionary<string, object?>>())
                if (r.GetValueOrDefault("Reference") is ulong u && u == hash) yield return (g, r);
    }

    public static float[] Vec(object? o) => o is List<object?> l && l.Count >= 3 ? [Byml.Float(l[0]) ?? 0, Byml.Float(l[1]) ?? 0, Byml.Float(l[2]) ?? 0] : [0, 0, 0];
}
