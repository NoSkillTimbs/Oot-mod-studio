#if !OOT_CROSS_PLATFORM
using System.Drawing;
#endif
using System.Globalization;
using System.Text;
using OotModStudio.Containers;

namespace OotModStudio.Schedule;

/// CLI: <c>schedule list|show|deps|insert|replace|png|sequences|slots|asb-check|screenshot|byml-roundtrip|where|force|place</c>.
/// Dispatch from Cli.cs: <c>case "schedule": return Schedule.ScheduleCli.Run(studio, args.ToArray());</c>
public static partial class ScheduleCli
{
    public const string Usage = """
          schedule list [--all]                            characters with day schedules (--all: every schedule file)
          schedule show <name> [--places] [--table k]      the 24-hour timeline of each table (k = default or 0, 1, …)
          schedule deps [<name>]                           which steps other characters gather on
          schedule insert <name> <table> <hh:mm> <minutes> <AS name> [--clip-seconds s] [--mod <folder>] [--out <file>] [--force]
                                                           play an animation sequence inside a step (the step is split
                                                           around it; nothing else moves); --mod writes it (backed up)
          schedule replace <name> <table> <step#> <AS name> [--clip-seconds s] [--mod <folder>] [--out <file>] [--force]
          schedule png <name> <out.png> [--table k]        render the timeline view
          schedule sequences <character> [--clip name] [--mod <folder>]
                                                           the character's animation sequences and the clips each plays
                                                           (--clip: which sequences play that clip; none = unreachable;
                                                           --mod: as that mod has the files)
          schedule slots [<character>]                     spare sequences an imported clip can be played through
                                                           (none named: how many each character with schedules has)
          schedule screenshot <name> <out.png> [<table> <hh:mm> <minutes> <AS name>] [--pin <name>] [--tab 0|1|2|3|4]
                  [--size WxH] [--theme light|dark|hyrule] [--import-mod <folder> [--bind <clip>]]
                                                           the Schedules view drawn offscreen (throwaway storage; the
                                                           user's storage box and caches are never written)
          schedule asb-check [--actors] [--schedules]      read every sequence file (AS/*.asb); exit 1 when one fails
                                                           (--actors: which actors name one; --schedules: do the
                                                           sequence names the schedules use exist)
          schedule byml-roundtrip [romfs prefix ...]       write vanilla BYML back (byte-identical check)
          schedule where <character> [--mod <folder>]      where the character is placed (scene, spot, anchors, spawn gate)
                                                           and which schedule table goes with each place
          schedule force <character> <table#|default> <mod folder> [--plan] [--only-here]
                                                           the character always uses that table, whatever the flags, and
                                                           its placement gated by that table's flag is always there
                                                           (--only-here: its other placements are taken out)
          schedule place <character> <scene> --like <other character> <mod folder> [--plan] [--alongside [--offset x,y,z]]
                  [--always]                               put the character at the other's spot in that scene (scene: a
                                                           part of its name, e.g. Market); instead of the other unless
                                                           --alongside; --always: whatever the flags
        """;

