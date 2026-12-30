using System.IO;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Anim;

/// The model a motion is fitted to and judged on: the one the mod shows, not the game's. A motion written with the game
/// character's bone lengths pulls an imported model's joints apart (fingers, arms and back a third too long), and a
/// stretch check against the game's model calls that 0 %.
public static class ShownModel
{
    /// The model file (a path on disk, or the romfs path of the game's own) the character of <paramref name="gameModel"/>
    /// shows in the mod.
    public static string PathOf(Studio studio, string gameModel, string? modRoot)
    {
        if (string.IsNullOrWhiteSpace(modRoot) || File.Exists(gameModel)) return gameModel;
        if (ModdedRomfs.Override(modRoot, gameModel) is { } own) return own;
        foreach (var actor in ActorIndex.For(studio).ActorsUsingModel(gameModel))
            if (ModModels.RedirectedModel(studio, actor, modRoot) is { } other) return ModdedRomfs.Override(modRoot, other) ?? other;
        return gameModel;
    }

    /// The model a clip of <paramref name="set"/> must fit in the mod: the one shown, unless the game fits that set itself
    /// while it plays (a game character swapped in: the pack marks the set as retargeted from the old skeleton). A clip
    /// fitted there would be fitted twice, so it stays in the game character's proportions.
    public static string FittedTo(Studio studio, string gameModel, string set, string? modRoot)
    {
        string shown = PathOf(studio, gameModel, modRoot);
        if (shown == gameModel || !Retargeted(studio, ActorIndex.For(studio).ActorsUsingModel(gameModel), set, modRoot!)) return shown;
        // an import's retargeted set names the import itself as its skeleton: the game's fit changes nothing there
        string project = Path.GetFileName(set).Split('.')[0];
        if (ModdedRomfs.Override(modRoot, ResourcePaths.Skeleton(project)) is not { } skeleton) return gameModel;
        var a = AnimImporter.LoadModel(studio, skeleton); var b = AnimImporter.LoadModel(studio, shown);
        return new[] { "Head", "Arm_2_L", "Leg_2_L" }.All(n => a.Bone(n) is var i and >= 0 && b.Bone(n) is var j and >= 0
            && System.Numerics.Vector3.Distance(a.Bones[i].BindWorld.Translation, b.Bones[j].BindWorld.Translation) < 0.002f) ? shown : gameModel;
    }

