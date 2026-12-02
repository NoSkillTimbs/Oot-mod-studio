using System.Text.Json;
using OotModStudio.Workspace;

namespace OotModStudio.Schedule;

/// A schedule node lifted off a timeline: what a character does during a step (its animations, emotion and the
/// other settings of the step), with the length it had. It can be kept in the storage box and put on any
/// character's timeline; the place (the step's action) never travels, so the receiver stays where its own step is.
public sealed class StoredNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Animation { get; set; } = "";
    /// What to show instead of the sequence name: the imported clip a spare sequence plays (see SequenceSlots).
    /// The step still names <see cref="Animation"/>.
    public string? Label { get; set; }
    public string Character { get; set; } = "";
    /// The action (place) it was lifted from: shown, and used for its colour; not applied when placed.
    public string Action { get; set; } = "";
    public int Minutes { get; set; } = 30;
    /// The step element as BYML (keeps hashes and types exactly).
    public byte[] Step { get; set; } = [];

    public Dictionary<string, object?> StepDoc() => BymlDoc.Parse(Step) as Dictionary<string, object?> ?? [];

    /// <paramref name="label"/>: the imported clip the step's sequence plays, when it is a spare sequence bound to one.
    public static StoredNode From(CharacterSchedule s, Segment seg, string? label = null) => new()
    {
        Animation = seg.Entry.Animation, Label = label, Character = s.Character, Action = seg.Entry.Action, Minutes = Math.Min(seg.Minutes, Timeline.Day),
        Step = BymlDoc.Write(ScheduleEditor.Copy(seg.Entry.Raw)),
    };

    /// A new node that plays one animation sequence (nothing else set).
    public static StoredNode New(string animation, int minutes, string character = "") => new()
    {
        Animation = animation, Character = character, Action = "", Minutes = Math.Clamp(minutes, 1, Timeline.Day),
        Step = BymlDoc.Write(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["Setting"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["ArrivalAS"] = animation, ["EventContinueArrivalAS"] = true },
        }),
    };
}

/// Where the Schedules tab keeps the user's own files, and the switch that keeps tools away from them.
public static class ScheduleFiles
{
    public static string Folder => AppPaths.Local;
    /// The user's storage box.
    public static string Storage => Path.Combine(Folder, "schedule_nodes.json");
    /// The cache of scene placements.
    public static string PlacesCache => Path.Combine(Folder, "schedule_places.json");
    /// The regions the user moved characters to in the Schedules list (actor -> region).
    public static string CharacterRegions => Path.Combine(Folder, "character_regions.json");

