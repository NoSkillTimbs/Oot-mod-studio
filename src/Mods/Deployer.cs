using System.Diagnostics;
using System.IO.Hashing;
using System.Text.Json;
using OotModStudio.Dialogue;
using OotModStudio.Restbl;
using OotModStudio.Workspace;
using RestblCalculator.Core;
using RSTBSharp;
using SarcSharp;

namespace OotModStudio.Mods;

public enum ClashKind
{
    Identical,          // every mod ships the same bytes: nothing to solve
    MergedClean,        // archive: mods changed different files inside it, combined
    MergedWithOverrides,// archive: combined, but some inner files were changed by more than one mod
    Overridden,         // load order decides; the losing mods' copy is not installed
}

public sealed class Clash
{
    public required string RomfsPath { get; init; }
    public required List<LibraryMod> Mods { get; init; }      // priority order, winner first
    public ClashKind Kind { get; set; }
    public List<string> InnerOverrides { get; } = [];
    /// A message archive merged per line: the lines one contributor's text overrides in another's (also listed in
    /// <see cref="InnerOverrides"/> as "file:label (winner over loser)").
    public List<LineOverride> LineOverrides { get; } = [];
    public LibraryMod Winner => Mods[0];
    /// The game's text (a language's message archive): merged per line, not per file.
    public bool IsGameText => DialogueStore.ArchiveLanguage(RomfsPath) != null;
    public bool NeedsAttention => Kind is ClashKind.Overridden or ClashKind.MergedWithOverrides;

    public string What => Describe.Path(RomfsPath);

    public string Explanation => Kind switch
    {
        ClashKind.Identical => $"{Names} all ship an identical {What} ({RomfsPath}). Installed once; no problem.",
        ClashKind.MergedClean when IsGameTable => $"{Names} each change different rows of {What} ({RomfsPath}). It was merged row by row against the game's own table, so all their rows are in the game.",
        ClashKind.MergedClean when IsSoundBank => $"{Names} each change different sounds of {What} ({RomfsPath}). The bank was merged sound by sound against the game's own, so all their sounds are in the game.",
        ClashKind.MergedWithOverrides when IsGameTable || IsSoundBank => $"{Names} change {What} ({RomfsPath}). It was merged {Describe.Part(RomfsPath)} by {Describe.Part(RomfsPath)} against the game's own, but {InnerOverrides.Count} {Describe.Part(RomfsPath, InnerOverrides.Count)} " +
                                         $"{(InnerOverrides.Count == 1 ? "is" : "are")} changed differently by more than one mod, and the mod higher in the load order wins {(InnerOverrides.Count == 1 ? "it" : "those")}: {string.Join("; ", InnerOverrides.Take(4))}{(InnerOverrides.Count > 4 ? "; …" : "")}.",
        ClashKind.MergedClean when IsGameText => $"{Names} each change the game's text ({RomfsPath}). It was merged line by line, and no line is changed by more than one of them, so all their lines apply.",
        ClashKind.MergedClean => $"{Names} each change different files inside {What} ({RomfsPath}). They were merged into one archive, so all changes apply.",
        // "line by line" only when some file was: message files replaced whole by more than one mod are merged per file
        ClashKind.MergedWithOverrides when IsGameText => $"{Names} change the game's text ({RomfsPath}). It was merged {(LineOverrides.Count > 0 ? "line by line" : "file by file")}: " +
            (LineOverrides.Count > 0 ? $"{LineOverrides.Select(o => o.Reference).Distinct().Count()} line(s) are changed by more than one, and the dialogue swap's line wins, then the mod higher in the load order's (the lines below name each)" : "") +
            (InnerOverrides.Count > LineOverrides.Count ? $"{(LineOverrides.Count > 0 ? "; " : "")}{InnerOverrides.Count - LineOverrides.Count} message file(s) are replaced or taken out whole by more than one, and the mod higher in the load order wins those: {string.Join("; ", InnerOverrides.Where(s => !s.Contains(".msbt:", StringComparison.Ordinal)).Take(4))}" : "") + ".",
        ClashKind.MergedWithOverrides => $"{Names} change {What} ({RomfsPath}). Their changes were merged, but {InnerOverrides.Count} file(s) inside it are changed by more than one mod, " +
                                         $"and the mod higher in the load order wins those: {string.Join("; ", InnerOverrides.Take(4))}{(InnerOverrides.Count > 4 ? "; …" : "")}.",
        _ => $"{Names} {(Mods.Count == 2 ? "both" : "all")} replace {What} ({RomfsPath}). Only one copy can be used, so the studio installs " +
             $"{Winner.Name}'s (it is higher in the load order); {string.Join(", ", Mods.Skip(1).Select(m => m.Name))}'s {(Mods.Count == 2 ? "copy is" : "copies are")} not used." +
             (NotMergedWhy != null ? $" ({NotMergedWhy}.)" : "") +
             (LostSounds.Count > 0 ? $" Sounds lost from the bank: {string.Join(", ", LostSounds.Take(4).Select(l => $"{l.Id} ({l.Mod})"))}{(LostSounds.Count > 4 ? $" and {LostSounds.Count - 4} more" : "")}." : "") +
             (Lost.Count > 0 ? $" Rows lost from the table: {string.Join(", ", Lost.Take(4).Select(l => $"{l.Id} ({l.Mod})"))}{(Lost.Count > 4 ? $" and {Lost.Count - 4} more" : "")}." : "") +
             (Leftovers.Count > 0 ? $" {Mods[1].Name}'s other files for {Describe.Actor(BodyActor!)} still install ({string.Join(", ", Leftovers.Take(3).Select(Describe.Path))}{(Leftovers.Count > 3 ? ", …" : "")}) and land on {Winner.Name}'s body, which can break its cloth or face. Keep one body mod on." : ""),
    };

    /// Why an archive two mods ship wasn't merged (no game data, the game has no such file, the merge failed); null otherwise.
    public string? NotMergedWhy { get; set; }
    /// A game table (RSDB) installed whole from the winner: the rows a losing mod adds or changes that the winner's
    /// copy doesn't have, so they are not in the game.
    public List<(string Mod, string Id)> Lost { get; } = [];
    /// A sound bank installed whole from the winner (it couldn't be merged per sound): the sounds a losing mod changes
    /// that the winner's bank doesn't have, so they are not in the game.
    public List<(string Mod, string Id)> LostSounds { get; } = [];
    /// A game table (RSDB/*.rstbl.byml.zs): merged per row.
    public bool IsGameTable => RsdbMerge.IsTable(RomfsPath);
    /// A sound bank (*.bars.zs): merged per sound.
    public bool IsSoundBank => RomfsPath.EndsWith(".bars.zs", StringComparison.OrdinalIgnoreCase);
    /// The plan's decision this clash is the old face of: its kind, outcome, losses by name and reason (null for a
    /// clash made by hand).
    public PlanDecision? Decision { get; internal set; }
    /// A clash on the player's own body model (Model/Player_Child.Player_Child.bfres.zs): the losing mod's other files
    /// for that character (pack, cloth, animations, voices) that are still installed on the winner's body.
    public List<string> Leftovers { get; } = [];

    /// "Player_Child" when this is the player's own body model of that age, else null.
    public string? BodyActor => Deployer.BodyModelActor(RomfsPath);

    public List<string> Suggestions
    {
        get
        {
            var s = new List<string>();
            if (Kind == ClashKind.Identical || Kind == ClashKind.MergedClean) return s;
            var (win, lose) = Kind == ClashKind.Overridden ? (Winner.Name, Mods[1].Name) : PairOf(InnerOverrides[0], Mods.Select(m => m.Name).ToList());
            if (Lost.Count > 0)
            {
                // a different order loses the other mod's rows instead: the table isn't merged
                s.Add($"Turn off {lose} or {win}: the table is installed whole from one of them, so either order loses the other's rows.");
                s.Add("To have both, make both mods' Places/Lines changes in one mod (the Places and Lines pages save every row into one table).");
                return s;
            }
            s.Add($"Move {lose} above {win} in the load order if you want its version instead." + (IsGameText ? " (The dialogue swap's lines win over every mod's either way.)" : ""));
            if (IsGameText) s.Add("Set the lines your way on the Lines page (Save puts them in your text layer, which wins over every mod and the dialogue swap).");
            s.Add($"Turn off {lose} if you don't need its other changes.");
            return s;

            // "entry (A over B)": matched against the clashing mods' names, which may contain " (" or " over " themselves
            static (string, string) PairOf(string inner, List<string> names)
            {
                foreach (var a in names)
                    foreach (var b in names)
                        if (a != b && inner.EndsWith($"({a} over {b})", StringComparison.Ordinal)) return (a, b);
                return (names.Count > 0 ? names[0] : "?", names.Count > 1 ? names[1] : "?");
            }
        }
    }

    string Names => Mods.Count == 2 ? $"{Mods[0].Name} and {Mods[1].Name}" : string.Join(", ", Mods.Select(m => m.Name));
}

/// How one mod changes the player's body of an age: it replaces Link's own model, or it swaps the player to a model of
/// its own (<paramref name="Model"/>, "Player_Malon_Child").
public sealed record BodySource(LibraryMod Mod, string? Model)
{
    public bool IsSwap => Model != null;
    public string Words => IsSwap ? $"{Mod.Name} (swaps in {Model})" : $"{Mod.Name} (replaces Link's body)";
}

/// More than one mod that is on changes the player's body of one age (<paramref name="Actor"/>: Player_Child or
/// Player_Adult). <paramref name="Shown"/> is the one seen in game: the highest swap (its pack settings win the merge),
/// else the highest body replacement (its model wins the clash).
public sealed record BodyClash(string Actor, IReadOnlyList<BodySource> Sources, BodySource Shown)
{
    public string Who => Describe.Actor(Actor);
    public IEnumerable<BodySource> Hidden => Sources.Where(s => s != Shown);
    /// The hidden mods' own files for this character that the plan leaves out of the install, so they don't land on
    /// <see cref="Shown"/>'s body (the game dump is set: each is a file the game has its own copy of, or one the shown
    /// mod ships too).
    public IReadOnlyList<(string Mod, string RomfsPath)> LeftOut { get; init; } = [];
    /// The hidden mods' own files for this character that still install (no game dump to prove leaving them out safe,
    /// or files only that mod has).
    public IReadOnlyList<(string Mod, string RomfsPath)> StillInstalled { get; init; } = [];

    public string Warning =>
        $"{Who}'s body is changed by {Sources.Count} mods that are on: {string.Join(", ", Sources.Select(s => s.Words))}. In game you see {Shown.Mod.Name}'s" +
        (Hidden.Any(s => !s.IsSwap) && Shown.IsSwap ? $"; a swap doesn't draw Link's own body, so {string.Join(", ", Hidden.Where(s => !s.IsSwap).Select(s => s.Mod.Name))}'s never shows" : "") +
        (LeftOut.Count > 0
            ? $". So that they can't land on {Shown.Mod.Name}'s body, {LeftOut.Count} file(s) made for the other bod{(Hidden.Count() == 1 ? "y" : "ies")} are left out of the install (" +
              string.Join("; ", LeftOut.GroupBy(l => l.Mod).Select(g => $"{g.Key}: {string.Join(", ", g.Take(3).Select(l => Describe.Path(l.RomfsPath)))}{(g.Count() > 3 ? $" and {g.Count() - 3} more" : "")}")) +
              $"); {(Hidden.Count() == 1 ? "its" : "their")} other files still install."
            : ", and the others' leftovers (cloth, pack settings, face, voices) can mix into it.") +
        $" Keep one of them on: turn off {string.Join(", ", Hidden.Select(s => s.Mod.Name))}.";
}

public sealed class PlannedFile
{
    public required string RomfsPath { get; init; }
    public required string Folder { get; init; }   // sub-folder of the target (a mod name or a managed folder)
    public string? Source { get; init; }
    public byte[]? Data { get; init; }
    /// What the file is, in words, when it isn't simply a mod's ("your text edits"): the install check names it so.
    public string? Note { get; init; }

    ulong? _dataHash;
    /// The hash of <see cref="Data"/> (merged and repacked files), worked out once per plan.
    internal ulong DataHash => _dataHash ??= XxHash64.HashToUInt64(Data);
    /// <see cref="DataHash"/> when it is already known (bytes kept from an earlier plan, with their hash).
    internal ulong KnownHash { init => _dataHash = value; }
}

public sealed class DeployPlan
{
    public List<LibraryMod> Enabled { get; } = [];
    public List<PlannedFile> Files { get; } = [];
    public List<Clash> Clashes { get; } = [];
    public List<string> Warnings { get; } = [];
    /// What the user should know that is not a problem (the text layer going on top of the mods), one line each.
    public List<string> Notes { get; } = [];
    /// Each age whose player body more than one mod that is on changes (also when they share no file). Its warning is
    /// in <see cref="Warnings"/> too.
    public List<BodyClash> BodyClashes { get; } = [];
    /// The decision table: for every game resource the mods that are on touch, which mod's copy the game gets or how
    /// the copies were merged, and why. <see cref="Clashes"/>, <see cref="BodyClashes"/> and the warnings that name a
    /// conflict are made from it.
    public InstallDecisions Decisions { get; } = new();

    /// The game data and dump the plan was made with (the text layer is put on with them).
    internal Restbl.GameData? Game { get; set; }
    internal VanillaStore? Vanilla { get; set; }
    /// The text layer is on the plan (it is put on once, see <see cref="Deployer.ApplyTextLayer"/>).
    internal bool TextLayerApplied { get; set; }

    /// The library the plan was made from (its root folder), and the install folder names of all its mods, on or
    /// off. An install only ever removes folders that this library put there; null (a plan built by hand) trusts
    /// the target's record as it is.
    public string? LibraryRoot { get; set; }
    public HashSet<string> LibraryFolders { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// What the plan was made from, as one key (INS-1): the mods that are on in order, every file's size and time
    /// from the plan's own walk, their swap-text records, the text layer, the library's folders and the game. Read
    /// before the work each part guards, so a change made while planning gives another key. Null for a plan built by
    /// hand. <see cref="Deployer.InputKeyNow"/> works out the same key from the disk as it is now: equal keys mean
    /// the plan is still the one the install would make.
    public string? InputKey { get; internal set; }
    internal string? ModInputKey { get; set; }
    /// The sizes and times of the mods' romfs files from the plan's walk (INS-2): an install that has just made or
    /// checked this plan compares with these instead of walking every mod again for each target.
    internal Deployer.FileStamps? SourceWalk { get; set; }
}

public sealed record DeployReport(DeployTarget Target, int Copied, int Unchanged, int Removed, string? Restbl, List<string> Warnings)
{
    /// Steps that couldn't be done (a file the game holds open, a folder that can't be written). Each has a warning.
    public int Failed { get; init; }

