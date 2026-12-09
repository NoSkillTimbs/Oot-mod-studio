using OotModStudio.Containers;
using OotModStudio.Mods;

namespace OotModStudio.Dialogue;

/// Who supplies a line of the game's text after the next install, lowest rank first. The rule is one line:
/// your text layer › the dialogue swap › the mods, by load order (› the game).
public enum TextContributor { Game = 0, Mod = 1, DialogueSwap = 2, TextLayer = 3 }

/// Where a line's installed text comes from. <see cref="Mod"/>: the mod that supplies it (for the dialogue swap: the
/// mod the swap wrote it into); null for the game and the text layer.
public sealed record LineOrigin(TextContributor Kind, string? Mod)
{
    public static readonly LineOrigin Game = new(TextContributor.Game, null);
    public static readonly LineOrigin Layer = new(TextContributor.TextLayer, null);

    /// "changed by the player swap (Malon swap)", "from Ranch Rewrite", "your text layer", "the game's text".
    public string Describe => Kind switch
    {
        TextContributor.DialogueSwap => $"changed by the player swap ({Mod})",
        TextContributor.Mod => $"from {Mod}",
        TextContributor.TextLayer => "your text layer",
        _ => "the game's text",
    };

    /// "the dialogue swap in Malon swap", "Ranch Rewrite" (who wins a line, in the install check).
    public string Who => Kind switch
    {
        TextContributor.DialogueSwap => $"the dialogue swap in {Mod}",
        TextContributor.Mod => Mod ?? "a mod",
        TextContributor.TextLayer => "your text layer",
        _ => "the game",
    };
}

/// A line two contributors change differently: <see cref="Loser"/>'s text is not used, <see cref="Winner"/>'s is.
public sealed record LineOverride(string Language, string File, string Label, string Loser, LineOrigin Winner)
{
    public string Reference => DialogueStore.Reference(File, Label);
}

/// The game text module (1.5.3, architecture card 3). The game's text is one message archive per language
/// (Mals/&lt;Lang&gt;.Product.N.sarc.zs), and three kinds of contributor change lines of it:
/// - the mods that are on, by load order (each mod's lines that differ from the game's);
/// - the dialogue swap (the lines a player swap's text pass wrote into a mod: <see cref="SwapTextRecord"/>);
/// - the user's text layer (<see cref="TextLayer"/>, put on last by <see cref="Deployer.ApplyTextLayer"/>).
///
/// Changes are resolved per message line (file and label), never per message file, by one rule: text layer ›
/// dialogue swap › mods by load order. So a swap that rewrites 310 files and another mod's edit of one Saria line
/// both reach the game; only a line that two of them change differently is decided by the rule, and the install
/// check names it (<see cref="Deployer.Plan(IReadOnlyList{LibraryMod}, Restbl.GameData?, VanillaStore?)"/>: one line
/// per mod whose lines are overridden).
///
/// The install and the Talk tab ask the same module: <see cref="MergeMessages"/> is the install's merge of a message
/// file two contributors change; <see cref="Resolve"/> is one language's text as the next install leaves it (before
/// the text layer, which the Talk tab puts on itself); <see cref="Line"/> answers "what will this line say in game?".
/// Where nothing conflicts the install is byte for byte what it was (a message file only one mod changes is
/// installed as that mod has it).
public static class GameText
{
    /// The rank of a change: higher wins. The dialogue swap's lines outrank every mod's own; among equals, the load
    /// order (<paramref name="priority"/>: 0 for the lowest mod) decides.
    public static int Rank(TextContributor kind, int priority) => (int)kind * 100_000 + priority;

    /// One contributor's copy of a message file: the mod's name, its message file (MSBT bytes) and its swap record
    /// (null: none).
    public sealed record Copy(string Mod, byte[] Msbt, SwapTextRecord? Swap);

    sealed record Change(int Rank, LineOrigin Origin, string Mod, byte[]? Bytes);

