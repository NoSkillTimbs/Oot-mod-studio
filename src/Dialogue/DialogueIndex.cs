using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OotModStudio.Workspace;

namespace OotModStudio.Dialogue;

/// Which message labels each event flow speaks. Event flows (Event/EventFlow/&lt;Name&gt;.bfevfl.zs) hold their message
/// references as strings "EventFlowMsg/Npc_Hylia_Malon_Adult:Talk_09" (&lt;Folder&gt;/&lt;File&gt;:&lt;Label&gt;);
/// <see cref="EventFlowFile"/> reads them (<see cref="EventFlowFile.References"/>), and a flow is known by its own
/// name: where the game has "X.bfevfl" and "X.110.bfevfl" the newer file is flow "X". Only the game's flows are
/// read, never a mod's; the flows themselves are never edited here.
/// It also knows the conversations: which lines are spoken together and in which order (see
/// <see cref="FlowConversations"/>; the flows are read with <see cref="EventFlowFile"/>, what starts them comes from
/// the game's event table and the schedules).
public sealed class DialogueIndex
{
    public const string FlowFolder = "Event/EventFlow/";
    public const string FlowSuffix = ".bfevfl.zs";
    readonly Dictionary<string, List<string>> _byFlow;                       // flow -> references, sorted
    readonly Dictionary<string, List<string>> _byRef = new(StringComparer.Ordinal);   // reference -> flows, sorted
    readonly HashSet<string> _filesSpoken = new(StringComparer.Ordinal);     // "EventFlowMsg/X" with at least one reference

    readonly List<Conversation> _conversations = [];
    readonly Dictionary<string, List<ConversationPlace>> _places = new(StringComparer.Ordinal);       // reference -> where it is said
    readonly Dictionary<string, List<Conversation>> _byFile = new(StringComparer.Ordinal);           // "EventFlowMsg/X" -> conversations with a line of it

