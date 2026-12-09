using OotModStudio.Scene;

namespace OotModStudio.Schedule;

/// One place of a character's day: the placement now, the layer (table) whose flag gates it (null: no layer's flag
/// does), the lines it says there, and how it stands against the game's own files.
/// <paramref name="InGame"/>: the game's own files place it there (a home); false: it was put there (moved, or
/// placed by a mod). <paramref name="Unsaved"/>: its scene has staged edits not written yet.
public sealed record DayPlace(NpcPlaces.Placed Placement, ScheduleTable? Table, PlaceLinesSpot? Lines, bool InGame, bool Unsaved)
{
    public string Where => Placement.Where;
    /// "shows after the Market flag" / "always there".
    public string When => Placement.Gate is { } g ? "shows " + g.Words : "always there";
    /// The key the Talk list knows the place by ("~place:scene#hash").
    public string Key => NpcDay.PlaceKey(Placement.Scene, Placement.Hash);
}

/// One layer (schedule table) of a character's day, in plain words: the places gated by its flag, the events it
/// hooks (talk, near, gathering) and, for a layer made for a new area, the area it is the row of.
public sealed record DayRow(ScheduleTable Table, IReadOnlyList<DayPlace> Places, IReadOnlyList<string> Events, string? Area)
{
    public string Label => Table.Index < 0 ? "Default" : Table.FriendlyLabel;
}

/// One row of the Places page: a layer and a place that goes with it (either may be missing), with the place's lines.
public sealed record DayPlaceRow(ScheduleTable? Table, NpcPlaces.Placed? Placement, PlaceLinesSpot? Lines);

/// A character's day as one read model (D1): who it is, where it is placed now and in the game, its layers in plain
/// words with their places and events, the lines it says at places, and what is changed (unsaved, moved, read from a
/// mod, lines in the text layer). Every view of the Schedules tab (the header, the Day page's step line, the Talk
/// list's place sections, the timeline's area rows, the Places page's rows, the character list's badges) reads its
/// answers here instead of building its own from the session's dictionaries; it needs no window, so it is tested on
/// plain data.
///
/// Built by <see cref="Of"/> from the session's parts (or from data made in a test); never changes once built. While
/// the scenes are not read yet (<paramref name="places"/> null) it knows the schedule only: <see cref="PlacesKnown"/>
/// is false and the place answers are empty.
public sealed class NpcDay
{
    public CharacterSchedule Schedule { get; }
    public string Character => Schedule.Character;
    /// "Adult Malon": the character's plain name (<see cref="PeopleNames"/>), never its file name.
    public string Name => PeopleNames.Name(Character);
    /// The scenes were read: the place answers are real (empty means not placed anywhere).
    public bool PlacesKnown { get; }
    /// Where it is placed now (staged edits included), in scene order.
    public IReadOnlyList<DayPlace> Places { get; }
    /// Its placements in the game's own files.
    public IReadOnlyList<NpcPlaces.Placed> GamePlaces { get; }
    public IReadOnlyList<DayRow> Rows { get; }
    /// The rows of new areas it was placed in, by table index ("At Link's House"; <see cref="AreaRows"/>).
    public IReadOnlyDictionary<int, string> AreaRows { get; }
    /// The talk / near / gathering events its layers hook, short names, once each.
    public IReadOnlyList<string> EventNames { get; }
    /// Every placement with lines of its own (as staged, else as the mod has them).
    public IReadOnlyList<PlaceLinesSpot> PlaceLines { get; }
    /// Its place lines have unsaved changes.
    public bool LinesUnsaved { get; }
    /// Its schedule has unsaved edits.
    public bool Unsaved { get; }
    /// Its schedule was read from a mod's own copy (the working mod changes it), not the game's file.
    public bool FromMod => Schedule.ReadFromMod != null;
    /// It stands somewhere the game's files don't place it, or no longer where they do.
    public bool Moved => PlacesKnown && (Places.Any(p => !p.InGame) || GamePlaces.Any(g => Places.All(p => p.Placement.Key != g.Key)));
    /// Lines of its message file in the text layer.
    public int TextLayerLines { get; }
    /// Changed in any way the character list marks: unsaved, read from a mod, moved, or with lines in the text layer.
    public bool Changed => Unsaved || LinesUnsaved || FromMod || Moved || TextLayerLines > 0 || Places.Any(p => p.Unsaved);

