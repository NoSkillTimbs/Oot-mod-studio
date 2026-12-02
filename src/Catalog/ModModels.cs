namespace OotModStudio.Catalog;

/// Which model a mod shows, the way the game decides it: an actor pack's ModelInfo names the model a character draws.
/// A model swap (player swaps included) leaves the character's own model file alone and points its pack at another
/// model, so looking only for a mod's copy of the character's model file misses it (the Characters preview showed
/// plain Young Link for a mod that makes him Malon, and the Mods tab showed an animation skeleton with no mesh).
public static class ModModels
{
    /// A model file that has a mesh: not an animation, an animation set's skeleton or a model-list file.
    public static bool IsMeshModel(string romfsPath) =>
        romfsPath.StartsWith("Model/", StringComparison.Ordinal) && romfsPath.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase)
        && !romfsPath.Contains(".anim.", StringComparison.Ordinal) && !romfsPath.Contains(".Skeleton.", StringComparison.Ordinal);

    /// The model to show for a mod (the Mods tab): the model one of its actor packs points at, when the mod ships that
    /// model (the player's packs first), else its first mesh model; null when it has none.
    public static string? MainModel(Studio studio, string modFolder, IEnumerable<string> romfsFiles)
    {
        var files = romfsFiles.ToList();
        var have = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        var packs = files.Where(f => f.StartsWith("Pack/Actor/", StringComparison.Ordinal) && f.EndsWith(".pack.zs", StringComparison.Ordinal))
                         .OrderBy(f => f.Contains("/Player_", StringComparison.Ordinal) ? 0 : 1).ThenBy(f => f, StringComparer.Ordinal);
        foreach (var actor in ActorIndex.PackNames(packs))
        {
            ActorInfo? mine;
            try { mine = ActorIndex.Read(studio, actor, modFolder); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
            if (mine?.ModelProjectName is null) continue;
            string path = mine.ModelPath ?? $"Model/{mine.ModelProjectName}.{mine.FmdbName}.bfres.zs";
            if (have.Contains(path)) return path;
        }
        return files.Where(IsMeshModel).OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
    }

    /// The model <paramref name="actor"/> draws when the mod at <paramref name="modFolder"/> decides its pack (the
    /// winner of Pack/Actor/&lt;actor&gt;.pack.zs in the load order), when that differs from the game's; null when the mod
    /// leaves the actor's model as the game has it.
    public static string? RedirectedModel(Studio studio, string actor, string modFolder)
    {
        try { return Shown(studio, actor, modFolder) is { Redirected: true } s ? s.ModelPath : null; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    /// What an actor's pack says it draws, as the mod at <paramref name="modFolder"/> decides it (its own copy of the
    /// pack, else the game's), and whether that differs from the game's (<see cref="ShownModel.Redirected"/>).
    /// <param name="ModelPath">the model file (romfs path), as the pack names it</param>
    public sealed record ShownModel(string Actor, string ModelProject, string? Fmdb, string ModelPath, bool Redirected);

    /// The one reading of "which model does this mod show / is it a swap": the previews ask it through
    /// <see cref="RedirectedModel"/>, the swap code (Import.Swap.SwapFacts) adds the swap's own naming on top. Null when
    /// the pack names no model project; throws when a pack can't be read.
    public static ShownModel? Shown(Studio studio, string actor, string modFolder)
    {
        var game = ActorIndex.Read(studio, actor);
        var mine = ActorIndex.Read(studio, actor, modFolder);
        if (mine?.ModelProjectName is not { } project) return null;
        bool redirected = game == null || project != game.ModelProjectName || mine.FmdbName != game.FmdbName;
        return new ShownModel(actor, project, mine.FmdbName, mine.ModelPath ?? $"Model/{project}.{mine.FmdbName}.bfres.zs", redirected);
    }
}
