using OotModStudio.Catalog;
using OotModStudio.Restbl;
using SarcSharp;
using OotModStudio.Containers;

namespace OotModStudio.Mods;

public enum GameFixKind
{
    /// An archive (.pack/.sarc) the update changed: the mod's own changes are applied again on top of the new game file.
    Rebase,
    /// A BYML file the update changed: the mod's changes are merged into the new game file, key by key.
    MergeByml,
    /// The mod's copy is the old game file unchanged: it is replaced with the update's.
    UseNewVanilla,
    /// The game file moved (same contents, or a ".Product.&lt;version&gt;." rename): the mod's copy moves with it.
    Move,
    /// A .zs file packed with another zstd dictionary than the updated game reads: repacked.
    Repack,
    /// The installed RESTBL is rebuilt for the new version (no change to the mod's files).
    SizeTable,
    /// Changed by the update and by the mod, and it can't be merged: someone has to look.
    Review,
    /// The game no longer has this file.
    Orphaned,
    /// The mod patches the game's code, and the update changed it.
    CodePatch,
    /// Already right for the new version.
    UpToDate,
}

/// One thing to do (or look at) for one mod file.
public sealed class GameFix
{
    public GameFixKind Kind { get; init; }
    /// The mod file (romfs path) as it is now.
    public required string Path { get; init; }
    /// Where it goes (a moved game file), or null.
    public string? NewPath { get; init; }
    /// The game paths in the old and new versions (they differ for a rename).
    public string? OldGamePath { get; init; }
    public string? NewGamePath { get; init; }
    public string Detail { get; init; } = "";
    /// Done by Apply (the others are only reported).
    public bool Automatic => Kind is GameFixKind.Rebase or GameFixKind.MergeByml or GameFixKind.UseNewVanilla or GameFixKind.Move or GameFixKind.Repack;
    public bool Selected { get; set; }
    public string KindText => Kind switch
    {
        GameFixKind.Rebase => "Re-apply on new archive",
        GameFixKind.MergeByml => "Merge into new BYML",
        GameFixKind.UseNewVanilla => "Use the update's file",
        GameFixKind.Move => "Move to new path",
        GameFixKind.Repack => "Repack (dictionary)",
        GameFixKind.SizeTable => "RESTBL for new version",
        GameFixKind.Review => "Needs review",
        GameFixKind.Orphaned => "Game file removed",
        GameFixKind.CodePatch => "Code patch",
        _ => "Up to date",
    };
    public override string ToString() => $"[{KindText}] {Path}{(NewPath != null && NewPath != Path ? " → " + NewPath : "")}: {Detail}";
}

public sealed class ModFixPlan
{
    public required LibraryMod Mod { get; init; }
    public int From { get; init; }
    public int To { get; init; }
    public List<GameFix> Fixes { get; } = [];
    public List<string> Notes { get; } = [];
    public string? Skipped { get; set; }
    public int AutomaticCount => Fixes.Count(f => f.Automatic);
    public int ReviewCount => Fixes.Count(f => f.Kind is GameFixKind.Review or GameFixKind.Orphaned or GameFixKind.CodePatch);
    public bool NeedsWork => Skipped == null && (AutomaticCount > 0 || ReviewCount > 0);
}

public sealed class ModFixResult
{
    public required LibraryMod Mod { get; init; }
    public bool DryRun { get; init; }
    public List<string> Done { get; } = [];
    public List<string> Conflicts { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<string> Review { get; } = [];
    public List<string> Backups { get; } = [];
    public bool Recorded { get; set; }
}

/// Reads and writes game files across an update: files of the old version (and mods made for it) are unpacked with
/// the old zstd dictionaries, everything written is packed the way the new version reads it.
public sealed class UpdateCodec : IDisposable
{
    readonly GameData _game;
    readonly GameZstd? _old, _new;
    readonly object _lock = new();
    public bool DictionaryChanged { get; }

    public UpdateCodec(GameData game, GameFileSet from, GameFileSet to, bool dictionaryChanged)
    {
        _game = game;
        DictionaryChanged = dictionaryChanged;
        if (!dictionaryChanged) return;
        if (from.Read(GameUpdateScanner.ZsDicPath) is { } a) _old = new GameZstd(a);
        if (to.Read(GameUpdateScanner.ZsDicPath) is { } b) _new = new GameZstd(b);
    }

