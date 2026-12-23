using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OotModStudio.Catalog;
using OotModStudio.Containers;
using OotModStudio.Dialogue;
using OotModStudio.Mods;
using OotModStudio.Restbl;
using OotModStudio.Workspace;
using SarcSharp;

namespace OotModStudio.Import.Swap;

/// "Restore the game's model" (Characters › Swap model, 1.5.4): takes out of one mod exactly what a model swap (or a
/// 3D import) wrote for a character, and nothing another swap or import in that mod still needs.
///
/// What a swap wrote is known from its record, never guessed from file names:
///  * a swap made in the app keeps one in &lt;mod&gt;/.model-swaps.json (<see cref="Record"/>, called after the swap with
///    the write session's files): every file it wrote with a copy of what the mod had there before (none: it wasn't
///    there), the files its plan needs, and the side files beside romfs it changed (.equipment-offsets.json,
///    .hair-over-equipment.json, .dialogue-swap.json, .animation-swaps.json, .imports.json, the voice files);
///  * a 3D import keeps its files in the build record (.imports.json, <see cref="BuildRecords"/>).
/// A mod with no record for the change (made by hand, imported from a zip, swapped before 1.5.4) is refused: the
/// files that change the model are listed (<see cref="ModelChange.Files"/>) and nothing is removed.
///
/// A file the swap wrote goes back to what the mod had before it (or is taken out when the mod had none), when it is
/// still as the swap left it. When something changed it later: a file only the swap had (its model, its renamed
/// animation sets) goes anyway; a pack or text archive gets back only the members (and text lines) the swap changed
/// and nothing else changed since; anything else is left and said. A file another recorded swap's plan or an import
/// needs is left. The copies of what was there before, and every file the restore replaces, go to the mod's
/// backups (&lt;mod&gt;/.backups), and <see cref="Undo"/> puts the swapped state back.
public static class SwapRestore
{
    public const string RecordName = ".model-swaps.json";
    /// Under &lt;mod&gt;/.backups: the copies the record keeps (one folder per swap, one per restore).
    public const string StoreFolder = "model-swaps";

    /// The side files beside romfs a swap (and what follows it: the voice, the text pass) can change.
    public static readonly IReadOnlyList<string> SideFiles =
    [
        EquipmentOffsets.FileName, HairFitStore.FileName, SwapTextRecord.FileName, Anim.ClipSwap.RecordName,
        ".imports.json", Sound.VoiceApplied.FileName, Sound.VoiceChoices.FileName, ".audio-choices.json",
        Fit.ImportAdjust.FileName,   // a player swap's clip fix keeps its steps there
    ];

    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // ================================================================== the record

    /// &lt;mod&gt;/.model-swaps.json.
    public sealed class SwapRecord
    {
        public int Format { get; set; } = 1;
        public List<RecordedSwap> Swaps { get; set; } = [];
    }

    /// One swap run as written into the mod (a swap made again onto the same character is folded into the first one's
    /// entry, so a restore goes back to before both).
    public sealed class RecordedSwap
    {
        public string Id { get; set; } = "";
        /// The actor whose model is shown (Npc_Zora_Ruto_Adult_001).
        public string Source { get; set; } = "";
        /// Its name as the app showed it ("Ruto (adult)"), when the caller gave one.
        public string? SourceName { get; set; }
        /// The actors that changed model, and their own models (romfs paths).
        public List<string> Targets { get; set; } = [];
        public List<string> TargetModels { get; set; } = [];
        /// The swap's own names (its plans' Fmdb: Swap_&lt;actor&gt;, Player_&lt;Name&gt;_&lt;Kind&gt;): the side files key entries by them.
        public List<string> Keys { get; set; } = [];
        public DateTime When { get; set; }
        /// Every file the swap's plans make (written, or already as they would be): a file another swap needs.
        public List<string> Needs { get; set; } = [];
        /// romfs path -> the file as it was before the swap and as the swap left it.
        public Dictionary<string, RecordedFile> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// side file name -> the same.
        public Dictionary<string, RecordedFile> Sides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class RecordedFile
    {
        /// The copy of what the mod had before the swap (a path under .backups/model-swaps); null: it had none.
        public string? Before { get; set; }
        /// SHA-256 of the file as the swap left it; null: the swap left none.
        public string? After { get; set; }
        /// A copy of the file as the swap left it, for packs, text archives and side files (what a later change is
        /// told apart from).
        public string? AfterCopy { get; set; }
    }

    public static string RecordPath(string modRoot) => Path.Combine(modRoot, RecordName);

    /// The record as <see cref="LibraryFile"/> reads it: Missing, Found or Unreadable.
    static LibraryRead<SwapRecord> ReadRecord(string modRoot) => LibraryFile.Read(RecordPath(modRoot), text =>
    {
        var r = JsonSerializer.Deserialize<SwapRecord>(text, Json) ?? new SwapRecord();
        foreach (var s in r.Swaps)
        {
            s.Files = new Dictionary<string, RecordedFile>(s.Files ?? [], StringComparer.OrdinalIgnoreCase);
            s.Sides = new Dictionary<string, RecordedFile>(s.Sides ?? [], StringComparer.OrdinalIgnoreCase);
        }
        return r;
    });