    NpcDay(CharacterSchedule s, bool known, IReadOnlyList<DayPlace> places, IReadOnlyList<NpcPlaces.Placed> game, IReadOnlyList<DayRow> rows,
        IReadOnlyDictionary<int, string> areas, IReadOnlyList<string> events, IReadOnlyList<PlaceLinesSpot> lines, bool linesUnsaved, bool unsaved, int layer)
    {
        Schedule = s; PlacesKnown = known; Places = places; GamePlaces = game; Rows = rows; AreaRows = areas; EventNames = events;
        PlaceLines = lines; LinesUnsaved = linesUnsaved; Unsaved = unsaved; TextLayerLines = layer;
    }

    /// The key the Talk list knows a place by.
    public static string PlaceKey(string scene, ulong hash) => "~place:" + scene + "#" + hash;

    /// A character's day. <paramref name="places"/>: the placement index's answer (null: not read yet).
    /// <paramref name="lines"/>: its place lines (<see cref="ScheduleSession.PlaceLinesOf"/>); <paramref name="dirtyScenes"/>:
    /// scenes with unsaved edits; <paramref name="linesUnsaved"/>: its place lines have unsaved changes;
    /// <paramref name="unsaved"/>: its schedule has; <paramref name="textLayerLines"/>: lines of its message file in
    /// the text layer.
    public static NpcDay Of(CharacterSchedule s, PlacementSnapshot? places, IReadOnlyList<PlaceLinesSpot>? lines = null, IReadOnlyCollection<string>? dirtyScenes = null,
        bool linesUnsaved = false, bool unsaved = false, int textLayerLines = 0)
    {
        lines ??= [];
        var dirty = dirtyScenes ?? [];
        var events = s.Tables.SelectMany(t => t.Events).SelectMany(e => new[] { e.EventName, e.TalkEvent, e.NearEvent }).OfType<string>()
            .Select(EventHook.ShortEvent).Where(x => x.Length > 0).Distinct().ToList();
        if (places == null)
        {
            var bare = s.Tables.Select(t => new DayRow(t, [], TableEvents(t), null)).ToList();
            return new NpcDay(s, false, [], [], bare, new Dictionary<int, string>(), events, lines, linesUnsaved, unsaved, textLayerLines);
        }
        var now = places.Of(s.Character);
        var game = places.GameOf(s.Character);
        var gameKeys = game.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        var dayPlaces = now.Select(p => new DayPlace(p, p.Gate is { } g ? s.Tables.LastOrDefault(g.Matches) : null, LinesAt(lines, p), gameKeys.Contains(p.Key), dirty.Contains(p.Scene))).ToList();
        var areas = s.InPack ? new Dictionary<int, string>() : OotModStudio.Schedule.AreaRows.Of(s, now, gameKeys);
        var rows = s.Tables.Select(t => new DayRow(t, dayPlaces.Where(p => p.Placement.Gate != null && p.Placement.Gate.Matches(t)).ToList(), TableEvents(t), areas.GetValueOrDefault(t.Index))).ToList();
        return new NpcDay(s, true, dayPlaces, game, rows, areas, events, lines, linesUnsaved, unsaved, textLayerLines);
    }

    static List<string> TableEvents(ScheduleTable t) => t.Events.SelectMany(e => new[] { e.TalkEvent, e.EventName, e.NearEvent }).OfType<string>()
        .Select(EventHook.ShortEvent).Where(x => x.Length > 0).Distinct().ToList();

    /// The lines said at a placement: by scene and instance, else by its instance name.
    public static PlaceLinesSpot? LinesAt(IEnumerable<PlaceLinesSpot> spots, NpcPlaces.Placed p) =>
        spots.FirstOrDefault(s => s.Scene == p.Scene && s.Hash == p.Hash) ?? (p.InstanceName != null ? spots.FirstOrDefault(s => s.Instance == p.InstanceName) : null);

