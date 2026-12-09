using OotModStudio.Containers;

namespace OotModStudio.Dialogue;

/// CLI: <c>dialogue languages|files|show|search|for|conversations|flow-check|set|add|roundtrip</c>.
/// Dispatch from Cli.cs: <c>case "dialogue": return Dialogue.DialogueCli.Run(studio, args.ToArray());</c>
public static class DialogueCli
{
    public const string Usage = """
          dialogue languages                               the languages the game has messages for
          dialogue files [--lang USen] [--mod <folder>]    the message files of a language, with line counts
          dialogue show <file> [--lang USen] [--mod <folder>]
                                                           every line of a file: label, who speaks it, markup
          dialogue search <text> [--lang USen] [--mod <folder>]
                                                           lines whose words or label contain the text
          dialogue for <character> [--lang USen] [--mod <folder>]
                                                           a character's lines (its own file + what its flows speak)
          dialogue conversations <character> [--verbose] [--lang USen] [--mod <folder>]
                                                           the character's lines grouped into conversations, in spoken
                                                           order, with the player's answers and what they lead to
                                                           (--verbose: every condition, in the files' own names)
          dialogue flow-check [--verbose]                  reads every event flow and walks every conversation: totals,
                                                           failures, how many referenced lines a conversation reaches
          dialogue set <file> <label> <markup> --mod <folder> [--lang USen]
                                                           change a line's text in the mod (backed up)
          dialogue add <file> <label> <markup> --mod <folder> [--lang USen]
                                                           add a new line to a file in the mod
          dialogue player-map <reference mod> [--name Malon] [--write <PlayerTextMap.cs>] [--diff <file>]
                                                           learn which words of the text refer to Link from a mod that
                                                           rewrote them for another character (a player swap): counts
                                                           by kind, and the map the player swap's text pass uses
          dialogue roundtrip                               every message file of every language written back
                                                           (byte-identical check) and every text through the markup
          markup: {page} {pause} {pause:1} {pause:2} {anim:Name} {color:N} {/color} {size:N} {tag G.T HEX} {{ }};
                  \n in <markup> is a line break
        """;

    public static int Run(Studio studio, string[] args)
    {
        var a = args.ToList();
        string sub = a.Count > 0 ? a[0] : "help";
        if (a.Count > 0) a.RemoveAt(0);
        try
        {
            switch (sub)
            {
                case "languages": Console.WriteLine(string.Join(" ", DialogueStore.Languages(studio))); return 0;
                case "files": return Files(studio, a);
                case "show": return Show(studio, a);
                case "search": return Search(studio, a);
                case "for": return For(studio, a);
                case "conversations": return Conversations(studio, a);
                case "flow-check": return FlowCheck(studio, a);
                case "set": return Edit(studio, a, add: false);
                case "add": return Edit(studio, a, add: true);
                case "roundtrip": return RoundTrip(studio);
                case "player-map": return PlayerTextCli.Map(studio, a);
                default: Console.WriteLine(Usage); return sub is "help" or "-h" or "--help" ? 0 : 1;
            }
        }
        catch (Exception e) when (e is ArgumentException or FormatException or FileNotFoundException or InvalidOperationException or NotSupportedException)
        {
            Console.WriteLine("error: " + e.Message);
            return 1;
        }
    }

    static string? Opt(List<string> a, string name)
    {
        int i = a.IndexOf(name);
        if (i < 0) return null;
        if (i + 1 >= a.Count) throw new ArgumentException(name + " needs a value");
        var v = a[i + 1]; a.RemoveRange(i, 2); return v;
    }

    static DialogueStore Open(Studio studio, List<string> a, out string? mod)
    {
        string lang = Opt(a, "--lang") ?? DialogueStore.DefaultLanguage;
        mod = Opt(a, "--mod");
        return DialogueStore.Load(studio, lang, mod);
    }