    /// Why an install that ran to its end still isn't whole, in one sentence; null when every target took every step.
    public static string? Unfinished(IEnumerable<DeployReport> reports)
    {
        var behind = reports.Where(r => r.Failed > 0).ToList();
        if (behind.Count == 0) return null;
        string where = string.Join(", ", behind.Select(r => r.Target.Name));
        return $"not everything could be written to {where}. Close the game and install again; Details lists what is missing.";
    }
}

public enum InstallStep
{
    CopyFile,           // a planned file that is missing or different in the target
    DeleteFile,         // a file in a folder the studio installed that the plan no longer has
    RemoveFolder,       // an installed folder the plan no longer has (a mod switched off or deleted)
    CopyPatch,          // a code-patch (exefs) file that is missing or different
    DeletePatch,        // an installed code-patch file the mod no longer has
    RemovePatchFolder,  // the installed exefs/ of a mod that no longer has code patches
    SizeTable,          // the merged size table (RESTBL) has to be rebuilt, written or removed
}

/// One thing an install does to a target. <see cref="What"/> says it in words ("replace Malon/Model/…").
public sealed record InstallAction(InstallStep Step, string Folder, string Destination, string What, PlannedFile? File = null, string? Source = null);

/// What an install would do to one target (see <see cref="Deployer.Diff"/>).
public sealed class InstallDiff
{
    public required DeployTarget Target { get; init; }
    public List<InstallAction> Actions { get; } = [];
    /// What the user should know about the target whether or not anything is installed (folders that aren't the studio's).
    public List<string> Warnings { get; } = [];
    /// Planned files the target already has as they are.
    public int Unchanged { get; internal set; }