    byte[] Plain(GameZstd? pack, byte[] raw, string path)
    {
        if (!GameZstd.IsZstd(raw)) return raw;
        if (pack == null) return _game.Decompress(raw, path);
        lock (_lock) return pack.Decompress(raw, path);
    }

    public byte[] PlainOld(byte[] raw, string path) => Plain(_old, raw, path);
    public byte[] PlainNew(byte[] raw, string path) => Plain(_new, raw, path);

    /// A mod file made for the old version (or already repacked for the new one).
    public byte[] PlainMod(byte[] raw, string path)
    {
        try { return PlainOld(raw, path); }
        catch when (DictionaryChanged) { return PlainNew(raw, path); }
    }

    /// Packs <paramref name="plain"/> for the new version; <paramref name="compressed"/>: whether the file is stored compressed.
    public byte[] Pack(byte[] plain, string path, bool compressed)
    {
        if (!compressed) return plain;
        if (_new == null || GameData.StoredWithoutDictionary(path)) return _game.Compress(plain, path);
        lock (_lock) return _new.Compress(plain, path);
    }

    /// The dictionary the new version's file uses (or its type's, for a file the game doesn't have).
    public uint ExpectedDictionary(string path, byte[]? newVanillaRaw)
    {
        if (GameData.StoredWithoutDictionary(path)) return 0;
        if (newVanillaRaw != null && GameData.IsZstd(newVanillaRaw)) return GameData.FrameDictionaryId(newVanillaRaw);
        return _new == null ? _game.CompressDictionaryId(path) : GameData.FrameDictionaryId(Pack([0, 0, 0, 0, 0, 0, 0, 0], path, true));
    }

    /// The file repacked the way the new version reads it, or null when it already is (or isn't zstd, or can't be).
    public byte[]? Repack(byte[] raw, string path, uint expected)
    {
        if (!path.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) || !GameData.IsZstd(raw)) return null;
        uint have = GameData.FrameDictionaryId(raw);
        bool stale = DictionaryChanged && have != 0;   // the old pack's dictionaries are gone from the game
        if (have == expected && !stale) return null;
        var packed = Pack(PlainMod(raw, path), path, true);
        return GameData.FrameDictionaryId(packed) == expected ? packed : null;
    }

    public void Dispose() { _old?.Dispose(); _new?.Dispose(); }
}

/// Plans and applies the fixes one mod needs for a game update (see <see cref="GameUpdateService"/>).
public sealed class GameUpdateFixer(GameUpdateReport report, GameFileSet from, GameFileSet to, GameData game, UpdateCodec codec)
{
    readonly Dictionary<string, FileChange> _byOld = report.ByOldPath();
    readonly HashSet<string> _added = report.AddedPaths();

