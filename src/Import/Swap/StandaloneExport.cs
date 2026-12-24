using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Restbl;
using RSTBSharp;
using OotModStudio.Workspace;
using OotModStudio.Containers;

namespace OotModStudio.Import.Swap;

/// How a standalone mod is laid out.
public enum ExportLayout
{
    /// Eden, Lichii, yuzu and their forks: &lt;Name&gt;/romfs/… inside load/0400486024DEC000/.
    Eden,
    /// Ryujinx: mods/contents/0400486024DEC000/&lt;Name&gt;/romfs/….
    Ryujinx,
    /// A .zip holding &lt;Name&gt;/romfs/… (and the readme), to hand to someone else.
    Zip,
}

public sealed class StandaloneExportOptions
{
    /// The mod's name ("Playable Dampe"); also its folder name. Null: "Playable &lt;character&gt;".
    public string? Name { get; set; }
    public string? Author { get; set; }
    /// The mod's own version ("1.0").
    public string? ModVersion { get; set; }
    public string? Description { get; set; }
    public ExportLayout Layout { get; set; } = ExportLayout.Eden;
    /// Eden/Ryujinx: the folder the mod goes into (an emulator's game mod folder, the emulator's user folder, or any
    /// folder); Zip: the .zip file, or the folder it goes into.
    public required string Destination { get; set; }
    /// The game version the RESTBL is built for (111 = 1.1.1). Null: the studio's.
    public int? GameVersion { get; set; }
    /// Also ship the mod's non-player character swaps (the NPC showing Link, as the community's player-swap mods do).
    public bool IncludeCharacterSwaps { get; set; } = true;
    /// Also ship the mod's files that no swap wrote (voices, text, other edits).
    public bool IncludeOtherFiles { get; set; }
    /// Run the read-back checks on the exported mod (swap verify, mod inspector, RESTBL).
    public bool Verify { get; set; } = true;
}

/// A swap found in a library mod, with the files it writes (romfs paths).
public sealed record DetectedSwap(bool IsPlayer, string Target, string Source, string Name, IReadOnlyList<string> PlannedFiles, IReadOnlyList<string> Cutscenes)
{
    internal SwapPlan? Plan { get; init; }
    public string Describe() => IsPlayer ? $"{Source} as {Target} (player swap)" : $"{Target} shows {Source}'s model";
}

public sealed class StandaloneExportResult
{
    public required string Name { get; init; }
    public required ExportLayout Layout { get; init; }
    public required int GameVersion { get; init; }
    /// The exported mod's folder (&lt;…&gt;/&lt;Name&gt;, holding romfs/); for a zip, null once the zip is written.
    public string? ModFolder { get; set; }
    public string? ZipPath { get; set; }
    public List<DetectedSwap> Swaps { get; } = [];
    /// romfs paths shipped (the RESTBL included).
    public List<string> Files { get; } = [];
    public long Bytes { get; set; }
    /// The mod's files that were left out (no swap wrote them).
    public List<string> LeftOut { get; } = [];
    /// The RESTBL's romfs path, or null when no file outgrew its game entry (no table needed).
    public string? Restbl { get; set; }
    /// Entries the RESTBL has that the game's own table doesn't have or has smaller.
    public int RestblEntries { get; set; }
    public int Repacked { get; set; }
    public List<string> Notes { get; } = [];
    public List<string> Warnings { get; } = [];
    /// What a check found wrong. Empty: every check passed.
    public List<string> Problems { get; } = [];
    /// Each check that ran and what it said.
    public List<string> Checks { get; } = [];
    public bool Ok => Problems.Count == 0;

    public string Describe()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{Name}: {Files.Count} files, {Bytes / 1048576.0:0.#} MB, {Layout} layout, game {GameData.VersionName(GameVersion)}");
        sb.AppendLine($"  {(ZipPath ?? ModFolder)}");
        foreach (var s in Swaps) sb.AppendLine($"  swap: {s.Describe()}");
        sb.AppendLine(Restbl != null ? $"  RESTBL: {Restbl} ({RestblEntries} entries added or grown)" : "  RESTBL: none needed (every file fits its game entry)");
        if (Repacked > 0) sb.AppendLine($"  {Repacked} file(s) repacked with the game's zstd dictionary");
        if (LeftOut.Count > 0) sb.AppendLine($"  left out ({LeftOut.Count}, not part of a swap): {string.Join(", ", LeftOut.Take(6))}{(LeftOut.Count > 6 ? ", …" : "")}");
        foreach (var c in Checks) sb.AppendLine("  check: " + c);
        foreach (var n in Notes) sb.AppendLine("  note: " + n);
        foreach (var w in Warnings) sb.AppendLine("  warning: " + w);
        foreach (var p in Problems) sb.AppendLine("  PROBLEM: " + p);
        sb.AppendLine(Ok ? "  all checks passed" : $"  {Problems.Count} problem(s)");
        return sb.ToString();
    }
}

/// Exports one playable character as a standalone mod that runs in any emulator's mod folder (or a recomp's) on its
/// own, laid out like the community's player-swap mods: &lt;Name&gt;/romfs/… with only the files the
/// swap needs and the mod's OWN RESTBL (System/Resource/ResourceSizeTable.Product.&lt;version&gt;…), built the way the
/// studio's install builds its merged one but for this mod's files alone. Nothing depends on the studio's install
/// folders (~OoT Mod Studio Merged / RESTBL).
///
/// One mod's packs need no merging: a swap writes each pack whole (the game's pack with its changes), so the copy
/// is the merged result; each is checked against the game's for lost members. Every .zs file is packed with the zstd
/// dictionary the game uses for it, as an install does.
public static class StandaloneExport
{
    public const string TitleId = DeployTarget.TitleId;
    /// Written into the export's mod.json: a later export of the same name may replace a folder that has it.
    public const string Marker = "OoT Mod Studio export-playable";
    const string ReadmeName = "README.txt", InfoName = "mod.json";

