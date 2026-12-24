using OotModStudio.Catalog;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Import.Anim;

/// The animation sets an actor names in its AnimationParam (each entry's ModelProjectName, in order), as the game has
/// them and as one mod has them: the seam <see cref="PlayedSets"/> reads through. The app reads the game dump and a
/// mod folder (<see cref="PlayedSets.For(Studio, string)"/>); tests give fake documents (<see cref="PackParams"/>) or
/// plain lists.
public interface IAnimationParams
{
    /// The actor's sets as the game has them; null when the game has no such actor (or it names no sets).
    IReadOnlyList<string>? Game(string actor);
    /// The actor's sets as the mod's own copy of its pack has them; null when the mod has no copy of the pack.
    IReadOnlyList<string>? Mod(string actor);
    /// The actors whose pack (Pack/Actor/&lt;actor&gt;.pack.zs) the mod ships.
    IEnumerable<string> ModActors { get; }
}

/// Which animation set a character actually plays in a mod. A character swap points
/// the target's AnimationResources at renamed copies of its sets (Player_Adult_01_Animation becomes
/// Malon__Adult_01_Animation: the copy is what the swapped character plays) and leaves the game's set at the game's
/// path, which that character then no longer plays. This module is the one place that knows the redirect:
///  * <see cref="InMod.Where"/>: for one of a character's game sets, the set it plays in a mod, and so where a clip
///    swap must be written (the clip swap, the restore and the marks ask it);
///  * <see cref="InLoadOrder"/>: the same for a load order, where the winning copy of the actor's pack decides (the
///    lists and the install plan's check ask it);
///  * <see cref="Kinds"/>: what each clip of the played set is (the game's, swapped and recorded, baked by a swap,
///    imported), on fingerprints, so the marks need no game dump to be tested.
/// A swap's copy leaves some tracks unbound (<see cref="UnboundSuffix"/>, Import.Swap.SwapTracks): a clip written into
/// the copy leaves the same tracks out (<see cref="LeaveOut"/>), and is compared with the game's clip with them named
/// as they were (<see cref="Print"/>).
public static class PlayedSets
{
    /// What a swap's set copy renames a track it leaves unbound to (track + this): Import.Swap.SwapTracks.Unbind.
    public const string UnboundSuffix = "_NotRetargeted";

    /// One of a character's game sets as a mod (or a load order) has it played.
    /// <param name="GameSet">the game's set (romfs path), as the catalog and the lists name it</param>
    /// <param name="Path">the set the character plays (romfs path): the game set itself, or a swap's copy</param>
    /// <param name="Actor">the actor whose AnimationParam redirects it; null when it isn't redirected</param>
    /// <param name="ModRoot">the mod whose copy of that actor's pack redirects it; null when it isn't redirected</param>
    public sealed record Played(string GameSet, string Path, string? Actor = null, string? ModRoot = null)
    {
        public bool Redirected => !string.Equals(Path, GameSet, StringComparison.Ordinal);
        public static Played AsIs(string gameSet) => new(gameSet, gameSet);
    }

    /// What one clip of a mod's played set is.
    public enum ClipKind
    {
        /// The game's motion (in a copy: the game's with the copy's unbound tracks left out).
        Game,
        /// A clip swap the mod recorded (.animation-swaps.json) and whose motion isn't the game's.
        Swapped,
        /// Differs from the game's without a record: a swap's bake (cutscene sets at the game's path), a set the swap
        /// retargeted, or a mod author's own motion.
        Baked,
        /// A clip the game's set doesn't have (an imported animation).
        Imported,
    }

    // ------------------------------------------------------------------ the rule, on the documents

    /// The redirects of one actor: game set (romfs path) -> the set played instead. Entries are paired by place (a
    /// swap writes its AnimationResources entry for entry, the player's own face sets after them); an entry that
    /// names another set than the game's, one the game's list doesn't name anywhere, is a copy in its place. Sets
    /// the game already retargets keep their name and aren't redirects.
    public static Dictionary<string, string> Redirects(IReadOnlyList<string>? game, IReadOnlyList<string>? mod)
    {
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        if (game == null || mod == null) return res;
        for (int i = 0; i < Math.Min(game.Count, mod.Count); i++)
            if (!string.Equals(game[i], mod[i], StringComparison.Ordinal) && !game.Contains(mod[i], StringComparer.Ordinal))
                res.TryAdd(ResourcePaths.AnimArchive(game[i]), ResourcePaths.AnimArchive(mod[i]));
        return res;
    }

