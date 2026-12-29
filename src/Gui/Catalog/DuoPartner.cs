using OotModStudio.Catalog;
using OotModStudio.Import.Anim;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.GameDraw;

namespace OotModStudio.Gui;

/// The second dancer in a character's preview: while an animation of the dancing couple plays, the other one stands
/// beside the shown model and plays theirs on the same frame, as the enabled mods have both.
public sealed class DuoPartner
{
    /// The other one's model, their animation, and how the game plays it on that model.
    public sealed record Other(PreviewModel Model, SkeletalClip Clip, ClipBinding Binding);

    readonly ClipPlayer _player;
    readonly Func<string, string, bool, Task<Other?>> _find;
    ClipRef? _of; PreviewModel? _for;
    Other? _other; BoundModel? _shown; Pose? _pose;

    /// Under the player's Animate switches; there only while such an animation plays.
    public ToggleField Switch { get; } = new("Show the dance partner", true) { Visible = false };
    internal BoundModel? Shown => _shown;
    /// The last search for the other one (tests wait for it).
    internal Task Finding { get; private set; } = Task.CompletedTask;

    /// <param name="find">the other one: by actor and animation name, as the mods have them or as the game does; null when there is none</param>
    public DuoPartner(ClipPlayer player, Func<string, string, bool, Task<Other?>> find)
    {
        _player = player; _find = find;
        player.FrameShown += Follow;
        Switch.CheckedChanged += (_, _) => { Follow(); _player.Viewport?.Invalidate(); };
    }

    /// Who dances with the one an animation belongs to, and what they play meanwhile.
    internal static (string Actor, string Clip)? PartnerOf(string clip) =>
        !clip.StartsWith("Act_Dance", StringComparison.Ordinal) ? null
        : clip.EndsWith("_Man", StringComparison.Ordinal) ? (DuoImport.Partner, clip[..^3] + "Woman")
        : clip.EndsWith("_Woman", StringComparison.Ordinal) ? (DuoImport.Lead, clip[..^5] + "Man") : null;

    void Follow()
    {
        if (!ReferenceEquals(_of, _player.Current) || !ReferenceEquals(_for, _player.Model))
        {
            (_of, _for) = (_player.Current, _player.Model);
            TakeAway(); _other = null;
            var with = _of != null && _for != null ? PartnerOf(_of.Clip.Name) : null;
            Switch.Visible = with != null;
            Finding = with is { } w ? Find(w.Actor, w.Clip, _of!, _for!) : Task.CompletedTask;
        }
        if (_other == null) return;
        if (!Switch.Checked) { TakeAway(); return; }
        if (_player.Viewport is not { } vp) return;
        _shown ??= new BoundModel { Model = _other.Model };
        if (!vp.BoundModels.Contains(_shown)) vp.BoundModels.Add(_shown);
        _pose ??= Pose.Bind(_other.Model);
        _other.Binding.ResetUnbound(_pose);
        _other.Clip.Sample(Math.Min(_player.Frame, _other.Clip.FrameCount), _pose, _other.Binding);
        _shown.Posed = BoneBind.Skin(_other.Model, _pose);   // (the shown model's own pose asks for the repaint)
    }

    async Task Find(string actor, string clip, ClipRef of, PreviewModel shownWith)
    {
        var found = await _find(actor, clip, _player.ModClips);
        if (!ReferenceEquals(_of, of) || !ReferenceEquals(_for, shownWith)) return;   // something else plays by now
        (_other, _pose) = (found, null);
        if (found == null) Switch.Visible = false; else { Follow(); _player.Viewport?.Invalidate(); }
    }

    void TakeAway()
    {
        if (_shown != null && _player.Viewport is { } vp && vp.BoundModels.Remove(_shown)) vp.Invalidate();
        _shown = null;
    }
}