    public ModFixPlan Plan(LibraryMod mod, CancellationToken ct = default)
    {
        var plan = new ModFixPlan { Mod = mod, From = report.From, To = report.To };
        if (mod.Info.GameVersion is { } fixedFor && fixedFor >= report.To)
        {
            plan.Skipped = $"already fixed for {GameData.VersionName(fixedFor)}";
            return plan;
        }
        if (mod.Info.GameVersion is { } made && made != report.From)
            plan.Notes.Add($"It was last fixed for {GameData.VersionName(made)}; this scan compares {report.FromName} with {report.ToName}.");
        var files = mod.Files();
        var mine = files.Select(f => f.RomfsPath).ToHashSet(StringComparer.Ordinal);
        foreach (var (rel, full) in files)
        {
            ct.ThrowIfCancellationRequested();
            GameFix? main = null;
            try
            {
                if (_byOld.TryGetValue(rel, out var c))
                {
                    switch (c.Kind)
                    {
                        case ChangeKind.Changed: main = Classify(rel, rel, rel, full); break;
                        case ChangeKind.Removed:
                            main = new GameFix { Kind = GameFixKind.Orphaned, Path = rel, OldGamePath = rel, Detail = $"{report.ToName} no longer has this file, so the game probably never loads the mod's copy." };
                            break;
                        case ChangeKind.Renamed:
                            if (mine.Contains(c.NewPath!))
                                main = new GameFix { Kind = GameFixKind.Review, Path = rel, NewPath = c.NewPath, OldGamePath = rel, NewGamePath = c.NewPath, Detail = $"The game file moved to {c.NewPath}, and the mod already has a file there: this one is no longer loaded." };
                            else if (!c.ContentChanged)
                                main = new GameFix { Kind = GameFixKind.Move, Path = rel, NewPath = c.NewPath, OldGamePath = rel, NewGamePath = c.NewPath, Detail = $"The game file moved (same contents): {rel} → {c.NewPath}." };
                            else
                                main = Classify(rel, rel, c.NewPath!, full);
                            break;
                    }
                }
                else if (_added.Contains(rel))
                    main = new GameFix { Kind = GameFixKind.Review, Path = rel, NewGamePath = rel, Detail = $"{report.ToName} added its own file at this path; the mod's copy now replaces it." };
            }
            catch (Exception e) { main = new GameFix { Kind = GameFixKind.Review, Path = rel, Detail = $"Couldn't compare it with the game files: {e.Message}" }; }
            if (main != null && main.Kind != GameFixKind.UpToDate) plan.Fixes.Add(main);

            // packing: only for files kept as they are (a rewritten file is packed the new way already)
            bool rewritten = main?.Kind is GameFixKind.Rebase or GameFixKind.MergeByml or GameFixKind.UseNewVanilla;
            if (!rewritten && rel.EndsWith(".zs", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string at = main?.Kind == GameFixKind.Move ? main.NewPath! : rel;
                    var head = ReadHead(full);
                    if (head != null && GameData.IsZstd(head))
                    {
                        uint want = codec.ExpectedDictionary(at, to.Head(at));
                        uint have = GameData.FrameDictionaryId(head);
                        if (have != want || (codec.DictionaryChanged && have != 0))
                            plan.Fixes.Add(new GameFix { Kind = GameFixKind.Repack, Path = rel, NewPath = main?.Kind == GameFixKind.Move ? main.NewPath : null, Detail = codec.DictionaryChanged && have == want
                                ? $"{report.ToName} changed the zstd dictionary pack: repacked with the new dictionaries."
                                : $"Packed with zstd dictionary {have}; {report.ToName} reads this file with {want}." });
                    }
                }
                catch (Exception e) { plan.Notes.Add($"Couldn't check the packing of {rel}: {e.Message}"); }
            }
        }
        // an empty exefs/ has no patch to break (it was flagged all the same)
        string exefsDir = Path.Combine(mod.Folder, "exefs");
        if (report.ExefsChanged && Directory.Exists(exefsDir) && Directory.EnumerateFiles(exefsDir, "*", SearchOption.AllDirectories).Any())
            plan.Fixes.Add(new GameFix { Kind = GameFixKind.CodePatch, Path = "exefs/", Detail = $"{report.ToName} changed the game's code (exefs/main): this mod's code patches were made for {report.FromName}'s build and probably won't apply. Get a version of the mod made for {report.ToName}." });

        if (game.Versions.Contains(report.To))
        {
            string detail = $"Installing builds the merged RESTBL for {report.ToName} (from its own vanilla table).";
            try
            {
                if (Directory.Exists(mod.Romfs))
                {
                    var r = game.Generator.Generate(mod.Folder, report.To, write: false);
                    int grown = r.Entries.Count(e => e.Added || e.Grown);
                    detail += grown == 0 ? " This mod needs no entries." : $" This mod needs {grown} entr{(grown == 1 ? "y" : "ies")}.";
                }
            }
            catch (Exception e) { detail += $" (couldn't preview: {e.Message})"; }
            plan.Fixes.Add(new GameFix { Kind = GameFixKind.SizeTable, Path = "System/Resource/" + game.Game.TableName(report.To), Detail = detail });
        }
        else plan.Notes.Add($"There is no vanilla size table for {report.ToName} yet: scan the update (it builds one from the game's own table) before installing.");
        foreach (var f in plan.Fixes) f.Selected = f.Automatic;
        return plan;
    }

    static byte[]? ReadHead(string file)
    {
        using var fs = File.OpenRead(file);
        var b = new byte[32];
        int n = fs.Read(b, 0, b.Length);
        return n >= 8 ? b : null;
    }

