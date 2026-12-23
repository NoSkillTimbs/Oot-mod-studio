using OotModStudio.Catalog;
using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// Which swaps a mod holds (GLOSSARY: swap), read from its packs without planning anything. One answer, built on
/// <see cref="ModModels.Shown"/> (the model a mod's pack makes an actor draw, the way the game and the preview read
/// it), with the swap's own naming on top:
///  * a player swap: the player's pack shows Player_&lt;Name&gt;_&lt;Kind&gt; in another character's model project;
///  * a character swap: a character's pack shows Swap_&lt;actor&gt; (<see cref="ModelSwap.FmdbFor"/>).
/// The equipment position (<see cref="EquipmentOffsets"/>) and the standalone export (<see cref="StandaloneExport.Detect"/>)
/// ask here; the Characters and Mods previews ask <see cref="ModModels"/> directly (any pack pointed at another model).
public static class SwapFacts
{
    /// The player swap the mod holds for <paramref name="player"/>, or null (none, or its pack can't be read: the
    /// reason goes in <paramref name="notes"/>).
    public static SwappedPlayer? Player(Studio studio, string modRoot, string player, List<string>? notes = null)
    {
        if (studio.Vanilla == null || !ModelSwap.IsPlayer(player) || Shown(studio, player, modRoot, notes) is not { Redirected: true } s) return null;
        string suffix = player == "Player_Adult" ? "_Adult" : "_Child";
        if (s.Fmdb is not { } fmdb || s.ModelProject == player || fmdb == player
            || !fmdb.StartsWith("Player_", StringComparison.Ordinal) || !fmdb.EndsWith(suffix, StringComparison.Ordinal) || fmdb.Length <= "Player_".Length + suffix.Length) return null;
        return new SwappedPlayer(player, s.ModelProject, fmdb, fmdb["Player_".Length..^suffix.Length]);
    }

    /// The other body the mod puts on <paramref name="player"/>: a swap (<see cref="Player"/>), or an imported model,
    /// which is in the player's own project under a name of its own (<see cref="ModelSwap.ImportFmdb"/>).
    public static SwappedPlayer? Body(Studio studio, string modRoot, string player, List<string>? notes = null)
    {
        if (Player(studio, modRoot, player, notes) is { } swap) return swap;
        if (studio.Vanilla == null || !ModelSwap.IsPlayer(player) || Shown(studio, player, modRoot, notes) is not { Redirected: true } s) return null;
        return s.ModelProject == player && s.Fmdb == ModelSwap.ImportFmdb(player) ? new SwappedPlayer(player, player, s.Fmdb, ImportedName(modRoot, player)) : null;
    }

    /// What the import was made from, in words: its file's name up to the first " - ".
    static string ImportedName(string modRoot, string player)
    {
        string? file = null;
        try { file = BuildRecords.ForMod(modRoot).GetValueOrDefault(ResourcePaths.Model(player, player))?.Build?.Source; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        string name = file == null ? "" : Path.GetFileNameWithoutExtension(file);
        int cut = name.IndexOf(" - ", StringComparison.Ordinal);
        return (cut > 0 ? name[..cut] : name).Trim() is { Length: > 0 } n ? n : "the imported model";
    }

    /// Whether <paramref name="modelPath"/> (a mod's model the player is pointed at) is an import whose animation sets the
    /// mod ships fitted to it: they play as stored, not retargeted again. Imports from before that kept the game's skeleton
    /// beside their sets; a fitted one has none, or the model itself.
    public static bool PlaysFitted(string modRoot, string modelPath, Preview.PreviewModel model, Func<byte[], string, byte[]> unpack)
    {
        if (!modelPath.Contains($".Player_{ModelSwap.ImportName}_", StringComparison.Ordinal)) return false;
        string dir = Path.Combine(modRoot, "romfs", "Model");
        if (!Directory.Exists(dir) || Directory.EnumerateFiles(dir, ModelSwap.ImportName + "__*.Skeleton.bfres.zs")
                // this player's own first: a mod may hold an import for both of them
                .OrderByDescending(f => Path.GetFileName(f).Contains(modelPath.Contains("_Child.", StringComparison.Ordinal) ? "_Child_" : "_Adult_", StringComparison.Ordinal))
                .ThenBy(f => f, StringComparer.Ordinal).FirstOrDefault() is not { } file) return true;
        try
        {
            var skeleton = Preview.PreviewModelLoader.Load(unpack(File.ReadAllBytes(file), "Model/" + Path.GetFileName(file)));
            return new[] { "Head", "Arm_2_L", "Leg_2_L" }.All(n => skeleton.Bone(n) is var a and >= 0 && model.Bone(n) is var b and >= 0
                && System.Numerics.Vector3.Distance(skeleton.Bones[a].BindWorld.Translation, model.Bones[b].BindWorld.Translation) < 0.002f);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return true; }
    }

    /// The character swap the mod holds for <paramref name="actor"/> (its pack shows Swap_&lt;actor&gt;): the model project
    /// its new model is in (the source's own), or null.
    public static string? Character(Studio studio, string modRoot, string actor, List<string>? notes = null) =>
        !ModelSwap.IsPlayer(actor) && Shown(studio, actor, modRoot, notes) is { Redirected: true } s && s.Fmdb == ModelSwap.FmdbFor(actor) ? s.ModelProject : null;

    /// The game character a player swap in a mod was made from (the plain actor showing a model of its project).
    public static string? SourceOf(Studio studio, SwappedPlayer swap) => swap.Imported ? null :
        ModelSwap.IsPlayer(swap.ModelProject) ? swap.ModelProject : CharacterOf(ActorIndex.For(studio), swap.ModelProject, swap.Name, swap.Player == "Player_Adult");

    /// The game character whose model project is <paramref name="project"/>: the plain one among the actors showing a
    /// model of that project, one whose short name is <paramref name="name"/> first.
    public static string? CharacterOf(ActorIndex index, string project, string? name, bool adult)
    {
        string prefix = $"Model/{project}.";
        var actors = index.Models.Where(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).SelectMany(kv => kv.Value).Distinct().ToList();
        if (name != null && ActorIndex.PlainCharacter(actors.Where(a => ModelSwap.NameOf(a) == name), adult) is { } exact) return exact;
        return ActorIndex.PlainCharacter(actors, adult);
    }

    /// What the mod's own copy of the actor's pack shows (null when the mod has no copy, or it can't be read).
    static ModModels.ShownModel? Shown(Studio studio, string actor, string modRoot, List<string>? notes)
    {
        string pack = ResourcePaths.ActorPack(actor);
        if (ModdedRomfs.Override(modRoot, pack) == null) return null;
        try { return ModModels.Shown(studio, actor, modRoot); }
        catch (Exception e) { notes?.Add($"{pack} couldn't be read ({e.Message})"); return null; }
    }
}

/// A player swap found in a mod: the player shows <paramref name="Fmdb"/> in <paramref name="ModelProject"/> (the
/// source character's own model project).
public sealed record SwappedPlayer(string Player, string ModelProject, string Fmdb, string Name)
{
    /// The player's own project holds the model: one imported onto him, made from no game character.
    public bool Imported => ModelProject == Player;
    public string NewModel => ResourcePaths.Model(ModelProject, Fmdb);
}
