using OotModStudio.Gui.Guide;

namespace OotModStudio.Gui;

// what the guide's import lesson points at in the import window
public sealed partial class ImportScreen
{
    internal enum Part { Replaces, MadeFrom, Quality, Head, Weights, Colours, N64, Voice, Watch, Parts, Materials, Bones, Checks, Animation, Build, Height, Tunics, Joints, Compare, Undo }

    Control[] Of(Part p) => p switch
    {
        Part.Replaces => [_whoTile],
        Part.MadeFrom => [_madeFrom.Pick, _madeFrom.Note],
        Part.Quality => [_tierPick],
        Part.Head => [_keepHead],
        Part.Weights => [_gameWeights, _gameWeightsHelp],
        Part.Colours => [_keepColors],
        Part.N64 => [_playAsColours, _n64Proportions],
        Part.Voice => [_voice],
        Part.Watch => [_watch, _rebuildOnSave],
        Part.Parts => [_parts],
        Part.Materials => [_materials],
        Part.Bones => [_rigText],
        Part.Checks => [_fileProblems, _checksStatus],
        Part.Animation => [_clipPick],
        Part.Height => [_realHeight],
        Part.Tunics => [_outfits],
        Part.Joints => [_pause, _clipPick],   // under the preview: the whole preview leaves the box no room
        Part.Compare => [_compare],
        Part.Undo => [_undo],
        _ => [SaveButton],
    };

    /// The column of settings.
    internal GuideSpot? Column => GuideSpot.Of(Side);
    /// Whether the window has the setting for this file; a part of the column that is closed counts:
    /// <see cref="Reveal"/> opens them.
    internal bool Has(Part p) => p switch
    {
        Part.N64 => _forN64,
        Part.Voice => _voiceOffered,
        Part.Watch => _canWatch,
        Part.Height => !_forN64,
        Part.Tunics => HasTunics,
        _ => true,
    };
    internal GuideSpot? Spot(Part p) => GuideSpot.Around(Of(p));

    /// Opens the part of the column the setting is in and scrolls until it shows (its top, when it is taller).
    internal void Reveal(Part p)
    {
        if (!Of(p).Any(Side.Contains)) return;   // across the top or under the preview
        if (p == Part.Parts) _parts.Open = true;
        if (Of(p).Any(_advanced.Contains)) AdvancedOpen = true;
        if (Of(p).Any(_details.Contains)) DetailsOpen = true;
        var shown = Of(p).Where(c => c.Visible && Side.Contains(c)).ToList();
        if (shown.Count == 0) return;
        Side.ScrollControlIntoView(shown[^1]);
        Side.ScrollControlIntoView(shown[0]);
    }
}
