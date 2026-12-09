using OotModStudio.Import.Swap;

namespace OotModStudio.Preview.Animation;

/// How a written build carries a character's clips, which decides how the game plays the character's own game clips on it.
public enum BuildPlayback
{
    /// The character's own model or an import onto its own skeleton: clips play as stored.
    Own,
    /// An own-shape import that ships its clips baked onto its own bones: the game clips play with the engine rule.
    Baked,
    /// A mod's model swap: the game retargets the clips from the character's skeleton, cutscenes play as stored.
    Swapped,
    /// Another character's body shown as if swapped in: the engine rule, cutscenes with the rest-relative retarget.
    OtherBody,
}

/// The one rule for which <see cref="ClipBinding"/> the game effectively uses to play a clip on a written build.
public static class GamePlayback
{
    /// The binding the game effectively plays <paramref name="clip"/> with on <paramref name="model"/>, where
    /// <paramref name="skeleton"/> is the character's own game model the clips were made for.
    public static ClipBinding Bind(SkeletalClip clip, PreviewModel model, BuildPlayback how, PreviewModel? skeleton = null,
        IReadOnlyCollection<string>? leftOut = null, bool cutscene = false) => how switch
    {
        BuildPlayback.Baked when !ReferenceEquals(model, skeleton) => ClipBinding.Engine(clip, model, skeleton, leftOut),
        BuildPlayback.Swapped when !cutscene => ClipBinding.Engine(clip, model, skeleton, leftOut),
        BuildPlayback.OtherBody when !cutscene => ClipBinding.Engine(clip, model, skeleton, leftOut),
        BuildPlayback.OtherBody => ClipBinding.Retarget(clip, model, skeleton),
        _ => ClipBinding.Same(clip, model),
    };

    /// As <see cref="Bind(SkeletalClip, PreviewModel, BuildPlayback, PreviewModel?, IReadOnlyCollection{string}?, bool)"/>
    /// with the tracks left out worked out by <see cref="LeftOutBy"/>.
    public static ClipBinding Bind(SkeletalClip clip, PreviewModel model, BuildPlayback how, PreviewModel skeleton, bool player, bool cutscene = false) =>
        Bind(clip, model, how, skeleton, how == BuildPlayback.Own || ReferenceEquals(model, skeleton) ? null : LeftOutBy(skeleton, model, player), cutscene);

    /// The tracks a swap of <paramref name="model"/> onto the character of <paramref name="skeleton"/> leaves out of its set
    /// copies: bones resting turned around, short-skirt tracks on a long garment, and for the player the face rig and the
    /// unskinned attach points a turn holds on.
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
}