    /// A mod file whose game file the update changed: what can be done with it.
    GameFix Classify(string rel, string oldGame, string newGame, string full)
    {
        string? newPath = newGame != rel ? newGame : null;
        var modPlain = codec.PlainMod(File.ReadAllBytes(full), rel);
        var newPlain = codec.PlainNew(to.Read(newGame) ?? throw new FileNotFoundException(newGame), newGame);
        if (modPlain.AsSpan().SequenceEqual(newPlain))
            return newPath != null
                ? new GameFix { Kind = GameFixKind.Move, Path = rel, NewPath = newPath, OldGamePath = oldGame, NewGamePath = newGame, Detail = $"Already matches {report.ToName}'s file, which moved to {newGame}." }
                : new GameFix { Kind = GameFixKind.UpToDate, Path = rel, Detail = $"Already matches {report.ToName}." };
        var oldPlain = codec.PlainOld(from.Read(oldGame) ?? throw new FileNotFoundException(oldGame), oldGame);
        GameFix Fix(GameFixKind k, string d) => new() { Kind = k, Path = rel, NewPath = newPath, OldGamePath = oldGame, NewGamePath = newGame, Detail = d };
        if (modPlain.AsSpan().SequenceEqual(oldPlain))
            return Fix(GameFixKind.UseNewVanilla, $"The mod's copy is {report.FromName}'s file unchanged: replaced with {report.ToName}'s.");
        if (GameUpdateMerge.IsSarc(oldPlain) && GameUpdateMerge.IsSarc(newPlain) && GameUpdateMerge.IsSarc(modPlain))
            return Fix(GameFixKind.Rebase, $"The update changed this archive: the mod's own changes (against {report.FromName}) are applied again on top of {report.ToName}'s.");
        if (GameUpdateMerge.CanMergeByml(oldPlain, newPlain, modPlain))
            return Fix(GameFixKind.MergeByml, $"The update changed this BYML: the mod's own changes (against {report.FromName}) are merged into {report.ToName}'s.");
        return Fix(GameFixKind.Review, $"The update changed this file and the mod replaces all of it, so in game the mod's {report.FromName}-based copy wins and the update's changes to it are lost. It can't be merged automatically: compare it by hand.");
    }

