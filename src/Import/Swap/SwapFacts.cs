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

    /// The character swap the mod holds for <paramref name="actor"/> (its pack shows Swap_&lt;actor&gt;): the model project
    /// its new model is in (the source's own), or null.
    public static string? Character(Studio studio, string modRoot, string actor, List<string>? notes = null) =>
        !ModelSwap.IsPlayer(actor) && Shown(studio, actor, modRoot, notes) is { Redirected: true } s && s.Fmdb == ModelSwap.FmdbFor(actor) ? s.ModelProject : null;

    /// The game character a player swap in a mod was made from (the plain actor showing a model of its project).
    public static string? SourceOf(Studio studio, SwappedPlayer swap) =>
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
    public string NewModel => ResourcePaths.Model(ModelProject, Fmdb);
}