    /// The mod's record, for showing (empty when it has none or it can't be read). What changes the mod asks <see cref="Known"/>.
    public static SwapRecord Load(string modRoot) => ReadRecord(modRoot).ValueOr(new SwapRecord());

    /// The record for a change to the mod: one that can't be read isn't an empty one, so it stops the change.
    static SwapRecord Known(string modRoot) => ReadRecord(modRoot) is { Unreadable: true } r ? throw new LibraryFileUnreadableException(r) : Load(modRoot);

    /// The same for the build record.
    static Dictionary<string, BuildEntry> KnownBuilds(string modRoot) =>
        BuildRecords.Read(Path.Combine(modRoot, ".imports.json")) is { Unreadable: true } r ? throw new LibraryFileUnreadableException(r) : BuildRecords.ForMod(modRoot);

    static byte[] Serialize(SwapRecord r) => JsonSerializer.SerializeToUtf8Bytes(r, Json);

    /// The side files as they were before a swap (<see cref="Begin"/>).
    public sealed class RestorePoint
    {
        internal RestorePoint(string modRoot, Dictionary<string, byte[]?> sides) { ModRoot = modRoot; Sides = sides; }
        public string ModRoot { get; }
        internal IReadOnlyDictionary<string, byte[]?> Sides { get; }
    }

    /// Runs a swap as one write to the mod and notes it for "Restore the game's model".
    /// <param name="swap">does the swap; Plans null when it was cancelled (what was written stays, nothing is noted)</param>
    /// <param name="problem">why it couldn't be noted; the swap itself is done</param>
    internal static T Run<T>(Studio studio, ModTarget into, string what, string source, Func<(T Result, List<SwapPlan>? Plans)> swap, out string? problem)
    {
        problem = null;
        using var writing = ModWrites.Open(studio, into, what);
        var point = Begin(into);   // what the mod held before
        var (res, plans) = swap();
        writing.Commit();
        if (plans != null) Record(into, point, plans, writing.Written, source, out problem);
        return res;
    }

    /// Taken just before a swap writes into <paramref name="mod"/>: the side files as they are (the romfs files'
    /// earlier copies come from the writes' own backups).
    public static RestorePoint Begin(ModTarget mod) =>
        new(mod.Root, SideFiles.ToDictionary(n => n, n => ReadOrNull(Path.Combine(mod.Root, n)), StringComparer.OrdinalIgnoreCase));

    /// Records a swap just written into <paramref name="mod"/>: <paramref name="plans"/> (one per target of the run),
    /// <paramref name="written"/> the writes it made (the write session's <see cref="ModWriteSession.Written"/>, which
    /// also holds the voice and text writes that followed), <paramref name="before"/> taken by <see cref="Begin"/>.
    /// Never throws for an unwritable record: returns null and says why in <paramref name="problem"/>.
    public static RecordedSwap? Record(ModTarget mod, RestorePoint before, IReadOnlyList<SwapPlan> plans, IEnumerable<ModWrite> written, string? sourceName, out string? problem)
    {
        problem = null;
        if (plans.Count == 0) return null;
        try
        {
            string root = mod.Root, id = NewId();
            var entry = new RecordedSwap
            {
                Id = id, Source = plans[0].SourceActor, SourceName = sourceName, When = DateTime.Now,
                Targets = plans.Select(p => p.TargetActor).Distinct(StringComparer.Ordinal).ToList(),
                TargetModels = plans.Select(p => p.TargetModel).Distinct(Paths).ToList(),
                Keys = plans.Select(p => p.Fmdb).Distinct(StringComparer.Ordinal).ToList(),
                Needs = plans.SelectMany(p => p.Files.Select(f => Norm(f.RomfsPath))).Distinct(Paths).OrderBy(x => x, StringComparer.Ordinal).ToList(),
            };
            foreach (var w in written)
            {
                if (!SameRoot(w.Mod.Root, root)) continue;
                string rel = Norm(w.RomfsPath);
                if (entry.Files.ContainsKey(rel)) continue;   // the first write's backup is what the mod had before the swap
                var f = new RecordedFile();
                if (w.Backup != null && File.Exists(w.Backup)) f.Before = Keep(root, id, "before/" + rel, File.ReadAllBytes(w.Backup));
                entry.Files[rel] = f;
            }
            foreach (var (rel, f) in entry.Files)
            {
                var now = ReadOrNull(mod.FileFor(rel));
                f.After = Sha(now);
                if (now != null && Mergeable(rel)) f.AfterCopy = Keep(root, id, "after/" + rel, now);
            }
            foreach (var name in SideFiles)
            {
                var was = before.Sides.GetValueOrDefault(name);
                var now = ReadOrNull(Path.Combine(root, name));
                if (Same(was, now)) continue;
                entry.Sides[name] = new RecordedFile
                {
                    Before = was == null ? null : Keep(root, id, "sides-before/" + name, was),
                    After = Sha(now),
                    AfterCopy = now == null ? null : Keep(root, id, "sides-after/" + name, now),
                };
            }
            var rec = Known(root);
            // the same character swapped again: one entry, whose "before" is from the first swap
            foreach (var old in rec.Swaps.Where(o => o.Targets.Intersect(entry.Targets, StringComparer.Ordinal).Any()).ToList())
            {
                foreach (var (rel, of) in old.Files)
                    if (entry.Files.TryGetValue(rel, out var nf)) nf.Before = of.Before; else entry.Files[rel] = of;
                foreach (var (name, of) in old.Sides)
                    if (entry.Sides.TryGetValue(name, out var nf)) nf.Before = of.Before; else entry.Sides[name] = of;
                entry.Targets = entry.Targets.Union(old.Targets, StringComparer.Ordinal).ToList();
                entry.TargetModels = entry.TargetModels.Union(old.TargetModels, Paths).ToList();
                entry.Keys = entry.Keys.Union(old.Keys, StringComparer.Ordinal).ToList();
                rec.Swaps.Remove(old);
            }
            rec.Swaps.Add(entry);
            WriteWhole(RecordPath(root), Serialize(rec));
            return entry;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"The swap is written, but its record for “Restore the game's model” couldn't be kept ({e.Message}).";
            return null;
        }
    }