    // ------------------------------------------------------------------ finding the swap in a mod

    /// The swaps a mod holds: player swaps (its Player_Child/Player_Adult pack shows another character's model,
    /// Player_&lt;Name&gt;_&lt;Kind&gt;) and character swaps (an NPC's pack shows Swap_&lt;actor&gt;). Each is planned again
    /// (nothing is written) to know which files it writes.
    public static List<DetectedSwap> Detect(Studio studio, string modRoot, List<string>? notes = null, bool characterSwaps = true)
    {
        if (studio.Vanilla == null) throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        studio.EnsureExternalStrings();
        modRoot = Path.GetFullPath(modRoot);
        var found = new List<DetectedSwap>();
        var romfs = Path.Combine(modRoot, "romfs");
        if (!Directory.Exists(romfs)) return found;
        ActorIndex? index = null;
        ActorIndex Index() => index ??= ActorIndex.For(studio);
        // the plans are made the way a swap of this run would be: the app's fit policy (B11: never the SwapOptions default)
        var policy = FitPolicy.From(studio.Config);

        // which swaps the mod holds: SwapFacts (the one reading of its packs); each is planned the way the mod has it
        // (SwapFrames.PlanAsBuilt: a mod made without the bone axis turns is planned without them)
        foreach (var kind in new[] { PlayerKind.Child, PlayerKind.Adult })
        {
            string player = $"Player_{kind}";
            if (SwapFacts.Player(studio, modRoot, player, notes) is not { } swap) continue;
            string? actor = ModelSwap.IsPlayer(swap.ModelProject) ? swap.ModelProject : SwapFacts.CharacterOf(Index(), swap.ModelProject, swap.Name, kind == PlayerKind.Adult);
            if (actor == null) { notes?.Add($"{player} shows {swap.ModelProject}.{swap.Fmdb}, but no game character uses the {swap.ModelProject} model project, so the swap can't be planned again to know its files."); continue; }
            var plan = SwapFrames.PlanAsBuilt(studio, player, actor, modRoot, new SwapOptions { Fit = policy });
            found.Add(new DetectedSwap(true, player, actor, swap.Name, plan.Files.Select(f => f.RomfsPath).Distinct().ToList(), plan.Cutscenes.ToList()) { Plan = plan });
        }

        if (characterSwaps && Directory.Exists(Path.Combine(romfs, "Pack", "Actor")))
            foreach (var actor in ActorIndex.PackNames(Directory.EnumerateFiles(Path.Combine(romfs, "Pack", "Actor"), "*.pack.zs").Select(f => "Pack/Actor/" + Path.GetFileName(f))))
            {
                if (actor.StartsWith("Player_", StringComparison.Ordinal) || actor.StartsWith("PouchPlayer_", StringComparison.Ordinal)) continue;
                if (SwapFacts.Character(studio, modRoot, actor) is not { } project) continue;
                string? source = ModelSwap.IsPlayer(project) ? project : SwapFacts.CharacterOf(Index(), project, null, project.Contains("Adult", StringComparison.Ordinal));
                if (source == null) { notes?.Add($"{actor} shows a swapped model from {project}, but no game character uses that model project; its files are not known."); continue; }
                try
                {
                    var plan = SwapFrames.PlanAsBuilt(studio, actor, source, modRoot, new SwapOptions { Fit = policy });
                    found.Add(new DetectedSwap(false, actor, source, ModelSwap.SourceName(source), plan.Files.Select(f => f.RomfsPath).Distinct().ToList(), plan.Cutscenes.ToList()) { Plan = plan });
                }
                catch (Exception e) { notes?.Add($"{actor} shows {source}'s model, but the swap couldn't be planned again ({e.Message})."); }
            }
        return found;
    }

    /// "Playable &lt;Name&gt;" for the mod's first player swap.
    public static string DefaultName(IEnumerable<DetectedSwap> swaps) =>
        swaps.FirstOrDefault(s => s.IsPlayer) is { } p ? DefaultName(p.Name) : "Playable character";

    /// "Playable Dampe" for the short name Dampe_001 (Npc_Hylia_Dampe_001): a numbered variant's number is dropped.
    public static string DefaultName(string shortName) =>
        "Playable " + System.Text.RegularExpressions.Regex.Replace(shortName, @"_\d+$", "").Replace('_', ' ');

    // ------------------------------------------------------------------ building a new swap to export

