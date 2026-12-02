using OotModStudio.Schedule;

namespace OotModStudio.Mods;

/// One of the game's RSDB tables (RSDB/&lt;Name&gt;.Product.&lt;ver&gt;.rstbl.byml.zs) as a mod has it: a BYML list of rows,
/// each a dictionary with its id in "__RowId", sorted ordinally by that id (every table of the game is, and the game
/// looks rows up by id). Rows are added, replaced and removed by id, keeping that order; everything else of the file
/// stays as it was (<see cref="BymlDoc"/> writes the game's tables back byte for byte). Written through
/// <see cref="ModWrites"/>, which packs these with no zstd dictionary, as the game stores them.
public sealed class RsdbTable
{
    public const string Folder = "RSDB/";
    public const string Suffix = ".rstbl.byml.zs";
    public const string IdKey = "__RowId";

    public string RomfsPath { get; }
    public ushort Version { get; }
    public List<object?> Rows { get; }
    /// The mod folder the rows were read from; null: the game's own table.
    public string? ReadFromMod { get; }

    RsdbTable(string romfsPath, ushort version, List<object?> rows, string? fromMod)
    {
        RomfsPath = romfsPath; Version = version; Rows = rows; ReadFromMod = fromMod;
    }

    /// The romfs path of the newest copy of a table the game has ("EventSetting" -> "RSDB/EventSetting.Product.111.rstbl.byml.zs").
    public static string PathOf(Studio studio, string name)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed (Settings: game .nup or romfs).");
        string prefix = Folder + name + ".Product.";
        static int Ver(string p, int from) => int.TryParse(p[from..^Suffix.Length], out int v) ? v : -1;
        return van.Paths.Where(p => p.StartsWith(prefix, StringComparison.Ordinal) && p.EndsWith(Suffix, StringComparison.Ordinal) && Ver(p, prefix.Length) >= 0)
                        .OrderBy(p => Ver(p, prefix.Length)).LastOrDefault()
               ?? throw new FileNotFoundException($"The game has no RSDB table {name}.");
    }

    /// The table as the mod has it (its copy, else the game's).
    public static RsdbTable Read(Studio studio, string romfsPath, string? modRoot)
    {
        var f = ModdedRomfs.Read(studio, romfsPath, modRoot) ?? throw new FileNotFoundException($"Neither the mod nor the game has {romfsPath}.");
        if (BymlDoc.Parse(f.Plain, out ushort ver) is not List<object?> rows) throw new InvalidDataException($"{romfsPath} is not a list of rows.");
        return new RsdbTable(romfsPath, ver, rows, f.ModRoot);
    }

    public static string? IdOf(object? row) => (row as Dictionary<string, object?>)?.GetValueOrDefault(IdKey) as string;

    public IEnumerable<string> Ids => Rows.Select(IdOf).OfType<string>();

    /// Whether the rows are in the game's order (ordinal by id, no id twice).
    public bool Sorted
    {
        get
        {
            string? last = null;
            foreach (var id in Rows.Select(IdOf))
            {
                if (id == null || (last != null && string.CompareOrdinal(last, id) >= 0)) return false;
                last = id;
            }
            return true;
        }
    }

    int IndexOf(string id)
    {
        // binary search: the tables are sorted (a mod's unsorted copy falls back to a scan)
        int lo = 0, hi = Rows.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            int c = string.CompareOrdinal(IdOf(Rows[mid]), id);
            if (c == 0) return mid;
            if (c < 0) lo = mid + 1; else hi = mid - 1;
        }
        return Rows.FindIndex(r => IdOf(r) == id);
    }

    public Dictionary<string, object?>? Find(string id) => IndexOf(id) is >= 0 and var i ? (Dictionary<string, object?>)Rows[i]! : null;

    /// Adds the row, or replaces the row with its id, at its place in id order. Returns true when it replaced one.
    public bool Put(Dictionary<string, object?> row)
    {
        string id = IdOf(row) ?? throw new ArgumentException("A row needs its " + IdKey + ".");
        int at = IndexOf(id);
        if (at >= 0) { Rows[at] = row; return true; }
        int i = Rows.FindIndex(r => string.CompareOrdinal(IdOf(r), id) > 0);
        Rows.Insert(i < 0 ? Rows.Count : i, row);
        return false;
    }

    /// Removes the row with that id; false when there is none.
    public bool Remove(string id)
    {
        int at = IndexOf(id);
        if (at < 0) return false;
        Rows.RemoveAt(at);
        return true;
    }

    public byte[] ToBytes() => BymlDoc.Write(Rows, Version);
}