    // ================================================================== what changes a character's model

    /// The character on the Characters list: its id (Player_Child / Player_Adult, else its model), the actors that
    /// show its model, and its model files.
    public sealed record Target(string Id, IReadOnlyList<string> Actors, IReadOnlyList<string> Models);

    public static Target TargetOf(ActorIndex? index, string id, IEnumerable<string> modelPaths)
    {
        var models = modelPaths.Where(p => p.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase)).Distinct(Paths).ToList();
        if (models.Count == 0 && id.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase)) models.Add(id);
        List<string> actors = ModelSwap.IsPlayer(id) ? [id]
            : models.SelectMany(m => index?.ActorsUsingModel(m) ?? []).Where(a => !ModelSwap.IsPlayer(a)).Distinct(StringComparer.Ordinal).ToList();
        return new Target(id, actors, models);
    }

    public enum ChangeKind
    {
        /// A swap made in the app, with its record.
        Swap,
        /// A 3D import, with its build record.
        Import,
        /// The mod changes the model but keeps no record of how: nothing is taken out by guesswork.
        Unrecorded,
    }

    /// How <see cref="Mod"/> changes the character's model.
    /// <param name="Files">the files that change it (for a refusal, the list the user decides from)</param>
    public sealed record ModelChange(ModTarget Mod, ChangeKind Kind, string? SourceActor, string? SourceName, string? FromFile,
                                     IReadOnlyList<string> Files, RecordedSwap? Entry, string? ImportKey);

    static RecordedSwap? EntryFor(SwapRecord rec, Target t) =>
        rec.Swaps.LastOrDefault(e => e.Targets.Contains(t.Id, StringComparer.Ordinal) || e.Targets.Intersect(t.Actors, StringComparer.Ordinal).Any()
                                     || (!ModelSwap.IsPlayer(t.Id) && e.TargetModels.Intersect(t.Models, Paths).Any()));

    /// How <paramref name="mod"/> changes the character's model; null when it leaves it as the game has it. With no
    /// <paramref name="studio"/> (no game dump) only the records and the mod's copies of the character's model files
    /// are looked at (a pack pointing at another model needs the game's pack to be told).
    public static ModelChange? Find(Studio? studio, ModTarget mod, Target t)
    {
        if (EntryFor(Load(mod.Root), t) is { } e)
            return new ModelChange(mod, ChangeKind.Swap, e.Source, e.SourceName, null, e.Files.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList(), e, null);
        var builds = BuildRecords.ForMod(mod.Root);
        foreach (var m in t.Models)
            if (builds.TryGetValue(m, out var b) && b.Files.Count > 0)
                return new ModelChange(mod, ChangeKind.Import, null, null, b.Build?.Source, [.. b.Files], null, m);
        var files = UnrecordedFiles(studio, mod, t);
        if (files.Count == 0) return null;
        return new ModelChange(mod, ChangeKind.Unrecorded, studio != null ? UnrecordedSource(studio, mod, t) : null, null, null, files, null, null);
    }

    /// The files of a mod with no record that change the character's model: its copies of the character's model
    /// files, and each pack of the character that points at another model, with that model when the mod has it.
    static List<string> UnrecordedFiles(Studio? studio, ModTarget mod, Target t)
    {
        var res = new List<string>();
        foreach (var m in t.Models) if (File.Exists(mod.FileFor(m))) res.Add(m);
        if (studio?.Vanilla != null)
            foreach (var a in t.Actors)
            {
                string pack = ResourcePaths.ActorPack(a);
                if (!File.Exists(mod.FileFor(pack))) continue;
                ModModels.ShownModel? s;
                try { s = ModModels.Shown(studio, a, mod.Root); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { s = null; }
                if (s is not { Redirected: true }) continue;
                res.Add(pack);
                if (File.Exists(mod.FileFor(s.ModelPath))) res.Add(s.ModelPath);
            }
        return res.Distinct(Paths).OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    static string? UnrecordedSource(Studio studio, ModTarget mod, Target t)
    {
        try
        {
            foreach (var a in t.Actors)
            {
                if (ModelSwap.IsPlayer(a))
                {
                    if (SwapFacts.Player(studio, mod.Root, a) is { } p) return SwapFacts.SourceOf(studio, p);
                }
                else if (SwapFacts.Character(studio, mod.Root, a) is { } project)
                    return SwapFacts.CharacterOf(ActorIndex.For(studio), project, null, project.Contains("Adult", StringComparison.Ordinal));
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException) { }
        return null;
    }

    // ================================================================== the plan of a restore

    public enum StepKind
    {
        /// Taken out of the mod (it had none before): the game's own copy, or none, is used again.
        TakeOut,
        /// Put back as the mod had it before the swap.
        PutBack,
        /// Only what the swap changed in it is put back (something else changed it since).
        Merge,
        /// Left as it is (<see cref="Step.Why"/>).
        Leave,
    }

    public sealed record Step(string Path, StepKind Kind, string? Why = null)
    {
        /// What the file gets (PutBack: as on disk; Merge: unpacked); null for TakeOut and Leave.
        internal byte[]? Bytes { get; init; }
    }

    /// What a restore will do, worked out before it is asked for (the confirmation says it).
    public sealed class RestorePlan
    {
        public required ModelChange Change { get; init; }
        public List<Step> Files { get; } = [];
        /// The side files beside romfs and the record itself: Bytes the new content, null = taken away.
        public List<Step> Sides { get; } = [];
        /// Lines the merge couldn't put back (changed both by the swap and since).
        public List<string> Conflicts { get; } = [];
        /// The swap's (or import's) own names: the kept sizes and positions are under them.
        internal List<string> Names { get; } = [];
        /// A mod with no record of the change: nothing is done (<see cref="ModelChange.Files"/> lists what changes it).
        public bool Refused => Change.Kind == ChangeKind.Unrecorded;
        public IEnumerable<Step> Changing => Files.Where(f => f.Kind != StepKind.Leave);
        public IEnumerable<Step> Left => Files.Where(f => f.Kind == StepKind.Leave);
    }

    /// Works out the restore of <paramref name="change"/> (reads only).
    public static RestorePlan Plan(Studio? studio, ModelChange change)
    {
        var plan = new RestorePlan { Change = change };
        var mod = change.Mod;
        switch (change.Kind)
        {
            case ChangeKind.Swap: PlanSwap(studio, plan, mod, change.Entry!); break;
            case ChangeKind.Import: PlanImport(plan, mod, change.ImportKey!); break;
        }
        return plan;
    }

    static void PlanSwap(Studio? studio, RestorePlan plan, ModTarget mod, RecordedSwap e)
    {
        string root = mod.Root;
        plan.Names.AddRange(e.Keys);
        var rec = Known(root);
        var others = rec.Swaps.Where(o => o.Id != e.Id).ToList();
        var needed = new Dictionary<string, string>(Paths);
        var neededBy = new Dictionary<string, RecordedSwap>(Paths);
        foreach (var o in others) foreach (var n in o.Needs) if (needed.TryAdd(n, Words(o))) neededBy[n] = o;
        // the build record's entries, but not the ones this swap made (its voice: "voice:<target>")
        var mine = KeysChanged(root, e, ".imports.json");
        var builds = new Dictionary<string, string>(Paths);
        foreach (var (key, b) in KnownBuilds(root))
            if (!mine.Contains(key)) foreach (var f in b.Files) builds.TryAdd(f, key.StartsWith("voice:", StringComparison.Ordinal) ? "a voice swap" : "a 3D import");
        var removed = new HashSet<string>(Paths);
        var handedOver = new List<(string Rel, RecordedFile File, RecordedSwap To)>();
        foreach (var (rel, f) in e.Files.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var cur = ReadOrNull(mod.FileFor(rel));
            if (needed.TryGetValue(rel, out var who))
            {
                plan.Files.Add(new Step(rel, StepKind.Leave, $"still used by {who}"));
                // the swap that needs it takes this one's record of it over: its own restore takes the file out later
                if (neededBy.TryGetValue(rel, out var to)) handedOver.Add((rel, f, to));
                continue;
            }
            byte[]? before = f.Before == null ? null : ReadStore(root, f.Before);
            // a build's file: the swap wrote over it, so the build's own goes back (left when the swap changed nothing in
            // it, when it is the build's own of after the swap, or when only the build has it)
            if (builds.TryGetValue(rel, out var build) && (f.Before == null || Sha(before) == f.After || Sha(cur) != f.After && !Mergeable(rel)))
            {
                plan.Files.Add(new Step(rel, StepKind.Leave, $"still used by {build}"));
                continue;
            }
            if (f.Before != null && before == null) { plan.Files.Add(new Step(rel, StepKind.Leave, "its copy from before the swap isn't in the mod's backups any more")); continue; }
            if (Sha(cur) == f.After)
            {
                if (before == null) { if (cur != null) { plan.Files.Add(new Step(rel, StepKind.TakeOut)); removed.Add(rel); } }
                else plan.Files.Add(new Step(rel, StepKind.PutBack) { Bytes = before });
                continue;
            }
            // changed since the swap
            bool gameHas = studio?.Vanilla?.Exists(rel) ?? false;
            if (cur == null) { plan.Files.Add(new Step(rel, StepKind.Leave, "taken out of the mod since the swap")); continue; }
            if (before == null && !gameHas && !Mergeable(rel))
            {
                plan.Files.Add(new Step(rel, StepKind.TakeOut, "changed since the swap, but only the swap uses it")); removed.Add(rel);
                continue;
            }
            if (Mergeable(rel) && f.AfterCopy != null && ReadStore(root, f.AfterCopy) is { } after)
            {
                try
                {
                    byte[]? basePlain = before != null ? Plain(studio, before, rel) : studio?.Vanilla?.Read(rel) is { } g ? Plain(studio, g, rel) : null;
                    var conflicts = new List<string>();
                    var merged = MergeSarc(basePlain, Plain(studio, after, rel), Plain(studio, cur, rel), conflicts);
                    foreach (var c in conflicts) plan.Conflicts.Add($"{rel}: {c} was changed after the swap too, so it was left as it is");
                    if (basePlain != null && merged.AsSpan().SequenceEqual(basePlain))
                    {
                        if (before != null) plan.Files.Add(new Step(rel, StepKind.PutBack) { Bytes = before });
                        else { plan.Files.Add(new Step(rel, StepKind.TakeOut)); removed.Add(rel); }
                    }
                    else plan.Files.Add(new Step(rel, StepKind.Merge, "changed since the swap: only what the swap changed in it goes back") { Bytes = merged });
                    continue;
                }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException)
                {
                    plan.Files.Add(new Step(rel, StepKind.Leave, $"changed since the swap, and couldn't be read to put back only the swap's part ({ex.Message})"));
                    continue;
                }
            }
            plan.Files.Add(new Step(rel, StepKind.Leave, "changed since the swap: left as it is"));
        }
        // the side files: as before the swap when they are still as it left them, else only its entries
        var prune = new HashSet<string>(removed.Concat(e.Keys), Paths);
        foreach (var name in SideFiles)
        {
            string file = Path.Combine(root, name);
            var cur = ReadOrNull(file);
            byte[]? next;
            if (e.Sides.TryGetValue(name, out var f))
            {
                byte[]? before = f.Before == null ? null : ReadStore(root, f.Before);
                if (Sha(cur) == f.After) next = before;
                else
                {
                    var after = f.AfterCopy == null ? null : ReadStore(root, f.AfterCopy);
                    next = MergeJson(before, after, cur, prune, name, plan.Conflicts);
                }
            }
            else next = cur == null ? null : MergeJson(null, null, cur, prune, name, plan.Conflicts);   // only the entries for what goes
            if (!Same(cur, next)) plan.Sides.Add(new Step(name, next == null ? StepKind.TakeOut : StepKind.PutBack) { Bytes = next });
        }
        // the record without this swap; what it leaves for another swap is that swap's now, with what the mod had
        // before both
        rec.Swaps.RemoveAll(o => o.Id == e.Id);
        // a later swap that also wrote a file this one changed (the text archives: each swap's name line) counted
        // this swap's changes as its "before": with them gone, its "before" is this one's
        var restored = plan.Files.Where(x => x.Kind != StepKind.Leave).Select(x => x.Path).ToHashSet(Paths);
        foreach (var o in rec.Swaps.Where(o => o.When > e.When))
        {
            foreach (var (rel, of) in o.Files) if (restored.Contains(rel) && e.Files.TryGetValue(rel, out var mine2)) of.Before = mine2.Before;
            foreach (var (name, of) in o.Sides) if (plan.Sides.Any(x => x.Path == name) && e.Sides.TryGetValue(name, out var mine2)) of.Before = mine2.Before;
        }
        foreach (var (rel, f, to) in handedOver)
        {
            var o = rec.Swaps.First(x => x.Id == to.Id);
            if (o.Files.TryGetValue(rel, out var of)) of.Before = f.Before;
            else o.Files[rel] = new RecordedFile { Before = f.Before, After = f.After, AfterCopy = f.AfterCopy };
        }
        plan.Sides.Add(new Step(RecordName, rec.Swaps.Count == 0 ? StepKind.TakeOut : StepKind.PutBack) { Bytes = rec.Swaps.Count == 0 ? null : Serialize(rec) });
    }

    static void PlanImport(RestorePlan plan, ModTarget mod, string key)
    {
        var builds = KnownBuilds(mod.Root);
        if (!builds.TryGetValue(key, out var b)) return;
        if (Path.GetFileName(key).Split('.')[0] is var who0 && ModelSwap.IsPlayer(who0)) plan.Names.Add(ModelSwap.ImportFmdb(who0));
        var claimed = new Dictionary<string, string>(Paths);
        foreach (var (k, o) in builds) if (k != key) foreach (var f in o.Files) claimed.TryAdd(f, k.StartsWith("voice:", StringComparison.Ordinal) ? "a voice swap" : "another 3D import");
        foreach (var o in Known(mod.Root).Swaps) foreach (var n in o.Needs) claimed.TryAdd(n, Words(o));
        foreach (var rel in b.Files.Distinct(Paths).OrderBy(x => x, StringComparer.Ordinal))
        {
            if (claimed.TryGetValue(rel, out var who)) plan.Files.Add(new Step(rel, StepKind.Leave, $"still used by {who}"));
            else if (File.Exists(mod.FileFor(rel))) plan.Files.Add(new Step(rel, StepKind.TakeOut));
        }
        builds.Remove(key);
        string tmp = Path.Combine(Path.GetTempPath(), Workspace.AppPaths.Profile, "restore-" + Guid.NewGuid().ToString("N") + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
        try { BuildRecords.Save(tmp, builds); plan.Sides.Add(new Step(".imports.json", StepKind.PutBack) { Bytes = File.ReadAllBytes(tmp) }); }
        finally { try { File.Delete(tmp); } catch (IOException) { } }
        // what the other side files keep for the import (its equipment's places and sizes, its hair, its clips) goes with it
        var prune = new HashSet<string>(plan.Files.Where(f => f.Kind == StepKind.TakeOut).Select(f => f.Path).Concat(plan.Names), Paths);
        foreach (var name in SideFiles.Where(n => n != ".imports.json"))
        {
            var cur = ReadOrNull(Path.Combine(mod.Root, name));
            var next = cur == null ? null : MergeJson(null, null, cur, prune, name, plan.Conflicts);
            if (!Same(cur, next)) plan.Sides.Add(new Step(name, next == null ? StepKind.TakeOut : StepKind.PutBack) { Bytes = next });
        }
    }

    /// The top-level keys of a side file the swap changed (its copies from before and after).
    static HashSet<string> KeysChanged(string root, RecordedSwap e, string side)
    {
        var res = new HashSet<string>(StringComparer.Ordinal);
        if (!e.Sides.TryGetValue(side, out var f)) return res;
        try
        {
            var b = Parse(f.Before == null ? null : ReadStore(root, f.Before)) as JsonObject;
            var a = Parse(f.AfterCopy == null ? null : ReadStore(root, f.AfterCopy)) as JsonObject;
            foreach (var k in (b?.Select(kv => kv.Key) ?? []).Union(a?.Select(kv => kv.Key) ?? []))
                if (!Eq(b?[k], a?[k]) || (b?.ContainsKey(k) == true) != (a?.ContainsKey(k) == true)) res.Add(k);
        }
        catch (JsonException) { }
        return res;
    }

    static string Words(RecordedSwap o) => $"the swap onto {string.Join(", ", o.Targets)}";

    // ================================================================== doing it, and Undo

    /// What a restore did: enough for <see cref="Undo"/>.
    public sealed class RestoreDone
    {
        internal RestoreDone(ModTarget mod) { Mod = mod; }
        public ModTarget Mod { get; }
        /// The romfs writes, in order (each with the backup of what it replaced).
        public List<ModWrite> Writes { get; } = [];
        /// Side files (and the record) as they were before the restore (null: none).
        internal Dictionary<string, byte[]?> SidesBefore { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// What the restore left in each file it touched (SHA-256; null: none): Undo checks nothing changed since.
        internal Dictionary<string, string?> Left { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Count => Writes.Count;
    }

    /// Carries out <paramref name="plan"/> through <paramref name="session"/> (a session for the plan's mod).
    /// Throws when the plan is refused.
    public static RestoreDone Restore(ModWriteSession session, RestorePlan plan)
    {
        if (plan.Refused) throw new InvalidOperationException("This mod keeps no record of how it changes the model, so nothing is taken out by guesswork.");
        var mod = plan.Change.Mod;
        var done = new RestoreDone(mod);
        string stamp = NewId();
        // the equipment sizes' copies and pack changes first: what the change itself wrote goes over them
        if (session.Studio is { Vanilla: not null } studio) done.Writes.AddRange(EquipmentOffsets.TakeOutSizes(studio, mod, plan.Names));
        foreach (var s in plan.Sides)
        {
            string file = Path.Combine(mod.Root, s.Path);
            var cur = ReadOrNull(file);
            done.SidesBefore[s.Path] = cur;
            if (cur != null) Keep(mod.Root, "restore-" + stamp, "sides/" + s.Path, cur);   // the mod's backup of it
        }
        foreach (var s in plan.Files)
        {
            ModWrite? w = s.Kind switch
            {
                StepKind.TakeOut => session.Remove(s.Path),
                StepKind.PutBack => session.WriteRaw(s.Path, s.Bytes!),
                StepKind.Merge => session.Studio != null ? session.Write(s.Path, s.Bytes!) : session.WriteRaw(s.Path, s.Bytes!),
                _ => null,
            };
            if (w == null) continue;
            done.Writes.Add(w);
            done.Left["romfs/" + s.Path] = Sha(ReadOrNull(w.File));
        }
        foreach (var s in plan.Sides)
        {
            string file = Path.Combine(mod.Root, s.Path);
            if (s.Bytes == null) { if (File.Exists(file)) File.Delete(file); }
            else WriteWhole(file, s.Bytes);
            done.Left[s.Path] = Sha(s.Bytes);
        }
        return done;
    }

    /// Puts back what <paramref name="done"/> changed (the swapped state), through <paramref name="session"/>.
    /// Returns null when done; else why not (a file changed since the restore), and nothing is changed.
    public static string? Undo(ModWriteSession session, RestoreDone done)
    {
        var mod = done.Mod;
        foreach (var (key, sha) in done.Left)
        {
            string file = key.StartsWith("romfs/", StringComparison.Ordinal) ? mod.FileFor(key["romfs/".Length..]) : Path.Combine(mod.Root, key);
            if (Sha(ReadOrNull(file)) != sha) return $"{Path.GetFileName(file)} changed after the restore, so the swap wasn't put back over it.";
        }
        for (int i = done.Writes.Count - 1; i >= 0; i--) session.Undo(done.Writes[i]);
        foreach (var (name, bytes) in done.SidesBefore)
        {
            string file = Path.Combine(mod.Root, name);
            if (bytes == null) { if (File.Exists(file)) File.Delete(file); }
            else WriteWhole(file, bytes);
        }
        return null;
    }

    // ================================================================== merging what changed since

    /// Packs and text archives: what the swap changed in them can be put back member by member.
    static bool Mergeable(string rel) =>
        rel.EndsWith(".pack.zs", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".sarc.zs", StringComparison.OrdinalIgnoreCase)
        || rel.EndsWith(".pack", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".sarc", StringComparison.OrdinalIgnoreCase);

    static byte[] Plain(Studio? studio, byte[] raw, string rel) =>
        !GameData.IsZstd(raw) ? raw : studio != null ? studio.Game.Decompress(raw, rel) : throw new InvalidOperationException("unpacking it needs the game dump");

    /// <paramref name="cur"/> with each member the swap changed (<paramref name="basePlain"/> → <paramref name="ours"/>)
    /// put back, when nothing changed that member since; a text archive's member line by line.
    internal static byte[] MergeSarc(byte[]? basePlain, byte[] ours, byte[] cur, List<string> conflicts)
    {
        var b = basePlain != null ? GameSarc.Read(basePlain) : new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var o = GameSarc.Read(ours);
        var sarc = GameSarc.Open(cur);
        foreach (var name in b.Keys.Union(o.Keys, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
        {
            var bm = b.GetValueOrDefault(name);
            var om = o.GetValueOrDefault(name);
            if (Same(bm, om)) continue;   // the swap didn't touch it
            int i = sarc.Entries.FindIndex(x => x.Name == name);
            var cm = i >= 0 ? sarc.Entries[i].Data : null;
            if (Same(cm, om))
            {
                if (bm == null) sarc.Entries.RemoveAt(i);
                else if (i >= 0) sarc.Entries[i] = sarc.Entries[i] with { Data = bm };
                else sarc.Entries.Add(new SarcEntry(name, bm));
            }
            else if (Same(cm, bm)) { }
            else if (bm != null && om != null && cm != null && MsbtFile.IsMsbt(bm) && MsbtFile.IsMsbt(om) && MsbtFile.IsMsbt(cm))
            {
                var mb = MsbtFile.Parse(bm); var mo = MsbtFile.Parse(om); var mc = MsbtFile.Parse(cm);
                bool changed = false;
                foreach (var label in mo.Labels.ToList())
                {
                    var lb = mb.Get(label); var lo = mo.Get(label); var lc = mc.Get(label);
                    if (Same(lb, lo) || Same(lc, lb)) continue;
                    if (Same(lc, lo))
                    {
                        if (lb != null) mc.Set(label, lb); else mc.Delete(label);
                        changed = true;
                    }
                    else conflicts.Add($"{name} line {label}");
                }
                if (changed) sarc.Entries[i] = sarc.Entries[i] with { Data = mc.Write() };
            }
            else conflicts.Add(name);
        }
        return sarc.Write();
    }

    /// A side file (JSON) with what the swap changed put back where nothing changed it since, and the entries made
    /// for what the restore takes out (<paramref name="prune"/>: the removed files and the swap's own names) dropped.
    /// Null: nothing left (the file is taken away). A file that isn't JSON is left as it is.
    internal static byte[]? MergeJson(byte[]? before, byte[]? after, byte[]? cur, ISet<string> prune, string name, List<string> conflicts)
    {
        JsonNode? b, o, c;
        try { b = Parse(before); o = Parse(after); c = Parse(cur); }
        catch (JsonException) { conflicts.Add($"{name} isn't readable JSON, so it was left as it is"); return cur; }
        var res = Merge3(b, o, c, prune, name, conflicts);
        if (res == null || res is JsonObject { Count: 0 }) return null;
        if (Eq(res, c) && cur != null) return cur;   // nothing changed: the bytes as they are
        if (Eq(res, b) && before != null) return before;
        return JsonSerializer.SerializeToUtf8Bytes(res, Json);
    }

    static JsonNode? Parse(byte[]? bytes) => bytes == null || bytes.Length == 0 ? null : JsonNode.Parse(bytes);

    static bool Eq(JsonNode? a, JsonNode? b) => a == null ? b == null : b != null && JsonNode.DeepEquals(a, b);

    static JsonNode? Merge3(JsonNode? b, JsonNode? o, JsonNode? c, ISet<string> prune, string where, List<string> conflicts)
    {
        if (Eq(c, o)) return Pruned(b?.DeepClone(), b, prune);
        if (Eq(b, o)) return Pruned(c?.DeepClone(), b, prune);
        if (b is JsonObject or null && o is JsonObject oo && c is JsonObject cc)
        {
            var bo = b as JsonObject;
            var res = (JsonObject)cc.DeepClone();
            foreach (var k in (bo?.Select(kv => kv.Key) ?? []).Union(oo.Select(kv => kv.Key)).ToList())
            {
                var bk = bo?[k]; var ok = oo[k]; var ck = cc[k];
                bool inB = bo?.ContainsKey(k) == true, inC = cc.ContainsKey(k);
                if (Eq(bk, ok)) continue;
                if (Eq(ck, ok) && inC == oo.ContainsKey(k))
                {
                    if (inB) res[k] = bk?.DeepClone(); else res.Remove(k);
                }
                else if (Eq(ck, bk) && inC == inB) { }
                else if (ok is JsonObject && ck is JsonObject && bk is JsonObject or null) res[k] = Merge3(bk, ok, ck, prune, $"{where} › {k}", conflicts);
                else if (!inB && prune.Contains(k)) res.Remove(k);
                else conflicts.Add($"{where} › {k}");
            }
            return Pruned(res, b, prune);
        }
        conflicts.Add(where);
        return Pruned(c?.DeepClone(), b, prune);
    }

    /// <paramref name="n"/> without the keys (and string items) named in <paramref name="prune"/> that
    /// <paramref name="b"/> didn't have: what was made for the files and swap the restore takes out.
    static JsonNode? Pruned(JsonNode? n, JsonNode? b, ISet<string> prune)
    {
        if (n is JsonObject obj)
        {
            var bo = b as JsonObject;
            foreach (var k in obj.Select(kv => kv.Key).ToList())
            {
                if (prune.Contains(k) && bo?.ContainsKey(k) != true) { obj.Remove(k); continue; }
                Pruned(obj[k], bo?[k], prune);
            }
        }
        else if (n is JsonArray arr)
        {
            var had = (b as JsonArray)?.Select(x => x?.ToJsonString()).ToHashSet() ?? [];
            for (int i = arr.Count - 1; i >= 0; i--)
                if (arr[i] is JsonValue v && v.TryGetValue<string>(out var s) && prune.Contains(s) && !had.Contains(v.ToJsonString())) arr.RemoveAt(i);
        }
        return n;
    }

    // ================================================================== files

    static string NewId() => DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..6];

    static string Norm(string rel) => rel.Replace('\\', '/');

    static bool SameRoot(string a, string b) => ModWrites.Root(a).Equals(ModWrites.Root(b), StringComparison.OrdinalIgnoreCase);

    static string StoreRoot(string modRoot) => Path.Combine(modRoot, Backups.FolderName, StoreFolder);

    /// Keeps a copy under .backups/model-swaps/&lt;folder&gt;/&lt;rel&gt;; returns its path relative to the store.
    static string Keep(string modRoot, string folder, string rel, byte[] bytes)
    {
        string relStore = folder + "/" + Norm(rel);
        WriteWhole(Path.Combine(StoreRoot(modRoot), relStore.Replace('/', Path.DirectorySeparatorChar)), bytes);
        return relStore;
    }

    static byte[]? ReadStore(string modRoot, string relStore) => ReadOrNull(Path.Combine(StoreRoot(modRoot), relStore.Replace('/', Path.DirectorySeparatorChar)));

    static byte[]? ReadOrNull(string file) => File.Exists(file) ? File.ReadAllBytes(file) : null;

    static string? Sha(byte[]? bytes) => bytes == null ? null : Convert.ToHexString(SHA256.HashData(bytes));

    static bool Same(byte[]? a, byte[]? b) => a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);

    /// Written beside the file and moved over it (never half a file).
    static void WriteWhole(string file, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp = file + ".writing";
        try { File.WriteAllBytes(tmp, bytes); File.Move(tmp, file, overwrite: true); }
        catch { try { File.Delete(tmp); } catch { } throw; }
    }
}