    /// Does the selected automatic fixes (or, with <paramref name="dryRun"/>, works them out in memory and reports what
    /// would happen). Each file is backed up (Mods/Backups) before it changes; the mod's mod.json then records the version.
    public ModFixResult Apply(ModFixPlan plan, bool dryRun, CancellationToken ct = default)
    {
        var res = new ModFixResult { Mod = plan.Mod, DryRun = dryRun };
        if (plan.Skipped != null) { res.Done.Add("Skipped: " + plan.Skipped); return res; }
        string romfs = plan.Mod.Romfs;
        var moved = new Dictionary<string, string>(StringComparer.Ordinal);
        string Full(string rel) => Path.Combine(romfs, rel.Replace('/', Path.DirectorySeparatorChar));
        string Now(string rel) => moved.TryGetValue(rel, out var m) ? m : rel;

        // rewrites and moves first, packing after (on wherever the file ended up)
        foreach (var f in plan.Fixes.Where(f => f.Selected).OrderBy(f => f.Kind == GameFixKind.Repack ? 1 : 0))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string src = Full(dryRun ? f.Path : Now(f.Path));   // a dry run moves nothing: read where the file is
                string destRel = f.Kind == GameFixKind.Repack ? Now(f.Path) : f.NewPath ?? f.Path;
                string dest = Full(destRel);
                if (!Path.GetFullPath(dest).StartsWith(Path.GetFullPath(romfs) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                { res.Warnings.Add($"{f.Path}: {destRel} is outside the mod's romfs; left alone."); continue; }
                if (!File.Exists(src)) { res.Warnings.Add($"{f.Path}: the file is gone; left alone."); continue; }
                if (dest != src && File.Exists(dest) && f.Kind != GameFixKind.Repack) { res.Warnings.Add($"{f.Path}: the mod already has {destRel}; left alone."); continue; }
                byte[]? bytes = null;
                var raw = File.ReadAllBytes(src);
                bool compressed = GameData.IsZstd(raw);
                switch (f.Kind)
                {
                    case GameFixKind.Move: break;
                    case GameFixKind.UseNewVanilla:
                    {
                        var van = to.Read(f.NewGamePath!)!;
                        bytes = compressed == GameData.IsZstd(van) ? van : codec.Pack(codec.PlainNew(van, f.NewGamePath!), destRel, compressed);
                        break;
                    }
                    case GameFixKind.Rebase:
                    case GameFixKind.MergeByml:
                    {
                        var oldPlain = codec.PlainOld(from.Read(f.OldGamePath!)!, f.OldGamePath!);
                        var newPlain = codec.PlainNew(to.Read(f.NewGamePath!)!, f.NewGamePath!);
                        var modPlain = codec.PlainMod(raw, f.Path);
                        var conflicts = new List<string>();
                        var merged = f.Kind == GameFixKind.Rebase
                            ? GameUpdateMerge.RebaseSarc(oldPlain, newPlain, modPlain, conflicts)
                            : GameUpdateMerge.MergeByml(oldPlain, newPlain, modPlain, conflicts);
                        res.Conflicts.AddRange(conflicts.Select(c => $"{destRel}: {c} (changed by the update and the mod: the mod's kept)"));
                        bytes = codec.Pack(merged, destRel, compressed);
                        break;
                    }
                    case GameFixKind.Repack:
                    {
                        uint want = codec.ExpectedDictionary(destRel, to.Head(destRel));
                        bytes = codec.Repack(raw, destRel, want);
                        if (bytes == null) { if (GameData.IsZstd(raw) && GameData.FrameDictionaryId(raw) != want) res.Warnings.Add($"{destRel}: couldn't be repacked with dictionary {want}."); continue; }
                        break;
                    }
                    default: continue;
                }
                string what = f.Kind switch
                {
                    GameFixKind.Move => $"moved {f.Path} → {destRel}",
                    GameFixKind.UseNewVanilla => $"{destRel}: now {report.ToName}'s file",
                    GameFixKind.Rebase => $"{destRel}: the mod's changes re-applied on {report.ToName}'s archive",
                    GameFixKind.MergeByml => $"{destRel}: the mod's changes merged into {report.ToName}'s BYML",
                    _ => $"{destRel}: repacked for {report.ToName}",
                };
                if (!dryRun)
                {
                    if (Mods.Backups.Save(src) is { } b) res.Backups.Add(b);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    if (bytes != null) { WriteAtomic(dest, bytes); if (dest != src) File.Delete(src); }
                    else if (dest != src) File.Move(src, dest);
                }
                if (destRel != Now(f.Path)) moved[f.Path] = destRel;
                res.Done.Add((dryRun ? "would be " : "") + what);
            }
            catch (Exception e) { res.Warnings.Add($"{f.Path}: {e.Message}"); }
        }
        foreach (var f in plan.Fixes.Where(f => f.Kind is GameFixKind.Review or GameFixKind.Orphaned or GameFixKind.CodePatch)) res.Review.Add(f.ToString());
        foreach (var f in plan.Fixes.Where(f => f.Kind == GameFixKind.SizeTable)) res.Done.Add(f.Detail);
        if (!dryRun)
        {
            plan.Mod.Info.GameVersion = report.To;
            plan.Mod.SaveInfo();
            res.Recorded = true;
        }
        return res;
    }

    static void WriteAtomic(string file, byte[] data)
    {
        string tmp = file + ".writing";   // ModLibrary ignores *.writing
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, file, overwrite: true);
    }
}

/// Three-way merges across a game update: base = the old game file, theirs = the new game file, mine = the mod's.
/// The rule is the one the Deployer uses to merge mods' archives (a side that didn't change an entry takes the
/// other side's; where both changed it the mod wins), applied with the update as the lower-priority side.
public static class GameUpdateMerge
{
    public static bool IsSarc(ReadOnlySpan<byte> plain) => plain.Length >= 4 && plain[0] == 'S' && plain[1] == 'A' && plain[2] == 'R' && plain[3] == 'C';

    /// The files inside a SARC (name, contents).
    public static List<(string Name, byte[] Data)> ReadSarc(byte[] plain) => GameSarc.Open(plain).Entries.Select(e => (e.Name, e.Data)).ToList();

    public static byte[] WriteSarc(IEnumerable<(string Name, byte[] Data)> entries)
    {
        var s = new SarcFile();
        foreach (var (n, d) in entries) s.Entries.Add(new SarcEntry(n, d, 8));
        return s.Write();
    }

