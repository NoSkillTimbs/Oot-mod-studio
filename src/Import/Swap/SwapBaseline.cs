using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Containers;

namespace OotModStudio.Import.Swap;

/// The files a swap reads: the game's own copies and the target mod's. The seam the swap baseline reads through, so
/// its rule reads the game dump and a mod folder (<see cref="StudioSwapFiles"/>) the same way it would read any
/// other source of files.
public interface ISwapFiles
{
    /// The game's own copy (decompressed), or null when the game has no such file.
    byte[]? Game(string romfsPath);
    /// The mod's own copy (decompressed), or null when the mod has none.
    byte[]? Mod(string romfsPath);
    /// Whether the game, or the mod, has the file (a source that can say so without handing out a copy does).
    bool GameHas(string romfsPath) => Game(romfsPath) != null;
    bool ModHas(string romfsPath) => Mod(romfsPath) != null;
    /// Every romfs path the game ships (for the swap's searches: cutscene archives, event files).
    IEnumerable<string> GamePaths { get; }
}

/// The swap baseline (GLOSSARY): what each file looks like before the swap, by one rule.
///  * A file or pack document **the swap rewrites** starts from **the game's copy**: the target's pack documents it
///    edits (ModelInfo, AnimationParam, ControllerSet, ActorParam components, the player's new members), the target's
///    and the player's sequence and event files, retarget skeletons, cutscene clips, and the source's actor pack (the
///    player is made from the game's character, whatever an NPC swap in the mod did to it). An earlier swap in the
///    same mod is redone from scratch instead of built upon; when the mod's copy differs from the game's, the plan
///    says it was replaced (its previous version is in the mod's .backups, as for every write).
///  * Everything else is **the mod's copy, else the game's**: what the swap only reads or copies (the source's model
///    and cloth files, the animation archives it copies, textures), and the members of a pack the swap doesn't
///    touch, so the mod's other changes in the same pack (a character's schedule, placement, dialogue) are kept.
/// Found the hard way: planning the player's face clips on the mod's sequence file (already patched by an earlier
/// swap) found none, and the rebuilt Saria lost her face fix.
public sealed class SwapBaseline(ISwapFiles files)
{
    public ISwapFiles Files { get; } = files;

    /// A file the swap rewrites: the game's copy. When the mod's copy differs, a line goes into <paramref name="notes"/>.
    public byte[]? Owned(string romfsPath, ICollection<string>? notes = null)
    {
        var game = Files.Game(romfsPath);
        if (notes != null && game != null && Files.Mod(romfsPath) is { } mod && !mod.AsSpan().SequenceEqual(game))
            notes.Add($"The mod's {romfsPath} differed from the game's (an earlier swap, or another change); the swap made it again from the game's copy.");
        return game;
    }

    /// A file the swap only reads or copies: the mod's copy, else the game's.
    public byte[]? Current(string romfsPath) => Files.Mod(romfsPath) ?? Files.Game(romfsPath);

    /// The game's own copy, read for what the target or source is in the game (models, skeletons, clip archives).
    public byte[]? Game(string romfsPath) => Files.Game(romfsPath);

    public bool InMod(string romfsPath) => Files.ModHas(romfsPath);
    public bool Exists(string romfsPath) => Files.ModHas(romfsPath) || Files.GameHas(romfsPath);
    public bool GameHas(string romfsPath) => Files.GameHas(romfsPath);

    /// A pack the swap edits: its members as the mod has them (the container, so other changes are kept), and the
    /// game's members, which the documents the swap rewrites start from.
    public PackEdit Pack(string romfsPath)
    {
        var game = Files.Game(romfsPath);
        var current = Files.Mod(romfsPath) ?? game ?? throw new FileNotFoundException($"No pack {romfsPath}");
        var members = GameSarc.Read(current);
        return new PackEdit(romfsPath, current, members, game != null ? GameSarc.Read(game) : new Dictionary<string, byte[]>(members, StringComparer.Ordinal));
    }
}