    static bool Retargeted(Studio studio, IEnumerable<string> actors, string set, string modRoot)
    {
        foreach (var actor in actors)
        {
            if (ModdedRomfs.Read(studio, ResourcePaths.ActorPack(actor), modRoot) is not { } pack) continue;
            var files = Containers.GameSarc.Read(pack.Plain);
            if ((ActorPacks.Merged(files, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") as Dictionary<string, object?>)?.GetValueOrDefault("AnimationRef") is not string at
                || ActorPacks.Merged(files, ResourcePaths.Member(at))?.GetValueOrDefault("AnimationResources") is not List<object?> entries) continue;
            foreach (var e in entries.OfType<Dictionary<string, object?>>())
                if (e.GetValueOrDefault("ModelProjectName") is string mp && ResourcePaths.AnimArchive(mp) == set) return e.GetValueOrDefault("IsRetarget") is true;
        }
        return false;   // a cutscene's set: played as stored
    }

    /// For a mod's copy of a game set: the game character it belongs to and the model its clips are fitted to there; null
    /// when they are as the game has them.
    public static (string Game, string Fitted)? FittedSet(Studio studio, string set, string modRoot)
    {
        var index = ActorIndex.For(studio); string project = Path.GetFileName(set).Split('.')[0];
        var models = index.Actors.Values.Where(a => a.AnimationResources.Contains(project)).Select(a => a.ModelPath).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        // a cutscene's: named after the character at the end
        if (models.Count == 0)
            models = [.. index.Actors.Values.Where(a => a.ModelPath != null).SelectMany(a => new[] { (Name: a.ModelProjectName ?? a.Name, a.ModelPath), (a.Name, a.ModelPath) })
                .Where(x => project.EndsWith("_" + x.Name, StringComparison.Ordinal)).OrderByDescending(x => x.Name.Length).Take(1).Select(x => x.ModelPath!)];
        foreach (var m in models)
            if (FittedTo(studio, m, set, modRoot) is var to && to != m) return (m, to);
        return null;
    }

    /// The game's set as an import's build puts it in the mod: every clip fitted to <paramref name="to"/>.
    /// <param name="clip">only this one, the others as the game has them (null: all)</param>
    public static byte[] GameSetFitted(Studio studio, string set, string gameModel, string to, string modRoot, string? clip = null)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed.");
        byte[] Plain(string p) => studio.Game.Decompress(van.Read(p) ?? throw new FileNotFoundException($"{p} isn't in the game files."), p);
        var build = BuildRecords.ForMod(modRoot).GetValueOrDefault(gameModel)?.Build; var turns = ImportSettings.HandTurnsOf(build); bool import = build?.Fit == "own shape";   // as the build was made: a swap's record names another
        string from = import ? Swap.ClipBody.Of(studio, set, gameModel) : Swap.ClipBody.Named(studio, set, gameModel);
        return Swap.CutsceneRetarget.Bake(Plain(set), AnimImporter.LoadModel(studio, from), AnimImporter.LoadModel(studio, to), out _, importedFace: true, turns: turns, only: clip == null ? null : new HashSet<string>(StringComparer.Ordinal) { clip },
            import: import);
    }

    /// The set that character plays in the mod: the mod's own copy when it points the character at one (an import or a swap
    /// of somebody whose set others share); a clip written into the game's set would never play.
    public static string SetOf(Studio studio, string gameModel, string set, string? modRoot)
    {
        if (string.IsNullOrWhiteSpace(modRoot) || File.Exists(gameModel)) return set;
        var played = PlayedSets.For(studio, modRoot).Where(set, ActorIndex.For(studio).ActorsUsingModel(gameModel));
        return played.Redirected && ModdedRomfs.Override(modRoot, played.Path) != null ? played.Path : set;
    }

    /// The pictures of <see cref="PathOf"/>'s model: the mod's, else the game's.
    public static Preview.Textures.TextureLibrary Textures(Studio studio, string? modRoot) =>
        new(rel => ModdedRomfs.Override(modRoot, rel) is { } f ? File.ReadAllBytes(f) : studio.Vanilla?.Read(rel), (d, p) => studio.Game.Decompress(d, p))
        { StampOf = rel => ModdedRomfs.Override(modRoot, rel) != null ? ModdedRomfs.Stamp(studio, rel, modRoot) : "" };

    /// Clips kept from a mod's earlier set, fitted to the model that goes in now when they were made for another one: such a
    /// clip stretches <paramref name="now"/> and fits one of <paramref name="madeFor"/> (the mod's model before, the
    /// game's). A clip that fits stays byte for byte.
    public static byte[] Refit(byte[] set, IEnumerable<string> clips, PreviewModel now, IEnumerable<PreviewModel> madeFor, List<string> notes, string setName)
    {
        var arc = AnimationArchive.Load(set); var models = madeFor.ToList();
        var from = new Dictionary<PreviewModel, HashSet<string>>();
        float Off(SkeletalClip c, PreviewModel m) => ClipHealth.Distortion(c, ClipBinding.Same(c, m), m);
        foreach (var name in clips)
        {
            if (arc.FindSkeletal(name) is not { } c || Off(c, now) is var off && off <= Slight) continue;
            if (models.Select(m => (Model: m, Off: Off(c, m))).OrderBy(x => x.Off).FirstOrDefault() is not { Model: { } best } made || made.Off > off / 2) continue;
            if (!from.TryGetValue(best, out var l)) from[best] = l = new(StringComparer.Ordinal);
            l.Add(name);
        }
        foreach (var (m, l) in from)
        {
            set = Swap.CutsceneRetarget.Bake(set, m, now, out _, importedFace: true, only: l, import: true);
            notes.Add($"{setName}: {l.Count} changed animation(s) were made for a model of other proportions, fitted to this one ({string.Join(", ", l.Order(StringComparer.Ordinal))})");
        }
        return set;
    }

    /// Below this a clip's own small slides (a shoulder's) explain the difference.
    const float Slight = 0.05f;
}