    /// Builds a new player swap (<paramref name="actor"/> as Young or Adult Link) into a new, empty mod folder under
    /// the temp folder and returns it (the caller deletes it). With <paramref name="npcShowsLink"/>, every other
    /// character showing the actor's model shows Link, as in the community's player-swap mods.
    /// <param name="cancel">checked before each file (<see cref="ModelSwap.Write"/>) and between the steps: a Cancel
    /// throws <see cref="OperationCanceledException"/>. Cancelled or failed, the temp folder it made is deleted.</param>
    public static string BuildSwap(Studio studio, string actor, PlayerKind kind, SwapOptions options, bool npcShowsLink, List<string> log, IProgress<(double Fraction, string File)>? progress = null, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        string folder = Path.Combine(AppPaths.Temp, "export-playable", Guid.NewGuid().ToString("N")[..10]);
        string root = Path.Combine(folder, ModLibrary.SafeName(ModelSwap.NameOf(actor)));
        UnpackedCopies.App.Use(folder);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "romfs"));
            var target = new ModTarget(Path.GetFileName(root), root);
            var plan = ModelSwap.Plan(studio, ModelSwap.PlayerActor(kind), actor, root, options);
            var npcs = new List<string>();
            if (npcShowsLink && ActorIndex.Read(studio, actor)?.ModelPath is { } model)
                npcs = ActorIndex.For(studio).ActorsUsingModel(model).Where(a => !ModelSwap.IsPlayer(a) && !a.StartsWith("PouchPlayer_", StringComparison.Ordinal)).ToList();
            int steps = 1 + npcs.Count;
            cancel.ThrowIfCancellationRequested();
            var restorePoint = SwapRestore.Begin(target);   // recorded for "Restore the game's model", as the window's swap
            var plans = new List<SwapPlan> { plan };
            var writes = new List<ModWrite>();
            var res = ModelSwap.Write(studio, plan, target, Scaled(progress, 0, 1.0 / steps), cancel);
            writes.AddRange(res.Written);
            if (ModelSwap.WasCancelled(res)) throw new OperationCanceledException(cancel);
            log.Add($"{actor} as {plan.Player}: {res.Written.Count} files written");
            log.AddRange(res.Warnings.Select(w => "warning: " + w));
            var problems = ModelSwap.Verify(studio, plan, root);
            if (problems.Count > 0) throw new InvalidDataException($"The new swap doesn't read back: {string.Join("; ", problems.Take(4))}");
            for (int i = 0; i < npcs.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var source = $"Player_{kind}";
                // the caller's choices (axes, dresses, size); the first NPC retargets the cutscenes they share, and the
                // player's attach offsets are not for Link's model
                var p = ModelSwap.Plan(studio, npcs[i], source, root, i == 0 ? options with { AttachOffsets = null } : options.ForOtherTarget());
                var r = ModelSwap.Write(studio, p, target, Scaled(progress, (1.0 + i) / steps, 1.0 / steps), cancel);
                if (ModelSwap.WasCancelled(r)) throw new OperationCanceledException(cancel);
                log.Add($"{npcs[i]} shows Link: {r.Written.Count} files written");
                plans.Add(p); writes.AddRange(r.Written);
                var pr = ModelSwap.Verify(studio, p, root);
                if (pr.Count > 0) throw new InvalidDataException($"{npcs[i]} showing Link doesn't read back: {string.Join("; ", pr.Take(4))}");
            }
            SwapRestore.Record(target, restorePoint, plans, writes, actor, out var restoreProblem);
            if (restoreProblem != null) log.Add("warning: " + restoreProblem);
            return root;
        }
        catch
        {
            // the caller only gets the folder back when the build worked: anything else is cleaned up here
            try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    static IProgress<(double Fraction, string File)>? Scaled(IProgress<(double Fraction, string File)>? p, double start, double span) =>
        p == null ? null : new SyncProgress<(double Fraction, string File)>(x => p.Report((start + x.Fraction * span, x.File)));

    // ------------------------------------------------------------------ where it goes

    /// The folder the exported mod (&lt;Name&gt;, holding romfs/) is written to for a destination folder:
    /// Eden: &lt;dest&gt;/&lt;Name&gt; when dest is the game's mod folder (…/0400486024DEC000) or any other folder,
    /// &lt;dest&gt;/load/0400486024DEC000/&lt;Name&gt; when dest is an emulator's user folder (it has load/);
    /// Ryujinx: &lt;dest&gt;/&lt;Name&gt; in the game's mod folder, else the mods/contents/0400486024DEC000/&lt;Name&gt; tree under dest.
    public static string ModFolderFor(ExportLayout layout, string destination, string name)
    {
        string dest = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)), last = Path.GetFileName(dest), folder = ModLibrary.SafeName(name);
        bool IsLast(string s) => last.Equals(s, StringComparison.OrdinalIgnoreCase);
        return layout switch
        {
            ExportLayout.Ryujinx => IsLast(TitleId) ? Path.Combine(dest, folder)
                : IsLast("contents") ? Path.Combine(dest, TitleId, folder)
                : IsLast("mods") ? Path.Combine(dest, "contents", TitleId, folder)
                : Path.Combine(dest, "mods", "contents", TitleId, folder),
            ExportLayout.Eden => IsLast(TitleId) ? Path.Combine(dest, folder)
                : IsLast("load") ? Path.Combine(dest, TitleId, folder)
                : Directory.Exists(Path.Combine(dest, "load")) ? Path.Combine(dest, "load", TitleId, folder)
                : Path.Combine(dest, folder),
            _ => throw new ArgumentException("A zip has no mod folder", nameof(layout)),
        };
    }

    /// The .zip a zip export writes: the destination when it names a .zip, else &lt;dest&gt;/&lt;Name&gt;.zip.
    public static string ZipFor(string destination, string name) =>
        destination.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(destination) : Path.Combine(Path.GetFullPath(destination), ModLibrary.SafeName(name) + ".zip");

    /// Mods already in the folder the export goes into (the game's mod folder) that would clash with it: one that
    /// ships its own RESTBL (two tables: the emulator loads one, so one mod's grown files may be refused), or one that
    /// replaces the same files (the emulator picks one copy unpredictably).
    public static List<string> Clashes(string gameModFolder, string selfFolderName, IReadOnlyCollection<string> romfsFiles)
    {
        var res = new List<string>();
        if (!Directory.Exists(gameModFolder)) return res;
        if (File.Exists(Path.Combine(gameModFolder, ".ootmodstudio.json")))
            res.Add($"OoT Mod Studio installs into this folder too. Its merged RESTBL ('{Deployer.RestblFolder}') doesn't know this mod's files and this mod's RESTBL doesn't know the studio's: " +
                    "the emulator loads only one, so either this mod or the studio's mods may fail to load. Use one or the other here, or import this mod into the library and install it with the others.");
        foreach (var dir in Directory.EnumerateDirectories(gameModFolder).Order(StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(dir);
            if (name.Equals(selfFolderName, StringComparison.OrdinalIgnoreCase)) continue;
            string romfs = Path.Combine(dir, "romfs");
            if (!Directory.Exists(romfs)) continue;
            string res2 = Path.Combine(romfs, "System", "Resource");
            bool table = Directory.Exists(res2) && Directory.EnumerateFiles(res2, "ResourceSizeTable*").Any();
            if (table && !name.Equals(Deployer.RestblFolder, StringComparison.OrdinalIgnoreCase))
                res.Add($"'{name}' also ships its own RESTBL. Two mods with their own RESTBL don't work together: the emulator loads one table, and the other mod's grown files are refused (missing models or a crash). Turn one of them off.");
            var overlap = romfsFiles.Where(f => !f.StartsWith("System/Resource/ResourceSizeTable", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(romfs, f.Replace('/', Path.DirectorySeparatorChar)))).ToList();
            if (overlap.Count > 0)
                res.Add($"'{name}' also replaces {overlap.Count} of this mod's files ({string.Join(", ", overlap.Take(3))}{(overlap.Count > 3 ? ", …" : "")}); the emulator picks one copy unpredictably.");
        }
        return res;
    }

    // ------------------------------------------------------------------ export

    /// Exports the swap(s) in <paramref name="sourceModRoot"/> (a library mod's folder, holding romfs/) as a standalone
    /// mod. Everything is made and checked in a temp folder first, then written to the destination (a folder, or the
    /// zip). A destination folder of the same name is replaced only when an earlier export made it.
    /// <param name="cancel">checked between files and steps until the destination is written: a Cancel throws
    /// <see cref="OperationCanceledException"/>, nothing reaches the destination, and the staging folder is deleted
    /// (it is, whatever happens). Once the "writing the zip / mod folder" step starts (reported at 0.9) the export
    /// finishes, so no half-written mod is left in an emulator's folder.</param>
    public static StandaloneExportResult Export(Studio studio, string sourceModRoot, StandaloneExportOptions o, IProgress<(double Fraction, string Step)>? progress = null, CancellationToken cancel = default)
    {
        if (studio.Vanilla == null) throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        var game = studio.Game;
        int version = o.GameVersion ?? studio.Version;
        if (!game.Versions.Contains(version)) throw new ArgumentException($"No RESTBL data for game version {version} (known: {string.Join(", ", game.Versions)})");
        sourceModRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceModRoot));
        var mod = new LibraryMod { Folder = sourceModRoot, Info = ReadInfo(sourceModRoot) };

        progress?.Report((0.02, "finding the swap"));
        var notes = new List<string>();
        var swaps = Detect(studio, sourceModRoot, notes, o.IncludeCharacterSwaps);
        cancel.ThrowIfCancellationRequested();
        if (!swaps.Any(s => s.IsPlayer))
            throw new InvalidOperationException($"'{Path.GetFileName(sourceModRoot)}' has no player swap: its Player_Child / Player_Adult pack doesn't show another character's model. Build one with Swap… first.");
        string name = string.IsNullOrWhiteSpace(o.Name) ? DefaultName(swaps) : o.Name.Trim();
        string folderName = ModLibrary.SafeName(name);
        if (folderName.StartsWith("~OoT Mod Studio", StringComparison.OrdinalIgnoreCase) || folderName.StartsWith('.'))
            throw new ArgumentException($"'{name}' can't be used: names starting with '~OoT Mod Studio' or '.' are the studio's own install folders.");

        var res = new StandaloneExportResult { Name = name, Layout = o.Layout, GameVersion = version };
        res.Swaps.AddRange(swaps);
        res.Notes.AddRange(notes);

        // ---- the files: the swaps' (as the mod has them)
        var all = mod.Files();
        var planned = swaps.SelectMany(s => s.PlannedFiles).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var have = all.Select(f => f.RomfsPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var chosen = all.Where(f => o.IncludeOtherFiles || planned.Contains(f.RomfsPath)).ToList();
        res.LeftOut.AddRange(all.Where(f => !o.IncludeOtherFiles && !planned.Contains(f.RomfsPath)).Select(f => f.RomfsPath));
        foreach (var s in swaps)
        {
            int missingCuts = s.Cutscenes.Count(c => !have.Contains(c));
            if (missingCuts == s.Cutscenes.Count && missingCuts > 0)
                res.Warnings.Add($"{s.Describe()}: the mod was built without cutscenes (none of {s.Cutscenes.Count} cutscene archives is in it), so cutscenes play Link's clips on the new model and stretch it. Rebuild the swap with cutscenes for a finished mod.");
            else if (missingCuts > 0)
                res.Notes.Add($"{s.Describe()}: {missingCuts} of {s.Cutscenes.Count} cutscene archives aren't in the mod (not built, or left as the game's).");
        }
        if (Directory.Exists(Path.Combine(sourceModRoot, "exefs"))) res.Notes.Add("The mod's exefs/ (code patches) is not part of a swap and is left out.");

        // ---- staging: everything is made and checked here before the destination is touched
        string stagingRoot = Path.Combine(AppPaths.Temp, "export-playable", "out_" + Guid.NewGuid().ToString("N")[..10]);
        string staging = Path.Combine(stagingRoot, folderName);
        string stagingRomfs = Path.Combine(staging, "romfs");
        UnpackedCopies.App.Use(stagingRoot);
        try
        {
            Directory.CreateDirectory(stagingRomfs);
            var repackedNames = new List<string>();
            for (int i = 0; i < chosen.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var (rel, full) = chosen[i];
                progress?.Report((0.1 + 0.4 * i / chosen.Count, "copying " + rel));
                string dest = Path.Combine(stagingRomfs, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                byte[]? fixedBytes = null;
                if (rel.EndsWith(".zs", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var raw = File.ReadAllBytes(full);
                        if (GameData.IsZstd(raw))
                        {
                            uint? expected = GameData.StoredWithoutDictionary(rel) ? 0u : Deployer.VanillaDictionary(studio.Vanilla, rel);
                            uint want = expected ?? game.CompressDictionaryId(rel);
                            if (GameData.FrameDictionaryId(raw) != want)
                            {
                                fixedBytes = game.RepackIfWrongDictionary(raw, rel, want);
                                if (fixedBytes != null) repackedNames.Add(rel);
                                else res.Warnings.Add($"{rel} is packed with zstd dictionary {GameData.FrameDictionaryId(raw)} but the game uses {want}; it couldn't be repacked, so the game may not read it.");
                            }
                        }
                    }
                    catch (Exception e) { res.Warnings.Add($"Couldn't check the packing of {rel}: {e.Message}"); }
                }
                if (fixedBytes != null) File.WriteAllBytes(dest, fixedBytes);
                else File.Copy(full, dest, overwrite: true);
                res.Files.Add(rel);
            }
            res.Repacked = repackedNames.Count;
            if (repackedNames.Count > 0) res.Notes.Add($"{repackedNames.Count} file(s) repacked the way the game reads them ({string.Join(", ", repackedNames.Take(4))}{(repackedNames.Count > 4 ? ", …" : "")}); the library mod's copies are unchanged.");

            // ---- packs: shipped whole; none may have lost a game member
            progress?.Report((0.5, "checking archives against the game"));
            foreach (var rel in res.Files.Where(IsArchive))
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    if (studio.Vanilla.Read(rel) is not { } van) continue;
                    var mine = GameSarc.Open(game.Decompress(File.ReadAllBytes(Path.Combine(stagingRomfs, rel.Replace('/', Path.DirectorySeparatorChar))), rel));
                    var names = mine.Entries.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
                    var lost = GameSarc.Open(game.Decompress(van, rel)).Entries.Select(e => e.Name).Where(n => !names.Contains(n)).ToList();
                    if (lost.Count > 0) res.Problems.Add($"{rel} lacks {lost.Count} of the game's members ({string.Join(", ", lost.Take(3))}): the archive replaces the game's whole, so they would be missing in game.");
                }
                catch (Exception e) { res.Problems.Add($"{rel}: can't be read as an archive ({e.Message})"); }
            }

            // ---- the mod's own RESTBL, for these files only
            cancel.ThrowIfCancellationRequested();
            progress?.Report((0.55, $"building the RESTBL for {GameData.VersionName(version)}"));
            var restblWarnings = new List<string>();
            var (table, tableName, needed) = BuildRestbl(game, version, staging, restblWarnings);
            res.Warnings.AddRange(restblWarnings);
            if (table != null)
            {
                string rel = "System/Resource/" + tableName;
                string file = Path.Combine(stagingRomfs, "System", "Resource", tableName!);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, table);
                res.Restbl = rel;
                res.RestblEntries = needed.Count;
                res.Files.Add(rel);
            }
            else res.Notes.Add("No RESTBL is needed: every file fits the size the game's own table gives it.");

            // ---- readme and mod.json
            var player = swaps.First(s => s.IsPlayer);
            WriteInfo(staging, name, o, player, version, res);

            // ---- checks on the staged mod
            if (o.Verify)
            {
                progress?.Report((0.65, "checking the exported mod"));
                VerifyFolder(studio, staging, swaps, res, needed, version, cancel);
            }

            // the last point a Cancel stops at: from here the destination is written, and stopping would leave half a
            // mod in an emulator's folder, so the export finishes instead
            cancel.ThrowIfCancellationRequested();

            // ---- deliver
            progress?.Report((0.9, o.Layout == ExportLayout.Zip ? "writing the zip" : "writing the mod folder"));
            res.Bytes = Directory.EnumerateFiles(stagingRomfs, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            if (o.Layout == ExportLayout.Zip)
            {
                string zip = ZipFor(o.Destination, name);
                Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
                string tmp = zip + ".writing";
                if (File.Exists(tmp)) File.Delete(tmp);
                using (var z = ZipFile.Open(tmp, ZipArchiveMode.Create))
                    foreach (var f in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                    {
                        string entry = folderName + "/" + Path.GetRelativePath(staging, f).Replace('\\', '/');
                        z.CreateEntryFromFile(f, entry, f.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                    }
                File.Move(tmp, zip, overwrite: true);
                res.ZipPath = zip;
                if (o.Verify) VerifyZip(zip, folderName, res);
            }
            else
            {
                string target = ModFolderFor(o.Layout, o.Destination, name);
                if (Directory.Exists(target))
                {
                    if (!IsEarlierExport(target))
                        throw new IOException($"'{target}' already exists and wasn't made by this export. Pick another name or folder; nothing was written.");
                    Directory.Delete(target, true);
                    res.Notes.Add($"Replaced the earlier export in {target}.");
                }
                CopyTree(staging, target);
                res.ModFolder = target;
                res.Warnings.AddRange(Clashes(Path.GetDirectoryName(target)!, Path.GetFileName(target), res.Files));
                if (o.Verify)
                {
                    var a = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).Select(f => (Path.GetRelativePath(staging, f), new FileInfo(f).Length)).OrderBy(x => x.Item1, StringComparer.Ordinal).ToList();
                    var b = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Select(f => (Path.GetRelativePath(target, f), new FileInfo(f).Length)).OrderBy(x => x.Item1, StringComparer.Ordinal).ToList();
                    if (!a.SequenceEqual(b)) res.Problems.Add($"The written folder differs from the checked copy ({b.Count} files against {a.Count}).");
                    else res.Checks.Add($"written folder: {b.Count} files, the same as the checked copy");
                }
            }
            progress?.Report((1, "done"));
            return res;
        }
        finally { try { Directory.Delete(stagingRoot, true); } catch { } }
    }

    static bool IsArchive(string rel) => rel.EndsWith(".pack.zs", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".sarc.zs", StringComparison.OrdinalIgnoreCase);

    static ModInfo ReadInfo(string modRoot)
    {
        var mj = Path.Combine(modRoot, InfoName);
        try { if (File.Exists(mj)) return JsonSerializer.Deserialize<ModInfo>(File.ReadAllText(mj)) ?? new ModInfo { Name = Path.GetFileName(modRoot) }; } catch (JsonException) { }
        return new ModInfo { Name = Path.GetFileName(modRoot) };
    }

    /// Whether a folder is one an earlier export wrote (its mod.json carries <see cref="Marker"/>).
    public static bool IsEarlierExport(string folder)
    {
        try
        {
            var mj = Path.Combine(folder, InfoName);
            if (!File.Exists(mj)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(mj));
            return doc.RootElement.TryGetProperty("ExportedBy", out var e) && e.GetString() == Marker;
        }
        catch { return false; }
    }

    static void CopyTree(string from, string to)
    {
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string d = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(d)!);
            File.Copy(f, d, overwrite: true);
        }
    }

    // ------------------------------------------------------------------ RESTBL

    /// The mod's own RESTBL: the game's table for the version with every entry this one folder needs added or grown,
    /// the way <see cref="Deployer"/> builds the merged one (the RESTBL Calculator's generator, plus files named for an
    /// older version that this version's table lists). Null when nothing needs an entry. Also returns the entries.
    internal static (byte[]? Table, string? Name, List<(string Name, uint Size)> Needed) BuildRestbl(GameData game, int version, string modFolder, List<string> warnings)
    {
        var table = ResourceSizeTable.FromBinary(game.Table(version).ToBinary());
        var r = game.Generator.Generate(modFolder, version, write: false);
        var sizes = new Dictionary<string, uint>(StringComparer.Ordinal);
        var removals = new HashSet<string>(StringComparer.Ordinal);
        var listed = Deployer.OlderVersionFilesTheGameLoads(game, version, modFolder, table);
        foreach (var (n, s) in listed) sizes[n] = Math.Max(sizes.GetValueOrDefault(n), s);
        warnings.AddRange(r.Warnings.Where(w => !w.StartsWith("This looks like", StringComparison.Ordinal))
            .Where(w => listed.Count == 0 || !w.StartsWith("Skipped", StringComparison.Ordinal) || !listed.Keys.Any(h => w.Contains(Path.GetFileName(h), StringComparison.OrdinalIgnoreCase)))
            .Select(w => "RESTBL: " + w));
        foreach (var e in r.Entries)
        {
            if (e.Removed) { removals.Add(e.Name); continue; }
            sizes[e.Name] = Math.Max(sizes.GetValueOrDefault(e.Name), (uint)e.Size);
        }
        if (!r.Changed && listed.Count == 0) return (null, null, []);
        foreach (var n in removals.Where(n => !sizes.ContainsKey(n))) table.Remove(n);
        var needed = new List<(string, uint)>();
        foreach (var (n, s) in sizes.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            if (!table.TryGetSize(n, out var cur) || cur < s) { table.SetSize(n, s); needed.Add((n, s)); }
        if (needed.Count == 0 && removals.Count == 0) return (null, null, []);
        return (game.Game.CompressTable(table.ToBinary()), game.Generator.TableName(version), needed);
    }

    /// Reads the exported RESTBL back: it parses, has the name the game loads for the version, and gives every file
    /// the mod ships at least the size the RESTBL Calculator works out for it.
    internal static List<string> CheckRestbl(Studio studio, string modFolder, int version, IReadOnlyList<(string Name, uint Size)> needed, out string summary)
    {
        var problems = new List<string>();
        summary = "";
        var game = studio.Game;
        string romfs = Path.Combine(modFolder, "romfs"), resDir = Path.Combine(romfs, "System", "Resource");
        var tables = Directory.Exists(resDir) ? Directory.GetFiles(resDir, "ResourceSizeTable*") : [];
        if (tables.Length == 0) { if (needed.Count > 0) problems.Add("RESTBL: no table written though entries are needed"); summary = "no RESTBL (none needed)"; return problems; }
        if (tables.Length > 1) problems.Add($"RESTBL: {tables.Length} tables in System/Resource; the game reads one");
        string expectedName = game.Generator.TableName(version);
        if (!Path.GetFileName(tables[0]).Equals(expectedName, StringComparison.Ordinal)) problems.Add($"RESTBL: named {Path.GetFileName(tables[0])}, the game {GameData.VersionName(version)} loads {expectedName}");
        ResourceSizeTable t;
        try
        {
            var raw = File.ReadAllBytes(tables[0]);
            if (GameData.IsZstd(raw) && GameData.FrameDictionaryId(raw) != 0) problems.Add("RESTBL: compressed with a dictionary; the game stores it without one");
            t = ResourceSizeTable.FromBinary(GameData.IsZstd(raw) ? game.Decompress(raw, "System/Resource/" + Path.GetFileName(tables[0])) : raw);
        }
        catch (Exception e) { problems.Add($"RESTBL: can't be read ({e.Message})"); return problems; }
        foreach (var (n, s) in needed)
            if (!t.TryGetSize(n, out var have) || have < s) problems.Add($"RESTBL: {n} has {(t.TryGetSize(n, out var h2) ? h2.ToString() : "no entry")}, needs {s}");
        // independent of the generator: every shipped file the table lists gets at least its calculated size
        var van = game.Table(version);
        int checkedFiles = 0, newWithout = 0;
        foreach (var f in Directory.EnumerateFiles(romfs, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(romfs, f).Replace('\\', '/');
            if (rel.StartsWith("System/Resource/ResourceSizeTable", StringComparison.OrdinalIgnoreCase)) continue;
            string canon;
            try { canon = game.CanonicalName(rel); } catch { continue; }
            if (!t.TryGetSize(canon, out var size))
            {
                if (!van.TryGetSize(canon, out _)) newWithout++;
                continue;
            }
            try
            {
                var raw = File.ReadAllBytes(f);
                uint need = game.RequiredSize(rel, GameData.IsZstd(raw) ? game.Decompress(raw, rel) : raw);
                if (size < need) problems.Add($"RESTBL: {rel} needs {need} bytes, the table gives {size}");
                checkedFiles++;
            }
            catch (Exception e) { problems.Add($"RESTBL: {rel} couldn't be sized ({e.Message})"); }
        }
        summary = $"RESTBL {Path.GetFileName(tables[0])} reads back; {needed.Count} added/grown entries present; {checkedFiles} shipped files fit their entries" + (newWithout > 0 ? $"; {newWithout} new file(s) without an entry (the generator gives none)" : "");
        return problems;
    }

    // ------------------------------------------------------------------ checks

    static void VerifyFolder(Studio studio, string staging, List<DetectedSwap> swaps, StandaloneExportResult res, IReadOnlyList<(string, uint)> needed, int version, CancellationToken cancel = default)
    {
        var shipped = res.Files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // the swaps' own read-back checks, on the exported copy
        foreach (var s in swaps)
        {
            cancel.ThrowIfCancellationRequested();
            var problems = s.Plan != null ? ModelSwap.Verify(studio, s.Plan, staging) : [];
            // a planned file the library mod never had (cutscenes built without, a copy with no source) isn't a fault of the export
            var real = problems.Where(p => !(p.EndsWith(": not in the mod", StringComparison.Ordinal) && !shipped.Contains(p[..^": not in the mod".Length]))).ToList();
            res.Problems.AddRange(real.Select(p => $"{s.Describe()}: {p}"));
            res.Checks.Add($"{s.Describe()}: {(real.Count == 0 ? "every shipped file reads back" + (s.IsPlayer ? "; the model keeps the character's skinning matrices" : "; the model keeps the source's skinning matrices") : real.Count + " problem(s)")}");
        }
        // the mod inspector, as for a mod someone else made
        cancel.ThrowIfCancellationRequested();
        var romfs = Path.Combine(staging, "romfs");
        var v = new ModVariant { Name = res.Name, RomfsDir = romfs };
        foreach (var f in Directory.EnumerateFiles(romfs, "*", SearchOption.AllDirectories)) v.Files.Add(Path.GetRelativePath(romfs, f).Replace('\\', '/'));
        var found = ModInspector.Check(studio, v);
        var bad = found.Where(f => f.Level == FindingLevel.Problem || f.Fix == ModFix.Skip).ToList();
        res.Problems.AddRange(bad.Select(f => $"inspector: {f.File}: {f.Text}"));
        // clashes with library mods are about the user's library, not the export: said once, as notes
        var warns = found.Where(f => f.Level == FindingLevel.Warning && f.Fix != ModFix.Skip).ToList();
        foreach (var w in warns.Where(w => !w.Text.StartsWith("Clashes with ", StringComparison.Ordinal))) res.Warnings.Add($"inspector: {w.File}: {w.Text}");
        int clashes = warns.Count(w => w.Text.StartsWith("Clashes with ", StringComparison.Ordinal));
        res.Checks.Add($"mod inspector: {v.Files.Count} files, {bad.Count} problem(s), {warns.Count - clashes} warning(s)" + (clashes > 0 ? $", {clashes} clash(es) with mods switched on in the library (only matters if installed beside them)" : ""));
        // the RESTBL read back
        cancel.ThrowIfCancellationRequested();
        var rp = CheckRestbl(studio, staging, version, needed, out var summary);
        res.Problems.AddRange(rp);
        res.Checks.Add(rp.Count == 0 ? summary : $"RESTBL: {rp.Count} problem(s)");
        // installable as one mod: the studio's own install plan finds nothing it wouldn't load
        cancel.ThrowIfCancellationRequested();
        var plan = Deployer.Plan([new LibraryMod { Folder = staging, Info = new ModInfo { Name = res.Name }, Enabled = true }], studio.Game, studio.Vanilla);
        var notGame = plan.Warnings.Where(w => w.Contains("not a game file", StringComparison.Ordinal) || w.Contains("not compressed", StringComparison.Ordinal)).ToList();
        res.Problems.AddRange(notGame.Select(w => "install check: " + w));
        res.Checks.Add($"install check: {plan.Files.Count} files planned, {notGame.Count} the game wouldn't load");
    }

    static void VerifyZip(string zip, string folderName, StandaloneExportResult res)
    {
        using var pkg = ModInspector.Open(zip);
        if (pkg.Variants.Count != 1) { res.Problems.Add($"zip: {pkg.Variants.Count} mods found inside, expected 1"); return; }
        var v = pkg.Variants[0];
        string expectedRomfs = Path.Combine(pkg.Root, folderName, "romfs");
        if (!Path.GetFullPath(v.RomfsDir).Equals(Path.GetFullPath(expectedRomfs), StringComparison.OrdinalIgnoreCase))
            res.Problems.Add($"zip: the romfs is at {Path.GetRelativePath(pkg.Root, v.RomfsDir)}, expected {folderName}/romfs");
        var want = res.Files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var got = v.Files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!want.SetEquals(got)) res.Problems.Add($"zip: holds {got.Count} romfs files, {want.Count} were exported ({string.Join(", ", want.Except(got).Concat(got.Except(want)).Take(3))})");
        else res.Checks.Add($"zip: opens as one mod, {folderName}/romfs with all {got.Count} files");
    }

    // ------------------------------------------------------------------ readme / mod.json

    static void WriteInfo(string staging, string name, StandaloneExportOptions o, DetectedSwap player, int version, StandaloneExportResult res)
    {
        string vName = GameData.VersionName(version);
        var info = new Dictionary<string, object?>
        {
            ["Name"] = name,
            ["Author"] = string.IsNullOrWhiteSpace(o.Author) ? null : o.Author.Trim(),
            ["Version"] = string.IsNullOrWhiteSpace(o.ModVersion) ? "1.0" : o.ModVersion.Trim(),
            ["Description"] = string.IsNullOrWhiteSpace(o.Description) ? $"Play as {DefaultName(player.Name)["Playable ".Length..]} ({player.Source}) in place of {(player.Target == "Player_Adult" ? "Adult" : "Young")} Link." : o.Description.Trim(),
            ["TargetCharacter"] = player.Target,
            ["Character"] = player.Source,
            ["Swaps"] = res.Swaps.Select(s => s.Describe()).ToList(),
            ["GameVersion"] = vName,
            ["TitleId"] = TitleId,
            ["Layout"] = o.Layout.ToString(),
            ["Restbl"] = res.Restbl,
            ["Files"] = res.Files.Count,
            ["ExportedBy"] = Marker,
            ["Exported"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
        };
        File.WriteAllText(Path.Combine(staging, InfoName), JsonSerializer.Serialize(info, ModLibrary.Json));
        string folder = ModLibrary.SafeName(name);
        var sb = new StringBuilder();
        sb.AppendLine(name);
        sb.AppendLine(new string('=', name.Length));
        sb.AppendLine();
        sb.AppendLine((string?)info["Description"]);
        if (info["Author"] is string a) sb.AppendLine($"Author: {a}");
        sb.AppendLine($"Version: {info["Version"]}");
        sb.AppendLine($"Game: The Legend of Zelda: Ocarina of Time (Switch 2), title ID {TitleId}, version {vName}.");
        sb.AppendLine();
        sb.AppendLine("Install");
        sb.AppendLine("-------");
        sb.AppendLine($"Copy the \"{folder}\" folder (the one holding romfs) into the game's mod folder:");
        sb.AppendLine($"  Eden / Lichii / yuzu-style emulators:  <emulator user folder>\\load\\{TitleId}\\{folder}\\romfs\\...");
        sb.AppendLine($"  Ryujinx:                               <Ryujinx folder>\\mods\\contents\\{TitleId}\\{folder}\\romfs\\...");
        sb.AppendLine("  Other emulators or a recomp: wherever they load LayeredFS romfs mods for this game.");
        sb.AppendLine("Then make sure the mod is ticked in the emulator's add-ons / mods list.");
        sb.AppendLine();
        sb.AppendLine("Works with other mods?");
        sb.AppendLine("----------------------");
        sb.AppendLine($"This mod ships its own RESTBL (romfs/{res.Restbl ?? "System/Resource/ResourceSizeTable…"}) built for game version {vName}.");
        sb.AppendLine("The emulator loads only one RESTBL. If another mod in the same folder also ships one (another playable-character");
        sb.AppendLine("mod, or OoT Mod Studio's \"~OoT Mod Studio RESTBL\" folder), one table wins and the other mod's enlarged files are");
        sb.AppendLine("refused: missing models, a crash, or text reading \"MsgNotFound\". Use one such mod at a time, or import both into");
        sb.AppendLine("OoT Mod Studio, which merges them into one table. Mods that replace the same files (Player_Child.pack.zs, ...)");
        sb.AppendLine("clash too: the emulator picks one copy.");
        sb.AppendLine($"On a game version other than {vName} the table doesn't match and the game may not start: export again for that version.");
        sb.AppendLine();
        sb.AppendLine("Made with OoT Mod Studio (export-playable): the character keeps their own game model, textures and cloth; Link's");
        sb.AppendLine("animations play through the game's retargeting" + (res.Swaps.Any(s => s.Cutscenes.Any(res.Files.Contains)) ? ", and Link's cutscene clips are refitted onto the character." : "."));
        File.WriteAllText(Path.Combine(staging, ReadmeName), sb.ToString());
    }
}