    /// The user's region choices (empty when there are none or the file can't be read).
    public static Dictionary<string, string> ReadCharacterRegions()
    {
        try
        {
            if (File.Exists(CharacterRegions) && System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(CharacterRegions)) is { } d)
                return new Dictionary<string, string>(d, StringComparer.Ordinal);
        }
        catch { }
        return new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// Saves them; never while <see cref="KeepOut"/> is set (tests, pictures).
    public static void SaveCharacterRegions(IReadOnlyDictionary<string, string> regions)
    {
        if (KeepOut) return;
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(CharacterRegions, System.Text.Json.JsonSerializer.Serialize(regions, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    /// Set by anything that is not the user working in the app (the test run, offscreen pictures, the CLI's
    /// screenshot command): the user's storage box can then not be opened at all (<see cref="NodeStore"/> throws
    /// without a file of its own) and the places cache is read but never written.
    public static bool KeepOut { get; set; }
}

/// The storage box: nodes kept between characters and between sessions. The user's own box is
/// <see cref="ScheduleFiles.Storage"/> (<see cref="OpenUsers"/>); everything else names its own file.
public sealed class NodeStore
{
    public List<StoredNode> Nodes { get; private set; } = [];
    public string File { get; }
    public event Action? Changed;

    /// Entries of the file this version can't read (a damaged step): kept and written back untouched, never dropped.
    readonly List<StoredNode> _unreadable = [];
    /// Nodes removed here, so a merge with the file on save doesn't bring them back.
    readonly HashSet<string> _removed = new(StringComparer.Ordinal);
    bool _backedUp;

    /// The user's own storage box. Refused while <see cref="ScheduleFiles.KeepOut"/> is set: a test or a picture
    /// that got here would put its nodes among the user's.
    public static NodeStore OpenUsers()
    {
        if (ScheduleFiles.KeepOut) throw new InvalidOperationException("The user's storage box is off limits here (tests and offscreen pictures use a throwaway storage file).");
        return new NodeStore(ScheduleFiles.Storage);
    }

    /// A storage file that is thrown away with the process' temp files: for pictures and tests.
    public static NodeStore Throwaway() => new(Path.Combine(Path.GetTempPath(), $"oms-throwaway-nodes-{Guid.NewGuid():N}.json"));

    /// Deletes a throwaway store's files.
    public void Discard()
    {
        foreach (var f in new[] { File, File + ".tmp", File + ".unreadable", Path.ChangeExtension(File, ".bak.json") })
            try { System.IO.File.Delete(f); } catch { }
    }

    public NodeStore(string file)
    {
        File = Path.GetFullPath(file);
        if (ScheduleFiles.KeepOut && File.Equals(Path.GetFullPath(ScheduleFiles.Storage), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The user's storage box is off limits here (tests and offscreen pictures use a throwaway storage file).");
        var (good, bad, failed) = ReadFile();
        Nodes = good;
        _unreadable.AddRange(bad);
        // unreadable as a whole: kept aside, so the next save doesn't write over whatever was in it
        if (failed) try { System.IO.File.Copy(File, File + ".unreadable", overwrite: true); } catch { }
    }

    static bool Readable(StoredNode n) { try { return n.Step.Length > 0 && n.StepDoc() != null; } catch { return false; } }

    (List<StoredNode> Good, List<StoredNode> Bad, bool Failed) ReadFile()
    {
        try
        {
            if (!System.IO.File.Exists(File)) return ([], [], false);
            var read = JsonSerializer.Deserialize<List<StoredNode>>(System.IO.File.ReadAllText(File)) ?? [];
            return (read.Where(Readable).ToList(), read.Where(n => !Readable(n)).ToList(), false);
        }
        catch { return ([], [], true); }
    }

    public void Add(StoredNode n)
    {
        Nodes.Add(n);
        Save();
    }

    public void Remove(StoredNode n) { if (Nodes.Remove(n)) { _removed.Add(n.Id); Save(); } }

    /// A node was changed (its length): saves.
    public void Touch() => Save();

    public void Move(StoredNode n, int to)
    {
        int from = Nodes.IndexOf(n);
        if (from < 0) return;
        Nodes.RemoveAt(from);
        Nodes.Insert(Math.Clamp(to > from ? to - 1 : to, 0, Nodes.Count), n);
        Save();
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            // The file is shared: a second window of the app, or a tool, may have stored nodes since this one read it.
            // Their nodes are kept (added after ours) instead of being written over; only nodes removed here go.
            var (onDisk, badOnDisk, failed) = ReadFile();
            if (!failed)
            {
                var mine = Nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var n in onDisk) if (!mine.Contains(n.Id) && !_removed.Contains(n.Id)) { Nodes.Add(n); mine.Add(n.Id); }
                foreach (var n in badOnDisk) if (_unreadable.All(u => u.Id != n.Id)) _unreadable.Add(n);
            }
            // one copy of the file as it was before this session's first change
            if (!_backedUp && System.IO.File.Exists(File)) { try { System.IO.File.Copy(File, Path.ChangeExtension(File, ".bak.json"), overwrite: true); } catch { } }
            _backedUp = true;
            string tmp = File + ".tmp";
            System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(Nodes.Concat(_unreadable).ToList()));
            System.IO.File.Move(tmp, File, overwrite: true);
        }
        catch { }
        Changed?.Invoke();
    }
}
