using System.Text.RegularExpressions;
using OotModStudio.Dialogue;
using OotModStudio.Mods;
using OotModStudio.Containers;

namespace OotModStudio.Schedule;

/// The lines a character says at one placement (<see cref="PlaceLines"/>): the scene instance name that identifies
/// the placement, its number (OmsPlace&lt;N&gt;), its lines as markup, the placement it was made for (scene and instance
/// hash; empty when a mod's flow names an instance no scene of the mod has any more), and the labels of its lines in
/// the character's message file, one per line: the character's next free Talk_nn, as the game numbers its own.
/// Usual: the lines are the character's usual ones, copied there by a move (<see cref="PlaceLines.UsualLines"/>) and
/// not edited since; the first line the user adds there replaces them (only while staged; a saved mod's lines read back as its own).
public sealed record PlaceLinesSpot(string Instance, int N, IReadOnlyList<string> Lines, string Scene, ulong Hash, IReadOnlyList<string>? Labels = null, bool Usual = false)
{
    public IReadOnlyList<string> LabelList => Labels ?? [];
}

/// What the Where page shows for a placement that has lines of its own.
public sealed record PlaceLinesInfo(string Instance, IReadOnlyList<string> Lines, bool Unsaved, bool NewInstanceName);

/// Lines of a character's own at one placement, whatever flag the placement has (or none).
///
/// How it works. A character's talk is the OnPlayerTalk hook of the schedule table in force, which names an
/// RSDB/EventSetting row (flow and entry point). The game can tell one placed instance from another in a flow:
/// <c>EventQueryIsDistanceBetweenActorsClose</c> takes an actor name and an instance name (the placement's "Name" in
/// the scene file), and the game uses it so (Ruto's escort: "Npc_Zora_Ruto_Child_001" named "Step1"). So:
///   * the placement gets an instance name if it has none (OmsPlace&lt;N&gt;); one it already has is kept (quest steps
///     and AI logic may use it);
///   * one flow per character, Event/EventFlow/&lt;Actor&gt;_PlaceLines: per talk event E of the schedule, an entry point
///     named E that asks "is the character talked to the instance named X?" for each placement with lines, says
///     that placement's lines when it is, and otherwise plays E's own flow and entry as a subflow (the usual talk,
///     unchanged);
///   * each talk hook of the character's schedule names a new row E_PlaceLines (E's settings, this flow, entry E),
///     and a table with no talk hook gets one naming &lt;Actor&gt;_PlaceLines_T (lines at the placements, nothing
///     elsewhere);
///   * the lines are OmsPlace&lt;N&gt;_&lt;k&gt; in the character's message file of every language archive.
/// Nothing about which table is in force changes, so the character keeps its own behaviour and its own talk
/// everywhere else. Removing the last placement's lines puts every hook back and takes the files out.
/// Not checked in the game yet: that the query finds the instance by its name when Npc_EventStarter is the actor.
public static class PlaceLines
{
    public const string RowSuffix = "_PlaceLines";
    public const string OnlyEntry = "PlaceLinesOnly";
    const string TalkType = "game__aischedule__OnPlayerTalk";
    const string TalkBase = "Work/AISchedule/OnPlayerTalk/OnPlayerTalkBase.game__aischedule__OnPlayerTalk.gyml";

    public static string FlowName(string actor) => actor + RowSuffix;
    public static string FlowPath(string actor) => DialogueIndex.FlowFolder + FlowName(actor) + DialogueIndex.FlowSuffix;
    public static string WrapRow(string row) => row + RowSuffix;
    public static string OnlyRow(string actor) => actor + RowSuffix + "_T";
    public static string InstanceName(int n) => $"OmsPlace{n}";
    public static string MessageFile(string actor) => DialogueStore.CharacterFile(actor);
    static readonly Regex LabelPattern = new(@"^OmsPlace(\d+)_(\d+)$", RegexOptions.CultureInvariant);
    public static bool IsOurLabel(string label) => LabelPattern.IsMatch(label);
    public static int? NumberOf(string label) => LabelPattern.Match(label) is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;