    /// "Npc_X" -> "EventFlowMsg/Npc_X.msbt" when that is unambiguous; otherwise the name must be exact.
    static string ResolveFile(DialogueStore store, string name)
    {
        string f = DialogueStore.FileName(name);
        if (store.HasFile(f)) return f;
        var hits = store.Files.Where(x => x.EndsWith("/" + f, StringComparison.OrdinalIgnoreCase) || x.Equals(f, StringComparison.OrdinalIgnoreCase)).ToList();
        return hits.Count switch
        {
            1 => hits[0],
            0 => throw new ArgumentException($"No message file {name} (see: dialogue files)."),
            _ => throw new ArgumentException($"{name} could be {string.Join(" or ", hits)}; give the folder too."),
        };
    }

    static string OneLine(string markup) => markup.Replace("\\", "\\\\").Replace("\n", "\\n");
    static string FromArg(string s) => s.Replace("\\n", "\n").Replace("\\\\", "\\");

    static int Files(Studio studio, List<string> a)
    {
        var store = Open(studio, a, out _);
        int lines = 0;
        foreach (var f in store.Files)
        {
            int n = store.Lines(f).Count;
            lines += n;
            Console.WriteLine($"{f,-64} {n,5}");
        }
        foreach (var (f, why) in store.Problems) Console.WriteLine($"unreadable: {f}: {why}");
        Console.WriteLine($"{store.Files.Count} message files, {lines} lines in {store.RomfsPath}{(store.FromMod ? " (the mod's copy)" : "")}");
        return 0;
    }

    static void Print(DialogueLine l, DialogueIndex? index, bool withFile)
    {
        string used = "";
        if (index != null)
        {
            var by = index.UsedBy(l);
            used = by.Count > 0 ? $"  [{string.Join(", ", by.Take(3))}{(by.Count > 3 ? $", +{by.Count - 3}" : "")}]" : index.SpokenByFlows(l.File) ? "  [unused]" : "";
        }
        Console.WriteLine($"{(withFile ? l.Reference : l.Label)}{used}");
        Console.WriteLine("    " + OneLine(l.Markup));
    }

    static int Show(Studio studio, List<string> a)
    {
        var store = Open(studio, a, out _);
        if (a.Count < 1) throw new ArgumentException("dialogue show <file>");
        string file = ResolveFile(store, a[0]);
        var index = DialogueIndex.Load(studio, new Progress<string>(Console.Error.WriteLine));
        var lines = store.Lines(file);
        if (store.Problems.TryGetValue(file, out var why)) throw new InvalidOperationException($"{file}: {why}");
        Console.WriteLine($"{file} ({store.Language}): {lines.Count} lines");
        foreach (var l in lines) Print(l, index, withFile: false);
        return 0;
    }

    static int Search(Studio studio, List<string> a)
    {
        var store = Open(studio, a, out _);
        if (a.Count < 1) throw new ArgumentException("dialogue search <text>");
        var hits = store.Search(string.Join(" ", a));
        foreach (var l in hits.Take(500)) Print(l, null, withFile: true);
        Console.WriteLine($"{hits.Count} line{(hits.Count == 1 ? "" : "s")}{(hits.Count > 500 ? " (first 500 shown)" : "")}");
        return 0;
    }

    static int For(Studio studio, List<string> a)
    {
        var store = Open(studio, a, out _);
        if (a.Count < 1) throw new ArgumentException("dialogue for <character>");
        var index = DialogueIndex.Load(studio, new Progress<string>(Console.Error.WriteLine));
        var lines = index.LinesFor(a[0], store);
        var flows = index.FlowsOf(a[0]);
        Console.WriteLine($"{a[0]}: {lines.Count} lines; event flows: {(flows.Count > 0 ? string.Join(", ", flows) : "none")}");
        foreach (var l in lines) Print(l, index, withFile: true);
        return lines.Count > 0 ? 0 : 1;
    }

    /// A conversation as text: one row per line, answers and conditions indented.
    public static void PrintConversation(Conversation c, DialogueStore store, TextWriter to, string? character = null)
    {
        to.WriteLine($"== {c.Name}   [{c.Flow} · {c.EntryPoint}]   {c.LineCount} line{(c.LineCount == 1 ? "" : "s")}{(c.Truncated ? "   (cut short: too large)" : "")}");
        foreach (var t in c.Triggers)
            to.WriteLine($"   started by {t.Event}: {t.Hook}, schedule {t.Schedule}, {(t.Table < 0 ? "default table" : $"table {t.Table} while {t.Condition}")}");
        string own = "EventFlowMsg/" + (character ?? c.Flow) + ":";       // lines of other files are printed with their file
        foreach (var r in c.Rows)
        {
            string pad = new(' ', 3 + r.Depth * 3);
            if (r.Kind == ConversationRowKind.Note) { to.WriteLine($"{pad}-- {r.Text}"); continue; }
            string label = r.Reference == null ? "(" + r.Text + ")" : r.Reference[(r.Reference.IndexOf(':') + 1)..];
            string text = "";
            if (r.Reference is { } reference)
            {
                int colon = reference.IndexOf(':');
                var line = store.Find(reference[..colon], reference[(colon + 1)..]);
                text = line == null ? "(no such line in the message file)" : "\"" + line.Preview + "\"";
                if (!reference.StartsWith(own, StringComparison.Ordinal) && r.Kind == ConversationRowKind.Line) label = reference;
            }
            string mark = r.Kind == ConversationRowKind.Answer ? "> " : r.Jump ? "^ " : r.Repeat ? "= " : "";
            to.WriteLine($"{pad}{mark}{label}  {text}");
        }
    }

    static int Conversations(Studio studio, List<string> a)
    {
        bool verbose = a.Remove("--verbose");
        var store = Open(studio, a, out _);
        if (a.Count < 1) throw new ArgumentException("dialogue conversations <character>");
        var index = DialogueIndex.Load(studio, new Progress<string>(Console.Error.WriteLine));
        var list = index.ConversationsFor(a[0]);
        if (verbose)
        {
            // every condition in the files' own terms: walked again from the flows (the kept index has the plain form)
            var flows = DialogueIndex.ReadFlows(studio);
            list = list.Select(c => flows.TryGetValue(c.Flow, out var f)
                ? new Conversation { Flow = c.Flow, EntryPoint = c.EntryPoint, Triggers = c.Triggers, Truncated = c.Truncated, Rows = FlowConversations.Walk(n => flows.GetValueOrDefault(n), f, c.EntryPoint, out _, verbose: true) }
                : c).ToList();
        }
        var lines = index.LinesFor(a[0], store);
        var placed = lines.Where(l => index.PlacesOf(l).Count > 0).ToList();
        Console.WriteLine($"{a[0]}: {list.Count} conversation{(list.Count == 1 ? "" : "s")}; {placed.Count} of its {lines.Count} lines are in one");
        Console.WriteLine("   > an answer the player can pick   -- a condition   = said again   ^ the talk goes on from that line as listed above");
        foreach (var c in list) { Console.WriteLine(); PrintConversation(c, store, Console.Out, a[0]); }
        var rest = lines.Except(placed).ToList();
        if (rest.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"== Not in any conversation   {rest.Count} line{(rest.Count == 1 ? "" : "s")}");
            foreach (var l in rest)
                Console.WriteLine($"   {l.Label}  \"{l.Preview}\"  [{index.UseOf(l) switch { DialogueUse.Choice => "an answer no conversation offers", DialogueUse.FoundByGame => "found by the game by its label", DialogueUse.Spoken => "named by a flow, never reached", _ => "unspoken" }}]");
        }
        if (index.Info is { } info) Console.Error.WriteLine(info.FromCache ? $"(index from its cache in {info.Milliseconds} ms; the scan that made it took {info.ScanMilliseconds} ms)" : $"(index scanned from the game in {info.Milliseconds} ms)");
        return list.Count > 0 ? 0 : 1;
    }

    /// Reads every event flow of the game and walks every conversation: totals, what could not be read, and how
    /// many of the message references found in the flows' bytes the walk places in a conversation.
    static int FlowCheck(Studio studio, List<string> a)
    {
        bool verbose = a.Remove("--verbose");
        var paths = DialogueIndex.FlowPaths(studio);
        var kinds = new int[7];
        int ok = 0, events = 0, entries = 0, timelines = 0, empty = 0;
        var failures = new List<string>();
        var refsByFlow = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var cutscenes = new HashSet<string>(StringComparer.Ordinal);       // files with a timeline
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var p in paths)
        {
            try
            {
                var plain = DialogueIndex.ReadFlow(studio, p);
                refsByFlow[p] = EventFlowFile.ScanBytes(plain);
                var f = EventFlowFile.Parse(plain);
                ok++; events += f.Events.Count; entries += f.EntryPoints.Count; timelines += f.Timelines;
                if (f.Events.Count == 0) empty++;
                if (f.Timelines > 0) cutscenes.Add(p);
                foreach (var e in f.Events) kinds[(int)e.Kind]++;
            }
            catch (Exception e) { failures.Add($"{p}: {e.Message}"); }
        }
        long readMs = clock.ElapsedMilliseconds;
        foreach (var f in failures) Console.WriteLine("unreadable: " + f);
        Console.WriteLine($"{paths.Count} event flow files: {ok} read, {failures.Count} failed ({readMs} ms); {empty} without events, {timelines} timelines not read");
        Console.WriteLine($"{events} events: " + string.Join(", ", Enum.GetValues<FlowEventKind>().Select(k => $"{kinds[(int)k]} {k}")) + $"; {entries} entry points");

        clock.Restart();
        var problems = new List<string>();
        var flows = DialogueIndex.ReadFlows(studio, problems);
        var table = DialogueIndex.ReadEventTable(studio);
        var triggers = DialogueIndex.ReadTriggers(studio, table);
        var missing = new List<string>();
        var conversations = FlowConversations.Build(flows, table.Values.Distinct(), triggers, missing);
        Console.WriteLine($"{table.Count} events in the game's event table; {triggers.Sum(g => g.Count())} schedule hooks start {triggers.Count} entry points");
        Console.WriteLine($"{conversations.Count} conversations with lines ({conversations.Count(c => c.Triggers.Count > 0)} started by a schedule, {conversations.Count(c => c.Truncated)} cut short), {conversations.Sum(c => c.Rows.Count)} rows, walked in {clock.ElapsedMilliseconds} ms");
        if (missing.Count > 0) Console.WriteLine($"{missing.Count} calls to entry points that do not exist: {string.Join(", ", missing.Take(verbose ? int.MaxValue : 8))}{(missing.Count > 8 && !verbose ? ", …" : "")}");

        var placed = new HashSet<string>(conversations.SelectMany(c => c.Rows).Select(r => r.Reference).OfType<string>(), StringComparer.Ordinal);
        var all = new HashSet<string>(refsByFlow.Values.SelectMany(r => r), StringComparer.Ordinal);
        var lost = all.Where(r => !placed.Contains(r)).OrderBy(r => r, StringComparer.Ordinal).ToList();
        Console.WriteLine($"{all.Count} message references in the flows' bytes: {all.Count - lost.Count} placed in a conversation, {lost.Count} not ({100.0 * (all.Count - lost.Count) / Math.Max(1, all.Count):0.0}% placed)");
        var lostInCutscenes = new HashSet<string>(refsByFlow.Where(k => cutscenes.Contains(k.Key)).SelectMany(k => k.Value).Where(r => !placed.Contains(r)), StringComparer.Ordinal);
        var lostElsewhere = new HashSet<string>(refsByFlow.Where(k => !cutscenes.Contains(k.Key)).SelectMany(k => k.Value).Where(r => !placed.Contains(r)), StringComparer.Ordinal);
        Console.WriteLine($"   of those not placed, {lostInCutscenes.Count} are named by cutscene files (their timelines are not read); {lostElsewhere.Count} by flowchart files{(lostElsewhere.Count > 0 ? ": " + string.Join(", ", lostElsewhere.OrderBy(r => r, StringComparer.Ordinal).Take(verbose ? int.MaxValue : 12)) : "")}");
        var lostByFlow = refsByFlow.Select(k => (Flow: k.Key[DialogueIndex.FlowFolder.Length..^DialogueIndex.FlowSuffix.Length], Lost: k.Value.Where(r => !placed.Contains(r)).ToList()))
            .Where(x => x.Lost.Count > 0).OrderByDescending(x => x.Lost.Count).ToList();
        foreach (var (flow, l) in lostByFlow.Take(verbose ? int.MaxValue : 12))
            Console.WriteLine($"   {flow}: {l.Count} not placed: {string.Join(", ", l.Take(verbose ? int.MaxValue : 4).Select(r => r[(r.IndexOf('/') + 1)..]))}{(l.Count > 4 && !verbose ? ", …" : "")}");
        if (lostByFlow.Count > 12 && !verbose) Console.WriteLine($"   … and {lostByFlow.Count - 12} more flows (--verbose lists all)");
        return failures.Count == 0 && problems.Count == 0 ? 0 : 1;
    }

