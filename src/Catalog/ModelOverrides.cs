using OotModStudio.Mods;
using OotModStudio.Scene;

namespace OotModStudio.Catalog;

public enum ModelOverrideKind
{
    /// The character shows another character's model (e.g. Malon shows Link; a swap made in the app).
    OtherCharacter,
    /// The character keeps its own model, but a mod replaces that model file (a recoloured or reworked look).
    OwnModelChanged,
}

/// How switched-on mods change what a character looks like in game.
/// <param name="ModelPath">the model the game shows for it now (romfs path)</param>
/// <param name="ShownActor">the character whose model it shows (Player_Child for Young Link), when one is known</param>
/// <param name="ShownName">"Young Link", "Saria Child", or the character's own name for a changed look</param>
/// <param name="ModRoot">the mod folder that decides it (its own copy of the pack or the model file is read from there)</param>
public sealed record ModelOverride(string Actor, ModelOverrideKind Kind, string? ModelPath, string? ModelProject, string? Fmdb,
                                   string? ShownActor, string ShownName, string ModName, string ModRoot)
{
    /// "shows Young Link (a swap)" / "its own model, changed by Malon (glow fix)".
    public string Describe() => Kind == ModelOverrideKind.OtherCharacter ? $"shows {ShownName} ({ModName})" : $"its own model, changed by {ModName}";
}

/// What the library's switched-on mods (imported ones included) do to characters' looks, the way the game will load
/// them: actor packs are merged file by file, so for each character the highest mod in the load order that changes its
/// ModelInfo decides which model it shows (who it looks like); only when no mod changes that does a mod's copy of
/// the character's own model file count (a changed look). Only characters (Npc_*) and animals are listed: the player's
/// swaps are the player variant, and equipment (tunics, weapons) has no schedule.
public static class ModelOverrides
{
    /// A mod folder, highest in the load order first.
    public sealed record ModRef(string Name, string Root);

    /// The library's switched-on mods, highest first (the load order the installer uses).
    public static IReadOnlyDictionary<string, ModelOverride> ForEnabled(Studio studio) =>
        Scan(studio, studio.Library.Mods.Where(m => m.Enabled).Select(m => new ModRef(m.Name, m.Folder)));

    /// What <paramref name="modsHighestFirst"/> do to characters' looks, by actor.
    public static IReadOnlyDictionary<string, ModelOverride> Scan(Studio studio, IEnumerable<ModRef> modsHighestFirst)
    {
        var res = new Dictionary<string, ModelOverride>(StringComparer.Ordinal);
        if (studio.Vanilla is not { } vanilla) return res;
        var mods = modsHighestFirst.Where(m => Directory.Exists(Path.Combine(m.Root, "romfs"))).ToList();
        if (mods.Count == 0) return res;
        var index = ActorIndex.For(studio);
        // characters and animals only (what the Schedules tab lists): not the player, its inventory copy, or equipment
        // (a swap can also point the Goron and Zora tunics, Armor_Adult_*, at her model)
        static bool Player(string a) => !(NpcPlaces.IsCharacter(a) || a.StartsWith("Animal_", StringComparison.Ordinal));

        // 1. who a character shows: the highest mod whose copy of its pack says another model than the game's
        foreach (var m in mods)
        {
            string packs = Path.Combine(m.Root, "romfs", "Pack", "Actor");
            if (!Directory.Exists(packs)) continue;
            foreach (var actor in ActorIndex.PackNames(Directory.EnumerateFiles(packs, "*.pack.zs").Select(f => "Pack/Actor/" + Path.GetFileName(f))))
            {
                if (Player(actor) || res.ContainsKey(actor)) continue;
                ActorInfo? game, mine;
                try { game = ActorIndex.Read(studio, actor); mine = ActorIndex.Read(studio, actor, m.Root); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
                if (game?.ModelProjectName is null || mine?.ModelProjectName is null) continue;   // not a character with a model
                if (mine.ModelProjectName == game.ModelProjectName && mine.FmdbName == game.FmdbName) continue;
                var (shownActor, shownName) = Shown(index, mine.ModelProjectName, mine.FmdbName, actor);
                var kind = shownActor == actor ? ModelOverrideKind.OwnModelChanged : ModelOverrideKind.OtherCharacter;
                res[actor] = new ModelOverride(actor, kind, mine.ModelPath ?? $"Model/{mine.ModelProjectName}.{mine.FmdbName}.bfres.zs",
                                               mine.ModelProjectName, mine.FmdbName, shownActor, kind == ModelOverrideKind.OwnModelChanged ? NpcPlaces.Character.Short(actor) : shownName, m.Name, m.Root);
            }
        }

        // 2. a changed look: the highest mod with its own copy of the character's model file (different from the game's)
        foreach (var m in mods)
        {
            string models = Path.Combine(m.Root, "romfs", "Model");
            if (!Directory.Exists(models)) continue;
            foreach (var file in Directory.EnumerateFiles(models, "*.bfres.zs"))
            {
                string name = Path.GetFileName(file);
                if (name.Contains(".anim.", StringComparison.Ordinal) || name.Contains(".Skeleton.", StringComparison.Ordinal)) continue;
                string rel = "Model/" + name;
                var users = index.ActorsUsingModel(rel).Where(a => !Player(a) && !res.ContainsKey(a)).ToList();
                if (users.Count == 0) continue;
                if (vanilla.Read(rel) is { } orig && SameBytes(file, orig)) continue;
                foreach (var actor in users)
                    res[actor] = new ModelOverride(actor, ModelOverrideKind.OwnModelChanged, rel, null, null, actor, NpcPlaces.Character.Short(actor), m.Name, m.Root);
            }
        }
        return res;
    }

    /// The character a model project belongs to: Link for the player's projects, else the plain game character showing
    /// a model of it (the swap's source).
    static (string? Actor, string Name) Shown(ActorIndex index, string project, string? fmdb, string self)
    {
        if (project == "Player_Child" || (fmdb?.Contains("Link_Child", StringComparison.Ordinal) ?? false)) return ("Player_Child", "Young Link");
        if (project == "Player_Adult" || (fmdb?.Contains("Link_Adult", StringComparison.Ordinal) ?? false)) return ("Player_Adult", "Adult Link");
        string prefix = $"Model/{project}.";
        var actors = index.Models.Where(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).SelectMany(kv => kv.Value).Distinct().ToList();
        if (actors.Contains(self)) return (self, NpcPlaces.Character.Short(self));
        var who = ActorIndex.PlainCharacter(actors, project.Contains("Adult", StringComparison.Ordinal)) ?? actors.FirstOrDefault();
        return (who, who != null ? NpcPlaces.Character.Short(who) : project);
    }

    static bool SameBytes(string file, byte[] game)
    {
        try
        {
            var info = new FileInfo(file);
            if (info.Length != game.Length) return false;
            return File.ReadAllBytes(file).AsSpan().SequenceEqual(game);
        }
        catch (IOException) { return false; }
    }
}