    /// One mod over the game: which set each of its actors plays. Reads each actor's pack once (keep one instance for
    /// a run of questions); a mod with no actor packs reads nothing at all.
    public sealed class InMod(IAnimationParams source, string? root = null)
    {
        readonly Dictionary<string, Dictionary<string, string>> _byActor = new(StringComparer.Ordinal);
        List<string>? _actors;

        /// The mod's folder (said back in <see cref="Played.ModRoot"/>).
        public string? Root { get; } = root;

        public IReadOnlyList<string> Actors => _actors ??= source.ModActors.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        /// The actor's redirects in this mod (empty when the mod has no copy of its pack, or leaves its sets as they are).
        public IReadOnlyDictionary<string, string> Of(string actor)
        {
            lock (_byActor)
                if (_byActor.TryGetValue(actor, out var known)) return known;
            var mine = source.Mod(actor);
            var map = mine == null ? new Dictionary<string, string>(StringComparer.Ordinal) : Redirects(source.Game(actor), mine);
            lock (_byActor) _byActor[actor] = map;
            return map;
        }

        /// The set played in place of <paramref name="gameSet"/>: by <paramref name="actors"/> (a character's actors),
        /// or by any of the mod's actors when null (the first by name when two redirect it).
        public Played Where(string gameSet, IEnumerable<string>? actors = null)
        {
            IEnumerable<string> who = actors?.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal) ?? (IEnumerable<string>)Actors;
            foreach (var a in who)
                if (Of(a).TryGetValue(gameSet, out var to)) return new Played(gameSet, to, a, Root);
            return Played.AsIs(gameSet);
        }

        /// The redirect that plays <paramref name="path"/> (a swap's copy), or null when no actor of the mod plays it
        /// in place of a game set.
        public Played? OfPlayed(string path)
        {
            foreach (var a in Actors)
                foreach (var (from, to) in Of(a))
                    if (string.Equals(to, path, StringComparison.Ordinal)) return new Played(from, to, a, Root);
            return null;
        }