    internal Deployer.Manifest Manifest = new();
    internal Dictionary<string, List<PlannedFile>> Wanted { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal HashSet<string> Foreign { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// Folders recorded as installed by another library: never removed (see <see cref="Deployer.Diff"/>).
    internal List<string> Others { get; } = [];
    internal string? TableStamp;
}

/// Turns the enabled mods into the files that actually get installed, solving clashes on the way,
/// then copies them into each emulator target and builds one merged RESTBL.
public static partial class Deployer
{
    public const string MergedFolder = "~OoT Mod Studio Merged";
    public const string RestblFolder = "~OoT Mod Studio RESTBL";
    const string ManifestName = ".ootmodstudio.json";

    /// &lt;target&gt;/.ootmodstudio.json: the folders the studio installed (only those are ever changed or removed),
    /// the plan the installed size table was built for, and the in-memory files it wrote (so they needn't be read
    /// back to see they are unchanged).
    internal sealed class Manifest
    {
        public List<string> Folders { get; set; } = [];
        /// The library these folders were installed from. Folders recorded by another library are never removed.
        public string? Library { get; set; }
        /// Folders an install from another library (or before libraries were recorded) left here: kept, and named
        /// in a warning on every install until they are gone.
        public List<string>? Others { get; set; }
        public TableRecord? Table { get; set; }
        public Dictionary<string, DataRecord>? Data { get; set; }
    }
    internal sealed class TableRecord { public string? Stamp { get; set; } public string? File { get; set; } }
    internal sealed class DataRecord { public ulong Hash { get; set; } public long Length { get; set; } public long Ticks { get; set; } }

    static bool IsArchive(string path) =>
        path.EndsWith(".pack.zs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".sarc.zs", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".pack", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".sarc", StringComparison.OrdinalIgnoreCase);

    public static string FolderName(LibraryMod m) => ModLibrary.SafeName(m.Name);

    /// The clip swaps of the mods that are on (their .animation-swaps.json) in sets their character doesn't play in
    /// this load order (InstallPlanChecks.ClipSwapsNotPlayed), as decisions of their own kind
    /// (<see cref="DecisionKind.ClipSwapNotPlayed"/>: not the set file's decision). The packs are read only when a
    /// mod that is on has recorded a clip swap.
    internal static List<PlanDecision> ClipSwapsNotPlayed(IReadOnlyList<LibraryMod> enabled, Func<string, Import.Anim.PlayedSets.InMod> playedOf)
    {
        var records = new Dictionary<LibraryMod, IReadOnlyDictionary<string, Dictionary<string, string>>>();
        foreach (var m in enabled)
        {
            try { records[m] = Import.Anim.ClipSwap.Recorded(m.Folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { records[m] = new Dictionary<string, Dictionary<string, string>>(); }
        }
        if (!records.Values.Any(r => r.Values.Any(c => c.Count > 0))) return [];
        var played = Import.Anim.PlayedSets.InLoadOrder(enabled.Select(m => playedOf(m.Folder)));
        return InstallPlanChecks.ClipSwapsNotPlayed(enabled, m => records[m], played)
            .Select(d => new PlanDecision
            {
                Resource = d.Resource, Kind = DecisionKind.ClipSwapNotPlayed, Mods = d.Mods, Outcome = d.Outcome,
                Winner = d.Winner, Losses = d.Losses, Reason = d.Reason, Warning = d.Warning, Clash = d.Clash,
            }).ToList();
    }

    /// A mod's line in the plan's key: its folder, its swap-text record and its clip-swap record (both outside romfs).
    static string ModInputLine(LibraryMod m)
    {
        var clips = new FileInfo(Path.Combine(m.Folder, Import.Anim.ClipSwap.RecordName));
        return $"mod|{m.Folder}|{SwapTextRecord.StampOf(m.Folder)}|{(clips.Exists ? $"{clips.Length}:{clips.LastWriteTimeUtc.Ticks}" : "-")}";
    }

    static void InputPart(XxHash64 h, string s) => h.Append(System.Text.Encoding.UTF8.GetBytes(s + "\n"));

    static string LibraryInputKey(string modKey, string? libraryRoot, IEnumerable<string> libraryFolders)
    {
        var h = new XxHash64();
        InputPart(h, modKey);
        InputPart(h, "text layer|" + Dialogue.TextLayer.StampOf(libraryRoot));
        InputPart(h, "library|" + libraryRoot);
        foreach (var f in libraryFolders.Order(StringComparer.OrdinalIgnoreCase)) InputPart(h, "folder|" + f.ToLowerInvariant());
        return Convert.ToHexString(h.GetCurrentHash());
    }

    /// <see cref="DeployPlan.InputKey"/> for the library as it is on disk now: every mod that is on walked again (a
    /// fresh walk, never the watched snapshot), the records and the text layer read now. A plan whose key equals this
    /// is the plan the install would make now (INS-1).
    public static string InputKeyNow(IReadOnlyList<LibraryMod> enabled, ModLibrary lib, GameData? game, VanillaStore? vanilla)
    {
        var input = new XxHash64();
        InputPart(input, $"game|{InstallCache.IdOf(game)}|{(vanilla != null ? DumpKey(vanilla) : "")}");
        foreach (var m in enabled)
        {
            InputPart(input, ModInputLine(m));
            foreach (var (full, length, ticks) in ModFacts.Scan(m.Folder).Entries) InputPart(input, $"{full}|{length}|{ticks}");
        }
        return LibraryInputKey(Convert.ToHexString(input.GetCurrentHash()), Path.TrimEndingDirectorySeparator(Path.GetFullPath(lib.Root)), lib.Mods.ToArray().Select(FolderName));
    }

    public static DeployPlan Plan(ModLibrary lib, GameData? game, VanillaStore? vanilla) => ForLibrary(Plan(lib.Mods.Where(m => m.Enabled).ToList(), game, vanilla), lib);

    /// Records which library a plan is for (see <see cref="DeployPlan.LibraryRoot"/>), and puts that library's text
    /// layer on top of the mods (<see cref="ApplyTextLayer"/>): every install of a library carries it, with no switch.
    public static DeployPlan ForLibrary(DeployPlan plan, ModLibrary lib)
    {
        plan.LibraryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(lib.Root));
        foreach (var m in lib.Mods.ToArray()) plan.LibraryFolders.Add(FolderName(m));   // a copy: may run beside the window reading the library
        // the plan's key: the mods' part, then the text layer (read before it is put on) and the library's folders
        if (plan.ModInputKey != null) plan.InputKey = LibraryInputKey(plan.ModInputKey, plan.LibraryRoot, plan.LibraryFolders);
        using (InstallPhases.Time("plan: text layer"))
            ApplyTextLayer(plan, plan.LibraryRoot);
        // the text layer goes on top of whatever the mods decided for a language's text: the decision says so
        foreach (var f in plan.Files.Where(f => f.Note == TextLayerNote))
        {
            var under = plan.Decisions.ForFile(f.RomfsPath);
            plan.Decisions.Replace(new PlanDecision
            {
                Resource = f.RomfsPath, Kind = DecisionKind.TextPerLine, Mods = under?.Mods ?? [],
                Outcome = under?.Outcome == DecisionOutcome.MergedWithLosses ? DecisionOutcome.MergedWithLosses : DecisionOutcome.Merged,
                Losses = under?.Losses ?? [], Clash = under?.Clash, Warning = under?.Warning,
                Reason = (under == null ? "No mod that is on changes this language's text. " : under.Outcome == DecisionOutcome.Only ? $"Only {under.Mods[0].Name} changes this language's text. " : under.Reason + " ") +
                         "Your text edits (the text layer) go on top: the layer wins every line it changes, and every other line keeps the text under it.",
            });
        }
        return plan;
    }

    /// The plan for the given mods (the ones that are on, in load order). Takes a list rather than the library so it
    /// can run in the background while the library is used elsewhere.
    public static DeployPlan Plan(IReadOnlyList<LibraryMod> enabled, GameData? game, VanillaStore? vanilla) => Plan(enabled, game, vanilla, null);

    /// <paramref name="playedOf"/>: which animation sets a mod's characters play (PlayedSets.For: the game dump and
    /// the mod's packs), for the check of clip swaps a swapped character doesn't play; null leaves that check out.
    public static DeployPlan Plan(IReadOnlyList<LibraryMod> enabled, GameData? game, VanillaStore? vanilla, Func<string, Import.Anim.PlayedSets.InMod>? playedOf)
    {
        var plan = new DeployPlan { Game = game, Vanilla = vanilla };
        plan.Enabled.AddRange(enabled);
        var providers = new Dictionary<string, List<(LibraryMod Mod, string Full)>>(StringComparer.OrdinalIgnoreCase);
        // every file's size and time, from the same walk: what the caches below are keyed on (nothing is opened to learn them)
        var stamps = new Dictionary<string, (long Length, long Ticks)>(StringComparer.OrdinalIgnoreCase);
        // what the plan is made from (INS-1): the swap-text records are read before the walk they go with
        var input = new XxHash64();
        InputPart(input, $"game|{InstallCache.IdOf(game)}|{(vanilla != null ? DumpKey(vanilla) : "")}");
        var walk = new FileStamps();
        using (InstallPhases.Time("plan: walk + load check"))
        foreach (var m in plan.Enabled)
        {
            InputPart(input, ModInputLine(m));
            // one directory walk per mod (it used to be one per texture): LibraryMod.Files(), with the stamps kept.
            // A fresh walk, not the watched snapshot (ModFacts.Get): the watcher's events come in after the write, so
            // a file saved from Explorer just before an install could be missed (INS-2; see InstallWalkTests)
            int gen = ModFacts.GenerationOf(m.Folder);
            var facts = ModFacts.Scan(m.Folder);
            ModFacts.Store(m.Folder, facts, gen);
            var files = facts.Files;
            foreach (var (full, length, ticks) in facts.Entries) { stamps[full] = (length, ticks); InputPart(input, $"{full}|{length}|{ticks}"); }
            string romfsDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(m.Romfs)) + Path.DirectorySeparatorChar;
            var underRomfs = facts.Entries.Where(e => e.FullPath.StartsWith(romfsDir, StringComparison.OrdinalIgnoreCase)).ToList();
            if (underRomfs.Count > 0 || Directory.Exists(m.Romfs)) walk.Walked(m.Romfs, underRomfs);
            // whether the game loads each file: a game file, a new file the mod's own packs name, or its models' texture
            var paths = ResourcePaths.ForMod(game, vanilla, m.Romfs, files.Select(x => x.RomfsPath));
            foreach (var (rel, full) in files)
            {
                if (!providers.TryGetValue(rel, out var l)) providers[rel] = l = [];
                l.Add((m, full));
                var load = paths.Loads(rel);
                if (load.Reason == LoadReason.NeedsCompressing)
                    plan.Warnings.Add($"{m.Name}: romfs/{rel} is not compressed, so the game will never load it: it only loads romfs/{load.LoadedAs}.");
                else if (!load.Loaded)
                    plan.Warnings.Add($"{m.Name}: romfs/{rel} is not a game file, so the game will probably never load it." +
                                      (load.Suggestion != null ? $" Did you mean romfs/{load.Suggestion}?" : ""));
            }
        }

        plan.SourceWalk = walk;
        plan.ModInputKey = Convert.ToHexString(input.GetCurrentHash());

        // every mod's files as shipped (before any is left out): what the body, family and empty-mod decisions read
        var shipped = plan.Enabled.ToDictionary(m => m, _ => new List<string>());
        foreach (var (rel, list) in providers)
            foreach (var (m, _) in list) shipped[m].Add(rel);

        // the player's body, per age: which mod provides it. The other body mods' own files for that character are
        // left out of the install (when the game dump can show that is safe), so they never land on the winner's body.
        var bodies = DecideBodies(plan.Enabled, shipped, vanilla);
        foreach (var b in bodies)
            foreach (var (modName, rel) in b.LeftOut)
                if (providers.TryGetValue(rel, out var l))
                {
                    l.RemoveAll(x => x.Mod.Name == modName);
                    if (l.Count == 0) providers.Remove(rel);
                }

        // the outcome of a clash is kept while every copy stays as it is (same size and time): an unchanged clash is
        // solved without reading a byte, and a merged pack isn't merged again. New ones are solved side by side
        // (RestblScan.Options threads, below the window's priority), then taken in path order as before.
        string ClashKey(string rel, List<(LibraryMod Mod, string Full)> list) =>
            $"clash|{rel}|{InstallCache.IdOf(game)}|{(vanilla != null ? DumpKey(vanilla) : "")}|" + string.Join("|", list.Select(x => $"{x.Mod.Name}*{x.Full}*{Stamp(x.Full)}" +
                // a message archive's merge also reads each mod's swap record (which of its lines are the dialogue swap's)
                (DialogueStore.ArchiveLanguage(rel) != null ? "*" + SwapTextRecord.StampOf(x.Mod.Folder) : "")));
        var solved = new System.Collections.Concurrent.ConcurrentDictionary<string, InstallCache.Made>(StringComparer.Ordinal);
        using (InstallPhases.Time("plan: clashes + merge packs"))
        {
        var lineOverrides = new List<LineOverride>();
        var unsolved = providers.Where(p => p.Value.Count > 1).Select(p => (Rel: p.Key, List: p.Value, Key: ClashKey(p.Key, p.Value)))
            .Where(c => !InstallCache.TryGet(c.Key, out _)).ToList();
        Parallel.ForEach(unsolved, RestblScan.Options(), c => { using var below = Throttle.Lowered(); solved[c.Key] = SolveClash(c.Rel, c.List, game, vanilla); });
        foreach (var (key, made) in solved) InstallCache.Put(key, made);
        foreach (var (rel, list) in providers.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (list.Count == 1)
            {
                plan.Files.Add(new PlannedFile { RomfsPath = rel, Folder = FolderName(list[0].Mod), Source = list[0].Full });
                plan.Decisions.Add(new PlanDecision
                {
                    Resource = rel, Kind = InstallPlanChecks.KindOf(rel), Mods = [list[0].Mod], Outcome = DecisionOutcome.Only, Winner = list[0].Mod,
                    Reason = $"Only {list[0].Mod.Name} changes it, so its copy is installed as it is.",
                });
                continue;
            }
            var clash = new Clash { RomfsPath = rel, Mods = list.Select(x => x.Mod).ToList() };
            plan.Clashes.Add(clash);
            string key = ClashKey(rel, list);
            if (!solved.TryGetValue(key, out var made) && !InstallCache.TryGet(key, out made))
            {
                made = SolveClash(rel, list, game, vanilla);
                InstallCache.Put(key, made);
            }
            var outcome = (ClashOutcome)made.Extra!;
            clash.Kind = outcome.Kind;
            clash.InnerOverrides.AddRange(outcome.InnerOverrides);
            clash.LineOverrides.AddRange(outcome.Lines);
            clash.NotMergedWhy = outcome.NotMergedWhy;
            clash.Lost.AddRange(outcome.Lost);
            clash.LostSounds.AddRange(outcome.LostSounds);
            lineOverrides.AddRange(outcome.Lines);
            if (outcome.Warning != null) plan.Warnings.Add(outcome.Warning);
            // the decision: what the clash is, as the table has it (the warnings below are the decision's)
            var decision = DecisionOf(clash, outcome, out var said);
            clash.Decision = decision;
            plan.Decisions.Add(decision);
            plan.Warnings.AddRange(said);
            // the player's own body: what the losing mod still installs for that character lands on the winner's body
            if (clash.Kind == ClashKind.Overridden && clash.BodyActor is { } actor && list.Count > 1)
                clash.Leftovers.AddRange(providers.Where(p => p.Key != rel && !p.Key.StartsWith("Tex/", StringComparison.Ordinal) && p.Key.Contains(actor, StringComparison.Ordinal)
                                                              && p.Value.Any(x => x.Mod == list[1].Mod)).Select(p => p.Key).Order(StringComparer.Ordinal));
            plan.Files.Add(made.Data != null
                ? new PlannedFile { RomfsPath = rel, Folder = MergedFolder, Data = made.Data, KnownHash = made.Hash }
                : new PlannedFile { RomfsPath = rel, Folder = FolderName(list[0].Mod), Source = list[0].Full });
        }
        // the game text: one line per mod whose message lines another contributor overrides (the rule: text layer ›
        // dialogue swap › mods by load order; the text layer's own lines are noted when it is put on)
        plan.Notes.AddRange(GameText.Describe(lineOverrides));
        // two player swaps' text on together: the lines one swap's text pass wrote that the other swap's override.
        // The per-line merge is right, but the text then names two characters (a mod with a swap record is a swap).
        foreach (var g in lineOverrides.Where(o => o.Winner.Kind == TextContributor.DialogueSwap && o.Winner.Mod != null && o.Winner.Mod != o.Loser)
                     .GroupBy(o => (o.Loser, Winner: o.Winner.Mod!)).OrderBy(g => g.Key.Loser, StringComparer.OrdinalIgnoreCase))
        {
            if (plan.Enabled.FirstOrDefault(m => m.Name == g.Key.Loser) is not { } loser || !File.Exists(SwapTextRecord.PathOf(loser.Folder))) continue;
            int n = g.Select(o => o.Reference).Distinct(StringComparer.Ordinal).Count();
            plan.Warnings.Add($"{g.Key.Loser} and {g.Key.Winner} are both player swaps with their own game text: {n} line(s) of {g.Key.Loser}'s text are overridden by {g.Key.Winner}'s " +
                              $"({string.Join(", ", g.Select(o => o.Reference).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(3))}{(n > 3 ? ", …" : "")}), and its other lines stay, " +
                              $"so the game's text names two characters. Keep one player swap on: turn off {g.Key.Loser}.");
        }
        // the player's body per age: one decision each (who provides it), and a clash when more than one mod changes
        // it: two body mods, a body mod under a swap (no file in common), two swaps
        foreach (var b in bodies)
        {
            var d = BodyDecision(b, vanilla != null);
            plan.Decisions.Add(d);
            if (b.Sources.Count < 2) continue;
            plan.BodyClashes.Add(b);
            plan.Warnings.Add(d.Warning!);
        }
        // versions of one mod that are on together
        foreach (var d in InstallPlanChecks.Families(plan.Enabled, m => shipped[m]))
        {
            plan.Decisions.Add(d);
            plan.Warnings.Add(d.Warning!);
        }
        // code patches of two mods that write the same bytes of the program
        foreach (var d in InstallPlanChecks.CodePatches(plan.Enabled))
        {
            plan.Decisions.Add(d);
            plan.Warnings.Add(d.Warning!);
        }
        // clip swaps a mod recorded in a set its (swapped) character doesn't play in this load order
        if (playedOf != null)
            using (InstallPhases.Time("plan: clip swaps played"))
                foreach (var d in ClipSwapsNotPlayed(plan.Enabled, playedOf))
                {
                    plan.Decisions.Add(d);
                    plan.Warnings.Add(d.Warning!);
                }
        // a mod that is on and has nothing to install: said in the notes (nothing is wrong in the game)
        foreach (var m in plan.Enabled.Where(m => shipped[m].Count == 0 && !HasFiles(Path.Combine(m.Folder, "exefs"))))
        {
            var d = new PlanDecision
            {
                Resource = m.Name, Kind = DecisionKind.EmptyMod, Mods = [m], Outcome = DecisionOutcome.Flagged,
                Reason = $"{m.Name} is on but has no game files (romfs) and no code patches (exefs), so the install puts nothing of it in the game.",
                Warning = $"{m.Name} is on but has nothing to install: no game files and no code patches. Nothing of it reaches the game; turn it off or delete it, or add its files.",
            };
            plan.Decisions.Add(d);
            plan.Notes.Add(d.Warning!);
        }
        plan.Decisions.Add(InstallPlanChecks.SizeTable(plan.Enabled, game != null, plan.Files.Count(f => f.Data != null)));
        }
        // a file the game reads as it is (no .zs) is installed uncompressed even when the mod ships it zstd-compressed
        // (Hookshot, Longshot and Ocarina Reborn crash on a compressed Phive/Cloth/*.bphcl; Lichii copes). Without game data a
        // plain frame is still opened; one that names a dictionary needs the game's.
        using (InstallPhases.Time("plan: zstd checks"))
        {
            var unpacked = new List<string>();
            for (int i = 0; i < plan.Files.Count; i++)
            {
                var f = plan.Files[i];
                if (f.RomfsPath.EndsWith(".zs", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var head = f.Source != null ? InstallCache.FirstBytes(f.Source, StampOf(f.Source)) : f.Data;
                    if (head == null || !Import.FileIdentification.IsZstdUnderPlainName(f.RomfsPath, head)) continue;
                    string key = f.Source != null ? $"unpack|{f.RomfsPath}|{f.Source}|{Stamp(f.Source)}|{InstallCache.IdOf(game)}" : $"unpack|{f.RomfsPath}|{f.DataHash:x}|{f.Data!.Length}|{InstallCache.IdOf(game)}";
                    if (!InstallCache.TryGet(key, out var made))
                    {
                        var raw = f.Source != null ? File.ReadAllBytes(f.Source) : f.Data!;
                        var plain = game != null ? game.Decompress(raw, f.RomfsPath) : Containers.GameZstd.Dictionaryless.Decompress(raw);
                        InstallCache.Put(key, made = new InstallCache.Made(plain, XxHash64.HashToUInt64(plain)));
                    }
                    plan.Files[i] = new PlannedFile { RomfsPath = f.RomfsPath, Folder = f.Folder, Data = made.Data, KnownHash = made.Hash };
                    unpacked.Add(f.RomfsPath);
                }
                catch (Exception e) { plan.Warnings.Add($"{f.RomfsPath} is zstd-compressed, but the game reads it uncompressed, and it couldn't be decompressed ({e.Message}). Hookshot, Longshot and Ocarina Reborn may crash on it."); }
            }
            if (unpacked.Count > 0)
                plan.Warnings.Add($"{unpacked.Count} file(s) were zstd-compressed under a name the game reads uncompressed ({string.Join(", ", unpacked.Take(4))}{(unpacked.Count > 4 ? ", …" : "")}); installed decompressed, since Hookshot, Longshot and Ocarina Reborn crash on them (the mod's copies are unchanged).");
        }
        // a library mod's model saved by Switch Toolbox (made before models were repaired on the way in) is repaired in the
        // installed copy (ToolboxRepair, on the game's own file as template); the mod's own file is left as it is
        if (game != null && vanilla != null)
        using (InstallPhases.Time("plan: Switch Toolbox models"))
        {
            var repaired = new List<string>();
            for (int i = 0; i < plan.Files.Count; i++)
            {
                var f = plan.Files[i];
                if (f.Source == null || !ToolboxRepair.IsModelPath(f.RomfsPath) || !f.RomfsPath.StartsWith("Model/", StringComparison.OrdinalIgnoreCase) || !vanilla.Exists(f.RomfsPath)) continue;
                try
                {
                    string key = $"toolbox|{f.RomfsPath}|{f.Source}|{Stamp(f.Source)}|{InstallCache.IdOf(game)}|{DumpKey(vanilla)}";
                    if (!InstallCache.TryGet(key, out var made))
                    {
                        var raw = File.ReadAllBytes(f.Source);
                        var (bytes, r) = ToolboxRepair.RepairRaw(raw, f.RomfsPath, game, vanilla);
                        // Extra: the line to say (null: not a Toolbox file); Data: the repaired bytes (null: install the mod's own)
                        made = new InstallCache.Made(r.Repaired ? bytes : null, r.Repaired ? XxHash64.HashToUInt64(bytes) : 0, r.WasToolbox && !r.Repaired ? r.Line : null);
                        InstallCache.Put(key, made);
                    }
                    if (made.Data is { } fixedBytes) { plan.Files[i] = new PlannedFile { RomfsPath = f.RomfsPath, Folder = f.Folder, Data = fixedBytes, KnownHash = made.Hash }; repaired.Add(f.RomfsPath); }
                    else if (made.Extra is string failed) plan.Warnings.Add($"{f.RomfsPath}: {failed}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { plan.Warnings.Add($"Couldn't check {f.RomfsPath} for a Switch Toolbox save: {e.Message}"); }
            }
            if (repaired.Count > 0) plan.Warnings.Add(ToolboxRepair.InstalledLine(repaired));
        }
        // every installed .zs file is packed the way the game reads it: the same zstd dictionary as the game's own file
        // (or its file type's). Older builds, Switch Toolbox saves and downloaded mods can differ; those are installed
        // repacked, and the mod's own copies are left as they are.
        if (game != null)
        using (InstallPhases.Time("plan: zstd checks"))
        {
            int repacked = 0;
            var repackedNames = new List<string>();
            for (int i = 0; i < plan.Files.Count; i++)
            {
                var f = plan.Files[i];
                if (!f.RomfsPath.EndsWith(".zs", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var head = f.Source != null ? InstallCache.FirstBytes(f.Source, StampOf(f.Source)) : f.Data;
                    if (head == null || !GameData.IsZstd(head)) continue;
                    uint? expected = GameData.StoredWithoutDictionary(f.RomfsPath) ? 0u : VanillaDictionary(vanilla, f.RomfsPath);
                    uint want = expected ?? game.CompressDictionaryId(f.RomfsPath);
                    if (GameData.FrameDictionaryId(head) == want) continue;
                    string key = f.Source != null ? $"repack|{f.RomfsPath}|{f.Source}|{Stamp(f.Source)}|{InstallCache.IdOf(game)}|{want}" : $"repack|{f.RomfsPath}|{f.DataHash:x}|{f.Data!.Length}|{InstallCache.IdOf(game)}|{want}";
                    if (!InstallCache.TryGet(key, out var made))
                    {
                        var raw = f.Source != null ? File.ReadAllBytes(f.Source) : f.Data!;
                        var repackedBytes = game.RepackIfWrongDictionary(raw, f.RomfsPath, want);
                        InstallCache.Put(key, made = new InstallCache.Made(repackedBytes, repackedBytes != null ? XxHash64.HashToUInt64(repackedBytes) : 0));
                    }
                    if (made.Data is { } fixedBytes)
                    { plan.Files[i] = new PlannedFile { RomfsPath = f.RomfsPath, Folder = f.Folder, Data = fixedBytes, KnownHash = made.Hash }; repacked++; repackedNames.Add(f.RomfsPath); }
                    else plan.Warnings.Add($"{f.RomfsPath} is packed with zstd dictionary {GameData.FrameDictionaryId(head)} but the game uses {want}; it couldn't be repacked, so the game may not read it.");
                }
                catch (Exception e) { plan.Warnings.Add($"Couldn't check the packing of {f.RomfsPath}: {e.Message}"); }
            }
            if (repacked > 0) plan.Warnings.Add($"{repacked} file(s) were packed differently from the game's own ({string.Join(", ", repackedNames.Take(4))}{(repacked > 4 ? ", …" : "")}); installed repacked the way the game reads them (the mod's copies are unchanged).");
        }
        return plan;

        (long, long) StampOf(string full) => stamps.TryGetValue(full, out var st) ? st : FileStamp(full);
        string Stamp(string full) { var (length, ticks) = StampOf(full); return $"{length}*{ticks}"; }
    }

    static (long Length, long Ticks) FileStamp(string file)
    {
        var fi = new FileInfo(file);
        return fi.Exists ? (fi.Length, fi.LastWriteTimeUtc.Ticks) : (-1, 0);
    }

    /// How a clash came out (kept with the merged bytes, see <see cref="InstallCache"/>).
    sealed record ClashOutcome(ClashKind Kind, string[] InnerOverrides, string? Warning)
    {
        /// The message lines one contributor's text overrides in another's (a message archive merged per line).
        public LineOverride[] Lines { get; init; } = [];
        /// Why an archive wasn't merged (see <see cref="Clash.NotMergedWhy"/>).
        public string? NotMergedWhy { get; init; }
        /// A game table installed whole: the losing mods' rows it doesn't have (see <see cref="Clash.Lost"/>).
        public (string Mod, string Id)[] Lost { get; init; } = [];
        /// A sound bank installed whole: the losing mods' sounds it doesn't have (see <see cref="Clash.LostSounds"/>).
        public (string Mod, string Id)[] LostSounds { get; init; } = [];
        /// A table or bank merged per row or sound: what a mod lost to a higher mod, by name.
        public PlanLoss[] Losses { get; init; } = [];
        /// A table or bank merged per row or sound: what each mod changes, in words ("A adds 1 row; B adds 1 row").
        public string? Merged { get; init; }
    }

    static bool HasFiles(string dir)
    {
        try { return Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // ------------------------------------------------------------------ the decision of a clash

    /// "entry (A over B)" of <see cref="Clash.InnerOverrides"/> as a loss: B lost entry to A. The names are matched
    /// against the clashing mods' (they may contain " (" or " over " themselves).
    static PlanLoss LossOf(string inner, IReadOnlyList<string> names)
    {
        foreach (var a in names)
            foreach (var b in names)
                if (a != b && inner.EndsWith($" ({a} over {b})", StringComparison.Ordinal)) return new PlanLoss(b, inner[..^($" ({a} over {b})".Length)], a);
        int at = inner.LastIndexOf(" (", StringComparison.Ordinal);
        return new PlanLoss(names.Count > 1 ? names[1] : "?", at > 0 ? inner[..at] : inner, names.Count > 0 ? names[0] : "?");
    }

    /// The plan's decision for a file more than one mod ships, from how the clash came out. <paramref name="said"/>:
    /// the warnings it puts on the plan (one per mod that lost rows or sounds of a file installed whole).
    static PlanDecision DecisionOf(Clash clash, ClashOutcome outcome, out List<string> said)
    {
        said = [];
        string rel = clash.RomfsPath;
        var kind = InstallPlanChecks.KindOf(rel);
        var names = clash.Mods.Select(m => m.Name).ToList();
        string all = names.Count == 2 ? $"{names[0]} and {names[1]}" : string.Join(", ", names);
        var losses = new List<PlanLoss>();
        string reason;
        var result = outcome.Kind switch { ClashKind.Identical => DecisionOutcome.Identical, ClashKind.MergedClean => DecisionOutcome.Merged, ClashKind.MergedWithOverrides => DecisionOutcome.MergedWithLosses, _ => DecisionOutcome.Winner };
        switch (outcome.Kind)
        {
            case ClashKind.Identical:
                reason = $"{all} ship the same bytes, so one copy is installed.";
                break;
            case ClashKind.MergedClean:
                reason = kind switch
                {
                    DecisionKind.RsdbPerRow => $"Merged row by row (by {RsdbTable.IdKey}) against the game's own table: {outcome.Merged}. No row is changed differently by two mods, so every mod's rows are in the game.",
                    DecisionKind.SoundBankPerCue => $"Merged sound by sound against the game's own bank: {outcome.Merged}. No sound is changed differently by two mods, so every mod's sounds are in the game.",
                    DecisionKind.TextPerLine => $"Merged line by line against the game's text: no line is changed by more than one of {all}, so all their lines apply.",
                    _ => $"Merged with the game's pack, file by file: {all} change different files inside it, so all their changes apply.",
                };
                break;
            case ClashKind.MergedWithOverrides:
                if (outcome.Losses.Length > 0) losses.AddRange(outcome.Losses);
                else
                {
                    losses.AddRange(outcome.Lines.Select(o => new PlanLoss(o.Loser, o.Reference, o.Winner.Who)));
                    losses.AddRange(outcome.InnerOverrides.Where(s => kind != DecisionKind.TextPerLine || !s.Contains(".msbt:", StringComparison.Ordinal)).Select(s => LossOf(s, names)));
                }
                reason = (kind switch
                         {
                             DecisionKind.RsdbPerRow => $"Merged row by row (by {RsdbTable.IdKey}) against the game's own table: {outcome.Merged}. ",
                             DecisionKind.SoundBankPerCue => $"Merged sound by sound against the game's own bank: {outcome.Merged}. ",
                             DecisionKind.TextPerLine => "Merged line by line against the game's text (the dialogue swap's line wins a line, then the mod higher in the load order's). ",
                             _ => "Merged with the game's pack, file by file. ",
                         }) +
                         $"{losses.Count} {(kind == DecisionKind.TextPerLine ? "line(s) or message file(s)" : Describe.Part(rel, losses.Count))} {(losses.Count == 1 ? "is" : "are")} changed differently by more than one mod, " +
                         $"and the higher one wins: {string.Join("; ", losses.Take(4).Select(l => $"{l.What} ({l.To} over {l.Mod})"))}{(losses.Count > 4 ? $"; and {losses.Count - 4} more" : "")}.";
                break;
            default:
                losses.AddRange(names.Skip(1).Select(n => new PlanLoss(n, "its whole copy", names[0])));
                losses.AddRange(outcome.Lost.Select(l => new PlanLoss(l.Mod, l.Id, names[0])));
                losses.AddRange(outcome.LostSounds.Select(l => new PlanLoss(l.Mod, l.Id, names[0])));
                reason = $"{names[0]}'s copy is installed whole, because it is highest in the load order; the other cop{(names.Count == 2 ? "y is" : "ies are")} not used." +
                         (outcome.NotMergedWhy != null ? $" It wasn't merged: {outcome.NotMergedWhy}." : kind == DecisionKind.WholeFile ? " A file of this kind is loaded whole by the game and can't be merged." : "");
                // a game table or a bank installed whole: what each losing mod changes that is not in the game
                foreach (var g in outcome.Lost.GroupBy(l => l.Mod))
                    said.Add($"{g.Key}: {g.Count()} row(s) it adds or changes in {clash.What} ({rel}) are lost, because {clash.Winner.Name}'s copy of the table is installed whole: " +
                             $"{string.Join(", ", g.Take(4).Select(l => l.Id))}{(g.Count() > 4 ? ", …" : "")}. The game doesn't get those entries (an event without its row never plays). " +
                             $"Turn off {g.Key} or {clash.Winner.Name}, or make both mods' Places/Talk changes in one mod.");
                foreach (var g in outcome.LostSounds.GroupBy(l => l.Mod))
                    said.Add($"{g.Key}: {g.Count()} sound(s) it changes in {clash.What} ({rel}) are lost, because {clash.Winner.Name}'s copy of the bank is installed whole: " +
                             $"{string.Join(", ", g.Take(4).Select(l => l.Id))}{(g.Count() > 4 ? ", …" : "")}. In game those sounds are {clash.Winner.Name}'s or the game's own. " +
                             $"Turn off {g.Key} or {clash.Winner.Name}, or set both mods' sounds in one mod on the Audio tab.");
                break;
        }
        return new PlanDecision
        {
            Resource = rel, Kind = kind, Mods = clash.Mods, Outcome = result,
            Winner = result is DecisionOutcome.Winner or DecisionOutcome.Identical ? clash.Winner : null,
            Losses = losses, Reason = reason, Clash = clash,
            Warning = said.Count > 0 ? string.Join(" ", said) : null,
        };
    }

    // ------------------------------------------------------------------ the decision on the player's body

    /// For each age whose body a mod that is on changes: the mods that change it and the one seen in game (the highest
    /// swap: its pack redirects the player to its own model, so Link's own body model isn't drawn; else the highest
    /// replacement of Link's body model). With more than one, the others' own files for that character
    /// (<see cref="InstallPlanChecks.IsBodyFile"/>: pack, cloth, face clips, cutscene archives, textures, voices) are
    /// left out of the install when that is provably the same as that mod being off for those files: the file is one
    /// the game has its own copy of (<paramref name="vanilla"/>), or one the shown mod ships too. So the game loads
    /// the shown mod's copy or its own, never a file made for another body. Without the game dump nothing can be
    /// shown to be the game's, so every file still installs (<see cref="BodyClash.StillInstalled"/> names them).
    internal static List<BodyClash> DecideBodies(IReadOnlyList<LibraryMod> enabled, IReadOnlyDictionary<LibraryMod, List<string>> shipped, VanillaStore? vanilla)
    {
        var res = new List<BodyClash>();
        foreach (var actor in new[] { "Player_Child", "Player_Adult" })
        {
            var sources = enabled.Select(m => BodyOf(m, shipped[m], actor)).OfType<BodySource>().ToList();
            if (sources.Count == 0) continue;
            var shown = sources.FirstOrDefault(s => s.IsSwap) ?? sources[0];
            var leftOut = new List<(string, string)>();
            var still = new List<(string, string)>();
            if (sources.Count > 1)
            {
                var winners = new HashSet<string>(shipped[shown.Mod], StringComparer.OrdinalIgnoreCase);
                foreach (var s in sources.Where(s => s != shown))
                    foreach (var f in shipped[s.Mod].Where(f => InstallPlanChecks.IsBodyFile(f, actor)).Order(StringComparer.Ordinal))
                        (vanilla != null && (vanilla.Exists(f) || winners.Contains(f)) ? leftOut : still).Add((s.Mod.Name, f));
            }
            res.Add(new BodyClash(actor, sources, shown) { LeftOut = leftOut, StillInstalled = still });
        }
        return res;
    }

    /// The plan's decision on the player's body of one age.
    static PlanDecision BodyDecision(BodyClash b, bool haveDump)
    {
        string who = b.Who;
        if (b.Sources.Count == 1)
            return new PlanDecision
            {
                Resource = b.Actor, Kind = DecisionKind.PlayerBody, Mods = [b.Shown.Mod], Outcome = DecisionOutcome.Only, Winner = b.Shown.Mod,
                Reason = $"{b.Shown.Words} is the only mod that is on that changes {who}'s body.",
            };
        var hidden = b.Hidden.ToList();
        string rule = b.Shown.IsSwap
            ? $"{b.Shown.Mod.Name} is the highest player swap of that age: a swap points the player at its own model ({b.Shown.Model}), so Link's own body model is not drawn"
            : $"{b.Shown.Mod.Name} is the highest mod in the load order that replaces Link's body model";
        string files =
            b.LeftOut.Count > 0
                ? $" {b.LeftOut.Count} file(s) the other mod{(hidden.Count == 1 ? "" : "s")} ship{(hidden.Count == 1 ? "s" : "")} for {who} are left out of the install (pack, cloth, face clips, cutscene archives, textures, voices: " +
                  $"{string.Join(", ", b.LeftOut.Take(4).Select(l => $"{l.RomfsPath} of {l.Mod}"))}{(b.LeftOut.Count > 4 ? $" and {b.LeftOut.Count - 4} more" : "")}). " +
                  $"Each is a file the game has its own copy of, or one {b.Shown.Mod.Name} ships too, so for those files the game gets exactly what it gets with {(hidden.Count == 1 ? "that mod" : "those mods")} off."
                : "";
        string kept =
            b.StillInstalled.Count > 0
                ? (haveDump
                      ? $" {b.StillInstalled.Count} file(s) made for the other bod{(hidden.Count == 1 ? "y" : "ies")} still install, because only that mod has them (the game has no such file to fall back to): "
                      : $" The game dump isn't set in Settings, so the studio can't tell which of the other mod{(hidden.Count == 1 ? "'s" : "s'")} files the game has its own copy of, and all {b.StillInstalled.Count} of them still install and land on {b.Shown.Mod.Name}'s body: ") +
                  $"{string.Join(", ", b.StillInstalled.Take(4).Select(l => $"{l.RomfsPath} of {l.Mod}"))}{(b.StillInstalled.Count > 4 ? $" and {b.StillInstalled.Count - 4} more" : "")}."
                : "";
        return new PlanDecision
        {
            Resource = b.Actor, Kind = DecisionKind.PlayerBody, Mods = b.Sources.Select(s => s.Mod).ToList(), Outcome = DecisionOutcome.Winner, Winner = b.Shown.Mod,
            Losses = hidden.Select(s => new PlanLoss(s.Mod.Name, $"{who}'s body", b.Shown.Mod.Name)).ToList(),
            LeftOut = b.LeftOut, StillInstalled = b.StillInstalled,
            Reason = $"{who}'s body is {b.Shown.Mod.Name}'s: {rule}.{files}{kept}",
            Warning = b.Warning,
        };
    }

    // ------------------------------------------------------------------ the player's body, per age

    static readonly System.Text.RegularExpressions.Regex SwapModel = new(@"^Model/[^/]+\.(Player_[^./]+_(Child|Adult))(_Goron|_Zora)?\.bfres\.zs$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// "Player_Child" for Model/Player_Child.Player_Child.bfres.zs (Link's own body model of that age), else null.
    internal static string? BodyModelActor(string romfsPath) =>
        romfsPath is "Model/Player_Child.Player_Child.bfres.zs" ? "Player_Child" : romfsPath is "Model/Player_Adult.Player_Adult.bfres.zs" ? "Player_Adult" : null;

    /// How a mod's files change the player's body of an age (Player_Child, Player_Adult): a replacement of Link's own
    /// model, a player swap's model (Model/&lt;npc&gt;.Player_&lt;Name&gt;_&lt;Age&gt;.bfres.zs), or not at all (null).
    internal static BodySource? BodyOf(LibraryMod m, IEnumerable<string> files, string actor)
    {
        string age = actor["Player_".Length..];
        string? swap = null; bool body = false;
        foreach (var f in files)
        {
            if (BodyModelActor(f) == actor) body = true;
            else if (swap == null && SwapModel.Match(f) is { Success: true } mm && mm.Groups[2].Value == age) swap = mm.Groups[1].Value;
        }
        return swap != null ? new BodySource(m, swap) : body ? new BodySource(m, null) : null;
    }

    // ------------------------------------------------------------------ game tables (RSDB)

    /// The rows each losing copy of a game table adds or changes (against the game's) that the winner's copy
    /// (<paramref name="copies"/>[0]) doesn't have as it is: what installing the winner's table whole leaves out.
    internal static List<(string Mod, string Id)> LostRows(string rel, byte[] vanillaRaw, IReadOnlyList<byte[]> copies, IReadOnlyList<string> modNames, Func<byte[], byte[]> plain)
    {
        Dictionary<string, object?> Rows(byte[] raw)
        {
            if (Schedule.BymlDoc.Parse(plain(raw)) is not List<object?> list) throw new InvalidDataException($"{rel} is not a list of rows.");
            var d = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var r in list) if (RsdbTable.IdOf(r) is { } id) d.TryAdd(id, r);
            return d;
        }
        var van = Rows(vanillaRaw);
        var win = Rows(copies[0]);
        var lost = new List<(string, string)>();
        for (int i = 1; i < copies.Count; i++)
            foreach (var (id, row) in Rows(copies[i]))
            {
                if (van.TryGetValue(id, out var v) && Schedule.BymlDoc.DeepEqual(v, row)) continue;   // the game's row, unchanged
                if (win.TryGetValue(id, out var w) && Schedule.BymlDoc.DeepEqual(w, row)) continue;   // the winner has it too
                lost.Add((modNames[i], id));
            }
        return lost;
    }

    /// Two or more mods ship the same file: one copy if they are the same, else the pack merged with the game's (an
    /// archive the game has), else the copy highest in the load order.
    static InstallCache.Made SolveClash(string rel, List<(LibraryMod Mod, string Full)> list, GameData? game, VanillaStore? vanilla)
    {
        var bytes = list.Select(x => File.ReadAllBytes(x.Full)).ToList();
        if (bytes.Skip(1).All(b => b.AsSpan().SequenceEqual(bytes[0])))
            return new InstallCache.Made(null, 0, new ClashOutcome(ClashKind.Identical, [], null));
        string? warning = null, why = null;
        var names = list.Select(x => x.Mod.Name).ToList();
        if (IsArchive(rel))
        {
            byte[]? van = null;
            if (game == null) why = "the size-table data isn't set in Settings, so the archive couldn't be merged with the game's";
            else if (vanilla == null) why = "the game dump isn't set in Settings, so the archive couldn't be merged with the game's";
            else if ((van = vanilla.Read(rel)) == null) why = "the game has no such archive, so there is nothing to merge it against";
            if (van != null)
            {
                var overrides = new List<string>();
                try
                {
                    var lines = new List<LineOverride>();
                    byte[] merged;
                    if (DialogueStore.ArchiveLanguage(rel) != null)
                    {
                        // a message archive: the game text module's kept merge, the one the Talk tab shows as "in the game"
                        var text = GameText.Merged(game!, vanilla!, rel, list.Select(x => (x.Mod.Name, x.Mod.Folder)).ToList());
                        merged = text.Packed(game!); overrides.AddRange(text.InnerOverrides); lines.AddRange(text.Overrides);
                    }
                    else merged = MergeArchive(rel, van, bytes, names, game!, overrides, list.Select(x => x.Mod.Folder).ToList(), lines);
                    return new InstallCache.Made(merged, XxHash64.HashToUInt64(merged),
                        new ClashOutcome(overrides.Count == 0 ? ClashKind.MergedClean : ClashKind.MergedWithOverrides, [.. overrides], null) { Lines = [.. lines] });
                }
                catch (Exception e)
                {
                    why = "the merge failed";
                    warning = $"Couldn't merge {rel} ({e.Message}), so only {names[0]}'s copy is installed (it is highest in the load order); {string.Join(", ", names.Skip(1))}'s changes to it are left out.";
                }
            }
        }
        // tables and banks are stored with no zstd dictionary, so the game dump alone is enough to read and pack them
        byte[] Plain(byte[] raw) => !GameData.IsZstd(raw) ? raw : game != null ? game.Decompress(raw, rel) : Containers.GameZstd.Dictionaryless.Decompress(raw);
        byte[] Packed(byte[] plain) => !rel.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) ? plain : game != null ? game.Compress(plain, rel) : Containers.GameZstd.Dictionaryless.Compress(plain, rel);
        static string Changes(string mod, int added, int changed, int removed, string one) =>
            $"{mod} " + (added + changed + removed == 0 ? $"changes no {one}" : string.Join(", ", new[] { added > 0 ? $"adds {added}" : null, changed > 0 ? $"changes {changed}" : null, removed > 0 ? $"takes out {removed}" : null }.OfType<string>()) + $" {one}{(added + changed + removed == 1 ? "" : "s")}");

        // a game table (RSDB): merged per row, by __RowId, three ways against the game's own table. A row two mods
        // change differently goes to the higher mod, and the loss is recorded by row id.
        (string, string)[] lost = [];
        if (RsdbMerge.IsTable(rel))
        {
            byte[]? table = null;
            if (vanilla == null) why = "the game dump isn't set in Settings, so the table couldn't be merged with the game's row by row";
            else if ((table = vanilla.Read(rel)) == null) why = "the game has no such table, so there is nothing to merge it against";
            if (table != null)
            {
                try
                {
                    var m = RsdbMerge.Merge(rel, Plain(table), bytes.Select(Plain).ToList(), names);
                    var packed = Packed(m.Plain);
                    return new InstallCache.Made(packed, XxHash64.HashToUInt64(packed),
                        new ClashOutcome(m.Losses.Count == 0 ? ClashKind.MergedClean : ClashKind.MergedWithOverrides, [.. m.Losses.Select(l => $"{l.What} ({l.To} over {l.Mod})")], null)
                        {
                            Losses = [.. m.Losses],
                            Merged = string.Join("; ", m.Changes.Select(c => Changes(c.Mod, c.Added.Count, c.Changed.Count, c.Removed.Count, "row"))),
                        });
                }
                catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or OverflowException or KeyNotFoundException)
                {
                    why = $"the table couldn't be merged row by row ({e.Message})";
                    // installed whole: the rows the other mods add are named
                    try { lost = [.. LostRows(rel, table, bytes, names, Plain)]; }
                    catch (Exception e2) when (e2 is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or OverflowException) { }
                }
            }
        }
        // a sound bank: merged per sound (cue) against the game's own bank, the same way
        (string, string)[] lostSounds = [];
        if (SoundBankMerge.IsBank(rel))
        {
            byte[]? bank = null;
            if (vanilla == null) why = "the game dump isn't set in Settings, so the bank couldn't be merged with the game's sound by sound";
            else if ((bank = vanilla.Read(rel)) == null) why = "the game has no such bank, so there is nothing to merge it against";
            if (bank != null)
            {
                List<byte[]>? plain = null;
                try
                {
                    plain = bytes.Select(Plain).ToList();
                    var m = SoundBankMerge.Merge(rel, Plain(bank), plain, names);
                    var packed = Packed(m.Plain);
                    return new InstallCache.Made(packed, XxHash64.HashToUInt64(packed),
                        new ClashOutcome(m.Losses.Count == 0 ? ClashKind.MergedClean : ClashKind.MergedWithOverrides, [.. m.Losses.Select(l => $"{l.What} ({l.To} over {l.Mod})")], null)
                        {
                            Losses = [.. m.Losses],
                            Merged = string.Join("; ", m.Changes.Select(c => Changes(c.Mod, 0, c.Cues.Count, 0, "sound"))),
                        });
                }
                catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or OverflowException or ZstdSharp.ZstdException)
                {
                    why = $"the bank couldn't be merged sound by sound ({e.Message})";
                    try { if (plain != null) lostSounds = [.. SoundBankMerge.LostWhole(Plain(bank), plain, names).Select(l => (l.Mod, l.What))]; }
                    catch (Exception e2) when (e2 is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or OverflowException) { }
                }
            }
        }
        return new InstallCache.Made(null, 0, new ClashOutcome(ClashKind.Overridden, [], warning) { NotMergedWhy = why, Lost = lost, LostSounds = lostSounds });
    }

    /// The game's dictionary per file, shared by every Studio: keyed by the dump (<see cref="DumpKey"/>) and the path,
    /// so another dump never answers from this one's entries.
    static readonly Dictionary<(string Dump, string Rel), uint?> VanillaDictCache = new();

    /// Identifies the game dump the way <see cref="Studio.DumpKey"/> does (the same for every Studio on the same files).
    internal static string DumpKey(VanillaStore vanilla) => vanilla.Key;

    /// The zstd dictionary the game's own copy of a file uses, or null when the game has no such file (or stores it
    /// unpacked). A file that couldn't be read is not remembered: it is tried again next time.
    internal static uint? VanillaDictionary(VanillaStore? vanilla, string rel)
    {
        if (vanilla == null) return null;
        var key = (DumpKey(vanilla), rel);
        lock (VanillaDictCache)
        {
            if (VanillaDictCache.TryGetValue(key, out var c)) return c;
            // one dump's answers at a time: another dump's are dropped (the cache used to grow with every dump used)
            if (VanillaDictCache.Count > 0 && VanillaDictCache.Keys.First().Dump != key.Item1) VanillaDictCache.Clear();
        }
        uint? id = null;
        // the frame header is all that is needed: the first bytes, not the whole file
        try { if (vanilla.Exists(rel) && vanilla.ReadHead(rel, 32) is { } raw && GameData.IsZstd(raw)) id = GameData.FrameDictionaryId(raw); }
        catch { return null; }   // a failure is never cached
        lock (VanillaDictCache) VanillaDictCache[key] = id;
        return id;
    }

    /// Three-way merge of a SARC: every mod's changes relative to vanilla are applied, lowest priority first,
    /// so a higher-priority mod wins only where two mods touched the same inner file. In a message archive
    /// (Mals/&lt;Lang&gt;.Product.N.sarc.zs) a message file that more than one mod changes is merged line by line instead
    /// (<see cref="GameText.MergeMessages"/>: the dialogue swap's lines, then the higher mod's, win a line two of them
    /// change), and <paramref name="lineOverrides"/> gets the lines that were decided so. A file only one mod changes
    /// is that mod's copy, byte for byte, as before.
    static byte[] MergeArchive(string rel, byte[] vanillaRaw, List<byte[]> modRaw, List<string> modNames, GameData game, List<string> innerOverrides,
                               List<string>? modRoots = null, List<LineOverride>? lineOverrides = null, bool compress = true)
    {
        var van = Containers.GameSarc.Open(game.Decompress(vanillaRaw, rel));
        var result = van.Entries.ToDictionary(e => e.Name, e => e, StringComparer.Ordinal);
        // who last changed each inner file, and to what (null: taken out): two mods making the same change don't clash
        var touchedBy = new Dictionary<string, (string Mod, byte[]? Data)>(StringComparer.Ordinal);
        // a message archive: the copies of each message file the mods change, lowest priority first (null: taken out)
        string? language = DialogueStore.ArchiveLanguage(rel);
        var messages = language != null ? new Dictionary<string, List<(int Mod, byte[]? Data)>>(StringComparer.Ordinal) : null;
        for (int i = modRaw.Count - 1; i >= 0; i--)
        {
            var sarc = Containers.GameSarc.Open(game.Decompress(modRaw[i], rel));
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in sarc.Entries)
            {
                names.Add(e.Name);
                var v = van[e.Name];
                if (v != null && v.Data.AsSpan().SequenceEqual(e.Data)) continue;
                Touch(e.Name, modNames[i], e.Data);
                result[e.Name] = e;
                if (messages != null && v != null && e.Name.EndsWith(".msbt", StringComparison.OrdinalIgnoreCase)) Copy(e.Name, i, e.Data);
            }
            foreach (var v in van.Entries)
                if (!names.Contains(v.Name)) { Touch(v.Name, modNames[i], null); result.Remove(v.Name); if (messages != null) Copy(v.Name, i, null); }
        }
        if (messages != null)
        {
            // each mod's swap record is read once per archive, and only when a message file is merged (it used to be
            // read again for every message file: about 620 reads of a 150 KB JSON per language, TXT-B4)
            var swaps = new Dictionary<int, SwapTextRecord>();
            SwapTextRecord? Swap(int i) => modRoots == null || i >= modRoots.Count ? null : swaps.TryGetValue(i, out var r) ? r : swaps[i] = SwapTextRecord.Read(modRoots[i]);
            foreach (var (member, copies) in messages)
            {
                // one mod's file, or one taken out: as before (the load order's winner, whole)
                if (copies.Count < 2 || copies.Any(c => c.Data == null) || !result.TryGetValue(member, out var winner) || van[member] is not { } gameEntry) continue;
                var found = new List<LineOverride>();
                byte[]? merged;
                try
                {
                    // lowest priority first: the last mod in the load order is the first copy
                    var ordered = copies.OrderByDescending(c => c.Mod).Select(c => new GameText.Copy(modNames[c.Mod], c.Data!, Swap(c.Mod))).ToList();
                    merged = GameText.MergeMessages(language!, member, gameEntry.Data, ordered, found);
                }
                catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or OverflowException) { merged = null; }
                if (merged == null) continue;   // the copies differ only outside the text (or one can't be read): the winner's, whole
                result[member] = winner with { Data = merged };
                innerOverrides.RemoveAll(s => s.StartsWith(member + " (", StringComparison.Ordinal));
                foreach (var o in found) innerOverrides.Add($"{member}:{o.Label} ({o.Winner.Mod} over {o.Loser})");
                lineOverrides?.AddRange(found);
            }
        }
        var outSarc = new SarcFile { HashKey = van.HashKey, BigEndian = van.BigEndian };
        outSarc.Entries.AddRange(result.Values.OrderBy(e => e.Name, StringComparer.Ordinal));
        var plain = outSarc.Write();
        bool compressed = compress && rel.EndsWith(".zs", StringComparison.OrdinalIgnoreCase);
        return compressed ? game.Compress(plain, rel) : plain;

        void Touch(string entry, string mod, byte[]? data)
        {
            // Applied lowest priority first, so the latest toucher is the winner. A change byte for byte the same as the
            // one before it (or both taking the file out) loses nothing: not an override.
            if (touchedBy.TryGetValue(entry, out var prev) && prev.Mod != mod && !(prev.Data == null ? data == null : data != null && prev.Data.AsSpan().SequenceEqual(data)))
            {
                innerOverrides.RemoveAll(s => s.StartsWith(entry + " (", StringComparison.Ordinal));
                innerOverrides.Add($"{entry} ({mod} over {prev.Mod})");
            }
            touchedBy[entry] = (mod, data);
        }

        void Copy(string member, int mod, byte[]? data)
        {
            if (!messages!.TryGetValue(member, out var l)) messages[member] = l = [];
            l.Add((mod, data));
        }
    }

    /// The message archive as this file's own archive merge makes it from these mods' copies (priority order, winner
    /// first), unpacked. <paramref name="lineOverrides"/>: the lines one mod's copy overrides in another's.
    /// The install takes a message archive from the game text module's kept merge instead
    /// (<see cref="GameText.Merged(GameData, VanillaStore, string, IReadOnlyList{ValueTuple{string, string}})"/>, in
    /// <see cref="SolveClash"/>): this stays as the reference the tests compare that merge with, byte for byte
    /// (FinalIntegrationTextTests). Nothing in the app calls it.
    internal static byte[] MergeMessageArchive(string rel, byte[] vanillaRaw, List<byte[]> modRaw, List<string> modNames, List<string> modRoots, GameData game, List<LineOverride> lineOverrides) =>
        MergeArchive(rel, vanillaRaw, modRaw, modNames, game, [], modRoots, lineOverrides, compress: false);

    // ------------------------------------------------------------------ one comparison: Diff -> Pending / Deploy

    /// Everything an install would do to one target, worked out without changing anything. <see cref="Pending"/>
    /// counts these actions and <see cref="Deploy"/> executes them, so the "changes waiting" number and the install
    /// can't disagree. Cheap: sizes and times are compared; only an in-memory (merged or repacked) file whose
    /// installed copy isn't the one the studio recorded writing is read back and hashed.
    public static InstallDiff Diff(DeployPlan plan, DeployTarget target, GameData? game = null, int version = 0, bool forceSizeTable = false) =>
        Diff(plan, target, game, version, forceSizeTable, null);

    /// <paramref name="sources"/>: the mods' folders as already walked (null: walked here).
    internal static InstallDiff Diff(DeployPlan plan, DeployTarget target, GameData? game, int version, bool forceSizeTable, FileStamps? sources)
    {
        using var phase = InstallPhases.Time("diff");
        var d = new InstallDiff { Target = target };
        var t = target;
        var manifestPath = Path.Combine(t.Path, ManifestName);
        if (File.Exists(manifestPath))
        {
            try { d.Manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath)) ?? new(); }
            catch (JsonException)
            {
                // unreadable: nothing is known to be the studio's, so nothing already there is deleted
                d.Warnings.Add($"{t.Name}: the studio's record of what it installed ({ManifestName}) can't be read. Folders already there are treated as not installed by the studio: nothing in them is deleted.");
            }
        }
        var manifest = d.Manifest;
        // an emulator reads each mod from a folder of its own in the game's folder (…\<title id>\<mod>\romfs): a romfs
        // or exefs put straight into the game's folder (an unzipped export, a mod copied by hand) is ignored by it
        if (t.Layout is TargetLayout.Eden or TargetLayout.Ryujinx)
            foreach (var bare in new[] { "romfs", "exefs" })
                if (Directory.Exists(Path.Combine(t.Path, bare)))
                    d.Warnings.Add(BareFolderWarning(t, bare));
        // Only folders this library put here are the studio's to change. A record written from another library
        // (a test or a second library on the same emulator), or one from before libraries were recorded, is trusted
        // only for the folders this library has mods for; the rest are left where they are, with a warning.
        bool sameLibrary = plan.LibraryRoot == null ||
                           (manifest.Library != null && Path.TrimEndingDirectorySeparator(manifest.Library).Equals(plan.LibraryRoot, StringComparison.OrdinalIgnoreCase));
        // a recomp leaves out a folder whose name starts with '_' or '-': such a mod goes in under its name without them
        var installAs = RecompTargets.ProcessesFor(t).Length > 0 ? RecompNames(plan) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string As(string folder) => installAs.TryGetValue(folder, out var to) ? to : folder;
        var libraryFolders = installAs.Count == 0 ? plan.LibraryFolders : plan.LibraryFolders.Concat(installAs.Values).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Ours(string folder) => sameLibrary || folder == MergedFolder || folder == RestblFolder || libraryFolders.Contains(folder);
        // left by another library: stays the other library's (named until it is gone), unless this library has a mod by that name
        foreach (var f in manifest.Folders.Where(f => !Ours(f)).Concat((manifest.Others ?? []).Where(f => !libraryFolders.Contains(f))).Distinct(StringComparer.OrdinalIgnoreCase))
            if (Directory.Exists(Path.Combine(t.Path, f))) d.Others.Add(f);
        // a folder another library's install left alone because it was this library's (recorded as one of its
        // "others"): this library's again
        manifest.Folders = manifest.Folders.Where(Ours).Concat((manifest.Others ?? []).Where(f => libraryFolders.Contains(f))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (d.Others.Count > 0)
            d.Warnings.Add($"{t.Name}: {string.Join(", ", d.Others.Take(6).Select(f => $"'{f}'"))}{(d.Others.Count > 6 ? $" and {d.Others.Count - 6} more" : "")} " +
                           $"{(d.Others.Count == 1 ? "was" : "were")} installed from {(manifest.Library != null && !sameLibrary ? "another mod library (" + manifest.Library + ")" : "a library the studio can't tell is this one")}. " +
                           "The studio leaves them in place (they are still loaded by the game); delete them from the emulator folder by hand if they shouldn't be there.");
        // the studio's own folders (merged archives, the size table) are its own whatever any record says: their names
        // are reserved. A merged folder that no record named (another tool's or an older install's) used to be kept
        // as someone else's, still holding packs merged with mods that were gone.
        bool Owned(string folder) => folder.Equals(MergedFolder, StringComparison.OrdinalIgnoreCase) || folder.Equals(RestblFolder, StringComparison.OrdinalIgnoreCase)
                                     || manifest.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase);
        var wanted = d.Wanted;
        foreach (var g in plan.Files.GroupBy(f => As(f.Folder), StringComparer.OrdinalIgnoreCase)) wanted[g.Key] = g.ToList();
        // every mod that is on keeps its folder, also when each of its files is installed through another folder (a
        // higher mod's copy, the merged archives): it used to be removed as "switched off" while it was on
        foreach (var m in plan.Enabled) wanted.TryAdd(As(FolderName(m)), []);

        // Folders in the target that the studio doesn't own but that ship files we also install.
        using (InstallPhases.Time("diff: other folders"))
        if (Directory.Exists(t.Path))
            foreach (var dir in Directory.EnumerateDirectories(t.Path))
            {
                string name = Path.GetFileName(dir);
                if (Owned(name) || wanted.ContainsKey(name) || name == RestblFolder) continue;
                var romfs = Path.Combine(dir, "romfs");
                if (!Directory.Exists(romfs)) continue;
                var theirs = Directory.EnumerateFiles(romfs, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(romfs, f).Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // a copy byte for byte the same as the one the studio installs is no clash: whichever loads, it's the same
                var overlap = plan.Files.Where(f => theirs.Contains(f.RomfsPath) && !SameAsPlanned(f, Path.Combine(romfs, f.RomfsPath.Replace('/', Path.DirectorySeparatorChar))))
                    .Select(f => f.RomfsPath).ToList();
                if (overlap.Count > 0)
                    d.Warnings.Add($"'{name}' in {t.Name} isn't managed by the studio and has its own copy of {overlap.Count} file(s) the studio installs ({string.Join(", ", overlap.Take(3).Select(Describe.Path))}{(overlap.Count > 3 ? ", …" : "")}). " +
                                   $"{t.Name} loads both, and the load order doesn't decide which the game gets. Import '{name}' into the library so the studio can sort it out, or delete it from {t.Path} if you don't use it.");
                if (theirs.FirstOrDefault(r => r.StartsWith("System/Resource/ResourceSizeTable", StringComparison.OrdinalIgnoreCase)) is { } own)
                    d.Warnings.Add($"'{name}' in {t.Name} isn't managed by the studio and ships its own size table (romfs/{own}). It can replace the studio's merged one, and then the grown files of your mods may not load. " +
                                   $"Import '{name}' into the library (its table is left out then), or delete that file from it.");
            }

        // code patches: mods with an exefs/ folder install it next to their romfs (code-patch-only mods too)
        var exefsMods = plan.Enabled.Where(m => Directory.Exists(Path.Combine(m.Folder, "exefs"))).ToList();
        foreach (var m in exefsMods) if (!wanted.ContainsKey(As(FolderName(m)))) wanted[As(FolderName(m))] = [];

        // the recomps' loader (Ocarina Reborn, Hookshot) leaves out a mod folder whose name starts with '_' or '-'
        // ("is off"): such a mod is installed without them (RecompNames); one that can't be (that name is another
        // mod's) would be copied and counted as installed, and never loaded
        if (RecompTargets.ProcessesFor(t).Length > 0 && wanted.Keys.Where(f => f.StartsWith('_') || f.StartsWith('-')).Order(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } off)
            d.Warnings.Add($"{t.Name} doesn't load a mod whose folder name starts with '_' or '-', so {string.Join(", ", off.Select(f => $"'{f}'"))} won't be in the game. Rename it in the library.");

        // Longshot 3.2's own list of the mods (mods.json, its Mods tab): a mod switched off there, or the merged folder
        // not loading last. Read only: the list is the player's, never written here
        d.Warnings.AddRange(RecompTargets.ModsListWarnings(t, wanted.Keys.Concat([MergedFolder, RestblFolder]).Where(f => f != MergedFolder || plan.Files.Any(x => x.Folder == MergedFolder)).ToList(), MergedFolder, RestblFolder));

        // A folder we are about to install into that already exists but isn't ours (a mod installed by hand under the
        // same name): its other files are never deleted, only ours are written; the user is told.
        var foreign = d.Foreign;
        foreach (var f in wanted.Keys.Where(f => Directory.Exists(Path.Combine(t.Path, f)) && !Owned(f))) foreign.Add(f);
        foreach (var f in foreign)
            d.Warnings.Add($"'{f}' in {t.Name} already existed and wasn't installed by the studio; its own files are kept (nothing in it is deleted). Rename one of them to keep them apart.");

        // installed folders the plan no longer has (a mod switched off, renamed or deleted), and a merged folder
        // nothing is merged into now, recorded or not
        var installed = manifest.Folders.ToList();
        if (Directory.Exists(Path.Combine(t.Path, MergedFolder)) && !installed.Contains(MergedFolder, StringComparer.OrdinalIgnoreCase)) installed.Add(MergedFolder);
        foreach (var old in installed.Where(f => !wanted.ContainsKey(f) && f != RestblFolder))
        {
            var p = Path.Combine(t.Path, old);
            if (Directory.Exists(p)) d.Actions.Add(new InstallAction(InstallStep.RemoveFolder, old, p, $"remove {old}"));
        }

        var stamp = new XxHash64();
        void Stamp(string s) => stamp.Append(System.Text.Encoding.UTF8.GetBytes(s + "\n"));
        Stamp("v" + version);

        // sizes and times come from one walk of each folder (each mod's romfs, each installed romfs) instead of asking
        // for every file twice per target: the same values, a fraction of the calls (the install check runs often).
        // Walked once for all targets when the caller already did (DiffAll, or an install that has just made the plan)
        sources ??= WalkSources(plan);

        using (InstallPhases.Time("diff: compare"))
        foreach (var (folder, files) in wanted.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            string romfs = Path.Combine(t.Path, folder, "romfs");
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var there = new FileStamps();
            bool walked = there.Walk(romfs);
            foreach (var f in files)
            {
                string dest = Path.Combine(romfs, f.RomfsPath.Replace('/', Path.DirectorySeparatorChar));
                keep.Add(Path.GetFullPath(dest));
                var di = walked ? there.Find(dest) : FileStamps.Missing;
                bool same;
                if (f.Source != null)
                {
                    var si = sources.Get(f.Source);
                    Stamp($"{folder}|{f.RomfsPath}|{(si.Exists ? si.Length : -1)}|{(si.Exists ? si.LastWriteTimeUtc.Ticks : 0)}");
                    same = di.Exists && si.Exists && di.Length == si.Length && di.LastWriteTimeUtc == si.LastWriteTimeUtc;
                }
                else
                {
                    // merged and repacked files exist only in memory: compared by content. The copy the studio
                    // recorded writing (same size and time since) is known by its hash and isn't read again.
                    Stamp($"{folder}|{f.RomfsPath}|{f.Data!.Length}|{f.DataHash:x}");
                    same = di.Exists && di.Length == f.Data.Length &&
                           (manifest.Data != null && manifest.Data.TryGetValue(DataKey(folder, f.RomfsPath), out var rec) && rec.Length == di.Length && rec.Ticks == di.LastWriteTimeUtc.Ticks
                               ? rec.Hash == f.DataHash
                               : XxHash64.HashToUInt64(File.ReadAllBytes(dest)) == f.DataHash);
                }
                if (same) d.Unchanged++;
                else d.Actions.Add(new InstallAction(InstallStep.CopyFile, folder, dest, f.Note != null ? $"{(di.Exists ? "update" : "install")} {f.Note} ({folder}/{f.RomfsPath})" : $"{(di.Exists ? "replace" : "copy")} {folder}/{f.RomfsPath}", f));
            }
            // files in a folder the studio installed that the plan no longer has (a cleared import, a deleted texture)
            if (walked && !foreign.Contains(folder))
                foreach (var stale in there.Files.Where(x => !keep.Contains(Path.GetFullPath(x))))
                    d.Actions.Add(new InstallAction(InstallStep.DeleteFile, folder, stale, $"remove {folder}/{Path.GetRelativePath(romfs, stale).Replace('\\', '/')}"));
        }

        foreach (var m in exefsMods)
        {
            string folder = As(FolderName(m)), src = Path.Combine(m.Folder, "exefs"), dst = Path.Combine(t.Path, folder, "exefs");
            var keepEx = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
            {
                string rel = Path.GetRelativePath(src, f), dest = Path.Combine(dst, rel);
                keepEx.Add(Path.GetFullPath(dest));
                var si = new FileInfo(f); var di = new FileInfo(dest);
                Stamp($"{folder}|exefs/{rel}|{si.Length}|{si.LastWriteTimeUtc.Ticks}");
                if (di.Exists && di.Length == si.Length && di.LastWriteTimeUtc == si.LastWriteTimeUtc) { d.Unchanged++; continue; }
                d.Actions.Add(new InstallAction(InstallStep.CopyPatch, folder, dest, $"{(di.Exists ? "replace" : "copy")} {m.Name}'s exefs/{rel.Replace('\\', '/')}", Source: f));
            }
            if (Directory.Exists(dst) && !foreign.Contains(folder))
                foreach (var stale in Directory.EnumerateFiles(dst, "*", SearchOption.AllDirectories).Where(x => !keepEx.Contains(Path.GetFullPath(x))))
                    d.Actions.Add(new InstallAction(InstallStep.DeletePatch, folder, stale, $"remove {m.Name}'s exefs/{Path.GetRelativePath(dst, stale).Replace('\\', '/')}"));
        }
        // a mod that no longer has code patches: its installed exefs/ goes
        foreach (var folder in wanted.Keys)
        {
            var ex = Path.Combine(t.Path, folder, "exefs");
            if (Directory.Exists(ex) && !foreign.Contains(folder) && !exefsMods.Any(m => As(FolderName(m)).Equals(folder, StringComparison.OrdinalIgnoreCase)))
                d.Actions.Add(new InstallAction(InstallStep.RemovePatchFolder, folder, ex, $"remove {folder}'s old exefs"));
        }

        // One size table (RESTBL) for everything installed. It is worked out from the installed files, so it is due
        // whenever anything above changes; and when nothing does, by what the last install recorded: the plan it was
        // built for (file sizes, times, game version) and the table file it wrote.
        d.TableStamp = Convert.ToHexString(stamp.GetCurrentHash());
        string restblDir = Path.Combine(t.Path, RestblFolder);
        if (wanted.Count == 0)
        {
            if (Directory.Exists(restblDir)) d.Actions.Add(new InstallAction(InstallStep.SizeTable, RestblFolder, restblDir, "remove the size table (no mod is installed)"));
        }
        else if (game == null)
        {
            // without the RESTBL data the table can't be worked out. The one already installed is left alone:
            // removing it while grown files stay installed makes the game refuse them. Said only when the table is
            // due: nothing changed since a table built for exactly these files is no reason to warn
            // (Longshot 3.1+ works out the size table itself: nothing to warn about there)
            if (!RecompTargets.BuildsOwnSizeTable(t) && (d.Actions.Count > 0 || manifest.Table?.Stamp != d.TableStamp))
                d.Warnings.Add($"{t.Name}: the size table was not rebuilt: it is made from your game dump or the RESTBL Calculator's data, and neither is set in Settings. The previous one is left as it is; files that grew since may not load until it is rebuilt: set your game dump and install again.");
        }
        else
        {
            var rec = manifest.Table;
            string? why = forceSizeTable ? "rebuild the size table"
                : d.Actions.Count > 0 ? "rebuild the size table for the changed files"
                : rec == null ? null   // installed before the studio recorded its tables: can't be told cheaply, left as it is
                : rec.Stamp != d.TableStamp ? "rebuild the size table (the installed one was built for other files or another game version)"
                : rec.File != null && !File.Exists(Path.Combine(restblDir, "romfs", "System", "Resource", rec.File)) ? "write the size table (the installed one is missing)"
                : null;
            if (why != null) d.Actions.Add(new InstallAction(InstallStep.SizeTable, RestblFolder, restblDir, why));
        }
        return d;
    }

    static string DataKey(string folder, string romfsPath) => folder + "/" + romfsPath;

    /// The install check's words for a romfs/ or exefs/ folder lying straight in an emulator's game folder.
    internal static string BareFolderWarning(DeployTarget t, string bare) =>
        $"{t.Name}: the {bare} folder in {t.Path} is not inside a mod folder, so the emulator ignores it. " +
        $"Make a folder for the mod there (for example {Path.Combine(t.Path, "My mod")}) and move {bare} into it, or import it into the library (Mods › Import) so the studio installs it.";

    /// Whether <paramref name="file"/> holds byte for byte what the plan installs for <paramref name="f"/> (the sizes
    /// first: only same-sized copies are read).
    static bool SameAsPlanned(PlannedFile f, string file)
    {
        try
        {
            var fi = new FileInfo(file);
            if (!fi.Exists) return false;
            if (f.Data != null) return fi.Length == f.Data.Length && File.ReadAllBytes(file).AsSpan().SequenceEqual(f.Data);
            if (f.Source == null) return false;
            var si = new FileInfo(f.Source);
            return si.Exists && si.Length == fi.Length && File.ReadAllBytes(file).AsSpan().SequenceEqual(File.ReadAllBytes(f.Source));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// The folder names a recomp target gets for this library's mods: a name starting with '_' or '-' (the recomps'
    /// loader leaves such a folder out as "off") without them, "_Example" -> "Example".
    /// Not when that name is another mod's, or two mods would get the same one: those keep their names (and the
    /// warning). Emulators load any name; their folders are never renamed.
    internal static Dictionary<string, string> RecompNames(DeployPlan plan)
    {
        var names = plan.LibraryFolders.Concat(plan.Enabled.Select(FolderName)).Concat(plan.Files.Select(f => f.Folder))
            .Where(f => f != MergedFolder && f != RestblFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in names.Where(n => n.StartsWith('_') || n.StartsWith('-')).GroupBy(n => n.TrimStart('_', '-'), StringComparer.OrdinalIgnoreCase))
        {
            string to = g.Key.Trim();
            if (to.Length == 0 || to.StartsWith('.') || g.Count() > 1 || names.Contains(to, StringComparer.OrdinalIgnoreCase)) continue;
            res[g.First()] = to;
        }
        return res;
    }

    /// Sizes and times of the files under some folders, each folder read in one walk (the directory listing carries
    /// them). A file outside the walked folders is asked about on its own, as before.
    internal sealed class FileStamps
    {
        public static readonly FileInfoLite Missing = new(false, 0, default);
        readonly Dictionary<string, FileInfoLite> _byPath = new(StringComparer.OrdinalIgnoreCase);
        readonly List<string> _roots = [];
        /// Every file walked, in the walk's order (Directory.EnumerateFiles').
        public List<string> Files { get; } = [];

        /// A folder walked elsewhere (the plan's ModFacts walk): its files' sizes and times as that walk saw them.
        public void Walked(string dir, IEnumerable<(string FullPath, long Length, long Ticks)> files)
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
            if (_roots.Any(r => r.Equals(root, StringComparison.OrdinalIgnoreCase))) return;
            _roots.Add(root);
            foreach (var (full, length, ticks) in files)
            {
                _byPath[Path.GetFullPath(full)] = new FileInfoLite(true, length, new DateTime(ticks, DateTimeKind.Utc));
                Files.Add(full);
            }
        }

        /// Reads a folder (all of it). False when it isn't there.
        public bool Walk(string dir)
        {
            if (!Directory.Exists(dir)) return false;
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
            if (_roots.Any(r => r.Equals(root, StringComparison.OrdinalIgnoreCase))) return true;
            _roots.Add(root);
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                _byPath[Path.GetFullPath(f.FullName)] = new FileInfoLite(true, f.Length, f.LastWriteTimeUtc);
                Files.Add(f.FullName);
            }
            return true;
        }

        /// A file under a walked folder (missing when the walk didn't see it).
        public FileInfoLite Find(string path) => _byPath.TryGetValue(Path.GetFullPath(path), out var s) ? s : Missing;

        /// Any file: from a walk when it is under a walked folder, else asked on its own.
        public FileInfoLite Get(string path)
        {
            string full = Path.GetFullPath(path);
            if (_byPath.TryGetValue(full, out var s)) return s;
            if (_roots.Any(r => full.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) return Missing;
            var fi = new FileInfo(path);
            return fi.Exists ? new FileInfoLite(true, fi.Length, fi.LastWriteTimeUtc) : Missing;
        }
    }

    internal readonly record struct FileInfoLite(bool Exists, long Length, DateTime LastWriteTimeUtc);

    /// The mods' romfs folders walked once (each target's diff reads them from here).
    static FileStamps WalkSources(DeployPlan plan)
    {
        var sources = new FileStamps();
        using (InstallPhases.Time("diff: walk the mods"))
            foreach (var m in plan.Enabled) sources.Walk(m.Romfs);
        return sources;
    }

    /// <see cref="Diff"/> for each enabled target, the mods' folders walked once for all of them (INS-2: it was once
    /// per target). A target that can't be compared has the exception instead.
    public static List<(DeployTarget Target, InstallDiff? Diff, Exception? Failed)> DiffAll(DeployPlan plan, IEnumerable<DeployTarget> targets, GameData? game = null, int version = 0)
    {
        var res = new List<(DeployTarget, InstallDiff?, Exception?)>();
        FileStamps? sources = null;
        foreach (var t in targets.Where(t => t.Enabled))
        {
            try { sources ??= WalkSources(plan); res.Add((t, Diff(plan, t, game, version, false, sources), null)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { res.Add((t, null, e)); }
        }
        return res;
    }

    /// How much of the plan is not in the targets yet: the number of actions <see cref="Deploy"/> would take
    /// (see <see cref="Diff"/>). Zero means the emulator has what the library says. A target that can't be
    /// compared counts as one.
    public static int Pending(DeployPlan plan, IEnumerable<DeployTarget> targets, GameData? game = null, int version = 0)
    {
        int n = 0;
        foreach (var (_, diff, _) in DiffAll(plan, targets, game, version)) n += diff?.Actions.Count ?? 1;
        return n;
    }

    /// The folders the app's record says it installed into a target, that are there now; none without a (readable) record.
    internal static List<string> InstalledFolders(DeployTarget t)
    {
        try
        {
            string file = Path.Combine(t.Path, ManifestName);
            return File.Exists(file) ? [.. (JsonSerializer.Deserialize<Manifest>(File.ReadAllText(file)) ?? new()).Folders.Where(f => Directory.Exists(Path.Combine(t.Path, f)))] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    /// Takes the app's own folders (its record names them) out of a target again: the undo of an install the app made
    /// by itself. Anything else in the folder stays.
    internal static void TakeOut(DeployTarget t)
    {
        TargetWriter.ForAll([t]);
        var w = TargetWriter.For(t);
        string file = Path.Combine(t.Path, ManifestName);
        if (!File.Exists(file)) return;
        Manifest record;
        try { record = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(file)) ?? new(); }
        catch (JsonException e) { throw new IOException($"the record of what is installed ({ManifestName}) can't be read", e); }
        var mine = record.Folders.Where(f => f.Length > 0 && Path.GetFileName(f) == f && Directory.Exists(Path.Combine(t.Path, f))).ToList();
        foreach (var f in mine) w.DeleteFolder(Path.Combine(t.Path, f));
        record.Folders = []; record.Table = null; record.Data = null;
        w.WriteText(file, JsonSerializer.Serialize(record, ModLibrary.Json));
        if (LongshotProfiles.IsProfile(t)) LongshotProfiles.SyncList(t, [], mine);
    }

    public static List<string> RunningEmulators(IEnumerable<DeployTarget> targets) =>
        targets.SelectMany(t => t.ProcessNames).Distinct().Where(n => Process.GetProcessesByName(n).Length > 0).ToList();

    /// Writes the plan into every enabled target: the actions of <see cref="Diff"/>, executed. Only folders the
    /// studio created (listed in the target's manifest) are ever changed or removed; other mods already in the
    /// emulator folder are left alone. A file that can't be written or removed (the game holds it open) is a
    /// warning and the install goes on; a target that fails altogether is reported and the next one still runs.
    public static List<DeployReport> Deploy(DeployPlan plan, IEnumerable<DeployTarget> targets, GameData? game, int version, IProgress<string>? log = null, bool forceSizeTable = false) =>
        Deploy(plan, targets, game, version, log, forceSizeTable, planIsFresh: false);

    /// <paramref name="planIsFresh"/>: the plan was made (or its <see cref="DeployPlan.InputKey"/> checked against a
    /// fresh walk) just now, inside this install: its walk's sizes and times are the mods' as they are, and every
    /// target is compared with them (INS-2). Otherwise the mods are walked once here for all targets.
    internal static List<DeployReport> Deploy(DeployPlan plan, IEnumerable<DeployTarget> targets, GameData? game, int version, IProgress<string>? log, bool forceSizeTable, bool planIsFresh)
    {
        // a test run never writes a real emulator or recomp folder: checked for every target before anything is written
        TargetWriter.ForAll(targets.Where(t => t.Enabled));
        FileStamps? sources = planIsFresh ? plan.SourceWalk : null;
        var reports = new List<DeployReport>();
        byte[]? table = null;
        string? tableName = null;
        bool tableBuilt = false;   // from a target that has every file: only such a table is right for the others too
        foreach (var t in targets.Where(t => t.Enabled))
        {
            var warnings = new List<string>();
            int copied = 0, same = 0, removed = 0, failed = 0;
            string? restblWritten = null;
            // a folder of its own (a recomp's <build>\mods) whose parent is gone: the build was moved or deleted.
            // Making the folder again would install where the game never reads and report it done.
            // An emulator whose user folder is there only lost its load folder (an update cleared it): that is made again.
            string? home = Repair.TargetRepair.HomeOf(t), lostHome = Repair.TargetRepair.Gone(t);
            if (lostHome == null && t.Layout == TargetLayout.Custom && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(t.Path)) is { Length: > 0 } parent && !Directory.Exists(parent)
                && !(home != null && Directory.Exists(home))) lostHome = parent;
            if (lostHome != null)
            {
                warnings.Add($"{t.Name} isn't there any more ({lostHome} is gone: moved or deleted), so nothing was installed there. Add it again in Setup › Emulator.");
                reports.Add(new DeployReport(t, 0, 0, 0, null, warnings) { Failed = 1 });
                continue;
            }
            try
            {
                // every write below goes through the target's writer: a path outside the install folder throws
                var w = TargetWriter.For(t);
                w.CreateFolder();
                sources ??= WalkSources(plan);
                var diff = Diff(plan, t, game, version, forceSizeTable, sources);
                warnings.AddRange(diff.Warnings);
                same = diff.Unchanged;
                var manifest = diff.Manifest;
                var wanted = diff.Wanted;
                var foreign = diff.Foreign;
                var manifestPath = Path.Combine(t.Path, ManifestName);
                var keptFolders = new List<string>();   // folders that couldn't be removed: still the studio's
                var data = new Dictionary<string, DataRecord>(manifest.Data ?? [], StringComparer.OrdinalIgnoreCase);

                // what this install will own is written down first: if it stops part-way (a file the emulator holds
                // open), the next install still knows these folders are the studio's and can finish or remove them
                if (diff.Actions.Count > 0)
                    try
                    {
                        var owned = new Manifest
                        {
                            Folders = manifest.Folders.Union(wanted.Keys.Where(k => !foreign.Contains(k)), StringComparer.OrdinalIgnoreCase).Append(RestblFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                            Library = plan.LibraryRoot ?? manifest.Library,
                            Others = diff.Others.Count > 0 ? diff.Others.ToList() : null,
                            Table = manifest.Table == null ? null : new TableRecord { File = manifest.Table.File },   // no stamp: the table is due until this install finishes
                            Data = data.Count > 0 ? data : null,
                        };
                        w.WriteText(manifestPath, JsonSerializer.Serialize(owned, ModLibrary.Json));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warnings.Add($"{t.Name}: couldn't record the install ({e.Message})."); }

                using (InstallPhases.Time("copy"))
                {
                    // folders that go come first, one by one (they are reported as they go); then every file, on
                    // Throttle.Disk(target) threads (1 on a hard disk). The file steps never touch the same file or a
                    // folder that is removed: each runs alone and reports back, and the reports are taken in the
                    // diff's order, so the warnings, counts and record are the ones the one-by-one install gave.
                    var steps = diff.Actions;
                    int first = 0;
                    for (; first < steps.Count && steps[first].Step == InstallStep.RemoveFolder; first++)
                    {
                        var a = steps[first];
                        try { w.DeleteFolder(a.Destination); removed++; log?.Report($"{t.Name}: removed {a.Folder}"); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        { failed++; keptFolders.Add(a.Folder); warnings.Add($"{t.Name}: couldn't remove {a.Folder} ({e.Message}). Is the game running? It stays installed until the next install."); }
                    }
                    var done = new StepDone[steps.Count];
                    var made = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        Parallel.For(first, steps.Count, Throttle.DiskOptions(t.Path), i => done[i] = RunStep(steps[i], t, w, made));
                    }
                    catch (AggregateException ae) when (ae.InnerExceptions.Count > 0)
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ae.InnerExceptions[0]).Throw();
                    }
                    for (int i = first; i < steps.Count; i++)
                    {
                        var a = steps[i]; var r = done[i];
                        if (r == null) continue;
                        if (r.Step == InstallStep.RemoveFolder)
                        {
                            // a folder removal after the files (not made by Diff today): as the loop above
                            if (r.Warning == null) { removed++; log?.Report($"{t.Name}: removed {a.Folder}"); }
                            else { failed++; keptFolders.Add(a.Folder); warnings.Add(r.Warning); }
                            continue;
                        }
                        if (a.Step == InstallStep.CopyFile && a.File!.Data != null) data.Remove(DataKey(a.Folder, a.File.RomfsPath));
                        if (r.Record != null) data[DataKey(a.Folder, a.File!.RomfsPath)] = r.Record;
                        copied += r.Copied; removed += r.Removed;
                        if (r.Warning != null) { failed++; warnings.Add(r.Warning); }
                    }
                    if (game != null) RestblScan.Forget(game, steps.Where(a => a.Step == InstallStep.CopyFile || a.Step == InstallStep.DeleteFile).Select(a => Path.GetFullPath(a.Destination)));
                }

                // One RESTBL for everything installed: computed once, from the first target that took every file. A target
                // that couldn't take one has a table of its own, for the files it does have (it stays due).
                string restblDir = Path.Combine(t.Path, RestblFolder);
                var tableRecord = manifest.Table;
                if (wanted.Count == 0) tableRecord = null;
                else if (game == null) tableRecord = new TableRecord { File = manifest.Table?.File };   // not built: due as soon as the data is set
                if (diff.Actions.Any(a => a.Step == InstallStep.SizeTable))
                using (InstallPhases.Time("restbl"))
                {
                    try
                    {
                        if (wanted.Count == 0) { if (Directory.Exists(restblDir)) w.DeleteFolder(restblDir); removed++; }
                        else
                        {
                            byte[]? madeTable; string? madeName;
                            if (!tableBuilt || failed > 0)
                            {
                                var made = BuildRestbl(game!, version, wanted.Keys.Select(k => Path.Combine(t.Path, k)), warnings);
                                (madeTable, madeName) = made;
                                if (failed == 0) { (table, tableName) = made; tableBuilt = true; }
                                log?.Report(madeTable == null ? "RESTBL: every installed file fits its vanilla entry; no table needed." : $"RESTBL {GameData.VersionName(version)} built for {wanted.Count} folder(s)");
                            }
                            else (madeTable, madeName) = (table, tableName);
                            if (madeTable != null)
                            {
                                var res = Path.Combine(restblDir, "romfs", "System", "Resource");
                                if (Directory.Exists(restblDir)) w.DeleteFolder(restblDir);
                                w.CreateFolder(res);
                                w.WriteBytes(Path.Combine(res, madeName!), madeTable);
                                restblWritten = Path.Combine(res, madeName!);
                            }
                            else if (Directory.Exists(restblDir)) w.DeleteFolder(restblDir);
                            // a table built while some file couldn't be written is for the wrong files: it stays due
                            tableRecord = new TableRecord { Stamp = failed == 0 ? diff.TableStamp : null, File = madeTable != null ? madeName : null };
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        failed++;
                        tableRecord = new TableRecord { File = manifest.Table?.File };
                        warnings.Add($"{t.Name}: couldn't update the size table ({e.Message}). Is the game running? Install again after closing it: until then grown files may not load.");
                    }
                }

                // the record of what is installed now
                using var recordPhase = InstallPhases.Time("record");
                var live = wanted.SelectMany(kv => kv.Value.Where(f => f.Data != null).Select(f => DataKey(kv.Key, f.RomfsPath))).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var k in data.Keys.Where(k => !live.Contains(k)).ToList()) data.Remove(k);
                var after = new Manifest
                {
                    Folders = wanted.Keys.Where(k => !foreign.Contains(k)).Concat(keptFolders).Append(RestblFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    Library = plan.LibraryRoot ?? manifest.Library,
                    Others = diff.Others.Count > 0 ? diff.Others.ToList() : null,
                    Table = tableRecord,
                    Data = data.Count > 0 ? data : null,
                };
                w.WriteText(manifestPath, JsonSerializer.Serialize(after, ModLibrary.Json));
                // Longshot 4: its profile lists the mods, and one copied in without an entry starts off
                if (LongshotProfiles.IsProfile(t))
                {
                    var ours = after.Folders.Where(f => Directory.Exists(Path.Combine(t.Path, f))).ToList();
                    var gone = diff.Actions.Where(x => x.Step == InstallStep.RemoveFolder && !keptFolders.Contains(x.Folder)).Select(x => x.Folder).ToList();
                    var sync = LongshotProfiles.SyncList(t, ours, gone);
                    if (sync.Note != null) { if (sync.Changed) log?.Report($"{t.Name}: {sync.Note}"); else warnings.Add($"{t.Name}: {sync.Note}"); }
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // this target is given up on; the others still get their install
                failed++;
                warnings.Add($"{t.Name}: the install stopped ({e.Message}). What was already written stays; install again once that is solved.");
            }
            reports.Add(new DeployReport(t, copied, same, removed, restblWritten, warnings) { Failed = failed });
        }
        return reports;
    }

    /// What one install step did: files written or removed, the record of an in-memory file written, or why it couldn't.
    sealed record StepDone(InstallStep Step, int Copied, int Removed, string? Warning, DataRecord? Record = null);

    /// One step of <see cref="Deploy"/> (any thread). <paramref name="made"/>: folders already made in this install.
    static StepDone? RunStep(InstallAction a, DeployTarget t, TargetWriter w, System.Collections.Concurrent.ConcurrentDictionary<string, byte> made)
    {
        void MakeFolder(string file)
        {
            string dir = Path.GetDirectoryName(file)!;
            if (made.ContainsKey(dir)) return;
            w.CreateFolder(dir);
            made.TryAdd(dir, 0);
        }
        try
        {
            switch (a.Step)
            {
                case InstallStep.RemoveFolder:
                    try { w.DeleteFolder(a.Destination); return new StepDone(a.Step, 0, 1, null); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    { return new StepDone(a.Step, 0, 0, $"{t.Name}: couldn't remove {a.Folder} ({e.Message}). Is the game running? It stays installed until the next install."); }
                case InstallStep.CopyFile:
                {
                    var f = a.File!;
                    try
                    {
                        MakeFolder(a.Destination);
                        if (f.Source != null)
                        {
                            w.Copy(f.Source, a.Destination, keepTime: true);
                            return new StepDone(a.Step, 1, 0, null);
                        }
                        w.WriteBytes(a.Destination, f.Data!);
                        var di = new FileInfo(a.Destination);
                        return new StepDone(a.Step, 1, 0, null, new DataRecord { Hash = f.DataHash, Length = di.Length, Ticks = di.LastWriteTimeUtc.Ticks });
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new StepDone(a.Step, 0, 0, $"{t.Name}: couldn't write {f.RomfsPath} ({e.Message}). Is the game running?"); }
                }
                case InstallStep.DeleteFile:
                    try { w.Delete(a.Destination); return new StepDone(a.Step, 0, 1, null); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new StepDone(a.Step, 0, 0, $"{t.Name}: couldn't remove {Path.GetFileName(a.Destination)} from {a.Folder} ({e.Message}). Is the game running?"); }
                case InstallStep.CopyPatch:
                    try
                    {
                        MakeFolder(a.Destination);
                        w.Copy(a.Source!, a.Destination, keepTime: true);
                        return new StepDone(a.Step, 1, 0, null);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new StepDone(a.Step, 0, 0, $"{t.Name}: couldn't write {a.Folder}'s exefs/{Path.GetFileName(a.Destination)} ({e.Message}). Is the game running?"); }
                case InstallStep.DeletePatch:
                    try { w.Delete(a.Destination); return new StepDone(a.Step, 0, 1, null); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new StepDone(a.Step, 0, 0, $"{t.Name}: couldn't remove {a.Folder}'s exefs/{Path.GetFileName(a.Destination)} ({e.Message}). Is the game running?"); }
                case InstallStep.RemovePatchFolder:
                    try { w.DeleteFolder(a.Destination); return new StepDone(a.Step, 0, 1, null); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new StepDone(a.Step, 0, 0, $"{t.Name}: couldn't remove {a.Folder}'s old exefs ({e.Message}). Is the game running?"); }
                default:
                    return null;   // the size table: last, worked out from the files as installed
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new StepDone(a.Step, 0, 0, $"{t.Name}: couldn't {a.What} ({e.Message}). Is the game running?"); }
    }

    /// Sizes for a mod's files that carry another version's number in their name but are in this version's table
    /// (so the game loads them): entry name -> the size the mod's copy needs. Only copies that differ from needing
    /// the table's size are returned.
    internal static Dictionary<string, uint> OlderVersionFilesTheGameLoads(GameData game, int version, string modFolder, ResourceSizeTable table, List<string>? unread = null)
    {
        var res = new Dictionary<string, uint>(StringComparer.Ordinal);
        string romfs = Path.Combine(modFolder, "romfs");
        if (!Directory.Exists(romfs)) return res;
        foreach (var file in Directory.EnumerateFiles(romfs, "*.Product.*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(romfs, file).Replace('\\', '/');
            var m = System.Text.RegularExpressions.Regex.Match(rel, @"\.Product\.(\d+)\.");
            if (!m.Success || m.Groups[1].Value == version.ToString() || rel.EndsWith(".rsizetable.zs", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                string name = game.CanonicalName(rel);
                if (!table.TryGetSize(name, out var listed)) continue;   // not in this version's table: the game doesn't load it
                var raw = File.ReadAllBytes(file);
                uint need = game.RequiredSize(rel, GameData.IsZstd(raw) ? game.Decompress(raw, rel) : raw);
                if (need > listed) res[name] = need;
            }
            catch (Exception e) { unread?.Add($"{rel} was skipped: {e.Message}"); }
        }
        return res;
    }

    internal static Dictionary<string, uint> OlderVersionFilesTheGameLoads(GameData game, int version, string modFolder) =>
        OlderVersionFilesTheGameLoads(game, version, modFolder, game.Table(version));

    /// The size a written size table (the studio's merged RESTBL file) gives a file; null when it has no entry for it.
    internal static uint? InstalledTableSize(GameData game, string tableFile, string romfsPath)
    {
        var table = ResourceSizeTable.FromBinary(Containers.GameZstd.Dictionaryless.Decompress(File.ReadAllBytes(tableFile)));
        return table.TryGetSize(game.CanonicalName(romfsPath), out var size) ? size : null;
    }

    /// The generator's words (kept as they are: the scan's must match the RESTBL Calculator's), with what they mean
    /// for the install: a file the game doesn't load needs nothing; a file that couldn't be read has no entry.
    internal static string SizeTableWords(string w) =>
        w.StartsWith("Skipped", StringComparison.Ordinal) ? w + " The game doesn't load them, so they need no size-table entry and nothing needs doing."
        : w.Contains(" was skipped: ", StringComparison.Ordinal) ? w + " It gets no size-table entry: if it is bigger than the game's own copy, the game may refuse to load it. Save it again from its tool, or remove it from the mod."
        : w;

    /// Whether a "Skipped …" warning names files other than the ones just given their entries.
    static bool OtherSkips(string warning, IEnumerable<string> handled) =>
        !handled.Any(h => warning.Contains(Path.GetFileName(h), StringComparison.OrdinalIgnoreCase));

    static (byte[]?, string?) BuildRestbl(GameData game, int version, IEnumerable<string> modFolders, List<string> warnings)
    {
        ResourceSizeTable table;
        using (InstallPhases.Time("restbl: copy the game's table"))
            table = ResourceSizeTable.FromBinary(game.Table(version).ToBinary());
        var sizes = new Dictionary<string, uint>(StringComparer.Ordinal);
        var removals = new HashSet<string>(StringComparer.Ordinal);
        bool changed = false;
        foreach (var folder in modFolders)
        {
            if (!Directory.Exists(Path.Combine(folder, "romfs"))) continue;
            // the generator's own result, with each file's share remembered (an install that changed one file reads one)
            RestblResult r;
            using (InstallPhases.Time("restbl: scan"))
                r = RestblScan.Generate(game, version, folder, out _);
            // Files named for an older version (Mals/USen.Product.110.sarc.zs on 1.1.1) are skipped by the generator as
            // "not loaded". When this version's own table lists the file, the game does load it (there is no newer
            // one), and a grown copy without a grown entry is refused whole: every text in the game then reads
            // "MsgNotFound". Those files get their entry here.
            Dictionary<string, uint> listed; var unread = new List<string>();
            using (InstallPhases.Time("restbl: older-version names"))
                listed = OlderVersionFilesTheGameLoads(game, version, folder, table, unread);
            foreach (var (name, size) in listed) { sizes[name] = Math.Max(sizes.GetValueOrDefault(name), size); changed = true; }
            warnings.AddRange(r.Warnings.Where(w => !w.StartsWith("This looks like", StringComparison.Ordinal))
                .Where(w => listed.Count == 0 || !w.StartsWith("Skipped", StringComparison.Ordinal) || OtherSkips(w, listed.Keys))
                .Concat(unread.Where(u => !r.Warnings.Any(w => w.Contains(u[..(u.IndexOf(" was skipped: ", StringComparison.Ordinal) + 14)], StringComparison.OrdinalIgnoreCase))))
                .Select(w => $"{Path.GetFileName(folder)}: {SizeTableWords(w)}"));
            foreach (var e in r.Entries)
            {
                if (e.Removed) { removals.Add(e.Name); continue; }
                sizes[e.Name] = Math.Max(sizes.GetValueOrDefault(e.Name), e.Size);
            }
            changed |= r.Changed;
        }
        if (!changed) return (null, null);
        foreach (var n in removals.Where(n => !sizes.ContainsKey(n))) table.Remove(n);
        foreach (var (n, s) in sizes)
            if (!table.TryGetSize(n, out var cur) || cur < s) table.SetSize(n, s);
        using (InstallPhases.Time("restbl: write the table"))
        {
            // packing the 1.3 MB table is most of a rebuild: the same table as the last one built is packed once
            var plain = table.ToBinary();
            ulong hash = XxHash64.HashToUInt64(plain);
            var last = LastTable.GetValue(game, _ => new StrongBoxOf());
            lock (last)
                if (last.Version == version && last.PlainHash == hash && last.PlainLength == plain.Length && last.Packed != null)
                    return (last.Packed, game.Generator.TableName(version));
            var packed = game.Game.CompressTable(plain);
            lock (last) { last.Version = version; last.PlainHash = hash; last.PlainLength = plain.Length; last.Packed = packed; }
            return (packed, game.Generator.TableName(version));
        }
    }

    /// The last size table packed for a game data: its plain bytes' hash and length, and the packed bytes.
    sealed class StrongBoxOf { public int Version = -1; public ulong PlainHash; public int PlainLength; public byte[]? Packed; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameData, StrongBoxOf> LastTable = new();
}