    static bool Same(byte[]? a, byte[]? b) => a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);

    public static byte[] RebaseSarc(byte[] oldPlain, byte[] newPlain, byte[] modPlain, List<string> conflicts)
    {
        var o = GameSarc.Open(oldPlain);
        var n = GameSarc.Open(newPlain);
        var m = GameSarc.Open(modPlain);
        var oe = o.Entries.ToDictionary(e => e.Name, StringComparer.Ordinal);
        var ne = n.Entries.ToDictionary(e => e.Name, StringComparer.Ordinal);
        var me = m.Entries.ToDictionary(e => e.Name, StringComparer.Ordinal);
        var result = new Dictionary<string, SarcEntry>(StringComparer.Ordinal);
        foreach (var name in oe.Keys.Concat(ne.Keys).Concat(me.Keys).Distinct(StringComparer.Ordinal))
        {
            oe.TryGetValue(name, out var ov); ne.TryGetValue(name, out var nv); me.TryGetValue(name, out var mv);
            SarcEntry? pick;
            if (Same(ov?.Data, mv?.Data)) pick = nv;            // the mod left it alone: the update's
            else if (Same(ov?.Data, nv?.Data)) pick = mv;       // the update left it alone: the mod's
            else if (Same(nv?.Data, mv?.Data)) pick = nv;
            else
            {
                pick = mv;
                if (ov != null && nv != null && mv != null && CanMergeByml(ov.Data, nv.Data, mv.Data))
                {
                    var inner = new List<string>();
                    pick = mv with { Data = MergeByml(ov.Data, nv.Data, mv.Data, inner) };
                    conflicts.AddRange(inner.Select(c => $"{name}: {c}"));
                }
                else conflicts.Add(name);
            }
            if (pick != null) result[name] = pick;
        }
        var outSarc = new SarcFile { HashKey = n.HashKey, BigEndian = n.BigEndian };
        outSarc.Entries.AddRange(result.Values.OrderBy(e => e.Name, StringComparer.Ordinal));
        return outSarc.Write();
    }

    // ------------------------------------------------------------------ BYML

    static readonly object Missing = new();

    /// All three are little-endian BYML that the studio's writer reproduces exactly.
    public static bool CanMergeByml(byte[] oldPlain, byte[] newPlain, byte[] modPlain)
    {
        try { return Containers.GameByml.IsByml(oldPlain) && Containers.GameByml.IsByml(newPlain) && Containers.GameByml.IsByml(modPlain) && GameByml.PlainRoundTrips(oldPlain) && GameByml.PlainRoundTrips(newPlain) && GameByml.PlainRoundTrips(modPlain); }
        catch { return false; }
    }

    public static byte[] MergeByml(byte[] oldPlain, byte[] newPlain, byte[] modPlain, List<string> conflicts)
    {
        var merged = Merge(Containers.GameByml.ParsePlain(oldPlain), Containers.GameByml.ParsePlain(newPlain), Containers.GameByml.ParsePlain(modPlain), "", conflicts);
        ushort version = (ushort)(newPlain[2] | newPlain[3] << 8);
        return GameByml.WritePlain(merged == Missing ? null : merged, version);
    }

    static bool SameNode(object? a, object? b) => ReferenceEquals(a, Missing) || ReferenceEquals(b, Missing) ? ReferenceEquals(a, b) : BymlWriter.Same(a, b);

    /// Dictionaries merge key by key; anything else (arrays included) is one value.
    static object? Merge(object? o, object? n, object? m, string at, List<string> conflicts)
    {
        if (SameNode(o, m)) return n;
        if (SameNode(o, n)) return m;
        if (SameNode(n, m)) return n;
        if (o is Dictionary<string, object?> od && n is Dictionary<string, object?> nd && m is Dictionary<string, object?> md)
        {
            var res = new Dictionary<string, object?>();
            foreach (var k in nd.Keys.Concat(md.Keys.Where(k => !nd.ContainsKey(k))).Concat(od.Keys.Where(k => !nd.ContainsKey(k) && !md.ContainsKey(k))))
            {
                object? v = Merge(od.TryGetValue(k, out var a) ? a : Missing, nd.TryGetValue(k, out var b) ? b : Missing, md.TryGetValue(k, out var c) ? c : Missing, at + "/" + k, conflicts);
                if (!ReferenceEquals(v, Missing)) res[k] = v;
            }
            return res;
        }
        conflicts.Add(at.Length == 0 ? "/" : at);
        return m;
    }
}