        /// <see cref="Where"/> for a game set, else <see cref="OfPlayed"/> when the path is itself a copy, else as it is.
        public Played Resolve(string setPath, IEnumerable<string>? actors = null) =>
            Where(setPath, actors) is { Redirected: true } p ? p : OfPlayed(setPath) ?? Played.AsIs(setPath);
    }

    /// The set played in place of <paramref name="gameSet"/> in a load order: for each of the character's actors, the
    /// mod whose copy of the actor's pack the game loads decides (<paramref name="packMod"/>: that mod, or null for the
    /// game's own pack), as the merged pack does.
    public static Played InLoadOrder(IEnumerable<string> actors, string gameSet, Func<string, InMod?> packMod)
    {
        foreach (var a in actors.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            if (packMod(a) is { } m && m.Of(a).TryGetValue(gameSet, out var to)) return new Played(gameSet, to, a, m.Root);
        return Played.AsIs(gameSet);
    }

    /// Every redirect of a load order (<paramref name="highestFirst"/>: the enabled mods, the highest first): for each
    /// actor, the highest mod that ships its pack decides; by game set. For the install plan, which asks it of every
    /// mod at once.
    public static Dictionary<string, Played> InLoadOrder(IEnumerable<InMod> highestFirst)
    {
        var res = new Dictionary<string, Played>(StringComparer.Ordinal);
        var decided = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in highestFirst)
            foreach (var a in m.Actors)
            {
                if (!decided.Add(a)) continue;
                foreach (var (from, to) in m.Of(a)) res.TryAdd(from, new Played(from, to, a, m.Root));
            }
        return res;
    }

    // ------------------------------------------------------------------ what each clip is

    /// What each clip of a played set is. <paramref name="mine"/>: the set's clips with <see cref="Print"/>;
    /// <paramref name="game"/>: the game set's clips (null: nothing to compare with); <paramref name="said"/>: the
    /// mod's record for the played set. A recorded clip whose motion is the game's again is the game's.
    public static Dictionary<string, ClipKind> Kinds(IEnumerable<(string Name, string Print)> mine, IReadOnlyDictionary<string, string>? game, IReadOnlyDictionary<string, string>? said)
    {
        var res = new Dictionary<string, ClipKind>(StringComparer.Ordinal);
        foreach (var (name, print) in mine)
        {
            bool inGame = game != null && game.ContainsKey(name);
            res[name] = inGame && game![name] == print ? ClipKind.Game
                      : game != null && !inGame ? ClipKind.Imported   // recorded too, so it is carried over
                      : said != null && said.ContainsKey(name) ? ClipKind.Swapped
                      : ClipKind.Baked;
        }
        return res;
    }

    /// <see cref="ClipSwap.Fingerprint"/> with the unbound tracks named as they were: a clip of a swap's copy that
    /// the swap only copied prints as the game's clip does.
    public static string Print(FskaClip c)
    {
        var renamed = new List<(FskaBone Bone, string Name)>();
        foreach (var b in c.Bones)
            if (b.Name.EndsWith(UnboundSuffix, StringComparison.Ordinal)) { renamed.Add((b, b.Name)); b.Name = b.Name[..^UnboundSuffix.Length]; }
        try { return ClipSwap.Fingerprint(c); }
        finally { foreach (var (b, n) in renamed) b.Name = n; }
    }

    /// The tracks a set leaves unbound (by their own names): none in the game's sets, the swap's in its copies.
    public static HashSet<string> Unbound(IEnumerable<FskaClip> set) =>
        set.SelectMany(c => c.Bones).Where(b => b.Name.EndsWith(UnboundSuffix, StringComparison.Ordinal))
           .Select(b => b.Name[..^UnboundSuffix.Length]).ToHashSet(StringComparer.Ordinal);

    /// Leaves <paramref name="unbound"/> out of a clip going into a set that leaves them out (renamed as the swap
    /// renames them, so they bind to no bone). Returns how many tracks were left out.
    public static int LeaveOut(FskaClip clip, IReadOnlySet<string> unbound)
    {
        int n = 0;
        if (unbound.Count == 0) return 0;
        foreach (var b in clip.Bones)
            if (unbound.Contains(b.Name)) { b.Name += UnboundSuffix; n++; }
        return n;
    }

    /// The recorded clip swaps of a set's previous copy carried into a copy made again (a re-swap, or the Position
    /// panel's re-copy of the swap's sets): each clip <paramref name="said"/> names and the previous copy has is put
    /// into <paramref name="made"/> under its name (at the end when it was an added one), so they survive. <paramref name="carried"/>: the
    /// clips carried. The bytes are plain (decompressed) .anim.bfres.
    public static byte[] CarryOver(byte[] made, byte[]? previous, IReadOnlyDictionary<string, string>? said, out List<string> carried)
    {
        carried = [];
        if (previous == null || said is not { Count: > 0 }) return made;
        var have = Fska.ReadAll(new BfresImage(previous)).ToDictionary(c => c.Name, StringComparer.Ordinal);
        var names = Fska.ReadAll(new BfresImage(made)).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var edits = new List<AnimArchiveWriter.Edit>();
        foreach (var clip in said.Keys.Order(StringComparer.Ordinal))
            if (have.TryGetValue(clip, out var c)) { edits.Add(new AnimArchiveWriter.Edit(names.Contains(clip) ? clip : null, c)); carried.Add(clip); }
        return edits.Count == 0 ? made : AnimArchiveWriter.Patch(made, edits);
    }

    /// The one rule for an animation set a build makes again (an import rebuilt, a re-swap, the Position panel): the clips
    /// the user changed in the mod's copy (<see cref="ClipSwap.Recorded"/>: swapped, imported, joints edited) stay as they
    /// are there. Applied to the finished set, so a kept clip is never fitted to the model a second time.
    /// <param name="inMod">the mod's copy of a file, plain (null: it has none)</param>
    /// <param name="models">the model that goes in now and the ones a kept clip may have been made for: a clip made for other
    /// proportions is fitted to it (<see cref="ShownModel.Refit"/>)</param>
    public static byte[] KeepChanged(string modRoot, string set, byte[] made, Func<string, byte[]?> inMod, List<string> notes,
        Func<(PreviewModel Now, List<PreviewModel> MadeFor)?>? models = null)
    {
        if (!set.EndsWith(".anim.bfres.zs", StringComparison.OrdinalIgnoreCase)) return made;
        // the record first: a set nothing was changed in isn't opened (it is made again whole, even when its file is damaged)
        var read = ClipSwap.ReadRecord(modRoot);
        var said = read.Unreadable ? null : read.ValueOr([]).GetValueOrDefault(set);
        if (!read.Unreadable && said is not { Count: > 0 }) return made;
        if (inMod(set) is not { } mine) return made;
        if (read.Unreadable) throw new Workspace.LibraryFileUnreadableException(read);
        var res = CarryOver(made, mine, said, out var carried);
        if (carried.Count > 0) notes.Add($"{set}: {carried.Count} changed animation(s) kept from the mod's copy ({string.Join(", ", carried)})");
        if (carried.Count > 0 && models?.Invoke() is { } m) res = ShownModel.Refit(res, carried, m.Now, m.MadeFor, notes, set);
        return res;
    }

    // ------------------------------------------------------------------ adapters

    /// The game dump and a mod folder: the game's actors from the actor index, the mod's from its own copies of the
    /// actor packs. A mod without Pack/Actor files reads nothing (and needs no dump).
    public static InMod For(Studio studio, string modRoot) => new(new StudioParams(studio, modRoot), Path.GetFullPath(modRoot));

    /// The actors whose pack a mod folder ships (Pack/Actor/&lt;actor&gt;.pack.zs or .pack).
    public static List<string> PackActors(string modRoot)
    {
        string dir = Path.Combine(modRoot, "romfs", "Pack", "Actor");
        try
        {
            if (!Directory.Exists(dir)) return [];
            return Directory.EnumerateFiles(dir).Select(Path.GetFileName).OfType<string>()
                            .Select(f => f.EndsWith(".pack.zs", StringComparison.OrdinalIgnoreCase) ? f[..^".pack.zs".Length] : f.EndsWith(".pack", StringComparison.OrdinalIgnoreCase) ? f[..^".pack".Length] : null)
                            .OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    sealed class StudioParams(Studio studio, string modRoot) : IAnimationParams
    {
        public IReadOnlyList<string>? Game(string actor) => Safe(() => ActorIndex.Read(studio, actor)?.AnimationResources);
        public IReadOnlyList<string>? Mod(string actor) =>
            ModdedRomfs.Override(modRoot, ResourcePaths.ActorPack(actor)) == null ? null : Safe(() => ActorIndex.Read(studio, actor, modRoot)?.AnimationResources);
        public IEnumerable<string> ModActors => PackActors(modRoot);

        // a pack that can't be read redirects nothing (its own reader says why where it is shown)
        static IReadOnlyList<string>? Safe(Func<IReadOnlyList<string>?> read)
        {
            try { return read(); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException) { return null; }
        }
    }

    /// Actor packs as plain SARC bytes (the game's and the mod's), read as the game reads them: the ActorParam's
    /// AnimationRef member, its AnimationResources. Tests give packs made of fake documents.
    public sealed class PackParams(Func<string, byte[]?> gamePack, Func<string, byte[]?> modPack, IEnumerable<string> modActors) : IAnimationParams
    {
        public IReadOnlyList<string>? Game(string actor) => Read(actor, gamePack);
        public IReadOnlyList<string>? Mod(string actor) => Read(actor, modPack);
        public IEnumerable<string> ModActors => modActors;

        static IReadOnlyList<string>? Read(string actor, Func<string, byte[]?> pack)
        {
            string path = ResourcePaths.ActorPack(actor);
            return pack(path) is { } plain ? ActorPacks.Read(actor, path, plain)?.AnimationResources : null;
        }
    }
}
