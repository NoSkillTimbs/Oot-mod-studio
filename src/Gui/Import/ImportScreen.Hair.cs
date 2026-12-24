using OotModStudio.Import.Check;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Gui;

/// The test animation's hair: moved by the cloth the shown model would have in the game (<see cref="GameClothPlayer"/>).
/// A model without any has still hair, here as there.
public sealed partial class ImportScreen
{
    readonly Label _hairNote = new() { AutoSize = true, UseMnemonic = false, Tag = "muted", Text = GameClothPlayer.Approximate, Margin = new Padding(8, 0, 0, 0), Visible = false };
    GameClothPlayer? _hair;
    PreviewModel? _hairOf;     // the model _hair is of, or is being read for
    GameCheckClip? _hairClip;  // the clip it plays

    /// The hair at the test animation's frame, over the pose the clip gives it.
    void PlayHair(PreviewModel shown, GameCheckClip test, Pose pose, float frame)
    {
        if (!ReferenceEquals(_hairOf, shown)) _ = LoadHair(shown);
        bool played = false;
        if (_hair is { } hair && Visible && WindowState != FormWindowState.Minimized)
        {
            if (!ReferenceEquals(_hairClip, test))
            {
                // its own copy of the clip: it is read on a worker while the preview reads this one
                _hairClip = test;
                var own = _session.AsInGame(test.Clip, test.Archive);
                hair.Use(new((f, p) => own.Sample(shown, f, p), own.FrameCount, own.Clip.Loop));
            }
            played = hair.Put(pose, frame, still: !_anim.Enabled) && hair.Hair;
        }
        if (_hairNote.Visible != played) _hairNote.Visible = played;
    }

    async Task LoadHair(PreviewModel shown)
    {
        _hairOf = shown; _hair = null; _hairClip = null;
        if (Target is not { } target || _session.ClothOf(shown, target.Actors, p => ModdedRomfs.ReadGame(_studio, p)?.Plain) is not { } cloth) return;
        GameClothPlayer? made;
        try { made = await Task.Run(() => { var (files, hair) = cloth(); return GameClothPlayer.Load(shown, files, hair); }); }
        catch (Exception e) when (DressCheck.Expected(e)) { _host.Log($"The hair stands still in the preview: its cloth couldn't be read ({e.Message})"); return; }
        if (made == null || IsDisposed || !ReferenceEquals(_hairOf, shown)) return;
        _hair = made;
        // a picture that stands is drawn again once the hair has settled
        made.Started += () => { if (!IsDisposed && IsHandleCreated) BeginInvoke(ShowStanding); };
        ShowStanding();
    }

    void ShowStanding() { if (!IsDisposed && !_anim.Enabled) { ShowTestFrame(); _vp?.Invalidate(); } }
}