    /// A message file (<paramref name="member"/>, "EventFlowMsg/X.msbt") that more than one contributor changes,
    /// merged per line: the game's file with each line set to the highest-ranked change (<see cref="Rank"/>).
    /// <paramref name="copies"/> are in load order, lowest first. A line two of them change differently is added to
    /// <paramref name="overrides"/> once per losing mod. Null when no line differs from the game's (the copies differ
    /// only outside the text): the caller keeps the load-order winner's whole file then.
    public static byte[]? MergeMessages(string language, string member, byte[] gameMsbt, IReadOnlyList<Copy> copies, List<LineOverride> overrides)
    {
        var game = MsbtFile.Parse(gameMsbt);
        var gameLines = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var e in game.Entries()) gameLines.TryAdd(e.Label, e.Bytes);
        var changes = new Dictionary<string, List<Change>>(StringComparer.Ordinal);
        var order = new List<string>();
        for (int i = 0; i < copies.Count; i++)
        {
            var c = copies[i];
            var theirs = MsbtFile.Parse(c.Msbt);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in theirs.Entries())
            {
                if (!seen.Add(e.Label)) continue;
                if (gameLines.TryGetValue(e.Label, out var g) && g.AsSpan().SequenceEqual(e.Bytes)) continue;
                bool swap = c.Swap?.Wrote(language, member, e.Label, e.Bytes) ?? false;
                var kind = swap ? TextContributor.DialogueSwap : TextContributor.Mod;
                Offer(e.Label, new Change(Rank(kind, i), new LineOrigin(kind, c.Mod), c.Mod, e.Bytes));
            }
            // a line of the game's the copy doesn't have: taken out by that mod
            foreach (var label in gameLines.Keys)
                if (!seen.Contains(label)) Offer(label, new Change(Rank(TextContributor.Mod, i), new LineOrigin(TextContributor.Mod, c.Mod), c.Mod, null));
        }
        if (changes.Count == 0) return null;
        foreach (var label in order)
        {
            var list = changes[label];
            var win = list.MaxBy(x => x.Rank)!;
            foreach (var lose in list)
                if (!ReferenceEquals(lose, win) && lose.Mod != win.Mod && !Same(lose.Bytes, win.Bytes)
                    && !overrides.Any(o => o.Language == language && o.File == member && o.Label == label && o.Loser == lose.Mod))
                    overrides.Add(new LineOverride(language, member, label, lose.Mod, win.Origin));
            if (win.Bytes == null) game.Delete(label);
            else if (game.Contains(label)) game.Set(label, win.Bytes);
            else game.Add(label, win.Bytes);
        }
        return game.Write();

        void Offer(string label, Change c)
        {
            if (!changes.TryGetValue(label, out var l)) { changes[label] = l = []; order.Add(label); }
            l.Add(c);
        }
        static bool Same(byte[]? a, byte[]? b) => a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);
    }

    // ------------------------------------------------------------------ the merged text, worked out once and kept

    /// One language's text as the next install leaves it from the mods that are on, before the text layer: the
    /// merged archive, the lines one contributor overrides in another, and where each changed line comes from.
    /// Made by <see cref="Merged(Studio, string, IReadOnlyList{ValueTuple{string, string}})"/>, which keeps it while
    /// its inputs stay as they are; the install check, the install and the Talk tab ask for the same one
    /// (review 2026-11-25, candidate 5). Nothing in it may be changed: it is shared.
    public sealed class MergedText
    {
        readonly Dictionary<string, byte[]> _gameMembers;
        readonly Dictionary<string, LineOrigin> _origins;
        byte[]? _packed;

        internal MergedText(string key, string language, string romfsPath, IReadOnlyList<string> mods, byte[] plain, Dictionary<string, byte[]> gameMembers,
                            IReadOnlyList<LineOverride> overrides, IReadOnlyList<string> innerOverrides, Dictionary<string, LineOrigin> origins)
        {
            Key = key; Language = language; RomfsPath = romfsPath; Mods = mods; Plain = plain; _gameMembers = gameMembers;
            Overrides = overrides; InnerOverrides = innerOverrides; _origins = origins;
        }

        /// The inputs' stamps this result was made from (see <see cref="KeyOf"/>).
        public string Key { get; }
        public string Language { get; }
        /// "Mals/USen.Product.110.sarc.zs"
        public string RomfsPath { get; }
        /// The mods that ship the archive, in load order, winner first (none: the text is the game's own).
        public IReadOnlyList<string> Mods { get; }
        /// The archive, unpacked: the game's own when no mod ships it, the one mod's copy when one does, else the
        /// per-line merge (<see cref="MergeArchive"/>). Shared: never change it.
        public byte[] Plain { get; }
        /// The lines one mod's copy overrides in another's (empty unless two or more mods ship the archive).
        public IReadOnlyList<LineOverride> Overrides { get; }
        /// The install check's "inner overrides" of the merge ("EventFlowMsg/X.msbt:Talk_02 (High over Low)").
        public IReadOnlyList<string> InnerOverrides { get; }

        /// How many lines read differently from the game's and have a known contributor.
        public int ChangedLines => _origins.Count;

        /// Where a line's text comes from after the next install: <paramref name="layer"/> (when given and it has
        /// the line) › the dialogue swap › the mod › the game. <see cref="LineOrigin.Game"/> for a line nobody changes.
        public LineOrigin OriginOf(string file, string label, TextLayer? layer = null)
        {
            if (layer?.Find(Language, file, label) != null) return LineOrigin.Layer;
            return _origins.GetValueOrDefault(OriginKey(DialogueStore.FileName(file), label)) ?? LineOrigin.Game;
        }

        /// A store over the merged text (a new one each time: a store is edited), each changed line knowing where it
        /// comes from (<see cref="DialogueLine.Origin"/>). Only the archive's member list is read again, nothing is unpacked.
        public DialogueStore Store() =>
            Mods.Count == 0 ? DialogueStore.FromGame(Language, RomfsPath, Plain, _gameMembers)
            : DialogueStore.FromResolved(Language, RomfsPath, Plain, _gameMembers, (file, label, _) => _origins.GetValueOrDefault(OriginKey(file, label)));

        /// The merged archive packed the way the install writes it (compressed once, then kept with the result).
        public byte[] Packed(Restbl.GameData game)
        {
            lock (_origins) return _packed ??= RomfsPath.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) ? game.Compress(Plain, RomfsPath) : Plain;
        }

        internal static string OriginKey(string file, string label) => file + "\0" + label;
    }

    /// How many merged results are kept (the newest asked for stay): one per language the mods ship and a few to
    /// spare, so an install check over every language doesn't push out the one the Talk tab shows. Each holds
    /// one language's unpacked archive (a few MB; the game's own kept copy when no mod ships the language), its
    /// packed form once the install asked for it, and one entry per changed line.
    public const int MergedKept = 16;

    static readonly List<MergedText> MergedCache = [];
    static readonly Dictionary<string, object> MergeGates = new(StringComparer.Ordinal);

    /// For tests: how many merged results were worked out (not answered from the kept ones), and how many of those
    /// merged two or more mods' archives line by line.
    internal static int Computed, Merges;

    /// Drops the kept results (tests).
    internal static void ForgetMerged() { lock (MergedCache) MergedCache.Clear(); }

    /// What a merged result depends on, without opening a file: the game data and the game dump (its description and
    /// file count, as <see cref="Studio.DumpKey"/>), the archive, and for each mod that ships it, in load order: its
    /// name, the archive file's path, size and time, and the size and time of its swap record. A result is kept
    /// under this key, so any of them changing gives a new one.
    public static string KeyOf(Restbl.GameData game, VanillaStore vanilla, string romfsPath, IReadOnlyList<(string Name, string Root)> mods)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(InstallCache.IdOf(game)).Append('|').Append(vanilla.Description).Append('|').Append(vanilla.Count).Append('|').Append(romfsPath);
        foreach (var (name, root) in mods)
        {
            if (ModdedRomfs.Override(root, romfsPath) is not { } file) continue;
            var fi = new FileInfo(file);
            sb.Append('\n').Append(name).Append('*').Append(fi.FullName).Append('*').Append(fi.Length).Append('*').Append(fi.LastWriteTimeUtc.Ticks).Append('*').Append(SwapTextRecord.StampOf(root));
        }
        return sb.ToString();
    }

    /// One language's merged text from these mods (the ones that are on, in load order, winner first), before the
    /// text layer: kept while its inputs stay as they are (<see cref="KeyOf"/>), so the install check, the install
    /// and the Talk tab share one result. Slow the first time (unpacks each mod's archive once and merges): any thread.
    public static MergedText Merged(Studio studio, string language, IReadOnlyList<(string Name, string Root)> mods)
    {
        var vanilla = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        return Merged(studio.Game, vanilla, DialogueStore.ArchivePath(studio, language), mods);
    }

    /// <see cref="Merged(Studio, string, IReadOnlyList{ValueTuple{string, string}})"/> for a message archive by its
    /// romfs path ("Mals/USen.Product.110.sarc.zs"), with the game data and dump the install has.
    public static MergedText Merged(Restbl.GameData game, VanillaStore vanilla, string romfsPath, IReadOnlyList<(string Name, string Root)> mods)
    {
        string language = DialogueStore.ArchiveLanguage(romfsPath) ?? throw new ArgumentException($"{romfsPath} is not a message archive.");
        string key = KeyOf(game, vanilla, romfsPath, mods);
        if (Kept(key) is { } have) return have;
        object gate;
        lock (MergeGates) { if (!MergeGates.TryGetValue(key, out gate!)) { if (MergeGates.Count > 64) MergeGates.Clear(); MergeGates[key] = gate = new object(); } }
        lock (gate)   // two askers of the same text (the install check, the Talk tab): the second waits for the first's result
        {
            if (Kept(key) is { } made) return made;
            var result = Compute(key, language, game, vanilla, romfsPath, mods);
            // kept only when the inputs are still what the key says (a mod written meanwhile: asked again next time)
            if (KeyOf(game, vanilla, romfsPath, mods) == key)
                lock (MergedCache)
                {
                    MergedCache.RemoveAll(m => m.Key == key);
                    MergedCache.Add(result);
                    while (MergedCache.Count > MergedKept) MergedCache.RemoveAt(0);
                }
            return result;
        }
    }

    static MergedText? Kept(string key)
    {
        lock (MergedCache)
        {
            int i = MergedCache.FindIndex(m => m.Key == key);
            if (i < 0) return null;
            var hit = MergedCache[i];
            MergedCache.RemoveAt(i); MergedCache.Add(hit);
            return hit;
        }
    }

    /// One mod's copy of the archive: its members, and its swap record.
    sealed record Contributor(string Name, Dictionary<string, byte[]> Members, SwapTextRecord Record, byte[] Plain);

    static MergedText Compute(string key, string language, Restbl.GameData game, VanillaStore vanilla, string rel, IReadOnlyList<(string Name, string Root)> mods)
    {
        Interlocked.Increment(ref Computed);
        var (gamePlain, gameMembers) = DialogueStore.GameArchive(game, vanilla, rel);
        var copies = new List<Contributor>();
        foreach (var (name, root) in mods)
            if (DialogueStore.ModArchive(game, root, rel) is { } plain)
                copies.Add(new Contributor(name, GameSarc.Read(plain), SwapTextRecord.Read(root), plain));
        var names = copies.Select(c => c.Name).ToList();
        if (copies.Count == 0) return new MergedText(key, language, rel, names, gamePlain, gameMembers, [], [], []);
        var overrides = new List<LineOverride>();
        var inner = new List<string>();
        byte[] merged;
        Dictionary<string, byte[]> members;
        if (copies.Count == 1) { merged = copies[0].Plain; members = copies[0].Members; }
        else
        {
            Interlocked.Increment(ref Merges);
            members = MergeMembers(language, gameMembers, copies, inner, overrides);
            merged = GameSarc.Write(members, gamePlain);
        }
        return new MergedText(key, language, rel, names, merged, gameMembers, overrides, inner, OriginsOf(language, members, gameMembers, copies));
    }

    static Dictionary<string, byte[]> MergeMembers(string language, Dictionary<string, byte[]> gameMembers, List<Contributor> copies, List<string> innerOverrides, List<LineOverride> lineOverrides)
    {
        var result = new Dictionary<string, byte[]>(gameMembers, StringComparer.Ordinal);
        // who last changed each member, and to what (null: taken out): two mods making the same change don't clash
        var touchedBy = new Dictionary<string, (string Mod, byte[]? Data)>(StringComparer.Ordinal);
        // the copies of each message file the mods change, lowest priority first (null: taken out)
        var messages = new Dictionary<string, List<(int Mod, byte[]? Data)>>(StringComparer.Ordinal);
        for (int i = copies.Count - 1; i >= 0; i--)
        {
            var mine = copies[i].Members;
            foreach (var (name, data) in mine)
            {
                gameMembers.TryGetValue(name, out var v);
                if (v != null && v.AsSpan().SequenceEqual(data)) continue;
                Touch(name, copies[i].Name, data);
                result[name] = data;
                if (v != null && name.EndsWith(".msbt", StringComparison.OrdinalIgnoreCase)) Copied(name, i, data);
            }
            foreach (var name in gameMembers.Keys)
                if (!mine.ContainsKey(name)) { Touch(name, copies[i].Name, null); result.Remove(name); Copied(name, i, null); }
        }
        foreach (var (member, list) in messages)
        {
            // one mod's file, or one taken out: the load order's winner, whole
            if (list.Count < 2 || list.Any(c => c.Data == null) || !result.ContainsKey(member) || !gameMembers.TryGetValue(member, out var gameEntry)) continue;
            var found = new List<LineOverride>();
            byte[]? merged;
            try
            {
                // lowest priority first: the last mod in the load order is the first copy
                var ordered = list.OrderByDescending(c => c.Mod).Select(c => new Copy(copies[c.Mod].Name, c.Data!, copies[c.Mod].Record)).ToList();
                merged = MergeMessages(language, member, gameEntry, ordered, found);
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or OverflowException) { merged = null; }
            if (merged == null) continue;   // the copies differ only outside the text (or one can't be read): the winner's, whole
            result[member] = merged;
            innerOverrides.RemoveAll(s => s.StartsWith(member + " (", StringComparison.Ordinal));
            foreach (var o in found) innerOverrides.Add($"{member}:{o.Label} ({o.Winner.Mod} over {o.Loser})");
            lineOverrides.AddRange(found);
        }
        return result;

        void Touch(string entry, string mod, byte[]? data)
        {
            if (touchedBy.TryGetValue(entry, out var prev) && prev.Mod != mod && !(prev.Data == null ? data == null : data != null && prev.Data.AsSpan().SequenceEqual(data)))
            {
                innerOverrides.RemoveAll(s => s.StartsWith(entry + " (", StringComparison.Ordinal));
                innerOverrides.Add($"{entry} ({mod} over {prev.Mod})");
            }
            touchedBy[entry] = (mod, data);
        }

        void Copied(string member, int mod, byte[]? data)
        {
            if (!messages.TryGetValue(member, out var l)) messages[member] = l = [];
            l.Add((mod, data));
        }
    }

    /// Who supplies each changed line of a merged archive: the dialogue swap of the first mod (load order) whose swap
    /// record says it wrote those bytes, else the one mod, else the first mod whose copy reads so. Worked out once,
    /// with the merge, from the copies the merge already unpacked.
    static Dictionary<string, LineOrigin> OriginsOf(string language, Dictionary<string, byte[]> members, Dictionary<string, byte[]> gameMembers, List<Contributor> copies)
    {
        var res = new Dictionary<string, LineOrigin>(StringComparer.Ordinal);
        var swap = copies.Select(c => new LineOrigin(TextContributor.DialogueSwap, c.Name)).ToArray();
        var own = copies.Select(c => new LineOrigin(TextContributor.Mod, c.Name)).ToArray();
        foreach (var (member, data) in members)
        {
            if (!member.EndsWith(".msbt", StringComparison.OrdinalIgnoreCase)) continue;
            gameMembers.TryGetValue(member, out var gameData);
            if (gameData != null && gameData.AsSpan().SequenceEqual(data)) continue;
            try
            {
                var theirs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                if (gameData != null)
                    try { foreach (var e in MsbtFile.Parse(gameData).Entries()) theirs.TryAdd(e.Label, e.Bytes); }
                    catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) { }
                var files = new MsbtFile?[copies.Count];
                var read = new bool[copies.Count];
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var e in MsbtFile.Parse(data).Entries())
                {
                    if (!seen.Add(e.Label)) continue;
                    if (theirs.TryGetValue(e.Label, out var was) && was.AsSpan().SequenceEqual(e.Bytes)) continue;
                    LineOrigin? origin = null;
                    for (int i = 0; i < copies.Count && origin == null; i++)
                        if (copies[i].Record.Wrote(language, member, e.Label, e.Bytes)) origin = swap[i];
                    if (origin == null && copies.Count == 1) origin = own[0];
                    for (int i = 0; i < copies.Count && origin == null; i++)
                    {
                        if (!read[i])
                        {
                            read[i] = true;
                            try { if (copies[i].Members.TryGetValue(member, out var theirCopy)) files[i] = MsbtFile.Parse(theirCopy); }
                            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) { }
                        }
                        if (files[i]?.Get(e.Label) is { } b && b.AsSpan().SequenceEqual(e.Bytes)) origin = own[i];
                    }
                    if (origin != null) res[MergedText.OriginKey(member, e.Label)] = origin;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) { }
        }
        return res;
    }

    // ------------------------------------------------------------------ what the game will show

    /// One language's text as the next install leaves it, before the text layer: a store over the resolved
    /// archive (each changed line knows where it comes from, <see cref="DialogueLine.Origin"/>), the mods that
    /// contribute (load order, winner first), and the lines one of them overrides.
    public sealed record Resolved(DialogueStore Store, IReadOnlyList<string> Mods, IReadOnlyList<LineOverride> Overrides);

    /// One language's text as the next install leaves it from these mods (the ones that are on, in load order,
    /// winner first), before the text layer: the game's when none has the language's archive, the one mod's copy
    /// when one has, else the per-line merge the install makes (<see cref="MergeMessages"/>). A new store over the
    /// kept merged result (<see cref="Merged(Studio, string, IReadOnlyList{ValueTuple{string, string}})"/>): slow only
    /// the first time for a state of the mods. Any thread.
    public static Resolved Resolve(Studio studio, string language, IReadOnlyList<(string Name, string Root)> mods)
    {
        var merged = Merged(studio, language, mods);
        return new Resolved(merged.Store(), merged.Mods, merged.Overrides);
    }

    /// "What will this line say in game?": the line's bytes after the next install (the text layer, then the mods
    /// that are on, then the game), and who supplies them. Null bytes: no contributor and not the game has the line.
    public static (byte[]? Bytes, LineOrigin Origin) Line(Studio studio, string language, string file, string label, IReadOnlyList<(string Name, string Root)> mods, TextLayer? layer)
    {
        if (layer?.Find(language, file, label) is { } mine) return (mine.Data, LineOrigin.Layer);
        var merged = Merged(studio, language, mods);
        var line = merged.Store().Find(file, label);
        return line == null ? (null, LineOrigin.Game) : (line.Bytes, merged.OriginOf(file, label));
    }

    // ------------------------------------------------------------------ one writer per archive

    static readonly Dictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);

    /// Holds a mod's copy of a message archive for a read-modify-write (the swap's text pass, a name plate, a write
    /// from the Talk tab), so two writers on different threads never write back each other's stale copy (DLG-B3).
    /// Dispose to let go. On the same thread it can be taken again.
    public static IDisposable Hold(string modRoot, string romfsPath)
    {
        object gate;
        string key = PathKey(modRoot) + "|" + romfsPath;
        lock (Locks) { if (!Locks.TryGetValue(key, out gate!)) Locks[key] = gate = new object(); }
        Monitor.Enter(gate);
        return new Held(gate);
    }

    static string PathKey(string root) { try { return Path.GetFullPath(root).TrimEnd('\\', '/'); } catch (Exception) { return root; } }

    sealed class Held(object gate) : IDisposable
    {
        int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) Monitor.Exit(gate); }
    }

    // ------------------------------------------------------------------ the install check's lines

    /// One line per mod whose lines are overridden, for the install check: "Game text: 2 lines of Ranch Rewrite are
    /// overridden by the dialogue swap in Malon swap (USen, EUen): Npc_Kokiri_Saria_Child:Talk_22, …".
    public static List<string> Describe(IEnumerable<LineOverride> overrides)
    {
        var res = new List<string>();
        foreach (var byLoser in overrides.GroupBy(o => o.Loser, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var refs = byLoser.Select(o => o.Reference).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var langs = byLoser.Select(o => o.Language).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var winners = byLoser.GroupBy(o => o.Winner.Who, StringComparer.Ordinal)
                .Select(g => (Who: g.Key, Kind: g.First().Winner.Kind, Lines: g.Select(o => o.Reference).Distinct(StringComparer.Ordinal).Count()))
                .OrderByDescending(w => w.Kind).ThenBy(w => w.Who, StringComparer.Ordinal).ToList();
            string Who((string Who, TextContributor Kind, int Lines) w) => w.Kind == TextContributor.Mod ? $"{w.Who} (higher in the load order)" : w.Who;
            string by = winners.Count == 1 ? "by " + Who(winners[0]) : string.Join(", ", winners.Select(w => $"{w.Lines} by {Who(w)}"));
            int n = refs.Count;
            res.Add($"Game text: {n} line{(n == 1 ? "" : "s")} of {byLoser.Key} {(n == 1 ? "is" : "are")} overridden {by} ({string.Join(", ", langs)}): " +
                    string.Join(", ", refs.Take(4)) + (n > 4 ? $", … ({n - 4} more)" : "") + ". Your text layer (Schedules › Lines, Save) can set any of them your way.");
        }
        return res;
    }
}