    static bool IsTalk(Dictionary<string, object?> hook) => (hook.GetValueOrDefault("$type") as string ?? "").EndsWith("OnPlayerTalk", StringComparison.Ordinal);
    static string? EventOf(Dictionary<string, object?> hook) => hook.GetValueOrDefault("EventName") as string ?? hook.GetValueOrDefault("TalkEventName") as string;

    /// The raw tables of a schedule: DefaultSchedule and each ConditionalSchedule entry.
    static IEnumerable<Dictionary<string, object?>> RawTables(CharacterSchedule s)
    {
        if (s.Merged.GetValueOrDefault("DefaultSchedule") is Dictionary<string, object?> d) yield return d;
        foreach (var t in (s.Merged.GetValueOrDefault("ConditionalSchedule") as List<object?> ?? []).OfType<Dictionary<string, object?>>()) yield return t;
    }

    /// The talk rows the schedule's hooks name now (after wrapping: the wrapper rows).
    public static List<string> TalkRows(CharacterSchedule s) =>
        RawTables(s).SelectMany(t => (t.GetValueOrDefault("EventEntry") as List<object?> ?? []).OfType<Dictionary<string, object?>>())
                    .Where(IsTalk).Select(h => EventHook.ShortEvent(EventOf(h))).Where(e => e.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// Every talk hook names the place-lines row of its event; a table with no talk hook gets one naming
    /// <see cref="OnlyRow"/>. Tables already wrapped stay as they are.
    public static void WrapHooks(CharacterSchedule s, EditResult r)
    {
        int wrapped = 0, added = 0;
        foreach (var t in RawTables(s))
        {
            var hooks = t.GetValueOrDefault("EventEntry") as List<object?>;
            bool talk = false;
            foreach (var h in (hooks ?? []).OfType<Dictionary<string, object?>>().Where(IsTalk))
            {
                talk = true;
                string e = EventHook.ShortEvent(EventOf(h));
                if (e.Length == 0 || e.EndsWith(RowSuffix, StringComparison.Ordinal) || e == OnlyRow(s.Character)) continue;
                h.Remove("TalkEventName");
                h["EventName"] = EventTables.EventReference(WrapRow(e));
                wrapped++;
            }
            if (talk) continue;
            if (hooks == null) t["EventEntry"] = hooks = [];
            hooks.Add(new Dictionary<string, object?>(StringComparer.Ordinal) { ["$parent"] = TalkBase, ["$type"] = TalkType, ["EventName"] = EventTables.EventReference(OnlyRow(s.Character)) });
            added++;
        }
        ScheduleReader.Fill(s);
        if (wrapped + added > 0)
            r.Done.Add($"{s.Name}'s talk goes through its place lines now" + (wrapped > 0 ? $" ({wrapped} talk hook{(wrapped == 1 ? "" : "s")} wrapped" : " (") +
                       (added > 0 ? $"{(wrapped > 0 ? ", " : "")}{added} table{(added == 1 ? "" : "s")} without a talk given one that says only the place lines" : "") + ").");
        if (added > 0)
            r.Notes.Add($"While a table that had no talk is in force, talking to {s.Character} anywhere else does nothing (it had no talk there before; now it can be talked to).");
    }

    /// Puts every talk hook back as it was before <see cref="WrapHooks"/>, and takes out the hooks it added.
    public static void UnwrapHooks(CharacterSchedule s, EditResult r)
    {
        int n = 0;
        foreach (var t in RawTables(s))
        {
            if (t.GetValueOrDefault("EventEntry") is not List<object?> hooks) continue;
            foreach (var h in hooks.OfType<Dictionary<string, object?>>().Where(IsTalk).ToList())
            {
                string e = EventHook.ShortEvent(EventOf(h));
                if (e == OnlyRow(s.Character)) { hooks.Remove(h); n++; continue; }
                if (!e.EndsWith(RowSuffix, StringComparison.Ordinal)) continue;
                h["EventName"] = EventTables.EventReference(e[..^RowSuffix.Length]);
                n++;
            }
            if (hooks.Count == 0) t.Remove("EventEntry");
        }
        ScheduleReader.Fill(s);
        if (n > 0) r.Done.Add($"{s.Name}'s talk hooks are back to its own talk.");
    }

    // ------------------------------------------------------------------ the files, as a mod has them

    static string UsArchive(Studio studio) => DialogueStore.Archives(studio).TryGetValue(DialogueStore.DefaultLanguage, out var p) ? p : DialogueStore.Archives(studio).Values.First();

    static MsbtFile? Messages(Studio studio, string? modRoot, string actor)
    {
        var f = ModdedRomfs.Read(studio, UsArchive(studio), modRoot);
        return f != null && GameSarc.Read(f.Plain).TryGetValue(MessageFile(actor), out var data) ? MsbtFile.Parse(data) : null;
    }

    /// Whether the actor has its own message file (the lines go there).
    public static bool HasMessageFile(Studio studio, string? modRoot, string actor) => Messages(studio, modRoot, actor) != null;

    /// The placements with lines as the mod has them (its flow, its default-language lines). Scene and hash are
    /// left empty: the caller finds the placement by its instance name.
    public static List<PlaceLinesSpot> ReadState(Studio studio, string? modRoot, string actor)
    {
        var f = ModdedRomfs.Read(studio, FlowPath(actor), modRoot);
        if (f == null) return [];
        var read = EventFlowWriter.ReadPlaceLines(f.Plain);
        if (read == null) return [];
        var m = Messages(studio, modRoot, actor);
        var res = new List<PlaceLinesSpot>();
        foreach (var c in read.Value.Cases)
        {
            var labels = c.MessageIds.Select(EventFlowWriter.LabelOf).ToList();
            int n = labels.Select(NumberOf).FirstOrDefault(x => x != null) ?? InstanceNumber(c.InstanceName) ?? 0;
            var lines = labels.Select(l => m?.Get(l) is { } b ? MsbtMarkup.ToMarkup(b) : "").ToList();
            res.Add(new PlaceLinesSpot(c.InstanceName, n, lines, "", 0, labels));
        }
        return res;
    }

    static int? InstanceNumber(string instance) => Regex.Match(instance, @"^OmsPlace(\d+)$") is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;

    static readonly Regex TalkLabel = new(@"^Talk_(\d+)$", RegexOptions.CultureInvariant);

    /// The next free labels for new lines of a character, numbered on from its own talk lines as the game numbers them
    /// (Talk_76 → Talk_77, Talk_78…, as wide as its own numbers): none its message file has, nor any in <paramref name="taken"/>.
    public static List<string> NextTalkLabels(Studio studio, string? modRoot, string actor, int count, IEnumerable<string> taken)
    {
        var have = (Messages(studio, modRoot, actor)?.Labels ?? []).ToHashSet(StringComparer.Ordinal);
        have.UnionWith(taken);
        var nums = have.Select(l => TalkLabel.Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
        int width = nums.Count == 0 ? 2 : nums.GroupBy(x => x.Length).OrderByDescending(g => g.Count()).First().Key;
        int next = nums.Select(int.Parse).DefaultIfEmpty(0).Max() + 1;
        var res = new List<string>();
        while (res.Count < count)
        {
            string label = "Talk_" + next.ToString().PadLeft(width, '0');
            next++;
            if (have.Contains(label)) continue;
            res.Add(label);
            have.Add(label);
        }
        return res;
    }

    /// The numbers in use for an actor: its labels in the mod and <paramref name="taken"/>.
    public static int NextNumber(Studio studio, string? modRoot, string actor, IEnumerable<int> taken, IEnumerable<string> instanceNames)
    {
        var used = new HashSet<int>(taken);
        foreach (var l in Messages(studio, modRoot, actor)?.Labels ?? []) if (NumberOf(l) is { } n) used.Add(n);
        var names = instanceNames.ToHashSet(StringComparer.Ordinal);
        for (int n = 1; ; n++) if (!used.Contains(n) && !names.Contains(InstanceName(n))) return n;
    }

    /// The files an actor's place lines need written into (or taken out of) a mod, worked out without writing:
    /// (romfs path, unpacked bytes), null bytes for a file to take out. <paramref name="schedule"/> is the schedule as
    /// it will be written (its hooks name the rows made here). No spots: everything of the actor's place lines goes.
    public static List<(string RomfsPath, byte[]? Plain)> Build(Studio studio, ModTarget mod, string actor, IReadOnlyList<PlaceLinesSpot> spots, CharacterSchedule? schedule,
        IReadOnlyList<PlaceLinesSpot>? previous = null)
    {
        var files = new List<(string, byte[]?)>();
        var es = RsdbTable.Read(studio, RsdbTable.PathOf(studio, EventTables.EventSetting), mod.Root);
        var ga = RsdbTable.Read(studio, RsdbTable.PathOf(studio, EventTables.GameAnalyzedEventInfo), mod.Root);
        string flowFile = EventTables.FlowchartFile(FlowName(actor));
        // what the mod has of this actor's place lines goes first; what stays is made again below
        bool rows = false;
        foreach (var id in es.Rows.OfType<Dictionary<string, object?>>().Where(r => r.GetValueOrDefault("FlowchartFileName") as string == flowFile).Select(RsdbTable.IdOf).OfType<string>().ToList())
        {
            rows |= es.Remove(id);
            rows |= ga.Remove(id);
        }
        if (spots.Count > 0)
        {
            if (schedule == null) throw new InvalidOperationException($"{actor} has no schedule, so its talk can't be routed through place lines.");
            var entries = new List<PlaceLinesEntry>();
            var rowFor = new Dictionary<string, string>(StringComparer.Ordinal);   // entry -> wrapper row
            foreach (var row in TalkRows(schedule))
            {
                if (row == OnlyRow(actor)) { entries.Add(new PlaceLinesEntry(OnlyEntry, null, null)); rowFor[OnlyEntry] = row; continue; }
                if (!row.EndsWith(RowSuffix, StringComparison.Ordinal)) continue;   // a hook added after wrapping: it plays as it is
                string own = row[..^RowSuffix.Length];
                var ownRow = es.Find(own) ?? throw new InvalidOperationException($"{actor}'s talk event {own} is in no row of {EventTables.EventSetting}, so the place lines can't fall back to it.");
                string flow = EventHook.ShortEvent(ownRow.GetValueOrDefault("FlowchartFileName") as string);
                string entry = ownRow.GetValueOrDefault("EntryPointName") as string ?? "";
                entries.Add(new PlaceLinesEntry(own, flow, entry));
                rowFor[own] = row;
            }
            if (entries.Count == 0) throw new InvalidOperationException($"{schedule.Name} has no talk hook going through place lines.");
            foreach (var sp in spots)
                if (sp.LabelList.Count != sp.Lines.Count) throw new InvalidOperationException($"The lines at {sp.Instance} have {sp.LabelList.Count} labels for {sp.Lines.Count} lines.");
            var cases = spots.Select(sp => new PlaceLinesCase(sp.Instance, sp.LabelList.Select(l => DialogueStore.Reference(MessageFile(actor), l)).ToList())).ToList();
            var (flowBytes, subs) = EventFlowWriter.PlaceLines(FlowName(actor), actor, entries, cases);
            files.Add((FlowPath(actor), flowBytes));
            var plainEs = es.Find(EventTables.PlainTalkRow);
            var plainGa = ga.Find(EventTables.PlainTalkRow);
            foreach (var e in entries)
            {
                string id = rowFor[e.Name];
                var likeEs = e.FallbackFlow != null ? es.Find(e.Name) : (PlaceTalkLike(schedule, es) ?? plainEs);
                var likeGa = e.FallbackFlow != null ? ga.Find(e.Name) : null;
                var esRow = EventTables.TalkRow(id, FlowName(actor), likeEs);
                esRow["EntryPointName"] = e.Name;
                es.Put(esRow);
                var sub = subs[e.Name].Concat((likeGa?.GetValueOrDefault("SubFlowList") as List<object?> ?? []).OfType<string>()).ToList();
                ga.Put(EventTables.AnalyzedRow(id, sub, likeGa ?? plainGa));
                rows = true;
            }
        }
        else if (ModdedRomfs.Override(mod.Root, FlowPath(actor)) != null) files.Add((FlowPath(actor), null));

        // the lines: the same text in every language; this actor's earlier place lines go (the labels they had, and
        // the OmsPlace labels of the first version), then the ones it has now are written
        string file = MessageFile(actor);
        var goes = (previous ?? []).SelectMany(p => p.LabelList).ToHashSet(StringComparer.Ordinal);
        foreach (var (lang, path) in DialogueStore.Archives(studio))
        {
            var f = ModdedRomfs.Read(studio, path, mod.Root) ?? throw new FileNotFoundException(path);
            var sarc = GameSarc.Open(f.Plain);
            int i = sarc.Entries.FindIndex(e => e.Name == file);
            if (i < 0)
            {
                if (spots.Count > 0) throw new InvalidOperationException($"The {lang} messages ({path}) have no {file}, so the lines can't be added there.");
                continue;
            }
            var m = MsbtFile.Parse(sarc.Entries[i].Data);
            bool edited = false;
            try
            {
                foreach (var label in m.Labels.Where(l => IsOurLabel(l) || goes.Contains(l)).ToList()) edited |= m.Delete(label);
                foreach (var sp in spots)
                    for (int k = 0; k < sp.Lines.Count; k++)
                    {
                        string label = sp.LabelList[k];
                        if (m.Get(label) != null) m.Delete(label);   // a label of the game's own the mod reused: never two of one name
                        m.Add(label, MsbtMarkup.FromMarkup(sp.Lines[k])); edited = true;
                    }
            }
            // a message file with one record per text (ATR1, TSY1, ATO1: a mod's own file) can't have lines added or
            // taken out (TXT-B5): said like this method's other refusals, with the language and file; nothing is
            // written (this method only works the files out)
            catch (NotSupportedException e)
            {
                throw new InvalidOperationException($"The {lang} messages ({path}): the place lines in {file} can't be changed. {e.Message}", e);
            }
            if (!edited) continue;
            sarc.Entries[i] = sarc.Entries[i] with { Data = m.Write() };
            files.Add((path, sarc.Write()));
        }
        if (rows)
        {
            if (!es.Sorted || !ga.Sorted) throw new InvalidOperationException("The event tables are not in id order after the edit; nothing was written.");
            files.Add((es.RomfsPath, es.ToBytes()));
            files.Add((ga.RomfsPath, ga.ToBytes()));
        }
        return files;
    }

    /// The most lines <see cref="UsualLines"/> carries to a new place.
    public const int UsualLinesMax = 6;

    /// The lines the character's usual talk opens with, as markup (the mod's text, else the game's): each talk event
    /// of its schedule (Default table first), walked as the Talk list walks it (<see cref="FlowConversations.Walk"/>);
    /// of the runs of lines said one after another, the one behind the fewest conditions (an "unless …" condition
    /// costs nothing: it is the way the talk goes when nothing special happened; "wearing …" costs most: a mask or
    /// an item worn), the first on a tie; at most <see cref="UsualLinesMax"/> lines.
    /// A moved character says these at its new place through the place wrap, so the talk there never runs the usual
    /// talk's event: in the game that event brought a copy of the character and its home partners in (adult Malon at
    /// the Link's House cow spot: a second Malon, Ingo, Epona; with lines at the place they did not come). Empty when
    /// the character has no talk of its own or its lines can't be read.
    public static List<string> UsualLines(Studio studio, string? modRoot, CharacterSchedule s)
    {
        var res = new List<string>();
        var es = RsdbTable.Read(studio, RsdbTable.PathOf(studio, EventTables.EventSetting), modRoot);
        var flows = new Dictionary<string, EventFlowFile?>(StringComparer.Ordinal);
        EventFlowFile? Flow(string name)
        {
            if (flows.TryGetValue(name, out var f)) return f;
            try { f = ModdedRomfs.Read(studio, DialogueIndex.FlowFolder + name + DialogueIndex.FlowSuffix, modRoot) is { } file ? EventFlowFile.Parse(file.Plain) : null; }
            catch { f = null; }
            return flows[name] = f;
        }
        List<string>? best = null;
        int bestCost = int.MaxValue;
        foreach (var r in TalkRows(s))
        {
            if (r == OnlyRow(s.Character)) continue;
            if (es.Find(r.EndsWith(RowSuffix, StringComparison.Ordinal) ? r[..^RowSuffix.Length] : r) is not { } row) continue;
            string flowName = EventHook.ShortEvent(row.GetValueOrDefault("FlowchartFileName") as string);
            string entry = row.GetValueOrDefault("EntryPointName") as string ?? "";
            if (flowName.Length == 0 || Flow(flowName) is not { } flow) continue;
            List<ConversationRow> rows;
            try { rows = FlowConversations.Walk(Flow, flow, entry, out _); }
            catch { continue; }
            for (int i = 0; i < rows.Count; i++)
            {
                if (!IsSaid(rows[i]) || (i > 0 && IsSaid(rows[i - 1]) && rows[i - 1].Depth == rows[i].Depth)) continue;   // a run starts here
                int cost = 0;
                for (int d = rows[i].Depth, k = i - 1; d > 0 && k >= 0; k--)
                {
                    if (rows[k].Depth != d - 1) continue;
                    d--;
                    string text = rows[k].Text ?? "";
                    cost += rows[k].Kind == ConversationRowKind.Answer ? 1
                          : text.Contains("wearing", StringComparison.OrdinalIgnoreCase) ? 10
                          : text.StartsWith("unless", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                }
                if (cost >= bestCost) continue;
                var run = new List<string>();
                for (int k = i; k < rows.Count && run.Count < UsualLinesMax && IsSaid(rows[k]) && rows[k].Depth == rows[i].Depth; k++)
                    if (!run.Contains(rows[k].Reference!)) run.Add(rows[k].Reference!);
                best = run;
                bestCost = cost;
            }
        }
        static bool IsSaid(ConversationRow x) => x.Kind == ConversationRowKind.Line && x.Reference != null && !x.Jump;
        if (best == null) return res;
        var refs = best;
        var archive = ModdedRomfs.Read(studio, UsArchive(studio), modRoot);
        if (archive == null) return res;
        var sarc = GameSarc.Read(archive.Plain);
        var parsed = new Dictionary<string, MsbtFile?>(StringComparer.Ordinal);
        foreach (var reference in refs)
        {
            int colon = reference.LastIndexOf(':');
            if (colon <= 0) continue;
            string file = reference[..colon] + ".msbt", label = reference[(colon + 1)..];
            if (!parsed.TryGetValue(file, out var m)) parsed[file] = m = sarc.TryGetValue(file, out var data) ? MsbtFile.Parse(data) : null;
            if (m?.Get(label) is not { } bytes) continue;
            string markup = MsbtMarkup.ToMarkup(bytes);
            if (!string.IsNullOrWhiteSpace(markup)) res.Add(markup);
        }
        return res;
    }

    /// The character's own first talk row (its settings suit a talk of its own), else null.
    static Dictionary<string, object?>? PlaceTalkLike(CharacterSchedule s, RsdbTable es) =>
        TalkRows(s).Where(r => r.EndsWith(RowSuffix, StringComparison.Ordinal)).Select(r => es.Find(r[..^RowSuffix.Length])).FirstOrDefault(r => r != null);

    // ------------------------------------------------------------------ lines

    /// The lines as they are stored (markup read back from its bytes), or why they can't be: none, or bad markup.
    public static List<string> Normalize(IEnumerable<string?> lines, out string? problem)
    {
        problem = null;
        var res = new List<string>();
        int k = 0;
        foreach (var l in lines)
        {
            k++;
            if (string.IsNullOrWhiteSpace(l)) continue;
            try { res.Add(MsbtMarkup.ToMarkup(MsbtMarkup.FromMarkup(l))); }
            catch (FormatException e) { problem = $"Line {k}: {e.Message}"; return []; }
        }
        if (res.Count == 0) problem = "Write at least one line for the character to say.";
        return res;
    }
}