    // ------------------------------------------------------------------ the sentences the views show

    /// The header's second line: where it is placed now, "Lon Lon Ranch (always), Market" (day sheet change 4: no file
    /// name; the name is the line above it); "Reading where it is placed…" while the scenes are not read.
    public string WhereNow => !PlacesKnown ? "Reading where it is placed…"
        : Places.Count == 0 ? "Not placed in any scene"
        : string.Join(", ", Places.GroupBy(x => x.Where).Select(g => g.Key + (g.All(x => x.Placement.Gate == null) ? " (always)" : "")));

    /// Where it is placed now, in a few words, places with unsaved moves marked: "Market (child) or Lon Lon Ranch
    /// (moved, not written yet)"; null while the scenes are not read.
    public string? PlaceSentence
    {
        get
        {
            if (!PlacesKnown) return null;
            if (Places.Count == 0) return "no place (not placed in any scene)";
            var names = Places.GroupBy(p => p.Where).Select(g => g.Key + (g.Any(p => p.Unsaved) ? " (moved, not written yet)" : "")).ToList();
            return names.Count <= 2 ? string.Join(" or ", names) : $"{names[0]} or {names.Count - 1} other places";
        }
    }

    /// What it does at a minute of the day on its first layer: "At 14:00: Wait at Action1"; the clock alone when
    /// it has no step there.
    public string At(int minute)
    {
        var t = Schedule.Tables.FirstOrDefault();
        var at = t == null ? null : Timeline.At(t, minute);
        return at == null ? ScheduleEntry.Clock(minute) : $"At {ScheduleEntry.Clock(minute)}: {at.Entry.Animation} at {at.Entry.Action}";
    }

    /// The facts of a step, one per line (day sheet change 3), each with its label: the row (layer), how long, where
    /// it stands (the place, then the spot), how it walks there, its mood, what it plays, and who waits for it there.
    /// <paramref name="plays"/>: what the step's sequence plays (the character's animation facts); <paramref name="waiters"/>:
    /// the plain names of characters timed on this step's place.
    public IReadOnlyList<(string Label, string Value)> StepFacts(Segment seg, string length, string plays, IReadOnlyList<string> waiters)
    {
        var e = seg.Entry;
        var res = new List<(string, string)>
        {
            ("Row", seg.Table.Index < 0 ? "Default" : $"{seg.Table.FriendlyLabel} ({seg.Table.Label})"),
            ("Lasts", length),
        };
        if (PlaceSentence is { } placeNow) res.Add(("Place", placeNow));
        else if (Schedule.Placements.FirstOrDefault() is { } p) res.Add(("Place", p.Where(e)));
        res.Add(("Spot", $"the {e.Action} spot"));
        if (e.MovingAS is { Length: > 0 } m) res.Add(("Walks with", m));
        if (e.Emotion != null) res.Add(("Mood", e.Emotion));
        if (plays.Length > 0) res.Add(("Plays", plays.StartsWith("plays ", StringComparison.Ordinal) ? plays["plays ".Length..] : plays));
        if (waiters.Count > 0) res.Add(("Waits here", $"{string.Join(", ", waiters)} wait{(waiters.Count == 1 ? "s" : "")} for {Name} at this place (gold edge)"));
        return res;
    }

    /// The step's facts as text, one "Label: value" per line (the inspector draws them as rows; tests and the
    /// clipboard read this).
    public string StepLine(Segment seg, string length, string plays, IReadOnlyList<string> waiters) =>
        string.Join("\r\n", StepFacts(seg, length, plays, waiters).Select(f => f.Label + ": " + f.Value));

    /// A place heading's second line (day sheet change 2: the location name on its own line, this under it, dimmer):
    /// whose spot it is and when it shows, in words; no file names.
    public static string PlaceDetail(DayPlace p) =>
        (p.InGame ? "its own spot in the game" : "a spot it was put at") + " · " + p.When + (p.Unsaved ? " · not written yet" : "");