/// A pack being edited by a swap (<see cref="SwapBaseline.Pack"/>).
/// <param name="Plain">the pack as it is now (the mod's copy, else the game's): the SARC written back keeps its header</param>
/// <param name="Before">its members as they are now: the template for writing documents (BYML version)</param>
/// <param name="Game">the game's members: the documents the swap rewrites start from these</param>
public sealed record PackEdit(string RomfsPath, byte[] Plain, Dictionary<string, byte[]> Before, Dictionary<string, byte[]> Game)
{
    /// The members being written: a copy of <see cref="Before"/> the swap adds to and replaces in.
    public Dictionary<string, byte[]> Files { get; } = new(Before, StringComparer.Ordinal);

    /// Whether a member is one the app made for the model <paramref name="fmdb"/> (it names them after it). A build before this
    /// one wrote it, already changed: a rewrite that started from it would make its change twice.
    public static bool Made(string member, string fmdb)
    {
        string name = member[(member.LastIndexOf('/') + 1)..];
        return name.StartsWith(fmdb + ".", StringComparison.Ordinal) || name.StartsWith(fmdb + "_", StringComparison.Ordinal);
    }

    /// The member a rewrite starts from: the one in use, unless the app made it; then the <paramref name="game"/>'s own.
    public static string StartOf(string member, string fmdb, string? game) => game != null && Made(member, fmdb) ? game : member;

    public byte[] Write() => Catalog.ActorPacks.WriteSarc(Plain, Files);
}

/// The game dump and a mod folder (the app and the command line), read through the one read module
/// (<see cref="SwapReads"/>): each (file, stamp) read and unpacked once and shared, a changed mod file read again.
/// <see cref="Mod"/> asks only the mod's copy (its stamp first), never the game's: it used to read and unpack the
/// game's copy and throw it away whenever the mod had none (SWP-1), so <see cref="SwapBaseline.Current"/> read the
/// game file twice and <see cref="SwapBaseline.Exists"/> up to three times.
public sealed class StudioSwapFiles : ISwapFiles
{
    readonly ISwapFileSource _source;
    readonly string? _modRoot;
    readonly SwapReads.Store _store;

    public StudioSwapFiles(Studio studio, string? modRoot) : this(new StudioFileSource(studio), modRoot) { }

    /// <param name="source">where the bytes come from (tests: a counting fake)</param>
    /// <param name="store">the store they are kept in (null: <see cref="SwapReads.Shared"/>)</param>
    public StudioSwapFiles(ISwapFileSource source, string? modRoot, SwapReads.Store? store = null)
    {
        _source = source;
        _modRoot = string.IsNullOrWhiteSpace(modRoot) ? null : modRoot;
        _store = store ?? SwapReads.Shared;
    }

    /// When set, every read is noted with the stamp it saw (the built-swap memory's dependency list).
    public SwapReads.Recorder? Recorder { get; set; }

    public byte[]? Game(string romfsPath) => _store.Get(GameSeen(romfsPath), () => _source.ReadGame(romfsPath));
    // an animation set is 40 to 50 MB: asking whether it is there made a copy of it each time
    public bool GameHas(string romfsPath) => _store.Has(GameSeen(romfsPath), () => _source.ReadGame(romfsPath));

    string GameSeen(string romfsPath)
    {
        string gk = _source.GameKey;
        Recorder?.Saw('g', romfsPath, gk);
        return "g|" + gk + "|" + romfsPath;
    }

    public byte[]? Mod(string romfsPath)
    {
        if (ModSeen(romfsPath) is not { } stamp) return null;
        return _store.Get("m|" + stamp, () => _source.ReadMod(_modRoot!, romfsPath));
    }
    public bool ModHas(string romfsPath) => ModSeen(romfsPath) is { } stamp && _store.Has("m|" + stamp, () => _source.ReadMod(_modRoot!, romfsPath));

    string? ModSeen(string romfsPath)
    {
        if (_modRoot == null) return null;
        var stamp = _source.ModStamp(_modRoot, romfsPath);
        Recorder?.Saw('m', romfsPath, stamp);
        return stamp;
    }

    /// The mod's copy's stamp now (null: none), as <see cref="Mod"/> keys it.
    public string? ModStamp(string romfsPath) => _modRoot == null ? null : _source.ModStamp(_modRoot, romfsPath);
    public string GameKey => _source.GameKey;

    public IEnumerable<string> GamePaths => _source.GamePaths;
}