/// The two tables an event (a talk) needs a row in, and the rows a new talk event gets.
///   RSDB/EventSetting: the event's flow (FlowchartFileName "Work/Event/EventFlow/&lt;Flow&gt;.evfc") and entry point, with
///     its component list (NPCTalkNoPause for a talk), base setting, sound and XLink settings.
///   RSDB/GameAnalyzedEventInfo: what the game worked out about the event ahead of time: the flows it calls
///     (SubFlowList) and a camera block (RecordedCameraInfoLastFrame, FixedTerrainCalcCenterInfo).
/// A schedule names an event by its EventSetting row: "Work/Event/EventSetting/&lt;Row&gt;.engine__event__EventSettingParam.gyml".
public static class EventTables
{
    public const string EventSetting = "EventSetting";
    public const string GameAnalyzedEventInfo = "GameAnalyzedEventInfo";
    /// A plain talk row of the game (a field note's): its settings are a talk's defaults.
    public const string PlainTalkRow = "HrlField_Note_01_D_T";

    public static string EventReference(string row) => $"Work/Event/EventSetting/{row}.engine__event__EventSettingParam.gyml";
    public static string FlowchartFile(string flow) => $"Work/Event/EventFlow/{flow}.evfc";

    static readonly string[] TalkSettings = ["EventBaseSetting", "EventSettingComponentList", "EventSoundSetting", "EventXLinkSetting"];

    /// The EventSetting row of a new talk event: entry point "Talk" of the flow, the other settings copied from
    /// <paramref name="like"/> (the character's own talk row; else the defaults of a plain talk).
    public static Dictionary<string, object?> TalkRow(string id, string flow, Dictionary<string, object?>? like)
    {
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["EntryPointName"] = "Talk",
            ["EventBaseSetting"] = "Work/Event/EventSetting/EventSettingComponent/GameEventBaseSetting/StarterPos.game__event__GameEventBaseSetting.gyml",
            ["EventSettingComponentList"] = "Work/Event/EventSetting/EventSettingComponentList/NPCTalkNoPause.engine__event__EventSettingComponentList.gyml",
            ["EventSoundSetting"] = "Work/Event/GameEventSoundSetting/Default.game__event__GameEventSoundSetting.gyml",
            ["EventXLinkSetting"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["ELinkUserName"] = "", ["IsCreateELink"] = false, ["IsCreateSLink"] = false, ["SLinkUserName"] = "" },
            ["ExtraResources"] = new Dictionary<string, object?>(StringComparer.Ordinal) { ["CameraAnimation"] = "", ["EventAS"] = new List<object?>(), ["EventModelAnimations"] = new List<object?>() },
            ["FlowchartFileName"] = FlowchartFile(flow),
            [RsdbTable.IdKey] = id,
        };
        if (like != null)
            foreach (var k in TalkSettings)
                if (like.TryGetValue(k, out var v) && v != null) row[k] = ScheduleEditor.DeepCopy(v);
        return row;
    }

    /// The GameAnalyzedEventInfo row of a new talk event: the flows it calls, and the camera block of
    /// <paramref name="like"/> (a plain talk's row). No SubFlowList when it calls none (as the game's rows).
    public static Dictionary<string, object?> AnalyzedRow(string id, IReadOnlyList<string> subFlows, Dictionary<string, object?>? like)
    {
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["FixedTerrainCalcCenterInfo"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["CalcCenter"] = new List<object?> { 0f, 0f, 0f }, ["FinishFrame"] = -1, ["IsEnable"] = false,
            },
            ["RecordedCameraInfoLastFrame"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["CameraAt"] = new List<object?> { 0f, 0f, 0f }, ["CameraPos"] = new List<object?> { 0f, 0f, 0f }, ["CameraUp"] = new List<object?> { 0f, 1f, 0f }, ["Frame"] = 0,
            },
            [RsdbTable.IdKey] = id,
        };
        if (like != null)
            foreach (var k in new[] { "FixedTerrainCalcCenterInfo", "RecordedCameraInfoLastFrame" })
                if (like.TryGetValue(k, out var v) && v != null) row[k] = ScheduleEditor.DeepCopy(v);
        var subs = subFlows.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).Select(s => (object?)s).ToList();
        if (subs.Count > 0) row["SubFlowList"] = subs;
        return row;
    }
}