    /// A row's condition in plain words (the day sheet's row view, 4.3): when the game uses it, and against Default.
    public static string RowSentence(ScheduleTable t) => t.Index < 0
        ? "The Default row: used whenever no story row's flag applies."
        : $"A story row, used when: {t.FriendlyLabel}. While it applies it wins over Default. The exact flag is in the tooltip and in \"As text\".";

    /// The Day page's line when no step is selected: where it is, then what a click does.
    public string IdleLine => (PlaceSentence is { } place ? $"{Name} is at {place}.{Environment.NewLine}" : "") +
                              "Click a node to change what it plays. Drag it to another time, layer or character, or into the storage box.";

    /// The Talk list's place sections: the places it was put (not where the game places it) and those with lines of
    /// its own, with the lines said there. None for a quest-step schedule (place lines go on its own schedule).
    public IReadOnlyList<Dialogue.PlaceText> PlaceSections()
    {
        if (!PlacesKnown || Schedule.InPack) return [];
        string file = OotModStudio.Schedule.PlaceLines.MessageFile(Character);
        var res = new List<Dialogue.PlaceText>();
        foreach (var p in Places)
        {
            var sp = p.Lines;
            if (sp == null && p.InGame) continue;   // one of its own places, without lines of its own
            // the usual lines a move copied there are not listed: the section offers a line to type, which replaces them
            bool usual = sp is { Usual: true };
            if (usual) sp = null;
            // day sheet change 2: the place's name heads the section; the detail is the dimmer row under it
            res.Add(new Dialogue.PlaceText(p.Key, p.Where, file, sp?.LabelList ?? [], sp?.Lines ?? [], LinesUnsaved,
                "Experimental: not tested in the game yet. " +
                $"What {Name} says when talked to at {p.Where} ({p.Placement.Scene}, instance {p.Placement.Hash}). Everywhere else it says its usual talk. " +
                (usual ? $"Until you add lines here, {Name} says its usual opening lines there (copied when it was moved, so its home talk doesn't run there). " : "") +
                "Saved with the schedule's Save to mod.", "Experimental · " + (usual ? "usual lines · " : "") + PlaceDetail(p)));
        }
        return res;
    }

    /// The Places page's rows: each layer with the places its flag gates (a layer gating none stands alone), then
    /// the places no layer's flag gates.
    public IReadOnlyList<DayPlaceRow> PlaceRows()
    {
        var res = new List<DayPlaceRow>();
        if (!PlacesKnown) return res;
        var w = NpcPlaces.Where(Character, Schedule, Places.Select(p => p.Placement).ToList());
        foreach (var t in w.Tables)
        {
            if (t.Placements.Count == 0) res.Add(new DayPlaceRow(t.Table, null, null));
            foreach (var p in t.Placements) res.Add(new DayPlaceRow(t.Table, p, LinesAt(PlaceLines, p)));
        }
        foreach (var p in w.Unmatched) res.Add(new DayPlaceRow(null, p, LinesAt(PlaceLines, p)));
        return res;
    }

    /// The place a Talk list key names, now; null when it is gone.
    public DayPlace? PlaceByKey(string key) => Places.FirstOrDefault(p => p.Key == key);

    /// The character list's badges: "M" read from a mod or moved, "T" lines in the text layer; "" when neither.
    public string Badges => ((FromMod || Moved) ? "M" : "") + (TextLayerLines > 0 ? (FromMod || Moved ? " " : "") + "T" : "");

    /// What the badges mean, for the tooltip.
    public string? BadgeTip
    {
        get
        {
            var parts = new List<string>();
            if (FromMod) parts.Add("its schedule is read from the working mod's own copy");
            if (Moved) parts.Add("it is placed somewhere the game's files don't place it" + (Places.Any(p => p.Unsaved) ? " (not written yet)" : ""));
            if (TextLayerLines > 0) parts.Add($"{TextLayerLines} of its lines {(TextLayerLines == 1 ? "is" : "are")} in your text layer");
            return parts.Count == 0 ? null : "Changed: " + string.Join("; ", parts) + ".";
        }
    }
}
