using OotModStudio.Scene;
using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// The "Mapping" view of the sheet: the day of the row picked on the timeline, as a route on the area's map. The
/// timeline stays under it: a step picked there is the gold mark, a mark clicked here is the step picked there.
public sealed partial class SchedulePanel
{
    internal const int MapView = 2;

    readonly RouteMap _routeMap = new();
    readonly ComboBox _mapPlace = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, AccessibleName = "Place", FormattingEnabled = true };
    readonly Button _mapWhole = new() { Text = "Whole route", AutoSize = true };
    ActionRow? _mapRow;
    AreaMap? _mapAsked;     // the map whose picture is shown or being read
    string? _mapPicked;     // the place chosen in the list (its key), until another character is shown
    string? _mapOf;
    bool _fillingMap;

    sealed record MapPlace(DayPlace Place, string Words) { public override string ToString() => Words; }

    Panel BuildMapView()
    {
        var page = new Panel { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(10, 2, 10, 4) };
        _mapRow = new ActionRow(new Label { Text = "Placed at", AutoSize = true, Padding = new Padding(0, 7, 4, 0), UseMnemonic = false }, _mapPlace, _mapWhole) { Folds = true, Tips = _tips, Padding = new Padding(0, 3, 0, 3) };
        page.Controls.Add(_routeMap);
        page.Controls.Add(_mapRow);
        _mapPlace.SelectedIndexChanged += (_, _) => { if (_fillingMap || _mapPlace.SelectedItem is not MapPlace p) return; _mapPicked = p.Place.Key; FillMap(); };
        _mapWhole.Click += (_, _) => _routeMap.Frame();
        _tips.SetToolTip(_mapWhole, "Shows every spot of the route again");
        _tips.SetToolTip(_mapPlace, "The places this character is put in the game");
        _routeMap.Picked += stop =>
        {
            if (_current is not { } s) return;
            _timeline.PlayheadMinute = stop.Step.Start % Timeline.Day;
            _timeline.Select(StepKey.Of(s, stop.Step));
        };
        return page;
    }

    /// The table whose day is on the map: the picked step's, else the first with steps.
    ScheduleTable? MapTable() => _timeline.Selected is { } seg && _timeline.SelectedSchedule == _current ? seg.Table : _current?.Tables.FirstOrDefault(t => t.Entries.Count > 0);

    /// The route as the session has it now; nothing while the view isn't shown.
    void FillMap()
    {
        if (_mapRow == null || _tabs.Selected != MapView) return;
        if (_mapOf != _current?.Name) { _mapOf = _current?.Name; _mapPicked = null; }
        var day = Day();
        var places = day?.Places ?? [];
        var chosen = places.FirstOrDefault(p => p.Key == _mapPicked) ?? StepPlace();
        _fillingMap = true;
        try
        {
            _mapPlace.Items.Clear();
            foreach (var g in places.GroupBy(p => p.Where))
            {
                int n = 0;
                foreach (var p in g) _mapPlace.Items.Add(new MapPlace(p, g.Count() > 1 ? $"{g.Key} ({++n})" : g.Key));
            }
            _mapPlace.SelectedItem = _mapPlace.Items.Cast<MapPlace>().FirstOrDefault(p => p.Place.Key == chosen?.Key);
            _mapPlace.Enabled = _mapPlace.Items.Count > 1;
        }
        finally { _fillingMap = false; }
        var map = chosen == null ? null : AreaMaps.Of(_studio, chosen.Placement.Scene);
        _mapWhole.Enabled = map != null;
        _routeMap.Empty = _current == null ? "Choose a character on the left."
            : day is not { PlacesKnown: true } ? "Reading where it is placed…"
            : chosen == null ? "This character isn’t placed in any scene."
            : map == null ? "The game has no map of this place."
            : "Reading the map…";
        _routeMap.ShowRoute(chosen != null && map != null && MapTable() is { } t ? NpcRoute.Of(t, chosen.Placement) : null, MapMinute());
        if (map == _mapAsked) return;
        _mapAsked = map;
        _routeMap.ShowMap(null, null);
        if (map != null) _ = ReadMap(map);
    }

    /// The minute the gold mark is for: the picked step's, else the time bar's.
    int MapMinute() => _timeline.Selected is { } seg && !seg.Contains(_timeline.PlayheadMinute) ? seg.Start % Timeline.Day : _timeline.PlayheadMinute;

    async Task ReadMap(AreaMap map)
    {
        Bitmap? picture = null;
        try { picture = await Task.Run(() => AreaMaps.PictureOf(_studio, map)); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException) { }
        if (IsDisposed || _mapAsked != map) { picture?.Dispose(); return; }
        if (picture == null) _routeMap.Empty = "The map couldn’t be read from your game dump.";
        _routeMap.ShowMap(map, picture);
    }

    /// The map's picture is let go when the view is left (11 MB).
    void LeaveMap() { _mapAsked = null; _routeMap.ShowMap(null, null); }

    internal RouteMap RouteMapView => _routeMap;
    internal bool SwitchFits => _tabs.Fits && _tabs.Right <= _tabs.Parent!.ClientSize.Width;
    internal bool MapReady => _routeMap.Map != null;
}