    static int Edit(Studio studio, List<string> a, bool add)
    {
        var store = Open(studio, a, out var mod);
        if (a.Count < 3) throw new ArgumentException($"dialogue {(add ? "add" : "set")} <file> <label> <markup> --mod <folder>");
        if (mod == null) throw new ArgumentException("--mod <folder> is needed: the mod to write the line into.");
        string file = ResolveFile(store, a[0]);
        string markup = FromArg(a[2]);
        DialogueLine line;
        if (add) line = store.Add(file, a[1], markup);
        else
        {
            line = store.Find(file, a[1]) ?? throw new ArgumentException($"{file} has no line {a[1]} (dialogue add makes a new one).");
            store.SetMarkup(line, markup);
        }
        Print(line, null, withFile: true);
        DialogueStore.Written? w;
        using (var writing = Mods.ModWrites.Open(studio, Mods.ModWrites.For(studio, mod), $"the line {a[1]}"))
        {
            w = store.Write(studio, mod);
            writing.Commit();
        }
        if (w == null) { Console.WriteLine("Nothing to write: the line already reads like that."); return 0; }
        Console.WriteLine($"{w.Summary}: {w.File}" + (w.Backup != null ? $" (backup: {w.Backup})" : ""));
        if (add && DialogueIndex.Load(studio).UsedBy(line).Count == 0)
            Console.WriteLine("note: nothing in the game speaks this line yet; the event flow decides which lines are spoken.");
        return 0;
    }

