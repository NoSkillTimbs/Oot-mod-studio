using OotModStudio.Gui.Guide;

namespace OotModStudio.Gui.Schedule;

// what the guide's animation lesson points at in the animation window
public sealed partial class AnimImportForm
{
    internal enum Part { Top, Column, Preview, Save }

    /// The column: its one question, or the options.
    internal GuideSpot? Column => GuideSpot.Of(SideBox);
    internal GuideSpot? Spot(Part p) => p switch
    {
        Part.Top => GuideSpot.Around(_fileTile, _whoTile, _playsTile, _intoTile),
        Part.Column => Column,
        Part.Preview => _playBar.Visible ? GuideSpot.Of(_playBar) : Column,   // the whole preview leaves the box no room
        _ => GuideSpot.Of(SaveButton),
    };
}
