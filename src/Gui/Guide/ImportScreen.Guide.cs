using OotModStudio.Gui.Guide;

namespace OotModStudio.Gui;

// what the guide's import lesson points at in the import window
public sealed partial class ImportScreen
{
    internal enum Part { Replaces, MadeFrom, Quality, Head, Weights, Colours, N64, Voice, Watch, Parts, Materials, Bones, Checks, Animation, Build }

    Control[] Of(Part p) => p switch
    {
        Part.Replaces => [_targetPick, _targetNote],
        Part.MadeFrom => [_madeFrom.Pick, _madeFrom.Note],
        Part.Quality => [_tierPick, _triLabel],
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
        _ => [_build],
    };

    /// The column of settings.
    internal GuideSpot? Column => GuideSpot.Of(_flow.Parent is ScrollableControl { AutoScroll: true } p ? p : _flow);
    /// What is in Advanced counts while that is closed: <see cref="Reveal"/> opens it.
    internal bool Has(Part p) => p switch
    {
        Part.MadeFrom or Part.Weights or Part.Colours or Part.Parts or Part.Materials or Part.Bones => true,
        Part.Watch => _canWatch,
        _ => Of(p).Any(c => c.Visible),
    };
    internal GuideSpot? Spot(Part p) => GuideSpot.Around(Of(p));

    /// Scrolls the column until the setting shows (its top, when it is taller than the column).
    internal void Reveal(Part p)
    {
        if (Of(p).Any(_advanced.Contains)) AdvancedOpen = true;
        var shown = Of(p).Where(c => c.Visible && _flow.Contains(c)).ToList();
        if (shown.Count == 0) return;
        _flow.ScrollControlIntoView(shown[^1]);
        _flow.ScrollControlIntoView(shown[0]);
    }
}
