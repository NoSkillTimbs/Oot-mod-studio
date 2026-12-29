namespace OotModStudio.Schedule;

/// One timed step of a schedule (an element of ActionSchedule): from its start time until the next step starts,
/// the character goes to the place of its action and plays the arrival animation sequence there.
public sealed class ScheduleEntry
{
    public required Dictionary<string, object?> Raw { get; init; }   // the BYML element (edited in place by edits)
    public int Index { get; set; }

    public int StartMinute => MinuteOf(Raw);
    public uint DivisionHash => Raw.GetValueOrDefault("ActionTimeDivision") is uint u ? u : ScheduleHashes.Always;
    public string Division => ScheduleHashes.Name(DivisionHash);
    public uint ActionHash => Raw.GetValueOrDefault("ActionType") is uint u ? u : ScheduleHashes.DefaultAction;
    /// Action1…ActionN (stand at the AnchorActionN placed for this character), WanderN, SleepN, GoBackHome.
    public string Action => ScheduleHashes.Name(ActionHash);
    public string? AnchorInstanceName => Raw.GetValueOrDefault("AnchorInstanceName") as string;

    Dictionary<string, object?>? Setting => Raw.GetValueOrDefault("Setting") as Dictionary<string, object?>;
    public string? S(string key) => Setting?.GetValueOrDefault(key) as string;
    /// The animation sequence played on arrival (an AS state of the character's .asb, e.g. Act_Find_D, Wait, Rest).
    public string? ArrivalAS => S("ArrivalAS");
    public string? WaitArrivalAS => S("WaitArrivalAS");
    public string? MovingAS => S("MovingAS");
    public string? Emotion => Setting?.GetValueOrDefault("Emotion") is uint e ? ScheduleHashes.Name(e) : null;
    /// The animation shown for the segment: the arrival AS, else the waiting one, else the game's default (Wait).
    public string Animation => ArrivalAS is { Length: > 0 } a ? a : WaitArrivalAS is { Length: > 0 } w ? w : "(default)";

    /// A stored number as an int. The game's files hold StartTime and StartTime_Minutes as unsigned ints; every
    /// number type BYML has is accepted, so a file another tool wrote reads the same everywhere (start, sort, edit).
    public static int Int(object? o) => o switch { int i => i, uint u => (int)u, long l => (int)l, ulong ul => (int)ul, float f => (int)f, double d => (int)d, _ => 0 };

    /// The minute of the day a step element starts at.
    public static int MinuteOf(Dictionary<string, object?> raw) =>
        Math.Clamp(Int(raw.GetValueOrDefault("StartTime")) * 60 + Int(raw.GetValueOrDefault("StartTime_Minutes")), 0, 24 * 60 - 1);

    /// Whether two steps stand at the same place: the same action and the same named anchor. The action alone is
    /// not the place (<see cref="Placement.AnchorFor"/> takes a named anchor first), so one rule decides it for
    /// removing, resizing and the "step times never move" check. In the game's own files no two neighbouring steps
    /// share an action with different anchors (0 of 557 neighbouring pairs; 9 share an action), so today this is the
    /// action; a mod's file may differ.
    public static bool SamePlace(ScheduleEntry a, ScheduleEntry b) =>
        a.ActionHash == b.ActionHash && string.Equals(a.AnchorInstanceName ?? "", b.AnchorInstanceName ?? "", StringComparison.Ordinal);

    public static string Clock(int minute) { minute = ((minute % 1440) + 1440) % 1440; return $"{minute / 60:00}:{minute % 60:00}"; }
}

/// An event hook of a schedule table (EventEntry): talk / near / gathering events.
public sealed record EventHook(string Type, string? EventName, string? NearEvent, string? TalkEvent, IReadOnlyList<string> TargetActors, IReadOnlyList<uint> TargetActions)
{
    public bool IsGathering => Type.EndsWith("OnActorGathering", StringComparison.Ordinal);
    public static string ShortEvent(string? e) => e == null ? "" : Path.GetFileName(e).Split('.')[0];
    public static string ActorOf(string reference) => Path.GetFileName(reference).Split('.')[0];
}

/// DefaultSchedule or one of the ConditionalSchedule entries: a 24-hour day of steps, active while its condition holds.
public sealed class ScheduleTable
{
    public required Dictionary<string, object?> Raw { get; init; }
    /// -1 = DefaultSchedule, else the index in ConditionalSchedule.
    public int Index { get; init; }
    public string? Condition => Raw.GetValueOrDefault("ConditionFlag") as string;
    public bool Reverse => Raw.GetValueOrDefault("IsReverseCondition") is true;
    public List<ScheduleEntry> Entries { get; } = [];
    public List<EventHook> Events { get; } = [];
    /// The exact label: the table number, the reverse marker and the flag name as the file has them.
    public string Label => Index < 0 ? "Default" : $"#{Index} {(Reverse ? "not " : "")}{Condition}";
    public string Key => Index < 0 ? "default" : Index.ToString();
    /// The condition as a short plain phrase ("After Goto Hyrule Castle, step 3"); "Default" for the default table.
    public string FriendlyLabel => Index < 0 ? "Default" : ConditionWords.Phrase(Condition, Reverse).Text;
}

/// Where a character stands for an action: an Anchor* actor linked to its placement in a scene (Banc).
public sealed record Anchor(string Name, float X, float Y, float Z, float RotY);

