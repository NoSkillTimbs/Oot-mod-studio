using System.Runtime.CompilerServices;
using OotModStudio.Catalog;
using OotModStudio.Import.Swap;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Gui;

/// How the game plays a character's clips on the model a preview shows, so the preview poses it the same way
/// ("every 3D preview as it appears in game"):
///  * <see cref="Kind.Own"/>: the character's own model (or a mod's copy of it, an import in place). The game plays
///    its sets as they are: every stored bone transform on the bone of the same name (<see cref="ClipBinding.Same"/>).
///  * <see cref="Kind.Swapped"/>: a mod's model swap (the character's pack points at another model). The swap plays
///    the character's sets retargeted (IsRetarget, from the character's skeleton): <see cref="ClipBinding.Engine"/>,
///    without the tracks the swap's set copies leave out (bones resting turned around, and for the player Link's face
///    tracks: her own face clips drive her face). Cutscene archives (Dm_*) are not retargeted by the game; a swap
///    ships them re-fitted offline in the mod, which the preview reads with the mods on, so they play as stored.
///  * <see cref="Kind.OtherBody"/>: "Play on" another character: the clips as the game would play them if that body
///    were swapped in (its bone axes given the character's, as a swap does), so <see cref="ClipBinding.Engine"/> too.
///    Cutscenes have no offline re-fit here; they keep the rest-relative retarget (<see cref="ClipBinding.Retarget"/>),
///    the nearest stand-in for the swap's re-fit (each bone keeps the world motion the clip gives it).
public sealed class ClipPlayback
{
    public enum Kind { Own, Swapped, OtherBody }

    public Kind Mode { get; }
    /// The skeleton the character's sets are retargeted from (its own game model); null for <see cref="Kind.Own"/>.
    public PreviewModel? Skeleton { get; }
    /// Clip tracks that bind to nothing (the swap's set copies rename them).
    public IReadOnlySet<string> LeftOut { get; }

    ClipPlayback(Kind mode, PreviewModel? skeleton, IEnumerable<string>? leftOut)
    {
        Mode = mode; Skeleton = skeleton;
        LeftOut = new HashSet<string>(leftOut ?? [], StringComparer.Ordinal);
    }

    public static ClipPlayback Own { get; } = new(Kind.Own, null, null);

    /// A mod's swapped model of a character: <paramref name="game"/> is the character's own game model (the skeleton
    /// its sets are retargeted from), <paramref name="player"/> whether the character is the player.
    public static ClipPlayback Swap(PreviewModel game, PreviewModel swapped, bool player) =>
        new(Kind.Swapped, game, LeftOutBy(game, swapped, player));

    /// The character's clips on another character's body (Play on), as a swap of that body would play them.
    public static ClipPlayback OtherBody(PreviewModel madeFor, PreviewModel body, bool player) =>
        new(Kind.OtherBody, madeFor, LeftOutBy(madeFor, body, player));

    /// The tracks a swap of <paramref name="model"/> onto the character of <paramref name="skeleton"/> leaves out of
    /// its set copies, by the swap's own rules (ModelSwap.Plan: SwapTracks.Turned, the target's short-skirt tracks on a
    /// long garment (SwapTracks.Garment, with the swap's default TuneDresses), plus the face rig for the player, and
    /// for the player the unskinned attach points a turn holds on (EquipmentOffsets.TurnHeld: Head_2, Pod_B; 1.5.4)).
    public static List<string> LeftOutBy(PreviewModel skeleton, PreviewModel model, bool player)
    {
        var res = SwapTracks.Turned(skeleton, model);
        res.AddRange(SwapTracks.Garment(skeleton, model));
        if (player)
        {
            var face = ClipBinding.FaceBoneNames(skeleton);
            res.AddRange(skeleton.Bones.Select(b => b.Name).Where(n => face.Contains(n) && model.Bone(n) >= 0));
            res.AddRange(EquipmentOffsets.TurnHeld.Where(n => model.Bone(n) >= 0 && !EquipmentFit.Skinned(model, n)).Order(StringComparer.Ordinal));
        }
        return res.Distinct(StringComparer.Ordinal).ToList();
    }

    /// The binding a clip of <paramref name="set"/> plays with on <paramref name="model"/>.
    public ClipBinding Bind(SkeletalClip clip, PreviewModel model, AnimArchive? set) => Bind(clip, model, set?.Cutscene != null);

    public ClipBinding Bind(SkeletalClip clip, PreviewModel model, bool cutscene) => Mode switch
    {
        Kind.Swapped when !cutscene => ClipBinding.Engine(clip, model, Skeleton, LeftOut),
        Kind.OtherBody when !cutscene => ClipBinding.Engine(clip, model, Skeleton, LeftOut),
        Kind.OtherBody => ClipBinding.Retarget(clip, model, Skeleton),
        _ => ClipBinding.Same(clip, model),
    };

    /// Part of the clip-health key: stretch numbers measured with one rule are not reused for another.
    public string? HealthTag => Mode == Kind.Own ? null : "game";

    // ------------------------------------------------------------------ which models are swaps

    static readonly ConditionalWeakTable<PreviewModel, ClipPlayback> Swaps = new();

    /// Records that <paramref name="swapped"/> is a mod's model swap, so every player showing it plays the game's way
    /// (a preview restored later, the clip lists' stretch check).
    public static void MarkSwapped(PreviewModel swapped, ClipPlayback playback) => Swaps.AddOrUpdate(swapped, playback);

    /// The rule for clips made for <paramref name="madeFor"/> playing on <paramref name="model"/>.
    public static ClipPlayback For(PreviewModel? model, PreviewModel? madeFor, bool player)
    {
        if (model == null) return Own;
        if (Swaps.TryGetValue(model, out var s) && (madeFor == null || ReferenceEquals(madeFor, model))) return s;
        if (madeFor == null || ReferenceEquals(madeFor, model)) return Own;
        return OtherBody(madeFor, model, player);
    }

    /// Whether a catalog entry is the player (Link): a swap onto the player leaves Link's face tracks out.
    public static bool IsPlayer(CatalogEntry? e) => e?.Actors.Any(a => a.StartsWith("Player_", StringComparison.Ordinal)) == true;
}
