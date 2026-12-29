using OotModStudio.Gui.Guide;
using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

// what the guide's lessons point at on the Schedules tab
public sealed partial class SchedulePanel
{
    internal CharacterSchedule? GuideShown => _current;
    internal GuideSpot? GuideList => ListTag() is { } tag && _list.RectOf(tag) is { } r ? new(_list, r) : GuideSpot.Of(_list);
    /// "Import animation…" where it shows: beside "Change place…" with no step picked, else in what "Change animation…"
    /// opens (that button, until it is open).
    internal GuideSpot? GuideImport => GuideSpot.Of(_importIdle.Visible ? _importIdle : _importDay.Visible ? _importDay : _changeAnim);
    internal GuideSpot? GuideTabs => GuideSpot.Of(_tabs);
    internal GuideSpot? GuideSwap => GuideSpot.Of(_swap);
    internal GuideSpot? GuideUndo => GuideSpot.Of(_undo);
    internal GuideSpot? GuideSave => GuideSpot.Of(_write);
    internal GuideSpot? GuideTimeline => GuideSpot.Of(_timeline);
    internal GuideSpot? GuideCards => GuideSpot.Of(_cards);
    internal GuideSpot? GuideEditor => GuideSpot.Of(_editorHost);
    internal GuideSpot? GuideStorage => GuideSpot.Of(_storageBtn);
    /// The two buttons that change the picked step.
    internal GuideSpot? GuideStep => GuideSpot.Around(_changeAnim, _changePlace);
    internal string GuidePage => SubPages[_tabs.Selected];

    /// The longest piece of the shown character's day on the timeline.
    internal GuideSpot? GuidePiece
    {
        get
        {
            if (_current is not { } s) return null;
            var pieces = s.Tables.Select(t => (Table: t, Pieces: Timeline.Segments(t).ToList())).Where(x => x.Pieces.Count > 1 && _timeline.Shows(s, x.Table.Index))
                .SelectMany(x => x.Pieces.Select(p => (x.Table, p.Start, End: Math.Min(p.End, Timeline.Day) - 1))).ToList();
            if (pieces.Count == 0) return null;
            var longest = pieces.MaxBy(p => p.End - p.Start);
            Point a = _timeline.PointAt(s, longest.Table.Index, longest.Start), b = _timeline.PointAt(s, longest.Table.Index, longest.End);
            int half = Shell2.Metrics.L(_timeline);
            return new(_timeline, Rectangle.FromLTRB(a.X, a.Y - half, Math.Max(a.X + half, b.X), a.Y + half));
        }
    }

    /// Undoes what isn't saved.
    internal void GuideUndoAll()
    {
        for (int left = 500; left > 0 && _session.Pending is { Count: > 0, CanUndo: true }; left--) Undo();
    }
}