    public static int Run(Studio studio, string[] args)
    {
        var a = args.ToList();
        string sub = a.Count > 0 ? a[0] : "help";
        if (a.Count > 0) a.RemoveAt(0);
        switch (sub)
        {
            case "list": return List(studio, a);
            case "show": return Show(studio, a);
            case "deps": return Deps(studio, a);
            case "insert": return Edit(studio, a, insert: true);
            case "replace": return Edit(studio, a, insert: false);
            case "png": return Png(studio, a);
            case "sequences": return Sequences(studio, a);
            case "asb-check": return AsbCheck(studio, a);
            case "slots": return Slots(studio, a);
            case "screenshot":
            {
#if OOT_CROSS_PLATFORM
                throw new PlatformNotSupportedException("Offscreen WinForms 'schedule screenshot' is Windows-only.");
#else
                // screenshot <name> <out.png> [table hh:mm minutes AS] [--pin <name>] [--tab 0|1|2] [--size WxH] [--theme light|dark|hyrule] [--import-mod <folder> [--bind <clip>]]:
                // the Schedules view, optionally after an insert, with a second character pinned underneath
                string? pin = Opt(a, "--pin"), tab = Opt(a, "--tab"), size = Opt(a, "--size"), importMod = Opt(a, "--import-mod"), bind = Opt(a, "--bind");
                if (Opt(a, "--theme") is { } theme) Gui.Theme.Set(Enum.Parse<Gui.Theme.Mode>(theme, ignoreCase: true));
                if (a.Count < 2) throw new ArgumentException("schedule screenshot <name> <out.png> [<table> <hh:mm> <minutes> <AS name>]");
                ScheduleFiles.KeepOut = true;   // a picture never opens the user's storage box
                (string, string, int, string)? edit = a.Count >= 6 ? (a[2], a[3], int.Parse(a[4]), a[5]) : null;
                Size? sz = size?.Split('x') is [var w, var h] ? new Size(int.Parse(w), int.Parse(h)) : null;
                Gui.Schedule.SchedulePanel.SaveScreenshot(studio, a[0], a[1], edit, pin, sz, tab != null ? int.Parse(tab) : 0, importMod, bind);
                Console.WriteLine("Saved " + Path.GetFullPath(a[1]));
                return 0;
#endif
            }
            case "byml-roundtrip": return BymlRoundTrip(studio, a);
            case "where": return WhereCmd(studio, a);
            case "force": return ForceCmd(studio, a);
            case "place": return PlaceCmd(studio, a);
            default: Console.WriteLine(Usage); return sub is "help" or "-h" or "--help" ? 0 : 1;
        }
    }

    static string? Opt(List<string> a, string name)
    {
        int i = a.IndexOf(name);
        if (i < 0) return null;
        if (i + 1 >= a.Count) throw new ArgumentException(name + " needs a value");
        var v = a[i + 1]; a.RemoveRange(i, 2); return v;
    }

    static int List(Studio studio, List<string> a)
    {
        bool all = a.Remove("--all");
        var list = ScheduleReader.ReadAll(studio);
        int clock = 0;
        foreach (var s in list)
        {
            if (!all && (s.InPack || !s.HasClock)) continue;
            clock++;
            var t0 = s.Tables.FirstOrDefault(t => t.Entries.Count > 1) ?? s.Tables.FirstOrDefault();
            Console.WriteLine($"{s.Name,-44} {s.Tables.Count,2} table(s) {s.StepCount,3} steps  {(s.InPack ? "[pack]" : "")} {(t0 != null ? string.Join(" ", Timeline.Segments(t0).Select(x => ScheduleEntry.Clock(x.Start))) : "")}");
        }
        Console.WriteLine($"{list.Count} schedule files ({list.Count(s => !s.InPack)} loose, {list.Count(s => s.InPack)} quest-step variants in {ScheduleReader.Pack}); " +
                          $"{list.Count(s => !s.InPack && s.HasClock)} loose ones change over the day");
        return 0;
    }