    /// The result of checking one message file: null when it writes back byte-identical and every text survives
    /// bytes -> markup -> bytes; otherwise the first problem. <paramref name="texts"/> counts the texts checked.
    public static string? RoundTripOne(byte[] msbt, ref int texts)
    {
        MsbtFile f;
        try { f = MsbtFile.Parse(msbt); }
        catch (Exception e) { return "cannot be read: " + e.Message; }
        var again = f.Write();
        if (!again.AsSpan().SequenceEqual(msbt))
        {
            int i = 0;
            while (i < Math.Min(again.Length, msbt.Length) && again[i] == msbt[i]) i++;
            return $"written file differs at 0x{i:X} (sizes {again.Length}/{msbt.Length})";
        }
        foreach (var e in f.Entries())
        {
            texts++;
            string m = MsbtMarkup.ToMarkup(e.Bytes);
            try
            {
                if (!MsbtMarkup.FromMarkup(m).AsSpan().SequenceEqual(e.Bytes)) return $"{e.Label}: markup does not give the same bytes back: {OneLine(m)}";
            }
            catch (FormatException ex) { return $"{e.Label}: own markup rejected: {ex.Message}"; }
        }
        return null;
    }

    static int RoundTrip(Studio studio)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("Game dump needed.");
        int archives = 0, files = 0, texts = 0, bad = 0;
        foreach (var p in van.Paths.Where(p => p.StartsWith(DialogueStore.Folder, StringComparison.Ordinal) && p.EndsWith(".sarc.zs", StringComparison.Ordinal)).OrderBy(p => p, StringComparer.Ordinal))
        {
            var raw = van.Read(p)!;
            var plain = Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, p) : raw;
            archives++;
            int before = files, badBefore = bad;
            foreach (var (name, data) in GameSarc.Read(plain).OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (!MsbtFile.IsMsbt(data)) continue;
                files++;
                if (RoundTripOne(data, ref texts) is { } problem) { bad++; Console.WriteLine($"{p}:{name}: {problem}"); }
            }
            Console.WriteLine($"{p}: {files - before} files, {bad - badBefore} different");
        }
        Console.WriteLine($"{archives} archives, {files} message files, {texts} texts: {files - bad} files byte-identical with every text round-tripping through the markup, {bad} different");
        return bad == 0 ? 0 : 1;
    }
}