/// One placement of a scheduled character in a scene, with the anchors it is linked to.
public sealed record Placement(string Scene, float X, float Y, float Z, float MoveRadius, IReadOnlyList<Anchor> Anchors)
{
    /// The anchor a step sends its character to, by name: AnchorActionN for ActionN, AnchorSleep for SleepN,
    /// AnchorGoBackHome; the step's AnchorInstanceName when it names one. Null: the placement itself (WanderN).
    public static string? AnchorName(ScheduleEntry e) => e.AnchorInstanceName ?? e.Action switch
    {
        var a when a.StartsWith("Action", StringComparison.Ordinal) => "Anchor" + a,
        "GoBackHome" => "AnchorGoBackHome",
        var a when a.StartsWith("Sleep", StringComparison.Ordinal) => "AnchorSleep",
        _ => null,
    };

    public Anchor? AnchorFor(ScheduleEntry e)
    {
        string? want = AnchorName(e);
        return want == null ? null : Anchors.FirstOrDefault(x => x.Name == want) ?? Anchors.FirstOrDefault(x => x.Name.StartsWith(want, StringComparison.Ordinal));
    }

    public string Where(ScheduleEntry e) => AnchorFor(e) is { } a ? $"{a.Name} ({a.X:0.#}, {a.Y:0.#}, {a.Z:0.#})"
        : e.Action.StartsWith("Wander", StringComparison.Ordinal) ? $"wanders within {MoveRadius:0.#} m of ({X:0.#}, {Y:0.#}, {Z:0.#})"
        : $"placement ({X:0.#}, {Y:0.#}, {Z:0.#})";
}

/// A character's schedule file (Component/AIScheduleParam/&lt;Name&gt;.game__component__AIScheduleParam.bgyml, or a
/// quest-step variant inside Pack/AIScheduleParam.pack.zs).
public sealed class CharacterSchedule
{
    public required string Name { get; init; }            // file stem: the actor (or step variant) name
    public required string RomfsPath { get; init; }       // the loose file, or the pack
    public string? PackMember { get; init; }              // member path inside the pack
    public string? Parent { get; init; }                  // $parent (inheritance), as a romfs path
    /// The file's own document (what gets written back).
    public required Dictionary<string, object?> Own { get; set; }
    /// The document with its parents merged in (what the game uses).
    public required Dictionary<string, object?> Merged { get; set; }
    public byte[] OriginalBytes { get; set; } = [];
    /// The mod folder this copy was read from; null = the game's own file.
    public string? ReadFromMod { get; set; }
    public ushort Version { get; init; } = 7;
    public List<ScheduleTable> Tables { get; } = [];
    public List<Placement> Placements { get; } = [];
    /// The actor this schedule drives (for step variants: the actor named at the end of the file name).
    public string Character { get; init; } = "";
    public bool InPack => PackMember != null;
    public int StepCount => Tables.Sum(t => t.Entries.Count);
    public bool HasClock => Tables.Any(t => t.Entries.Count > 1);
}

/// One stretch of the day in a table's timeline, [Start, End) in minutes; End may pass 24:00 (the last step runs on
/// into the next morning until the first step's time).
public sealed record Segment(ScheduleTable Table, ScheduleEntry Entry, int Start, int End)
{
    public int Minutes => End - Start;
    public bool Contains(int minute) => (minute >= Start && minute < End) || (minute + 1440 >= Start && minute + 1440 < End);
    public override string ToString() => $"{ScheduleEntry.Clock(Start)}-{ScheduleEntry.Clock(End)} {Entry.Action} {Entry.Animation}";
}

/// A step named by value: the schedule, the table (its index, -1 = Default) and the minute it starts. Steps and
/// tables are rebuilt by every edit, undo and reload, so whatever outlives one (a selection, a drag, a resize)
/// carries this and looks the live step up again; it finds nothing when the step is gone.
public readonly record struct StepKey(string Schedule, int Table, int Start)
{
    public static StepKey Of(CharacterSchedule s, Segment seg) => new(s.Name, seg.Table.Index, seg.Start % Timeline.Day);

    public ScheduleTable? TableIn(CharacterSchedule s)
    {
        int table = Table;
        return s.Name == Schedule ? s.Tables.FirstOrDefault(t => t.Index == table) : null;
    }

    /// The live step: the one of that table starting exactly at the minute; null when there is none any more.
    public Segment? In(CharacterSchedule? s)
    {
        if (s == null || TableIn(s) is not { } t) return null;
        int start = Start;
        return Timeline.Segments(t).FirstOrDefault(x => x.Start % Timeline.Day == start);
    }
}

public static class Timeline
{
    public const int Day = 24 * 60;

    /// The table's day as segments in start order. A single step (or none) covers the whole day.
    public static List<Segment> Segments(ScheduleTable t)
    {
        var e = t.Entries.OrderBy(x => x.StartMinute).ThenBy(x => x.Index).ToList();
        var res = new List<Segment>();
        if (e.Count == 0) return res;
        if (e.Count == 1) { res.Add(new Segment(t, e[0], e[0].StartMinute, e[0].StartMinute + Day)); return res; }
        for (int i = 0; i < e.Count; i++)
        {
            int s = e[i].StartMinute;
            int end = i + 1 < e.Count ? e[i + 1].StartMinute : e[0].StartMinute + Day;
            if (end > s) res.Add(new Segment(t, e[i], s, end));
        }
        return res;
    }

    /// The segment running at a minute of the day.
    public static Segment? At(ScheduleTable t, int minute) => Segments(t).FirstOrDefault(s => s.Contains(minute));
}