    static int Show(Studio studio, List<string> a)
    {
        bool places = a.Remove("--places");
        string? table = Opt(a, "--table");
        var all = ScheduleReader.ReadAll(studio);
        var s = all.FirstOrDefault(x => x.Name.Equals(a[0], StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"No schedule named {a[0]}");
        if (places) ScheduleReader.AttachPlaces(studio, all, new Progress<string>(Console.Error.WriteLine));
        var deps = DependencyIndex.Build(all);
        Console.Write(Describe(s, deps, CharacterAnimations.Read(studio, s.Character), table));
        return 0;
    }

    /// The text timeline of a schedule (the Schedules tab's text view, the CLI, the tests). Exact names
    /// throughout. With <paramref name="anims"/>, each step lists the clips its sequence plays for this character
    /// (<see cref="CharacterAnimationFacts.Plays"/>: only clips the character has, the same rule as the Node tab);
    /// a character without a sequence file gets a guess, marked as one.
    public static string Describe(CharacterSchedule s, DependencyIndex? deps = null, CharacterAnimationFacts? anims = null, string? onlyTable = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{s.Name} ({s.RomfsPath}{(s.PackMember != null ? " : " + s.PackMember : "")}){(s.Parent != null ? " inherits " + s.Parent : "")}");
        if (anims != null && anims.Sets.Count > 0) sb.AppendLine("  clips from " + string.Join(", ", anims.Sets) + (anims.HasSequences ? "" : $" ({StepNames.GuessedNote})"));
        foreach (var p in s.Placements) sb.AppendLine($"  placed in {p.Scene} at ({p.X:0.#}, {p.Y:0.#}, {p.Z:0.#}), anchors: {string.Join(", ", p.Anchors.Select(x => x.Name))}");
        foreach (var t in s.Tables)
        {
            if (onlyTable != null && !t.Key.Equals(onlyTable, StringComparison.OrdinalIgnoreCase)) continue;
            sb.AppendLine($"  [{t.Key}] {t.Label}");
            sb.AppendLine("     " + Bar(t));
            foreach (var seg in Timeline.Segments(t))
            {
                var e = seg.Entry;
                string where = s.Placements.FirstOrDefault() is { } pl ? pl.Where(e) : e.Action;
                string clip = anims?.Plays(e.Animation) is { Clips.Count: > 0 } c ? $" {(c.SequencesKnown ? "clips" : "clips (guessed)")} {string.Join("/", c.Clips.Take(3))}" : "";
                string waited = deps != null && deps.On(s.Character, e.ActionHash) is { Count: > 0 } d ? $"  <- waited on by {string.Join(", ", d.Select(x => x.Waiter).Distinct())}" : "";
                sb.AppendLine($"     {ScheduleEntry.Clock(seg.Start)}-{ScheduleEntry.Clock(seg.End)} ({seg.Minutes,4} min) step {e.Index,2} {e.Division,-6} {e.Action,-11} {e.Animation}{(e.MovingAS is { Length: > 0 } m ? $" (moves: {m})" : "")}{(e.Emotion != null ? $" [{e.Emotion}]" : "")} @ {where}{clip}{waited}");
            }
            foreach (var ev in t.Events)
                sb.AppendLine($"     event {ev.Type.Replace("game__aischedule__", "")}: {EventHook.ShortEvent(ev.EventName ?? ev.TalkEvent ?? ev.NearEvent)}" +
                              (ev.TargetActors.Count > 0 ? $" with {string.Join(", ", ev.TargetActors.Select((x, i) => x + (i < ev.TargetActions.Count ? ":" + ScheduleHashes.Name(ev.TargetActions[i]) : "")))}" : ""));
        }
        return sb.ToString();
    }

    /// 48 characters for the day (half an hour each); the letter is the step's action number.
    public static string Bar(ScheduleTable t)
    {
        var sb = new StringBuilder("|");
        for (int i = 0; i < 48; i++)
        {
            var seg = Timeline.At(t, i * 30);
            string act = seg?.Entry.Action ?? "";
            char c = seg == null ? ' ' : act.StartsWith("Action") ? (act.Length > 6 ? act[6] : 'A') : act.StartsWith("Wander") ? 'w' : act.StartsWith("Sleep") ? 'z' : act == "GoBackHome" ? 'h' : '?';
            sb.Append(c);
            if (i % 12 == 11) sb.Append('|');
        }
        return sb + "  (0-6-12-18-24 h; digit = ActionN, w wander, z sleep, h home)";
    }

    static int Deps(Studio studio, List<string> a)
    {
        var all = ScheduleReader.ReadAll(studio);
        var deps = DependencyIndex.Build(all);
        foreach (var d in deps.All.Where(d => a.Count == 0 || d.Target.Contains(a[0], StringComparison.OrdinalIgnoreCase) || d.Waiter.Contains(a[0], StringComparison.OrdinalIgnoreCase)).OrderBy(d => d.Target).ThenBy(d => d.Waiter))
            Console.WriteLine(d);
        return 0;
    }

    static int Edit(Studio studio, List<string> a, bool insert)
    {
        string? mod = Opt(a, "--mod"), outFile = Opt(a, "--out"), cs = Opt(a, "--clip-seconds");
        bool force = a.Remove("--force");
        int need = insert ? 5 : 4;
        if (a.Count < need) throw new ArgumentException(insert ? "schedule insert <name> <table> <hh:mm> <minutes> <AS name>" : "schedule replace <name> <table> <step#> <AS name>");
        // read once; the "before" copy is the same file parsed again from the bytes already read
        var source = ScheduleReader.Open(studio, mod);
        var all = source.All();
        var s = all.FirstOrDefault(x => x.Name.Equals(a[0], StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"No schedule named {a[0]}");
        var before = source.One(s.RomfsPath, s.PackMember)!;
        var deps = DependencyIndex.Build(all);
        var t = ScheduleEditor.Table(s, a[1]);
        double? clipSeconds = cs != null ? double.Parse(cs, CultureInfo.InvariantCulture) : null;
        string anim = insert ? a[4] : a[3];
        clipSeconds ??= CharacterAnimations.Read(studio, s.Character, mod).Seconds(anim);
        var r = insert
            ? ScheduleEditor.Insert(s, t, ParseClock(a[2]), int.Parse(a[3]), anim, deps, clipSeconds)
            : ScheduleEditor.Replace(s, t, int.Parse(a[2]), anim, deps, clipSeconds);
        foreach (var e in r.Errors) Console.WriteLine("error: " + e);
        if (!r.Ok) return 1;
        foreach (var d in r.Done) Console.WriteLine(d);
        foreach (var w in r.Warnings) Console.WriteLine("warning: " + w);
        foreach (var n in r.Notes) Console.WriteLine("note: " + n);
        var problems = ScheduleEditor.Validate(before, s);
        foreach (var p in problems) Console.WriteLine("rule broken: " + p);
        if (problems.Count > 0 && !force) return 1;
        Console.Write(Describe(s, deps, null, t.Key));
        if (outFile != null) { File.WriteAllBytes(outFile, ScheduleWriter.Bytes(s)); Console.WriteLine("Wrote " + Path.GetFullPath(outFile)); }
        if (mod != null)
        {
            if (r.Warnings.Count > 0 && !force) { Console.WriteLine("Not written to the mod: there are warnings (add --force to write anyway)."); return 2; }
            ScheduleWriter.Written w;
            using (var writing = Mods.ModWrites.Open(studio, Mods.ModWrites.For(studio, mod), $"the schedule {s.Name}"))
            {
                w = ScheduleWriter.Write(studio, s, mod);
                writing.Commit();
            }
            Console.WriteLine($"Wrote {w.File}" + (w.Backup != null ? $" (previous copy backed up to {w.Backup})" : ""));
        }
        return 0;
    }

    public static int ParseClock(string s)
    {
        var p = s.Split(':');
        int h = int.Parse(p[0], CultureInfo.InvariantCulture), m = p.Length > 1 ? int.Parse(p[1], CultureInfo.InvariantCulture) : 0;
        if (h is < 0 or > 23 || m is < 0 or > 59) throw new ArgumentException($"{s} isn't a time of day (hh:mm)");
        return h * 60 + m;
    }

    static int Png(Studio studio, List<string> a)
    {
#if OOT_CROSS_PLATFORM
        throw new PlatformNotSupportedException("Offscreen GDI 'schedule png' is Windows-only.");
#else
        string? table = Opt(a, "--table");
        var all = ScheduleReader.ReadAll(studio);
        var s = all.FirstOrDefault(x => x.Name.Equals(a[0], StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"No schedule named {a[0]}");
        var deps = DependencyIndex.Build(all);
        Gui.Schedule.TimelineView.SavePng(s, deps, a[1], table);
        Console.WriteLine("Rendered " + Path.GetFullPath(a[1]));
        return 0;
#endif
    }

    /// sequences <character> [--clip name]: the sequences of the character's sequence file with their clips.
    static int Sequences(Studio studio, List<string> a)
    {
        string? clip = Opt(a, "--clip"), mod = Opt(a, "--mod");
        if (a.Count < 1) throw new ArgumentException("schedule sequences <character> [--clip name] [--mod <folder>]");
        var van = studio.Vanilla ?? throw new InvalidOperationException("Game dump needed.");
        string who = a[0];
        // a schedule name is accepted too: its character's actor is the one read
        if (!van.Exists($"Pack/Actor/{who}.pack.zs") && ScheduleReader.ReadAll(studio).FirstOrDefault(x => x.Name.Equals(who, StringComparison.OrdinalIgnoreCase)) is { } s) who = s.Character;
        var anims = ScheduleAnimations.For(studio, who, mod);
        Console.WriteLine($"{who}: sequences from {anims.Source}; clips from {(anims.Archives.Count > 0 ? string.Join(", ", anims.Archives) : "(no animation sets)")}");
        if (!anims.HasSequences) { Console.WriteLine("No sequence file could be read, so sequences are not known for this character."); return 1; }
        string Mark(AsbSequenceClip c) => c.FromParameter ? $"<{c.Clip}>" : c.Clip + (anims.Clip(c.Clip) == null ? "(!)" : "");
        if (clip != null)
        {
            var players = anims.Sequences!.PlayersOf(clip);
            Console.WriteLine(anims.Clip(clip) is { } k ? $"{clip}: {k.Frames} frames{(k.Loop ? ", loops" : "")}, in {k.Archive}" : $"{clip}: not in the character's animation sets");
            if (players.Count == 0) { Console.WriteLine("No sequence plays this clip: a schedule step (which names a sequence) cannot reach it."); return 0; }
            foreach (var g in players.GroupBy(p => p.Role))
                Console.WriteLine($"  {Role(g.Key)}: {string.Join(", ", g.Select(p => p.Sequence))}");
            return 0;
        }
        foreach (var name in anims.SequenceNames)
        {
            var clips = anims.SequenceClips(name);
            Console.WriteLine($"{name}  ({clips.Count} clip{(clips.Count == 1 ? "" : "s")}{(anims.Seconds(name) is { } sec ? $", one pass {sec:0.#} s" : "")})");
            foreach (var g in clips.GroupBy(c => c.Role))
                Console.WriteLine($"    {Role(g.Key),-22} {string.Join(g.Key == AsbClipRole.Main ? " -> " : ", ", g.Select(c => Mark(c) + (g.Key == AsbClipRole.Main && c.When != null ? $" [{c.When}]" : "")))}");
        }
        Console.WriteLine($"{anims.SequenceNames.Count} sequences. (!) = named by the sequence file but not in the animation sets; <name> = the clip name comes from that parameter at run time.");
        return 0;
        static string Role(AsbClipRole r) => r switch { AsbClipRole.Main => "plays", AsbClipRole.Entry => "coming from another", _ => "after (next link)" };
    }

    /// slots [<character>]: the character's spare sequences, best first; without a name, the count per character.
    static int Slots(Studio studio, List<string> a)
    {
        var all = ScheduleReader.ReadAll(studio);
        if (a.Count > 0)
        {
            string who = all.FirstOrDefault(x => x.Name.Equals(a[0], StringComparison.OrdinalIgnoreCase))?.Character ?? a[0];
            var anims = ScheduleAnimations.For(studio, who);
            if (!anims.HasSequences) { Console.WriteLine($"{who}: sequences not known ({anims.Source})."); return 1; }
            var slots = SequenceSlots.SpareFor(studio, anims, who, all, anims.Archives.LastOrDefault());
            Console.WriteLine($"{who}: {slots.Count} spare sequence(s) of {anims.SequenceNames.Count} in {anims.SequenceFile}");
            foreach (var s in slots) Console.WriteLine($"  {s.Score,3}  {s.Sequence,-34} clip {s.Clip,-36} {s.Why}");
            return 0;
        }
        var counts = new List<(string Who, int Slots, int Good)>();
        foreach (var g in all.GroupBy(s => s.Character).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            ScheduleAnimations anims;
            try { anims = ScheduleAnimations.For(studio, g.Key); } catch { continue; }
            if (!anims.HasSequences) continue;
            var slots = SequenceSlots.SpareFor(studio, anims, g.Key, all, anims.Archives.LastOrDefault());
            counts.Add((g.Key, slots.Count, slots.Count(s => s.Score >= 5)));
        }
        foreach (var c in counts) Console.WriteLine($"{c.Who,-44} {c.Slots,3} spare, {c.Good,3} scoring 5 or more");
        var sorted = counts.Select(c => c.Slots).OrderBy(x => x).ToList();
        if (sorted.Count > 0)
            Console.WriteLine($"{counts.Count} characters with a sequence file: spare sequences min {sorted[0]}, median {sorted[sorted.Count / 2]}, max {sorted[^1]}; {counts.Count(c => c.Slots == 0)} have none, {counts.Count(c => c.Slots is > 0 and < 5)} have 1-4; {counts.Count(c => c.Good == 0)} have none scoring 5 or more");
        return 0;
    }

    /// asb-check: every sequence file of the game read; totals, and each failure.
    static int AsbCheck(Studio studio, List<string> a)
    {
        bool actors = a.Remove("--actors"), schedules = a.Remove("--schedules");
        var van = studio.Vanilla ?? throw new InvalidOperationException("Game dump needed.");
        byte[] Plain(string p) { var raw = van.Read(p)!; return Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, p) : raw; }
        int files = 0, failed = 0, commands = 0, nodes = 0, clips = 0, byParam = 0, anomalies = 0, queried = 0;
        var versions = new SortedDictionary<uint, int>();
        var parsed = new Dictionary<string, AsbFile>(StringComparer.Ordinal);
        foreach (var p in van.Paths.Where(p => p.EndsWith(".asb.zs", StringComparison.Ordinal) || p.EndsWith(".asb", StringComparison.Ordinal)).OrderBy(p => p, StringComparer.Ordinal))
        {
            files++;
            try
            {
                var f = AsbFile.Parse(Plain(p));
                parsed[p] = f;
                versions[f.Version] = versions.GetValueOrDefault(f.Version) + 1;
                commands += f.Commands.Count; nodes += f.Nodes.Count;
                clips += f.Nodes.Count(n => n.Animation != null); byParam += f.Nodes.Count(n => n.AnimationParameter != null);
                foreach (var c in f.Commands) queried += f.ClipsOf(c.Name).Count;
                anomalies += f.Anomalies.Count;
                foreach (var x in f.Anomalies.Take(3)) Console.WriteLine($"note {p}: {x}");
            }
            catch (Exception e) { failed++; Console.WriteLine($"FAILED {p}: {e.Message}"); }
        }
        Console.WriteLine($"{files} sequence files: {files - failed} read, {failed} failed; versions {string.Join(", ", versions.Select(v => $"0x{v.Key:X} x{v.Value}"))}");
        Console.WriteLine($"{commands} sequences, {nodes} nodes, {clips} skeletal-animation nodes with a written clip name, {byParam} with the name from a parameter; {queried} sequence-clip pairs; {anomalies} notes");

        if (actors)
        {
            int packs = 0, withRef = 0, exists = 0, embedded = 0, unreadable = 0;
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in van.Paths.Where(p => p.StartsWith("Pack/Actor/", StringComparison.Ordinal) && p.EndsWith(".pack.zs", StringComparison.Ordinal)))
            {
                packs++;
                try
                {
                    var plain = Plain(p);
                    if (GameSarc.Read(plain).Keys.Any(k => k.Contains(".asb", StringComparison.Ordinal))) { embedded++; Console.WriteLine($"{p} holds a sequence file itself"); }
                    string name = Path.GetFileName(p)[..^".pack.zs".Length];
                    if (ScheduleAnimations.SequenceFileOf(Catalog.ActorPacks.Read(name, p, plain, van.Exists)) is not { } asb) continue;
                    withRef++;
                    if (parsed.ContainsKey(asb)) { exists++; used.Add(asb); } else Console.WriteLine($"{name}: names {asb}, which is not in the game");
                }
                catch { unreadable++; }
            }
            Console.WriteLine($"{packs} actor packs: {withRef} name a sequence file (ASRef), {exists} of those files exist; {packs - withRef - unreadable} name none; {unreadable} packs unreadable; {embedded} packs hold an .asb inside");
            Console.WriteLine($"{used.Count} of the {parsed.Count} sequence files are named by an actor; {parsed.Count - used.Count} are not");
        }

        if (schedules)
        {
            var all = ScheduleReader.ReadAll(studio);
            int chars = 0, noFile = 0, names = 0, ok = 0, missing = 0, guessRight = 0, guessPartly = 0, guessWrong = 0, guessNone = 0, clipNamed = 0, clipMissing = 0;
            foreach (var g in all.GroupBy(s => s.Character).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var used = g.SelectMany(s => s.Tables).SelectMany(t => t.Entries)
                    .SelectMany(e => new[] { e.ArrivalAS, e.WaitArrivalAS, e.MovingAS }).OfType<string>().Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
                if (used.Count == 0) continue;
                chars++;
                ScheduleAnimations anims;
                try { anims = ScheduleAnimations.For(studio, g.Key); } catch (Exception e) { Console.WriteLine($"{g.Key}: {e.Message}"); continue; }
                if (!anims.HasSequences) { noFile++; Console.WriteLine($"{g.Key}: no sequences ({anims.Source}); its schedules use {string.Join(", ", used.Take(6))}"); continue; }
                foreach (var n in used.OrderBy(n => n, StringComparer.Ordinal))
                {
                    names++;
                    if (!anims.IsSequence(n)) { missing++; Console.WriteLine($"{g.Key}: schedule uses {n}, which is not a sequence of {anims.SequenceFile}"); continue; }
                    ok++;
                    var real = anims.SequenceClips(n).Where(c => !c.FromParameter).ToList();
                    clipNamed += real.Count; clipMissing += real.Count(c => anims.Clip(c.Clip) == null);
                    var main = real.Where(c => c.Role == AsbClipRole.Main).Select(c => c.Clip).ToHashSet(StringComparer.Ordinal);
                    var every = real.Select(c => c.Clip).ToHashSet(StringComparer.Ordinal);
                    var guess = anims.GuessClipsFor(n);
                    if (guess.Count == 0) guessNone++;
                    else if (guess.ToHashSet(StringComparer.Ordinal).SetEquals(main)) guessRight++;
                    else if (guess.Any(every.Contains)) guessPartly++;
                    else guessWrong++;
                }
            }
            Console.WriteLine($"{chars} characters with schedule animations: {chars - noFile} have a sequence file, {noFile} don't");
            Console.WriteLine($"{names} (character, sequence name) pairs used by schedules: {ok} are real sequences, {missing} are not");
            Console.WriteLine($"clips those sequences name: {clipNamed}, of which {clipMissing} are not in the character's animation sets");
            Console.WriteLine($"the old name guess, for the {ok} real ones: same clips as the sequence's own path {guessRight}; some overlap with the sequence's clips {guessPartly}; only clips the sequence doesn't play {guessWrong}; found nothing {guessNone}");
        }
        return failed == 0 ? 0 : 1;
    }

    /// byml-roundtrip [romfs prefix ...]: every BYML under the prefixes written back; byte-identical or structure-equal.
    static int BymlRoundTrip(Studio studio, List<string> a)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("Game dump needed.");
        var prefixes = a.Count > 0 ? a : ["Component/AIScheduleParam/", "AISchedule/"];
        int same = 0, structural = 0, bad = 0, n = 0;
        foreach (var p in van.Paths.Where(p => prefixes.Any(x => p.StartsWith(x, StringComparison.Ordinal))).OrderBy(p => p, StringComparer.Ordinal))
        {
            var raw = van.Read(p)!;
            byte[] plain;
            try { plain = Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, p) : raw; } catch { continue; }
            var members = GameSarc.IsSarc(plain) ? GameSarc.Read(plain).Select(kv => (p + ":" + kv.Key, kv.Value)) : [(p, plain)];
            foreach (var (name, data) in members)
            {
                if (data.Length < 4 || data[0] != 'Y' || data[1] != 'B') continue;
                n++;
                var r = BymlRoundTripOne(data);
                if (r == null) same++;
                else if (r.StartsWith("structure")) { structural++; if (structural <= 5) Console.WriteLine($"{name}: {r}"); }
                else { bad++; Console.WriteLine($"{name}: {r}"); }
            }
        }
        Console.WriteLine($"{n} BYML files: {same} byte-identical, {structural} structure-equal only, {bad} different");
        return bad == 0 ? 0 : 1;
    }

    /// null when byte-identical; "structure-equal ..." when only the layout differs; otherwise the problem.
    public static string? BymlRoundTripOne(byte[] plain)
    {
        var doc = BymlDoc.Parse(plain, out var ver);
        var again = BymlDoc.Write(doc, ver);
        if (again.AsSpan().SequenceEqual(plain)) return null;
        int i = 0;
        while (i < Math.Min(again.Length, plain.Length) && again[i] == plain[i]) i++;
        bool eq = BymlDoc.DeepEqual(doc, BymlDoc.Parse(again));
        return (eq ? "structure-equal, bytes differ" : "DIFFERENT") + $" at 0x{i:X} (sizes {again.Length}/{plain.Length})";
    }
}