    public DialogueIndex(IDictionary<string, List<string>> referencesByFlow, IEnumerable<Conversation>? conversations = null)
    {
        foreach (var c in conversations ?? [])
        {
            _conversations.Add(c);
            var files = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < c.Rows.Count; i++)
                if (c.Rows[i].Reference is { } r)
                {
                    if (!_places.TryGetValue(r, out var places)) _places[r] = places = [];
                    places.Add(new ConversationPlace(c, i));
                    string file = r[..r.IndexOf(':')];
                    if (files.Add(file))
                    {
                        if (!_byFile.TryGetValue(file, out var list)) _byFile[file] = list = [];
                        list.Add(c);
                    }
                }
        }
        _byFlow = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (flow, refs) in referencesByFlow.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var list = refs.Distinct(StringComparer.Ordinal).OrderBy(r => r, StringComparer.Ordinal).ToList();
            _byFlow[flow] = list;
            foreach (var r in list)
            {
                if (!_byRef.TryGetValue(r, out var flows)) _byRef[r] = flows = [];
                flows.Add(flow);
                _filesSpoken.Add(r[..r.IndexOf(':')]);
            }
        }
    }

    // ------------------------------------------------------------------ conversations

    IReadOnlySet<string>? _once;
    /// Whether a line plays only one time in the game (<see cref="TalkCards.OnlyOnce"/>).
    public bool PlaysOnce(string reference) => Once.Contains(reference);
    /// Worked out over the whole game's conversations: asked for once off the window's thread, when the index is read.
    internal IReadOnlySet<string> Once => _once ??= TalkCards.OnlyOnce(_conversations);

    /// Every conversation of the game that says at least one line.
    public IReadOnlyList<Conversation> Conversations => _conversations;

    /// Where a line is said: every row of every conversation that lists it, in row order per conversation.
    public IReadOnlyList<ConversationPlace> PlacesOf(string file, string label) => _places.TryGetValue(DialogueStore.Reference(file, label), out var l) ? l : [];

    public IReadOnlyList<ConversationPlace> PlacesOf(DialogueLine line) => PlacesOf(line.File, line.Label);

    /// The conversations of a character: those of its own flows and those anywhere that say a line of its message
    /// file. Order: what its own schedule starts (default schedule first; Talk before Near), what other schedules
    /// start, the other entry points of its flows, then other flows.
    public List<Conversation> ConversationsFor(string character)
    {
        var res = new List<Conversation>();
        var seen = new HashSet<Conversation>();
        if (_byFile.TryGetValue("EventFlowMsg/" + character, out var own)) foreach (var c in own) if (seen.Add(c)) res.Add(c);
        foreach (var c in _conversations)
            if ((c.Flow == character || c.Flow.StartsWith(character + "_", StringComparison.Ordinal)) && seen.Add(c)) res.Add(c);
        (int, int, int, string) Rank(Conversation c)
        {
            var t = c.Triggers.FirstOrDefault(t => t.Character == character && t.Schedule == character) ?? c.Triggers.FirstOrDefault(t => t.Character == character) ?? c.Triggers.FirstOrDefault();
            int hook = t == null ? 9 : t.Hook.StartsWith("Talk", StringComparison.Ordinal) ? 0 : t.Hook.StartsWith("Near", StringComparison.Ordinal) ? 1 : 2;
            bool mine = c.Flow == character || c.Flow.StartsWith(character + "_", StringComparison.Ordinal);
            int group = t == null ? (mine ? 2 : 3) : t.Character == character && t.Schedule == character ? 0 : 1;
            return (group, t?.Table ?? 0, hook, c.Id);
        }
        return res.OrderBy(Rank).ToList();
    }

    // ------------------------------------------------------------------ reading the game

    /// How the index came to be: read from its cache or scanned from the game, how long that took, how long the
    /// scan took that made the cache, and what could not be read or found.
    public sealed record LoadInfo(bool FromCache, long Milliseconds, long ScanMilliseconds, int FlowFiles, IReadOnlyList<string> Problems, IReadOnlyList<string> MissingCalls);

    public LoadInfo? Info { get; private set; }

    /// False when the conversations could not be (fully) worked out: such an index is not kept, so a holder asks
    /// <see cref="Load"/> again instead of keeping it.
    public bool Complete { get; private set; } = true;

    /// The game's event flow files (romfs paths).
    public static List<string> FlowPaths(Studio studio)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        return van.Paths.Where(p => p.StartsWith(FlowFolder, StringComparison.Ordinal) && p.EndsWith(FlowSuffix, StringComparison.Ordinal))
                        .OrderBy(p => p, StringComparer.Ordinal).ToList();
    }

    /// One event flow file, decompressed.
    public static byte[] ReadFlow(Studio studio, string path)
    {
        var raw = studio.Vanilla?.Read(path) ?? throw new FileNotFoundException(path);
        return Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, path) : raw;
    }

    /// Every event flow of the game, parsed, by its name. Where a flow has a file per game version ("X.bfevfl" and
    /// "X.110.bfevfl"), the highest version is taken (inferred: the files do not say which one the game loads).
    /// <paramref name="problems"/>: "path: why" for files that could not be read.
    public static Dictionary<string, EventFlowFile> ReadFlows(Studio studio, ICollection<string>? problems = null)
    {
        var parsed = new System.Collections.Concurrent.ConcurrentDictionary<string, EventFlowFile>(StringComparer.Ordinal);
        var bad = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(FlowPaths(studio), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, p =>
        {
            try { parsed[p] = EventFlowFile.Parse(ReadFlow(studio, p)); }
            catch (Exception e) { bad.Add(p + ": " + e.Message); }
        });
        if (problems != null) foreach (var b in bad.OrderBy(b => b, StringComparer.Ordinal)) problems.Add(b);
        return ByName(parsed);
    }

    static Dictionary<string, EventFlowFile> ByName(IEnumerable<KeyValuePair<string, EventFlowFile>> parsed)
    {
        var res = new Dictionary<string, EventFlowFile>(StringComparer.Ordinal);
        // "Event/EventFlow/X.110.bfevfl.zs" comes after "X.bfevfl.zs"
        static int Version(string path)
        {
            string file = path[FlowFolder.Length..^FlowSuffix.Length];
            int dot = file.LastIndexOf('.');
            return dot >= 0 && int.TryParse(file[(dot + 1)..], out int v) ? v : 0;
        }
        foreach (var (_, flow) in parsed.OrderBy(k => Version(k.Key)).ThenBy(k => k.Key, StringComparer.Ordinal))
            if (flow.Name.Length > 0) res[flow.Name] = flow;
        return res;
    }

    /// The game's table of events (RSDB/EventSetting.Product.&lt;ver&gt;.rstbl.byml.zs): event name -> the flow and
    /// entry point it starts. A schedule's talk event "Work/Event/EventSetting/Npc_X_D_T.engine__event__EventSettingParam.gyml"
    /// is the row "Npc_X_D_T". Rows of cutscene timelines (no entry point) are left out.
    public static Dictionary<string, (string Flow, string Entry)> ReadEventTable(Studio studio)
    {
        var res = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        var van = studio.Vanilla;
        if (van == null) return res;
        const string prefix = "RSDB/EventSetting.Product.", suffix = ".rstbl.byml.zs";
        string? path = van.Paths.Where(p => p.StartsWith(prefix, StringComparison.Ordinal) && p.EndsWith(suffix, StringComparison.Ordinal))
                                .OrderBy(p => int.TryParse(p[prefix.Length..^suffix.Length], out int v) ? v : 0).LastOrDefault();
        if (path == null) return res;
        var raw = van.Read(path);
        if (raw == null) return res;
        var plain = Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, path) : raw;
        if (Schedule.BymlDoc.Parse(plain) is not List<object?> rows) return res;
        foreach (var r in rows)
            if (r is Dictionary<string, object?> row && row.GetValueOrDefault("__RowId") is string id
                && row.GetValueOrDefault("FlowchartFileName") is string file && row.GetValueOrDefault("EntryPointName") is string entry && entry.Length > 0)
                res[id] = (Path.GetFileName(file).Split('.')[0], entry);
        return res;
    }

    /// What the schedules start: for each event hook of each schedule table, the flow and entry point its event
    /// names (through <paramref name="table"/>).
    public static ILookup<(string Flow, string Entry), ConversationTrigger> ReadTriggers(Studio studio, IReadOnlyDictionary<string, (string Flow, string Entry)> table)
    {
        var res = new List<((string, string), ConversationTrigger)>();
        var seen = new HashSet<(string, string, int, string)>();
        foreach (var s in Schedule.ScheduleReader.ReadAll(studio))
            foreach (var t in s.Tables)
                foreach (var h in t.Events)
                {
                    string type = h.Type.Replace("game__aischedule__", "");
                    string hook = type switch { "OnPlayerTalk" => "Talk", "OnNearPlayer" => "Near", _ => type.StartsWith("On", StringComparison.Ordinal) ? type[2..] : type };
                    foreach (var (name, what) in new[] { (h.EventName, hook), (h.TalkEvent, "Talk, " + hook), (h.NearEvent, "Near, " + hook) })
                    {
                        if (name == null) continue;
                        string id = Schedule.EventHook.ShortEvent(name);
                        if (!table.TryGetValue(id, out var target) || !seen.Add((s.Name, id, t.Index, what))) continue;
                        res.Add((target, new ConversationTrigger(id, s.Name, s.Character, t.Index, t.Raw.GetValueOrDefault("ConditionFlag") as string, what)));
                    }
                }
        return res.ToLookup(x => x.Item1, x => x.Item2);
    }

    // one conversation in the cache: rows are "<kind><flags><depth>|<reference, or '!' + text>" (kind L/A/N; flags: r repeat, j jump)
    sealed record CachedConversation(string F, string E, bool T, List<ConversationTrigger> G, List<string> R);

    sealed record Cache(string Key, Dictionary<string, List<string>> Flows, List<CachedConversation>? Conversations = null, List<string>? Problems = null, List<string>? MissingCalls = null, long ScanMs = 0);

    static CachedConversation ToCache(Conversation c) => new(c.Flow, c.EntryPoint, c.Truncated, [.. c.Triggers], c.Rows.Select(r =>
        (r.Kind switch { ConversationRowKind.Line => "L", ConversationRowKind.Answer => "A", _ => "N" }) + (r.Repeat ? "r" : "") + (r.Jump ? "j" : "")
        + r.Depth.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + (r.Reference ?? "!" + r.Text) + (r.Detail != null ? "\t" + r.Detail : "")).ToList());

    static Conversation FromCache(CachedConversation c)
    {
        var rows = new List<ConversationRow>(c.R.Count);
        foreach (var s in c.R)
        {
            int bar = s.IndexOf('|');
            var kind = s[0] switch { 'L' => ConversationRowKind.Line, 'A' => ConversationRowKind.Answer, _ => ConversationRowKind.Note };
            int i = 1;
            bool repeat = false, jump = false;
            for (; i < bar && !char.IsAsciiDigit(s[i]); i++) { repeat |= s[i] == 'r'; jump |= s[i] == 'j'; }
            int depth = int.Parse(s.AsSpan(i, bar - i), System.Globalization.CultureInfo.InvariantCulture);
            string rest = s[(bar + 1)..];
            string? detail = null;
            int tab = rest.IndexOf('\t');
            if (tab >= 0) { detail = rest[(tab + 1)..]; rest = rest[..tab]; }
            bool text = rest.StartsWith('!');
            rows.Add(new ConversationRow(kind, depth, text ? null : rest, text ? rest[1..] : null, repeat, jump, detail));
        }
        return new Conversation { Flow = c.F, EntryPoint = c.E, Truncated = c.T, Triggers = c.G ?? [], Rows = rows };
    }

    static string? _cacheFile;

    /// Where the index is kept between sessions. By default %LOCALAPPDATA%\OotModStudio\dialogue_refs.json;
    /// the environment variable OOTMODSTUDIO_DIALOGUE_CACHE names another file (development runs), and tests set
    /// this to a temporary one so that they never touch the user's.
    public static string CacheFile
    {
        get => _cacheFile ?? (Environment.GetEnvironmentVariable("OOTMODSTUDIO_DIALOGUE_CACHE") is { Length: > 0 } env ? env
            : Path.Combine(AppPaths.Local, "dialogue_refs.json"));
        set { lock (LoadLock) { _cacheFile = value; _loaded = null; } }
    }

    static readonly object LoadLock = new();
    static (string Key, DialogueIndex Index)? _loaded;

    /// The index of the game's event flows. The first scan reads and walks every flow (a few seconds); the result
    /// is cached in %LOCALAPPDATA%\OotModStudio\dialogue_refs.json (and in memory for the session). Call it off the
    /// UI thread; <see cref="Info"/> says how long it took.
    public static DialogueIndex Load(Studio studio, IProgress<string>? progress = null)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        var flows = FlowPaths(studio);
        // the dump's own key (Studio.DumpKey: the same across Studios), as every dialogue cache keys on it
        string key = $"v5|{studio.DumpKey}|{flows.Count}";
        lock (LoadLock)
        {
            if (_loaded is { } have && have.Key == key) return have.Index;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string cacheFile = CacheFile;
            try
            {
                if (File.Exists(cacheFile) && JsonSerializer.Deserialize<Cache>(File.ReadAllText(cacheFile)) is { } c && c.Key == key && c.Flows != null && c.Conversations is { Count: > 0 })   // none: a failed build an older version kept
                {
                    var cached = new DialogueIndex(c.Flows, c.Conversations.Select(FromCache));
                    cached.Info = new LoadInfo(true, clock.ElapsedMilliseconds, c.ScanMs, flows.Count, c.Problems ?? [], c.MissingCalls ?? []);
                    _loaded = (key, cached);
                    return cached;
                }
            }
            catch { }
            var res = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var parsed = new System.Collections.Concurrent.ConcurrentDictionary<string, EventFlowFile>(StringComparer.Ordinal);
            var problems = new System.Collections.Concurrent.ConcurrentBag<string>();
            int done = 0;
            bool gone = false;
            Parallel.ForEach(flows, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, p =>
            {
                try
                {
                    var raw = van.Read(p);
                    if (raw != null)
                    {
                        var plain = Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, p) : raw;
                        try { parsed[p] = EventFlowFile.Parse(plain); }
                        catch (InvalidDataException e) { problems.Add(p + ": " + e.Message); }
                    }
                }
                catch (ObjectDisposedException) { gone = true; }      // the game dump was changed while this read it
                catch (Exception e) when (e is IOException or InvalidDataException) { problems.Add(p + ": " + e.Message); }
                int n = Interlocked.Increment(ref done);
                if (n % 50 == 0) progress?.Report($"event flows: {n}/{flows.Count}");
            });
            if (gone) throw new OperationCanceledException("The game dump changed while its event flows were read.");
            // the conversations: what the game's event table and the schedules start, and what nothing calls
            var conversations = new List<Conversation>();
            var missing = new List<string>();
            bool failed = false;            // the conversations could not be (fully) worked out: used now, never kept
            try
            {
                progress?.Report("conversations…");
                var byName = ByName(parsed);
                // who names which line: the reader's own list, under the flow's name (one rule for "X" and "X.110")
                foreach (var (name, flow) in byName) if (flow.References.Count > 0) res[name] = [.. flow.References];
                var table = ReadEventTable(studio);
                ILookup<(string, string), ConversationTrigger>? triggers = null;
                try { triggers = ReadTriggers(studio, table); } catch (Exception e) { problems.Add("schedules: " + e.Message); failed = true; }
                conversations = FlowConversations.Build(byName, table.Values.Distinct(), triggers, missing);
            }
            catch (ObjectDisposedException) { throw new OperationCanceledException("The game dump changed while its event flows were read."); }
            catch (Exception e) { problems.Add("conversations: " + e.Message); failed = true; }
            var problemList = problems.OrderBy(p => p, StringComparer.Ordinal).ToList();
            long ms = clock.ElapsedMilliseconds;
            var index = new DialogueIndex(res, conversations) { Info = new LoadInfo(false, ms, ms, flows.Count, problemList, missing), Complete = !failed };
            if (failed) return index;       // the next Load tries again (an empty list kept here stayed until the dump changed)
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
                File.WriteAllText(cacheFile, JsonSerializer.Serialize(new Cache(key, res, conversations.Select(ToCache).ToList(), problemList, missing, ms)));
            }
            catch { }
            _loaded = (key, index);
            return index;
        }
    }

    /// The references ("Folder/File:Label") of one flow.
    public IReadOnlyList<string> ReferencesOf(string flow) => _byFlow.TryGetValue(flow, out var l) ? l : [];

    /// The event flows that speak this line; empty: nothing in the game speaks it. <paramref name="file"/> with or
    /// without ".msbt".
    public IReadOnlyList<string> UsedBy(string file, string label) => _byRef.TryGetValue(DialogueStore.Reference(file, label), out var l) ? l : [];

    public IReadOnlyList<string> UsedBy(DialogueLine line) => UsedBy(line.File, line.Label);

    /// Label families the game looks up by name instead of through a flow reference (inferred from the vanilla
    /// files: none of these labels is named by any flow, yet every character has them).
    static readonly string[] ByNamePrefixes = ["OcarinaMelody", "SongOfTheStorm", "Terror", "SpreadTerror", "Reaction", "DistanceReaction", "Shop"];

    /// How the game gets at a line, as far as the event flows tell:
    /// Spoken — an event flow names it; Choice — an all-digit label ("0003") in an EventFlowMsg file: an answer the
    /// player can pick, which flows refer to by number rather than by name; FoundByGame — the game looks it up itself
    /// (menus, items, names; files no flow names at all; the OcarinaMelody…/Terror…/Shop… families); Unspoken — a line
    /// of a file flows do speak from, that no flow names.
    public DialogueUse UseOf(string file, string label)
    {
        if (UsedBy(file, label).Count > 0) return DialogueUse.Spoken;
        if (!file.StartsWith("EventFlowMsg/", StringComparison.Ordinal) || !SpokenByFlows(file)) return DialogueUse.FoundByGame;
        if (label.Length > 0 && label.All(char.IsAsciiDigit)) return DialogueUse.Choice;
        foreach (var p in ByNamePrefixes) if (label.StartsWith(p, StringComparison.Ordinal)) return DialogueUse.FoundByGame;
        return DialogueUse.Unspoken;
    }

    /// A line added in this session is unspoken unless a flow already names its label.
    public DialogueUse UseOf(DialogueLine line) =>
        line.Added ? (UsedBy(line).Count > 0 ? DialogueUse.Spoken : DialogueUse.Unspoken) : UseOf(line.File, line.Label);

    /// True when some event flow references a label of this file (so an unreferenced label in it really is unspoken;
    /// menu and item texts are looked up by the game's code instead and never show up in flows).
    public bool SpokenByFlows(string file) => _filesSpoken.Contains(file.EndsWith(".msbt", StringComparison.OrdinalIgnoreCase) ? file[..^5] : file);

    /// The flows of a character: the one named like it and those starting with its name + "_".
    public List<string> FlowsOf(string character) =>
        _byFlow.Keys.Where(f => f == character || f.StartsWith(character + "_", StringComparison.Ordinal)).ToList();

    /// A character's lines: every label of EventFlowMsg/&lt;character&gt;.msbt (first), then the labels its flows reference
    /// in other files (by file, in file order). References to labels the archive does not have are skipped.
    public List<DialogueLine> LinesFor(string character, DialogueStore store)
    {
        var res = new List<DialogueLine>();
        var seen = new HashSet<DialogueLine>();
        string own = DialogueStore.CharacterFile(character);
        foreach (var l in store.Lines(own)) if (seen.Add(l)) res.Add(l);
        var others = new List<DialogueLine>();
        foreach (var flow in FlowsOf(character))
            foreach (var r in _byFlow[flow])
            {
                int colon = r.IndexOf(':');
                if (store.Find(r[..colon], r[(colon + 1)..]) is { } l && seen.Add(l)) others.Add(l);
            }
        res.AddRange(others.OrderBy(l => l.File, StringComparer.Ordinal).ThenBy(l => l.Order));
        return res;
    }
}

/// See <see cref="DialogueIndex.UseOf(string, string)"/>.
public enum DialogueUse { Spoken, Choice, FoundByGame, Unspoken }
